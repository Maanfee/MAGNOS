namespace M12.User;

public static partial class VFS
{
    // Owns DentryTable/DenNames (the (parent, name) -> inode cache) and
    // lastInoBackend/lastInoKey (the result of the last path resolution).
    // Invariant: an entry is dropped whenever the name stops mapping to that
    // inode (unlink, rename, rmdir, unmount - InvalidateDentry/PurgeDentryCache).

    // Dentry cache: name components under a parent directory.
    // Root is slot 0 (Parent=0, empty name). Path walk is:
    //   / -> root -> child -> ... -> leaf dentry -> InodeTable[Inode]
    // On cache miss, ResolvePathIdentity fills the backend identity and a
    // new dentry is installed so the next Open/Stat hits the cache.
    private struct DentryRecord
    {
        public int DenUsed;
        public int DenParent;   // index into DentryTable; 0 = root
        public int DenInode;    // InodeTable index (-1 if not yet bound)
        public int DenRefcount;
        public int DenIsDir;    // 1 if directory
    }
    private static DentryRecord[] DentryTable;
    private static int[] DenNames; // [den * DNAME_LEN + i]
    private static int lastDentry;

    // The (parent, name) index: FindChildDentry walks one chain instead of
    // the whole table. Every used dentry but the root is in it - linked in
    // AllocDentry, unlinked wherever one is freed (DenUnlink).
    private const int DenBuckets = 1024;       // a power of two
    private static int[] denHead;              // [bucket] first dentry, 0 = none (0 is the root, never in it)
    private static int[] denNext;              // [dentry]
    private static int[] denBucketOf;          // [dentry] its bucket, -1 = not linked

    private static void DenIndexInit()
    {
        denHead = new int[DenBuckets];
        denNext = new int[DenCap];
        denBucketOf = new int[DenCap];
        int i = 0;
        while (i < DenCap)
        {
            denBucketOf[i] = -1;
            i = i + 1;
        }
    }

    // the bucket of (parent, a name of len bytes) - upper case, as stored;
    // only the stored part (DNAME_LEN - 1 bytes) counts, the same for both
    private static int DenHash(int parent, nint namePtr, nint nameLen)
    {
        int h = parent * 31 + 7;
        int i = 0;
        while (i < nameLen && i < DNAME_LEN - 1)
        {
            int b = UserCopy.PathByte(namePtr + i);
            if (b >= 97 && b <= 122)
                b = b - 32;
            h = h * 33 + b;
            i = i + 1;
        }
        return (h & 0x7FFFFFFF) & (DenBuckets - 1);
    }

    private static int DenHashStored(int d)
    {
        int h = DentryTable[d].DenParent * 31 + 7;
        int i = 0;
        while (i < DNAME_LEN - 1 && DenNames[d * DNAME_LEN + i] != 0)
        {
            h = h * 33 + DenNames[d * DNAME_LEN + i];
            i = i + 1;
        }
        return (h & 0x7FFFFFFF) & (DenBuckets - 1);
    }

    private static void DenLink(int d)
    {
        int b = DenHashStored(d);
        denNext[d] = denHead[b];
        denHead[b] = d;
        denBucketOf[d] = b;
    }

    private static void DenUnlink(int d)
    {
        int b = denBucketOf[d];
        if (b < 0)
            return;
        int prev = 0;
        int m = denHead[b];
        while (m != 0 && m != d)
        {
            prev = m;
            m = denNext[m];
        }
        if (m == d)
        {
            if (prev == 0)
                denHead[b] = denNext[d];
            else
                denNext[prev] = denNext[d];
        }
        denNext[d] = 0;
        denBucketOf[d] = -1;
    }

    // the table is full: twice as many (at most DENTRY_LIMIT); 1 = grown
    private static int GrowDentries()
    {
        if (DenCap >= DENTRY_LIMIT)
            return 0;
        int cap = DenCap * 2;
        if (cap > DENTRY_LIMIT)
            cap = DENTRY_LIMIT;
        DentryRecord[] t = new DentryRecord[cap];
        int[] names = new int[cap * DNAME_LEN];
        int[] nx = new int[cap];
        int[] bo = new int[cap];
        if (t == null || names == null || nx == null || bo == null)
            return 0;
        int i = 0;
        while (i < cap)
        {
            bo[i] = -1;
            if (i < DenCap)
            {
                t[i].DenUsed = DentryTable[i].DenUsed;
                t[i].DenParent = DentryTable[i].DenParent;
                t[i].DenInode = DentryTable[i].DenInode;
                t[i].DenRefcount = DentryTable[i].DenRefcount;
                t[i].DenIsDir = DentryTable[i].DenIsDir;
                nx[i] = denNext[i];
                bo[i] = denBucketOf[i];
            }
            else
                t[i].DenInode = -1;
            i = i + 1;
        }
        i = 0;
        while (i < DenCap * DNAME_LEN)
        {
            names[i] = DenNames[i];
            i = i + 1;
        }
        DentryTable = t;
        DenNames = names;
        denNext = nx;
        denBucketOf = bo;
        DenCap = cap;
        return 1;
    }


    // security fix,  re-based onto InodeTable: owner uid +
    // permission bits used to be keyed by PathKey() below - a weak
    // DJB2-style hash of just the first 64 bytes of the path, with
    // FindMeta() never verifying the resolved slot's original path actually
    // matched. Two different paths sharing the same first 64 characters
    // (case-folded) collided 100% of the time, no brute force needed - and
    // DJB2 is a public, non-cryptographic hash, so even beyond that a real
    // collision is trivial to construct deliberately for any pair of paths.
    // For a table that gates read/write/exec by owner uid, that's a real
    // permission-check bypass primitive (process A's chmod/ownership
    // silently applying to process B's file, or vice versa, just by picking
    // a colliding name) - not merely a data-integrity nit.
    //
    // Fixed by keying on the file's actual identity instead of a hash of its
    // name: FAT32's cluster number (stable for the file's lifetime) or
    // RamFS's own slot index - both already small, exact, collision-free
    // identifiers this driver tracks anyway for entirely other reasons.
    // ResolvePathIdentity() below replaces PathKey(); every caller that used
    // to hash the path now resolves it to a real (backend, key) pair
    // through the same Lookup this driver already needed to do to know
    // whether the path exists in the first place.
    private static int lastInoBackend;
    private static int lastInoKey;

    /// <summary>
    /// Resolves pathPtr to its real (backend, key) identity, storing it in
    /// lastInoBackend/lastInoKey. Returns 0 on success, -1 if the path
    /// exists in neither backend (a caller wanting metadata for a path that
    /// might not exist yet, like EnsureInodeMeta after a fresh Create(),
    /// only calls this once that create has already succeeded - see this
    /// driver's callers, all of which resolve/create the real file first).
    /// Pure resolve only - does NOT touch InodeTable (see GetOrCreateInodeMeta/
    /// AcquireInode for the two different "and now give me a slot" needs).
    /// </summary>
    /// <summary>
    /// Walk dentry cache only (no backend, no install). Returns den index or -1.
    /// </summary>
    private static int WalkDentryCache(nint pathPtr)
    {
        if (UserAccess.IsValidUserCString(pathPtr) == 0)
            return -1;
        nint p = pathPtr;
        while ((UserCopy.PathByte(p)) == 47)
            p = p + 1;
        if ((UserCopy.PathByte(p)) == 0)
            return 0;
        int den = 0;
        while (true)
        {
            nint start = p;
            while (true)
            {
                int ch = UserCopy.PathByte(p);
                if (ch == 0 || ch == 47)
                    break;
                p = p + 1;
            }
            nint nameLen = p - start;
            if (nameLen == 0)
                break;
            int child = FindChildDentry(den, start, nameLen);
            if (child < 0)
                return -1;
            den = child;
            if ((UserCopy.PathByte(p)) == 0)
                break;
            while ((UserCopy.PathByte(p)) == 47)
                p = p + 1;
            if ((UserCopy.PathByte(p)) == 0)
                break;
        }
        return den;
    }

    private static int ResolvePathIdentity(nint pathPtr)
    {
        // Dentry cache first (no disk I/O)
        int denHit = WalkDentryCache(pathPtr);
        if (denHit > 0 && DentryTable[denHit].DenInode >= 0)
        {
            int ii = DentryTable[denHit].DenInode;
            if (ii >= 0 && ii < InodeCap && InodeTable[ii].InoUsed != 0)
            {
                lastInoBackend = InodeTable[ii].InoBackend;
                lastInoKey = InodeTable[ii].InoKey;
                lastDentry = denHit;
                return 0;
            }
        }

        int mnt = FindMount(pathPtr);
        int be = GetMountBackend(mnt);
        if (IsFatBe(be) != 0 && FatClient.ReadyFor(pathPtr) != 0)
        {
            // One lookup: LookupAny matches a file, then a directory, in one
            // call (Lookup is the same call - asking again was a second RPC
            // that only hid a failed read behind a retry). -2 = a read
            // failed or an entry is corrupt: EIO, never "absent".
            int ok = FatClient.LookupAny(pathPtr);
            if (ok == -2)
                return Capability.Fail(Capability.EIO);
            if (ok != 0)
            {
                // the root ("/"): LookupAny matches named entries only.
                // ResolveDir returns 0 on success (dir found).
                int rd = FatClient.ResolveDir(pathPtr);
                if (rd == -2)
                    return Capability.Fail(Capability.EIO);
                if (rd != 0)
                    return -1;
            }
            lastInoBackend = be;
            lastInoKey = FatClient.GetLastCluster();
            // another system's empty file (first cluster 0): its own cluster
            // first - 0 would be every such file's identity. One that cannot
            // get one (a full or read-only volume) has none: no inode.
            if (lastInoKey == 0)
            {
                if (FatClient.Adopt(pathPtr) != 0)
                    return -1;
                lastInoKey = FatClient.GetLastCluster();
            }
            return 0;
        }
        // RamFS mount (e.g. /TMP/...): use path relative to mount
        nint rel = pathPtr;
        if (mnt != RootMount && MountTable[mnt].MntPathLen > 0)
        {
            nint scratch = PathScratch();
            if (scratch == 0 || PathRelativeToMount(mnt, pathPtr, scratch, 64) == 0)
                return -1;
            rel = scratch;
        }
        int slot = RamClient.FindByPath(rel);
        if (slot < 0)
            return -1;
        // Hard links share one data owner: inode key is always DataIno,
        // never the directory-name slot index.
        lastInoBackend = BACKEND_RAM;
        lastInoKey = RamClient.DataIno(slot);
        return 0;
    }

    /// <summary>
    /// Drop a cached dentry for path (after unlink/rmdir/rename).
    /// Does NOT touch InoNlink - callers that remove a directory entry
    /// (Unlink/Rmdir) call DropNlink themselves. Mixing the two here
    /// double-dropped nlink on RAM unlink and wrongly decremented on
    /// rename (both paths invalidated).
    /// </summary>
    public static void InvalidateDentry(nint pathPtr)
    {

        int den = WalkDentryCache(pathPtr);
        if (den <= 0)
            return;
        // its descendants go too: a directory renamed (or moved to another
        // parent) leaves no cached child that a reused slot could re-parent
        int d = 1;
        while (d < DenCap)
        {
            if (d != den && DentryTable[d].DenUsed != 0 && DenBelow(d, den) != 0)
            {
                DenUnlink(d);
                DentryTable[d].DenUsed = 0;
                DentryTable[d].DenInode = -1;
                DentryTable[d].DenRefcount = 0;
                DentryTable[d].DenIsDir = 0;
                DenNames[d * DNAME_LEN] = 0;
            }
            d = d + 1;
        }
        DenUnlink(den);
        DentryTable[den].DenUsed = 0;
        DentryTable[den].DenInode = -1;
        DentryTable[den].DenRefcount = 0;
        DentryTable[den].DenIsDir = 0;
        int ni = 0;
        while (ni < DNAME_LEN)
        {
            DenNames[den * DNAME_LEN + ni] = 0;
            ni = ni + 1;
        }
    }

    // 1 if dentry d lies below dentry top (its parent chain reaches top)
    private static int DenBelow(int d, int top)
    {
        int p = DentryTable[d].DenParent;
        int steps = 0;
        while (p > 0 && steps < DenCap)
        {
            if (p == top)
                return 1;
            p = DentryTable[p].DenParent;
            steps = steps + 1;
        }
        return 0;
    }

    private static void DenPutName(int den, nint namePtr, int nameLen)
    {
        int i = 0;
        while (i < DNAME_LEN)
        {
            DenNames[den * DNAME_LEN + i] = 0;
            i = i + 1;
        }
        i = 0;
        while (i < nameLen && i < DNAME_LEN - 1)
        {
            int b = UserCopy.PathByte(namePtr + i);
            if (b >= 97 && b <= 122)
                b = b - 32;
            DenNames[den * DNAME_LEN + i] = b;
            i = i + 1;
        }
    }

    private static int DenNameEq(int den, nint namePtr, nint nameLen)
    {
        int i = 0;
        while (i < nameLen && i < DNAME_LEN - 1)
        {
            int a = DenNames[den * DNAME_LEN + i];
            int b = UserCopy.PathByte(namePtr + i);
            if (b >= 97 && b <= 122)
                b = b - 32;
            if (a != b)
                return 0;
            i = i + 1;
        }
        if (nameLen >= DNAME_LEN)
            return 0;
        if (DenNames[den * DNAME_LEN + nameLen] != 0)
            return 0;
        return 1;
    }

    private static int FindChildDentry(int parent, nint namePtr, nint nameLen)
    {
        int i = denHead[DenHash(parent, namePtr, nameLen)];
        while (i != 0)
        {
            if (DentryTable[i].DenUsed != 0 && DentryTable[i].DenParent == parent
                && DenNameEq(i, namePtr, nameLen) != 0)
                return i;
            i = denNext[i];
        }
        return -1;
    }

    private static int AllocDentry(int parent, nint namePtr, int nameLen, int ino, int isDir)
    {
        int i = 1;
        while (i < DenCap)
        {
            if (DentryTable[i].DenUsed == 0)
            {
                DentryTable[i].DenUsed = 1;
                DentryTable[i].DenParent = parent;
                DentryTable[i].DenInode = ino;
                DentryTable[i].DenRefcount = 1;
                DentryTable[i].DenIsDir = isDir;
                DenPutName(i, namePtr, nameLen);
                DenLink(i);
                return i;
            }
            i = i + 1;
        }
        if (GrowDentries() != 0)
            return AllocDentry(parent, namePtr, nameLen, ino, isDir);   // takes the first new one
        // Table full (at DENTRY_LIMIT): the dentry cache is pure acceleration - drop every
        // non-root entry. The caller's parent was dropped too, so nothing is
        // inserted under it (a later entry would reuse that slot and adopt
        // this child under a different name - a directory then resolved to
        // some file's inode after long runs): -2, the caller walks again.
        PurgeDentryCache();
        return -2;
    }

    /// <summary>
    /// Walk pathPtr through the dentry cache. Creates missing dentries via
    /// ResolvePathIdentity on path prefixes. Returns dentry index, or -1.
    /// Sets lastDentry, lastInoBackend, lastInoKey. Root path -> dentry 0.
    /// </summary>
    public static int LookupPath(nint pathPtr)
    {
        int r = LookupPathOnce(pathPtr);
        if (r == -2)
            r = LookupPathOnce(pathPtr);     // the cache was purged mid-walk: once more, from the root
        if (r < 0)
            return -1;
        return r;
    }

    private static int LookupPathOnce(nint pathPtr)
    {
        lastDentry = 0;
        if (UserAccess.IsValidUserCString(pathPtr) == 0)
            return -1;

        nint p = pathPtr;
        // skip leading '/'
        while ((UserCopy.PathByte(p)) == 47)
            p = p + 1;
        if ((UserCopy.PathByte(p)) == 0)
        {
            lastDentry = 0;
            return 0;
        }

        int den = 0;
        while (true)
        {
            nint start = p;
            while (true)
            {
                int ch = UserCopy.PathByte(p);
                if (ch == 0 || ch == 47)
                    break;
                p = p + 1;
            }
            int nameLen = (int)(p - start);
            if (nameLen == 0)
                break;

            int child = FindChildDentry(den, start, nameLen);
            if (child < 0)
            {
                // Resolve prefix pathPtr[0 .. p) on scratch
                nint scratch = PathScratchDest();
                int prefixLen = (int)(p - pathPtr);
                if (scratch == 0 || CopyPathPrefix(scratch, pathPtr, prefixLen) == 0)
                {
                    // fallback: full path identity once
                    if (ResolvePathIdentity(pathPtr) != 0)
                        return -1;
                    int inoFb = FindInode(lastInoBackend, lastInoKey);
                    if (inoFb < 0)
                        inoFb = MetaOfResolved(pathPtr);
                    child = AllocDentry(den, start, nameLen, inoFb, 0);
                    if (child < 0)
                        return child;
                    lastDentry = child;
                    return child;
                }
                if (ResolvePathIdentity(scratch) != 0)
                    return -1;
                int isDir = 0;
                int mode = MODE_FILE;
                // If more components remain, this must be a directory
                int rest = UserCopy.PathByte(p);
                if (rest == 47)
                {
                    isDir = 1;
                    mode = MODE_DIR;
                }
                else if (rest == 0)
                {
                    // leaf: probe as dir for Stat of directories. A probe
                    // whose read failed (-2) caches nothing: as a file, a
                    // directory would stay MODE_FILE in the dentry cache
                    int probe = FatClient.ReadyFor(scratch) != 0 ? FatClient.ResolveDir(scratch) : -1;
                    if (probe == -2)
                    {
                        Capability.Fail(Capability.EIO);
                        return -1;
                    }
                    if (probe == 0)
                    {
                        isDir = 1;
                        mode = MODE_DIR;
                    }
                }
                int ino = GetOrCreateInodeMeta(lastInoBackend, lastInoKey, mode, Capability.GetEuid(Process.GetCurrentId()));
                if (ino < 0)
                    return -1;
                child = AllocDentry(den, start, nameLen, ino, isDir);
                if (child < 0)
                    return child;
            }
            den = child;
            if ((UserCopy.PathByte(p)) == 0)
                break;
            // skip '/'
            while ((UserCopy.PathByte(p)) == 47)
                p = p + 1;
            if ((UserCopy.PathByte(p)) == 0)
                break;
        }

        lastDentry = den;
        if (den > 0 && DentryTable[den].DenInode >= 0)
        {
            int ino = DentryTable[den].DenInode;
            lastInoBackend = InodeTable[ino].InoBackend;
            lastInoKey = InodeTable[ino].InoKey;
        }
        return den;
    }

    /// <summary>
    /// Point the current lastDentry (if any) at inode index. Idempotent.
    /// Keeps path?inode cache coherent without touching nlink.
    /// </summary>
    /// <summary>A new request (VfsServer.Dispatch): no dentry is "last" yet.
    /// AcquireInode binds the inode to lastDentry, and a request that never
    /// looks its path up (open with O_CREAT skips LookupPath) used to bind
    /// the PREVIOUS request's dentry: open("/TMP/HELLOC.TMP", O_CREAT) right
    /// after stat("/BIN/ECHO.ELF") made ECHO.ELF's dentry name the RamFS
    /// file (`test helloc`, second run in one boot).</summary>
    public static void BeginRequest()
    {
        lastDentry = 0;
    }

    private static void BindDentryToInode(int inoIndex)
    {
        if (lastDentry <= 0 || lastDentry >= DenCap)
            return;
        if (inoIndex < 0 || inoIndex >= InodeCap)
            return;
        if (DentryTable[lastDentry].DenUsed == 0)
            return;
        DentryTable[lastDentry].DenInode = inoIndex;
    }

    /// <summary>Drop every non-root dentry so path?inode cache cannot outlive a mount.</summary>
    /// <summary>FatClient.Remount(): every cached name -> inode binding may be stale.</summary>
    public static void PurgeDentriesAfterRemount()
    {
        int lk = VfsLock();
        PurgeDentryCache();
        VfsUnlock(lk);
    }

    private static void UnbindDentriesOf(int ino)
    {
        int di = 1;
        while (di < DenCap)
        {
            if (DentryTable[di].DenUsed != 0 && DentryTable[di].DenInode == ino)
                DentryTable[di].DenInode = -1;
            di = di + 1;
        }
    }

    private static void PurgeDentryCache()
    {
        int di = 1;
        while (di < DenCap)
        {
            if (DentryTable[di].DenUsed != 0)
            {
                DentryTable[di].DenUsed = 0;
                DentryTable[di].DenInode = -1;
                DentryTable[di].DenRefcount = 0;
                DentryTable[di].DenIsDir = 0;
                DentryTable[di].DenParent = 0;
                int ni = 0;
                while (ni < DNAME_LEN)
                {
                    DenNames[di * DNAME_LEN + ni] = 0;
                    ni = ni + 1;
                }
            }
            denNext[di] = 0;
            denBucketOf[di] = -1;
            di = di + 1;
        }
        int b = 0;
        while (b < DenBuckets)
        {
            denHead[b] = 0;                     // the index is empty with the table
            b = b + 1;
        }
    }
}
