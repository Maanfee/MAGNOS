// Corlib's System.String members that Magnos implements in C#.
//
// The instantiator (compiler/M12.AOT/Common/Generics/GenericInstantiator.cs, StaticShim)
// binds a call to a corlib member of System.String to the method of the same
// name and signature in this class; a member with no match here is a clear
// compile error. An instance member is a static method here with `this` as its
// first parameter.
//
// A Magnos string is .NET's (docs/CompilerFeatures.md "Strings"):
// an object with the type's descriptor, its length (an int) and its UTF-16
// characters, a NUL character after them - compiler/M12.AOT/Common/CodeGen/StaticDataGenerator.cs,
// StringObject. A literal is such an object in read-only data; a new one comes
// from the intrinsic Allocate (m12_rt_str_new) and is written once, here,
// before anybody else sees it. Bytes (files, the console, arguments) are UTF-8:
// Utf8.cs. ToString, Equals(object) and GetHashCode below are also what the
// type's own virtual slots call (M12AOT: CorlibMethods.StringMethod).
//
// On the host CLR this class is never bound to string calls - corlib's own
// String is used, the oracle of the tests - but it runs there too
// (StringObjectTest compares the two).
//
// Written in the kernel's subset (no ternary, no delegates): M12.CoreLib
// is linked into M12.Kernel too.

#nullable enable

namespace M12.CoreLib;

public static unsafe class CorlibString
{
    /// <summary>The longest string (.NET's limit).</summary>
    private const int MaxLength = 0x3FFFFFDF;

    // ---- String.Concat (C# 1.1 of docs/CSharpCompatibility.md) ----

    public static string Concat(string? str0, string? str1)
    {
        int a = Length(str0);
        int b = Length(str1);
        if (a == 0)
            return OrEmpty(str1);
        if (b == 0)
            return str0!;
        string r = NewOf((long)a + b);
        fixed (char* to = r)
        {
            Put(str0, to);
            Put(str1, to + a);
        }
        return r;
    }

    public static string Concat(string? str0, string? str1, string? str2)
    {
        int a = Length(str0);
        int b = Length(str1);
        int c = Length(str2);
        if (a == 0)
            return Concat(str1, str2);
        if (b == 0)
            return Concat(str0, str2);
        if (c == 0)
            return Concat(str0, str1);
        string r = NewOf((long)a + b + c);
        fixed (char* to = r)
        {
            Put(str0, to);
            Put(str1, to + a);
            Put(str2, to + a + b);
        }
        return r;
    }

    public static string Concat(string? str0, string? str1, string? str2, string? str3)
    {
        int a = Length(str0);
        int b = Length(str1);
        int c = Length(str2);
        int d = Length(str3);
        if (a == 0)
            return Concat(str1, str2, str3);
        if (b == 0)
            return Concat(str0, str2, str3);
        if (c == 0)
            return Concat(str0, str1, str3);
        if (d == 0)
            return Concat(str0, str1, str2);
        string r = NewOf((long)a + b + c + d);
        fixed (char* to = r)
        {
            Put(str0, to);
            Put(str1, to + a);
            Put(str2, to + a + b);
            Put(str3, to + a + b + c);
        }
        return r;
    }

    /// <summary>`a + b + c + d + e` (five or more strings: Roslyn passes an
    /// array) and string.Concat(values). A null element is empty; a null
    /// array is ArgumentNullException, as in corlib.</summary>
    public static string Concat(string?[] values)
    {
        if (values == null)
            throw new System.ArgumentNullException("values");
        long total = 0;
        for (int i = 0; i < values.Length; i++)
            total = total + Length(values[i]);
        string r = NewOf(total);
        fixed (char* to = r)
        {
            int at = 0;
            for (int i = 0; i < values.Length; i++)
            {
                string? s = values[i];
                int n = Length(s);
                // another thread may have changed the array since the count
                if (n > total - at)
                    throw new System.InvalidOperationException("string.Concat: the array changed");
                Put(s, to + at);
                at = at + n;
            }
        }
        return r;
    }

    /// <summary>string.Concat(object): its ToString(), empty for null.</summary>
    public static string Concat(object? arg0)
    {
        return Text(arg0);
    }

    public static string Concat(object? arg0, object? arg1)
    {
        return Concat(Text(arg0), Text(arg1));
    }

    public static string Concat(object? arg0, object? arg1, object? arg2)
    {
        return Concat(Text(arg0), Text(arg1), Text(arg2));
    }

    /// <summary>string.Concat(params object[]): each element's ToString()
    /// (null: empty); a null array is ArgumentNullException.</summary>
    public static string Concat(object?[] args)
    {
        if (args == null)
            throw new System.ArgumentNullException("args");
        string?[] parts = new string?[args.Length];
        for (int i = 0; i < args.Length; i++)
            parts[i] = Text(args[i]);
        return Concat(parts);
    }

    /// <summary>string.Concat(a, b, c, d, e) written as a call (C# 13: the
    /// `params ReadOnlySpan&lt;string&gt;` overload; Roslyn builds the span over
    /// an InlineArrayN on the caller's stack). Ref&lt;string&gt; is decoded as
    /// string (GenericInstantiator, Instantiation). A null element is empty.</summary>
    public static string Concat(ReadOnlySpan<Ref<string>> values)
    {
        string?[] parts = new string?[values.Length];
        for (int i = 0; i < values.Length; i++)
            parts[i] = SlotString(in values[i]);
        return Concat(parts);
    }

    /// <summary>string.Concat(1, "a", true, ...) written as a call (C# 13: the
    /// `params ReadOnlySpan&lt;object&gt;` overload): each element's ToString(),
    /// null empty.</summary>
    public static string Concat(ReadOnlySpan<Ref<object>> args)
    {
        string?[] parts = new string?[args.Length];
        for (int i = 0; i < args.Length; i++)
            parts[i] = Text(SlotObject(in args[i]));
        return Concat(parts);
    }

    /// <summary>`s + c` with a character c (C# 13: Concat of two to four
    /// `ReadOnlySpan&lt;char&gt;`, a string's characters by op_Implicit).</summary>
    public static string Concat(ReadOnlySpan<char> str0, ReadOnlySpan<char> str1)
    {
        return Join(str0, str1, new ReadOnlySpan<char>(), new ReadOnlySpan<char>());
    }

    public static string Concat(ReadOnlySpan<char> str0, ReadOnlySpan<char> str1, ReadOnlySpan<char> str2)
    {
        return Join(str0, str1, str2, new ReadOnlySpan<char>());
    }

    public static string Concat(ReadOnlySpan<char> str0, ReadOnlySpan<char> str1, ReadOnlySpan<char> str2, ReadOnlySpan<char> str3)
    {
        return Join(str0, str1, str2, str3);
    }

    private static string Join(ReadOnlySpan<char> a, ReadOnlySpan<char> b, ReadOnlySpan<char> c, ReadOnlySpan<char> d)
    {
        long total = (long)a._length + b._length + c._length + d._length;
        string r = NewOf(total);
        if (total == 0)
            return r;
        fixed (char* to = r)
        {
            CopyChars(a._ptr, to, a._length);
            CopyChars(b._ptr, to + a._length, b._length);
            CopyChars(c._ptr, to + a._length + b._length, c._length);
            CopyChars(d._ptr, to + a._length + b._length + c._length, d._length);
        }
        return r;
    }

    /// <summary>A string as the span of its characters (null: an empty one).</summary>
    public static ReadOnlySpan<char> op_Implicit(string? value)
    {
        if (value == null)
            return new ReadOnlySpan<char>();
        fixed (char* p = value)
        {
            return new ReadOnlySpan<char>(p, Length(value));
        }
    }

    /// <summary>A span element of a reference type as the string / object
    /// in it, by its address (intrinsics: m12_rt_slot_load; never run on the
    /// CLR). C# sees the element as a Ref&lt;R&gt;; the instantiator, as R.</summary>
    internal static string? SlotString(ref readonly Ref<string> slot)
    {
        return null;
    }

    internal static object? SlotObject(ref readonly Ref<object> slot)
    {
        return null;
    }

    // an object's text for Concat: null, or a null ToString(), is empty
    private static string Text(object? o)
    {
        if (o == null)
            return "";
        return OrEmpty(o.ToString());
    }

    private static string OrEmpty(string? s)
    {
        if (s == null)
            return "";
        return s;
    }

    // ---- equality: by the characters (ordinal), as corlib ----

    public static bool op_Equality(string? a, string? b)
    {
        return SameText(a, b);
    }

    public static bool op_Inequality(string? a, string? b)
    {
        return !SameText(a, b);
    }

    /// <summary>static string.Equals(a, b).</summary>
    public static bool Equals(string? a, string? b)
    {
        return SameText(a, b);
    }

    /// <summary>a.Equals(b): the instance method has the static one's
    /// parameters here, so it has a name of its own (StaticShim looks for
    /// "Instance" + the name first).</summary>
    public static bool InstanceEquals(string self, string? value)
    {
        Check(self);
        return SameText(self, value);
    }

    /// <summary>s.Equals(object), and Object.Equals on a string.</summary>
    public static bool Equals(string self, object? obj)
    {
        Check(self);
        return obj is string s && SameText(self, s);
    }

    /// <summary>Equal texts, equal hashes (h * 31 + character; corlib's is
    /// random in each process - only the equality matters).</summary>
    public static int GetHashCode(string self)
    {
        Check(self);
        int h = 0;
        int n = Length(self);
        fixed (char* c = self)
        {
            for (int i = 0; i < n; i++)
                h = h * 31 + c[i];
        }
        return h;
    }

    public static string ToString(string self)
    {
        Check(self);
        return self;
    }

    // ---- characters ----

    /// <summary>s.Length: UTF-16 characters, as in .NET.</summary>
    public static int get_Length(string self)
    {
        Check(self);
        return Length(self);
    }

    /// <summary>s[index]; IndexOutOfRangeException outside 0 .. Length - 1.</summary>
    public static char get_Chars(string self, int index)
    {
        Check(self);
        if ((uint)index >= (uint)Length(self))
            throw new System.IndexOutOfRangeException();
        fixed (char* c = self)
        {
            return c[index];
        }
    }

    private static void Check(string? self)
    {
        if (self == null)
            throw new System.NullReferenceException();
    }

    // ---- for the rest of M12.CoreLib ----

    /// <summary>The length of a string; 0 for null. (The int right before the
    /// first character - on the CLR too.)</summary>
    internal static int Length(string? s)
    {
        if (s == null)
            return 0;
        fixed (char* c = s)
        {
            return *((int*)c - 1);
        }
    }

    internal static bool SameText(string? a, string? b)
    {
        if (a == null || b == null)
            return a == null && b == null;
        int n = Length(a);
        if (n != Length(b))
            return false;
        fixed (char* ca = a)
        {
            fixed (char* cb = b)
            {
                if (ca == cb)
                    return true;
                int i = 0;
                while (n - i >= 4)
                {
                    if (*(long*)(ca + i) != *(long*)(cb + i))
                        return false;
                    i = i + 4;
                }
                while (i < n)
                {
                    if (ca[i] != cb[i])
                        return false;
                    i = i + 1;
                }
                return true;
            }
        }
    }

    internal static void CopyChars(char* from, char* to, int count)
    {
        int i = 0;
        while (count - i >= 4)
        {
            *(long*)(to + i) = *(long*)(from + i);
            i = i + 4;
        }
        while (i < count)
        {
            to[i] = from[i];
            i = i + 1;
        }
    }

    // s's characters to `to` (null: none)
    private static void Put(string? s, char* to)
    {
        if (s == null)
            return;
        fixed (char* c = s)
        {
            CopyChars(c, to, Length(s));
        }
    }

    /// <summary>count characters at `from` as a new string.</summary>
    internal static string Make(char* from, int count)
    {
        string r = New(count);
        fixed (char* to = r)
        {
            CopyChars(from, to, count);
        }
        return r;
    }

    private static string NewOf(long length)
    {
        if (length > MaxLength)
            throw new System.OutOfMemoryException();
        return New((int)length);
    }

    /// <summary>A new string of `length` NUL characters, to be written by the
    /// caller before it lets anyone see it ("" for 0: never write there).</summary>
    internal static string New(int length)
    {
        if (length == 0)
            return "";
        string? s = Allocate(length);
        if (s == null)
            throw new System.OutOfMemoryException();
        return s;
    }

    /// <summary>Intrinsic m12_rt_str_new (null: no memory); this body is the
    /// host CLR's.</summary>
    private static string? Allocate(int length)
    {
        return new string('\0', length);
    }
}

/// <summary>Corlib's System.MemoryExtensions (C# 14: `ReadOnlySpan&lt;char&gt; s = text`
/// is AsSpan).</summary>
public static class CorlibMemoryExtensions
{
    public static ReadOnlySpan<char> AsSpan(string? text)
    {
        return CorlibString.op_Implicit(text);
    }
}
