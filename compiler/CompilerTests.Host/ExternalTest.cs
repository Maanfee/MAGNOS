// Types of other assemblies (C# roadmap 4.2): M12.TestLibA, which itself
// references M12.TestLibB (.NET Standard). Group 27 of BclTest.

using System.Collections.Generic;
using System.Linq;
using M12.TestLibA;
using M12.TestLibB;

namespace M12.CompilerTests;

internal static class Helper
{
    internal static string Who() { return "unit"; }
}

public static partial class BclTest
{
    private sealed class Round : Shape
    {
        private readonly double _r;
        public Round(double r) { _r = r; }
        public override double Area { get { return _r * _r * 3; } }
        public override string Describe() { return "round, " + base.Describe(); }
    }

    private static void External()
    {
        P(Helper.Who(), Shapes.Ready, BagInfo.Who(), BagInfo.Name, BagInfo.Made);
        var q = new Square(3);
        Shape r = new Round(2);
        P(q.Describe(), r.Describe(), Shapes.Sum(q, r), ((IShape)r).Name, r.Number - q.Number);
        P(r is IShape, (object)q is Counted, q.GetType(), typeof(Sorted<int>).Name, q.GetType().BaseType);
        var s = new Sorted<int>();
        var t = new Sorted<string>();
        foreach (int x in new[] { 5, 1, 4 })
            s.Add(x);
        Bag<string> tb = t;
        tb.Add("pear");
        tb.Add("fig");
        P(s, t, s.Map(x => x * 1.5), s.Backwards(), Sorted<int>.Made + Sorted<string>.Made * 10);
        P(s.At(1).Value, t.At(1).Index, BagInfo.Largest(new[] { 2, 9, 4 }), BagInfo.Largest(new[] { "b", "a" }), s.Count);
        P(new Celsius(20) + new Celsius(1.5), Shapes.Warm(new Celsius(1), 2), new Celsius(3).Equals(new Celsius(3)), Sides.Left | Sides.Right, (Sides)5);
        var said = new List<string>();
        Shapes.Told += said.Add;
        P(Shapes.Tell("a"), Shapes.Tell("cc"), Shapes.Tell("z"), Shapes.Fail(0), Shapes.Fail(7));
        try
        {
            Shapes.Fail(3);
        }
        catch (ShapeException e)
        {
            P(e.Message, e.Code, e.GetType().FullName);
        }
        P("said", said);
        P("later", Shapes.Later(5).Result, Shapes.Table(5), Enumerable.Range(0, 16).Sum(Shapes.Table));
    }
}
