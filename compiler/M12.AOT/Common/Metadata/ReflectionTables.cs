using M12.AOT.CodeGen;
using M12.AOT.Output;
using System.Text;

using static M12.Abi.ReflectionABI;

namespace M12.AOT.Metadata;

/// <summary>
/// Reflection tables (C# roadmap 2.7; docs/CompilerFeatures.md
/// "Reflection"). One table per type of a unit that uses reflection
/// (M12.User: it has M12.CoreLib/Reflection), in a file of its own,
/// label <c>&lt;descriptor&gt;__refl</c>. The descriptor points at it from
/// d-56 through a WEAK reference: a program links the tables only when it
/// asks for them (build.sh link_user_program: a program with
/// M12.CoreLib's reflection code is relinked with -u for the table of
/// every descriptor it has, until no new one comes in). The table names the
/// type's members and points at their code, so linking it links them.
///
/// The layout is abi/ReflectionABI.inc, which M12.CoreLib/Reflection/CorlibReflection.cs reads too.
///
/// Every member is there, public or not (roadmap 4.3); the lookups choose
/// (BindingFlags). A type of the class library itself (M12.CoreLib, under
/// its corlib name) has its public ones, and their code WEAKLY: a program that
/// reflects does not link the whole library; a method it does not use has no
/// code (Invoke says so). m12_refl_index: the table's address, gathered by the
/// linker script - the types Type.GetType(string) and MakeGenericType know.
/// A descriptor "0" is a type Magnos cannot name (a type parameter, a
/// pointer, a corlib generic instantiation): reading it throws
/// NotSupportedException.
/// </summary>
public static class ReflectionTables
{
    public sealed record TypeRefInfo(string Desc, int Kind);

    public sealed record MethodRec(string Name, string Entry, int Flags, int VSlot, TypeRefInfo Ret, List<ParamRec> Params, string SigKey)
    {
        public string Factory { get; init; } = "0";
        public int Attributes { get; init; }
    }

    public sealed record ParamRec(string Name, TypeRefInfo Type, int Attributes = 0);

    public sealed record FieldRec(string Name, TypeRefInfo Type, int Flags, int Offset, string StaticAddr, long ConstBits)
    {
        public string Factory { get; init; } = "0";
        public int Attributes { get; init; }
    }

    public sealed record PropRec(string Name, TypeRefInfo Type, int Getter, int Setter, int IndexCount)
    {
        public string Factory { get; init; } = "0";
        public int Attributes { get; init; }
    }

    public sealed record TypeTable(string Desc, int Flags, int Size, string Layout, string Ctor, string Cctor,
        List<MethodRec> Methods, List<FieldRec> Fields, List<PropRec> Props, List<string> TypeArgs, int EnumKind)
    {
        public List<MethodRec> Ctors { get; init; } = new();
        public List<string> Interfaces { get; init; } = new();
        public string Factory { get; init; } = "0";
        public string Definition { get; init; } = "0";
        public string Declaring { get; init; } = "0";
        public int Attributes { get; init; }
    }

    public static string Label(string desc) => desc + OutputSections.ReflectionSuffix;

    public static string Emit(string stringDescriptor, TypeTable t)
    {
        string me = Label(t.Desc);
        var sb = new StringBuilder();
        sb.AppendLine($"; ==== Automatic Generation: reflection table of {t.Desc} (compiler/M12.AOT/Common/Metadata/ReflectionTables.cs) ====");
        sb.AppendLine("bits 64");
        var ext = new SortedSet<string>(StringComparer.Ordinal);
        var weak = new SortedSet<string>(StringComparer.Ordinal);
        bool library = (t.Flags & RTYPE_FLAG_LIBRARY) != 0;
        void UseCode(string l)
        {
            if (library && l != "0" && l.Length > 0)
                weak.Add(l);
            else
                Use(l);
        }
        void Use(string l)
        {
            if (l != "0" && l.Length > 0)
                ext.Add(l);
        }
        Use(t.Desc);
        Use(stringDescriptor);     // the names
        Use(t.Layout);
        UseCode(t.Ctor);
        UseCode(t.Cctor);
        Use(t.Factory);
        Use(t.Definition);
        Use(t.Declaring);
        foreach (var a in t.TypeArgs.Concat(t.Interfaces))
            Use(a);
        foreach (var m in t.Methods.Concat(t.Ctors))
        {
            UseCode(m.Entry);
            Use(m.Factory);
            Use(m.Ret.Desc);
            foreach (var p in m.Params)
                Use(p.Type.Desc);
        }
        foreach (var f in t.Fields)
        {
            Use(f.Type.Desc);
            UseCode(f.StaticAddr);
            Use(f.Factory);
        }
        foreach (var p in t.Props)
        {
            Use(p.Type.Desc);
            Use(p.Factory);
        }
        foreach (var e in ext)
            sb.AppendLine($"extern {e}");
        foreach (var w in weak.Except(ext))
            sb.AppendLine($"extern {w}:weak");
        sb.AppendLine($"global {me}");

        // names
        sb.AppendLine(OutputSections.Constants);
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        string Str(string s)
        {
            if (strings.TryGetValue(s, out var l))
                return l;
            l = $"{me}_s{strings.Count}";
            strings[s] = l;
            sb.Append(StaticDataGenerator.StringObject(l, s));
            return l;
        }
        foreach (var m in t.Methods.Concat(t.Ctors))
        {
            Str(m.Name);
            Str(m.SigKey);
            foreach (var p in m.Params)
                Str(p.Name);
        }
        foreach (var f in t.Fields)
            Str(f.Name);
        foreach (var p in t.Props)
            Str(p.Name);

        sb.AppendLine("align 8");
        string Or0(string l) => l.Length == 0 ? "0" : l;
        sb.AppendLine($"{me}:");
        string At(int count, string part) => count > 0 ? me + part : "0";
        sb.AppendLine(Record(RTYPE_BYTES,
            (RTYPE_DESCRIPTOR, t.Desc), (RTYPE_FLAGS, t.Flags), (RTYPE_SIZE, t.Size), (RTYPE_LAYOUT, Or0(t.Layout)),
            (RTYPE_CTOR, Or0(t.Ctor)), (RTYPE_CCTOR, Or0(t.Cctor)),
            (RTYPE_METHODS, t.Methods.Count), (RTYPE_METHODS_AT, At(t.Methods.Count, "_m")),
            (RTYPE_FIELDS, t.Fields.Count), (RTYPE_FIELDS_AT, At(t.Fields.Count, "_f")),
            (RTYPE_PROPERTIES, t.Props.Count), (RTYPE_PROPERTIES_AT, At(t.Props.Count, "_p")),
            (RTYPE_ARGUMENTS, t.TypeArgs.Count), (RTYPE_ARGUMENTS_AT, At(t.TypeArgs.Count, "_g")),
            (RTYPE_ENUM_KIND, t.EnumKind),
            (RTYPE_CTORS, t.Ctors.Count), (RTYPE_CTORS_AT, At(t.Ctors.Count, "_c")),
            (RTYPE_INTERFACES, t.Interfaces.Count), (RTYPE_INTERFACES_AT, At(t.Interfaces.Count, "_i")),
            (RTYPE_MAKER, Or0(t.Factory)), (RTYPE_DEFINITION, Or0(t.Definition)), (RTYPE_DECLARING, Or0(t.Declaring)), (RTYPE_ATTRIBUTES, t.Attributes)));
        Methods("m", t.Methods);
        Methods("c", t.Ctors);
        void Methods(string kind, List<MethodRec> list)
        {
            if (list.Count == 0)
                return;
            sb.AppendLine($"{me}_{kind}:");
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                sb.AppendLine($"{me}_{kind}{i}:");
                sb.AppendLine(Record(RMETHOD_BYTES,
                    (RMETHOD_NAME, Str(m.Name)), (RMETHOD_CODE, Or0(m.Entry)), (RMETHOD_FLAGS, m.Flags), (RMETHOD_SLOT, m.VSlot),
                    (RMETHOD_RETURN_TYPE, m.Ret.Desc), (RMETHOD_RETURN_KIND, m.Ret.Kind),
                    (RMETHOD_PARAMETERS, m.Params.Count), (RMETHOD_PARAMETERS_AT, At(m.Params.Count, $"_{kind}{i}_p")),
                    (RMETHOD_KEY, Str(m.SigKey)), (RMETHOD_MAKER, Or0(m.Factory)), (RMETHOD_ATTRIBUTES, m.Attributes), (RMETHOD_UNUSED, 0)));
            }
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (m.Params.Count == 0)
                    continue;
                sb.AppendLine($"{me}_{kind}{i}_p:");
                foreach (var p in m.Params)
                    sb.AppendLine(Record(RPARAM_BYTES,
                        (RPARAM_NAME, Str(p.Name)), (RPARAM_TYPE, p.Type.Desc), (RPARAM_KIND, p.Type.Kind), (RPARAM_ATTRIBUTES, p.Attributes)));
            }
        }
        if (t.Fields.Count > 0)
        {
            sb.AppendLine($"{me}_f:");
            foreach (var f in t.Fields)
                sb.AppendLine(Record(RFIELD_BYTES,
                    (RFIELD_NAME, Str(f.Name)), (RFIELD_TYPE, f.Type.Desc), (RFIELD_KIND, f.Type.Kind), (RFIELD_FLAGS, (uint)f.Flags | (long)f.Attributes << 32),
                    (RFIELD_OFFSET, f.Offset), (RFIELD_STATIC, Or0(f.StaticAddr)), (RFIELD_CONSTANT, f.ConstBits), (RFIELD_MAKER, Or0(f.Factory))));
        }
        if (t.Props.Count > 0)
        {
            sb.AppendLine($"{me}_p:");
            foreach (var p in t.Props)
                sb.AppendLine(Record(RPROP_BYTES,
                    (RPROP_NAME, Str(p.Name)), (RPROP_TYPE, p.Type.Desc), (RPROP_KIND, p.Type.Kind),
                    (RPROP_GETTER, p.Getter >= 0 ? $"{me}_m{p.Getter}" : "0"), (RPROP_SETTER, p.Setter >= 0 ? $"{me}_m{p.Setter}" : "0"),
                    (RPROP_INDEXES, p.IndexCount), (RPROP_MAKER, Or0(p.Factory)), (RPROP_ATTRIBUTES, p.Attributes)));
        }
        if (t.TypeArgs.Count > 0)
            sb.AppendLine($"{me}_g: dq {string.Join(", ", t.TypeArgs)}");
        if (t.Interfaces.Count > 0)
            sb.AppendLine($"{me}_i: dq {string.Join(", ", t.Interfaces)}");
        sb.AppendLine(OutputSections.ReflectionIndex);
        sb.AppendLine($"    dq {me}");
        return sb.ToString();
    }

    // One record: every word where the contract has it, none missing.
    private static string Record(int bytes, params (int At, object Value)[] words)
    {
        for (int i = 0; i < words.Length; i++)
            if (words[i].At != 8 * i)
                throw new InvalidOperationException($"abi/ReflectionABI.inc: no word or two words at {8 * i} (a record of {bytes} bytes)");
        if (8 * words.Length != bytes)
            throw new InvalidOperationException($"abi/ReflectionABI.inc: a record of {bytes} bytes has {words.Length} words");
        return "    dq " + string.Join(", ", words.Select(w => w.Value));
    }

    /// <summary>System.Object's and System.ValueType's tables (their
    /// descriptors are the runtime's): the public members every class /
    /// struct inherits - ToString, Equals(object), GetHashCode (virtual: slots
    /// 0..2), GetType, and Object's static Equals(object, object) /
    /// ReferenceEquals. `new object()` is header + 8 (MethodCompiler.NewObjTarget).</summary>
    public static List<(string Name, string Text)> EmitObjectTables(string obj, string valueType, string stringDesc,
        string boolDesc, string intDesc, string typeDesc)
    {
        var str = new TypeRefInfo(stringDesc, RKIND_REF);
        var b = new TypeRefInfo(boolDesc, RKIND_BOOL);
        var i4 = new TypeRefInfo(intDesc, RKIND_I4);
        var o = new TypeRefInfo(obj, RKIND_REF);
        var ty = new TypeRefInfo(typeDesc, RKIND_REF);
        const int pubVirt = RMETHOD_FLAG_PUBLIC | RMETHOD_FLAG_VIRTUAL;
        List<MethodRec> Overrides(string ts, string eq, string hash) => new()
        {
            new MethodRec("ToString", ts, pubVirt, 0, str, new(), "ToString()"),
            new MethodRec("Equals", eq, pubVirt, 1, b, new() { new("obj", o) }, $"Equals({obj})"),
            new MethodRec("GetHashCode", hash, pubVirt, 2, i4, new(), "GetHashCode()"),
        };
        var objMethods = Overrides("m12_rt_obj_tostring", "m12_rt_obj_equals", "m12_rt_obj_hash");
        objMethods.Add(new MethodRec("GetType", "m12_rt_gettype", RMETHOD_FLAG_PUBLIC, -1, ty, new(), "GetType()"));
        objMethods.Add(new MethodRec("Equals", "m12_rt_obj_equals_static", RMETHOD_FLAG_PUBLIC | RMETHOD_FLAG_STATIC, -1, b,
            new() { new("objA", o), new("objB", o) }, $"Equals({obj},{obj})"));
        objMethods.Add(new MethodRec("ReferenceEquals", "m12_rt_obj_equals", RMETHOD_FLAG_PUBLIC | RMETHOD_FLAG_STATIC, -1, b,
            new() { new("objA", o), new("objB", o) }, $"ReferenceEquals({obj},{obj})"));
        var vtMethods = Overrides("m12_rt_obj_tostring", "m12_rt_box_equals", "m12_rt_box_hash_struct");
        return new()
        {
            (Label(obj), Emit(stringDesc, new TypeTable(obj, 0, 16, "0", "m12_rt_ex_ctor0", "0", objMethods, new(), new(), new(), 0))),
            (Label(valueType), Emit(stringDesc, new TypeTable(valueType, RTYPE_FLAG_ABSTRACT, 0, "0", "0", "0", vtMethods, new(), new(), new(), 0))),
        };
    }
}
