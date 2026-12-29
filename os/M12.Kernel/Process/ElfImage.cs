namespace M12.Kernel;

/// <summary>
/// The staged exec image:
/// a list of physical frames, one per 4 KB of the file, that the VFS server
/// fills piece by piece from the file (VOP_IMAGEPART, any size up to the user
/// image window) and the loader then reads segment by segment. Nothing needs
/// one contiguous buffer of the whole file - not the kernel, not the server
/// (it reads the file in 1 MB parts) - so a program is limited by the image
/// window (128 MB), not by a staging window.
///
/// The ELF code addresses the staged image as Base + file offset (Base is no
/// real kernel address); while a load is in progress (Begin .. Release,
/// under the ELF load lock) U32/U8/CopyOut map those addresses to the
/// frames. Every other address - a boot module image - is ordinary kernel
/// memory, so the same parser reads both.
/// </summary>
public static class ElfImage
{
    public const int Base = 0x40000000;
    public const int MaxPages = 32768;          // 128 MB = the user image window
    public const int MaxBytes = MaxPages * 4096;
    private static long[] frames;
    private static int pages;                   // frames[0..pages) may be non-zero
    private static int active;
    private static int[] taken;                 // [page] 1 = its frame was given to the process (Take)

    /// <summary>Copy n bytes of the current address space's user memory at
    /// src into the image at file offset off (frames made on demand, zeroed).
    /// 0, or -1 (bad range / no memory / unreadable source).</summary>
    public static int Put(int off, long src, int n)
    {
        if (off < 0 || n <= 0 || off > MaxBytes || n > MaxBytes - off)
            return -1;
        if (frames == null)
            frames = new long[MaxPages];
        int done = 0;
        while (done < n)
        {
            int at = off + done;
            int p = at >> 12;
            int po = at & 4095;
            int k = 4096 - po;
            if (k > n - done)
                k = n - done;
            if (frames[p] == 0)
            {
                long fr = Memory.AllocFrame();
                if (fr == 0)
                    return -1;
                Memory.ZeroPage(fr);
                frames[p] = fr;
                if (p + 1 > pages)
                    pages = p + 1;
            }
            if (UserCopy.CopyFromUser(frames[p] + po, src + done, k) != UserCopy.OK)
                return -1;
            done = done + k;
        }
        return 0;
    }

    /// <summary>Bytes staged (the end of the last page with data).</summary>
    public static int StagedBytes()
    {
        return pages * 4096;
    }

    /// <summary>Loader: Base-relative addresses now read the frames.</summary>
    public static void Begin()
    {
        active = 1;
    }

    /// <summary>Free every frame; addresses read kernel memory again.</summary>
    public static void Release()
    {
        active = 0;
        int p = 0;
        while (p < pages)
        {
            if (taken != null)
                taken[p] = 0;
            if (frames[p] != 0)
            {
                Memory.FreeFrame(frames[p]);
                frames[p] = 0;
            }
            p = p + 1;
        }
        pages = 0;
    }

    /// <summary>The loader (ProcessExec.LoadElfIntoAs): staged page p's frame,
    /// handed over - mapped into the new process as it is, no copy, no new
    /// frame. It reads as zeros here from now on and Release does not free
    /// it. 0 = none to give (not staged, never written, or given already).
    /// The loader takes only a page no one reads again.</summary>
    public static long Take(int p)
    {
        if (active == 0 || p < 0 || p >= pages || frames[p] == 0)
            return 0;
        if (taken == null)
            taken = new int[MaxPages];
        long f = frames[p];
        frames[p] = 0;
        taken[p] = 1;
        return f;
    }

    /// <summary>1 if image address a is in a page given away (Take).</summary>
    public static int IsTaken(long a)
    {
        if (active == 0 || taken == null || a < Base || a >= (long)Base + MaxBytes)
            return 0;
        int p = (int)(a - Base) >> 12;
        return p < pages ? taken[p] : 0;
    }

    // physical address of image address a, or -1 (not a staged address);
    // a page never written reads as 0 (phys 0 = "zeros")
    private static long PhysOf(long a)
    {
        if (active == 0 || a < Base || a >= (long)Base + MaxBytes)
            return -1;
        int off = (int)(a - Base);
        int p = off >> 12;
        if (p >= pages || frames[p] == 0)
            return 0;
        return frames[p] + (off & 4095);
    }

    public static int U8(long a)
    {
        long ph = PhysOf(a);
        if (ph < 0)
            return Memory.ReadU8(a);
        if (ph == 0)
            return 0;
        return Memory.ReadU8(ph);
    }

    public static int U32(long a)
    {
        long ph = PhysOf(a);
        if (ph < 0)
            return Memory.ReadU32(a);
        if (ph == 0)
            return 0;
        if ((a & 4095) <= 4092)
            return Memory.ReadU32(ph);
        // crosses into the next frame
        return U8(a) | (U8(a + 1) << 8) | (U8(a + 2) << 16) | (U8(a + 3) << 24);
    }

    /// <summary>n bytes of the image (or kernel memory) at src into physical
    /// memory at dst.</summary>
    public static void CopyOut(long dst, long src, int n)
    {
        while (n > 0)
        {
            int k = n;
            long sp = PhysOf(src);
            if (sp >= 0)
            {
                int room = 4096 - (int)(src & 4095);
                if (k > room)
                    k = room;
            }
            if (sp == 0)
                ZeroPhys(dst, k);
            else if (sp < 0)
                CopyPhys(dst, src, k);
            else
                CopyPhys(dst, sp, k);
            dst = dst + k;
            src = src + k;
            n = n - k;
        }
    }

    /// <summary>memcpy between physical (identity-mapped) ranges.</summary>
    public static void CopyPhys(long dst, long src, int n)
    {
        if (n > 0)
            Memory.Copy(dst, src, n);
    }

    public static void ZeroPhys(long dst, int n)
    {
        if (n > 0)
            Memory.Zero(dst, n);
    }
}
