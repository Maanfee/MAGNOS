// System.StringComparer. Only the invariant culture exists.

namespace M12.CoreLib.Bcl;

using System.Collections;
using System.Collections.Generic;
using System.Globalization;

public abstract class StringComparer : IComparer, IEqualityComparer, IComparer<string?>, IEqualityComparer<string?>
{
    private static StringComparer? ordinal, ordinalNoCase, invariant, invariantNoCase;

    public static StringComparer Ordinal { get { return ordinal ??= new Rule(System.StringComparison.Ordinal); } }
    public static StringComparer OrdinalIgnoreCase { get { return ordinalNoCase ??= new Rule(System.StringComparison.OrdinalIgnoreCase); } }
    public static StringComparer InvariantCulture { get { return invariant ??= new Rule(System.StringComparison.InvariantCulture); } }
    public static StringComparer InvariantCultureIgnoreCase { get { return invariantNoCase ??= new Rule(System.StringComparison.InvariantCultureIgnoreCase); } }
    public static StringComparer CurrentCulture { get { return InvariantCulture; } }
    public static StringComparer CurrentCultureIgnoreCase { get { return InvariantCultureIgnoreCase; } }

    public static StringComparer FromComparison(System.StringComparison comparisonType)
    {
        switch (comparisonType)
        {
            case System.StringComparison.CurrentCulture: return CurrentCulture;
            case System.StringComparison.CurrentCultureIgnoreCase: return CurrentCultureIgnoreCase;
            case System.StringComparison.InvariantCulture: return InvariantCulture;
            case System.StringComparison.InvariantCultureIgnoreCase: return InvariantCultureIgnoreCase;
            case System.StringComparison.Ordinal: return Ordinal;
            case System.StringComparison.OrdinalIgnoreCase: return OrdinalIgnoreCase;
        }
        throw new ArgumentException("The string comparison type passed in is currently not supported.", "comparisonType");
    }

    public static StringComparer Create(CultureInfo culture, bool ignoreCase) { return ignoreCase ? InvariantCultureIgnoreCase : InvariantCulture; }

    public abstract int Compare(string? x, string? y);
    public abstract bool Equals(string? x, string? y);
    public abstract int GetHashCode(string obj);
    int IEqualityComparer<string?>.GetHashCode(string? obj) { return GetHashCode(obj!); }

    public int Compare(object? x, object? y)
    {
        if (x == y)
            return 0;
        if (x == null)
            return -1;
        if (y == null)
            return 1;
        if (x is string a && y is string b)
            return Compare(a, b);
        if (x is IComparable c)
            return c.CompareTo(y);
        throw new ArgumentException("At least one object must implement IComparable.");
    }

    public new bool Equals(object? x, object? y)
    {
        if (x == y)
            return true;
        if (x == null || y == null)
            return false;
        return x is string a && y is string b ? Equals(a, b) : x.Equals(y);
    }

    public int GetHashCode(object obj)
    {
        if (obj == null)
            throw new ArgumentNullException("obj");
        return obj is string s ? GetHashCode(s) : obj.GetHashCode();
    }

    private sealed class Rule : StringComparer
    {
        private readonly System.StringComparison how;

        internal Rule(System.StringComparison how) { this.how = how; }

        public override int Compare(string? x, string? y) { return string.Compare(x, y, how); }
        public override bool Equals(string? x, string? y) { return string.Equals(x, y, how); }

        public override int GetHashCode(string obj)
        {
            if (obj == null)
                throw new ArgumentNullException("obj");
            return obj.GetHashCode(how);
        }

        public override bool Equals(object? obj) { return obj is Rule r && r.how == how; }
        public override int GetHashCode() { return (int)how; }
    }
}
