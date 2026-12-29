// System.Array's members (C# roadmap 4.1): searching, sorting, copying, and an
// array of an unknown element type (Array.GetValue). Lower bounds are 0; an
// array of rank 2 to 4 is MdArray.cs's: its elements are one after the other, as
// a one-dimensional array's, so the methods here work on their flat index.

using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using static M12.Abi.ObjectABI;

namespace M12.CoreLib.Bcl;

public static unsafe class CorlibArray
{
    private static void NotNull(object? o, string name)
    {
        if (o == null)
            throw new ArgumentNullException(name);
    }

    private static void Range(int length, int index, int count)
    {
        if (index < 0)
            throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than or equal to the size of the collection.");
        if (count < 0)
            throw new ArgumentOutOfRangeException("length", "Non-negative number required.");
        if (length - index < count)
            throw new ArgumentException("Offset and length were out of bounds for the array or count is greater than the number of elements from index to the end of the source collection.");
    }

    // ---- an array as words: arr = the first element, arr-8 the length,
    // arr-4 its type's descriptor: element type, rank, 0 or the reduced value
    // type, a struct element's box layout, and for a Nullable<X> element X and
    // the offset of its value (TypeDescriptorWriter.EmitArrayTypes)

    private static long Kind(Array a) { return *(uint*)(RawObject.AddressOf(a) + ARR_TYPE); }
    private static long Element(Array a) { return *(long*)Kind(a); }
    private static bool HoldsReferences(Array a) { return *(long*)(Kind(a) + ATYPE_REDUCED) == 0; }
    private static int RankOf(Array a) { return (int)*(long*)(Kind(a) + ATYPE_RANK); }
    private static int ElementSize(Array a) { return HoldsReferences(a) ? 8 : (int)*(long*)(Element(a) + TYPE_VALUE_SIZE); }

    internal static void Move(byte* from, byte* to, long bytes)
    {
        if (from == to || bytes <= 0)
            return;
        if (to < from || to >= from + bytes)
        {
            while (bytes >= 8)
            {
                *(long*)to = *(long*)from;
                to += 8;
                from += 8;
                bytes -= 8;
            }
            while (bytes > 0)
            {
                *to = *from;
                to++;
                from++;
                bytes--;
            }
            return;
        }
        while (bytes >= 8)
        {
            bytes -= 8;
            *(long*)(to + bytes) = *(long*)(from + bytes);
        }
        while (bytes > 0)
        {
            bytes--;
            to[bytes] = from[bytes];
        }
    }

    private static bool Primitive(Array a) { return !HoldsReferences(a) && (*(long*)(Element(a) + TYPE_FLAGS) & TYPE_FLAG_PRIMITIVE) != 0; }

    /// <summary>Buffer.ByteLength / BlockCopy: arrays of primitives only.</summary>
    internal static int ByteLength(Array a)
    {
        if (!Primitive(a))
            throw new ArgumentException("Object must be an array of primitives.", "array");
        return checked(a.Length * ElementSize(a));
    }

    internal static void BlockCopy(Array src, int srcOffset, Array dst, int dstOffset, int count)
    {
        NotNull(src, "src");
        NotNull(dst, "dst");
        if (!Primitive(src))
            throw new ArgumentException("Object must be an array of primitives.", "src");
        if (!Primitive(dst))
            throw new ArgumentException("Object must be an array of primitives.", "dst");
        if (srcOffset < 0)
            throw new ArgumentOutOfRangeException("srcOffset", "Non-negative number required.");
        if (dstOffset < 0)
            throw new ArgumentOutOfRangeException("dstOffset", "Non-negative number required.");
        if (count < 0)
            throw new ArgumentOutOfRangeException("count", "Non-negative number required.");
        if ((long)src.Length * ElementSize(src) - srcOffset < count || (long)dst.Length * ElementSize(dst) - dstOffset < count)
            throw new ArgumentException("Offset and length were out of bounds for the array or count is greater than the number of elements from index to the end of the source collection.");
        Move((byte*)RawObject.AddressOf(src) + srcOffset, (byte*)RawObject.AddressOf(dst) + dstOffset, count);
    }

    public static object? GetValue(Array self, int index)
    {
        OneDimension(self);
        return ValueAt(self, index);
    }

    private static void OneDimension(Array self)
    {
        if (RankOf(self) != 1)
            throw new ArgumentException("Array was not a one-dimensional array.");
    }

    // the flat index of an element of an array of any rank
    private static int Flat(Array self, params int[] indices)
    {
        NotNull(indices, "indices");
        int rank = RankOf(self);
        if (indices.Length != rank)
            throw new ArgumentException("The length of the array index did not match the rank.");
        int at = 0;
        for (int i = 0; i < rank; i++)
        {
            int n = GetLength(self, i);
            if ((uint)indices[i] >= (uint)n)
                throw new IndexOutOfRangeException();
            at = at * n + indices[i];
        }
        return at;
    }

    public static object? GetValue(Array self, int index1, int index2) { return ValueAt(self, Flat(self, index1, index2)); }
    public static object? GetValue(Array self, int index1, int index2, int index3) { return ValueAt(self, Flat(self, index1, index2, index3)); }
    public static object? GetValue(Array self, params int[] indices) { return ValueAt(self, Flat(self, indices)); }
    public static void SetValue(Array self, object? value, int index1, int index2) { SetAt(self, value, Flat(self, index1, index2)); }
    public static void SetValue(Array self, object? value, int index1, int index2, int index3) { SetAt(self, value, Flat(self, index1, index2, index3)); }
    public static void SetValue(Array self, object? value, params int[] indices) { SetAt(self, value, Flat(self, indices)); }

    /// <summary>The element of a flat index as an object: a value in a new box.</summary>
    internal static object? ValueAt(Array self, int index)
    {
        if ((uint)index >= (uint)self.Length)
            throw new IndexOutOfRangeException();
        byte* at = (byte*)RawObject.AddressOf(self);
        if (HoldsReferences(self))
        {
            long r = ((long*)at)[index];
            return r == 0 ? null : RawObject.ObjectAt(r);
        }
        int size = ElementSize(self);
        long under = *(long*)(Kind(self) + ATYPE_NULLABLE_OF);
        if (under != 0)
        {
            // a Nullable<X>: null, or a boxed X
            byte* n = at + (long)index * size;
            if (*n == 0)
                return null;
            int xs = (int)*(long*)(under + TYPE_VALUE_SIZE);
            object x = RawObject.NewRaw(under, OBJ_HEADER + ((xs + 7) & ~7), *(long*)(Kind(self) + ATYPE_BOX_LAYOUT));
            Move(n + *(long*)(Kind(self) + 40), (byte*)RawObject.AddressOf(x) + 8, xs);
            return x;
        }
        object box = RawObject.NewRaw(Element(self), OBJ_HEADER + ((size + 7) & ~7), *(long*)(Kind(self) + ATYPE_BOX_LAYOUT));
        Move(at + (long)index * size, (byte*)RawObject.AddressOf(box) + 8, size);
        return box;
    }

    public static void SetValue(Array self, object? value, int index)
    {
        OneDimension(self);
        SetAt(self, value, index);
    }

    private static void SetAt(Array self, object? value, int index)
    {
        if ((uint)index >= (uint)self.Length)
            throw new IndexOutOfRangeException();
        byte* at = (byte*)RawObject.AddressOf(self);
        if (HoldsReferences(self))
        {
            if (value != null && RawObject.IsInstance(value, Element(self)) == null)
                throw new InvalidCastException("Object cannot be stored in an array of this type.");
            ((long*)at)[index] = value == null ? 0 : RawObject.AddressOf(value);
            return;
        }
        int size = ElementSize(self);
        if (value == null)
        {
            for (int i = 0; i < size; i++)
                at[(long)index * size + i] = 0;
            return;
        }
        long under = *(long*)(Kind(self) + ATYPE_NULLABLE_OF);
        if (under != 0)
        {
            if (RawObject.IsInstance(value, under) == null)
                throw new InvalidCastException("Object cannot be stored in an array of this type.");
            byte* n = at + (long)index * size;
            *n = 1;
            Move((byte*)RawObject.AddressOf(value) + OBJ_HEADER, n + *(long*)(Kind(self) + ATYPE_NULLABLE_AT), (int)*(long*)(under + TYPE_VALUE_SIZE));
            return;
        }
        if (RawObject.IsInstance(value, Element(self)) == null)
        {
            string from = Name(RawObject.DescriptorOf(value.GetType())), to = Name(Element(self));
            if (from.Length == 0 || to.Length == 0)
                throw new InvalidCastException("Object cannot be stored in an array of this type.");
            if (!Widens(from, to))
                throw new ArgumentException("Cannot widen from source type to target type either because the source type is a not a primitive type or the conversion cannot be accomplished.");
            Widen((byte*)RawObject.AddressOf(value) + 8, from, at + (long)index * size, to);
            return;
        }
        Move((byte*)RawObject.AddressOf(value) + 8, at + (long)index * size, size);
    }

    // a primitive's name; "" for any other type (and an enum)
    private static string Name(long type) { return (*(long*)(type + TYPE_FLAGS) & TYPE_FLAG_PRIMITIVE) == 0 ? "" : RawObject.TypeAt(type).Name; }

    // the primitive widenings of ECMA-335 III.1.6 that .NET allows in an array
    private static bool Widens(string from, string to)
    {
        string all;
        switch (from)
        {
            case "SByte": all = " Int16 Int32 Int64 Single Double "; break;
            case "Byte": all = " Char Int16 UInt16 Int32 UInt32 Int64 UInt64 Single Double "; break;
            case "Char": case "UInt16": all = " Char UInt16 Int32 UInt32 Int64 UInt64 Single Double "; break;
            case "Int16": all = " Int32 Int64 Single Double "; break;
            case "Int32": all = " Int64 Single Double "; break;
            case "UInt32": all = " Int64 UInt64 Single Double "; break;
            case "Int64": case "UInt64": all = " Single Double "; break;
            case "Single": all = " Double "; break;
            default: return false;
        }
        return to.Length > 0 && all.Contains(" " + to + " ");
    }

    private static void Widen(byte* s, string from, byte* d, string to)
    {
        if (from == "Single")
        {
            *(double*)d = *(float*)s;
            return;
        }
        long v;
        switch (from)
        {
            case "SByte": v = *(sbyte*)s; break;
            case "Byte": v = *s; break;
            case "Char": case "UInt16": v = *(ushort*)s; break;
            case "Int16": v = *(short*)s; break;
            case "Int32": v = *(int*)s; break;
            case "UInt32": v = *(uint*)s; break;
            default: v = *(long*)s; break;
        }
        switch (to)
        {
            case "Char": case "Int16": case "UInt16": *(short*)d = (short)v; break;
            case "Int32": case "UInt32": *(int*)d = (int)v; break;
            case "Single": *(float*)d = from == "UInt64" ? (float)(ulong)v : (float)v; break;
            case "Double": *(double*)d = from == "UInt64" ? (double)(ulong)v : (double)v; break;
            default: *(long*)d = v; break;
        }
    }

    // the type element[], if the program names it anywhere (it is compiled
    // ahead of time: no type is made at run time); 0 = none
    internal static long ArrayTypeOf(long element, int rank = 1)
    {
        long end = RawObject.ArrayTypes(1);
        for (long d = RawObject.ArrayTypes(0) - TYPE_REFLECTION; d < end; d += ATYPE_END - TYPE_REFLECTION)
            if (*(long*)d == element && *(long*)(d + ATYPE_RANK) == rank)
                return d;
        return 0;
    }

    public static Array CreateInstance(Type elementType, int length)
    {
        NotNull(elementType, "elementType");
        if (length < 0)
            throw new ArgumentOutOfRangeException("length", "Non-negative number required.");
        long element = RawObject.DescriptorOf(elementType);
        long kind = ArrayTypeOf(element);
        if (kind == 0)
            throw new NotSupportedException("The type " + elementType + "[] is not in this program.");
        long size = *(long*)(kind + ATYPE_REDUCED) == 0 ? 8 : *(long*)(element + TYPE_VALUE_SIZE);
        if (size * length > 0x7FFFFFC7)
            throw new OutOfMemoryException("Array dimensions exceeded supported range.");
        // the block starts with the length and the type; the elements follow
        object block = RawObject.NewRaw((uint)length | kind << 32, (int)(size * length) + ARR_HEADER, 0);
        return RawObject.ArrayAt(RawObject.AddressOf(block) + ARR_HEADER);
    }

    public static Array CreateInstance(Type elementType, int length1, int length2) { return CreateInstance(elementType, new[] { length1, length2 }); }
    public static Array CreateInstance(Type elementType, int length1, int length2, int length3) { return CreateInstance(elementType, new[] { length1, length2, length3 }); }

    public static Array CreateInstance(Type elementType, params int[] lengths)
    {
        NotNull(elementType, "elementType");
        NotNull(lengths, "lengths");
        if (lengths.Length == 0)
            throw new ArgumentException("Must provide at least one rank.");
        if (lengths.Length == 1)
            return CreateInstance(elementType, lengths[0]);
        long count = 1;
        for (int i = 0; i < lengths.Length; i++)
        {
            if (lengths[i] < 0)
                throw new ArgumentOutOfRangeException("lengths[" + i.ToString() + "]", "Non-negative number required.");
            count = MdArray.Count(count, lengths[i]);
        }
        long element = RawObject.DescriptorOf(elementType);
        long kind = ArrayTypeOf(element, lengths.Length);
        if (kind == 0)
            throw new NotSupportedException("The type " + elementType + "[" + new string(',', lengths.Length - 1) + "] is not in this program.");
        int size = *(long*)(kind + ATYPE_REDUCED) == 0 ? 8 : (int)*(long*)(element + TYPE_VALUE_SIZE);
        Array made = RawObject.ArrayAt(MdArray.Make(kind, count, size, lengths.Length));
        for (int i = 0; i < lengths.Length; i++)
            MdArray.Lengths(made, size)[i] = lengths[i];
        return made;
    }

    public static object? GetValue(Array self, long index) { return GetValue(self, checked((int)index)); }
    public static void SetValue(Array self, object? value, long index) { SetValue(self, value, checked((int)index)); }

    public static int GetLength(Array self, int dimension)
    {
        int rank = RankOf(self);
        if ((uint)dimension >= (uint)rank)
            throw new IndexOutOfRangeException("Array does not have that many dimensions.");
        return rank == 1 ? self.Length : MdArray.Lengths(self, ElementSize(self))[dimension];
    }

    public static int GetLowerBound(Array self, int dimension)
    {
        GetLength(self, dimension);
        return 0;
    }

    public static int GetUpperBound(Array self, int dimension) { return GetLength(self, dimension) - 1; }
    public static long get_LongLength(Array self) { return self.Length; }
    public static int get_MaxLength() { return 0x7FFFFFC7; }
    public static bool get_IsReadOnly(Array self) { return false; }
    public static bool get_IsFixedSize(Array self) { return true; }
    public static bool get_IsSynchronized(Array self) { return false; }
    public static object get_SyncRoot(Array self) { return self; }

    public static IEnumerator GetEnumerator(Array self)
    {
        NotNull(self, "array");
        return new ArrayEnumerator(self);
    }

    public static void CopyTo(Array self, Array array, int index)
    {
        NotNull(array, "destinationArray");
        Copy(self, 0, array, index, self.Length);
    }

    /// <summary>A new array of the same type with the same elements.</summary>
    public static object Clone(Array self)
    {
        int rank = RankOf(self);
        if (rank > 1)
        {
            int size = ElementSize(self);
            long p = MdArray.Make(Kind(self), self.Length, size, rank);
            Array made = RawObject.ArrayAt(p);
            Move((byte*)RawObject.AddressOf(self), (byte*)p, (long)self.Length * size);
            for (int i = 0; i < rank; i++)
                MdArray.Lengths(made, size)[i] = MdArray.Lengths(self, size)[i];
            return made;
        }
        object copy = NewArrayLike(self, self.Length);
        Move((byte*)RawObject.AddressOf(self), (byte*)RawObject.AddressOf(copy), (long)self.Length * ElementSize(self));
        return copy;
    }

    // a new array of self's type (as newarr makes one: X64CodeGenerator)
    private static object NewArrayLike(Array self, int length)
    {
        long bytes = (long)length * ElementSize(self);
        if (bytes > 0x7FFFFFC7)
            throw new OutOfMemoryException();
        // the block starts 8 bytes before the first element
        object raw = RawObject.NewRaw(0, (int)bytes + ARR_HEADER, 0);
        if (raw == null)
            throw new OutOfMemoryException();
        long block = RawObject.AddressOf(raw);
        *(int*)(block + CorlibObject.GcLayout) = *(int*)(RawObject.AddressOf(self) - ARR_HEADER + CorlibObject.GcLayout);     // the collector's layout: self's
        *(int*)block = length;
        *(int*)(block + ARR_HEADER + ARR_TYPE) = *(int*)(RawObject.AddressOf(self) + ARR_TYPE);
        return RawObject.ObjectAt(block + ARR_HEADER);
    }

    public static void Copy(Array sourceArray, Array destinationArray, int length)
    {
        Copy(sourceArray, 0, destinationArray, 0, length);
    }

    public static void Copy(Array sourceArray, Array destinationArray, long length)
    {
        Copy(sourceArray, 0, destinationArray, 0, checked((int)length));
    }

    public static void Copy(Array sourceArray, long sourceIndex, Array destinationArray, long destinationIndex, long length)
    {
        Copy(sourceArray, checked((int)sourceIndex), destinationArray, checked((int)destinationIndex), checked((int)length));
    }

    public static void ConstrainedCopy(Array sourceArray, int sourceIndex, Array destinationArray, int destinationIndex, int length)
    {
        Copy(sourceArray, sourceIndex, destinationArray, destinationIndex, length);
    }

    public static void Copy(Array sourceArray, int sourceIndex, Array destinationArray, int destinationIndex, int length)
    {
        NotNull(sourceArray, "sourceArray");
        NotNull(destinationArray, "destinationArray");
        if (length < 0)
            throw new ArgumentOutOfRangeException("length", "Non-negative number required.");
        if (sourceIndex < 0)
            throw new ArgumentOutOfRangeException("sourceIndex", "Index was out of range.");
        if (destinationIndex < 0)
            throw new ArgumentOutOfRangeException("destinationIndex", "Index was out of range.");
        if (length > sourceArray.Length - sourceIndex)
            throw new ArgumentException("Source array was not long enough. Check the source index, length, and the array's lower bounds.", "sourceArray");
        if (length > destinationArray.Length - destinationIndex)
            throw new ArgumentException("Destination array was not long enough. Check the destination index, length, and the array's lower bounds.", "destinationArray");
        long sk = Kind(sourceArray), dk = Kind(destinationArray);
        long reduced = *(long*)(sk + ATYPE_REDUCED);
        int size = ElementSize(sourceArray);
        byte* from = (byte*)RawObject.AddressOf(sourceArray) + (long)sourceIndex * size;
        if (sk == dk || (reduced != 0 && reduced == *(long*)(dk + ATYPE_REDUCED)))
        {
            Move(from, (byte*)RawObject.AddressOf(destinationArray) + (long)destinationIndex * size, (long)length * size);
            return;
        }
        if (reduced == 0 && HoldsReferences(destinationArray))
        {
            // each reference is checked against the target's element type; what
            // was copied before a wrong one stays, as in .NET. (The same array
            // is always the same type: no overlap here.)
            long* s = (long*)from;
            long* d = (long*)RawObject.AddressOf(destinationArray) + destinationIndex;
            long want = Element(destinationArray);
            for (int i = 0; i < length; i++)
            {
                if (s[i] != 0 && RawObject.IsInstance(RawObject.ObjectAt(s[i]), want) == null)
                    throw new InvalidCastException("At least one element in the source array could not be cast down to the destination array type.");
                d[i] = s[i];
            }
            return;
        }
        // values into an object[] (boxed), objects into a value array (unboxed)
        if (reduced == 0 || HoldsReferences(destinationArray))
        {
            if (reduced != 0 && length > 0 && RawObject.IsInstance(ValueAt(sourceArray, sourceIndex)!, Element(destinationArray)) == null)
                throw new ArrayTypeMismatchException("Source array type cannot be assigned to destination array type.");
            for (int i = 0; i < length; i++)
            {
                object? v = ValueAt(sourceArray, sourceIndex + i);
                if (reduced == 0 && v == null)
                    throw new InvalidCastException("At least one element in the source array could not be cast down to the destination array type.");
                SetAt(destinationArray, v, destinationIndex + i);
            }
            return;
        }
        // int[] to long[]: each is widened
        string a = Name(Element(sourceArray)), b = Name(Element(destinationArray));
        if (!Widens(a, b))
            throw new ArrayTypeMismatchException("Source array type cannot be assigned to destination array type.");
        int to = ElementSize(destinationArray);
        byte* into = (byte*)RawObject.AddressOf(destinationArray) + (long)destinationIndex * to;
        for (int i = 0; i < length; i++)
            Widen(from + (long)i * size, a, into + (long)i * to, b);
    }

    public static void Clear(Array array)
    {
        NotNull(array, "array");
        Clear(array, 0, array.Length);
    }

    public static void Clear(Array array, int index, int length)
    {
        NotNull(array, "array");
        if (index < 0 || length < 0 || index > array.Length - length)
            throw new IndexOutOfRangeException();
        int size = ElementSize(array);
        byte* at = (byte*)RawObject.AddressOf(array) + (long)index * size;
        long n = (long)length * size;
        while (n >= 8)
        {
            *(long*)at = 0;
            at += 8;
            n -= 8;
        }
        while (n > 0)
        {
            *at = 0;
            at++;
            n--;
        }
    }

    public static void Resize<T>(ref T[]? array, int newSize)
    {
        if (newSize < 0)
            throw new ArgumentOutOfRangeException("newSize", "Non-negative number required.");
        T[]? old = array;
        if (old == null)
        {
            array = new T[newSize];
            return;
        }
        if (old.Length == newSize)
            return;
        T[] n = new T[newSize];
        Copy(old, 0, n, 0, old.Length < newSize ? old.Length : newSize);
        array = n;
    }

    // ---- searching

    public static int IndexOf<T>(T[] array, T value)
    {
        NotNull(array, "array");
        return Search.First<T>(array, value, 0, array.Length);
    }

    public static int IndexOf<T>(T[] array, T value, int startIndex)
    {
        NotNull(array, "array");
        return IndexOf<T>(array, value, startIndex, array.Length - startIndex);
    }

    public static int IndexOf<T>(T[] array, T value, int startIndex, int count)
    {
        NotNull(array, "array");
        if ((uint)startIndex > (uint)array.Length)
            throw new ArgumentOutOfRangeException("startIndex");
        if ((uint)count > (uint)(array.Length - startIndex))
            throw new ArgumentOutOfRangeException("count");
        return Search.First<T>(array, value, startIndex, count);
    }

    public static int LastIndexOf<T>(T[] array, T value)
    {
        NotNull(array, "array");
        return Search.Last<T>(array, value, array.Length - 1, array.Length);
    }

    public static int LastIndexOf<T>(T[] array, T value, int startIndex)
    {
        NotNull(array, "array");
        return LastIndexOf<T>(array, value, startIndex, array.Length == 0 ? 0 : startIndex + 1);
    }

    public static int LastIndexOf<T>(T[] array, T value, int startIndex, int count)
    {
        NotNull(array, "array");
        if (array.Length == 0)
        {
            if (startIndex != -1 && startIndex != 0)
                throw new ArgumentOutOfRangeException("startIndex");
            if (count != 0)
                throw new ArgumentOutOfRangeException("count");
            return -1;
        }
        if ((uint)startIndex >= (uint)array.Length)
            throw new ArgumentOutOfRangeException("startIndex");
        if (count < 0 || startIndex - count + 1 < 0)
            throw new ArgumentOutOfRangeException("count");
        return Search.Last<T>(array, value, startIndex, count);
    }

    public static int IndexOf(Array array, object? value)
    {
        NotNull(array, "array");
        return SzArrayObject.IndexOf(array, value);
    }

    public static T? Find<T>(T[] array, Predicate<T> match)
    {
        int i = FindIndex<T>(array, match);
        if (i < 0)
            return default;
        return array[i];
    }

    public static T? FindLast<T>(T[] array, Predicate<T> match)
    {
        int i = FindLastIndex<T>(array, match);
        if (i < 0)
            return default;
        return array[i];
    }

    public static T[] FindAll<T>(T[] array, Predicate<T> match)
    {
        NotNull(array, "array");
        NotNull(match, "match");
        System.Collections.Generic.List<T> l = new System.Collections.Generic.List<T>();
        for (int i = 0; i < array.Length; i++)
            if (match(array[i]))
                l.Add(array[i]);
        return l.ToArray();
    }

    public static int FindIndex<T>(T[] array, Predicate<T> match)
    {
        NotNull(array, "array");
        return FindIndex<T>(array, 0, array.Length, match);
    }

    public static int FindIndex<T>(T[] array, int startIndex, Predicate<T> match)
    {
        NotNull(array, "array");
        return FindIndex<T>(array, startIndex, array.Length - startIndex, match);
    }

    public static int FindIndex<T>(T[] array, int startIndex, int count, Predicate<T> match)
    {
        NotNull(array, "array");
        if (startIndex < 0 || startIndex > array.Length)
            throw new ArgumentOutOfRangeException("startIndex");
        if (count < 0 || startIndex > array.Length - count)
            throw new ArgumentOutOfRangeException("count");
        NotNull(match, "match");
        for (int i = startIndex; i < startIndex + count; i++)
            if (match(array[i]))
                return i;
        return -1;
    }

    public static int FindLastIndex<T>(T[] array, Predicate<T> match)
    {
        NotNull(array, "array");
        NotNull(match, "match");
        for (int i = array.Length - 1; i >= 0; i--)
            if (match(array[i]))
                return i;
        return -1;
    }

    public static bool Exists<T>(T[] array, Predicate<T> match)
    {
        return FindIndex<T>(array, match) >= 0;
    }

    public static bool TrueForAll<T>(T[] array, Predicate<T> match)
    {
        NotNull(array, "array");
        NotNull(match, "match");
        for (int i = 0; i < array.Length; i++)
            if (!match(array[i]))
                return false;
        return true;
    }

    public static void ForEach<T>(T[] array, Action<T> action)
    {
        NotNull(array, "array");
        NotNull(action, "action");
        for (int i = 0; i < array.Length; i++)
            action(array[i]);
    }

    public static TOutput[] ConvertAll<TInput, TOutput>(TInput[] array, Converter<TInput, TOutput> converter)
    {
        NotNull(array, "array");
        NotNull(converter, "converter");
        TOutput[] r = new TOutput[array.Length];
        for (int i = 0; i < array.Length; i++)
            r[i] = converter(array[i]);
        return r;
    }

    public static ReadOnlyCollection<T> AsReadOnly<T>(T[] array)
    {
        NotNull(array, "array");
        return new ReadOnlyCollection<T>(array);
    }

    public static void Fill<T>(T[] array, T value)
    {
        NotNull(array, "array");
        for (int i = 0; i < array.Length; i++)
            array[i] = value;
    }

    public static void Fill<T>(T[] array, T value, int startIndex, int count)
    {
        NotNull(array, "array");
        if ((uint)startIndex > (uint)array.Length)
            throw new ArgumentOutOfRangeException("startIndex");
        if ((uint)count > (uint)(array.Length - startIndex))
            throw new ArgumentOutOfRangeException("count");
        for (int i = startIndex; i < startIndex + count; i++)
            array[i] = value;
    }

    public static void Reverse<T>(T[] array)
    {
        NotNull(array, "array");
        Search.Reverse<T>(array, 0, array.Length);
    }

    public static void Reverse<T>(T[] array, int index, int length)
    {
        NotNull(array, "array");
        Range(array.Length, index, length);
        Search.Reverse<T>(array, index, length);
    }

    public static void Reverse(Array array)
    {
        NotNull(array, "array");
        for (int i = 0, j = array.Length - 1; i < j; i++, j--)
        {
            object? t = GetValue(array, i);
            SetValue(array, GetValue(array, j), i);
            SetValue(array, t, j);
        }
    }

    // ---- order

    public static int BinarySearch<T>(T[] array, T value)
    {
        NotNull(array, "array");
        return Search.Binary<T>(array, 0, array.Length, value, null);
    }

    public static int BinarySearch<T>(T[] array, T value, IComparer<T>? comparer)
    {
        NotNull(array, "array");
        return Search.Binary<T>(array, 0, array.Length, value, comparer);
    }

    public static int BinarySearch<T>(T[] array, int index, int length, T value)
    {
        return BinarySearch<T>(array, index, length, value, null);
    }

    public static int BinarySearch<T>(T[] array, int index, int length, T value, IComparer<T>? comparer)
    {
        NotNull(array, "array");
        Range(array.Length, index, length);
        return Search.Binary<T>(array, index, length, value, comparer);
    }

    public static void Sort<T>(T[] array)
    {
        NotNull(array, "array");
        new Sorter<T>(null, null).Sort(array, 0, array.Length);
    }

    public static void Sort<T>(T[] array, IComparer<T>? comparer)
    {
        NotNull(array, "array");
        new Sorter<T>(comparer, null).Sort(array, 0, array.Length);
    }

    public static void Sort<T>(T[] array, Comparison<T> comparison)
    {
        NotNull(array, "array");
        NotNull(comparison, "comparison");
        new Sorter<T>(null, comparison).Sort(array, 0, array.Length);
    }

    public static void Sort<T>(T[] array, int index, int length)
    {
        Sort<T>(array, index, length, null);
    }

    public static void Sort<T>(T[] array, int index, int length, IComparer<T>? comparer)
    {
        NotNull(array, "array");
        Range(array.Length, index, length);
        new Sorter<T>(comparer, null).Sort(array, index, length);
    }

    public static void Sort<TKey, TValue>(TKey[] keys, TValue[]? items)
    {
        Sort<TKey, TValue>(keys, items, null);
    }

    public static void Sort<TKey, TValue>(TKey[] keys, TValue[]? items, IComparer<TKey>? comparer)
    {
        NotNull(keys, "keys");
        Sort<TKey, TValue>(keys, items, 0, keys.Length, comparer);
    }

    public static void Sort<TKey, TValue>(TKey[] keys, TValue[]? items, int index, int length)
    {
        Sort<TKey, TValue>(keys, items, index, length, null);
    }

    public static void Sort<TKey, TValue>(TKey[] keys, TValue[]? items, int index, int length, IComparer<TKey>? comparer)
    {
        NotNull(keys, "keys");
        Range(keys.Length, index, length);
        if (items != null && index > items.Length - length)
            throw new ArgumentException("Offset and length were out of bounds for the array.");
        if (items == null)
            new Sorter<TKey>(comparer, null).Sort(keys, index, length);
        else
            new PairSorter<TKey, TValue>(new Sorter<TKey>(comparer, null), keys, items).Sort(index, length);
    }
}
