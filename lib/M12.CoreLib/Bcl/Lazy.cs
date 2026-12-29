// System.Lazy<T>, System.Progress-free small types: Index, Range, Nullable's
// static members, RuntimeHelpers.GetSubArray.

namespace M12.CoreLib.Bcl
{
    using System.Collections.Generic;
    using System.Threading;

    public class Lazy<T>
    {
        private Func<T>? factory;
        private readonly bool locked;
        private volatile bool made;
        private T value = default!;
        private Exception? error;
        private readonly object gate = new object();

        public Lazy() : this(true) { }
        public Lazy(bool isThreadSafe)
        {
            factory = Create;
            locked = isThreadSafe;
        }

        private static T Create() { return Activator.CreateInstance<T>(); }

        public Lazy(T value)
        {
            this.value = value;
            made = true;
        }

        public Lazy(Func<T> valueFactory) : this(valueFactory, true) { }

        public Lazy(Func<T> valueFactory, bool isThreadSafe)
        {
            if (valueFactory == null)
                throw new ArgumentNullException("valueFactory");
            factory = valueFactory;
            locked = isThreadSafe;
        }

        public bool IsValueCreated { get { return made; } }

        public T Value
        {
            get
            {
                if (made)
                    return value;
                if (!locked)
                    return Make();
                lock (gate)
                    return made ? value : Make();
            }
        }

        // the factory runs once: what it throws is thrown to every later reader
        private T Make()
        {
            if (error != null)
                throw error;
            Func<T>? f = factory;
            if (f == null)
                throw new InvalidOperationException("ValueFactory attempted to access the Value property of this instance.");
            factory = null;
            try
            {
                value = f();
            }
            catch (Exception e)
            {
                error = e;
                throw;
            }
            made = true;
            return value;
        }

        public override string? ToString() { return made ? value!.ToString() : "Value is not created."; }
    }

    public readonly struct Index : IEquatable<Index>
    {
        private readonly int at;            // ~n: n from the end

        public Index(int value, bool fromEnd = false)
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException("value", "Non-negative number required.");
            at = fromEnd ? ~value : value;
        }

        public static Index Start { get { return new Index(0); } }
        public static Index End { get { return new Index(0, true); } }
        public static Index FromStart(int value) { return new Index(value); }
        public static Index FromEnd(int value) { return new Index(value, true); }
        public int Value { get { return at < 0 ? ~at : at; } }
        public bool IsFromEnd { get { return at < 0; } }
        public int GetOffset(int length) { return at < 0 ? at + length + 1 : at; }
        public bool Equals(Index other) { return at == other.at; }
        public override bool Equals(object? value) { return value is Index i && i.at == at; }
        public override int GetHashCode() { return at; }
        public static implicit operator Index(int value) { return new Index(value); }
        public override string ToString() { return at < 0 ? "^" + (~at).ToString() : at.ToString(); }
    }

    public readonly struct Range : IEquatable<Range>
    {
        public Index Start { get; }
        public Index End { get; }

        public Range(Index start, Index end)
        {
            Start = start;
            End = end;
        }

        public static Range StartAt(Index start) { return new Range(start, Index.End); }
        public static Range EndAt(Index end) { return new Range(Index.Start, end); }
        public static Range All { get { return new Range(Index.Start, Index.End); } }

        public (int Offset, int Length) GetOffsetAndLength(int length)
        {
            int a = Start.GetOffset(length);
            int b = End.GetOffset(length);
            if ((uint)b > (uint)length || (uint)a > (uint)b)
                throw new ArgumentOutOfRangeException("length");
            return (a, b - a);
        }

        public bool Equals(Range other) { return other.Start.Equals(Start) && other.End.Equals(End); }
        public override bool Equals(object? value) { return value is Range r && Equals(r); }
        public override int GetHashCode() { return HashCode.Combine(Start.GetHashCode(), End.GetHashCode()); }
        public override string ToString() { return Start.ToString() + ".." + End.ToString(); }
    }

    public static class CorlibNullable
    {
        public static int Compare<T>(T? n1, T? n2) where T : struct { return ByType.Compare_Nullable<T>(n1, n2); }
        public static bool Equals<T>(T? n1, T? n2) where T : struct { return ByType.Equal_Nullable<T>(n1, n2); }
    }

    public static class CorlibGC
    {
        public static void Collect() { M12.Runtime.Gc.Collect(); }
        public static void Collect(int generation)
        {
            if (generation < 0)
                throw new ArgumentOutOfRangeException("generation", "Value must be positive.");
            M12.Runtime.Gc.Collect();
        }
        /// <summary>The bytes of the heap in use.</summary>
        public static long GetTotalMemory(bool forceFullCollection)
        {
            if (forceFullCollection)
                M12.Runtime.Gc.Collect();
            return M12.Runtime.Gc.HeapUsed();
        }
        // no finalizer ever runs (docs/CSharpCompatibility.md), so none is pending
        public static void WaitForPendingFinalizers() { }
        public static void SuppressFinalize(object obj)
        {
            if (obj == null)
                throw new ArgumentNullException("obj");
        }
        public static void KeepAlive(object? obj) { }
        public static int MaxGeneration { get { return 0; } }
    }
}

namespace M12.CoreLib.Bcl.Runtime.CompilerServices
{
    public static unsafe class CorlibRuntimeHelpers
    {
        /// <summary>A constant's data as a span (`ReadOnlySpan&lt;int&gt; s = [1, 2, 3]`): the
        /// handle is the data's address, its byte count is before it
        /// (StaticDataGenerator.FieldData).</summary>
        public static System.ReadOnlySpan<T> CreateSpan<T>(System.RuntimeFieldHandle fldHandle)
        {
#pragma warning disable CS8500 // the handle is a plain address on Magnos
            long data = *(long*)&fldHandle;
            return new System.ReadOnlySpan<T>((void*)data, (int)(((long*)data)[-1] / sizeof(T)));
#pragma warning restore CS8500
        }

        public static T[] GetSubArray<T>(T[] array, Range range)
        {
            if (array == null)
                throw new ArgumentNullException("array");
            (int from, int n) = range.GetOffsetAndLength(array.Length);
            T[] r = new T[n];
            Array.Copy(array, from, r, 0, n);
            return r;
        }

        public static int GetHashCode(object? o) { return RawObject.IdentityHash(o); }
        public new static bool Equals(object? o1, object? o2) { return o1 == o2 || o1 != null && o2 != null && o1.Equals(o2) && o1 is ValueType; }

        // a program's stack grows on demand to its limit: overflow is a fault there
        public static void EnsureSufficientExecutionStack() { }
        public static bool TryEnsureSufficientExecutionStack() { return true; }
    }
}
