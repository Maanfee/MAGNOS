namespace M12.AOT.IL;

public class ILInstruction
{
    public int Offset { get; set; }
    public int NextOffset { get; set; }
    public M12Op Op { get; set; }
    public long IntOperand { get; set; }
    public int BranchTarget { get; set; }

    // Only for Switch - N jump targets (instead of a single BranchTarget). Each
    // is an absolute IL offset, exactly like BranchTarget for the other jumps.
    public int[]? SwitchTargets { get; set; }

    public string? StringValue { get; set; }  // for LdStr

    // (see docs/EN/CompilerArchitecture.md's Typed IR
    // roadmap): the type of the value this instruction is associated with.
    // For a stack-producing instruction (LdcI4, LdArg, Add, Call, LdFld, ...)
    // this is the type of the value it pushes. For a width-sensitive
    // instruction that pushes nothing itself (BrTrue/BrFalse/Beq/Bne/Bgt/
    // Bge/Blt/Ble), it's the type of the operand that decided the
    // comparison's width. Defaults to TypedValue.I32 (32-bit, non-wide) -
    // correct for every instruction that predates this field and never
    // needed anything else.
    //
    // Not decided by ILReader (which has no type context - IL's arithmetic
    // opcodes are width-polymorphic, same `add` for int32+int32 or
    // long+long) - set by Verifier.cs's typed stack simulation, which
    // already resolves every value's real kind+width from metadata for its
    // own GcRefKind checks (previously computed and thrown away except for
    // one smuggled-out bool - see TypedValue.cs's own doc comment).
    // Pipeline: ILReader.Decode -> Verifier.Verify (annotates ResultType)
    // -> IRGraphBuilder / X64CodeGenerator. CodeGen lowers from
    // ResultType.Kind (I64/U64 → rax, else eax) via Uses64BitArith — it does
    // not read the Wide bool. Wide remains Verifier-only for stack-width
    // agreement between operands.
    public TypedValue ResultType { get; set; } = TypedValue.I32;

    // The type of the (first) operand, for an op whose result type does not
    // say how to read its input: conv.* (an int or a float source?), ckfinite.
    // Set by the Verifier; codegen reads it through IRNode.Source.
    public TypedValue OperandType { get; set; }

    // True only for the exact CIL `ldnull` opcode (0x14) - distinguishes a
    // genuine null-reference literal from an ordinary `ldc.i4.0`-shaped integer
    // literal, which ILReader maps onto the identical M12Op.LdcI4(0) (see that
    // opcode's own comment) since both really are the bit pattern 0 and need
    // identical codegen. Read only by Verifier.cs, which pushes TypeKind.Null
    // instead of the numeric TypeKind.AnyZero for this one instruction - see
    // Verifier.cs's own class doc comment on why conflating them let arithmetic
    // ops silently accept an operand that might have been a null reference.
    // False (the default) for every other instruction, including everything
    // that predates this field - purely additive, same pattern as ResultType.
    public bool IsNullLiteral { get; set; }

    // `constrained. T` prefix on a callvirt (ECMA III.2.1): the type token T,
    // 0 = none. The other prefixes (volatile./unaligned./readonly./tail./no.)
    // change nothing in this compiler's codegen and are only consumed.
    public int ConstrainedToken { get; set; }

    // Opcode-specific extra operand: conv.ovf.* -> ConvOvfTarget code
    // (bit 8 = the .un form, source treated as unsigned); ldstr -> 1: the
    // address of the literal's UTF-8 bytes (Sys.StrPtr("..."), StringLiterals.cs).
    public int Aux { get; set; }

    // A binary op, compare or compare-and-branch whose operands differ in
    // width (an int32 meeting a native int / pointer / address: `p + 1`,
    // `p - n`): bit 0 = the first operand is the int32, bit 1 = the second.
    // Codegen sign-extends it (ECMA-335 III.1.6) before the 64-bit op.
    // Set by Verifier.ResolveOpWidth.
    public int Widen { get; set; }
}

/// <summary>Target of a conv.ovf.* (ILInstruction.Aux low byte).</summary>
public enum ConvOvfTarget { I1, U1, I2, U2, I4, U4, I8, U8, I, U }