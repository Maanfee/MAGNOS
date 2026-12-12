using System.Reflection.Metadata;

namespace M12.AOT.IL;

/// <summary>
/// Disassembler IL: reads raw CIL bytes (according to ECMA-335 standard)
/// and converts them into a list of ILInstruction.
/// </summary>
public static class ILReader
{
    public static unsafe List<ILInstruction> Decode(byte[] il, StringPool? stringPool = null)
    {
        var result = new List<ILInstruction>();

        fixed (byte* p = il)
        {
            var reader = new BlobReader(p, il.Length);

            while (reader.RemainingBytes > 0)
            {
                int offset = reader.Offset;
                byte b0 = reader.ReadByte();

                // Some opcodes are two-byte (prefix 0xFE)
                int opcodeByte = b0 == 0xFE ? 0xFE00 | reader.ReadByte() : b0;

                // Instruction prefixes (ECMA III.2): consumed here and folded
                // into the instruction they prefix, which keeps the prefix's
                // offset (a branch to a prefixed instruction targets the
                // prefix). volatile./readonly./tail./unaligned./no. need no
                // codegen (every access is a single aligned-or-not x86 mov,
                // and a tail call is simply a normal call); constrained. is
                // recorded for callvirt.
                int constrained = 0;
                while (true)
                {
                    if (opcodeByte == 0xFE12 || opcodeByte == 0xFE19)      // unaligned. / no. <uint8>
                        reader.ReadByte();
                    else if (opcodeByte == 0xFE16)                         // constrained. <type>
                        constrained = reader.ReadInt32();
                    else if (opcodeByte != 0xFE13 && opcodeByte != 0xFE14 && opcodeByte != 0xFE1E) // volatile. tail. readonly.
                        break;
                    byte nb = reader.ReadByte();
                    opcodeByte = nb == 0xFE ? 0xFE00 | reader.ReadByte() : nb;
                }

                var instr = DecodeInstruction(opcodeByte, offset, ref reader);
                instr.ConstrainedToken = constrained;

                // For LdStr, if stringPool is available, save the token for later processing
                if (instr.Op == M12Op.LdStr && stringPool != null)
                {
                    // Token has already been stored in IntOperand, and will be processed later in Program.cs.
                }

                result.Add(instr);
            }
        }

        return result;
    }

    private static ILInstruction DecodeInstruction(int opcode, int offset, ref BlobReader reader)
    {
        switch (opcode)
        {
            case 0x00: return Simple(M12Op.Nop, offset, reader.Offset);

            case 0x02: return Arg(M12Op.LdArg, 0, offset, reader.Offset);
            case 0x03: return Arg(M12Op.LdArg, 1, offset, reader.Offset);
            case 0x04: return Arg(M12Op.LdArg, 2, offset, reader.Offset);
            case 0x05: return Arg(M12Op.LdArg, 3, offset, reader.Offset);
            case 0x0E: { byte i = reader.ReadByte(); return Arg(M12Op.LdArg, i, offset, reader.Offset); }
            case 0xFE09: { ushort i = reader.ReadUInt16(); return Arg(M12Op.LdArg, i, offset, reader.Offset); }

            case 0x10: { byte i = reader.ReadByte(); return Arg(M12Op.StArg, i, offset, reader.Offset); }
            case 0xFE0B: { ushort i = reader.ReadUInt16(); return Arg(M12Op.StArg, i, offset, reader.Offset); }

            case 0x06: return Arg(M12Op.LdLoc, 0, offset, reader.Offset);
            case 0x07: return Arg(M12Op.LdLoc, 1, offset, reader.Offset);
            case 0x08: return Arg(M12Op.LdLoc, 2, offset, reader.Offset);
            case 0x09: return Arg(M12Op.LdLoc, 3, offset, reader.Offset);
            case 0x11: { byte i = reader.ReadByte(); return Arg(M12Op.LdLoc, i, offset, reader.Offset); }
            case 0xFE0C: { ushort i = reader.ReadUInt16(); return Arg(M12Op.LdLoc, i, offset, reader.Offset); }

            // struct: address of a local (not its value)
            case 0x0F: { byte i = reader.ReadByte(); return Arg(M12Op.Ldarga, i, offset, reader.Offset); }   // ldarga.s
            case 0x12: { byte i = reader.ReadByte(); return Arg(M12Op.Ldloca, i, offset, reader.Offset); }
            case 0xFE0D: { ushort i = reader.ReadUInt16(); return Arg(M12Op.Ldloca, i, offset, reader.Offset); }
            case 0xFE0A: { ushort i = reader.ReadUInt16(); return Arg(M12Op.Ldarga, i, offset, reader.Offset); }   // ldarga

            case 0x0A: return Arg(M12Op.StLoc, 0, offset, reader.Offset);
            case 0x0B: return Arg(M12Op.StLoc, 1, offset, reader.Offset);
            case 0x0C: return Arg(M12Op.StLoc, 2, offset, reader.Offset);
            case 0x0D: return Arg(M12Op.StLoc, 3, offset, reader.Offset);
            case 0x13: { byte i = reader.ReadByte(); return Arg(M12Op.StLoc, i, offset, reader.Offset); }
            case 0xFE0E: { ushort i = reader.ReadUInt16(); return Arg(M12Op.StLoc, i, offset, reader.Offset); }

            // ldnull: since we have no boxing/tagged-pointer and references are just
            // raw 64-bit addresses (simulated with normal push/pop), "null"
            // is exactly 0 - the same thing ldc.i4.0 would produce. So directly
            // mapping to LdcI4(0) is completely correct and requires zero changes in CodeGen: both
            // "x == null"/"x != null" (which reaches ceq/cgt.un with a 0) works
            // correctly, and "SomeRef x = null;" (stloc with 0), and "return null;" (a
            // 0 value in rax). Previously this opcode was not recognized at all and was rejected
            // with NotSupportedException("Unsupported opcode... 0x14").
            // VKind.Null split: tagged with isNull:true so Verifier.cs can
            // tell this apart from a real ldc.i4.0 - CodeGen still doesn't care,
            // it's still the same M12Op.LdcI4(0) either way.
            case 0x14: return Const(M12Op.LdcI4, 0, offset, reader.Offset, isNull: true);

            case 0x15: return Const(M12Op.LdcI4, -1, offset, reader.Offset);
            case 0x16: return Const(M12Op.LdcI4, 0, offset, reader.Offset);
            case 0x17: return Const(M12Op.LdcI4, 1, offset, reader.Offset);
            case 0x18: return Const(M12Op.LdcI4, 2, offset, reader.Offset);
            case 0x19: return Const(M12Op.LdcI4, 3, offset, reader.Offset);
            case 0x1A: return Const(M12Op.LdcI4, 4, offset, reader.Offset);
            case 0x1B: return Const(M12Op.LdcI4, 5, offset, reader.Offset);
            case 0x1C: return Const(M12Op.LdcI4, 6, offset, reader.Offset);
            case 0x1D: return Const(M12Op.LdcI4, 7, offset, reader.Offset);
            case 0x1E: return Const(M12Op.LdcI4, 8, offset, reader.Offset);
            case 0x1F: { sbyte v = reader.ReadSByte(); return Const(M12Op.LdcI4, v, offset, reader.Offset); }
            case 0x20: { int v = reader.ReadInt32(); return Const(M12Op.LdcI4, v, offset, reader.Offset); }
            // Real i64/u64 support: ldc.i8 - a genuine 64-bit
            // constant, previously entirely unhandled (fell through to the
            // default case's NotSupportedException, so any method with a
            // `long`/`ulong` literal simply failed to compile).
            case 0x21: { long v8 = reader.ReadInt64(); return Const(M12Op.LdcI8, v8, offset, reader.Offset); }

            case 0x25: return Simple(M12Op.Dup, offset, reader.Offset);
            case 0x26: return Simple(M12Op.Pop, offset, reader.Offset);

            case 0x28: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.Call, tok, offset, reader.Offset); }
            case 0x6F: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.CallVirt, tok, offset, reader.Offset); }
            case 0x2A: return Simple(M12Op.Ret, offset, reader.Offset);

            // Short branches (int8 offset, relative to the next instruction)
            case 0x2B: { sbyte d = reader.ReadSByte(); return Branch(M12Op.Br, d, offset, reader.Offset); }
            case 0x2C: { sbyte d = reader.ReadSByte(); return Branch(M12Op.BrFalse, d, offset, reader.Offset); }
            case 0x2D: { sbyte d = reader.ReadSByte(); return Branch(M12Op.BrTrue, d, offset, reader.Offset); }
            case 0x2E: { sbyte d = reader.ReadSByte(); return Branch(M12Op.Beq, d, offset, reader.Offset); }
            case 0x2F: { sbyte d = reader.ReadSByte(); return Branch(M12Op.Bge, d, offset, reader.Offset); }
            case 0x30: { sbyte d = reader.ReadSByte(); return Branch(M12Op.Bgt, d, offset, reader.Offset); }
            case 0x31: { sbyte d = reader.ReadSByte(); return Branch(M12Op.Ble, d, offset, reader.Offset); }
            case 0x32: { sbyte d = reader.ReadSByte(); return Branch(M12Op.Blt, d, offset, reader.Offset); }
            case 0x33: { sbyte d = reader.ReadSByte(); return Branch(M12Op.Bne, d, offset, reader.Offset); }
            // The fused unsigned/unordered ordering branches - see
            // M12Op.cs's own comment on BgeUn/BgtUn/BleUn/BltUn for why this
            // range (0x34-0x37 short, 0x41-0x44 long) was a real gap before.
            case 0x34: { sbyte d = reader.ReadSByte(); return Branch(M12Op.BgeUn, d, offset, reader.Offset); }
            case 0x35: { sbyte d = reader.ReadSByte(); return Branch(M12Op.BgtUn, d, offset, reader.Offset); }
            case 0x36: { sbyte d = reader.ReadSByte(); return Branch(M12Op.BleUn, d, offset, reader.Offset); }
            case 0x37: { sbyte d = reader.ReadSByte(); return Branch(M12Op.BltUn, d, offset, reader.Offset); }

            // Long branches (int32 offset)
            case 0x38: { int d = reader.ReadInt32(); return Branch(M12Op.Br, d, offset, reader.Offset); }
            case 0x39: { int d = reader.ReadInt32(); return Branch(M12Op.BrFalse, d, offset, reader.Offset); }
            case 0x3A: { int d = reader.ReadInt32(); return Branch(M12Op.BrTrue, d, offset, reader.Offset); }
            case 0x3B: { int d = reader.ReadInt32(); return Branch(M12Op.Beq, d, offset, reader.Offset); }
            case 0x3C: { int d = reader.ReadInt32(); return Branch(M12Op.Bge, d, offset, reader.Offset); }
            case 0x3D: { int d = reader.ReadInt32(); return Branch(M12Op.Bgt, d, offset, reader.Offset); }
            case 0x3E: { int d = reader.ReadInt32(); return Branch(M12Op.Ble, d, offset, reader.Offset); }
            case 0x3F: { int d = reader.ReadInt32(); return Branch(M12Op.Blt, d, offset, reader.Offset); }
            case 0x40: { int d = reader.ReadInt32(); return Branch(M12Op.Bne, d, offset, reader.Offset); }
            case 0x41: { int d = reader.ReadInt32(); return Branch(M12Op.BgeUn, d, offset, reader.Offset); }
            case 0x42: { int d = reader.ReadInt32(); return Branch(M12Op.BgtUn, d, offset, reader.Offset); }
            case 0x43: { int d = reader.ReadInt32(); return Branch(M12Op.BleUn, d, offset, reader.Offset); }
            case 0x44: { int d = reader.ReadInt32(); return Branch(M12Op.BltUn, d, offset, reader.Offset); }

            // switch (n, target1..targetn). Unlike br/beq/... which only have an
            // int8/int32 delta, here first a uint32 count of targets (n) comes,
            // then n int32 deltas. According to ECMA-335 (III.3.68) all these deltas
            // are calculated relative to the offset *after the entire switch instruction*
            // (i.e., after reading all n deltas, not after n itself) - exactly the same
            // rule as normal br, just its base is further back (after the table). If the
            // value on the stack is outside the range [0,n), it just falls through to the
            // next instruction (without any jump) - the same behavior as C# switch default case.
            case 0x45:
                {
                    uint n = reader.ReadUInt32();
                    var deltas = new int[n];
                    for (uint k = 0; k < n; k++)
                        deltas[k] = reader.ReadInt32();
                    int afterSwitch = reader.Offset;
                    var targets = new int[n];
                    for (uint k = 0; k < n; k++)
                        targets[k] = afterSwitch + deltas[k];
                    return new ILInstruction
                    {
                        Offset = offset,
                        Op = M12Op.Switch,
                        SwitchTargets = targets,
                        NextOffset = afterSwitch,
                    };
                }

            case 0x58: return Simple(M12Op.Add, offset, reader.Offset);
            case 0x59: return Simple(M12Op.Sub, offset, reader.Offset);
            case 0x5A: return Simple(M12Op.Mul, offset, reader.Offset);
            case 0x5B: return Simple(M12Op.Div, offset, reader.Offset);
            case 0x5C: return Simple(M12Op.DivUn, offset, reader.Offset);
            case 0x5D: return Simple(M12Op.Rem, offset, reader.Offset);
            case 0x5E: return Simple(M12Op.RemUn, offset, reader.Offset);
            case 0x5F: return Simple(M12Op.And, offset, reader.Offset);
            case 0x60: return Simple(M12Op.Or, offset, reader.Offset);
            case 0x61: return Simple(M12Op.Xor, offset, reader.Offset);
            case 0x62: return Simple(M12Op.Shl, offset, reader.Offset);
            case 0x63: return Simple(M12Op.Shr, offset, reader.Offset);
            case 0x64: return Simple(M12Op.ShrUn, offset, reader.Offset); // shr.un: logical (zero-fill), NOT arithmetic - own opcode, see X64CodeGenerator
            case 0x65: return Simple(M12Op.Neg, offset, reader.Offset);
            case 0x66: return Simple(M12Op.Not, offset, reader.Offset);

            // Sbyte/short sign-extension: conv.i1/conv.i2 used to be
            // grouped with conv.i4/conv.u4/conv.i/conv.u below (all genuine
            // no-ops) - but conv.i1/conv.i2 alone still need to narrow-then-
            // sign-extend (e.g. (sbyte)200 must become -56), so they get
            // their own M12Op instead of the no-op ConvI4.
            case 0x67: return Simple(M12Op.ConvI1, offset, reader.Offset);
            case 0x68: return Simple(M12Op.ConvI2, offset, reader.Offset);
            // Aux tells a float source which conversion it is (integer sources
            // do not care: all four are the same truncation here): 0 conv.i4,
            // 1 conv.u4, 2 conv.i, 3 conv.u.
            case 0x6D: { var cu = Simple(M12Op.ConvI4, offset, reader.Offset); cu.Aux = 1; return cu; }
            case 0xD3: { var ci = Simple(M12Op.ConvI4, offset, reader.Offset); ci.Aux = 2; return ci; }
            case 0xE0: { var cn = Simple(M12Op.ConvI4, offset, reader.Offset); cn.Aux = 3; return cn; }
            // conv.i / conv.u: native int / uint are 32-bit-by-design here (see
            // ResolveTypeSize), so their result is always non-wide, unlike conv.u8.
            case 0x69: // conv.i4
                return Simple(M12Op.ConvI4, offset, reader.Offset);

            // Real i64/u64 support: conv.i8 - see M12Op.cs's own doc
            // comment for why this is the one conv.* whose CODEGEN
            // genuinely needs to do something (real sign-extend).
            case 0x6A: return Simple(M12Op.ConvI8, offset, reader.Offset);

            // Real i64/u64 support: conv.u8 - CODEGEN-wise this is a
            // no-op exactly like ConvI4 (x86-64 already zero-extends), but
            // unlike conv.i/conv.u (native int/uint, deliberately kept
            // 32-bit-by-design) its RESULT is a genuine, fixed 64-bit type
            // and must be tracked as wide by Verifier.cs - see M12Op.cs's
            // own doc comment on ConvU8 for the real bug this fixes
            // (VGA.WriteCharInternal's pointer-index arithmetic).
            case 0x6E: return Simple(M12Op.ConvU8, offset, reader.Offset);

            case 0xD2: return Simple(M12Op.ConvU1, offset, reader.Offset);   // (byte)
            case 0xD1: return Simple(M12Op.ConvU2, offset, reader.Offset);   // (ushort)

            // Pointer indirection (unsafe*) - the address is just the usual int32
            case 0x46: return Simple(M12Op.LdIndI1, offset, reader.Offset);
            case 0x47: return Simple(M12Op.LdIndU1, offset, reader.Offset);
            case 0x48: return Simple(M12Op.LdIndI2, offset, reader.Offset);
            case 0x49: return Simple(M12Op.LdIndU2, offset, reader.Offset);
            case 0x4A: return Simple(M12Op.LdIndI4, offset, reader.Offset);
            case 0x4B: return Simple(M12Op.LdIndI4, offset, reader.Offset);  // ldind.u4 - the i4 behavior is enough for us
            // Real i64/u64 support: ldind.i8 - a genuine 8-byte
            // dereference (e.g. *(long*)p). No separate ldind.u8 exists in
            // CIL itself (see M12Op.cs's own comment on LdIndI8/StIndI8).
            case 0x4C: return Simple(M12Op.LdIndI8, offset, reader.Offset);
            case 0x52: return Simple(M12Op.StIndI1, offset, reader.Offset);
            case 0x53: return Simple(M12Op.StIndI2, offset, reader.Offset);
            case 0x54: return Simple(M12Op.StIndI4, offset, reader.Offset);
            case 0x55: return Simple(M12Op.StIndI8, offset, reader.Offset);

            case 0xFE01: return Simple(M12Op.Ceq, offset, reader.Offset);
            case 0xFE02: return Simple(M12Op.Cgt, offset, reader.Offset);
            case 0xFE03: return Simple(M12Op.CgtUn, offset, reader.Offset);
            case 0xFE04: return Simple(M12Op.Clt, offset, reader.Offset);
            case 0xFE05: return Simple(M12Op.CltUn, offset, reader.Offset);

            // String 
            case 0x72: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.LdStr, tok, offset, reader.Offset); }

            // Array (only int[])
            case 0x8D: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.NewArr, tok, offset, reader.Offset); }
            case 0x8E: return Simple(M12Op.LdLen, offset, reader.Offset);
            case 0x91: return Simple(M12Op.LdElemU1, offset, reader.Offset); // ldelem.u1 (byte[])
            case 0x94: return Simple(M12Op.LdElemI4, offset, reader.Offset);
            case 0x96: return Simple(M12Op.LdElemI8, offset, reader.Offset); // ldelem.i8 (long[]/ulong[])
            case 0x9C: return Simple(M12Op.StElemI1, offset, reader.Offset); // stelem.i1 (byte[])
            case 0x93: return Simple(M12Op.LdElemU2, offset, reader.Offset); // ldelem.u2 (char[]/ushort[])
            case 0x9D: return Simple(M12Op.StElemI2, offset, reader.Offset); // stelem.i2 (char[]/short[]/ushort[])
            case 0x9E: return Simple(M12Op.StElemI4, offset, reader.Offset);
            case 0x9F: return Simple(M12Op.StElemI8, offset, reader.Offset); // stelem.i8 (long[]/ulong[])

            // struct: address of an array element (actual element size, not just 4 bytes)
            case 0x8F: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.Ldelema, tok, offset, reader.Offset); }
            case 0xA3: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.LdElemAny, tok, offset, reader.Offset); }   // ldelem <T>
            case 0xA4: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.StElemAny, tok, offset, reader.Offset); }   // stelem <T>

            // Class with fields
            case 0x73: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.NewObj, tok, offset, reader.Offset); }
            case 0x7B: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.LdFld, tok, offset, reader.Offset); }
            case 0x7C: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.Ldflda, tok, offset, reader.Offset); }
            case 0x7D: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.StFld, tok, offset, reader.Offset); }

            // static field 
            case 0x7E: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.LdSFld, tok, offset, reader.Offset); }
            case 0x7F: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.Ldsflda, tok, offset, reader.Offset); }   // ldsflda
            case 0x80: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.StSFld, tok, offset, reader.Offset); }

            // struct: initobj <token> - zero-fills the address on the stack
            case 0xFE15: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.Initobj, tok, offset, reader.Offset); }

            // Exception (not yet implemented in CodeGen - just disassemble correctly to give a clear NotSupportedException)
            case 0x7A: return Simple(M12Op.Throw, offset, reader.Offset);
            case 0xFE1A: return Simple(M12Op.Rethrow, offset, reader.Offset);   // rethrow (`throw;`)
            case 0xDC: return Simple(M12Op.EndFinally, offset, reader.Offset);
            case 0xDD: { int d = reader.ReadInt32(); return Branch(M12Op.Leave, d, offset, reader.Offset); }
            case 0xDE: { sbyte d = reader.ReadSByte(); return Branch(M12Op.Leave, d, offset, reader.Offset); }

            // Native-int / reference indirection and the remaining element widths.
            case 0x4D: return Simple(M12Op.LdIndI, offset, reader.Offset);       // ldind.i
            case 0x50: return Simple(M12Op.LdIndRef, offset, reader.Offset);     // ldind.ref
            case 0x51: return Simple(M12Op.StIndRef, offset, reader.Offset);     // stind.ref
            case 0xDF: return Simple(M12Op.StIndI, offset, reader.Offset);       // stind.i
            case 0x90: return Simple(M12Op.LdElemI1, offset, reader.Offset);     // ldelem.i1 (sbyte[])
            case 0x92: return Simple(M12Op.LdElemI2, offset, reader.Offset);     // ldelem.i2 (short[])
            case 0x95: return Simple(M12Op.LdElemI4, offset, reader.Offset);     // ldelem.u4 (uint[]): same 32-bit zero-extending load
            case 0x97: return Simple(M12Op.LdElemI, offset, reader.Offset);      // ldelem.i (nint[])
            case 0x9A: return Simple(M12Op.LdElemRef, offset, reader.Offset);    // ldelem.ref (object[] / T[] of a class)
            case 0x9B: return Simple(M12Op.StElemI, offset, reader.Offset);      // stelem.i (nint[])
            case 0xA2: return Simple(M12Op.StElemRef, offset, reader.Offset);    // stelem.ref

            // Typed memory operations
            case 0x70: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.CpObj, tok, offset, reader.Offset); }
            case 0x71: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.LdObj, tok, offset, reader.Offset); }
            case 0x81: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.StObj, tok, offset, reader.Offset); }
            case 0xFE17: return Simple(M12Op.CpBlk, offset, reader.Offset);
            case 0xFE18: return Simple(M12Op.InitBlk, offset, reader.Offset);
            case 0xFE1C: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.SizeOf, tok, offset, reader.Offset); }
            case 0xFE0F: return Simple(M12Op.Localloc, offset, reader.Offset);

            // Checked arithmetic (OverflowException on overflow)
            case 0xD6: return Simple(M12Op.AddOvf, offset, reader.Offset);
            case 0xD7: return Simple(M12Op.AddOvfUn, offset, reader.Offset);
            case 0xD8: return Simple(M12Op.MulOvf, offset, reader.Offset);
            case 0xD9: return Simple(M12Op.MulOvfUn, offset, reader.Offset);
            case 0xDA: return Simple(M12Op.SubOvf, offset, reader.Offset);
            case 0xDB: return Simple(M12Op.SubOvfUn, offset, reader.Offset);
            case 0xB3: return ConvOvf(ConvOvfTarget.I1, false, offset, reader.Offset);
            case 0xB4: return ConvOvf(ConvOvfTarget.U1, false, offset, reader.Offset);
            case 0xB5: return ConvOvf(ConvOvfTarget.I2, false, offset, reader.Offset);
            case 0xB6: return ConvOvf(ConvOvfTarget.U2, false, offset, reader.Offset);
            case 0xB7: return ConvOvf(ConvOvfTarget.I4, false, offset, reader.Offset);
            case 0xB8: return ConvOvf(ConvOvfTarget.U4, false, offset, reader.Offset);
            case 0xB9: return ConvOvf(ConvOvfTarget.I8, false, offset, reader.Offset);
            case 0xBA: return ConvOvf(ConvOvfTarget.U8, false, offset, reader.Offset);
            case 0xD4: return ConvOvf(ConvOvfTarget.I, false, offset, reader.Offset);
            case 0xD5: return ConvOvf(ConvOvfTarget.U, false, offset, reader.Offset);
            case 0x82: return ConvOvf(ConvOvfTarget.I1, true, offset, reader.Offset);
            case 0x83: return ConvOvf(ConvOvfTarget.I2, true, offset, reader.Offset);
            case 0x84: return ConvOvf(ConvOvfTarget.I4, true, offset, reader.Offset);
            case 0x85: return ConvOvf(ConvOvfTarget.I8, true, offset, reader.Offset);
            case 0x86: return ConvOvf(ConvOvfTarget.U1, true, offset, reader.Offset);
            case 0x87: return ConvOvf(ConvOvfTarget.U2, true, offset, reader.Offset);
            case 0x88: return ConvOvf(ConvOvfTarget.U4, true, offset, reader.Offset);
            case 0x89: return ConvOvf(ConvOvfTarget.U8, true, offset, reader.Offset);
            case 0x8A: return ConvOvf(ConvOvfTarget.I, true, offset, reader.Offset);
            case 0x8B: return ConvOvf(ConvOvfTarget.U, true, offset, reader.Offset);

            // Object model: boxing, casts, type tokens, function pointers
            case 0x8C: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.Box, tok, offset, reader.Offset); }
            case 0x79: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.Unbox, tok, offset, reader.Offset); }
            case 0xA5: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.UnboxAny, tok, offset, reader.Offset); }
            case 0x75: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.IsInst, tok, offset, reader.Offset); }
            case 0x74: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.CastClass, tok, offset, reader.Offset); }
            case 0xD0: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.LdToken, tok, offset, reader.Offset); }
            case 0xFE06: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.Ldftn, tok, offset, reader.Offset); }
            case 0xFE07: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.Ldvirtftn, tok, offset, reader.Offset); }
            case 0xFE11: return Simple(M12Op.EndFilter, offset, reader.Offset);

            // float / double (SSE2 codegen; see M12Op.cs): a constant is carried as
            // its IEEE bits.
            case 0x22: { uint bits = reader.ReadUInt32(); return Const(M12Op.LdcR4, bits, offset, reader.Offset); }
            case 0x23: { long bits = reader.ReadInt64(); return Const(M12Op.LdcR8, bits, offset, reader.Offset); }
            case 0x6B: return Simple(M12Op.ConvR4, offset, reader.Offset);
            case 0x6C: return Simple(M12Op.ConvR8, offset, reader.Offset);
            case 0x76: return Simple(M12Op.ConvRUn, offset, reader.Offset);
            case 0xC3: return Simple(M12Op.Ckfinite, offset, reader.Offset);
            case 0x4E: return Simple(M12Op.LdIndR4, offset, reader.Offset);
            case 0x4F: return Simple(M12Op.LdIndR8, offset, reader.Offset);
            case 0x56: return Simple(M12Op.StIndR4, offset, reader.Offset);
            case 0x57: return Simple(M12Op.StIndR8, offset, reader.Offset);
            case 0x98: return Simple(M12Op.LdElemR4, offset, reader.Offset);
            case 0x99: return Simple(M12Op.LdElemR8, offset, reader.Offset);
            case 0xA0: return Simple(M12Op.StElemR4, offset, reader.Offset);
            case 0xA1: return Simple(M12Op.StElemR8, offset, reader.Offset);

            // calli <StandAloneSig>: an indirect call through a function pointer
            // (C# delegate* / ldftn). break: a debugger trap (int3).
            case 0x29: { int tok = reader.ReadInt32(); return TokenInstr(M12Op.Calli, tok, offset, reader.Offset); }
            case 0x01: return Simple(M12Op.Break, offset, reader.Offset);

            default:
                throw new NotSupportedException(
                    $"Unsupported opcode at IL_{offset:X4}: 0x{opcode:X} " +
                        "(this part of C# has not yet been implemented in M12)");
        }
    }

    private static ILInstruction Simple(M12Op op, int offset, int next) =>
        new() { Offset = offset, Op = op, NextOffset = next };

    private static ILInstruction Arg(M12Op op, int index, int offset, int next) =>
        new() { Offset = offset, Op = op, IntOperand = index, NextOffset = next };

    private static ILInstruction Const(M12Op op, long value, int offset, int next, bool isNull = false) =>
        new() { Offset = offset, Op = op, IntOperand = value, NextOffset = next, IsNullLiteral = isNull };

    private static ILInstruction TokenInstr(M12Op op, int token, int offset, int next) =>
        new() { Offset = offset, Op = op, IntOperand = token, NextOffset = next };

    private static ILInstruction ConvOvf(ConvOvfTarget target, bool unsignedSource, int offset, int next) =>
        new() { Offset = offset, Op = M12Op.ConvOvf, NextOffset = next, Aux = (int)target | (unsignedSource ? 0x100 : 0) };

    private static ILInstruction Branch(M12Op op, int delta, int offset, int next) =>
        new() { Offset = offset, Op = op, NextOffset = next, BranchTarget = next + delta };
}