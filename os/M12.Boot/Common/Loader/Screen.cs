using M12.Boot.Uefi;

namespace M12.Boot;

/// <summary>
/// The firmware's text console - before ExitBootServices only. Text is bytes
/// (a string: Text.Bytes), widened to CHAR16, "\n" as "\r\n".
/// </summary>
public static unsafe class Screen
{
    public static void Print(byte* s)
    {
        ushort* buf = stackalloc ushort[160];
        int n = 0;
        while (*s != 0 && n < 158)
        {
            if (*s == '\n')
                buf[n++] = '\r';
            buf[n++] = *s++;
        }
        buf[n] = 0;
        EfiSystemTable* st = Loader.ST;
        EfiSimpleTextOutput* con = (EfiSimpleTextOutput*)st->ConOut;
        Efi.Call(con->OutputString, (ulong)con, (ulong)buf, 0, 0, 0);
    }

    public static void Print(string s)
    {
        byte* b = stackalloc byte[Text.Max];
        Print(Text.Bytes(s, b));
    }

    public static byte HexDigit(ulong v)
    {
        v &= 15;
        return (byte)(v < 10 ? '0' + v : 'A' + v - 10);
    }

    public static void PrintHex(ulong v)
    {
        byte* b = stackalloc byte[19];
        b[0] = (byte)'0';
        b[1] = (byte)'x';
        for (int i = 0; i < 16; i++)
            b[2 + i] = HexDigit(v >> (60 - 4 * i));
        b[18] = 0;
        Print(b);
    }

    /// <summary>"Magnos loader: what detail (code)", 10 s, EFI_LOAD_ERROR -
    /// the firmware gets it back from efi_main. detail may be null.</summary>
    public static ulong Fail(string what, byte* detail, ulong code)
    {
        Print("Magnos loader: ");
        Print(what);
        if (detail != null)
        {
            Print(" ");
            Print(detail);
        }
        Print(" (");
        PrintHex(code);
        Print(")\n");
        EfiBootServices* bs = Loader.BS;
        Efi.Call(bs->Stall, 10 * 1000 * 1000, 0, 0, 0, 0);
        return EfiStatus.LoadError;
    }

    public static ulong Fail(string what, string detail, ulong code)
    {
        byte* b = stackalloc byte[Text.Max];
        return Fail(what, Text.Bytes(detail, b), code);
    }

    public static ulong Fail(string what, ulong code) => Fail(what, (byte*)null, code);
}
