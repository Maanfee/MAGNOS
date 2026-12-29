// System.HashCode. The numbers differ from .NET's, which are different in every
// process there.

namespace M12.CoreLib.Bcl;

using System.Collections.Generic;

public struct HashCode
{
    private uint h;
    private int n;

    private static uint Mix(uint h, uint v)
    {
        h += v * 0xC2B2AE3D;
        h = (h << 17) | (h >> 15);
        return h * 0x27D4EB2F;
    }

    public void Add(int value)
    {
        h = Mix(n == 0 ? 0x165667B1 : h, (uint)value);
        n++;
    }

    public void Add<T>(T value) { Add(ByType.Hash<T>(value)); }
    public void Add<T>(T value, IEqualityComparer<T>? comparer) { Add(value == null ? 0 : comparer == null ? ByType.Hash<T>(value) : comparer.GetHashCode(value)); }

    public void AddBytes(System.ReadOnlySpan<byte> value)
    {
        for (int i = 0; i < value.Length; i++)
            Add((int)value[i]);
    }

    public int ToHashCode()
    {
        uint x = (n == 0 ? 0x165667B1 : h) + (uint)n * 4;
        x ^= x >> 15;
        x *= 0x85EBCA77;
        x ^= x >> 13;
        x *= 0xC2B2AE3D;
        return (int)(x ^ (x >> 16));
    }

    public static int Combine<T1>(T1 value1)
    {
        HashCode c = default;
        c.Add(value1);
        return c.ToHashCode();
    }

    public static int Combine<T1, T2>(T1 value1, T2 value2)
    {
        HashCode c = default;
        c.Add(value1);
        c.Add(value2);
        return c.ToHashCode();
    }

    public static int Combine<T1, T2, T3>(T1 value1, T2 value2, T3 value3)
    {
        HashCode c = default;
        c.Add(value1);
        c.Add(value2);
        c.Add(value3);
        return c.ToHashCode();
    }

    public static int Combine<T1, T2, T3, T4>(T1 value1, T2 value2, T3 value3, T4 value4)
    {
        HashCode c = default;
        c.Add(value1);
        c.Add(value2);
        c.Add(value3);
        c.Add(value4);
        return c.ToHashCode();
    }

    public static int Combine<T1, T2, T3, T4, T5>(T1 value1, T2 value2, T3 value3, T4 value4, T5 value5)
    {
        HashCode c = default;
        c.Add(value1);
        c.Add(value2);
        c.Add(value3);
        c.Add(value4);
        c.Add(value5);
        return c.ToHashCode();
    }
}
