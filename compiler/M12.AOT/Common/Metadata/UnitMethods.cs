using M12.AOT.IL;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.CodeGen;
using M12.AOT.Compilation;
using M12.AOT.Intrinsics;
using static M12.AOT.Metadata.SignatureTypes;

namespace M12.AOT.Metadata;

/// <summary>
/// What the compiler knows of a method or of a corlib member the unit calls.
/// ArgCount: the arguments as the calling convention passes them - `this` and
/// the hidden buffer of a struct return included.
/// </summary>
internal readonly record struct MethodEntry(string Label, int ArgCount, bool ReturnsVoid, bool IsStatic, bool IsInstance, bool IsSupportedSig, bool IsVirtual);

/// <summary>
/// Step 2: the unit's methods - their labels and calling shape - and the
/// virtual slots: which exist, and which method fills which.
/// </summary>
internal sealed class UnitMethods(CompilationUnit unit, UnitTypes types, ObjectModel om)
{
    private readonly MetadataReader mdReader = unit.Reader;

    /// <summary>By token: every method of the unit, and every corlib member it names.</summary>
    public readonly Dictionary<int, MethodEntry> Info = new();

    // Virtual dispatch: every virtual instance method (of a class or of an
    // interface - both carry the same Virtual flag in metadata) gets one
    // global slot per (name, parameter count): every (name, parameter count)
    // that appears as virtual anywhere in this assembly has exactly one slot
    // number, whichever type declares it. Every concrete class (not an
    // interface, not a struct) gets a vtable with that many slots (TypeDescriptors,
    // once the whole hierarchy is known); each slot holds the nearest
    // implementation in that class's own inheritance chain (itself, or the
    // first base that defines it), so overriding works. A callvirt to an
    // interface method resolves the same way: its (name + parameter types) maps
    // to the same slot, and dispatch reads the vtable of the real `this`.
    // Interface methods never share a class's slot: a method of an interface
    // has the slot name + "|" + the interface (SlotNames.SlotName /
    // InterfaceSlotName: the interface's full name, or for a generic corlib
    // instantiation the instantiation), so a class's own `public int Current`
    // and its explicit `object IEnumerator.Current` are two slots. The
    // MethodImpl table fills an interface slot explicitly, the implicit-
    // implementation pass (InterfaceImplementations) with the type's method really named so.
    // The slot key's name carries the parameter types
    // (SlotNames.SlotSuffix: "Save(System.Int32)"), so overloads of one
    // parameter count have slots of their own; it was the bare name, and
    // F(int) / F(long) - or IStore<int>.Save / IStore<long>.Save - shared one.
    // The key is not the declaring type, so two unrelated virtual methods in
    // separate hierarchies with the same name and parameter types share one
    // slot (correct, since each vtable holds its own implementation; it only
    // widens every vtable).
    // System.Object's virtual methods own slots 0..2 in every unit (the
    // object model's defaults fill them for a type that does not override).
    public readonly Dictionary<(string Name, int ParamCount), int> Slots = new()
    {
        [("ToString", 0)] = 0,
        [("Equals(System.Object)", 1)] = 1,     // slot names carry parameter types (SlotNames.SlotSuffix)
        [("GetHashCode", 0)] = 2,
    };
    public readonly Dictionary<int, int> SlotOfToken = new();
    // an interface's slots in its method order: a closed interface's i-th
    // method is the i-th of every other instantiation of its definition
    // (the variance pass: IProduce<Animal>.Make <-> IProduce<Dog>.Make)
    public readonly Dictionary<TypeDefinitionHandle, List<(string Name, int ParamCount)>> InterfaceSlotsOf = new();
    public readonly Dictionary<TypeDefinitionHandle, Dictionary<(string Name, int ParamCount), string>> OwnVirtuals = new();
    // the abstract methods of classes: `abstract class A : I { public abstract void
    // F(); }` - I's slot is the derived class's override (ResolveIfaceImpl)
    public readonly HashSet<(TypeDefinitionHandle, (string, int))> AbstractSlots = new();
    // a class's (or struct's) own virtual methods with a body, by their own
    // metadata name only: the candidates of an implicit interface
    // implementation (an explicit `object IEnumerator.Current` is named
    // "System.Collections.IEnumerator.get_Current", never "get_Current")
    public readonly Dictionary<TypeDefinitionHandle, Dictionary<(string Name, int ParamCount), string>> OwnNamedVirtuals = new();
    // the interface slots each type fills itself through its MethodImpl rows
    public readonly Dictionary<TypeDefinitionHandle, Dictionary<(string Name, int ParamCount), string>> ExplicitImpls = new();
    // labels of sealed (`final`) virtual methods: an implicit implementation
    // that a derived class cannot override (C#'s non-virtual `public int Current`)
    public readonly HashSet<string> FinalLabels = new(StringComparer.Ordinal);
    // extern methods ([Intrinsic] / [Native], Intrinsics/MachineMethod.cs), by token
    public readonly Dictionary<int, MachineMethod> Machine = new();

    // Intrinsics outside this assembly (real BCL members, not one of M12's own
    // classes): the two that the C# lowering of `fixed (char* p = someString)`
    // may emit. Unlike the compiler's intrinsics table (which must also be declared, even
    // empty, as a TypeDefinition in this assembly), these are only
    // MemberReferences to corelib. Both lead to the first character
    // (ObjectABI.STR_CHARS; their routines are StringRuntimeGenerator's):
    //   - String.GetPinnableReference()
    //   - RuntimeHelpers.get_OffsetToStringData() (older lowering)
    // IsInstance is explicit here because, unlike there, there is no real
    // MethodDefinition whose Attributes.Static could be read.
    private static readonly Dictionary<(string Type, string Method), (string Label, int ArgCount, bool ReturnsVoid, bool IsInstance)> externalIntrinsics = new()
    {
        [("String", "GetPinnableReference")] = ("m12_rt_string_get_pinnable_reference", 1, false, true),
        [("RuntimeHelpers", "get_OffsetToStringData")] = ("m12_rt_offset_to_string_data", 0, false, false),
    };

    public void Collect()
    {
        var finalMethodLabels = ResolveLabels();
        foreach (var typeHandle in mdReader.TypeDefinitions)
        {
            var type = mdReader.GetTypeDefinition(typeHandle);
            string typeName = mdReader.GetString(type.Name);

            foreach (var methodHandle in type.GetMethods())
            {
                var method = mdReader.GetMethodDefinition(methodHandle);
                string methodName = mdReader.GetString(method.Name);

                bool isStatic = (method.Attributes & MethodAttributes.Static) != 0;
                bool isVirtual = (method.Attributes & MethodAttributes.Virtual) != 0;
                int paramCount = SigParamCount(mdReader, method);
                int argCountForCC = isStatic ? paramCount : paramCount + 1;
                bool returnsVoid = GetReturnsVoid(mdReader, method);
                int token = MetadataTokens.GetToken(methodHandle);

                // Namespace-qualified, collision-resolved label - already
                // computed by ResolveLabels (see SymbolMangler.cs).
                string label = finalMethodLabels[token];

                // A struct parameter of any size is supported (>8 bytes: passed
                // by reference and copied by the callee). A struct return >8
                // bytes is returned through a hidden buffer argument.
                bool hasStructReturn = MethodHasStructReturn(mdReader, method, types.StructSizes);
                // struct return >8 bytes: one hidden argument, LAST (so the IL's
                // own ldarg numbering is unchanged) - the caller's buffer
                if (hasStructReturn)
                    argCountForCC = argCountForCC + 1;

                bool isSupportedSig = argCountForCC <= unit.Target.Abi.MaxArgCount;

                if (unit.Options.Intrinsics.TryGetValue((typeName, methodName), out var intr))
                {
                    label = intr.Label;
                    argCountForCC = intr.ArgCount;
                    // (Found by the Verifier's typed stack simulation.)
                    // `returnsVoid` was already computed a few lines up from
                    // this method's REAL declared signature (GetReturnsVoid) -
                    // overriding it with the intrinsics table's own ReturnsVoid
                    // field is redundant when they agree and a real, silent bug
                    // when they don't. They didn't: Sys.WriteErr is declared
                    // `void WriteErr(string s)` but its table entry said `false`
                    // (non-void) - X64CodeGenerator would then push a phantom
                    // return value after every `Sys.WriteErr(...);` bare-
                    // statement call that the caller's IL never pops, an actual
                    // stack imbalance in the generated code. Harmless in
                    // practice only because this compiler's function epilogues
                    // restore rsp from rbp wholesale rather than balancing pops
                    // against pushes - the Verifier has no such excuse. The
                    // intrinsics table's ArgCount field is still a legitimate
                    // override (the real ABI arg count can genuinely differ
                    // from the C# declared parameter count); ReturnsVoid never
                    // has a reason to.
                    isSupportedSig = true;
                }

                // extern, or marked [Intrinsic] / [Native]: its attribute says what a
                // call becomes; a wrong one is an error in MethodCompiler.
                // (a row of the table above is the other way to have no body)
                else if (!om.IsDelegateType(typeHandle)
                    && Intrinsics.MachineMethod.Of(mdReader, method, unit.Target.Architecture, () => om.Names.SignatureOf(method)) is { } machine)
                {
                    Machine[token] = machine;
                    label = machine.Symbol ?? label;
                }

                // A delegate type's .ctor / Invoke are runtime-implemented (no IL
                // body): the generic stubs of the object-model runtime.
                if (om.IsDelegateType(typeHandle) && method.RelativeVirtualAddress == 0)
                {
                    if (methodName == ".ctor")
                        label = "m12_rt_dlg_ctor";
                    else if (methodName == "Invoke")
                        label = $"m12_rt_dlg_invoke{argCountForCC}";
                    isVirtual = false;
                }

                if (isVirtual && !isStatic)
                {
                    bool declaredByInterface = types.IsInterface.TryGetValue(typeHandle, out var di) && di;
                    // the slot name carries the parameter types (SlotNames.SlotSuffix):
                    // Save(System.Int32) and Save(System.Int64) are two slots
                    string slotMethod = methodName + om.Names.SlotSuffix(methodHandle);
                    var key = declaredByInterface ? (om.Names.InterfaceSlotName(slotMethod, typeHandle), paramCount) : (slotMethod, paramCount);
                    if (declaredByInterface)
                    {
                        if (!InterfaceSlotsOf.TryGetValue(typeHandle, out var islots))
                            InterfaceSlotsOf[typeHandle] = islots = new List<(string, int)>();
                        islots.Add(key);
                    }
                    if (!Slots.TryGetValue(key, out var slot))
                    {
                        slot = Slots.Count;
                        Slots[key] = slot;
                    }
                    SlotOfToken[token] = slot;
                    if (method.RelativeVirtualAddress == 0 && !declaredByInterface)
                        AbstractSlots.Add((typeHandle, key));

                    if (!OwnVirtuals.TryGetValue(typeHandle, out var owns))
                        OwnVirtuals[typeHandle] = owns = new Dictionary<(string, int), string>();
                    // An abstract / interface method (RelativeVirtualAddress == 0)
                    // has no body to jump to - only a real implementation takes
                    // part in the final vtable (TypeDescriptors).
                    if (method.RelativeVirtualAddress != 0)
                    {
                        owns[key] = label;
                        if (!declaredByInterface)
                        {
                            if (!OwnNamedVirtuals.TryGetValue(typeHandle, out var named))
                                OwnNamedVirtuals[typeHandle] = named = new Dictionary<(string, int), string>();
                            named[key] = label;
                            if ((method.Attributes & MethodAttributes.Final) != 0)
                                FinalLabels.Add(label);
                        }
                    }
                }

                Info[token] = new(label, argCountForCC, returnsVoid, isStatic, !isStatic, isSupportedSig, isVirtual);
            }
        }
        CollectExplicitImplementations();
    }

    // Compute every method/ctor/cctor's FINAL (collision-resolved) label
    // in one lightweight pre-pass, BEFORE the real step-2 loop runs -
    // the loop of Collect stores the label into Info[token] AND (for virtual
    // methods) into OwnVirtuals[...][key] a few lines apart; patching
    // two independent dictionaries after the fact, if a later collision-
    // resolution pass changed a label, would risk them disagreeing. Doing the
    // resolution first means that loop just looks up an already-final
    // string - see SymbolMangler.cs for the actual namespace+signature
    // disambiguation logic and why most labels never need more than the
    // namespace added.
    private Dictionary<int, string> ResolveLabels()
    {
        var baseLabelByToken = new Dictionary<int, string>();
        var isInstanceByToken = new Dictionary<int, bool>();
        foreach (var typeHandlePre in mdReader.TypeDefinitions)
        {
            var typePre = mdReader.GetTypeDefinition(typeHandlePre);
            string qNamePre = types.LabelName[typeHandlePre];
            foreach (var methodHandlePre in typePre.GetMethods())
            {
                var methodPre = mdReader.GetMethodDefinition(methodHandlePre);
                string methodNamePre = mdReader.GetString(methodPre.Name);
                bool isStaticPre = (methodPre.Attributes & MethodAttributes.Static) != 0;
                int tokenPre = MetadataTokens.GetToken(methodHandlePre);
                baseLabelByToken[tokenPre] = SymbolMangler.MethodBase(qNamePre, methodNamePre);
                isInstanceByToken[tokenPre] = !isStaticPre;
            }
        }
        return SymbolMangler.ResolveCollisions(baseLabelByToken, token =>
        {
            var handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(token);
            var m = mdReader.GetMethodDefinition(handle);
            var kinds = GetParamRefKinds(mdReader, m, types.StructSizes, isInstanceByToken[token], out var widths, out _, out _);
            int skip = isInstanceByToken[token] ? 1 : 0; // exclude the synthetic `this` slot
            return SymbolMangler.SignatureShorthand(kinds, widths, skip);
        });
    }

    // Explicit interface implementations (`void IDisposable.Dispose()`): the
    // body has its own mangled name, so the MethodImpl table says which
    // interface method it fills - that slot (the interface's own, never the
    // class's plain one) gets the body.
    private void CollectExplicitImplementations()
    {
        foreach (var typeHandle in mdReader.TypeDefinitions)
            foreach (var implHandle in mdReader.GetTypeDefinition(typeHandle).GetMethodImplementations())
            {
                var impl = mdReader.GetMethodImplementation(implHandle);
                if (impl.MethodBody.Kind != HandleKind.MethodDefinition)
                    continue;
                var bodyDef = mdReader.GetMethodDefinition((MethodDefinitionHandle)impl.MethodBody);
                if (bodyDef.RelativeVirtualAddress == 0 || !Info.TryGetValue(MetadataTokens.GetToken(impl.MethodBody), out var bodyInfo))
                    continue;
                (string, int) declKey;
                if (impl.MethodDeclaration.Kind == HandleKind.MethodDefinition)
                {
                    var dd = mdReader.GetMethodDefinition((MethodDefinitionHandle)impl.MethodDeclaration);
                    var declType = dd.GetDeclaringType();
                    string declName = mdReader.GetString(dd.Name) + om.Names.SlotSuffix((MethodDefinitionHandle)impl.MethodDeclaration);
                    declKey = (types.IsInterface.TryGetValue(declType, out var dIface) && dIface ? om.Names.InterfaceSlotName(declName, declType) : declName,
                               SigParamCount(mdReader, dd));
                }
                else if (impl.MethodDeclaration.Kind == HandleKind.MemberReference)
                {
                    var dr = mdReader.GetMemberReference((MemberReferenceHandle)impl.MethodDeclaration);
                    var db = mdReader.GetBlobReader(dr.Signature);
                    var dh = db.ReadSignatureHeader();
                    if (dh.IsGeneric)
                        db.ReadCompressedInteger();
                    declKey = (om.Names.SlotName((MemberReferenceHandle)impl.MethodDeclaration), db.ReadCompressedInteger());
                }
                else
                    continue;
                if (!Slots.ContainsKey(declKey))
                    Slots[declKey] = Slots.Count;
                if (!OwnVirtuals.TryGetValue(typeHandle, out var owns2))
                    OwnVirtuals[typeHandle] = owns2 = new Dictionary<(string, int), string>();
                owns2[declKey] = bodyInfo.Label;
                if (!ExplicitImpls.TryGetValue(typeHandle, out var expl))
                    ExplicitImpls[typeHandle] = expl = new Dictionary<(string, int), string>();
                expl[declKey] = bodyInfo.Label;
            }
    }

    // Step 2.5: MemberReferences to corlib methods. Two sources: the
    // externalIntrinsics whitelist above (String.GetPinnableReference /
    // RuntimeHelpers.get_OffsetToStringData), and everything the object
    // model implements (CorlibCalls.Map: Object/Type/Exception/
    // primitive methods, delegates, interface slots). Any other MemberRef
    // still fails when a method calling it is compiled ("outside this assembly").
    public void ResolveMemberReferences()
    {
        foreach (var mrefHandle in mdReader.MemberReferences)
        {
            var mref = mdReader.GetMemberReference(mrefHandle);
            if (mref.GetKind() != MemberReferenceKind.Method)
                continue;
            int extToken0 = MetadataTokens.GetToken(mrefHandle);
            bool viaTypeRef = mref.Parent.Kind == HandleKind.TypeReference;
            string extTypeName = viaTypeRef ? mdReader.GetString(mdReader.GetTypeReference((TypeReferenceHandle)mref.Parent).Name) : "";
            string extMethodName = mdReader.GetString(mref.Name);
            if (!viaTypeRef || !externalIntrinsics.ContainsKey((extTypeName, extMethodName)))
            {
                // corlib methods the object model implements (CorlibCalls.Map)
                if (CorlibCalls.Map(mdReader, om, mrefHandle, Slots) is { } em)
                {
                    // Func<Pair>.Invoke, IEnumerator<Pair>.Current: a struct >8
                    // bytes comes back through the hidden last argument here too
                    bool bigReturn = !StackSlot.Fits(MemberRefReturnStruct(mdReader, mrefHandle, types.StructSizes).Size);
                    string emLabel = bigReturn && em.Label.StartsWith("m12_rt_dlg_invoke") ? $"m12_rt_dlg_invoke{em.ArgCount + 1}" : em.Label;
                    Info[extToken0] = new(emLabel, em.ArgCount + (bigReturn ? 1 : 0), em.ReturnsVoid, !em.IsInstance, em.IsInstance, true, em.IsVirtual);
                    if (em.IsVirtual)
                        SlotOfToken[extToken0] = em.VirtualSlot;
                }
                continue;
            }

            if (!externalIntrinsics.TryGetValue((extTypeName, extMethodName), out var ext))
                continue;

            int extToken = MetadataTokens.GetToken(mrefHandle);
            Info[extToken] = new(ext.Label, ext.ArgCount, ext.ReturnsVoid, !ext.IsInstance, ext.IsInstance, true, false);
        }
    }
}
