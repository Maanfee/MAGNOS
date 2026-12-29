namespace M12.User;

/// <summary>
/// Standalone ELF: print physical memory pool stats (single-core kernel -
/// there is no CPU count to report since SMP was removed).
/// Built as info.elf - BIN/INFO.ELF. Shell: type "info".
/// </summary>
public static class Info
{
    public static void Main()
    {
        int totalF = Sys.MemTotal();
        int freeF = Sys.MemFree();
        if (totalF < 0)
            totalF = 0;
        if (freeF < 0)
            freeF = 0;
        if (freeF > totalF)
            freeF = totalF;
        int usedF = totalF - freeF;

        // 4KB frames - MB (integer): frames * 4 / 1024 = frames / 256
        int totalMb = totalF / 256;
        int usedMb = usedF / 256;
        int freeMb = freeF / 256;

        Console.Write("Memory Total: ");
        Console.Write(totalMb);
        Console.Write(" MB - Used: ");
        Console.Write(usedMb);
        Console.Write(" MB - Free: ");
        Console.Write(freeMb);
        Console.WriteLine(" MB");

        Sys.Exit();
    }

}
