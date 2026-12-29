using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.IL;

namespace M12.AOT.Metadata;

/// <summary>What a call by a signature alone passes and gets: a member of a corlib
/// type (MemberRef), a function pointer (calli). The arrays have `this` first, when there is one.</summary>
/// <param name="Sizes">Bytes on the evaluation stack.</param>
/// <param name="StructTokens">The struct's token, or a float sentinel (Sig.FloatTok).</param>
/// <param name="ReturnToken">The same of the result.</param>
public sealed record CallSignature(GcRefKind[] Kinds, bool[] Widths, int[] StructTokens, int[] Sizes,
    GcRefKind ReturnKind, bool ReturnWide, bool ReturnsVoid, int ReturnToken, int ReturnSize)
{
    /// <summary>A `delegate* unmanaged`: the platform's calling convention, not Magnos's.</summary>
    public bool Unmanaged { get; private init; }

    /// <summary>With the declaring generic type's arguments in place of its !n.</summary>
    public static CallSignature OfMember(MetadataReader md, Dictionary<TypeDefinitionHandle, int> structSizes, MemberReferenceHandle h)
    {
        var mr = md.GetMemberReference(h);
        var g = Sig.GenericTypeOf(md, mr.Parent);
        bool valueThis = g.Kind == HandleKind.TypeReference && Sig.TypeRefNames[(TypeReferenceHandle)g].Namespace == "System"
            && CorlibTypes.PrimitiveSize(Sig.TypeRefNames[(TypeReferenceHandle)g].Name, out _, out _) > 0;
        var saved = Sig.GenericArgs;
        Sig.GenericArgs = Sig.GenericArgsOf(md, mr.Parent);
        try
        {
            return Read(md.GetBlobReader(mr.Signature), structSizes, valueThis ? GcRefKind.None : GcRefKind.Object);
        }
        finally
        {
            Sig.GenericArgs = saved;
        }
    }

    /// <summary>calli's StandAloneSig token; an explicit `this` is an object.</summary>
    public static CallSignature OfFunctionPointer(MetadataReader md, Dictionary<TypeDefinitionHandle, int> structSizes, int token)
    {
        var blob = md.GetBlobReader(md.GetStandaloneSignature((StandaloneSignatureHandle)MetadataTokens.EntityHandle(token)).Signature);
        var peek = blob;
        var header = peek.ReadSignatureHeader();
        if (header.Kind != SignatureKind.Method)
            throw new NotSupportedException($"calli through a non-method signature (token 0x{token:X})");
        if (header.CallingConvention is not (SignatureCallingConvention.Default or SignatureCallingConvention.Unmanaged))
            throw new NotSupportedException($"a function pointer with the calling convention {header.CallingConvention}: only `delegate* unmanaged`, the platform's own, is supported");
        var signature = Read(blob, structSizes, GcRefKind.Object);
        return header.CallingConvention == SignatureCallingConvention.Unmanaged ? signature with { Unmanaged = true } : signature;
    }

    private static CallSignature Read(BlobReader blob, Dictionary<TypeDefinitionHandle, int> structSizes, GcRefKind thisKind)
    {
        var header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
            blob.ReadCompressedInteger();
        int pc = blob.ReadCompressedInteger();
        var peek = blob;
        bool returnsVoid = Sig.ReadsVoid(ref peek);
        var returnKind = GcRefKind.None;
        bool returnWide = false;
        int returnToken = 0, returnSize = 0;
        if (returnsVoid)
            blob = peek;
        else
        {
            returnSize = Sig.ResolveTypeSize(ref blob, structSizes, out returnKind, out returnWide, out _, out returnToken, out var numeric);
            if (returnToken == 0)
                returnToken = Sig.FloatTok(numeric);
        }
        int first = header.IsInstance ? 1 : 0;
        var kinds = new GcRefKind[first + pc];
        var widths = new bool[first + pc];
        var tokens = new int[first + pc];
        var sizes = new int[first + pc];
        if (first == 1)
        {
            kinds[0] = thisKind;
            widths[0] = true;                // a value type's `this` is an address: 64 bits
            sizes[0] = StackSlot.Size;
        }
        for (int i = first; i < sizes.Length; i++)
        {
            int size = Sig.ResolveTypeSize(ref blob, structSizes, out kinds[i], out widths[i], out _, out tokens[i], out var numeric);
            if (tokens[i] == 0)
                tokens[i] = Sig.FloatTok(numeric);
            sizes[i] = StackSlot.Bytes(size);
        }
        return new CallSignature(kinds, widths, tokens, sizes, returnKind, returnWide, returnsVoid, returnToken, returnSize);
    }
}
