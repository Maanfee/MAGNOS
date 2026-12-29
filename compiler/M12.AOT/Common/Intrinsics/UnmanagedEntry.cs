using System.Reflection.Metadata;
using M12.AOT.Metadata;

namespace M12.AOT.Intrinsics;

/// <summary>
/// [UnmanagedCallersOnly(EntryPoint = "label")]: a method that code with the
/// platform's calling convention calls (TargetProfile.UnmanagedAbi) - the EFI
/// loader's entry. The compiler writes the method and, under that label, the
/// way in (Arch/X64/CodeGen/X64Unmanaged.cs).
/// </summary>
public static class UnmanagedEntry
{
    public const string Namespace = "System.Runtime.InteropServices", Name = "UnmanagedCallersOnlyAttribute";

    /// <summary>The label, or null: an ordinary method.</summary>
    public static string? LabelOf(MetadataReader md, MethodDefinition method)
    {
        foreach (var h in method.GetCustomAttributes())
        {
            if (!MetadataQueries.IsAttribute(md, h, Namespace, Name))
                continue;
            // the value: prolog 1, one named argument, a field (0x53) of type
            // string (0x0E), its name, the string (ECMA-335 II.23.3)
            var r = md.GetBlobReader(md.GetCustomAttribute(h).Value);
            if (r.ReadUInt16() == 1 && r.ReadUInt16() == 1 && r.ReadByte() == 0x53 && r.ReadByte() == 0x0E
                && r.ReadSerializedString() == "EntryPoint" && r.ReadSerializedString() is { } label && MachineMethod.IsLabel(label))
                return label;
            throw new NotSupportedException("[UnmanagedCallersOnly] needs EntryPoint = \"a label\", and nothing else");
        }
        return null;
    }
}
