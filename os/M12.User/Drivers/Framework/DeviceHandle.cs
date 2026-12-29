namespace M12.User;

/// <summary>DMA memory of a device (DeviceHandle.AllocDma): zeroed, contiguous.</summary>
public readonly struct DmaBuffer
{
    /// <summary>Ours: what the driver reads and writes. 0: there is none.</summary>
    public readonly nint Address;

    /// <summary>The device's: what goes into its registers, rings and tables. Never
    /// computed from Address, and not to be taken for a physical address (an IOMMU
    /// gives the device addresses of its own).</summary>
    public readonly long Bus;

    public DmaBuffer(nint address, long bus)
    {
        Address = address;
        Bus = bus;
    }
}

/// <summary>
/// A PCI device this process drives, and what the kernel granted of it
/// (SYS_DEV, Core/PCI.cs; docs/DriverFramework.md section 8): its registers, DMA
/// memory, bus mastering, messages. Every driver starts in the same order:
///
///   Open       listed, and this process's
///   MapBar     the registers; the device answers there, and may not master the bus
///   ...        the driver stops the device's engines: one that a firmware or a
///              driver that died left running writes into memory that is no longer
///              its own as soon as it may. Only the driver knows how to stop them
///   AllocDma   zeroed memory the device can reach
///   EnableDma  bus mastering; refused before MapBar, for the reason above
///   BindMessage
///
/// What fails says so on the console, in one form for every driver ("nvme: ..."),
/// and returns null, 0 or false. Nothing is undone then: the device stays this
/// process's until it exits, and the kernel stops it before anybody else gets it.
/// </summary>
public sealed class DeviceHandle
{
    private const int CommandMemory = 2, CommandMaster = 4;      // the PCI command register's bits
    private const int InfoOwner = 2, InfoSizeLow = 6, InfoSizeHigh = 7;                       // DEV_INFO
    private const int InfoMessageKind = 23, InfoMessageVector = 25, InfoMessageCpu = 26;

    /// <summary>Its number in SYS_DEV (Dev.Info).</summary>
    public readonly int Id;

    private readonly string who;             // the console lines' prefix
    private int command;                     // the command bits in force

    private DeviceHandle(int id, string who)
    {
        Id = id;
        this.who = who;
    }

    /// <summary>The first device of a class (PCI_CLASS_*), listed and taken: how a boot
    /// driver, which is up before the PCI manager, finds its controller. null: there
    /// is none, or it cannot be had.</summary>
    public static DeviceHandle? OpenClass(int cls, string who)
    {
        int bdf = Dev.FindFunction(cls, who);
        if (bdf < 0)
        {
            Console.Write(who);
            Console.WriteLine(": no controller");
            return null;
        }
        return Open(bdf, who);
    }

    /// <summary>The device at a bus/device/function (Dev.FindFunctionAfter), listed and taken.</summary>
    public static DeviceHandle? Open(int bdf, string who)
    {
        int d = Dev.Call(M12.Abi.SyscallABI.DEV_ADD, bdf, 0, 0, 0);
        if (d < 0)
        {
            Failed(who, "listing the device", Sys.Errno());
            return null;
        }
        return Take(d, who);
    }

    /// <summary>A listed device, taken unless it is this process's already.</summary>
    public static DeviceHandle? Take(int id, string who)
    {
        int me = Sys.GetPid();
        if (Dev.Info(id, InfoOwner, 0) != me && Dev.Call(M12.Abi.SyscallABI.DEV_ASSIGN, id, me, 0, 0) != 0)
        {
            Failed(who, "taking the device", Sys.Errno());
            return null;
        }
        return new DeviceHandle(id, who);
    }

    /// <summary>1 iff it is still this process's.</summary>
    public int IsOurs()
    {
        return Dev.Info(Id, InfoOwner, 0) == Sys.GetPid() ? 1 : 0;
    }

    /// <summary>The registers behind BAR i, uncached, and the device answering there
    /// (memory decoding, read back). The same address each time. 0: failed.</summary>
    public nint MapBar(int i)
    {
        nint at = Dev.Addr(M12.Abi.SyscallABI.DEV_MAP_BAR, Id, i, 0, 0);
        if (at <= 0)
        {
            Failed(who, "mapping its registers", Sys.Errno());
            return 0;
        }
        return Enable(CommandMemory, "memory decoding") ? at : 0;
    }

    public long BarSize(int i)
    {
        return ((long)Dev.Info(Id, InfoSizeHigh, i) << 32) | (uint)Dev.Info(Id, InfoSizeLow, i);
    }

    /// <summary>DMA memory, aligned to `align` (a power of two, at least a page), which it
    /// keeps on both sides. Address 0: failed.</summary>
    public DmaBuffer AllocDma(int bytes, int align)
    {
        nint at = Dev.Addr(M12.Abi.SyscallABI.DEV_DMA_ALLOC, bytes, align, 0, 0);
        if (at <= 0)
        {
            Failed(who, "allocating DMA memory", Sys.Errno());
            return new DmaBuffer(0, 0);
        }
        return new DmaBuffer(at, Dev.LastPhys());
    }

    /// <summary>The device may read and write memory from now on, and send messages (bus
    /// mastering, read back). false: failed, or no MapBar before it - then nobody can
    /// have stopped its engines.</summary>
    public bool EnableDma()
    {
        if ((command & CommandMemory) == 0)
        {
            Console.Write(who);
            Console.WriteLine(": DMA is not enabled before the device's registers are mapped");
            return false;
        }
        return Enable(CommandMaster, "bus mastering");
    }

    /// <summary>Message `index` (MSI-X; MSI has only 0) as a notification bit of this
    /// process. 0: the device has none for us - it is polled, no line is ever used.</summary>
    public int BindMessage(int index)
    {
        int bit = Dev.MsiBind(Id, index);
        return bit > 0 ? bit : 0;
    }

    /// <summary>For the driver's own console line: "MSI-X vector 72 on CPU 1", and its end.</summary>
    public void WriteMessage()
    {
        Console.Write(Dev.Info(Id, InfoMessageKind, 0) == 2 ? "MSI-X vector " : "MSI vector ");
        Console.Write(Dev.Info(Id, InfoMessageVector, 0));
        Console.Write(" on CPU ");
        Console.WriteLine(Dev.Info(Id, InfoMessageCpu, 0));
    }

    // these command bits too, and the device has taken all of them
    private bool Enable(int bits, string what)
    {
        int want = command | bits;
        int got = Dev.Call(M12.Abi.SyscallABI.DEV_COMMAND, Id, want, 0, 0);
        if (got < 0)
        {
            Failed(who, what, Sys.Errno());
            return false;
        }
        if ((got & want) != want)
        {
            Console.Write(who);
            Console.Write(": the device does not take ");
            Console.Write(what);
            Console.Write(", command=");
            Console.WriteLine(got);
            return false;
        }
        command = want;
        return true;
    }

    private static void Failed(string who, string what, int errno)
    {
        Console.Write(who);
        Console.Write(": ");
        Console.Write(what);
        Console.Write(" failed, errno=");
        Console.WriteLine(errno);
    }
}
