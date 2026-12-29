namespace M12.User;

public static partial class VFS
{
    // Owns InodeTable and nextInoNumber, plus permission checks (CheckAccess,
    // Chmod, StatMode). Invariant: one InodeRecord per (backend, key);
    // InoSize is the single canonical size every fd on the file shares;
    // InoRefcount counts the OFDs using it (AcquireInode/ReleaseInode). A slot
    // is not reclaimed at refcount 0 - mode/uid must survive the last close.

    // The inode layer: one InodeRecord is the SINGLE canonical
    // record for one real file, identified by (InoBackend, InoKey) exactly
    // like MetaRecord's key was - a FAT cluster number or a RamFS slot
    // index, collision-free within their own namespace, disambiguated by
    // InoBackend across the two. InoRefcount counts how many live
    // OfdRecords currently point at this inode (AcquireInode/ReleaseInode,
    // the same "shared until the last reference drops" shape as
    // OfdRecord.ofdRefcount and Shm's ShmAttachCount elsewhere in this
    // file/Shm.cs) - unlike those two, a dropped-to-zero inode's SLOT is
    // deliberately NOT freed (InoMode/InoUid must survive after the last fd
    // closes, so a later Chmod/Stat/Open on the same file still sees them -
    // exactly like the old MetaRecord table, whose entries were also never
    // reclaimed). Slot reuse only ever happens by FindInode matching the
    // same (backend,key) again.
    private struct InodeRecord
    {
        public int InoUsed;
        public int InoBackend;
        public int InoKey;
        // File offsets/sizes -> long: the single canonical
        // size now round-trips a real FAT32 file's whole 0..4GiB-1 on-disk
        // range instead of misreading anything >=2GiB as negative - see
        // Servers/Protocol/FatProtocol.cs's lastSize field comment for the actual sign/zero-extend
        // bug this traces back to. RamFS-backed inodes never need the extra
        // range (files there are capped at RamFS.MAX_SIZE) but share the
        // same field since InoSize is meant to be backend-uniform.
        public long InoSize;
        public int InoMode;
        public int InoUid;
        public int InoRefcount;
        // Inode identity / hard links:
        // InoNumber = unique id (never reused while InoUsed!=0; monotonically
        // assigned). InoNlink = directory links; slot freed only when
        // InoRefcount==0 AND InoNlink==0 (see MaybeFreeInode).
        public int InoNumber;
        public int InoNlink;
        // FAT only: the file's directory entry (lba of the directory
        // cluster's first sector + byte offset within that cluster), taken
        // right after the open's own lookup. FAT32 writes the file size
        // there. FAT rename is in place (same slot), so it stays valid; after
        // a delete the slot no longer owns the cluster and FAT32 skips it.
        public int InoDirLba;
        public int InoDirOff;
        // 1 once the file was read to fill a mapping (SYS_PREAD with a page-cache
        // identity): its read()/write() then meet the kernel's cached pages
        // (VOP_PCREAD / VOP_PCWRITE) - other files pay nothing
        public int InoMapped;
        // 1 = its last name is gone while fds hold it (unlink, rename over it):
        // the backend keeps its data and key until the last close
        // (MaybeFreeInode tells it). No name resolves to it (FindInode).
        public int InoOrphan;
        // the modification time (seconds since 1970, unsigned): FAT - the
        // entry's at open, RamFS - the creation; every write sets it to now
        public int InoMtime;
    }

    // a file's time when an open (re)loads it: FAT - its entry's, from the
    // open's own lookup; RamFS - kept (the creation's), else now
    private static int OpenMtime(int backend, int old)
    {
        if (IsFatBe(backend) != 0)
        {
            int t = FatClient.GetLastMtime();
            if (t != 0)
                return t;
        }
        else if (old != 0)
            return old;
        return NowEpoch();
    }

    /// <summary>The wall clock, seconds since 1970 (unsigned), for file
    /// times.</summary>
    public static int NowEpoch()
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_REALTIME, 0, 0);
    }
    private static InodeRecord[] InodeTable;
    private static int nextInoNumber;

    // the inode a NAME with this identity means: never one whose name is gone
    private static int FindInode(int backend, int key)
    {
        int i = 0;
        while (i < InodeCap)
        {
            if (InodeTable[i].InoUsed != 0 && InodeTable[i].InoBackend == backend && InodeTable[i].InoKey == key
                && InodeTable[i].InoOrphan == 0)
                return i;
            i = i + 1;
        }
        return -1;
    }

    // ---- files without a name (unlinked, or renamed over, while open) ----
    // POSIX: the name goes at once, the file with its last fd. The unlink
    // asks the backend to keep the data (and with it the key: no new file
    // gets it), the inode is marked, the last close releases it. A mapping
    // needs no more than that: it is filled whole when it is made and keeps
    // its frames (PageCache.cs) - what it wrote after the last close has no
    // file to go to.

    // an inode fds hold, whether it still has a name or not; -1 = none
    private static int HeldInode(int backend, int key)
    {
        int i = 0;
        while (i < InodeCap)
        {
            if (InodeTable[i].InoUsed != 0 && InodeTable[i].InoBackend == backend && InodeTable[i].InoKey == key
                && InodeTable[i].InoRefcount > 0)
                return i;
            i = i + 1;
        }
        return -1;
    }

    private static void MakeNameless(int ino)
    {
        InodeTable[ino].InoOrphan = 1;
        InodeTable[ino].InoNlink = 0;
        UnbindDentriesOf(ino);
    }

    // FAT32.ELF kept a file without a name (Delete / Rename gave 1, or the
    // walk below found it): the fds' inode follows its entry - or, with no fd
    // on it, it is freed. 1 = held, 0 = freed, -1 = the release failed.
    private static int FatKept()
    {
        int key = FatClient.KeptClus();
        int mi = HeldInode(FatBe(), key);
        if (mi < 0)
        {
            ForgetCached(key);
            return FatClient.ReleaseOrphan(key);
        }
        MakeNameless(mi);
        InodeTable[mi].InoDirLba = FatClient.KeptLba();
        InodeTable[mi].InoDirOff = FatClient.KeptOff();
        return 1;
    }

    /// <summary>The FAT volume was mounted - at boot, by a restarted
    /// FAT32.ELF, by the crash test: of the files it keeps without a name,
    /// those an fd holds stay (also one whose unlink was committed but its
    /// reply lost); the others - every one at boot - are freed. The number
    /// freed. A read that fails stops the walk (it is said; those files stay
    /// for the walk after the next mount) - it is not the end of the list.</summary>
    public static int ReconcileOrphans()
    {
        int freed = 0;
        int i = 0;
        while (FatClient.IsReady() != 0)
        {
            int at = FatClient.OrphanAt(i);
            if (at < 0)
            {
                OrphanWalkFailures = OrphanWalkFailures + 1;
                Console.WriteLine("Vfs: the files deleted while open could not be read (EIO) - left for the next mount");
                break;
            }
            if (at == 0)
                break;
            int kept = FatKept();
            if (kept == 0)
                freed = freed + 1;           // the entry is gone: the next one has its number
            else
            {
                if (kept < 0)
                {
                    OrphanWalkFailures = OrphanWalkFailures + 1;
                    Console.WriteLine("Vfs: a file deleted while open could not be freed (EIO) - left for the next mount");
                }
                i = i + 1;                   // held, or not releasable now: the walk after the next mount
            }
        }
        OrphansFreed = OrphansFreed + freed;
        return freed;
    }

    public static int OrphansFreed;          // by those walks, since boot (`test crashfs`)
    public static int OrphanWalkFailures;    // walks a read failure stopped (`test fserr`)

    /// <summary>SYS_FAT_CRASH 26 (`test fserr` G): the walk after a mount, now.</summary>
    public static int WalkOrphansNow()
    {
        int lk = VfsLock();
        int r = ReconcileOrphans();
        VfsUnlock(lk);
        return r;
    }

    /// <summary>`test vfscontract` (SYS_FAT_CRASH 23): the empty file at path,
    /// not open, loses its cluster as another system's empty file has none
    /// (FAT32.TestUnadopt); what VFS knew of it by that cluster goes.</summary>
    public static int TestUnadopt(nint pathPtr)
    {
        int lk = VfsLock();
        int r;
        if (UserAccess.IsValidUserCString(pathPtr) == 0)
            r = Capability.Fail(Capability.EFAULT);
        else if (ResolvePathIdentity(pathPtr) != 0 || lastInoBackend != BACKEND_FAT)
            r = Capability.Fail(Capability.ENOENT);
        else if (HeldInode(BACKEND_FAT, lastInoKey) >= 0)
            r = Capability.Fail(Capability.EBUSY);
        else
        {
            int key = lastInoKey;
            r = FatClient.TestUnadopt(pathPtr);
            if (r == 0)
            {
                InvalidateDentry(pathPtr);
                FreshFatIdentity(key);
            }
        }
        VfsUnlock(lk);
        return r;
    }

    /// <summary>RAMFS.ELF was restarted with an empty table: a slot number of
    /// before means no file. An inode nobody holds goes; one with fds keeps
    /// them, and they get EIO - never the file that takes the slot.</summary>
    public static void RamRestarted()
    {
        int i = 0;
        while (i < InodeCap)
        {
            if (InodeTable[i].InoUsed != 0 && InodeTable[i].InoBackend == BACKEND_RAM && InodeTable[i].InoKey != RAM_ROOT_KEY)
            {
                UnbindDentriesOf(i);
                InodeTable[i].InoOrphan = 0;
                InodeTable[i].InoNlink = 0;
                InodeTable[i].InoKey = -1;
                if (InodeTable[i].InoRefcount == 0)
                    InodeTable[i].InoUsed = 0;
            }
            i = i + 1;
        }
    }

    /// <summary>Get-or-create an inode for (backend,key) WITHOUT touching
    /// InoRefcount or InoSize - used by the metadata-only paths
    /// (EnsureInodeMeta/Chmod/StatMode/CheckAccess) that need a slot to
    /// persist mode/uid in but never hold an open fd against it. Existing
    /// mode/uid are left untouched if the inode already exists (a later
    /// Chmod must not be silently reset by a subsequent plain lookup).</summary>
    private static int GetOrCreateInodeMeta(int backend, int key, int mode, int uid)
    {
        int i = FindInode(backend, key);
        if (i >= 0)
        {
            BindDentryToInode(i);
            return i;
        }
        i = 0;
        while (i < InodeCap)
        {
            if (InodeTable[i].InoUsed == 0)
            {
                InodeTable[i].InoUsed = 1;
                InodeTable[i].InoBackend = backend;
                InodeTable[i].InoKey = key;
                InodeTable[i].InoSize = 0;
                InodeTable[i].InoMapped = 0;
                InodeTable[i].InoOrphan = 0;
                InodeTable[i].InoMode = mode;
                InodeTable[i].InoUid = uid;
                InodeTable[i].InoRefcount = 0;
                // First directory entry for this identity -> nlink = 1.
                // Link() bumps; Unlink/Rmdir call DropNlink.
                InodeTable[i].InoNlink = 1;
                InodeTable[i].InoNumber = nextInoNumber;
                nextInoNumber = nextInoNumber + 1;
                if (nextInoNumber <= 0)
                    nextInoNumber = 1;
                BindDentryToInode(i);
                return i;
            }
            i = i + 1;
        }
        if (GrowInodes() != 0)
            return GetOrCreateInodeMeta(backend, key, mode, uid);   // takes the first new slot
        return -1;
    }

    /// <summary>
    /// Get-or-create an inode for (backend,key) AND bump InoRefcount by one -
    /// the real "attach a new OfdRecord to this file" primitive Open() uses,
    /// paired with ReleaseInode. `freshSize` is only trusted (written into
    /// InoSize) when InoRefcount is currently 0 - i.e. nothing else has this
    /// file live in memory right now, so re-reading its size from the
    /// backend is both safe and necessary (a metadata-only entry left by
    /// EnsureInodeMeta/Chmod has InoSize=0, not the file's real size). Once
    /// at least one fd already holds this inode open, InoSize is trusted as
    /// the canonical, live-kept-up-to-date value instead - re-reading from
    /// the backend at that point could actually go BACKWARDS relative to an
    /// in-progress writer's not-yet-flushed-to-disk extension.
    /// </summary>
    private static int AcquireInode(int backend, int key, long freshSize, int mode, int uid)
    {
        int i = FindInode(backend, key);
        if (i >= 0)
        {
            // Live open again: refresh size (and time) only if nobody else
            // holds it
            if (InodeTable[i].InoRefcount == 0)
            {
                InodeTable[i].InoSize = freshSize;
                InodeTable[i].InoMtime = OpenMtime(backend, InodeTable[i].InoMtime);
            }
            InodeTable[i].InoRefcount = InodeTable[i].InoRefcount + 1;
            BindDentryToInode(i);
            return i;
        }
        i = 0;
        while (i < InodeCap)
        {
            if (InodeTable[i].InoUsed == 0)
            {
                InodeTable[i].InoUsed = 1;
                InodeTable[i].InoBackend = backend;
                InodeTable[i].InoKey = key;
                InodeTable[i].InoSize = freshSize;
                InodeTable[i].InoMapped = 0;
                InodeTable[i].InoOrphan = 0;
                InodeTable[i].InoMtime = OpenMtime(backend, 0);
                InodeTable[i].InoMode = mode;
                InodeTable[i].InoUid = uid;
                InodeTable[i].InoRefcount = 1;
                InodeTable[i].InoNlink = 1;
                InodeTable[i].InoNumber = nextInoNumber;
                nextInoNumber = nextInoNumber + 1;
                if (nextInoNumber <= 0)
                    nextInoNumber = 1;
                BindDentryToInode(i);
                return i;
            }
            i = i + 1;
        }
        // The table is full (it keeps every file opened since boot: a slot is
        // freed only by unlink): an inode nobody holds goes - no fd, no
        // mapping, at most one name (a RamFS hard link counts here), not a
        // RamFS mount point. It is only cached metadata; the file lives on in
        // its backend and gets a slot again at its next open. Round robin,
        // so the most recently evicted is not the next victim's neighbour
        // every time. With every slot held, -1: the open paths fail ENFILE.
        int n = 0;
        while (n < InodeCap)
        {
            int k = inoEvictHand;
            inoEvictHand = inoEvictHand + 1;
            if (inoEvictHand >= InodeCap)
                inoEvictHand = 0;
            if (InodeTable[k].InoUsed != 0 && InodeTable[k].InoRefcount == 0 && InodeTable[k].InoMapped == 0
                && InodeTable[k].InoNlink <= 1
                && (InodeTable[k].InoBackend != BACKEND_RAM || InodeTable[k].InoKey != RAM_ROOT_KEY))
            {
                UnbindDentriesOf(k);
                inodesEvicted = inodesEvicted + 1;
                InodeTable[k].InoUsed = 0;
                return AcquireInode(backend, key, freshSize, mode, uid);   // takes the free slot k
            }
            n = n + 1;
        }
        // every slot is held (open, mapped or linked): more slots
        if (GrowInodes() != 0)
            return AcquireInode(backend, key, freshSize, mode, uid);
        return -1;
    }

    /// <summary>SYS_FAT_CRASH 16 (`test fserr` F; CAP_SYS_ADMIN): the cached
    /// dentries and inode metadata nobody holds go - each slot the eviction
    /// above could take (no fd, no mapping, at most one name, not a RamFS
    /// mount point), as if VFS had just started: the next lookup of those
    /// paths asks the backend again. The number dropped.</summary>
    public static int DropCaches()
    {
        int __vfsLk = VfsLock();
        int dropped = 0;
        int k = 0;
        while (k < InodeCap)
        {
            if (InodeTable[k].InoUsed != 0 && InodeTable[k].InoRefcount == 0 && InodeTable[k].InoMapped == 0
                && InodeTable[k].InoNlink <= 1
                && (InodeTable[k].InoBackend != BACKEND_RAM || InodeTable[k].InoKey != RAM_ROOT_KEY))
            {
                UnbindDentriesOf(k);
                InodeTable[k].InoUsed = 0;
                dropped = dropped + 1;
            }
            k = k + 1;
        }
        VfsUnlock(__vfsLk);
        return dropped;
    }

    // every inode is held: twice as many (at most INODE_LIMIT); 1 = grown
    private static int GrowInodes()
    {
        if (InodeCap >= INODE_LIMIT)
            return 0;
        int cap = InodeCap * 2;
        if (cap > INODE_LIMIT)
            cap = INODE_LIMIT;
        InodeRecord[] t = new InodeRecord[cap];
        if (t == null)
            return 0;
        int i = 0;
        while (i < InodeCap)
        {
            t[i].InoUsed = InodeTable[i].InoUsed;
            t[i].InoBackend = InodeTable[i].InoBackend;
            t[i].InoKey = InodeTable[i].InoKey;
            t[i].InoSize = InodeTable[i].InoSize;
            t[i].InoMode = InodeTable[i].InoMode;
            t[i].InoUid = InodeTable[i].InoUid;
            t[i].InoRefcount = InodeTable[i].InoRefcount;
            t[i].InoNumber = InodeTable[i].InoNumber;
            t[i].InoNlink = InodeTable[i].InoNlink;
            t[i].InoDirLba = InodeTable[i].InoDirLba;
            t[i].InoDirOff = InodeTable[i].InoDirOff;
            t[i].InoMapped = InodeTable[i].InoMapped;
            t[i].InoOrphan = InodeTable[i].InoOrphan;
            t[i].InoMtime = InodeTable[i].InoMtime;
            i = i + 1;
        }
        InodeTable = t;
        InodeCap = cap;
        inodesGrown = inodesGrown + 1;
        return 1;
    }

    private static int inodesGrown;     // diagnostic

    private static int inoEvictHand;
    private static int inodesEvicted;   // diagnostic
    private static int inodesStale;     // diagnostic: records FreshFatIdentity found on a new entry's cluster

    /// <summary>
    /// A FAT entry was just created on cluster `key` (mkdir, a new file): no
    /// identity can own that cluster yet, so a record still keyed on it is
    /// stale - left by a delete the VFS never saw (crash recovery freeing an
    /// orphan's clusters, fsck repairs, fault injection). Kept, it would
    /// hand the new entry the old one's type and mode: a new directory
    /// stat'ed as a regular file (`test bash` after a full `test all`: chdir
    /// into /VAR/TMP/bm failed). A record nobody holds goes; one an fd still
    /// holds is detached (key -1: it serves its fds, matches no name again).
    /// Its cached pages go too.
    /// </summary>
    private static void FreshFatIdentity(int key)
    {
        if (key <= 0)
            return;
        int i = FindInode(FatBe(), key);
        if (i < 0)
            i = HeldInode(FatBe(), key);     // one without a name (its chain was freed the same way)
        if (i < 0)
            return;
        inodesStale = inodesStale + 1;
        UnbindDentriesOf(i);
        ForgetCached(key);
        if (InodeTable[i].InoRefcount == 0 && InodeTable[i].InoMapped == 0)
            InodeTable[i].InoUsed = 0;
        else
        {
            InodeTable[i].InoKey = -1;
            InodeTable[i].InoOrphan = 0;         // nothing of it is left to release
        }
    }

    /// <summary>Record the FAT directory entry of the file FAT32 just
    /// looked up / created for `ino` (call right after AcquireInode on the
    /// FAT open paths, while that lookup is still FAT32's last one).</summary>
    private static void RememberFatDirEntry(int ino)
    {
        if (ino < 0 || ino >= InodeCap)
            return;
        InodeTable[ino].InoDirLba = FatClient.GetLastDirLba();
        InodeTable[ino].InoDirOff = FatClient.GetLastDirOff();
    }

    private static void MaybeFreeInode(int ino)
    {
        if (ino < 0 || ino >= InodeCap)
            return;
        if (InodeTable[ino].InoUsed == 0)
            return;
        if (InodeTable[ino].InoRefcount != 0)
            return;
        if (InodeTable[ino].InoNlink != 0)
            return;
        // No open FDs and no directory links -> reclaim slot
        int orphan = InodeTable[ino].InoOrphan;
        int backend = InodeTable[ino].InoBackend;
        int key = InodeTable[ino].InoKey;
        InodeTable[ino].InoOrphan = 0;
        InodeTable[ino].InoUsed = 0;
        InodeTable[ino].InoBackend = 0;
        InodeTable[ino].InoKey = 0;
        InodeTable[ino].InoSize = 0;
        InodeTable[ino].InoMode = 0;
        InodeTable[ino].InoUid = 0;
        InodeTable[ino].InoRefcount = 0;
        InodeTable[ino].InoNumber = 0;
        InodeTable[ino].InoNlink = 0;
        InodeTable[ino].InoDirLba = 0;
        InodeTable[ino].InoDirOff = 0;
        // A dentry still naming this slot would hand the NEXT inode to use
        // it (another file, even another backend) to a lookup of the old path:
        // stat("/BIN/ECHO.ELF") came back as /TMP/HELLOC.TMP (`test helloc`,
        // second run in one boot). Unbound, the path resolves through its
        // backend again.
        UnbindDentriesOf(ino);
        // the last fd of a file without a name: the backend frees it now. A
        // release that fails (EIO, a read-only volume) leaves it on the disk
        // for the walk after the next mount (ReconcileOrphans).
        if (orphan != 0 && FatOn(backend) != 0)
        {
            ForgetCached(key);               // first: no late write-back into clusters on their way to another file
            FatClient.ReleaseOrphan(key);
        }
        else if (orphan != 0)
            RamClient.Release(key);
    }

    private static void ReleaseInode(int ino)
    {
        if (ino < 0 || ino >= InodeCap)
            return;
        if (InodeTable[ino].InoRefcount > 0)
            InodeTable[ino].InoRefcount = InodeTable[ino].InoRefcount - 1;
        MaybeFreeInode(ino);
    }

    /// <summary>
    /// Directory unlink: drop one hard link. Slot freed when nlink and
    /// open-refcount both reach zero.
    /// </summary>
    public static void DropNlink(int ino)
    {
        if (ino < 0 || ino >= InodeCap)
            return;
        if (InodeTable[ino].InoUsed == 0)
            return;
        if (InodeTable[ino].InoNlink > 0)
            InodeTable[ino].InoNlink = InodeTable[ino].InoNlink - 1;
        MaybeFreeInode(ino);
    }

    public static int GetInoNumber(int ino)
    {
        if (ino < 0 || ino >= InodeCap)
            return 0;
        if (InodeTable[ino].InoUsed == 0)
            return 0;
        return InodeTable[ino].InoNumber;
    }

    public static int GetInoNlink(int ino)
    {
        if (ino < 0 || ino >= InodeCap)
            return 0;
        if (InodeTable[ino].InoUsed == 0)
            return 0;
        return InodeTable[ino].InoNlink;
    }

    private static void EnsureInodeMeta(nint pathPtr, int isDir)
    {
        if (ResolvePathIdentity(pathPtr) != 0)
            return;
        int mode = MODE_FILE;
        if (isDir > 0)
            mode = MODE_DIR;
        else if (isDir < 0 && IsFatBe(lastInoBackend) != 0 && FindInode(lastInoBackend, lastInoKey) < 0)
        {
            // isDir < 0: the caller (stat, chmod of a path never opened)
            // does not know the type - a directory must not be recorded as
            // a regular file. Not done on the open paths: the lookup RPC
            // replaces the FAT client's last-lookup state open relies on.
            int key = lastInoKey;
            int probe = FatClient.ResolveDir(pathPtr);
            lastInoKey = key;
            // a probe whose read failed (-2) records nothing: guessed as a
            // file, a directory would keep MODE_FILE for as long as its
            // inode metadata lives (the caller finds none: MODE_FILE once,
            // the next stat probes again)
            if (probe == -2)
                return;
            if (probe == 0 && FatClient.GetLastCluster() == key)
                mode = MODE_DIR;
        }
        int uid = Capability.GetEuid(Process.GetCurrentId());
        if (uid < 0)
            uid = 0;
        GetOrCreateInodeMeta(lastInoBackend, lastInoKey, mode, uid);
    }

    // The metadata slot of an existing path whose type the caller does not
    // know, created with the right type (a directory is never recorded as a
    // file); -1 when the path does not resolve or the table is full.
    private static int MetaOfResolved(nint pathPtr)
    {
        EnsureInodeMeta(pathPtr, -1);
        return FindInode(lastInoBackend, lastInoKey);
    }

    /// <summary>
    /// Linux-like access: root/DAC_OVERRIDE always ok; else owner vs other bits.
    /// want: 4=read, 2=write, 1=exec
    /// </summary>
    private static int CheckAccess(nint pathPtr, int want)
    {
        int pid = Process.GetCurrentId();
        int euid = Capability.GetEuid(pid);
        if (euid == 0)
            return 1;
        if (Capability.Has(pid, Capability.CAP_DAC_OVERRIDE) != 0)
            return 1;

        int mode = MODE_FILE;
        int owner = 0;
        if (ResolvePathIdentity(pathPtr) == 0)
        {
            int mi = FindInode(lastInoBackend, lastInoKey);
            if (mi >= 0)
            {
                mode = InodeTable[mi].InoMode;
                owner = InodeTable[mi].InoUid;
            }
        }

        int bits = 0;
        if (euid == owner)
            bits = (mode >> 6) & 7;
        else
            bits = mode & 7;

        if ((want & 4) != 0 && (bits & 4) == 0)
            return 0;
        if ((want & 2) != 0 && (bits & 2) == 0)
            return 0;
        if ((want & 1) != 0 && (bits & 1) == 0)
            return 0;
        return 1;
    }

    /// <summary>chmod(path, mode): mode is permission bits (e.g. 0644); type bits preserved.</summary>
    public static int Chmod(nint pathPtr, int mode)
    {
        int __vfsLk = VfsLock();

        if (UserAccess.IsValidUserCString(pathPtr) == 0)
        { int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk); return __vr; }
        if (ResolvePathIdentity(pathPtr) != 0)
        { int __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk); return __vr; }
        int backend = lastInoBackend;
        int key = lastInoKey;
        int mi = FindInode(backend, key);
        int baseMode = MODE_FILE;
        int uid = Capability.GetEuid(Process.GetCurrentId());
        if (mi >= 0)
        {
            baseMode = InodeTable[mi].InoMode & (S_IFREG | S_IFDIR);
            uid = InodeTable[mi].InoUid;
            // only owner or root
            int euid = Capability.GetEuid(Process.GetCurrentId());
            if (euid != 0 && euid != uid)
            { int __vr = Capability.Fail(Capability.EPERM); VfsUnlock(__vfsLk); return __vr; }
        }
        else
        {
            EnsureInodeMeta(pathPtr, -1);
            mi = FindInode(backend, key);
            if (mi < 0)
            { int __vr = Capability.Fail(Capability.ENOMEM); VfsUnlock(__vfsLk); return __vr; }
            baseMode = InodeTable[mi].InoMode & (S_IFREG | S_IFDIR);
            uid = InodeTable[mi].InoUid;
        }
        int perm = mode & 0xFFF;
        InodeTable[mi].InoMode = baseMode | perm;
        InodeTable[mi].InoUid = uid;
        { int __vr = 0; VfsUnlock(__vfsLk); return __vr; }
    }

    /// <summary>Directory-link count for path (InoNlink), or -1.</summary>
    public static int StatNlink(nint pathPtr)
    {
        int __vfsLk = VfsLock();

        if (UserAccess.IsValidUserCString(pathPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }
        if (ResolvePathIdentity(pathPtr) != 0)
        {
            int __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
            return __vr;
        }
        int mi = FindInode(lastInoBackend, lastInoKey);
        if (mi < 0)
            mi = MetaOfResolved(pathPtr);
        if (mi < 0)
        {
            int __vr = Capability.Fail(Capability.ENOMEM); VfsUnlock(__vfsLk);
            return __vr;
        }
        {
            int __vr = InodeTable[mi].InoNlink; VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    public static int StatMode(nint pathPtr)
    {
        int __vfsLk = VfsLock();

        if (UserAccess.IsValidUserCString(pathPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }
        // Unlike the old PathKey()-based version, this can no longer
        // fabricate a MODE_FILE default for a path that doesn't actually
        // exist - there's no real (backend, inode) identity to hang that
        // guess on. A nonexistent path now correctly fails ENOENT instead.
        if (ResolvePathIdentity(pathPtr) != 0)
        {
            int __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
            return __vr;
        }
        int mi = FindInode(lastInoBackend, lastInoKey);
        if (mi < 0)
        {
            EnsureInodeMeta(pathPtr, -1);
            mi = FindInode(lastInoBackend, lastInoKey);
        }
        if (mi < 0)
        {
            int __vr = MODE_FILE; VfsUnlock(__vfsLk);
            return __vr;
        }
        {
            int __vr = InodeTable[mi].InoMode; VfsUnlock(__vfsLk);
            return __vr;
        }
    }
}
