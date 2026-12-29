using System.Reflection.Metadata;
using System.Text;
using M12.Abi;
using M12.AOT.CodeGen;
using M12.AOT.Compilation;
using M12.AOT.IL;
using M12.AOT.Output;

namespace M12.AOT.Metadata;

/// <summary>
/// The type descriptors as text: the unit's own types, the corlib types it
/// touched, its array types. What is in them the ObjectModel says (its class
/// comment has the layout) and the steps before; nothing is decided here.
/// </summary>
internal sealed class TypeDescriptorWriter(CompilationUnit unit, UnitTypes types, ObjectModel om)
{
    private readonly MetadataReader md = unit.Reader;

    /// <summary>
    /// The descriptor of every TypeDef, ONE FILE EACH (file name -> text):
    /// an ELF links a type's descriptor - and through its vtable slots its
    /// virtual methods - only when it really uses that type (newobj, a cast,
    /// a catch clause, a base or interface of such a type). `slotsOf` gives
    /// a TypeDef's vtable (labels; "m12_unbox_X" = a struct's own override
    /// reached through a box - its stub is emitted next to the descriptor).
    /// </summary>
    public List<(string Name, string Text)> EmitTypeFiles(IEnumerable<TypeDefinitionHandle> own, Func<TypeDefinitionHandle, string[]> slotsOf)
    {
        var files = new List<(string, string)>();
        foreach (var th in own)
        {
            var td = md.GetTypeDefinition(th);
            bool isIface = types.IsInterface.TryGetValue(th, out var i) && i;
            bool isValue = (types.IsStruct.TryGetValue(th, out var s) && s) || EnumTypes.Underlying.ContainsKey(th);
            var names = EnumNamesOf(th);
            int flags = (isIface ? ObjectABI.TYPE_FLAG_INTERFACE : 0) | (isValue ? ObjectABI.TYPE_FLAG_VALUE : 0) | (om.IsDelegateType(th) ? ObjectABI.TYPE_FLAG_DELEGATE : 0) | (names != null ? ObjectABI.TYPE_FLAG_ENUM : 0);
            int vsize = 0;
            if (types.StructSizes.TryGetValue(th, out var ssz))
                vsize = ssz;
            else if (EnumTypes.Underlying.TryGetValue(th, out byte ub))
                vsize = EnumTypes.PrimitiveSize(ub, out _, out _, out _);
            var ifaces = new SortedSet<string>(StringComparer.Ordinal);
            if (!isIface)
            {
                om.CollectInterfaces(th, ifaces);
                // closed variant interfaces the type converts to (an
                // IProduce<Animal> for an IProduce<Dog>; GenericVariance)
                foreach (var vd in om.VariantInterfacesOf?.Invoke(th) ?? Array.Empty<string>())
                    ifaces.Add(vd);
            }
            if (names != null)
            {
                ifaces.Add(ObjectModel.Weak + om.External("System", "IComparable"));
                ifaces.Add(ObjectModel.Weak + om.External("System", "IFormattable"));
            }
            string parent;
            if (isIface)
                parent = "0";
            else if (types.BaseOf.TryGetValue(th, out var b) && b.HasValue)
                parent = om.DescriptorOf(b.Value);
            else
            {
                var eb = om.ExternalBaseName(th) ?? ("System", "Object");
                parent = om.External(eb.Ns, eb.Name);
            }
            var d = new Desc(om.DescriptorOf(th), om.FullName(th), ObjectModel.TypeName(md.GetString(td.Name)), flags, vsize, ifaces.ToList(), parent, slotsOf(th))
                { Refl = om.ReflOf?.Invoke(th) ?? "0", Enum = names };
            files.Add((d.Label, DescriptorText(new[] { d })));
        }
        return files;
    }

    /// <summary>The synthetic descriptors of the external (corlib) types the
    /// unit touched, one file each: a program links those its code names (a
    /// descriptor is over 3 KB of slots, and its slots bring code - a primitive's
    /// the formatting routines).</summary>
    public List<(string Name, string Text)> EmitExternalTypes()
    {
        foreach (var (label, (ns, name)) in om.Externals.ToList())
            AddExternalParents(name);
        var descs = new List<Desc>();
        // naming a type's interfaces may bring more types in
        var done = new HashSet<string>(StringComparer.Ordinal);
        while (om.Externals.FirstOrDefault(e => !done.Contains(e.Key)) is { Key: not null } next)
        {
            var (label, (ns, name)) = next;
            done.Add(label);
            string? p = CorlibTypes.ParentOf(name) is string pn ? pn
                : (name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1]) ? null : "Object");
            bool isIface = p == null && name != "Object";
            int psz = ns == "System" ? CorlibTypes.PrimitiveSize(name, out _, out _) : 0;
            // an interface's descriptor is a name (isinst, castclass): no slots
            var slots = isIface ? Array.Empty<string>() : om.ExternalSlotsOf?.Invoke(ns + "." + name) ?? new[] { "0", "0", "0" };
            if (psz > 0 && name is "Double" or "Single" && om.BoxShimLabels.Count > 0)
            {
                // a boxed double / float: CorlibDouble / CorlibSingle's methods
                // (M12.CoreLib/CorlibNumbers.cs) through BoxedFloatRuntimeGenerator
                string k = name == "Double" ? "r8" : "r4";
                slots[0] = om.BoxShimLabels.ContainsKey($"{name}/ToString") ? $"m12_rt_box_tostring_{k}" : "m12_rt_obj_tostring";
                slots[1] = om.BoxShimLabels.ContainsKey($"{name}/Equals") ? $"m12_rt_box_equals_{k}" : "m12_rt_box_equals";
                slots[2] = om.BoxShimLabels.ContainsKey($"{name}/GetHashCode") ? $"m12_rt_box_hash_{k}" : "m12_rt_obj_hash";
            }
            else if (psz > 0)
            {
                string kind = CorlibTypes.PrimKind(name);
                slots[0] = $"m12_rt_box_tostring_{kind}";
                slots[1] = "m12_rt_box_equals";
                slots[2] = $"m12_rt_box_hash_{kind}";
            }
            else if (ns == "System" && name == "String")
            {
                // M12.CoreLib.CorlibString's methods (`this` is the string
                // itself); a unit without them (the EFI loader) has Object's
                slots[0] = om.StringSlotLabels.GetValueOrDefault("ToString", "m12_rt_obj_tostring");
                slots[1] = om.StringSlotLabels.GetValueOrDefault("Equals", "m12_rt_obj_equals");
                slots[2] = om.StringSlotLabels.GetValueOrDefault("GetHashCode", "m12_rt_obj_hash");
            }
            else if (!isIface)
            {
                slots[0] = CorlibTypes.IsExceptionName(name) ? om.ExceptionToString : "m12_rt_obj_tostring";
                slots[1] = "m12_rt_obj_equals";
                slots[2] = "m12_rt_obj_hash";
            }
            string parent = p == null || name == "Object" ? "0" : om.External("System", p);
            descs.Add(new Desc(label, ns.Length > 0 ? ns + "." + name : name, name,
                (isIface ? ObjectABI.TYPE_FLAG_INTERFACE : 0) | (psz > 0 ? ObjectABI.TYPE_FLAG_VALUE : 0) | (CorlibTypes.IsDelegateName(name) ? ObjectABI.TYPE_FLAG_DELEGATE : 0)
                    | (psz > 0 ? ObjectABI.TYPE_FLAG_PRIMITIVE : 0) | (isIface && IsPrimitiveInterface(ns + "." + name) ? ObjectABI.TYPE_FLAG_PRIMITIVE_IFACE : 0)
                    | (isIface && IsArrayInterface(ns, name) ? ObjectABI.TYPE_FLAG_ARRAY_IFACE : 0) | (isIface && IsStringInterface(ns + "." + name) ? ObjectABI.TYPE_FLAG_STRING_IFACE : 0),
                psz, om.ExternalInterfacesOf?.Invoke(ns + "." + name) ?? new List<string>(), parent, slots) { Refl = om.ExternalReflOf?.Invoke(label) ?? "0" });
        }
        // corlib generic interface instantiations (GenericInterfaceDescriptor)
        foreach (var (label, (ns, name, full)) in om.GenericInterfaces)
        {
            descs.Add(new Desc(label, ns.Length > 0 ? ns + "." + name : name, name,
                ObjectABI.TYPE_FLAG_INTERFACE | (IsArrayInterface(ns, name) ? ObjectABI.TYPE_FLAG_ARRAY_IFACE : 0) | (IsStringInterface(full) ? ObjectABI.TYPE_FLAG_STRING_IFACE : 0), 0, new List<string>(), "0", Array.Empty<string>()));
        }
        descs.Sort((x, y) => string.CompareOrdinal(x.Label, y.Label));
        return descs.Select(d => (d.Label, DescriptorText(new[] { d }))).ToList();
    }

    /// <summary>The unit's array type descriptors, one file each in section
    /// .data.m12_arrtypes. `gathered`: the linker script puts that section
    /// between m12_arrtypes_start and m12_arrtypes_end (build.sh make_ld,
    /// linker.ld); else - the EFI loader, linked without a script of ours - all
    /// of them in one file with the two labels. Call before EmitExternalTypes
    /// (it registers System.Array and the element types' synthetic
    /// descriptors).</summary>
    public List<(string Name, string Text)> EmitArrayTypes(bool gathered, string unitTag)
    {
        string array = om.External("System", "Array");
        string Text(IReadOnlyList<KeyValuePair<string, ObjectModel.ArrayElem>> types)
        {
            var defined = types.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
            var ext = new SortedSet<string>(StringComparer.Ordinal) { array, om.External("System", "String") };
            foreach (var (_, e) in types)
            {
                ext.Add(e.Desc);
                if (e.IsValue && e.Reduced is string r)
                    ext.Add(r);
                if (e.BoxLayout is string bl)
                    ext.Add(bl);
                if (e.NullableOf != "0")
                    ext.Add(e.NullableOf);
            }
            ext.ExceptWith(defined);
            var sb = new StringBuilder();
            sb.AppendLine("; ==== Automatic Generation: array type descriptor(s) (TypeDescriptorWriter.EmitArrayTypes, docs/CompilerFeatures.md §2) ====");
            sb.AppendLine("bits 64");
            foreach (var e in ext)
                sb.AppendLine($"extern {e}");
            foreach (var (label, _) in types)
                sb.AppendLine($"global {label}");
            var weak = new HashSet<string>(StringComparer.Ordinal);
            var withIfaces = new HashSet<string>(StringComparer.Ordinal);
            sb.AppendLine(OutputSections.Constants);
            foreach (var (label, e) in types)
            {
                sb.Append(StaticDataGenerator.StringObject($"{label}_fullname", e.FullName + ObjectModel.Brackets(e.Rank)));
                sb.Append(StaticDataGenerator.StringObject($"{label}_name", e.ShortName + ObjectModel.Brackets(e.Rank)));
                if (om.ArrayInterfacesOf?.Invoke(e) is { Count: > 0 } ai)
                {
                    foreach (var i in ai)
                        if (weak.Add(ObjectModel.StrongName(i)))
                            sb.AppendLine($"extern {ObjectModel.StrongName(i)}:weak");
                    sb.AppendLine("align 8");
                    sb.AppendLine($"{label}_ifaces: dq {ai.Count}, {string.Join(", ", ai.Select(ObjectModel.StrongName))}");
                    withIfaces.Add(label);
                }
            }
            sb.AppendLine(gathered ? OutputSections.ArrayTypes : OutputSections.Data);
            if (!gathered)
            {
                sb.AppendLine("align 8");
                sb.AppendLine($"global {OutputSections.ArrayTypesStart}");
                sb.AppendLine($"global {OutputSections.ArrayTypesEnd}");
                sb.AppendLine($"{OutputSections.ArrayTypesStart}:");
            }
            foreach (var (label, e) in types)
            {
                sb.AppendLine(TypeWords("0", label + "_fullname", label + "_name", ObjectABI.TYPE_FLAG_ARRAY, 0, withIfaces.Contains(label) ? label + "_ifaces" : "0", array));
                sb.AppendLine($"{label}:");
                sb.AppendLine(Words(ObjectABI.ATYPE_ELEMENT, ObjectABI.ATYPE_END, (ObjectABI.ATYPE_ELEMENT, e.Desc), (ObjectABI.ATYPE_RANK, e.Rank.ToString()),
                    (ObjectABI.ATYPE_REDUCED, e.IsValue ? e.Reduced ?? e.Desc : "0"), (ObjectABI.ATYPE_BOX_LAYOUT, e.BoxLayout ?? "0"),
                    (ObjectABI.ATYPE_NULLABLE_OF, e.NullableOf), (ObjectABI.ATYPE_NULLABLE_AT, e.NullableAt.ToString())) + "   ; element type, rank, 0 = reference element, else its reduced type; a struct element's box layout (0 = no references known); Nullable<X>: X (its box layout, not Nullable's), the value's offset");
            }
            if (!gathered)
            {
                sb.AppendLine($"{OutputSections.ArrayTypesEnd}:");
                sb.AppendLine("    dq 0");
            }
            return sb.ToString();
        }
        return gathered
            ? om.ArrayTypes.Select(t => (t.Key, Text(new[] { t }))).ToList()
            : new List<(string, string)> { ($"m12_arraytypes_{unitTag}", Text(om.ArrayTypes.ToList())) };
    }

    // `dq` of the words from offset `from` up to `to`, each at its offset of
    // abi/ObjectABI.inc whatever order the caller names them in.
    private static string Words(int from, int to, params (int At, string Word)[] words)
    {
        Array.Sort(words, (a, b) => a.At.CompareTo(b.At));
        for (int i = 0; i < words.Length; i++)
            if (words[i].At != from + 8 * i)
                throw new InvalidOperationException($"abi/ObjectABI.inc: no word or two words at {from + 8 * i}");
        if (from + 8 * words.Length != to)
            throw new InvalidOperationException($"abi/ObjectABI.inc: the words from {from} end at {from + 8 * words.Length}, not at {to}");
        return "    dq " + string.Join(", ", words.Select(w => w.Word));
    }

    // the words below a descriptor's label, but for an enum's table (the lowest, only an enum has it)
    private static string TypeWords(string reflection, string fullName, string name, int flags, int valueSize, string interfaces, string parent) =>
        Words(ObjectABI.TYPE_ENUM_TABLE + 8, ObjectABI.TYPE_SLOTS, (ObjectABI.TYPE_REFLECTION, reflection), (ObjectABI.TYPE_FULL_NAME, fullName), (ObjectABI.TYPE_NAME, name),
            (ObjectABI.TYPE_FLAGS, flags.ToString()), (ObjectABI.TYPE_VALUE_SIZE, valueSize.ToString()), (ObjectABI.TYPE_INTERFACES, interfaces), (ObjectABI.TYPE_PARENT, parent));

    // Descriptor records; every label not defined in this same text is extern.
    private string DescriptorText(IReadOnlyList<Desc> descs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; ==== Automatic Generation: type descriptor(s) (= vtables) - see compiler/M12.AOT/Common/Metadata/TypeDescriptorWriter.cs ====");
        sb.AppendLine("bits 64");
        var defined = new HashSet<string>(descs.Select(x => x.Label));
        var ext = new SortedSet<string>(StringComparer.Ordinal);
        var stubs = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var d in descs)
        {
            foreach (var sl in d.Slots)
            {
                if (sl == "0" || sl[0] == ObjectModel.Weak)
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
                if (il[0] != ObjectModel.Weak && !defined.Contains(il))
                    ext.Add(il);
        }
        foreach (var t in stubs)
            ext.Add(t);
        if (descs.Count > 0 && !defined.Contains(om.External("System", "String")))
            ext.Add(om.External("System", "String"));    // the names below are string objects
        foreach (var e in ext)
            sb.AppendLine($"extern {e}");
        // the reflection tables: weak - linked only into a program that asks
        // for them (build.sh link_user_program), else 0
        foreach (var d in descs)
            if (d.Refl != "0")
                sb.AppendLine($"extern {d.Refl}:weak");
        foreach (var w in descs.SelectMany(d => d.Slots.Concat(d.Interfaces)).Where(s => s[0] == ObjectModel.Weak).Distinct().OrderBy(s => s, StringComparer.Ordinal))
            sb.AppendLine($"extern {w.Substring(1)}:weak");
        foreach (var d in descs)
            sb.AppendLine($"global {d.Label}");
        sb.AppendLine(OutputSections.Constants);
        var strLabel = new Dictionary<string, string>();
        string Str(string owner, string s, string tag)
        {
            if (strLabel.TryGetValue(s, out var l))
                return l;
            l = $"{owner}_{tag}";
            strLabel[s] = l;
            sb.Append(StaticDataGenerator.StringObject(l, s));
            return l;
        }
        foreach (var d in descs)
        {
            Str(d.Label, d.FullName, "fullname");
            Str(d.Label, d.ShortName, "name");
            if (d.Interfaces.Count > 0)
            {
                sb.AppendLine("align 8");
                sb.AppendLine($"{d.Label}_ifaces: dq {d.Interfaces.Count}, {string.Join(", ", d.Interfaces.Select(ObjectModel.StrongName))}");
            }
            if (d.Enum is { } en)
            {
                for (int i = 0; i < en.Items.Count; i++)
                    Str(d.Label, en.Items[i].Name, "e" + i);
                sb.AppendLine("align 8");
                sb.AppendLine($"{d.Label}_enum: dq {(en.Flags ? 1 : 0)}, {en.Code}, {en.Items.Count}");
                foreach (var (v, n) in en.Items)
                    sb.AppendLine($"    dq {v}, {strLabel[n]}");
            }
        }
        // a section of their own, gathered by the linker script: a Type IS its
        // descriptor, and the runtime tells one from an object by its address
        // (m12_rt_is_type)
        sb.AppendLine(OutputSections.Types);
        foreach (var d in descs)
        {
            if (d.Enum != null)
                sb.AppendLine($"    dq {d.Label}_enum");
            sb.AppendLine(TypeWords(d.Refl, strLabel[d.FullName], strLabel[d.ShortName], d.Flags, d.ValueSize, d.Interfaces.Count > 0 ? d.Label + "_ifaces" : "0", d.Parent));
            sb.AppendLine($"{d.Label}:");
            foreach (var sl in d.Slots)
                sb.AppendLine($"    dq {ObjectModel.StrongName(sl)}");
            if (d.Slots.Length == 0)
                sb.AppendLine("    dq 0");
        }
        if (stubs.Count > 0)
        {
            // a struct's own override reached through a box: `this` must be
            // the value inside it (8 bytes past the header)
            sb.AppendLine(OutputSections.Code);
            foreach (var target in stubs)
            {
                foreach (string line in unit.Stubs.UnboxThunk("m12_unbox_" + target, target))
                    sb.AppendLine(line);
            }
        }
        return sb.ToString();
    }

    private void AddExternalParents(string name)
    {
        string? n = name;
        for (int guard = 0; n != null && guard < 16; guard++)
        {
            if (CorlibTypes.ParentOf(n) is not string p)
                break;
            om.External("System", p);
            n = p;
        }
    }

    // The corlib interfaces a .NET array implements (ECMA II.14.2, the
    // runtime's SZArrayHelper) and a Magnos array does not: a test of an array
    // against one throws NotSupportedException instead of a wrong `false`
    // (ObjectABI.TYPE_FLAG_ARRAY_IFACE; m12_rt_iface_miss). A unit with M12.CoreLib.Bcl's
    // SzArray has the collection ones (om.ArrayInterfacesOf).
    private bool IsArrayInterface(string ns, string name) =>
        (ns == "System.Collections" && name is "IStructuralComparable" or "IStructuralEquatable")
        || (ns == "System" && name == "ICloneable")
        || (om.ArrayInterfacesOf == null && ns == "System.Collections" && name is "IEnumerable" or "ICollection" or "IList")
        || (om.ArrayInterfacesOf == null && ns == "System.Collections.Generic" && name is "IEnumerable`1" or "ICollection`1" or "IList`1" or "IReadOnlyList`1" or "IReadOnlyCollection`1");

    // The same for System.String and the primitives: those of the interfaces
    // below that the unit implements (om.ExternalInterfacesOf: M12.CoreLib.Bcl,
    // C# roadmap 4.1.2) are in the type's list and found there first; the test
    // of one it does not (IConvertible, ...) throws, never a wrong `false`.
    // `full`: the name with its type arguments - string is an
    // IComparable<string>, not an IComparable<int>.
    private bool IsPrimitiveInterface(string full) => full is "System.IConvertible" || (om.ArrayInterfacesOf == null && full is "System.IComparable" or "System.IFormattable")
        || full is "System.ISpanFormattable" or "System.IUtf8SpanFormattable";

    private static bool IsStringInterface(string full) => full is "System.IComparable" or "System.IConvertible" or "System.ICloneable"
        or "System.Collections.IEnumerable" or "System.IComparable`1<System.String>" or "System.IEquatable`1<System.String>"
        or "System.Collections.Generic.IEnumerable`1<System.Char>" or "System.IParsable`1<System.String>" or "System.ISpanParsable`1<System.String>";

    // Refl: the label of the type's reflection table (Metadata/ReflectionTables.cs), referenced
    // WEAKLY from d-56 - "0" for none (C# roadmap 2.7)
    private sealed record Desc(string Label, string FullName, string ShortName, int Flags, int ValueSize, List<string> Interfaces, string Parent, string[] Slots)
    {
        public string Refl { get; init; } = "0";
        public EnumNames? Enum { get; init; }
    }

    // An enum's constants for Enum.ToString / Parse / GetNames ... (M12.CoreLib.Bcl.
    // CorlibEnum reads it from d-64): flags (1 = [Flags]), the
    // underlying type's element code (ECMA-335 II.23.1.16), the count, then
    // (value extended to 64 bits, name) by value, unsigned, as .NET sorts them.
    private sealed record EnumNames(bool Flags, byte Code, List<(long Value, string Name)> Items);

    private EnumNames? EnumNamesOf(TypeDefinitionHandle th)
    {
        if (!om.HasEnumNames || !EnumTypes.Underlying.TryGetValue(th, out byte code))
            return null;
        var td = md.GetTypeDefinition(th);
        var items = new List<(long Value, string Name)>();
        foreach (var fh in td.GetFields())
        {
            var fd = md.GetFieldDefinition(fh);
            if ((fd.Attributes & System.Reflection.FieldAttributes.Literal) == 0 || fd.GetDefaultValue().IsNil)
                continue;
            var r = md.GetBlobReader(md.GetConstant(fd.GetDefaultValue()).Value);
            long v = code switch
            {
                0x02 or 0x05 => r.ReadByte(), 0x04 => r.ReadSByte(), 0x03 or 0x07 => r.ReadUInt16(), 0x06 => r.ReadInt16(),
                0x08 => r.ReadInt32(), 0x09 => r.ReadUInt32(), _ => r.ReadInt64(),
            };
            items.Add((v, md.GetString(fd.Name)));
        }
        bool flags = td.GetCustomAttributes().Any(a => md.GetCustomAttribute(a).Constructor is { Kind: HandleKind.MemberReference } c
            && md.GetMemberReference((MemberReferenceHandle)c).Parent is { Kind: HandleKind.TypeReference } t
            && Sig.TypeRefNames[(TypeReferenceHandle)t] == ("System", "FlagsAttribute"));
        return new EnumNames(flags, code, items.OrderBy(i => (ulong)i.Value).ToList());
    }
}
