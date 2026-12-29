using M12.AOT.CodeGen;
using At = M12.AOT.CodeGen.ObjectLayout;
using M12.AOT.IL;
using M12.AOT.IR;
using M12.AOT.Intrinsics;
using M12.AOT.Output;

namespace M12.AOT.X64;

/// <summary>
/// CodeGen for the opcodes added with docs/EN/CompilerFeatures.md (the generic
/// IROp node, checked arithmetic, catch dispatch, lazy static constructors).
/// Everything the compiler knows about the metadata arrives through the
/// resolver properties below, set right after construction (like
/// RethrowSlots), so the long constructor signature stays unchanged.
///
/// Runtime helpers called from here (m12_rt_isinst, m12_rt_throw_*, ...)
/// are generated per unit by Arch/X64/Runtime into m12_objrt_*_&lt;unit&gt;.asm.
/// </summary>
public sealed partial class X64CodeGenerator
{
    public Func<int, TypeCodegenInfo>? TypeInfoOf { get; set; }
    /// <summary>static field token -> base label of its type's lazy static
    /// constructor (m12_cctor_X: ensure function, m12_cctor_X_state: guard
    /// byte), null when the type has none.</summary>
    public Func<int, string?>? CctorOfStaticField { get; set; }
    /// <summary>This method is that type's .cctor: its own accesses skip the check.</summary>
    public string? CurrentCctorBase { get; set; }
    /// <summary>Precise (not beforefieldinit) type: static methods and
    /// constructors run the type's static constructor first.</summary>
    public string? PrologueCctorBase { get; set; }
    public Func<int, string>? MethodLabelOf { get; set; }
    public Func<int, InlineCode?>? InlineCodeOf { get; set; }
    public Func<int, int>? VirtualSlotOf { get; set; }
    public Func<int, string?>? ArrayImplOf { get; set; }
    public Func<int, IReadOnlyList<string>?>? DispatchNeeds { get; set; }
    public Func<int, string>? FieldDataOf { get; set; }
    public Func<int, (int Code, string Primitive)>? UnboxAs { get; set; }
    public Func<int, bool>? IsValueTypeMethod { get; set; }
    public Func<int, bool>? CtorIsValueType { get; set; }
    /// <summary>(constrained type token, method token) -> the value type's own
    /// implementation label, or null (then `this` is boxed).</summary>
    public Func<int, int, string?>? ConstrainedImpl { get; set; }

    /// <summary>The method's first parameter is an object reference.</summary>
    public Func<int, bool>? TakesObject { get; set; }
    /// <summary>catch type token -> descriptor label, "" = catches everything.</summary>
    public Func<int, string>? CatchTypeDescriptor { get; set; }

    /// <summary>Heap layout label (m12_gcl_*, docs/EN/GC.md §12) of a newobj's
    /// object (ctor token), a newarr's array (element token), a box's value
    /// (type token); null = none, the collector scans every word.</summary>
    public Func<int, string?>? GcLayoutOfNewObj { get; set; }
    public Func<int, string?>? GcLayoutOfArray { get; set; }
    public Func<int, string?>? GcLayoutOfBox { get; set; }
    /// <summary>newarr's element token -> the array type's descriptor label
    /// (stored in the array's arr-4 dword); null = none (left 0: unchecked).</summary>
    public Func<int, string?>? ArrayTypeOfElement { get; set; }

    // A new block's layout, into the high half of its header's flag word
    // (allocPtr-4; m12_rt_alloc leaves it 0 = scan every word). ptr = the
    // allocation (not 0), scratch = a free legacy register (rbx, rcx ...).
    private void EmitGcLayout(string? label, string ptr, string scratch)
    {
        if (label == null)
            return;
        Extern(label);
        _sb.AppendLine($"    lea {scratch}, [rel {label}]");
        _sb.AppendLine($"    mov dword [{ptr}{At.GcLayout}], e{scratch.Substring(1)}   ; GC layout");
    }

    private TypeCodegenInfo TypeInfo(int token) =>
        TypeInfoOf?.Invoke(token) ?? throw new NotSupportedException($"no type information for token 0x{token:X}");

    private static int RoundScalar(int size) => size <= 1 ? 1 : size == 2 ? 2 : size <= 4 ? 4 : 8;

    private void Extern(string sym)
    {
        _externs.Add(sym);
    }

    /// <summary>Stores the low `size` bytes of rcx at [baseReg] (any size 1..8).</summary>
    private void EmitStoreRcx(string baseReg, int size)
    {
        if (size == 8) { _sb.AppendLine($"    mov qword [{baseReg}], rcx"); return; }
        int off = 0;
        while (size > 0)
        {
            string at = off == 0 ? $"[{baseReg}]" : $"[{baseReg}+{off}]";
            if (size >= 4) { _sb.AppendLine($"    mov dword {at}, ecx"); _sb.AppendLine("    shr rcx, 32"); off += 4; size -= 4; }
            else if (size >= 2) { _sb.AppendLine($"    mov word {at}, cx"); _sb.AppendLine("    shr rcx, 16"); off += 2; size -= 2; }
            else { _sb.AppendLine($"    mov byte {at}, cl"); off += 1; size -= 1; }
        }
    }

    /// <summary>Copies `size` bytes [rsi] -> [rdi] (rcx, rsi, rdi clobbered).</summary>
    private void EmitBlockCopy(int size)
    {
        if (size % 8 == 0)
        {
            EmitStructCopy("rsi", "rdi", size);
            return;
        }
        _sb.AppendLine("    cld");
        _sb.AppendLine($"    mov ecx, {size}");
        _sb.AppendLine("    rep movsb");
    }

    // A lazy static-constructor check: state 2 = done; anything else goes
    // through m12_cctor_X, which runs the .cctor once (state 0 -> 1 -> 2)
    // and returns at once while it runs (1: a recursive access, as ECMA);
    // in a program another thread waits there until it has run.
    private void EmitCctorCheck(string cctorBase, string tag)
    {
        Extern(cctorBase);
        Extern(cctorBase + "_state");
        _sb.AppendLine($"    cmp byte [rel {cctorBase}_state], 2");
        _sb.AppendLine($"    je {tag}_cc");
        _sb.AppendLine($"    call {cctorBase}");
        _sb.AppendLine($"{tag}_cc:");
    }

    private void EmitStaticFieldCctor(IRFieldAccess f)
    {
        string? cc = CctorOfStaticField?.Invoke(f.Token);
        if (cc != null && cc != CurrentCctorBase)
            EmitCctorCheck(cc, LabelFor(f.Offset));
    }

    private void EmitOverflowTail(string tag, bool pushRax = true)
    {
        Extern("m12_rt_throw_overflow");
        _sb.AppendLine($"    jmp {tag}_ok");
        _sb.AppendLine($"{tag}_ovf:");
        _sb.AppendLine("    call m12_rt_throw_overflow");
        _sb.AppendLine($"{tag}_ok:");
        if (pushRax)
            _sb.AppendLine("    push rax");
    }

    /// <summary>add/sub/mul .ovf[.un]: the plain op, then jo (signed) / jc (unsigned).</summary>
    private void EmitCheckedBinary(IRBinary b)
    {
        string tag = LabelFor(b.Offset);
        string acc = Acc(b.ResultType), scr = Scratch(b.ResultType);
        PopPair(b);
        switch (b.Op)
        {
            case M12Op.AddOvf: _sb.AppendLine($"    add {acc}, {scr}"); _sb.AppendLine($"    jo {tag}_ovf"); break;
            case M12Op.AddOvfUn: _sb.AppendLine($"    add {acc}, {scr}"); _sb.AppendLine($"    jc {tag}_ovf"); break;
            case M12Op.SubOvf: _sb.AppendLine($"    sub {acc}, {scr}"); _sb.AppendLine($"    jo {tag}_ovf"); break;
            case M12Op.SubOvfUn: _sb.AppendLine($"    sub {acc}, {scr}"); _sb.AppendLine($"    jc {tag}_ovf"); break;
            case M12Op.MulOvf: _sb.AppendLine($"    imul {acc}, {scr}"); _sb.AppendLine($"    jo {tag}_ovf"); break;
            case M12Op.MulOvfUn: _sb.AppendLine($"    mul {scr}"); _sb.AppendLine($"    jc {tag}_ovf"); break;
        }
        EmitOverflowTail(tag);
    }

    private void EmitGenericOp(IROp op)
    {
        string tag = LabelFor(op.Offset);
        switch (op.Op)
        {
            case M12Op.LdObj:
                {
                    var t = TypeInfo(op.Token);
                    _sb.AppendLine("    pop rax");
                    if (t.IsValueType && !StackSlot.Fits(t.Size))
                    {
                        // copied into this site's frame temp right away: the value
                        // (an address on the stack) must not follow later writes
                        // through the source reference
                        int buf = _retBufOffset[op];
                        _sb.AppendLine("    mov rsi, rax");
                        _sb.AppendLine($"    lea rdi, [rbp-{buf}]");
                        EmitStructCopy("rsi", "rdi", (t.Size + 7) & ~7);
                        _sb.AppendLine("    push rdi                 ; the struct value = its copy's address");
                    }
                    else
                        EmitLoadSized("[rax]", t.IsValueType ? RoundScalar(t.Size) : 8, t.Signed);
                    break;
                }
            case M12Op.StObj:
                {
                    var t = TypeInfo(op.Token);
                    if (t.IsValueType && !StackSlot.Fits(t.Size))
                    {
                        _sb.AppendLine("    pop rsi                  ; the struct value (its address)");
                        _sb.AppendLine("    pop rdi");
                        EmitStructCopy("rsi", "rdi", t.Size);
                        break;
                    }
                    _sb.AppendLine("    pop rcx");
                    _sb.AppendLine("    pop rax");
                    EmitStoreRcx("rax", t.IsValueType ? t.Size : 8);
                    break;
                }
            case M12Op.CpObj:
                {
                    var t = TypeInfo(op.Token);
                    _sb.AppendLine("    pop rsi");
                    _sb.AppendLine("    pop rdi");
                    EmitBlockCopy(t.IsValueType ? t.Size : 8);
                    break;
                }
            case M12Op.CpBlk:
                _sb.AppendLine("    pop rcx");
                _sb.AppendLine("    pop rsi");
                _sb.AppendLine("    pop rdi");
                _sb.AppendLine("    mov ecx, ecx");
                _sb.AppendLine("    cld");
                _sb.AppendLine("    rep movsb");
                break;
            case M12Op.InitBlk:
                _sb.AppendLine("    pop rcx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    pop rdi");
                _sb.AppendLine("    mov ecx, ecx");
                _sb.AppendLine("    cld");
                _sb.AppendLine("    rep stosb");
                break;
            case M12Op.SizeOf:
                {
                    var t = TypeInfo(op.Token);
                    _sb.AppendLine($"    mov eax, {(t.IsValueType ? t.Size : 8)}");
                    _sb.AppendLine("    push rax");
                    break;
                }
            case M12Op.Localloc:
                // The block is carved below rsp; StackBalance.cs counts this
                // dynamic `sub rsp, rcx` as frame growth (the IL stack holds
                // only the size here - the Verifier requires it), and the
                // epilogue's mov rsp, rbp releases it. Zero-filled (C#
                // methods are localsinit).
                _sb.AppendLine("    pop rcx");
                _sb.AppendLine("    mov ecx, ecx");
                _sb.AppendLine("    add rcx, 15");
                _sb.AppendLine("    and rcx, -16");
                _sb.AppendLine("    sub rsp, rcx");
                _sb.AppendLine("    mov rdi, rsp");
                _sb.AppendLine("    mov rdx, rdi");
                _sb.AppendLine("    xor eax, eax");
                _sb.AppendLine("    cld");
                _sb.AppendLine("    rep stosb");
                _sb.AppendLine("    push rdx");
                break;
            case M12Op.ConvOvf:
                EmitConvOvf(op, tag);
                break;
            case M12Op.Box:
                {
                    var t = TypeInfo(op.Token);
                    if (!t.IsValueType)
                        break;   // box of a reference type: the value already is the reference
                    int box = 8 + ((t.Size + 7) & ~7);
                    Extern("m12_rt_alloc");
                    Extern(t.Descriptor);
                    _sb.AppendLine($"    mov ecx, {box}");
                    _sb.AppendLine("    call m12_rt_alloc          ; the value stays on the stack (GC-visible) meanwhile");
                    _sb.AppendLine("    pop rsi");
                    _sb.AppendLine("    test rax, rax");
                    _sb.AppendLine($"    jz {tag}_boxed");
                    _sb.AppendLine($"    lea rbx, [rel {t.Descriptor}]");
                    _sb.AppendLine("    mov [rax], rbx");
                    EmitGcLayout(GcLayoutOfBox?.Invoke(op.Token), "rax", "rbx");
                    if (!StackSlot.Fits(t.Size))
                    {
                        // EmitStructCopy moves through rax: the box's
                        // address comes back from rdi (it pushed the last
                        // qword of the value instead - test gcprecise)
                        _sb.AppendLine($"    lea rdi, [rax{At.BoxValue}]");
                        EmitStructCopy("rsi", "rdi", (t.Size + 7) & ~7);
                        _sb.AppendLine($"    lea rax, [rdi{At.BoxOfValue}]");
                    }
                    else
                        _sb.AppendLine($"    mov [rax{At.BoxValue}], rsi");
                    _sb.AppendLine($"{tag}_boxed:");
                    _sb.AppendLine("    push rax");
                    break;
                }
            case M12Op.Unbox:
            case M12Op.UnboxAny:
                {
                    var t = TypeInfo(op.Token);
                    if (!t.IsValueType)
                    {
                        EmitCast(t, tag, M12Op.CastClass);
                        break;
                    }
                    Extern("m12_rt_throw_null");
                    Extern("m12_rt_throw_cast");
                    Extern(t.Descriptor);
                    _sb.AppendLine("    pop rax");
                    _sb.AppendLine("    test rax, rax");
                    _sb.AppendLine($"    jnz {tag}_nn");
                    _sb.AppendLine("    call m12_rt_throw_null");
                    _sb.AppendLine($"{tag}_nn:");
                    _sb.AppendLine($"    lea rbx, [rel {t.Descriptor}]");
                    _sb.AppendLine("    cmp [rax], rbx");
                    _sb.AppendLine($"    je {tag}_ty");
                    if (UnboxAs?.Invoke(op.Token) is { Code: > 0 } like)
                    {
                        // an enum's box as its underlying type, the other way
                        // round, or another enum of it (ECMA III.4.32)
                        Extern("m12_rt_unbox_like");
                        Extern(like.Primitive);
                        _sb.AppendLine($"    lea rbx, [rel {like.Primitive}]");
                        _sb.AppendLine($"    mov ecx, {like.Code}");
                        _sb.AppendLine("    call m12_rt_unbox_like");
                    }
                    else
                        _sb.AppendLine("    call m12_rt_throw_cast");
                    _sb.AppendLine($"{tag}_ty:");
                    if (op.Op == M12Op.Unbox || !StackSlot.Fits(t.Size))
                    {
                        _sb.AppendLine("    add rax, 8");
                        _sb.AppendLine("    push rax");
                    }
                    else
                        EmitLoadSized($"[rax{At.BoxValue}]", RoundScalar(t.Size), t.Signed);
                    break;
                }
            case M12Op.IsInst:
            case M12Op.CastClass:
                EmitCast(TypeInfo(op.Token), tag, op.Op);
                break;
            case M12Op.LdToken:
                {
                    var h = System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(op.Token);
                    string label;
                    if (h.Kind == System.Reflection.Metadata.HandleKind.FieldDefinition)
                        label = FieldDataOf?.Invoke(op.Token) ?? throw new NotSupportedException("ldtoken <field>: no data resolver");
                    else if (h.Kind == System.Reflection.Metadata.HandleKind.MethodDefinition || h.Kind == System.Reflection.Metadata.HandleKind.MemberReference)
                        throw new NotSupportedException("ldtoken of a method/member is not supported (only types and array-initializer fields)");
                    else
                        label = TypeInfo(op.Token).Descriptor;
                    if (label.Length == 0)
                        throw new NotSupportedException($"ldtoken 0x{op.Token:X}: the type has no descriptor");
                    Extern(label);
                    _sb.AppendLine($"    lea rax, [rel {label}]");
                    _sb.AppendLine("    push rax");
                    break;
                }
            case M12Op.Ldftn:
                {
                    string label = MethodLabelOf?.Invoke(op.Token) ?? throw new NotSupportedException("ldftn: no method resolver");
                    Extern(label);
                    _sb.AppendLine($"    lea rax, [rel {label}]");
                    _sb.AppendLine("    push rax");
                    break;
                }
            case M12Op.Ldvirtftn:
                {
                    int slot = VirtualSlotOf?.Invoke(op.Token) ?? -1;
                    if (slot < 0)
                    {
                        string label = MethodLabelOf?.Invoke(op.Token) ?? throw new NotSupportedException("ldvirtftn: no method resolver");
                        Extern(label);
                        _sb.AppendLine("    pop rax");
                        _sb.AppendLine($"    lea rax, [rel {label}]");
                        _sb.AppendLine("    push rax");
                        break;
                    }
                    Extern("m12_rt_throw_null");
                    _sb.AppendLine("    pop rax");
                    _sb.AppendLine("    test rax, rax");
                    _sb.AppendLine($"    jnz {tag}_nn");
                    _sb.AppendLine("    call m12_rt_throw_null");
                    _sb.AppendLine($"{tag}_nn:");
                    EmitVirtualTarget(op.Token, slot, "rax", tag);
                    _sb.AppendLine("    mov rax, rbx");
                    _sb.AppendLine("    push rax");
                    break;
                }
            case M12Op.EndFilter:
                {
                    var (clause, dispatchTag, k) = FilterOf(op.Offset);
                    _sb.AppendLine("    pop rax                  ; filter verdict");
                    _sb.AppendLine("    test eax, eax");
                    _sb.AppendLine($"    jnz {LabelFor(clause.HandlerStart)}");
                    _sb.AppendLine($"    jmp {dispatchTag}_{k + 1}");
                    break;
                }
            default:
                throw new NotSupportedException($"CodeGen for {op.Op} not yet implemented");
        }
    }

    private void EmitCast(TypeCodegenInfo t, string tag, M12Op kind)
    {
        if (t.IsObject)
            return;   // every reference (and null) is an object
        if (t.Descriptor.Length == 0)
            throw new NotSupportedException("isinst/castclass to a type without a descriptor");
        // T[]: the array's descriptor (arr-4) against the target, covariance included
        string helper = t.IsArray
            ? (kind == M12Op.IsInst ? "m12_rt_isinst_arr" : "m12_rt_castclass_arr")
            : (kind == M12Op.IsInst ? "m12_rt_isinst" : "m12_rt_castclass");
        Extern(helper);
        Extern(t.Descriptor);
        _sb.AppendLine("    pop rcx");
        _sb.AppendLine($"    lea rdx, [rel {t.Descriptor}]");
        _sb.AppendLine($"    call {helper}");
        _sb.AppendLine("    push rax");
    }

    // conv.ovf.<target>[.un]: widen the source to a 64-bit integer (sign- or
    // zero-extend a 32-bit one), range-check it for the target, narrow.
    private void EmitConvOvf(IROp op, string tag)
    {
        var target = (ConvOvfTarget)(op.Aux & 0xFF);
        bool unsignedSrc = (op.Aux & 0x100) != 0;
        bool wideSrc = (op.Aux & 0x200) != 0;
        _sb.AppendLine("    pop rax");
        if (!wideSrc)
            _sb.AppendLine(unsignedSrc ? "    mov eax, eax" : "    movsxd rax, eax");
        void Range(long min, long max)
        {
            if (unsignedSrc)
            {
                // an unsigned source is >= 0; only the upper bound matters (unsigned compare)
                _sb.AppendLine($"    mov rcx, {max}");
                _sb.AppendLine("    cmp rax, rcx");
                _sb.AppendLine($"    ja {tag}_ovf");
                return;
            }
            _sb.AppendLine($"    mov rcx, {min}");
            _sb.AppendLine("    cmp rax, rcx");
            _sb.AppendLine($"    jl {tag}_ovf");
            _sb.AppendLine($"    mov rcx, {max}");
            _sb.AppendLine("    cmp rax, rcx");
            _sb.AppendLine($"    jg {tag}_ovf");
        }
        switch (target)
        {
            case ConvOvfTarget.I1: Range(sbyte.MinValue, sbyte.MaxValue); _sb.AppendLine("    movsx eax, al"); break;
            case ConvOvfTarget.U1: Range(0, byte.MaxValue); _sb.AppendLine("    movzx eax, al"); break;
            case ConvOvfTarget.I2: Range(short.MinValue, short.MaxValue); _sb.AppendLine("    movsx eax, ax"); break;
            case ConvOvfTarget.U2: Range(0, ushort.MaxValue); _sb.AppendLine("    movzx eax, ax"); break;
            case ConvOvfTarget.I4: Range(int.MinValue, int.MaxValue); _sb.AppendLine("    mov eax, eax"); break;
            case ConvOvfTarget.U4: Range(0, uint.MaxValue); _sb.AppendLine("    mov eax, eax"); break;
            case ConvOvfTarget.I8:
            case ConvOvfTarget.I:
                if (unsignedSrc && wideSrc)
                {
                    _sb.AppendLine("    test rax, rax");
                    _sb.AppendLine($"    js {tag}_ovf");
                }
                break;
            case ConvOvfTarget.U8:
            case ConvOvfTarget.U:
                if (!unsignedSrc)
                {
                    _sb.AppendLine("    test rax, rax");
                    _sb.AppendLine($"    js {tag}_ovf");
                }
                break;
        }
        EmitOverflowTail(tag);
    }

    // ---- exception dispatch: typed catch clauses, filters, several clauses ----

    // The catch clauses sharing a try range, in metadata order (= the
    // order C# tests them in).
    private List<ExceptionHandler> ClausesOf(ExceptionHandler owner) =>
        _ehRegions.Where(e => e.Kind == EhKind.Catch && e.TryStart == owner.TryStart && e.TryEnd == owner.TryEnd).ToList();

    private string DispatchLabel(ExceptionHandler owner) => $"{LabelFor(owner.TryStart)}_disp{owner.HandlerStart:X4}";

    private (ExceptionHandler Clause, string DispatchTag, int Index) FilterOf(int offset)
    {
        foreach (var owner in _ehRegions.Where(e => e.Kind == EhKind.Catch && e.OwnsFrame && e.Dispatch))
        {
            var clauses = ClausesOf(owner);
            for (int k = 0; k < clauses.Count; k++)
                if (clauses[k].FilterStart >= 0 && clauses[k].FilterStart <= offset && offset < clauses[k].HandlerStart)
                    return (clauses[k], DispatchLabel(owner), k);
        }
        throw new NotSupportedException($"endfilter at IL_{offset:X4} is not inside any filter block");
    }

    /// <summary>
    /// One stub per try whose catch clauses need testing. m12_ex_throw jumps
    /// here (rbp/rsp restored to the try's entry, the exception in
    /// m12_ex_current, this frame already popped). Clause by clause: a
    /// typed catch tests isinst, a filter runs its block (whose endfilter
    /// either enters the handler or comes back to the next clause), a
    /// catch-all takes it. No match: keep unwinding.
    /// </summary>
    private void EmitCatchDispatchStubs()
    {
        foreach (var owner in _ehRegions.Where(e => e.Kind == EhKind.Catch && e.OwnsFrame && e.Dispatch))
        {
            string d = DispatchLabel(owner);
            var clauses = ClausesOf(owner);
            Extern("m12_ex_throw");
            _sb.AppendLine($"    ; ---- catch dispatch for try IL_{owner.TryStart:X4}..IL_{owner.TryEnd:X4} ({clauses.Count} clause(s)) ----");
            _sb.AppendLine($"{d}:");
            for (int k = 0; k < clauses.Count; k++)
            {
                var c = clauses[k];
                _sb.AppendLine($"{d}_{k}:");
                if (c.FilterStart >= 0)
                {
                    _sb.AppendLine($"    jmp {LabelFor(c.FilterStart)}       ; run the `when` filter");
                    continue;
                }
                string desc = c.CatchType == 0 ? "" : (CatchTypeDescriptor?.Invoke(c.CatchType) ?? "");
                if (desc.Length == 0)
                {
                    _sb.AppendLine($"    jmp {LabelFor(c.HandlerStart)}");
                    continue;
                }
                Extern("m12_rt_isinst");
                Extern(desc);
                _sb.AppendLine($"    mov rcx, {ExCurrent()}");
                _sb.AppendLine($"    lea rdx, [rel {desc}]");
                _sb.AppendLine("    call m12_rt_isinst");
                _sb.AppendLine("    test rax, rax");
                _sb.AppendLine($"    jnz {LabelFor(c.HandlerStart)}");
            }
            _sb.AppendLine($"{d}_{clauses.Count}:");
            _sb.AppendLine("    jmp m12_ex_throw            ; no clause matched: keep unwinding");
        }
    }
}

public sealed partial class X64CodeGenerator
{
    // ldelem.<x> with a bounds check (index in rbx, data pointer in rax).
    private void EmitElemLoad(IRArrayAccess arr, string load)
    {
        Extern("m12_rt_throw_bounds");
        _sb.AppendLine("    pop rbx");
        _sb.AppendLine("    pop rax");
        _sb.AppendLine($"    mov ecx, dword [rax{At.ArrayLength}]");
        _sb.AppendLine("    cmp ebx, ecx");
        _sb.AppendLine($"    jae {LabelFor(arr.Offset)}_bounds_fail");
        _sb.AppendLine($"    {load}");
        _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_ok");
        _sb.AppendLine($"{LabelFor(arr.Offset)}_bounds_fail:");
        _sb.AppendLine("    call m12_rt_throw_bounds");
        _sb.AppendLine($"{LabelFor(arr.Offset)}_ok:");
        _sb.AppendLine("    push rax");
    }

    // stelem.<x>: value in rcx, index in rbx, data pointer in rax.
    private void EmitElemStore(IRArrayAccess arr, string store)
    {
        Extern("m12_rt_throw_bounds");
        _sb.AppendLine("    pop rcx");
        _sb.AppendLine("    pop rbx");
        _sb.AppendLine("    pop rax");
        _sb.AppendLine($"    mov edx, dword [rax{At.ArrayLength}]");
        _sb.AppendLine("    cmp ebx, edx");
        _sb.AppendLine($"    jae {LabelFor(arr.Offset)}_bounds_fail");
        if (arr.Op == M12Op.StElemRef)
            EmitStoreCheck(arr);
        _sb.AppendLine($"    {store}");
        _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_ok");
        _sb.AppendLine($"{LabelFor(arr.Offset)}_bounds_fail:");
        _sb.AppendLine("    call m12_rt_throw_bounds");
        _sb.AppendLine($"{LabelFor(arr.Offset)}_ok:");
    }
}

public sealed partial class X64CodeGenerator
{
    // stelem.ref's type check (ECMA III.4.26; arrays are covariant, so the
    // static element type proves nothing): rax = array, rcx = value. A null
    // stores; any other reference goes to m12_rt_stelem_check, which throws
    // ArrayTypeMismatchException when the array's element type does not
    // accept it. It keeps every register.
    private void EmitStoreCheck(IRArrayAccess arr)
    {
        // the Verifier's type of the value (ILInstruction.OperandType): exact at
        // merges too, where the IR's value node may carry no type (Roslyn's
        // cached-lambda `dup` gave an I32-typed node for a delegate)
        var kind = arr.Source?.OperandType.Kind;
        if (kind is TypeKind.Null or TypeKind.AnyZero)
            return;
        string tag = $"{LabelFor(arr.Offset)}_sc";
        Extern("m12_rt_stelem_check");
        _sb.AppendLine("    test rcx, rcx");
        _sb.AppendLine($"    jz {tag}");
        _sb.AppendLine("    call m12_rt_stelem_check");
        _sb.AppendLine($"{tag}:");
    }

    /// <summary>
    /// `constrained. T callvirt M` (ECMA III.2.1): `this` on the stack is a
    /// managed pointer to a T. Reference type: load the object through it.
    /// Value type with its own M: call that directly with the pointer.
    /// Otherwise (an inherited Object method): box the value and dispatch.
    /// </summary>
    /// <summary>rbx = the code of virtual slot `slot` of the object in `self`
    /// (rcx or rax, not null). An interface method arrays have
    /// (IEnumerable&lt;T&gt;.GetEnumerator, ...): `this` may be an array, which has
    /// no table - its type is the dword at arr-4 (TypeDescriptorWriter.EmitArrayTypes) -
    /// and one implementation per interface instantiation.</summary>
    private void EmitVirtualTarget(int token, int slot, string self, string tag)
    {
        foreach (string need in DispatchNeeds?.Invoke(token) ?? Array.Empty<string>())
            _required.Add(need);
        if (ArrayImplOf?.Invoke(token) is string array)
        {
            Extern(OutputSections.ArrayTypesStart);
            Extern(OutputSections.ArrayTypesEnd);
            Extern(array);
            _sb.AppendLine($"    mov ebx, dword [{self}{At.ArrayType}]       ; an array?");
            _sb.AppendLine($"    cmp ebx, {OutputSections.ArrayTypesStart}");
            _sb.AppendLine($"    jb {tag}_vobj");
            _sb.AppendLine($"    cmp ebx, {OutputSections.ArrayTypesEnd}");
            _sb.AppendLine($"    jae {tag}_vobj");
            _sb.AppendLine($"    lea rbx, [rel {array}]");
            _sb.AppendLine($"    jmp {tag}_vcall");
            _sb.AppendLine($"{tag}_vobj:");
            _sb.AppendLine($"    mov rbx, [{self}]");
            _sb.AppendLine($"    mov rbx, [rbx + {slot * 8}]");
            _sb.AppendLine($"{tag}_vcall:");
            return;
        }
        _sb.AppendLine($"    mov rbx, [{self}]                ; its vtable (object header)");
        _sb.AppendLine($"    mov rbx, [rbx + {slot * 8}]");
    }

    private void EmitConstrainedThis(IRCall call, int constrainedTok, int argCount, ref string target, ref bool isVirtual, ref bool targetIsVirtual)
    {
        var t = TypeInfo(constrainedTok);
        int thisOff = 8 * (argCount - 1);
        if (!t.IsValueType)
        {
            _sb.AppendLine($"    mov rax, qword [rsp + {thisOff}]   ; constrained: this = *(T*)this");
            _sb.AppendLine("    mov rax, [rax]");
            _sb.AppendLine($"    mov qword [rsp + {thisOff}], rax");
            return;
        }
        string? impl = ConstrainedImpl?.Invoke(constrainedTok, call.Token);
        if (impl != null)
        {
            target = impl;           // T's own method: a direct call, `this` stays the pointer
            isVirtual = false;
            targetIsVirtual = false;
            return;
        }
        int box = 8 + ((t.Size + 7) & ~7);
        Extern("m12_rt_alloc");
        Extern(t.Descriptor);
        _sb.AppendLine($"    mov ecx, {box}                   ; constrained: box the value for the inherited method");
        _sb.AppendLine("    call m12_rt_alloc");
        _sb.AppendLine("    mov rdx, rax");
        _sb.AppendLine($"    lea rbx, [rel {t.Descriptor}]");
        _sb.AppendLine("    mov [rdx], rbx");
        _sb.AppendLine($"    mov rsi, qword [rsp + {thisOff}]");
        _sb.AppendLine($"    lea rdi, [rdx{At.BoxValue}]");
        EmitBlockCopy(t.Size);
        _sb.AppendLine($"    mov qword [rsp + {thisOff}], rdx");
    }
}

public sealed partial class X64CodeGenerator
{
    /// <summary>
    /// newobj on a value type: the struct is built in this call site's own
    /// frame temp (ReserveReturnBuffers), zeroed, then the constructor runs
    /// with `this` = its address - no heap allocation, no header. The result
    /// is the struct value: its address (>8 bytes) or the value itself.
    /// </summary>
    private void EmitValueTypeNewObj(IRCall call)
    {
        var (size, ctorLabel, n, _) = _resolveNewObj(call.Token);
        int buf = _retBufOffset[call];
        Extern(ctorLabel);
        _sb.AppendLine($"    lea rdi, [rbp-{buf}]     ; newobj of a struct: its frame temp");
        for (int k = 0; k < ((size + 7) & ~7); k += 8)
            _sb.AppendLine($"    mov qword [rdi+{k}], 0");
        int regs = Math.Min(n, X64Abi.RegisterArgCount - 1);
        for (int i = 0; i < regs; i++)
            _sb.AppendLine($"    mov {X64Abi.ArgRegs64[1 + i]}, qword [rsp + {8 * (n - 1 - i)}]   ; ctor arg{i}");
        int pushed = 0;
        for (int i = n - 1; i >= regs; i--)
        {
            _sb.AppendLine($"    push qword [rsp + {8 * (n - 1 - i) + 8 * pushed}]   ; ctor arg{i} (stack-passed)");
            pushed = pushed + 1;
        }
        _sb.AppendLine($"    lea rcx, [rbp-{buf}]     ; this = &temp");
        _sb.AppendLine($"    call {ctorLabel}");
        if (pushed + n > 0)
            _sb.AppendLine($"    add rsp, {8 * (pushed + n)}");
        _sb.AppendLine($"    lea rax, [rbp-{buf}]");
        if (!StackSlot.Fits(size))
            _sb.AppendLine("    push rax");
        else
            EmitLoadSized("[rax]", RoundScalar(size));
    }
}

public sealed partial class X64CodeGenerator
{
    /// <summary>A program's unit (not the kernel's): it has threads, so the
    /// exception state is each thread's own, in its thread control block (the
    /// FS base, abi/ThreadABI.inc, docs/Threads.md), and a thread's first try
    /// frame registers the hardware fault -> exception bridge with the kernel
    /// (HardwareFaultRuntimeGenerator, m12_ex_first_frame).</summary>
    public bool HardwareFaultExceptions { get; set; }

    /// <summary>Throws for a runtime routine this unit does not have.</summary>
    public Action<string>? RequireSymbol { get; set; }

    /// <summary>Is the static field (token) a [ThreadStatic] one?</summary>
    public Func<int, bool>? IsThreadStatic { get; set; }

    private int _framePushCount;

    // the operand of the exception in flight / the number of active try frames
    private string ExCurrent()
    {
        if (HardwareFaultExceptions)
            return $"[fs:{M12.Abi.ThreadABI.TCB_EX_CURRENT}]";
        Extern("m12_ex_current");
        return "[rel m12_ex_current]";
    }

    private static string ExDepth() => $"[fs:{M12.Abi.ThreadABI.TCB_EX_SP}]";

    // EmitEhPreamble's push of one try frame, into this thread's TCB
    private void EmitThreadTryFrame(ExceptionHandler eh)
    {
        string l = $".{_label}_ff{_framePushCount++}";
        string handler = eh.Kind == EhKind.Catch && eh.Dispatch ? DispatchLabel(eh) : LabelFor(eh.HandlerStart);
        Extern("m12_ex_first_frame");
        Extern("m12_rt_unhandled_exception");
        _sb.AppendLine($"    ; --- push exception frame (Kind={eh.Kind}) for try at IL_{eh.TryStart:X4} ---");
        _sb.AppendLine($"    mov rax, {ExDepth()}");
        _sb.AppendLine("    test rax, rax");
        _sb.AppendLine($"    jnz {l}");
        _sb.AppendLine("    call m12_ex_first_frame        ; this thread's first frame: register the fault bridge");
        _sb.AppendLine("    xor eax, eax");
        _sb.AppendLine($"{l}:");
        _sb.AppendLine($"    cmp rax, {M12.Abi.ThreadABI.TCB_EX_MAX_FRAMES}");
        _sb.AppendLine("    jae m12_rt_unhandled_exception");
        _sb.AppendLine($"    mov rbx, [fs:{M12.Abi.ThreadABI.TCB_SELF}]");
        _sb.AppendLine("    lea rcx, [rax + rax*2]");
        _sb.AppendLine($"    lea rcx, [rbx + rcx*8 + {M12.Abi.ThreadABI.TCB_EX_FRAMES}]");
        _sb.AppendLine("    mov [rcx], rbp");
        _sb.AppendLine("    mov [rcx+8], rsp");
        _sb.AppendLine($"    lea rdx, [rel {handler}]");
        _sb.AppendLine("    mov [rcx+16], rdx");
        _sb.AppendLine($"    mov byte [rbx + rax + {M12.Abi.ThreadABI.TCB_EX_KINDS}], {(eh.Kind == EhKind.Catch ? 0 : 1)}");
        _sb.AppendLine("    inc rax");
        _sb.AppendLine($"    mov {ExDepth()}, rax");
    }

    // A [ThreadStatic] field: the address of this thread's copy in reg (the
    // label is the main thread's, section m12_tls; every other thread has its
    // own copy of the section, TCB_TLS_DELTA away). false: an ordinary static.
    private bool ThreadStaticAddress(IRFieldAccess f, string label, string reg)
    {
        if (IsThreadStatic?.Invoke(f.Token) != true)
            return false;
        if (!HardwareFaultExceptions)
            throw new NotSupportedException($"[ThreadStatic] field {label}: the kernel and the loader have no thread control block - use a per-CPU area");
        _sb.AppendLine($"    lea {reg}, [rel {label}]");
        _sb.AppendLine($"    add {reg}, [fs:{M12.Abi.ThreadABI.TCB_TLS_DELTA}]");
        return true;
    }
}

public sealed partial class X64CodeGenerator
{
    // A struct >8 bytes travels on the stack as an address. Loaded from a
    // mutable place (local, argument, field, static, array element), that
    // address would follow later writes to the place - but IL (and
    // Roslyn, which drops single-use temp locals) treats the loaded value
    // as a copy. So the value is snapshotted into this site's frame temp,
    // except when the very next node consumes it (a store, a call
    // argument whose callee copies it, a return): nothing can run between.
    private static IRNode Unwrap(IRNode? n) => n is IRStructValue sv ? sv.Address : n!;

    private static bool IsStructLoad(IRNode n) =>
        n.ResultType.Kind == TypeKind.Struct
        && (n is IRLocalRef
            || n is IRFieldAccess { Op: M12Op.LdFld or M12Op.LdSFld }
            || n is IRArrayAccess { Op: M12Op.LdElemAny });

    private static bool ConsumedNext(List<IRNode> nodes, int i)
    {
        if (i + 1 >= nodes.Count)
            return false;
        var me = nodes[i];
        return nodes[i + 1] switch
        {
            IRLocalStore s => Unwrap(s.Value) == me,
            IRFieldAccess { Op: M12Op.StFld or M12Op.StSFld } f => Unwrap(f.StoredValue) == me,
            IRArrayAccess { Op: M12Op.StElemAny } a => Unwrap(a.StoredValue) == me,
            IROp { Op: M12Op.StObj } o => o.Operands.Count == 2 && Unwrap(o.Operands[1]) == me,
            IRCall c => c.Args.Count > 0 && Unwrap(c.Args[^1]) == me,
            IRReturn r => r.Value != null && Unwrap(r.Value) == me,
            _ => false,
        };
    }

    /// <summary>ReserveReturnBuffers: a frame temp for every struct load
    /// that needs a snapshot.</summary>
    private int ReserveStructSnapshots(int off)
    {
        foreach (var block in _blocks)
        {
            var nodes = _emission[block];
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (!IsStructLoad(n) || _retBufOffset.ContainsKey(n) || ConsumedNext(nodes, i))
                    continue;
                off = off + ((n.ResultType.ByteSize + 7) & ~7);
                _retBufOffset[n] = off;
            }
        }
        return off;
    }

    /// <summary>rax = the address just loaded; becomes the snapshot's address.</summary>
    private void EmitStructSnapshot(IRNode n)
    {
        if (!_retBufOffset.TryGetValue(n, out int buf))
            return;
        _sb.AppendLine("    mov rsi, rax             ; struct value: snapshot it (its place may change before use)");
        _sb.AppendLine($"    lea rdi, [rbp-{buf}]");
        EmitStructCopy("rsi", "rdi", (n.ResultType.ByteSize + 7) & ~7);
        _sb.AppendLine("    mov rax, rdi");
    }
}
