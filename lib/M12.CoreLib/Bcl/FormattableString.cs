// System.FormattableString and what $"..." of that type is lowered to;
// System.TypeCode.

namespace M12.CoreLib.Bcl
{
    public abstract class FormattableString : IFormattable
    {
        public abstract string Format { get; }
        public abstract object?[] GetArguments();
        public abstract int ArgumentCount { get; }
        public abstract object? GetArgument(int index);
        public abstract string ToString(IFormatProvider? formatProvider);
        string IFormattable.ToString(string? ignored, IFormatProvider? formatProvider) { return ToString(formatProvider); }

        public static string Invariant(FormattableString formattable)
        {
            if (formattable == null)
                throw new ArgumentNullException("formattable");
            return formattable.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public static string CurrentCulture(FormattableString formattable) { return Invariant(formattable); }
        public override string ToString() { return ToString(System.Globalization.CultureInfo.CurrentCulture); }
    }

    public enum TypeCode
    {
        Empty = 0,
        Object = 1,
        DBNull = 2,
        Boolean = 3,
        Char = 4,
        SByte = 5,
        Byte = 6,
        Int16 = 7,
        UInt16 = 8,
        Int32 = 9,
        UInt32 = 10,
        Int64 = 11,
        UInt64 = 12,
        Single = 13,
        Double = 14,
        Decimal = 15,
        DateTime = 16,
        String = 18
    }
}

namespace M12.CoreLib.Bcl.Runtime.CompilerServices
{
    public static class FormattableStringFactory
    {
        public static System.FormattableString Create(string format, params object?[] arguments)
        {
            if (format == null)
                throw new ArgumentNullException("format");
            if (arguments == null)
                throw new ArgumentNullException("arguments");
            return new Holes(format, arguments);
        }

        private sealed class Holes : System.FormattableString
        {
            private readonly string format;
            private readonly object?[] arguments;

            internal Holes(string format, object?[] arguments)
            {
                this.format = format;
                this.arguments = arguments;
            }

            public override string Format { get { return format; } }
            public override object?[] GetArguments() { return arguments; }
            public override int ArgumentCount { get { return arguments.Length; } }
            public override object? GetArgument(int index) { return arguments[index]; }
            public override string ToString(IFormatProvider? formatProvider) { return string.Format(formatProvider, format, arguments); }
        }
    }
}
