using M12.AOT.IL;

namespace M12.AOT.Metadata;

/// <summary>What the compiler knows of corlib's types by their names: it has no
/// corlib to read (M12.CoreLib's classes stand for some of them). Tables only.</summary>
public static class CorlibTypes
{
    // the base type of a corlib type, both in System or below it
    private static readonly Dictionary<string, string> Parents = new()
    {
        ["ValueType"] = "Object", ["Enum"] = "ValueType", ["Exception"] = "Object", ["SystemException"] = "Exception",
        ["ArithmeticException"] = "SystemException", ["OverflowException"] = "ArithmeticException",
        ["DivideByZeroException"] = "ArithmeticException", ["IndexOutOfRangeException"] = "SystemException",
        ["NullReferenceException"] = "SystemException", ["InvalidCastException"] = "SystemException",
        ["InvalidOperationException"] = "SystemException", ["ArgumentException"] = "SystemException",
        ["ArgumentNullException"] = "ArgumentException", ["ArgumentOutOfRangeException"] = "ArgumentException",
        ["NotSupportedException"] = "SystemException", ["NotImplementedException"] = "SystemException",
        ["OutOfMemoryException"] = "SystemException", ["FormatException"] = "SystemException",
        ["KeyNotFoundException"] = "SystemException", ["Delegate"] = "Object", ["MulticastDelegate"] = "Delegate",
        ["Type"] = "Object", ["String"] = "Object", ["Array"] = "Object", ["ArrayTypeMismatchException"] = "SystemException",
        ["Int32"] = "ValueType", ["UInt32"] = "ValueType", ["Int64"] = "ValueType", ["UInt64"] = "ValueType",
        ["Int16"] = "ValueType", ["UInt16"] = "ValueType", ["Byte"] = "ValueType", ["SByte"] = "ValueType",
        ["Boolean"] = "ValueType", ["Char"] = "ValueType", ["IntPtr"] = "ValueType", ["UIntPtr"] = "ValueType",
        ["Single"] = "ValueType", ["Double"] = "ValueType",
        // reflection's exceptions (2.7), as .NET derives them
        ["ApplicationException"] = "Exception", ["TargetException"] = "ApplicationException",
        ["TargetInvocationException"] = "ApplicationException", ["TargetParameterCountException"] = "ApplicationException",
        ["AmbiguousMatchException"] = "SystemException", ["MemberAccessException"] = "SystemException",
        ["FieldAccessException"] = "MemberAccessException", ["MethodAccessException"] = "MemberAccessException",
        ["MissingMemberException"] = "MemberAccessException", ["MissingMethodException"] = "MissingMemberException",
        ["MissingFieldException"] = "MissingMemberException",
        // the threading library's (phase 3)
        ["ThreadStateException"] = "SystemException", ["SynchronizationLockException"] = "SystemException",
        ["ObjectDisposedException"] = "InvalidOperationException", ["TimeoutException"] = "SystemException",
    };

    // A corlib delegate type (Action, Func`2, ...) derives from
    // MulticastDelegate - its descriptor's parent says so (a
    // Delegate[]'s store check walks up to Delegate; it was Object).
    public static string? ParentOf(string name)
    {
        if (Parents.TryGetValue(name, out var p))
            return p;
        if (IsDelegateName(name) && name is not "Delegate" and not "MulticastDelegate")
            return "MulticastDelegate";
        // any other corlib exception: at least an Exception - its parent was
        // Object, so `catch (Exception)` let it through
        if (name.EndsWith("Exception", StringComparison.Ordinal))
            return "Exception";
        return null;
    }

    /// <summary>Exception, SystemException, ... - any external exception type.</summary>
    public static bool IsExceptionName(string name)
    {
        string? n = name;
        for (int guard = 0; n != null && guard < 16; guard++)
        {
            if (n == "Exception")
                return true;
            n = Parents.TryGetValue(n, out var p) ? p : null;
        }
        return name.EndsWith("Exception");
    }

    public static bool IsDelegateName(string name) =>
        name is "MulticastDelegate" or "Delegate" || name == "Action" || name.StartsWith("Action`") || name.StartsWith("Func`")
        || name.StartsWith("Predicate`") || name.StartsWith("Comparison`")
        || name.StartsWith("Converter`") || name == "EventHandler" || name.StartsWith("EventHandler`")
        || name is "AsyncCallback" or "SpanAction`2" or "ReadOnlySpanAction`2" or "SendOrPostCallback" or "ContextCallback" or "ThreadStart" or "ParameterizedThreadStart" or "WaitCallback" or "TimerCallback";

    // "System.IComparable", "System.Collections.IList" ...: by .NET's naming rule
    public static bool IsInterfaceName(string full)
    {
        int dot = full.LastIndexOf('.');
        return full.StartsWith("System.", StringComparison.Ordinal) && dot + 2 < full.Length && full[dot + 1] == 'I' && char.IsUpper(full[dot + 2])
            && !full.EndsWith("Exception", StringComparison.Ordinal);
    }

    /// <summary>A primitive's bytes (0: not one) and the value it is on the evaluation stack.</summary>
    public static int PrimitiveSize(string name, out bool signed, out TypedValue value)
    {
        signed = false;
        value = TypedValue.I32;
        switch (name)
        {
            case "Boolean": value = TypedValue.U32; return 1;
            case "Byte": value = TypedValue.U32; return 1;
            case "SByte": signed = true; return 1;
            case "Char": value = TypedValue.U32; return 2;
            case "UInt16": value = TypedValue.U32; return 2;
            case "Int16": signed = true; return 2;
            case "Int32": return 4;
            case "UInt32": value = TypedValue.U32; return 4;
            case "Int64": value = TypedValue.I64; return 8;
            case "UInt64": value = TypedValue.U64; return 8;
            case "IntPtr": value = TypedValue.NativeInt; return 8;
            case "UIntPtr": value = TypedValue.NativeUInt; return 8;
            case "Single": value = TypedValue.F32; return 4;
            case "Double": value = TypedValue.F64; return 8;
            default: return 0;
        }
    }

    /// <summary>By ECMA-335 element type code (II.23.1.16).</summary>
    public static readonly string[] PrimitiveByCode =
    {
        "", "", "Boolean", "Char", "SByte", "Byte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Single", "Double",
    };

    /// <summary>The part of a primitive's runtime routines' names: m12_rt_i4_tostring.</summary>
    public static string PrimKind(string name) => name switch
    {
        "Int32" => "i4", "UInt32" => "u4", "Int64" => "i8", "UInt64" => "u8", "Int16" => "i2", "UInt16" => "u2",
        "Byte" => "u1", "SByte" => "i1", "Boolean" => "bool", "Char" => "char", _ => "i8",
    };
}
