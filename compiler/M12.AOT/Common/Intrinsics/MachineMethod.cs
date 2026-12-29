using System.Reflection;
using System.Reflection.Metadata;
using M12.AOT.Targets;
using M12.Compiler.Core;

namespace M12.AOT.Intrinsics;

/// <summary>
/// A `static extern` method: what stands for its body on the target CPU, read
/// from its attributes (compiler/M12.Compiler.Core, docs/CompilerFeatures.md):
///
///   [Native(arch, "label")]    Symbol: a hand-written routine, called;
///   [Intrinsic(arch, "name")]  Inline: machine instructions put at the call.
///
/// Anything else is an Error, never an empty method: no attribute for this
/// CPU, both or two of them, an unknown name, a wrong signature, a body.
/// </summary>
public sealed class MachineMethod
{
    const string Namespace = "M12.Compiler.Core";

    public string? Symbol { get; private init; }
    public InlineCode? Inline { get; private init; }
    public string? Error { get; private init; }

    /// <summary>Null: an ordinary method (it has a body and neither attribute,
    /// or it is abstract). signature: "System.Byte(System.Int32)".</summary>
    public static MachineMethod? Of(MetadataReader md, MethodDefinition method, TargetArchitecture architecture, Func<string> signature)
    {
        var rows = new List<(bool Native, string Text)>();
        bool marked = false;
        foreach (var h in method.GetCustomAttributes())
        {
            var ca = md.GetCustomAttribute(h);
            if (KindOf(md, ca) is not { } native)
                continue;
            marked = true;
            // the value: prolog 1, the enum (int32), the string (ECMA-335 II.23.3)
            var r = md.GetBlobReader(ca.Value);
            if (r.ReadUInt16() != 1)
                return new MachineMethod { Error = "its attribute cannot be read" };
            if ((TargetArchitecture)r.ReadInt32() == architecture)
                rows.Add((native, r.ReadSerializedString() ?? ""));
        }

        bool isExtern = method.RelativeVirtualAddress == 0 && (method.Attributes & MethodAttributes.Abstract) == 0;
        if (!marked && !isExtern)
            return null;
        string? error =
            !isExtern ? "[Intrinsic] and [Native] are for an extern method: this one has a body"
            : (method.Attributes & MethodAttributes.Static) == 0 ? "an extern method must be static"
            : rows.Count == 0 ? $"an extern method needs [Intrinsic] or [Native] for {architecture}"
            : rows.Count > 1 ? $"more than one [Intrinsic] / [Native] for {architecture}"
            : null;
        if (error != null)
            return new MachineMethod { Error = error };

        var (isNative, text) = rows[0];
        if (isNative)
            return IsLabel(text) ? new MachineMethod { Symbol = text } : new MachineMethod { Error = $"[Native]: \"{text}\" is not a label" };
        if (CpuBackends.For(architecture).FindIntrinsic(text) is not { } code)
            return new MachineMethod { Error = $"[Intrinsic]: {architecture} has no intrinsic \"{text}\"" };
        string own = signature();
        return own == code.Signature
            ? new MachineMethod { Inline = code }
            : new MachineMethod { Error = $"[Intrinsic]: \"{text}\" is {code.Signature}, the method is {own}" };
    }

    /// <summary>true [Native], false [Intrinsic], null another attribute.</summary>
    public static bool? KindOf(MetadataReader md, CustomAttribute ca)
    {
        if (ca.Constructor.Kind != HandleKind.MemberReference
            || md.GetMemberReference((MemberReferenceHandle)ca.Constructor).Parent is not { Kind: HandleKind.TypeReference } type)
            return null;
        var tr = md.GetTypeReference((TypeReferenceHandle)type);
        if (md.GetString(tr.Namespace) != Namespace)
            return null;
        return md.GetString(tr.Name) switch
        {
            "NativeAttribute" => true,
            "IntrinsicAttribute" => false,
            _ => null,
        };
    }

    // what goes into the .asm as it is: a plain nasm label
    internal static bool IsLabel(string s) =>
        s.Length > 0 && !char.IsAsciiDigit(s[0]) && s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}

/// <summary>An intrinsic's instructions. Arguments and result are where a call
/// has them (TargetAbi), so they replace the call and nothing around it.</summary>
public sealed record InlineCode(string Name, string Signature, string[] Lines);
