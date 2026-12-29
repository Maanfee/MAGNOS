// System.IO.Stream, FileStream, MemoryStream (C# roadmap 4.1).

namespace M12.CoreLib.Bcl.IO;

using System.Threading;
using System.Threading.Tasks;
using Abi = M12.Abi.SyscallABI;

public enum SeekOrigin { Begin = 0, Current = 1, End = 2 }
public enum FileMode { CreateNew = 1, Create = 2, Open = 3, OpenOrCreate = 4, Truncate = 5, Append = 6 }
[Flags]
public enum FileAccess { Read = 1, Write = 2, ReadWrite = 3 }
[Flags]
public enum FileShare { None = 0, Read = 1, Write = 2, ReadWrite = 3, Delete = 4, Inheritable = 16 }
[Flags]
public enum FileOptions { None = 0, WriteThrough = unchecked((int)0x80000000), Asynchronous = 0x40000000, RandomAccess = 0x10000000, DeleteOnClose = 0x04000000, SequentialScan = 0x08000000 }

internal static class Checked
{
    internal static void Range(byte[] buffer, int offset, int count)
    {
        if (buffer == null)
            throw new ArgumentNullException("buffer");
        if (offset < 0)
            throw new ArgumentOutOfRangeException("offset", "Non-negative number required.");
        if (count < 0 || count > buffer.Length - offset)
            throw new ArgumentOutOfRangeException("count", "Offset and length were out of bounds for the array or count is greater than the number of elements from index to the end of the source collection.");
    }

    internal static ObjectDisposedException Closed() { return new ObjectDisposedException(null, "Cannot access a closed Stream."); }
}

public abstract class Stream : IDisposable, IAsyncDisposable
{
    private static System.IO.Stream? none;
    public static System.IO.Stream Null { get { return none ??= new NullStream(); } }

    public abstract bool CanRead { get; }
    public abstract bool CanSeek { get; }
    public abstract bool CanWrite { get; }
    public virtual bool CanTimeout { get { return false; } }
    public abstract long Length { get; }
    public abstract long Position { get; set; }
    public abstract void Flush();
    public abstract int Read(byte[] buffer, int offset, int count);
    public abstract long Seek(long offset, System.IO.SeekOrigin origin);
    public abstract void SetLength(long value);
    public abstract void Write(byte[] buffer, int offset, int count);

    public virtual int ReadByte()
    {
        byte[] b = new byte[1];
        return Read(b, 0, 1) == 0 ? -1 : b[0];
    }

    public virtual void WriteByte(byte value) { Write(new byte[] { value }, 0, 1); }

    public virtual int Read(System.Span<byte> buffer)
    {
        byte[] b = new byte[buffer.Length];
        int n = Read(b, 0, b.Length);
        new System.ReadOnlySpan<byte>(b, 0, n).CopyTo(buffer);
        return n;
    }

    public virtual void Write(System.ReadOnlySpan<byte> buffer) { Write(buffer.ToArray(), 0, buffer.Length); }

    public void ReadExactly(byte[] buffer, int offset, int count)
    {
        Checked.Range(buffer, offset, count);
        if (ReadAtLeast(buffer, offset, count) < count)
            throw new System.IO.EndOfStreamException();
    }

    private int ReadAtLeast(byte[] buffer, int offset, int count)
    {
        int got = 0;
        while (got < count)
        {
            int n = Read(buffer, offset + got, count - got);
            if (n == 0)
                break;
            got += n;
        }
        return got;
    }

    public void CopyTo(System.IO.Stream destination) { CopyTo(destination, 16384); }

    public virtual void CopyTo(System.IO.Stream destination, int bufferSize)
    {
        if (destination == null)
            throw new ArgumentNullException("destination");
        if (bufferSize <= 0)
            throw new ArgumentOutOfRangeException("bufferSize", "'bufferSize' must be a non-negative and non-zero value.");
        if (!destination.CanWrite)
            throw new NotSupportedException("Stream does not support writing.");
        byte[] b = new byte[bufferSize];
        int n;
        while ((n = Read(b, 0, b.Length)) != 0)
            destination.Write(b, 0, n);
    }

    // a file call blocks its thread: the asynchronous forms run on the pool

    public Task<int> ReadAsync(byte[] buffer, int offset, int count) { return ReadAsync(buffer, offset, count, CancellationToken.None); }

    public virtual Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Checked.Range(buffer, offset, count);
        return Task.Run(() => Read(buffer, offset, count), cancellationToken);
    }

    public Task WriteAsync(byte[] buffer, int offset, int count) { return WriteAsync(buffer, offset, count, CancellationToken.None); }

    public virtual Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Checked.Range(buffer, offset, count);
        return Task.Run(() => Write(buffer, offset, count), cancellationToken);
    }

    public Task FlushAsync() { return FlushAsync(CancellationToken.None); }
    public virtual Task FlushAsync(CancellationToken cancellationToken) { return Task.Run(() => Flush(), cancellationToken); }
    public Task CopyToAsync(System.IO.Stream destination) { return Task.Run(() => CopyTo(destination)); }

    public virtual void Close()
    {
        Dispose(true);
    }

    public void Dispose() { Close(); }
    protected virtual void Dispose(bool disposing) { }

    public virtual ValueTask DisposeAsync()
    {
        Dispose();
        return default(ValueTask);
    }
}

internal sealed class NullStream : System.IO.Stream
{
    public override bool CanRead { get { return true; } }
    public override bool CanSeek { get { return true; } }
    public override bool CanWrite { get { return true; } }
    public override long Length { get { return 0; } }
    public override long Position { get { return 0; } set { } }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) { return 0; }
    public override long Seek(long offset, System.IO.SeekOrigin origin) { return 0; }
    public override void SetLength(long value) { }
    public override void Write(byte[] buffer, int offset, int count) { }
}

/// <summary>The calls on an open file.</summary>
internal static unsafe class Fd
{
    private const int EINTR = Abi.EINTR;

    internal static int Open(string path, int flags)
    {
        byte[] z = Text8.Z(path);
        fixed (byte* p = &z[0])
            while (true)
            {
                int fd = (int)SystemCall.Call(Abi.SYS_OPEN, (long)p, flags, 0);
                if (fd >= 0 || SystemCall.Errno() != EINTR)
                    return fd;
            }
    }

    internal static void Close(int fd) { SystemCall.Call(Abi.SYS_CLOSE, fd, 0, 0); }

    internal static int Read(int fd, byte[] b, int at, int n, string? path)
    {
        if (n == 0)
            return 0;
        fixed (byte* p = &b[at])
            while (true)
            {
                int r = (int)SystemCall.Call(Abi.SYS_READ, fd, (long)p, n);
                if (r >= 0)
                    return r;
                int e = SystemCall.Errno();
                if (e != EINTR)
                    throw IOFail.Of(e, path);
            }
    }

    internal static void Write(int fd, byte[] b, int at, int n, string? path)
    {
        if (n == 0)
            return;
        fixed (byte* p = &b[at])
        {
            int done = 0;
            while (done < n)
            {
                int r = (int)SystemCall.Call(Abi.SYS_FWRITE, fd, (long)(p + done), n - done);
                if (r > 0)
                {
                    done += r;
                    continue;
                }
                int e = r == 0 ? Abi.ENOSPC : SystemCall.Errno();
                if (e != EINTR)
                    throw IOFail.Of(e, path);
            }
        }
    }

    /// <summary>-1: not a file one can seek in.</summary>
    internal static long Seek(int fd, long offset, int whence)
    {
        long v = offset;
        int r = (int)SystemCall.Call(Abi.SYS_LSEEK64, fd, (long)&v, whence);
        return r < 0 ? -1 : v;
    }

    internal static long Size(int fd)
    {
        long v = 0;
        return (int)SystemCall.Call(Abi.SYS_FSTAT64, fd, (long)&v, 0) < 0 ? -1 : v;
    }
}

public class FileStream : System.IO.Stream
{
    private int fd = -1;
    private readonly string path;
    private readonly bool reads;
    private readonly bool writes;
    private readonly bool seeks;
    private readonly bool deletes;
    private readonly long appendFrom = -1;
    private readonly byte[] buf;
    private int at;                         // the next byte in buf
    private int got;                        // bytes read into it; 0 while it holds bytes to write
    private long where;                     // the file offset of the kernel's side

    public FileStream(string path, System.IO.FileMode mode) : this(path, mode, mode == System.IO.FileMode.Append ? System.IO.FileAccess.Write : System.IO.FileAccess.ReadWrite) { }
    public FileStream(string path, System.IO.FileMode mode, System.IO.FileAccess access) : this(path, mode, access, System.IO.FileShare.Read, 4096, System.IO.FileOptions.None) { }
    public FileStream(string path, System.IO.FileMode mode, System.IO.FileAccess access, System.IO.FileShare share) : this(path, mode, access, share, 4096, System.IO.FileOptions.None) { }
    public FileStream(string path, System.IO.FileMode mode, System.IO.FileAccess access, System.IO.FileShare share, int bufferSize) : this(path, mode, access, share, bufferSize, System.IO.FileOptions.None) { }

    /// <summary>share is not enforced: Magnos has no file locks between programs.</summary>
    public FileStream(string path, System.IO.FileMode mode, System.IO.FileAccess access, System.IO.FileShare share, int bufferSize, System.IO.FileOptions options)
    {
        if (path == null)
            throw new ArgumentNullException("path");
        if (path.Length == 0)
            throw new ArgumentException("The path is empty.", "path");
        if (mode < System.IO.FileMode.CreateNew || mode > System.IO.FileMode.Append)
            throw new ArgumentOutOfRangeException("mode", "Enum value was out of legal range.");
        if (access < System.IO.FileAccess.Read || access > System.IO.FileAccess.ReadWrite)
            throw new ArgumentOutOfRangeException("access", "Enum value was out of legal range.");
        if (bufferSize < 0)
            throw new ArgumentOutOfRangeException("bufferSize", "Non-negative number required.");
        reads = (access & System.IO.FileAccess.Read) != 0;
        writes = (access & System.IO.FileAccess.Write) != 0;
        if (!writes && mode != System.IO.FileMode.Open && mode != System.IO.FileMode.OpenOrCreate)
            throw new ArgumentException("Combining FileMode: " + mode + " with FileAccess: " + access + " is invalid.", "access");
        if (mode == System.IO.FileMode.Append && reads)
            throw new ArgumentException("Append access can be requested only in write-only mode.", "access");
        this.path = System.IO.Path.GetFullPath(path);
        int f = reads && writes ? Abi.O_RDWR : writes ? Abi.O_WRONLY : Abi.O_RDONLY;
        f |= Abi.O_CLOEXEC;
        if (mode == System.IO.FileMode.CreateNew)
            f |= Abi.O_CREAT | Abi.O_EXCL;
        else if (mode == System.IO.FileMode.Create)
            f |= Abi.O_CREAT | Abi.O_TRUNC;
        else if (mode == System.IO.FileMode.OpenOrCreate || mode == System.IO.FileMode.Append)
            f |= Abi.O_CREAT;
        else if (mode == System.IO.FileMode.Truncate)
            f |= Abi.O_TRUNC;
        // a directory is no file, and opening one to read works
        if (FileInfoOf.IsDirectory(this.path))
            throw IOFail.Of(Abi.EACCES, this.path);
        fd = Fd.Open(this.path, f);
        if (fd < 0)
        {
            int e = SystemCall.Errno();
            throw IOFail.Of(e, this.path, e == Abi.ENOENT && !FileInfoOf.IsDirectory(System.IO.Path.GetDirectoryName(this.path) ?? "/"));
        }
        seeks = Fd.Seek(fd, 0, 1) >= 0;
        deletes = (options & System.IO.FileOptions.DeleteOnClose) != 0;
        buf = new byte[bufferSize < 2 ? 1 : bufferSize];
        if (mode == System.IO.FileMode.Append)
            appendFrom = where = Fd.Seek(fd, 0, 2);
    }

    /// <summary>An fd the program already has (Console).</summary>
    internal FileStream(int fd, bool reads, int bufferSize)
    {
        this.fd = fd;
        path = "";
        this.reads = reads;
        writes = !reads;
        buf = new byte[bufferSize];
    }

    public string Name { get { return path; } }
    public override bool CanRead { get { return fd >= 0 && reads; } }
    public override bool CanWrite { get { return fd >= 0 && writes; } }
    public override bool CanSeek { get { return fd >= 0 && seeks; } }

    private void Open()
    {
        if (fd < 0)
            throw new ObjectDisposedException(null, "Cannot access a closed file.");
    }

    private void Seekable()
    {
        Open();
        if (!seeks)
            throw new NotSupportedException("Stream does not support seeking.");
    }

    // bytes to write leave; bytes read ahead are given back
    private void Settle()
    {
        if (got > 0)
        {
            if (at < got)
                where = Fd.Seek(fd, where - (got - at), 0);
            got = 0;
            at = 0;
        }
        else if (at > 0)
        {
            int n = at;
            at = 0;
            Fd.Write(fd, buf, 0, n, path);
            where += n;
        }
    }

    public override long Length
    {
        get
        {
            Seekable();
            long n = Fd.Size(fd);
            return got == 0 && where + at > n ? where + at : n;
        }
    }

    public override long Position
    {
        get
        {
            Seekable();
            return got > 0 ? where - (got - at) : where + at;
        }
        set
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException("value", "Non-negative number required.");
            Seek(value, System.IO.SeekOrigin.Begin);
        }
    }

    public override long Seek(long offset, System.IO.SeekOrigin origin)
    {
        if (origin < System.IO.SeekOrigin.Begin || origin > System.IO.SeekOrigin.End)
            throw new ArgumentException("Invalid seek origin.", "origin");
        Seekable();
        Settle();
        long to = origin == System.IO.SeekOrigin.Begin ? offset : origin == System.IO.SeekOrigin.Current ? where + offset : Fd.Size(fd) + offset;
        if (to < 0)
            throw new System.IO.IOException("An attempt was made to move the file pointer before the beginning of the file.");
        if (appendFrom >= 0 && to < appendFrom)
            throw new System.IO.IOException("Unable seek backward to overwrite data that previously existed in a file opened in Append mode.");
        long r = Fd.Seek(fd, to, 0);
        if (r < 0)
            throw IOFail.Of(SystemCall.Errno(), path);
        return where = r;
    }

    public override void SetLength(long value)
    {
        if (value < 0)
            throw new ArgumentOutOfRangeException("value", "Non-negative number required.");
        Seekable();
        if (!writes)
            throw new NotSupportedException("Stream does not support writing.");
        Settle();
        if (value > int.MaxValue)
            throw IOFail.Of(Abi.EFBIG, path);
        if ((int)SystemCall.Call(Abi.SYS_FDOP, fd, Abi.FO_TRUNCATE, value) < 0)
            throw IOFail.Of(SystemCall.Errno(), path);
        if (where > value)
            where = Fd.Seek(fd, value, 0);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        Checked.Range(buffer, offset, count);
        Open();
        if (!reads)
            throw new NotSupportedException("Stream does not support reading.");
        if (got == 0)
            Settle();
        if (at < got)
        {
            int n = Math.Min(count, got - at);
            Array.Copy(buf, at, buffer, offset, n);
            at += n;
            return n;
        }
        got = at = 0;
        if (count >= buf.Length)
        {
            int n = Fd.Read(fd, buffer, offset, count, path);
            where += n;
            return n;
        }
        got = Fd.Read(fd, buf, 0, buf.Length, path);
        where += got;
        int k = Math.Min(count, got);
        Array.Copy(buf, 0, buffer, offset, k);
        at = k;
        if (got == 0)
            at = 0;
        return k;
    }

    public override int ReadByte()
    {
        if (at < got)
            return buf[at++];
        return base.ReadByte();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        Checked.Range(buffer, offset, count);
        Open();
        if (!writes)
            throw new NotSupportedException("Stream does not support writing.");
        if (got > 0)
            Settle();
        if (count > buf.Length - at)
        {
            Settle();
            if (count >= buf.Length)
            {
                Fd.Write(fd, buffer, offset, count, path);
                where += count;
                return;
            }
        }
        Array.Copy(buffer, offset, buf, at, count);
        at += count;
    }

    public override void WriteByte(byte value)
    {
        if (fd >= 0 && writes && got == 0 && at < buf.Length)
        {
            buf[at++] = value;
            return;
        }
        base.WriteByte(value);
    }

    public override void Flush() { Flush(false); }

    /// <summary>The kernel writes a file's data and metadata to the disk before
    /// a write returns (docs/VFSContract.md): nothing is left for flushToDisk.</summary>
    public virtual void Flush(bool flushToDisk)
    {
        Open();
        if (got == 0)
            Settle();
    }

    protected override void Dispose(bool disposing)
    {
        if (fd < 0)
            return;
        try
        {
            if (got == 0)
                Settle();
        }
        finally
        {
            Fd.Close(fd);
            fd = -1;
            if (deletes)
                System.IO.File.Delete(path);
        }
    }
}

public class MemoryStream : System.IO.Stream
{
    private byte[] data;
    private readonly int from;
    private int at;                         // from `from` on, as len
    private int len;
    private readonly bool grows;
    private readonly bool writes;
    private readonly bool shown;
    private bool open = true;

    public MemoryStream() : this(0) { }

    public MemoryStream(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity", "Non-negative number required.");
        data = capacity == 0 ? Array.Empty<byte>() : new byte[capacity];
        grows = writes = shown = true;
    }

    public MemoryStream(byte[] buffer) : this(buffer, true) { }

    public MemoryStream(byte[] buffer, bool writable)
    {
        if (buffer == null)
            throw new ArgumentNullException("buffer");
        data = buffer;
        len = buffer.Length;
        writes = writable;
    }

    public MemoryStream(byte[] buffer, int index, int count) : this(buffer, index, count, true, false) { }
    public MemoryStream(byte[] buffer, int index, int count, bool writable) : this(buffer, index, count, writable, false) { }

    public MemoryStream(byte[] buffer, int index, int count, bool writable, bool publiclyVisible)
    {
        Checked.Range(buffer, index, count);
        data = buffer;
        from = index;
        len = count;
        writes = writable;
        shown = publiclyVisible;
    }

    public override bool CanRead { get { return open; } }
    public override bool CanSeek { get { return open; } }
    public override bool CanWrite { get { return open && writes; } }

    private void Open()
    {
        if (!open)
            throw Checked.Closed();
    }

    private void Writable()
    {
        Open();
        if (!writes)
            throw new NotSupportedException("Stream does not support writing.");
    }

    public override void Flush() { }
    public override long Length { get { Open(); return len; } }

    public override long Position
    {
        get { Open(); return at; }
        set
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException("value", "Non-negative number required.");
            Open();
            if (value > int.MaxValue)
                throw new ArgumentOutOfRangeException("value", "Stream length must be non-negative and less than the maximum array length 0x7FFFFFC7 - origin.");
            at = (int)value;
        }
    }

    public virtual int Capacity
    {
        get { Open(); return data.Length - from; }
        set
        {
            if (value < len)
                throw new ArgumentOutOfRangeException("value", "capacity was less than the current size.");
            Open();
            if (value == data.Length - from)
                return;
            if (!grows)
                throw new NotSupportedException("Memory stream is not expandable.");
            Array.Resize(ref data, value);
        }
    }

    private void Room(int n)
    {
        if (n < 0)
            throw new System.IO.IOException("Stream was too long.");
        if (n <= data.Length - from)
            return;
        if (!grows)
            throw new NotSupportedException("Memory stream is not expandable.");
        int c = Math.Max(n, 256);
        if (c < data.Length * 2)
            c = data.Length * 2;
        Capacity = c;
    }

    public override long Seek(long offset, System.IO.SeekOrigin loc)
    {
        Open();
        long to = loc == System.IO.SeekOrigin.Begin ? offset : loc == System.IO.SeekOrigin.Current ? at + offset : loc == System.IO.SeekOrigin.End ? len + offset
            : throw new ArgumentException("Invalid seek origin.");
        if (to < 0)
            throw new System.IO.IOException("An attempt was made to move the position before the beginning of the stream.");
        if (to > int.MaxValue)
            throw new ArgumentOutOfRangeException("offset", "Stream length must be non-negative and less than the maximum array length 0x7FFFFFC7 - origin.");
        return at = (int)to;
    }

    public override void SetLength(long value)
    {
        if (value < 0 || value > int.MaxValue - from)
            throw new ArgumentOutOfRangeException("value", "Stream length must be non-negative and less than the maximum array length 0x7FFFFFC7 - origin.");
        Writable();
        int n = (int)value;
        Room(n);
        if (n > len)
            Array.Clear(data, from + len, n - len);
        len = n;
        if (at > len)
            at = len;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        Checked.Range(buffer, offset, count);
        Open();
        int n = Math.Min(len - at, count);
        if (n <= 0)
            return 0;
        Array.Copy(data, from + at, buffer, offset, n);
        at += n;
        return n;
    }

    public override int ReadByte()
    {
        Open();
        return at < len ? data[from + at++] : -1;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        Checked.Range(buffer, offset, count);
        Writable();
        int end = at + count;
        Room(end);
        if (at > len)
            Array.Clear(data, from + len, at - len);
        Array.Copy(buffer, offset, data, from + at, count);
        at = end;
        if (end > len)
            len = end;
    }

    public override void WriteByte(byte value)
    {
        Writable();
        Room(at + 1);
        if (at > len)
            Array.Clear(data, from + len, at - len);
        data[from + at++] = value;
        if (at > len)
            len = at;
    }

    public virtual byte[] ToArray()
    {
        byte[] b = new byte[len];
        Array.Copy(data, from, b, 0, len);
        return b;
    }

    public virtual byte[] GetBuffer() { return shown ? data : throw new System.UnauthorizedAccessException("MemoryStream's internal buffer cannot be accessed."); }

    public virtual void WriteTo(System.IO.Stream stream)
    {
        if (stream == null)
            throw new ArgumentNullException("stream");
        Open();
        stream.Write(data, from, len);
    }

    protected override void Dispose(bool disposing) { open = false; }
}
