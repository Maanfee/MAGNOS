// Groups 16-22 of BclTest: StringBuilder, encodings, Convert, Math, Random,
// times, LINQ and the small types (C# roadmap 4.1).

using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;

namespace M12.CompilerTests;

public static partial class BclTest
{
    private static string Hex(byte[] b) { return Convert.ToHexString(b); }

    // ---- 16: StringBuilder

    private static void Builders()
    {
        var b = new StringBuilder();
        b.Append("abc").Append('d', 3).Append(12).Append(-5L).Append(2.5).Append(true).Append((object?)null).Append((string?)null).Append(new[] { 'x', 'y' });
        P("append", b);
        P(b.Length, b[3], b.ToString(2, 4), b.Capacity >= b.Length);
        b.Insert(0, "<<").Insert(4, 'I').Insert(b.Length, 99).Remove(1, 2);
        P("insert", b);
        b.Replace("d", "DD").Replace('b', 'B').Replace("DD", "", 0, 8);
        P("replace", b);
        b.Length = 5;
        P("cut", b + "|");
        b.Length = 7;
        P("grown", b.ToString().Replace('\0', '0'));
        b.Clear().AppendFormat("{0:D3}|{1,-5}|{2}", 7, "ab", 'c').AppendJoin(", ", new[] { 1, 2, 3 }).AppendJoin('-', "p", "q");
        P("format", b);
        int n = 7;
        b.Clear().Append($"n={n:D3} {"x",4}").AppendLine().AppendLine("end");
        P("interpolated", b.ToString().Replace("\r\n", "\n").Replace('\n', '/'));
        for (int i = 0; i < 2000; i++)
            b.Append(i % 10);
        P(b.Length > 2000, b[b.Length - 1], b.ToString().Length == b.Length);
        P(new StringBuilder("abc").Equals(new StringBuilder("abc")), new StringBuilder("abcdef", 1, 3, 50), new StringBuilder(16).Append("span".AsSpan(1)));
        M("insert far", () => new StringBuilder("a").Insert(3, "b"));
        M("remove far", () => new StringBuilder("abc").Remove(1, 5));
        X("negative", () => new StringBuilder(-1));
        X("index", () => new StringBuilder("abc")[3]);
        var c = new char[5];
        new StringBuilder("hello world").CopyTo(3, c, 0, 5);
        P("copy", new string(c));
        P("empty", b.Clear().Length);
    }

    // ---- 17: encodings, Convert, BitConverter

    private static void Encodings()
    {
        string s = "aé€😀\u0000z";
        foreach (Encoding e in new Encoding[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32, Encoding.ASCII, Encoding.Latin1 })
        {
            byte[] x = e.GetBytes(s);
            P(e.WebName, e.CodePage, Hex(x), e.GetString(x).Replace('\0', '0'));
            P(e.GetByteCount(s), e.GetCharCount(x), e.GetMaxByteCount(10), e.GetMaxCharCount(10), Hex(e.GetPreamble()));
        }
        foreach (string bad in new[] { "FF41", "C0AF", "E282", "F09F98", "EDA080", "C341", "F4908080", "80", "E28241", "F0808080" })
            P(bad, string.Join(",", Encoding.UTF8.GetString(Convert.FromHexString(bad)).Select(c => ((int)c).ToString("X"))));
        P("lone", Hex(Encoding.UTF8.GetBytes("a\uD800b\uDC00")), Hex(Encoding.Unicode.GetBytes("\uD800x")), Hex(Encoding.ASCII.GetBytes("é😀")));
        byte[] big = Encoding.Unicode.GetBytes(new string('é', 300000));      // longer than a stack
        P("long", big.Length, big[big.Length - 2], big[big.Length - 1]);
        X("strict", () => new UTF8Encoding(false, true).GetString(new byte[] { 0xFF }));
        X("strict bytes", () => new UTF8Encoding(false, true).GetBytes("\uD800"));
        P(Encoding.GetEncoding("utf-8").WebName, Encoding.GetEncoding(1200).WebName, new UTF8Encoding(true).GetPreamble().Length, Encoding.UTF8.GetString(new byte[] { 65, 66, 67, 68 }, 1, 2));
        byte[] d = { 0, 1, 2, 250, 251, 252, 253 };
        P(Convert.ToBase64String(d), Hex(Convert.FromBase64String(" AAEC+vv8 /Q== ")), Convert.ToBase64String(d, 1, 2), Convert.ToHexString(d), Convert.ToHexStringLower(d));
        X("base64", () => Convert.FromBase64String("AAE"));
        X("hex", () => Convert.FromHexString("AG"));
        P(Convert.ToInt32("12"), Convert.ToInt32("ff", 16), Convert.ToInt32("-101", 10), Convert.ToInt32(2.5), Convert.ToInt32(3.5));
        P(Convert.ToInt32('a'), Convert.ToByte("77", 8), Convert.ToInt64("1111", 2), Convert.ToInt32(null), Convert.ToInt32(true));
        P(Convert.ToString(255, 2), Convert.ToString(-1, 16), Convert.ToString(64L, 8), Convert.ToString(12), Convert.ToString((object?)null));
        P(Convert.ToBoolean("true"), Convert.ToBoolean(5), Convert.ToDouble("1.5"), Convert.ToChar(65), Convert.ToSingle("0.1"));
        X("byte", () => Convert.ToByte(256));
        X("byte 2", () => Convert.ToByte(-1.0));
        X("uint", () => Convert.ToUInt32(-1));
        X("char", () => Convert.ToChar("ab"));
        P(Convert.ChangeType("12", typeof(int)), Convert.ChangeType(12, typeof(string)), Convert.ChangeType(3.7, typeof(long)), Convert.ChangeType(1, typeof(bool)), Convert.GetTypeCode(1.5));
        X("change", () => Convert.ChangeType("x", typeof(int)));
        X("change null", () => Convert.ChangeType(null, typeof(int)));
        P(Hex(BitConverter.GetBytes(0x01020304)), Hex(BitConverter.GetBytes(1.5)), Hex(BitConverter.GetBytes('A')), BitConverter.ToString(new byte[] { 1, 0xAB, 3 }), BitConverter.IsLittleEndian);
        P(BitConverter.ToInt32(new byte[] { 0, 4, 3, 2, 1 }, 1), BitConverter.ToDouble(BitConverter.GetBytes(-2.25), 0), BitConverter.DoubleToInt64Bits(1.0), BitConverter.Int32BitsToSingle(0x40490FDB), BitConverter.ToBoolean(new byte[] { 1 }, 0));
        X("short", () => BitConverter.ToInt32(new byte[3], 0));
        int[] from = { 1, 2, 3 };
        var to = new byte[8];
        Buffer.BlockCopy(from, 4, to, 1, 7);
        P("block", Hex(to), Buffer.ByteLength(from), Buffer.GetByte(from, 4));
    }

    // ---- 18: Math, BitOperations, Random

    private static void Maths()
    {
        double[] v = { 0, -0.0, 0.5, -0.5, 1.5, 2.5, -2.5, 1e10, 123.456, double.NaN, double.PositiveInfinity, double.NegativeInfinity, 5e-324 };
        foreach (double x in v)
        {
            P(x, Math.Floor(x), Math.Ceiling(x), Math.Truncate(x), Math.Round(x));
            P(Math.Round(x, MidpointRounding.AwayFromZero), Math.Round(x, 1), Math.Round(x, 2, MidpointRounding.ToZero), Math.Abs(x), double.IsNaN(x) ? 9 : Math.Sign(x));
        }
        P(Math.Sqrt(2), Math.Pow(2, 10), Math.Pow(2, 0.5), Math.Cbrt(27), Math.Exp(1));
        P(Math.Log(10), Math.Log10(1000), Math.Log2(8), Math.Log(8, 2), Math.Exp(0));
        P(Math.Round(Math.Sin(1), 12), Math.Round(Math.Cos(1), 12), Math.Round(Math.Tan(1), 12), Math.Round(Math.Atan2(1, -1), 12), Math.Round(Math.Asin(0.5), 12));
        P(Math.Round(Math.Sinh(1), 12), Math.Round(Math.Cosh(1), 12), Math.Round(Math.Tanh(1), 12), Math.Round(Math.Acos(0.5), 12), Math.Round(Math.Atan(0.5), 12));
        P(Math.Max(1, 2), Math.Min(-1.5, 2), Math.Max(double.NaN, 1), Math.Clamp(5, 1, 3), Math.Clamp(-0.5, 0.0, 1.0));
        P(Math.DivRem(17, 5, out int r), r, Math.DivRem(-17, 5).Remainder, Math.BigMul(int.MaxValue, 2), Math.CopySign(3, -0.0));
        P(Math.IEEERemainder(5, 3), Math.Cbrt(27), Math.ScaleB(1.5, 4), Math.ILogB(1000), Math.BitIncrement(1.0) > 1);
        MathEdges();
        X("abs", () => Math.Abs(int.MinValue));
        X("clamp", () => Math.Clamp(1, 3, 2));
        P(MathF.Sqrt(2), MathF.Floor(-1.5f), MathF.Round(2.5f), MathF.Pow(2, 3), MathF.Abs(-1f));
        P(BitOperations.LeadingZeroCount(1u), BitOperations.TrailingZeroCount(8), BitOperations.PopCount(0xFFu), BitOperations.Log2(1000u), BitOperations.RotateLeft(0x80000001u, 1));
        P(BitOperations.IsPow2(64), BitOperations.RoundUpToPowerOf2(100u), BitOperations.LeadingZeroCount(0UL), BitOperations.TrailingZeroCount(0), BitOperations.PopCount(ulong.MaxValue));
        var q = new Random(42);
        P(q.Next(), q.Next(100), q.Next(-5, 5), q.NextDouble(), q.NextInt64());
        P(q.NextInt64(1000), q.NextSingle(), q.Next(1), q.NextInt64(-10, 10), q.Next(int.MinValue, int.MaxValue));
        var bytes = new byte[8];
        q.NextBytes(bytes);
        P("bytes", Hex(bytes));
        int[] deck = { 1, 2, 3, 4, 5, 6 };
        q.Shuffle(deck);
        P("shuffle", deck);
        P("items", q.GetItems(new[] { 'a', 'b', 'c' }, 6));
        X("next", () => new Random(1).Next(-1));
        int inside = 0;
        for (int i = 0; i < 1000; i++)
            if (Random.Shared.Next(10, 20) is >= 10 and < 20)
                inside++;
        P("shared", inside);
        P(int.Max(3, 4), int.Clamp(9, 1, 5), double.IsNaN(double.NaN), int.PopCount(255), HashCode.Combine(1, 2) == HashCode.Combine(1, 2));
    }

    // The bits: -0.0 is not 0.0, and one step of the last place shows. Where
    // .NET's own last bits depend on its C library the value is rounded.
    private static void Bits(string name, params double[] v)
    {
        P(name, string.Join(" ", v.Select(x => double.IsNaN(x) ? "NaN" : BitConverter.DoubleToInt64Bits(x).ToString("X"))));
    }

    private static void MathEdges()
    {
        const double inf = double.PositiveInfinity, nan = double.NaN, max = double.MaxValue, eps = double.Epsilon;
        const double normal = 2.2250738585072014E-308;
        double[] m = { 0, -0.0, 1, -1, 2, inf, -inf, nan };
        foreach (double x in m)
        {
            Bits("max magnitude " + x, m.Select(y => Math.MaxMagnitude(x, y)).ToArray());
            Bits("min magnitude " + x, m.Select(y => Math.MinMagnitude(x, y)).ToArray());
        }
        double[] ends = { 0, -0.0, eps, -eps, normal, -normal, 1, -1, max, -max, inf, -inf, nan };
        Bits("increment", ends.Select(Math.BitIncrement).ToArray());
        Bits("decrement", ends.Select(Math.BitDecrement).ToArray());
        // halves: to the even quotient
        foreach (double y in new[] { 2, -2, 1, 3, inf, 0, nan, eps })
            Bits("remainder " + y, new[] { 1, -1, 3, -3, 5, -5, 7, 0.5, 1.5, 2.5, -2.5, 0, -0.0, max, inf, nan }.Select(x => Math.IEEERemainder(x, y)).ToArray());
        // three whose result below the normal range must be rounded once
        double[] scaled = { 1, -1.5, 0, -0.0, eps, -max, normal, inf, -inf, nan, BitConverter.Int64BitsToDouble(0x3B76000000000000),
            BitConverter.Int64BitsToDouble(0x3C823810C09A7C98), BitConverter.Int64BitsToDouble(0x79D79BE000000000) };
        foreach (int n in new[] { 0, 1, -1, 1000, 1001, 1023, 1024, 2046, 2098, 2099, 4000, int.MaxValue,
            -1000, -1002, -1004, -1022, -1023, -1074, -1075, -1076, -2001, -2098, -2099, -4000, int.MinValue })
            Bits("scale " + n, scaled.Select(x => Math.ScaleB(x, n)).ToArray());
        double[] axes = { 0, -0.0, 1, -1, inf, -inf, nan };
        foreach (double y in axes)
            Bits("atan2 " + y, axes.Select(x => Math.Atan2(y, x)).ToArray());
        foreach (double y in new[] { 2.0, -2.0 })
            P(Math.Round(Math.Atan2(y, 3), 12), Math.Round(Math.Atan2(y, -3), 12), Math.Round(Math.Atan2(y, 0.1), 12), Math.Round(Math.Atan2(y, -0.1), 12));
        double over = Math.BitIncrement(1), under = Math.BitDecrement(1);
        Bits("asin", Math.Asin(1), Math.Asin(-1), Math.Asin(0), Math.Asin(-0.0), Math.Asin(over), Math.Asin(-over), Math.Asin(nan), Math.Asin(inf));
        Bits("acos", Math.Acos(1), Math.Acos(-1), Math.Acos(0), Math.Acos(-0.0), Math.Acos(over), Math.Acos(-over), Math.Acos(nan), Math.Acos(inf));
        P(Math.Round(Math.Asin(under), 12), Math.Round(Math.Asin(-under), 12), Math.Round(Math.Acos(under) * 1e8, 6), Math.Round(Math.Acos(-under), 12));
        Bits("atanh", Math.Atanh(1), Math.Atanh(-1), Math.Atanh(0), Math.Atanh(-0.0), Math.Atanh(over), Math.Atanh(-over), Math.Atanh(nan));
        P(Math.Round(Math.Atanh(under), 10), Math.Round(Math.Atanh(-under), 10), Math.Round(Math.Atanh(0.5), 12), Math.Round(Math.Atanh(-0.5), 12));
        // log2 next to 1, in units of 2^-53
        P(Math.Round(Math.ScaleB(Math.Log2(under), 53), 10), Math.Round(Math.ScaleB(Math.Log2(over), 53), 10), Math.Log2(eps), Math.Log2(0), Math.Log2(-1));
    }

    // ---- 19: TimeSpan, DateTime

    private static void Times()
    {
        var t = new TimeSpan(1, 2, 3, 4, 5);
        P(t, t.Days, t.Hours, t.Milliseconds, t.TotalMinutes);
        P(TimeSpan.FromSeconds(90), TimeSpan.FromMilliseconds(1.5), -t, t.Add(TimeSpan.FromDays(1)), t.Duration());
        P(t.ToString("g"), t.ToString("G"), t.ToString(@"hh\:mm"), t.ToString("c"), t.ToString(@"d\.hh\:mm\:ss\.fff"));
        P(TimeSpan.Zero, TimeSpan.MaxValue, TimeSpan.MinValue, t * 2, t / 4);
        P(TimeSpan.Parse("1:02:03"), TimeSpan.Parse("-1.02:03:04.5"), TimeSpan.Parse("5"), TimeSpan.TryParse("25:00:00", out _), TimeSpan.TryParse("x", out _));
        P(t > TimeSpan.Zero, t.CompareTo(TimeSpan.MaxValue), t == new TimeSpan(t.Ticks), t.Equals((object)t), t.TotalDays);
        X("parse", () => TimeSpan.Parse("1:2:3:4:5:6"));
        X("overflow", () => TimeSpan.MaxValue + TimeSpan.FromTicks(1));
        var d = new DateTime(2024, 2, 29, 13, 5, 9, 78, DateTimeKind.Utc);
        P(d, d.DayOfWeek, d.DayOfYear, d.Ticks, d.Kind);
        foreach (string f in new[] { "d", "D", "f", "F", "g", "G", "M", "O", "R", "s", "t", "T", "u", "Y", "yyyy-MM-dd HH:mm:ss.fff", "ddd d MMM yy h:m:s tt", "dddd, dd MMMM yyyy", "%d", "'on' yyyy/MM/dd", "HH:mm:ss.FFF", "hh tt" })
            P(f, d.ToString(f, CultureInfo.InvariantCulture));
        X("format", () => d.ToString("q"));
        P(d.AddDays(1), d.AddMonths(12), d.AddYears(-1), d.AddHours(-14), d.AddMinutes(1.5));
        P(new DateTime(2023, 1, 31).AddMonths(1), new DateTime(2024, 3, 1) - new DateTime(2024, 2, 1), d.Date, d.TimeOfDay, d.AddMilliseconds(1.5).Ticks - d.Ticks);
        P(DateTime.IsLeapYear(1900), DateTime.IsLeapYear(2000), DateTime.DaysInMonth(2023, 2), DateTime.MinValue, DateTime.MaxValue);
        foreach (string s in new[] { "2024-02-29", "2024-02-29T13:05:09", "2024-02-29 13:05", "02/29/2024", "29 Feb 2024", "February 29, 2024", "2024-02-30", "x", "", "2/3/2024 1:05 PM" })
            P(s, DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime p), p.ToString("s"), p.Kind);
        P(DateTime.ParseExact("20240229-1305", "yyyyMMdd-HHmm", CultureInfo.InvariantCulture), DateTime.TryParseExact("24/2", "yy/M", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime q), q, DateTime.UnixEpoch, d > DateTime.UnixEpoch);
        X("bad", () => new DateTime(2023, 2, 29));
        X("bad parse", () => DateTime.Parse("nothing"));
        P(DateTime.Compare(d, d.AddTicks(1)), d.Equals(d), DateTime.SpecifyKind(d, DateTimeKind.Local).Kind, DateTime.UtcNow > d, (DateTime.UtcNow - DateTime.UtcNow).TotalSeconds < 5);
        P(d.Year, d.Month, d.Day, d.Millisecond, $"{d:yyyy}/{t:hh}");
    }

    // ---- 20, 21: LINQ

    private sealed record Person(string Name, int Age, string City);

    private static readonly Person[] People =
    {
        new("Ann", 30, "Rome"), new("Bob", 25, "Oslo"), new("Cid", 30, "Oslo"), new("Dan", 41, "Rome"), new("Eve", 25, "Bern"),
    };

    private static void Linq1()
    {
        int[] a = { 5, 3, 8, 1, 9, 2, 8 };
        P("where", a.Where(x => x > 2));
        P("where i", a.Where((x, i) => i % 2 == 0));
        P("select", a.Select(x => x * 2).Select((x, i) => x + i));
        P("many", People.SelectMany(p => p.Name.Take(2)));
        P("many 2", new[] { 1, 2 }.SelectMany(x => new[] { 10, 20 }, (x, y) => x * y));
        P(a.Sum(), a.Average(), a.Min(), a.Max(), a.Count());
        P(a.Count(x => x == 8), a.Any(), a.Any(x => x > 100), a.All(x => x > 0), a.LongCount());
        P(a.First(), a.First(x => x > 5), a.Last(), a.Last(x => x < 5), a.ElementAt(2));
        P(a.FirstOrDefault(x => x > 50), a.LastOrDefault(x => x > 50, -1), a.ElementAtOrDefault(99), a.ElementAt(^1), a.Contains(9));
        P("order", a.OrderBy(x => x), a.OrderByDescending(x => x), a.Order());
        P("then", People.OrderBy(p => p.Age).ThenByDescending(p => p.Name).Select(p => p.Name), People.OrderByDescending(p => p.City).ThenBy(p => p.Age).Select(p => p.Name), a.OrderDescending());
        P("take", a.Take(2), a.Skip(5), a.TakeWhile(x => x > 2));
        P("take 2", a.SkipWhile(x => x > 2), a.TakeLast(2), a.SkipLast(5));
        P("take 3", a.Take(1..3), a.Take(^2..), a.Reverse());
        P("sets", a.Distinct(), a.Union(new[] { 1, 100 }), a.Intersect(new[] { 8, 1, 77 }));
        P("sets 2", a.Except(new[] { 8, 1 }), a.Concat(new[] { 0 }), a.Append(7).Prepend(6));
        P("by", People.DistinctBy(p => p.City).Select(p => p.Name), People.MinBy(p => p.Age), People.MaxBy(p => p.Age)!.Name);
        P("zip", a.Zip("abc"), a.Zip("xyz", (n, c) => c + n.ToString()), a.Zip("ab", new[] { 1.5, 2.5 }));
        P("chunk", a.Chunk(3), Enumerable.Range(3, 4), Enumerable.Repeat("r", 2));
        P("aggregate", a.Aggregate((x, y) => x - y), a.Aggregate(100, (x, y) => x - y), a.Aggregate("", (s, y) => s + y, s => s.Length));
        P("array", a.ToArray().Length, a.ToList().Count, a.ToHashSet().Count);
        P("empty", Enumerable.Empty<int>(), Enumerable.Empty<int>().DefaultIfEmpty(3), Enumerable.Empty<int>().Sum());
        X("first", () => new int[0].First());
        X("single", () => a.Single());
        X("max", () => new int[0].Max());
        X("average", () => new int[0].Average());
        P(new[] { 4 }.Single(), a.SingleOrDefault(x => x == 5), new int?[] { 1, null, 3 }.Sum(), new int?[] { null }.Max(), new double[] { 1, 2 }.Average());
    }

    private static IEnumerable<int> Noisy(List<string> log)
    {
        for (int i = 0; i < 4; i++)
        {
            log.Add("make " + i);
            yield return i;
        }
        log.Add("end");
    }

    private static void Linq2()
    {
        foreach (var g in People.GroupBy(p => p.Age))
            P(g.Key, g.Count(), g.Select(p => p.Name));
        P("group", People.GroupBy(p => p.City, p => p.Age, (c, ages) => c + ages.Sum()));
        P("join", People.Join(new[] { ("Rome", "IT"), ("Oslo", "NO") }, p => p.City, c => c.Item1, (p, c) => p.Name + c.Item2));
        P("group join", new[] { "Rome", "Paris" }.GroupJoin(People, c => c, p => p.City, (c, ps) => c + ps.Count()));
        P("query", from p in People where p.Age < 40 orderby p.City, p.Name select p.City + p.Name);
        P("query 2", from p in People group p by p.City into g orderby g.Key let many = g.Count() where many > 1 select g.Key + many);
        P("query 3", from x in new[] { 1, 2, 3 } from y in new[] { 4, 5 } where (x + y) % 2 == 0 select x * y);
        P("query 4", from p in People join q in People on p.Age equals q.Age where p.Name != q.Name select p.Name + q.Name);
        Dictionary<string, int> d = People.ToDictionary(p => p.Name, p => p.Age);
        P("dictionary", d["Cid"], d.Count, d.Where(k => k.Value == 25).Select(k => k.Key));
        X("dictionary twice", () => People.ToDictionary(p => p.Age));
        ILookup<string, Person> l = People.ToLookup(p => p.City);
        P("lookup", l["Oslo"].Select(p => p.Name), l["Nowhere"].Count(), l.Count);
        var log = new List<string>();
        IEnumerable<int> lazy = Noisy(log).Where(x => { log.Add("test " + x); return x % 2 == 1; }).Select(x => x * 10);
        P("lazy", log.Count);
        P("lazy first", lazy.First(), log);
        log.Clear();
        P("lazy all", lazy.ToList(), log.Count);
        P("equal", new[] { 1, 2 }.SequenceEqual(new List<int> { 1, 2 }), new[] { 1, 2 }.SequenceEqual(new[] { 1, 3 }), new[] { "a" }.SequenceEqual(new[] { "A" }, StringComparer.OrdinalIgnoreCase));
        P("cast", new ArrayList2().Cast<int>(), new object[] { 1, "a", 2L, 3 }.OfType<int>(), new object[] { 1, "a" }.OfType<string>());
        X("bad cast", () => new object[] { "a" }.Cast<int>().First());
        P("words", "the cat and the dog and the end".Split(' ').GroupBy(w => w).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key + "=" + g.Count()));
        P("index", new[] { "a", "b" }.Index(), new[] { "x", "yy", "z" }.CountBy(s => s.Length), new[] { 1, 2, 3 }.TryGetNonEnumeratedCount(out int n), n);
        P("strings", new[] { "b", "C", "a" }.OrderBy(s => s, StringComparer.OrdinalIgnoreCase), new[] { "b", "a" }.Max(), new[] { "bb", "a" }.Min(s => s.Length));
        M("null", () => ((int[])null!).Where(x => true));
    }

    private sealed class ArrayList2 : IEnumerable
    {
        public IEnumerator GetEnumerator()
        {
            yield return 4;
            yield return 5;
        }
    }

    // ---- 22: the small types

    private struct Pair
    {
        public string A;
        public int B;
    }

    private static string Join(params ReadOnlySpan<string> s)
    {
        string r = "";
        foreach (string x in s)
            r += x + ";";
        return r;
    }

    private static void Small()
    {
        P(Tuple.Create(1, "a"), Tuple.Create(1, "a").Equals(Tuple.Create(1, "a")), Tuple.Create(3).Item1, ((IStructuralComparable)Tuple.Create(1, 2)).CompareTo(Tuple.Create(1, 3), Comparer<object>.Default), new Tuple<int, string, double>(1, "b", 2.5));
        int made = 0;
        var lazy = new Lazy<string>(() => { made++; return "v" + made; });
        P(lazy.IsValueCreated, lazy.Value, lazy.Value, lazy.IsValueCreated, made);
        var broken = new Lazy<int>(() => throw new FormatException("no"));
        X("lazy 1", () => broken.Value);
        X("lazy 2", () => broken.Value);
        Index i = ^2;
        Range r = 1..^1;
        P(i, r, i.GetOffset(10), r.GetOffsetAndLength(10), new[] { 1, 2, 3, 4 }[r]);
        X("range", () => new[] { 1 }[(2..3)]);
        FormattableString f = $"a{1:D2}b{"x"}";
        P(f.Format, f.ArgumentCount, f.GetArgument(0), f.ToString(), FormattableString.Invariant($"{2.5}"));
        string[] names = { "d", "b", "c" };
        Span<string> s = names;
        s.Sort();
        P("span", names, s.IndexOf("c"), s[1..].Length);
        s.Reverse();
        s[0] = "zz";
        P("span 2", names, s.ToArray(), s.Contains("b"));
        var pairs = new Pair[3];
        Span<Pair> ps = pairs;
        ps.Fill(new Pair { A = "q", B = 4 });
        ps[1].A = "w";
        P("span 3", pairs[0].A + pairs[1].A + pairs[2].B, ps.Slice(1, 1)[0].A, Join("a", "b") + Join());
        P("span 4", "a,b,c".AsSpan().IndexOf(','), " xy ".AsSpan().Trim().ToString(), "abc".AsSpan().SequenceEqual("abc"));
        P("span 5", MemoryExtensions.StartsWith("hello".AsSpan(), "he"), "hello".AsSpan().LastIndexOf('l'), "hello".AsSpan().EndsWith("lo"));
        Span<int> nums = stackalloc int[] { 5, 1, 4 };
        nums.Sort();
        P("span 6", nums.ToArray(), nums.BinarySearch(4), nums.IndexOfAny(9, 5));
        int? none = null;
        P(none.HasValue, none.GetValueOrDefault(4), Nullable.Compare<int>(1, null), Nullable.Equals<int>(null, null), none ?? 7);
        P(Environment.ProcessorCount > 0, Environment.NewLine.EndsWith('\n'), Environment.GetEnvironmentVariable("NOT_THERE_M12"), Environment.TickCount64 > 0, Environment.CurrentDirectory.Length > 0);
        Environment.SetEnvironmentVariable("M12_BCL", "yes");
        P("environment", Environment.GetEnvironmentVariable("M12_BCL"), Environment.ExpandEnvironmentVariables("a%M12_BCL%b%NOT_THERE_M12%"), Environment.GetEnvironmentVariables().Contains("M12_BCL"));
        Environment.SetEnvironmentVariable("M12_BCL", null);
        P("environment 2", Environment.GetEnvironmentVariable("M12_BCL"), Environment.GetEnvironmentVariables().Contains("M12_BCL"), Environment.GetCommandLineArgs().Length > 0);
        var w = System.Diagnostics.Stopwatch.StartNew();
        System.Threading.Thread.Sleep(20);
        w.Stop();
        P("watch", w.ElapsedMilliseconds >= 15 && w.ElapsedMilliseconds < 5000, w.IsRunning, w.Elapsed.Ticks > 0);
        P("record", People[0], People[0] == new Person("Ann", 30, "Rome"), People[0] with { Age = 31 });
        var (name, age, _) = People[1];
        P(name, age, new Version(1, 2, 3), new Version("1.10") > new Version(1, 9), Version.Parse("4.5.6.7").Revision);
        P("guid", new Guid("00112233-4455-6677-8899-aabbccddeeff"), Guid.Empty, Guid.NewGuid() == Guid.NewGuid());
        P("guid 2", Guid.Parse("{00112233-4455-6677-8899-AABBCCDDEEFF}").ToString("N"), Hex(new Guid("00112233-4455-6677-8899-aabbccddeeff").ToByteArray()), Guid.TryParse("zz", out _));
    }
}
