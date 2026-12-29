// System.IO's text and binary readers and writers (C# roadmap 4.1).

namespace M12.CoreLib.Bcl.IO;

using System.Text;
using System.Threading.Tasks;

internal static class Chars
{
    internal static void CheckRange(char[] buffer, int index, int count)
    {
        if (buffer == null)
            throw new ArgumentNullException("buffer");
        if (index < 0)
            throw new ArgumentOutOfRangeException("index", "Non-negative number required.");
        if (count < 0)
            throw new ArgumentOutOfRangeException("count", "Non-negative number required.");
        if (buffer.Length - index < count)
            throw new ArgumentException("Offset and length were out of bounds for the array or count is greater than the number of elements from index to the end of the source collection.");
    }
}

public abstract class TextReader : IDisposable
{
    private static System.IO.TextReader? none;
    public static System.IO.TextReader Null { get { return none ??= new StringReader(""); } }

    public virtual int Peek() { return -1; }
    public virtual int Read() { return -1; }

    public virtual int Read(char[] buffer, int index, int count)
    {
        Chars.CheckRange(buffer, index, count);
        int n = 0;
        while (n < count)
        {
            int c = Read();
            if (c < 0)
                break;
            buffer[index + n++] = (char)c;
        }
        return n;
    }

    public virtual int ReadBlock(char[] buffer, int index, int count)
    {
        int n = 0;
        while (n < count)
        {
            int k = Read(buffer, index + n, count - n);
            if (k <= 0)
                break;
            n += k;
        }
        return n;
    }

    public virtual string ReadToEnd()
    {
        StringBuilder b = new StringBuilder();
        char[] c = new char[1024];
        int n;
        while ((n = Read(c, 0, c.Length)) > 0)
            b.Append(c, 0, n);
        return b.ToString();
    }

    public virtual string? ReadLine()
    {
        StringBuilder? b = null;
        while (true)
        {
            int c = Read();
            if (c < 0)
                return b == null ? null : b.ToString();
            b ??= new StringBuilder();
            if (c == '\n')
                return b.ToString();
            if (c == '\r')
            {
                if (Peek() == '\n')
                    Read();
                return b.ToString();
            }
            b.Append((char)c);
        }
    }

    public virtual Task<string?> ReadLineAsync() { return Task.Run(() => ReadLine()); }
    public virtual Task<string> ReadToEndAsync() { return Task.Run(() => ReadToEnd()); }
    public virtual void Close() { Dispose(true); }
    public void Dispose() { Dispose(true); }
    protected virtual void Dispose(bool disposing) { }
}

public class StringReader : System.IO.TextReader
{
    private string? s;
    private int at;

    public StringReader(string s) { this.s = s ?? throw new ArgumentNullException("s"); }

    private string Text() { return s ?? throw new ObjectDisposedException(null, "Cannot read from a closed TextReader."); }

    public override int Peek() { return at < Text().Length ? s![at] : -1; }
    public override int Read() { return at < Text().Length ? s![at++] : -1; }

    public override int Read(char[] buffer, int index, int count)
    {
        Chars.CheckRange(buffer, index, count);
        int n = Math.Min(Text().Length - at, count);
        s!.CopyTo(at, buffer, index, n);
        at += n;
        return n;
    }

    public override string ReadToEnd()
    {
        string r = Text().Substring(at);
        at = s!.Length;
        return r;
    }

    protected override void Dispose(bool disposing) { s = null; }
}

public class StreamReader : System.IO.TextReader
{
    private readonly System.IO.Stream stream;
    private Encoding encoding;
    private readonly bool stays;
    private readonly byte[] bytes;
    private int held;                       // bytes of a sequence cut off at the end of the last read
    private readonly char[] chars;
    private int at;
    private int have;
    private bool look;                      // the byte order mark is still to come
    private bool open = true;
    private bool end;

    public StreamReader(System.IO.Stream stream) : this(stream, null, true, -1, false) { }
    public StreamReader(System.IO.Stream stream, Encoding? encoding) : this(stream, encoding, true, -1, false) { }
    public StreamReader(System.IO.Stream stream, bool detectEncodingFromByteOrderMarks) : this(stream, null, detectEncodingFromByteOrderMarks, -1, false) { }

    public StreamReader(System.IO.Stream stream, Encoding encoding, bool detectEncodingFromByteOrderMarks) : this(stream, encoding, detectEncodingFromByteOrderMarks, -1, false) { }
    public StreamReader(System.IO.Stream stream, Encoding encoding, bool detectEncodingFromByteOrderMarks, int bufferSize) : this(stream, encoding, detectEncodingFromByteOrderMarks, bufferSize, false) { }

    public StreamReader(System.IO.Stream stream, Encoding? encoding = null, bool detectEncodingFromByteOrderMarks = true, int bufferSize = -1, bool leaveOpen = false)
    {
        if (stream == null)
            throw new ArgumentNullException("stream");
        if (!stream.CanRead)
            throw new ArgumentException("Stream was not readable.");
        this.stream = stream;
        this.encoding = encoding ?? Encoding.UTF8;
        look = detectEncodingFromByteOrderMarks;
        stays = leaveOpen;
        bytes = new byte[bufferSize < 128 ? 1024 : bufferSize];
        chars = new char[bytes.Length + 2];
    }

    public StreamReader(string path) : this(path, null) { }
    public StreamReader(string path, bool detectEncodingFromByteOrderMarks) : this(new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read), null, detectEncodingFromByteOrderMarks, -1, false) { }
    public StreamReader(string path, Encoding? encoding) : this(new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read), encoding) { }

    public virtual System.IO.Stream BaseStream { get { return stream; } }
    public virtual Encoding CurrentEncoding { get { return encoding; } }
    public bool EndOfStream { get { return Peek() < 0; } }

    private bool Fill()
    {
        if (!open)
            throw new ObjectDisposedException(null, "Cannot read from a closed TextReader.");
        at = have = 0;
        while (have == 0 && !end)
        {
            int n = stream.Read(bytes, held, bytes.Length - held);
            if (n == 0)
                end = true;
            n += held;
            if (look && n < 4 && !end)
            {
                held = n;
                continue;
            }
            int skip = look ? Mark(n) : 0;
            look = false;
            have = ((M12.CoreLib.Bcl.Text.Encoding)(object)encoding).Next(bytes, skip, n - skip, chars, end, out int used);
            used += skip;
            held = n - used;
            for (int i = 0; i < held; i++)
                bytes[i] = bytes[used + i];
        }
        return have > 0;
    }

    private int Mark(int n)
    {
        if (n >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encoding = Encoding.UTF8;
            return 3;
        }
        if (n >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0 && bytes[3] == 0)
        {
            encoding = Encoding.UTF32;
            return 4;
        }
        if (n >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            encoding = Encoding.Unicode;
            return 2;
        }
        if (n >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            encoding = Encoding.BigEndianUnicode;
            return 2;
        }
        return 0;
    }

    public override int Peek() { return at < have || Fill() ? chars[at] : -1; }
    public override int Read() { return at < have || Fill() ? chars[at++] : -1; }

    public override int Read(char[] buffer, int index, int count)
    {
        Chars.CheckRange(buffer, index, count);
        if (count == 0 || (at >= have && !Fill()))
            return 0;
        int n = Math.Min(have - at, count);
        Array.Copy(chars, at, buffer, index, n);
        at += n;
        return n;
    }

    public void DiscardBufferedData()
    {
        at = have = held = 0;
        end = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (!open)
            return;
        open = false;
        at = have = 0;
        if (!stays)
            stream.Dispose();
    }
}

public abstract class TextWriter : IDisposable
{
    private static System.IO.TextWriter? none;
    public static System.IO.TextWriter Null { get { return none ??= new NullWriter(); } }

    protected char[] CoreNewLine = { '\n' };

    protected TextWriter() { }
    protected TextWriter(IFormatProvider? formatProvider) { }

    public abstract Encoding Encoding { get; }
    public virtual IFormatProvider FormatProvider { get { return System.Globalization.CultureInfo.CurrentCulture; } }

    public virtual string NewLine
    {
        get { return new string(CoreNewLine); }
        set { CoreNewLine = (value ?? "\n").ToCharArray(); }
    }

    public virtual void Write(char value) { }

    public virtual void Write(char[] buffer, int index, int count)
    {
        Chars.CheckRange(buffer, index, count);
        for (int i = 0; i < count; i++)
            Write(buffer[index + i]);
    }

    public virtual void Write(char[]? buffer)
    {
        if (buffer != null)
            Write(buffer, 0, buffer.Length);
    }

    public virtual void Write(string? value)
    {
        if (value != null)
            Write(value.ToCharArray());
    }

    public virtual void Write(System.ReadOnlySpan<char> buffer) { Write(buffer.ToArray()); }
    public virtual void Write(StringBuilder? value) { Write(value == null ? null : value.ToString()); }
    public virtual void Write(bool value) { Write(value ? "True" : "False"); }
    public virtual void Write(int value) { Write(value.ToString()); }
    public virtual void Write(uint value) { Write(value.ToString()); }
    public virtual void Write(long value) { Write(value.ToString()); }
    public virtual void Write(ulong value) { Write(value.ToString()); }
    public virtual void Write(float value) { Write(value.ToString()); }
    public virtual void Write(double value) { Write(value.ToString()); }
    public virtual void Write(object? value) { if (value != null) Write(value.ToString()); }
    public virtual void Write(string format, object? arg0) { Write(string.Format(format, arg0)); }
    public virtual void Write(string format, object? arg0, object? arg1) { Write(string.Format(format, arg0, arg1)); }
    public virtual void Write(string format, object? arg0, object? arg1, object? arg2) { Write(string.Format(format, arg0, arg1, arg2)); }
    public virtual void Write(string format, params object?[] arg) { Write(string.Format(format, arg)); }

    public virtual void WriteLine() { Write(CoreNewLine); }

    public virtual void WriteLine(char value)
    {
        Write(value);
        WriteLine();
    }

    public virtual void WriteLine(char[]? buffer)
    {
        Write(buffer);
        WriteLine();
    }

    public virtual void WriteLine(char[] buffer, int index, int count)
    {
        Write(buffer, index, count);
        WriteLine();
    }

    // the line and its end in one write
    public virtual void WriteLine(string? value) { Write(value + NewLine); }
    public virtual void WriteLine(StringBuilder? value) { WriteLine(value == null ? "" : value.ToString()); }
    public virtual void WriteLine(System.ReadOnlySpan<char> buffer) { WriteLine(new string(buffer)); }
    public virtual void WriteLine(bool value) { WriteLine(value ? "True" : "False"); }
    public virtual void WriteLine(int value) { WriteLine(value.ToString()); }
    public virtual void WriteLine(uint value) { WriteLine(value.ToString()); }
    public virtual void WriteLine(long value) { WriteLine(value.ToString()); }
    public virtual void WriteLine(ulong value) { WriteLine(value.ToString()); }
    public virtual void WriteLine(float value) { WriteLine(value.ToString()); }
    public virtual void WriteLine(double value) { WriteLine(value.ToString()); }
    public virtual void WriteLine(object? value) { WriteLine(value == null ? "" : value.ToString()); }
    public virtual void WriteLine(string format, object? arg0) { WriteLine(string.Format(format, arg0)); }
    public virtual void WriteLine(string format, object? arg0, object? arg1) { WriteLine(string.Format(format, arg0, arg1)); }
    public virtual void WriteLine(string format, object? arg0, object? arg1, object? arg2) { WriteLine(string.Format(format, arg0, arg1, arg2)); }
    public virtual void WriteLine(string format, params object?[] arg) { WriteLine(string.Format(format, arg)); }

    public virtual Task WriteAsync(string? value) { return Task.Run(() => Write(value)); }
    public virtual Task WriteLineAsync(string? value) { return Task.Run(() => WriteLine(value)); }
    public virtual Task FlushAsync() { return Task.Run(() => Flush()); }
    public virtual void Flush() { }
    public virtual void Close() { Dispose(true); }
    public void Dispose() { Dispose(true); }
    protected virtual void Dispose(bool disposing) { }
}

internal sealed class NullWriter : System.IO.TextWriter
{
    public override Encoding Encoding { get { return Encoding.Unicode; } }
    public override void Write(char[] buffer, int index, int count) { }
    public override void Write(string? value) { }
}

public class StringWriter : System.IO.TextWriter
{
    private readonly StringBuilder b;
    private bool open = true;

    public StringWriter() : this(new StringBuilder()) { }
    public StringWriter(IFormatProvider? formatProvider) : this(new StringBuilder()) { }
    public StringWriter(StringBuilder sb) { b = sb ?? throw new ArgumentNullException("sb"); }

    private StringBuilder To() { return open ? b : throw new ObjectDisposedException(null, "Cannot write to a closed TextWriter."); }

    public override Encoding Encoding { get { return Encoding.Unicode; } }
    public virtual StringBuilder GetStringBuilder() { return b; }
    public override void Write(char value) { To().Append(value); }
    public override void Write(char[] buffer, int index, int count) { To().Append(buffer, index, count); }
    public override void Write(string? value) { To().Append(value); }
    public override string ToString() { return b.ToString(); }
    protected override void Dispose(bool disposing) { open = false; }
}

public class StreamWriter : System.IO.TextWriter
{
    private readonly System.IO.Stream stream;
    private readonly Encoding encoding;
    private readonly bool stays;
    private readonly char[] chars;
    private int n;
    private bool mark;                      // the byte order mark is still to go
    private bool open = true;

    public StreamWriter(System.IO.Stream stream) : this(stream, null, -1, false) { }
    public StreamWriter(System.IO.Stream stream, Encoding encoding) : this(stream, encoding, -1, false) { }

    public StreamWriter(System.IO.Stream stream, Encoding encoding, int bufferSize) : this(stream, encoding, bufferSize, false) { }

    public StreamWriter(System.IO.Stream stream, Encoding? encoding = null, int bufferSize = -1, bool leaveOpen = false)
    {
        if (stream == null)
            throw new ArgumentNullException("stream");
        if (!stream.CanWrite)
            throw new ArgumentException("Stream was not writable.");
        this.stream = stream;
        this.encoding = encoding ?? new UTF8Encoding(false);
        stays = leaveOpen;
        chars = new char[bufferSize < 128 ? 1024 : bufferSize];
        mark = !stream.CanSeek || stream.Position == 0;
    }

    public StreamWriter(string path) : this(path, false) { }
    public StreamWriter(string path, bool append) : this(path, append, new UTF8Encoding(false)) { }
    public StreamWriter(string path, bool append, Encoding encoding) : this(new System.IO.FileStream(path, append ? System.IO.FileMode.Append : System.IO.FileMode.Create, System.IO.FileAccess.Write), encoding) { }

    public virtual bool AutoFlush { get; set; }
    public virtual System.IO.Stream BaseStream { get { return stream; } }
    public override Encoding Encoding { get { return encoding; } }

    // `all`: also a first half of a surrogate pair at the end
    private void Out(bool toStream, bool all)
    {
        if (!open)
            throw new ObjectDisposedException(null, "Cannot write to a closed TextWriter.");
        if (mark)
        {
            mark = false;
            byte[] p = encoding.GetPreamble();
            if (p.Length > 0)
                stream.Write(p, 0, p.Length);
        }
        int k = n;
        if (k > 0 && !all && char.IsHighSurrogate(chars[k - 1]))
            k--;
        if (k > 0)
        {
            byte[] b = encoding.GetBytes(chars, 0, k);
            stream.Write(b, 0, b.Length);
            if (k < n)
                chars[0] = chars[k];
            n -= k;
        }
        if (toStream)
            stream.Flush();
    }

    private void Put(string s)
    {
        int i = 0;
        while (i < s.Length)
        {
            if (n == chars.Length)
                Out(false, false);
            int k = Math.Min(chars.Length - n, s.Length - i);
            s.CopyTo(i, chars, n, k);
            n += k;
            i += k;
        }
        if (AutoFlush)
            Out(true, false);
        else if (!open)
            Out(false, false);
    }

    public override void Write(char value)
    {
        if (n == chars.Length)
            Out(false, false);
        chars[n++] = value;
        if (AutoFlush || !open)
            Out(true, false);
    }

    public override void Write(char[] buffer, int index, int count) { Put(new string(buffer, index, count)); }

    public override void Write(string? value)
    {
        if (value != null)
            Put(value);
    }

    public override void Flush() { Out(true, false); }

    protected override void Dispose(bool disposing)
    {
        if (!open)
            return;
        try
        {
            Out(true, true);
        }
        finally
        {
            open = false;
            if (!stays)
                stream.Dispose();
        }
    }
}

public class BinaryWriter : IDisposable
{
    private readonly Encoding encoding;
    private readonly bool stays;
    protected System.IO.Stream OutStream;

    public BinaryWriter(System.IO.Stream output) : this(output, new UTF8Encoding(false), false) { }
    public BinaryWriter(System.IO.Stream output, Encoding encoding) : this(output, encoding, false) { }

    public BinaryWriter(System.IO.Stream output, Encoding encoding, bool leaveOpen)
    {
        if (output == null)
            throw new ArgumentNullException("output");
        if (encoding == null)
            throw new ArgumentNullException("encoding");
        if (!output.CanWrite)
            throw new ArgumentException("Stream was not writable.");
        OutStream = output;
        this.encoding = encoding;
        stays = leaveOpen;
    }

    public virtual System.IO.Stream BaseStream { get { OutStream.Flush(); return OutStream; } }
    public virtual void Flush() { OutStream.Flush(); }
    public virtual long Seek(int offset, System.IO.SeekOrigin origin) { return OutStream.Seek(offset, origin); }
    public virtual void Close() { Dispose(true); }
    public void Dispose() { Dispose(true); }

    protected virtual void Dispose(bool disposing)
    {
        if (stays)
            OutStream.Flush();
        else
            OutStream.Dispose();
    }

    private void Put(ulong v, int n)
    {
        byte[] b = new byte[n];
        for (int i = 0; i < n; i++)
            b[i] = (byte)(v >> (8 * i));
        OutStream.Write(b, 0, n);
    }

    public virtual void Write(bool value) { OutStream.WriteByte((byte)(value ? 1 : 0)); }
    public virtual void Write(byte value) { OutStream.WriteByte(value); }
    public virtual void Write(sbyte value) { OutStream.WriteByte((byte)value); }
    public virtual void Write(short value) { Put((ulong)value, 2); }
    public virtual void Write(ushort value) { Put(value, 2); }
    public virtual void Write(int value) { Put((ulong)value, 4); }
    public virtual void Write(uint value) { Put(value, 4); }
    public virtual void Write(long value) { Put((ulong)value, 8); }
    public virtual void Write(ulong value) { Put(value, 8); }
    public virtual void Write(float value) { Put(BitConverter.SingleToUInt32Bits(value), 4); }
    public virtual void Write(double value) { Put(BitConverter.DoubleToUInt64Bits(value), 8); }

    public virtual void Write(byte[] buffer)
    {
        if (buffer == null)
            throw new ArgumentNullException("buffer");
        OutStream.Write(buffer, 0, buffer.Length);
    }

    public virtual void Write(byte[] buffer, int index, int count) { OutStream.Write(buffer, index, count); }

    public virtual void Write(char ch)
    {
        if (char.IsSurrogate(ch))
            throw new ArgumentException("Unicode surrogate characters must be written out as pairs together in the same call, not individually. Consider passing in a character array instead.");
        Write(encoding.GetBytes(new char[] { ch }));
    }

    public virtual void Write(char[] chars) { Write(encoding.GetBytes(chars)); }

    /// <summary>The length in bytes (7 bits a byte), then the text.</summary>
    public virtual void Write(string value)
    {
        if (value == null)
            throw new ArgumentNullException("value");
        byte[] b = encoding.GetBytes(value);
        Write7BitEncodedInt(b.Length);
        OutStream.Write(b, 0, b.Length);
    }

    public void Write7BitEncodedInt(int value) { Write7BitEncodedInt64((uint)value); }

    public void Write7BitEncodedInt64(long value)
    {
        ulong v = (ulong)value;
        while (v > 0x7F)
        {
            Write((byte)(v | 0x80));
            v >>= 7;
        }
        Write((byte)v);
    }
}

public class BinaryReader : IDisposable
{
    private readonly System.IO.Stream stream;
    private readonly Encoding encoding;
    private readonly bool stays;

    public BinaryReader(System.IO.Stream input) : this(input, Encoding.UTF8, false) { }
    public BinaryReader(System.IO.Stream input, Encoding encoding) : this(input, encoding, false) { }

    public BinaryReader(System.IO.Stream input, Encoding encoding, bool leaveOpen)
    {
        if (input == null)
            throw new ArgumentNullException("input");
        if (encoding == null)
            throw new ArgumentNullException("encoding");
        if (!input.CanRead)
            throw new ArgumentException("Stream was not readable.");
        stream = input;
        this.encoding = encoding;
        stays = leaveOpen;
    }

    public virtual System.IO.Stream BaseStream { get { return stream; } }
    public virtual void Close() { Dispose(true); }
    public void Dispose() { Dispose(true); }

    protected virtual void Dispose(bool disposing)
    {
        if (!stays)
            stream.Dispose();
    }

    private ulong Get(int n)
    {
        byte[] b = new byte[n];
        stream.ReadExactly(b, 0, n);
        ulong v = 0;
        for (int i = 0; i < n; i++)
            v |= (ulong)b[i] << (8 * i);
        return v;
    }

    public virtual bool ReadBoolean() { return Get(1) != 0; }
    public virtual byte ReadByte() { return (byte)Get(1); }
    public virtual sbyte ReadSByte() { return (sbyte)Get(1); }
    public virtual short ReadInt16() { return (short)Get(2); }
    public virtual ushort ReadUInt16() { return (ushort)Get(2); }
    public virtual int ReadInt32() { return (int)Get(4); }
    public virtual uint ReadUInt32() { return (uint)Get(4); }
    public virtual long ReadInt64() { return (long)Get(8); }
    public virtual ulong ReadUInt64() { return Get(8); }
    public virtual float ReadSingle() { return BitConverter.UInt32BitsToSingle((uint)Get(4)); }
    public virtual double ReadDouble() { return BitConverter.UInt64BitsToDouble(Get(8)); }

    public virtual byte[] ReadBytes(int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException("count", "Non-negative number required.");
        byte[] b = new byte[count];
        int n = 0;
        while (n < count)
        {
            int k = stream.Read(b, n, count - n);
            if (k == 0)
                break;
            n += k;
        }
        if (n < count)
            Array.Resize(ref b, n);
        return b;
    }

    public virtual int Read(byte[] buffer, int index, int count) { return stream.Read(buffer, index, count); }

    public virtual char ReadChar()
    {
        byte[] b = new byte[4];
        char[] c = new char[2];
        for (int n = 0; n < 4; n++)
        {
            int v = stream.ReadByte();
            if (v < 0)
                throw new System.IO.EndOfStreamException();
            b[n] = (byte)v;
            int k = ((M12.CoreLib.Bcl.Text.Encoding)(object)encoding).Next(b, 0, n + 1, c, false, out int used);
            if (k == 1)
                return c[0];
            if (k > 1)
                break;
        }
        throw new ArgumentException("The output char buffer is too small to contain the decoded characters, encoding codepage '" + encoding.CodePage + "' and fallback 'System.Text.DecoderReplacementFallback'.", "chars");
    }

    public virtual string ReadString()
    {
        int n = Read7BitEncodedInt();
        if (n < 0)
            throw new System.IO.IOException("BinaryReader encountered an invalid string length of " + n + " characters.");
        byte[] b = new byte[n];
        stream.ReadExactly(b, 0, n);
        return encoding.GetString(b);
    }

    public int Read7BitEncodedInt()
    {
        uint v = 0;
        for (int shift = 0; shift < 35; shift += 7)
        {
            byte b = ReadByte();
            if (shift == 28 && b > 15)
                break;
            v |= (uint)(b & 0x7F) << shift;
            if (b < 0x80)
                return (int)v;
        }
        throw new FormatException("Too many bytes in what should have been a 7-bit encoded integer.");
    }

    public long Read7BitEncodedInt64()
    {
        ulong v = 0;
        for (int shift = 0; shift < 70; shift += 7)
        {
            byte b = ReadByte();
            if (shift == 63 && b > 1)
                break;
            v |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80)
                return (long)v;
        }
        throw new FormatException("Too many bytes in what should have been a 7-bit encoded integer.");
    }
}
