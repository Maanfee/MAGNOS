using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace M12.TestLibB
{
    public class Counted
    {
        private static int s_count = 40;
        public readonly int Number = ++s_count;
    }

    public class Bag<T>
    {
        protected readonly List<T> Items = new List<T>();
        public int Count { get { return Items.Count; } }
        public virtual void Add(T item) { Items.Add(item); }
        public override string ToString() { return string.Join(" ", Items); }

        public struct Slot
        {
            public T Value;
            public int Index;
        }

        public Slot At(int i) { return new Slot { Value = Items[i], Index = i }; }
    }

    public readonly struct Celsius : IEquatable<Celsius>
    {
        public readonly double Degrees;
        public Celsius(double degrees) { Degrees = degrees; }
        public bool Equals(Celsius other) { return Degrees == other.Degrees; }
        public static Celsius operator +(Celsius a, Celsius b) { return new Celsius(a.Degrees + b.Degrees); }
        public override string ToString() { return Degrees + " C"; }
    }

    [Flags]
    public enum Sides { None = 0, Left = 1, Right = 2, Both = 3 }

    internal static class Helper
    {
        internal static string Who() { return "B"; }
    }

    public static class BagInfo
    {
        public const string Name = "bag";
        public static readonly DateTime Made = new DateTime(2026, 12, 21);
        public static string Who() { return Helper.Who(); }
        public static Task<int> Twice(int x) { return Task.FromResult(2 * x); }
        public static T Largest<T>(IEnumerable<T> items) where T : IComparable<T>
        {
            bool any = false;
            T best = default!;
            foreach (T x in items)
                if (!any || x.CompareTo(best) > 0)
                {
                    best = x;
                    any = true;
                }
            return best;
        }
    }
}
