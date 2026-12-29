// System.Text.StringBuilder: one growing array of characters (C# roadmap 4.1).

namespace M12.CoreLib.Bcl.Text;

using System.Collections.Generic;
using System.Runtime.CompilerServices;

public sealed class StringBuilder
{
    private char[] buf;
    private int len;
    private readonly int max;

    public StringBuilder() : this(16, int.MaxValue) { }
    public StringBuilder(int capacity) : this(capacity, int.MaxValue) { }
    public StringBuilder(string? value) : this(value, 16) { }

    public StringBuilder(int capacity, int maxCapacity)
    {
        if (capacity > maxCapacity)
            throw new ArgumentOutOfRangeException("capacity", "Capacity exceeds maximum capacity.");
        if (maxCapacity < 1)
            throw new ArgumentOutOfRangeException("maxCapacity", "MaxCapacity must be one or greater.");
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity", "'capacity' must be greater than zero.");
        buf = new char[capacity == 0 ? 16 : capacity];
        max = maxCapacity;
    }

    public StringBuilder(string? value, int capacity) : this(value == null || value.Length < capacity ? capacity : value.Length, int.MaxValue)
    {
        Append(value);
    }

    public StringBuilder(string? value, int startIndex, int length, int capacity) : this(length > capacity ? length : capacity, int.MaxValue)
    {
        if (value == null)
            value = "";
        if (startIndex < 0 || length < 0 || startIndex > value.Length - length)
            throw new ArgumentOutOfRangeException("length", "Index and length must refer to a location within the string.");
        Append(value, startIndex, length);
    }

    public int MaxCapacity { get { return max; } }

    public int Capacity
    {
        get { return buf.Length; }
        set
        {
            if (value < len)
                throw new ArgumentOutOfRangeException("value", "capacity was less than the current size.");
            if (value > max)
                throw new ArgumentOutOfRangeException("value", "Capacity exceeds maximum capacity.");
            if (value != buf.Length)
                Array.Resize(ref buf, value);
        }
    }

    public int Length
    {
        get { return len; }
        set
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException("value", "Length cannot be less than zero.");
            if (value > max)
                throw new ArgumentOutOfRangeException("value", "capacity was less than the current size.");
            if (value > len)
            {
                Room(value - len);
                Array.Clear(buf, len, value - len);
            }
            len = value;
        }
    }

    [IndexerName("Chars")]
    public char this[int index]
    {
        get
        {
            if ((uint)index >= (uint)len)
                throw new IndexOutOfRangeException();
            return buf[index];
        }
        set
        {
            if ((uint)index >= (uint)len)
                throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than the size of the collection.");
            buf[index] = value;
        }
    }

    private void Room(int more)
    {
        if (more <= buf.Length - len)
            return;
        long need = (long)len + more;
        if (need > max)
            throw new ArgumentOutOfRangeException("valueCount", "capacity was less than the current size.");
        long n = (long)buf.Length * 2;
        if (n < need)
            n = need;
        if (n > 0x3FFFFFDF)
            n = need > 0x3FFFFFDF ? throw new OutOfMemoryException() : 0x3FFFFFDF;
        if (n > max)
            n = max;
        Array.Resize(ref buf, (int)n);
    }

    public int EnsureCapacity(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity", "'capacity' must be greater than zero.");
        if (capacity > buf.Length)
            Capacity = capacity;
        return buf.Length;
    }

    public StringBuilder Clear()
    {
        len = 0;
        return this;
    }

    public override string ToString() { return new string(buf, 0, len); }

    public string ToString(int startIndex, int length)
    {
        if (startIndex < 0)
            throw new ArgumentOutOfRangeException("startIndex", "StartIndex cannot be less than zero.");
        if (startIndex > len)
            throw new ArgumentOutOfRangeException("startIndex", "startIndex cannot be larger than length of string.");
        if (length < 0)
            throw new ArgumentOutOfRangeException("length", "Length cannot be less than zero.");
        if (startIndex > len - length)
            throw new ArgumentOutOfRangeException("length", "Index and length must refer to a location within the string.");
        return new string(buf, startIndex, length);
    }

    public bool Equals(StringBuilder? sb)
    {
        if (sb == null || sb.len != len)
            return false;
        for (int i = 0; i < len; i++)
            if (buf[i] != sb.buf[i])
                return false;
        return true;
    }

    public void CopyTo(int sourceIndex, char[] destination, int destinationIndex, int count)
    {
        if (destination == null)
            throw new ArgumentNullException("destination");
        if (count < 0)
            throw new ArgumentOutOfRangeException("count", "Argument count must not be negative.");
        if (destinationIndex < 0)
            throw new ArgumentOutOfRangeException("destinationIndex", "Index and count must refer to a location within the string/array/collection.");
        if (destinationIndex > destination.Length - count)
            throw new ArgumentException("Either offset did not refer to a position in the string, or there is an insufficient length of destination character array.");
        if ((uint)sourceIndex > (uint)len || sourceIndex > len - count)
            throw new ArgumentOutOfRangeException("sourceIndex", "Index was out of range. Must be non-negative and less than the size of the collection.");
        Array.Copy(buf, sourceIndex, destination, destinationIndex, count);
    }

    // ---- append

    public StringBuilder Append(char value)
    {
        if (len == buf.Length)
            Room(1);
        buf[len] = value;
        len++;
        return this;
    }

    public StringBuilder Append(char value, int repeatCount)
    {
        if (repeatCount < 0)
            throw new ArgumentOutOfRangeException("repeatCount", "Count cannot be less than zero.");
        Room(repeatCount);
        for (int i = 0; i < repeatCount; i++)
            buf[len + i] = value;
        len += repeatCount;
        return this;
    }

    public StringBuilder Append(string? value)
    {
        if (value != null)
        {
            Room(value.Length);
            value.CopyTo(0, buf, len, value.Length);
            len += value.Length;
        }
        return this;
    }

    public StringBuilder Append(string? value, int startIndex, int count)
    {
        if (value == null)
        {
            if (startIndex == 0 && count == 0)
                return this;
            throw new ArgumentNullException("value");
        }
        if (count < 0)
            throw new ArgumentOutOfRangeException("count", "Index and count must refer to a location within the string/array/collection.");
        if (startIndex < 0 || startIndex > value.Length - count)
            throw new ArgumentOutOfRangeException("startIndex", "Index was out of range. Must be non-negative and less than the size of the collection.");
        Room(count);
        value.CopyTo(startIndex, buf, len, count);
        len += count;
        return this;
    }

    public StringBuilder Append(char[]? value)
    {
        return value == null ? this : Append(value, 0, value.Length);
    }

    public StringBuilder Append(char[]? value, int startIndex, int charCount)
    {
        if (value == null)
        {
            if (startIndex == 0 && charCount == 0)
                return this;
            throw new ArgumentNullException("value");
        }
        if (startIndex < 0)
            throw new ArgumentOutOfRangeException("startIndex", "Value must be positive.");
        if (charCount < 0 || charCount > value.Length - startIndex)
            throw new ArgumentOutOfRangeException("charCount", "Index was out of range. Must be non-negative and less than the size of the collection.");
        Room(charCount);
        Array.Copy(value, startIndex, buf, len, charCount);
        len += charCount;
        return this;
    }

    public StringBuilder Append(System.ReadOnlySpan<char> value)
    {
        Room(value.Length);
        for (int i = 0; i < value.Length; i++)
            buf[len + i] = value[i];
        len += value.Length;
        return this;
    }

    public StringBuilder Append(StringBuilder? value)
    {
        return value == null ? this : Append(value.buf, 0, value.len);
    }

    public StringBuilder Append(StringBuilder? value, int startIndex, int count)
    {
        if (value == null)
        {
            if (startIndex == 0 && count == 0)
                return this;
            throw new ArgumentNullException("value");
        }
        if (startIndex < 0 || count < 0 || startIndex > value.len - count)
            throw new ArgumentOutOfRangeException("count", "Index and count must refer to a location within the string/array/collection.");
        return Append(value.buf, startIndex, count);
    }

    public StringBuilder Append(object? value) { return value == null ? this : Append(value.ToString()); }
    public StringBuilder Append(bool value) { return Append(value ? "True" : "False"); }
    public StringBuilder Append(sbyte value) { return Append(value.ToString()); }
    public StringBuilder Append(byte value) { return Append(value.ToString()); }
    public StringBuilder Append(short value) { return Append(value.ToString()); }
    public StringBuilder Append(ushort value) { return Append(value.ToString()); }
    public StringBuilder Append(int value) { return Append(value.ToString()); }
    public StringBuilder Append(uint value) { return Append(value.ToString()); }
    public StringBuilder Append(long value) { return Append(value.ToString()); }
    public StringBuilder Append(ulong value) { return Append(value.ToString()); }
    public StringBuilder Append(float value) { return Append(value.ToString()); }
    public StringBuilder Append(double value) { return Append(value.ToString()); }

    public StringBuilder Append(ref AppendInterpolatedStringHandler handler) { return this; }
    public StringBuilder Append(IFormatProvider? provider, ref AppendInterpolatedStringHandler handler) { return this; }

    public StringBuilder AppendLine() { return Append('\n'); }
    public StringBuilder AppendLine(string? value) { return Append(value).Append('\n'); }
    public StringBuilder AppendLine(ref AppendInterpolatedStringHandler handler) { return Append('\n'); }
    public StringBuilder AppendLine(IFormatProvider? provider, ref AppendInterpolatedStringHandler handler) { return Append('\n'); }

    public StringBuilder AppendFormat(string format, object? arg0) { return Append(string.Format(format, arg0)); }
    public StringBuilder AppendFormat(string format, object? arg0, object? arg1) { return Append(string.Format(format, arg0, arg1)); }
    public StringBuilder AppendFormat(string format, object? arg0, object? arg1, object? arg2) { return Append(string.Format(format, arg0, arg1, arg2)); }
    public StringBuilder AppendFormat(string format, params object?[] args) { return Append(string.Format(format, args)); }
    public StringBuilder AppendFormat(IFormatProvider? provider, string format, object? arg0) { return Append(string.Format(provider, format, arg0)); }
    public StringBuilder AppendFormat(IFormatProvider? provider, string format, object? arg0, object? arg1) { return Append(string.Format(provider, format, arg0, arg1)); }
    public StringBuilder AppendFormat(IFormatProvider? provider, string format, object? arg0, object? arg1, object? arg2) { return Append(string.Format(provider, format, arg0, arg1, arg2)); }
    public StringBuilder AppendFormat(IFormatProvider? provider, string format, params object?[] args) { return Append(string.Format(provider, format, args)); }

    public StringBuilder AppendJoin(string? separator, params object?[] values) { return Append(string.Join(separator, values)); }
    public StringBuilder AppendJoin(string? separator, params string?[] values) { return Append(string.Join(separator, values)); }
    public StringBuilder AppendJoin(char separator, params object?[] values) { return Append(string.Join(separator, values)); }
    public StringBuilder AppendJoin(char separator, params string?[] values) { return Append(string.Join(separator, values)); }
    public StringBuilder AppendJoin(string? separator, System.ReadOnlySpan<string?> values) { return Append(string.Join(separator, values)); }
    public StringBuilder AppendJoin(char separator, System.ReadOnlySpan<string?> values) { return Append(string.Join(separator, values)); }
    public StringBuilder AppendJoin(string? separator, System.ReadOnlySpan<object?> values) { return Append(string.Join(separator, values)); }
    public StringBuilder AppendJoin(char separator, System.ReadOnlySpan<object?> values) { return Append(string.Join(separator, values)); }
    public StringBuilder AppendJoin<T>(string? separator, IEnumerable<T> values) { return Append(string.Join<T>(separator, values)); }
    public StringBuilder AppendJoin<T>(char separator, IEnumerable<T> values) { return Append(string.Join<T>(separator, values)); }

    // ---- change

    public StringBuilder Insert(int index, string? value)
    {
        if ((uint)index > (uint)len)
            throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than or equal to the size of the collection.");
        if (value == null || value.Length == 0)
            return this;
        Room(value.Length);
        Array.Copy(buf, index, buf, index + value.Length, len - index);
        value.CopyTo(0, buf, index, value.Length);
        len += value.Length;
        return this;
    }

    public StringBuilder Insert(int index, string? value, int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException("count", "Non-negative number required.");
        string all = "";
        if (value != null)
        {
            StringBuilder b = new StringBuilder(value.Length * count);
            for (int i = 0; i < count; i++)
                b.Append(value);
            all = b.ToString();
        }
        return Insert(index, all);
    }

    public StringBuilder Insert(int index, char value) { return Insert(index, value.ToString()); }
    public StringBuilder Insert(int index, char[]? value) { return Insert(index, value == null ? null : new string(value)); }
    public StringBuilder Insert(int index, object? value) { return Insert(index, value == null ? null : value.ToString()); }
    public StringBuilder Insert(int index, bool value) { return Insert(index, value.ToString()); }
    public StringBuilder Insert(int index, byte value) { return Insert(index, value.ToString()); }
    public StringBuilder Insert(int index, short value) { return Insert(index, value.ToString()); }
    public StringBuilder Insert(int index, int value) { return Insert(index, value.ToString()); }
    public StringBuilder Insert(int index, uint value) { return Insert(index, value.ToString()); }
    public StringBuilder Insert(int index, long value) { return Insert(index, value.ToString()); }
    public StringBuilder Insert(int index, ulong value) { return Insert(index, value.ToString()); }
    public StringBuilder Insert(int index, float value) { return Insert(index, value.ToString()); }
    public StringBuilder Insert(int index, double value) { return Insert(index, value.ToString()); }

    public StringBuilder Remove(int startIndex, int length)
    {
        if (length < 0)
            throw new ArgumentOutOfRangeException("length", "Length cannot be less than zero.");
        if (startIndex < 0)
            throw new ArgumentOutOfRangeException("startIndex", "StartIndex cannot be less than zero.");
        if (length > len - startIndex)
            throw new ArgumentOutOfRangeException("length", "Index was out of range. Must be non-negative and less than or equal to the size of the collection.");
        Array.Copy(buf, startIndex + length, buf, startIndex, len - startIndex - length);
        len -= length;
        return this;
    }

    private void Range(int startIndex, int count)
    {
        if ((uint)startIndex > (uint)len)
            throw new ArgumentOutOfRangeException("startIndex", "Index was out of range. Must be non-negative and less than the size of the collection.");
        if (count < 0 || startIndex > len - count)
            throw new ArgumentOutOfRangeException("count", "Index and count must refer to a location within the string/array/collection.");
    }

    public StringBuilder Replace(char oldChar, char newChar) { return Replace(oldChar, newChar, 0, len); }

    public StringBuilder Replace(char oldChar, char newChar, int startIndex, int count)
    {
        Range(startIndex, count);
        for (int i = startIndex; i < startIndex + count; i++)
            if (buf[i] == oldChar)
                buf[i] = newChar;
        return this;
    }

    public StringBuilder Replace(string oldValue, string? newValue) { return Replace(oldValue, newValue, 0, len); }

    public StringBuilder Replace(string oldValue, string? newValue, int startIndex, int count)
    {
        Range(startIndex, count);
        if (oldValue == null)
            throw new ArgumentNullException("oldValue");
        if (oldValue.Length == 0)
            throw new ArgumentException("Empty name is not legal.", "oldValue");
        string part = new string(buf, startIndex, count).Replace(oldValue, newValue);
        if (part.Length == count)
        {
            part.CopyTo(0, buf, startIndex, count);
            return this;
        }
        string tail = new string(buf, startIndex + count, len - startIndex - count);
        len = startIndex;
        return Append(part).Append(tail);
    }

    /// <summary>What sb.Append($"...") is lowered to: the holes go straight
    /// into the builder.</summary>
    [InterpolatedStringHandler]
    public struct AppendInterpolatedStringHandler
    {
        private readonly StringBuilder sb;
        private readonly IFormatProvider? provider;

        public AppendInterpolatedStringHandler(int literalLength, int formattedCount, StringBuilder stringBuilder)
        {
            sb = stringBuilder;
            provider = null;
        }

        public AppendInterpolatedStringHandler(int literalLength, int formattedCount, StringBuilder stringBuilder, IFormatProvider? provider)
        {
            sb = stringBuilder;
            this.provider = provider;
        }

        public void AppendLiteral(string value) { sb.Append(value); }

        private void Hole<T>(T value, int alignment, string? format)
        {
            DefaultInterpolatedStringHandler h = new DefaultInterpolatedStringHandler(0, 1, provider);
            h.AppendFormatted<T>(value, alignment, format);
            sb.Append(h.ToStringAndClear());
        }

        public void AppendFormatted<T>(T value) { Hole<T>(value, 0, null); }
        public void AppendFormatted<T>(T value, string? format) { Hole<T>(value, 0, format); }
        public void AppendFormatted<T>(T value, int alignment) { Hole<T>(value, alignment, null); }
        public void AppendFormatted<T>(T value, int alignment, string? format) { Hole<T>(value, alignment, format); }
        public void AppendFormatted(string? value) { sb.Append(value); }
        public void AppendFormatted(string? value, int alignment = 0, string? format = null) { Hole<string?>(value, alignment, format); }
        public void AppendFormatted(object? value, int alignment = 0, string? format = null) { Hole<object?>(value, alignment, format); }
        public void AppendFormatted(System.ReadOnlySpan<char> value) { sb.Append(value); }
        public void AppendFormatted(System.ReadOnlySpan<char> value, int alignment = 0, string? format = null) { Hole<string?>(new string(value), alignment, format); }
    }
}
