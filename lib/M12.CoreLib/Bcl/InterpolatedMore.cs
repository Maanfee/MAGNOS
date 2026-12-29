// $"..." in a user program: providers, span holes, IFormattable values
// (M12.CoreLib/InterpolatedString.cs has the rest).

namespace M12.CoreLib;

using System.Runtime.CompilerServices;

public unsafe partial struct DefaultInterpolatedStringHandler
{
    public DefaultInterpolatedStringHandler(int literalLength, int formattedCount, IFormatProvider? provider) : this(literalLength, formattedCount)
    {
        _provider = provider;
    }

    static partial void FormattableText<T>(ref T value, string? format, object? provider, ref string? s)
    {
        // a number's ToString() is the same text without a box
        if (typeof(T) == typeof(int) || typeof(T) == typeof(long) || typeof(T) == typeof(uint) || typeof(T) == typeof(ulong) || typeof(T) == typeof(char)
            || typeof(T) == typeof(byte) || typeof(T) == typeof(double) || typeof(T) == typeof(float) || typeof(T) == typeof(bool) || typeof(T) == typeof(string)
            || typeof(T) == typeof(short) || typeof(T) == typeof(ushort) || typeof(T) == typeof(sbyte))
            return;
        if (value is IFormattable f)
            s = f.ToString(format, (IFormatProvider?)provider) ?? "";
    }

    public void AppendFormatted(System.ReadOnlySpan<char> value) { AppendFormatted(value, 0, null); }

    public void AppendFormatted(System.ReadOnlySpan<char> value, int alignment = 0, string? format = null)
    {
        AppendHole(new string(value), alignment);
    }

    public System.ReadOnlySpan<char> Text { get { return new System.ReadOnlySpan<char>(_buf, 0, _len); } }
}
