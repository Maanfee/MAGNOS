namespace M12.User;

/// <summary>
/// `test pci` (CAP_SYS_ADMIN from the runner): the kernel's device authority
/// (Core/PCI.cs) and the PCI manager (Drivers/PCIManager.cs) against
/// QEMU's real hardware.
///   A  the manager is up and listed the bus: QEMU's e1000e (8086:10d3,
///      class 020000) with BAR0 = 128K uncached memory, BAR2 = 32 bytes of
///      I/O; no line reported (DEV_INFO 3: -1 - no line is used)
///   B  refusals: config access, BAR mapping, command bits, DMA are the
///      manager's / the owner's only; DEV_IRQ_BIND / DEV_IRQ_ACK are retired
///      (ENOSYS) for everyone
///   C  end to end, on a free e1000e claimed by this test: its registers
///      through the mapped BAR (link up, the MAC 52:54:00:12:34:..), DMA
///      memory (contiguous, zeroed, below 4 GB, its bus address); its line is
///      never on - DEV_COMMAND keeps INTx Disable set whatever is asked, and
///      DEV_IRQ_BIND / ACK are ENOSYS for the owner too (its messages: `test
///      msi`); then release: the mapping and the grants are gone
///   D  freed DMA is quarantined (DEV_INFO 15) and reclaimed 100 ms later;
///      DEV_DMA_FREE is EBUSY while the caller's device masters the bus; a
///      child exiting with a device and a buffer: quiesced (stop confirmed,
///      nothing lost - DEV_INFO 16), the buffer quarantined, then reclaimed
///   E  the network stack's SYS_NETIO right ends with its process: the next
///      process in the slot gets EPERM (DEV_INFO 17/18, admin test hooks)
///   F  a device stop that is not confirmed (injected, DEV_INFO 20) is kept:
///      release / hand-on EIO, DMA_FREE EBUSY, an exit loses the DMA for good,
///      the free device is assigned again only after a confirmed stop
///   G  DeviceHandle (Drivers/Framework), the start of every C# driver, on the
///      free card: taking another's device, bus mastering before the registers
///      are mapped and an I/O BAR are refused; map, DMA memory, bus mastering,
///      a message; nothing works after the release
/// The network driver (DRV/E1000.ELF) owns the first e1000e; C takes a free one (the
/// test harness runs QEMU with three). With none free, C is replaced by
/// "the claim of the service's device is refused (EBUSY)". On a computer
/// with no e1000e B, that refusal and E run on the USB controller.
/// </summary>
public static partial class Test
{
    private const int E1000Id = 0x10D38086;      // the 82574 (e1000e): not the 82540EM, INTx only
    private const int RegStatus = 0x8;
    private const int RegRal0 = 0x5400, RegRah0 = 0x5404;

    private static int DevCall(int op, int a, int b)
    {
        return Dev.Call(op, a, b, 0, 0);
    }

    // DEV_MAP_BAR: the address whole (the high window)
    private static nint DevAddr(int op, int a, int b)
    {
        return Dev.Addr(op, a, b, 0, 0);
    }

    // 1 iff a device mapping's address is in the high window, past 4 GB, and
    // in neither the GC nor the sbrk heap's range (VMA.MapDeviceRange)
    private static int InHighWindow(nint a)
    {
        long v = a;
        if (v < M12.Abi.MemoryLayout.USER_HIGH_BASE || v >= M12.Abi.MemoryLayout.USER_HIGH_BASE + M12.Abi.MemoryLayout.USER_HIGH_SIZE)
            return 0;
        if (v >= M12.Abi.MemoryLayout.USER_GC_BITMAP_BASE && v < M12.Abi.MemoryLayout.USER_GC_HEAP_BASE + M12.Abi.MemoryLayout.USER_GC_HEAP_MAX)
            return 0;
        if (v >= M12.Abi.MemoryLayout.USER_HEAP_BASE && v < M12.Abi.MemoryLayout.USER_HEAP_BASE + M12.Abi.MemoryLayout.USER_HEAP_MAX_SIZE)
            return 0;
        return 1;
    }

    private static void RunPciTest()
    {
        PxBegin();
        int me = Sys.GetPid();
        // A - the listing
        int mgr = Dev.Info(0, 11, 0);
        PxEq(1, mgr > 0 ? 1 : 0, 1);
        PxEq(2, Dev.Info(0, 9, 0) >= 4 ? 1 : 0, 1);              // host bridge, ISA, VGA, e1000e, ...
        // the first e1000e is the network driver's; a free one (the test
        // harness gives QEMU three) is taken for part C
        int e = Dev.Find(E1000Id);
        int n = Dev.Info(0, 9, 0);
        int k = 0;
        while (k < n)
        {
            if (Dev.Info(k, 1, 0) == E1000Id && Dev.Info(k, 2, 0) < 0)
                e = k;
            k = k + 1;
        }
        int card = e >= 0 ? 1 : 0;
        if (card == 0)
            e = DrivenOf(0x0C0330);                                // a real computer: the USB controller, driven
        PxEq(3, e >= 0 ? 1 : 0, 1);
        if (e < 0)
        {
            TestVerdict.Fail("pci: no e1000e and no driven USB controller among {0} devices", n);
            return;
        }
        if (card != 0)
        {
            PxEq(4, Dev.Info(e, 10, 0), 0x020000);                 // network controller, ethernet
            PxEq(5, Dev.Info(e, 8, 0), 1);                         // BAR0 mem32
            PxEq(6, Dev.Info(e, 6, 0), 0x20000);                   // 128K
            PxEq(8, Dev.Info(e, 8, 2), 3);                         // BAR2 I/O
            PxEq(9, Dev.Info(e, 6, 2), 0x20);
        }
        int bar0 = Dev.Info(e, 4, 0) & ~15;
        PxEq(7, (bar0 != 0 || Dev.Info(e, 5, 0) != 0) && (bar0 & 0xFFF) == 0 ? 1 : 0, 1);
        int line = Dev.Info(e, 3, 0);
        PxEq(10, line, -1);                                        // no line: never used
        PxEq(11, Dev.Info(e, 28, 4) & 0x400, 0x400);                // INTx Disable set at its listing (nobody commanded it yet)

        // B - refusals (not the manager, owns nothing)
        PxEq(20, Dev.CfgRead(Dev.Info(e, 0, 0), 0, 4), -1);
        PxEq(21, Sys.Errno(), 1);
        PxEq(22, Dev.Call(M12.Abi.SyscallABI.DEV_CFG_WRITE, Dev.Info(e, 0, 0), 4, 2, 0), -1);
        PxEq(23, Sys.Errno(), 1);
        PxEq(24, DevAddr(M12.Abi.SyscallABI.DEV_MAP_BAR, e, 0) == -1 ? 1 : 0, 1);
        PxEq(25, Sys.Errno(), 1);
        PxEq(26, DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6), -1);
        PxEq(27, DevCall(M12.Abi.SyscallABI.DEV_IRQ_BIND, e, 0), -1);
        PxEq(31, Sys.Errno(), 38);                                 // ENOSYS: retired for everyone
        PxEq(28, Dev.Addr(M12.Abi.SyscallABI.DEV_DMA_ALLOC, 4096, 4096, 0, 0) == -1 ? 1 : 0, 1);
        PxEq(29, Sys.Errno(), 1);
        PxEq(30, DevCall(M12.Abi.SyscallABI.DEV_MANAGER, 0, 0), -1);   // no CAP_SYS_RAWIO (and taken)

        int owner = Dev.Info(e, 2, 0);
        if (owner >= 0 && owner != me)
        {
            PxEq(40, DevCall(M12.Abi.SyscallABI.DEV_ASSIGN, e, me), -1);
            PxEq(41, Sys.Errno(), 16);                             // EBUSY: the network driver has it
            NetStackChecks();
            Finish(card != 0 ? 0 : 2, line);
            return;
        }

        // C - end to end on the claimed e1000e
        PxEq(50, DevCall(M12.Abi.SyscallABI.DEV_ASSIGN, e, me), 0);
        PxEq(51, Dev.Info(e, 2, 0), me);
        int cmd = DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6);   // memory + bus master
        PxEq(52, cmd & 0x406, 0x406);                              // and INTx Disable, though not asked for
        nint regs = DevAddr(M12.Abi.SyscallABI.DEV_MAP_BAR, e, 0);
        PxEq(53, regs > 0 ? 1 : 0, 1);
        if (regs <= 0)
        {
            Finish(1, line);
            return;
        }
        PxEq(54, DevAddr(M12.Abi.SyscallABI.DEV_MAP_BAR, e, 0) == regs ? 1 : 0, 1);   // mapped once
        PxEq(55, Sys.MmioRead32(regs + RegStatus) & 2, 2);           // link up
        PxEq(56, Sys.MmioRead32(regs + RegRal0) & 0xFFFFFF, 0x005452);   // QEMU's 52:54:00:...
        PxEq(57, Sys.MmioRead32(regs + RegRah0) & unchecked((int)0x80000000), unchecked((int)0x80000000));   // address valid
        PxEq(58, DevAddr(M12.Abi.SyscallABI.DEV_MAP_BAR, e, 2) == -1 ? 1 : 0, 1);  // BAR2 is I/O, not mappable
        PxEq(59, InHighWindow(regs), 1);                              // the high window, whole

        // DMA memory
        nint dma = Dev.Addr(M12.Abi.SyscallABI.DEV_DMA_ALLOC, 16384, 4096, 0, 0);
        long phys = Dev.LastPhys();
        PxEq(60, dma > 0 ? 1 : 0, 1);
        PxEq(61, phys > 0 && phys < 0x100000000L && (phys & 0xFFF) == 0 ? 1 : 0, 1);
        if (dma > 0)
        {
            PxEq(62, Sys.MmioRead32(dma) | Sys.MmioRead32(dma + 8188) | Sys.MmioRead32(dma + 16380), 0);
            Sys.MmioWrite32(dma + 12288, 0x5A5A1234);
            PxEq(63, Sys.MmioRead32(dma + 12288), 0x5A5A1234);
        }
        PxEq(64, Dev.Info(0, 12, 0), 1);
        PxEq(65, Dev.Addr(M12.Abi.SyscallABI.DEV_DMA_ALLOC, 8 * 1024 * 1024, 4096, 0, 0) == -1 ? 1 : 0, 1);   // > 4 MB
        PxEq(66, InHighWindow(dma), 1);

        // its line is never used: the owner cannot bind or ack it (retired, ENOSYS);
        // asked to switch INTx on (command bit 10 clear), the kernel keeps it off
        PxEq(70, DevCall(M12.Abi.SyscallABI.DEV_IRQ_BIND, e, 0), -1);
        PxEq(71, Sys.Errno(), 38);
        PxEq(72, DevCall(M12.Abi.SyscallABI.DEV_IRQ_ACK, e, 0), -1);
        PxEq(73, Sys.Errno(), 38);
        PxEq(74, DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 2 | 4) & 0x400, 0x400);

        // release: grants and the mapping are gone
        PxEq(80, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
        PxEq(81, Dev.Info(e, 2, 0), -1);
        PxEq(82, DevAddr(M12.Abi.SyscallABI.DEV_MAP_BAR, e, 0) == -1 ? 1 : 0, 1);
        PxEq(83, DevCall(M12.Abi.SyscallABI.DEV_IRQ_ACK, e, 0), -1);
        // the address's low half alone (DEV_DMA_FREE takes both)
        // names no buffer: EINVAL, nothing freed
        if (dma > 0)
            PxEq(84, Dev.Call(M12.Abi.SyscallABI.DEV_DMA_FREE, (int)dma, 0, 0, 0) == -1 && Sys.Errno() == M12.Abi.SyscallABI.EINVAL ? 1 : 0, 1);
        if (dma > 0)
            PxEq(85, Dev.DmaFree(dma), 0);
        PxEq(86, Dev.Info(0, 12, 0), 0);
        // D - freed DMA is quarantined before the allocator gets it back
        if (dma > 0)
            PxEq(87, Dev.Info(0, 15, 0) >= 1 ? 1 : 0, 1);
        Sys.Sleep(150);
        PxEq(88, Dev.Info(0, 15, 0), 0);                           // QuarantineMs (100) later: reclaimed
        // the DMA_FREE contract and the exit path: a child claims the e1000e,
        // bus mastering on, DMA - DEV_DMA_FREE is EBUSY while it masters;
        // it exits holding the buffer: quiesced, the buffer quarantined
        nint sb = Heap.Alloc(8);
        int lost0 = Dev.Info(0, 16, 0);
        int c = Sys.Fork();
        if (c == 0)
        {
            int bad = 0;
            if (DevCall(M12.Abi.SyscallABI.DEV_ASSIGN, e, Sys.GetPid()) != 0)
                bad = bad | 1;
            if ((DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6) & 6) != 6)
                bad = bad | 2;
            nint cb = Dev.Addr(M12.Abi.SyscallABI.DEV_DMA_ALLOC, 4096, 4096, 0, 0);
            if (cb <= 0)
                bad = bad | 4;
            else if (Dev.DmaFree(cb) != -1 || Sys.Errno() != 16)
                bad = bad | 8;                                     // EBUSY: still mastering
            Sys.Send(me, 1);
            while (Sys.Recv(sb) < 0)
                Sys.Yield();
            Sys.ExitStatus(bad);
        }
        while (Sys.Recv(sb) < 0)
            Sys.Yield();
        PxEq(91, Dev.Info(e, 2, 0), c);
        long t0 = Sys.Uptime();
        Sys.Send(c, 1);
        PxEq(92, PxWaitStatus(c), 0);
        int q = Dev.Info(0, 15, 0);
        if (Sys.Uptime() - t0 < 80)
            PxEq(93, q >= 1 ? 1 : 0, 1);                           // the exit quarantined it (skipped if the reap was late)
        PxEq(94, Dev.Info(e, 2, 0), -1);
        PxEq(95, Dev.Info(0, 16, 0), lost0);                       // the stop was confirmed: nothing lost
        Sys.Sleep(150);
        PxEq(96, Dev.Info(0, 15, 0), 0);
        HandleChecks(e);
        StuckChecks(e, sb);
        NetStackChecks();
        Finish(1, line);
    }

    // G - DeviceHandle (Drivers/Framework) on the free card: what every disk
    // driver starts with. The command register is read in the configuration
    // space (DEV_INFO 28), not from what the handle says.
    private static void HandleChecks(int e)
    {
        PxEq(140, DeviceHandle.Take(Dev.Find(E1000Id), "test pci (refusal expected)") == null ? 1 : 0, 1);   // the network driver's
        DeviceHandle? h = DeviceHandle.Take(e, "test pci");
        PxEq(141, h != null && h.IsOurs() == 1 ? 1 : 0, 1);
        if (h == null)
            return;
        // the order: no bus mastering before the registers are mapped
        PxEq(142, h.EnableDma() ? 1 : 0, 0);
        PxEq(143, Dev.Info(e, 28, 4) & 6, 0);
        nint regs = h.MapBar(0);
        PxEq(144, regs != 0 ? 1 : 0, 1);
        PxEq(145, Dev.Info(e, 28, 4) & 6, 2);                      // decoding, still not mastering
        PxEq(146, h.MapBar(2) == 0 ? 1 : 0, 1);                    // I/O: not mappable, and said so
        PxEq(147, h.BarSize(0) == 0x20000 ? 1 : 0, 1);
        DmaBuffer b = h.AllocDma(8192, 65536);
        PxEq(148, b.Address != 0 && (b.Address & 65535) == 0 && b.Bus != 0 && (b.Bus & 65535) == 0 ? 1 : 0, 1);
        PxEq(149, h.AllocDma(4096, 3).Address == 0 ? 1 : 0, 1);    // no such alignment
        PxEq(150, h.EnableDma() ? 1 : 0, 1);
        PxEq(151, Dev.Info(e, 28, 4) & 6, 6);
        PxEq(152, h.MapBar(0) == regs ? 1 : 0, 1);                 // again: the same, and mastering stays on
        PxEq(153, Dev.Info(e, 28, 4) & 6, 6);
        PxEq(154, h.BindMessage(0) > 0 ? 1 : 0, 1);
        PxEq(155, h.BindMessage(10000), 0);                        // no such message: 0, polled
        PxEq(156, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
        PxEq(157, h.IsOurs(), 0);
        PxEq(158, h.EnableDma() ? 1 : 0, 0);                       // not ours any more: refused, nothing written
        PxEq(159, Dev.Info(e, 28, 4) & 6, 0);
        PxEq(160, Dev.DmaFree(b.Address), 0);
        Sys.Sleep(150);                                            // past its quarantine: F counts such buffers
    }

    // F - a stop that is not confirmed (injected: DEV_INFO 20 {n}) is never
    // forgotten: DEV_RELEASE is EIO and the device stays the caller's, its
    // DMA cannot be freed (EBUSY) though the bus-master bit reads 0, it is
    // not handed on (EIO); an owner exiting that way loses its DMA (never
    // reused, not quarantined) and the free device is assigned again only
    // after a stop that is confirmed.
    private static void StuckChecks(int e, nint sb)
    {
        int me = Sys.GetPid();
        PxEq(110, DevCall(M12.Abi.SyscallABI.DEV_ASSIGN, e, me), 0);
        PxEq(111, DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6) & 6, 6);
        nint fb = Dev.Addr(M12.Abi.SyscallABI.DEV_DMA_ALLOC, 4096, 4096, 0, 0);
        PxEq(112, fb > 0 ? 1 : 0, 1);
        PxEq(113, Dev.Info(0, 20, 1), 0);
        PxEq(114, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), -1);
        PxEq(115, Sys.Errno(), 5);                                 // EIO
        PxEq(116, Dev.Info(e, 2, 0), me);                          // still mine
        PxEq(117, Dev.Info(e, 19, 0), 1);                          // remembered
        PxEq(118, Dev.DmaFree(fb), -1);
        PxEq(119, Sys.Errno(), 16);                                // EBUSY: not confirmed stopped
        // handing it to another process: refused while not confirmed
        int k = Sys.Fork();
        if (k == 0)
        {
            while (Sys.Recv(sb) < 0)
                Sys.Yield();
            Sys.ExitStatus(0);
        }
        Dev.Info(0, 20, 1);
        PxEq(120, DevCall(M12.Abi.SyscallABI.DEV_ASSIGN, e, k), -1);
        PxEq(121, Sys.Errno(), 5);
        PxEq(122, Dev.Info(e, 2, 0), me);
        Sys.Send(k, 1);
        PxEq(126, PxWaitStatus(k), 0);
        // a confirmed stop: released, the DMA freed (quarantined)
        PxEq(123, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
        PxEq(124, Dev.Info(e, 19, 0), 0);
        PxEq(125, Dev.DmaFree(fb), 0);
        // the exit path: a child owns it, masters, holds DMA, and its stop fails
        int c = Sys.Fork();
        if (c == 0)
        {
            int bad = 0;
            if (DevCall(M12.Abi.SyscallABI.DEV_ASSIGN, e, Sys.GetPid()) != 0)
                bad = bad | 1;
            if ((DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6) & 6) != 6)
                bad = bad | 2;
            if (Dev.Addr(M12.Abi.SyscallABI.DEV_DMA_ALLOC, 4096, 4096, 0, 0) <= 0)
                bad = bad | 4;
            Sys.Send(me, 1);
            while (Sys.Recv(sb) < 0)
                Sys.Yield();
            Dev.Info(0, 20, 1);                                    // the stop at its exit fails
            Sys.ExitStatus(bad);
        }
        while (Sys.Recv(sb) < 0)
            Sys.Yield();
        Sys.Sleep(150);                                            // the DMA_FREE above out of quarantine
        int lost1 = Dev.Info(0, 16, 0);
        Sys.Send(c, 1);
        PxEq(127, PxWaitStatus(c), 0);
        PxEq(128, Dev.Info(0, 16, 0), lost1 + 1);                  // lost, for good
        PxEq(129, Dev.Info(0, 15, 0), 0);                          // not quarantined
        PxEq(130, Dev.Info(e, 2, 0), -1);
        PxEq(131, Dev.Info(e, 19, 0), 1);
        // the free device whose stop failed: assigned only after a confirmed one
        Dev.Info(0, 20, 1);
        PxEq(132, DevCall(M12.Abi.SyscallABI.DEV_ASSIGN, e, me), -1);
        PxEq(133, Sys.Errno(), 5);
        PxEq(134, Dev.Info(e, 2, 0), -1);
        PxEq(135, DevCall(M12.Abi.SyscallABI.DEV_ASSIGN, e, me), 0);
        PxEq(136, Dev.Info(e, 19, 0), 0);
        PxEq(137, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
        PxEq(138, Dev.Info(0, 20, 0), 0);                          // nothing left armed
    }

    // E - the network stack's right (SYS_NETIO) ends with its process: a
    // child named the stack (DEV_INFO 17, the real one saved) exits; the
    // next process in its slot gets EPERM from SYS_NETIO. Then the real
    // stack is named again.
    private static void NetStackChecks()
    {
        int me = Sys.GetPid();
        nint sb = Heap.Alloc(8);
        int real = Dev.Info(0, 14, 0);
        int c = Sys.Fork();
        if (c == 0)
        {
            while (Sys.Recv(sb) < 0)
                Sys.Yield();
            Sys.ExitStatus(0);
        }
        int slotC = Dev.Info(0, 17, c);
        PxEq(100, slotC > 0 ? 1 : 0, 1);
        PxEq(101, Dev.Info(0, 14, 0), c);
        Sys.Send(c, 1);
        PxEq(102, PxWaitStatus(c), 0);
        PxEq(103, Dev.Info(0, 14, 0), -1);
        // the next child gets the same slot (lowest free) - a few tries
        int same = 0;
        int tries = 0;
        while (same == 0 && tries < 4)
        {
            int d = Sys.Fork();
            if (d == 0)
            {
                while (Sys.Recv(sb) < 0)
                    Sys.Yield();
                int rv = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NETIO, 9999, 0, 0);
                Sys.ExitStatus(rv == -1 && Sys.Errno() == 1 ? 7 : 8);
            }
            if (Dev.Info(0, 18, d) == slotC)
                same = 1;
            Sys.Send(d, 1);
            int st = PxWaitStatus(d);
            if (same != 0)
                PxEq(105, st, 7);                                  // EPERM: not the stack
            tries = tries + 1;
        }
        PxEq(104, same, 1);
        PxEq(106, Dev.Info(0, 17, 0), 0);                          // the real stack back
        PxEq(107, Dev.Info(0, 14, 0), real);
        PxEq(108, Sys.GetPid(), me);
    }

    // The xHCI driver's requests that time out (UsbMsg.Test, xHCI.SelfTest):
    // the next one completes as itself - never by the late one's event. Its
    // result (0 = passed), 0xFF no keyboard; -1 no answer.
    private static int UsbSelfTest(int n)
    {
        int d = DrivenOf(0x0C0330);
        if (d < 0)
            return 0xFF;
        int x = Dev.Info(d, 2, 0);                                 // its driver: DRV/XHCI.ELF
        if (x <= 0 || Sys.Send(x, UsbMsg.Test | n) != 0)
            return -1;
        nint sb = Heap.Alloc(8);
        long start = Sys.Uptime();
        while (Sys.Uptime() - start < 10000)
        {
            int m = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RECV, sb, M12.Abi.SyscallABI.RECV_NOWAIT, 0);
            if (m != -1 && FsMem.ReadU32(sb) == x && (m & unchecked((int)0xFFFF0000)) == UsbMsg.TestResult)
                return m & 0xFFFF;
            Sys.Sleep(5);
        }
        return -1;
    }

    private static void Finish(int endToEnd, int line)
    {
        int u1 = UsbSelfTest(1);                                   // a control transfer that timed out
        if (u1 != 0xFF)
            PxEq(130, u1, 0);
        PxEq(131, UsbSelfTest(2), 0);                              // a command that timed out
        PxEq(90, IrqInfo(8, 0), 0);                                // no nested KLock anywhere
        if (pxBad != 0)
            TestVerdict.Fail("pci: {0} of {1} checks failed (first #{2})", pxBad, pxChecks, pxFirst);
        else if (endToEnd == 2)
            TestVerdict.Pass("pci (no e1000e: manager listed the bus; the USB controller, no line ({0}): refusals for non-owners, owned by its driver: claim refused; {1} checks)", line, pxChecks);
        else if (endToEnd != 0)
            TestVerdict.Pass("pci (manager listed the bus; e1000e BAR0 128K mem + BAR2 io, no line ({0}); refusals for non-owners, DEV_IRQ_BIND / ACK retired; claimed: link up, MAC, 16K DMA below 4G, INTx kept off, released; {1} checks)", line, pxChecks);
        else
            TestVerdict.Pass("pci (manager listed the bus; e1000e BAR0 128K mem + BAR2 io, no line ({0}); refusals for non-owners; owned by the network driver: claim refused; {1} checks)", line, pxChecks);
    }
}
