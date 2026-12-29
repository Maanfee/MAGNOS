namespace M12.User;

/// <summary>
/// `test volfs` (CAP_SYS_ADMIN from the runner): the secondary volumes
/// (the root volume is on the USB disk) - the AHCI disks' first
/// FAT32 volume at /SATA (FatClient volume 1, BACKEND_FATS: SRV/SATABLK.ELF +
/// SRV/SATAFAT.ELF over SRV/AHCI.ELF) and the NVMe disk's at /NVME (volume 2,
/// BACKEND_FATN: SRV/NVMEBLK.ELF + SRV/NVMEFAT.ELF over SRV/NVME.ELF; the
/// harness's sata.img and nvme.img). For each:
///   A mounted at the first path under it (at most 30 s);
///   F made as at the first look on a disk that is not Magnos's (no
///     journal file: SYS_FAT_CRASH 36, 7): mounted read-only - the root lists,
///     creating a file or a directory is EROFS - until `mount` asks for writing;
///   B a file written and read back (several RPC chunks: one transaction), its
///     size; it is not on the root volume nor on the other secondary one (the
///     mount path is not the volume's); a directory and a file in it;
///   C its disk's driver killed (18 -> DiskServer.DriverCrash, as `test ahci`):
///     started again; an fd opened before writes through it, and the file
///     reads back with both writes;
///   D umount with an fd open on it: EBUSY; closed: unmounted, its names gone
///     (no mount at a lookup after umount); mount: the same file;
///   E removed again (file, directory).
/// A volume whose disk is missing is skipped (said); both missing: Skip. So is
/// one whose disk server has a disk that is not a test disk (TestDisk: its serial
/// number): the first look under /SATA or /NVME mounts - and writes the journal
/// file to - the first FAT32 partition there, on a real computer its EFI System
/// Partition. No path under it is named.
/// </summary>
public static partial class Test
{
    private const int UfLen = 20000;

    private static void RunVolFsTest()
    {
        if (Fsck.HaveAdmin("volfs", M12.Abi.SyscallABI.SYS_FAT_CRASH, 18) == 0)
            return;
        PxBegin();
        int done = 0;
        int skipped = 0;                                  // bit vol: its disk missing
        int vol = 1;
        while (vol < Volumes.Count)
        {
            int r = VolFsOne(vol);
            if (r > 0)
                done = done + 1;
            else if (r == 0)
            {
                skipped = skipped | (1 << vol);
                Console.WriteLine(vol == 1 ? "volfs: /SATA skipped - no AHCI disk ready, or one that is not a test disk (serial number m12test... / m12slow...)"
                    : "volfs: /NVME skipped - no NVMe disk ready, or not a test disk (serial number m12test... / m12slow...)");
            }
            else
                return;                                   // failed (said)
            vol = vol + 1;
        }
        if (done == 0)
        {
            TestVerdict.Skip("volfs: no secondary volume on test disks (the harness gives sata.img and nvme.img: a FAT32 partition each)");
            return;
        }
        if (pxBad != 0)
            TestVerdict.Fail("volfs: {0} of {1} checks failed (first {2})", pxBad, pxChecks, pxFirst);
        else
            TestVerdict.Pass($"volfs ({done} secondary volumes (skipped mask {skipped}), each by its own block + FAT32 servers: mounted at the first look; as a disk without the journal: read-only, EROFS, until mount; {UfLen} bytes written and read back, not on the root volume nor the other one; a directory and a file in it; the disk's driver killed - started again, an fd from before writes on, both writes read back; umount with an fd open EBUSY, then unmounted, no mount at a lookup; mount: the same file; removed; {pxChecks} checks)");
    }

    // 1 iff a path under secondary volume vol may be named: every disk of its server
    // is a test disk (a look mounts the first FAT32 volume of any of them, and a
    // mount writes: its journal file)
    private static int VolTestable(int vol)
    {
        int t = Volumes.DiskSvc(vol) << 16;
        int units = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, t | 9, 0);
        if (units < 1)
            units = 1;
        int u = 0;
        while (u < units)
        {
            if (IsTestDisk(t | (u << 8)) == 0)
                return 0;
            u = u + 1;
        }
        return 1;
    }

    // one secondary volume: 1 tested, 0 no disk (skipped), -1 failed (verdict given)
    private static int VolFsOne(int vol)
    {
        int svc = Volumes.DiskSvc(vol);
        int ready0 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, svc << 16, 0);
        if (ready0 != 1 || VolTestable(vol) == 0)
            return 0;
        int b = vol * 100;                                  // the checks' numbers: 1xx /SATA, 2xx /NVME
        nint buf = Heap.Alloc(UfLen);
        nint rb = Heap.Alloc(UfLen);
        nint root = vol == 1 ? Sys.StrPtr("/SATA") : Sys.StrPtr("/NVME");
        nint file = vol == 1 ? Sys.StrPtr("/SATA/VOLFT.TXT") : Sys.StrPtr("/NVME/VOLFT.TXT");
        nint otherFile = vol == 1 ? Sys.StrPtr("/NVME/VOLFT.TXT") : Sys.StrPtr("/SATA/VOLFT.TXT");
        nint dir = vol == 1 ? Sys.StrPtr("/SATA/VOLFTD") : Sys.StrPtr("/NVME/VOLFTD");
        nint inDir = vol == 1 ? Sys.StrPtr("/SATA/VOLFTD/IN.TXT") : Sys.StrPtr("/NVME/VOLFTD/IN.TXT");
        int st = vol << 8;

        // A: mounted at the first look
        long t0 = Sys.Uptime();
        int mode = Sys.StatMode(root);
        while ((mode < 0 || (mode & 0x4000) == 0) && Sys.Uptime() - t0 < 30000)
        {
            Sys.Sleep(200);
            mode = Sys.StatMode(root);
        }
        if (mode < 0 || (mode & 0x4000) == 0)
        {
            TestVerdict.Fail("volfs: volume {0} (1 /SATA, 2 /NVME) not mounted in 30 s (servers: fat pid {1}, block pid {2}; the disk needs a FAT32 partition)", vol,
                Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 36, st | 3, 0), Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 36, st | 4, 0));
            return -1;
        }
        PxEq(b + 1, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 36, st | 2, 0), 1);
        PxEq(b + 2, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 36, st | 0, 0), 1);
        // (counted from here: the other volume's B looks at a name under this one - mounted then)
        int mounts0 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 36, st | 1, 0);

        // F: someone else's volume (no journal of Magnos's): read-only until mount asks
        PxEq(b + 50, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 36, st | 7, 0), 0);
        PxEq(b + 51, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 36, st | 6, 0), 1);
        PxEq(b + 52, (Sys.StatMode(root) & 0x4000) != 0 ? 1 : 0, 1);
        PxEq(b + 53, VcErr(Sys.OpenPtr(file, VcRdwrCreat), M12.Abi.SyscallABI.EROFS), 1);
        PxEq(b + 54, VcErr(Sys.MkDirPtr(dir), M12.Abi.SyscallABI.EROFS), 1);
        PxEq(b + 55, Sys.StatMode(dir) < 0 ? 1 : 0, 1);
        PxEq(b + 56, Sys.Mount(root) >= 0 ? 1 : 0, 1);
        PxEq(b + 57, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 36, st | 6, 0), 0);
        PxEq(b + 58, VcErr(Sys.Mount(root), 17), 1);       // EEXIST: mounted for writing already

        // B: written, read back; not on the root volume nor the other one
        VcFill(buf, UfLen, vol);
        int fd = Sys.OpenPtr(file, VcRdwrCreat);
        PxEq(b + 10, fd >= 0 ? 1 : 0, 1);
        PxEq(b + 11, Sys.FWrite(fd, buf, UfLen), UfLen);
        Sys.Close(fd);
        PxEq(b + 12, Sys.Stat(file), UfLen);
        PxEq(b + 13, Sys.Stat(Sys.StrPtr("/VOLFT.TXT")) < 0 ? 1 : 0, 1);
        if (VolTestable(vol == 1 ? 2 : 1) != 0)            // (a look at a name there mounts it)
            PxEq(b + 9, Sys.Stat(otherFile) < 0 ? 1 : 0, 1);
        PxEq(b + 14, UfReadAll(file, rb), UfLen);
        PxEq(b + 15, VcSame(rb, UfLen, vol, 0), 1);
        PxEq(b + 16, Sys.MkDirPtr(dir), 0);
        fd = Sys.OpenPtr(inDir, VcRdwrCreat);
        PxEq(b + 17, Sys.FWrite(fd, buf, 100), 100);
        Sys.Close(fd);
        PxEq(b + 18, Sys.Stat(inDir), 100);
        PxEq(b + 19, (Sys.StatMode(dir) & 0x4000) != 0 ? 1 : 0, 1);

        // C: the disk's driver killed and started again; an fd from before goes on
        fd = Sys.OpenPtr(file, 2);                         // O_RDWR
        PxEq(b + 20, fd >= 0 ? 1 : 0, 1);
        PxEq(b + 21, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 18, svc << 16, 0), 0);
        VcFill(buf, 1000, vol + 10);
        PxEq(b + 22, Sys.FWrite(fd, buf, 1000), 1000);
        Sys.Close(fd);
        PxEq(b + 23, UfReadAll(file, rb), UfLen);
        PxEq(b + 24, VcSame(rb, 1000, vol + 10, 0), 1);
        PxEq(b + 25, VcSame(rb + 1000, UfLen - 1000, vol, 1000), 1);

        // D: busy umount, umount, mount again
        fd = Sys.OpenPtr(file, 0);
        PxEq(b + 30, VcErr(Sys.Unmount(root), 16), 1);     // EBUSY
        Sys.Close(fd);
        PxEq(b + 31, Sys.Unmount(root), 0);
        PxEq(b + 32, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 36, st | 2, 0), 0);
        PxEq(b + 33, Sys.Stat(file) < 0 ? 1 : 0, 1);       // no mount at a lookup after umount
        PxEq(b + 34, Sys.Mount(root) >= 0 ? 1 : 0, 1);
        PxEq(b + 35, Sys.Stat(file), UfLen);
        PxEq(b + 36, UfReadAll(file, rb), UfLen);
        PxEq(b + 37, VcSame(rb, 1000, vol + 10, 0), 1);
        PxEq(b + 38, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 36, st | 1, 0) - mounts0, 1);

        // E: removed
        PxEq(b + 40, Sys.Unlink(inDir), 0);
        PxEq(b + 41, Sys.FatRmDir(dir), 0);
        PxEq(b + 42, Sys.Unlink(file), 0);
        PxEq(b + 43, Sys.Stat(file) < 0 ? 1 : 0, 1);
        PxEq(b + 44, Sys.StatMode(dir) < 0 ? 1 : 0, 1);
        Heap.Free(buf);
        Heap.Free(rb);
        return 1;
    }

    // path read whole into rb (at most UfLen): the bytes, or -1
    private static int UfReadAll(nint path, nint rb)
    {
        int fd = Sys.OpenPtr(path, 0);
        if (fd < 0)
            return -1;
        int got = 0;
        while (got < UfLen)
        {
            int n = Sys.Read(fd, rb + got, UfLen - got);
            if (n <= 0)
                break;
            got = got + n;
        }
        Sys.Close(fd);
        return got;
    }
}
