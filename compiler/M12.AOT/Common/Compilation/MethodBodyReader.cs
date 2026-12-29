using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.IL;
using M12.AOT.Metadata;
using static M12.AOT.Metadata.MetadataQueries;
using static M12.AOT.Metadata.SignatureTypes;

namespace M12.AOT.Compilation;

/// <summary>What a method's body says besides its instructions, in the compiler's own terms.</summary>
internal static class MethodBodyReader
{
    /// <summary>
    /// Decides what happens to the base() / this() call at the start of a
    /// constructor.
    ///
    /// The IL is always: ldarg.0, zero or more instructions computing the
    /// arguments, then the call - the first `call` to a constructor after the
    /// ldarg.0 (field initializers run before it and may call other methods).
    ///
    /// Cases:
    ///   1. this(...) to another constructor of the same type, or base(...) to a
    ///      constructor of a type declared in this assembly: kept, compiled as a
    ///      direct call (the caller puts its label in the direct-call
    ///      allowlist). Layout is inheritance-aware (ComputeLayoutFor), so the
    ///      base constructor initializes the base's fields at their real offsets.
    ///   2. A parameterless base() to a type outside this assembly (Object):
    ///      dropped - it does nothing. Field initializers before it are kept.
    ///   3. base(args) to a type outside this assembly: rejected with a clear
    ///      error - there is no compiled implementation to call.
    /// </summary>
    public static (List<ILInstruction> Body, string? ChainedCtorLabel) ProcessCtorChainCall(
        List<ILInstruction> instrs,
        Dictionary<int, MethodEntry> methodInfo,
        Dictionary<int, TypeDefinitionHandle> ctorDeclaringType,
        TypeDefinitionHandle currentType,
        MetadataReader mdReader)
    {
        int i = 0;
        while (i < instrs.Count && instrs[i].Op == M12Op.Nop) i++;

        if (i >= instrs.Count || instrs[i].Op != M12Op.LdArg || instrs[i].IntOperand != 0)
            throw new NotSupportedException(
                "The constructor must start with ldarg.0 (this) - unexpected pattern at the beginning of ctor");
        int ldarg0Index = i;
        i++;

        int callIdx = -1;
        for (int j = i; j < instrs.Count; j++)
        {
            // the chained constructor call: the first `call` of a .ctor - field
            // initializers run before it and may call other methods themselves
            if (instrs[j].Op == M12Op.Call && IsCtorToken(mdReader, (int)instrs[j].IntOperand)) { callIdx = j; break; }
        }
        if (callIdx < 0)
            throw new NotSupportedException(
                "After ldarg.0 at the beginning of the constructor, a call to the base or this constructor is " +
                "expected - none found (unexpected constructor pattern)");

        int chainedToken = (int)instrs[callIdx].IntOperand;
        bool isInternal = methodInfo.TryGetValue(chainedToken, out var chainedInfo);
        bool isSameType = isInternal
            && ctorDeclaringType.TryGetValue(chainedToken, out var declType)
            && declType.Equals(currentType);
        bool hasExplicitArgs = callIdx > ldarg0Index + 1;

        var rest = instrs.Skip(callIdx + 1).ToList();

        if (isSameType)
            return (instrs, chainedInfo.Label); // this(...): keep and compile as a real call

        // base(...) to a class declared in this assembly: kept, like this(...) -
        // ComputeLayoutFor lays a derived class's own fields out after its
        // base's, so the base constructor initializes the base's fields at their
        // real offsets within the derived object.
        if (isInternal)
            return (instrs, chainedInfo.Label);

        if (!hasExplicitArgs)
            return (rest, null); // parameterless base() to an external type (Object): no-op, drop it

        // Field initializers before a parameterless external base() (`int Tag = 7;`
        // runs before Object::.ctor): keep them, and drop only the base call and
        // its `this` (ldarg.0 right before it) - as nops, so no offset moves.
        if (instrs[callIdx - 1].Op == M12Op.LdArg && instrs[callIdx - 1].IntOperand == 0 && CtorParamCount(mdReader, chainedToken) == 0)
        {
            var kept = new List<ILInstruction>(instrs);
            for (int k = callIdx - 1; k <= callIdx; k++)
                kept[k] = new ILInstruction { Offset = instrs[k].Offset, NextOffset = instrs[k].NextOffset, Op = M12Op.Nop };
            return (kept, null);
        }

        throw new NotSupportedException(
            "Constructor chaining with explicit arguments to a base class outside this assembly is not supported - " +
            "M12 has no compiled implementation to call for a base class it didn't itself compile. Only a " +
            "parameterless base() to an external/unsupported base, this(...) within the same type, or base(...) to " +
            "another type declared in this assembly, are supported.");
    }

    /// <summary>
    /// The raw ExceptionRegions of a method (decoded by System.Reflection.Metadata)
    /// -> the compiler's own model (IL/ExceptionHandler.cs): typed catch clauses,
    /// `when` filters, finally and fault - see EhKind.
    /// </summary>
    public static List<ExceptionHandler> BuildEhRegions(MethodBodyBlock body, string typeName, string methodName, ObjectModel om)
    {
        var result = new List<ExceptionHandler>();
        if (body.ExceptionRegions.Length == 0)
            return result;

        foreach (var region in body.ExceptionRegions)
        {
            var eh = new ExceptionHandler
            {
                Kind = region.Kind switch
                {
                    ExceptionRegionKind.Catch or ExceptionRegionKind.Filter => EhKind.Catch,
                    ExceptionRegionKind.Finally => EhKind.Finally,
                    ExceptionRegionKind.Fault => EhKind.Fault,
                    _ => throw new NotSupportedException(
                        $"{typeName}.{methodName}: unknown exception region kind {region.Kind}"),
                },
                TryStart = region.TryOffset,
                TryEnd = region.TryOffset + region.TryLength,
                HandlerStart = region.HandlerOffset,
                HandlerEnd = region.HandlerOffset + region.HandlerLength,
            };
            if (region.Kind == ExceptionRegionKind.Catch)
                eh.CatchType = region.CatchType.IsNil ? 0 : MetadataTokens.GetToken(region.CatchType);
            if (region.Kind == ExceptionRegionKind.Filter)
                eh.FilterStart = region.FilterOffset;
            result.Add(eh);
        }

        // The catch clauses of one try (metadata order = the order C# tests
        // them) share ONE frame, owned by the first; a dispatch stub tests them
        // when any is typed, filtered, or there are several. A lone catch-all
        // (catch {} / catch (Exception)) keeps the direct frame -> handler jump.
        foreach (var g in result.Where(r => r.Kind == EhKind.Catch).GroupBy(r => (r.TryStart, r.TryEnd)))
        {
            var clauses = g.ToList();
            for (int k = 1; k < clauses.Count; k++)
                clauses[k].OwnsFrame = false;
            clauses[0].Dispatch = clauses.Count > 1 || clauses[0].FilterStart >= 0 || !om.IsCatchAll(clauses[0].CatchType);
        }

        foreach (var eh in result.Where(r => r.Kind == EhKind.Finally))
        {
            eh.HasSiblingCatch = result.Any(sib =>
                sib.Kind == EhKind.Catch && sib.TryStart == eh.TryStart && sib.TryEnd == eh.TryEnd);
        }

        return result;
    }

    public static int GetLocalVarCount(MetadataReader reader, MethodBodyBlock body)
    {
        if (body.LocalSignature.IsNil)
            return 0;

        var sig = reader.GetStandaloneSignature(body.LocalSignature);
        var blob = reader.GetBlobReader(sig.Signature);
        blob.ReadSignatureHeader();
        return blob.ReadCompressedInteger();
    }

    // The size of every local, in bytes: 8 (one slot) for every ordinary local
    // (int, bool, string, object, ...), a struct's real size rounded up to 8 for
    // a struct local (it occupies several slots of the frame).
    // widths[i]: the local is long/ulong (64-bit arithmetic - see
    // ResolveTypeSize on why native int/uint are not). Verifier.cs reads it.
    // structTokens[i]: the local's struct-type token (or a float sentinel,
    // Sig.FloatTok), 0 otherwise - Verifier.cs builds TypedValue.FromStruct
    // from it for a struct >8 bytes.
    public static int[] GetLocalSizes(MetadataReader reader, MethodBodyBlock body, Dictionary<TypeDefinitionHandle, int> structSizes, out GcRefKind[] refKinds, out bool[] widths, out int[] structTokens)
    {
        int count = GetLocalVarCount(reader, body);
        var sizes = new int[count];
        refKinds = new GcRefKind[count];
        widths = new bool[count];
        structTokens = new int[count];
        if (count == 0)
            return sizes;

        var sig = reader.GetStandaloneSignature(body.LocalSignature);
        var blob = reader.GetBlobReader(sig.Signature);
        blob.ReadSignatureHeader();
        blob.ReadCompressedInteger(); // the count again - skipped

        for (int i = 0; i < count; i++)
        {
            int size = ResolveTypeSize(ref blob, structSizes, out var kind, out var wide, out _, out var structToken, out var nk);
            refKinds[i] = kind;
            widths[i] = wide;
            structTokens[i] = structToken != 0 ? structToken : Sig.FloatTok(nk);
            sizes[i] = StackSlot.Bytes(size);
        }
        return sizes;
    }

    // Byte size of each parameter that is a struct >8 bytes, 0 for the rest -
    // X64CodeGenerator copies those on entry (see EmitPrologue).
    public static int[] StructCopySizes(int[] structTokens, int[] sizes)
    {
        var r = new int[sizes.Length];
        for (int i = 0; i < sizes.Length; i++)
            r[i] = structTokens[i] != 0 && !StackSlot.Fits(sizes[i]) ? sizes[i] : 0;
        return r;
    }
}
