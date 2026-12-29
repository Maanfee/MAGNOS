using System.Reflection;
using System.Reflection.Metadata;

namespace M12.AOT.IL;

// Enums of the assembly being compiled: TypeDefinition -> the element-type
// byte of its underlying integer type (the type of its instance field
// `value__`). An enum value is that integer in IL, so a field, local,
// parameter or return of an enum type resolves to it (ResolveTypeSize's
// VALUETYPE case). Refilled per assembly - TypeDefinitionHandles are only
// meaningful for one MetadataReader. Enums of other assemblies
// (System.ConsoleColor, ...) stay unsupported.
internal static class EnumTypes
{
    public static readonly Dictionary<TypeDefinitionHandle, byte> Underlying = new();

    public static void Collect(MetadataReader reader)
    {
        Underlying.Clear();
        foreach (var th in reader.TypeDefinitions)
        {
            var td = reader.GetTypeDefinition(th);
            if (td.BaseType.Kind != HandleKind.TypeReference)
                continue;
            var baseRef = reader.GetTypeReference((TypeReferenceHandle)td.BaseType);
            if (reader.GetString(baseRef.Name) != "Enum" || reader.GetString(baseRef.Namespace) != "System")
                continue;
            foreach (var fh in td.GetFields())
            {
                var fd = reader.GetFieldDefinition(fh);
                if ((fd.Attributes & FieldAttributes.Static) != 0)
                    continue;
                var blob = reader.GetBlobReader(fd.Signature);
                blob.ReadSignatureHeader();
                Underlying[th] = blob.ReadByte();
            }
        }
    }

    public static int PrimitiveSize(byte b, out bool isWide, out bool isSigned, out TypeKind kind)
    {
        isWide = false;
        isSigned = false;
        kind = TypeKind.I32;
        switch (b)
        {
            case 0x02: kind = TypeKind.U32; return 1;
            case 0x03: kind = TypeKind.U32; return 2;
            case 0x04: isSigned = true; return 1;
            case 0x05: kind = TypeKind.U32; return 1;
            case 0x06: isSigned = true; return 2;
            case 0x07: kind = TypeKind.U32; return 2;
            case 0x08: return 4;
            case 0x09: kind = TypeKind.U32; return 4;
            case 0x0A: isWide = true; kind = TypeKind.I64; return 8;
            case 0x0B: isWide = true; kind = TypeKind.U64; return 8;
            default: throw new NotSupportedException($"enum with underlying element type 0x{b:X2}");
        }
    }
}
