using M12.AOT.IL;

namespace M12.AOT.Lowering;

/// <summary>
/// Machine-level operation after Typed-IR lowering. Backend (X64CodeGenerator)
/// should only switch on <see cref="MachineOpKind"/> and <see cref="Type"/> —
/// not on semantic IL opcodes (<see cref="M12Op"/>).
///
/// Stack discipline is preserved (push/pop) so emission stays a straight
/// line; register allocation is out of scope. Call targets may still be
/// resolved at emit time via token (ABI/link concern).
/// </summary>
public enum MachineOpKind
{
    // Constants / markers
    Nop,
    Const,
    LdStr,
    Pop,           // Pop / PopRef
    Dup,

    // Frame
    LoadLocal,
    StoreLocal,
    LoadArg,
    StoreArg,
    LoadLocalA,
    LoadArgA,

    // Arithmetic / logic (Type selects 32 vs 64-bit forms)
    Add,
    Sub,
    Mul,
    Div,
    DivUn,
    Rem,
    RemUn,
    And,
    Or,
    Xor,
    Shl,
    Shr,
    ShrUn,
    Neg,
    Not,

    // Converts
    ConvI4,
    ConvI8,
    ConvU8,
    ConvU1,
    ConvU2,
    ConvI1,
    ConvI2,

    // Compare → bool on stack
    Ceq,
    Cgt,
    CgtUn,
    Clt,
    CltUn,

    // Control
    Br,
    BrTrue,
    BrFalse,
    Beq,
    Bne,
    Bgt,
    Bge,
    Blt,
    Ble,
    BgtUn,
    BgeUn,
    BltUn,
    BleUn,
    Switch,
    Ret,
    Throw,

    // Calls (token resolved at emit)
    Call,
    CallVirt,
    NewObj,

    // Memory / objects
    LdNull,
    InitObj,
    FieldLoad,
    FieldStore,
    FieldLoadA,
    StaticFieldLoad,
    StaticFieldStore,
    IndirectLoad,
    IndirectStore,
    NewArr,
    LdLen,
    ElemLoad,
    ElemStore,
    ElemLoadA,

    // EH markers
    Leave,
    EndFinally,

    // IROp (the generic node for later opcodes): CodeGen dispatches on the node itself.
    Generic,

    // SSA join — no machine effect (values already on stack model)
    Phi,
}

/// <summary>One lowered instruction in emission order.</summary>
public sealed class MachineOp
{
    public MachineOpKind Kind { get; init; }

    /// <summary>Result / operand machine type (I32/I64/U64/…). Drives
    /// register width selection in the backend — not a semantic C# type.</summary>
    public TypeKind Type { get; init; } = TypeKind.I32;

    public int IlOffset { get; init; }

    /// <summary>Integer immediate (const) or string token (LdStr).</summary>
    public long Imm { get; init; }

    /// <summary>Local or argument index.</summary>
    public int Index { get; init; }

    /// <summary>Metadata token (call/field/newarr/initobj).</summary>
    public int Token { get; init; }

    public int ByteSize { get; init; }
    public bool Signed { get; init; }

    public BasicBlock? Target { get; init; }
    public List<BasicBlock>? Targets { get; init; }

    public override string ToString() =>
        Kind is MachineOpKind.Const
            ? $"{Kind} {Imm} : {Type}"
            : $"{Kind} : {Type}";
}
