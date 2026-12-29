using M12.AOT.CodeGen;
using M12.AOT.Intrinsics;

namespace M12.AOT.X64;

/// <summary>
/// The x64 instructions a `[Intrinsic(TargetArchitecture.X64, "name")]` method
/// stands for. In: rcx, rdx, r8 = arguments 1..3 (int arguments: the low half);
/// out: rax. They may change what a call may: rax, rcx, rdx, r8 - r11, flags.
/// rsp is the caller's, balanced at the end. No labels: the text is repeated
/// at every call. The method's signature must be exactly the one given here.
/// </summary>
internal static class X64Intrinsics
{
    static readonly Dictionary<string, InlineCode> Table = Build();

    public static InlineCode? Find(string name) => Table.GetValueOrDefault(name);

    static Dictionary<string, InlineCode> Build()
    {
        var t = new Dictionary<string, InlineCode>(StringComparer.Ordinal);
        const string V = "System.Void", B = "System.Byte", I = "System.Int32", L = "System.Int64";
        void Add(string name, string result, string args, params string[] lines) =>
            t.Add(name, new InlineCode(name, result + "(" + args + ")", lines));

        // ---- the CPU ----
        Add("hlt", V, "", "hlt");
        Add("cli", V, "", "cli");
        Add("sti", V, "", "sti");
        Add("nop", V, "", "nop");
        Add("pause", V, "", "pause");
        // one intrinsic: nothing may come between them (the sti shadow)
        Add("sti_hlt", V, "", "sti", "hlt");
        // 1 = interrupts were on (RFLAGS.IF, bit 9); they are off after it
        Add("save_flags_cli", I, "", "pushfq", "pop rax", "shr eax, 9", "and eax, 1", "cli");
        // sti when the argument is not 0 (the jump is over the one-byte sti)
        Add("restore_flags", V, I, "test ecx, ecx", "jz short $+3", "sti");
        Add("store_fence", V, "", "mfence", "lfence");
        Add("full_fence", V, "", "mfence");

        // ---- control registers, MSRs, counters ----
        Add("read_cr0", I, "", "mov rax, cr0");
        Add("read_cr2", L, "", "mov rax, cr2");
        Add("read_cr3", L, "", "mov rax, cr3");
        Add("write_cr3", V, L, "mov cr3, rcx");
        Add("read_cr4", L, "", "mov rax, cr4");
        // never returns: a kernel's entry, with what it expects in eax and rbx
        Add("jump", V, L + "," + I + "," + L, "mov rbx, r8", "mov eax, edx", "jmp rcx");
        Add("invlpg", V, L, "invlpg [rcx]");
        Add("read_rsp", L, "", "mov rax, rsp");
        Add("rdtsc", L, "", "rdtsc", "shl rdx, 32", "or rax, rdx");
        Add("rdmsr", L, I, "rdmsr", "shl rdx, 32", "mov eax, eax", "or rax, rdx");
        Add("wrmsr", V, I + "," + L, "mov rax, rdx", "shr rdx, 32", "wrmsr");
        // (leaf, subleaf, register: 0 eax, 1 ebx, 2 ecx, 3 edx); rbx kept
        Add("cpuid", I, I + "," + I + "," + I,
            "mov r9, rbx", "mov eax, ecx", "mov ecx, edx", "cpuid",
            "cmp r8d, 1", "cmove eax, ebx", "cmp r8d, 2", "cmove eax, ecx", "cmp r8d, 3", "cmove eax, edx",
            "mov rbx, r9");
        // 0 = the CPU had no value ready
        Add("rdrand", L, "", "xor ecx, ecx", "rdrand rax", "cmovnc rax, rcx");
        Add("rdseed", L, "", "xor ecx, ecx", "rdseed rax", "cmovnc rax, rcx");

        // ---- the per-CPU area (GS) ----
        Add("gs_read32", I, I, "mov eax, [gs:rcx]");
        Add("gs_read64", L, I, "mov rax, [gs:rcx]");
        Add("gs_write32", V, I + "," + I, "mov [gs:rcx], edx");
        Add("gs_write64", V, I + "," + L, "mov [gs:rcx], rdx");

        // ---- ports: (port), (port, value) ----
        Add("in8", B, I, "mov edx, ecx", "in al, dx", "movzx eax, al");
        Add("in16", I, I, "mov edx, ecx", "in ax, dx", "movzx eax, ax");
        Add("in32", I, I, "mov edx, ecx", "in eax, dx");
        Add("out8", V, I + "," + I, "mov eax, edx", "mov edx, ecx", "out dx, al");
        Add("out16", V, I + "," + I, "mov eax, edx", "mov edx, ecx", "out dx, ax");
        Add("out32", V, I + "," + I, "mov eax, edx", "mov edx, ecx", "out dx, eax");

        // ---- memory: (address), (address, value) ----
        Add("load32", I, L, "mov eax, [rcx]");
        Add("load64", L, L, "mov rax, [rcx]");
        Add("store8", V, L + "," + I, "mov [rcx], dl");
        Add("store16", V, L + "," + I, "mov [rcx], dx");
        Add("store32", V, L + "," + I, "mov [rcx], edx");
        Add("store64", V, L + "," + L, "mov [rcx], rdx");

        // ---- blocks: (to, from or value, count of units); rdi and rsi kept ----
        foreach (string unit in new[] { "b", "q" })
            Add("rep_movs" + unit, V, L + "," + L + "," + L,
                "mov r9, rdi", "mov r10, rsi", "cld", "mov rdi, rcx", "mov rsi, rdx", "mov rcx, r8", "rep movs" + unit, "mov rsi, r10", "mov rdi, r9");
        foreach (var (unit, T) in new[] { ("b", I), ("d", I), ("q", L) })
            Add("rep_stos" + unit, V, L + "," + T + "," + L,
                "mov r9, rdi", "cld", "mov rdi, rcx", "mov rax, rdx", "mov rcx, r8", "rep stos" + unit, "mov rdi, r9");
        // (address, value, count > 0): 1 = every dword is the value
        Add("repe_scasd", I, L + "," + I + "," + L,
            "mov r9, rdi", "cld", "mov rdi, rcx", "mov eax, edx", "mov rcx, r8", "repe scasd", "sete al", "movzx eax, al", "mov rdi, r9");

        // ---- atomics: cmpxchg (address, value, comparand) and xchg give the
        // old value (8 / 16 bits: in the low part), add (address, value) the new one ----
        foreach (var (n, a, d) in new[] { ("8", "al", "dl"), ("16", "ax", "dx") })
        {
            Add("cmpxchg" + n, I, L + "," + I + "," + I, "mov eax, r8d", $"lock cmpxchg [rcx], {d}");
            Add("xchg" + n, I, L + "," + I, $"movzx eax, {d}", $"xchg [rcx], {a}");
        }
        foreach (var (n, T, a, c, d) in new[] { ("32", I, "eax", "r8d", "edx"), ("64", L, "rax", "r8", "rdx") })
        {
            Add("cmpxchg" + n, T, L + "," + T + "," + T, $"mov {a}, {c}", $"lock cmpxchg [rcx], {d}");
            Add("xchg" + n, T, L + "," + T, $"mov {a}, {d}", $"xchg [rcx], {a}");
            Add("add" + n, T, L + "," + T, $"mov {a}, {d}", $"lock xadd [rcx], {a}", $"add {a}, {d}");
        }
        return t;
    }
}
