// The base class library (C# roadmap phase 4.1, lib/M12.CoreLib/Bcl)
// against .NET's.
//
// Each group writes what it saw, a line at a time; the lines .NET writes are in
// BclExpected.cs, generated on the host CLR (the oracle):
//   dotnet run --project compiler/Tools/TableGen -- BclTest compiler/CompilerTests.Host/BclExpected.cs
// On the host the suite proves the file is up to date, in Magnos that the
// library does the same. A new check is a new line: regenerate the file and
// read the difference. Nothing here may depend on what .NET leaves open (hash
// codes, addresses, times).

using System.Collections;
using System.Collections.Generic;

namespace M12.CompilerTests;

public static partial class BclTest
{
    private const string Suite = "BclTest";

    private static string[] _lines = new string[64];
    private static int _count;

    /// <summary>One line of the group's log.</summary>
    private static void L(string s)
    {
        s = s.Replace("\r\n", "|").Replace('\n', '|');      // one line each
        if (_count == _lines.Length)
        {
            var n = new string[_count * 2];
            for (int i = 0; i < _count; i++)
                n[i] = _lines[i];
            _lines = n;
        }
        _lines[_count] = s;
        _count = _count + 1;
    }

    /// <summary>A value as text: a collection's items in brackets.</summary>
    private static string T(object? o)
    {
        if (o == null)
            return "null";
        if (o is string s)
            return s;
        if (o is IEnumerable e)
        {
            string r = "[";
            bool more = false;
            foreach (object? x in e)
            {
                r = r + (more ? "," : "") + T(x);
                more = true;
            }
            return r + "]";
        }
        return o.ToString() ?? "null";
    }

    private static void P(string name, object? o)
    {
        L(name + "=" + T(o));
    }

    private static void P(object? a, object? b, object? c)
    {
        L(T(a) + " " + T(b) + " " + T(c));
    }

    private static void P(object? a, object? b, object? c, object? d)
    {
        L(T(a) + " " + T(b) + " " + T(c) + " " + T(d));
    }

    private static void P(object? a, object? b, object? c, object? d, object? e)
    {
        L(T(a) + " " + T(b) + " " + T(c) + " " + T(d) + " " + T(e));
    }

    /// <summary>The value, or the exception's type.</summary>
    private static void X(string name, Func<object?> f)
    {
        string s;
        try
        {
            s = T(f());
        }
        catch (Exception e)
        {
            s = e.GetType().Name;
        }
        L(name + "=" + s);
    }

    /// <summary>The value, or the exception's type and message.</summary>
    private static void M(string name, Func<object?> f)
    {
        string s;
        try
        {
            s = T(f());
        }
        catch (Exception e)
        {
            s = e.GetType().Name + ": " + e.Message;
        }
        L(name + "=" + s);
    }

    /// <summary>Everything group g writes, its lines joined.</summary>
    public static string Log(int g)
    {
        _count = 0;
        try
        {
            Group(g);
        }
        catch (Exception e)
        {
            L("the group ended with " + e.GetType().Name + ": " + e.Message);
        }
        string all = "";
        for (int i = 0; i < _count; i++)
            all = all + _lines[i] + "\n";
        return all;
    }

    public static int Run()
    {
        int before = CT.Failures;
        CT.Note("BclTest groups:");
        for (int g = 0; g < Groups; g++)
        {
            CT.Note(" " + g);
            Log(g);
            string want = BclExpected.Of(g);
            int at = 0;
            int shown = 0;
            for (int i = 0; i < _count || at < want.Length; i++)
            {
                int end = at;
                while (end < want.Length && want[end] != '\n')
                    end++;
                string w = at < want.Length ? Piece(want, at, end) : "(no more lines)";
                at = end + 1;
                if (!CT.SameText(Suite, g * 1000 + i, w, i < _count ? _lines[i] : "(no more lines)"))
                    shown++;
                if (shown == 12)
                    break;
            }
        }
        CT.Note("\n");
        return CT.Failures == before ? 1 : 0;
    }

    private static string Piece(string s, int from, int to)
    {
        var c = new char[to - from];
        for (int i = 0; i < c.Length; i++)
            c[i] = s[from + i];
        return new string(c);
    }
}
