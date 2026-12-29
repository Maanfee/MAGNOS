using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using M12.TestLibB;

namespace M12.TestLibA;

public interface IShape
{
    double Area { get; }
    string Name => "shape";
}

public abstract class Shape : Counted, IShape
{
    public abstract double Area { get; }
    public virtual string Describe() { return GetType().Name + " " + Area; }
}

public sealed class Square : Shape
{
    public double Side;
    public Square(double side) { Side = side; }
    public override double Area { get { return Side * Side; } }
}

/// <summary>Generic over a type of any assembly, its base in another one.</summary>
public class Sorted<T> : Bag<T> where T : IComparable<T>
{
    public static int Made;

    public Sorted() { Made++; }

    public override void Add(T item)
    {
        int i = 0;
        while (i < Items.Count && Items[i].CompareTo(item) <= 0)
            i++;
        Items.Insert(i, item);
    }

    public TOut[] Map<TOut>(Func<T, TOut> f) { return Items.Select(f).ToArray(); }

    public IEnumerable<T> Backwards()
    {
        for (int i = Items.Count - 1; i >= 0; i--)
            yield return Items[i];
    }
}

public class ShapeException : Exception
{
    public int Code { get; }
    public ShapeException(int code) : base("shape " + code) { Code = code; }
}

// the same names as in M12.TestLibB and in the unit
internal static class Helper
{
    internal static string Who() { return "A"; }
}

public static class Shapes
{
    private static readonly string s_ready = "ready " + Helper.Who();
    private static readonly int[] s_table = { 3, 1, 4, 1, 5, 9, 2, 6, 5, 3, 5, 8, 9, 7, 9, 3 };

    public static event Action<string>? Told;
    public static string Ready { get { return s_ready + BagInfo.Who(); } }
    public static int Table(int i) { return s_table[i]; }
    public static double Sum(params IShape[] shapes) { return shapes.Sum(s => s.Area); }

    public static string Tell(string text)
    {
        Told?.Invoke(text);
        return text switch { "a" => "one", "b" => "two", "cc" => "three", _ => $"other {text,4}|" };
    }

    public static int Fail(int code)
    {
        try
        {
            if (code > 0)
                throw new ShapeException(code);
            return Volume(code);
        }
        catch (ShapeException e) when (e.Code == 7)
        {
            return 700;
        }
        finally
        {
            Tell("finally " + code);
        }
    }

    public static async Task<int> Later(int x)
    {
        await Task.Yield();
        return x + (await BagInfo.Twice(x));
    }

    public static Celsius Warm(Celsius c, int by) { return new Celsius(c.Degrees + by); }
    private static int Volume(int code) { return -code; }
}
