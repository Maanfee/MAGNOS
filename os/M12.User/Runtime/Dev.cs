namespace M12.User;

/// <summary>
/// SYS_DEV (kernel Core/PCI.cs, docs/EN/Devices.md): PCI devices for
/// user-space drivers - the PCI manager's config access and listing, a
/// driver's grants (BAR mapping, command bits, IRQ, DMA memory).
/// </summary>
public static unsafe class Dev
{
    private static nint blk;                 // int[8]: the parameter block

    public static int Call(int op, int a, int b, int c, int d)
    {
        Fill(a, b, c, d);
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_DEV, op, blk, 0);
    }

    /// <summary>A call that answers with an address - DEV_MAP_BAR, DEV_DMA_ALLOC:
    /// whole (device windows are in the high window, where
    /// Call's int cut them), or -1.</summary>
    public static nint Addr(int op, int a, int b, int c, int d)
    {
        Fill(a, b, c, d);
        return (nint)Sys.RawSyscallWideL(M12.Abi.SyscallABI.SYS_DEV, op, blk, 0);
    }

    /// <summary>DEV_DMA_FREE of the buffer at va (DEV_DMA_ALLOC's address): its
    /// low and high halves.</summary>
    public static int DmaFree(nint va)
    {
        return Call(M12.Abi.SyscallABI.DEV_DMA_FREE, (int)va, (int)((long)va >> 32), 0, 0);
    }

    private static void Fill(int a, int b, int c, int d)
    {
        if (blk == 0)
            blk = Heap.Alloc(32);
        int* p = (int*)blk;
        p[0] = a;
        p[1] = b;
        p[2] = c;
        p[3] = d;
        p[6] = 0;
        p[7] = 0;
    }

    /// <summary>The physical (bus) address DMA_ALLOC wrote into the block.</summary>
    public static long LastPhys()
    {
        int* p = (int*)blk;
        return (long)(uint)p[6] | ((long)p[7] << 32);
    }

    public static int Bdf(int bus, int dev, int fn)
    {
        return (bus << 8) | (dev << 3) | fn;
    }

    public static int Info(int dev, int what, int i)
    {
        return Call(M12.Abi.SyscallABI.DEV_INFO, dev, what, i, 0);
    }

    /// <summary>DEV_MSI_BIND: message index of dev as a notification bit of the
    /// caller (or -1, errno). EAGAIN (every free vector still retired, the
    /// kernel's X64/SMP/MSI.cs) is tried again for a second.</summary>
    public static int MsiBind(int dev, int index)
    {
        int tries = 0;
        int r = Call(M12.Abi.SyscallABI.DEV_MSI_BIND, dev, index, 0, 0);
        while (r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EAGAIN && tries < 100)
        {
            Sys.Sleep(10);
            r = Call(M12.Abi.SyscallABI.DEV_MSI_BIND, dev, index, 0, 0);
            tries = tries + 1;
        }
        return r;
    }

    public static int CfgRead(int bdf, int off, int width)
    {
        return Call(M12.Abi.SyscallABI.DEV_CFG_READ, bdf, off, width, 0);
    }

    /// <summary>A boot driver's controller (DRV/AHCI.ELF, DRV/NVME.ELF,
    /// DRV/XHCI.ELF - boot modules, up before the PCI manager): the first PCI
    /// function of class code cls (class | subclass | interface), as a
    /// bus/device/function number - every bus, every device, the functions of
    /// a multi-function device - or -1 (who: the console line's prefix when the
    /// kernel refuses config reads - not that driver's service).</summary>
    public static int FindFunction(int cls, string who)
    {
        return FindFunctionAfter(cls, who, -1);
    }

    /// <summary>The first function of class cls past bus/device/function
    /// `after` (-1: from the start) - the next controller of a class (DRV/XHCI.ELF
    /// drives every xHCI controller). -1 none.</summary>
    public static int FindFunctionAfter(int cls, string who, int after)
    {
        // the host bridge (0:0.0) is always there: -1 from it means the
        // kernel refused - an absent function reads all ones too, so the scan
        // itself cannot tell
        if (CfgRead(0, 0, 4) == -1)
        {
            Console.Write(who);
            Console.Write(": no PCI config access, errno=");
            Console.WriteLine(Sys.Errno());
            return -1;
        }
        int bus = 0;
        while (bus < 256)
        {
            int dv = 0;
            while (dv < 32)
            {
                int id = CfgRead(Bdf(bus, dv, 0), 0, 4);
                if ((id & 0xFFFF) != 0xFFFF)
                {
                    int fns = ((CfgRead(Bdf(bus, dv, 0), 0x0C, 4) >> 16) & 0x80) != 0 ? 8 : 1;
                    int fn = 0;
                    while (fn < fns)
                    {
                        int b = Bdf(bus, dv, fn);
                        if (b > after && (CfgRead(b, 0, 4) & 0xFFFF) != 0xFFFF
                            && ((CfgRead(b, 0x08, 4) >> 8) & 0xFFFFFF) == cls)
                            return b;
                        fn = fn + 1;
                    }
                }
                dv = dv + 1;
            }
            bus = bus + 1;
        }
        return -1;
    }

    /// <summary>The listed device with vendor:device id (vendor | device &lt;&lt; 16), -1 if none.</summary>
    public static int Find(int id)
    {
        int n = Info(0, 9, 0);
        int d = 0;
        while (d < n)
        {
            if (Info(d, 1, 0) == id)
                return d;
            d = d + 1;
        }
        return -1;
    }
}
