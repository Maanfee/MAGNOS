// System.String's members beyond M12.CoreLib/CorlibString.cs (C# roadmap
// 4.1): comparing, searching, cutting, joining, and the interfaces a string has
// (BclInterfaces.cs). `self` is the string the member is called on.
//
// Culture: Magnos has the invariant culture and no culture data, and does what
// .NET does in its invariant globalization mode - every comparison is by the
// UTF-16 values, IgnoreCase by the simple upper-case mapping of each character.

using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Base = M12.CoreLib.CorlibString;

namespace M12.CoreLib.Bcl;

public enum StringComparison
{
    CurrentCulture = 0,
    CurrentCultureIgnoreCase = 1,
    InvariantCulture = 2,
    InvariantCultureIgnoreCase = 3,
    Ordinal = 4,
    OrdinalIgnoreCase = 5,
}

[Flags]
public enum StringSplitOptions
{
    None = 0,
    RemoveEmptyEntries = 1,
    TrimEntries = 2,
}

/// <summary>System.CharEnumerator: the characters of a string.</summary>
public sealed class CharEnumerator : IEnumerator<char>
{
    private readonly string text;
    private int index = -1;

    internal CharEnumerator(string text)
    {
        this.text = text;
    }

    public bool MoveNext()
    {
        if (index >= text.Length)
            return false;
        index = index + 1;
        return index < text.Length;
    }

    public char Current
    {
        get
        {
            if (index < 0)
                throw new InvalidOperationException("Enumeration has not started. Call MoveNext.");
            if (index >= text.Length)
                throw new InvalidOperationException("Enumeration already finished.");
            return text[index];
        }
    }

    object IEnumerator.Current
    {
        get { return Current; }
    }

    public void Reset()
    {
        index = -1;
    }

    public void Dispose()
    {
    }
}

public static unsafe class CorlibString
{
    private static void This(string? self)
    {
        if (self == null)
            throw new NullReferenceException();
    }

    private static void NotNull(object? o, string name)
    {
        if (o == null)
            throw new ArgumentNullException(name);
    }

    // true: ignore the case; throws for a value that is no StringComparison
    private static bool Folds(StringComparison c)
    {
        if ((uint)c > 5)
            throw new ArgumentException("The string comparison type passed in is currently not supported.", "comparisonType");
        return ((int)c & 1) != 0;
    }

    private static bool Folds(CompareOptions o)
    {
        return (o & (CompareOptions.IgnoreCase | CompareOptions.OrdinalIgnoreCase)) != 0;
    }

    // ---- interfaces

    public static CharEnumerator GetEnumerator(string self)
    {
        This(self);
        return new CharEnumerator(self);
    }

    internal static IEnumerator<char> IEnumerable1_GetEnumerator(string self)
    {
        return new CharEnumerator(self);
    }

    internal static IEnumerator IEnumerable_GetEnumerator(string self)
    {
        return new CharEnumerator(self);
    }

    public static int CompareTo(string self, string? strB)
    {
        This(self);
        return CompareOrdinal(self, strB);
    }

    public static int CompareTo(string self, object? value)
    {
        This(self);
        if (value == null)
            return 1;
        if (value is string s)
            return CompareOrdinal(self, s);
        throw new ArgumentException("Object must be of type String.");
    }

    // ---- comparing

    public static int CompareOrdinal(string? strA, string? strB)
    {
        if ((object?)strA == strB)
            return 0;
        if (strA == null)
            return -1;
        if (strB == null)
            return 1;
        fixed (char* a = strA)
        {
            fixed (char* b = strB)
            {
                return CompareChars(a, strA.Length, b, strB.Length, false);
            }
        }
    }

    internal static int CompareChars(char* a, int na, char* b, int nb, bool fold)
    {
        int n = na < nb ? na : nb;
        for (int i = 0; i < n; i++)
        {
            int ca = a[i], cb = b[i];
            if (ca == cb)
                continue;
            if (fold)
            {
                ca = CharData.Upper(ca);
                cb = CharData.Upper(cb);
                if (ca == cb)
                    continue;
            }
            return ca - cb;
        }
        return na - nb;
    }

    // part of a against part of b, a missing string first; lengths cut to what there is
    private static int Part(string? strA, int indexA, string? strB, int indexB, int length, bool fold)
    {
        if (strA == null || strB == null)
            return (object?)strA == strB ? 0 : strA == null ? -1 : 1;
        if (length < 0)
            throw new ArgumentOutOfRangeException("length");
        if (indexA < 0 || indexA > strA.Length)
            throw new ArgumentOutOfRangeException("indexA");
        if (indexB < 0 || indexB > strB.Length)
            throw new ArgumentOutOfRangeException("indexB");
        int na = strA.Length - indexA, nb = strB.Length - indexB;
        if (na > length)
            na = length;
        if (nb > length)
            nb = length;
        fixed (char* a = strA)
        {
            fixed (char* b = strB)
            {
                return CompareChars(a + indexA, na, b + indexB, nb, fold);
            }
        }
    }

    public static int CompareOrdinal(string? strA, int indexA, string? strB, int indexB, int length)
    {
        return Part(strA, indexA, strB, indexB, length, false);
    }

    private static int Whole(string? a, string? b, bool fold)
    {
        if (!fold)
            return CompareOrdinal(a, b);
        if (a == null || b == null)
            return (object?)a == b ? 0 : a == null ? -1 : 1;
        return Part(a, 0, b, 0, int.MaxValue, true);
    }

    public static int Compare(string? strA, string? strB) { return CompareOrdinal(strA, strB); }
    public static int Compare(string? strA, string? strB, bool ignoreCase) { return Whole(strA, strB, ignoreCase); }
    public static int Compare(string? strA, string? strB, StringComparison comparisonType) { return Whole(strA, strB, Folds(comparisonType)); }
    public static int Compare(string? strA, string? strB, bool ignoreCase, CultureInfo? culture) { return Whole(strA, strB, ignoreCase); }
    public static int Compare(string? strA, string? strB, CultureInfo? culture, CompareOptions options) { return Whole(strA, strB, Folds(options)); }
    public static int Compare(string? strA, int indexA, string? strB, int indexB, int length) { return Part(strA, indexA, strB, indexB, length, false); }
    public static int Compare(string? strA, int indexA, string? strB, int indexB, int length, bool ignoreCase) { return Part(strA, indexA, strB, indexB, length, ignoreCase); }
    public static int Compare(string? strA, int indexA, string? strB, int indexB, int length, StringComparison comparisonType) { return Part(strA, indexA, strB, indexB, length, Folds(comparisonType)); }

    public static bool Equals(string? a, string? b, StringComparison comparisonType)
    {
        if (!Folds(comparisonType))
            return Base.SameText(a, b);
        if (a == null || b == null)
            return (object?)a == b;
        return a.Length == b.Length && Whole(a, b, true) == 0;
    }

    public static bool InstanceEquals(string self, string? value, StringComparison comparisonType)
    {
        This(self);
        return Equals(self, value, comparisonType);
    }

    public static bool IsNullOrEmpty(string? value) { return value == null || value.Length == 0; }

    public static bool IsNullOrWhiteSpace(string? value)
    {
        if (value == null)
            return true;
        for (int i = 0; i < value.Length; i++)
            if (!CharData.IsWhite(value[i]))
                return false;
        return true;
    }

    /// <summary>A hash that is the same for texts equal under the comparison.</summary>
    public static int GetHashCode(string self, StringComparison comparisonType)
    {
        This(self);
        if (!Folds(comparisonType))
            return Base.GetHashCode(self);
        int h = 0;
        for (int i = 0; i < self.Length; i++)
            h = h * 31 + CharData.Upper(self[i]);
        return h;
    }

    // ---- constructors: `new string(...)` (the instantiator binds .ctor to these)

    public static string Ctor(char c, int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException("count", "'count' must be non-negative.");
        string r = Base.New(count);
        fixed (char* p = r)
        {
            for (int i = 0; i < count; i++)
                p[i] = c;
        }
        return r;
    }

    public static string Ctor(char[]? value)
    {
        if (value == null || value.Length == 0)
            return "";
        fixed (char* p = value)
        {
            return Base.Make(p, value.Length);
        }
    }

    public static string Ctor(char[] value, int startIndex, int length)
    {
        NotNull(value, "value");
        if (startIndex < 0)
            throw new ArgumentOutOfRangeException("startIndex");
        if (length < 0)
            throw new ArgumentOutOfRangeException("length");
        if (startIndex > value.Length - length)
            throw new ArgumentOutOfRangeException("startIndex");
        if (length == 0)
            return "";
        fixed (char* p = value)
        {
            return Base.Make(p + startIndex, length);
        }
    }

    public static string Ctor(char* value)
    {
        if (value == null)
            return "";
        int n = 0;
        while (value[n] != 0)
            n++;
        return Base.Make(value, n);
    }

    public static string Ctor(char* value, int startIndex, int length)
    {
        if (length < 0)
            throw new ArgumentOutOfRangeException("length");
        if (startIndex < 0)
            throw new ArgumentOutOfRangeException("startIndex");
        if (length == 0)
            return "";
        if (value == null)
            throw new ArgumentOutOfRangeException("ptr");
        return Base.Make(value + startIndex, length);
    }

    public static string Ctor(System.ReadOnlySpan<char> value)
    {
        if (value.Length == 0)
            return "";
        fixed (char* p = &value[0])
        {
            return Base.Make(p, value.Length);
        }
    }

    // ---- searching

    private static void Within(string self, int startIndex, int count)
    {
        if (startIndex < 0 || startIndex > self.Length)
            throw new ArgumentOutOfRangeException("startIndex");
        if (count < 0 || startIndex > self.Length - count)
            throw new ArgumentOutOfRangeException("count");
    }

    public static int IndexOf(string self, char value) { This(self); return IndexOf(self, value, 0, self.Length); }
    public static int IndexOf(string self, char value, int startIndex) { This(self); return IndexOf(self, value, startIndex, self.Length - startIndex); }

    public static int IndexOf(string self, char value, int startIndex, int count)
    {
        This(self);
        Within(self, startIndex, count);
        fixed (char* p = self)
        {
            for (int i = startIndex; i < startIndex + count; i++)
                if (p[i] == value)
                    return i;
        }
        return -1;
    }

    public static int IndexOf(string self, char value, StringComparison comparisonType)
    {
        This(self);
        if (!Folds(comparisonType))
            return IndexOf(self, value, 0, self.Length);
        int up = CharData.Upper(value);
        for (int i = 0; i < self.Length; i++)
            if (CharData.Upper(self[i]) == up)
                return i;
        return -1;
    }

    // the first / last place in [start, start + count) where value stands
    internal static int Find(string self, string value, int start, int count, bool fold, bool last)
    {
        int n = value.Length;
        int room = count - n;
        if (room < 0)
            return -1;
        if (n == 0)
            return last ? start + count : start;
        fixed (char* p = self)
        {
            fixed (char* v = value)
            {
                int first = fold ? CharData.Upper(v[0]) : v[0];
                for (int k = 0; k <= room; k++)
                {
                    int i = start + (last ? room - k : k);
                    int c = p[i];
                    if (c != first && !(fold && CharData.Upper(c) == first))
                        continue;
                    if (CompareChars(p + i, n, v, n, fold) == 0)
                        return i;
                }
            }
        }
        return -1;
    }

    public static int IndexOf(string self, string value) { return IndexOf(self, value, 0); }
    public static int IndexOf(string self, string value, int startIndex) { This(self); return IndexOf(self, value, startIndex, self.Length - startIndex); }
    public static int IndexOf(string self, string value, int startIndex, int count) { return IndexOf(self, value, startIndex, count, StringComparison.Ordinal); }
    public static int IndexOf(string self, string value, StringComparison comparisonType) { return IndexOf(self, value, 0, comparisonType); }

    public static int IndexOf(string self, string value, int startIndex, StringComparison comparisonType)
    {
        This(self);
        return IndexOf(self, value, startIndex, self.Length - startIndex, comparisonType);
    }

    public static int IndexOf(string self, string value, int startIndex, int count, StringComparison comparisonType)
    {
        This(self);
        NotNull(value, "value");
        Within(self, startIndex, count);
        return Find(self, value, startIndex, count, Folds(comparisonType), false);
    }

    public static int LastIndexOf(string self, char value) { This(self); return LastIndexOf(self, value, self.Length - 1, self.Length); }
    public static int LastIndexOf(string self, char value, int startIndex) { return LastIndexOf(self, value, startIndex, startIndex + 1); }

    public static int LastIndexOf(string self, char value, int startIndex, int count)
    {
        This(self);
        if (self.Length == 0)
            return -1;
        if ((uint)startIndex >= (uint)self.Length)
            throw new ArgumentOutOfRangeException("startIndex");
        if ((uint)count > (uint)startIndex + 1)
            throw new ArgumentOutOfRangeException("count");
        for (int i = startIndex; i > startIndex - count; i--)
            if (self[i] == value)
                return i;
        return -1;
    }

    public static int LastIndexOf(string self, string value) { This(self); return LastIndexOf(self, value, self.Length - 1, self.Length, StringComparison.Ordinal); }
    public static int LastIndexOf(string self, string value, StringComparison comparisonType) { This(self); return LastIndexOf(self, value, self.Length - 1, self.Length, comparisonType); }
    public static int LastIndexOf(string self, string value, int startIndex) { return LastIndexOf(self, value, startIndex, startIndex + 1, StringComparison.Ordinal); }
    public static int LastIndexOf(string self, string value, int startIndex, StringComparison comparisonType) { return LastIndexOf(self, value, startIndex, startIndex + 1, comparisonType); }
    public static int LastIndexOf(string self, string value, int startIndex, int count) { return LastIndexOf(self, value, startIndex, count, StringComparison.Ordinal); }

    public static int LastIndexOf(string self, string value, int startIndex, int count, StringComparison comparisonType)
    {
        This(self);
        NotNull(value, "value");
        bool fold = Folds(comparisonType);
        if (self.Length == 0 && (startIndex == -1 || startIndex == 0))
            return value.Length == 0 ? 0 : -1;
        if (startIndex < 0 || startIndex > self.Length)
            throw new ArgumentOutOfRangeException("startIndex");
        if (startIndex == self.Length)
        {
            startIndex--;
            if (count > 0)
                count--;
        }
        if (count < 0 || startIndex - count + 1 < 0)
            throw new ArgumentOutOfRangeException("count");
        return Find(self, value, startIndex - count + 1, count, fold, true);
    }

    private static bool Among(char c, char[]? set)
    {
        if (set != null)
            for (int i = 0; i < set.Length; i++)
                if (set[i] == c)
                    return true;
        return false;
    }

    public static int IndexOfAny(string self, char[] anyOf) { This(self); return IndexOfAny(self, anyOf, 0, self.Length); }
    public static int IndexOfAny(string self, char[] anyOf, int startIndex) { This(self); return IndexOfAny(self, anyOf, startIndex, self.Length - startIndex); }

    public static int IndexOfAny(string self, char[] anyOf, int startIndex, int count)
    {
        This(self);
        NotNull(anyOf, "anyOf");
        Within(self, startIndex, count);
        for (int i = startIndex; i < startIndex + count; i++)
            if (Among(self[i], anyOf))
                return i;
        return -1;
    }

    public static int LastIndexOfAny(string self, char[] anyOf)
    {
        This(self);
        NotNull(anyOf, "anyOf");
        for (int i = self.Length - 1; i >= 0; i--)
            if (Among(self[i], anyOf))
                return i;
        return -1;
    }

    public static bool Contains(string self, string value) { return IndexOf(self, value, StringComparison.Ordinal) >= 0; }
    public static bool Contains(string self, string value, StringComparison comparisonType) { return IndexOf(self, value, comparisonType) >= 0; }
    public static bool Contains(string self, char value) { return IndexOf(self, value) >= 0; }
    public static bool Contains(string self, char value, StringComparison comparisonType) { return IndexOf(self, value, comparisonType) >= 0; }

    public static bool StartsWith(string self, string value) { return StartsWith(self, value, StringComparison.Ordinal); }
    public static bool StartsWith(string self, char value) { This(self); return self.Length != 0 && self[0] == value; }
    public static bool StartsWith(string self, string value, bool ignoreCase, CultureInfo? culture) { return StartsWith(self, value, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal); }

    public static bool StartsWith(string self, string value, StringComparison comparisonType)
    {
        This(self);
        NotNull(value, "value");
        bool fold = Folds(comparisonType);
        return self.Length >= value.Length && Part(self, 0, value, 0, value.Length, fold) == 0;
    }

    public static bool EndsWith(string self, string value) { return EndsWith(self, value, StringComparison.Ordinal); }
    public static bool EndsWith(string self, char value) { This(self); return self.Length != 0 && self[self.Length - 1] == value; }
    public static bool EndsWith(string self, string value, bool ignoreCase, CultureInfo? culture) { return EndsWith(self, value, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal); }

    public static bool EndsWith(string self, string value, StringComparison comparisonType)
    {
        This(self);
        NotNull(value, "value");
        bool fold = Folds(comparisonType);
        return self.Length >= value.Length && Part(self, self.Length - value.Length, value, 0, value.Length, fold) == 0;
    }

    // ---- cutting

    public static string Substring(string self, int startIndex)
    {
        This(self);
        return Substring(self, startIndex, self.Length - startIndex);
    }

    public static string Substring(string self, int startIndex, int length)
    {
        This(self);
        if (startIndex < 0)
            throw new ArgumentOutOfRangeException("startIndex", "StartIndex cannot be less than zero.");
        if (startIndex > self.Length)
            throw new ArgumentOutOfRangeException("startIndex", "startIndex cannot be larger than length of string.");
        if (length < 0)
            throw new ArgumentOutOfRangeException("length", "Length cannot be less than zero.");
        if (startIndex > self.Length - length)
            throw new ArgumentOutOfRangeException("length", "Index and length must refer to a location within the string.");
        if (length == 0)
            return "";
        if (length == self.Length)
            return self;
        fixed (char* p = self)
        {
            return Base.Make(p + startIndex, length);
        }
    }

    // `chars` null / empty: white space
    private static string Cut(string self, char[]? chars, bool head, bool tail)
    {
        This(self);
        bool white = chars == null || chars.Length == 0;
        int i = 0;
        int j = self.Length;
        if (head)
            while (i < j && (white ? CharData.IsWhite(self[i]) : Among(self[i], chars)))
                i++;
        if (tail)
            while (j > i && (white ? CharData.IsWhite(self[j - 1]) : Among(self[j - 1], chars)))
                j--;
        return Substring(self, i, j - i);
    }

    private static string Cut(string self, char c, bool head, bool tail)
    {
        This(self);
        int i = 0;
        int j = self.Length;
        if (head)
            while (i < j && self[i] == c)
                i++;
        if (tail)
            while (j > i && self[j - 1] == c)
                j--;
        return Substring(self, i, j - i);
    }

    public static string Trim(string self) { return Cut(self, null, true, true); }
    public static string Trim(string self, char trimChar) { return Cut(self, trimChar, true, true); }
    public static string Trim(string self, char[]? trimChars) { return Cut(self, trimChars, true, true); }
    public static string TrimStart(string self) { return Cut(self, null, true, false); }
    public static string TrimStart(string self, char trimChar) { return Cut(self, trimChar, true, false); }
    public static string TrimStart(string self, char[]? trimChars) { return Cut(self, trimChars, true, false); }
    public static string TrimEnd(string self) { return Cut(self, null, false, true); }
    public static string TrimEnd(string self, char trimChar) { return Cut(self, trimChar, false, true); }
    public static string TrimEnd(string self, char[]? trimChars) { return Cut(self, trimChars, false, true); }

    public static string Remove(string self, int startIndex)
    {
        This(self);
        if (startIndex < 0)
            throw new ArgumentOutOfRangeException("startIndex", "StartIndex cannot be less than zero.");
        if (startIndex > self.Length)
            throw new ArgumentOutOfRangeException("startIndex", "startIndex must be less than length of string.");
        return Substring(self, 0, startIndex);
    }

    public static string Remove(string self, int startIndex, int count)
    {
        This(self);
        if (startIndex < 0)
            throw new ArgumentOutOfRangeException("startIndex", "StartIndex cannot be less than zero.");
        if (count < 0)
            throw new ArgumentOutOfRangeException("count", "Count cannot be less than zero.");
        if (count > self.Length - startIndex)
            throw new ArgumentOutOfRangeException("count", "Index and count must refer to a location within the string.");
        if (count == 0)
            return self;
        string r = Base.New(self.Length - count);
        fixed (char* s = self)
        {
            fixed (char* d = r)
            {
                Copy(s, d, startIndex);
                Copy(s + startIndex + count, d + startIndex, self.Length - startIndex - count);
            }
        }
        return r;
    }

    // never writes into "" (Base.New(0) is the literal)
    private static void Copy(char* from, char* to, int count)
    {
        if (count > 0)
            Base.CopyChars(from, to, count);
    }

    public static string Insert(string self, int startIndex, string value)
    {
        This(self);
        NotNull(value, "value");
        if ((uint)startIndex > (uint)self.Length)
            throw new ArgumentOutOfRangeException("startIndex");
        if (value.Length == 0)
            return self;
        if (self.Length == 0)
            return value;
        string r = Base.New(self.Length + value.Length);
        fixed (char* s = self)
        {
            fixed (char* v = value)
            {
                fixed (char* d = r)
                {
                    Copy(s, d, startIndex);
                    Copy(v, d + startIndex, value.Length);
                    Copy(s + startIndex, d + startIndex + value.Length, self.Length - startIndex);
                }
            }
        }
        return r;
    }

    public static string PadLeft(string self, int totalWidth) { return PadLeft(self, totalWidth, ' '); }
    public static string PadRight(string self, int totalWidth) { return PadRight(self, totalWidth, ' '); }
    public static string PadLeft(string self, int totalWidth, char paddingChar) { return Pad(self, totalWidth, paddingChar, true); }
    public static string PadRight(string self, int totalWidth, char paddingChar) { return Pad(self, totalWidth, paddingChar, false); }

    private static string Pad(string self, int width, char c, bool left)
    {
        This(self);
        if (width < 0)
            throw new ArgumentOutOfRangeException("totalWidth", "Non-negative number required.");
        int more = width - self.Length;
        if (more <= 0)
            return self;
        string r = Base.New(width);
        fixed (char* s = self)
        {
            fixed (char* d = r)
            {
                Copy(s, left ? d + more : d, self.Length);
                char* f = left ? d : d + self.Length;
                for (int i = 0; i < more; i++)
                    f[i] = c;
            }
        }
        return r;
    }

    // ---- changing

    public static string Replace(string self, char oldChar, char newChar)
    {
        This(self);
        int at = oldChar == newChar ? -1 : IndexOf(self, oldChar);
        if (at < 0)
            return self;
        fixed (char* s = self)
        {
            string r = Base.Make(s, self.Length);
            fixed (char* d = r)
            {
                for (int i = at; i < self.Length; i++)
                    if (d[i] == oldChar)
                        d[i] = newChar;
            }
            return r;
        }
    }

    public static string Replace(string self, string oldValue, string? newValue)
    {
        return Replace(self, oldValue, newValue, StringComparison.Ordinal);
    }

    public static string Replace(string self, string oldValue, string? newValue, StringComparison comparisonType)
    {
        This(self);
        NotNull(oldValue, "oldValue");
        if (oldValue.Length == 0)
            throw new ArgumentException("String cannot be of zero length.", "oldValue");
        bool fold = Folds(comparisonType);
        int at = Find(self, oldValue, 0, self.Length, fold, false);
        if (at < 0)
            return self;
        CharBuffer b = new CharBuffer(self.Length + 16);
        int from = 0;
        while (at >= 0)
        {
            b.Append(self, from, at - from);
            b.Append(newValue);
            from = at + oldValue.Length;
            at = Find(self, oldValue, from, self.Length - from, fold, false);
        }
        b.Append(self, from, self.Length - from);
        return b.ToString();
    }

    public static string ReplaceLineEndings(string self) { return ReplaceLineEndings(self, "\n"); }

    public static string ReplaceLineEndings(string self, string replacementText)
    {
        This(self);
        NotNull(replacementText, "replacementText");
        CharBuffer b = new CharBuffer(self.Length + 16);
        for (int i = 0; i < self.Length; i++)
        {
            char c = self[i];
            if (c == '\r')
            {
                if (i + 1 < self.Length && self[i + 1] == '\n')
                    i++;
                b.Append(replacementText);
            }
            else if (c == '\n' || c == '\f' || c == '\u0085' || c == '\u2028' || c == '\u2029')
                b.Append(replacementText);
            else
                b.Append(c);
        }
        return b.ToString();
    }

    public static string ToUpper(string self) { return Cased(self, true); }
    public static string ToLower(string self) { return Cased(self, false); }
    public static string ToUpperInvariant(string self) { return Cased(self, true); }
    public static string ToLowerInvariant(string self) { return Cased(self, false); }
    public static string ToUpper(string self, CultureInfo? culture) { return Cased(self, true); }
    public static string ToLower(string self, CultureInfo? culture) { return Cased(self, false); }

    private static string Cased(string self, bool upper)
    {
        This(self);
        for (int i = 0; i < self.Length; i++)
        {
            int c = self[i];
            if ((upper ? CharData.Upper(c) : CharData.Lower(c)) == c)
                continue;
            fixed (char* s = self)
            {
                string r = Base.Make(s, self.Length);
                fixed (char* d = r)
                {
                    for (int k = i; k < self.Length; k++)
                        d[k] = (char)(upper ? CharData.Upper(d[k]) : CharData.Lower(d[k]));
                }
                return r;
            }
        }
        return self;
    }

    // ---- to and from characters

    public static char[] ToCharArray(string self) { This(self); return ToCharArray(self, 0, self.Length); }

    public static char[] ToCharArray(string self, int startIndex, int length)
    {
        This(self);
        if (startIndex < 0 || startIndex > self.Length || startIndex > self.Length - length)
            throw new ArgumentOutOfRangeException("startIndex");
        if (length < 0)
            throw new ArgumentOutOfRangeException("length");
        char[] r = new char[length];
        for (int i = 0; i < length; i++)
            r[i] = self[startIndex + i];
        return r;
    }

    public static void CopyTo(string self, int sourceIndex, char[] destination, int destinationIndex, int count)
    {
        This(self);
        NotNull(destination, "destination");
        if (count < 0)
            throw new ArgumentOutOfRangeException("count");
        if (sourceIndex < 0 || count > self.Length - sourceIndex)
            throw new ArgumentOutOfRangeException("sourceIndex");
        if (destinationIndex < 0 || destinationIndex > destination.Length - count)
            throw new ArgumentOutOfRangeException("destinationIndex");
        for (int i = 0; i < count; i++)
            destination[destinationIndex + i] = self[sourceIndex + i];
    }

    /// <summary>One literal per text needs a table; the string itself has the same text.</summary>
    public static string ToString(string self, IFormatProvider? provider) { This(self); return self; }
    public static object Clone(string self) { This(self); return self; }

    // ---- joining

    public static System.TypeCode GetTypeCode(string self) { return System.TypeCode.String; }

    public static string Create(IFormatProvider? provider, ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler handler)
    {
        return handler.ToStringAndClear();
    }

    public static string Create<TState>(int length, TState state, System.Buffers.SpanAction<char, TState> action)
    {
        if (action == null)
            throw new ArgumentNullException("action");
        if (length < 0)
            throw new ArgumentOutOfRangeException("length", "Non-negative number required.");
        if (length == 0)
            return "";
        char[] text = new char[length];
        action(new System.Span<char>(text), state);
        return Ctor(text);
    }

    public static string Join(string? separator, string?[] value)
    {
        NotNull(value, "value");
        return Join(separator, value, 0, value.Length);
    }

    public static string Join(string? separator, string?[] value, int startIndex, int count)
    {
        NotNull(value, "value");
        if (startIndex < 0)
            throw new ArgumentOutOfRangeException("startIndex");
        if (count < 0)
            throw new ArgumentOutOfRangeException("count");
        if (startIndex > value.Length - count)
            throw new ArgumentOutOfRangeException("startIndex");
        if (count == 0)
            return "";
        if (count == 1)
            return value[startIndex] ?? "";
        long n = (long)Base.Length(separator) * (count - 1);
        for (int i = 0; i < count; i++)
            n += Base.Length(value[startIndex + i]);
        if (n > int.MaxValue)
            throw new OutOfMemoryException();
        CharBuffer b = new CharBuffer((int)n);
        for (int i = 0; i < count; i++)
        {
            if (i > 0)
                b.Append(separator);
            b.Append(value[startIndex + i]);
        }
        return b.ToString();
    }

    public static string Join(string? separator, object?[] values)
    {
        NotNull(values, "values");
        CharBuffer b = new CharBuffer(16);
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0)
                b.Append(separator);
            b.Append(values[i]?.ToString());
        }
        return b.ToString();
    }

    public static string Join(string? separator, System.ReadOnlySpan<Ref<string>> value) { return JoinSpan(separator, value); }
    public static string Join(char separator, System.ReadOnlySpan<Ref<string>> value) { return JoinSpan(Ctor(separator, 1), value); }

    private static string JoinSpan(string? separator, System.ReadOnlySpan<Ref<string>> value)
    {
        CharBuffer b = new CharBuffer(16);
        for (int i = 0; i < value.Length; i++)
        {
            if (i > 0)
                b.Append(separator);
            b.Append(Base.SlotString(in value[i]));
        }
        return b.ToString();
    }

    public static string Join(string? separator, System.ReadOnlySpan<Ref<object>> values) { return JoinSpan(separator, values); }
    public static string Join(char separator, System.ReadOnlySpan<Ref<object>> values) { return JoinSpan(Ctor(separator, 1), values); }

    private static string JoinSpan(string? separator, System.ReadOnlySpan<Ref<object>> values)
    {
        CharBuffer b = new CharBuffer(16);
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0)
                b.Append(separator);
            b.Append(Base.SlotObject(in values[i])?.ToString());
        }
        return b.ToString();
    }

    public static string Join(char separator, string?[] value) { return Join(Ctor(separator, 1), value); }
    public static string Join(char separator, object?[] values) { return Join(Ctor(separator, 1), values); }
    public static string Join(char separator, string?[] value, int startIndex, int count) { return Join(Ctor(separator, 1), value, startIndex, count); }

    public static string Join(string? separator, IEnumerable<string?> values)
    {
        NotNull(values, "values");
        CharBuffer b = new CharBuffer(16);
        bool more = false;
        foreach (string? s in values)
        {
            if (more)
                b.Append(separator);
            b.Append(s);
            more = true;
        }
        return b.ToString();
    }

    public static string Join<T>(string? separator, IEnumerable<T> values)
    {
        NotNull(values, "values");
        CharBuffer b = new CharBuffer(16);
        bool more = false;
        foreach (T v in values)
        {
            if (more)
                b.Append(separator);
            if (v != null)
                b.Append(v.ToString());
            more = true;
        }
        return b.ToString();
    }

    public static string Join<T>(char separator, IEnumerable<T> values) { return Join<T>(Ctor(separator, 1), values); }

    public static string Concat(IEnumerable<string?> values) { return Join("", values); }
    public static string Concat<T>(IEnumerable<T> values) { return Join<T>("", values); }

    // ---- splitting

    public static string[] Split(string self, char separator, StringSplitOptions options) { return Split(self, separator, int.MaxValue, options); }
    public static string[] Split(string self, char separator, int count, StringSplitOptions options) { return Parts(self, new char[] { separator }, null, count, options); }
    public static string[] Split(string self, char[]? separator) { return Parts(self, separator, null, int.MaxValue, StringSplitOptions.None); }
    public static string[] Split(string self, char[]? separator, int count) { return Parts(self, separator, null, count, StringSplitOptions.None); }
    public static string[] Split(string self, char[]? separator, StringSplitOptions options) { return Parts(self, separator, null, int.MaxValue, options); }
    public static string[] Split(string self, char[]? separator, int count, StringSplitOptions options) { return Parts(self, separator, null, count, options); }
    public static string[] Split(string self, string? separator, StringSplitOptions options) { return Split(self, separator, int.MaxValue, options); }

    public static string[] Split(string self, string? separator, int count, StringSplitOptions options)
    {
        if (separator == null || separator.Length == 0)
            return Parts(self, null, new string[0], count, options);
        return Parts(self, null, new string[] { separator }, count, options);
    }

    public static string[] Split(string self, System.ReadOnlySpan<char> separator)
    {
        return Parts(self, separator.ToArray(), null, int.MaxValue, StringSplitOptions.None);
    }

    public static string[] Split(string self, string[]? separator, StringSplitOptions options) { return Split(self, separator, int.MaxValue, options); }

    public static string[] Split(string self, string[]? separator, int count, StringSplitOptions options)
    {
        if (separator == null || separator.Length == 0)
            return Parts(self, null, null, count, options);
        return Parts(self, null, separator, count, options);
    }

    // no separator characters: white space; strings (an empty array of them: none matches)
    private static string[] Parts(string self, char[]? chars, string[]? strings, int count, StringSplitOptions options)
    {
        This(self);
        if (count < 0)
            throw new ArgumentOutOfRangeException("count", "Count cannot be less than zero.");
        if ((uint)options > 3)
            throw new ArgumentException("Illegal enum value: " + ((int)options).ToString() + ".", "options");
        bool trim = (options & StringSplitOptions.TrimEntries) != 0;
        bool skip = (options & StringSplitOptions.RemoveEmptyEntries) != 0;
        if (count == 0)
            return new string[0];
        System.Collections.Generic.List<string> r = new System.Collections.Generic.List<string>();
        int from = 0;
        int i = 0;
        while (i < self.Length && r.Count < count - 1)
        {
            int n = SeparatorAt(self, i, chars, strings);
            if (n == 0)
            {
                i++;
                continue;
            }
            Part(r, self, from, i, trim, skip);
            i += n;
            from = i;
        }
        if (skip && r.Count == count - 1)
        {
            // the last part is the whole rest - after the separators right at its start
            while (from < self.Length)
            {
                int n = SeparatorAt(self, from, chars, strings);
                if (n == 0 && trim && CharData.IsWhite(self[from]))
                    n = 1;
                if (n == 0)
                    break;
                from += n;
            }
        }
        Part(r, self, from, self.Length, trim, skip);
        return r.ToArray();
    }

    private static int SeparatorAt(string self, int i, char[]? chars, string[]? strings)
    {
        if (strings != null)
        {
            for (int k = 0; k < strings.Length; k++)
            {
                string s = strings[k];
                if (s != null && s.Length > 0 && s.Length <= self.Length - i && self[i] == s[0] && Part(self, i, s, 0, s.Length, false) == 0)
                    return s.Length;
            }
            return 0;
        }
        char c = self[i];
        if (chars == null || chars.Length == 0)
            return CharData.IsWhite(c) ? 1 : 0;
        return Among(c, chars) ? 1 : 0;
    }

    private static void Part(System.Collections.Generic.List<string> r, string self, int from, int to, bool trim, bool skip)
    {
        if (trim)
        {
            while (from < to && CharData.IsWhite(self[from]))
                from++;
            while (to > from && CharData.IsWhite(self[to - 1]))
                to--;
        }
        if (skip && from == to)
            return;
        r.Add(Substring(self, from, to - from));
    }

    // ---- composite formats (CompositeFormat.cs)

    public static string Format(string format, object? arg0) { return Composite.Format(null, format, new object?[] { arg0 }); }
    public static string Format(string format, object? arg0, object? arg1) { return Composite.Format(null, format, new object?[] { arg0, arg1 }); }
    public static string Format(string format, object? arg0, object? arg1, object? arg2) { return Composite.Format(null, format, new object?[] { arg0, arg1, arg2 }); }
    public static string Format(string format, object?[] args) { return Composite.Format(null, format, args); }
    public static string Format(IFormatProvider? provider, string format, object? arg0) { return Composite.Format(provider, format, new object?[] { arg0 }); }
    public static string Format(IFormatProvider? provider, string format, object? arg0, object? arg1) { return Composite.Format(provider, format, new object?[] { arg0, arg1 }); }
    public static string Format(IFormatProvider? provider, string format, object? arg0, object? arg1, object? arg2) { return Composite.Format(provider, format, new object?[] { arg0, arg1, arg2 }); }
    public static string Format(IFormatProvider? provider, string format, object?[] args) { return Composite.Format(provider, format, args); }
    public static string Format(string format, System.ReadOnlySpan<Ref<object>> args) { return Composite.Format(null, format, Objects(args)); }
    public static string Format(IFormatProvider? provider, string format, System.ReadOnlySpan<Ref<object>> args) { return Composite.Format(provider, format, Objects(args)); }

    internal static object?[] Objects(System.ReadOnlySpan<Ref<object>> args)
    {
        object?[] a = new object?[args.Length];
        for (int i = 0; i < a.Length; i++)
            a[i] = Base.SlotObject(in args[i]);
        return a;
    }
}
