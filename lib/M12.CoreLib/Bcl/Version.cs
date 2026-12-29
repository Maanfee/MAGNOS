// System.Version (C# roadmap 4.1).

namespace M12.CoreLib.Bcl;

using System.Globalization;

public sealed class Version : ICloneable, IComparable, IComparable<System.Version>, IEquatable<System.Version>
{
    private readonly int major;
    private readonly int minor;
    private readonly int build = -1;
    private readonly int revision = -1;

    private static int Not(int n, string name) { return n < 0 ? throw new ArgumentOutOfRangeException(name, "Version's parameters must be greater than or equal to zero.") : n; }

    public Version() { }

    public Version(int major, int minor)
    {
        this.major = Not(major, "major");
        this.minor = Not(minor, "minor");
    }

    public Version(int major, int minor, int build) : this(major, minor) { this.build = Not(build, "build"); }
    public Version(int major, int minor, int build, int revision) : this(major, minor, build) { this.revision = Not(revision, "revision"); }

    public Version(string version)
    {
        if (version == null)
            throw new ArgumentNullException("version");
        int[]? p = Read(version, true);
        major = p![0];
        minor = p[1];
        build = p[2];
        revision = p[3];
    }

    private static int[]? Read(string s, bool fail)
    {
        string[] a = s.Split('.');
        if (a.Length < 2 || a.Length > 4)
            return fail ? throw new ArgumentException("Version string portion was too short or too long.", "input") : null;
        int[] p = { 0, 0, -1, -1 };
        for (int i = 0; i < a.Length; i++)
        {
            int n;
            if (!int.TryParse(a[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n) || n < 0)
            {
                if (!fail)
                    return null;
                n = int.Parse(a[i], NumberStyles.Integer, CultureInfo.InvariantCulture);
                throw new ArgumentOutOfRangeException("input", "Version's parameters must be greater than or equal to zero.");
            }
            p[i] = n;
        }
        return p;
    }

    public int Major { get { return major; } }
    public int Minor { get { return minor; } }
    public int Build { get { return build; } }
    public int Revision { get { return revision; } }

    public static System.Version Parse(string input) { return new System.Version(input == null ? throw new ArgumentNullException("input") : input); }

    public static bool TryParse(string? input, out System.Version? result)
    {
        result = input != null && Read(input, false) != null ? new System.Version(input) : null;
        return result != null;
    }

    public object Clone() { return MemberwiseClone(); }

    public int CompareTo(System.Version? value)
    {
        if (value is null)
            return 1;
        int c = major.CompareTo(value.Major);
        if (c == 0)
            c = minor.CompareTo(value.Minor);
        if (c == 0)
            c = build.CompareTo(value.Build);
        return c == 0 ? revision.CompareTo(value.Revision) : c;
    }

    public int CompareTo(object? version)
    {
        return version == null ? 1 : version is System.Version v ? CompareTo(v) : throw new ArgumentException("Object must be of type Version.");
    }

    public bool Equals(System.Version? obj) { return CompareTo(obj) == 0; }
    public override bool Equals(object? obj) { return obj is System.Version v && Equals(v); }
    public override int GetHashCode() { return (major & 0xF) << 28 | (minor & 0xFF) << 20 | (build & 0xFF) << 12 | (revision & 0xFFF); }
    public override string ToString() { return ToString(build < 0 ? 2 : revision < 0 ? 3 : 4); }

    public string ToString(int fieldCount)
    {
        if (fieldCount < 0 || fieldCount > (build < 0 ? 2 : revision < 0 ? 3 : 4))
            throw new ArgumentException("Argument must be between 0 and " + (build < 0 ? 2 : revision < 0 ? 3 : 4) + ".", "fieldCount");
        string s = fieldCount == 0 ? "" : major.ToString();
        if (fieldCount > 1)
            s += "." + minor;
        if (fieldCount > 2)
            s += "." + build;
        if (fieldCount > 3)
            s += "." + revision;
        return s;
    }

    private static int Order(Version? a, Version? b) { return a is null ? b is null ? 0 : -1 : a.CompareTo((System.Version?)(object?)b); }
    public static bool operator ==(Version? v1, Version? v2) { return Order(v1, v2) == 0; }
    public static bool operator !=(Version? v1, Version? v2) { return Order(v1, v2) != 0; }
    public static bool operator <(Version? v1, Version? v2) { return Order(v1, v2) < 0; }
    public static bool operator <=(Version? v1, Version? v2) { return Order(v1, v2) <= 0; }
    public static bool operator >(Version? v1, Version? v2) { return Order(v1, v2) > 0; }
    public static bool operator >=(Version? v1, Version? v2) { return Order(v1, v2) >= 0; }
}
