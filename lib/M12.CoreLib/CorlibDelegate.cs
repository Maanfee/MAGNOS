// System.Delegate / System.MulticastDelegate members for Magnos
// (docs/CSharpCompatibility.md 1.5): the instantiator binds Delegate.Combine,
// Remove, RemoveAll, ==, != and GetInvocationList to the methods here
// (GenericInstantiator.StaticShim, classes Corlib<X>).
//
// A delegate object is header + [+8] target (0 for a static method) + [+16]
// function (DelegateRuntimeGenerator's m12_rt_dlg_*). A multicast delegate is an object
// of the same type with [+16] = 0 and [+8] = its invocation list: a
// Delegate[] of two or more single-cast delegates, never nested (Combine
// flattens). Invoke on it (m12_rt_dlg_invokeN) calls each in order with the
// same arguments and returns the last one's result; an exception stops the
// loop and propagates, as .NET.
//
// Equality as .NET: the same type and, element by element, the same target
// and method. Delegates are immutable: Combine / Remove make new objects.
//
// Kernel subset (no ternary, no delegates of its own): M12.CoreLib is
// linked into M12.Kernel too.

using System;

namespace M12.CoreLib;

public static class CorlibDelegate
{
    // intrinsics (Intrinsics/Providers/CoreRuntimeIntrinsics.cs): never run on the CLR
    private static object? DlgTarget(Delegate d)
    {
        return null;
    }

    private static Delegate[] DlgList(Delegate d)
    {
        return new Delegate[0];
    }

    private static long DlgFunction(Delegate d)
    {
        return 0;
    }

    private static long DlgType(Delegate d)
    {
        return 0;
    }

    private static Delegate DlgMulticast(Delegate type, Delegate[] list)
    {
        return type;
    }

    private static int CountOf(Delegate d)
    {
        if (DlgFunction(d) != 0)
            return 1;
        return DlgList(d).Length;
    }

    private static Delegate At(Delegate d, int i)
    {
        if (DlgFunction(d) != 0)
            return d;
        return DlgList(d)[i];
    }

    // two single-cast delegates: the same type, method and target
    private static bool Same(Delegate a, Delegate b)
    {
        return DlgType(a) == DlgType(b) && DlgFunction(a) == DlgFunction(b) && DlgTarget(a) == DlgTarget(b);
    }

    private static bool Equal(Delegate a, Delegate b)
    {
        if ((object)a == (object)b)
            return true;
        if (DlgType(a) != DlgType(b))
            return false;
        int n = CountOf(a);
        if (n != CountOf(b))
            return false;
        for (int i = 0; i < n; i++)
        {
            if (!Same(At(a, i), At(b, i)))
                return false;
        }
        return true;
    }

    private static ArgumentException TypeMismatch()
    {
        return new ArgumentException("Delegates must be of the same type.");
    }

    public static Delegate? Combine(Delegate? a, Delegate? b)
    {
        if ((object?)a == null)
            return b;
        if ((object?)b == null)
            return a;
        if (DlgType(a) != DlgType(b))
            throw TypeMismatch();
        int na = CountOf(a);
        int nb = CountOf(b);
        Delegate[] list = new Delegate[na + nb];
        for (int i = 0; i < na; i++)
            list[i] = At(a, i);
        for (int i = 0; i < nb; i++)
            list[na + i] = At(b, i);
        return DlgMulticast(a, list);
    }

    public static Delegate? Combine(params Delegate?[]? delegates)
    {
        if (delegates == null)
            return null;
        Delegate? r = null;
        for (int i = 0; i < delegates.Length; i++)
            r = Combine(r, delegates[i]);
        return r;
    }

    /// <summary>The last occurrence of value's invocation list in source's,
    /// removed; source itself when it is not there.</summary>
    public static Delegate? Remove(Delegate? source, Delegate? value)
    {
        if ((object?)source == null)
            return null;
        if ((object?)value == null)
            return source;
        if (DlgType(source) != DlgType(value))
            throw TypeMismatch();
        int ns = CountOf(source);
        int nv = CountOf(value);
        for (int i = ns - nv; i >= 0; i--)
        {
            bool match = true;
            for (int j = 0; j < nv && match; j++)
                match = Same(At(source, i + j), At(value, j));
            if (!match)
                continue;
            int n = ns - nv;
            if (n == 0)
                return null;
            Delegate[] list = new Delegate[n];
            int k = 0;
            for (int j = 0; j < ns; j++)
            {
                if (j < i || j >= i + nv)
                {
                    list[k] = At(source, j);
                    k = k + 1;
                }
            }
            if (n == 1)
                return list[0];
            return DlgMulticast(source, list);
        }
        return source;
    }

    public static Delegate? RemoveAll(Delegate? source, Delegate? value)
    {
        Delegate? last = source;
        Delegate? next = Remove(source, value);
        while ((object?)next != (object?)last)
        {
            last = next;
            next = Remove(next, value);
        }
        return next;
    }

    public static bool op_Equality(Delegate? d1, Delegate? d2)
    {
        if ((object?)d1 == null)
            return (object?)d2 == null;
        if ((object?)d2 == null)
            return false;
        return Equal(d1, d2);
    }

    public static bool op_Inequality(Delegate? d1, Delegate? d2)
    {
        return !op_Equality(d1, d2);
    }

    /// <summary>delegate.GetInvocationList(): the single-cast delegates in
    /// call order (a single-cast delegate: itself).</summary>
    public static Delegate[] GetInvocationList(Delegate self)
    {
        int n = CountOf(self);
        Delegate[] r = new Delegate[n];
        for (int i = 0; i < n; i++)
            r[i] = At(self, i);
        return r;
    }
}

/// <summary>MulticastDelegate's own == / != and GetInvocationList: the same.</summary>
public static class CorlibMulticastDelegate
{
    public static bool op_Equality(MulticastDelegate? d1, MulticastDelegate? d2)
    {
        return CorlibDelegate.op_Equality(d1, d2);
    }

    public static bool op_Inequality(MulticastDelegate? d1, MulticastDelegate? d2)
    {
        return !CorlibDelegate.op_Equality(d1, d2);
    }

    public static Delegate[] GetInvocationList(MulticastDelegate self)
    {
        return CorlibDelegate.GetInvocationList(self);
    }
}
