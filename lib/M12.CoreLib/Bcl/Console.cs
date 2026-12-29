// System.Console (C# roadmap 4.1): the program's standard streams, UTF-8, and
// what a terminal's escapes do. (M12.User's own Console is the system
// programs'.)

namespace M12.CoreLib.Bcl;

using System.IO;
using System.Text;

public enum ConsoleColor
{
    Black = 0,
    DarkBlue = 1,
    DarkGreen = 2,
    DarkCyan = 3,
    DarkRed = 4,
    DarkMagenta = 5,
    DarkYellow = 6,
    Gray = 7,
    DarkGray = 8,
    Blue = 9,
    Green = 10,
    Cyan = 11,
    Red = 12,
    Magenta = 13,
    Yellow = 14,
    White = 15
}

public static class Console
{
    // one thread's Write never mixes with another's
    private sealed class Locked : TextWriter
    {
        private readonly TextWriter to;
        internal Locked(TextWriter to) { this.to = to; }
        public override Encoding Encoding { get { return to.Encoding; } }
        public override void Write(char value) { lock (this) to.Write(value); }
        public override void Write(char[] buffer, int index, int count) { lock (this) to.Write(buffer, index, count); }
        public override void Write(string? value) { lock (this) to.Write(value); }
        public override void Flush() { lock (this) to.Flush(); }
    }

    private static readonly object gate = new object();
    private static TextWriter? output;
    private static TextWriter? error;
    private static TextReader? input;
    private static ConsoleColor fore = ConsoleColor.Gray;
    private static ConsoleColor back = ConsoleColor.Black;

    private static TextWriter Writer(int fd)
    {
        StreamWriter w = new StreamWriter(new M12.CoreLib.Bcl.IO.FileStream(fd, false, 1), new UTF8Encoding(false), 1024);
        w.AutoFlush = true;
        return new Locked(w);
    }

    public static TextWriter Out
    {
        get
        {
            if (output == null)
                lock (gate)
                    output ??= Writer(1);
            return output;
        }
    }

    public static TextWriter Error
    {
        get
        {
            if (error == null)
                lock (gate)
                    error ??= Writer(2);
            return error;
        }
    }

    public static TextReader In
    {
        get
        {
            if (input == null)
                lock (gate)
                    input ??= new StreamReader(new M12.CoreLib.Bcl.IO.FileStream(0, true, 1), new UTF8Encoding(false));
            return input;
        }
    }

    public static void SetOut(TextWriter newOut) { output = newOut ?? throw new ArgumentNullException("newOut"); }
    public static void SetError(TextWriter newError) { error = newError ?? throw new ArgumentNullException("newError"); }
    public static void SetIn(TextReader newIn) { input = newIn ?? throw new ArgumentNullException("newIn"); }
    public static Stream OpenStandardInput() { return new M12.CoreLib.Bcl.IO.FileStream(0, true, 1); }
    public static Stream OpenStandardOutput() { return new M12.CoreLib.Bcl.IO.FileStream(1, false, 1); }
    public static Stream OpenStandardError() { return new M12.CoreLib.Bcl.IO.FileStream(2, false, 1); }
    public static Encoding OutputEncoding { get { return Encoding.UTF8; } }
    public static Encoding InputEncoding { get { return Encoding.UTF8; } }

    public static int Read() { return In.Read(); }
    public static string? ReadLine() { return In.ReadLine(); }

    // ---- the terminal

    private static void Colour(string what, ConsoleColor c)
    {
        if ((uint)c > 15)
            throw new ArgumentException("The ConsoleColor enum value was not defined on that enum. Please use a defined color from the enum.");
        Out.Write("\x1b[" + what + ";5;" + ((int)c).ToString() + "m");
    }

    public static ConsoleColor ForegroundColor
    {
        get { return fore; }
        set { Colour("38", value); fore = value; }
    }

    public static ConsoleColor BackgroundColor
    {
        get { return back; }
        set { Colour("48", value); back = value; }
    }

    public static void ResetColor()
    {
        fore = ConsoleColor.Gray;
        back = ConsoleColor.Black;
        Out.Write("\x1b[0m");
    }

    public static void Clear() { Out.Write("\x1b[2J\x1b[H"); }

    public static void SetCursorPosition(int left, int top)
    {
        if (left < 0)
            throw new ArgumentOutOfRangeException("left", "The value must be greater than or equal to zero and less than the console's buffer size in that dimension.");
        if (top < 0)
            throw new ArgumentOutOfRangeException("top", "The value must be greater than or equal to zero and less than the console's buffer size in that dimension.");
        Out.Write("\x1b[" + (top + 1) + ";" + (left + 1) + "H");
    }

    // ---- writing

    public static void WriteLine() { Out.WriteLine(); }
    public static void Write(bool value) { Out.Write(value); }
    public static void Write(char value) { Out.Write(value); }
    public static void Write(char[]? buffer) { Out.Write(buffer); }
    public static void Write(int value) { Out.Write(value); }
    public static void Write(uint value) { Out.Write(value); }
    public static void Write(long value) { Out.Write(value); }
    public static void Write(ulong value) { Out.Write(value); }
    public static void Write(float value) { Out.Write(value); }
    public static void Write(double value) { Out.Write(value); }
    public static void Write(object? value) { Out.Write(value); }
    public static void Write(string? value) { Out.Write(value); }
    public static void Write(char[] buffer, int index, int count) { Out.Write(buffer, index, count); }
    public static void Write(string format, object? arg0) { Out.Write(format, arg0); }
    public static void Write(string format, object? arg0, object? arg1) { Out.Write(format, arg0, arg1); }
    public static void Write(string format, object? arg0, object? arg1, object? arg2) { Out.Write(format, arg0, arg1, arg2); }
    public static void Write(string format, params object?[]? arg) { Out.Write(format, arg!); }
    public static void WriteLine(bool value) { Out.WriteLine(value); }
    public static void WriteLine(char value) { Out.WriteLine(value); }
    public static void WriteLine(char[]? buffer) { Out.WriteLine(buffer); }
    public static void WriteLine(int value) { Out.WriteLine(value); }
    public static void WriteLine(uint value) { Out.WriteLine(value); }
    public static void WriteLine(long value) { Out.WriteLine(value); }
    public static void WriteLine(ulong value) { Out.WriteLine(value); }
    public static void WriteLine(float value) { Out.WriteLine(value); }
    public static void WriteLine(double value) { Out.WriteLine(value); }
    public static void WriteLine(object? value) { Out.WriteLine(value); }
    public static void WriteLine(string? value) { Out.WriteLine(value); }
    public static void WriteLine(char[] buffer, int index, int count) { Out.WriteLine(buffer, index, count); }
    public static void WriteLine(string format, object? arg0) { Out.WriteLine(format, arg0); }
    public static void WriteLine(string format, object? arg0, object? arg1) { Out.WriteLine(format, arg0, arg1); }
    public static void WriteLine(string format, object? arg0, object? arg1, object? arg2) { Out.WriteLine(format, arg0, arg1, arg2); }
    public static void WriteLine(string format, params object?[]? arg) { Out.WriteLine(format, arg!); }
}
