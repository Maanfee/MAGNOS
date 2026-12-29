using M12.AOT.CodeGen;
using System.Text;

namespace M12.AOT.X64;

/// <summary>
/// The border to code with the platform's own calling convention (MicrosoftX64Abi):
/// a call out through a `delegate* unmanaged`, and an [UnmanagedCallersOnly]
/// method called from there. Signatures are checked before (MethodCompiler):
/// integers and pointers only.
/// </summary>
public sealed partial class X64CodeGenerator
{
    /// <summary>The method's name for unmanaged callers; null = an ordinary method.</summary>
    private string? UnmanagedEntry { get; init; }

    /// <summary>calli through a `delegate* unmanaged`; the function pointer is in r11,
    /// the arguments are on the stack, the first deepest. rbx, which the callee
    /// keeps, holds rsp over the call.</summary>
    private void EmitUnmanagedCall(int argCount, bool returnsVoid)
    {
        var sig = X64Abi.ClassifyCall(argCount);
        EmitLoadRegisterArgsByAddress(sig);
        _sb.AppendLine("    mov rbx, rsp");
        _sb.AppendLine("    and rsp, -16");
        _sb.AppendLine($"    sub rsp, {X64Abi.Align16(MicrosoftX64Abi.ShadowBytes + 8 * sig.StackArgs)}   ; shadow space, stack arguments");
        for (int i = 0; i < sig.StackArgs; i++)
        {
            _sb.AppendLine($"    mov rax, [rbx + {X64Abi.ArgOffsetFromRsp(sig.RegisterArgs + i, argCount)}]   ; arg{sig.RegisterArgs + i}");
            _sb.AppendLine($"    mov [rsp + {MicrosoftX64Abi.ShadowBytes + 8 * i}], rax");
        }
        _sb.AppendLine("    cld");
        _sb.AppendLine("    call r11");
        _sb.AppendLine("    mov rsp, rbx");
        if (argCount > 0)
            _sb.AppendLine($"    add rsp, {sig.ArgsRegionBytes}");
        if (!returnsVoid)
            _sb.AppendLine("    push rax");
    }

    /// <summary>The label unmanaged code calls: it keeps what that caller expects
    /// kept and calls the method. The arguments, four at most, are in the right
    /// registers already.</summary>
    private string EmitUnmanagedEntry()
    {
        if (UnmanagedEntry == null)
            return "";
        var sb = new StringBuilder();
        void Line(string s) => sb.AppendLine("    " + s);
        void Xmms(Func<int, string, string> move)
        {
            for (int i = 0; i < MicrosoftX64Abi.KeptXmms; i++)
                Line(move(MicrosoftX64Abi.FirstKeptXmm + i, $"[rsp + {16 * i}]"));
        }
        // on entry rsp is 8 past a multiple of 16; rbp makes it even
        int pushed = 8 * MicrosoftX64Abi.KeptRegs.Length;
        int area = X64Abi.Align16(pushed + 16 * MicrosoftX64Abi.KeptXmms) - pushed;
        sb.AppendLine();
        sb.AppendLine($"global {UnmanagedEntry}");
        sb.AppendLine($"{UnmanagedEntry}:                  ; [UnmanagedCallersOnly] {_label}, {MicrosoftX64Abi.Instance.Name}");
        Line("push rbp");
        Line("mov rbp, rsp");
        foreach (string r in MicrosoftX64Abi.KeptRegs)
            Line("push " + r);
        Line($"sub rsp, {area}");
        Xmms((x, at) => $"movdqu {at}, xmm{x}");
        Line("cld");
        Line("call " + _label);
        Xmms((x, at) => $"movdqu xmm{x}, {at}");
        Line($"add rsp, {area}");
        foreach (string r in MicrosoftX64Abi.KeptRegs.Reverse())
            Line("pop " + r);
        Line("pop rbp");
        Line("ret");
        return sb.ToString();
    }
}
