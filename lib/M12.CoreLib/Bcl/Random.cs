// System.Random. A seeded one gives .NET's numbers (Knuth's subtractive
// generator, .NET's documented behaviour for `new Random(seed)`).

namespace M12.CoreLib.Bcl;

using System.Collections.Generic;

public class Random
{
    private readonly int[] state = new int[56];
    private int next;
    private int nextp = 21;

    private static int made;
    private static Random? shared;

    public static Random Shared { get { return shared ??= new SharedRandom(); } }

    public Random() : this(FreshSeed()) { }

    private static int FreshSeed()
    {
        long x = System.Diagnostics.Stopwatch.GetTimestamp() + System.Threading.Interlocked.Increment(ref made) * -0x61C8864680B583EBL;
        x = (x ^ (long)((ulong)x >> 30)) * -0x40A7B892E31B1A47L;
        x = (x ^ (long)((ulong)x >> 27)) * -0x6B2FB644ECCEEE15L;
        return (int)(x ^ (long)((ulong)x >> 31));
    }

    public Random(int Seed)
    {
        int mj = 161803398 - (Seed == int.MinValue ? int.MaxValue : Math.Abs(Seed));
        state[55] = mj;
        int mk = 1;
        int ii = 0;
        for (int i = 1; i < 55; i++)
        {
            ii += 21;
            if (ii >= 55)
                ii -= 55;
            state[ii] = mk;
            mk = mj - mk;
            if (mk < 0)
                mk += int.MaxValue;
            mj = state[ii];
        }
        for (int k = 1; k < 5; k++)
            for (int i = 1; i < 56; i++)
            {
                int n = i + 30;
                if (n >= 55)
                    n -= 55;
                state[i] -= state[1 + n];
                if (state[i] < 0)
                    state[i] += int.MaxValue;
            }
    }

    private protected virtual int Raw()
    {
        int a = next + 1;
        if (a >= 56)
            a = 1;
        int b = nextp + 1;
        if (b >= 56)
            b = 1;
        int r = state[a] - state[b];
        if (r == int.MaxValue)
            r--;
        if (r < 0)
            r += int.MaxValue;
        state[a] = r;
        next = a;
        nextp = b;
        return r;
    }

    protected virtual double Sample() { return Raw() * (1.0 / int.MaxValue); }
    public virtual int Next() { return Raw(); }

    public virtual int Next(int maxValue)
    {
        if (maxValue < 0)
            throw new ArgumentOutOfRangeException("maxValue", "'maxValue' must be greater than zero.");
        return (int)(Sample() * maxValue);
    }

    public virtual int Next(int minValue, int maxValue)
    {
        if (minValue > maxValue)
            throw new ArgumentOutOfRangeException("minValue", "'minValue' cannot be greater than maxValue.");
        long range = (long)maxValue - minValue;
        if (range <= int.MaxValue)
            return (int)(Sample() * range) + minValue;
        int r = Raw();
        if (Raw() % 2 == 0)
            r = -r;
        double d = r;
        d += int.MaxValue - 1;
        d /= 2u * int.MaxValue - 1;
        return (int)((long)(d * range) + minValue);
    }

    private ulong Bits64()
    {
        return (uint)Next(1 << 22) | ((ulong)(uint)Next(1 << 22) << 22) | ((ulong)(uint)Next(1 << 20) << 44);
    }

    public virtual long NextInt64()
    {
        while (true)
        {
            ulong r = Bits64() >> 1;
            if (r != long.MaxValue)
                return (long)r;
        }
    }

    public virtual long NextInt64(long maxValue)
    {
        if (maxValue < 0)
            throw new ArgumentOutOfRangeException("maxValue", "'maxValue' must be greater than zero.");
        return NextInt64(0, maxValue);
    }

    public virtual long NextInt64(long minValue, long maxValue)
    {
        if (minValue > maxValue)
            throw new ArgumentOutOfRangeException("minValue", "'minValue' cannot be greater than maxValue.");
        ulong range = (ulong)(maxValue - minValue);
        if (range <= 1)
            return minValue;
        int bits = 64 - System.Numerics.BitOperations.LeadingZeroCount(range - 1);
        while (true)
        {
            ulong r = Bits64() >> (64 - bits);
            if (r < range)
                return (long)r + minValue;
        }
    }

    public virtual double NextDouble() { return Sample(); }

    public virtual float NextSingle()
    {
        while (true)
        {
            float f = (float)Sample();
            if (f < 1.0f)
                return f;
        }
    }

    public virtual void NextBytes(byte[] buffer)
    {
        if (buffer == null)
            throw new ArgumentNullException("buffer");
        for (int i = 0; i < buffer.Length; i++)
            buffer[i] = (byte)Raw();
    }

    public void Shuffle<T>(T[] values)
    {
        if (values == null)
            throw new ArgumentNullException("values");
        for (int i = 0; i < values.Length - 1; i++)
        {
            int j = Next(i, values.Length);
            T t = values[i];
            values[i] = values[j];
            values[j] = t;
        }
    }

    public T[] GetItems<T>(T[] choices, int length)
    {
        if (choices == null)
            throw new ArgumentNullException("choices");
        if (choices.Length == 0)
            throw new ArgumentException("Span may not be empty.", "choices");
        if (length < 0)
            throw new ArgumentOutOfRangeException("length", "'length' must be a non-negative value.");
        T[] r = new T[length];
        for (int i = 0; i < length; i++)
            r[i] = choices[Next(choices.Length)];
        return r;
    }

    // Random.Shared: any thread may use it
    private sealed class SharedRandom : Random
    {
        private protected override int Raw()
        {
            lock (state)
                return base.Raw();
        }
    }
}
