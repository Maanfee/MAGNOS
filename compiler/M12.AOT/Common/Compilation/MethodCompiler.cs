using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.CodeGen;
using M12.AOT.IL;
using M12.AOT.IR;
using M12.AOT.Metadata;
using M12.AOT.Output;
using M12.AOT.Targets;
using M12.AOT.Runtime;
using static M12.AOT.Compilation.MethodBodyReader;
using static M12.AOT.Metadata.MetadataQueries;
using static M12.AOT.Metadata.SignatureTypes;

namespace M12.AOT.Compilation;

/// <summary>
/// Step 5: every method with a body, from IL to one .asm file: decode, verify,
/// build the IR, optimize, generate (Targets/ICpuBackend.cs). A method
/// that cannot be compiled is reported and skipped, and the unit fails.
/// </summary>
internal sealed class MethodCompiler(CompilationUnit unit, UnitTypes types, ObjectModel om, UnitMethods methods, TypeLayouts layouts,
    GcLayouts gc, TypeDescriptors descriptors, StringLiterals literals, StaticConstructors constructors, StaticData statics,
    CorlibMethods corlib, RuntimeSymbols runtimeSymbols)
{
    private readonly MetadataReader mdReader = unit.Reader;
    private readonly RuntimeProfile runtime = unit.Runtime;

    private int compiled, skipped;
    public int HardSkipped { get; private set; }
    // the labels of the methods compiled (reflection tables point only at these)
    public readonly HashSet<string> CompiledLabels = new(StringComparer.Ordinal);

    // Real IRPhi nodes IRGraphBuilder.Build created across the unit - a
    // diagnostic, printed at the end.
    private int totalPhiCount;
    // SSA local optimization: Dominators -> SSA.PlacePhis/Rename -> ConstProp
    // -> CopyProp -> StrengthReduction -> CSE -> DceLocals -> phi strip, run per
    // method by SsaOptPipeline.TryRun behind two safety gates (every block
    // reachable; no local ever has its address taken) - see SsaOptPipeline.cs.
    // These counters are diagnostics.
    private int totalSsaMethodsOptimized, totalSsaMethodsSkippedUnreachable, totalSsaMethodsSkippedLocalAddr;
    private int totalSsaConstFolded, totalSsaCopiesPropagated, totalStrengthReduced, totalCseEliminated, totalCseTempsCreated;
    private int totalSsaStoresKilled, totalSsaPhisPlaced, totalSsaPhisStripped;

    public void CompileAll()
    {
        foreach (var typeHandle in mdReader.TypeDefinitions)
        {
            var type = mdReader.GetTypeDefinition(typeHandle);
            foreach (var methodHandle in type.GetMethods())
                CompileMethod(typeHandle, type, methodHandle);
        }
    }

    private void Skip(string method, string why)
    {
        Console.WriteLine($"[SKIPPED] {method}: {why}");
        skipped++;
        HardSkipped++;
    }

    private void CompileMethod(TypeDefinitionHandle typeHandle, TypeDefinition type, MethodDefinitionHandle methodHandle)
    {
        string typeName = mdReader.GetString(type.Name);
        var method = mdReader.GetMethodDefinition(methodHandle);
        string methodName = mdReader.GetString(method.Name);
        int token = MetadataTokens.GetToken(methodHandle);
        var info = methods.Info[token];

        if (methods.Machine.TryGetValue(token, out var machine))
        {
            if (machine.Error != null || !info.IsSupportedSig)
                Skip($"{typeName}.{methodName}", machine.Error ?? $"{info.ArgCount} arguments exceeds maximum {unit.Target.Abi.MaxArgCount}");
            else if (machine.Inline != null)
                Console.WriteLine($"[INTRINSIC] {typeName}.{methodName} = {string.Join("; ", machine.Inline.Lines)}");
            else
                Console.WriteLine($"[NATIVE] {typeName}.{methodName} -> {info.Label}");
            return;
        }
        if (method.RelativeVirtualAddress == 0)
            return;
        if (methodName == ".cctor")
        {
            // A static constructor that only stores constants into static
            // fields of this assembly (ldc.i4 X + stsfld, any number, any
            // order, then ret) is folded: the values go into
            // TypeLayouts.StaticInitialValue and step 7 writes them into .data, so
            // `= false` / `= true` / `= 5` runs no code at all. Any other
            // body (calls, newobj, strings, arrays, ...) is compiled like
            // any static void method and runs lazily (StaticConstructors.Lazy).
            var (allSimple, resolved) = constructors.Analyze(method);
            if (allSimple && resolved.Count > 0)
            {
                foreach (var kv in resolved)
                    layouts.StaticInitialValue[kv.Key] = kv.Value;
                Console.WriteLine($"[OK]     {typeName}.cctor: {resolved.Count} simple constant static-field initializer(s) resolved at compile time");
                skipped++;
                return;
            }
            if (allSimple)
            {
                // truly empty (just Nop*/Ret, nothing assigned) - nothing to fold, nothing to run.
                Console.WriteLine($"[OK]     {typeName}.cctor: empty, nothing to do");
                skipped++;
                return;
            }
            // Not a simple-constant pattern: compiled below like any
            // other method; it runs lazily through m12_cctor_* (StaticConstructors.Lazy).
            Console.WriteLine($"[OK]     {typeName}.cctor: has real side effects - compiled; runs lazily on first access (m12_cctor_*)");
        }
        if (unit.Options.Intrinsics.ContainsKey((typeName, methodName)))
        {
            // The body of this method (empty in C#) is not compiled: every
            // call goes straight to the hand-written runtime routine (e.g.
            // m12_rt_print). Compiling it too would define the same label
            // twice at link time.
            Console.WriteLine($"[INTRINSIC] {typeName}.{methodName} -> {info.Label} (Implemented in runtime.asm)");
            return;
        }

        if (methodName == "Finalize" && info.IsVirtual && info.ArgCount == 1)
        {
            // the collector runs no finalizers: a silent one would be a leak
            Skip($"{typeName}.{methodName}", $"a finalizer (~{typeName}) is not supported: nothing would run it - use IDisposable");
            return;
        }

        if (!info.IsSupportedSig)
        {
            Skip($"{typeName}.{methodName}", $"{info.ArgCount} arguments exceeds maximum {unit.Target.Abi.MaxArgCount} (including this). Method will be MISSING at link time — fix signature or split params.");
            return;
        }

        try
        {
            string asm = GenerateCode(typeHandle, type, typeName, method, methodName, info);
            string outFile = unit.Output.Write(OutputKind.Method, info.Label, asm);
            string methodType = info.IsInstance ? "instance" : "static";
            string virtualFlag = info.IsVirtual ? " [virtual]" : "";
            Console.WriteLine($"[OK]     {typeName}.{methodName} ({methodType}){virtualFlag} -> {outFile}");
            compiled++;
            CompiledLabels.Add(info.Label);
        }
        catch (Exception ex)
        {
            Skip($"{typeName}.{methodName}", $"{ex.Message} (method will be MISSING at link time)");
        }
    }

    private string GenerateCode(TypeDefinitionHandle typeHandle, TypeDefinition type, string typeName, MethodDefinition method, string methodName, MethodEntry info)
    {
        var body = unit.PeReader.GetMethodBody(method.RelativeVirtualAddress);
        var il = body.GetILContent();
        var instrs = ILReader.Decode(il.ToArray(), literals.Pool);
        literals.TakeUtf8Literals(instrs);

        bool isCtor = methodName == ".ctor";
        string? chainedCtorLabel = null;
        bool declIsStruct = types.IsStruct.TryGetValue(typeHandle, out var dis) && dis;
        if (isCtor && !declIsStruct)   // a struct constructor chains to nothing
        {
            // Every constructor starts with ldarg.0 + [arguments] + call:
            // either base() outside this assembly (usually
            // Object::.ctor, which does nothing and is dropped) or
            // this(...) / base(...) to a constructor of this assembly,
            // which runs. The decision is ProcessCtorChainCall's.
            var (body2, chainLabel) = ProcessCtorChainCall(instrs, methods.Info, layouts.ConstructedType, typeHandle, mdReader);
            instrs = body2;
            chainedCtorLabel = chainLabel;
        }

        int[] localSizes = GetLocalSizes(mdReader, body, types.StructSizes, out var localRefKinds, out var localWidths, out var localStructTokens);
        var argRefKinds = GetParamRefKinds(mdReader, method, types.StructSizes, info.IsInstance, out var argWidths, out var argStructTokens, out var argSizes);
        if (info.IsInstance && declIsStruct)
            argRefKinds[0] = GcRefKind.None;   // a struct method's `this` is a managed pointer, not an object

        // The try/catch/finally/fault regions of this method: the raw
        // EH metadata (fat method header, extra sections) is already
        // decoded by System.Reflection.Metadata; BuildEhRegions
        // translates it into the compiler's own model
        // (IL/ExceptionHandler.cs).
        var ehRegions = BuildEhRegions(body, typeName, methodName, om);
        if (ehRegions.Count > 0)
            runtime.Require(RuntimeCapability.ExceptionFrames);

        // (lightweight verification pass - see IL/Verifier.cs):
        // catches malformed IL (bad branch targets, out-of-range
        // arg/local indices, fall-off-the-end bodies) right here with
        // a clear IL-offset message, before X64CodeGenerator can turn
        // any of it into a silent miscompile or a cryptic NASM-stage
        // failure. Runs inside this method's existing try/catch, so a
        // verification failure is reported exactly like any other
        // NotSupportedException: [SKIPPED] + hard failure count.
        //
        // Typed stack simulation: ResolveCall / ResolveCtor and the closures
        // here take the same tokens the code generator's resolvers below do,
        // for the kind of a value instead of a label or an offset.
        GcRefKind currentReturnKind = GetReturnRefKind(mdReader, method, types.StructSizes, out bool currentReturnWide);
        // struct return types: this method's own, and a call target's
        // (intrinsics / external BCL never return structs)
        var currentReturnStruct = ReturnStructOf(mdReader, method.Signature, types.StructSizes);
        Verifier.Verify(
            $"{typeName}.{methodName}", instrs, info.ArgCount, localSizes.Length,
            argRefKinds, argWidths, argSizes, argStructTokens, localRefKinds, localWidths, localSizes, localStructTokens,
            currentReturnKind, currentReturnWide, info.ReturnsVoid, ehRegions,
            resolveCall: ResolveCall,
            resolveCtor: ResolveCtor,
            resolveFieldKind: token =>
            {
                var kind = GetFieldRefKind(mdReader, token, types.StructSizes, out var wide, out var size, out var signed, out var structToken, out var numericKind);
                return (kind, numericKind, size, signed, structToken);
            },
            resolveReturnStruct: VerifierReturn,
            currentReturnStruct: currentReturnStruct.StructToken != 0 ? currentReturnStruct : (ReturnFloatTok(mdReader, method.Signature, types.StructSizes), 8),
            resolveElemStruct: t =>
            {
                var eh = MetadataTokens.EntityHandle(t);
                if (eh.Kind == HandleKind.TypeDefinition && types.StructSizes.TryGetValue((TypeDefinitionHandle)eh, out int esz))
                    return (t, esz);
                return (0, 0);
            },
            entryDepths: out var entryDepths,
            exitDepths: out var exitDepths,
            resolveType: t => om.TypeOf(t).Verify,
            resolveCtorValue: t => layouts.ConstructedType.TryGetValue(t, out var vct) && types.IsStruct.TryGetValue(vct, out var vcs) && vcs
                ? om.TypeOf(MetadataTokens.GetToken(vct)).Verify.Value
                : null);

        // Pure control-flow geometry over the same, already-verified
        // instruction list (Verifier.Verify remains the sole
        // source of truth for stack-shape/type correctness) - now
        // consumed below (X64CodeGenerator iterates blocks in this
        // order instead of the old flat instrs list).
        var blocks = BasicBlockBuilder.Build(instrs, ehRegions);

        // X64CodeGenerator iterates
        // `blocks` and dispatches on each block's own emission-order
        // node list (irGraph) instead of switching on raw M12Op off
        // the flat instrs list - see X64CodeGenerator.cs's own class
        // doc comment and docs/EN/CompilerArchitecture.md's node-based
        // IR section for the full design (why this is scoped
        // per-block, and why it deliberately does not walk
        // Left/Right/Args to drive emission order).
        var irGraph = IRGraphBuilder.Build(blocks, ResolveCall, ResolveCtor, info.ReturnsVoid, entryDepths, out int methodPhiCount);
        totalPhiCount += methodPhiCount;

        Optimize(irGraph, blocks, ref localSizes);
        var rethrowSlots = TakeRethrowSlots(instrs, ehRegions, ref localSizes);

        // This method's own type's static constructor (X64Features.cs):
        // the .cctor itself skips the check; a precise (not
        // beforefieldinit) type's static methods and constructors run it.
        string? currentCctorBase = null, prologueCctorBase = null;
        if (constructors.Lazy.TryGetValue(typeHandle, out var ownCctor))
        {
            if (methodName == ".cctor")
                currentCctorBase = ownCctor.Base;
            else if ((type.Attributes & TypeAttributes.BeforeFieldInit) == 0 && (info.IsStatic || methodName == ".ctor"))
                prologueCctorBase = ownCctor.Base;
        }

        string? unmanagedEntry = Intrinsics.UnmanagedEntry.LabelOf(mdReader, method);
        if (unmanagedEntry != null)
        {
            int returnToken = currentReturnStruct.StructToken != 0 ? currentReturnStruct.StructToken : ReturnFloatTok(mdReader, method.Signature, types.StructSizes);
            CheckUnmanaged("[UnmanagedCallersOnly]", argStructTokens, returnToken, info.ReturnsVoid || currentReturnWide);
            if (info.ArgCount > 4)
                throw new NotSupportedException($"[UnmanagedCallersOnly]: {info.ArgCount} arguments, at most 4 are supported");
            if (argWidths.Take(info.ArgCount).Any(wide => !wide))      // the caller leaves the register's upper half undefined
                throw new NotSupportedException("[UnmanagedCallersOnly]: an argument narrower than 64 bits is not supported");
        }

        // The code-generation backend of the target's architecture
        // (Targets/ICpuBackend.cs): this method's IR, frame,
        // resolvers, EH regions, GC frame metadata and rethrow slots.
        var gen = CpuBackends.For(unit.Target.Architecture).CreateGenerator(new MethodCodeGenRequest
        {
            Label = info.Label,
            ArgCount = info.ArgCount,
            LocalSizes = localSizes,
            ReturnsVoid = info.ReturnsVoid,
            UnmanagedEntry = unmanagedEntry,
            Blocks = blocks,
            Emission = irGraph,
            InlineCodeOf = t => methods.Machine.TryGetValue(t, out var mm) ? mm.Inline : null,
            ResolveCallTarget = CallTarget,
            ResolveFieldOffset = OffsetOfField,
            ResolveNewObj = NewObjTarget,
            ResolveStringOffset = LabelOfString,
            ResolveStaticField = LabelOfStaticField,
            // initobj T: zero one value of T - a struct's size, a
            // primitive's or an enum's, or one reference (a class type:
            // `default(T)` of a generic method specialized to a class).
            ResolveInitobjSize = initobjToken => ResolveArrayElemSize(mdReader, initobjToken, types.StructSizes),
            ResolveArrayElemSize = elemToken => ResolveArrayElemSize(mdReader, elemToken, types.StructSizes),
            // A direct `call` (not callvirt) to an instance method is
            // refused unless its label is in this list. The exceptions:
            //   - `fixed (char* p = someString)` calls
            //     String.GetPinnableReference() directly (a safe
            //     intrinsic that only returns `this`);
            //   - this(...) / base(...) chained by this constructor, a
            //     direct call to another constructor.
            DirectInstanceCallAllowlist = chainedCtorLabel != null
                ? new HashSet<string> { "m12_rt_string_get_pinnable_reference", chainedCtorLabel }
                : new HashSet<string> { "m12_rt_string_get_pinnable_reference" },
            EhRegions = ehRegions,
            ArgStructCopyBytes = StructCopySizes(argStructTokens, argSizes),
            IlEntryDepths = entryDepths,
            IlExitDepths = exitDepths,
            // struct returns >8 bytes: hidden buffer (last argument)
            StructReturnSize = !StackSlot.Fits(currentReturnStruct.Size) ? currentReturnStruct.Size : 0,
            ResolveCallReturnSize = t => { var rs = CallReturnStruct(t); return !StackSlot.Fits(rs.Size) ? rs.Size : 0; },

            RethrowSlots = rethrowSlots,
            FrameArgRefs = gc.PreciseStack ? gc.FrameArgRefs(method, info.IsInstance) : null,
            FrameLocalRefs = gc.PreciseStack ? gc.FrameLocalRefs(body, localSizes) : null,
            // object model (ObjectModel.cs / Arch/X64/CodeGen/X64Features.cs)
            TypeInfoOf = t => om.TypeOf(t).Gen,
            // heap layouts (C# programs only - see GcLayouts.LayoutOfClass):
            // a corlib exception's / delegate's one reference is at +8
            GcLayoutOfNewObj = t => layouts.ConstructedType.TryGetValue(t, out var lt) ? gc.LayoutOfClass(lt)
                : gc.PreciseHeap && MetadataTokens.EntityHandle(t).Kind == HandleKind.MemberReference ? gc.LayoutLabel(0, new List<int> { 8, 16 }) : null,
            GcLayoutOfArray = gc.LayoutOfArray,
            // an array's type descriptor into its arr-4 dword (ObjectModel
            // "array type descriptors"); null: an element type without one
            ArrayTypeOfElement = t =>
            {
                try { return om.ArrayDescriptorOfElement(t); }
                catch (NotSupportedException) { return null; }
            },
            GcLayoutOfBox = gc.LayoutOfBox,
            ResolveCalliSig = t =>
            {
                var ss = CallSignature.OfFunctionPointer(mdReader, types.StructSizes, t);
                if (ss.ReturnToken > 0 && !StackSlot.Fits(ss.ReturnSize))
                    throw new NotSupportedException("calli returning a struct larger than 8 bytes is not supported");
                if (ss.Unmanaged)
                    CheckUnmanaged("a call through a `delegate* unmanaged`", ss.StructTokens, ss.ReturnToken, ss.ReturnsVoid || ss.ReturnWide);
                return (ss.Kinds.Length, ss.ReturnsVoid, ss.Unmanaged);
            },
            CatchTypeDescriptor = om.CatchDescriptor,
            MethodLabelOf = t => methods.Machine.TryGetValue(t, out var mf) && mf.Inline != null
                ? throw new NotSupportedException($"[Intrinsic] \"{mf.Inline.Name}\" has no address: it can only be called")
                : methods.Info.TryGetValue(t, out var mi) ? mi.Label : throw new NotSupportedException($"ldftn of a method outside this assembly (token 0x{t:X})"),
            VirtualSlotOf = descriptors.PlaceOfToken,
            ArrayImplOf = t => methods.SlotOfToken.TryGetValue(t, out var as0) && descriptors.ArrayDispatch.TryGetValue(as0, out var al) ? al : null,
            DispatchNeeds = t => methods.SlotOfToken.TryGetValue(t, out var ds0) && descriptors.DispatchNeeds.TryGetValue(ds0, out var dl) ? dl : null,
            CtorIsValueType = t => layouts.ConstructedType.TryGetValue(t, out var ct) && types.IsStruct.TryGetValue(ct, out var cs) && cs,
            ConstrainedImpl = (ct, mt) => corlib.ConstrainedImplOf(ct, mt),
            TakesObject = mt => ResolveCall(mt).ParamKinds is { Length: > 0 } pk && pk[0] == GcRefKind.Object,
            FieldDataOf = statics.FieldDataOf,
            UnboxAs = om.UnboxAs,
            HardwareFaultExceptions = runtime.Has(RuntimeCapability.HardwareFaults),
            RequireSymbol = runtimeSymbols.Require,
            IsThreadStatic = layouts.ThreadStatic.Contains,
            CctorOfStaticField = ft =>
            {
                var fh = MetadataTokens.EntityHandle(ft);
                if (fh.Kind != HandleKind.FieldDefinition)
                    return null;
                var dt = mdReader.GetFieldDefinition((FieldDefinitionHandle)fh).GetDeclaringType();
                return constructors.Lazy.TryGetValue(dt, out var rc) ? rc.Base : null;
            },
            CurrentCctorBase = currentCctorBase,
            PrologueCctorBase = prologueCctorBase,
        });
        return gen.Generate();
    }

    // SSA local optimization - see SsaOptPipeline.TryRun's own
    // doc comment for the two safety gates. Purely additive: a
    // method that doesn't qualify compiles exactly as it did
    // before this pipeline existed.
    // -O0 (see OptLevel): the whole pipeline - SSA, ConstProp,
    // CopyProp, StrengthReduction, CSE, DceLocals - is skipped; the
    // code generator then works on the IR exactly as built.
    private void Optimize(Dictionary<BasicBlock, List<IRNode>> irGraph, List<BasicBlock> blocks, ref int[] localSizes)
    {
        var ssaResult = unit.Options.Optimize
            ? SSAOptPipeline.TryRun(irGraph, blocks, localSizes.Length)
            : SSAOptPipeline.Result.Disabled;
        if (ssaResult.Ran)
        {
            totalSsaMethodsOptimized++;
            totalSsaConstFolded += ssaResult.ConstFolded;
            totalSsaCopiesPropagated += ssaResult.CopiesPropagated;
            totalStrengthReduced += ssaResult.StrengthReduced;
            totalSsaStoresKilled += ssaResult.StoresKilled;
            totalSsaPhisPlaced += ssaResult.PhisPlaced;
            totalSsaPhisStripped += ssaResult.PhisStripped;

            // CSE temps don't exist in the real CIL LocalVarSig - a
            // brand-new "temp" slot is appended to localSizes
            // (X64CodeGenerator's frame-size/offset math; its frame map
            // takes a slot it has no entry for as a reference).
            if (ssaResult.CseNewTemps.Count > 0)
            {
                int oldCount = localSizes.Length;
                int newCount = oldCount + ssaResult.CseNewTemps.Count;
                Array.Resize(ref localSizes, newCount);
                for (int t = 0; t < ssaResult.CseNewTemps.Count; t++)
                {
                    var ty = ssaResult.CseNewTemps[t];
                    localSizes[oldCount + t] = StackSlot.Bytes(ty.ByteSize);
                }
                totalCseEliminated += ssaResult.CseEliminated;
                totalCseTempsCreated += ssaResult.CseNewTemps.Count;
            }
        }
        else
        {
            if (!ssaResult.AllBlocksReachable)
                totalSsaMethodsSkippedUnreachable++;
            if (ssaResult.HadLocalAddr)
                totalSsaMethodsSkippedLocalAddr++;
        }
    }

    // `throw;` (rethrow): every catch handler that contains one
    // gets a hidden object local; its prologue saves the caught
    // object there (X64CodeGenerator.RethrowSlots). Appended
    // after every real local (and CSE temp), so no existing
    // slot moves.
    private static Dictionary<int, int> TakeRethrowSlots(List<ILInstruction> instrs, List<ExceptionHandler> ehRegions, ref int[] localSizes)
    {
        var rethrowSlots = new Dictionary<int, int>();
        foreach (var ri in instrs)
        {
            if (ri.Op != M12Op.Rethrow)
                continue;
            var handler = ehRegions
                .Where(eh => eh.Kind == EhKind.Catch && eh.HandlerStart <= ri.Offset && ri.Offset < eh.HandlerEnd)
                .OrderBy(eh => eh.HandlerEnd - eh.HandlerStart)
                .FirstOrDefault();
            if (handler == null)
                throw new NotSupportedException($"rethrow at IL_{ri.Offset:X4} is not inside a catch handler");
            if (rethrowSlots.ContainsKey(handler.HandlerStart))
                continue;
            int slotIndex = localSizes.Length;
            Array.Resize(ref localSizes, slotIndex + 1);
            localSizes[slotIndex] = 8;
            rethrowSlots[handler.HandlerStart] = slotIndex;
        }
        return rethrowSlots;
    }

    // At the border to unmanaged code: a target that has one, integers and
    // pointers, a result of 64 bits (of a narrower one the upper half of rax
    // is not defined there, and the evaluation stack has whole words).
    private void CheckUnmanaged(string what, int[] argTokens, int returnToken, bool returnWide)
    {
        if (unit.Target.UnmanagedAbi == null)
            throw new NotSupportedException($"{what}: the target '{unit.Target.Name}' has no calling convention for unmanaged code");
        if (returnToken != 0 || argTokens.Any(t => t != 0))
            throw new NotSupportedException($"{what}: a struct, a float or a double as argument or result is not supported");
        if (!returnWide)
            throw new NotSupportedException($"{what}: a result narrower than 64 bits is not supported");
    }

    // What a call of this token returns as a struct: its token and size, or (0, 0)
    // (intrinsics / external BCL never return structs)
    private (int StructToken, int Size) CallReturnStruct(int callToken)
    {
        var h = MetadataTokens.EntityHandle(callToken);
        if (h.Kind == HandleKind.MemberReference)
            return MemberRefReturnStruct(mdReader, (MemberReferenceHandle)h, types.StructSizes);
        if (h.Kind != HandleKind.MethodDefinition)
            return (0, 0);
        return ReturnStructOf(mdReader, mdReader.GetMethodDefinition((MethodDefinitionHandle)h).Signature, types.StructSizes);
    }

    // The Verifier's view of a call's return: CallReturnStruct, or the float
    // sentinel of a float / double return (codegen keeps CallReturnStruct:
    // a float comes back in rax like any 8-byte scalar).
    private (int StructToken, int Size) VerifierReturn(int callToken)
    {
        var h = MetadataTokens.EntityHandle(callToken);
        if (h.Kind == HandleKind.StandaloneSignature)
        {
            var ss = CallSignature.OfFunctionPointer(mdReader, types.StructSizes, callToken);
            return (ss.ReturnToken, ss.ReturnSize);
        }
        var rs = CallReturnStruct(callToken);
        if (rs.StructToken != 0)
            return rs;
        if (h.Kind == HandleKind.MethodDefinition)
            return (ReturnFloatTok(mdReader, mdReader.GetMethodDefinition((MethodDefinitionHandle)h).Signature, types.StructSizes), 8);
        if (h.Kind == HandleKind.MemberReference)
        {
            // a member of a generic corlib type (Func<double>.Invoke
            // returns !0): its arguments decode the !n (a double
            // result was typed int: "stores a int into local ...
            // declared value")
            var mref = mdReader.GetMemberReference((MemberReferenceHandle)h);
            var savedArgs = Sig.GenericArgs;
            Sig.GenericArgs = Sig.GenericArgsOf(mdReader, mref.Parent);
            try
            {
                return (ReturnFloatTok(mdReader, mref.Signature, types.StructSizes), 8);
            }
            finally
            {
                Sig.GenericArgs = savedArgs;
            }
        }
        return (0, 0);
    }

    /// <summary>
    /// What a call of this token takes and returns: for the Verifier, and for
    /// IRGraphBuilder (how many stack values Call / CallVirt pops into Args).
    /// </summary>
    private (GcRefKind[] ParamKinds, bool[] ParamWidths, int[] ParamSizes, int[] ParamStructTokens, GcRefKind ReturnKind, bool ReturnWide, bool ReturnsVoid) ResolveCall(int token)
    {
        if (MetadataTokens.EntityHandle(token).Kind == HandleKind.StandaloneSignature)
        {
            // calli: the function pointer's own signature
            var ss = CallSignature.OfFunctionPointer(mdReader, types.StructSizes, token);
            return (ss.Kinds, ss.Widths, ss.Sizes, ss.StructTokens, ss.ReturnKind, ss.ReturnWide, ss.ReturnsVoid);
        }
        // By UnitMethods.Info first, as CallTarget: a call token is not always a
        // method of this unit - `fixed (char* p = someString)` calls
        // String.GetPinnableReference() by a MemberReference (UnitMethods'
        // externalIntrinsics).
        if (!methods.Info.TryGetValue(token, out var target))
            throw new NotSupportedException($"Call to {CorlibMemberName(mdReader, token)}, which Magnos does not implement");
        var handle = MetadataTokens.EntityHandle(token);
        if (handle.Kind == HandleKind.MethodDefinition)
        {
            var targetDef = mdReader.GetMethodDefinition((MethodDefinitionHandle)handle);
            var paramKinds = GetParamRefKinds(mdReader, targetDef, types.StructSizes, target.IsInstance, out var paramWidths, out var paramStructTokens, out var paramSizes);
            if (target.IsInstance && types.IsStruct.TryGetValue(targetDef.GetDeclaringType(), out var tis) && tis)
                paramKinds[0] = GcRefKind.None;
            var retKind = GetReturnRefKind(mdReader, targetDef, types.StructSizes, out var retWide);
            return (paramKinds, paramWidths, paramSizes, paramStructTokens, retKind, retWide, target.ReturnsVoid);
        }
        // a corlib member (CorlibCalls.Map, a shim, or
        // one of externalIntrinsics): its own signature
        if (handle.Kind == HandleKind.MemberReference)
        {
            var ms = CallSignature.OfMember(mdReader, types.StructSizes, (MemberReferenceHandle)handle);
            return (ms.Kinds, ms.Widths, ms.Sizes, ms.StructTokens, ms.ReturnKind, ms.ReturnWide, target.ReturnsVoid);
        }
        var flatSizes = new int[target.ArgCount];
        for (int k = 0; k < flatSizes.Length; k++) flatSizes[k] = 8;
        return (new GcRefKind[target.ArgCount], new bool[target.ArgCount], flatSizes, new int[target.ArgCount], GcRefKind.None, false, target.ReturnsVoid);
    }

    /// <summary>... of a newobj: the constructor's explicit parameters.</summary>
    private (GcRefKind[] ParamKinds, bool[] ParamWidths, int[] ParamSizes, int[] ParamStructTokens, GcRefKind ReturnKind) ResolveCtor(int token)
    {
        if (IsObjectCtor(mdReader, token))   // `new object()`: no parameters
            return (Array.Empty<GcRefKind>(), Array.Empty<bool>(), Array.Empty<int>(), Array.Empty<int>(), GcRefKind.Object);
        if (!methods.Info.ContainsKey(token))
            throw new NotSupportedException($"Constructor {CorlibMemberName(mdReader, token)}, which Magnos does not implement");
        var handle = MetadataTokens.EntityHandle(token);
        if (handle.Kind == HandleKind.MemberReference)
        {
            // a corlib constructor (exception, delegate): its explicit parameters
            var ms = CallSignature.OfMember(mdReader, types.StructSizes, (MemberReferenceHandle)handle);
            return (ms.Kinds[1..], ms.Widths[1..], ms.Sizes[1..], ms.StructTokens[1..], GcRefKind.Object);
        }
        if (handle.Kind != HandleKind.MethodDefinition)
            throw new NotSupportedException($"Constructor via unexpected token kind (token 0x{token:X})");
        var ctor = mdReader.GetMethodDefinition((MethodDefinitionHandle)handle);
        // isInstance: false - NewObj pops only the constructor's explicit
        // arguments: the `this` being constructed is not on the stack yet
        // (NewObjTarget's ArgCount - 1).
        var paramKinds = GetParamRefKinds(mdReader, ctor, types.StructSizes, isInstance: false, out var paramWidths, out var paramStructTokens, out var paramSizes);
        return (paramKinds, paramWidths, paramSizes, paramStructTokens, GcRefKind.Object);
    }

    private (string Label, int ArgCount, bool ReturnsVoid, bool IsInstance, bool IsVirtual, int VirtualSlot) CallTarget(int callToken)
    {
        if (!methods.Info.TryGetValue(callToken, out var target))
            throw new NotSupportedException(
                $"Call to {CorlibMemberName(mdReader, callToken)}, which Magnos does not implement");
        if (!target.IsSupportedSig)
            throw new NotSupportedException(
                $"Call to {target.Label}: more than {unit.Target.Abi.MaxArgCount} arguments (this + explicit params), or a struct param/return, or an instance method declared directly on a struct");
        // callvirt to a really virtual method (of a class or an
        // interface): also return its global slot, so EmitCall
        // dispatches through the vtable of `this` instead of
        // calling target.Label directly. A non-virtual method
        // (even called through callvirt, which C# uses for its
        // free null check) gets -1 and is called directly - it
        // has exactly one implementation.
        int vslot = descriptors.PlaceOfToken(callToken);
        return (target.Label, target.ArgCount, target.ReturnsVoid, target.IsInstance, target.IsVirtual, vslot);
    }

    private int OffsetOfField(int fieldToken)
    {
        if (!layouts.FieldOffset.TryGetValue(fieldToken, out var off))
            throw new NotSupportedException($"Access to field outside this assembly (token 0x{fieldToken:X})");
        // Only the offset: size and signedness come from
        // instr.ResultType (Verifier.cs's resolveFieldKind, via
        // GetFieldRefKind).
        return off;
    }

    private (int Size, string CtorLabel, int CtorParamCount, string VTableLabel) NewObjTarget(int ctorToken)
    {
        // `new object()` (roadmap 2.2's example): a
        // plain System.Object - its descriptor, nothing to run
        // (m12_rt_ex_ctor0 is a bare ret). Not in UnitMethods.Info:
        // the base() call of every constructor stays dropped.
        if (IsObjectCtor(mdReader, ctorToken))
            return (16, "m12_rt_ex_ctor0", 0, om.External("System", "Object"));
        if (!methods.Info.TryGetValue(ctorToken, out var ctor))
            throw new NotSupportedException(
                $"Constructor {CorlibMemberName(mdReader, ctorToken)}, which Magnos does not implement");
        var ctorHandle0 = MetadataTokens.EntityHandle(ctorToken);
        if (ctorHandle0.Kind == HandleKind.MemberReference)
        {
            // a corlib exception / delegate: header + message + inner
            // exception (24) or header + target + function (24), the
            // synthetic descriptor
            var mr0 = mdReader.GetMemberReference((MemberReferenceHandle)ctorHandle0);
            var g0 = Sig.GenericTypeOf(mdReader, mr0.Parent);
            var nm0 = g0.Kind == HandleKind.TypeReference ? Sig.TypeRefNames[(TypeReferenceHandle)g0] : ("", "");
            return (24, ctor.Label, ctor.ArgCount - 1, om.External(nm0.Item1, nm0.Item2));
        }
        if (!layouts.ConstructedType.TryGetValue(ctorToken, out var declType))
            throw new NotSupportedException(
                $"Could not resolve declaring type for constructor (token 0x{ctorToken:X})");
        if (!ctor.IsSupportedSig)
            throw new NotSupportedException(
                $"Constructor {ctor.Label}: more than {unit.Target.Abi.MaxArgCount} arguments (this + explicit params), or a struct param/return, or an instance method declared directly on a struct");

        int explicitParamCount = ctor.ArgCount - 1; // minus `this`
        // the type's own descriptor (vtable) label; "" = nothing
        // to write into the object header (newobj skips it)
        string vtableLabel = descriptors.LabelOf.TryGetValue(declType, out var vl) ? vl : "";
        return (layouts.ObjectSize[declType], ctor.Label, explicitParamCount, vtableLabel);
    }

    private string LabelOfString(int stringToken, bool utf8)
    {
        try
        {
            var userStringHandle = (UserStringHandle)MetadataTokens.Handle(stringToken);
            var userStr = mdReader.GetUserString(userStringHandle);
            return utf8 ? literals.Utf8Label(literals.Pool.GetOffset(userStr)) : literals.StrLabel(literals.Pool.GetOffset(userStr));
        }
        catch
        {
            throw new NotSupportedException($"String resolution failed for token 0x{stringToken:X}");
        }
    }

    private string LabelOfStaticField(int staticFieldToken)
    {
        if (!layouts.StaticLabel.TryGetValue(staticFieldToken, out var label))
            throw new NotSupportedException($"Access to static field outside this assembly (token 0x{staticFieldToken:X})");
        // Only the label: size and signedness come from
        // instr.ResultType, as for instance fields.
        return label;
    }

    /// <summary>The unit's result, in the log.</summary>
    public void Report()
    {
        Console.WriteLine();
        Console.WriteLine($"Result: Compiled {compiled} - Skipped {skipped} (hard failures: {HardSkipped}).");
        if (HardSkipped > 0)
            Console.WriteLine($"WARNING: {HardSkipped} method(s) missing — link may fail (undefined reference).");
        Console.WriteLine($"IR block-entry merges: {totalPhiCount} real phi node(s) created (diagnostic only - nothing consumes this yet)");
        Console.WriteLine($"SSA local opt: {totalSsaMethodsOptimized} method(s) optimized, {totalSsaMethodsSkippedUnreachable} skipped (unreachable block - EH or dead code), {totalSsaMethodsSkippedLocalAddr} skipped (local address taken) - {totalSsaConstFolded} load(s) const-folded, {totalSsaCopiesPropagated} copy(s) propagated, {totalStrengthReduced} mul/div/rem reduced to shift/and, {totalCseEliminated} common subexpression(s) eliminated ({totalCseTempsCreated} new temp local(s)), {totalSsaStoresKilled} dead store(s) removed, {totalSsaPhisPlaced} phi(s) placed, {totalSsaPhisStripped} phi(s) stripped before lowering");
        // the backend's own checks over this unit (x64: stack balance)
        Console.WriteLine(CpuBackends.For(unit.Target.Architecture).TakeUnitReport());
        Console.WriteLine($"Strings in pool: {literals.Pool.GetAllStrings().Count}, Total size: {literals.Pool.TotalSize} bytes");
    }
}
