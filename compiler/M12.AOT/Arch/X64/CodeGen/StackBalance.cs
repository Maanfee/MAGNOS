using M12.AOT.CodeGen;
using M12.AOT.IL;
using M12.AOT.IR;

namespace M12.AOT.X64;

/// <summary>
/// Stack-balance verifier for the GENERATED code (not the IL - the IL is
/// already checked by Verifier.VerifyStack).
///
/// This backend keeps every IL evaluation-stack value on the real machine
/// stack, so at every IL instruction boundary rsp must be exactly
///     frame base - 8 * (IL stack depth) - 8 * (finally nesting)
/// (a finally handler is entered with `call`, so its body runs one return
/// address deeper; endfinally is that call's `ret`). The Verifier records
/// the IL depth before and after every instruction (entryDepths /
/// exitDepths); this pass re-reads the NASM text emitted for each
/// instruction, simulates rsp through it, and compares:
///   - stack before: rsp at the start of the instruction's code
///   - stack after:  rsp at its end (the net push/pop of the code must equal
///                   the IL pops/pushes - e.g. a call drops its whole
///                   argument area and pushes the result)
///   - ret:          IL depth 0 (void) or 1 (the value), then
///                   `mov rsp, rbp` / `pop rbp` / `ret` - RSP restored
///   - throw:        pops exactly the exception object, then leaves
///   - leave:        IL depth 0 (ECMA empties the stack; codegen only calls
///                   the finally blocks - net 0 - and jumps)
///   - endfinally:   IL depth 0, only the return address of the finally call
///                   left, so its `ret` returns to the caller of the finally
///   - catch entry:  the unwinder resets rsp to the try block's entry value;
///                   that plus the pushed exception object must equal the
///                   handler's IL depth 1
/// and at every block start: a fall-through from the previous block arrives
/// with the same rsp the block expects.
/// The rsp-changing instructions this backend emits are a closed set - push,
/// pop, sub/add rsp, imm, mov rsp, rbp, ret (a call is net 0 for the
/// caller), and around an unmanaged call `mov rbx, rsp` / `and rsp, -16` ...
/// `mov rsp, rbx` (back to the same rsp); anything else touching rsp is reported as unknown.
/// A violation is a compile error for the method (never silently emitted).
/// Instructions with code but no recorded IL depth (unreachable) are skipped.
/// </summary>
public sealed partial class X64CodeGenerator
{
    private sealed class EmittedBlock
    {
        public EmittedBlock(BasicBlock block, string preamble)
        {
            Block = block;
            Preamble = preamble;
        }
        public BasicBlock Block { get; }
        public string Preamble { get; }
        public List<(IRNode Node, string Text)> Nodes { get; } = new();
    }

    private readonly Dictionary<int, int>? _ilEntryDepths;
    private readonly Dictionary<int, int>? _ilExitDepths;

    // ---- struct return >8 bytes (hidden buffer, last argument) ----
    private readonly int _structReturnSize;
    private readonly Func<int, int> _resolveCallReturnSize;
    private readonly Dictionary<IRNode, int> _retBufOffset = new();   // call site (or struct newobj / ldobj) -> rbp offset of its frame temp
    private int _retBufBytes;

    /// <summary>Before the prologue: one buffer per call site that returns
    /// a struct >8 bytes, in this frame below the locals and the copies of
    /// struct parameters. Each call site has its own, so two results alive
    /// at once (F(Make(a), Make(b))) never share storage; a call site run
    /// again (a loop) reuses its buffer only after its previous value was
    /// consumed - copied by stloc/stfld/stelem or by the callee's prologue.</summary>
    private void ReserveReturnBuffers()
    {
        int off = 8 * _argCount + _localsTotalBytes;
        for (int i = 0; i < _argCount && i < _argStructCopyBytes.Length; i++)
            off = off + ((_argStructCopyBytes[i] + 7) & ~7);
        int start = off;
        off = ReserveStructSnapshots(off);
        foreach (var block in _blocks)
            foreach (var node in _emission[block])
            {
                if (node is IROp { Op: M12Op.LdObj } lo && !_retBufOffset.ContainsKey(lo) && TypeInfo(lo.Token) is { IsValueType: true, Size: > 8 } lt)
                {
                    // ldobj of a struct: the value is copied out at once (its
                    // source may change before the value is consumed)
                    off = off + ((lt.Size + 7) & ~7);
                    _retBufOffset[lo] = off;
                    continue;
                }
                if (node is IRCall { Op: M12Op.NewObj } vnew && CtorIsValueType?.Invoke(vnew.Token) == true && !_retBufOffset.ContainsKey(vnew))
                {
                    // a struct constructed by newobj lives in a frame temp of its own
                    off = off + ((_resolveNewObj(vnew.Token).Size + 7) & ~7);
                    _retBufOffset[vnew] = off;
                    continue;
                }
                if (node is not IRCall call || call.Op == M12Op.NewObj)
                    continue;
                int size = _resolveCallReturnSize(call.Token);
                if (StackSlot.Fits(size) || _retBufOffset.ContainsKey(call))
                    continue;
                off = off + ((size + 7) & ~7);
                _retBufOffset[call] = off;
            }
        _retBufBytes = off - start;
    }

    // ---- totals over the whole compilation (MethodCompiler.Report prints them) ----
    public static int StackMethods;
    public static int StackInstructions;
    public static int StackCalls;
    public static int StackNewObjs;
    public static int StackRets;
    public static int StackThrows;
    public static int StackLeaves;
    public static int StackEndFinallys;
    public static int StackCatchEntries;

    /// <summary>The totals as MethodCompiler's report line
    /// (X64Backend.TakeUnitReport), then ResetStackTotals.</summary>
    public static string TakeStackReport()
    {
        string report = $"Stack balance (generated code vs IL, Arch/X64/CodeGen/StackBalance.cs): {StackMethods} method(s), {StackInstructions} instruction boundaries checked - call {StackCalls}, newobj {StackNewObjs}, ret {StackRets} (rsp restored), throw {StackThrows}, leave {StackLeaves}, endfinally {StackEndFinallys}, catch entry {StackCatchEntries}; a mismatch is a hard failure of that method";
        ResetStackTotals();
        return report;
    }

    /// <summary>Per compilation unit (kernel / user DLL).</summary>
    public static void ResetStackTotals()
    {
        StackMethods = 0;
        StackInstructions = 0;
        StackCalls = 0;
        StackNewObjs = 0;
        StackRets = 0;
        StackThrows = 0;
        StackLeaves = 0;
        StackEndFinallys = 0;
        StackCatchEntries = 0;
    }

    private string? StackKind(IRNode node) => node switch
    {
        IRCall { Op: M12Op.NewObj } => "newobj",
        IRCall => "call",
        IRReturn => "ret",
        IRThrow => "throw",
        IRBranch { Op: M12Op.Leave } => "leave",
        IRMarker { Op: M12Op.EndFinally } => "endfinally",
        _ => null,
    };

    /// <summary>`; [stack] call: before 3, after 2` in front of every
    /// call / newobj / ret / throw / leave / endfinally (IL depths).</summary>
    private void EmitStackAnnotation(IRNode node)
    {
        string? kind = StackKind(node);
        if (kind == null || _ilEntryDepths == null || _ilExitDepths == null)
            return;
        if (!_ilEntryDepths.TryGetValue(node.Offset, out int before))
            return;
        string after = _ilExitDepths.TryGetValue(node.Offset, out int a) ? a.ToString() : "-";
        if (node is IRReturn || node is IRThrow || node is IRMarker || node is IRBranch)
            after = node switch
            {
                IRReturn => "0 (rsp restored)",
                IRThrow => "- (unwinds)",
                IRBranch => "0 (stack emptied)",
                _ => "0 (ret to the finally's caller)",
            };
        _sb.AppendLine($"    ; [stack] {kind}: before {before}, after {after}");
    }

    private int FinallyNesting(int offset)
    {
        int n = 0;
        foreach (var eh in _ehRegions)
            if (eh.IsFinallyLike && eh.HandlerStart <= offset && offset < eh.HandlerEnd)
                n = n + 1;
        return n;
    }

    private void StackFail(int offset, string what)
    {
        throw new NotSupportedException(
            $"Stack balance: IL_{offset:X4}: {what}. The generated code would leave rsp out of step " +
            "with the IL evaluation stack (see Arch/X64/CodeGen/StackBalance.cs).");
    }

    /// <summary>Net bytes pushed by `text` (positive = rsp went down).
    /// Sets restored when it contains the epilogue `mov rsp, rbp`.</summary>
    private int RspDelta(string text, int offset, out bool restored, out bool rets)
    {
        restored = false;
        rets = false;
        int d = 0;
        int? kept = null;        // rsp as `mov rbx, rsp` kept it
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim();
            int semi = line.IndexOf(';');
            if (semi >= 0)
                line = line.Substring(0, semi).Trim();
            if (line.Length == 0 || line.EndsWith(':'))
                continue;
            if (line.StartsWith("push ") || line == "pushfq")
                d = d + 8;
            else if (line.StartsWith("pop "))
                d = d - 8;
            else if (line == "sub rsp, rcx")
                d = d + 0;   // localloc: the carved block becomes part of the frame (dynamic size)
            else if (line.StartsWith("sub rsp, "))
                d = d + int.Parse(line.Substring(9));
            else if (line.StartsWith("add rsp, "))
                d = d - int.Parse(line.Substring(9));
            else if (line == "mov rbx, rsp")
                kept = d;
            else if (line == "and rsp, -16" && kept != null)
                d = d + 0;   // by how much is not known: `mov rsp, rbx` undoes it
            else if (line == "mov rsp, rbx" && kept != null)
                d = kept.Value;
            else if (line == "mov rsp, rbp")
                restored = true;
            else if (line == "ret")
                rets = true;
            else if (line.Contains("rsp,") && !line.Contains("[rsp") && !line.StartsWith("mov [") && !line.StartsWith("cmp"))
                StackFail(offset, $"unknown rsp-changing instruction `{line}`");
        }
        return d;
    }

    private void VerifyStackBalance(List<EmittedBlock> blocks)
    {
        if (_ilEntryDepths == null || _ilExitDepths == null)
            return;
        StackMethods = StackMethods + 1;

        int? fallIn = null;          // rsp (bytes below frame) falling through into the next block
        foreach (var eb in blocks)
        {
            int start = eb.Block.Start;
            if (!_ilEntryDepths.TryGetValue(start, out int entryDepth))
            {
                fallIn = null;       // unreachable block
                continue;
            }
            int nest = 8 * FinallyNesting(start);
            int expected = 8 * entryDepth + nest;

            // catch handler: the unwinder resets rsp to the value saved at the
            // try's entry, then the preamble pushes the exception object
            var catchEh = _ehRegions.FirstOrDefault(e => e.Kind == EhKind.Catch && (e.HandlerStart == start || e.FilterStart == start));
            int md;
            if (catchEh != null)
            {
                StackCatchEntries = StackCatchEntries + 1;
                int tryDepth = _ilEntryDepths.TryGetValue(catchEh.TryStart, out int td) ? td : 0;
                md = 8 * tryDepth + 8 * FinallyNesting(catchEh.TryStart);
            }
            else
            {
                md = expected;
                if (fallIn.HasValue && fallIn.Value != expected)
                    StackFail(start, $"falls through with rsp {fallIn.Value} bytes below the frame, but the block expects {expected}");
            }
            md = md + RspDelta(eb.Preamble, start, out _, out _);
            if (md != expected)
                StackFail(start, $"block entry: rsp {md} bytes below the frame, expected {expected} (IL depth {entryDepth})");

            bool terminated = false;
            int i = 0;
            while (i < eb.Nodes.Count)
            {
                // one IL instruction = consecutive nodes with the same offset
                // (optimizer passes keep the offset of what they replace)
                int off = eb.Nodes[i].Node.Offset;
                int j = i;
                int delta = 0;
                bool restored = false, rets = false;
                IRNode? key = null;
                while (j < eb.Nodes.Count && eb.Nodes[j].Node.Offset == off)
                {
                    delta = delta + RspDelta(eb.Nodes[j].Text, off, out bool r1, out bool r2);
                    restored = restored || r1;
                    rets = rets || r2;
                    if (key == null && StackKind(eb.Nodes[j].Node) != null)
                        key = eb.Nodes[j].Node;
                    j = j + 1;
                }

                bool known = _ilEntryDepths.TryGetValue(off, out int before) & _ilExitDepths.TryGetValue(off, out int after);
                if (known)
                {
                    StackInstructions = StackInstructions + 1;
                    if (md != 8 * before + nest)
                        StackFail(off, $"stack before: rsp {md} bytes below the frame, IL depth {before} needs {8 * before + nest} bytes");
                }

                if (key is IRReturn)
                {
                    StackRets = StackRets + 1;
                    int want = _returnsVoid ? 0 : 1;
                    if (known && before != want)
                        StackFail(off, $"ret with IL depth {before}, expected {want}");
                    if (!restored || !rets)
                        StackFail(off, "ret without `mov rsp, rbp` ... `ret` - RSP not restored");
                    terminated = true;
                }
                else if (key is IRThrow { Rethrow: true })
                {
                    StackThrows = StackThrows + 1;
                    if (delta != 0)
                        StackFail(off, $"rethrow moves rsp by {delta} bytes, expected 0 (it takes no operand)");
                    terminated = true;
                }
                else if (key is IRThrow)
                {
                    StackThrows = StackThrows + 1;
                    if (delta != -8)
                        StackFail(off, $"throw pops {-delta} bytes, expected exactly the exception object (8)");
                    terminated = true;
                }
                else if (key is IRBranch { Op: M12Op.Leave })
                {
                    StackLeaves = StackLeaves + 1;
                    if (known && before != 0)
                        StackFail(off, $"leave with IL depth {before}: codegen does not empty the machine stack");
                    if (delta != 0)
                        StackFail(off, $"leave changes rsp by {delta}");
                    terminated = true;
                }
                else if (key is IRMarker { Op: M12Op.EndFinally })
                {
                    StackEndFinallys = StackEndFinallys + 1;
                    if (md != nest || nest == 0)
                        StackFail(off, $"endfinally with rsp {md} bytes below the frame: only the finally call's return address ({nest}) may be left");
                    terminated = true;
                }
                else
                {
                    if (key is IRCall { Op: M12Op.NewObj })
                        StackNewObjs = StackNewObjs + 1;
                    else if (key is IRCall)
                        StackCalls = StackCalls + 1;
                    md = md + delta;
                    if (known && md != 8 * after + nest)
                        StackFail(off, $"stack after: rsp {md} bytes below the frame, IL depth {after} needs {8 * after + nest} bytes");
                    terminated = eb.Nodes[j - 1].Node is IRBranch { Op: M12Op.Br } or IROp { Op: M12Op.EndFilter };   // switch falls through when out of range
                }
                i = j;
            }
            fallIn = terminated ? null : md;
        }
    }
}
