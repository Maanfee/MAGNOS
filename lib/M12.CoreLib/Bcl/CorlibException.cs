// Exception's texts (C# roadmap 4.1). An exception is header, message (+8) and
// inner exception (+16); the constructors that take a parameter's (or a
// disposed object's) name keep it in the inner exception's place - none of them
// takes both (compiler/M12.AOT/Common/Metadata/CorlibCalls.cs m12_rt_ex_ctor_*).
//
// The compiler binds Exception.Message and Exception.ToString to MessageOf and
// TextOf in a unit that has them; a class that overrides Message is asked
// through its slot. Magnos records no stack trace: ToString is what .NET gives
// for an exception that was not thrown.

using static M12.Abi.ObjectABI;

namespace M12.CoreLib.Bcl;

public static unsafe class CorlibException
{
    private static object? Slot(Exception e, int at)
    {
        long r = *(long*)(RawObject.AddressOf(e) + at);
        return r == 0 ? null : RawObject.ObjectAt(r);
    }

    internal static string? NameIn(Exception e) { return Slot(e, EXC_INNER) as string; }

    internal static string MessageOf(Exception self)
    {
        string? message = Slot(self, EXC_MESSAGE) as string;
        string? name = NameIn(self);
        bool disposed = self is ObjectDisposedException;
        if (message == null)
            message = Standard(self);
        if (name == null || name.Length == 0)
            return message;
        return disposed ? message + "\nObject name: '" + name + "'." : message + " (Parameter '" + name + "')";
    }

    internal static string TextOf(Exception self)
    {
        string s = self.GetType().ToString();
        string m = self.Message;
        if (m != null && m.Length > 0)
            s = s + ": " + m;
        Exception? inner = self.InnerException;
        if (inner != null)
            s = s + "\n ---> " + inner.ToString() + "\n   --- End of inner exception stack trace ---";
        return s;
    }

    // what .NET says when the program gave no text: of the nearest corlib type
    private static string Standard(Exception self)
    {
        for (Type? t = self.GetType(); t != null; t = Parent(t))
        {
            string? s = Text(t.FullName!);
            if (s != null)
                return s;
        }
        return "Exception of type '" + self.GetType().ToString() + "' was thrown.";
    }

    private static Type? Parent(Type t)
    {
        long d = *(long*)(RawObject.DescriptorOf(t) + TYPE_PARENT);
        return d == 0 ? null : RawObject.TypeAt(d);
    }

    private static string? Text(string type)
    {
        switch (type)
        {
            case "System.ArgumentException": return "Value does not fall within the expected range.";
            case "System.ArgumentNullException": return "Value cannot be null.";
            case "System.ArgumentOutOfRangeException": return "Specified argument was out of the range of valid values.";
            case "System.ArithmeticException": return "Overflow or underflow in the arithmetic operation.";
            case "System.ArrayTypeMismatchException": return "Attempted to access an element as a type incompatible with the array.";
            case "System.DivideByZeroException": return "Attempted to divide by zero.";
            case "System.FormatException": return "One of the identified items was in an invalid format.";
            case "System.IndexOutOfRangeException": return "Index was outside the bounds of the array.";
            case "System.InvalidCastException": return "Specified cast is not valid.";
            case "System.InvalidOperationException": return "Operation is not valid due to the current state of the object.";
            case "System.Collections.Generic.KeyNotFoundException": return "The given key was not present in the dictionary.";
            case "System.MissingMethodException": return "Attempted to access a missing method.";
            case "System.MemberAccessException": return "Cannot access member.";
            case "System.NotImplementedException": return "The method or operation is not implemented.";
            case "System.NotSupportedException": return "Specified method is not supported.";
            case "System.NullReferenceException": return "Object reference not set to an instance of an object.";
            case "System.ObjectDisposedException": return "Cannot access a disposed object.";
            case "System.OutOfMemoryException": return "Insufficient memory to continue the execution of the program.";
            case "System.OverflowException": return "Arithmetic operation resulted in an overflow.";
            case "System.PlatformNotSupportedException": return "Operation is not supported on this platform.";
            case "System.RankException": return "Attempted to operate on an array with the incorrect number of dimensions.";
            case "System.Reflection.AmbiguousMatchException": return "Ambiguous match found.";
            case "System.Reflection.TargetInvocationException": return "Exception has been thrown by the target of an invocation.";
            case "System.Reflection.TargetParameterCountException": return "Number of parameters specified does not match the expected number.";
            case "System.SystemException": return "System error.";
            case "System.Threading.SynchronizationLockException": return "Object synchronization method was called from an unsynchronized block of code.";
            case "System.TimeoutException": return "The operation has timed out.";
            case "System.TypeLoadException": return "Failure has occurred while loading a type.";
            default: return null;
        }
    }
}

public static class CorlibArgumentException
{
    public static string? get_ParamName(ArgumentException self) { return CorlibException.NameIn(self); }
}

public static class CorlibObjectDisposedException
{
    public static string get_ObjectName(ObjectDisposedException self) { return CorlibException.NameIn(self) ?? ""; }
}
