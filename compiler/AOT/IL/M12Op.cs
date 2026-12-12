namespace M12.AOT.IL;

public enum M12Op
{
    // Control flow
    Nop,
    Ret,
    Br,
    BrTrue,
    BrFalse,
    Beq,
    Bne,
    Bgt,
    Bge,
    Blt,
    Ble,

    // Fused unsigned/unordered ordering branches (CIL bge.un/bgt.un/
    // ble.un/blt.un, both short and long forms - bne.un is NOT part of this
    // group, it already decodes to the plain Bne above, since != doesn't
    // care about signedness). A real gap found while building a U64 test
    // matrix: these 8 opcodes simply weren't decoded at all before this -
    // `if (ulongA > ulongB)`/`while (ulongA < ulongB)` happened to still
    // compile (Debug-mode Roslyn materializes those through CgtUn/CltUn +
    // BrTrue/BrFalse instead), but a ternary (`ulongA > ulongB ? 1 : 0`)
    // hit this gap directly and failed with "Unsupported opcode 0x35".
    BgeUn,
    BgtUn,
    BleUn,
    BltUn,

    // switch (n, target1..targetn) - compares the value on the stack with 0..n-1
    // and if equal jumps to that target; otherwise (out of range) simply falls through
    // to the next instruction - exactly where the C# switch default case places its
    // code (either directly there or a Br to it).
    Switch,

    // Local variables and parameters
    LdArg,
    StArg,      // Direct write to a parameter (like irq -= 8; when irq is the parameter itself)
    LdLoc,
    StLoc,

    // Constants
    LdcI4,
    LdcI8,  // Real i64/u64 support: a genuine 64-bit constant - was previously unhandled entirely (any method with a `long` literal failed to compile)

    // Arithmetic operators
    Add,
    Sub,
    Mul,
    Div,
    DivUn,
    Rem,
    RemUn,
    Neg,

    // Bitwise operators
    And,
    Or,
    Xor,
    Not,
    Shl,
    Shr,
    ShrUn,

    // Comparison
    Ceq,
    Cgt,
    CgtUn,
    Clt,
    CltUn,

    // Stack
    Dup,
    Pop,

    // Calls
    Call,       // Only static methods (no this)
    CallVirt,   // Instance method with implicit this + null-check (no real vtable since we don't have inheritance/polymorphism yet)

    // Array
    NewArr,
    LdLen,
    LdElemI4,
    StElemI4,
    // byte[] / sbyte[] element access (CIL 0x91, 0x9C)
    LdElemU1,
    StElemI1,
    // char[] / ushort[] element access (CIL 0x93 ldelem.u2, 0x9D stelem.i2) -
    // added for Terminal.Write(char[]); 2-byte zero-extended load / 16-bit store.
    LdElemU2,
    StElemI2,
    // long[]/ulong[] direct element access (CIL 0x96 ldelem.i8, 0x9F stelem.i8) -
    // ulong[] reuses this exact opcode too, same reasoning as LdIndI8/StIndI8:
    // a full 8-byte load/store needs no sign/zero-extend decision, so CIL itself
    // has only one ldelem.i8 (no ldelem.u8).
    LdElemI8,
    StElemI8,

    // Class
    NewObj,
    LdFld,
    StFld,

    // struct/array of struct:
    // Ldloca: address of a local (not its value) - needed for initobj and accessing
    //   a field of a local struct (ldloca + ldflda/ldfld/stfld).
    // Ldflda: like LdFld but pushes the field's address instead of its value.
    // Initobj: pops the address on the stack and zeroes N bytes (the size of the type itself).
    // Ldelema: address of an array element (based on the actual element size - not always 4 bytes
    //   like LdElemI4/StElemI4) - needed for array of struct (arr[i].Field = x).
    Ldloca,
    // Ldarga: address of an ARGUMENT (ldarga / ldarga.s) - Roslyn emits it to
    //   write a field of a struct parameter (p.A = x) or to pass an argument
    //   by ref. For a struct >8 bytes the argument slot already holds the
    //   address of the callee-private copy, so the address IS the slot value.
    Ldarga,
    // Ldsflda: address of a static field (ldsflda) - SF.A = x on a
    //   struct-typed static.
    Ldsflda,
    // LdElemAny / StElemAny: ldelem / stelem <type token> - Roslyn uses
    //   them for value-type elements (arr[i] = s, s = arr[i]); this compiler
    //   accepts struct element types only.
    LdElemAny,
    StElemAny,
    Ldflda,
    Initobj,
    Ldelema,

    // static field - unlike LdFld/StFld there is no objref on the stack;
    // the value is read/written directly from a global symbol in .bss.
    LdSFld,
    StSFld,

    // Conversion
    ConvI4,
    ConvU1,   // (byte) - must actually mask the extra bits, not be a no-op
    ConvU2,   // (ushort) - same
    // Sbyte/short sign-extension: (sbyte)x - must actually sign-extend
    // the low byte back to a full 32-bit value, not be a no-op (conv.i1 used
    // to be grouped with conv.i4/conv.u4/conv.i/conv.u, all of which really
    // are no-ops - but conv.i1 alone still needs to narrow-then-sign-extend,
    // e.g. (sbyte)200 must become -56, not stay 200).
    ConvI1,
    ConvI2,   // (short) - same, 16 bits
    // Real i64/u64 support: conv.i8 needs an actual sign-extend
    // (movsxd) - a negative int32 needs real sign-extension to become the
    // correct negative int64, not the zero-extended (and therefore
    // positive) 64-bit value x86-64's automatic zero-extension-on-32-bit-
    // write gives you for free.
    ConvI8,
    // Real i64/u64 support: conv.u8 is a genuine CODEGEN no-op (same
    // reasoning ConvI4 already relies on: every 32-bit result this compiler
    // produces is already sitting in a full, zero-extended 64-bit rax) -
    // BUT its RESULT must still be tracked as 64-bit-wide by Verifier.cs,
    // unlike ConvI4/conv.i/conv.u (native int/native uint, which this
    // compiler deliberately keeps 32-bit-by-design - see ResolveTypeSize's
    // own doc comment). Discovered as a real false positive, not
    // theorized: VGA.WriteCharInternal's pointer-index arithmetic
    // (`vga[position]`) has Roslyn emit `conv.u8` on the index and
    // `conv.i8` on the element-size constant before multiplying them -
    // mapping conv.u8 onto plain ConvI4 (always non-wide) made that `mul`
    // look like a genuine 32-vs-64-bit mismatch, even though the actual
    // machine code was always correct. A distinct opcode with ConvI4's
    // codegen but ConvI8-like typing is what both facts need at once.
    ConvU8,

    // String
    LdStr,

    // Pointer indirection (unsafe*) - the address is a normal int32 (same sub-4GB
    // assumption we have for heap/array), not a separate type. We only do normal
    // addition/subtraction with Add/Sub (pointer arithmetic is manual).
    LdIndI1,   // *(sbyte*)p  - sign-extend to 32 bits
    LdIndU1,   // *(byte*)p   - zero-extend
    LdIndI2,   // *(short*)p  - sign-extend
    LdIndU2,   // *(ushort*)p - zero-extend
    LdIndI4,   // *(int*)p
    StIndI1,   // *(byte*)p = value  (only the low byte is written)
    StIndI2,   // *(short*)p = value (only the low 16 bits)
    StIndI4,   // *(int*)p = value
    // Real i64/u64 support: a genuine 8-byte dereference - e.g.
    // *(long*)p. Unlike the 1/2/4-byte variants above, there's no
    // sign/zero-extend distinction to make (the full 64-bit register is
    // just loaded/stored as-is), which is also why CIL itself has only one
    // ldind.i8 (no ldind.u8).
    LdIndI8,   // *(long*)p
    StIndI8,   // *(long*)p = value

    // Exception
    Throw,
    // `throw;` inside a catch handler (CIL 0xFE 0x1A rethrow): rethrows the
    // object THAT handler caught - kept in a hidden local the catch
    // prologue fills (Program.cs allocates it, see RethrowSlots).
    Rethrow,
    Leave,
    EndFinally,
    // endfilter: ends a `catch (...) when (cond)` filter block; pops the
    // int verdict (non-zero = this handler takes the exception).
    EndFilter,

    // ---- added with docs/EN/CompilerFeatures.md ----
    // Indirection / elements of native int and object references (8 bytes).
    LdIndI,
    StIndI,
    LdIndRef,
    StIndRef,
    LdElemI1,    // sbyte[]: sign-extending byte load
    LdElemI2,    // short[]: sign-extending word load
    LdElemI,     // nint[]
    StElemI,     // nint[]
    LdElemRef,   // T[] of a reference type
    StElemRef,

    // Typed memory: ldobj/stobj/cpobj <T>, cpblk/initblk (byte counts),
    // sizeof <T>, localloc (stackalloc).
    LdObj,
    StObj,
    CpObj,
    CpBlk,
    InitBlk,
    SizeOf,
    Localloc,

    // Checked arithmetic: jo/jc -> OverflowException.
    AddOvf,
    AddOvfUn,
    SubOvf,
    SubOvfUn,
    MulOvf,
    MulOvfUn,
    // conv.ovf.<target>[.un] - target and source signedness in ILInstruction.Aux
    ConvOvf,

    // Object model.
    Box,
    Unbox,       // pushes the address of the boxed value
    UnboxAny,    // pushes the value (or castclass for a reference type)
    IsInst,
    CastClass,
    LdToken,     // type -> its type descriptor; field -> its RVA data blob
    Ldftn,
    Ldvirtftn,

    // Function pointers: calli <standalone sig> - pops the target address
    // (pushed last) then the arguments; Break: int3.
    Calli,
    Break,

    // float / double (SSE2). A float value on the evaluation stack is its IEEE
    // bits in one 8-byte slot (F32: low 32 bits, zero-extended; F64: all 64) -
    // loads/stores are the integer moves of that size; the arithmetic below
    // and the shared ops (add..rem, neg, ceq/cgt/clt, the conditional
    // branches, conv.*) pick SSE2 when the Verifier typed their operand F32/F64.
    LdcR4,       // IntValue = the float bits
    LdcR8,       // IntValue = the double bits
    ConvR4,
    ConvR8,
    ConvRUn,     // conv.r.un: the integer operand read as unsigned
    Ckfinite,    // ArithmeticException on NaN / +-Inf, else the value unchanged
    LdIndR4,
    LdIndR8,
    StIndR4,
    StIndR8,
    LdElemR4,
    LdElemR8,
    StElemR4,
    StElemR8,
}