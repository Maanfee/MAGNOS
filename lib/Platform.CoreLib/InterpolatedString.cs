// M12's DefaultInterpolatedStringHandler: what C# lowers `$"..."` to.
//
// `Console.Write($" worker: waited={waited}")` compiles to
//     var h = new DefaultInterpolatedStringHandler(16, 1);
//     h.AppendLiteral(" worker: waited=");
//     h.AppendFormatted<int>(waited);
//     Console.Write(h.ToStringAndClear());
// The instantiator (compiler/AOT/Generics/GenericInstantiator.cs) replaces
// System.Runtime.CompilerServices.DefaultInterpolatedStringHandler with this
// struct and binds every member reference by name + signature, as it does
// for Nullable / Span (CorlibShims.cs). A member corlib has and this file
// does not (an IFormatProvider, a ReadOnlySpan<char> hole) is a clear
// compile error ("M12.Corlib does not implement ...").
//
// M12 strings are their NUL-terminated (ASCII) bytes, so the text is built
// as bytes and the result is a fresh copy (M12String, an intrinsic:
// m12_rt_str_from_bytes). A hole is the value's ToString(); a format applies
// to integers - "D"/"d" (+ minimum digits) and "X"/"x" (+ minimum digits; a
// negative value in its type's width) - and is ignored otherwise; an
// alignment pads with blanks (negative: on the right). A null hole is empty.
// Each interpolation allocates its buffer and its result (and a hole's
// ToString its digits): with no collector running they come back at exit.

#nullable enable

namespace Platform.CoreLib;

public unsafe struct DefaultInterpolatedStringHandler
{
    private byte[] _buf;
    private int _len;

    public DefaultInterpolatedStringHandler(int literalLength, int formattedCount)
    {
        _buf = new byte[literalLength + formattedCount * 11 + 1];
        _len = 0;
    }

    public void AppendLiteral(string value)
    {
        AppendString(value);
    }

    public void AppendFormatted<T>(T value)
    {
        AppendFormatted(value, 0, null);
    }

    public void AppendFormatted<T>(T value, string? format)
    {
        AppendFormatted(value, 0, format);
    }

    public void AppendFormatted<T>(T value, int alignment)
    {
        AppendFormatted(value, alignment, null);
    }

    public void AppendFormatted<T>(T value, int alignment, string? format)
    {
        string? s = null;
        try
        {
            s = value!.ToString();
        }
        catch (System.NullReferenceException)
        {
            s = null;          // a null reference: an empty hole, as in corlib
        }
        int width = 8;
        if (typeof(T) == typeof(int))
            width = 4;
        else if (typeof(T) == typeof(short))
            width = 2;
        else if (typeof(T) == typeof(sbyte))
            width = 1;
        AppendHole(s, alignment, format, width);
    }

    public void AppendFormatted(string? value)
    {
        AppendString(value);
    }

    public void AppendFormatted(string? value, int alignment = 0, string? format = null)
    {
        AppendHole(value, alignment, null, 8);
    }

    public void AppendFormatted(object? value, int alignment = 0, string? format = null)
    {
        string? s = null;
        if (value != null)
            s = value.ToString();
        int width = 8;
        if (value is int)
            width = 4;
        else if (value is short)
            width = 2;
        else if (value is sbyte)
            width = 1;
        AppendHole(s, alignment, format, width);
    }

    /// <summary>The text so far, as a new string; the handler is spent.</summary>
    public string ToStringAndClear()
    {
        string s = ToString();
        _buf = null!;
        _len = 0;
        return s;
    }

    public override string ToString()
    {
        if (_buf == null)
            return M12String(null, 0);
        fixed (byte* p = _buf)
        {
            return M12String(p, _len);
        }
    }

    public void Clear()
    {
        _len = 0;
    }

    /// <summary>count bytes at `bytes` as a new string (intrinsic
    /// m12_rt_str_from_bytes; never runs on the CLR, where corlib's own
    /// handler is used).</summary>
    private static string M12String(byte* bytes, int count)
    {
        return null!;
    }

    // ---- the buffer ----

    private void Room(int extra)
    {
        int need = _len + extra + 1;
        if (_buf == null)
        {
            _buf = new byte[need + 16];
            return;
        }
        if (need <= _buf.Length)
            return;
        int cap = _buf.Length * 2;
        if (cap < need)
            cap = need;
        byte[] n = new byte[cap];
        for (int i = 0; i < _len; i++)
            n[i] = _buf[i];
        _buf = n;
    }

    private void Put(int b)
    {
        Room(1);
        _buf[_len] = (byte)b;
        _len = _len + 1;
    }

    private static int Length(byte* p)
    {
        int n = 0;
        while (p[n] != 0)
            n = n + 1;
        return n;
    }

    private void AppendString(string? value)
    {
        if (value == null)
            return;
        fixed (char* c = value)
        {
            byte* p = (byte*)c;
            int n = Length(p);
            Room(n);
            for (int i = 0; i < n; i++)
                _buf[_len + i] = p[i];
            _len = _len + n;
        }
    }

    // A hole: its text (null: empty), formatted, then aligned.
    private void AppendHole(string? s, int alignment, string? format, int width)
    {
        int start = _len;
        if (format == null || s == null || AppendNumber(s, format, width) == 0)
            AppendString(s);
        int used = _len - start;
        if (alignment > used)
        {
            // right-aligned: the text moves right, blanks before it
            int pad = alignment - used;
            Room(pad);
            for (int i = _len - 1; i >= start; i--)
                _buf[i + pad] = _buf[i];
            for (int i = 0; i < pad; i++)
                _buf[start + i] = 32;
            _len = _len + pad;
        }
        else if (-alignment > used)
        {
            int pad = -alignment - used;
            for (int i = 0; i < pad; i++)
                Put(32);
        }
    }

    // An integer's decimal text s in `format` (D/d/X/x + minimum digits);
    // 0 when s is no integer or the format is not one of these (the caller
    // then appends s as it is).
    private int AppendNumber(string s, string format, int width)
    {
        long v = 0;
        int neg = 0;
        fixed (char* sc = s)
        {
            byte* p = (byte*)sc;
            int i = 0;
            if (p[0] == 45)
            {
                neg = 1;
                i = 1;
            }
            if (p[i] == 0)
                return 0;
            while (p[i] != 0)
            {
                if (p[i] < 48 || p[i] > 57)
                    return 0;
                v = v * 10 + (p[i] - 48);
                i = i + 1;
            }
        }
        int kind;
        int digits = 0;
        fixed (char* fc = format)
        {
            byte* f = (byte*)fc;
            kind = f[0];
            if (kind != 68 && kind != 100 && kind != 88 && kind != 120)
                return 0;
            for (int i = 1; f[i] != 0; i++)
            {
                if (f[i] < 48 || f[i] > 57)
                    return 0;
                digits = digits * 10 + (f[i] - 48);
            }
        }
        byte* tmp = stackalloc byte[24];
        int n = 0;
        if (kind == 68 || kind == 100)
        {
            // decimal: '-' then at least `digits` digits
            ulong m = (ulong)v;
            do
            {
                tmp[n] = (byte)(48 + (int)(m % 10));
                n = n + 1;
                m = m / 10;
            } while (m != 0);
            if (neg != 0)
                Put(45);
        }
        else
        {
            // hex: a negative value as its two's complement in `width` bytes
            ulong m = (ulong)v;
            if (neg != 0)
            {
                m = (ulong)(-v);
                if (width < 8)
                    m = m & ((1UL << (width * 8)) - 1);
            }
            int a = 55;                     // 'A' - 10
            if (kind == 120)
                a = 87;                     // 'a' - 10
            do
            {
                int d = (int)(m & 15);
                if (d < 10)
                    tmp[n] = (byte)(48 + d);
                else
                    tmp[n] = (byte)(a + d);
                n = n + 1;
                m = m >> 4;
            } while (m != 0);
        }
        for (int z = n; z < digits; z++)
            Put(48);
        while (n > 0)
        {
            n = n - 1;
            Put(tmp[n]);
        }
        return 1;
    }
}
