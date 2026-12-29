// System.Threading.Interlocked / Volatile / Thread's fences for Magnos
// (C# roadmap 3.4; docs/CSharpCompatibility.md 3.4): the
// instantiator binds every Interlocked.X / Volatile.X call to the static
// method of the same name and signature here (GenericInstantiator.StaticShim).
//
// Each operation is one locked instruction in place (os/M12.Kernel/X64/
// X64.cs), so it is atomic against every CPU and
// a full fence, as .NET states. Exchange / CompareExchange return the value
// that was there, Increment / Decrement / Add the new one, And / Or the one
// before - as .NET.
//
// Volatile: x64 never reorders a load with a later access nor a store with an
// earlier one, so an acquire load and a release store are plain moves; the
// compiler reads and writes memory at every field access and never moves one
// across a call, which each of these is. The `volatile` modifier needs
// nothing more for the same reason (docs/CompilerFeatures.md).
//
// `where T : unmanaged` only lets C# compile the pointers: the instantiator
// does not check it here - a reference is an 8-byte slot, and the collector
// never moves an object.
//
// M12.User only (os/M12.User/M12.User.csproj): the kernel has Atomic
// (os/M12.Kernel/Core/SMP/Atomic.cs).

namespace M12.CoreLib.Threading;

public static unsafe class CorlibInterlocked
{
    // ---------------------------------------------------------- Increment ...

    public static int Increment(ref int location)
    {
        fixed (int* p = &location)
            return M12.Arch.Common.X64.Add32((long)p, 1);
    }

    public static uint Increment(ref uint location)
    {
        fixed (uint* p = &location)
            return (uint)M12.Arch.Common.X64.Add32((long)p, 1);
    }

    public static long Increment(ref long location)
    {
        fixed (long* p = &location)
            return M12.Arch.Common.X64.Add64((long)p, 1);
    }

    public static ulong Increment(ref ulong location)
    {
        fixed (ulong* p = &location)
            return (ulong)M12.Arch.Common.X64.Add64((long)p, 1);
    }

    public static int Decrement(ref int location)
    {
        fixed (int* p = &location)
            return M12.Arch.Common.X64.Add32((long)p, -1);
    }

    public static uint Decrement(ref uint location)
    {
        fixed (uint* p = &location)
            return (uint)M12.Arch.Common.X64.Add32((long)p, -1);
    }

    public static long Decrement(ref long location)
    {
        fixed (long* p = &location)
            return M12.Arch.Common.X64.Add64((long)p, -1);
    }

    public static ulong Decrement(ref ulong location)
    {
        fixed (ulong* p = &location)
            return (ulong)M12.Arch.Common.X64.Add64((long)p, -1);
    }

    public static int Add(ref int location1, int value)
    {
        fixed (int* p = &location1)
            return M12.Arch.Common.X64.Add32((long)p, value);
    }

    public static uint Add(ref uint location1, uint value)
    {
        fixed (uint* p = &location1)
            return (uint)M12.Arch.Common.X64.Add32((long)p, (int)value);
    }

    public static long Add(ref long location1, long value)
    {
        fixed (long* p = &location1)
            return M12.Arch.Common.X64.Add64((long)p, value);
    }

    public static ulong Add(ref ulong location1, ulong value)
    {
        fixed (ulong* p = &location1)
            return (ulong)M12.Arch.Common.X64.Add64((long)p, (long)value);
    }

    // ------------------------------------------------------------- And, Or

    public static int And(ref int location1, int value)
    {
        fixed (int* p = &location1)
        {
            int seen = *p;
            while (true)
            {
                int was = M12.Arch.Common.X64.CompareExchange32((long)p, seen & value, seen);
                if (was == seen)
                    return was;
                seen = was;
            }
        }
    }

    public static uint And(ref uint location1, uint value)
    {
        fixed (uint* p = &location1)
            return (uint)And(ref *(int*)p, (int)value);
    }

    public static long And(ref long location1, long value)
    {
        fixed (long* p = &location1)
        {
            long seen = *p;
            while (true)
            {
                long was = M12.Arch.Common.X64.CompareExchange64((long)p, seen & value, seen);
                if (was == seen)
                    return was;
                seen = was;
            }
        }
    }

    public static ulong And(ref ulong location1, ulong value)
    {
        fixed (ulong* p = &location1)
            return (ulong)And(ref *(long*)p, (long)value);
    }

    public static int Or(ref int location1, int value)
    {
        fixed (int* p = &location1)
        {
            int seen = *p;
            while (true)
            {
                int was = M12.Arch.Common.X64.CompareExchange32((long)p, seen | value, seen);
                if (was == seen)
                    return was;
                seen = was;
            }
        }
    }

    public static uint Or(ref uint location1, uint value)
    {
        fixed (uint* p = &location1)
            return (uint)Or(ref *(int*)p, (int)value);
    }

    public static long Or(ref long location1, long value)
    {
        fixed (long* p = &location1)
        {
            long seen = *p;
            while (true)
            {
                long was = M12.Arch.Common.X64.CompareExchange64((long)p, seen | value, seen);
                if (was == seen)
                    return was;
                seen = was;
            }
        }
    }

    public static ulong Or(ref ulong location1, ulong value)
    {
        fixed (ulong* p = &location1)
            return (ulong)Or(ref *(long*)p, (long)value);
    }

    // ------------------------------------------------------------ Exchange

    public static int Exchange(ref int location1, int value)
    {
        fixed (int* p = &location1)
            return M12.Arch.Common.X64.Exchange32((long)p, value);
    }

    public static uint Exchange(ref uint location1, uint value)
    {
        fixed (uint* p = &location1)
            return (uint)M12.Arch.Common.X64.Exchange32((long)p, (int)value);
    }

    public static long Exchange(ref long location1, long value)
    {
        fixed (long* p = &location1)
            return M12.Arch.Common.X64.Exchange64((long)p, value);
    }

    public static ulong Exchange(ref ulong location1, ulong value)
    {
        fixed (ulong* p = &location1)
            return (ulong)M12.Arch.Common.X64.Exchange64((long)p, (long)value);
    }

    public static byte Exchange(ref byte location1, byte value)
    {
        fixed (byte* p = &location1)
            return (byte)M12.Arch.Common.X64.Exchange8((long)p, value);
    }

    public static sbyte Exchange(ref sbyte location1, sbyte value)
    {
        fixed (sbyte* p = &location1)
            return (sbyte)M12.Arch.Common.X64.Exchange8((long)p, value);
    }

    public static short Exchange(ref short location1, short value)
    {
        fixed (short* p = &location1)
            return (short)M12.Arch.Common.X64.Exchange16((long)p, value);
    }

    public static ushort Exchange(ref ushort location1, ushort value)
    {
        fixed (ushort* p = &location1)
            return (ushort)M12.Arch.Common.X64.Exchange16((long)p, value);
    }

    public static float Exchange(ref float location1, float value)
    {
        fixed (float* p = &location1)
        {
            int r = M12.Arch.Common.X64.Exchange32((long)p, *(int*)&value);
            return *(float*)&r;
        }
    }

    public static double Exchange(ref double location1, double value)
    {
        fixed (double* p = &location1)
        {
            long r = M12.Arch.Common.X64.Exchange64((long)p, *(long*)&value);
            return *(double*)&r;
        }
    }

    public static object? Exchange(ref object? location1, object? value)
    {
        // an object reference is the 8-byte slot ExchangeSlot swaps
        return ExchangeSlot(ref location1, value);
    }

    private static T ExchangeSlot<T>(ref T location1, T value)
    {
#pragma warning disable CS8500   // a pointer to a reference: the collector never moves an object
        fixed (T* p = &location1)
        {
            long r = M12.Arch.Common.X64.Exchange64((long)p, *(long*)&value);
            return *(T*)&r;
        }
#pragma warning restore CS8500
    }

    /// <summary>T: a reference, a string, a primitive or an enum.</summary>
    public static T Exchange<T>(ref T location1, T value) where T : unmanaged
    {
        fixed (T* p = &location1)
        {
            if (sizeof(T) == 8)
            {
                long r = M12.Arch.Common.X64.Exchange64((long)p, *(long*)&value);
                return *(T*)&r;
            }
            if (sizeof(T) == 4)
            {
                int r = M12.Arch.Common.X64.Exchange32((long)p, *(int*)&value);
                return *(T*)&r;
            }
            if (sizeof(T) == 2)
            {
                int r = M12.Arch.Common.X64.Exchange16((long)p, *(short*)&value);
                return *(T*)&r;
            }
            if (sizeof(T) == 1)
            {
                int r = M12.Arch.Common.X64.Exchange8((long)p, *(byte*)&value);
                return *(T*)&r;
            }
            throw new NotSupportedException("The specified type must be a reference type, a primitive type, or an enum type.");
        }
    }

    // ----------------------------------------------------- CompareExchange

    public static int CompareExchange(ref int location1, int value, int comparand)
    {
        fixed (int* p = &location1)
            return M12.Arch.Common.X64.CompareExchange32((long)p, value, comparand);
    }

    public static uint CompareExchange(ref uint location1, uint value, uint comparand)
    {
        fixed (uint* p = &location1)
            return (uint)M12.Arch.Common.X64.CompareExchange32((long)p, (int)value, (int)comparand);
    }

    public static long CompareExchange(ref long location1, long value, long comparand)
    {
        fixed (long* p = &location1)
            return M12.Arch.Common.X64.CompareExchange64((long)p, value, comparand);
    }

    public static ulong CompareExchange(ref ulong location1, ulong value, ulong comparand)
    {
        fixed (ulong* p = &location1)
            return (ulong)M12.Arch.Common.X64.CompareExchange64((long)p, (long)value, (long)comparand);
    }

    public static byte CompareExchange(ref byte location1, byte value, byte comparand)
    {
        fixed (byte* p = &location1)
            return (byte)M12.Arch.Common.X64.CompareExchange8((long)p, value, comparand);
    }

    public static sbyte CompareExchange(ref sbyte location1, sbyte value, sbyte comparand)
    {
        fixed (sbyte* p = &location1)
            return (sbyte)M12.Arch.Common.X64.CompareExchange8((long)p, value, comparand);
    }

    public static short CompareExchange(ref short location1, short value, short comparand)
    {
        fixed (short* p = &location1)
            return (short)M12.Arch.Common.X64.CompareExchange16((long)p, value, comparand);
    }

    public static ushort CompareExchange(ref ushort location1, ushort value, ushort comparand)
    {
        fixed (ushort* p = &location1)
            return (ushort)M12.Arch.Common.X64.CompareExchange16((long)p, value, comparand);
    }

    /// <summary>By bits, as .NET: a NaN equals the same NaN, 0.0 is not -0.0.</summary>
    public static float CompareExchange(ref float location1, float value, float comparand)
    {
        fixed (float* p = &location1)
        {
            int r = M12.Arch.Common.X64.CompareExchange32((long)p, *(int*)&value, *(int*)&comparand);
            return *(float*)&r;
        }
    }

    public static double CompareExchange(ref double location1, double value, double comparand)
    {
        fixed (double* p = &location1)
        {
            long r = M12.Arch.Common.X64.CompareExchange64((long)p, *(long*)&value, *(long*)&comparand);
            return *(double*)&r;
        }
    }

    public static object? CompareExchange(ref object? location1, object? value, object? comparand)
    {
        return CompareExchangeSlot(ref location1, value, comparand);
    }

    private static T CompareExchangeSlot<T>(ref T location1, T value, T comparand)
    {
#pragma warning disable CS8500   // as ExchangeSlot
        fixed (T* p = &location1)
        {
            long r = M12.Arch.Common.X64.CompareExchange64((long)p, *(long*)&value, *(long*)&comparand);
            return *(T*)&r;
        }
#pragma warning restore CS8500
    }

    /// <summary>T: a reference, a string (by reference, not by text - as
    /// .NET), a primitive or an enum. What an `event` without accessors
    /// compiles to.</summary>
    public static T CompareExchange<T>(ref T location1, T value, T comparand) where T : unmanaged
    {
        fixed (T* p = &location1)
        {
            if (sizeof(T) == 8)
            {
                long r = M12.Arch.Common.X64.CompareExchange64((long)p, *(long*)&value, *(long*)&comparand);
                return *(T*)&r;
            }
            if (sizeof(T) == 4)
            {
                int r = M12.Arch.Common.X64.CompareExchange32((long)p, *(int*)&value, *(int*)&comparand);
                return *(T*)&r;
            }
            if (sizeof(T) == 2)
            {
                int r = M12.Arch.Common.X64.CompareExchange16((long)p, *(short*)&value, *(short*)&comparand);
                return *(T*)&r;
            }
            if (sizeof(T) == 1)
            {
                int r = M12.Arch.Common.X64.CompareExchange8((long)p, *(byte*)&value, *(byte*)&comparand);
                return *(T*)&r;
            }
            throw new NotSupportedException("The specified type must be a reference type, a primitive type, or an enum type.");
        }
    }

    // ------------------------------------------------------- Read, fences

    /// <summary>An aligned 8-byte load is atomic on x64.</summary>
    public static long Read(ref readonly long location)
    {
        return location;
    }

    public static ulong Read(ref readonly ulong location)
    {
        return location;
    }

    public static void MemoryBarrier()
    {
        M12.Arch.Common.X64.FullFence();
    }
}

public static class CorlibVolatile
{
    public static bool Read(ref readonly bool location) { return location; }
    public static byte Read(ref readonly byte location) { return location; }
    public static sbyte Read(ref readonly sbyte location) { return location; }
    public static short Read(ref readonly short location) { return location; }
    public static ushort Read(ref readonly ushort location) { return location; }
    public static int Read(ref readonly int location) { return location; }
    public static uint Read(ref readonly uint location) { return location; }
    public static long Read(ref readonly long location) { return location; }
    public static ulong Read(ref readonly ulong location) { return location; }
    public static float Read(ref readonly float location) { return location; }
    public static double Read(ref readonly double location) { return location; }
    public static T Read<T>(ref readonly T location) { return location; }

    public static void Write(ref bool location, bool value) { location = value; }
    public static void Write(ref byte location, byte value) { location = value; }
    public static void Write(ref sbyte location, sbyte value) { location = value; }
    public static void Write(ref short location, short value) { location = value; }
    public static void Write(ref ushort location, ushort value) { location = value; }
    public static void Write(ref int location, int value) { location = value; }
    public static void Write(ref uint location, uint value) { location = value; }
    public static void Write(ref long location, long value) { location = value; }
    public static void Write(ref ulong location, ulong value) { location = value; }
    public static void Write(ref float location, float value) { location = value; }
    public static void Write(ref double location, double value) { location = value; }
    public static void Write<T>(ref T location, T value) { location = value; }

    /// <summary>.NET 10: no later / earlier access moves across these; x64
    /// keeps that order by itself.</summary>
    public static void ReadBarrier() { }
    public static void WriteBarrier() { }
}
