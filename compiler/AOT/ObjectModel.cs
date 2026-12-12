using M12.AOT.CodeGen;
using M12.AOT.IL;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;

namespace M12.AOT;

/// <summary>
/// The M12 object model (docs/EN/CompilerFeatures.md): type descriptors, casts,
/// boxing, the System.Object methods, delegates, runtime exceptions and lazy
/// static constructors - everything that needs run-time type information.
///
/// Every class, struct, enum, interface and delegate of the unit gets a
/// type descriptor; external (corlib) types it touches get a synthetic one
/// (m12_type_System_X). An object's header word (offset 0) points at its
/// descriptor - the label IS the vtable (slot k at +8k), so virtual dispatch
/// is unchanged; the type information sits just below it:
///
///   d-48  full name   (NUL-terminated ASCII, "Namespace.Outer+Inner")
///   d-40  short name  (Type.Name)
///   d-32  flags       bit0 interface, bit1 value type, bit2 delegate
///   d-24  value size  (boxed payload bytes; 0 for a class)
///   d-16  interfaces  (dq count, dq descriptor...) - flattened: every
///                     interface the type or any base implements
///   d-8   parent      descriptor (0 for System.Object and interfaces)
///   d+0   vtable slots
///
/// Slots 0..2 are System.Object's ToString / Equals / GetHashCode in every
/// unit (Program.cs seeds them first); a type that does not override one
/// gets the runtime default (m12_rt_obj_* / m12_rt_box_* for a boxed value).
/// </summary>
public sealed class ObjectModel
{
    public const int FlagInterface = 1, FlagValueType = 2, FlagDelegate = 4;

    private readonly MetadataReader _md;
    private readonly string _unit;
    private readonly bool _isKernel;
    private readonly bool _kernelLayouts;   // the kernel stores heap layouts too (Program.cs gcPreciseHeap)
    private readonly Dictionary<TypeDefinitionHandle, bool> _isStruct;
    private readonly Dictionary<TypeDefinitionHandle, bool> _isInterface;
    private readonly Dictionary<TypeDefinitionHandle, TypeDefinitionHandle?> _baseOf;
    private readonly Dictionary<TypeDefinitionHandle, int> _structSizes;
    private readonly Dictionary<TypeDefinitionHandle, string> _qname;

    /// <summary>Synthetic descriptors needed: label -> (namespace, name).</summary>
    private readonly SortedDictionary<string, (string Ns, string Name)> _externals = new(StringComparer.Ordinal);

    public ObjectModel(MetadataReader md, string unit, Dictionary<TypeDefinitionHandle, bool> isStruct,
        Dictionary<TypeDefinitionHandle, bool> isInterface, Dictionary<TypeDefinitionHandle, TypeDefinitionHandle?> baseOf,
        Dictionary<TypeDefinitionHandle, int> structSizes, Dictionary<TypeDefinitionHandle, string> qname)
    {
        _md = md;
        _unit = unit;
        _isKernel = unit == "M12_Kernel";
        _kernelLayouts = Environment.GetEnvironmentVariable("M12_GC_CONSERVATIVE_KERNEL") != "1";
        _isStruct = isStruct;
        _isInterface = isInterface;
        _baseOf = baseOf;
        _structSizes = structSizes;
        _qname = qname;
        // The runtime throws these itself (overflow, bounds, null, casts,
        // hardware faults) and boxes these, so they always exist.
        foreach (var n in new[] { "Object", "ValueType", "Exception", "SystemException", "ArithmeticException",
                     "OverflowException", "DivideByZeroException", "IndexOutOfRangeException", "NullReferenceException",
                     "InvalidCastException", "Int32", "UInt32", "Int64", "UInt64", "Int16", "UInt16", "Byte", "SByte",
                     "Boolean", "Char" })
            External("System", n);
    }

    // ---------------------------------------------------------------- names

    public static string Sanitize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        return sb.ToString();
    }

    public string External(string ns, string name)
    {
        string label = "m12_type_" + Sanitize(ns.Length > 0 ? ns + "_" + name : name);
        _externals.TryAdd(label, (ns, name));
        return label;
    }

    public string DescriptorOf(TypeDefinitionHandle h) => SymbolMangler.VTable(_qname[h]);

    public bool IsModuleType(TypeDefinitionHandle h) => _md.GetString(_md.GetTypeDefinition(h).Name) == "<Module>";

    private (string Ns, string Name)? ExternalBaseName(TypeDefinitionHandle h)
    {
        var td = _md.GetTypeDefinition(h);
        if (td.BaseType.Kind != HandleKind.TypeReference)
            return null;
        var tr = _md.GetTypeReference((TypeReferenceHandle)td.BaseType);
        return (_md.GetString(tr.Namespace), _md.GetString(tr.Name));
    }

    /// <summary>The external type a TypeDef chain ends in (System.Object, System.Exception, ...).</summary>
    public (string Ns, string Name) RootExternalBase(TypeDefinitionHandle h)
    {
        var cur = h;
        for (int guard = 0; guard < 64; guard++)
        {
            if (_baseOf.TryGetValue(cur, out var b) && b.HasValue)
            {
                cur = b.Value;
                continue;
            }
            return ExternalBaseName(cur) ?? ("System", "Object");
        }
        return ("System", "Object");
    }

    private static readonly Dictionary<string, string> ExternalParents = new()
    {
        ["ValueType"] = "Object", ["Enum"] = "ValueType", ["Exception"] = "Object", ["SystemException"] = "Exception",
        ["ArithmeticException"] = "SystemException", ["OverflowException"] = "ArithmeticException",
        ["DivideByZeroException"] = "ArithmeticException", ["IndexOutOfRangeException"] = "SystemException",
        ["NullReferenceException"] = "SystemException", ["InvalidCastException"] = "SystemException",
        ["InvalidOperationException"] = "SystemException", ["ArgumentException"] = "SystemException",
        ["ArgumentNullException"] = "ArgumentException", ["ArgumentOutOfRangeException"] = "ArgumentException",
        ["NotSupportedException"] = "SystemException", ["NotImplementedException"] = "SystemException",
        ["OutOfMemoryException"] = "SystemException", ["FormatException"] = "SystemException",
        ["KeyNotFoundException"] = "SystemException", ["Delegate"] = "Object", ["MulticastDelegate"] = "Delegate",
        ["Type"] = "Object", ["String"] = "Object",
        ["Int32"] = "ValueType", ["UInt32"] = "ValueType", ["Int64"] = "ValueType", ["UInt64"] = "ValueType",
        ["Int16"] = "ValueType", ["UInt16"] = "ValueType", ["Byte"] = "ValueType", ["SByte"] = "ValueType",
        ["Boolean"] = "ValueType", ["Char"] = "ValueType", ["IntPtr"] = "ValueType", ["UIntPtr"] = "ValueType",
        ["Single"] = "ValueType", ["Double"] = "ValueType",
    };

    /// <summary>Exception, SystemException, ... - any external exception type.</summary>
    public static bool IsExceptionName(string name)
    {
        string? n = name;
        for (int guard = 0; n != null && guard < 16; guard++)
        {
            if (n == "Exception")
                return true;
            n = ExternalParents.TryGetValue(n, out var p) ? p : null;
        }
        return name.EndsWith("Exception");
    }

    public static bool IsDelegateName(string name) =>
        name is "MulticastDelegate" or "Delegate" || name == "Action" || name.StartsWith("Action`") || name.StartsWith("Func`")
        || name.StartsWith("Predicate`") || name.StartsWith("Comparison`");

    public bool IsDelegateType(TypeDefinitionHandle h)
    {
        var b = ExternalBaseName(h);
        return b.HasValue && (b.Value.Name == "MulticastDelegate" || b.Value.Name == "Delegate");
    }

    /// <summary>Where a class's own fields start: header 8, + the message slot
    /// for an exception (16), a delegate is header + target + function (24).</summary>
    public int ExternalBaseSize(TypeDefinitionHandle h)
    {
        var root = RootExternalBase(h);
        if (root.Name == "MulticastDelegate" || root.Name == "Delegate")
            return 24;
        if (IsExceptionName(root.Name))
            return 16;
        return 8;
    }

    private static int PrimitiveSize(string name, out bool signed, out TypedValue value)
    {
        signed = false;
        value = TypedValue.I32;
        switch (name)
        {
            case "Boolean": value = TypedValue.U32; return 1;
            case "Byte": value = TypedValue.U32; return 1;
            case "SByte": signed = true; return 1;
            case "Char": value = TypedValue.U32; return 2;
            case "UInt16": value = TypedValue.U32; return 2;
            case "Int16": signed = true; return 2;
            case "Int32": return 4;
            case "UInt32": value = TypedValue.U32; return 4;
            case "Int64": value = TypedValue.I64; return 8;
            case "UInt64": value = TypedValue.U64; return 8;
            case "IntPtr": value = TypedValue.NativeInt; return 8;
            case "UIntPtr": value = TypedValue.NativeUInt; return 8;
            case "Single": value = TypedValue.F32; return 4;
            case "Double": value = TypedValue.F64; return 8;
            default: return 0;
        }
    }

    // ------------------------------------------------------------ type tokens

    /// <summary>A type token -> what both the Verifier and CodeGen need.</summary>
    public (TypeTokenInfo Verify, TypeCodegenInfo Gen) TypeOf(int token)
    {
        var h = MetadataTokens.EntityHandle(token);
        if (h.Kind == HandleKind.TypeDefinition)
        {
            var th = (TypeDefinitionHandle)h;
            string desc = DescriptorOf(th);
            if (_isStruct.TryGetValue(th, out var s) && s)
            {
                int size = _structSizes.TryGetValue(th, out var sz) ? sz : 0;
                var v = size > 8 ? TypedValue.FromStruct(token, size) : TypedValue.I32 with { StructToken = token };
                return (new TypeTokenInfo(v, size, true, false), new TypeCodegenInfo(size, true, false, desc, false, false));
            }
            if (EnumTypes.Underlying.TryGetValue(th, out byte ub))
            {
                int esz = EnumTypes.PrimitiveSize(ub, out bool wide, out bool signed, out var kind);
                var v = wide ? TypedValue.I64 : new TypedValue(kind);
                return (new TypeTokenInfo(v, esz, true, false), new TypeCodegenInfo(esz, true, signed, desc, false, false));
            }
            return (new TypeTokenInfo(TypedValue.Obj, 8, false, false), new TypeCodegenInfo(8, false, false, desc, false, false));
        }
        if (h.Kind == HandleKind.TypeReference)
        {
            var (ns, name) = Sig.TypeRefNames[(TypeReferenceHandle)h];
            bool signed = false;
            var pv = TypedValue.I32;
            int psz = ns == "System" ? PrimitiveSize(name, out signed, out pv) : 0;
            if (psz > 0)
                return (new TypeTokenInfo(pv, psz, true, false), new TypeCodegenInfo(psz, true, signed, External(ns, name), false, false));
            if (ns == "System" && name == "Object")
                return (new TypeTokenInfo(TypedValue.Obj, 8, false, false), new TypeCodegenInfo(8, false, false, External(ns, name), true, false));
            if (ns == "System" && name == "String")
                throw new NotSupportedException("casts/boxing on System.String: M12 strings are raw byte pointers without a header");
            if (ns == "System" && name is "RuntimeTypeHandle" or "RuntimeFieldHandle" or "RuntimeMethodHandle")
                return (new TypeTokenInfo(TypedValue.NativeInt, 8, true, false), new TypeCodegenInfo(8, true, false, "", false, false));
            return (new TypeTokenInfo(TypedValue.Obj, 8, false, false), new TypeCodegenInfo(8, false, false, External(ns, name), false, false));
        }
        if (h.Kind == HandleKind.TypeSpecification)
        {
            var blob = _md.GetBlobReader(_md.GetTypeSpecification((TypeSpecificationHandle)h).Signature);
            byte b = blob.ReadByte();
            if (b == 0x1D)
                return (new TypeTokenInfo(TypedValue.Arr, 8, false, true), new TypeCodegenInfo(8, false, false, "", false, true));
            var g = Sig.GenericTypeOf(_md, h);
            if (!g.IsNil && b == 0x15)
                return TypeOf(MetadataTokens.GetToken(g));
            throw new NotSupportedException($"type spec 0x{token:X} (generic parameter or unsupported shape)");
        }
        throw new NotSupportedException($"type token 0x{token:X} of kind {h.Kind}");
    }

    /// <summary>Catch clause type -> descriptor, "" when the clause takes every
    /// exception (System.Object / System.Exception).</summary>
    public string CatchDescriptor(int token)
    {
        var h = MetadataTokens.EntityHandle(token);
        if (h.Kind == HandleKind.TypeReference)
        {
            var (ns, name) = Sig.TypeRefNames[(TypeReferenceHandle)h];
            if (ns == "System" && (name == "Object" || name == "Exception"))
                return "";
        }
        return TypeOf(token).Gen.Descriptor;
    }

    public bool IsCatchAll(int token) => token == 0 || CatchDescriptor(token).Length == 0;

    // ------------------------------------------------------ descriptor tables

    private string FullName(TypeDefinitionHandle h)
    {
        var td = _md.GetTypeDefinition(h);
        string name = _md.GetString(td.Name);
        if (td.IsNested)
            return FullName(td.GetDeclaringType()) + "+" + name;
        string ns = _md.GetString(td.Namespace);
        return ns.Length > 0 ? ns + "." + name : name;
    }

    private string InterfaceDescriptor(EntityHandle h)
    {
        if (h.Kind == HandleKind.TypeDefinition)
            return DescriptorOf((TypeDefinitionHandle)h);
        if (h.Kind == HandleKind.TypeReference)
        {
            var (ns, name) = Sig.TypeRefNames[(TypeReferenceHandle)h];
            return External(ns, name);
        }
        var g = Sig.GenericTypeOf(_md, h);
        return g.IsNil ? "" : InterfaceDescriptor(g);
    }

    private void CollectInterfaces(TypeDefinitionHandle h, SortedSet<string> acc, int depth = 0)
    {
        if (depth > 32)
            return;
        foreach (var ih in _md.GetTypeDefinition(h).GetInterfaceImplementations())
        {
            var iface = _md.GetInterfaceImplementation(ih).Interface;
            string d = InterfaceDescriptor(iface);
            if (d.Length > 0)
                acc.Add(d);
            var g = iface.Kind == HandleKind.TypeSpecification ? Sig.GenericTypeOf(_md, iface) : iface;
            if (g.Kind == HandleKind.TypeDefinition)
                CollectInterfaces((TypeDefinitionHandle)g, acc, depth + 1);
        }
        if (_baseOf.TryGetValue(h, out var b) && b.HasValue)
            CollectInterfaces(b.Value, acc, depth + 1);
    }

    private static string AsciiDb(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
            sb.Append(c < 0x80 ? ((int)c).ToString() : "63").Append(',');
        sb.Append('0');
        return sb.ToString();
    }

    private sealed record Desc(string Label, string FullName, string ShortName, int Flags, int ValueSize, List<string> Interfaces, string Parent, string[] Slots);

    /// <summary>
    /// The descriptor of every TypeDef, ONE FILE EACH (file name -> text):
    /// an ELF links a type's descriptor - and through its vtable slots its
    /// virtual methods - only when it really uses that type (newobj, a cast,
    /// a catch clause, a base or interface of such a type). `slotsOf` gives
    /// a TypeDef's vtable (labels; "m12_unbox_X" = a struct's own override
    /// reached through a box - its stub is emitted next to the descriptor).
    /// </summary>
    public List<(string File, string Text)> EmitTypeFiles(IEnumerable<TypeDefinitionHandle> types, Func<TypeDefinitionHandle, string[]> slotsOf)
    {
        var files = new List<(string, string)>();
        foreach (var th in types)
        {
            var td = _md.GetTypeDefinition(th);
            bool isIface = _isInterface.TryGetValue(th, out var i) && i;
            bool isValue = (_isStruct.TryGetValue(th, out var s) && s) || EnumTypes.Underlying.ContainsKey(th);
            int flags = (isIface ? FlagInterface : 0) | (isValue ? FlagValueType : 0) | (IsDelegateType(th) ? FlagDelegate : 0);
            int vsize = 0;
            if (_structSizes.TryGetValue(th, out var ssz))
                vsize = ssz;
            else if (EnumTypes.Underlying.TryGetValue(th, out byte ub))
                vsize = EnumTypes.PrimitiveSize(ub, out _, out _, out _);
            var ifaces = new SortedSet<string>(StringComparer.Ordinal);
            if (!isIface)
                CollectInterfaces(th, ifaces);
            string parent;
            if (isIface)
                parent = "0";
            else if (_baseOf.TryGetValue(th, out var b) && b.HasValue)
                parent = DescriptorOf(b.Value);
            else
            {
                var eb = ExternalBaseName(th) ?? ("System", "Object");
                parent = External(eb.Ns, eb.Name);
            }
            var d = new Desc(DescriptorOf(th), FullName(th), _md.GetString(td.Name), flags, vsize, ifaces.ToList(), parent, slotsOf(th));
            files.Add(($"{d.Label}.asm", DescriptorText(new[] { d })));
        }
        return files;
    }

    /// <summary>The synthetic descriptors of the external (corlib) types the
    /// unit touched - one file, linked with the object-model runtime (their
    /// slots are runtime defaults only, never user code).</summary>
    public (string Other, string Primitive) EmitExternalTypes(int slotCount)
    {
        foreach (var (label, (ns, name)) in _externals.ToList())
            AddExternalParents(name);
        var descs = new List<Desc>();
        foreach (var (label, (ns, name)) in _externals)
        {
            string? p = ExternalParents.TryGetValue(name, out var pn) ? pn
                : (name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1]) ? null : "Object");
            bool isIface = p == null && name != "Object";
            int psz = ns == "System" ? PrimitiveSize(name, out _, out _) : 0;
            var slots = new string[Math.Max(slotCount, 3)];
            for (int k = 0; k < slots.Length; k++)
                slots[k] = "0";
            if (psz > 0)
            {
                string kind = PrimKind(name);
                slots[0] = $"m12_rt_box_tostring_{kind}";
                slots[1] = "m12_rt_box_equals";
                slots[2] = $"m12_rt_box_hash_{kind}";
            }
            else if (!isIface)
            {
                slots[0] = "m12_rt_obj_tostring";
                slots[1] = "m12_rt_obj_equals";
                slots[2] = "m12_rt_obj_hash";
            }
            string parent = p == null || name == "Object" ? "0" : External("System", p);
            descs.Add(new Desc(label, ns.Length > 0 ? ns + "." + name : name, name,
                (isIface ? FlagInterface : 0) | (psz > 0 ? FlagValueType : 0) | (IsDelegateName(name) ? FlagDelegate : 0),
                psz, new List<string>(), parent, slots));
        }
        // the primitive boxes in a file of their own: their slots are the formatting
        // routines (they allocate), the others only reference the no-allocation core
        return (DescriptorText(descs.Where(d => (d.Flags & FlagValueType) == 0 || d.ValueSize == 0).ToList()),
            DescriptorText(descs.Where(d => (d.Flags & FlagValueType) != 0 && d.ValueSize > 0).ToList()));
    }

    // Descriptor records; every label not defined in this same text is extern.
    private string DescriptorText(IReadOnlyList<Desc> descs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; ==== Automatic Generation: type descriptor(s) (= vtables) - see compiler/AOT/ObjectModel.cs ====");
        sb.AppendLine("bits 64");
        var defined = new HashSet<string>(descs.Select(x => x.Label));
        var ext = new SortedSet<string>(StringComparer.Ordinal);
        var stubs = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var d in descs)
        {
            foreach (var sl in d.Slots)
            {
                if (sl == "0")
                    continue;
                if (sl.StartsWith("m12_unbox_"))
                {
                    stubs.Add(sl.Substring("m12_unbox_".Length));
                    continue;
                }
                ext.Add(sl);
            }
            if (d.Parent != "0" && !defined.Contains(d.Parent))
                ext.Add(d.Parent);
            foreach (var il in d.Interfaces)
                if (!defined.Contains(il))
                    ext.Add(il);
        }
        foreach (var t in stubs)
            ext.Add(t);
        foreach (var e in ext)
            sb.AppendLine($"extern {e}");
        foreach (var d in descs)
            sb.AppendLine($"global {d.Label}");
        sb.AppendLine("section .rodata");
        var strLabel = new Dictionary<string, string>();
        string Str(string owner, string s, string tag)
        {
            if (strLabel.TryGetValue(s, out var l))
                return l;
            l = $"{owner}_{tag}";
            strLabel[s] = l;
            sb.AppendLine($"{l}: db {AsciiDb(s)}");
            return l;
        }
        foreach (var d in descs)
        {
            Str(d.Label, d.FullName, "fullname");
            Str(d.Label, d.ShortName, "name");
            if (d.Interfaces.Count > 0)
            {
                sb.AppendLine("align 8");
                sb.AppendLine($"{d.Label}_ifaces: dq {d.Interfaces.Count}, {string.Join(", ", d.Interfaces)}");
            }
        }
        sb.AppendLine("section .data");
        sb.AppendLine("align 8");
        foreach (var d in descs)
        {
            sb.AppendLine($"    dq {strLabel[d.FullName]}, {strLabel[d.ShortName]}, {d.Flags}, {d.ValueSize}, {(d.Interfaces.Count > 0 ? d.Label + "_ifaces" : "0")}, {d.Parent}");
            sb.AppendLine($"{d.Label}:");
            foreach (var sl in d.Slots)
                sb.AppendLine($"    dq {sl}");
            if (d.Slots.Length == 0)
                sb.AppendLine("    dq 0");
        }
        if (stubs.Count > 0)
        {
            // a struct's own override reached through a box: `this` must be
            // the value inside it (8 bytes past the header)
            sb.AppendLine("section .text");
            foreach (var target in stubs)
            {
                sb.AppendLine($"m12_unbox_{target}:");
                sb.AppendLine("    add rcx, 8");
                sb.AppendLine($"    jmp {target}");
            }
        }
        return sb.ToString();
    }

    private void AddExternalParents(string name)
    {
        string? n = name;
        for (int guard = 0; n != null && guard < 16; guard++)
        {
            if (!ExternalParents.TryGetValue(n, out var p))
                break;
            External("System", p);
            n = p;
        }
    }

    public static string PrimKind(string name) => name switch
    {
        "Int32" => "i4", "UInt32" => "u4", "Int64" => "i8", "UInt64" => "u8", "Int16" => "i2", "UInt16" => "u2",
        "Byte" => "u1", "SByte" => "i1", "Boolean" => "bool", "Char" => "char", _ => "i8",
    };

    // ------------------------------------------------------- external methods

    public readonly record struct ExternalMethod(string Label, int ArgCount, bool ReturnsVoid, bool IsInstance, bool IsVirtual, int VirtualSlot);

    /// <summary>
    /// A call to a corlib method (MemberRef) -> the runtime routine that
    /// implements it here, or a virtual slot. null = not supported (the call
    /// site then fails to compile, as before).
    /// </summary>
    public ExternalMethod? MapMemberRef(MemberReferenceHandle h, Dictionary<(string Name, int ParamCount), int> virtualSlot)
    {
        var mr = _md.GetMemberReference(h);
        if (mr.GetKind() != MemberReferenceKind.Method)
            return null;
        string method = _md.GetString(mr.Name);
        var parent = mr.Parent;
        var gen = Sig.GenericTypeOf(_md, parent);
        string ns = "", type = "";
        if (gen.Kind == HandleKind.TypeReference)
            (ns, type) = Sig.TypeRefNames[(TypeReferenceHandle)gen];
        else if (gen.Kind == HandleKind.TypeDefinition)
        {
            var td = _md.GetTypeDefinition((TypeDefinitionHandle)gen);
            (ns, type) = (_md.GetString(td.Namespace), _md.GetString(td.Name));
        }
        else
            return null;
        var blob = _md.GetBlobReader(mr.Signature);
        var header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
            return null;   // generic methods are not supported
        int pc = blob.ReadCompressedInteger();
        bool hasThis = header.IsInstance;
        bool returnsVoid = blob.ReadSignatureTypeCode() == SignatureTypeCode.Void;
        int argc = pc + (hasThis ? 1 : 0);

        if (hasThis && IsDelegateName(type))
        {
            if (method == ".ctor" && pc == 2)
                return new ExternalMethod("m12_rt_dlg_ctor", 3, true, true, false, -1);
            if (method == "Invoke")
                return new ExternalMethod($"m12_rt_dlg_invoke{argc}", argc, returnsVoid, true, false, -1);
            return null;
        }
        if (hasThis && method == ".ctor" && IsExceptionName(type) && pc <= 1)
            return new ExternalMethod(pc == 0 ? "m12_rt_ex_ctor0" : "m12_rt_ex_ctor1", argc, true, true, false, -1);
        if (hasThis && method == "get_Message" && IsExceptionName(type))
            return new ExternalMethod("m12_rt_ex_message", 1, false, true, false, -1);

        if (ns == "System" && (type == "Object" || type == "ValueType"))
        {
            if (method == "GetType" && pc == 0)
                return new ExternalMethod("m12_rt_gettype", 1, false, true, false, -1);
            if (method == "ReferenceEquals" && pc == 2 && !hasThis)
                return new ExternalMethod("m12_rt_obj_equals", 2, false, false, false, -1);
            if (hasThis && virtualSlot.TryGetValue((method, pc), out int vs))
            {
                string dflt = method switch { "ToString" => "m12_rt_obj_tostring", "Equals" => "m12_rt_obj_equals", "GetHashCode" => "m12_rt_obj_hash", _ => "" };
                if (dflt.Length > 0)
                    return new ExternalMethod(dflt, argc, returnsVoid, true, true, vs);
            }
            return null;
        }
        if ((ns == "System" && type == "Type") || (ns == "System.Reflection" && type == "MemberInfo"))
        {
            return (method, pc) switch
            {
                ("GetTypeFromHandle", 1) => new ExternalMethod("m12_rt_type_from_handle", 1, false, false, false, -1),
                ("op_Equality", 2) => new ExternalMethod("m12_rt_obj_equals", 2, false, false, false, -1),
                ("op_Inequality", 2) => new ExternalMethod("m12_rt_type_ne", 2, false, false, false, -1),
                ("get_Name", 0) => new ExternalMethod("m12_rt_type_name", 1, false, true, false, -1),
                ("get_FullName", 0) => new ExternalMethod("m12_rt_type_fullname", 1, false, true, false, -1),
                _ => null,
            };
        }
        // string + string, and $"..." whose holes are all strings: 2-4 strings
        // (null = empty) into a new one
        if (ns == "System" && type == "String" && method == "Concat" && !hasThis && pc >= 2 && pc <= 4)
        {
            var pb = blob;
            for (int i = 0; i < pc; i++)
            {
                if (pb.ReadSignatureTypeCode() != SignatureTypeCode.String)
                    return null;
            }
            return new ExternalMethod($"m12_rt_str_concat{pc}", pc, false, false, false, -1);
        }
        if (ns == "System" && type == "Environment" && method == "get_CurrentManagedThreadId" && pc == 0 && !hasThis)
            return new ExternalMethod("m12_rt_thread_id", 0, false, false, false, -1);
        if (ns == "System.Runtime.CompilerServices" && type == "RuntimeHelpers" && method == "InitializeArray" && pc == 2)
            return new ExternalMethod("m12_rt_init_array", 2, true, false, false, -1);
        // float / double instance methods (ToString, Equals, ...) have no runtime
        // routine yet: not supported (the call site fails to compile).
        if (ns == "System" && (type == "Single" || type == "Double"))
            return null;
        if (ns == "System" && hasThis && PrimitiveSize(type, out _, out _) > 0)
        {
            string k = PrimKind(type);
            if (method == "ToString" && pc == 0)
                return new ExternalMethod($"m12_rt_{k}_tostring", 1, false, true, false, -1);
            if (method == "GetHashCode" && pc == 0)
                return new ExternalMethod($"m12_rt_{k}_hash", 1, false, true, false, -1);
            if (method == "Equals" && pc == 1)
            {
                var pb = blob;
                byte et = pb.ReadByte();
                if (et == 0x1C)
                    return new ExternalMethod($"m12_rt_{k}_equals_obj", 2, false, true, false, -1);
                int size = PrimitiveSize(type, out _, out _);
                return new ExternalMethod($"m12_rt_eq{size}", 2, false, true, false, -1);
            }
            return null;
        }
        // An interface / base method of an external type (IDisposable.Dispose,
        // IEnumerator.MoveNext, ...): dispatch through its slot - every class
        // implementing it put its own method there. A method of a generic
        // corlib interface instantiation (IEnumerator`1<int32>::get_Current)
        // has a slot of its own per instantiation (SlotName): created here
        // when some type of the unit implements that instantiation.
        string slotName = SlotName(h);
        if (hasThis && slotName != method && !virtualSlot.ContainsKey((slotName, pc))
            && _implementedGenericInterfaces.Contains(slotName.Substring(method.Length + 1)))
            virtualSlot[(slotName, pc)] = virtualSlot.Count;
        if (hasThis && virtualSlot.TryGetValue((slotName, pc), out int slot))
            return new ExternalMethod("0", argc, returnsVoid, true, true, slot);
        return null;
    }

    private HashSet<string>? _genericInterfaceKeys;

    // Every GENERICINST interface (a TypeSpec) some type of the unit implements.
    private HashSet<string> _implementedGenericInterfaces
    {
        get
        {
            if (_genericInterfaceKeys != null)
                return _genericInterfaceKeys;
            _genericInterfaceKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var th in _md.TypeDefinitions)
                foreach (var ih in _md.GetTypeDefinition(th).GetInterfaceImplementations())
                {
                    var iface = _md.GetInterfaceImplementation(ih).Interface;
                    if (iface.Kind == HandleKind.TypeSpecification)
                        _genericInterfaceKeys.Add(GenericInterfaceKey((TypeSpecificationHandle)iface));
                }
            return _genericInterfaceKeys;
        }
    }

    public string GenericInterfaceKey(TypeSpecificationHandle h) =>
        Convert.ToHexString(_md.GetBlobBytes(_md.GetTypeSpecification(h).Signature));

    /// <summary>
    /// The virtual-slot name of a member reference: its name, or for a member
    /// of a generic instantiation (a GENERICINST TypeSpec parent) its name +
    /// "|" + that instantiation - so IEnumerator`1&lt;int32&gt;::get_Current
    /// and the non-generic IEnumerator::get_Current (an iterator implements
    /// both, one returning int, the other a box) are different slots.
    /// </summary>
    public string SlotName(MemberReferenceHandle h)
    {
        var mr = _md.GetMemberReference(h);
        string name = _md.GetString(mr.Name);
        if (mr.Parent.Kind != HandleKind.TypeSpecification)
            return name;
        var ts = (TypeSpecificationHandle)mr.Parent;
        var blob = _md.GetBlobReader(_md.GetTypeSpecification(ts).Signature);
        if (blob.ReadByte() != 0x15)
            return name;
        return name + "|" + GenericInterfaceKey(ts);
    }

    /// <summary>The generic corlib interfaces (as GenericInterfaceKey) a type
    /// or any of its bases implements.</summary>
    public IEnumerable<string> GenericInterfacesOf(TypeDefinitionHandle h)
    {
        for (TypeDefinitionHandle? cur = h; cur.HasValue; cur = _baseOf.TryGetValue(cur.Value, out var b) ? b : null)
            foreach (var ih in _md.GetTypeDefinition(cur.Value).GetInterfaceImplementations())
            {
                var iface = _md.GetInterfaceImplementation(ih).Interface;
                if (iface.Kind == HandleKind.TypeSpecification)
                    yield return GenericInterfaceKey((TypeSpecificationHandle)iface);
            }
    }

    /// <summary>The (this-including) parameter classification of a MemberRef,
    /// with the declaring generic type's arguments substituted for !n.</summary>
    public (GcRefKind[] Kinds, bool[] Widths, int[] StructTokens, int[] Sizes, GcRefKind RetKind, bool RetWide, bool ReturnsVoid) MemberRefSig(MemberReferenceHandle h)
    {
        var mr = _md.GetMemberReference(h);
        var saved = Sig.GenericArgs;
        Sig.GenericArgs = Sig.GenericArgsOf(_md, mr.Parent);
        try
        {
            var blob = _md.GetBlobReader(mr.Signature);
            var header = blob.ReadSignatureHeader();
            if (header.IsGeneric)
                blob.ReadCompressedInteger();
            int pc = blob.ReadCompressedInteger();
            var peek = blob;
            bool rv = peek.ReadSignatureTypeCode() == SignatureTypeCode.Void;
            var retKind = GcRefKind.None;
            bool retWide = false;
            if (rv)
                blob.ReadByte();
            else
                Sig.ResolveTypeSize(ref blob, _structSizes, out retKind, out retWide, out _, out _, out _);
            int b0 = header.IsInstance ? 1 : 0;
            var kinds = new GcRefKind[b0 + pc];
            var widths = new bool[b0 + pc];
            var toks = new int[b0 + pc];
            var sizes = new int[b0 + pc];
            for (int k = 0; k < sizes.Length; k++) sizes[k] = 8;
            if (b0 == 1)
            {
                var g = Sig.GenericTypeOf(_md, mr.Parent);
                bool valueThis = g.Kind == HandleKind.TypeReference && Sig.TypeRefNames[(TypeReferenceHandle)g].Namespace == "System"
                    && PrimitiveSize(Sig.TypeRefNames[(TypeReferenceHandle)g].Name, out _, out _) > 0;
                kinds[0] = valueThis ? GcRefKind.None : GcRefKind.Object;
            }
            for (int i = 0; i < pc; i++)
            {
                int size = Sig.ResolveTypeSize(ref blob, _structSizes, out kinds[b0 + i], out widths[b0 + i], out _, out toks[b0 + i], out var nk);
                if (toks[b0 + i] == 0)
                    toks[b0 + i] = Sig.FloatTok(nk);
                if (size > 8)
                    sizes[b0 + i] = (size + 7) & ~7;
            }
            return (kinds, widths, toks, sizes, retKind, retWide, rv);
        }
        finally
        {
            Sig.GenericArgs = saved;
        }
    }

    /// <summary>calli <StandAloneSig>: the function pointer's signature, the
    /// same shape as MemberRefSig (an explicit `this` is an object) plus the
    /// return type as (struct token or float sentinel, size).</summary>
    public (GcRefKind[] Kinds, bool[] Widths, int[] StructTokens, int[] Sizes, GcRefKind RetKind, bool RetWide, bool ReturnsVoid, int RetToken, int RetSize) StandaloneMethodSig(int token)
    {
        var sig = _md.GetStandaloneSignature((StandaloneSignatureHandle)MetadataTokens.EntityHandle(token));
        var blob = _md.GetBlobReader(sig.Signature);
        var header = blob.ReadSignatureHeader();
        if (header.Kind != SignatureKind.Method)
            throw new NotSupportedException($"calli through a non-method signature (token 0x{token:X})");
        if (header.IsGeneric)
            blob.ReadCompressedInteger();
        int pc = blob.ReadCompressedInteger();
        var peek = blob;
        bool rv = peek.ReadSignatureTypeCode() == SignatureTypeCode.Void;
        var retKind = GcRefKind.None;
        bool retWide = false;
        int retTok = 0, retSize = 0;
        if (rv)
            blob.ReadByte();
        else
        {
            retSize = Sig.ResolveTypeSize(ref blob, _structSizes, out retKind, out retWide, out _, out retTok, out var rnk);
            if (retTok == 0)
                retTok = Sig.FloatTok(rnk);
        }
        int b0 = header.IsInstance ? 1 : 0;
        var kinds = new GcRefKind[b0 + pc];
        var widths = new bool[b0 + pc];
        var toks = new int[b0 + pc];
        var sizes = new int[b0 + pc];
        for (int k = 0; k < sizes.Length; k++) sizes[k] = 8;
        if (b0 == 1)
            kinds[0] = GcRefKind.Object;
        for (int i = 0; i < pc; i++)
        {
            int size = Sig.ResolveTypeSize(ref blob, _structSizes, out kinds[b0 + i], out widths[b0 + i], out _, out toks[b0 + i], out var nk);
            if (toks[b0 + i] == 0)
                toks[b0 + i] = Sig.FloatTok(nk);
            if (size > 8)
                sizes[b0 + i] = (size + 7) & ~7;
        }
        return (kinds, widths, toks, sizes, retKind, retWide, rv, retTok, retSize);
    }

    // ------------------------------------------------- generated runtime file

    /// <summary>
    /// m12_objrt_&lt;unit&gt;.asm: casts, runtime exceptions, System.Object
    /// defaults, boxed-primitive methods, Type helpers, delegates, array
    /// initializers, lazy static constructors and (user units) the hardware
    /// fault -> exception bridge.
    /// </summary>
    public (string Core, string Fmt) EmitRuntime()
    {
        var core = new StringBuilder();
        var fmt = new StringBuilder();
        var sb = core;
        void L(string s) => sb.AppendLine(s);
        // a string's block holds no reference (docs/EN/GC.md §12): r11 is free in
        // every helper below
        void NoRefs()
        {
            if (_isKernel && !_kernelLayouts)
                return;
            L("    lea r11, [rel m12_gcl_none]");
            L("    mov [rax-4], r11d            ; GC layout: no references");
        }
        L("; ==== Automatic Generation: M12 object-model runtime (no allocation) - see compiler/AOT/ObjectModel.cs ====");
        L("bits 64");
        L("extern m12_ex_sp");
        L("extern m12_ex_current");
        L("extern m12_ex_throw");
        L("extern m12_rt_bounds_fail");
        L("extern m12_rt_null_fail");
        L("extern m12_rt_unhandled_exception");
        foreach (var e in new[] { "Object", "OverflowException", "IndexOutOfRangeException", "NullReferenceException",
                     "InvalidCastException", "DivideByZeroException", "ArithmeticException" })
            L($"extern m12_type_System_{e}");
        L("section .text");

        // ---- casts
        L("; m12_rt_isinst: rcx = object (or 0), rdx = target descriptor -> rax = object or 0");
        L("global m12_rt_isinst");
        L("m12_rt_isinst:");
        L("    xor eax, eax");
        L("    test rcx, rcx");
        L("    jz .done");
        L("    mov r8, [rcx]                ; the object's descriptor");
        L("    test r8, r8");
        L("    jz .done");
        L("    test qword [rdx-32], 1       ; target is an interface?");
        L("    jnz .iface");
        L(".walk:");
        L("    cmp r8, rdx");
        L("    je .yes");
        L("    mov r8, [r8-8]               ; parent");
        L("    test r8, r8");
        L("    jnz .walk");
        L("    ret");
        L(".iface:");
        L("    mov r9, [r8-16]              ; flattened interface list");
        L("    test r9, r9");
        L("    jz .done");
        L("    mov r10, [r9]");
        L(".il:");
        L("    test r10, r10");
        L("    jz .done");
        L("    add r9, 8");
        L("    cmp [r9], rdx");
        L("    je .yes");
        L("    dec r10");
        L("    jmp .il");
        L(".yes:");
        L("    mov rax, rcx");
        L(".done:");
        L("    ret");
        L("");
        L("; m12_rt_castclass: as isinst, but a non-null object of another type throws InvalidCastException");
        L("global m12_rt_castclass");
        L("m12_rt_castclass:");
        L("    xor eax, eax");
        L("    test rcx, rcx");
        L("    jz .r");
        L("    call m12_rt_isinst");
        L("    test rax, rax");
        L("    jz m12_rt_throw_cast");
        L(".r:");
        L("    ret");
        L("");

        // ---- runtime exceptions
        L("; m12_rt_throw_runtime: rcx = the exception object - one static object per runtime");
        L("; exception type (no allocation: throwing works with a full heap, and a program");
        L("; that never uses `new` does not link the heap) - rdx = the old failure path for");
        L("; when no try frame is active (keeps the pre-exception behavior: exit / panic).");
        L("global m12_rt_throw_runtime");
        L("m12_rt_throw_runtime:");
        L("    cmp qword [rel m12_ex_sp], 0");
        L("    je .nohandler");
        L("    mov [rel m12_ex_current], rcx");
        L("    jmp m12_ex_throw");
        L(".nohandler:");
        L("    jmp rdx");
        foreach (var (name, type, fallback) in new[] {
                     ("overflow", "OverflowException", "m12_rt_unhandled_exception"),
                     ("bounds", "IndexOutOfRangeException", "m12_rt_bounds_fail"),
                     ("null", "NullReferenceException", "m12_rt_null_fail"),
                     ("cast", "InvalidCastException", "m12_rt_unhandled_exception"),
                     ("div0", "DivideByZeroException", "m12_rt_unhandled_exception"),
                     ("arith", "ArithmeticException", "m12_rt_unhandled_exception") })
        {
            L($"global m12_rt_throw_{name}");
            L($"m12_rt_throw_{name}:");
            L($"    lea rcx, [rel m12_rt_exobj_{name}]");
            L($"    lea rdx, [rel {fallback}]");
            L("    jmp m12_rt_throw_runtime");
        }
        L("");

        // ---- System.Object defaults (slots 0..2) and helpers
        L("global m12_rt_obj_tostring");
        L("m12_rt_obj_tostring:            ; rcx = this -> the type's full name");
        L("    mov rax, [rcx]");
        L("    mov rax, [rax-48]");
        L("    ret");
        L("global m12_rt_obj_equals");
        L("m12_rt_obj_equals:              ; rcx, rdx -> eax = reference equality");
        L("    xor eax, eax");
        L("    cmp rcx, rdx");
        L("    sete al");
        L("    ret");
        L("global m12_rt_obj_hash");
        L("m12_rt_obj_hash:                ; rcx = this -> eax = address-derived hash");
        L("    mov rax, rcx");
        L("    shr rax, 3");
        L("    imul eax, eax, 0x9E3779B1");
        L("    ret");
        L("global m12_rt_gettype");
        L("m12_rt_gettype:                 ; rcx = this -> rax = its descriptor (a Type)");
        L("    test rcx, rcx");
        L("    jz m12_rt_throw_null");
        L("    mov rax, [rcx]");
        L("    ret");
        L("global m12_rt_type_from_handle");
        L("m12_rt_type_from_handle:        ; RuntimeTypeHandle == Type == the descriptor");
        L("    mov rax, rcx");
        L("    ret");
        // Environment.CurrentManagedThreadId: an M12 process has one thread
        // (an iterator's GetEnumerator compares it with its creator's).
        L("global m12_rt_thread_id");
        L("m12_rt_thread_id:");
        L("    mov eax, 1");
        L("    ret");
        L("global m12_rt_type_ne");
        L("m12_rt_type_ne:");
        L("    xor eax, eax");
        L("    cmp rcx, rdx");
        L("    setne al");
        L("    ret");
        L("global m12_rt_type_name");
        L("m12_rt_type_name:");
        L("    mov rax, [rcx-40]");
        L("    ret");
        L("global m12_rt_type_fullname");
        L("m12_rt_type_fullname:");
        L("    mov rax, [rcx-48]");
        L("    ret");
        L("");

        // ---- exceptions
        L("global m12_rt_ex_ctor0");
        L("m12_rt_ex_ctor0:                ; Exception() - no message");
        L("    ret");
        L("global m12_rt_ex_ctor1");
        L("m12_rt_ex_ctor1:                ; Exception(string message): message at +8");
        L("    mov [rcx+8], rdx");
        L("    ret");
        L("global m12_rt_ex_message");
        L("m12_rt_ex_message:              ; Exception.Message (the type's full name when none was given)");
        L("    mov rax, [rcx+8]");
        L("    test rax, rax");
        L("    jnz .r");
        L("    mov rax, [rcx]");
        L("    mov rax, [rax-48]");
        L(".r:");
        L("    ret");
        L("");

        // ---- boxed values: Equals compares type + payload bytes
        L("global m12_rt_box_equals");
        L("m12_rt_box_equals:              ; rcx = box, rdx = other object -> eax");
        L("    xor eax, eax");
        L("    test rdx, rdx");
        L("    jz .r");
        L("    mov r8, [rcx]");
        L("    cmp r8, [rdx]");
        L("    jne .r");
        L("    mov r9, [r8-24]              ; payload size");
        L("    xor r10d, r10d");
        L(".l:");
        L("    cmp r10, r9");
        L("    jae .eq");
        L("    mov r11b, [rcx+r10+8]");
        L("    cmp r11b, [rdx+r10+8]");
        L("    jne .r");
        L("    inc r10");
        L("    jmp .l");
        L(".eq:");
        L("    mov eax, 1");
        L(".r:");
        L("    ret");
        L("global m12_rt_box_hash_struct");
        L("m12_rt_box_hash_struct:         ; rcx = boxed struct -> eax = hash of its first 4 bytes");
        L("    mov eax, [rcx+8]");
        L("    ret");

        // ---- primitives: ToString / GetHashCode / Equals on a pointer (rcx),
        // the boxed variants skip the header. Their own file: ToString
        // allocates, so only programs that use them link the heap.
        sb = fmt;
        L("; ==== Automatic Generation: M12 object-model runtime (primitive ToString / hash / Equals) ====");
        L("bits 64");
        L("extern m12_rt_alloc");
        if (!_isKernel || _kernelLayouts)
            L("extern m12_gcl_none");
        foreach (var e in new[] { "Int32", "UInt32", "Int64", "UInt64", "Int16", "UInt16", "Byte", "SByte", "Boolean", "Char" })
            L($"extern m12_type_System_{e}");
        L("section .text");
        L("; m12_rt_fmt_dec: rax = magnitude (unsigned), r8b = 1 for a '-' -> rax = new string");
        L("global m12_rt_fmt_dec");
        L("m12_rt_fmt_dec:");
        L("    push rbx");
        L("    sub rsp, 32");
        L("    lea r9, [rsp+31]");
        L("    mov byte [r9], 0");
        L("    mov ebx, 10");
        L(".d:");
        L("    xor edx, edx");
        L("    div rbx");
        L("    add dl, 48");
        L("    dec r9");
        L("    mov [r9], dl");
        L("    test rax, rax");
        L("    jnz .d");
        L("    test r8b, r8b");
        L("    jz .ns");
        L("    dec r9");
        L("    mov byte [r9], 45");
        L(".ns:");
        L("    lea rcx, [rsp+32]");
        L("    sub rcx, r9                  ; length + NUL");
        L("    call m12_rt_alloc            ; preserves rcx and r9");
        L("    test rax, rax");
        L("    jz .done");
        NoRefs();
        L("    mov rsi, r9");
        L("    mov rdi, rax");
        L("    cld");
        L("    rep movsb");
        L(".done:");
        L("    add rsp, 32");
        L("    pop rbx");
        L("    ret");
        L("global m12_rt_fmt_signed");
        L("m12_rt_fmt_signed:              ; rax = signed 64-bit value");
        L("    xor r8d, r8d");
        L("    test rax, rax");
        L("    jns m12_rt_fmt_dec");
        L("    neg rax");
        L("    mov r8b, 1");
        L("    jmp m12_rt_fmt_dec");
        foreach (var (k, load, signed) in new[] {
                     ("i4", "movsxd rax, dword [rcx]", true), ("u4", "mov eax, dword [rcx]", false),
                     ("i8", "mov rax, qword [rcx]", true), ("u8", "mov rax, qword [rcx]", false),
                     ("i2", "movsx rax, word [rcx]", true), ("u2", "movzx eax, word [rcx]", false),
                     ("i1", "movsx rax, byte [rcx]", true), ("u1", "movzx eax, byte [rcx]", false) })
        {
            L($"global m12_rt_{k}_tostring");
            L($"m12_rt_{k}_tostring:");
            L($"    {load}");
            if (signed)
                L("    jmp m12_rt_fmt_signed");
            else
            {
                L("    xor r8d, r8d");
                L("    jmp m12_rt_fmt_dec");
            }
        }
        L("global m12_rt_bool_tostring");
        L("m12_rt_bool_tostring:");
        L("    lea rax, [rel m12_rt_str_false]");
        L("    cmp byte [rcx], 0");
        L("    je .r");
        L("    lea rax, [rel m12_rt_str_true]");
        L(".r:");
        L("    ret");
        L("global m12_rt_char_tostring");
        L("m12_rt_char_tostring:           ; a one-character string ('?' outside ASCII)");
        L("    movzx edx, word [rcx]");
        L("    cmp edx, 127");
        L("    jbe .a");
        L("    mov edx, 63");
        L(".a:");
        L("    mov ecx, 2");
        L("    call m12_rt_alloc            ; preserves rdx");
        L("    test rax, rax");
        L("    jz .r");
        NoRefs();
        L("    mov [rax], dl");
        L(".r:");
        L("    ret");
        // The string an interpolation builds (Platform.CoreLib's
        // DefaultInterpolatedStringHandler.M12String, an intrinsic): M12
        // strings are their NUL-terminated bytes, so it is a fresh copy.
        L("global m12_rt_str_from_bytes");
        L("m12_rt_str_from_bytes:          ; rcx = bytes, edx = count -> rax = new string (0: no memory)");
        L("    push rsi");
        L("    push rdi");
        L("    mov rsi, rcx");
        L("    movsxd rdx, edx");
        L("    lea rcx, [rdx+1]");
        L("    call m12_rt_alloc            ; zeroed (the NUL is there); preserves rcx, rdx, rsi, rdi");
        L("    test rax, rax");
        L("    jz .r");
        NoRefs();
        L("    mov rdi, rax");
        L("    mov rcx, rdx");
        L("    cld");
        L("    rep movsb");
        L(".r:");
        L("    pop rdi");
        L("    pop rsi");
        L("    ret");
        // String.Concat(string, string[, string[, string]]): `a + b` and a
        // $"..." whose holes are all strings
        L("global m12_rt_str_concat2");
        L("m12_rt_str_concat2:             ; rcx, rdx[, r8[, r9]] = strings (0 = empty) -> rax = new string");
        L("    xor r8d, r8d");
        L("global m12_rt_str_concat3");
        L("m12_rt_str_concat3:");
        L("    xor r9d, r9d");
        L("global m12_rt_str_concat4");
        L("m12_rt_str_concat4:");
        L("    push rbx");
        L("    push rsi");
        L("    push rdi");
        L("    push r12");
        L("    sub rsp, 32");
        L("    mov [rsp], rcx");
        L("    mov [rsp+8], rdx");
        L("    mov [rsp+16], r8");
        L("    mov [rsp+24], r9");
        L("    xor ebx, ebx                 ; total length");
        L("    xor r12d, r12d");
        L(".len:");
        L("    mov rsi, [rsp+r12*8]");
        L("    test rsi, rsi");
        L("    jz .lnext");
        L(".lc:");
        L("    cmp byte [rsi], 0");
        L("    je .lnext");
        L("    inc rbx");
        L("    inc rsi");
        L("    jmp .lc");
        L(".lnext:");
        L("    inc r12");
        L("    cmp r12, 4");
        L("    jb .len");
        L("    lea rcx, [rbx+1]");
        L("    call m12_rt_alloc            ; zeroed: the NUL is there");
        L("    test rax, rax");
        L("    jz .done");
        NoRefs();
        L("    mov rdi, rax");
        L("    xor ecx, ecx");
        L(".cp:");
        L("    mov rsi, [rsp+rcx*8]");
        L("    test rsi, rsi");
        L("    jz .cnext");
        L(".cb:");
        L("    mov dl, [rsi]");
        L("    test dl, dl");
        L("    jz .cnext");
        L("    mov [rdi], dl");
        L("    inc rsi");
        L("    inc rdi");
        L("    jmp .cb");
        L(".cnext:");
        L("    inc rcx");
        L("    cmp rcx, 4");
        L("    jb .cp");
        L(".done:");
        L("    add rsp, 32");
        L("    pop r12");
        L("    pop rdi");
        L("    pop rsi");
        L("    pop rbx");
        L("    ret");
        // GetHashCode exactly as the CLR computes it for each primitive
        var hashes = new (string K, string[] Body)[] {
            ("i4", new[] { "mov eax, dword [rcx]" }),
            ("u4", new[] { "mov eax, dword [rcx]" }),
            ("i8", new[] { "mov rax, qword [rcx]", "mov rdx, rax", "shr rdx, 32", "xor eax, edx" }),
            ("u8", new[] { "mov rax, qword [rcx]", "mov rdx, rax", "shr rdx, 32", "xor eax, edx" }),
            ("i2", new[] { "movsx eax, word [rcx]" }),   // .NET Core: the value itself
            ("u2", new[] { "movzx eax, word [rcx]" }),
            ("i1", new[] { "movsx eax, byte [rcx]" }),
            ("u1", new[] { "movzx eax, byte [rcx]" }),
            ("bool", new[] { "movzx eax, byte [rcx]", "test eax, eax", "setnz al" }),
            ("char", new[] { "movzx eax, word [rcx]", "mov edx, eax", "shl edx, 16", "or eax, edx" }),
        };
        foreach (var (k, body) in hashes)
        {
            L($"global m12_rt_{k}_hash");
            L($"m12_rt_{k}_hash:");
            foreach (var line in body)
                L("    " + line);
            L("    ret");
        }
        foreach (var k in new[] { "i4", "u4", "i8", "u8", "i2", "u2", "i1", "u1", "bool", "char" })
        {
            // the boxed forms (vtable slots): `this` is the box
            L($"global m12_rt_box_tostring_{k}");
            L($"m12_rt_box_tostring_{k}:");
            L("    add rcx, 8");
            L($"    jmp m12_rt_{k}_tostring");
            L($"global m12_rt_box_hash_{k}");
            L($"m12_rt_box_hash_{k}:");
            L("    add rcx, 8");
            L($"    jmp m12_rt_{k}_hash");
            // x.Equals(object o): o must be a boxed value of the same type
            L($"global m12_rt_{k}_equals_obj");
            L($"m12_rt_{k}_equals_obj:");
            L("    sub rcx, 8                   ; as if it were boxed (only the payload at +8 is read)");
            L($"    lea rax, [rel m12_type_System_{PrimName(k)}]");
            L("    xor r8d, r8d");
            L("    test rdx, rdx");
            L("    jz .no");
            L("    cmp [rdx], rax");
            L("    jne .no");
            int sz = k switch { "i8" or "u8" => 8, "i4" or "u4" => 4, "i2" or "u2" or "char" => 2, _ => 1 };
            string reg = sz switch { 8 => "r9", 4 => "r9d", 2 => "r9w", _ => "r9b" };
            L($"    mov {reg}, [rcx+8]");
            L($"    cmp {reg}, [rdx+8]");
            L("    sete r8b");
            L(".no:");
            L("    movzx eax, r8b");
            L("    ret");
        }
        L("section .rodata");
        L("m12_rt_str_true: db 84,114,117,101,0");
        L("m12_rt_str_false: db 70,97,108,115,101,0");
        sb = core;
        foreach (var (sz, reg) in new[] { (1, "dl"), (2, "dx"), (4, "edx"), (8, "rdx") })
        {
            L($"global m12_rt_eq{sz}");
            L($"m12_rt_eq{sz}:                     ; x.Equals(T y): rcx = &x, rdx = y");
            L("    xor eax, eax");
            L($"    cmp [rcx], {reg}");
            L("    sete al");
            L("    ret");
        }
        L("");

        // ---- delegates: [+8] target (0 = static), [+16] function
        L("global m12_rt_dlg_ctor");
        L("m12_rt_dlg_ctor:                ; rcx = delegate, rdx = target object (or 0), r8 = function");
        L("    mov [rcx+8], rdx");
        L("    mov [rcx+16], r8");
        L("    ret");
        for (int n = 1; n <= X64Abi.MaxArgCount; n++)
        {
            // n = arguments including the delegate itself
            L($"global m12_rt_dlg_invoke{n}");
            L($"m12_rt_dlg_invoke{n}:");
            L("    test rcx, rcx");
            L("    jz m12_rt_throw_null");
            L("    mov rax, [rcx+16]");
            L("    mov r10, [rcx+8]");
            L("    test r10, r10");
            L("    jz .static");
            L("    mov rcx, r10                 ; closed over an instance: this = target");
            L("    jmp rax");
            L(".static:                         ; static target: every argument moves down one slot");
            L("    mov rcx, rdx");
            L("    mov rdx, r8");
            L("    mov r8, r9");
            if (n >= 5)
                L("    mov r9, [rsp+8]");
            for (int k = 0; k < n - 5; k++)
            {
                L($"    mov r11, [rsp+{16 + 8 * k}]");
                L($"    mov [rsp+{8 + 8 * k}], r11");
            }
            L("    jmp rax");
        }
        L("");

        // ---- array initializers (RuntimeHelpers.InitializeArray)
        L("global m12_rt_init_array");
        L("m12_rt_init_array:              ; rcx = array data, rdx = field data (its byte count at [rdx-8])");
        L("    mov rdi, rcx");
        L("    mov rsi, rdx");
        L("    mov rcx, [rdx-8]");
        L("    cld");
        L("    rep movsb");
        L("    ret");
        L("");

        if (!_isKernel)
        {
            // ---- hardware faults -> exceptions (user processes only). The
            // first try frame registers this handler with the kernel
            // (SYS_EX_HANDLER, user_sys.asm); a #DE or a null-page #PF with a
            // try frame active then resumes here instead of killing the process.
            L("extern m12_sys_ex_handler");
            L("global m12_ex_first_frame");
            L("m12_ex_first_frame:");
            L("    cmp byte [rel m12_ex_hw_registered], 0");
            L("    jne .r");
            L("    mov byte [rel m12_ex_hw_registered], 1");
            L("    lea rcx, [rel m12_rt_hw_fault]");
            L("    lea rdx, [rel m12_ex_sp]");
            L("    call m12_sys_ex_handler");
            L(".r:");
            L("    ret");
            L("global m12_rt_hw_fault");
            L("m12_rt_hw_fault:                ; rcx = CPU vector (0 = #DE, 14 = #PF), rdx = fault address");
            L("    cmp ecx, 0");
            L("    jne .pf");
            L("    lea rcx, [rel m12_rt_exobj_div0]");
            L("    jmp .t");
            L(".pf:");
            L("    lea rcx, [rel m12_rt_exobj_null]");
            L(".t:");
            L("    lea rdx, [rel m12_rt_unhandled_exception]");
            L("    jmp m12_rt_throw_runtime");
        }
        else
        {
            L("global m12_ex_first_frame");
            L("m12_ex_first_frame:");
            L("    ret");
        }

        L("section .data");
        L("align 8");
        foreach (var (name, type) in new[] { ("overflow", "OverflowException"), ("bounds", "IndexOutOfRangeException"),
                     ("null", "NullReferenceException"), ("cast", "InvalidCastException"), ("div0", "DivideByZeroException"), ("arith", "ArithmeticException") })
            L($"m12_rt_exobj_{name}: dq m12_type_System_{type}, 0   ; the runtime's {type} (header, no message)");
        L("section .bss");
        if (!_isKernel)
            L("m12_ex_hw_registered: resb 1");
        return (core.ToString(), fmt.ToString());
    }

    /// <summary>One lazy static constructor: m12_cctor_X runs the .cctor once
    /// (state byte m12_cctor_X_state: 0 -> 1 running -> 2 done; 1 returns at
    /// once - a recursive access sees the partly initialized statics, as ECMA
    /// has it). Its own file: only code touching the type links its .cctor.</summary>
    public static string EmitCctorFile(string b, string cctorLabel)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; ==== Automatic Generation: lazy static constructor - see compiler/AOT/ObjectModel.cs ====");
        sb.AppendLine("bits 64");
        sb.AppendLine($"extern {cctorLabel}");
        sb.AppendLine($"global {b}");
        sb.AppendLine($"global {b}_state");
        sb.AppendLine("section .text");
        sb.AppendLine($"{b}:");
        sb.AppendLine($"    cmp byte [rel {b}_state], 0");
        sb.AppendLine("    jne .r");
        sb.AppendLine($"    mov byte [rel {b}_state], 1");
        sb.AppendLine($"    call {cctorLabel}");
        sb.AppendLine($"    mov byte [rel {b}_state], 2");
        sb.AppendLine(".r:");
        sb.AppendLine("    ret");
        sb.AppendLine("section .bss");
        sb.AppendLine($"{b}_state: resb 1");
        return sb.ToString();
    }

    /// <summary>The RVA data of an array initializer field (ldtoken +
    /// RuntimeHelpers.InitializeArray): its byte count in the qword below the label.</summary>
    public static string EmitFieldDataFile(string label, byte[] data)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; ==== Automatic Generation: array initializer data ====");
        sb.AppendLine("bits 64");
        sb.AppendLine($"global {label}");
        sb.AppendLine("section .rodata");
        sb.AppendLine("align 8");
        sb.AppendLine($"    dq {data.Length}");
        sb.AppendLine($"{label}:");
        if (data.Length > 0)
            sb.AppendLine("    db " + string.Join(",", data));
        return sb.ToString();
    }

    private static string PrimName(string k) => k switch
    {
        "i4" => "Int32", "u4" => "UInt32", "i8" => "Int64", "u8" => "UInt64", "i2" => "Int16", "u2" => "UInt16",
        "i1" => "SByte", "u1" => "Byte", "bool" => "Boolean", _ => "Char",
    };
}
