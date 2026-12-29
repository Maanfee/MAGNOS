namespace M12.Boot;

/// <summary>Byte-string helpers (the loader's text is ASCII).</summary>
public static unsafe class Text
{
    /// <summary>1 iff s starts with the bytes of w.</summary>
    public static int StartsWith(byte* s, byte* w)
    {
        while (*w != 0)
            if (*s++ != *w++)
                return 0;
        return 1;
    }

    public static int StartsWith(byte* s, string w)
    {
        byte* b = stackalloc byte[Max];
        return StartsWith(s, Bytes(w, b));
    }

    /// <summary>Room for the bytes of any string of the loader (all literals).</summary>
    public const int Max = 160;

    /// <summary>A string (UTF-16; the loader's are ASCII) as NUL-terminated
    /// bytes at b (Max of them; a longer one is cut).</summary>
    public static byte* Bytes(string s, byte* b)
    {
        int n = 0;
        fixed (char* p = s)
            while (p[n] != 0 && n < Max - 1)
            {
                b[n] = (byte)p[n];
                n++;
            }
        b[n] = 0;
        return b;
    }

    public static int IsBlank(byte c) => c == ' ' || c == '\t' ? 1 : 0;
}
