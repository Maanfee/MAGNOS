// Corlib's System.Runtime.CompilerServices.InlineArray2`1 .. InlineArray16`1.
//
// Roslyn (C# 13, .NET 9+) lowers a call with `params ReadOnlySpan<T>` and 2 -
// 16 arguments - string.Concat(a, b, c, d, e), string.Concat(1, "a", true) -
// to one of these on the caller's stack: each argument stored through
// <PrivateImplementationDetails>.InlineArrayElementRef, the span made by
// InlineArrayAsReadOnlySpan (Unsafe.As / Unsafe.Add / MemoryMarshal.
// CreateReadOnlySpan - M12.CoreLib/CorlibUnsafe.cs). The instantiator
// (compiler/M12.AOT/Common/Generics/GenericInstantiator.cs, CollectShims) replaces the
// corlib type with the one of the same name here.
//
// Corlib's are [InlineArray(N)] structs of one field; here they are N fields of
// T, one after another - the same layout (N * sizeof(T), no padding between
// equal fields), and every slot is a field the compiler's layout and the
// precise GC maps know (an argument that is a reference stays alive).
//
// Generated - 2..16, each N fields named _e0 ...

#pragma warning disable CS0649   // the fields are written through Unsafe.Add, never by name

namespace M12.CoreLib;

public struct InlineArray2<T>
{
    internal T _e0;
    internal T _e1;
}

public struct InlineArray3<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
}

public struct InlineArray4<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
}

public struct InlineArray5<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
    internal T _e4;
}

public struct InlineArray6<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
    internal T _e4;
    internal T _e5;
}

public struct InlineArray7<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
    internal T _e4;
    internal T _e5;
    internal T _e6;
}

public struct InlineArray8<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
    internal T _e4;
    internal T _e5;
    internal T _e6;
    internal T _e7;
}

public struct InlineArray9<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
    internal T _e4;
    internal T _e5;
    internal T _e6;
    internal T _e7;
    internal T _e8;
}

public struct InlineArray10<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
    internal T _e4;
    internal T _e5;
    internal T _e6;
    internal T _e7;
    internal T _e8;
    internal T _e9;
}

public struct InlineArray11<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
    internal T _e4;
    internal T _e5;
    internal T _e6;
    internal T _e7;
    internal T _e8;
    internal T _e9;
    internal T _e10;
}

public struct InlineArray12<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
    internal T _e4;
    internal T _e5;
    internal T _e6;
    internal T _e7;
    internal T _e8;
    internal T _e9;
    internal T _e10;
    internal T _e11;
}

public struct InlineArray13<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
    internal T _e4;
    internal T _e5;
    internal T _e6;
    internal T _e7;
    internal T _e8;
    internal T _e9;
    internal T _e10;
    internal T _e11;
    internal T _e12;
}

public struct InlineArray14<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
    internal T _e4;
    internal T _e5;
    internal T _e6;
    internal T _e7;
    internal T _e8;
    internal T _e9;
    internal T _e10;
    internal T _e11;
    internal T _e12;
    internal T _e13;
}

public struct InlineArray15<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
    internal T _e4;
    internal T _e5;
    internal T _e6;
    internal T _e7;
    internal T _e8;
    internal T _e9;
    internal T _e10;
    internal T _e11;
    internal T _e12;
    internal T _e13;
    internal T _e14;
}

public struct InlineArray16<T>
{
    internal T _e0;
    internal T _e1;
    internal T _e2;
    internal T _e3;
    internal T _e4;
    internal T _e5;
    internal T _e6;
    internal T _e7;
    internal T _e8;
    internal T _e9;
    internal T _e10;
    internal T _e11;
    internal T _e12;
    internal T _e13;
    internal T _e14;
    internal T _e15;
}
