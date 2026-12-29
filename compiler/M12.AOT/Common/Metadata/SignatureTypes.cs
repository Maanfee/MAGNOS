using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.IL;

namespace M12.AOT.Metadata;

/// <summary>
/// The types a signature names, as the compiler sees them: size, reference
/// kind, width, signedness (Sig.Resolve decodes; docs/CompilerArchitecture.md).
/// </summary>
internal static class SignatureTypes
{
    // The reference kind of every argument (including `this` for an instance
    // method), in the slot numbering X64CodeGenerator's ArgAddr uses (`this` is
    // always slot 0). widths / structTokens / sizes: as in GetLocalSizes, per
    // argument (a struct >8 bytes is passed as the address of the caller's
    // struct and copied by the callee on entry - see StructCopySizes /
    // X64CodeGenerator.EmitPrologue).
    public static GcRefKind[] GetParamRefKinds(MetadataReader reader, MethodDefinition method, Dictionary<TypeDefinitionHandle, int> structSizes, bool isInstance, out bool[] widths, out int[] structTokens, out int[] sizes)
    {
        var blob = reader.GetBlobReader(method.Signature);
        var header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
            blob.ReadCompressedInteger();
        int paramCount = blob.ReadCompressedInteger();
        ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out _, out _); // the return type - skipped, not a stack slot

        int argBase = isInstance ? 1 : 0;
        var kinds = new GcRefKind[argBase + paramCount];
        widths = new bool[argBase + paramCount];
        structTokens = new int[argBase + paramCount];
        sizes = new int[argBase + paramCount];
        for (int k = 0; k < argBase + paramCount; k++) sizes[k] = 8;
        if (isInstance)
        {
            // `this` of a class method is an object reference; MethodCompiler
            // overrides it with None for a struct method (`this` is then a
            // managed pointer to the struct: an address, 64 bits).
            kinds[0] = GcRefKind.Object;
            widths[0] = true;
        }
        for (int i = 0; i < paramCount; i++)
        {
            int size = ResolveTypeSize(ref blob, structSizes, out kinds[argBase + i], out widths[argBase + i], out _, out structTokens[argBase + i], out var pnk);
            if (structTokens[argBase + i] == 0)
                structTokens[argBase + i] = Sig.FloatTok(pnk);
            sizes[argBase + i] = StackSlot.Bytes(size);
        }
        return kinds;
    }

    // A method's real parameter count, from its signature. Not the number of
    // Param rows: a row with sequence 0 describes the RETURN value (Roslyn emits
    // one for an iterator's GetEnumerator, among others), and a parameter
    // without name or attributes may have no row at all.
    public static int SigParamCount(MetadataReader reader, MethodDefinition method)
    {
        var blob = reader.GetBlobReader(method.Signature);
        var header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
            blob.ReadCompressedInteger();
        return blob.ReadCompressedInteger();
    }

    public static bool IsValueType(MetadataReader reader, TypeDefinition type)
    {
        if (type.BaseType.IsNil)
            return false;
        try
        {
            string baseName = type.BaseType.Kind switch
            {
                HandleKind.TypeReference => reader.GetString(reader.GetTypeReference((TypeReferenceHandle)type.BaseType).Name),
                HandleKind.TypeDefinition => reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)type.BaseType).Name),
                _ => "",
            };
            return baseName == "ValueType";
        }
        catch
        {
            return false;
        }
    }

    // Struct-size rounds (see the struct pre-pass): false while a field is a
    // struct whose own size is not known yet. `blob` is a copy - not advanced.
    public static bool StructFieldTypeKnown(BlobReader blob, Dictionary<TypeDefinitionHandle, int> structSizes)
    {
        byte b = blob.ReadByte();
        if (b != 0x11) // VALUETYPE
            return true;
        var th = blob.ReadTypeHandle();
        // an enum's size is its underlying type's - known from the start (a
        // Nullable<SomeEnum> field waited for it forever and got no size)
        return th.Kind != HandleKind.TypeDefinition || structSizes.ContainsKey((TypeDefinitionHandle)th)
            || EnumTypes.Underlying.ContainsKey((TypeDefinitionHandle)th);
    }

    // The size of one type in a signature blob, plus what kind of GC reference it
    // is (for the GC root tables; a caller that does not need it passes `_`):
    //   - GcRefKind.Object -> a class (0x12), a string (0x0E) or System.Object (0x1C): the raw
    //     objref from m12_rt_alloc (its header at objref-16, runtime.asm);
    //   - GcRefKind.Array  -> an SzArray (0x1D): its header at arrRef-24 (the
    //     8-byte length precedes the elements - runtime.asm);
    //   - GcRefKind.None   -> everything else.
    // isWide: true only for I8 (0x0A) and U8 (0x0B), the 64-bit-arithmetic
    // primitives. Not for native int (0x18) / native uint (0x19): they are
    // 8-byte STORAGE (like object/array/string), but this compiler keeps
    // addresses below 4 GB and does 32-bit arithmetic on them.
    // structTypeToken: the resolved struct's metadata token (0 otherwise), so a
    // caller can identify the struct without parsing the blob again.
    // get that identity without re-parsing the signature blob a second time.
    public static int ResolveTypeSize(ref BlobReader blob, Dictionary<TypeDefinitionHandle, int> structSizes, out GcRefKind refKind, out bool isWide, out bool isSigned, out int structTypeToken, out TypeKind numericKind) =>
        Sig.ResolveTypeSize(ref blob, structSizes, out refKind, out isWide, out isSigned, out structTypeToken, out numericKind);   // compiler/M12.AOT/Common/IL/Signatures.cs

    // The float sentinel (TypedValue.F32Token / F64Token) of a method signature's
    // return type, 0 when it is not float / double.
    // A method signature's return and parameter types as bytes (after the
    // header, generic arity and parameter count): two overloads of one name and
    // count told apart (ConstrainedImplOf).
    public static byte[] SigTypesBytes(MetadataReader reader, BlobHandle signature)
    {
        var blob = reader.GetBlobReader(signature);
        var header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
            blob.ReadCompressedInteger();
        blob.ReadCompressedInteger();
        return blob.ReadBytes(blob.RemainingBytes);
    }

    public static int ReturnFloatTok(MetadataReader reader, BlobHandle signature, Dictionary<TypeDefinitionHandle, int> structSizes)
    {
        var blob = reader.GetBlobReader(signature);
        var header = blob.ReadSignatureHeader();
        if (header.Kind != SignatureKind.Method)
            return 0;
        if (header.IsGeneric)
            blob.ReadCompressedInteger();
        blob.ReadCompressedInteger();
        var peek = blob;
        if (Sig.ReadsVoid(ref peek))
            return 0;
        ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out _, out var nk);
        return Sig.FloatTok(nk);
    }

    // (struct token, size) of a method's return type, (0, 0) if it is not a
    // struct. A struct >8 bytes is returned through a hidden buffer pointer
    // passed as an extra LAST argument (see methodInfo's ArgCount and
    // X64CodeGenerator: EmitCall / IRReturn); <=8 bytes comes back in rax.
    public static (int StructToken, int Size) ReturnStructOf(MetadataReader reader, BlobHandle signature, Dictionary<TypeDefinitionHandle, int> structSizes)
    {
        var blob = reader.GetBlobReader(signature);
        var header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
            blob.ReadCompressedInteger();
        blob.ReadCompressedInteger();
        int size = ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out var structToken, out _);
        return structToken != 0 ? (structToken, size) : (0, 0);
    }

    // ... of a corlib member (Func<Pair>.Invoke returns !0: the arguments of the
    // closed type decode it)
    public static (int StructToken, int Size) MemberRefReturnStruct(MetadataReader reader, MemberReferenceHandle h, Dictionary<TypeDefinitionHandle, int> structSizes)
    {
        var mref = reader.GetMemberReference(h);
        if (mref.GetKind() != MemberReferenceKind.Method)
            return (0, 0);
        var saved = Sig.GenericArgs;
        Sig.GenericArgs = Sig.GenericArgsOf(reader, mref.Parent);
        try
        {
            var peek = reader.GetBlobReader(mref.Signature);
            var header = peek.ReadSignatureHeader();
            if (header.IsGeneric)
                peek.ReadCompressedInteger();
            peek.ReadCompressedInteger();
            if (Sig.ReadsVoid(ref peek))
                return (0, 0);
            return ReturnStructOf(reader, mref.Signature, structSizes);
        }
        finally
        {
            Sig.GenericArgs = saved;
        }
    }

    public static bool MethodHasStructReturn(MetadataReader reader, MethodDefinition method, Dictionary<TypeDefinitionHandle, int> structSizes)
    {
        var blob = reader.GetBlobReader(method.Signature);
        var header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
            blob.ReadCompressedInteger();
        blob.ReadCompressedInteger(); // param count - skipped, only the return type matters
        int size = ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out var structToken, out _);
        return structToken != 0 && !StackSlot.Fits(size);
    }

    public static int ResolveArrayElemSize(MetadataReader reader, int token, Dictionary<TypeDefinitionHandle, int> structSizes)
    {
        var handle = MetadataTokens.EntityHandle(token);
        if (handle.Kind == HandleKind.TypeDefinition)
        {
            var th = (TypeDefinitionHandle)handle;
            if (structSizes.TryGetValue(th, out int sz))
                return sz;
            if (EnumTypes.Underlying.TryGetValue(th, out byte ub))
                return EnumTypes.PrimitiveSize(ub, out _, out _, out _);
            return 8;   // a class: one reference
        }
        if (handle.Kind == HandleKind.TypeSpecification)
        {
            // an array (T[][]), a corlib generic class (IEnumerable<int>): one
            // reference. A corlib generic VALUE type is not supported.
            var sb = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)handle).Signature);
            if (sb.ReadByte() == 0x15 && sb.ReadByte() == 0x11)
                throw new NotSupportedException($"array / initobj of a corlib generic value type (token 0x{token:X})");
            return 8;
        }
        if (handle.Kind == HandleKind.TypeReference)
        {
            string name = reader.GetString(reader.GetTypeReference((TypeReferenceHandle)handle).Name);
            return name switch
            {
                "Boolean" or "SByte" or "Byte" => 1,
                "Char" or "Int16" or "UInt16" => 2,
                "Int32" or "UInt32" => 4,
                "Single" => 4,
                "Double" => 8,
                "Int64" or "UInt64" or "IntPtr" or "UIntPtr" => 8,
                _ => 8,
            };
        }
        return 4;
    }

    public static int AlignUp(int value, int align) => align <= 1 ? value : (value + align - 1) / align * align;

    public static bool GetReturnsVoid(MetadataReader reader, MethodDefinition method)
    {
        var blob = reader.GetBlobReader(method.Signature);
        var header = blob.ReadSignatureHeader();

        if (header.IsGeneric)
            blob.ReadCompressedInteger();

        blob.ReadCompressedInteger();

        return Sig.ReadsVoid(ref blob);
    }

    // A method's return GcRefKind (and width): the same signature walk as
    // GetParamRefKinds' return-type skip, keeping the kind - Call / CallVirt
    // need to know what they push. (Local functions of a top-level-statements
    // file cannot be overloaded, hence the one form; callers pass `out _`.)
    public static GcRefKind GetReturnRefKind(MetadataReader reader, MethodDefinition method, Dictionary<TypeDefinitionHandle, int> structSizes, out bool isWide)
    {
        var blob = reader.GetBlobReader(method.Signature);
        var header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
            blob.ReadCompressedInteger();
        blob.ReadCompressedInteger(); // param count
        ResolveTypeSize(ref blob, structSizes, out var kind, out isWide, out _, out _, out _);
        return kind;
    }

    // A field's GcRefKind, width, byte size (1/2/4/8 or a struct's), signedness,
    // struct token and numeric kind, straight from its signature - the resolver
    // behind Verifier.cs's resolveFieldKind (LdFld/StFld/Ldflda/LdSFld/StSFld; a
    // static FieldDefinition looks the same as an instance one here).
    // X64CodeGenerator reads size/signedness off instr.ResultType from it.
    public static GcRefKind GetFieldRefKind(MetadataReader reader, int fieldToken, Dictionary<TypeDefinitionHandle, int> structSizes, out bool isWide, out int size, out bool isSigned, out int structToken, out TypeKind numericKind)
    {
        var handle = MetadataTokens.EntityHandle(fieldToken);
        if (handle.Kind != HandleKind.FieldDefinition)
            throw new NotSupportedException($"Field access outside this assembly (token 0x{fieldToken:X})");
        var field = reader.GetFieldDefinition((FieldDefinitionHandle)handle);
        var blob = reader.GetBlobReader(field.Signature);
        blob.ReadSignatureHeader();
        size = ResolveTypeSize(ref blob, structSizes, out var kind, out isWide, out isSigned, out structToken, out numericKind);
        return kind;
    }
}
