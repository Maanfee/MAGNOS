namespace M12.User;

public static partial class VFS
{
    // Owns SuperBlocks, MountTable, MntPaths, RootMount: which backend serves
    // which path prefix. Invariant: a mount is not removed while an OFD opened
    // through it is live (OfdRecord.ofdMount, MountHasOpenFds).

    // SuperBlock + mount table: the FAT root mount at / and the RamFS mount
    // at /TMP. Path resolution picks a mount (longest prefix); each mount
    // points at one SuperBlock which names the backend (FAT/RAM).
    private struct SuperBlock
    {
        public int SbUsed;
        public int SbBackend;   // BACKEND_FAT or BACKEND_RAM
        public int SbRootKey;   // FAT root cluster, or 0 for RAM
        public int SbId;        // small unique id
    }

    private struct MountRecord
    {
        public int MntUsed;
        public int MntSb;       // SuperBlocks index
        public int MntPathLen;  // 0 = root "/"
    }
    private static SuperBlock[] SuperBlocks;
    private static MountRecord[] MountTable;
    private static int[] MntPaths;
    private static int RootMount;
    private static int nextSbId;


    /// <summary>
    /// Which mount covers pathPtr: the longest matching mount path, else the root.
    /// </summary>
    public static int FindMount(nint pathPtr)
    {
        // Longest prefix match among mounts with a path (skip root len=0 unless no better).
        int best = RootMount;
        int bestLen = 0;
        // a prefix this server built in its path scratch (LookupPath's walk)
        // is its own memory, not the client's: it was taken as no path - the
        // root mount - so /SATA/A's prefix /SATA resolved on the root volume
        if (IsScratchPath(pathPtr) == 0 && UserAccess.IsValidUserCString(pathPtr) == 0)
            return best;

        nint p0 = pathPtr;
        // skip leading '/'
        if ((UserCopy.PathByte(p0)) == 47)
            p0 = p0 + 1;

        int m = 0;
        while (m < MAX_MOUNTS)
        {
            if (MountTable[m].MntUsed != 0 && MountTable[m].MntPathLen > 0)
            {
                int plen = MountTable[m].MntPathLen;
                int ok = 1;
                int i = 0;
                while (i < plen)
                {
                    int a = MntPaths[m * MNT_PATH_LEN + i];
                    int b = UserCopy.PathByte(p0 + i);
                    if (b >= 97 && b <= 122)
                        b = b - 32;
                    if (a >= 97 && a <= 122)
                        a = a - 32;
                    if (a != b)
                    {
                        ok = 0;
                        break;
                    }
                    i = i + 1;
                }
                if (ok != 0)
                {
                    // must be end or '/' after prefix
                    int next = UserCopy.PathByte(p0 + plen);
                    if (next == 0 || next == 47)
                    {
                        if (plen > bestLen)
                        {
                            bestLen = plen;
                            best = m;
                        }
                    }
                }
            }
            m = m + 1;
        }
        return best;
    }

    /// <summary>
    /// Write path relative to mount into dest (C string). /TMP/A -> A, /TMP -> empty.
    /// Returns 1 ok, 0 fail.
    /// </summary>
    private static int PathRelativeToMount(int mnt, nint pathPtr, nint dest, int destMax)
    {
        // Kernel path-scratch is identity-mapped phys, not a user buffer.
        int isKernelScratch = 0;
        if (pathScratchPhys != 0 && dest >= pathScratchPhys
            && dest + destMax <= pathScratchPhys + PATH_SCRATCH_SLOTS * PATH_SCRATCH_SLOT)
            isKernelScratch = 1;
        if (isKernelScratch == 0 && UserAccess.IsValidUserBufferForWrite(dest, destMax) == 0)
            return 0;
        nint p = pathPtr;
        while ((UserCopy.PathByte(p)) == 47)
            p = p + 1;
        int skip = MountTable[mnt].MntPathLen;
        // skip "TMP"
        int i = 0;
        while (i < skip)
        {
            p = p + 1;
            i = i + 1;
        }
        if ((UserCopy.PathByte(p)) == 47)
            p = p + 1;
        int di = 0;
        while (di < destMax - 1)
        {
            int ch = UserCopy.PathByte(p + di);
            if (ch == 0)
                break;
            PutPathDestByte(dest + di, ch, isKernelScratch);
            di = di + 1;
        }
        PutPathDestByte(dest + di, 0, isKernelScratch);
        return 1;
    }

    /// <summary>The FatClient volume of a backend: 0 BACKEND_FAT (the root
    /// volume), 1 BACKEND_FATS (/SATA), 2 BACKEND_FATN (/NVME); -1 not a FAT
    /// volume's.</summary>
    public static int FatVolOfBe(int be)
    {
        if (be == BACKEND_FAT)
            return 0;
        if (be == BACKEND_FATS)
            return 1;
        if (be == BACKEND_FATN)
            return 2;
        return -1;
    }

    public static int FatBeOfVol(int vol)
    {
        if (vol == 1)
            return BACKEND_FATS;
        if (vol == 2)
            return BACKEND_FATN;
        return BACKEND_FAT;
    }

    /// <summary>FatClient.PathVol: the FAT volume of path - a secondary one
    /// under its mount (with its mount path as the prefix to skip), else 0
    /// (the root volume, the path as it is).</summary>
    public static int FatVolOfPath(nint pathPtr)
    {
        int mnt = FindMount(pathPtr);
        int v = FatVolOfBe(GetMountBackend(mnt));
        if (v <= 0)
            return 0;
        return v | (MountTable[mnt].MntPathLen << 8);
    }

    /// <summary>1 if be is a FAT volume's (BACKEND_FAT, BACKEND_FATS, BACKEND_FATN).</summary>
    public static int IsFatBe(int be)
    {
        return FatVolOfBe(be) >= 0 ? 1 : 0;
    }

    /// <summary>The identity backend of the volume FatClient is on now (a
    /// path call routed it, or FatOn): what a cluster it answered names.</summary>
    public static int FatBe()
    {
        return FatBeOfVol(FatClient.Cur);
    }

    /// <summary>The FatClient volume of a FAT backend (and Use it): 1 if be
    /// is one, else 0.</summary>
    public static int FatOn(int be)
    {
        int v = FatVolOfBe(be);
        if (v < 0)
            return 0;
        FatClient.Use(v);
        return 1;
    }

    public static int GetMountBackend(int mnt)
    {
        if (mnt < 0 || mnt >= MAX_MOUNTS)
            return BACKEND_RAM;
        if (MountTable[mnt].MntUsed == 0)
            return BACKEND_RAM;
        int sb = MountTable[mnt].MntSb;
        if (sb < 0 || sb >= MAX_SUPER || SuperBlocks[sb].SbUsed == 0)
            return BACKEND_RAM;
        return SuperBlocks[sb].SbBackend;
    }

    /// <summary>Backend for the root mount (replaces scattered FatClient.IsReady checks at VFS edge).</summary>
    public static int RootBackend()
    {
        return GetMountBackend(RootMount);
    }

    // ---- the secondary volumes: /SATA (FatClient volume 1, BACKEND_FATS) and
    // /NVME (volume 2, BACKEND_FATN) - Volumes. (The USB
    // disk holds the root volume.)

    private static int[] volOff;      // umount: no mount at a lookup any more (mount again does)
    private static long[] volTried;    // Sys.Uptime of the last look for it (+1: 0 = never)
    private const int VolRetryMs = 1000;
    private static int[] volMounts;   // times it was mounted (`test volfs`)

    // the three arrays (a volume each), made at the first use
    private static void VolInit()
    {
        if (volOff != null)
            return;
        volOff = new int[Volumes.Count];
        volTried = new long[Volumes.Count];
        volMounts = new int[Volumes.Count];
    }

    // the mount name's bytes: "SATA", "NVME"
    private static int VolNameByte(int vol, int i)
    {
        if (vol == 1)
            return i == 0 ? 83 : i == 1 ? 65 : i == 2 ? 84 : 65;      // S A T A
        return i == 0 ? 78 : i == 1 ? 86 : i == 2 ? 77 : 69;          // N V M E
    }

    // the secondary volume whose mount name the len bytes at p are (no leading
    // '/', any case), or 0
    private static int VolOfName(nint p, int len)
    {
        if (len != 4)
            return 0;
        int vol = 1;
        while (vol < Volumes.Count)
        {
            int i = 0;
            while (i < 4 && (UserCopy.PathByte(p + i) & ~32) == VolNameByte(vol, i))
                i = i + 1;
            if (i == 4)
                return vol;
            vol = vol + 1;
        }
        return 0;
    }

    /// <summary>SYS_FAT_CRASH 36: n = what | vol &lt;&lt; 8 (vol 1 /SATA, 2
    /// /NVME): 0 its FatClient channel connected, 1 times mounted, 2 mounted
    /// now, 3 / 4 its FAT32 / block server's pid (-1: none running); what 5:
    /// the secondary channels connected (vol ignored); 6: mounted read-only
    /// (FAT32.AskFirst), 7: made read-only again, as at the first look.</summary>
    public static int VolState(int n)
    {
        VolInit();
        int what = n & 255;
        int vol = (n >> 8) & 255;
        if (what == 5)
        {
            int c = 0;
            int v = 1;
            while (v < Volumes.Count)
            {
                c = c + FatClient.Connected(v);
                v = v + 1;
            }
            return c;
        }
        if (vol <= 0 || vol >= Volumes.Count)
            return Capability.Fail(Capability.EINVAL);
        if (what == 0)
            return FatClient.Connected(vol);
        if (what == 1)
            return volMounts[vol];
        if (what == 2)
            return VolMount(vol) >= 0 ? 1 : 0;
        if (what == 3)
            return SVC.Pid(Volumes.FatSvc(vol));
        if (what == 4)
            return SVC.Pid(Volumes.BlockSvc(vol));
        if (what == 6)
            return FatClient.IsReadOnly(vol);
        if (what == 7)
            return FatClient.SetWritable(vol, 1);
        return Capability.Fail(Capability.EINVAL);
    }

    // the mount of secondary volume vol, or -1
    private static int VolMount(int vol)
    {
        int be = FatBeOfVol(vol);
        int m = 0;
        while (m < MAX_MOUNTS)
        {
            if (MountTable[m].MntUsed != 0 && GetMountBackend(m) == be)
                return m;
            m = m + 1;
        }
        return -1;
    }

    /// <summary>VFSServer, before a request with a path: a path under /SATA or
    /// /NVME while that volume is not mounted - it is mounted if its disk is
    /// there now (looked for at most once a VolRetryMs; not after umount).</summary>
    public static void MaybeMountVol(nint pathPtr)
    {
        if (pathPtr == 0)
            return;
        VolInit();
        nint p = pathPtr;
        while (UserCopy.PathByte(p) == 47)
            p = p + 1;
        int len = 0;
        while (len < 5)
        {
            int ch = UserCopy.PathByte(p + len);
            if (ch == 0 || ch == 47)
                break;
            len = len + 1;
        }
        int vol = VolOfName(p, len);
        if (vol == 0 || volOff[vol] != 0 || VolMount(vol) >= 0)
            return;
        long now = Sys.Uptime() + 1;
        if (volTried[vol] != 0 && now - volTried[vol] < VolRetryMs)
            return;
        volTried[vol] = now;
        int lk = VfsLock();
        MountVolNow(vol, 0);
        VfsUnlock(lk);
    }

    // secondary volume vol mounted at its name now: the mount, or -1 + errno
    // (ENODEV: no such volume - no disk, no FAT32 on it - ENOMEM: no slot).
    // rw 1: `mount` asked - also written to; else (a look at a path) a volume
    // that has no journal of Magnos's stays read-only, untouched (FAT32.AskFirst)
    private static int MountVolNow(int vol, int rw)
    {
        VolInit();
        int r = FatClient.Probe(vol);
        FatClient.Use(0);
        if (r == 0)
            return Capability.Fail(Capability.ENODEV);
        int mslot = -1;
        int sslot = -1;
        int i = 0;
        while (i < MAX_MOUNTS)
        {
            if (mslot < 0 && MountTable[i].MntUsed == 0)
                mslot = i;
            i = i + 1;
        }
        i = 0;
        while (i < MAX_SUPER)
        {
            if (sslot < 0 && SuperBlocks[i].SbUsed == 0)
                sslot = i;
            i = i + 1;
        }
        if (mslot < 0 || sslot < 0)
            return Capability.Fail(Capability.ENOMEM);
        if (rw != 0 && FatClient.IsReadOnly(vol) != 0 && FatClient.SetWritable(vol, 0) != 0)
            return -1;
        SuperBlocks[sslot].SbUsed = 1;
        SuperBlocks[sslot].SbId = nextSbId;
        nextSbId = nextSbId + 1;
        SuperBlocks[sslot].SbBackend = FatBeOfVol(vol);
        SuperBlocks[sslot].SbRootKey = 0;
        i = 0;
        while (i < 4)
        {
            MntPaths[mslot * MNT_PATH_LEN + i] = VolNameByte(vol, i);
            i = i + 1;
        }
        MountTable[mslot].MntUsed = 1;
        MountTable[mslot].MntSb = sslot;
        MountTable[mslot].MntPathLen = 4;
        PurgeDentryCache();                         // names under it resolved on the root volume before
        volMounts[vol] = volMounts[vol] + 1;
        Console.Write("vfs: ");
        Console.Write(vol == 1 ? "SATA" : "NVMe");
        Console.Write(" volume mounted at /");
        Console.Write(vol == 1 ? "SATA" : "NVME");
        if (FatClient.IsReadOnly(vol) != 0)
            Console.Write(vol == 1 ? " read-only (mount /SATA: for writing)" : " read-only (mount /NVME: for writing)");
        Console.WriteLine();
        return mslot;
    }

    /// <summary>
    /// Exact-path mount lookup (unlike FindMount's longest-PREFIX match,
    /// used for path resolution) - returns the mount whose own recorded
    /// path is character-for-character (case-insensitive, matching
    /// FindMount's own convention) equal to pathPtr, or -1 if no mount is
    /// registered at exactly that path. Shared by Mount (reject mounting
    /// twice at the identical path) and Unmount (only the exact mount
    /// point may be unmounted, not merely a path somewhere under it).
    /// </summary>
    private static int FindExactMount(nint pathPtr, int len)
    {
        nint p0 = pathPtr;
        if ((UserCopy.PathByte(p0)) == 47)
            p0 = p0 + 1;
        int m = 0;
        while (m < MAX_MOUNTS)
        {
            if (MountTable[m].MntUsed != 0 && MountTable[m].MntPathLen == len)
            {
                int ok = 1;
                int i = 0;
                while (i < len)
                {
                    int a = MntPaths[m * MNT_PATH_LEN + i];
                    int b = UserCopy.PathByte(p0 + i);
                    if (b >= 97 && b <= 122)
                        b = b - 32;
                    if (a >= 97 && a <= 122)
                        a = a - 32;
                    if (a != b)
                    {
                        ok = 0;
                        break;
                    }
                    i = i + 1;
                }
                if (ok != 0)
                    return m;
            }
            m = m + 1;
        }
        return -1;
    }

    /// <summary>
    /// mount(path) - registers a fresh, empty RAM-backed (tmpfs-style) mount
    /// at path, through the same SuperBlock/MountRecord mechanism
    /// Initialize() uses for the boot-time "/TMP" mount. Root ("/") can
    /// never be mounted over. Only BACKEND_RAM: the single FAT32 volume is
    /// already the root mount. CAP_SYS_ADMIN is checked by the kernel's
    /// syscall dispatch table. Returns the new mount index (>= 0), or -1
    /// with errno (EFAULT, EINVAL, EEXIST, ENOMEM, ...).
    /// </summary>
    public static int Mount(nint pathPtr)
    {
        int __vfsLk = VfsLock();

        if (UserAccess.IsValidUserCString(pathPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }

        nint p = pathPtr;
        while ((UserCopy.PathByte(p)) == 47)
            p = p + 1;
        if ((UserCopy.PathByte(p)) == 0)
        {
            int __vr = Capability.Fail(Capability.EINVAL); VfsUnlock(__vfsLk);
            return __vr;
        } // can't mount over "/"

        int len = 0;
        while (len < MNT_PATH_LEN)
        {
            int ch = UserCopy.PathByte(p + len);
            if (ch == 0)
                break;
            len = len + 1;
        }
        if (len >= MNT_PATH_LEN)
        {
            int __vr = Capability.Fail(Capability.EINVAL); VfsUnlock(__vfsLk);
            return __vr;
        } // path too long for MntPaths' fixed slot width

        // a secondary volume mounted read-only at the first look: now for writing
        int at = FindExactMount(pathPtr, len);
        int rvol = VolOfName(p, len);
        if (at >= 0 && rvol != 0 && FatClient.IsReadOnly(rvol) != 0)
        {
            int __vr = FatClient.SetWritable(rvol, 0) != 0 ? -1 : at; VfsUnlock(__vfsLk);
            return __vr;
        }
        if (at >= 0)
        {
            int __vr = Capability.Fail(Capability.EEXIST); VfsUnlock(__vfsLk);
            return __vr;
        } // already a mount at this exact path

        // /SATA, /NVME: a secondary volume (FAT32 on an AHCI / the NVMe disk), not a RAM file system
        int mvol = VolOfName(p, len);
        if (mvol != 0)
        {
            VolInit();
            volOff[mvol] = 0;
            int __vr = MountVolNow(mvol, 1); VfsUnlock(__vfsLk);
            return __vr;
        }

        int mslot = -1;
        int i = 0;
        while (i < MAX_MOUNTS)
        {
            if (MountTable[i].MntUsed == 0)
            {
                mslot = i;
                break;
            }
            i = i + 1;
        }
        if (mslot < 0)
        { int __vr = Capability.Fail(Capability.ENOMEM); VfsUnlock(__vfsLk); return __vr; }

        int sslot = -1;
        i = 0;
        while (i < MAX_SUPER)
        {
            if (SuperBlocks[i].SbUsed == 0)
            {
                sslot = i;
                break;
            }
            i = i + 1;
        }
        if (sslot < 0)
        {
            int __vr = Capability.Fail(Capability.ENOMEM); VfsUnlock(__vfsLk);
            return __vr;
        }

        SuperBlocks[sslot].SbUsed = 1;
        SuperBlocks[sslot].SbId = nextSbId;
        nextSbId = nextSbId + 1;
        SuperBlocks[sslot].SbBackend = BACKEND_RAM;
        SuperBlocks[sslot].SbRootKey = 0;

        int j = 0;
        while (j < len)
        {
            MntPaths[mslot * MNT_PATH_LEN + j] = UserCopy.PathByte(p + j);
            j = j + 1;
        }
        MountTable[mslot].MntUsed = 1;
        MountTable[mslot].MntSb = sslot;
        MountTable[mslot].MntPathLen = len;
        // A name under the new mount point that resolved before it (through
        // the mount below - FAT) is cached with that file's identity, and
        // ResolvePathIdentity takes a cache hit before it looks at the
        // mounts: stat would still see the hidden file. As Unmount does.
        PurgeDentryCache();
        {
            int __vr = mslot; VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    /// <summary>
    /// umount(path) - reverses Mount(): frees the mount and superblock
    /// slot so they can be reused by a future Mount call. Root can never
    /// be unmounted. Path must exactly match a real mount point (not
    /// merely resolve under one) - reuses FindExactMount, same as Mount's
    /// own duplicate check.
    ///
    /// Busy-check: if any OFD was opened through this mount (ofdMount),
    /// returns EBUSY. Open fds keep working only while the mount remains;
    /// after a successful unmount the dentry cache is purged so path
    /// lookups cannot use stale mount routing. Inode/RamFS data is not
    /// destroyed (keys are independent of MountTable).
    /// </summary>
    public static int Unmount(nint pathPtr)
    {
        int __vfsLk = VfsLock();

        if (UserAccess.IsValidUserCString(pathPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }

        nint p = pathPtr;
        while ((UserCopy.PathByte(p)) == 47)
            p = p + 1;
        int len = 0;
        while (len < MNT_PATH_LEN)
        {
            int ch = UserCopy.PathByte(p + len);
            if (ch == 0)
                break;
            len = len + 1;
        }

        int mnt = FindExactMount(pathPtr, len);
        if (mnt < 0)
        {
            int __vr = Capability.Fail(Capability.EINVAL); VfsUnlock(__vfsLk);
            return __vr;
        }
        if (mnt == RootMount)
        {
            int __vr = Capability.Fail(Capability.EINVAL); VfsUnlock(__vfsLk);
            return __vr;
        } // root can never be unmounted

        // POSIX-style busy: refuse if any OFD was opened under this mount.
        if (MountHasOpenFds(mnt) != 0)
        {
            int __vr = Capability.Fail(Capability.EBUSY); VfsUnlock(__vfsLk);
            return __vr;
        }

        int sb = MountTable[mnt].MntSb;
        int uvol = FatVolOfBe(GetMountBackend(mnt));
        if (uvol > 0)
        {
            VolInit();
            volOff[uvol] = 1;
        }                    // not mounted again by a lookup: mount does
        if (sb >= 0 && sb < MAX_SUPER)
            SuperBlocks[sb].SbUsed = 0;
        MountTable[mnt].MntUsed = 0;
        MountTable[mnt].MntSb = 0;
        MountTable[mnt].MntPathLen = 0;
        // Path cache must not keep names that resolved through this mount.
        PurgeDentryCache();
        {
            int __vr = 0; VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    /// <summary>Record which mount an OFD was opened via (for Unmount EBUSY).</summary>
    private static void BindOfdMount(int ofd, nint pathPtr)
    {
        if (ofd < 0 || ofd >= OfdCap)
            return;
        if (pathPtr == 0)
        {
            OfdTable[ofd].ofdMount = -1;
            return;
        }
        OfdTable[ofd].ofdMount = FindMount(pathPtr);
    }

    /// <summary>True if any live OFD was opened under this mount.</summary>
    private static int MountHasOpenFds(int mnt)
    {
        if (mnt < 0 || mnt >= MAX_MOUNTS)
            return 0;
        int i = 0;
        while (i < OfdCap)
        {
            if (OfdTable[i].ofdRefcount > 0 && OfdTable[i].ofdMount == mnt)
                return 1;
            i = i + 1;
        }
        return 0;
    }
}
