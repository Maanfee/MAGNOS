// System.IO.File, Directory, FileInfo, DirectoryInfo (C# roadmap 4.1).

namespace M12.CoreLib.Bcl.IO;

using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Abi = M12.Abi.SyscallABI;

[Flags]
public enum FileAttributes { None = 0, ReadOnly = 1, Hidden = 2, System = 4, Directory = 16, Archive = 32, Normal = 128 }
public enum SearchOption { TopDirectoryOnly = 0, AllDirectories = 1 }

/// <summary>struct stat of a path (SYS_STAT_LINUX).</summary>
internal unsafe struct FileInfoOf
{
    internal int Mode;                      // 0: there is none
    internal int Errno;
    internal long Size;
    internal long Modified;                 // seconds since 1970
    internal long Accessed;
    internal long Changed;

    internal bool Directory { get { return (Mode & 0xF000) == 0x4000; } }

    internal static FileInfoOf Get(string path)
    {
        FileInfoOf r = default;
        byte[] z = Text8.Z(path);
        byte[] s = new byte[144];
        fixed (byte* p = &z[0])
            fixed (byte* q = &s[0])
                if ((int)SystemCall.Call(Abi.SYS_STAT_LINUX, (long)p, (long)q, 0) < 0)
                    r.Errno = SystemCall.Errno();
                else
                {
                    r.Mode = *(int*)(q + 24);
                    r.Size = *(long*)(q + 48);
                    r.Accessed = *(long*)(q + 72);
                    r.Modified = *(long*)(q + 88);
                    r.Changed = *(long*)(q + 104);
                }
        return r;
    }

    internal static bool IsDirectory(string path) { return path.Length > 0 && Get(path).Directory; }

    internal static int Call(int number, string path, long b, long c)
    {
        byte[] z = Text8.Z(path);
        fixed (byte* p = &z[0])
            return (int)SystemCall.Call(number, (long)p, b, c);
    }

    internal static System.DateTime Time(long seconds) { return new System.DateTime(621355968000000000 + seconds * 10000000, System.DateTimeKind.Utc); }

    // what a missing file's times are in .NET
    internal static System.DateTime Never { get { return new System.DateTime(504911232000000000, System.DateTimeKind.Utc); } }
}

internal static unsafe class Paths
{
    internal static void Rename(string from, string to)
    {
        byte[] a = Text8.Z(from);
        byte[] b = Text8.Z(to);
        fixed (byte* p = &a[0])
            fixed (byte* q = &b[0])
                if ((int)SystemCall.Call(Abi.SYS_RENAME, (long)p, (long)q, 0) < 0)
                {
                    int e = SystemCall.Errno();
                    throw IOFail.Of(e, e == Abi.ENOENT ? to : from, e == Abi.ENOENT);
                }
    }
}

public static unsafe class File
{
    private static string Full(string path)
    {
        if (path == null)
            throw new ArgumentNullException("path");
        if (path.Length == 0)
            throw new ArgumentException("The value cannot be an empty string.", "path");
        return System.IO.Path.GetFullPath(path);
    }

    public static bool Exists(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Contains('\0') || path[path.Length - 1] == '/')
            return false;
        FileInfoOf i = FileInfoOf.Get(path);
        return i.Mode != 0 && !i.Directory;
    }

    public static System.IO.FileStream Open(string path, System.IO.FileMode mode) { return new System.IO.FileStream(path, mode); }
    public static System.IO.FileStream Open(string path, System.IO.FileMode mode, System.IO.FileAccess access) { return new System.IO.FileStream(path, mode, access); }
    public static System.IO.FileStream Open(string path, System.IO.FileMode mode, System.IO.FileAccess access, System.IO.FileShare share) { return new System.IO.FileStream(path, mode, access, share); }
    public static System.IO.FileStream OpenRead(string path) { return new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read); }
    public static System.IO.FileStream OpenWrite(string path) { return new System.IO.FileStream(path, System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.Write); }
    public static System.IO.FileStream Create(string path) { return new System.IO.FileStream(path, System.IO.FileMode.Create); }
    public static System.IO.StreamReader OpenText(string path) { return new System.IO.StreamReader(path); }
    public static System.IO.StreamWriter CreateText(string path) { return new System.IO.StreamWriter(path); }
    public static System.IO.StreamWriter AppendText(string path) { return new System.IO.StreamWriter(path, true); }

    public static byte[] ReadAllBytes(string path)
    {
        using (System.IO.FileStream f = OpenRead(path))
        {
            byte[] b = new byte[Math.Max(f.Length, 64)];
            int n = 0;
            while (true)
            {
                int k = f.Read(b, n, b.Length - n);
                if (k == 0)
                    break;
                n += k;
                if (n == b.Length)
                {
                    int next = f.ReadByte();
                    if (next < 0)
                        break;
                    Array.Resize(ref b, b.Length * 2);
                    b[n++] = (byte)next;
                }
            }
            if (n != b.Length)
                Array.Resize(ref b, n);
            return b;
        }
    }

    public static void WriteAllBytes(string path, byte[] bytes)
    {
        if (bytes == null)
            throw new ArgumentNullException("bytes");
        using (System.IO.FileStream f = Create(path))
            f.Write(bytes, 0, bytes.Length);
    }

    public static string ReadAllText(string path) { return ReadAllText(path, Encoding.UTF8); }

    public static string ReadAllText(string path, Encoding encoding)
    {
        using (System.IO.StreamReader r = new System.IO.StreamReader(path, encoding))
            return r.ReadToEnd();
    }

    public static string[] ReadAllLines(string path) { return ReadAllLines(path, Encoding.UTF8); }

    public static string[] ReadAllLines(string path, Encoding encoding)
    {
        List<string> l = new List<string>();
        using (System.IO.StreamReader r = new System.IO.StreamReader(path, encoding))
        {
            string? s;
            while ((s = r.ReadLine()) != null)
                l.Add(s);
        }
        return l.ToArray();
    }

    public static IEnumerable<string> ReadLines(string path)
    {
        Full(path);
        return Lines(new System.IO.StreamReader(path));
    }

    private static IEnumerable<string> Lines(System.IO.StreamReader r)
    {
        using (r)
        {
            string? s;
            while ((s = r.ReadLine()) != null)
                yield return s;
        }
    }

    private static void Put(string path, bool append, string? text, Encoding? encoding)
    {
        using (System.IO.StreamWriter w = new System.IO.StreamWriter(path, append, encoding ?? new UTF8Encoding(false)))
            w.Write(text);
    }

    private static void Put(string path, bool append, IEnumerable<string> lines, Encoding? encoding)
    {
        if (lines == null)
            throw new ArgumentNullException("contents");
        using (System.IO.StreamWriter w = new System.IO.StreamWriter(path, append, encoding ?? new UTF8Encoding(false)))
            foreach (string s in lines)
                w.WriteLine(s);
    }

    public static void WriteAllText(string path, string? contents) { Put(path, false, contents, null); }
    public static void WriteAllText(string path, string? contents, Encoding encoding) { Put(path, false, contents, encoding); }
    public static void AppendAllText(string path, string? contents) { Put(path, true, contents, null); }
    public static void AppendAllText(string path, string? contents, Encoding encoding) { Put(path, true, contents, encoding); }
    public static void WriteAllLines(string path, string[] contents) { Put(path, false, contents, null); }
    public static void WriteAllLines(string path, IEnumerable<string> contents) { Put(path, false, contents, null); }
    public static void AppendAllLines(string path, IEnumerable<string> contents) { Put(path, true, contents, null); }

    public static Task<string> ReadAllTextAsync(string path) { return Task.Run(() => ReadAllText(path)); }
    public static Task<byte[]> ReadAllBytesAsync(string path) { return Task.Run(() => ReadAllBytes(path)); }
    public static Task WriteAllTextAsync(string path, string? contents) { return Task.Run(() => WriteAllText(path, contents)); }
    public static Task WriteAllBytesAsync(string path, byte[] bytes) { return Task.Run(() => WriteAllBytes(path, bytes)); }

    /// <summary>A file that is not there is no error.</summary>
    public static void Delete(string path)
    {
        string full = Full(path);
        FileInfoOf i = FileInfoOf.Get(full);
        if (i.Directory)
            throw IOFail.Of(Abi.EACCES, full);
        if (FileInfoOf.Call(Abi.SYS_FAT_DELETE, full, 0, 0) >= 0)
            return;
        int e = SystemCall.Errno();
        if (e != Abi.ENOENT || !FileInfoOf.IsDirectory(System.IO.Path.GetDirectoryName(full) ?? "/"))
            throw IOFail.Of(e, full, e == Abi.ENOENT);
    }

    public static void Move(string sourceFileName, string destFileName) { Move(sourceFileName, destFileName, false); }

    public static void Move(string sourceFileName, string destFileName, bool overwrite)
    {
        string from = Full(sourceFileName);
        string to = Full(destFileName);
        FileInfoOf i = FileInfoOf.Get(from);
        if (i.Mode == 0 || i.Directory)
            throw IOFail.Of(Abi.ENOENT, from);
        if (!overwrite && from != to && FileInfoOf.Get(to).Mode != 0)
            throw new System.IO.IOException("Cannot create a file when that file already exists.");
        Paths.Rename(from, to);
    }

    public static void Copy(string sourceFileName, string destFileName) { Copy(sourceFileName, destFileName, false); }

    public static void Copy(string sourceFileName, string destFileName, bool overwrite)
    {
        using (System.IO.FileStream f = OpenRead(sourceFileName))
            using (System.IO.FileStream t = new System.IO.FileStream(destFileName, overwrite ? System.IO.FileMode.Create : System.IO.FileMode.CreateNew, System.IO.FileAccess.Write))
                f.CopyTo(t);
    }

    internal static System.DateTime When(string path, int which)
    {
        FileInfoOf i = FileInfoOf.Get(Full(path));
        return i.Mode == 0 ? FileInfoOf.Never : FileInfoOf.Time(which == 0 ? i.Modified : which == 1 ? i.Accessed : i.Changed);
    }

    public static System.DateTime GetLastWriteTimeUtc(string path) { return When(path, 0); }
    public static System.DateTime GetLastWriteTime(string path) { return When(path, 0).ToLocalTime(); }
    public static System.DateTime GetLastAccessTimeUtc(string path) { return When(path, 1); }
    public static System.DateTime GetLastAccessTime(string path) { return When(path, 1).ToLocalTime(); }

    public static void SetLastWriteTimeUtc(string path, System.DateTime lastWriteTimeUtc)
    {
        string full = Full(path);
        long s = (lastWriteTimeUtc.Ticks - 621355968000000000) / 10000000;
        if (s < 0 || s > int.MaxValue)
            throw new ArgumentOutOfRangeException("lastWriteTimeUtc", "The UTC time represented when the offset is applied must be between year 1970 and 2038.");
        if (FileInfoOf.Call(Abi.SYS_PATHOP, full, Abi.FO_UTIME, s) < 0)
            throw IOFail.Of(SystemCall.Errno(), full);
    }

    public static void SetLastWriteTime(string path, System.DateTime lastWriteTime) { SetLastWriteTimeUtc(path, lastWriteTime); }

    public static System.IO.FileAttributes GetAttributes(string path)
    {
        string full = Full(path);
        FileInfoOf i = FileInfoOf.Get(full);
        if (i.Mode == 0)
            throw IOFail.Of(i.Errno, full);
        System.IO.FileAttributes a = i.Directory ? System.IO.FileAttributes.Directory : 0;
        if ((i.Mode & 0x92) == 0)
            a |= System.IO.FileAttributes.ReadOnly;
        return a == 0 ? System.IO.FileAttributes.Normal : a;
    }
}

public static unsafe class Directory
{
    private static string Full(string path)
    {
        if (path == null)
            throw new ArgumentNullException("path");
        if (path.Length == 0)
            throw new ArgumentException("The value cannot be an empty string.", "path");
        return System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
    }

    public static bool Exists(string? path) { return !string.IsNullOrEmpty(path) && !path.Contains('\0') && FileInfoOf.IsDirectory(path); }

    public static string GetCurrentDirectory()
    {
        byte[] b = new byte[4096];
        fixed (byte* p = &b[0])
        {
            int n = (int)SystemCall.Call(Abi.SYS_THREAD_CTL, M12.Abi.ThreadABI.TC_CWD, (long)p, b.Length);
            if (n < 1)
                throw IOFail.Of(SystemCall.Errno(), null);
            return Text8.Of(p, n - 1);
        }
    }

    public static void SetCurrentDirectory(string path)
    {
        string full = Full(path);
        if (FileInfoOf.Call(Abi.SYS_CHDIR, full, 0, 0) < 0)
            throw IOFail.Of(SystemCall.Errno(), full, true);
    }

    /// <summary>Every directory on the way that is missing too; one that is
    /// there is no error.</summary>
    public static System.IO.DirectoryInfo CreateDirectory(string path)
    {
        string full = Full(path);
        Make(full);
        return new System.IO.DirectoryInfo(full);
    }

    private static void Make(string full)
    {
        FileInfoOf i = FileInfoOf.Get(full);
        if (i.Directory)
            return;
        if (i.Mode != 0)
            throw IOFail.Of(Abi.EEXIST, full);
        string? up = System.IO.Path.GetDirectoryName(full);
        if (up != null && up.Length > 1)
            Make(up);
        if (FileInfoOf.Call(Abi.SYS_MKDIR, full, 0, 0) < 0)
        {
            int e = SystemCall.Errno();
            if (e != Abi.EEXIST || !FileInfoOf.IsDirectory(full))
                throw IOFail.Of(e, full, true);
        }
    }

    public static void Delete(string path) { Delete(path, false); }

    public static void Delete(string path, bool recursive)
    {
        string full = Full(path);
        FileInfoOf i = FileInfoOf.Get(full);
        if (i.Mode == 0)
            throw IOFail.Of(Abi.ENOENT, full, true);
        if (!i.Directory)
            throw new System.IO.IOException("The directory name is invalid : '" + full + "'");
        if (recursive)
        {
            List<Entry> l = List(full);
            for (int k = 0; k < l.Count; k++)
                if (l[k].Dir)
                    Delete(full + "/" + l[k].Name, true);
                else
                    System.IO.File.Delete(full + "/" + l[k].Name);
        }
        if (FileInfoOf.Call(Abi.SYS_FAT_RMDIR, full, 0, 0) < 0)
            throw IOFail.Of(SystemCall.Errno(), full, true);
    }

    public static void Move(string sourceDirName, string destDirName)
    {
        string from = Full(sourceDirName);
        string to = Full(destDirName);
        if (from == to)
            throw new System.IO.IOException("Source and destination path must be different.");
        if (FileInfoOf.Get(from).Mode == 0)
            throw IOFail.Of(Abi.ENOENT, from, true);
        if (FileInfoOf.Get(to).Mode != 0)
            throw new System.IO.IOException("Cannot create '" + to + "' because a file or directory with the same name already exists.");
        Paths.Rename(from, to);
    }

    internal struct Entry
    {
        internal string Name;
        internal bool Dir;
    }

    internal static List<Entry> List(string full)
    {
        FileInfoOf i = FileInfoOf.Get(full);
        if (i.Mode == 0)
            throw IOFail.Of(Abi.ENOENT, full, true);
        if (!i.Directory)
            throw new System.IO.IOException("Not a directory : '" + full + "'");
        List<Entry> l = new List<Entry>();
        int fd = Fd.Open(full, Abi.O_RDONLY | Abi.O_DIRECTORY | Abi.O_CLOEXEC);
        if (fd < 0)
            throw IOFail.Of(SystemCall.Errno(), full, true);
        try
        {
            byte[] b = new byte[8192];
            fixed (byte* p = &b[0])
                while (true)
                {
                    int n = (int)SystemCall.Call(Abi.SYS_GETDENTS64, fd, (long)p, b.Length);
                    if (n < 0)
                        throw IOFail.Of(SystemCall.Errno(), full, true);
                    if (n == 0)
                        break;
                    for (int at = 0; at < n; at += *(ushort*)(p + at + 16))
                    {
                        Entry e;
                        e.Name = Text8.At((long)(p + at + 19));
                        e.Dir = p[at + 18] == 4;
                        if (e.Name != "." && e.Name != "..")
                            l.Add(e);
                    }
                }
        }
        finally
        {
            Fd.Close(fd);
        }
        return l;
    }

    /// <summary>* any text, ? at most one character.</summary>
    internal static bool Match(string name, int i, string pattern, int k)
    {
        while (k < pattern.Length)
        {
            char c = pattern[k];
            if (c == '*')
            {
                for (int j = i; j <= name.Length; j++)
                    if (Match(name, j, pattern, k + 1))
                        return true;
                return false;
            }
            if (c == '?')
            {
                if (i < name.Length && Match(name, i + 1, pattern, k + 1))
                    return true;
                k++;
                continue;
            }
            if (i >= name.Length || name[i] != c)
                return false;
            i++;
            k++;
        }
        return i == name.Length;
    }

    // kinds: 1 files, 2 directories
    private static void Walk(string shown, string pattern, bool deep, int kinds, List<string> to)
    {
        List<Entry> l = List(System.IO.Path.GetFullPath(shown));
        for (int i = 0; i < l.Count; i++)
        {
            string p = System.IO.Path.Join(shown, l[i].Name);
            if ((kinds & (l[i].Dir ? 2 : 1)) != 0 && Match(l[i].Name, 0, pattern, 0))
                to.Add(p);
        }
        if (deep)
            for (int i = 0; i < l.Count; i++)
                if (l[i].Dir)
                    Walk(System.IO.Path.Join(shown, l[i].Name), pattern, true, kinds, to);
    }

    internal static List<string> Find(string path, string searchPattern, System.IO.SearchOption searchOption, int kinds)
    {
        Full(path);
        if (searchPattern == null)
            throw new ArgumentNullException("searchPattern");
        if (searchOption != System.IO.SearchOption.TopDirectoryOnly && searchOption != System.IO.SearchOption.AllDirectories)
            throw new ArgumentOutOfRangeException("searchOption", "Enum value was out of legal range.");
        List<string> l = new List<string>();
        Walk(path, searchPattern == "*.*" ? "*" : searchPattern, searchOption == System.IO.SearchOption.AllDirectories, kinds, l);
        return l;
    }

    public static string[] GetFiles(string path) { return GetFiles(path, "*"); }
    public static string[] GetFiles(string path, string searchPattern) { return GetFiles(path, searchPattern, System.IO.SearchOption.TopDirectoryOnly); }
    public static string[] GetFiles(string path, string searchPattern, System.IO.SearchOption searchOption) { return Find(path, searchPattern, searchOption, 1).ToArray(); }
    public static string[] GetDirectories(string path) { return GetDirectories(path, "*"); }
    public static string[] GetDirectories(string path, string searchPattern) { return GetDirectories(path, searchPattern, System.IO.SearchOption.TopDirectoryOnly); }
    public static string[] GetDirectories(string path, string searchPattern, System.IO.SearchOption searchOption) { return Find(path, searchPattern, searchOption, 2).ToArray(); }
    public static string[] GetFileSystemEntries(string path) { return GetFileSystemEntries(path, "*"); }
    public static string[] GetFileSystemEntries(string path, string searchPattern) { return Find(path, searchPattern, System.IO.SearchOption.TopDirectoryOnly, 3).ToArray(); }
    public static IEnumerable<string> EnumerateFiles(string path) { return GetFiles(path); }
    public static IEnumerable<string> EnumerateFiles(string path, string searchPattern) { return GetFiles(path, searchPattern); }
    public static IEnumerable<string> EnumerateFiles(string path, string searchPattern, System.IO.SearchOption searchOption) { return GetFiles(path, searchPattern, searchOption); }
    public static IEnumerable<string> EnumerateDirectories(string path) { return GetDirectories(path); }
    public static IEnumerable<string> EnumerateFileSystemEntries(string path) { return GetFileSystemEntries(path); }

    public static System.IO.DirectoryInfo? GetParent(string path)
    {
        string? up = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        return up == null ? null : new System.IO.DirectoryInfo(up);
    }

    public static System.DateTime GetLastWriteTimeUtc(string path) { return System.IO.File.GetLastWriteTimeUtc(path); }
}

/// <summary>What the file system says when it is asked: nothing is kept
/// between two properties.</summary>
public abstract class FileSystemInfo
{
    protected string FullPath = "";
    protected string OriginalPath = "";

    public virtual string FullName { get { return FullPath; } }
    public abstract string Name { get; }
    public abstract bool Exists { get; }
    public abstract void Delete();
    public string Extension { get { return System.IO.Path.GetExtension(FullPath)!; } }
    public void Refresh() { }
    public System.IO.FileAttributes Attributes { get { return System.IO.File.GetAttributes(FullPath); } }

    public System.DateTime LastWriteTimeUtc
    {
        get { return System.IO.File.GetLastWriteTimeUtc(FullPath); }
        set { System.IO.File.SetLastWriteTimeUtc(FullPath, value); }
    }

    public System.DateTime LastWriteTime
    {
        get { return LastWriteTimeUtc.ToLocalTime(); }
        set { LastWriteTimeUtc = value; }
    }

    public override string ToString() { return OriginalPath; }
}

public sealed class FileInfo : System.IO.FileSystemInfo
{
    public FileInfo(string fileName)
    {
        if (fileName == null)
            throw new ArgumentNullException("fileName");
        OriginalPath = fileName;
        FullPath = System.IO.Path.GetFullPath(fileName);
    }

    public override string Name { get { return System.IO.Path.GetFileName(FullPath)!; } }
    public override bool Exists { get { return System.IO.File.Exists(FullPath); } }
    public string? DirectoryName { get { return System.IO.Path.GetDirectoryName(FullPath); } }
    public System.IO.DirectoryInfo? Directory { get { return DirectoryName == null ? null : new System.IO.DirectoryInfo(DirectoryName); } }
    public bool IsReadOnly { get { return (Attributes & System.IO.FileAttributes.ReadOnly) != 0; } }

    public long Length
    {
        get
        {
            FileInfoOf i = FileInfoOf.Get(FullPath);
            return i.Mode == 0 || i.Directory ? throw new System.IO.FileNotFoundException("Could not find file '" + OriginalPath + "'.", OriginalPath) : i.Size;
        }
    }

    public override void Delete() { System.IO.File.Delete(FullPath); }
    public System.IO.FileStream Open(System.IO.FileMode mode) { return new System.IO.FileStream(FullPath, mode); }
    public System.IO.FileStream OpenRead() { return System.IO.File.OpenRead(FullPath); }
    public System.IO.FileStream OpenWrite() { return System.IO.File.OpenWrite(FullPath); }
    public System.IO.FileStream Create() { return System.IO.File.Create(FullPath); }

    public System.IO.FileInfo CopyTo(string destFileName) { return CopyTo(destFileName, false); }

    public System.IO.FileInfo CopyTo(string destFileName, bool overwrite)
    {
        System.IO.File.Copy(FullPath, destFileName, overwrite);
        return new System.IO.FileInfo(destFileName);
    }

    public void MoveTo(string destFileName)
    {
        System.IO.File.Move(FullPath, destFileName);
        OriginalPath = destFileName;
        FullPath = System.IO.Path.GetFullPath(destFileName);
    }
}

public sealed class DirectoryInfo : System.IO.FileSystemInfo
{
    public DirectoryInfo(string path)
    {
        if (path == null)
            throw new ArgumentNullException("path");
        OriginalPath = path;
        FullPath = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
    }

    public override string Name { get { return FullPath == "/" ? "/" : System.IO.Path.GetFileName(FullPath)!; } }
    public override bool Exists { get { return System.IO.Directory.Exists(FullPath); } }
    public System.IO.DirectoryInfo? Parent { get { return System.IO.Directory.GetParent(FullPath); } }
    public void Create() { System.IO.Directory.CreateDirectory(FullPath); }
    public System.IO.DirectoryInfo CreateSubdirectory(string path) { return System.IO.Directory.CreateDirectory(System.IO.Path.Combine(FullPath, path)); }
    public override void Delete() { System.IO.Directory.Delete(FullPath); }
    public void Delete(bool recursive) { System.IO.Directory.Delete(FullPath, recursive); }

    public System.IO.FileInfo[] GetFiles() { return GetFiles("*"); }

    public System.IO.FileInfo[] GetFiles(string searchPattern)
    {
        string[] n = System.IO.Directory.GetFiles(FullPath, searchPattern);
        System.IO.FileInfo[] r = new System.IO.FileInfo[n.Length];
        for (int i = 0; i < r.Length; i++)
            r[i] = new System.IO.FileInfo(n[i]);
        return r;
    }

    public System.IO.DirectoryInfo[] GetDirectories()
    {
        string[] n = System.IO.Directory.GetDirectories(FullPath);
        System.IO.DirectoryInfo[] r = new System.IO.DirectoryInfo[n.Length];
        for (int i = 0; i < r.Length; i++)
            r[i] = new System.IO.DirectoryInfo(n[i]);
        return r;
    }
}
