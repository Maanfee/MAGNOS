using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// Per-CPU state (docs/EN/SmpPlan.md): one frame per CPU, the layout of
/// abi/PerCpu.inc (PCPU_*), so the entry stubs and C# read the same words.
/// Identity-mapped and below 2 GB: Area gives a 32-bit address. A CPU finds its own area through GS.base (set when it
/// starts running kernel code - SMP.cs); other code reaches any CPU's by
/// index (Area). The state word changes only with a compare-exchange
/// (CompareExchangeState): the BSP and an AP may both move it.
/// </summary>
public static class CpuArea
{
    private static int[] area;               // [cpu] its frame's address, 0 = none

    /// <summary>Areas for count CPUs (0 = the BSP): zeroed frames, each
    /// with its index, APIC ID and state Discovered. 0 = done, -1 = no
    /// memory (or a frame above 2 GB).</summary>
    public static int Allocate(int count)
    {
        area = new int[count];
        int i = 0;
        while (i < count)
        {
            long f = Memory.AllocFrame();
            if (f == 0 || f >= 0x7FFFF000L)
                return -1;
            Memory.ZeroPage(f);
            area[i] = (int)f;
            Memory.WriteU64(f + M12.Abi.PerCpu.PCPU_SELF, f);
            Memory.WriteU32(f + M12.Abi.PerCpu.PCPU_INDEX, i);
            Memory.WriteU32(f + M12.Abi.PerCpu.PCPU_CURRENT, -1);
            Memory.WriteU32(f + M12.Abi.PerCpu.PCPU_STATE, M12.Abi.PerCpu.CPU_DISCOVERED);
            i = i + 1;
        }
        return 0;
    }

    public static int Count()
    {
        if (area == null)
            return 0;
        return area.Length;
    }

    /// <summary>CPU cpu's area, 0 if there is none.</summary>
    public static int Area(int cpu)
    {
        if (area == null || cpu < 0 || cpu >= area.Length)
            return 0;
        return area[cpu];
    }

    public static int Get(int cpu, int off)
    {
        int a = Area(cpu);
        if (a == 0)
            return -1;
        return Memory.ReadU32(a + off);
    }

    public static void Set(int cpu, int off, int value)
    {
        int a = Area(cpu);
        if (a != 0)
            Memory.WriteU32(a + off, value);
    }

    public static long Get64(int cpu, int off)
    {
        int a = Area(cpu);
        if (a == 0)
            return 0;
        return Memory.ReadU64(a + off);
    }

    public static void Set64(int cpu, int off, long value)
    {
        int a = Area(cpu);
        if (a != 0)
            Memory.WriteU64(a + off, value);
    }

    public static int State(int cpu)
    {
        return Get(cpu, M12.Abi.PerCpu.PCPU_STATE);
    }

    /// <summary>from -> to, atomically: 1 if the state was from (now to),
    /// 0 if another CPU had moved it.</summary>
    public static int CompareExchangeState(int cpu, int from, int to)
    {
        int a = Area(cpu);
        if (a == 0)
            return 0;
        if (X64.CompareExchange32(a + M12.Abi.PerCpu.PCPU_STATE, to, from) == from)
            return 1;
        return 0;
    }
}
