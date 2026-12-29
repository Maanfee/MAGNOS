// Groups 10-15 of BclTest: strings, characters, reading and writing numbers,
// composite formats, the members of System.Array (C# roadmap 4.1).

using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace M12.CompilerTests;

public static partial class BclTest
{
    // ---- 10: strings - comparing and searching

    private static void StringSearch()
    {
        string[] words = { "", "a", "A", "ab", "Ab", "aB", "b", "a b", "a-b", "z", "é", "É", "ß", "\uFFFF" };
        string line = "";
        foreach (string a in words)
            foreach (string b in words)
                line += Sign(string.CompareOrdinal(a, b)) + Sign(string.Compare(a, b, StringComparison.OrdinalIgnoreCase)) + (a.Equals(b, StringComparison.OrdinalIgnoreCase) ? "=" : ".");
        P("ordinal", line);
        line = "";
        foreach (string a in words)
            foreach (string b in words)
                line += Sign(string.Compare(a, b)) + Sign(string.Compare(a, b, true)) + Sign(a.CompareTo(b));
        P("invariant", line);
        P(Sign(string.Compare(null, "a")), Sign(string.Compare("a", null)), Sign(string.Compare(null, null)), string.Equals(null, null, StringComparison.Ordinal));
        P(Sign(string.Compare("xabc", 1, "yABD", 1, 2, true)), Sign(string.Compare("xabc", 1, "yABD", 1, 3, StringComparison.OrdinalIgnoreCase)), Sign(string.CompareOrdinal("abc", 1, "xbd", 1, 1)));
        P(string.IsNullOrEmpty(""), string.IsNullOrWhiteSpace(" \t\n\u00A0"), string.IsNullOrWhiteSpace(null), string.IsNullOrWhiteSpace(" x"));
        string s = "the cat sat on the mat, The End";
        P(s.IndexOf('t'), s.IndexOf('t', 1), s.IndexOf('t', 1, 3), s.IndexOf('#'));
        P(s.IndexOf("the"), s.IndexOf("the", 1), s.IndexOf("THE", StringComparison.OrdinalIgnoreCase), s.IndexOf("The", StringComparison.Ordinal));
        P(s.LastIndexOf('t'), s.LastIndexOf('t', 10), s.LastIndexOf("the"), s.LastIndexOf("the", StringComparison.OrdinalIgnoreCase));
        P(s.LastIndexOf("at"), s.LastIndexOf("at", 9), s.LastIndexOf("at", 9, 4), s.LastIndexOf("nothing"));
        P(s.IndexOf(""), s.IndexOf("", 5), s.LastIndexOf(""), "".IndexOf(""));
        P(s.IndexOfAny(new[] { 'x', 'n', 'c' }), s.IndexOfAny(new[] { 'a' }, 6), s.LastIndexOfAny(new[] { 'e', 'E' }), s.IndexOfAny(new char[0]));
        P(s.Contains("sat"), s.Contains("SAT"), s.Contains("SAT", StringComparison.OrdinalIgnoreCase), s.Contains('q'));
        P(s.StartsWith("the"), s.StartsWith("The"), s.StartsWith("THE", StringComparison.OrdinalIgnoreCase), s.StartsWith('t'));
        P(s.EndsWith("End"), s.EndsWith("end"), s.EndsWith("END", StringComparison.OrdinalIgnoreCase), s.EndsWith('d'));
        P("".StartsWith('x'), "".EndsWith(""), "a".StartsWith("ab"), "a".EndsWith("ba"));
        X("index null", () => s.IndexOf(null!));
        X("index far", () => s.IndexOf('a', 1000));
        X("index count", () => s.IndexOf('a', 5, 1000));
        X("starts null", () => s.StartsWith(null!));
        X("contains null", () => s.Contains(null!));
        P("é".Equals("É", StringComparison.OrdinalIgnoreCase), "İ".Equals("i", StringComparison.OrdinalIgnoreCase), "ǆ".Equals("Ǆ", StringComparison.OrdinalIgnoreCase));
        P("Σ".ToLowerInvariant(), "ς".ToUpperInvariant(), "ß".ToUpperInvariant(), "ŉ".ToUpperInvariant());
    }

    // ---- 11: strings - cutting, replacing, joining

    private static void StringShape()
    {
        string s = "  one, two;three ,,four  ";
        P("trim", s.Trim() + "|" + s.TrimStart() + "|" + s.TrimEnd() + "|" + "xxaxx".Trim('x') + "|" + "xyaxy".TrimEnd('y', 'x') + "|" + "xxaxx".TrimStart('x'));
        P("trim all", "   ".Trim() + "|" + "".Trim() + "|" + "\u2003\u00A0x\u0085".Trim() + "|" + "aaa".Trim('a'));
        P("split", string.Join("|", s.Split(',')));
        P("split 2", string.Join("|", s.Split(',', StringSplitOptions.RemoveEmptyEntries)));
        P("split 3", string.Join("|", s.Split(',', StringSplitOptions.TrimEntries)));
        P("split 4", string.Join("|", s.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
        P("split 5", string.Join("|", s.Split(',', 2)));
        P("split 6", string.Join("|", s.Split(new[] { ',', ';' }, 3)));
        P("split white", string.Join("|", " a  b\tc\n".Split()));
        P("split white 2", string.Join("|", " a  b\tc\n".Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        P("split text", string.Join("|", "a<>b<><>c".Split("<>")));
        P("split text 2", string.Join("|", "a<>b<><>c".Split("<>", 2)));
        P("split texts", string.Join("|", "a<>b--c<>".Split(new[] { "<>", "--" }, StringSplitOptions.None)));
        P("split none", "".Split(',').Length, "".Split(',', StringSplitOptions.RemoveEmptyEntries).Length, "abc".Split('x').Length);
        P("split count", "a,b,c".Split(',', 0).Length, string.Join("|", "a,b,c".Split(',', 1)), string.Join("|", "a,,c,d".Split(',', 2, StringSplitOptions.RemoveEmptyEntries)));
        P("substring", "hello".Substring(2), "hello".Substring(1, 3), "hello".Substring(5));
        P("range", "hello"[1..^1], "hello"[^2..], "hello"[..0]);
        X("substring far", () => "hello".Substring(6));
        X("substring long", () => "hello".Substring(3, 5));
        P("replace", "banana".Replace('a', 'o'), "banana".Replace("an", "AN"), "banana".Replace("ana", ""));
        P("replace 2", "banana".Replace("x", "y"), "Banana".Replace("b", "", StringComparison.OrdinalIgnoreCase), "aaa".Replace("aa", "b"));
        P("replace null", "banana".Replace("n", null));
        X("replace empty", () => "a".Replace("", "b"));
        P("insert", "held".Insert(3, "lo wor"), "a".Insert(0, "b"), "a".Insert(1, "b"));
        P("remove", "abcdef".Remove(2), "abcdef".Remove(1, 3), "abcdef".Remove(6, 0));
        P("pad", "ab".PadLeft(5) + "|" + "ab".PadRight(5) + "|" + "ab".PadLeft(4, '*') + "|" + "ab".PadRight(1));
        X("pad negative", () => "ab".PadLeft(-1));
        P("case", "Hello Ünï".ToUpper(), "Hello ÜNÏ".ToLower(), "x1".ToUpperInvariant());
        P("lines", "a\r\nb\rc\nd".ReplaceLineEndings("/"), "a\u2028b".ReplaceLineEndings("-"));
        P("chars", new string("hello".ToCharArray()), new string("hello".ToCharArray(1, 3)), new string('x', 3) + new string('y', 0));
        P("chars 2", new string(new[] { 'a', 'b', 'c' }, 1, 2), new string("span".AsSpan(1)));
        X("chars negative", () => new string('x', -1));
        var buffer = new char[6];
        "hello".CopyTo(1, buffer, 2, 3);
        buffer[0] = '<';
        buffer[1] = '-';
        buffer[5] = '>';
        P("copy", new string(buffer));
        P("join", string.Join(", ", 1, 'x', null, "z", 2.5), string.Join("-", new List<int> { 1, 2, 3 }), string.Join('/', "a", "b"));
        P("join 2", string.Join(",", new string?[] { "a", null, "c" }), string.Join(",", new[] { "a", "b", "c", "d" }, 1, 2), string.Join(null, "a", "b"));
        P("join 3", string.Join(";", Upto(4)), string.Join("x", new string[0]) + "|", string.Join("x", "one"));
        P("concat", string.Concat(new List<string> { "a", "b" }), string.Concat(Upto(3)), string.Concat("a", null, "b", 5));
        P("concat 2", string.Concat(new[] { "p", "q", "r", "s", "t" }), string.Concat(new object?[] { 1, null, 'c' }), string.Concat("a".AsSpan(), "b".AsSpan()));
        int n = 0;
        foreach (char c in "héllo")
            n = n * 31 + c;
        P("chars sum", n);
        P("equal", "ab" == "a" + "b", "ab".Equals((object)"ab"), "ab".Equals(null), "ab".GetHashCode() == ("a" + "b").GetHashCode());
        P("clone", ReferenceEquals("x".Clone(), "x".ToString()), "abc".GetTypeCode(), "x".ToString(null));
        P("intern", ReferenceEquals(string.Empty, ""), "abc"[^1], "abc".Length);
    }

    // ---- 12: characters

    private static void Characters()
    {
        long sum = 0;
        for (int i = 0; i < 0x10000; i++)
        {
            char c = (char)i;
            int bits = (char.IsLetter(c) ? 1 : 0) | (char.IsDigit(c) ? 2 : 0) | (char.IsNumber(c) ? 4 : 0) | (char.IsWhiteSpace(c) ? 8 : 0) | (char.IsUpper(c) ? 16 : 0)
                | (char.IsLower(c) ? 32 : 0) | (char.IsPunctuation(c) ? 64 : 0) | (char.IsSymbol(c) ? 128 : 0) | (char.IsSeparator(c) ? 256 : 0) | (char.IsControl(c) ? 512 : 0)
                | (char.IsSurrogate(c) ? 1024 : 0) | (char.IsLetterOrDigit(c) ? 2048 : 0) | (char.IsAscii(c) ? 4096 : 0);
            sum = sum * 1000003 + bits * 65536L * 4 + char.ToUpperInvariant(c) * 5L + char.ToLowerInvariant(c) + (int)char.GetUnicodeCategory(c) * 77777L;
            if ((i & 0x1FFF) == 0x1FFF)
                P("upto " + i.ToString("X"), sum);
        }
        P(char.IsAsciiDigit('5'), char.IsAsciiLetter('é'), char.IsAsciiHexDigit('F'), char.IsAsciiLetterUpper('a'));
        P(char.IsBetween('c', 'a', 'd'), char.IsLetter("a1", 1), char.IsDigit("a1", 1), char.IsWhiteSpace("a ", 1));
        P(char.GetNumericValue('7'), char.GetNumericValue('x'), char.Parse("q"), char.TryParse("qq", out char r));
        X("parse", () => char.Parse("ab"));
        P(char.ConvertFromUtf32(0x1F600), char.ConvertToUtf32("\U0001F600", 0), char.IsSurrogatePair("\U0001F600", 0), char.IsHighSurrogate('\uD83D'));
        X("utf32", () => char.ConvertFromUtf32(0xD800));
        P('a'.CompareTo('c'), 'x'.Equals('x'), 'x'.ToString(), 'x'.CompareTo(null));
        P(bool.Parse(" TRUE "), bool.TryParse("no", out bool b), b, true.CompareTo(false));
        P(bool.TrueString, bool.FalseString, true.ToString());
        X("bool", () => bool.Parse("1"));
    }

    // ---- 13: reading numbers

    private static void Reading()
    {
        foreach (string s in new[] { "0", "12", "-12", "+7", " 42 ", "1,234", "0x10", "12.0", "", " ", "-", "99999999999", "2147483647", "2147483648", "-2147483648", "-2147483649", "1e3", "٣", "12a", "00012", "(5)", "5-" })
        {
            P(s, int.TryParse(s, out int i), i, long.TryParse(s, out long l), l);
            P(s, byte.TryParse(s, out byte b), b, double.TryParse(s, out double d), d);
            P(s, uint.TryParse(s, out uint u), u, sbyte.TryParse(s, out sbyte y), y);
        }
        P(int.Parse("ff", NumberStyles.HexNumber), int.Parse("FFFFFFFF", NumberStyles.HexNumber), long.Parse("-1,000", NumberStyles.Number), int.Parse("(12)", NumberStyles.AllowParentheses));
        P(ulong.Parse("18446744073709551615"), long.Parse("-9223372036854775808"), short.Parse("-32768"), ushort.Parse("65535"));
        P(int.Parse("1e2", NumberStyles.AllowExponent), int.Parse("12.00", NumberStyles.AllowDecimalPoint), int.Parse("101", NumberStyles.BinaryNumber), int.TryParse("12.5", NumberStyles.AllowDecimalPoint, null, out int z));
        M("format", () => int.Parse("x1"));
        M("overflow", () => int.Parse("3000000000"));
        M("byte overflow", () => byte.Parse("256"));
        M("null", () => int.Parse(null!));
        M("long", () => long.Parse("9223372036854775808"));
        foreach (string s in new[] { "1.5", ".5", "5.", "-0", "1e10", "1E-5", "1.7976931348623157e308", "1.8e308", "-1e999", "4.9e-324", "2e-324", "3e-324", "NaN", "Infinity", "-Infinity", "∞", "nan",
            "0.1", "123456789012345678", "9007199254740993", "2.2250738585072011e-308", "1.7976931348623158e308", "8.988465674311580e307", "1,234.5", "1..2", "e5", "0.000000000000000000000000000001", "123456789012345678901234567890",
            "0.3", "2.5e-3", "179769313486231580793728971405303415079934132710037826936173778980444968292764750946649017977587207096330286416692887910946555547851940402630657488671505820681908902000708383676273854845817711531764475730270069855571366959622842914819860834936475292719074168444365510704342711559699508093042880", "1.00000000000000011102230246251565404236316680908203125", "1.00000000000000011102230246251565404236316680908203124", "1.00000000000000011102230246251565404236316680908203126" })
        {
            bool ok = double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out double d);
            bool okf = float.TryParse(s, out float f);
            P(s.Length > 30 ? s.Substring(0, 30) : s, ok, BitConverter.DoubleToInt64Bits(d).ToString("X"), okf, BitConverter.SingleToInt32Bits(f).ToString("X"));
        }
        // written and read again: the same bits
        var dice = new Dice(31415);
        long good = 0;
        for (int i = 0; i < 2000; i++)
        {
            long bits = ((long)dice.Next(int.MaxValue) << 33) ^ ((long)dice.Next(int.MaxValue) << 10) ^ dice.Next(1024);
            double d = BitConverter.Int64BitsToDouble(bits);
            if (double.IsNaN(d) || double.IsInfinity(d))
                continue;
            if (BitConverter.DoubleToInt64Bits(double.Parse(d.ToString())) == bits)
                good++;
        }
        P("round trip", good);
    }

    // ---- 14: writing numbers, composite formats

    private sealed class Money : IFormattable
    {
        public int Cents;
        public string ToString(string? format, IFormatProvider? provider) => (format ?? "null") + ":" + Cents;
        public override string ToString() => "money";
    }

    private static void Writing()
    {
        foreach (int i in new[] { 0, 7, -7, 1234, -1234567, int.MaxValue, int.MinValue })
            P(i.ToString("D6"), i.ToString("N0"), i.ToString("X"), i.ToString("x8") + " " + i.ToString("F2") + " " + i.ToString("E3") + " " + i.ToString("G3") + " " + i.ToString("C") + " " + i.ToString("P0") + " " + i.ToString("B"));
        foreach (double d in new[] { 0, 1.5, -2.345, 1234567.891, 1e21, 1e-7, 0.1 + 0.2, double.MaxValue, double.NaN, double.NegativeInfinity, -0.0, 2.5, 3.5, 0.045, 1.005, 123.456 })
            P(d.ToString(), d.ToString("F2"), d.ToString("N1"), d.ToString("E2") + " " + d.ToString("G4") + " " + d.ToString("P1") + " " + d.ToString("R") + " " + d.ToString("F0") + " " + d.ToString("e10"));
        foreach (float f in new[] { 0.1f, 1f / 3, 16777216f, float.MaxValue, 1e-10f })
            P(f.ToString(), f.ToString("F3"), f.ToString("G9"), f.ToString("E1"));
        P(long.MinValue.ToString("N0"), ulong.MaxValue.ToString("N0"), ((byte)200).ToString("X4"), ((sbyte)-1).ToString("X"));
        foreach (string f in new[] { "0", "0.00", "#.##", "#,##0", "#,##0.00", "000000", "0.0%", "00.0e+0", "0.###E-00", "pos;neg;zero", "#,##0,", "\\#0", "'x'0'y'", "0:00", "#", "$#,0.0", "(###) ###-####" })
            P(f, 1234.5678.ToString(f), (-0.25).ToString(f), 0.0.ToString(f) + "|" + 1234567890.ToString(f) + "|" + (-42).ToString(f));
        M("bad format", () => 5.ToString("Q"));
        M("bad format double", () => 5.5.ToString("Q"));

        P("composite", string.Format("{0} {1} {0}", 1, "b"), string.Format("{0,5}|{0,-5}|{1:F2}", 42, 1.005), string.Format("{{{0}}}", 'x'));
        P("composite 2", string.Format("{0:X4} {1:N0} {2}", 255, 1234567, null), string.Format("{0} {1} {2} {3}", 1, 2, 3, 4), string.Format("none"));
        P("composite 3", string.Format("{0:abc} {1:D}", new Money { Cents = 5 }, Hue.Green), string.Format(CultureInfo.InvariantCulture, "{0}", 1.5));
        M("missing", () => string.Format("{1}", 0));
        M("open", () => string.Format("{0", 0));
        M("close", () => string.Format("0}", 0));
        X("null", () => string.Format(null!, 0));
        int n = 42;
        double x = 3.14159;
        P("interpolated", $"{n:D4} {x:F2} {n,6}|{n,-6}|{x,8:F1}|", $"{new Money { Cents = 9 }:q} {(object?)null}!", $"{n:X}{'c'}{true}{"s"}");
        P("interpolated 2", $"{new List<int> { 1 }.Count} {(n > 5 ? "big" : "small")} {{}}", $"{1.5 > 1}", $"{n}{n}{n}{n}{n}{n}");
        P("invariant", string.Create(CultureInfo.InvariantCulture, $"{x:F3}"), FormattableString.Invariant($"{x:F1}{n}"), x.ToString("F1", CultureInfo.InvariantCulture));
        P("culture", CultureInfo.InvariantCulture.Name, CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator, CultureInfo.InvariantCulture.TextInfo.ToUpper("abc"));
    }

    // ---- 15: System.Array

    private static void ArrayMembers()
    {
        var a = new[] { 5, 3, 9, 1, 3 };
        P(Array.IndexOf(a, 3), Array.LastIndexOf(a, 3), Array.IndexOf(a, 77), Array.IndexOf(a, 3, 2));
        var copy = (int[])a.Clone();
        Array.Sort(copy);
        P("sort", copy, a, Array.BinarySearch(copy, 9));
        Array.Reverse(copy);
        P("reverse", copy, Array.BinarySearch(copy, 5, Comparer<int>.Create((x, y) => y - x)));
        Array.Sort(copy, (x, y) => x % 5 - y % 5);
        P("sort by", copy);
        Array.Sort(copy, 1, 3);
        P("sort part", copy);
        var keys = new[] { "c", "a", "b" };
        var items = new[] { 3, 1, 2 };
        Array.Sort(keys, items);
        P("sort keys", keys, items);
        Array.Resize(ref copy, 7);
        P("resize", copy, copy.Length);
        Array.Fill(copy, 8, 5, 2);
        P("fill", copy);
        Array.Clear(copy, 0, 2);
        P("clear", copy);
        Array.Copy(copy, 1, copy, 0, 6);
        P("copy", copy);
        Array.Copy(copy, 0, copy, 2, 4);
        P("copy over", copy);
        P(Array.Find(a, x => x > 5), Array.FindIndex(a, x => x < 4), Array.FindLast(a, x => x > 2), Array.FindLastIndex(a, x => x > 5));
        P(Array.Exists(a, x => x == 9), Array.TrueForAll(a, x => x > 1), Array.FindAll(a, x => x > 2), Array.ConvertAll(a, x => x + "!"));
        int sum = 0;
        Array.ForEach(a, x => sum += x);
        P("sum", sum, Array.Empty<int>().Length);
        P("read only", Array.AsReadOnly(a), a.GetLength(0), a.GetUpperBound(0));
        Array any = new[] { "x", "y" };
        any.SetValue("z", 1);
        P("any", any.GetValue(0), any.GetValue(1), any.Length);
        X("any wrong", () => { any.SetValue(5, 0); return 0; });
        X("any far", () => any.GetValue(9));
        var made = Array.CreateInstance(typeof(int), 3);
        made.SetValue(7, 1);
        P("made", made, made.GetType().Name, made is int[]);
        P("rank", a.Rank, a.LongLength, a.IsReadOnly);
        X("copy short", () => { Array.Copy(a, new int[2], 5); return 0; });
        X("copy type", () => { Array.Copy(new object[] { "x" }, new int[1], 1); return 0; });
        var objects = new object[3];
        Array.Copy(new[] { 1, 2, 3 }, objects, 3);
        P("boxed", objects);
        var back = new long[3];
        Array.Copy(new[] { 1, 2, 3 }, back, 3);
        P("widened", back);
        var reals = new double[3];
        Array.Copy(new byte[] { 200, 7, 0 }, reals, 3);
        ((Array)back).SetValue((short)-5, 0);
        P("widened 2", reals, back);
        X("narrowed", () => { Array.Copy(new long[1], new int[1], 1); return 0; });
        X("not widened", () => { ((Array)new int[1]).SetValue(4L, 0); return 0; });
        // arrays without elements: nothing but the array itself holds them
        var none = new int[60][];
        for (int i = 0; i < none.Length; i++)
            none[i] = new int[0];
        var other = new int[60][];
        for (int i = 0; i < 6; i++)
        {
            GC.Collect();
            for (int k = 0; k < other.Length; k++)
                other[k] = new[] { k + 1, i };
        }
        int kept = 0;
        for (int i = 0; i < none.Length; i++)
            kept += none[i].Length == 0 ? 1 : 0;
        P("empty arrays kept", kept);
        X("sort null", () => { Array.Sort((int[])null!); return 0; });
        X("no order", () => { Array.Sort(new object[] { 1, "a" }); return 0; });
        var jag = new int[3][];
        jag[1] = new[] { 4 };
        P("jagged", jag);
        var s = new Plain[2];
        s[1].A = 4;
        var s2 = (Plain[])s.Clone();
        s2[1].A = 5;
        P("struct clone", s[1].A, s2[1].A, s.Length);
        var d = new Dice(2718);
        var big = new int[400];
        for (int i = 0; i < big.Length; i++)
            big[i] = d.Next(50);
        var at = new int[400];
        for (int i = 0; i < at.Length; i++)
            at[i] = i;
        Array.Sort(big, at);
        P("big keys", at);
        P(System.Linq.Enumerable.SequenceEqual(a, new[] { 5, 3, 9, 1, 3 }), a.AsSpan(1, 2).ToArray(), a[1..3]);
    }
}
