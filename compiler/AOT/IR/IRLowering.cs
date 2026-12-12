using M12.AOT.IL;
using M12.AOT.IR;

namespace M12.AOT.Lowering;

/// <summary>
/// Typed IR → machine ops. The backend must not interpret <see cref="M12Op"/>
/// for width/ABI decisions — those are fixed here into <see cref="MachineOpKind"/>
/// + <see cref="MachineOp.Type"/>.
/// </summary>
public static class IRLowering
{
    public static List<MachineOp> LowerBlock(IReadOnlyList<IRNode> nodes)
    {
        var list = new List<MachineOp>(nodes.Count);
        foreach (var n in nodes)
            list.Add(Lower(n));
        return list;
    }

    public static MachineOp Lower(IRNode node)
    {
        var ty = node.ResultType.Kind;
        var off = node.Offset;

        switch (node)
        {
            case IRMarker m:
                return m.Op switch
                {
                    M12Op.Nop => M(MachineOpKind.Nop, TypeKind.I32, off),
                    M12Op.Pop => M(MachineOpKind.Pop, TypeKind.I32, off),
                    M12Op.Dup => M(MachineOpKind.Dup, ty, off),
                    M12Op.EndFinally => M(MachineOpKind.EndFinally, TypeKind.I32, off),
                    M12Op.Break => M(MachineOpKind.Generic, TypeKind.I32, off),
                    _ => throw new NotSupportedException($"Lower marker {m.Op}")
                };

            case IRConst c:
                if (c.Op == M12Op.LdStr)
                    return M(MachineOpKind.LdStr, TypeKind.Object, off, imm: c.IntValue);
                if (c.Op == M12Op.LdcI8)
                    return M(MachineOpKind.Const, TypeKind.I64, off, imm: c.IntValue);
                if (c.ResultType.Kind == TypeKind.Null)
                    return M(MachineOpKind.LdNull, TypeKind.Null, off);
                return M(MachineOpKind.Const, TypeKind.I32, off, imm: c.IntValue);

            case IRLocalRef r:
                return r.IsArg
                    ? M(MachineOpKind.LoadArg, ty, off, index: r.Index)
                    : M(MachineOpKind.LoadLocal, ty, off, index: r.Index);

            case IRLocalAddr a:
                return a.IsArg
                    ? M(MachineOpKind.LoadArgA, TypeKind.Pointer, off, index: a.Index)
                    : M(MachineOpKind.LoadLocalA, TypeKind.Pointer, off, index: a.Index);

            case IRLocalStore s:
                return s.IsArg
                    ? M(MachineOpKind.StoreArg, s.Value.ResultType.Kind, off, index: s.Index,
                        size: s.Value.ResultType.ByteSize)
                    : M(MachineOpKind.StoreLocal, s.Value.ResultType.Kind, off, index: s.Index,
                        size: s.Value.ResultType.ByteSize);

            case IRBinary b:
                return M(LowerBinaryOp(b.Op), b.ResultType.Kind, off);

            case IRUnary u:
                return M(LowerUnaryOp(u.Op), u.ResultType.Kind, off, token: u.Token);

            case IRBranch br:
                return LowerBranch(br);

            case IRReturn:
                return M(MachineOpKind.Ret, ty, off);

            case IRThrow:
                return M(MachineOpKind.Throw, TypeKind.Object, off);

            case IRCall call:
                return call.Op switch
                {
                    M12Op.NewObj => M(MachineOpKind.NewObj, ty, off, token: call.Token),
                    M12Op.CallVirt => M(MachineOpKind.CallVirt, ty, off, token: call.Token),
                    _ => M(MachineOpKind.Call, ty, off, token: call.Token)
                };

            case IRFieldAccess f:
                return f.Op switch
                {
                    M12Op.LdFld => M(MachineOpKind.FieldLoad, ty, off, token: f.Token,
                        size: f.ResultType.ByteSize, signed: f.ResultType.Signed),
                    M12Op.StFld => M(MachineOpKind.FieldStore, ty, off, token: f.Token,
                        size: f.ResultType.ByteSize),
                    M12Op.Ldflda => M(MachineOpKind.FieldLoadA, TypeKind.Pointer, off, token: f.Token),
                    M12Op.Ldsflda => M(MachineOpKind.FieldLoadA, TypeKind.Pointer, off, token: f.Token),
                    M12Op.LdSFld => M(MachineOpKind.StaticFieldLoad, ty, off, token: f.Token,
                        size: f.ResultType.ByteSize, signed: f.ResultType.Signed),
                    M12Op.StSFld => M(MachineOpKind.StaticFieldStore, ty, off, token: f.Token,
                        size: f.ResultType.ByteSize),
                    _ => throw new NotSupportedException($"Lower field {f.Op}")
                };

            case IRIndirect ind:
                return IsStoreInd(ind.Op)
                    ? M(MachineOpKind.IndirectStore, ty, off, size: ByteSizeForInd(ind.Op),
                        signed: false)
                    : M(MachineOpKind.IndirectLoad, ty, off, size: ByteSizeForInd(ind.Op),
                        signed: IsSignedInd(ind.Op));

            case IRArrayAccess arr:
                return arr.Op switch
                {
                    M12Op.NewArr => M(MachineOpKind.NewArr, TypeKind.Array, off, token: arr.Token),
                    M12Op.LdLen => M(MachineOpKind.LdLen, TypeKind.I32, off),
                    M12Op.Ldelema => M(MachineOpKind.ElemLoadA, TypeKind.Pointer, off, token: arr.Token),
                    M12Op.StElemI4 or M12Op.StElemI1 or M12Op.StElemI2 or M12Op.StElemI8 or M12Op.StElemAny or M12Op.StElemI or M12Op.StElemRef
                        => M(MachineOpKind.ElemStore, ty, off, size: arr.ResultType.ByteSize),
                    _ => M(MachineOpKind.ElemLoad, ty, off, size: arr.ResultType.ByteSize,
                        signed: arr.ResultType.Signed)
                };

            case IROp op:
                return M(MachineOpKind.Generic, ty, off, token: op.Token);
            case IRPhi:
                return M(MachineOpKind.Phi, ty, off);

            case IRBlockEntryValue:
                return M(MachineOpKind.Nop, ty, off);

            default:
                throw new NotSupportedException($"Lowering: unhandled IR node {node.GetType().Name}");
        }
    }

    private static MachineOp LowerBranch(IRBranch br)
    {
        var off = br.Offset;
        var ty = br.Left?.ResultType.Kind ?? TypeKind.I32;
        var kind = br.Op switch
        {
            M12Op.Br => MachineOpKind.Br,
            M12Op.Leave => MachineOpKind.Leave,
            M12Op.BrTrue => MachineOpKind.BrTrue,
            M12Op.BrFalse => MachineOpKind.BrFalse,
            M12Op.Beq => MachineOpKind.Beq,
            M12Op.Bne => MachineOpKind.Bne,
            M12Op.Bgt => MachineOpKind.Bgt,
            M12Op.Bge => MachineOpKind.Bge,
            M12Op.Blt => MachineOpKind.Blt,
            M12Op.Ble => MachineOpKind.Ble,
            M12Op.BgtUn => MachineOpKind.BgtUn,
            M12Op.BgeUn => MachineOpKind.BgeUn,
            M12Op.BltUn => MachineOpKind.BltUn,
            M12Op.BleUn => MachineOpKind.BleUn,
            M12Op.Switch => MachineOpKind.Switch,
            _ => throw new NotSupportedException($"Lower branch {br.Op}")
        };
        return new MachineOp
        {
            Kind = kind,
            Type = ty,
            IlOffset = off,
            Target = br.Target,
            Targets = br.Targets
        };
    }

    private static MachineOpKind LowerBinaryOp(M12Op op) => op switch
    {
        M12Op.Add => MachineOpKind.Add,
        M12Op.Sub => MachineOpKind.Sub,
        M12Op.Mul => MachineOpKind.Mul,
        M12Op.Div => MachineOpKind.Div,
        M12Op.DivUn => MachineOpKind.DivUn,
        M12Op.Rem => MachineOpKind.Rem,
        M12Op.RemUn => MachineOpKind.RemUn,
        M12Op.And => MachineOpKind.And,
        M12Op.Or => MachineOpKind.Or,
        M12Op.Xor => MachineOpKind.Xor,
        M12Op.Shl => MachineOpKind.Shl,
        M12Op.Shr => MachineOpKind.Shr,
        M12Op.ShrUn => MachineOpKind.ShrUn,
        M12Op.Ceq => MachineOpKind.Ceq,
        M12Op.Cgt => MachineOpKind.Cgt,
        M12Op.CgtUn => MachineOpKind.CgtUn,
        M12Op.Clt => MachineOpKind.Clt,
        M12Op.CltUn => MachineOpKind.CltUn,
        M12Op.AddOvf or M12Op.AddOvfUn or M12Op.SubOvf or M12Op.SubOvfUn or M12Op.MulOvf or M12Op.MulOvfUn
            => MachineOpKind.Generic,   // checked: CodeGen.EmitBinary
        _ => throw new NotSupportedException($"Lower binary {op}")
    };

    private static MachineOpKind LowerUnaryOp(M12Op op) => op switch
    {
        M12Op.Neg => MachineOpKind.Neg,
        M12Op.Not => MachineOpKind.Not,
        M12Op.ConvI4 => MachineOpKind.ConvI4,
        M12Op.ConvI8 => MachineOpKind.ConvI8,
        M12Op.ConvU8 => MachineOpKind.ConvU8,
        M12Op.ConvU1 => MachineOpKind.ConvU1,
        M12Op.ConvU2 => MachineOpKind.ConvU2,
        M12Op.ConvI1 => MachineOpKind.ConvI1,
        M12Op.ConvI2 => MachineOpKind.ConvI2,
        M12Op.Initobj => MachineOpKind.InitObj,
        M12Op.ConvR4 or M12Op.ConvR8 or M12Op.ConvRUn or M12Op.Ckfinite => MachineOpKind.Generic,   // float: X64Float
        _ => throw new NotSupportedException($"Lower unary {op}")
    };

    private static bool IsStoreInd(M12Op op) =>
        op is M12Op.StIndI1 or M12Op.StIndI2 or M12Op.StIndI4 or M12Op.StIndI8 or M12Op.StIndI or M12Op.StIndRef;

    private static bool IsSignedInd(M12Op op) =>
        op is M12Op.LdIndI1 or M12Op.LdIndI2 or M12Op.LdIndI4 or M12Op.LdIndI8;

    private static int ByteSizeForInd(M12Op op) => op switch
    {
        M12Op.LdIndI1 or M12Op.LdIndU1 or M12Op.StIndI1 => 1,
        M12Op.LdIndI2 or M12Op.LdIndU2 or M12Op.StIndI2 => 2,
        M12Op.LdIndI8 or M12Op.StIndI8 or M12Op.LdIndI or M12Op.StIndI or M12Op.LdIndRef or M12Op.StIndRef => 8,
        _ => 4
    };

    private static MachineOp M(
        MachineOpKind kind,
        TypeKind type,
        int offset,
        long imm = 0,
        int index = 0,
        int token = 0,
        int size = 0,
        bool signed = false)
        => new MachineOp
        {
            Kind = kind,
            Type = type,
            IlOffset = offset,
            Imm = imm,
            Index = index,
            Token = token,
            ByteSize = size,
            Signed = signed
        };
}
