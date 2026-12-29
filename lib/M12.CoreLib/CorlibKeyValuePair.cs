// System.Collections.Generic.KeyValuePair<TKey, TValue> for Magnos
// (docs/CSharpCompatibility.md 1.8): the instantiator replaces corlib's
// KeyValuePair`2 with the struct below (like Nullable`1) and binds the static
// KeyValuePair.Create(...) to CorlibKeyValuePair (static shim).
//
// As .NET: a readonly value type (Key, Value, Deconstruct), ToString
// "[key, value]" (a null part: empty). Equals / GetHashCode by the two parts:
// .NET's ValueType.Equals compares a struct's fields; Magnos's ValueType.Equals
// compares references, so the pair says it itself.
//
// Kernel subset (no ternary).

#nullable enable

namespace M12.CoreLib;

public readonly struct KeyValuePair<TKey, TValue>
{
    private readonly TKey key;
    private readonly TValue value;

    public KeyValuePair(TKey key, TValue value)
    {
        this.key = key;
        this.value = value;
    }

    public TKey Key
    {
        get { return key; }
    }

    public TValue Value
    {
        get { return value; }
    }

    public void Deconstruct(out TKey key, out TValue value)
    {
        key = this.key;
        value = this.value;
    }

    public override bool Equals(object? obj)
    {
        if (obj is KeyValuePair<TKey, TValue> other)
            return Equality.Same(key, other.key) && Equality.Same(value, other.value);
        return false;
    }

    public override int GetHashCode()
    {
        return TupleText.Combine(TupleText.Hash(key), TupleText.Hash(value));
    }

    public override string ToString()
    {
        return "[" + TupleText.Of(key) + ", " + TupleText.Of(value) + "]";
    }
}

/// <summary>KeyValuePair.Create(key, value) (static shim of the non-generic
/// System.Collections.Generic.KeyValuePair).</summary>
public static class CorlibKeyValuePair
{
    public static KeyValuePair<TKey, TValue> Create<TKey, TValue>(TKey key, TValue value)
    {
        return new KeyValuePair<TKey, TValue>(key, value);
    }
}
