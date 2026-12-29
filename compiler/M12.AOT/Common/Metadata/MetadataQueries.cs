using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

using M12.AOT.IL;

namespace M12.AOT.Metadata;

/// <summary>Small questions to the metadata, about names and constructors.</summary>
internal static class MetadataQueries
{
    public static bool IsCtorToken(MetadataReader reader, int token)
    {
        var h = MetadataTokens.EntityHandle(token);
        if (h.Kind == HandleKind.MethodDefinition)
            return reader.GetString(reader.GetMethodDefinition((MethodDefinitionHandle)h).Name) == ".ctor";
        if (h.Kind == HandleKind.MemberReference)
            return reader.GetString(reader.GetMemberReference((MemberReferenceHandle)h).Name) == ".ctor";
        return false;
    }

    // "String.Concat(2 parameters)" of a member reference, for an error message
    public static string CorlibMemberName(MetadataReader md, int token)
    {
        var h = MetadataTokens.EntityHandle(token);
        if (h.Kind != HandleKind.MemberReference)
            return $"method 0x{token:X}";
        var mr = md.GetMemberReference((MemberReferenceHandle)h);
        string type = mr.Parent.Kind == HandleKind.TypeReference
            ? md.GetString(md.GetTypeReference((TypeReferenceHandle)mr.Parent).Name) + "."
            : "";
        var sig = md.GetBlobReader(mr.Signature);
        sig.ReadSignatureHeader();
        return $"{type}{md.GetString(mr.Name)} ({sig.ReadCompressedInteger()} parameters)";
    }

    // corlib's System.Object::.ctor() as a newobj target (`new object()`)
    public static bool IsObjectCtor(MetadataReader reader, int token)
    {
        var h = MetadataTokens.EntityHandle(token);
        if (h.Kind != HandleKind.MemberReference)
            return false;
        var mr = reader.GetMemberReference((MemberReferenceHandle)h);
        return mr.Parent.Kind == HandleKind.TypeReference && reader.GetString(mr.Name) == ".ctor"
            && Sig.TypeRefNames[(TypeReferenceHandle)mr.Parent] == ("System", "Object")
            && CtorParamCount(reader, token) == 0;
    }

    public static int CtorParamCount(MetadataReader reader, int token)
    {
        var h = MetadataTokens.EntityHandle(token);
        BlobHandle sig = h.Kind == HandleKind.MethodDefinition ? reader.GetMethodDefinition((MethodDefinitionHandle)h).Signature
            : reader.GetMemberReference((MemberReferenceHandle)h).Signature;
        var blob = reader.GetBlobReader(sig);
        blob.ReadSignatureHeader();
        return blob.ReadCompressedInteger();
    }

    // Is this custom attribute ns.name (of another assembly or this one)?
    public static bool IsAttribute(MetadataReader reader, CustomAttributeHandle handle, string ns, string name)
    {
        var ctor = reader.GetCustomAttribute(handle).Constructor;
        EntityHandle type = ctor.Kind == HandleKind.MemberReference
            ? reader.GetMemberReference((MemberReferenceHandle)ctor).Parent
            : reader.GetMethodDefinition((MethodDefinitionHandle)ctor).GetDeclaringType();
        if (type.Kind == HandleKind.TypeReference)
        {
            var tr = reader.GetTypeReference((TypeReferenceHandle)type);
            return reader.GetString(tr.Name) == name && reader.GetString(tr.Namespace) == ns;
        }
        if (type.Kind != HandleKind.TypeDefinition)
            return false;
        var td = reader.GetTypeDefinition((TypeDefinitionHandle)type);
        return reader.GetString(td.Name) == name && reader.GetString(td.Namespace) == ns;
    }
}
