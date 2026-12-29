using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.Compilation;
using M12.AOT.IL;
using M12.AOT.Output;

namespace M12.AOT.Metadata;

/// <summary>
/// Step 3.5: every type's descriptor (= vtable, ObjectModel.cs) - classes,
/// structs and enums (for boxing), interfaces (cast targets), delegates - and
/// the slots of corlib's types and of arrays.
/// </summary>
internal sealed class TypeDescriptors(CompilationUnit unit, UnitTypes types, ObjectModel om, UnitMethods methods, BclInterfaces bcl,
    GenericVariance variance, InterfaceImplementations implementations, TypeLayouts layouts, GcLayouts gc)
{
    private readonly MetadataReader mdReader = unit.Reader;

    public readonly Dictionary<TypeDefinitionHandle, string> LabelOf = new();
    public readonly Dictionary<TypeDefinitionHandle, string[]> TableOf = new();
    public readonly int SlotCount = methods.Slots.Count;
    /// <summary>slot -> the labels a call through it links</summary>
    public readonly Dictionary<int, List<string>> DispatchNeeds = new();
    /// <summary>slot -> what an array receiver calls</summary>
    public readonly Dictionary<int, string> ArrayDispatch = new();
    /// <summary>The longest table there can be; see AssignPlaces.</summary>
    public int PlaceCount { get; private set; }

    private readonly int[] placeOf = new int[methods.Slots.Count];
    private readonly List<(TypeDefinitionHandle Type, string?[] Slots)> logicalSlots = new();
    private readonly List<(string Type, string?[] Slots)> externalLogical = new();
    private readonly SortedSet<string> boxThunks = new(StringComparer.Ordinal);

    public void Build()
    {
        int messageSlot = methods.Slots.TryGetValue(("get_Message", 0), out int msgSlot) ? msgSlot : -1;
        FillOwnTypes(messageSlot);
        FillCorlibTypes();
        AssignPlaces();

        foreach (var (type, slots) in logicalSlots)
            TableOf[type] = Table(slots);
        var externalTables = externalLogical.ToDictionary(x => x.Type, x => Table(x.Slots), StringComparer.Ordinal);
        string[]? exceptionTable = null;
        if (messageSlot >= 0)
        {
            var es = new string?[SlotCount];
            es[messageSlot] = om.ExceptionMessage;
            exceptionTable = Table(es);
        }
        om.ExternalSlotsOf = full => externalTables.TryGetValue(full, out var et) ? et.ToArray()
            : exceptionTable != null && CorlibTypes.IsExceptionName(full.Substring(full.LastIndexOf('.') + 1)) ? exceptionTable.ToArray() : null;
        foreach (string bt in boxThunks)
            unit.Output.Write(OutputKind.Runtime, $"m12_boxthunk_{bt}",
                $"; ==== Automatic Generation: a boxed value's interface method: this = the box -> the value ====\nbits 64\nextern {bt}\nglobal m12_boxthunk_{bt}\n{OutputSections.Code}\n{string.Join("\n", unit.Stubs.UnboxThunk("m12_boxthunk_" + bt, bt))}\n");

        om.BoxLayoutOf = gc.LayoutOfBox;
        om.NullableOf = th =>
        {
            var td = mdReader.GetTypeDefinition(th);
            if (mdReader.GetString(td.Namespace) != "M12.CoreLib" || !mdReader.GetString(td.Name).StartsWith("Nullable`1[", StringComparison.Ordinal)
                || !Generics.GenericInstantiator.LastClosedArgs.TryGetValue(MetadataTokens.GetToken(th), out var na))
                return null;
            var vf = td.GetFields().First(f => mdReader.GetString(mdReader.GetFieldDefinition(f).Name) == "value");
            return (om.DescriptorOfType(MetadataTokens.EntityHandle(na[0])), gc.LayoutOfBox(na[0]), layouts.FieldOffset[MetadataTokens.GetToken(vf)]);
        };
    }

    // For each global slot, walk from the type up to its root (UnitTypes.BaseOf):
    // the first type on the way with a real body (not an interface/abstract
    // declaration) for that (name, parameter count) wins - a real override.
    // Slots 0..2 nobody overrides get the System.Object defaults (a value
    // type's: the boxed-value defaults); any other unfilled slot is 0 (a
    // detectable null call - C# type checking means callvirt never reaches it).
    // A struct's own override is reached through a box, so its slot holds an
    // unboxing stub (m12_unbox_X: this += 8).
    private void FillOwnTypes(int messageSlot)
    {
        // a slot of a generic interface: the interface's definition ("Ns.I`1")
        var slotIfaceDef = new string?[SlotCount];
        foreach (var (sk, sv) in methods.Slots)
            if (sk.Name.IndexOf('|') is var bar and >= 0)
                slotIfaceDef[sv] = DefPart(variance.InterfaceNameOf(sk.Name.Substring(bar + 1)));
        string? enumToString = bcl.MethodFor("System.Enum", "", "ToString", t => methods.Info[t].Label);
        om.HasEnumNames = enumToString != null;
        var enumSlots = new List<(int Slot, string Impl)>();
        if (om.HasEnumNames)
            foreach (var ((sname, _), k) in methods.Slots)
            {
                int bar = sname.IndexOf('|');
                if (bar >= 0 && variance.InterfaceNameOf(sname.Substring(bar + 1)) is "System.IComparable" or "System.IFormattable"
                    && bcl.MethodFor("System.Enum", "", sname.Substring(0, bar), t => methods.Info[t].Label) is string impl)
                {
                    enumSlots.Add((k, impl));
                    DispatchNeeds[k] = new List<string> { impl };
                }
            }

        foreach (var typeHandle in mdReader.TypeDefinitions)
        {
            if (om.IsModuleType(typeHandle))
                continue;
            bool isValueHere = (types.IsStruct.TryGetValue(typeHandle, out var s) && s) || EnumTypes.Underlying.ContainsKey(typeHandle);

            var slots = new string[SlotCount];
            TypeDefinitionHandle? cur = typeHandle;
            while (cur.HasValue)
            {
                if (methods.OwnVirtuals.TryGetValue(cur.Value, out var owns))
                {
                    foreach (var kv in owns)
                    {
                        int slot = methods.Slots[kv.Key];
                        if (slots[slot] == null)
                            slots[slot] = isValueHere && !implementations.Defaults.Contains(kv.Value) ? "m12_unbox_" + kv.Value : kv.Value;
                    }
                }
                cur = types.BaseOf.TryGetValue(cur.Value, out var bh) ? bh : null;
            }
            if (CorlibTypes.IsExceptionName(om.RootExternalBase(typeHandle).Name))
            {
                slots[0] ??= om.ExceptionToString;
                if (messageSlot >= 0)
                    slots[messageSlot] ??= om.ExceptionMessage;
            }
            slots[0] ??= "m12_rt_obj_tostring";
            slots[1] ??= isValueHere ? "m12_rt_box_equals" : "m12_rt_obj_equals";
            slots[2] ??= isValueHere ? "m12_rt_box_hash_struct" : "m12_rt_obj_hash";
            // an enum: its constant's name, and System.Enum's interfaces
            // (M12.CoreLib.Bcl.CorlibEnum; C# roadmap 4.1)
            if (om.HasEnumNames && EnumTypes.Underlying.ContainsKey(typeHandle))
            {
                slots[0] = enumToString!;
                foreach (var (k, impl) in enumSlots)
                    slots[k] = ObjectModel.Weak + impl;
            }
            // a slot of another instantiation of a generic interface the type
            // implements, that nothing filled (a variance Magnos does not
            // resolve): it throws NotSupportedException, whatever else its place
            // in the table is used for
            if (implementations.Unfilled.TryGetValue(typeHandle, out var unfilled))
                foreach (int k in unfilled)
                    slots[k] ??= "m12_rt_slot_missing";
            bool selfIfaceType = types.IsInterface.TryGetValue(typeHandle, out var sit) && sit;
            if (!selfIfaceType)
            {
                var defs = new HashSet<string>(StringComparer.Ordinal);
                for (TypeDefinitionHandle? c = typeHandle; c.HasValue; c = types.BaseOf.TryGetValue(c.Value, out var ch) ? ch : null)
                    foreach (var ih in mdReader.GetTypeDefinition(c.Value).GetInterfaceImplementations())
                        if (DefPart(om.Names.TypeNameOf(mdReader.GetInterfaceImplementation(ih).Interface)) is string dn)
                            defs.Add(dn);
                if (defs.Count > 0)
                    for (int k = 3; k < SlotCount; k++)
                        if (slots[k] == null && slotIfaceDef[k] is string sd && defs.Contains(sd))
                            slots[k] = "m12_rt_slot_missing";
            }

            LabelOf[typeHandle] = om.DescriptorOf(typeHandle);
            logicalSlots.Add((typeHandle, slots));
        }
    }

    private static string? DefPart(string name)
    {
        int cut = name.IndexOfAny(new[] { '<', '[' });
        return cut > 0 ? name.Substring(0, cut) : null;
    }

    // The interface slots of corlib types: String and the primitives (their
    // boxes: a thunk takes `this` from the box to the value). Linked only with
    // a call through the slot (ObjectModel.Weak, DispatchNeeds).
    private void FillCorlibTypes()
    {
        foreach (string full in BclInterfaces.Types)
        {
            var slots = new string?[SlotCount];
            slots[0] = slots[1] = slots[2] = "0";       // Object's own: EmitExternalTypes
            foreach (var ((sname, _), k) in methods.Slots)
            {
                int bar = sname.IndexOf('|');
                if (bar < 0 || !bcl.TypeImplements(full, variance.InterfaceNameOf(sname.Substring(bar + 1)))
                    || bcl.MethodFor(full, variance.InterfaceNameOf(sname.Substring(bar + 1)), sname.Substring(0, bar), t => methods.Info[t].Label) is not string impl)
                    continue;
                if (full != "System.String")
                {
                    boxThunks.Add(impl);
                    impl = "m12_boxthunk_" + impl;
                }
                slots[k] = ObjectModel.Weak + impl;
                if (!DispatchNeeds.TryGetValue(k, out var needs))
                    DispatchNeeds[k] = needs = new List<string>();
                needs.Add(impl);
            }
            externalLogical.Add((full, slots));
        }
        foreach (var ((sname, _), k) in methods.Slots)
        {
            int bar = sname.IndexOf('|');
            if (bar >= 0 && bcl.ArrayMethodFor(variance.InterfaceNameOf(sname.Substring(bar + 1)), sname.Substring(0, bar), t => methods.Info[t].Label) is string am)
                ArrayDispatch[k] = am;
        }
    }

    // Slot numbers -> places in the tables: two slots share a place when no
    // type fills both (C# roadmap 4.1: every instantiation of every
    // collection interface has slots of its own, a type fills a few dozen of
    // the many hundred - a table is as long as its type's last filled place).
    // Slots 0..2 keep theirs (the runtime's routines name them).
    private void AssignPlaces()
    {
        int types = logicalSlots.Count + externalLogical.Count;
        var users = new List<int>[SlotCount];
        for (int k = 0; k < SlotCount; k++)
            users[k] = new List<int>();
        for (int t = 0; t < types; t++)
        {
            var s = t < logicalSlots.Count ? logicalSlots[t].Slots : externalLogical[t - logicalSlots.Count].Slots;
            for (int k = 0; k < SlotCount; k++)
                if (s[k] != null)
                    users[k].Add(t);
        }
        var places = new List<bool[]>();
        for (int k = 0; k < Math.Min(3, SlotCount); k++)
        {
            placeOf[k] = k;
            places.Add(new bool[types]);
        }
        foreach (int k in Enumerable.Range(3, Math.Max(0, SlotCount - 3)).OrderByDescending(k => users[k].Count).ThenBy(k => k))
        {
            int p = 3;
            while (p < places.Count && users[k].Any(t => places[p][t]))
                p++;
            if (p == places.Count)
                places.Add(new bool[types]);
            foreach (int t in users[k])
                places[p][t] = true;
            placeOf[k] = p;
        }
        PlaceCount = places.Count;
    }

    private string[] Table(string?[] logical)
    {
        int len = 3;
        for (int k = 3; k < logical.Length; k++)
            if (logical[k] != null)
                len = Math.Max(len, placeOf[k] + 1);
        var table = new string[len];
        for (int k = 0; k < logical.Length; k++)
            if (logical[k] is string l)
                table[placeOf[k]] = l;
        for (int p = 0; p < len; p++)
            table[p] ??= "0";
        return table;
    }

    /// <summary>The place in the tables of a virtual method's slot; -1: not virtual.</summary>
    public int PlaceOfToken(int token) => methods.Info.TryGetValue(token, out var pmi) && pmi.IsVirtual && methods.SlotOfToken.TryGetValue(token, out var ps) ? placeOf[ps] : -1;
}
