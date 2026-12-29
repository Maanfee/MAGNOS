// System.BitConverter and System.Numerics.BitOperations, System.Buffer.

namespace M12.CoreLib.Bcl
{
    public static unsafe class CorlibBitConverter
    {
        public static readonly bool IsLittleEndian = true;

        public static long DoubleToInt64Bits(double value) { return *(long*)&value; }
        public static ulong DoubleToUInt64Bits(double value) { return *(ulong*)&value; }
        public static double Int64BitsToDouble(long value) { return *(double*)&value; }
        public static double UInt64BitsToDouble(ulong value) { return *(double*)&value; }
        public static int SingleToInt32Bits(float value) { return *(int*)&value; }
        public static uint SingleToUInt32Bits(float value) { return *(uint*)&value; }
        public static float Int32BitsToSingle(int value) { return *(float*)&value; }
        public static float UInt32BitsToSingle(uint value) { return *(float*)&value; }

        private static byte[] Bytes(long v, int n)
        {
            byte[] b = new byte[n];
            for (int i = 0; i < n; i++)
                b[i] = (byte)(v >> (8 * i));
            return b;
        }

        public static byte[] GetBytes(bool value) { return Bytes(value ? 1 : 0, 1); }
        public static byte[] GetBytes(char value) { return Bytes(value, 2); }
        public static byte[] GetBytes(short value) { return Bytes(value, 2); }
        public static byte[] GetBytes(ushort value) { return Bytes(value, 2); }
        public static byte[] GetBytes(int value) { return Bytes(value, 4); }
        public static byte[] GetBytes(uint value) { return Bytes(value, 4); }
        public static byte[] GetBytes(long value) { return Bytes(value, 8); }
        public static byte[] GetBytes(ulong value) { return Bytes((long)value, 8); }
        public static byte[] GetBytes(float value) { return Bytes(*(int*)&value, 4); }
        public static byte[] GetBytes(double value) { return Bytes(*(long*)&value, 8); }

        private static ulong Read(byte[] value, int startIndex, int n)
        {
            if (value == null)
                throw new ArgumentNullException("value");
            if ((uint)startIndex >= (uint)value.Length)
                throw new ArgumentOutOfRangeException("startIndex", "Index was out of range. Must be non-negative and less than the size of the collection.");
            if (startIndex > value.Length - n)
                throw new ArgumentException("Destination array is not long enough to copy all the items in the collection. Check array index and length.", "value");
            ulong v = 0;
            for (int i = 0; i < n; i++)
                v |= (ulong)value[startIndex + i] << (8 * i);
            return v;
        }

        public static bool ToBoolean(byte[] value, int startIndex) { return Read(value, startIndex, 1) != 0; }
        public static char ToChar(byte[] value, int startIndex) { return (char)Read(value, startIndex, 2); }
        public static short ToInt16(byte[] value, int startIndex) { return (short)Read(value, startIndex, 2); }
        public static ushort ToUInt16(byte[] value, int startIndex) { return (ushort)Read(value, startIndex, 2); }
        public static int ToInt32(byte[] value, int startIndex) { return (int)Read(value, startIndex, 4); }
        public static uint ToUInt32(byte[] value, int startIndex) { return (uint)Read(value, startIndex, 4); }
        public static long ToInt64(byte[] value, int startIndex) { return (long)Read(value, startIndex, 8); }
        public static ulong ToUInt64(byte[] value, int startIndex) { return Read(value, startIndex, 8); }
        public static float ToSingle(byte[] value, int startIndex) { return Int32BitsToSingle((int)Read(value, startIndex, 4)); }
        public static double ToDouble(byte[] value, int startIndex) { return Int64BitsToDouble((long)Read(value, startIndex, 8)); }

        public static string ToString(byte[] value) { return ToString(value, 0, value == null ? 0 : value.Length); }
        public static string ToString(byte[] value, int startIndex) { return ToString(value, startIndex, value == null ? 0 : value.Length - startIndex); }

        public static string ToString(byte[] value, int startIndex, int length)
        {
            if (value == null)
                throw new ArgumentNullException("value");
            if (startIndex < 0 || (startIndex >= value.Length && startIndex > 0))
                throw new ArgumentOutOfRangeException("startIndex", "Index was out of range. Must be non-negative and less than the size of the collection.");
            if (length < 0)
                throw new ArgumentOutOfRangeException("length", "Non-negative number required.");
            if (startIndex > value.Length - length)
                throw new ArgumentException("Destination array is not long enough to copy all the items in the collection. Check array index and length.", "value");
            System.Text.StringBuilder b = new System.Text.StringBuilder(length * 3);
            for (int i = 0; i < length; i++)
            {
                if (i > 0)
                    b.Append('-');
                b.Append(value[startIndex + i].ToString("X2"));
            }
            return b.ToString();
        }
    }

    public static class CorlibBuffer
    {
        public static void BlockCopy(Array src, int srcOffset, Array dst, int dstOffset, int count)
        {
            CorlibArray.BlockCopy(src, srcOffset, dst, dstOffset, count);
        }

        public static unsafe byte GetByte(Array array, int index) { return *ByteOf(array, index); }
        public static unsafe void SetByte(Array array, int index, byte value) { *ByteOf(array, index) = value; }

        private static unsafe byte* ByteOf(Array array, int index)
        {
            if ((uint)index >= (uint)ByteLength(array))
                throw new ArgumentOutOfRangeException("index");
            return (byte*)RawObject.AddressOf(array) + index;
        }

        public static int ByteLength(Array array)
        {
            if (array == null)
                throw new ArgumentNullException("array");
            return CorlibArray.ByteLength(array);
        }
    }
}

namespace M12.CoreLib.Bcl.Numerics
{
    public static class CorlibBitOperations
    {
        public static int PopCount(uint value) { return Bits.PopCount(value); }
        public static int PopCount(ulong value) { return Bits.PopCount(value); }
        public static int LeadingZeroCount(uint value) { return Bits.LeadingZeros(value) - 32; }
        public static int LeadingZeroCount(ulong value) { return Bits.LeadingZeros(value); }
        public static int TrailingZeroCount(int value) { return value == 0 ? 32 : Bits.TrailingZeros((uint)value); }
        public static int TrailingZeroCount(uint value) { return value == 0 ? 32 : Bits.TrailingZeros(value); }
        public static int TrailingZeroCount(long value) { return value == 0 ? 64 : Bits.TrailingZeros((ulong)value); }
        public static int TrailingZeroCount(ulong value) { return value == 0 ? 64 : Bits.TrailingZeros(value); }
        public static int Log2(uint value) { return value == 0 ? 0 : 63 - Bits.LeadingZeros(value); }
        public static int Log2(ulong value) { return value == 0 ? 0 : 63 - Bits.LeadingZeros(value); }
        public static bool IsPow2(int value) { return value > 0 && (value & (value - 1)) == 0; }
        public static bool IsPow2(uint value) { return value != 0 && (value & (value - 1)) == 0; }
        public static bool IsPow2(long value) { return value > 0 && (value & (value - 1)) == 0; }
        public static bool IsPow2(ulong value) { return value != 0 && (value & (value - 1)) == 0; }
        public static uint RotateLeft(uint value, int offset) { return (value << offset) | (value >> (32 - offset)); }
        public static ulong RotateLeft(ulong value, int offset) { return (value << offset) | (value >> (64 - offset)); }
        public static uint RotateRight(uint value, int offset) { return (value >> offset) | (value << (32 - offset)); }
        public static ulong RotateRight(ulong value, int offset) { return (value >> offset) | (value << (64 - offset)); }

        public static uint RoundUpToPowerOf2(uint value)
        {
            if (value == 0 || value > 0x80000000)
                return 0;
            return value == 1 ? 1 : 1u << (32 - LeadingZeroCount(value - 1));
        }

        public static ulong RoundUpToPowerOf2(ulong value)
        {
            if (value == 0 || value > 0x8000000000000000)
                return 0;
            return value == 1 ? 1 : 1ul << (64 - LeadingZeroCount(value - 1));
        }
    }
}
