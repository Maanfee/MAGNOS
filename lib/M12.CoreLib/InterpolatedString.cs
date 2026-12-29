// M12's DefaultInterpolatedStringHandler: what C# lowers `$"..."` to.
//
// `Console.Write($" worker: waited={waited}")` compiles to
//     var h = new DefaultInterpolatedStringHandler(16, 1);
//     h.AppendLiteral(" worker: waited=");
//     h.AppendFormatted<int>(waited);
//     Console.Write(h.ToStringAndClear());
// The instantiator (compiler/M12.AOT/Common/Generics/GenericInstantiator.cs) replaces
// System.Runtime.CompilerServices.DefaultInterpolatedStringHandler with this
// struct and binds every member reference by name + signature, as it does
// for Nullable / Span (CorlibShims.cs). A member corlib has and this struct
// does not is a clear compile error ("M12.CoreLib does not implement ...").
//
// The text is built in a char[]; the result is a new string. A hole is the
// value's ToString(). A format on a number (sbyte .. ulong, float, double - typed or boxed) is corlib's
// standard numeric format in the invariant culture, by the format engine
// (NumberFormat.cs). A user program's other IFormattable types get
// ToString(format, provider) (FormattableText, Bcl/InterpolatedMore.cs, which
// also has the provider and span members); in the kernel, and on a type that is
// not IFormattable, the format is ignored. An alignment pads with blanks
// (negative: on the right). A null hole is empty.

#nullable enable

namespace M12.CoreLib;

public unsafe partial struct DefaultInterpolatedStringHandler
{
    private char[] _buf;
    private int _len;
    private object? _provider;      // an IFormatProvider (user programs)

    /// <summary>User programs: value.ToString(format, provider) when value is
    /// IFormattable, else s stays null.</summary>
    static partial void FormattableText<T>(ref T value, string? format, object? provider, ref string? s);

    public DefaultInterpolatedStringHandler(int literalLength, int formattedCount)
    {
        _buf = new char[literalLength + formattedCount * 11 + 1];
        _len = 0;
        _provider = null;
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
        if (format != null)
            s = NumberText(ref value, format);
        if (s == null)
            FormattableText<T>(ref value, format, _provider, ref s);
        if (s == null)
        {
            try
            {
                s = value!.ToString();
            }
            catch (System.NullReferenceException)
            {
                s = null;          // a null reference: an empty hole, as in corlib
            }
        }
        AppendHole(s, alignment);
    }

    // A number hole with a format: the format engine (NumberFormat.cs), as
    // corlib's IFormattable.ToString(format, invariant culture). null: T is
    // no number type - its ToString() then, the format ignored, as corlib
    // does for a type that is not IFormattable.
    private static string? NumberText<T>(ref T value, string format)
    {
        if (typeof(T) == typeof(int))
            return NumberFormat.FormatInt64(System.Runtime.CompilerServices.Unsafe.As<T, int>(ref value), format, 4);
        if (typeof(T) == typeof(long))
            return NumberFormat.FormatInt64(System.Runtime.CompilerServices.Unsafe.As<T, long>(ref value), format, 8);
        if (typeof(T) == typeof(double))
            return NumberFormat.FormatDouble(System.Runtime.CompilerServices.Unsafe.As<T, double>(ref value), format);
        if (typeof(T) == typeof(float))
            return NumberFormat.FormatSingle(System.Runtime.CompilerServices.Unsafe.As<T, float>(ref value), format);
        if (typeof(T) == typeof(uint))
            return NumberFormat.FormatUInt64(System.Runtime.CompilerServices.Unsafe.As<T, uint>(ref value), format);
        if (typeof(T) == typeof(ulong))
            return NumberFormat.FormatUInt64(System.Runtime.CompilerServices.Unsafe.As<T, ulong>(ref value), format);
        if (typeof(T) == typeof(short))
            return NumberFormat.FormatInt64(System.Runtime.CompilerServices.Unsafe.As<T, short>(ref value), format, 2);
        if (typeof(T) == typeof(ushort))
            return NumberFormat.FormatUInt64(System.Runtime.CompilerServices.Unsafe.As<T, ushort>(ref value), format);
        if (typeof(T) == typeof(sbyte))
            return NumberFormat.FormatInt64(System.Runtime.CompilerServices.Unsafe.As<T, sbyte>(ref value), format, 1);
        if (typeof(T) == typeof(byte))
            return NumberFormat.FormatUInt64(System.Runtime.CompilerServices.Unsafe.As<T, byte>(ref value), format);
        // an object hole ($"{o:X}" with `object o = 255` binds T = object): the
        // number in the box (the box of an object is the object itself)
        if (typeof(T) == typeof(object) && value != null)
            return BoxedNumberText(value, format);
        return null;
    }

    // a boxed number with a format (the object hole); null: no number
    private static string? BoxedNumberText(object value, string format)
    {
        if (value is int i)
            return NumberFormat.FormatInt64(i, format, 4);
        if (value is long l)
            return NumberFormat.FormatInt64(l, format, 8);
        if (value is double d)
            return NumberFormat.FormatDouble(d, format);
        if (value is float f)
            return NumberFormat.FormatSingle(f, format);
        if (value is uint ui)
            return NumberFormat.FormatUInt64(ui, format);
        if (value is ulong ul)
            return NumberFormat.FormatUInt64(ul, format);
        if (value is short sh)
            return NumberFormat.FormatInt64(sh, format, 2);
        if (value is ushort us)
            return NumberFormat.FormatUInt64(us, format);
        if (value is sbyte sb)
            return NumberFormat.FormatInt64(sb, format, 1);
        if (value is byte by)
            return NumberFormat.FormatUInt64(by, format);
        return null;
    }

    public void AppendFormatted(string? value)
    {
        AppendString(value);
    }

    public void AppendFormatted(string? value, int alignment = 0, string? format = null)
    {
        AppendHole(value, alignment);      // a string: the format ignored, as in corlib
    }

    public void AppendFormatted(object? value, int alignment = 0, string? format = null)
    {
        string? s = null;
        if (value != null && format != null)
            s = BoxedNumberText(value, format);
        if (s == null)
            FormattableText<object?>(ref value, format, _provider, ref s);
        if (s == null && value != null)
            s = value.ToString();
        AppendHole(s, alignment);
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
            return "";
        fixed (char* p = _buf)
        {
            return CorlibString.Make(p, _len);
        }
    }

    public void Clear()
    {
        _len = 0;
    }

    // ---- the buffer ----

    private void Room(int extra)
    {
        int need = _len + extra + 1;
        if (_buf == null)
        {
            _buf = new char[need + 16];
            return;
        }
        if (need <= _buf.Length)
            return;
        int cap = _buf.Length * 2;
        if (cap < need)
            cap = need;
        char[] n = new char[cap];
        for (int i = 0; i < _len; i++)
            n[i] = _buf[i];
        _buf = n;
    }

    private void Put(int c)
    {
        Room(1);
        _buf[_len] = (char)c;
        _len = _len + 1;
    }

    private void AppendString(string? value)
    {
        int n = CorlibString.Length(value);
        if (n == 0)
            return;
        Room(n);
        fixed (char* from = value)
        {
            fixed (char* to = _buf)
            {
                CorlibString.CopyChars(from, to + _len, n);
            }
        }
        _len = _len + n;
    }

    // A hole: its text (null: empty), then aligned.
    private void AppendHole(string? s, int alignment)
    {
        int start = _len;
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
                _buf[start + i] = ' ';
            _len = _len + pad;
        }
        else if (-alignment > used)
        {
            int pad = -alignment - used;
            for (int i = 0; i < pad; i++)
                Put(32);
        }
    }
}
