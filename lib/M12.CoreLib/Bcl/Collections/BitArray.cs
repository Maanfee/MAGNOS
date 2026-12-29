// System.Collections.BitArray (C# roadmap 4.1).

namespace M12.CoreLib.Bcl.Collections;

using System.Collections;

public sealed class BitArray : ICollection, ICloneable
{
    private int[] words;
    private int length;
    private int version;

    public BitArray(int length) : this(length, false) { }

    public BitArray(int length, bool defaultValue)
    {
        if (length < 0)
            throw new ArgumentOutOfRangeException("length", "Non-negative number required.");
        words = new int[(length + 31) >> 5];
        this.length = length;
        if (defaultValue)
            SetAll(true);
    }

    public BitArray(bool[] values) : this(values == null ? 0 : values.Length)
    {
        if (values == null)
            throw new ArgumentNullException("values");
        for (int i = 0; i < values.Length; i++)
            if (values[i])
                words[i >> 5] |= 1 << i;
    }

    public BitArray(byte[] bytes) : this(bytes == null ? 0 : bytes.Length * 8)
    {
        if (bytes == null)
            throw new ArgumentNullException("bytes");
        for (int i = 0; i < bytes.Length; i++)
            words[i >> 2] |= bytes[i] << ((i & 3) * 8);
    }

    public BitArray(int[] values)
    {
        if (values == null)
            throw new ArgumentNullException("values");
        words = (int[])CorlibArray.Clone(values);
        length = values.Length * 32;
    }

    public BitArray(BitArray bits)
    {
        if (bits == null)
            throw new ArgumentNullException("bits");
        words = (int[])CorlibArray.Clone(bits.words);
        length = bits.length;
    }

    public int Count { get { return length; } }
    public bool IsReadOnly { get { return false; } }
    public bool IsSynchronized { get { return false; } }
    public object SyncRoot { get { return this; } }

    public int Length
    {
        get { return length; }
        set
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException("value", "Non-negative number required.");
            CorlibArray.Resize<int>(ref words!, (value + 31) >> 5);
            if (value > length && (length & 31) != 0)
                words[length >> 5] &= (1 << length) - 1;        // bits past the old end were garbage
            length = value;
            version++;
        }
    }

    public bool this[int index]
    {
        get { return Get(index); }
        set { Set(index, value); }
    }

    private void Check(int index)
    {
        if ((uint)index >= (uint)length)
            throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than the size of the collection.");
    }

    public bool Get(int index)
    {
        Check(index);
        return (words[index >> 5] & (1 << index)) != 0;
    }

    public void Set(int index, bool value)
    {
        Check(index);
        if (value)
            words[index >> 5] |= 1 << index;
        else
            words[index >> 5] &= ~(1 << index);
        version++;
    }

    public void SetAll(bool value)
    {
        for (int i = 0; i < words.Length; i++)
            words[i] = value ? -1 : 0;
        version++;
    }

    private void Same(BitArray value)
    {
        if (value == null)
            throw new ArgumentNullException("value");
        if (value.length != length)
            throw new ArgumentException("Array lengths must be the same.");
        version++;
    }

    public BitArray And(BitArray value)
    {
        Same(value);
        for (int i = 0; i < words.Length; i++)
            words[i] &= value.words[i];
        return this;
    }

    public BitArray Or(BitArray value)
    {
        Same(value);
        for (int i = 0; i < words.Length; i++)
            words[i] |= value.words[i];
        return this;
    }

    public BitArray Xor(BitArray value)
    {
        Same(value);
        for (int i = 0; i < words.Length; i++)
            words[i] ^= value.words[i];
        return this;
    }

    public BitArray Not()
    {
        for (int i = 0; i < words.Length; i++)
            words[i] = ~words[i];
        version++;
        return this;
    }

    private int Word(int i)
    {
        int w = words[i];
        return i == length >> 5 ? w & ((1 << length) - 1) : w;
    }

    public BitArray LeftShift(int count) { return Shift(count, true); }
    public BitArray RightShift(int count) { return Shift(count, false); }

    private BitArray Shift(int count, bool left)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException("count", "Non-negative number required.");
        if (count == 0)
        {
            version++;
            return this;
        }
        int n = words.Length;
        int[] r = new int[n];
        int skip = count >> 5;
        int bits = count & 31;
        for (int i = 0; i < n; i++)
        {
            int a = left ? i - skip : i + skip;
            int b = left ? a - 1 : a + 1;
            uint x = a >= 0 && a < n ? (uint)Word(a) : 0;
            uint y = bits != 0 && b >= 0 && b < n ? (uint)Word(b) : 0;
            if (count < length)
                r[i] = left ? (int)((x << bits) | (bits == 0 ? 0 : y >> (32 - bits))) : (int)((x >> bits) | (bits == 0 ? 0 : y << (32 - bits)));
        }
        words = r;
        version++;
        return this;
    }

    public bool HasAllSet()
    {
        for (int i = 0; i < length; i++)
            if ((words[i >> 5] & (1 << i)) == 0)
                return false;
        return true;
    }

    public bool HasAnySet()
    {
        for (int i = 0; i < words.Length; i++)
            if (Word(i) != 0)
                return true;
        return false;
    }

    public object Clone() { return new BitArray(this); }

    public void CopyTo(Array array, int index)
    {
        if (array == null)
            throw new ArgumentNullException("array");
        if (index < 0)
            throw new ArgumentOutOfRangeException("index", "Non-negative number required.");
        string small = "Destination array is not long enough to copy all the items in the collection. Check array index and length.";
        if (array is bool[] b)
        {
            if (b.Length - index < length)
                throw new ArgumentException(small);
            for (int i = 0; i < length; i++)
                b[index + i] = Get(i);
        }
        else if (array is byte[] y)
        {
            int n = (length + 7) >> 3;
            if (y.Length - index < n)
                throw new ArgumentException(small);
            for (int i = 0; i < n; i++)
                y[index + i] = (byte)(Word(i >> 2) >> ((i & 3) * 8));
        }
        else if (array is int[] w)
        {
            if (w.Length - index < words.Length)
                throw new ArgumentException(small);
            for (int i = 0; i < words.Length; i++)
                w[index + i] = Word(i);
        }
        else
            throw new ArgumentException("Only supported array types for CopyTo on BitArrays are Boolean[], Int32[] and Byte[].", "array");
    }

    public IEnumerator GetEnumerator() { return new Bits(this); }

    private sealed class Bits : IEnumerator
    {
        private readonly BitArray bits;
        private readonly int version;
        private int index = -1;

        internal Bits(BitArray bits)
        {
            this.bits = bits;
            version = bits.version;
        }

        public bool MoveNext()
        {
            if (version != bits.version)
                throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
            if (index < bits.length)
                index++;
            return index < bits.length;
        }

        public object Current
        {
            get
            {
                if (index == -1)
                    throw new InvalidOperationException("Enumeration has not started. Call MoveNext.");
                if (index >= bits.length)
                    throw new InvalidOperationException("Enumeration already finished.");
                return bits.Get(index);
            }
        }

        public void Reset()
        {
            if (version != bits.version)
                throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
            index = -1;
        }
    }
}
