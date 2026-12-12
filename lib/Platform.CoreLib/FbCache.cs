namespace Platform.CoreLib;

/// <summary>
/// The boot framebuffer's memory types (2026-12-10 reviews). Two mappings reach
/// its pages: the screen driver's (X64/Pat.cs: WC) and the kernel's identity map
/// (CON_FB_PEEK reads through it). A WC mapping beside a cacheable (WB) one of
/// the same page is what the Intel SDM forbids - WC writes do not look into the
/// caches. The identity map is 2 MB pages, WB except the PCI hole below 4 GiB,
/// made uncached at boot (PciConfig).
///
/// Every 4 KB page of the framebuffer has its own type, decided by the memory
/// map alone (PageRam: the page meets an available region):
///   RAM (a framebuffer in system memory) - WB in both mappings: RAM other
///     mappings keep WB must never get a second type;
///   not RAM (the device's memory) - WC in the driver's mapping (UC without
///     PAT), UC in the identity map (UC beside WC: both uncached).
/// The identity map's 2 MB pages that hold framebuffer pages (HugePlan):
///   PlanUc    - no RAM in the 2 MB: the huge page made UC (in the PCI hole
///               it already is);
///   PlanRam   - all 512 pages RAM: left WB;
///   PlanSplit - both (third 2026-12-10 review: before, ANY RAM in the 2 MB
///               made the WHOLE framebuffer WB - its device pages too): split
///               into 512 4 KB entries, RAM pages WB, the others UC.
/// Summary - one number for the boot (SVC_BOOTINFO 17): what the framebuffer's
/// pages are and what was done (start / end: its 2 MB-rounded range).
/// Compiled into the kernel (PciConfig, Pat, Paging) and `test fb` (the cases).
/// </summary>
public static class FbCache
{
    public const int None = 0;              // no graphics framebuffer
    public const int InHole = 1;            // no RAM; in the uncached PCI hole
    public const int MadeUncached = 2;      // no RAM; its identity pages made UC
    public const int InRam = 3;             // every page RAM: WB everywhere
    public const int PastIdentity = 4;      // no RAM; past the identity map (no alias)
    public const int Mixed = 5;             // RAM and device pages: each its own type

    public const int PlanUc = 1;
    public const int PlanRam = 2;
    public const int PlanSplit = 3;

    public const long Page = 4096;
    public const long Huge = 0x200000;

    /// <summary>The boot's summary: pages framebuffer pages, ramPages of them RAM.</summary>
    public static int Summary(long start, long end, long holeStart, long holeEnd, long identityEnd, int ramPages, int pages)
    {
        if (end <= start || pages <= 0)
            return None;
        if (ramPages >= pages)
            return InRam;
        if (ramPages > 0)
            return Mixed;
        if (start >= identityEnd)
            return PastIdentity;
        if (start >= holeStart && end <= holeEnd)
            return InHole;
        return MadeUncached;
    }

    /// <summary>1 iff the 4 KB page at page is RAM: it meets an available region.</summary>
    public static int PageRam(long page, long[] bases, long[] lengths, int n)
    {
        return RamIn(page, page + Page, bases, lengths, n);
    }

    /// <summary>What the identity map's 2 MB page at h (2 MB aligned) needs:
    /// PlanUc (no RAM), PlanRam (all RAM) or PlanSplit (both).</summary>
    public static int HugePlan(long h, long[] bases, long[] lengths, int n)
    {
        if (RamIn(h, h + Huge, bases, lengths, n) == 0)
            return PlanUc;
        int i = 0;
        while (i < 512)
        {
            if (PageRam(h + i * Page, bases, lengths, n) == 0)
                return PlanSplit;
            i = i + 1;
        }
        return PlanRam;
    }

    /// <summary>1 iff [from, to) meets one of the n available (RAM) regions
    /// (bases[i], lengths[i]) of the memory map. Second 2026-12-10 review: the
    /// kernel asked "below the highest RAM end", which takes a reserved gap
    /// between two RAM regions above 4 GiB (a 64-bit BAR) for RAM.</summary>
    public static int RamIn(long from, long to, long[] bases, long[] lengths, int n)
    {
        int i = 0;
        while (i < n)
        {
            long b = bases[i];
            long e = b + lengths[i];
            if (lengths[i] > 0 && from < e && b < to)
                return 1;
            i = i + 1;
        }
        return 0;
    }
}
