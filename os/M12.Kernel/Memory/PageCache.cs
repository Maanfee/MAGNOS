namespace M12.Kernel;
using X64 = M12.Arch.Common.X64;

/// <summary>
/// The page cache behind MAP_SHARED file mappings.
///
/// One entry per (file, page): the frame every process that maps that page
/// of that file shares. A file is named by the VFS server's identity for it
/// (VR reply aux of the SYS_PREAD that filled the mapping: backend << 28 |
/// key - for FAT the file's first cluster), so unrelated processes mapping
/// the same file meet on the same frames, and a write through one mapping
/// is seen at once by every other.
///
/// Ownership (Memory's frame contract): the cache holds ONE reference to
/// each entry's frame (Holds - Memory.Verify counts it); every PTE mapping
/// it holds one more. An entry goes when only the cache still holds the
/// frame and it is clean (Trim).
///
/// Write-back: the CPU sets a PTE's Dirty bit on the first write.
/// CollectDirty moves Dirty bits into the entries (munmap, msync, process
/// teardown - while the address space is still mapped); the VFS server
/// then pulls each dirty page (VOP_WBNEXT: header + 4 KB copy) and writes
/// it to the file by its identity, within the file's known size - a mapping
/// never grows a file (Linux) - and confirms (VOP_WBDONE). msync(MS_SYNC)
/// is a request the server answers once the pages are written; munmap,
/// exit and MS_ASYNC only wake it (Process.FsKickWriteback). So the file
/// has the data after msync(MS_SYNC) returns, and soon after munmap / exit
/// - also of a killed process (its dirty pages were collected at teardown).
///
/// One cache with read()/write(): the VFS server marks a FAT
/// file's inode once it was read to fill a mapping; from then on its write()
/// also updates the cached pages (VOP_PCWRITE, WriteThrough) and its read()
/// takes the cached pages' bytes (VOP_PCREAD, ReadOverlay - the frames are
/// always newest). Write-back stays the one path to the disk for mapped
/// changes. Delete and truncate (O_TRUNC, a native whole-file write) drop
/// the file's pages (Forget): FAT gives a truncated or new file other
/// clusters, so a late write-back could otherwise hit another file.
/// </summary>
public static class PageCache
{
    // Entries: no fixed table (the model of docs/EN/ProcessList.md) - 1024 to
    // start, doubled when a mapping needs more than the free ones (after Trim
    // dropped every clean page nobody maps), up to ENTRY_LIMIT or a quarter of
    // RAM, whichever is less (Limit). It was a fixed 1024 pages (4 MB).
    public const int ENTRIES_AT_BOOT = 1024;
    public const int ENTRY_LIMIT = 65536;      // 256 MB of cached pages
    private static int Cap;                    // entries made
    private static int growths;                // Grow runs (diagnostic)
    /// <summary>Bit 27 of a SYS_PREAD reply's aux: the fd was opened for
    /// writing (not part of the file's identity).</summary>
    public const int WRITABLE = 0x08000000;
    private const int HDR = 16;                 // VOP_WBNEXT header: ident, page, len, entry

    private static int[] ident;                 // 0 = free entry
    private static int[] page;                  // page index in the file
    private static long[] frame;
    private static int[] dirty;
    // [entry] the largest size its file is known to have (from the reads that
    // filled mappings of it): write-back stops there. Kept on every entry of
    // the file (all equal - NoteSize) instead of in a table of files: it
    // cannot run out, and it goes with the file's last entry. (A fixed
    // table of 64 files did run out - a 65th file's dirty pages then
    // looked "past the end" and were dropped unwritten; found in review.)
    private static long[] esize;
    private static int wbBugs;             // a dirty entry with nothing in the file to write: never expected
    private static int dirtyCount;
    // [entry] its change generation: every change of the page's bytes the
    // cache learns of (a Dirty bit collected - also of an entry dirty
    // already -, a write() through it) moves it on. A write-back carries
    // the generation it copied (WbNext's token); WbDone cleans the entry
    // only if nothing changed since - a write that came while the copy was
    // on its way to the disk keeps the page dirty and it is written again.
    // (Before, one dirty bit: a second msync's change collected during the
    // first write-back was cleaned by the first WbDone and never written.)
    // The token cannot carry the whole generation: a 15-bit copy of it came
    // back equal after 32768 changes and a stale write-back cleaned a
    // changed page (found in review). So the kernel keeps the generation the
    // latest copy had, in full (wbGen, 64 bits - it never wraps). A token is
    // a number of its own: one global counter from 1 that never wraps
    // (nextToken; exhausted: WbNext fails, no token is ever issued twice),
    // the entry it names kept in liveTokens. (It used to be entry | a 15-bit
    // per-entry sequence: one copy held back while 32768 more of the same
    // entry were taken and completed came back to the same number - the
    // older completion then passed for the newer one; found in review.)
    // Only the entry's latest copy (latestToken) may clean, and only if the
    // generation is still that copy's. At most WbInFlightMax copies of one
    // entry are out at once (wbOut; WbNext skips it past that) - a bound on
    // liveTokens, no longer needed for uniqueness.
    private static long[] gen;
    private static long[] wbGen;
    private static int[] latestToken;
    private static int[] wbOut;
    // [entry] 1 = dropped (Forget) while copies of it were still out: the slot
    // goes back to the free stack only when the last of them completes, so
    // an open token never names a slot another page has taken
    private static int[] draining;
    // [entry] 1 = a page of a private file mapping's fill (AdoptPrivate: a
    // library ld.so maps at every program start) - Trim keeps it with nobody
    // mapping it, so the next start finds it; at most KeepMax of them, and
    // TrimAll (the cache needs room) drops them too
    private static int[] keep;
    private static int keptCount;
    public const int KeepMax = 8192;           // 32 MB of library pages
    // the tokens handed out and not completed yet (WbNext -> WbDone), each
    // with its entry: a completion counts only for a live token, once - a
    // repeated, never issued or stale one changes nothing (found in review:
    // wbOut fell for any token naming the entry). A slot is reused only once
    // all its tokens are back (draining).
    private static M12.CoreLib.IntMap<int> liveTokens;
    private static int nextToken = 1;          // tokens 1 .. int.MaxValue, each once
    private static int tokenRejects;
    private const int WbInFlightMax = 0x7FFF;
    private static int copyFailNext;           // PI_PC_COPYFAIL: WbNext copies that fail (tests)
    private static int slowNext;               // PI_PC_SLOW: write-backs the server delays (tests)

    // Indexes, so no lookup scans the table (CollectDirty runs per page with
    // interrupts off; a large munmap was Cap steps a page): entries chained
    // by frame (FindFrame) and by (file, page) (Find), and a stack of free
    // entries. An entry is linked in Adopt and unlinked in Drop - the only
    // two places one is created or removed.
    private const int Buckets = 4096;          // a power of two (chains of ~16 at ENTRY_LIMIT)
    private static int[] frameHead;            // [bucket] first entry, -1 none
    private static int[] frameNext;            // [entry]
    private static int[] keyHead;
    private static int[] keyNext;
    private static int[] freeStack;
    private static int freeTop;                // free entries on the stack

    private static void Ensure()
    {
        if (ident != null)
            return;
        Cap = ENTRIES_AT_BOOT;
        ident = new int[Cap];
        page = new int[Cap];
        frame = new long[Cap];
        dirty = new int[Cap];
        esize = new long[Cap];
        gen = new long[Cap];
        wbGen = new long[Cap];
        latestToken = new int[Cap];
        wbOut = new int[Cap];
        draining = new int[Cap];
        keep = new int[Cap];
        liveTokens = new M12.CoreLib.IntMap<int>(64);
        frameHead = new int[Buckets];
        frameNext = new int[Cap];
        keyHead = new int[Buckets];
        keyNext = new int[Cap];
        freeStack = new int[Cap];
        int b = 0;
        while (b < Buckets)
        {
            frameHead[b] = -1;
            keyHead[b] = -1;
            b = b + 1;
        }
        int i = 0;
        while (i < Cap)
        {
            freeStack[i] = Cap - 1 - i;            // entry 0 on top
            i = i + 1;
        }
        freeTop = Cap;
    }

    private static int FrameBucket(long phys)
    {
        return (int)(phys >> 12) & (Buckets - 1);
    }

    private static int KeyBucket(int id, int pg)
    {
        return (id ^ (pg * 40503)) & (Buckets - 1);
    }

    // entry e (ident / page / frame set) into both chains
    private static void Link(int e)
    {
        int fb = FrameBucket(frame[e]);
        frameNext[e] = frameHead[fb];
        frameHead[fb] = e;
        int kb = KeyBucket(ident[e], page[e]);
        keyNext[e] = keyHead[kb];
        keyHead[kb] = e;
    }

    // entry e out of both chains (before its fields are cleared)
    private static void Unlink(int e)
    {
        int fb = FrameBucket(frame[e]);
        if (frameHead[fb] == e)
            frameHead[fb] = frameNext[e];
        else
        {
            int p = frameHead[fb];
            while (p >= 0 && frameNext[p] != e)
                p = frameNext[p];
            if (p >= 0)
                frameNext[p] = frameNext[e];
        }
        int kb = KeyBucket(ident[e], page[e]);
        if (keyHead[kb] == e)
            keyHead[kb] = keyNext[e];
        else
        {
            int q = keyHead[kb];
            while (q >= 0 && keyNext[q] != e)
                q = keyNext[q];
            if (q >= 0)
                keyNext[q] = keyNext[e];
        }
    }

    /// <summary>1 if phys is a cached frame (the cache's reference), else 0.</summary>
    public static int Holds(long phys)
    {
        if (ident == null)
            return 0;
        if (FindFrame(phys) >= 0)
            return 1;
        return 0;
    }

    private static int FindFrame(long phys)
    {
        int e = frameHead[FrameBucket(phys)];
        while (e >= 0)
        {
            if (frame[e] == phys)
                return e;
            e = frameNext[e];
        }
        return -1;
    }

    private static int Find(int id, int pg)
    {
        int e = keyHead[KeyBucket(id, pg)];
        while (e >= 0)
        {
            if (ident[e] == id && page[e] == pg)
                return e;
            e = keyNext[e];
        }
        return -1;
    }

    // the most entries the cache may have: ENTRY_LIMIT, at most a quarter of RAM
    private static int Limit()
    {
        long q = (long)Memory.InstalledFrames / 4;
        if (q < ENTRY_LIMIT)
            return (int)q;
        return ENTRY_LIMIT;
    }

    // every entry is in use: twice as many (at most Limit); the new ones go on
    // the free stack. 1 = grown. (A syscall: interrupts off - CollectDirty,
    // the only user from a fault path, never sees a half-grown table.)
    private static int Grow()
    {
        int lim = Limit();
        if (Cap >= lim)
            return 0;
        int cap = Cap * 2;
        if (cap > lim)
            cap = lim;
        int[] fs = Process.GrowInts(freeStack, cap);
        if (fs == null)
            return 0;
        int[] nident = Process.GrowInts(ident, cap);
        int[] npage = Process.GrowInts(page, cap);
        long[] nframe = Process.GrowLongs(frame, cap);
        int[] ndirty = Process.GrowInts(dirty, cap);
        long[] nesize = Process.GrowLongs(esize, cap);
        long[] ngen = Process.GrowLongs(gen, cap);
        long[] nwbGen = Process.GrowLongs(wbGen, cap);
        int[] nlatestToken = Process.GrowInts(latestToken, cap);
        int[] nwbOut = Process.GrowInts(wbOut, cap);
        int[] ndraining = Process.GrowInts(draining, cap);
        int[] nkeep = Process.GrowInts(keep, cap);
        int[] nframeNext = Process.GrowInts(frameNext, cap);
        int[] nkeyNext = Process.GrowInts(keyNext, cap);
        if (nident == null || npage == null || nframe == null || ndirty == null || nesize == null || ngen == null || nwbGen == null || nlatestToken == null || nwbOut == null || ndraining == null || nkeep == null || nframeNext == null || nkeyNext == null)
            return 0;                       // no memory: every table as it was
        ident = nident;
        page = npage;
        frame = nframe;
        dirty = ndirty;
        esize = nesize;
        gen = ngen;
        wbGen = nwbGen;
        latestToken = nlatestToken;
        wbOut = nwbOut;
        draining = ndraining;
        keep = nkeep;
        frameNext = nframeNext;
        keyNext = nkeyNext;
        freeStack = fs;
        int i = cap - 1;
        while (i >= Cap)
        {
            freeStack[freeTop] = i;             // the lowest new entry on top
            freeTop = freeTop + 1;
            i = i - 1;
        }
        Cap = cap;
        growths = growths + 1;
        return 1;
    }

    private static int FreeEntry()
    {
        if (freeTop <= 0)
            return -1;
        freeTop = freeTop - 1;
        return freeStack[freeTop];
    }

    // the size file id is known to have (0 = no entry of it yet)
    private static long KnownSize(int id)
    {
        long s = 0;
        int i = 0;
        while (i < Cap)
        {
            if (ident[i] == id && esize[i] > s)
                s = esize[i];
            i = i + 1;
        }
        return s;
    }

    // every entry of file id learns its size (it only grows)
    private static void NoteSize(int id, long size)
    {
        int i = 0;
        while (i < Cap)
        {
            if (ident[i] == id && esize[i] < size)
                esize[i] = size;
            i = i + 1;
        }
    }

    /// <summary>Dirty entries that had nothing to write (0 expected).</summary>
    public static int WritebackBugs() { return wbBugs; }

    /// <summary>
    /// A MAP_SHARED file mapping [at, at+len) of cr3 was just filled with
    /// the file's bytes from offset off (got = bytes read, short at EOF)
    /// into private pages. Each page within the file becomes the cached
    /// frame of (id, page): an existing entry's frame replaces the private
    /// copy, else the private frame becomes the entry. Pages wholly past the
    /// end of the file are unmapped (an access faults - SIGBUS, as Linux).
    /// pteFlags: the final protection (Present | User | NX | Writable).
    /// 0, or -1 if the cache is full (ENOMEM; the caller unmaps).
    /// </summary>
    public static int Adopt(long cr3, long at, int len, long off, int id, int got, int pteFlags)
    {
        Ensure();
        int pages = (len + Memory.FrameSize - 1) / Memory.FrameSize;
        int inFile = (got + Memory.FrameSize - 1) / Memory.FrameSize;
        // room first (all-or-nothing): one free entry per page not cached yet
        // - and every page that becomes a new entry must have the private
        // frame the read just filled (a missing one would put physical 0 in
        // the cache and in the mapping); nothing has changed yet when this fails
        int need = NewEntries(cr3, at, off, id, inFile);
        if (need > freeTop)
        {
            TrimAll();                              // clean entries nobody maps any more: free them first
            need = NewEntries(cr3, at, off, id, inFile);   // Trim may have dropped one of these pages' entries
        }
        while (need > freeTop && Grow() != 0)
        {
        }
        if (need < 0 || need > freeTop)
            return -1;
        int k = 0;
        long known = KnownSize(id);
        if (off + got > known)
            known = off + got;
        NoteSize(id, known);
        k = 0;
        while (k < pages)
        {
            long va = at + k * Memory.FrameSize;
            long priv = AddressSpace.Translate(cr3, va);
            if (k >= inFile)
            {
                if (priv != 0)
                {
                    AddressSpace.Unmap(cr3, va);    // every CPU's entry dropped (shootdown) ...
                    Memory.ReleaseFrame(priv);      // ... before the frame can be someone else's
                }
                k = k + 1;
                continue;
            }
            int pg = (int)(off / Memory.FrameSize) + k;
            int e = Find(id, pg);
            long use;
            long drop = 0;
            if (e >= 0)
            {
                use = frame[e];
                Memory.RetainFrame(use);            // this PTE's reference
                drop = priv;                        // the private copy goes - after the unmap below
            }
            else
            {
                e = FreeEntry();                    // there is one: counted above
                use = priv;                         // nonzero: checked above
                ident[e] = id;
                page[e] = pg;
                frame[e] = use;
                dirty[e] = 0;
                esize[e] = known;
                gen[e] = gen[e] + 1;                // a reused slot: no older token can clean it
                latestToken[e] = 0;                 // nor match the latest copy (wbOut is kept)
                Link(e);
                Memory.RetainFrame(use);            // the cache's own; the PTE keeps the one it had
            }
            AddressSpace.Unmap(cr3, va);
            AddressSpace.Map(cr3, va, use, pteFlags | Paging.Shared);
            if (drop != 0)
                Memory.ReleaseFrame(drop);          // no CPU reaches it any more (Unmap shot it down)
            k = k + 1;
        }
        return 0;
    }

    // ---- private file mappings (MAP_PRIVATE: ld.so mapping a library) ----
    // A private mapping of a cached file page maps the cached frame copy-on-
    // write - as on Linux: a write copies, the file and every other mapper
    // keep the page. Before, every such mapping was read into fresh pages:
    // ld.so's mappings of libc.so.6 (~4 MB) on every start of a dynamic
    // program, 12 of its 17 ms (`test spawnbench`, profile).

    /// <summary>
    /// VOP_PCMAP: if every page of file id from off for len bytes is cached,
    /// those frames replace the pages of cr3 at [at, at + len rounded up) -
    /// copy-on-write where the page may be written, its User and NX kept -
    /// and 1; else 0 and nothing changed (the server reads instead).
    /// </summary>
    public static int MapCached(long cr3, long at, long off, int len, int id)
    {
        if (ident == null || id == 0 || len <= 0 || (off & 4095) != 0 || (at & 4095) != 0)
            return 0;
        int pages = (len + Memory.FrameSize - 1) / Memory.FrameSize;
        int pg0 = (int)(off / Memory.FrameSize);
        // every page cached, and every page of the mapping still the zero frame
        // a fresh mapping has (anything else: the server reads, as before)
        long zero = VMA.GetZeroFrame();
        int k = 0;
        while (k < pages)
        {
            long p = AddressSpace.ReadPte(cr3, at + k * Memory.FrameSize);
            if (Find(id, pg0 + k) < 0 || p == 0 || (p & Paging.PhysMask) != zero)
                return 0;
            k = k + 1;
        }
        // Each entry rewritten in place, one flush for them all (was an
        // Unmap - a walk and a shootdown - and a Map, another walk, a page:
        // `test spawnbench` profile, mmap). The old page's frame is released
        // only after the flush: no CPU may still reach it then.
        k = 0;
        while (k < pages)
        {
            long slot = AddressSpace.PteSlot(cr3, at + k * Memory.FrameSize);
            long use = frame[Find(id, pg0 + k)];
            long pte = Memory.ReadU64(slot);
            long entry = use | Paging.Present | (pte & Paging.User) | (pte & Paging.NxBit);
            if ((pte & (Paging.Writable | Paging.Cow)) != 0)
                entry = entry | Paging.Cow;
            Memory.RetainFrame(use);                    // this PTE's reference
            Memory.WriteU64(slot, entry);
            k = k + 1;
        }
        AddressSpace.FlushSpace(cr3);
        k = 0;
        while (k < pages)
        {
            Memory.ReleaseFrame(zero);                  // each replaced PTE's reference to it
            k = k + 1;
        }
        return 1;
    }

    /// <summary>
    /// A private file mapping [at, at + len) of cr3 was just filled by a
    /// read of file id from off (got bytes): each page within the file that
    /// is not cached yet becomes the cached frame of (id, page) - the
    /// mapping keeps it, copy-on-write - so the next mapping of it needs no
    /// read (MapCached). Best effort: no free entry, the page stays private.
    /// </summary>
    public static void AdoptPrivate(long cr3, long at, int len, long off, int id, int got)
    {
        if (id == 0 || got <= 0 || (off & 4095) != 0 || (at & 4095) != 0)
            return;
        Ensure();
        int pages = (len + Memory.FrameSize - 1) / Memory.FrameSize;
        int inFile = (got + Memory.FrameSize - 1) / Memory.FrameSize;
        if (inFile < pages)
            pages = inFile;
        long known = KnownSize(id);
        if (off + got > known)
        {
            known = off + got;
            NoteSize(id, known);
        }
        int madeCow = 0;
        long zero = VMA.GetZeroFrame();
        int k = 0;
        while (k < pages)
        {
            long va = at + k * Memory.FrameSize;
            int pg = (int)(off / Memory.FrameSize) + k;
            long phys = AddressSpace.Translate(cr3, va);
            if (phys == 0 || phys == zero || Find(id, pg) >= 0)
            {
                k = k + 1;                              // nothing read there, or cached already
                continue;
            }
            if (freeTop <= 0)
            {
                TrimAll();
                if (freeTop <= 0 && Grow() == 0)
                    break;                          // full: the rest stay private
            }
            int e = FreeEntry();
            ident[e] = id;
            page[e] = pg;
            frame[e] = phys;
            dirty[e] = 0;
            esize[e] = known;
            gen[e] = gen[e] + 1;
            latestToken[e] = 0;
            Link(e);
            Memory.RetainFrame(phys);                   // the cache's own; the PTE keeps the one it had
            if (keptCount < KeepMax)
            {
                keep[e] = 1;                            // stays for the next start (Trim)
                keptCount = keptCount + 1;
            }
            // a write copies: the cached frame stays the file's (in place;
            // one flush for the whole range below)
            long slot = AddressSpace.PteSlot(cr3, va);
            long pte = slot != 0 ? Memory.ReadU64(slot) : 0;
            if ((pte & Paging.Writable) != 0)
            {
                Memory.WriteU64(slot, (pte & ~(long)Paging.Writable) | Paging.Cow);
                madeCow = 1;
            }
            k = k + 1;
        }
        if (madeCow != 0)
            AddressSpace.FlushSpace(cr3);
    }

    // Adopt's pre-pass: how many of the first inFile pages need a new entry,
    // or -1 when such a page has no private frame to become it
    private static int NewEntries(long cr3, long at, long off, int id, int inFile)
    {
        int need = 0;
        int k = 0;
        while (k < inFile)
        {
            if (Find(id, (int)(off / Memory.FrameSize) + k) < 0)
            {
                if (AddressSpace.Translate(cr3, at + k * Memory.FrameSize) == 0)
                    return -1;
                need = need + 1;
            }
            k = k + 1;
        }
        return need;
    }

    /// <summary>Dirty bits of cr3's Shared file pages in [start, end) into
    /// their entries (and cleared in the PTEs). Returns how many pages are
    /// now waiting to be written.</summary>
    public static int CollectDirty(long cr3, long start, long end)
    {
        if (ident == null || cr3 == 0)
            return 0;
        int changed = 0;
        // 64-bit bounds: an end at the top of a window can never wrap the
        // loop; only the pages of [start, end) are looked at
        long va = start & -(long)Memory.FrameSize;
        while (va < end)
        {
            long pa = AddressSpace.PteAddr(cr3, va);     // whole: a mapping above 128 GB (step 4.10)
            if (pa != 0)
            {
                long pte = Memory.ReadU64(pa);
                if ((pte & Paging.Shared) != 0 && (pte & Paging.Dirty) != 0)
                {
                    int e = FindFrame(pte & Paging.PhysMask);
                    if (e >= 0)
                    {
                        if (dirty[e] == 0)
                            dirtyCount = dirtyCount + 1;
                        dirty[e] = 1;
                        gen[e] = gen[e] + 1;        // a new change - also of a page dirty already
                        changed = 1;
                    }
                    Memory.WriteU64(pa, pte & ~(long)Paging.Dirty);
                }
            }
            va = va + Memory.FrameSize;
        }
        if (changed != 0)
        {
            long old = X64.ReadCR3();
            X64.WriteCR3(cr3);                      // flush the stale Dirty bits from the TLB
            X64.WriteCR3(old);
            TLBShootdown.Space(cr3);                // ... on every CPU that may hold them (else a write
                                                    // there sets no Dirty bit and is never written back)
        }
        return dirtyCount;
    }

    public static int DirtyCount() { return dirtyCount; }

    /// <summary>Entries only the cache still holds and that are clean go
    /// (their frames return to the allocator) - except the kept pages of
    /// private mappings (keep), which TrimAll drops too.</summary>
    public static void Trim()
    {
        TrimEx(0);
    }

    /// <summary>Trim, the kept library pages included (the cache needs room).</summary>
    public static void TrimAll()
    {
        TrimEx(1);
    }

    private static void TrimEx(int all)
    {
        if (ident == null)
            return;
        int i = 0;
        while (i < Cap)
        {
            if (ident[i] != 0 && dirty[i] == 0 && wbOut[i] == 0 && Memory.RefCountOf(frame[i]) == 1
                && (all != 0 || keep[i] == 0))
                Drop(i);
            i = i + 1;
        }
    }

    // entry i goes: its frame released; its slot free again - or, while
    // copies of it are out (Forget), once the last completes (WbDone)
    private static void Drop(int i)
    {
        long f = frame[i];
        Unlink(i);
        if (wbOut[i] > 0)
            draining[i] = 1;
        else
        {
            freeStack[freeTop] = i;
            freeTop = freeTop + 1;
        }
        ident[i] = 0;
        page[i] = 0;
        frame[i] = 0;
        if (keep[i] != 0)
            keptCount = keptCount - 1;
        keep[i] = 0;
        dirty[i] = 0;
        esize[i] = 0;
        Memory.ReleaseFrame(f);
    }

    /// <summary>
    /// VOP_WBNEXT for the VFS server: the next dirty page (of file `only`, or
    /// any if 0) - header {ident, page, len, entry} then the page's bytes
    /// at dst (the server's buffer, HDR + 4096 bytes, current address
    /// space). Returns the copy's token (&gt; 0), 0 when nothing is dirty, or
    /// an error: -2 the copy to dst failed, -3 the tokens are used up (the
    /// page stays dirty either way; the server reports the failure - before,
    /// -1 meant "nothing dirty" and any negative value ended the write-back
    /// as a success, found in review). The page stays dirty until WbDone; a
    /// write through a mapping meanwhile sets the PTE's Dirty bit again and
    /// is collected next time.
    /// </summary>
    public static int WbNext(int only, long dst)
    {
        if (ident == null)
            return 0;
        int i = 0;
        while (i < Cap)
        {
            if (ident[i] != 0 && dirty[i] != 0 && (only == 0 || ident[i] == only) && wbOut[i] < WbInFlightMax)
            {
                long from = (long)page[i] * Memory.FrameSize;
                long n = esize[i] - from;
                if (n > Memory.FrameSize)
                    n = Memory.FrameSize;
                if (n <= 0)
                {
                    // cannot happen: an entry exists only for a page inside its
                    // file (Adopt), and the size only grows. Never dropped as
                    // written - it stays dirty, counted, and is skipped.
                    wbBugs = wbBugs + 1;
                    i = i + 1;
                    continue;
                }
                // an injected failure (PI_PC_FAULT): bit 30 of len - the server
                // does not write and reports the failure (the page stays dirty)
                int lenWord = (int)n;
                if (failNext > 0)
                {
                    failNext = failNext - 1;
                    lenWord = lenWord | 0x40000000;
                }
                // an injected delay (PI_PC_SLOW): bit 29 - the server waits
                // between this copy and writing it (`test cmap`'s race window)
                if (slowNext > 0)
                {
                    slowNext = slowNext - 1;
                    lenWord = lenWord | 0x20000000;
                }
                // a token of its own for this copy (never issued before); it,
                // the entry it names and the copy's full generation are
                // recorded only once the copy reached the server (a failed
                // copy gets no WbDone - and uses no number)
                if (nextToken == int.MaxValue)
                    return -3;
                int token = nextToken;
                int copyFail = 0;
                if (copyFailNext > 0)
                {
                    copyFailNext = copyFailNext - 1;     // PI_PC_COPYFAIL: as if dst could not be written
                    copyFail = 1;
                }
                if (copyFail != 0
                    || UserCopy.WriteU32ToUser(dst, ident[i]) != UserCopy.OK
                    || UserCopy.WriteU32ToUser(dst + 4, page[i]) != UserCopy.OK
                    || UserCopy.WriteU32ToUser(dst + 8, lenWord) != UserCopy.OK
                    || UserCopy.WriteU32ToUser(dst + 12, token) != UserCopy.OK
                    || UserCopy.CopyToUser(dst + HDR, frame[i], (int)n) != UserCopy.OK)
                    return -2;
                nextToken = nextToken + 1;
                latestToken[i] = token;
                wbGen[i] = gen[i];
                wbOut[i] = wbOut[i] + 1;
                liveTokens.Set(token, i);
                return token;
            }
            i = i + 1;
        }
        return 0;
    }

    /// <summary>VOP_WBDONE: the copy WbNext's token names was written (ok !=
    /// 0) - the entry is clean again (and gone if nobody maps it any more),
    /// unless the page changed after that copy was taken (its generation
    /// moved on) or a newer copy is on its way (only the latest copy's
    /// completion cleans): then it stays dirty and is written again. A failed write
    /// keeps it dirty.</summary>
    public static int WbDone(int token, int ok)
    {
        if (ident == null || token <= 0)
            return -1;
        if (liveTokens.ContainsKey(token) == false)
        {
            tokenRejects = tokenRejects + 1;        // repeated, never issued or stale: nothing changes
            return -1;
        }
        int e = liveTokens.Get(token);              // the entry is the map's, never the token's bits
        liveTokens.Remove(token);
        if (wbOut[e] > 0)
            wbOut[e] = wbOut[e] - 1;
        if (draining[e] != 0 && wbOut[e] == 0)
        {
            draining[e] = 0;                        // the last copy of a dropped entry: the slot is free
            freeStack[freeTop] = e;
            freeTop = freeTop + 1;
        }
        if (ident[e] == 0)
            return -1;
        if (ok != 0 && dirty[e] != 0 && token == latestToken[e] && gen[e] == wbGen[e])
        {
            dirty[e] = 0;
            dirtyCount = dirtyCount - 1;
        }
        // gone only when no copy of it is out any more (an older one may still
        // be on its way): the last WbDone of them comes back here
        if (dirty[e] == 0 && wbOut[e] == 0 && Memory.RefCountOf(frame[e]) == 1)
            Drop(e);
        return 0;
    }

    private const int WrapTestId = 0x0FFFFFF1;      // no file has it (backend nibble 0)

    /// <summary>PI_PC_WRAP (`test cmap` group 21): write-back tokens on
    /// entries of the test's own (a file id no file has, one frame each),
    /// dst the caller's HDR + 4096-byte buffer. Wrap: a copy is taken, the
    /// page changes exactly 32768 and then 65536 times (a 15-bit generation
    /// would read the same again) - its completion must not clean; an older
    /// copy never cleans; copies up to WbInFlightMax are taken and the next
    /// is refused; the latest copy cleans, and the entry goes only once every
    /// copy is back. Drop order: with an older copy still out, the newer
    /// one's completion cleans but keeps the entry; the older one's drops
    /// it. Forget with a copy out: the entry goes, its slot is not reused
    /// until that copy completes. 0 = all held, else the failed step.</summary>
    public static int WrapSelfTest(int dst)
    {
        if (ident == null)
            return 1;
        Forget(WrapTestId);
        int e = TestEntry();
        if (e < 0)
            return 2;
        int r = WrapSteps(e, WrapTestId, dst);
        if (r == 0)
            r = DropOrderSteps(WrapTestId, dst);
        if (r == 0)
            r = TokenSteps(WrapTestId, dst);
        if (r == 0)
            r = ReuseSteps(WrapTestId, dst);
        Forget(WrapTestId);
        return r;
    }

    // one copy held back while 40000 more of the same entry are taken and
    // completed (past the old 15-bit sequence: review): no token is issued
    // twice, the held one's completion counts only for itself and cleans
    // nothing, the latest still cleans, nothing stays out
    private static int ReuseSteps(int id, int dst)
    {
        int e = TestEntry();
        if (e < 0)
            return 50;
        int held = WbNext(id, dst);
        if (held <= 0)
            return 51;
        int k = 0;
        while (k < 40000)
        {
            int t = WbNext(id, dst);
            if (t <= 0 || t == held)
                return 52;                           // a fresh number every time
            if (WbDone(t, 0) != 0)
                return 53;                           // unwritten: counted, still dirty
            k = k + 1;
        }
        int latest = WbNext(id, dst);
        if (latest <= 0 || wbOut[e] != 2)
            return 54;
        if (WbDone(held, 1) != 0 || dirty[e] == 0 || wbOut[e] != 1)
            return 55;                               // the held copy: counted once, cleans nothing
        if (WbDone(held, 1) != -1 || wbOut[e] != 1)
            return 56;                               // and never again
        if (WbDone(latest, 1) != 0 || ident[e] != 0 || wbOut[e] != 0)
            return 57;                               // the latest: clean, nothing out - gone
        return 0;
    }

    // a dirty entry of the test file, page 0 - its index, -1 = no room
    private static int TestEntry()
    {
        int e = FreeEntry();
        long f = Memory.AllocFrame();
        if (e < 0 || f == 0)
        {
            if (e >= 0)
            {
                freeStack[freeTop] = e;
                freeTop = freeTop + 1;
            }
            if (f != 0)
                Memory.ReleaseFrame(f);
            return -1;
        }
        Memory.ZeroPage(f);
        ident[e] = WrapTestId;
        page[e] = 0;
        frame[e] = f;                                // the cache's reference: Drop releases it
        dirty[e] = 1;
        dirtyCount = dirtyCount + 1;
        esize[e] = Memory.FrameSize;
        gen[e] = gen[e] + 1;
        latestToken[e] = 0;
        Link(e);
        return e;
    }

    private static int WrapSteps(int e, int id, int dst)
    {
        int t1 = WbNext(id, dst);
        if (t1 <= 0)
            return 10;
        int k = 0;
        while (k < 32768)
        {
            gen[e] = gen[e] + 1;                     // as CollectDirty / WriteThrough count a change
            k = k + 1;
        }
        WbDone(t1, 1);
        if (dirty[e] == 0)
            return 11;                               // 32768 changes later: must stay dirty
        int t2 = WbNext(id, dst);
        k = 0;
        while (k < 65536)
        {
            gen[e] = gen[e] + 1;
            k = k + 1;
        }
        WbDone(t2, 1);
        if (t2 <= 0 || dirty[e] == 0)
            return 12;
        int old = WbNext(id, dst);
        int latest = WbNext(id, dst);
        if (old <= 0 || latest <= 0 || old == latest)
            return 13;
        WbDone(old, 1);
        if (dirty[e] == 0)
            return 14;                               // an older copy never cleans
        int n = wbOut[e];
        int[] toks = new int[WbInFlightMax];
        int got = 0;
        while (n < WbInFlightMax)
        {
            int t = WbNext(id, dst);
            if (t <= 0)
                return 15;
            toks[got] = t;
            got = got + 1;
            n = n + 1;
        }
        if (WbNext(id, dst) != 0)
            return 16;                               // the cap: no more copies of the entry out at once
        // every copy comes back once, by its own token: all but the last
        // unwritten, the last (the latest) written
        WbDone(latest, 0);
        int j = 0;
        while (j < got - 1)
        {
            WbDone(toks[j], 0);
            j = j + 1;
        }
        if (wbOut[e] != 1)
            return 18;
        WbDone(toks[got - 1], 1);
        if (ident[e] != 0 || draining[e] != 0)
            return 17;                               // the latest copy, nothing out: clean and gone
        return 0;
    }

    // completions by token (review): each live token counts once; a repeated,
    // never-issued or stale one changes nothing; out of order the generation
    // rule still holds
    private static int TokenSteps(int id, int dst)
    {
        int e = TestEntry();
        if (e < 0)
            return 30;
        int t1 = WbNext(id, dst);
        if (t1 <= 0 || wbOut[e] != 1)
            return 31;
        if (WbDone(t1, 0) != 0 || wbOut[e] != 0)
            return 32;                               // a valid token: once
        if (WbDone(t1, 0) != -1 || wbOut[e] != 0)
            return 33;                               // the same again: refused, nothing changes
        int never = nextToken + 5;                   // a number not issued yet
        int t2 = WbNext(id, dst);
        if (WbDone(never, 1) != -1 || wbOut[e] != 1 || dirty[e] == 0)
            return 34;                               // the entry is real, the number never issued: refused
        int t3 = WbNext(id, dst);
        if (WbDone(t2, 1) != 0 || wbOut[e] != 1 || dirty[e] == 0)
            return 35;                               // the older copy: counted, cleans nothing
        if (WbDone(t2, 1) != -1 || wbOut[e] != 1)
            return 36;                               // repeated with the newer one still out: no effect on it
        if (WbDone(t3, 1) != 0 || ident[e] != 0)
            return 37;                               // the latest: clean, nothing out - gone
        // out of order: the newer copy back first, the page changed after it
        int e2 = TestEntry();
        if (e2 < 0)
            return 38;
        int a = WbNext(id, dst);
        int b = WbNext(id, dst);
        gen[e2] = gen[e2] + 1;
        if (WbDone(b, 1) != 0 || dirty[e2] == 0)
            return 39;                               // changed after b's copy: stays dirty
        if (WbDone(a, 1) != 0 || dirty[e2] == 0 || wbOut[e2] != 0)
            return 40;                               // the older one never cleans
        int c = WbNext(id, dst);
        if (WbDone(c, 1) != 0 || ident[e2] != 0)
            return 41;                               // a fresh copy of the change: clean, gone
        // a stale token after its slot was reused
        int e3 = TestEntry();
        if (e3 < 0)
            return 42;
        int x = WbNext(id, dst);
        if (WbDone(x, 1) != 0 || ident[e3] != 0)
            return 43;
        int e4 = TestEntry();                        // most likely e3's slot again
        if (e4 < 0)
            return 44;
        int y = WbNext(id, dst);
        if (WbDone(x, 1) != -1 || wbOut[e4] != 1 || dirty[e4] == 0)
            return 45;                               // x is done: nothing on the new entry
        if (WbDone(y, 1) != 0 || ident[e4] != 0)
            return 46;
        return 0;
    }

    private static int DropOrderSteps(int id, int dst)
    {
        int e = TestEntry();
        if (e < 0)
            return 20;
        int older = WbNext(id, dst);
        int newer = WbNext(id, dst);
        WbDone(newer, 1);
        if (dirty[e] != 0 || ident[e] != id)
            return 21;                               // clean, but kept: the older copy is still out
        WbDone(older, 1);
        if (ident[e] != 0 || draining[e] != 0 || wbOut[e] != 0)
            return 22;                               // the last copy back: gone, slot free
        int e2 = TestEntry();
        if (e2 < 0)
            return 23;
        int t = WbNext(id, dst);
        int free0 = freeTop;
        Forget(id);
        if (ident[e2] != 0 || draining[e2] != 1 || freeTop != free0)
            return 24;                               // gone, its slot held back while the copy is out
        WbDone(t, 1);
        if (draining[e2] != 0 || wbOut[e2] != 0 || freeTop != free0 + 1)
            return 25;                               // the copy back: the slot is free again
        return 0;
    }

    // ---- one cache for mappings and read()/write() (VFS, FAT files that
    // have been mapped - VfsServer marks their inode) ----

    /// <summary>VOP_PCFORGET: file id was deleted or truncated (FAT gives a
    /// truncated file a new first cluster - a new identity). Its pages leave
    /// the cache: dirty ones are discarded (the file they belonged to is
    /// gone or emptied, as on Linux) - never written back later into a
    /// cluster another file may have by then. Frames a mapping still uses
    /// stay mapped (without write-back). Returns the entries dropped.</summary>
    public static int Forget(int id)
    {
        if (ident == null || id == 0)
            return 0;
        int n = 0;
        int i = 0;
        while (i < Cap)
        {
            if (ident[i] == id)
            {
                if (dirty[i] != 0)
                    dirtyCount = dirtyCount - 1;
                dirty[i] = 0;
                Drop(i);
                n = n + 1;
            }
            i = i + 1;
        }
        return n;
    }

    /// <summary>VOP_PCWRITE: write() put len bytes from the client's buf
    /// (current address space) at file offset off of file id on disk -
    /// every cached page of the range gets them too, so a mapping sees the
    /// write and a later write-back does not undo it. 0 or -1 (fault).</summary>
    public static int WriteThrough(int id, long off, int len, long buf)
    {
        if (ident == null || id == 0 || len <= 0)
            return 0;
        long pgEnd = (off + len + Memory.FrameSize - 1) / Memory.FrameSize;
        long pg = off / Memory.FrameSize;
        while (pg < pgEnd)
        {
            int i = Find(id, (int)pg);
            pg = pg + 1;
            if (i >= 0)
            {
                long ps = (long)page[i] * Memory.FrameSize;
                long a = ps;
                if (off > a)
                    a = off;
                long b = ps + Memory.FrameSize;
                if (off + len < b)
                    b = off + len;
                if (a < b && UserCopy.CopyFromUser(frame[i] + (a - ps), buf + (int)(a - off), (int)(b - a)) != UserCopy.OK)
                    return -1;
                if (a < b)
                    gen[i] = gen[i] + 1;            // the bytes changed: a write-back on its way is stale
                if (off + len > esize[i])
                    esize[i] = off + len;
            }
        }
        // the file grew: every entry of it knows (write-back stops at the
        // size), as when this walked the whole table
        long known = KnownSize(id);
        if (known > 0 && known < off + len)
            NoteSize(id, off + len);
        return 0;
    }

    /// <summary>VOP_PCREAD: read() just put n bytes of file id from offset
    /// off into the client's buf - every cached page of the range replaces
    /// them with its frame, which is always the newest (a write through a
    /// mapping may not even be collected as dirty yet). 0 or -1.</summary>
    public static int ReadOverlay(int id, long off, int n, long buf)
    {
        if (ident == null || id == 0 || n <= 0)
            return 0;
        long pgEnd = (off + n + Memory.FrameSize - 1) / Memory.FrameSize;
        long pg = off / Memory.FrameSize;
        while (pg < pgEnd)
        {
            int i = Find(id, (int)pg);
            pg = pg + 1;
            if (i >= 0)
            {
                long ps = (long)page[i] * Memory.FrameSize;
                long a = ps;
                if (off > a)
                    a = off;
                long b = ps + Memory.FrameSize;
                if (off + n < b)
                    b = off + n;
                if (a < b && UserCopy.CopyToUser(buf + (int)(a - off), frame[i] + (a - ps), (int)(b - a)) != UserCopy.OK)
                    return -1;
            }
        }
        return 0;
    }

    // ---- write-back failure injection (`test cmap`: a failed write is
    // reported - msync EIO - and the page stays dirty for the retry) ----
    private static int failNext;

    /// <summary>PI_PC_FAULT: the next n write-backs fail (the VFS server is
    /// told so in the header and does not write).</summary>
    public static int InjectFailures(int n)
    {
        if (n < 0)
            return failNext;
        failNext = n;
        return 0;
    }

    /// <summary>PI_PC_COPYFAIL: the next n WbNext copies fail as if the
    /// server's buffer could not be written (-2) - msync must report it (EIO)
    /// and the page stay dirty (`test cmap` group 17).</summary>
    public static int InjectCopyFailures(int n)
    {
        if (n < 0)
            return copyFailNext;
        copyFailNext = n;
        return 0;
    }

    /// <summary>PI_PC_SLOW: the next n write-backs are delayed by the server
    /// between WbNext's copy and writing it (bit 29 of len) - the window in
    /// which a new write to the page must not be lost (`test cmap` group 20).</summary>
    public static int InjectDelays(int n)
    {
        if (n < 0)
            return slowNext;
        slowNext = n;
        return 0;
    }

    /// <summary>Entries in use (test counters).</summary>
    public static int Count()
    {
        if (ident == null)
            return 0;
        int n = 0;
        int i = 0;
        while (i < Cap)
        {
            if (ident[i] != 0)
                n = n + 1;
            i = i + 1;
        }
        return n;
    }
}
