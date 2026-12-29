// System.Collections.DictionaryEntry: what a non-generic dictionary enumerates.

namespace M12.CoreLib.Bcl.Collections;

public struct DictionaryEntry
{
    private object key;
    private object? value;

    public DictionaryEntry(object key, object? value)
    {
        this.key = key;
        this.value = value;
    }

    public object Key
    {
        get { return key; }
        set { key = value; }
    }

    public object? Value
    {
        get { return value; }
        set { this.value = value; }
    }

    public void Deconstruct(out object key, out object? value)
    {
        key = this.key;
        value = this.value;
    }

    public override string ToString() { return "[" + key + ", " + value + "]"; }
}
