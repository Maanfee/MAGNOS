using M12.AOT.CodeGen;
using M12.AOT.IL;
using M12.AOT.IR;

namespace M12.AOT.X64;

/// <summary>
/// float / double (SSE2). A float value on the evaluation stack is its IEEE
/// bits in one 8-byte slot - F32 in the low 32 bits, F64 in all 64 - so
/// every move, load, store, argument, return value (rax) and local is the
/// plain integer path of that size; only the operations below look at the
/// bits as a number, in xmm0/xmm1 (the kernel switches x87/SSE state per
/// process: process.asm proc_fpu).
///
/// Semantics (checked against the CLR by the host oracle,
/// CompilerFeatureTest.Floats):
///   * add/sub/mul/div: IEEE (div by zero = +-Inf, 0/0 = NaN - no exception);
///     rem = fmod (sign of the dividend; x87 fprem, exact);
///   * comparisons: ceq/cgt/clt are false on NaN, cgt.un/clt.un true; the
///     branches likewise (ucomis + the matching flags);
///   * float -> integer conv.*: truncation, saturating to the target range
///     (a small type: its own range, as .NET 11), NaN -> 0; conv.ovf.*: OverflowException outside the range
///     or on NaN; ckfinite: ArithmeticException on NaN / Inf.
/// </summary>
public sealed partial class X64CodeGenerator
{
    private static bool IsF(TypedValue t) => TypedValue.IsFloat(t.Kind);
    private static bool IsF64(TypedValue t) => t.Kind == TypeKind.F64;

    // 1 if node is a float operation emitted here.
    private bool TryEmitFloat(IRNode node)
    {
        switch (node)
        {
            case IRConst c when c.Op is M12Op.LdcR4 or M12Op.LdcR8:
                if (c.Op == M12Op.LdcR4)
                    _sb.AppendLine($"    mov eax, 0x{(uint)c.IntValue:X8}");
                else
                    _sb.AppendLine($"    mov rax, 0x{(ulong)c.IntValue:X16}");
                _sb.AppendLine("    push rax");
                return true;

            case IRBinary b when IsF(b.ResultType) && b.Op is M12Op.Add or M12Op.Sub or M12Op.Mul or M12Op.Div:
                {
                    bool d = IsF64(b.ResultType);
                    string sfx = d ? "sd" : "ss";
                    string op = b.Op switch { M12Op.Add => "add", M12Op.Sub => "sub", M12Op.Mul => "mul", _ => "div" };
                    PopFloats(d);
                    _sb.AppendLine($"    {op}{sfx} xmm0, xmm1");
                    PushFloat(d);
                    return true;
                }

            case IRBinary b when IsF(b.ResultType) && b.Op == M12Op.Rem:
                {
                    // fmod with the x87 (exact; the result has the dividend's sign,
                    // as C# %): [rsp] = divisor, [rsp+8] = dividend
                    string w = IsF64(b.ResultType) ? "qword" : "dword";
                    string tag = LabelFor(b.Offset);
                    _sb.AppendLine($"    fld {w} [rsp]");
                    _sb.AppendLine($"    fld {w} [rsp+8]");
                    _sb.AppendLine($"{tag}_fprem:");
                    _sb.AppendLine("    fprem");
                    _sb.AppendLine("    fnstsw ax");
                    _sb.AppendLine("    test ah, 4                     ; C2: partial remainder");
                    _sb.AppendLine($"    jnz {tag}_fprem");
                    _sb.AppendLine("    fstp st1");
                    if (!IsF64(b.ResultType))
                        _sb.AppendLine("    mov qword [rsp+8], 0");
                    _sb.AppendLine($"    fstp {w} [rsp+8]");
                    _sb.AppendLine("    add rsp, 8");
                    return true;
                }

            case IRBinary b when IsF(b.ResultType) && b.Op is M12Op.Ceq or M12Op.Cgt or M12Op.CgtUn or M12Op.Clt or M12Op.CltUn:
                {
                    // b.ResultType carries the OPERANDS' type for a comparison (see
                    // Verifier.FloatPair); the pushed value is an int 0/1.
                    bool d = IsF64(b.ResultType);
                    PopFloats(d);
                    string u = d ? "ucomisd" : "ucomiss";
                    switch (b.Op)
                    {
                        case M12Op.Ceq:
                            _sb.AppendLine($"    {u} xmm0, xmm1");
                            _sb.AppendLine("    sete al");
                            _sb.AppendLine("    setnp cl");
                            _sb.AppendLine("    and al, cl");
                            break;
                        case M12Op.Cgt: _sb.AppendLine($"    {u} xmm0, xmm1"); _sb.AppendLine("    seta al"); break;
                        case M12Op.CgtUn: _sb.AppendLine($"    {u} xmm1, xmm0"); _sb.AppendLine("    setb al"); break;
                        case M12Op.Clt: _sb.AppendLine($"    {u} xmm1, xmm0"); _sb.AppendLine("    seta al"); break;
                        case M12Op.CltUn: _sb.AppendLine($"    {u} xmm0, xmm1"); _sb.AppendLine("    setb al"); break;
                    }
                    _sb.AppendLine("    movzx eax, al");
                    _sb.AppendLine("    push rax");
                    return true;
                }

            case IRUnary u when u.Op == M12Op.Neg && IsF(u.ResultType):
                _sb.AppendLine("    pop rax");
                if (IsF64(u.ResultType))
                    _sb.AppendLine("    btc rax, 63");
                else
                    _sb.AppendLine("    xor eax, 0x80000000");
                _sb.AppendLine("    push rax");
                return true;

            case IRUnary u when u.Op is M12Op.ConvR4 or M12Op.ConvR8 or M12Op.ConvRUn:
                EmitToFloat(u);
                return true;

            case IRUnary u when u.Op == M12Op.Ckfinite:
                {
                    string tag = LabelFor(u.Offset);
                    Extern("m12_rt_throw_arith");
                    _sb.AppendLine("    mov rax, [rsp]");
                    if (IsF64(u.ResultType))
                    {
                        _sb.AppendLine("    shr rax, 52");
                        _sb.AppendLine("    and eax, 0x7FF");
                        _sb.AppendLine("    cmp eax, 0x7FF");
                    }
                    else
                    {
                        _sb.AppendLine("    shr eax, 23");
                        _sb.AppendLine("    and eax, 0xFF");
                        _sb.AppendLine("    cmp eax, 0xFF");
                    }
                    _sb.AppendLine($"    jne {tag}_fin");
                    _sb.AppendLine("    call m12_rt_throw_arith");
                    _sb.AppendLine($"{tag}_fin:");
                    return true;
                }

            case IRUnary u when IsF(u.Source?.OperandType ?? default) &&
                u.Op is M12Op.ConvI4 or M12Op.ConvI8 or M12Op.ConvU8 or M12Op.ConvI1 or M12Op.ConvI2 or M12Op.ConvU1 or M12Op.ConvU2:
                EmitFromFloat(u, u.Source!.OperandType, checkedConv: false, target: ConvTarget(u));
                return true;

            case IROp o when o.Op == M12Op.ConvOvf && IsF(o.Source?.OperandType ?? default):
                EmitFromFloat(o, o.Source!.OperandType, checkedConv: true, target: (ConvOvfTarget)(o.Source!.Aux & 0xFF));
                return true;

            case IRBranch br when IsF(br.ResultType) && br.Op is M12Op.Beq or M12Op.Bne or M12Op.Bgt or M12Op.Bge
                or M12Op.Blt or M12Op.Ble or M12Op.BgtUn or M12Op.BgeUn or M12Op.BltUn or M12Op.BleUn:
                EmitFloatBranch(br);
                return true;
        }
        return false;
    }

    // pop b -> xmm1, a -> xmm0
    private void PopFloats(bool d)
    {
        _sb.AppendLine("    pop rcx");
        _sb.AppendLine("    pop rax");
        if (d)
        {
            _sb.AppendLine("    movq xmm0, rax");
            _sb.AppendLine("    movq xmm1, rcx");
        }
        else
        {
            _sb.AppendLine("    movd xmm0, eax");
            _sb.AppendLine("    movd xmm1, ecx");
        }
    }

    private void PushFloat(bool d)
    {
        _sb.AppendLine(d ? "    movq rax, xmm0" : "    movd eax, xmm0");
        _sb.AppendLine("    push rax");
    }

    private void EmitFloatBranch(IRBranch br)
    {
        bool d = IsF64(br.ResultType);
        PopFloats(d);
        string u = d ? "ucomisd" : "ucomiss";
        string t = LabelFor(br.Target!.Start);
        string ab = $"    {u} xmm0, xmm1", ba = $"    {u} xmm1, xmm0";
        switch (br.Op)
        {
            case M12Op.Beq:
                {
                    string skip = LabelFor(br.Offset) + "_nb";
                    _sb.AppendLine(ab);
                    _sb.AppendLine($"    jp {skip}");
                    _sb.AppendLine($"    je {t}");
                    _sb.AppendLine($"{skip}:");
                    break;
                }
            case M12Op.Bne: _sb.AppendLine(ab); _sb.AppendLine($"    jp {t}"); _sb.AppendLine($"    jne {t}"); break;   // bne.un
            case M12Op.Bgt: _sb.AppendLine(ab); _sb.AppendLine($"    ja {t}"); break;
            case M12Op.Bge: _sb.AppendLine(ab); _sb.AppendLine($"    jae {t}"); break;
            case M12Op.Blt: _sb.AppendLine(ba); _sb.AppendLine($"    ja {t}"); break;
            case M12Op.Ble: _sb.AppendLine(ba); _sb.AppendLine($"    jae {t}"); break;
            case M12Op.BgtUn: _sb.AppendLine(ba); _sb.AppendLine($"    jb {t}"); break;
            case M12Op.BgeUn: _sb.AppendLine(ba); _sb.AppendLine($"    jbe {t}"); break;
            case M12Op.BltUn: _sb.AppendLine(ab); _sb.AppendLine($"    jb {t}"); break;
            case M12Op.BleUn: _sb.AppendLine(ab); _sb.AppendLine($"    jbe {t}"); break;
        }
    }

    // conv.r4 / conv.r8 / conv.r.un -> xmm0, pushed as the target type's bits.
    private void EmitToFloat(IRUnary u)
    {
        var src = u.Source?.OperandType ?? TypedValue.I32;
        bool toD = u.Op != M12Op.ConvR4;
        string sfx = toD ? "sd" : "ss";
        string tag = LabelFor(u.Offset);
        _sb.AppendLine("    pop rax");
        if (IsF(src))
        {
            bool fromD = IsF64(src);
            if (fromD == toD)
            {
                _sb.AppendLine("    push rax");            // conv.r8 of a double: as is
                return;
            }
            if (fromD)
            {
                _sb.AppendLine("    movq xmm0, rax");
                _sb.AppendLine("    cvtsd2ss xmm0, xmm0");
            }
            else
            {
                _sb.AppendLine("    movd xmm0, eax");
                _sb.AppendLine("    cvtss2sd xmm0, xmm0");
            }
            PushFloat(toD);
            return;
        }
        bool unsignedSrc = u.Op == M12Op.ConvRUn || src.Kind is TypeKind.U32 or TypeKind.U64 or TypeKind.NativeUInt;
        bool wideSrc = src.Wide;
        if (!wideSrc)
        {
            // 32-bit source: sign- or zero-extend, then the exact 64-bit convert
            _sb.AppendLine(unsignedSrc ? "    mov eax, eax" : "    movsxd rax, eax");
            _sb.AppendLine($"    cvtsi2{sfx} xmm0, rax");
        }
        else if (!unsignedSrc)
            _sb.AppendLine($"    cvtsi2{sfx} xmm0, rax");
        else
        {
            // unsigned 64-bit: below 2^63 as signed; above, halve (keeping the
            // lowest bit for correct rounding), convert, double
            _sb.AppendLine("    test rax, rax");
            _sb.AppendLine($"    js {tag}_u64");
            _sb.AppendLine($"    cvtsi2{sfx} xmm0, rax");
            _sb.AppendLine($"    jmp {tag}_u64d");
            _sb.AppendLine($"{tag}_u64:");
            _sb.AppendLine("    mov rcx, rax");
            _sb.AppendLine("    shr rcx, 1");
            _sb.AppendLine("    and eax, 1");
            _sb.AppendLine("    or rcx, rax");
            _sb.AppendLine($"    cvtsi2{sfx} xmm0, rcx");
            _sb.AppendLine($"    add{sfx} xmm0, xmm0");
            _sb.AppendLine($"{tag}_u64d:");
        }
        PushFloat(toD);
    }

    // The integer target of a plain conv.* (Aux on ConvI4: 0 i4, 1 u4, 2 i, 3 u).
    private static ConvOvfTarget ConvTarget(IRUnary u) => u.Op switch
    {
        // conv.i1 / i2 / u1 / u2 of a float: saturated to the small type's own
        // range, as .NET 11 does ((byte)300.7 = 255, (sbyte)-200.0 = -128;
        // .NET 9/10 saturated to int32, then truncated: 44, 56)
        M12Op.ConvI1 => ConvOvfTarget.I1,
        M12Op.ConvI2 => ConvOvfTarget.I2,
        M12Op.ConvU1 => ConvOvfTarget.U1,
        M12Op.ConvU2 => ConvOvfTarget.U2,
        M12Op.ConvI8 => ConvOvfTarget.I8,
        M12Op.ConvU8 => ConvOvfTarget.U8,
        _ => (u.Source?.Aux ?? 0) switch { 1 => ConvOvfTarget.U4, 2 => ConvOvfTarget.I8, 3 => ConvOvfTarget.U8, _ => ConvOvfTarget.I4 },
    };

    private static (double Lo, double Hi, long Min, ulong Max, bool Signed) Range(ConvOvfTarget t) => t switch
    {
        ConvOvfTarget.I1 => (-129.0, 128.0, sbyte.MinValue, (ulong)sbyte.MaxValue, true),
        ConvOvfTarget.I2 => (-32769.0, 32768.0, short.MinValue, (ulong)short.MaxValue, true),
        ConvOvfTarget.I4 => (-2147483649.0, 2147483648.0, int.MinValue, int.MaxValue, true),
        ConvOvfTarget.U1 => (-1.0, 256.0, 0, byte.MaxValue, false),
        ConvOvfTarget.U2 => (-1.0, 65536.0, 0, ushort.MaxValue, false),
        ConvOvfTarget.U4 => (-1.0, 4294967296.0, 0, uint.MaxValue, false),
        ConvOvfTarget.U8 or ConvOvfTarget.U => (-1.0, 18446744073709551616.0, 0, ulong.MaxValue, false),
        _ => (-9223372036854777856.0, 9223372036854775808.0, long.MinValue, long.MaxValue, true),   // I8, I
    };

    private static string Bits(double v) => $"0x{(ulong)BitConverter.DoubleToInt64Bits(v):X16}";

    /// <summary>
    /// float -> integer. The value is widened to double (exact), then:
    /// plain conv - NaN 0, below the range the minimum, above it the maximum,
    /// else the truncation; conv.ovf - NaN or outside (Lo, Hi) throws
    /// OverflowException. The result (64-bit, in range) is pushed.
    /// </summary>
    private void EmitFromFloat(IRNode n, TypedValue src, bool checkedConv, ConvOvfTarget target)
    {
        string tag = LabelFor(n.Offset);
        var r = Range(target);
        _sb.AppendLine("    pop rax");
        if (IsF64(src))
            _sb.AppendLine("    movq xmm0, rax");
        else
        {
            _sb.AppendLine("    movd xmm0, eax");
            _sb.AppendLine("    cvtss2sd xmm0, xmm0");
        }
        if (checkedConv)
            Extern("m12_rt_throw_overflow");
        string nan = checkedConv ? $"{tag}_fovf" : $"{tag}_fnan";
        string low = checkedConv ? $"{tag}_fovf" : $"{tag}_flo";
        string high = checkedConv ? $"{tag}_fovf" : $"{tag}_fhi";
        _sb.AppendLine("    ucomisd xmm0, xmm0");
        _sb.AppendLine($"    jp {nan}");
        // x <= Lo: below the range
        _sb.AppendLine($"    mov rcx, {Bits(r.Lo)}");
        _sb.AppendLine("    movq xmm1, rcx");
        _sb.AppendLine("    ucomisd xmm0, xmm1");
        _sb.AppendLine($"    jbe {low}");
        // x >= Hi: above it
        _sb.AppendLine($"    mov rcx, {Bits(r.Hi)}");
        _sb.AppendLine("    movq xmm1, rcx");
        _sb.AppendLine("    ucomisd xmm0, xmm1");
        _sb.AppendLine($"    jae {high}");
        if (r.Signed || target is ConvOvfTarget.U1 or ConvOvfTarget.U2 or ConvOvfTarget.U4)
            _sb.AppendLine("    cvttsd2si rax, xmm0");      // fits a signed 64-bit integer
        else
        {
            // u64: at or above 2^63 subtract it first, add it back as the top bit
            _sb.AppendLine("    mov rcx, 0x43E0000000000000      ; 2^63");
            _sb.AppendLine("    movq xmm1, rcx");
            _sb.AppendLine("    ucomisd xmm0, xmm1");
            _sb.AppendLine($"    jae {tag}_fbig");
            _sb.AppendLine("    cvttsd2si rax, xmm0");
            _sb.AppendLine($"    jmp {tag}_fdone");
            _sb.AppendLine($"{tag}_fbig:");
            _sb.AppendLine("    subsd xmm0, xmm1");
            _sb.AppendLine("    cvttsd2si rax, xmm0");
            _sb.AppendLine("    btc rax, 63");
        }
        _sb.AppendLine($"    jmp {tag}_fdone");
        if (checkedConv)
        {
            _sb.AppendLine($"{tag}_fovf:");
            _sb.AppendLine("    call m12_rt_throw_overflow");
        }
        else
        {
            _sb.AppendLine($"{tag}_fnan:");
            _sb.AppendLine("    xor eax, eax");
            _sb.AppendLine($"    jmp {tag}_fdone");
            _sb.AppendLine($"{tag}_flo:");
            _sb.AppendLine($"    mov rax, {r.Min}");
            _sb.AppendLine($"    jmp {tag}_fdone");
            _sb.AppendLine($"{tag}_fhi:");
            _sb.AppendLine($"    mov rax, 0x{r.Max:X}");
        }
        _sb.AppendLine($"{tag}_fdone:");
        if (!checkedConv)
        {
            string? narrow = (n as IRUnary)?.Op switch
            {
                M12Op.ConvI1 => "movsx eax, al",
                M12Op.ConvU1 => "movzx eax, al",
                M12Op.ConvI2 => "movsx eax, ax",
                M12Op.ConvU2 => "movzx eax, ax",
                _ => null,
            };
            if (narrow != null)
                _sb.AppendLine("    " + narrow);
        }
        _sb.AppendLine("    push rax");
    }
}

/// <summary>calli and break.</summary>
public sealed partial class X64CodeGenerator
{
    /// <summary>calli's standalone signature token -> (argument count incl. an
    /// explicit this, returns void, the platform's calling convention). Set by MethodCompiler.</summary>
    public Func<int, (int ArgCount, bool ReturnsVoid, bool Unmanaged)>? ResolveCalliSig { get; set; }

    /// <summary>calli: the function pointer (pushed last - ldftn / a delegate*
    /// value) goes to r11, then exactly a direct call's argument passing
    /// (X64Abi: rcx, rdx, r8, r9, then the stack) and `call r11`.</summary>
    private void EmitCalli(IRCall call)
    {
        if (ResolveCalliSig == null)
            throw new NotSupportedException("calli: no signature resolver");
        var (argCount, returnsVoid, unmanaged) = ResolveCalliSig(call.Token);
        if (argCount > X64Abi.MaxArgCount)
            throw new NotSupportedException($"calli with {argCount} arguments exceeds maximum {X64Abi.MaxArgCount}");
        _sb.AppendLine("    pop r11                      ; the function pointer");
        if (unmanaged)
        {
            EmitUnmanagedCall(argCount, returnsVoid);
            return;
        }
        var sig = X64Abi.ClassifyCall(argCount);
        if (sig.StackArgs == 0)
            EmitPopArgsToRegisters(argCount, 0);
        else
        {
            EmitLoadRegisterArgsByAddress(sig);
            EmitPushStackArgsForCall(sig);
        }
        _sb.AppendLine("    call r11");
        if (sig.StackArgs > 0)
            _sb.AppendLine($"    add rsp, {8 * (sig.StackArgs + sig.TotalArgs)}   ; stack-arg copies + the arg region");
        if (!returnsVoid)
            _sb.AppendLine("    push rax");
    }
}

/// <summary>Signed integer division.</summary>
public sealed partial class X64CodeGenerator
{
    /// <summary>
    /// div / rem (signed). A divisor of -1 is done without idiv: MinValue / -1
    /// (and % -1) overflows idiv - a #DE, which the runtime turns into a
    /// DivideByZeroException - where .NET throws OverflowException; any
    /// other x / -1 is -x, x % -1 is 0. A zero divisor still reaches idiv:
    /// #DE -> DivideByZeroException, as .NET.
    /// </summary>
    private void EmitSignedDivide(IRBinary b, bool remainder)
    {
        bool w = Uses64BitArith(b.ResultType);
        string tag = LabelFor(b.Offset);
        string acc = w ? "rax" : "eax", div = w ? "rbx" : "ebx";
        Extern("m12_rt_throw_overflow");
        PopPair(b);
        _sb.AppendLine($"    cmp {div}, -1");
        _sb.AppendLine($"    jne {tag}_idiv");
        if (w)
        {
            _sb.AppendLine("    mov rcx, 0x8000000000000000");
            _sb.AppendLine("    cmp rax, rcx");
        }
        else
            _sb.AppendLine("    cmp eax, 0x80000000");
        _sb.AppendLine($"    jne {tag}_m1");
        _sb.AppendLine("    call m12_rt_throw_overflow");
        _sb.AppendLine($"{tag}_m1:");
        if (remainder)
            _sb.AppendLine("    xor eax, eax");
        else
            _sb.AppendLine($"    neg {acc}");
        _sb.AppendLine($"    jmp {tag}_idone");
        _sb.AppendLine($"{tag}_idiv:");
        _sb.AppendLine(w ? "    cqo" : "    cdq");
        _sb.AppendLine($"    idiv {div}");
        if (remainder)
            _sb.AppendLine("    mov rax, rdx");
        _sb.AppendLine($"{tag}_idone:");
        _sb.AppendLine("    push rax");
    }
}
