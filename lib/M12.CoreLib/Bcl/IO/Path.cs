// System.IO.Path, as .NET's on Linux: '/' only.

namespace M12.CoreLib.Bcl.IO;

public static class Path
{
    public static readonly char DirectorySeparatorChar = '/';
    public static readonly char AltDirectorySeparatorChar = '/';
    public static readonly char VolumeSeparatorChar = '/';
    public static readonly char PathSeparator = ':';

    private static void Check(string? path)
    {
        if (path == null)
            throw new ArgumentNullException("path");
        if (path.Length == 0)
            throw new ArgumentException("The path is empty.", "path");
        if (path.Contains('\0'))
            throw new ArgumentException("Null character in path.", "path");
    }

    public static bool IsPathRooted(string? path) { return path != null && path.Length > 0 && path[0] == '/'; }
    public static bool IsPathFullyQualified(string path) { return path == null ? throw new ArgumentNullException("path") : IsPathRooted(path); }
    public static string? GetPathRoot(string? path) { return string.IsNullOrEmpty(path) ? null : IsPathRooted(path) ? "/" : ""; }
    public static bool EndsInDirectorySeparator(string? path) { return !string.IsNullOrEmpty(path) && path[path.Length - 1] == '/'; }
    public static string TrimEndingDirectorySeparator(string path) { return EndsInDirectorySeparator(path) && path.Length > 1 ? path.Substring(0, path.Length - 1) : path; }

    private static string Squeeze(string s)
    {
        if (!s.Contains("//"))
            return s;
        System.Text.StringBuilder b = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
            if (s[i] != '/' || i == 0 || s[i - 1] != '/')
                b.Append(s[i]);
        return b.ToString();
    }

    public static string? GetDirectoryName(string? path)
    {
        if (string.IsNullOrEmpty(path) || path == "/")
            return null;
        int i = path.LastIndexOf('/');
        if (i < 0)
            return "";
        while (i > 0 && path[i - 1] == '/')
            i--;
        return i == 0 ? path.Trim('/').Length == 0 ? null : "/" : Squeeze(path.Substring(0, i));
    }

    public static string? GetFileName(string? path) { return path == null ? null : path.Substring(path.LastIndexOf('/') + 1); }

    private static int Dot(string path)
    {
        for (int i = path.Length - 1; i >= 0 && path[i] != '/'; i--)
            if (path[i] == '.')
                return i;
        return -1;
    }

    public static string? GetExtension(string? path)
    {
        if (path == null)
            return null;
        int i = Dot(path);
        return i < 0 || i == path.Length - 1 ? "" : path.Substring(i);
    }

    public static bool HasExtension(string? path) { return !string.IsNullOrEmpty(GetExtension(path)); }

    public static string? GetFileNameWithoutExtension(string? path)
    {
        string? n = GetFileName(path);
        if (n == null)
            return null;
        int i = n.LastIndexOf('.');
        return i < 0 ? n : n.Substring(0, i);
    }

    public static string? ChangeExtension(string? path, string? extension)
    {
        if (string.IsNullOrEmpty(path))
            return path;
        int i = Dot(path);
        string s = i < 0 ? path : path.Substring(0, i);
        return extension == null ? s : extension.StartsWith('.') ? s + extension : s + "." + extension;
    }

    private static string Two(string a, string b, bool rooted)
    {
        if (b.Length == 0)
            return a;
        if (a.Length == 0 || (rooted && b[0] == '/'))
            return b;
        return a[a.Length - 1] == '/' || (!rooted && b[0] == '/') ? a + b : a + "/" + b;
    }

    private static string Not(string? s, string name) { return s == null ? throw new ArgumentNullException(name) : s; }

    public static string Combine(string path1, string path2) { return Two(Not(path1, "path1"), Not(path2, "path2"), true); }
    public static string Combine(string path1, string path2, string path3) { return Two(Combine(path1, path2), Not(path3, "path3"), true); }
    public static string Combine(string path1, string path2, string path3, string path4) { return Two(Combine(path1, path2, path3), Not(path4, "path4"), true); }

    public static string Combine(params string[] paths)
    {
        if (paths == null)
            throw new ArgumentNullException("paths");
        string r = "";
        for (int i = 0; i < paths.Length; i++)
            r = Two(r, Not(paths[i], "paths"), true);
        return r;
    }

    public static string Join(string? path1, string? path2) { return Two(path1 ?? "", path2 ?? "", false); }
    public static string Join(string? path1, string? path2, string? path3) { return Two(Join(path1, path2), path3 ?? "", false); }

    public static string GetFullPath(string path)
    {
        Check(path);
        return GetFullPath(path, System.IO.Directory.GetCurrentDirectory());
    }

    public static string GetFullPath(string path, string basePath)
    {
        if (path == null)
            throw new ArgumentNullException("path");
        if (basePath == null)
            throw new ArgumentNullException("basePath");
        if (!IsPathRooted(basePath))
            throw new ArgumentException("Basepath argument is not fully qualified.", "basePath");
        string all = IsPathRooted(path) ? path : Two(basePath, path, false);
        string[] parts = all.Split('/');
        string[] keep = new string[parts.Length];
        int n = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i];
            if (p.Length == 0 || p == ".")
                continue;
            if (p == "..")
            {
                if (n > 0)
                    n--;
                continue;
            }
            keep[n++] = p;
        }
        string r = "/" + string.Join("/", keep, 0, n);
        return n > 0 && all[all.Length - 1] == '/' ? r + "/" : r;
    }

    public static string GetRelativePath(string relativeTo, string path)
    {
        string[] a = TrimEndingDirectorySeparator(GetFullPath(relativeTo)).Split('/');
        string[] b = TrimEndingDirectorySeparator(GetFullPath(path)).Split('/');
        int na = a.Length == 2 && a[1].Length == 0 ? 1 : a.Length;
        int nb = b.Length == 2 && b[1].Length == 0 ? 1 : b.Length;
        int i = 0;
        while (i < na && i < nb && a[i] == b[i])
            i++;
        System.Text.StringBuilder r = new System.Text.StringBuilder();
        for (int k = i; k < na; k++)
            r.Append(r.Length > 0 ? "/.." : "..");
        for (int k = i; k < nb; k++)
            r.Append(r.Length > 0 ? "/" : "").Append(b[k]);
        return r.Length == 0 ? "." : r.ToString();
    }

    public static char[] GetInvalidPathChars() { return new char[] { '\0' }; }
    public static char[] GetInvalidFileNameChars() { return new char[] { '\0', '/' }; }

    /// <summary>TMPDIR, else /TMP.</summary>
    public static string GetTempPath()
    {
        string? t = System.Environment.GetEnvironmentVariable("TMPDIR");
        if (string.IsNullOrEmpty(t))
            t = "/TMP";
        return t.EndsWith('/') ? t : t + "/";
    }

    public static string GetRandomFileName()
    {
        const string digits = "abcdefghijklmnopqrstuvwxyz012345";
        char[] c = new char[12];
        for (int i = 0; i < c.Length; i++)
            c[i] = i == 8 ? '.' : digits[System.Random.Shared.Next(32)];
        return new string(c);
    }

    public static string GetTempFileName()
    {
        while (true)
        {
            string p = GetTempPath() + "tmp" + GetRandomFileName().Substring(0, 6) + ".tmp";
            try
            {
                new System.IO.FileStream(p, System.IO.FileMode.CreateNew).Dispose();
                return p;
            }
            catch (System.IO.IOException) when (System.IO.File.Exists(p))
            {
            }
        }
    }
}
