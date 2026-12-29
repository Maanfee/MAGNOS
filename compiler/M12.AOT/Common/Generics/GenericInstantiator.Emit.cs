using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace M12.AOT.Generics;

/// <summary>
/// The writing half of the instantiator: the closed model (types, fields,
/// methods - every row number fixed before anything is written) becomes a new
/// metadata image + IL stream + field-data section, serialized as a PE the
/// compiler reads exactly like Roslyn's output. Rows the compiler never reads
/// (custom attributes, properties, events, constants) are not carried over.
/// AssemblyRefs, ModuleRefs and TypeRefs are copied row for row, so a TypeRef
/// handle means the same type in both images.
/// </summary>
internal sealed partial class GenericInstantiator
{
    private MetadataBuilder? _mb;
    private readonly Dictionary<string, EntityHandle> _typeSpecs = new();
    private readonly Dictionary<string, MemberReferenceHandle> _memberRefs = new();
    private readonly Dictionary<string, MethodSpecificationHandle> _methodSpecs = new();
    private readonly Dictionary<byte, EntityHandle> _primRefs = new();

    private byte[] Emit()
    {
        _emitting = true;
        var mb = _mb = new MetadataBuilder();
        var ilStream = new BlobBuilder();
        var bodies = new MethodBodyStreamEncoder(ilStream);
        var fieldData = new BlobBuilder();

        var mod = _md.GetModuleDefinition();
        mb.AddModule(mod.Generation, mb.GetOrAddString(_md.GetString(mod.Name)), mb.GetOrAddGuid(_md.GetGuid(mod.Mvid)), default, default);
        if (_md.IsAssembly)
        {
            var a = _md.GetAssemblyDefinition();
            mb.AddAssembly(mb.GetOrAddString(_md.GetString(a.Name)), a.Version, mb.GetOrAddString(_md.GetString(a.Culture)),
                mb.GetOrAddBlob(_md.GetBlobBytes(a.PublicKey)), a.Flags, a.HashAlgorithm);
        }
        foreach (var arh in _md.AssemblyReferences)
        {
            var ar = _md.GetAssemblyReference(arh);
            mb.AddAssemblyReference(mb.GetOrAddString(_md.GetString(ar.Name)), ar.Version, mb.GetOrAddString(_md.GetString(ar.Culture)),
                mb.GetOrAddBlob(_md.GetBlobBytes(ar.PublicKeyOrToken)), ar.Flags, mb.GetOrAddBlob(_md.GetBlobBytes(ar.HashValue)));
        }
        int moduleRefs = _md.GetTableRowCount(TableIndex.ModuleRef);
        for (int i = 1; i <= moduleRefs; i++)
            mb.AddModuleReference(mb.GetOrAddString(_md.GetString(_md.GetModuleReference(MetadataTokens.ModuleReferenceHandle(i)).Name)));
        foreach (var trh in _md.TypeReferences)
        {
            var tr = _md.GetTypeReference(trh);
            mb.AddTypeReference(tr.ResolutionScope, mb.GetOrAddString(_md.GetString(tr.Namespace)), mb.GetOrAddString(_md.GetString(tr.Name)));
        }

        // every row number, before any signature or body refers to one
        int fieldRow = 1, methodRow = 1, paramRow = 1;
        for (int i = 0; i < _types.Count; i++)
        {
            var t = _types[i];
            t.Out = MetadataTokens.TypeDefinitionHandle(i + 1);
            t.FirstField = fieldRow;
            foreach (var f in t.Fields)
                f.Out = MetadataTokens.FieldDefinitionHandle(fieldRow++);
            t.FirstMethod = methodRow;
            foreach (var m in t.Methods)
            {
                m.Out = MetadataTokens.MethodDefinitionHandle(methodRow++);
                m.FirstParam = paramRow;
                if (m.Synthetic == Synth.None)
                    paramRow += _md.GetMethodDefinition(m.Def).GetParameters().Count;
            }
        }

        foreach (var t in _types)
            foreach (var m in t.Methods)
                m.BodyOffset = EmitBody(m, bodies);

        foreach (var t in _types)
        {
            var ctx = CtxOf(t);
            foreach (var f in t.Fields)
            {
                var fd = _md.GetFieldDefinition(f.Def);
                var b = new BlobBuilder();
                b.WriteByte(0x06);
                EncType(b, Subst(FieldSig(fd.Signature), ctx));
                mb.AddFieldDefinition(fd.Attributes, mb.GetOrAddString(_md.GetString(fd.Name)), mb.GetOrAddBlob(b));
                KeepAttribute(fd.GetCustomAttributes(), "System", "ThreadStaticAttribute", f.Out);
            }
        }
        foreach (var t in _types)
        {
            foreach (var m in t.Methods)
            {
                if (m.Synthetic != Synth.None)
                {
                    var sb = new BlobBuilder();
                    if (m.Synthetic is Synth.StructEquals or Synth.StructHash)
                    {
                        bool eq = m.Synthetic == Synth.StructEquals;
                        sb.WriteByte(0x20);             // instance
                        sb.WriteCompressedInteger(eq ? 1 : 0);
                        sb.WriteByte(eq ? (byte)0x02 : (byte)0x08);
                        if (eq)
                            sb.WriteByte(0x1C);
                        mb.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig, MethodImplAttributes.IL,
                            mb.GetOrAddString(m.Name), mb.GetOrAddBlob(sb), m.BodyOffset, MetadataTokens.ParameterHandle(m.FirstParam));
                        continue;
                    }
                    sb.WriteByte(0x00);                 // static, default calling convention
                    sb.WriteCompressedInteger(0);
                    EncType(sb, m.SynthType!);
                    mb.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, MethodImplAttributes.IL,
                        mb.GetOrAddString(m.Name), mb.GetOrAddBlob(sb), m.BodyOffset, MetadataTokens.ParameterHandle(m.FirstParam));
                    continue;
                }
                var md = _md.GetMethodDefinition(m.Def);
                var ctx = CtxOf(m);
                var sig = TypeSigOps.SubstSig(MethodSig(md.Signature), ctx.TypeArgs, ctx.MethodArgs);
                var b = new BlobBuilder();
                EncMethodSig(b, sig, stripGeneric: true);
                mb.AddMethodDefinition(md.Attributes, md.ImplAttributes, mb.GetOrAddString(m.Name), mb.GetOrAddBlob(b),
                    m.BodyOffset, MetadataTokens.ParameterHandle(m.FirstParam));
                KeepMachineMethod(md.GetCustomAttributes(), m.Out);
                KeepAttribute(md.GetCustomAttributes(), Intrinsics.UnmanagedEntry.Namespace, Intrinsics.UnmanagedEntry.Name, m.Out);
                foreach (var ph in md.GetParameters())
                {
                    var p = _md.GetParameter(ph);
                    mb.AddParameter(p.Attributes, mb.GetOrAddString(_md.GetString(p.Name)), p.SequenceNumber);
                }
            }
        }
        foreach (var t in _types)
        {
            EntityHandle baseHandle = t.Base != null ? TypeToken(t.Base) : default;
            mb.AddTypeDefinition(t.Attributes, mb.GetOrAddString(t.Namespace), mb.GetOrAddString(t.Name), baseHandle,
                MetadataTokens.FieldDefinitionHandle(t.FirstField), MetadataTokens.MethodDefinitionHandle(t.FirstMethod));
            if (!t.Def.IsNil)
                KeepAttribute(_md.GetTypeDefinition(t.Def).GetCustomAttributes(), "System", "FlagsAttribute", t.Out);
        }

        // closed types of a definition with a variant type parameter (`out T`
        // / `in T`, ECMA II.9.11): definition, variance per parameter and the
        // arguments as tokens of the new image - TypeDescriptors fills an
        // IProduce<Animal> slot of a class that implements IProduce<Dog>
        // (C# roadmap 2.4)
        foreach (var t in _types)
        {
            if (!t.IsClosed || t.Def.IsNil)
                continue;
            var gps = _md.GetTypeDefinition(t.Def).GetGenericParameters();
            var variance = new byte[gps.Count];
            bool any = false;
            for (int k = 0; k < gps.Count; k++)
            {
                variance[k] = (byte)(_md.GetGenericParameter(gps[k]).Attributes & GenericParameterAttributes.VarianceMask);
                any |= variance[k] != 0;
            }
            if (any)
                LastVariance[MetadataTokens.GetToken(t.Out)] =
                    (MetadataTokens.GetToken(t.Def), variance, t.Args.Select(a => MetadataTokens.GetToken(TypeToken(a))).ToArray());
            // every closed type's arguments (Type.GetGenericArguments, 2.7)
            LastClosedArgs[MetadataTokens.GetToken(t.Out)] = t.Args.Select(a => MetadataTokens.GetToken(TypeToken(a))).ToArray();
        }
        PublishReflection();

        // auxiliary tables, each added in parent-row order (= sorted)
        foreach (var t in _types)
        {
            if (t.Def.IsNil)
                continue;
            var td = _md.GetTypeDefinition(t.Def);
            var layout = td.GetLayout();
            if (!layout.IsDefault)
                mb.AddTypeLayout(t.Out, (ushort)layout.PackingSize, (uint)layout.Size);
        }
        foreach (var t in _types)
            foreach (var it in t.Interfaces)
                mb.AddInterfaceImplementation(t.Out, TypeToken(it));
        foreach (var t in _types)
        {
            if (t.Def.IsNil)
                continue;
            foreach (var mih in _md.GetTypeDefinition(t.Def).GetMethodImplementations())
            {
                var mi = _md.GetMethodImplementation(mih);
                if (mi.MethodBody.Kind != HandleKind.MethodDefinition || !t.MethodOf.TryGetValue((MethodDefinitionHandle)mi.MethodBody, out var bodyM))
                    continue;
                var decl = MethodHandleOf(ResolveMethod(MetadataTokens.GetToken(mi.MethodDeclaration), CtxOf(t)));
                mb.AddMethodImplementation(t.Out, bodyM.Out, decl);
            }
        }
        foreach (var t in _types)
        {
            if (t.Enclosing != null)
                mb.AddNestedType(t.Out, t.Enclosing.Out);
        }
        foreach (var t in _types)
        {
            foreach (var f in t.Fields)
            {
                var fd = _md.GetFieldDefinition(f.Def);
                int off = fd.GetOffset();
                if (off >= 0)
                    mb.AddFieldLayout(f.Out, off);
                int rva = fd.GetRelativeVirtualAddress();
                if (rva != 0)
                {
                    int size = FieldDataSize(f);
                    fieldData.Align(8);
                    int at = fieldData.Count;
                    fieldData.WriteBytes(_pe.GetSectionData(rva).GetContent(0, size));
                    mb.AddFieldRelativeVirtualAddress(f.Out, at);
                }
            }
        }

        // the values of const fields (FieldInfo.GetValue / GetRawConstantValue
        // of a literal, reflection 2.7) - in field-row order = by parent
        foreach (var t in _types)
            foreach (var f in t.Fields)
            {
                var ch = _md.GetFieldDefinition(f.Def).GetDefaultValue();
                if (!ch.IsNil)
                    mb.AddConstant(f.Out, ConstantValue(ch));
            }

        // properties (Type.GetProperties, reflection 2.7): one PropertyMap row
        // per type in type order, the type's properties contiguous, their
        // accessors (MethodSemantics) by property row. A closed type's
        // property signature is substituted like its methods'.
        int propRow = 1;
        foreach (var t in _types)
        {
            if (t.Def.IsNil)
                continue;
            var props = _md.GetTypeDefinition(t.Def).GetProperties();
            if (props.Count == 0)
                continue;
            int first = propRow;
            var ctx = CtxOf(t);
            foreach (var ph in props)
            {
                var pd = _md.GetPropertyDefinition(ph);
                var sig = TypeSigOps.SubstSig(MethodSig(pd.Signature), ctx.TypeArgs, ctx.MethodArgs);
                var b = new BlobBuilder();
                EncMethodSig(b, sig, stripGeneric: false);
                var outProp = mb.AddProperty(pd.Attributes, mb.GetOrAddString(_md.GetString(pd.Name)), mb.GetOrAddBlob(b));
                propRow++;
                if (_factories.TryGetValue(MetadataTokens.GetToken(ph), out var pf))
                    LastAttributeFactories[MetadataTokens.GetToken(outProp)] = MetadataTokens.GetToken(pf.Out);
                var acc = pd.GetAccessors();
                if (!acc.Getter.IsNil && t.MethodOf.TryGetValue(acc.Getter, out var gm))
                    mb.AddMethodSemantics(outProp, MethodSemanticsAttributes.Getter, gm.Out);
                if (!acc.Setter.IsNil && t.MethodOf.TryGetValue(acc.Setter, out var sm))
                    mb.AddMethodSemantics(outProp, MethodSemanticsAttributes.Setter, sm.Out);
            }
            mb.AddPropertyMap(t.Out, MetadataTokens.PropertyDefinitionHandle(first));
        }

        var root = new MetadataRootBuilder(mb);
        var peb = new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), root, ilStream, mappedFieldData: fieldData,
            flags: CorFlags.ILOnly, deterministicIdProvider: _ => new BlobContentId(Guid.Empty, 0x4D313247));
        var image = new BlobBuilder();
        peb.Serialize(image);
        return image.ToArray();
    }

    // The bytes an RVA field's initializer has: its type's class-layout size
    // (`__StaticArrayInitTypeSize=N`) or the size of a primitive.
    private int FieldDataSize(OField f)
    {
        var t = FieldSig(_md.GetFieldDefinition(f.Def).Signature);
        if (t is TNamed { Handle.Kind: HandleKind.TypeDefinition } n)
            return _md.GetTypeDefinition((TypeDefinitionHandle)n.Handle).GetLayout().Size;
        if (t is TPrim p)
        {
            return p.Code switch
            {
                0x02 or 0x04 or 0x05 => 1,
                0x03 or 0x06 or 0x07 => 2,
                0x08 or 0x09 or 0x0C => 4,
                0x0A or 0x0B or 0x0D or 0x18 or 0x19 => 8,
                _ => throw new NotSupportedException("generic: RVA field of an unknown size"),
            };
        }
        throw new NotSupportedException("generic: RVA field of an unknown size");
    }

    private int EmitBody(OMethod m, MethodBodyStreamEncoder bodies)
    {
        if (m.Synthetic == Synth.CreateInstance)
            return EmitCreateInstance(m, bodies);
        if (m.Synthetic is Synth.StructEquals or Synth.StructHash)
            return EmitStructEquality(m, bodies);
        if (m.Synthetic == Synth.Attributes)
            return EmitAttributes(m, bodies);
        var md = _md.GetMethodDefinition(m.Def);
        if (md.RelativeVirtualAddress == 0)
            return -1;
        var ctx = CtxOf(m);
        var body = _pe.GetMethodBody(md.RelativeVirtualAddress);
        var il = body.GetILBytes()!;
        var outIl = (byte[])il.Clone();
        WalkIL(il, ctx, outIl, m);
        StandaloneSignatureHandle locals = default;
        if (!body.LocalSignature.IsNil)
        {
            var ls = Locals(body.LocalSignature);
            var b = new BlobBuilder();
            b.WriteByte(0x07);
            b.WriteCompressedInteger(ls.Length);
            foreach (var l in ls)
                EncType(b, Subst(l, ctx));
            locals = _mb!.AddStandaloneSignature(_mb.GetOrAddBlob(b));
        }
        var regions = body.ExceptionRegions;
        var enc = bodies.AddMethodBody(outIl.Length, body.MaxStack, regions.Length, hasSmallExceptionRegions: false, locals,
            body.LocalVariablesInitialized ? MethodBodyAttributes.InitLocals : MethodBodyAttributes.None, hasDynamicStackAllocation: true);
        new BlobWriter(enc.Instructions).WriteBytes(outIl);
        foreach (var r in regions)
        {
            EntityHandle catchType = r.Kind == ExceptionRegionKind.Catch ? TypeToken(Subst(TypeOfHandle(r.CatchType), ctx)) : default;
            enc.ExceptionRegions.Add(r.Kind, r.TryOffset, r.TryLength, r.HandlerOffset, r.HandlerLength, catchType,
                r.Kind == ExceptionRegionKind.Filter ? r.FilterOffset : 0);
        }
        return enc.Offset;
    }

    private int EmitCreateInstance(OMethod m, MethodBodyStreamEncoder bodies)
    {
        var t = m.SynthType!;
        var code = new BlobBuilder();
        var ie = new InstructionEncoder(code);
        StandaloneSignatureHandle locals = default;
        if (IsValueType(t))
        {
            var ls = new BlobBuilder();
            ls.WriteByte(0x07);
            ls.WriteCompressedInteger(1);
            EncType(ls, t);
            locals = _mb!.AddStandaloneSignature(_mb.GetOrAddBlob(ls));
            ie.LoadLocalAddress(0);
            ie.OpCode(ILOpCode.Initobj);
            ie.Token(TypeToken(t));
            var sctor = DefaultCtorOf(t);
            if (sctor != null)
            {
                ie.LoadLocalAddress(0);
                ie.Call(sctor.Out);
            }
            ie.LoadLocal(0);
        }
        else if (DefaultCtorOf(t) is { } ctor)
        {
            ie.OpCode(ILOpCode.Newobj);
            ie.Token(ctor.Out);
        }
        else
            ie.Call(NoConstructor()!.Out);
        ie.OpCode(ILOpCode.Ret);
        return bodies.AddMethodBody(ie, maxStack: 2, localVariablesSignature: locals);
    }

    // ------------------------------------------------------------- tokens

    private int MethodToken(MTarget t)
    {
        if (_emitting)
            return MetadataTokens.GetToken(MethodHandleOf(t));
        if (t is MExtSpec { Method: MExt open })
            NamesOwnGeneric(open);
        return 0;
    }

    private int FieldToken(FTarget t)
    {
        if (!_emitting)
            return 0;
        if (t is FOwn fo)
            return MetadataTokens.GetToken(fo.F.Out);
        var fe = (FExt)t;
        var mr = _md.GetMemberReference(fe.Ref);
        var b = new BlobBuilder();
        b.WriteByte(0x06);
        EncType(b, FieldSig(mr.Signature));
        return MetadataTokens.GetToken(MemberRef(TypeToken(fe.Parent), _md.GetString(mr.Name), b));
    }

    private EntityHandle MethodHandleOf(MTarget t)
    {
        switch (t)
        {
            case MOwn o:
                return o.M.Out;
            case MExt e:
                {
                    var mr = _md.GetMemberReference(e.Ref);
                    var b = new BlobBuilder();
                    EncMethodSig(b, MethodSig(mr.Signature), stripGeneric: false);
                    return MemberRef(TypeToken(e.Parent), _md.GetString(mr.Name), b);
                }
            case MExtSpec s:
                {
                    var method = MethodHandleOf(s.Method);
                    var b = new BlobBuilder();
                    b.WriteByte(0x0A);
                    b.WriteCompressedInteger(s.Args.Length);
                    foreach (var a in s.Args)
                        EncType(b, a);
                    string key = MetadataTokens.GetToken(method).ToString("X8") + ":" + Convert.ToHexString(b.ToArray());
                    if (!_methodSpecs.TryGetValue(key, out var h))
                        _methodSpecs[key] = h = _mb!.AddMethodSpecification(method, _mb.GetOrAddBlob(b));
                    return h;
                }
            default:
                throw new InvalidOperationException();
        }
    }

    // The custom attributes the compiler reads from the rewritten image:
    // [ThreadStatic] (C# roadmap 3.3), [Flags] (4.1, Enum.ToString),
    // [UnmanagedCallersOnly] and an
    // extern method's [Intrinsic] / [Native] (KeepMachineMethod). The others are
    // not copied.
    private void KeepAttribute(CustomAttributeHandleCollection attributes, string ns, string name, EntityHandle owner)
    {
        foreach (var ah in attributes)
        {
            if (_md.GetCustomAttribute(ah).Constructor is not { Kind: HandleKind.MemberReference } ctor
                || _md.GetMemberReference((MemberReferenceHandle)ctor).Parent is not { Kind: HandleKind.TypeReference } type)
                continue;
            var tr = _md.GetTypeReference((TypeReferenceHandle)type);
            if (_md.GetString(tr.Name) != name || _md.GetString(tr.Namespace) != ns)
                continue;
            var sig = new BlobBuilder();
            sig.WriteByte(0x20);                    // instance void ()
            sig.WriteByte(0x00);
            sig.WriteByte(0x01);
            _mb!.AddCustomAttribute(owner, MemberRef(type, ".ctor", sig), _mb.GetOrAddBlob(_md.GetBlobBytes(_md.GetCustomAttribute(ah).Value)));
        }
    }

    // The value blob as it is; the constructor's signature is written with an
    // int for the enum: MachineMethod reads the type's name and the blob only.
    private void KeepMachineMethod(CustomAttributeHandleCollection attributes, EntityHandle owner)
    {
        foreach (var ah in attributes)
        {
            var ca = _md.GetCustomAttribute(ah);
            if (Intrinsics.MachineMethod.KindOf(_md, ca) == null)
                continue;
            var sig = new BlobBuilder();
            sig.WriteBytes(new byte[] { 0x20, 0x02, 0x01, 0x08, 0x0E });   // instance void (int32, string)
            _mb!.AddCustomAttribute(owner, MemberRef(_md.GetMemberReference((MemberReferenceHandle)ca.Constructor).Parent, ".ctor", sig),
                _mb.GetOrAddBlob(_md.GetBlobBytes(ca.Value)));
        }
    }

    private MemberReferenceHandle MemberRef(EntityHandle parent, string name, BlobBuilder sig)
    {
        string key = MetadataTokens.GetToken(parent).ToString("X8") + ":" + name + ":" + Convert.ToHexString(sig.ToArray());
        if (!_memberRefs.TryGetValue(key, out var h))
            _memberRefs[key] = h = _mb!.AddMemberReference(parent, _mb.GetOrAddString(name), _mb.GetOrAddBlob(sig));
        return h;
    }

    /// <summary>A type as a TypeDefOrRef(OrSpec) token of the output image.</summary>
    private EntityHandle TypeToken(TS t)
    {
        switch (t)
        {
            case TNamed n when n.Handle.Kind == HandleKind.TypeDefinition:
                return OwnTypeOf(t)!.Out;
            case TNamed n:
                return n.Handle;
            case TGen g when g.Def.Kind == HandleKind.TypeDefinition:
                return OwnTypeOf(t)!.Out;
            case TPrim p:
                return PrimTypeRef(p.Code);
            case TMod m:
                return TypeToken(m.Inner);
            default:
                {
                    var b = new BlobBuilder();
                    EncType(b, t);
                    string key = Convert.ToHexString(b.ToArray());
                    if (!_typeSpecs.TryGetValue(key, out var h))
                        _typeSpecs[key] = h = _mb!.AddTypeSpecification(_mb.GetOrAddBlob(b));
                    return h;
                }
        }
    }

    // System.Int32 & co. as a type token: the unit's own TypeRef when it has
    // one, else a new one next to System.Object's.
    private EntityHandle PrimTypeRef(byte code)
    {
        if (_primRefs.TryGetValue(code, out var known))
            return known;
        string full = PrimName(code);
        string name = full.Substring("System.".Length);
        EntityHandle scope = default;
        foreach (var trh in _md.TypeReferences)
        {
            var tr = _md.GetTypeReference(trh);
            if (tr.ResolutionScope.Kind == HandleKind.TypeReference || _md.GetString(tr.Namespace) != "System")
                continue;
            string n = _md.GetString(tr.Name);
            if (n == name)
                return _primRefs[code] = trh;
            if (n == "Object")
                scope = tr.ResolutionScope;
        }
        if (scope.IsNil)
            throw new NotSupportedException($"generic: no corlib reference to name {full} through");
        return _primRefs[code] = _mb!.AddTypeReference(scope, _mb.GetOrAddString("System"), _mb.GetOrAddString(name));
    }

    // ------------------------------------------------------------- encoding

    private void EncType(BlobBuilder b, TS t)
    {
        switch (t)
        {
            case TPrim p:
                b.WriteByte(p.Code);
                break;
            case TNamed n:
                b.WriteByte(n.IsValue ? (byte)0x11 : (byte)0x12);
                b.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(TypeToken(t)));
                break;
            case TGen g when g.Def.Kind == HandleKind.TypeDefinition:
                {
                    var o = OwnTypeOf(t)!;
                    b.WriteByte(o.IsValue ? (byte)0x11 : (byte)0x12);
                    b.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(o.Out));
                    break;
                }
            case TGen g:
                b.WriteByte(0x15);
                b.WriteByte(g.IsValue ? (byte)0x11 : (byte)0x12);
                b.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(g.Def));
                b.WriteCompressedInteger(g.Args.Length);
                foreach (var a in g.Args)
                    EncType(b, a);
                break;
            case TSz s:
                b.WriteByte(0x1D);
                EncType(b, s.Elem);
                break;
            case TArr a:
                b.WriteByte(0x14);
                EncType(b, a.Elem);
                b.WriteCompressedInteger(a.Shape.Rank);
                b.WriteCompressedInteger(a.Shape.Sizes.Length);
                foreach (int sz in a.Shape.Sizes)
                    b.WriteCompressedInteger(sz);
                b.WriteCompressedInteger(a.Shape.LowerBounds.Length);
                foreach (int lb in a.Shape.LowerBounds)
                    b.WriteCompressedSignedInteger(lb);
                break;
            case TPtr p:
                b.WriteByte(0x0F);
                EncType(b, p.Elem);
                break;
            case TRef r:
                b.WriteByte(0x10);
                EncType(b, r.Elem);
                break;
            case TPinned pn:
                b.WriteByte(0x45);
                EncType(b, pn.Elem);
                break;
            case TVar v:
                b.WriteByte(0x13);
                b.WriteCompressedInteger(v.Index);
                break;
            case TMVar mv:
                b.WriteByte(0x1E);
                b.WriteCompressedInteger(mv.Index);
                break;
            case TMod m:
                b.WriteByte(m.Required ? (byte)0x1F : (byte)0x20);
                b.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(TypeToken(m.Modifier)));
                EncType(b, m.Inner);
                break;
            case TFn f:
                b.WriteByte(0x1B);
                EncMethodSig(b, f.Sig, stripGeneric: false);
                break;
            default:
                throw new NotSupportedException($"generic: cannot encode {t.Key}");
        }
    }

    /// <summary>A Constant row's value as AddConstant takes it.</summary>
    private object? ConstantValue(ConstantHandle ch)
    {
        var c = _md.GetConstant(ch);
        var r = _md.GetBlobReader(c.Value);
        return c.TypeCode switch
        {
            ConstantTypeCode.Boolean => r.ReadBoolean(),
            ConstantTypeCode.Char => r.ReadChar(),
            ConstantTypeCode.SByte => r.ReadSByte(),
            ConstantTypeCode.Byte => r.ReadByte(),
            ConstantTypeCode.Int16 => r.ReadInt16(),
            ConstantTypeCode.UInt16 => r.ReadUInt16(),
            ConstantTypeCode.Int32 => r.ReadInt32(),
            ConstantTypeCode.UInt32 => r.ReadUInt32(),
            ConstantTypeCode.Int64 => r.ReadInt64(),
            ConstantTypeCode.UInt64 => r.ReadUInt64(),
            ConstantTypeCode.Single => r.ReadSingle(),
            ConstantTypeCode.Double => r.ReadDouble(),
            ConstantTypeCode.String => r.ReadUTF16(r.Length),
            ConstantTypeCode.NullReference => null,
            _ => throw new NotSupportedException("generic: constant of type " + c.TypeCode),
        };
    }

    private void EncMethodSig(BlobBuilder b, MethodSignature<TS> s, bool stripGeneric)
    {
        if (s.RequiredParameterCount != s.ParameterTypes.Length)
            throw new NotSupportedException("generic: vararg signatures are not supported");
        byte header = s.Header.RawValue;
        bool generic = (header & 0x10) != 0;
        if (stripGeneric)
            header = (byte)(header & ~0x10);
        b.WriteByte(header);
        if (generic && !stripGeneric)
            b.WriteCompressedInteger(s.GenericParameterCount);
        b.WriteCompressedInteger(s.ParameterTypes.Length);
        EncType(b, s.ReturnType);
        foreach (var p in s.ParameterTypes)
            EncType(b, p);
    }
}
