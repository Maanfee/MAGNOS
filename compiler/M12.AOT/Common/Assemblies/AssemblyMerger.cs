using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace M12.AOT.Assemblies;

/// <summary>
/// External assemblies (C# roadmap 4.2): the unit and every assembly it
/// references that is not the framework's become one image before anything is
/// compiled, so that the rest of the compiler - generics by specialization,
/// layouts, vtables, static constructors, reflection tables - sees one
/// assembly, as it always did. All of it at compile time: a Magnos program
/// loads no assembly when it runs.
///
/// Where a referenced assembly is looked for (as .NET's loader does in the
/// application's directory): the -r files of the command line, then
/// `name`.dll beside the unit. A reference to an assembly that is neither
/// there nor the framework's is an error, and so is one older than the version
/// the reference asks for.
///
/// How: the rows of each image are copied after those of the image before it
/// (the unit first, then the assemblies in the order they are first
/// referenced - the same input gives the same bytes), every token in
/// signatures, IL and tables moved with them. A TypeRef into a merged assembly
/// becomes that assembly's TypeDef (through its forwarded types, too); the
/// framework's TypeRefs are one per full name, whichever facade they name. A
/// MemberRef keeps its row and gets the TypeDef as its parent: the
/// instantiator binds it by name and signature (GenericInstantiator.FindMethod).
///
/// Two types of one full name in different assemblies are two types: the
/// later one gets its assembly's name in angle brackets.
///
/// A unit that references no such assembly is returned as null and compiled
/// from its own image, byte for byte as before.
/// </summary>
internal sealed class AssemblyMerger
{
    private sealed class Source
    {
        public string Name = "";
        public PEReader Pe = null!;
        public MetadataReader Md = null!;
        public Version Version = new(0, 0);
        public readonly Dictionary<string, TypeDefinitionHandle> Types = new(StringComparer.Ordinal);
        public readonly Dictionary<string, ExportedTypeHandle> Forwarded = new(StringComparer.Ordinal);
        // rows before this image's
        public int TypeDefs, Fields, Methods, Params, MemberRefs, MethodSpecs, TypeSpecs, Sigs, Properties, Events, ModuleRefs;
        public EntityHandle[] TypeRefs = Array.Empty<EntityHandle>();
        public GenericParameterHandle[] GenericParams = Array.Empty<GenericParameterHandle>();
    }

    private readonly List<Source> _sources = new();
    private readonly Dictionary<string, Source> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _given = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _directory;
    private readonly MetadataBuilder _mb = new();
    private readonly Dictionary<string, AssemblyReferenceHandle> _frameworks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TypeReferenceHandle> _frameworkTypes = new(StringComparer.Ordinal);

    private static readonly OpCode[] OneByte = new OpCode[0x100];
    private static readonly OpCode[] TwoByte = new OpCode[0x100];

    static AssemblyMerger()
    {
        foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            if (f.GetValue(null) is OpCode op)
                (op.Size == 1 ? OneByte : TwoByte)[op.Value & 0xFF] = op;
    }

    /// <summary>The unit with its assemblies in it, or null: it has none.</summary>
    public static byte[]? Merge(string unitPath, byte[] image, IReadOnlyList<string> references, Action<string> log)
    {
        var m = new AssemblyMerger(unitPath, references);
        try
        {
            m.Load(Path.GetFileNameWithoutExtension(unitPath), image);
            for (int i = 0; i < m._sources.Count; i++)          // grows while it runs
                m.LoadReferences(m._sources[i]);
            if (m._sources.Count == 1)
                return null;
            log("[ASSEMBLIES] " + m._sources[0].Name + " + " + string.Join(", ", m._sources.Skip(1).Select(s => $"{s.Name} {s.Version}")));
            return m.Write();
        }
        finally
        {
            foreach (var s in m._sources)
                s.Pe.Dispose();
        }
    }

    private AssemblyMerger(string unitPath, IReadOnlyList<string> references)
    {
        _directory = Path.GetDirectoryName(Path.GetFullPath(unitPath)) ?? ".";
        foreach (var r in references)
        {
            if (!File.Exists(r))
                throw new NotSupportedException($"assemblies: the file {r} (-r) is not there");
            _given[Path.GetFileNameWithoutExtension(r)] = r;
        }
    }

    // ================================================================ loading

    /// <summary>The framework's own: its types are M12.CoreLib's or the
    /// object model's, never compiled from a file. M12.Compiler.Core as well:
    /// attributes for this compiler (Intrinsics/MachineMethod.cs), no code.</summary>
    private static bool IsFramework(string name) =>
        name is "M12.Compiler.Core" or "mscorlib" or "netstandard" or "System" or "Microsoft.CSharp" or "Microsoft.VisualBasic.Core" or "Microsoft.Win32.Primitives"
        || name.StartsWith("System.", StringComparison.Ordinal);

    private void Load(string name, byte[] image)
    {
        var pe = new PEReader(ImmutableArray.Create(image));
        var s = new Source { Pe = pe };
        _sources.Add(s);
        if (!pe.HasMetadata)
            throw new NotSupportedException($"assemblies: {name} is not a .NET assembly");
        var md = s.Md = pe.GetMetadataReader();
        if (!md.IsAssembly)
            throw new NotSupportedException($"assemblies: {name} is a module, not an assembly");
        if ((pe.PEHeaders.CorHeader!.Flags & CorFlags.ILOnly) == 0)
            throw new NotSupportedException($"assemblies: {name} has native code in it (mixed mode or ready to run)");
        var a = md.GetAssemblyDefinition();
        s.Name = md.GetString(a.Name);
        s.Version = a.Version;
        if (md.AssemblyFiles.Count > 0)
            throw new NotSupportedException($"assemblies: {s.Name} has more than one module");
        foreach (var th in md.TypeDefinitions)
            s.Types.TryAdd(DefName(md, th), th);
        foreach (var eh in md.ExportedTypes)
        {
            var et = md.GetExportedType(eh);
            string n = md.GetString(et.Name);
            if (et.Implementation.Kind == HandleKind.AssemblyReference)
                s.Forwarded.TryAdd(md.GetString(et.Namespace) is { Length: > 0 } ns ? ns + "." + n : n, eh);
        }
        _byName[s.Name] = s;
    }

    private void LoadReferences(Source s)
    {
        // only the assemblies a type is really taken from: a reference nobody
        // uses may be missing, as in .NET
        var used = new HashSet<AssemblyReferenceHandle>();
        foreach (var trh in s.Md.TypeReferences)
        {
            var scope = s.Md.GetTypeReference(trh).ResolutionScope;
            if (scope.Kind == HandleKind.AssemblyReference)
                used.Add((AssemblyReferenceHandle)scope);
        }
        foreach (var eh in s.Forwarded.Values)
            used.Add((AssemblyReferenceHandle)s.Md.GetExportedType(eh).Implementation);
        foreach (var arh in s.Md.AssemblyReferences)
        {
            if (!used.Contains(arh))
                continue;
            var ar = s.Md.GetAssemblyReference(arh);
            string name = s.Md.GetString(ar.Name);
            if (IsFramework(name))
                continue;
            if (!_byName.TryGetValue(name, out var lib))
            {
                string path = _given.TryGetValue(name, out var g) ? g : Path.Combine(_directory, name + ".dll");
                if (!File.Exists(path))
                    throw new NotSupportedException($"assemblies: {s.Name} references {name}, which is neither given with -r nor beside the unit ({path})");
                Load(name, File.ReadAllBytes(path));
                if (!_byName.TryGetValue(name, out lib))
                    throw new NotSupportedException($"assemblies: {path} holds the assembly {_sources[^1].Name}, not {name}");
            }
            if (lib.Version < ar.Version)
                throw new NotSupportedException($"assemblies: {s.Name} references {name} {ar.Version}, but the file is {lib.Version}");
        }
    }

    private static string DefName(MetadataReader md, TypeDefinitionHandle h)
    {
        var td = md.GetTypeDefinition(h);
        string n = md.GetString(td.Name);
        if (td.IsNested)
            return DefName(md, td.GetDeclaringType()) + "+" + n;
        string ns = md.GetString(td.Namespace);
        return ns.Length > 0 ? ns + "." + n : n;
    }

    // ================================================================= tokens

    // a TypeRef of s: a TypeDef of a merged assembly, or the framework's TypeRef
    private EntityHandle MapTypeRef(Source s, TypeReferenceHandle h)
    {
        int row = MetadataTokens.GetRowNumber(h);
        if (!s.TypeRefs[row].IsNil)
            return s.TypeRefs[row];
        var tr = s.Md.GetTypeReference(h);
        string ns = s.Md.GetString(tr.Namespace);
        string name = s.Md.GetString(tr.Name);
        string full = ns.Length > 0 ? ns + "." + name : name;
        EntityHandle r;
        switch (tr.ResolutionScope.Kind)
        {
            case HandleKind.TypeReference:
                {
                    var outer = MapTypeRef(s, (TypeReferenceHandle)tr.ResolutionScope);
                    if (outer.Kind == HandleKind.TypeDefinition)
                        r = Nested(outer, name) ?? throw new NotSupportedException($"assemblies: {s.Name} references the nested type {name}, which its assembly does not have");
                    else
                        r = FrameworkType(outer, MetadataTokens.GetToken(outer).ToString("X8") + "+" + name, "", name);
                    break;
                }
            case HandleKind.AssemblyReference:
                r = InAssembly(s, (AssemblyReferenceHandle)tr.ResolutionScope, full, ns, name, 0);
                break;
            case HandleKind.ModuleDefinition:
                r = Def(s, s.Types.TryGetValue(full, out var own) ? own : throw new NotSupportedException($"assemblies: {s.Name} has no type {full}"));
                break;
            default:
                throw new NotSupportedException($"assemblies: {s.Name} references {full} in another module");
        }
        return s.TypeRefs[row] = r;
    }

    private EntityHandle InAssembly(Source s, AssemblyReferenceHandle arh, string full, string ns, string name, int depth)
    {
        string assembly = s.Md.GetString(s.Md.GetAssemblyReference(arh).Name);
        if (!_byName.TryGetValue(assembly, out var lib))
            return FrameworkType(FrameworkAssembly(s, arh, assembly), full, ns, name);
        if (lib.Types.TryGetValue(full, out var th))
            return Def(lib, th);
        if (lib.Forwarded.TryGetValue(full, out var eh) && depth < 16)
            return InAssembly(lib, (AssemblyReferenceHandle)lib.Md.GetExportedType(eh).Implementation, full, ns, name, depth + 1);
        throw new NotSupportedException($"assemblies: {s.Name} references {full}, which {assembly} {lib.Version} does not have");
    }

    private EntityHandle? Nested(EntityHandle outer, string name)
    {
        int row = MetadataTokens.GetRowNumber(outer);
        var s = _sources.Last(x => x.TypeDefs < row);
        foreach (var nh in s.Md.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(row - s.TypeDefs)).GetNestedTypes())
            if (s.Md.GetString(s.Md.GetTypeDefinition(nh).Name) == name)
                return Def(s, nh);
        return null;
    }

    private AssemblyReferenceHandle FrameworkAssembly(Source s, AssemblyReferenceHandle h, string name)
    {
        if (_frameworks.TryGetValue(name, out var r))
            return r;
        var ar = s.Md.GetAssemblyReference(h);
        return _frameworks[name] = _mb.AddAssemblyReference(_mb.GetOrAddString(name), ar.Version, _mb.GetOrAddString(s.Md.GetString(ar.Culture)),
            _mb.GetOrAddBlob(s.Md.GetBlobBytes(ar.PublicKeyOrToken)), ar.Flags, _mb.GetOrAddBlob(s.Md.GetBlobBytes(ar.HashValue)));
    }

    private TypeReferenceHandle FrameworkType(EntityHandle scope, string key, string ns, string name)
    {
        if (!_frameworkTypes.TryGetValue(key, out var h))
            _frameworkTypes[key] = h = _mb.AddTypeReference(scope, _mb.GetOrAddString(ns), _mb.GetOrAddString(name));
        return h;
    }

    private static TypeDefinitionHandle Def(Source s, TypeDefinitionHandle h) => MetadataTokens.TypeDefinitionHandle(s.TypeDefs + MetadataTokens.GetRowNumber(h));

    private EntityHandle Map(Source s, EntityHandle h)
    {
        if (h.IsNil)
            return h;
        int row = MetadataTokens.GetRowNumber(h);
        return h.Kind switch
        {
            HandleKind.TypeReference => MapTypeRef(s, (TypeReferenceHandle)h),
            HandleKind.TypeDefinition => MetadataTokens.TypeDefinitionHandle(s.TypeDefs + row),
            HandleKind.FieldDefinition => MetadataTokens.FieldDefinitionHandle(s.Fields + row),
            HandleKind.MethodDefinition => MetadataTokens.MethodDefinitionHandle(s.Methods + row),
            HandleKind.Parameter => MetadataTokens.ParameterHandle(s.Params + row),
            HandleKind.MemberReference => MetadataTokens.MemberReferenceHandle(s.MemberRefs + row),
            HandleKind.MethodSpecification => MetadataTokens.MethodSpecificationHandle(s.MethodSpecs + row),
            HandleKind.TypeSpecification => MetadataTokens.TypeSpecificationHandle(s.TypeSpecs + row),
            HandleKind.StandaloneSignature => MetadataTokens.StandaloneSignatureHandle(s.Sigs + row),
            HandleKind.PropertyDefinition => MetadataTokens.PropertyDefinitionHandle(s.Properties + row),
            HandleKind.EventDefinition => MetadataTokens.EventDefinitionHandle(s.Events + row),
            HandleKind.ModuleReference => MetadataTokens.ModuleReferenceHandle(s.ModuleRefs + row),
            HandleKind.GenericParameter => s.GenericParams[row],
            _ => throw new NotSupportedException($"assemblies: a token of kind {h.Kind} in {s.Name}"),
        };
    }

    // ============================================================= signatures

    /// <summary>A signature blob with its type tokens moved (ECMA-335 II.23.2).</summary>
    private BlobHandle Sig(Source s, BlobHandle h)
    {
        var r = s.Md.GetBlobReader(h);
        var b = new BlobBuilder();
        byte head = r.ReadByte();
        b.WriteByte(head);
        switch (head & 0x0F)
        {
            case 0x06:                              // field
                Type(s, ref r, b);
                break;
            case 0x07:                              // locals
            case 0x0A:                              // generic method arguments
                {
                    int n = Number(ref r, b);
                    for (int i = 0; i < n; i++)
                        Type(s, ref r, b);
                    break;
                }
            default:                                // method, property
                MethodRest(s, head, ref r, b);
                break;
        }
        return _mb.GetOrAddBlob(b);
    }

    private BlobHandle TypeSpec(Source s, BlobHandle h)
    {
        var r = s.Md.GetBlobReader(h);
        var b = new BlobBuilder();
        Type(s, ref r, b);
        return _mb.GetOrAddBlob(b);
    }

    private static int Number(ref BlobReader r, BlobBuilder b)
    {
        int n = r.ReadCompressedInteger();
        b.WriteCompressedInteger(n);
        return n;
    }

    private void MethodRest(Source s, byte head, ref BlobReader r, BlobBuilder b)
    {
        if ((head & 0x10) != 0)
            Number(ref r, b);
        int n = Number(ref r, b);
        for (int i = 0; i <= n; i++)                // the return type, the parameters
            Type(s, ref r, b);
    }

    private void Token(Source s, ref BlobReader r, BlobBuilder b)
    {
        b.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(Map(s, r.ReadTypeHandle())));
    }

    private void Type(Source s, ref BlobReader r, BlobBuilder b)
    {
        while (true)
        {
            byte c = r.ReadByte();
            b.WriteByte(c);
            switch (c)
            {
                case 0x1F:                          // modreq / modopt, then the type
                case 0x20:
                    Token(s, ref r, b);
                    continue;
                case 0x0F:                          // pointer, byref, array, pinned, `...`
                case 0x10:
                case 0x1D:
                case 0x45:
                case 0x41:
                    continue;
                case 0x11:                          // a struct, a class
                case 0x12:
                    Token(s, ref r, b);
                    return;
                case 0x13:                          // !n, !!n
                case 0x1E:
                    Number(ref r, b);
                    return;
                case 0x14:                          // array with a shape
                    {
                        Type(s, ref r, b);
                        Number(ref r, b);
                        int sizes = Number(ref r, b);
                        for (int i = 0; i < sizes; i++)
                            Number(ref r, b);
                        int low = Number(ref r, b);
                        for (int i = 0; i < low; i++)
                            b.WriteCompressedSignedInteger(r.ReadCompressedSignedInteger());
                        return;
                    }
                case 0x15:                          // an instantiation
                    {
                        b.WriteByte(r.ReadByte());
                        Token(s, ref r, b);
                        int n = Number(ref r, b);
                        for (int i = 0; i < n; i++)
                            Type(s, ref r, b);
                        return;
                    }
                case 0x1B:                          // a function pointer
                    {
                        byte head = r.ReadByte();
                        b.WriteByte(head);
                        MethodRest(s, head, ref r, b);
                        return;
                    }
                default:
                    return;                         // a primitive
            }
        }
    }

    // ================================================================= writing

    private byte[] Write()
    {
        // every row number first
        int types = 0, fields = 0, methods = 0, ps = 0, memberRefs = 0, methodSpecs = 0, typeSpecs = 0, sigs = 0, props = 0, events = 0, moduleRefs = 0;
        foreach (var s in _sources)
        {
            var md = s.Md;
            s.TypeDefs = types;
            s.Fields = fields;
            s.Methods = methods;
            s.Params = ps;
            s.MemberRefs = memberRefs;
            s.MethodSpecs = methodSpecs;
            s.TypeSpecs = typeSpecs;
            s.Sigs = sigs;
            s.Properties = props;
            s.Events = events;
            s.ModuleRefs = moduleRefs;
            types += md.GetTableRowCount(TableIndex.TypeDef);
            fields += md.GetTableRowCount(TableIndex.Field);
            methods += md.GetTableRowCount(TableIndex.MethodDef);
            ps += md.GetTableRowCount(TableIndex.Param);
            memberRefs += md.GetTableRowCount(TableIndex.MemberRef);
            methodSpecs += md.GetTableRowCount(TableIndex.MethodSpec);
            typeSpecs += md.GetTableRowCount(TableIndex.TypeSpec);
            sigs += md.GetTableRowCount(TableIndex.StandAloneSig);
            props += md.GetTableRowCount(TableIndex.Property);
            events += md.GetTableRowCount(TableIndex.Event);
            moduleRefs += md.GetTableRowCount(TableIndex.ModuleRef);
            s.TypeRefs = new EntityHandle[md.GetTableRowCount(TableIndex.TypeRef) + 1];
        }

        var unit = _sources[0].Md;
        var mod = unit.GetModuleDefinition();
        _mb.AddModule(mod.Generation, _mb.GetOrAddString(unit.GetString(mod.Name)), _mb.GetOrAddGuid(unit.GetGuid(mod.Mvid)), default, default);
        var a = unit.GetAssemblyDefinition();
        _mb.AddAssembly(_mb.GetOrAddString(unit.GetString(a.Name)), a.Version, _mb.GetOrAddString(unit.GetString(a.Culture)),
            _mb.GetOrAddBlob(unit.GetBlobBytes(a.PublicKey)), a.Flags, a.HashAlgorithm);
        foreach (var s in _sources)
        {
            foreach (var trh in s.Md.TypeReferences)
                MapTypeRef(s, trh);
            for (int i = 1; i <= s.Md.GetTableRowCount(TableIndex.ModuleRef); i++)
                _mb.AddModuleReference(_mb.GetOrAddString(s.Md.GetString(s.Md.GetModuleReference(MetadataTokens.ModuleReferenceHandle(i)).Name)));
        }
        GenericParameters();

        var il = new BlobBuilder();
        var bodies = new MethodBodyStreamEncoder(il);
        var data = new BlobBuilder();
        foreach (var s in _sources)
        {
            var md = s.Md;
            foreach (var h in md.MemberReferences)
            {
                var mr = md.GetMemberReference(h);
                _mb.AddMemberReference(Map(s, mr.Parent), _mb.GetOrAddString(md.GetString(mr.Name)), Sig(s, mr.Signature));
            }
            for (int i = 1; i <= md.GetTableRowCount(TableIndex.TypeSpec); i++)
                _mb.AddTypeSpecification(TypeSpec(s, md.GetTypeSpecification(MetadataTokens.TypeSpecificationHandle(i)).Signature));
            for (int i = 1; i <= md.GetTableRowCount(TableIndex.MethodSpec); i++)
            {
                var ms = md.GetMethodSpecification(MetadataTokens.MethodSpecificationHandle(i));
                _mb.AddMethodSpecification(Map(s, ms.Method), Sig(s, ms.Signature));
            }
            for (int i = 1; i <= md.GetTableRowCount(TableIndex.StandAloneSig); i++)
                _mb.AddStandaloneSignature(Sig(s, md.GetStandaloneSignature(MetadataTokens.StandaloneSignatureHandle(i)).Signature));
            foreach (var h in md.FieldDefinitions)
            {
                var f = md.GetFieldDefinition(h);
                _mb.AddFieldDefinition(f.Attributes, _mb.GetOrAddString(md.GetString(f.Name)), Sig(s, f.Signature));
            }
            foreach (var h in md.MethodDefinitions)
            {
                var m = md.GetMethodDefinition(h);
                _mb.AddMethodDefinition(m.Attributes, m.ImplAttributes, _mb.GetOrAddString(md.GetString(m.Name)), Sig(s, m.Signature),
                    m.RelativeVirtualAddress == 0 ? -1 : Body(s, h, m.RelativeVirtualAddress, bodies),
                    MetadataTokens.ParameterHandle(s.Params + FirstParam(md, h)));
            }
            for (int i = 1; i <= md.GetTableRowCount(TableIndex.Param); i++)
            {
                var p = md.GetParameter(MetadataTokens.ParameterHandle(i));
                _mb.AddParameter(p.Attributes, _mb.GetOrAddString(md.GetString(p.Name)), p.SequenceNumber);
            }
        }
        TypeRows();
        TypeTables(data);
        Attributes();

        var peb = new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(_mb), il, mappedFieldData: data,
            flags: CorFlags.ILOnly, deterministicIdProvider: _ => new BlobContentId(Guid.Empty, 0x4D313241));
        var image = new BlobBuilder();
        peb.Serialize(image);
        return image.ToArray();
    }

    // the Param row a method's list starts at: the next method's when it has none
    private static int FirstParam(MetadataReader md, MethodDefinitionHandle h)
    {
        for (int row = MetadataTokens.GetRowNumber(h); row <= md.GetTableRowCount(TableIndex.MethodDef); row++)
            foreach (var p in md.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(row)).GetParameters())
                return MetadataTokens.GetRowNumber(p);
        return md.GetTableRowCount(TableIndex.Param) + 1;
    }

    // the table is sorted by owner (type 0 / method 1 in the low bit)
    private void GenericParameters()
    {
        var all = new List<(int Key, Source S, GenericParameterHandle H)>();
        foreach (var s in _sources)
        {
            int n = s.Md.GetTableRowCount(TableIndex.GenericParam);
            s.GenericParams = new GenericParameterHandle[n + 1];
            for (int i = 1; i <= n; i++)
            {
                var h = MetadataTokens.GenericParameterHandle(i);
                all.Add((CodedIndex.TypeOrMethodDef(Map(s, s.Md.GetGenericParameter(h).Parent)), s, h));
            }
        }
        var sorted = all.OrderBy(x => x.Key).ThenBy(x => MetadataTokens.GetRowNumber(x.H)).ToList();
        foreach (var (_, s, h) in sorted)
        {
            var g = s.Md.GetGenericParameter(h);
            s.GenericParams[MetadataTokens.GetRowNumber(h)] = _mb.AddGenericParameter(Map(s, g.Parent), g.Attributes, _mb.GetOrAddString(s.Md.GetString(g.Name)), g.Index);
        }
        foreach (var (_, s, h) in sorted)
            foreach (var ch in s.Md.GetGenericParameter(h).GetConstraints())
                _mb.AddGenericParameterConstraint(s.GenericParams[MetadataTokens.GetRowNumber(h)], Map(s, s.Md.GetGenericParameterConstraint(ch).Type));
    }

    private void TypeRows()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in _sources)
        {
            var md = s.Md;
            foreach (var h in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(h);
                string name = md.GetString(td.Name);
                if (!td.IsNested && !seen.Add(DefName(md, h)))
                {
                    if (name == "<Module>" && td.GetMethods().Count + td.GetFields().Count > 0)
                        throw new NotSupportedException($"assemblies: {s.Name} has a module initializer (or global members)");
                    int tick = name.IndexOf('`');
                    name = (tick < 0 ? name : name.Substring(0, tick)) + "<" + s.Name + ">" + (tick < 0 ? "" : name.Substring(tick));
                }
                _mb.AddTypeDefinition(td.Attributes, _mb.GetOrAddString(md.GetString(td.Namespace)), _mb.GetOrAddString(name), Map(s, td.BaseType),
                    MetadataTokens.FieldDefinitionHandle(s.Fields + FirstField(md, h)), MetadataTokens.MethodDefinitionHandle(s.Methods + FirstMethod(md, h)));
            }
        }
    }

    private static int FirstField(MetadataReader md, TypeDefinitionHandle h)
    {
        for (int row = MetadataTokens.GetRowNumber(h); row <= md.GetTableRowCount(TableIndex.TypeDef); row++)
            foreach (var f in md.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(row)).GetFields())
                return MetadataTokens.GetRowNumber(f);
        return md.GetTableRowCount(TableIndex.Field) + 1;
    }

    private static int FirstMethod(MetadataReader md, TypeDefinitionHandle h)
    {
        for (int row = MetadataTokens.GetRowNumber(h); row <= md.GetTableRowCount(TableIndex.TypeDef); row++)
            foreach (var m in md.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(row)).GetMethods())
                return MetadataTokens.GetRowNumber(m);
        return md.GetTableRowCount(TableIndex.MethodDef) + 1;
    }

    private void TypeTables(BlobBuilder data)
    {
        foreach (var s in _sources)
        {
            var md = s.Md;
            foreach (var h in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(h);
                var own = Def(s, h);
                var layout = td.GetLayout();
                if (!layout.IsDefault)
                    _mb.AddTypeLayout(own, (ushort)layout.PackingSize, (uint)layout.Size);
                foreach (var ih in td.GetInterfaceImplementations())
                    _mb.AddInterfaceImplementation(own, Map(s, md.GetInterfaceImplementation(ih).Interface));
                foreach (var mh in td.GetMethodImplementations())
                {
                    var mi = md.GetMethodImplementation(mh);
                    _mb.AddMethodImplementation(own, Map(s, mi.MethodBody), Map(s, mi.MethodDeclaration));
                }
                if (td.IsNested)
                    _mb.AddNestedType(own, Def(s, td.GetDeclaringType()));
                var props = td.GetProperties();
                if (props.Count > 0)
                    _mb.AddPropertyMap(own, (PropertyDefinitionHandle)Map(s, props.First()));
                var events = td.GetEvents();
                if (events.Count > 0)
                    _mb.AddEventMap(own, (EventDefinitionHandle)Map(s, events.First()));
            }
            foreach (var h in md.FieldDefinitions)
            {
                var f = md.GetFieldDefinition(h);
                var own = (FieldDefinitionHandle)Map(s, h);
                if (f.GetOffset() >= 0)
                    _mb.AddFieldLayout(own, f.GetOffset());
                if (!f.GetDefaultValue().IsNil)
                    _mb.AddConstant(own, Constant(md, f.GetDefaultValue()));
                int rva = f.GetRelativeVirtualAddress();
                if (rva != 0)
                {
                    data.Align(8);
                    int at = data.Count;
                    data.WriteBytes(s.Pe.GetSectionData(rva).GetContent(0, DataSize(s, f)));
                    _mb.AddFieldRelativeVirtualAddress(own, at);
                }
            }
            foreach (var h in md.MethodDefinitions)
            {
                var m = md.GetMethodDefinition(h);
                foreach (var ph in m.GetParameters())
                    if (!md.GetParameter(ph).GetDefaultValue().IsNil)
                        _mb.AddConstant((ParameterHandle)Map(s, ph), Constant(md, md.GetParameter(ph).GetDefaultValue()));
                if ((m.Attributes & MethodAttributes.PinvokeImpl) != 0)
                {
                    var im = m.GetImport();
                    _mb.AddMethodImport((MethodDefinitionHandle)Map(s, h), im.Attributes, _mb.GetOrAddString(md.GetString(im.Name)), (ModuleReferenceHandle)Map(s, im.Module));
                }
            }
            foreach (var h in md.PropertyDefinitions)
            {
                var p = md.GetPropertyDefinition(h);
                var own = _mb.AddProperty(p.Attributes, _mb.GetOrAddString(md.GetString(p.Name)), Sig(s, p.Signature));
                var acc = p.GetAccessors();
                if (!acc.Getter.IsNil)
                    _mb.AddMethodSemantics(own, MethodSemanticsAttributes.Getter, (MethodDefinitionHandle)Map(s, acc.Getter));
                if (!acc.Setter.IsNil)
                    _mb.AddMethodSemantics(own, MethodSemanticsAttributes.Setter, (MethodDefinitionHandle)Map(s, acc.Setter));
            }
            foreach (var h in md.EventDefinitions)
            {
                var e = md.GetEventDefinition(h);
                var own = _mb.AddEvent(e.Attributes, _mb.GetOrAddString(md.GetString(e.Name)), Map(s, e.Type));
                var acc = e.GetAccessors();
                if (!acc.Adder.IsNil)
                    _mb.AddMethodSemantics(own, MethodSemanticsAttributes.Adder, (MethodDefinitionHandle)Map(s, acc.Adder));
                if (!acc.Remover.IsNil)
                    _mb.AddMethodSemantics(own, MethodSemanticsAttributes.Remover, (MethodDefinitionHandle)Map(s, acc.Remover));
            }
        }
    }

    // on types, members, parameters: what the compiler and reflection read
    private void Attributes()
    {
        foreach (var s in _sources)
            foreach (var h in s.Md.CustomAttributes)
            {
                var ca = s.Md.GetCustomAttribute(h);
                if (ca.Parent.Kind is HandleKind.TypeDefinition or HandleKind.FieldDefinition or HandleKind.MethodDefinition or HandleKind.Parameter
                    or HandleKind.PropertyDefinition or HandleKind.EventDefinition or HandleKind.GenericParameter)
                    _mb.AddCustomAttribute(Map(s, ca.Parent), Map(s, ca.Constructor), _mb.GetOrAddBlob(s.Md.GetBlobBytes(ca.Value)));
            }
    }

    private static object? Constant(MetadataReader md, ConstantHandle h)
    {
        var c = md.GetConstant(h);
        var r = md.GetBlobReader(c.Value);
        return c.TypeCode == ConstantTypeCode.NullReference ? null : r.ReadConstant(c.TypeCode);
    }

    private int DataSize(Source s, FieldDefinition f)
    {
        var r = s.Md.GetBlobReader(f.Signature);
        r.ReadByte();
        byte c = r.ReadByte();
        switch (c)
        {
            case 0x02: case 0x04: case 0x05: return 1;
            case 0x03: case 0x06: case 0x07: return 2;
            case 0x08: case 0x09: case 0x0C: return 4;
            case 0x0A: case 0x0B: case 0x0D: return 8;
            case 0x11 when r.ReadTypeHandle() is { Kind: HandleKind.TypeDefinition } t:
                return s.Md.GetTypeDefinition((TypeDefinitionHandle)t).GetLayout().Size;
        }
        throw new NotSupportedException($"assemblies: {s.Name}: a data field of an unknown size");
    }

    // ================================================================= bodies

    private int Body(Source s, MethodDefinitionHandle h, int rva, MethodBodyStreamEncoder bodies)
    {
        var body = s.Pe.GetMethodBody(rva);
        byte[] il = body.GetILBytes()!;
        Move(s, h, il);
        var regions = body.ExceptionRegions;
        var enc = bodies.AddMethodBody(il.Length, body.MaxStack, regions.Length, hasSmallExceptionRegions: false,
            body.LocalSignature.IsNil ? default : (StandaloneSignatureHandle)Map(s, body.LocalSignature),
            body.LocalVariablesInitialized ? MethodBodyAttributes.InitLocals : MethodBodyAttributes.None, hasDynamicStackAllocation: true);
        new BlobWriter(enc.Instructions).WriteBytes(il);
        foreach (var r in regions)
            enc.ExceptionRegions.Add(r.Kind, r.TryOffset, r.TryLength, r.HandlerOffset, r.HandlerLength,
                r.Kind == ExceptionRegionKind.Catch ? Map(s, r.CatchType) : default, r.Kind == ExceptionRegionKind.Filter ? r.FilterOffset : 0);
        return enc.Offset;
    }

    // every token of the code, in place: instruction sizes stay
    private void Move(Source s, MethodDefinitionHandle h, byte[] il)
    {
        for (int pos = 0; pos < il.Length;)
        {
            byte b = il[pos++];
            OpCode op = b == 0xFE && pos < il.Length ? TwoByte[il[pos++]] : OneByte[b];
            if (op.Size == 0)
                throw new NotSupportedException($"assemblies: unknown IL opcode 0x{b:X2} in {s.Name}, {s.Md.GetString(s.Md.GetMethodDefinition(h).Name)}");
            switch (op.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    pos += 1;
                    break;
                case OperandType.InlineVar:
                    pos += 2;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    pos += 8;
                    break;
                case OperandType.InlineSwitch:
                    pos += 4 + 4 * BitConverter.ToInt32(il, pos);
                    break;
                case OperandType.InlineString:
                    {
                        var text = s.Md.GetUserString((UserStringHandle)MetadataTokens.Handle(BitConverter.ToInt32(il, pos)));
                        BitConverter.TryWriteBytes(il.AsSpan(pos), MetadataTokens.GetToken(_mb.GetOrAddUserString(text)));
                        pos += 4;
                        break;
                    }
                case OperandType.InlineMethod:
                case OperandType.InlineField:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                case OperandType.InlineSig:
                    BitConverter.TryWriteBytes(il.AsSpan(pos), MetadataTokens.GetToken(Map(s, MetadataTokens.EntityHandle(BitConverter.ToInt32(il, pos)))));
                    pos += 4;
                    break;
                default:
                    pos += 4;
                    break;
            }
        }
    }
}
