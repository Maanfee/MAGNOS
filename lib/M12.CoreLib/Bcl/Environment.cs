// The members of System.Environment beyond those the threads need
// (Threading/Tasks/TaskExceptions.cs).

namespace M12.CoreLib.Bcl;

using System.Collections;
using System.Collections.Generic;

public static unsafe class CorlibEnvironment
{
    private static Dictionary<string, string>? variables;
    private static readonly object gate = new object();

    public static string NewLine { get { return "\n"; } }
    public static long TickCount64 { get { return M12.CoreLib.Threading.ThreadRuntime.ControlLong(M12.Abi.ThreadABI.TC_CLOCK, 0) / 1000; } }
    public static bool HasShutdownStarted { get { return false; } }
    public static bool Is64BitProcess { get { return true; } }
    public static bool Is64BitOperatingSystem { get { return true; } }
    public static int SystemPageSize { get { return 4096; } }
    public static int ProcessId { get { return (int)SystemCall.Call(M12.Abi.SyscallABI.SYS_GETPID, 0, 0, 0); } }
    public static string? StackTrace { get { return null; } }

    public static string CurrentDirectory
    {
        get { return System.IO.Directory.GetCurrentDirectory(); }
        set { System.IO.Directory.SetCurrentDirectory(value); }
    }

    public static void Exit(int exitCode) { SystemCall.Exit(exitCode); }

    public static void FailFast(string? message)
    {
        System.Console.Error.WriteLine("Process terminated. " + message);
        SystemCall.Exit(134);
    }

    /// <summary>The program's path, then its arguments.</summary>
    public static string[] GetCommandLineArgs()
    {
        long* s = (long*)SystemCall.InitialStack();
        string[] a = new string[(int)s[0]];
        for (int i = 0; i < a.Length; i++)
            a[i] = Text8.At(s[1 + i]);
        return a;
    }

    public static string CommandLine { get { return string.Join(" ", GetCommandLineArgs()); } }

    // the program's own copy: what it sets, only it sees
    private static Dictionary<string, string> All()
    {
        if (variables != null)
            return variables;
        Dictionary<string, string> d = new Dictionary<string, string>();
        long* s = (long*)SystemCall.InitialStack();
        for (long* e = s + 1 + s[0] + 1; *e != 0; e++)
        {
            string v = Text8.At(*e);
            int at = v.IndexOf('=');
            if (at > 0)
                d[v.Substring(0, at)] = v.Substring(at + 1);
        }
        return variables = d;
    }

    public static string? GetEnvironmentVariable(string variable)
    {
        if (variable == null)
            throw new ArgumentNullException("variable");
        lock (gate)
            return All().TryGetValue(variable, out string? v) ? v : null;
    }

    public static void SetEnvironmentVariable(string variable, string? value)
    {
        if (variable == null)
            throw new ArgumentNullException("variable");
        if (variable.Length == 0)
            throw new ArgumentException("String cannot be of zero length.", "variable");
        if (variable.Contains('='))
            throw new ArgumentException("Environment variable name cannot contain equal character.", "variable");
        lock (gate)
            if (string.IsNullOrEmpty(value))
                All().Remove(variable);
            else
                All()[variable] = value;
    }

    /// <summary>name with each %VARIABLE% that is set replaced by its value.</summary>
    public static string ExpandEnvironmentVariables(string name)
    {
        if (name == null)
            throw new ArgumentNullException("name");
        System.Text.StringBuilder b = new System.Text.StringBuilder();
        int from = 0;
        while (true)
        {
            int start = name.IndexOf('%', from);
            int end = start < 0 ? -1 : name.IndexOf('%', start + 1);
            if (end < 0)
                break;
            string? value = GetEnvironmentVariable(name.Substring(start + 1, end - start - 1));
            b.Append(name, from, start - from);
            if (value == null)
            {
                // the second % may begin another one
                b.Append(name, start, end - start);
                from = end;
            }
            else
            {
                b.Append(value);
                from = end + 1;
            }
        }
        return b.Append(name, from, name.Length - from).ToString();
    }

    public static IDictionary GetEnvironmentVariables()
    {
        lock (gate)
            return new Dictionary<string, string>(All());
    }
}
