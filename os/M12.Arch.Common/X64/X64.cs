using M12.Compiler.Core;

namespace M12.Arch.Common;

/// <summary>
/// The x64 instructions, for the kernel, the programs and the EFI loader alike: the compiler
/// puts the instructions in place of each call (compiler/M12.AOT/Arch/X64/CodeGen/X64Intrinsics.cs;
/// docs/CompilerArchitecture.md 1.3). Only `extern` methods here, no logic. Call them
/// directly: a method that only forwards to one costs a real call, the compiler inlines none.
/// The compiler merges this assembly into each unit that references it, so nothing of the
/// kernel belongs here. A program that runs a privileged one (Hlt, ReadCR3, InB, ...) gets the CPU's fault.
/// </summary>
public static class X64
{
    // the CPU
    [Intrinsic(TargetArchitecture.X64, "hlt")]
    public static extern void Hlt();

    [Intrinsic(TargetArchitecture.X64, "sti")]
    public static extern void Sti();

    [Intrinsic(TargetArchitecture.X64, "cli")]
    public static extern void Cli();

    [Intrinsic(TargetArchitecture.X64, "nop")]
    public static extern void Nop();

    /// <summary>Goes to the code at entry with eax and rbx as given; never returns.</summary>
    [Intrinsic(TargetArchitecture.X64, "jump")]
    public static extern void Jump(long entry, int eax, long rbx);

    /// <summary>The spin-wait hint: a spinlock's waiting loop.</summary>
    [Intrinsic(TargetArchitecture.X64, "pause")]
    public static extern void Pause();

    /// <summary>sti; hlt back to back: an interrupt that arrives after the sti still wakes the hlt
    /// (the sti shadow) - an idle loop that checked for work with interrupts off cannot miss
    /// the IPI that posts more.</summary>
    [Intrinsic(TargetArchitecture.X64, "sti_hlt")]
    public static extern void StiHlt();

    /// <summary>Interrupts off; 1 if they were on. Pair with RestoreFlags(that value), never a blind
    /// Cli + Sti: nesting never turns interrupts on again that a caller had turned off.</summary>
    [Intrinsic(TargetArchitecture.X64, "save_flags_cli")]
    public static extern int SaveFlagsAndCli();

    /// <summary>sti if wasEnabled is not 0.</summary>
    [Intrinsic(TargetArchitecture.X64, "restore_flags")]
    public static extern void RestoreFlags(int wasEnabled);

    /// <summary>Stores before it are visible to every CPU before what follows runs (mfence; lfence):
    /// a WRMSR to an x2APIC register is not serializing, an IPI could overtake its data.</summary>
    [Intrinsic(TargetArchitecture.X64, "store_fence")]
    public static extern void StoreFence();

    /// <summary>mfence: every earlier load and store is seen before any later one.</summary>
    [Intrinsic(TargetArchitecture.X64, "full_fence")]
    public static extern void FullFence();

    // control registers, MSRs, counters
    /// <summary>The low 32 bits (WP = bit 16).</summary>
    [Intrinsic(TargetArchitecture.X64, "read_cr0")]
    public static extern int ReadCR0();

    [Intrinsic(TargetArchitecture.X64, "read_cr2")]
    public static extern long ReadCR2();

    [Intrinsic(TargetArchitecture.X64, "read_cr3")]
    public static extern long ReadCR3();

    [Intrinsic(TargetArchitecture.X64, "write_cr3")]
    public static extern void WriteCR3(long value);

    [Intrinsic(TargetArchitecture.X64, "read_cr4")]
    public static extern long ReadCR4();

    [Intrinsic(TargetArchitecture.X64, "read_rsp")]
    public static extern long ReadRSP();

    [Intrinsic(TargetArchitecture.X64, "rdtsc")]
    public static extern long ReadTsc();

    [Intrinsic(TargetArchitecture.X64, "rdmsr")]
    public static extern long ReadMsr(int msr);

    [Intrinsic(TargetArchitecture.X64, "wrmsr")]
    public static extern void WriteMsr(int msr, long value);

    /// <summary>Register reg (0 eax, 1 ebx, 2 ecx, 3 edx) of CPUID(leaf, subleaf).</summary>
    [Intrinsic(TargetArchitecture.X64, "cpuid")]
    public static extern int Cpuid(int leaf, int subleaf, int reg);

    /// <summary>A random value, or 0: none was ready. Only on a CPU that has it (CPUID 1, ECX[30]).</summary>
    [Intrinsic(TargetArchitecture.X64, "rdrand")]
    public static extern long RdRand();

    /// <summary>As RdRand (CPUID 7, EBX[18]).</summary>
    [Intrinsic(TargetArchitecture.X64, "rdseed")]
    public static extern long RdSeed();

    /// <summary>Drops this CPU's translation of the page at the virtual address.</summary>
    [Intrinsic(TargetArchitecture.X64, "invlpg")]
    public static extern void Invlpg(long addr);

    // through GS: in the kernel this CPU's area, off = PCPU_*
    [Intrinsic(TargetArchitecture.X64, "gs_read32")]
    public static extern int GsRead32(int off);

    [Intrinsic(TargetArchitecture.X64, "gs_write32")]
    public static extern void GsWrite32(int off, int value);

    [Intrinsic(TargetArchitecture.X64, "gs_read64")]
    public static extern long GsRead64(int off);

    [Intrinsic(TargetArchitecture.X64, "gs_write64")]
    public static extern void GsWrite64(int off, long value);

    // ports
    [Intrinsic(TargetArchitecture.X64, "in8")]
    public static extern byte InB(int port);

    [Intrinsic(TargetArchitecture.X64, "out8")]
    public static extern void OutB(int port, int value);

    [Intrinsic(TargetArchitecture.X64, "in16")]
    public static extern int InW(int port);

    [Intrinsic(TargetArchitecture.X64, "out16")]
    public static extern void OutW(int port, int value);

    [Intrinsic(TargetArchitecture.X64, "in32")]
    public static extern int InL(int port);

    [Intrinsic(TargetArchitecture.X64, "out32")]
    public static extern void OutL(int port, int value);

    // atomics, each a full barrier: CompareExchange and Exchange give the value that
    // was there (8 / 16 bits: in the low part, the caller narrows it), Add the new one
    [Intrinsic(TargetArchitecture.X64, "cmpxchg8")]
    public static extern int CompareExchange8(long addr, int value, int comparand);

    [Intrinsic(TargetArchitecture.X64, "cmpxchg16")]
    public static extern int CompareExchange16(long addr, int value, int comparand);

    [Intrinsic(TargetArchitecture.X64, "cmpxchg32")]
    public static extern int CompareExchange32(long addr, int value, int comparand);

    [Intrinsic(TargetArchitecture.X64, "cmpxchg64")]
    public static extern long CompareExchange64(long addr, long value, long comparand);

    [Intrinsic(TargetArchitecture.X64, "xchg8")]
    public static extern int Exchange8(long addr, int value);

    [Intrinsic(TargetArchitecture.X64, "xchg16")]
    public static extern int Exchange16(long addr, int value);

    [Intrinsic(TargetArchitecture.X64, "xchg32")]
    public static extern int Exchange32(long addr, int value);

    [Intrinsic(TargetArchitecture.X64, "xchg64")]
    public static extern long Exchange64(long addr, long value);

    [Intrinsic(TargetArchitecture.X64, "add32")]
    public static extern int Add32(long addr, int value);

    [Intrinsic(TargetArchitecture.X64, "add64")]
    public static extern long Add64(long addr, long value);

    // blocks (not overlapping); count in units of the instruction
    [Intrinsic(TargetArchitecture.X64, "rep_movsb")]
    public static extern void RepMovsb(long dst, long src, long count);

    [Intrinsic(TargetArchitecture.X64, "rep_movsq")]
    public static extern void RepMovsq(long dst, long src, long count);

    [Intrinsic(TargetArchitecture.X64, "rep_stosb")]
    public static extern void RepStosb(long dst, int value, long count);

    [Intrinsic(TargetArchitecture.X64, "rep_stosd")]
    public static extern void RepStosd(long dst, int value, long count);

    [Intrinsic(TargetArchitecture.X64, "rep_stosq")]
    public static extern void RepStosq(long dst, long value, long count);

    /// <summary>1 if every one of the count (at least 1) dwords at addr is value.</summary>
    [Intrinsic(TargetArchitecture.X64, "repe_scasd")]
    public static extern int RepeScasd(long addr, int value, long count);
}
