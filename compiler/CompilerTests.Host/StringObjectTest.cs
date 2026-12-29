using M12.CoreLib;

namespace M12.CompilerTests;

/// <summary>
/// A string is .NET's (docs/CompilerFeatures.md "Strings"): an object
/// with a length and UTF-16 characters.
///   1 -   as an object: is / as / cast / typeof / GetType, ToString, Equals and
///         GetHashCode through object, in object arrays, boxed by a generic, as a
///         lock, through reflection, in the platform's List; its interfaces;
///  40 -   its characters: Length, the indexer and its bounds, foreach, fixed,
///         a NUL inside, surrogate pairs, string.Empty, switch;
///  70 -   equality and concatenation, null and empty sides;
/// 100 -   UTF-8 (M12.CoreLib.Utf8): the border to files and the console.
/// The same checks pass on the host CLR (the oracle); the host compares Utf8 with
/// Encoding.UTF8 over every code point as well (Program.cs).
/// </summary>
public static unsafe class StringObjectTest
{
    private static int fails;

    private static void Check(int id, bool ok)
    {
        if (ok)
            return;
        fails = fails + 1;
        CT.Fail("StringObjectTest", id);
    }

    public static int Run()
    {
        fails = 0;
        AsObject();
        Interfaces();
        Characters();
        Equality();
        Bytes();
        return fails == 0 ? 1 : 0;
    }

    // no constant folding, no interning between the two sides of a check
    private static string Made(string s)
    {
        string r = "";
        foreach (char c in s)
            r = r + c.ToString();
        return r;
    }

    private static T Same<T>(T v) => v;
    private static object Boxed<T>(T v) => v!;
    private static bool IsString<T>(T v) => v is string;
    private static int HashOf<T>(T v) => v!.GetHashCode();
    private static string TextOf<T>(T v) => v!.ToString()!;

    private static string Kind(object o)
    {
        switch (o)
        {
            case int i: return "int " + i.ToString();
            case string s when s.Length == 0: return "empty";
            case string s: return "string " + s;
            default: return "other";
        }
    }

    private sealed class Holder
    {
        public string Name = "name";
        public object Any = "any";
        public string Twice(string s) => s + s;
        public int Len(object o) => ((string)o).Length;
    }

    private static void AsObject()
    {
        string s = Made("سلام");
        object o = s;
        Check(1, o is string);
        Check(2, (string)o == s && object.ReferenceEquals((string)o, s));
        Check(3, (o as string) == "سلام");
        object n = 5;
        Check(4, !(n is string) && (n as string) == null);
        bool thrown = false;
        try
        {
            string bad = (string)n;
            Check(5, bad == null);
        }
        catch (System.InvalidCastException)
        {
            thrown = true;
        }
        Check(6, thrown);
        Check(7, o.GetType() == typeof(string) && s.GetType() == typeof(string));
        Check(8, typeof(string).Name == "String" && typeof(string).FullName == "System.String");
        Check(9, o.ToString() == "سلام" && object.ReferenceEquals(o.ToString(), o));
        Check(10, o.Equals("سلام") && !o.Equals("سلا") && !o.Equals(null) && !o.Equals(5));
        Check(11, o.GetHashCode() == Made("سلام").GetHashCode());
        Check(12, object.Equals(o, Made("سلام")) && !object.Equals(o, null) && !object.Equals(null, o));
        object[] all = new object[] { "a", 1, "b", "" };
        Check(13, Kind(all[0]) == "string a" && Kind(all[1]) == "int 1" && Kind(all[3]) == "empty" && Kind(new object[0]) == "other");
        Check(14, object.ReferenceEquals(Boxed(s), s) && IsString(s) && !IsString(5));
        Check(15, HashOf(s) == s.GetHashCode() && TextOf(s) == s && Same(s) == s);
        string[] strings = new string[] { "x", s };
        object[] view = strings;                       // array covariance
        Check(16, view[1].Equals(s) && view is string[]);
        thrown = false;
        try
        {
            view[0] = 5;
        }
        catch (System.ArrayTypeMismatchException)
        {
            thrown = true;
        }
        Check(17, thrown && strings[0] == "x");
        view[0] = "y";
        Check(18, strings[0] == "y");
        lock ("a literal as the lock")
        {
            lock (s)
            {
                Check(19, System.Threading.Monitor.IsEntered(s));
            }
        }
        Check(20, !System.Threading.Monitor.IsEntered(s));
        var list = new M12.CoreLib.List<object>();
        list.Add("one");
        list.Add(2);
        list.Add(Made("three"));
        Check(21, list.Count == 3 && list[2].Equals("three") && list.IndexOf("three") == 2 && list.IndexOf("four") == -1);
        var texts = new M12.CoreLib.List<string>();
        texts.Add("one");
        texts.Add(null!);
        texts.Add(Made("دو"));
        Check(22, texts.IndexOf("دو") == 2 && texts.IndexOf(null!) == 1 && texts.Contains("one"));

        var h = new Holder();
        var t = typeof(Holder);
        Check(23, (string)t.GetMethod("Twice")!.Invoke(h, new object[] { Made("اب") })! == "اباب");
        Check(24, (int)t.GetMethod("Len")!.Invoke(h, new object[] { "12345" })! == 5);
        Check(25, (string)t.GetField("Name")!.GetValue(h)! == "name");
        t.GetField("Name")!.SetValue(h, Made("نام"));
        Check(26, h.Name == "نام");
        thrown = false;
        try
        {
            t.GetField("Name")!.SetValue(h, 5);
        }
        catch (System.ArgumentException)
        {
            thrown = true;
        }
        Check(27, thrown && h.Name == "نام");
        Check(28, (string)h.Any == "any" && h.Any.GetType() == typeof(string));
        System.ValueTuple<string, object> pair = (s, s);
        Check(29, pair.Equals((Made("سلام"), (object)Made("سلام"))) && pair.Item1.Length == 4);
        System.Func<string, object> f = x => x;       // a string returned as an object
        Check(30, f("q") is string);
        Check(31, $"{o}|{all[1]}|{(object)"z",3}" == "سلام|1|  z");
    }

    // 1: it has the interface, 0: not, 2: NotSupportedException
    private static int Has<T>(object o)
    {
        try
        {
            return o is T ? 1 : 0;
        }
        catch (System.NotSupportedException)
        {
            return 2;
        }
    }

    private interface IOwn { }

    // .NET's string has these interfaces, Magnos's none yet: the answer is the
    // CLR's `true` or NotSupportedException, never `false`
    private static void Interfaces()
    {
        object s = Made("ab");
        Check(32, Has<System.IComparable>(s) != 0 && Has<System.IConvertible>(s) != 0 && Has<System.ICloneable>(s) != 0 && Has<System.Collections.IEnumerable>(s) != 0);
        Check(33, Has<System.IComparable<string>>(s) != 0 && Has<System.IEquatable<string>>(s) != 0 && Has<System.Collections.Generic.IEnumerable<char>>(s) != 0);
        // those it does not have on .NET either
        Check(34, Has<System.IComparable<int>>(s) == 0 && Has<System.Collections.Generic.IEnumerable<int>>(s) == 0 && Has<System.IDisposable>(s) == 0 && Has<IOwn>(s) == 0);
        Check(35, Has<System.IComparable>(new object()) == 0 && Has<System.IComparable<string>>(new object()) == 0);
        bool thrown = false;
        var own = new IOwn[1];
        object[] view = own;
        try
        {
            view[0] = s;
        }
        catch (System.ArrayTypeMismatchException)
        {
            thrown = true;
        }
        Check(36, thrown && own[0] == null);
    }

    private static int Switch(string s)
    {
        switch (s)
        {
            case "alpha": return 1;
            case "beta": return 2;
            case "گاما": return 3;
            case "delta": return 4;
            case "epsilon": return 5;
            case "zeta": return 6;
            case "eta": return 7;
            case "": return 8;
            case null: return 9;
            default: return 0;
        }
    }

    private static int At(string s, int i)
    {
        try
        {
            return s[i];
        }
        catch (System.IndexOutOfRangeException)
        {
            return -1;
        }
        catch (System.NullReferenceException)
        {
            return -2;
        }
    }

    private static void Characters()
    {
        string s = Made("aب€");
        Check(40, s.Length == 3);
        Check(41, s[0] == 'a' && s[1] == 'ب' && s[2] == '€' && s[1] == 0x628);
        Check(42, At(s, 3) == -1 && At(s, -1) == -1 && At(s, int.MaxValue) == -1 && At(s, int.MinValue) == -1);
        Check(43, At("", 0) == -1 && At(null!, 0) == -2);
        int sum = 0;
        foreach (char c in s)
            sum = sum * 3 + c;
        Check(44, sum == ('a' * 3 + 0x628) * 3 + 0x20AC);
        string nul = "a\0b";
        Check(45, nul.Length == 3 && nul[1] == 0 && nul != "a" && (nul + nul).Length == 6 && (nul + nul)[5] == 'b');
        string pair = "\U0001F600!";
        Check(46, pair.Length == 3 && pair[0] == 0xD83D && pair[1] == 0xDE00 && pair[2] == '!');
        Check(47, string.Empty.Length == 0 && string.Empty == "");
        Check(48, object.ReferenceEquals(string.Empty, ""));
        fixed (char* p = s)
        {
            Check(49, p[0] == 'a' && p[2] == '€' && p[3] == 0);
        }
        fixed (char* p = "")
        {
            Check(50, p != null && p[0] == 0);
        }
        string none = null!;
        fixed (char* p = none)
        {
            Check(51, p == null);
        }
        Check(52, Switch("alpha") == 1 && Switch(Made("beta")) == 2 && Switch(Made("گاما")) == 3 && Switch("delta") == 4);
        Check(53, Switch(Made("epsilon")) == 5 && Switch("zeta") == 6 && Switch("eta") == 7 && Switch(Made("")) == 8 && Switch(null!) == 9 && Switch("گام") == 0);
        Check(54, 'ب'.ToString() == "ب" && '€'.ToString().Length == 1 && '\0'.ToString().Length == 1);
        Check(55, true.ToString() == "True" && false.ToString() == "False");
        Check(56, (-12345).ToString() == "-12345" && int.MinValue.ToString() == "-2147483648" && long.MinValue.ToString() == "-9223372036854775808" && ulong.MaxValue.ToString() == "18446744073709551615");
        Check(57, $"{'ب'}{1.5}{s}" == "ب1.5aب€");
        string big = "";
        for (int i = 0; i < 300; i++)
            big = big + "ab";
        Check(58, big.Length == 600 && big[599] == 'b' && big[600 - 2] == 'a');
        Check(59, 255.ToString("X4") == "00FF" && (1234.5).ToString("F2") == "1234.50");
    }

    private static void Equality()
    {
        string a = Made("یک");
        Check(70, a == "یک" && a != "دو" && !(a == null) && a != null);
        string x = null!;
        string y = null!;
        Check(71, x == y && !(x != y) && !(x == ""));
        Check(72, a.Equals("یک") && !a.Equals((string)null!) && !a.Equals("ی"));
        Check(73, string.Equals(a, Made("یک")) && string.Equals(null, null) && !string.Equals(null, a));
        bool thrown = false;
        try
        {
            x.Equals("یک");
        }
        catch (System.NullReferenceException)
        {
            thrown = true;
        }
        Check(74, thrown);
        // one character different at each position (compared in fours)
        bool ok = true;
        for (int i = 0; i < 11; i++)
        {
            string one = "";
            for (int k = 0; k < 11; k++)
                one = one + (k == i ? "x" : "-");
            if (one == "-----------" || one != Made(one))
                ok = false;
        }
        Check(75, ok);
        // the high byte of a character counts
        Check(76, "š" != "a" && "š" != "a" && "Ā" != "\0");
        // the side that is null or empty: the other string itself
        Check(80, object.ReferenceEquals(a + null, a) && object.ReferenceEquals("" + a, a) && object.ReferenceEquals(a + "", a));
        Check(81, object.ReferenceEquals(x + y, "") && (x + y + x).Length == 0);
        Check(82, string.Concat(a, x, a) == "یکیک" && string.Concat(x, a, a) == "یکیک" && string.Concat(a, a, "") == "یکیک");
        Check(83, string.Concat(a, "1", a, "2") == "یک1یک2" && string.Concat(x, "1", a, "2") == "1یک2" && string.Concat("1", "2", "3", x) == "123" && string.Concat("1", x, "3", "4") == "134" && string.Concat("1", "2", "", "4") == "124");
        Check(84, string.Concat(new string[] { "1", x, a, "", "5" }) == "1یک5" && string.Concat(new string[0]) == "");
        Check(85, string.Concat((object)a, 5) == "یک5" && string.Concat((object)a) == "یک" && string.Concat((object)null!) == "" && string.Concat(1, a, 'ب') == "1یکب");
        Check(86, a.GetHashCode() == Made("یک").GetHashCode() && "".GetHashCode() == Made("").GetHashCode());
        Check(87, "Ab".GetHashCode() != "BA".GetHashCode());
        // a character in the sum: spans (a temporary string's characters stay alive)
        char c1 = 'ب';
        Check(88, a + c1 == "یکب" && c1 + a == "بیک" && a + c1 + a == "یکبیک" && a + c1 + "-" + c1 == "یکب-ب" && x + c1 == "ب");
        string sum = "";
        for (int i = 0; i < 2000; i++)
            sum = Made("12345678") + (char)('a' + i % 26) + Made("87654321");
        Check(89, sum == "12345678x87654321");
        System.ReadOnlySpan<char> span = a;
        Check(90, span.Length == 2 && span[1] == 'ک' && span.Slice(1).ToArray()[0] == 'ک');
        span = x;
        Check(91, span.Length == 0 && span.IsEmpty);
    }

    // the bytes of s in hexadecimal
    private static string Hex(string s)
    {
        byte* b = stackalloc byte[64];
        int from = 0;
        int n = Utf8.Encode(s, ref from, b, 64);
        string r = "";
        for (int i = 0; i < n; i++)
            r = r + b[i].ToString("X2");
        if (from != s.Length || n != Utf8.Count(s))
            r = r + "?";
        return r;
    }

    private static string FromHex(string h)
    {
        byte* b = stackalloc byte[64];
        int n = h.Length / 2;
        for (int i = 0; i < n; i++)
            b[i] = (byte)(Digit(h[i * 2]) * 16 + Digit(h[i * 2 + 1]));
        return Utf8.Decode(b, n);
    }

    private static int Digit(char c) => c <= '9' ? c - '0' : c - 'A' + 10;

    private static void Bytes()
    {
        Check(100, Hex("aب€\U0001F600") == "61D8A8E282ACF09F9880");
        Check(101, Hex("\u007F\u0080߿ࠀ￿") == "7FC280DFBFE0A080EFBFBF");
        Check(102, Hex("\uD800") == "EFBFBD" && Hex("a\uDC00b") == "61EFBFBD62" && Hex("\uD800𐀀") == "EFBFBDF0908080" && Hex("a\0b") == "610062");
        Check(103, FromHex("61D8A8E282ACF09F9880") == "aب€\U0001F600");
        Check(104, FromHex("") == "" && FromHex("610062") == "a\0b");
        // what is no UTF-8: one U+FFFD for each longest valid beginning
        Check(105, FromHex("80") == "�" && FromHex("C0AF") == "��" && FromHex("E28261") == "�a" && FromHex("F09F98") == "�");
        Check(106, FromHex("EDA080") == "���" && FromHex("F4908080") == "����" && FromHex("E08080") == "���" && FromHex("FF41") == "�A");
        // whole characters only, and the rest from there
        byte* b = stackalloc byte[16];
        string s = "aب€b";
        int from = 0;
        int n = Utf8.Encode(s, ref from, b, 5);
        Check(107, n == 3 && from == 2 && b[0] == 0x61 && b[1] == 0xD8 && b[2] == 0xA8);
        n = Utf8.Encode(s, ref from, b, 5);
        Check(108, n == 4 && from == 4 && b[0] == 0xE2 && b[3] == 0x62);
        from = 0;
        n = Utf8.Encode("\U0001F600", ref from, b, 3);
        Check(109, n == 0 && from == 0);
        // NUL-terminated: room, a NUL inside
        Check(110, Utf8.CopyZ("aب", b, 4) == 3 && b[3] == 0 && Utf8.DecodeZ(b) == "aب");
        Check(111, Utf8.CopyZ("aب", b, 3) == -1 && Utf8.CopyZ("a\0b", b, 16) == -1 && Utf8.CopyZ("", b, 1) == 0 && b[0] == 0);
        Check(112, object.ReferenceEquals(Utf8.Decode(b, 0), ""));
    }
}
