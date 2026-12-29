namespace M12.Kernel;

/// <summary>
/// I/O APIC(s) (82093AA-compatible, MMIO): one redirection entry per GSI
/// pin turns a device line into a vector at a local APIC. Addresses and GSI
/// bases come from the MADT (ACPI.cs); the registers are reached through the
/// kernel's identity map (every address space has it), like the LAPIC's.
/// Indirect access: IOREGSEL (+0x00) selects a register, IOWIN (+0x10)
/// reads / writes it - two steps, so callers hold interrupts off
/// (InterruptController does).
/// Entry layout (low dword): vector 0-7, delivery mode 8-10 (0 fixed),
/// destination mode 11 (0 physical), polarity 13 (1 = active low), trigger
/// 15 (1 = level), mask 16; high dword bits 24-31: destination APIC ID.
/// </summary>
public static class IOAPIC
{
    private const int RegSel = 0x00;
    private const int RegWin = 0x10;
    private const int RegVersion = 0x01;
    private const int RegRedirBase = 0x10;

    public const int EntryActiveLow = 1 << 13;
    public const int EntryLevel = 1 << 15;
    public const int EntryMasked = 1 << 16;

    private const int MaxChips = 8;
    private static long[] chipBase;
    private static int[] chipGsiBase;
    private static int[] chipPins;
    private static int chips;

    public static int Count()
    {
        return chips;
    }

    /// <summary>Find the I/O APICs (ACPI MADT) and mask every pin. 0 = none usable.</summary>
    public static int Initialize()
    {
        chips = 0;
        int n = ACPI.GetIoApicCount();
        if (n <= 0)
            return 0;
        if (n > MaxChips)
            n = MaxChips;
        chipBase = new long[MaxChips];
        chipGsiBase = new int[MaxChips];
        chipPins = new int[MaxChips];
        int i = 0;
        while (i < n)
        {
            long b = ACPI.GetIoApicAddress(i);
            if (b != 0)
            {
                chipBase[chips] = b;
                chipGsiBase[chips] = ACPI.GetIoApicGsiBase(i);
                int ver = Read(b, RegVersion);
                chipPins[chips] = ((ver >> 16) & 0xFF) + 1;
                int pin = 0;
                while (pin < chipPins[chips])
                {
                    WriteEntry(b, pin, EntryMasked, 0);
                    pin = pin + 1;
                }
                chips = chips + 1;
            }
            i = i + 1;
        }
        return chips;
    }

    private static int Read(long b, int reg)
    {
        Memory.WriteU32(b + RegSel, reg);
        return Memory.ReadU32(b + RegWin);
    }

    private static void Write(long b, int reg, int value)
    {
        Memory.WriteU32(b + RegSel, reg);
        Memory.WriteU32(b + RegWin, value);
    }

    // the high half (destination) first, then the low half: writing the low
    // half is what arms it - never a moment with a new vector and an old target
    private static void WriteEntry(long b, int pin, int low, int high)
    {
        Write(b, RegRedirBase + pin * 2, low | EntryMasked);
        Write(b, RegRedirBase + pin * 2 + 1, high);
        Write(b, RegRedirBase + pin * 2, low);
    }

    // the chip serving gsi (-1 = none)
    private static int ChipOf(int gsi)
    {
        int c = 0;
        while (c < chips)
        {
            if (gsi >= chipGsiBase[c] && gsi < chipGsiBase[c] + chipPins[c])
                return c;
            c = c + 1;
        }
        return -1;
    }

    /// <summary>1 iff some I/O APIC has pin gsi.</summary>
    public static int HasGsi(int gsi)
    {
        if (ChipOf(gsi) < 0)
            return 0;
        return 1;
    }

    /// <summary>Program gsi: vector, flags (EntryLevel / EntryActiveLow /
    /// EntryMasked), delivered to the local APIC destApicId (fixed, physical).
    /// 0, or -1 for a GSI no I/O APIC has.</summary>
    public static int Route(int gsi, int vector, int flags, int destApicId)
    {
        int c = ChipOf(gsi);
        if (c < 0)
            return -1;
        int low = (vector & 0xFF) | (flags & (EntryLevel | EntryActiveLow | EntryMasked));
        WriteEntry(chipBase[c], gsi - chipGsiBase[c], low, (destApicId & 0xFF) << 24);
        return 0;
    }

    /// <summary>Set or clear the mask bit of gsi's entry (the rest stays).</summary>
    public static void SetMasked(int gsi, int masked)
    {
        int c = ChipOf(gsi);
        if (c < 0)
            return;
        int reg = RegRedirBase + (gsi - chipGsiBase[c]) * 2;
        int low = Read(chipBase[c], reg);
        if (masked != 0)
            low = low | EntryMasked;
        else
            low = low & ~EntryMasked;
        Write(chipBase[c], reg, low);
    }

    /// <summary>gsi's entry, low dword (diagnostics, tests); 0 if none.</summary>
    public static int EntryLow(int gsi)
    {
        int c = ChipOf(gsi);
        if (c < 0)
            return 0;
        return Read(chipBase[c], RegRedirBase + (gsi - chipGsiBase[c]) * 2);
    }
}
