// ToString of the span types (C# roadmap 4.1): the characters of a span of
// char, else its type and length. Here and not in CorlibShims.cs: the kernel
// has no use for it.

namespace M12.CoreLib;

public unsafe partial struct Span<T>
{
    public override string ToString()
    {
        if (typeof(T) == typeof(char))
            return new string((char*)(void*)_ptr, 0, _length);
        return "System.Span<" + typeof(T).Name + ">[" + _length.ToString() + "]";
    }
}

public unsafe partial struct ReadOnlySpan<T>
{
    public override string ToString()
    {
        if (typeof(T) == typeof(char))
            return new string((char*)(void*)_ptr, 0, _length);
        return "System.ReadOnlySpan<" + typeof(T).Name + ">[" + _length.ToString() + "]";
    }
}
