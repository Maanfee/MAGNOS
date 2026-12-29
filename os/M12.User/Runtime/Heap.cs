using M12.CoreLib.Threading;

namespace M12.User;

/// <summary>
/// User-space allocator on top of SYS_SBRK.
/// Each block: [size:8][next:8][payload...] - next is only meaningful when free.
/// (64-bit, 64-bit plan step 3: addresses are nint, the header
/// holds them whole - it was [size:4][next:4] with int addresses.)
/// Free-list is address-sorted; adjacent free blocks are coalesced.
/// Any thread may call it: the list is under the program's heap lock.
/// </summary>
public static unsafe class Heap
{
    private const int HeaderSize = 16;
    private const int MinPayload = 16;
    // the largest request: its block (payload rounded to 16 + header) still
    // an int (SYS_SBRK takes the delta whole; Alloc's size is an int)
    private const int MaxPayload = 0x7FFFFFF0 - HeaderSize;

    // Head of free list = address of first free block header (0 = empty)
    private static nint freeHead;

    /// <summary>
    /// Allocate size bytes. Returns payload pointer, or 0 on failure.
    /// </summary>
    public static nint Alloc(nint size)
    {
        ThreadRuntime.HeapLock();
        nint p = AllocLocked(size);
        ThreadRuntime.HeapUnlock();
        return p;
    }

    private static nint AllocLocked(nint size)
    {
        if (size <= 0 || size > MaxPayload)
            return 0;
        if (size < MinPayload)
            size = MinPayload;
        // 16-byte align payload
        size = (size + 15) & -16;
        long need = size + HeaderSize;

        // First-fit on free list
        nint prev = 0;
        nint cur = freeHead;
        while (cur != 0)
        {
            long bsize = Size(cur);
            nint next = Next(cur);
            if (bsize >= need)
            {
                // Fit: optionally split
                long remain = bsize - need;
                if (remain >= HeaderSize + MinPayload)
                {
                    nint split = cur + (nint)need;
                    SetSize(split, remain);
                    SetNext(split, next);
                    SetSize(cur, need);
                    // unlink cur, link split in its place
                    if (prev == 0)
                        freeHead = split;
                    else
                        SetNext(prev, split);
                }
                else
                {
                    // take whole block
                    if (prev == 0)
                        freeHead = next;
                    else
                        SetNext(prev, next);
                }
                // clear next field (not required for allocated, but tidy)
                SetNext(cur, 0);
                return cur + HeaderSize;
            }
            prev = cur;
            cur = next;
        }

        // No free block: extend heap
        nint p = Sys.Sbrk((nint)need);
        if (p <= 0)
            return 0;
        SetSize(p, need);
        SetNext(p, 0);
        return p + HeaderSize;
    }

    /// <summary>
    /// Free a pointer previously returned by Alloc. Coalesces neighbors.
    /// </summary>
    public static void Free(nint ptr)
    {
        ThreadRuntime.HeapLock();
        FreeLocked(ptr);
        ThreadRuntime.HeapUnlock();
    }

    private static void FreeLocked(nint ptr)
    {
        if (ptr == 0)
            return;
        nint block = ptr - HeaderSize;
        if (block <= 0)
            return;

        long bsize = Size(block);
        if (bsize < HeaderSize + MinPayload)
            return;

        // Insert into free list sorted by address; coalesce with neighbors
        nint prev = 0;
        nint cur = freeHead;
        while (cur != 0 && cur < block)
        {
            prev = cur;
            cur = Next(cur);
        }

        // Now: prev < block < cur (cur may be 0)
        // Coalesce with next (cur) if adjacent
        if (cur != 0 && block + (nint)bsize == cur)
        {
            bsize = bsize + Size(cur);
            cur = Next(cur);
        }
        SetSize(block, bsize);
        SetNext(block, cur);

        // Coalesce with prev if adjacent
        if (prev != 0 && prev + (nint)Size(prev) == block)
        {
            SetSize(prev, Size(prev) + bsize);
            SetNext(prev, cur);
        }
        else
        {
            if (prev == 0)
                freeHead = block;
            else
                SetNext(prev, block);
        }
    }

    /// <summary>s as NUL-terminated UTF-8 bytes in a new block (the caller
    /// frees it); 0: no memory, or a NUL character in s.</summary>
    public static nint Utf8(string s)
    {
        int room = M12.CoreLib.Utf8.Count(s) + 1;
        nint p = Alloc(room);
        if (p == 0)
            return 0;
        if (M12.CoreLib.Utf8.CopyZ(s, (byte*)p, room) < 0)
        {
            Free(p);
            return 0;
        }
        return p;
    }

    /// <summary>Current program break (end of heap region).</summary>
    public static nint Break()
    {
        nint b = Sys.Sbrk(0);
        if (b < 0)
            return 0;
        return b;
    }

    // ---- a block's header (Ring 3, plain loads and stores) ----
    private static long Size(nint block) { return *(long*)block; }
    private static nint Next(nint block) { return (nint)(*(long*)(block + 8)); }
    private static void SetSize(nint block, long size) { *(long*)block = size; }
    private static void SetNext(nint block, nint next) { *(long*)(block + 8) = next; }
}
