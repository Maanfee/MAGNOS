using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace M12.AOT.IL;

/// <summary>
/// Signature decoding shared by SignatureTypes.cs and the object-model code
/// (ObjectModel.cs): one element type from a signature blob -> its storage
/// size and classification. Outside the metadata steps so
/// both can call it.
/// </summary>
public static class Sig
{
    /// <summary>Names of every TypeRef in the current module, for the few
    /// external value types (RuntimeTypeHandle, ...) a signature may name.</summary>
    public static readonly Dictionary<TypeReferenceHandle, (string Namespace, string Name)> TypeRefNames = new();

    /// <summary>The generic arguments of the type a member reference is
    /// declared on (`Func&lt;int,int&gt;::Invoke`), positioned blob readers -
    /// ELEMENT_TYPE_VAR n decodes the n-th. Empty outside such a decode.</summary>
    public static List<BlobReader> GenericArgs = new();

    /// <summary>Whether the return type at the reader is void, with its custom
    /// modifiers read over (an `init` accessor returns void modreq(IsExternalInit)).</summary>
    public static bool ReadsVoid(ref BlobReader b)
    {
        var code = b.ReadSignatureTypeCode();
        while (code is SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier)
        {
            b.ReadTypeHandle();
            code = b.ReadSignatureTypeCode();
        }
        return code == SignatureTypeCode.Void;
    }

    public static void Collect(MetadataReader reader)
    {
        TypeRefNames.Clear();
        foreach (var h in reader.TypeReferences)
        {
            var tr = reader.GetTypeReference(h);
            TypeRefNames[h] = (reader.GetString(tr.Namespace), reader.GetString(tr.Name));
        }
    }

    // A float / double numericKind as the Verifier's struct-token sentinel
    // (TypedValue.F32Token / F64Token), 0 for anything else.
    public static int FloatTok(TypeKind k) => k == TypeKind.F32 ? TypedValue.F32Token : k == TypeKind.F64 ? TypedValue.F64Token : 0;

    // External value types that are a single pointer-sized word here.
    private static bool IsHandleStruct(string name) =>
        name is "RuntimeTypeHandle" or "RuntimeFieldHandle" or "RuntimeMethodHandle";

    // Corlib enums used across the corlib shims (int32 underneath): a
    // parameter / local of one is its int (M12.CoreLib's CorlibMath:
    // Math.Round(double, MidpointRounding)).
    private static bool IsCorlibInt32Enum(string ns, string name) =>
        ns == "System" && name is "MidpointRounding";

    /// <summary>
    /// One element type -> its storage size in bytes (see the long comment
    /// SignatureTypes.ResolveTypeSize gives: refKind = GC classification, isWide
    /// = 64-bit arithmetic, isSigned = sign-extending narrow load,
    /// structTypeToken = the struct's TypeDef token, numericKind = the
    /// TypeKind of a plain value).
    ///   0x10 BYREF   - `ref`/`out`/`in` T: an address (Pointer), the inner
    ///                  type is consumed. Before, the inner type byte was
    ///                  left unread and the rest of the signature misparsed.
    ///   0x1C OBJECT  - a GC reference (Object), so object parameters,
    ///                  fields and locals accept references.
    ///   0x13 VAR     - a type parameter of the declaring generic type: the
    ///                  matching GenericArgs entry, else a pointer-sized word.
    ///   0x15 GENERICINST - CLASS -> Object; VALUETYPE -> unsupported.
    /// </summary>
    public static int ResolveTypeSize(ref BlobReader blob, Dictionary<TypeDefinitionHandle, int> structSizes, out GcRefKind refKind, out bool isWide, out bool isSigned, out int structTypeToken, out TypeKind numericKind)
    {
        refKind = GcRefKind.None;
        isWide = false;
        structTypeToken = 0;
        numericKind = TypeKind.I32;
        isSigned = false;

        byte b = blob.ReadByte();
        while (b == 0x1F || b == 0x20 || b == 0x45) // CMOD_REQD / CMOD_OPT / PINNED
        {
            if (b != 0x45)
                blob.ReadCompressedInteger();
            b = blob.ReadByte();
        }

        switch (b)
        {
            case 0x02: numericKind = TypeKind.U32; return 1;  // Boolean - zero-extended, unsigned
            case 0x03: numericKind = TypeKind.U32; return 2;  // Char - zero-extended, unsigned
            case 0x04: isSigned = true; numericKind = TypeKind.I32; return 1;  // I1 (sbyte)
            case 0x05: numericKind = TypeKind.U32; return 1;  // U1
            case 0x06: isSigned = true; numericKind = TypeKind.I32; return 2;  // I2 (short)
            case 0x07: numericKind = TypeKind.U32; return 2;  // U2
            case 0x08: numericKind = TypeKind.I32; return 4;  // I4
            case 0x09: numericKind = TypeKind.U32; return 4;  // U4
            case 0x0A: isWide = true; numericKind = TypeKind.I64; return 8;  // I8
            case 0x0B: isWide = true; numericKind = TypeKind.U64; return 8;  // U8
            case 0x0C: numericKind = TypeKind.F32; return 4;  // R4 (float): its IEEE bits
            case 0x0D: numericKind = TypeKind.F64; return 8;  // R8 (double)
            case 0x0E: refKind = GcRefKind.Object; return 8;  // String: an object (header, length, UTF-16 - StaticDataGenerator.StringObject)
            case 0x0F: ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out _, out _); numericKind = TypeKind.Pointer; isWide = true; return 8;  // Ptr <type>
            case 0x10: ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out _, out _); numericKind = TypeKind.Pointer; isWide = true; return 8;  // BYREF <type>
            case 0x12: blob.ReadTypeHandle(); refKind = GcRefKind.Object; return 8;  // Class (reference type)
            case 0x14:  // T[,]: a block like an array's (M12.CoreLib.Bcl.MdArray)
                ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out _, out _);
                blob.ReadCompressedInteger();
                for (int k = blob.ReadCompressedInteger(); k > 0; k--)
                    blob.ReadCompressedInteger();
                for (int k = blob.ReadCompressedInteger(); k > 0; k--)
                    blob.ReadCompressedSignedInteger();
                refKind = GcRefKind.Array;
                structTypeToken = 0;
                numericKind = default;
                isWide = false;
                isSigned = false;
                return 8;
            case 0x18: numericKind = TypeKind.NativeInt; isWide = true; return 8;  // native int: 64-bit
            case 0x19: numericKind = TypeKind.NativeUInt; isWide = true; return 8;  // native uint
            case 0x1B: SkipMethodSig(ref blob); numericKind = TypeKind.Pointer; isWide = true; return 8;  // FNPTR
            case 0x1C: refKind = GcRefKind.Object; return 8;  // Object
            case 0x1D: ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out _, out _); refKind = GcRefKind.Array; return 8;  // SzArray <elemType>
            case 0x13: // VAR <n>: the declaring generic type's n-th argument
                {
                    int n = blob.ReadCompressedInteger();
                    if (n < GenericArgs.Count)
                    {
                        var arg = GenericArgs[n];
                        return ResolveTypeSize(ref arg, structSizes, out refKind, out isWide, out isSigned, out structTypeToken, out numericKind);
                    }
                    numericKind = TypeKind.NativeInt;
                    isWide = true;
                    return 8;
                }
            case 0x1E: // MVAR <n>: generic methods are not supported - treated as a word
                blob.ReadCompressedInteger();
                numericKind = TypeKind.NativeInt;
                isWide = true;
                return 8;
            case 0x15: // GENERICINST (CLASS|VALUETYPE) <type> <n> <args...>
                {
                    byte kind = blob.ReadByte();
                    blob.ReadTypeHandle();
                    int argc = blob.ReadCompressedInteger();
                    for (int i = 0; i < argc; i++)
                        ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out _, out _);
                    if (kind == 0x11)
                        throw new NotSupportedException("generic value types (Span<T>, Nullable<T>, ...) are not supported");
                    refKind = GcRefKind.Object;
                    return 8;
                }
            case 0x11: // VALUETYPE
                {
                    var th = blob.ReadTypeHandle();
                    if (th.Kind == HandleKind.TypeDefinition && structSizes.TryGetValue((TypeDefinitionHandle)th, out int sz))
                    {
                        structTypeToken = MetadataTokens.GetToken(th);
                        return sz;
                    }
                    if (th.Kind == HandleKind.TypeDefinition && EnumTypes.Underlying.TryGetValue((TypeDefinitionHandle)th, out byte ub))
                        return EnumTypes.PrimitiveSize(ub, out isWide, out isSigned, out numericKind);
                    if (th.Kind == HandleKind.TypeReference && TypeRefNames.TryGetValue((TypeReferenceHandle)th, out var nm) && IsHandleStruct(nm.Name))
                    {
                        numericKind = TypeKind.NativeInt;
                        isWide = true;
                        return 8;
                    }
                    if (th.Kind == HandleKind.TypeReference && TypeRefNames.TryGetValue((TypeReferenceHandle)th, out var en) && IsCorlibInt32Enum(en.Namespace, en.Name))
                        return EnumTypes.PrimitiveSize(0x08, out isWide, out isSigned, out numericKind);   // ELEMENT_TYPE_I4
                    string what = th.Kind == HandleKind.TypeReference && TypeRefNames.TryGetValue((TypeReferenceHandle)th, out var un)
                        ? un.Namespace + "." + un.Name : th.Kind + " 0x" + MetadataTokens.GetToken(th).ToString("X8");
                    throw new NotSupportedException(
                        $"Field/local of an unsupported struct type ({what}) - a corlib struct with no implementation here, " +
                        "or a struct used before its own size is known");
                }
            default:
                return 4;
        }
    }

    private static void SkipMethodSig(ref BlobReader blob)
    {
        var header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
            blob.ReadCompressedInteger();
        int count = blob.ReadCompressedInteger();
        var dummy = new Dictionary<TypeDefinitionHandle, int>();
        for (int i = 0; i <= count; i++)
        {
            try { ResolveTypeSize(ref blob, dummy, out _, out _, out _, out _, out _); }
            catch (NotSupportedException) { }
        }
    }

    /// <summary>The positioned argument readers of a GENERICINST TypeSpec
    /// (`Func&lt;int,int&gt;`); empty for anything else.</summary>
    public static List<BlobReader> GenericArgsOf(MetadataReader reader, EntityHandle parent)
    {
        var list = new List<BlobReader>();
        if (parent.Kind != HandleKind.TypeSpecification)
            return list;
        var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)parent).Signature);
        if (blob.ReadByte() != 0x15)
            return list;
        blob.ReadByte();
        blob.ReadTypeHandle();
        int argc = blob.ReadCompressedInteger();
        for (int i = 0; i < argc; i++)
        {
            list.Add(blob);
            SkipType(ref blob);
        }
        return list;
    }

    /// <summary>Moves past one type of a signature, whatever it is (ECMA-335 II.23.2.12).</summary>
    public static void SkipType(ref BlobReader b)
    {
        switch (b.ReadByte())
        {
            case 0x0F: case 0x10: case 0x1D: case 0x45:          // pointer, by reference, array, pinned
                SkipType(ref b);
                break;
            case 0x11: case 0x12:                                // value type, class
                b.ReadTypeHandle();
                break;
            case 0x13: case 0x1E:                                // !n, !!n
                b.ReadCompressedInteger();
                break;
            case 0x14:                                           // array with a rank
                SkipType(ref b);
                b.ReadCompressedInteger();
                for (int n = b.ReadCompressedInteger(); n > 0; n--)
                    b.ReadCompressedInteger();
                for (int n = b.ReadCompressedInteger(); n > 0; n--)
                    b.ReadCompressedSignedInteger();
                break;
            case 0x15:                                           // generic instantiation
                b.ReadByte();
                b.ReadTypeHandle();
                for (int n = b.ReadCompressedInteger(); n > 0; n--)
                    SkipType(ref b);
                break;
            case 0x1B:                                           // function pointer
                var h = b.ReadSignatureHeader();
                if (h.IsGeneric)
                    b.ReadCompressedInteger();
                for (int n = b.ReadCompressedInteger() + 1; n > 0; n--)
                    SkipType(ref b);
                break;
            case 0x1F: case 0x20:                                // custom modifiers
                b.ReadTypeHandle();
                SkipType(ref b);
                break;
        }
    }

    /// <summary>The TypeDef/TypeRef a type-ish handle names (a TypeSpec's
    /// generic type, the element of nothing else); default if none.</summary>
    public static EntityHandle GenericTypeOf(MetadataReader reader, EntityHandle h)
    {
        if (h.Kind != HandleKind.TypeSpecification)
            return h;
        var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)h).Signature);
        byte b = blob.ReadByte();
        if (b == 0x15)
        {
            blob.ReadByte();
            return blob.ReadTypeHandle();
        }
        if (b == 0x12 || b == 0x11)
            return blob.ReadTypeHandle();
        return default;
    }
}
