// The system calls the base class library makes itself (time, files, the
// environment). Programs only.

using M12.Compiler.Core;

namespace M12.CoreLib.Bcl;

using Abi = M12.Abi.SyscallABI;

internal static class SystemCall
{
    /// <summary>int 0x81: three 64-bit arguments, the whole result.</summary>
    [Native(TargetArchitecture.X64, "m12_sys_raw_syscall_wide")]
    internal static extern long Call(int number, long a, long b, long c);
    [Native(TargetArchitecture.X64, "m12_sys_errno")]
    internal static extern int Errno();
    [Native(TargetArchitecture.X64, "m12_sys_exit_status")]
    internal static extern void Exit(int status);
    /// <summary>Where the kernel put argc, argv, 0, envp, 0 (SysV layout).</summary>
    [Native(TargetArchitecture.X64, "m12_rt_initial_stack")]
    internal static extern long InitialStack();
}

/// <summary>A path or other text as NUL-terminated UTF-8 for a system call.</summary>
internal static unsafe class Text8
{
    internal static byte[] Z(string s)
    {
        byte[] b = System.Text.Encoding.UTF8.GetBytes(s);
        Array.Resize(ref b, b.Length + 1);
        return b;
    }

    internal static string At(long p)
    {
        int n = 0;
        while (((byte*)p)[n] != 0)
            n++;
        return Of((byte*)p, n);
    }

    internal static string Of(byte* p, int n)
    {
        byte[] b = new byte[n];
        for (int i = 0; i < n; i++)
            b[i] = p[i];
        return System.Text.Encoding.UTF8.GetString(b);
    }
}
