using M12.AOT.CodeGen;
using M12.AOT.IL;
using M12.AOT.IR;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

string Version = string.Format("Version {0}", Assembly.GetExecutingAssembly().GetName().Version!.ToString());
Console.WriteLine(new string('-', 50));
Console.WriteLine($"M12 AOT {Version}");
Console.WriteLine(new string('-', 50));

// CLI:
//   Legacy:  M12.AOT.exe <dll> [output-dir]
//   Multi:   M12.AOT.exe <dll> -o <dir> [<dll> -o <dir> ...]
// Example:
//   M12.AOT.exe M12.Kernel.dll -o asm M12.User.dll -o asm/user

static List<(string Dll, string OutDir)> ParseJobs(string[] a)
{
    var jobs = new List<(string, string)>();
    if (a.Length == 0) return jobs;

    bool hasO = false;
    foreach (var t in a)
        if (t == "-o") { hasO = true; break; }

    if (!hasO)
    {
        // legacy: dll [outdir]
        string dll = a[0];
        string o = a.Length >= 2 ? a[1] : "asm";
        jobs.Add((dll, o));
        return jobs;
    }

    int i = 0;
    while (i < a.Length)
    {
        string dll = a[i++];
        if (dll == "-o")
            throw new ArgumentException("Expected dll path before -o");
        if (i >= a.Length || a[i] != "-o")
            throw new ArgumentException("Expected -o after '" + dll + "'");
        i++;
        if (i >= a.Length)
            throw new ArgumentException("Missing output dir for '" + dll + "'");
        jobs.Add((dll, a[i++]));
    }
    return jobs;
}

// Optimization level (anywhere on the command line, applies to every job):
//   -O1  default: the SSA optimizer pipeline (ConstProp, CopyProp,
//        StrengthReduction, CSE, DceLocals) runs on every method that
//        passes its gates
//   -O0  the pipeline is off - same IR, no rewriting. The point of having
//        both: the same program built twice must behave identically
//        (`test opt` in M12 runs CTEST.ELF (-O1) and CTEST0.ELF (-O0) and
//        compares their output byte for byte; any difference is a compiler
//        bug in the optimizer).
bool optimize = true;
var jobArgs = new List<string>();
foreach (var a in args)
{
    if (a == "-O0")
        optimize = false;
    else if (a == "-O1")
        optimize = true;
    else
        jobArgs.Add(a);
}
Console.WriteLine(optimize ? "Optimization: -O1 (SSA pipeline on)" : "Optimization: -O0 (SSA pipeline off)");

List<(string Dll, string OutDir)> jobs;
try
{
    jobs = ParseJobs(jobArgs.ToArray());
}
catch (Exception ex)
{
    Console.WriteLine("Error: " + ex.Message);
    Console.WriteLine("Usage:");
    Console.WriteLine("  M12.AOT <dll> [output-dir]");
    Console.WriteLine("  M12.AOT <dll> -o <dir> [<dll> -o <dir> ...]");
    Console.WriteLine("Example:");
    Console.WriteLine("  M12.AOT.exe M12.Kernel.dll -o asm M12.User.dll -o asm/user");
    return 1;
}

if (jobs.Count == 0)
{
    Console.WriteLine("Usage:");
    Console.WriteLine("  M12.AOT <dll> [output-dir]");
    Console.WriteLine("  M12.AOT <dll> -o <dir> [<dll> -o <dir> ...]");
    return 1;
}

var intrinsics = new Dictionary<(string Type, string Method), (string Label, int ArgCount, bool ReturnsVoid)>
{
    // M12.Kernel.IDT 
    [("IDT", "Initialize")] = ("idt_init", 0, true),
    // M12.Kernel.GDT
    [("GDT", "Initialize")] = ("gdt_init", 0, true),
    [("Multiboot", "GetInfoPtr")] = ("m12_Multiboot_GetInfoPtr", 0, false),
    // M12.Kernel.TextPage: the console's text page (Boot/multiboot_ptr.asm)
    [("TextPage", "AsmTextPage")] = ("m12_text_page_base", 0, false),
    [("TextPage", "AsmSetPanicText")] = ("m12_text_page_set_panic", 1, true),
    [("EfiRuntime", "AsmGetTime")] = ("m12_efi_get_time", 1, false),
    [("EfiRuntime", "AsmTimeBuf")] = ("m12_efi_time_buf", 0, false),
    [("GDT", "EnterUserMode")] = ("enter_user_mode", 2, true),
    [("GDT", "EnterUserModeTest")] = ("m12_GDT_EnterUserModeTest", 0, true),
    // M12.Kernel.Process 
    [("Process", "ProcessSetRsp0")] = ("m12_Process_ProcessSetRsp0", 1, true),
    [("Process", "ProcessIretq")] = ("m12_Process_ProcessIretq", 1, true),
    [("Process", "SetContextEntry")] = ("m12_Process_SetContextEntry", 3, true),
    [("Process", "SaveFullContext")] = ("m12_Process_SaveFullContext", 4, true),
    [("Process", "GetEntryA")] = ("m12_Process_GetEntryA", 0, false),
    [("Process", "GetEntryB")] = ("m12_Process_GetEntryB", 0, false),
    [("Process", "GetEntryLogger")] = ("m12_Process_GetEntryLogger", 0, false),
    [("Process", "GetEntryEcho")] = ("m12_Process_GetEntryEcho", 0, false),
    [("Process", "GetEntryKb")] = ("m12_Process_GetEntryKb", 0, false),
    [("Process", "GetEntryIsolationChild")] = ("m12_Process_GetEntryIsolationChild", 0, false),
    [("Process", "GetEntryPipeCat")] = ("m12_Process_GetEntryPipeCat", 0, false),
    [("Process", "GetEntryKernelFaultChild")] = ("m12_Process_GetEntryKernelFaultChild", 0, false),
    [("Process", "GetEntryKernelWriteFaultChild")] = ("m12_Process_GetEntryKernelWriteFaultChild", 0, false),
    [("Process", "GetEntryRoFaultChild")] = ("m12_Process_GetEntryRoFaultChild", 0, false),
    // IPC test child entry
    [("Process", "GetEntryIpcChild")] = ("m12_Process_GetEntryIpcChild", 0, false),
    [("Process", "GetEntryPortChild")] = ("m12_Process_GetEntryPortChild", 0, false),
    [("Process", "ProcessSetReturnValue")] = ("m12_Process_ProcessSetReturnValue", 2, true),
    [("Process", "CopyContext")] = ("m12_Process_CopyContext", 2, true),
    // Signals
    [("Process", "SetContextForSignal")] = ("m12_Process_SetContextForSignal", 4, true),
    [("Process", "ContextAddr")] = ("m12_Process_ContextAddr", 1, false),
    [("Process", "FpuBoot")] = ("m12_Process_FpuBoot", 0, true),
    [("Process", "SetFsBase")] = ("m12_Process_SetFsBase", 2, true),
    [("Process", "GetFsBase")] = ("m12_Process_GetFsBase", 1, false),
    [("Process", "LoadFsBase")] = ("m12_Process_LoadFsBase", 1, true),
    [("Syscall", "InitFastEntry")] = ("m12_syscall_init_fast_entry", 0, true),
    [("Process", "FpuSync")] = ("m12_Process_FpuSync", 1, true),
    [("Process", "FpuForget")] = ("m12_Process_FpuForget", 1, true),
    [("Process", "FpuFlush")] = ("m12_Process_FpuFlush", 0, true),
    [("Process", "FpuDropThis")] = ("m12_Process_FpuDropThis", 0, true),
    [("Process", "FpuArea")] = ("m12_Process_FpuArea", 1, false),
    [("Process", "FpuMxcsrMask")] = ("m12_Process_FpuMxcsrMask", 0, false),
    [("Process", "GetEntryBackgroundWorker")] = ("m12_Process_GetEntryBackgroundWorker", 0, false),
    [("Process", "GetEntryPortWorker")] = ("m12_Process_GetEntryPortWorker", 0, false),
    // M12.User.Sys — user-mode int 0x80 API
    [("Sys", "WriteErr")] = ("m12_sys_writeerr", 1, false),
    [("Sys", "Write")] = ("m12_sys_write", 1, true),
    [("Sys", "WriteChar")] = ("m12_sys_writechar", 1, true),
    [("Sys", "Exit")] = ("m12_sys_exit", 0, true),
    [("Sys", "ExitStatus")] = ("m12_sys_exit_status", 1, true),
    [("Sys", "ExitAddr")] = ("m12_sys_exit_addr", 0, false),
    [("Sys", "TestSigHandlerAddr")] = ("m12_test_sig_handler_addr", 0, false),
    [("Sys", "TestRegKeep")] = ("m12_test_regkeep", 2, false),
    [("Sys", "TestFpuClobberAddr")] = ("m12_test_fpu_clobber_addr", 0, false),
    [("Sys", "TestFpuClobbers")] = ("m12_test_fpu_clobbers", 0, false),
    [("Sys", "NoopSigHandlerAddr")] = ("m12_noop_sig_handler_addr", 0, false),
    [("Sys", "TestSigLogAddr")] = ("m12_test_sig_log_addr", 0, false),
    [("Sys", "Yield")] = ("m12_sys_yield", 0, true),
    [("Sys", "Fork")] = ("m12_sys_fork", 0, false),
    [("Sys", "Send")] = ("m12_sys_send", 2, false),
    [("Sys", "Recv")] = ("m12_sys_recv", 1, false),
    [("Sys", "InheritedFd")] = ("m12_sys_inherited_fd", 0, false),
    [("Sys", "SetPendingShare")] = ("m12_sys_set_pending_share", 1, false),
    [("Sys", "RegisterEntry")] = ("m12_sys_register_entry", 1, false),

    [("Sys", "Spawn")] = ("m12_sys_spawn", 1, false),
    [("Sys", "PortCreate")] = ("m12_sys_port_create", 0, false),
    [("Sys", "PortSend")] = ("m12_sys_port_send", 2, false),
    [("Sys", "PortRecv")] = ("m12_sys_port_recv", 2, false),
    [("Sys", "Wait")] = ("m12_sys_wait", 1, false),
    [("Sys", "GetPid")] = ("m12_sys_getpid", 0, false),
    [("Sys", "MemFree")] = ("m12_sys_memfree", 0, false),
    [("Sys", "Uptime")] = ("m12_sys_uptime", 0, false),
    // (userland GC): SYS_GET_STACK_TOP - see user_sys.asm's
    // m12_rt_stack_top for the one caller (conservative GC stack scan).
    [("Sys", "GetStackTop")] = ("m12_sys_get_stack_top", 0, false),
    // NEW: IPC + sbrk + getppid
    [("Sys", "Sbrk")] = ("m12_sys_sbrk", 1, false),
    [("Sys", "GetPpid")] = ("m12_sys_getppid", 0, false),
    [("Sys", "GetUid")] = ("m12_sys_getuid", 0, false),
    [("Sys", "GetEuid")] = ("m12_sys_geteuid", 0, false),
    [("Sys", "Errno")] = ("m12_sys_errno", 0, false),
// SHM (Shm.cs) - see Sys.cs's own doc comment on this group.
    [("Sys", "ShmCreate")] = ("m12_sys_shm_create", 1, false),
    [("Sys", "ShmDestroy")] = ("m12_sys_shm_destroy", 1, false),
    [("Sys", "ShmDetach")] = ("m12_sys_shm_detach", 1, false),
    [("Sys", "SendShm")] = ("m12_sys_send_shm", 3, false),
    [("Sys", "RecvShm")] = ("m12_sys_recv_shm", 3, false),
    [("Sys", "RawSyscall")] = ("m12_sys_raw_syscall", 3, false),
    [("Sys", "RawSyscall3")] = ("m12_sys_raw_syscall3", 4, false),
    [("Sys", "StrPtr")] = ("m12_sys_str_ptr", 1, false),
    // the reverse view of the same identity stub: a NUL-terminated byte
    // buffer seen as a string (Console.ReadLine returns its line this way)
    [("Sys", "PtrStr")] = ("m12_sys_str_ptr", 1, false),
    // $"..." (Platform.CoreLib/InterpolatedString.cs): count bytes -> a fresh
    // string (ObjectModel's m12_objrt_fmt runtime; kernel and user units)
    [("DefaultInterpolatedStringHandler", "M12String")] = ("m12_rt_str_from_bytes", 2, false),
    [("Sys", "Sleep")] = ("m12_sys_sleep", 1, false),
    [("Sys", "Protect")] = ("m12_sys_protect", 2, false),
// VMA (Vma.cs) - mmap/munmap, see os/M12.Kernel/Memory/Vma.cs's own
    // doc comment. Both return int (the mapped VA, or an errno) - false,
    // same as Protect/Sbrk above.
    [("Sys", "Mmap")] = ("m12_sys_mmap", 3, false),
    [("Sys", "Munmap")] = ("m12_sys_munmap", 2, false),
    [("Sys", "Kill")] = ("m12_sys_kill", 1, false),
    [("Sys", "Signal")] = ("m12_sys_signal", 2, false),
    [("Sys", "SigAction")] = ("m12_sys_sigaction", 3, false),
    [("Sys", "KillSig")] = ("m12_sys_killsig", 2, false),
    [("Sys", "OpenPtr")] = ("m12_sys_open", 2, false),
    [("Sys", "Open")] = ("m12_sys_open", 2, false),
    [("Sys", "Link")] = ("m12_sys_link", 2, false),
    [("Sys", "Mount")] = ("m12_sys_mount", 1, false),
    [("Sys", "Unmount")] = ("m12_sys_unmount", 1, false),
    [("Sys", "ReadDir")] = ("m12_sys_readdir", 3, false),
    [("Sys", "Read")] = ("m12_sys_read", 3, false),
    [("Sys", "FWrite")] = ("m12_sys_fwrite", 3, false),
    [("Sys", "Lseek")] = ("m12_sys_lseek", 3, false),
    [("Sys", "Fstat")] = ("m12_sys_fstat", 1, false),
    [("Sys", "Stat")] = ("m12_sys_stat", 1, false),
    [("Sys", "Lseek64")] = ("m12_sys_lseek64", 3, false),
    [("Sys", "Fstat64")] = ("m12_sys_fstat64", 2, false),
    [("Sys", "Stat64")] = ("m12_sys_stat64", 2, false),
    [("Sys", "Dup2")] = ("m12_sys_dup2", 2, false),
    [("Sys", "Pipe")] = ("m12_sys_pipe", 1, false),
    [("Sys", "Close")] = ("m12_sys_close", 1, false),
    [("Sys", "BlkRead")] = ("m12_sys_blk_read", 2, false),
    [("Sys", "BlkWrite")] = ("m12_sys_blk_write", 2, false),
    [("Sys", "FatList")] = ("m12_sys_fat_list", 2, false),
    [("Sys", "FatListDir")] = ("m12_sys_fat_list_dir", 3, false),
    [("Sys", "FatRead")] = ("m12_sys_fat_read", 2, false),
    [("Sys", "ExecPtr")] = ("m12_sys_exec", 1, false),
    [("Sys", "Exec")] = ("m12_sys_exec", 1, false),
    [("Sys", "Execve")] = ("m12_sys_execve", 2, false),
    [("Sys", "ExecV")] = ("m12_sys_execv", 2, false),
    [("Sys", "ExecVPtr")] = ("m12_sys_execv", 2, false),
    [("Sys", "ExecVEnv")] = ("m12_sys_execv_env", 3, false),
    [("Sys", "ExecveEnv")] = ("m12_sys_execve_env", 3, false),
    [("Sys", "MmioRead32")] = ("m12_sys_mmio_read32", 1, false),
    [("Sys", "MmioWrite32")] = ("m12_sys_mmio_write32", 2, true),
    [("Sys", "WaitQCheck")] = ("m12_sys_waitq_check", 0, false),
    [("Sys", "MemVerify")] = ("m12_sys_mem_verify", 0, false),
    [("Sys", "SchedVerify")] = ("m12_sys_sched_verify", 1, false),
    [("Sys", "FdInfo")] = ("m12_sys_fd_info", 2, false),
    [("Sys", "WaitStatus")] = ("m12_sys_wait_status", 0, false),
    [("Sys", "VmaInfo")] = ("m12_sys_vma_info", 1, false),
    [("Sys", "GetArgc")] = ("m12_sys_getargc", 0, false),
    [("Sys", "GetArg")] = ("m12_sys_getarg", 3, false),
    [("Sys", "MkDir")] = ("m12_sys_mkdir", 1, false),
    [("Sys", "MkDirPtr")] = ("m12_sys_mkdir", 1, false),
    [("Sys", "FatListDirPtr")] = ("m12_sys_fat_list_dir", 3, false),
    [("Sys", "FatReadLen")] = ("m12_sys_fat_read_len", 3, false),
    [("Sys", "FatWriteFile")] = ("m12_sys_fat_write_file", 3, false),
    [("Sys", "Unlink")] = ("m12_sys_unlink", 1, false),
    [("Sys", "Rmdir")] = ("m12_sys_fat_rmdir", 1, false),
    [("Sys", "Rename")] = ("m12_sys_rename", 2, false),
    [("Sys", "FatDelete")] = ("m12_sys_fat_delete", 1, false),
    [("Sys", "FatRmDir")] = ("m12_sys_fat_rmdir", 1, false),
    [("Sys", "UserProbeRead")] = ("m12_user_probe_read", 1, false),
    [("Sys", "UserProbeWrite")] = ("m12_user_probe_write", 2, false),
    // M12.Kernel.X64 
    [("X64", "OutB")] = ("m12_x86_outb", 2, true),
    [("X64", "InB")] = ("m12_x86_inb", 1, false),
    [("X64", "OutW")] = ("m12_x86_outw", 2, true),
    [("X64", "InW")] = ("m12_x86_inw", 1, false),
    [("X64", "InsW")] = ("m12_x86_insw", 3, true),
    [("X64", "OutsW")] = ("m12_x86_outsw", 3, true),
    [("X64", "OutL")] = ("m12_x86_outl", 2, true),
    [("X64", "InL")] = ("m12_x86_inl", 1, false),
    [("X64", "Hlt")] = ("m12_x86_hlt", 0, true),
    [("X64", "Sti")] = ("m12_x86_sti", 0, true),
    [("X64", "Cli")] = ("m12_x86_cli", 0, true),
    // (Scheduler ready-queue critical sections) - see X64.cs's own
    // doc comment on SaveFlagsAndCli/RestoreFlags for the full reasoning.
    [("X64", "SaveFlagsAndCli")] = ("m12_x86_save_flags_cli", 0, false),
    [("X64", "RestoreFlags")] = ("m12_x86_restore_flags", 1, true),
    [("X64", "Nop")] = ("m12_x86_nop", 0, true),
    [("X64", "Pause")] = ("m12_x86_pause", 0, true),
    [("X64", "StiHlt")] = ("m12_x86_sti_hlt", 0, true),
    [("X64", "GsRead32")] = ("m12_x86_gs_read32", 1, false),
    [("X64", "GsWrite32")] = ("m12_x86_gs_write32", 2, true),
    [("X64", "GsRead64")] = ("m12_x86_gs_read64", 1, false),
    [("X64", "GsWrite64")] = ("m12_x86_gs_write64", 2, true),
    [("Scheduler", "IdleOnOwnStack")] = ("m12_cpu_idle_switch", 0, true),
    [("ApEntry", "LoadGdtTss")] = ("m12_cpu_load_gdt_tss", 1, true),
    [("ApEntry", "InstallTrampoline")] = ("m12_ap_trampoline_install", 0, false),
    [("X64", "ReadCR2")] = ("m12_x86_read_cr2", 0, false),
    [("X64", "ReadRSP")] = ("m12_x86_read_rsp", 0, false),
    [("X64", "ReadCR3")] = ("m12_x86_read_cr3", 0, false),
    [("X64", "WriteCR3")] = ("m12_x86_write_cr3", 1, true),
    [("X64", "ReadCR0")] = ("m12_x86_read_cr0", 0, false),
    [("X64", "ReadTsc")] = ("m12_x86_read_tsc", 0, false),
    [("X64", "CpuFeatures")] = ("m12_x86_cpu_features", 0, false),
    [("X64", "ReadMsr")] = ("m12_x86_read_msr", 1, false),
    [("X64", "WriteMsr")] = ("m12_x86_write_msr", 2, true),
    [("X64", "Cpuid")] = ("m12_x86_cpuid", 3, false),
    [("X64", "RdRand")] = ("m12_x86_rdrand", 0, false),
    [("X64", "RdSeed")] = ("m12_x86_rdseed", 0, false),
    [("X64", "WpProbeWrite")] = ("m12_x86_wp_probe_write", 2, false),
    [("X64", "UaccessCopy")] = ("m12_x86_uaccess_copy", 3, false),
    [("X64", "UaccessStrncpy")] = ("m12_x86_uaccess_strncpy", 3, false),
    [("X64", "UaccessStrnlen")] = ("m12_x86_uaccess_strnlen", 2, false),
    [("X64", "Syscall")] = ("m12_x86_syscall", 3, false),
    [("X64", "InterlockedCompareExchange")] = ("m12_x86_interlocked_cmpxchg", 3, false),
    [("X64", "InterlockedExchange")] = ("m12_x86_interlocked_exchange", 2, false),
    [("X64", "StoreFence")] = ("m12_x86_store_fence", 0, true),
    [("X64", "InterlockedAdd")] = ("m12_x86_interlocked_add", 2, false),
    [("X64", "InterlockedIncrement")] = ("m12_x86_interlocked_increment", 1, false),
    [("X64", "InterlockedDecrement")] = ("m12_x86_interlocked_decrement", 1, false),
    [("X64", "InterlockedCompareExchange64")] = ("m12_x86_interlocked_cmpxchg64", 3, false),
    [("X64", "InterlockedExchange64")] = ("m12_x86_interlocked_exchange64", 2, false),
    [("X64", "InterlockedAdd64")] = ("m12_x86_interlocked_add64", 2, false),
    [("X64", "InterlockedIncrement64")] = ("m12_x86_interlocked_increment64", 1, false),
    [("X64", "InterlockedDecrement64")] = ("m12_x86_interlocked_decrement64", 1, false),
    // M12.Kernel.Memory
    [("Memory", "ReadU32")] = ("m12_mem_read32", 1, false),
    [("Memory", "WriteU32")] = ("m12_mem_write32", 2, true),
    [("Memory", "WriteMmio16")] = ("m12_mem_write16", 2, true),
    [("Memory", "WriteMmio8")] = ("m12_mem_write8", 2, true),
    [("Memory", "Invlpg")] = ("m12_mem_invlpg", 1, true),
    [("Memory", "ZeroPage")] = ("m12_mem_zero_page", 1, true),
    [("Memory", "CopyPage")] = ("m12_mem_copy_page", 2, true),
    [("Memory", "Copy")] = ("m12_mem_copy", 3, true),
    [("Memory", "Zero")] = ("m12_mem_zero", 2, true),
    [("Memory", "FillPage")] = ("m12_mem_fill_page", 2, true),
    [("Memory", "CheckPage")] = ("m12_mem_check_page", 2, false),
// 64-bit physical addressing: read/write a full
    // 64-bit value in one op (page-table entries) - see memory.asm.
    [("Memory", "ReadU64")] = ("m12_mem_read64", 1, false),
    [("Memory", "WriteU64")] = ("m12_mem_write64", 2, true),
// M12.Kernel.Gc / M12.User.Gc — Mark & Sweep GC control, see
    // CodeGen/GarbageCollectorCodeGenerator.cs. RegisterStaticRoots' real label
    // (m12_gc_register_static_roots_<unitTag>) depends on which DLL it was
    // compiled from - this table can't express that (it's a static literal,
    // built once, not a function of the current job's unitTag), so the
    // ("Gc","RegisterStaticRoots") entry below is a placeholder ONLY:
    // CompileOne substitutes the real per-unit label right after this lookup
    // (search for "RegisterStaticRoots" in CompileOne) using whichever DLL is
    // actually being compiled right now. : this used to be hardcoded to
    // "M12_Kernel" specifically, meaning a Gc class could only ever live in
    // M12.Kernel.dll - fixed so any unit (M12.User included) can carry its own
    // GC the same way. RegisterRoot/UnregisterRoot take the ADDRESS of a slot
    // (not the pointer inside it) in ecx - this compiler has no address-of
    // operator yet, so today these two are only reachable from hand-written asm
    // (see m12_gc_register_static_roots_<unitTag>'s generated lea/call pairs),
    // not from compiled M12 C#; they're kept in this table anyway so a future
    // address-of feature (or manual asm calling into a compiled unit) can use
    // them without another compiler change.
    [("Gc", "Init")] = ("m12_gc_init", 0, true),
    [("Gc", "RegisterStaticRoots")] = ("__PLACEHOLDER_SUBSTITUTED_PER_UNIT__", 0, true),
    [("Gc", "RegisterRoot")] = ("m12_gc_register_root", 1, false),
    [("Gc", "UnregisterRoot")] = ("m12_gc_unregister_root", 1, true),
    [("Gc", "Collect")] = ("m12_gc_collect", 0, true),
    [("Gc", "StackInfo")] = ("m12_gc_stack_info", 1, false),
    [("Gc", "Verify")] = ("m12_gc_verify", 0, false),
    [("Gc", "LargestFree")] = ("m12_gc_largest_free", 0, false),
    [("Gc", "FreeBytes")] = ("m12_gc_free_bytes", 0, false),
    // Incremental GC sweep: the two primitives the periodic path
    // (Scheduler.OnTimerTick) uses instead of the blocking Gc.Collect() above -
    // see m12_gc_sweep_start/_step's doc comments in
    // GarbageCollectorCodeGenerator.cs for why sweeping is split like this.
    [("Gc", "StartCycle")] = ("m12_gc_start_cycle", 0, true),
    [("Gc", "SweepStep")] = ("m12_gc_sweep_step", 0, false),
    // Debug/observability only - see m12_gc_root_count's doc comment in
    // GarbageCollectorCodeGenerator.cs.
    [("Gc", "RootCount")] = ("m12_gc_root_count", 0, false),
    [("Gc", "HeapUsed")] = ("m12_gc_heap_used", 0, false),
};

int CompileOne(string dllPath, string outDir)
{
    Console.WriteLine();
    Console.WriteLine("=== Compiling " + dllPath + " -> " + outDir + " ===");
    if (!File.Exists(dllPath))
    {
        Console.WriteLine("Error: file not found: " + dllPath);
        return 1;
    }
    Directory.CreateDirectory(outDir);

    string unitTag = Path.GetFileNameWithoutExtension(dllPath).Replace(".", "_").Replace("-", "_");
    if (unitTag.Length > 24) unitTag = unitTag.Substring(0, 24);
    string StrLabel(int offset) => $"m12_str_{unitTag}_{offset:X}";

    // Real generics (Generics/GenericInstantiator.cs): a unit with generic
    // definitions is specialized first - every instantiation it uses becomes
    // a closed, ordinary TypeDef / MethodDef in a rewritten image, which
    // everything below reads exactly like Roslyn's own output. A unit
    // without generics is read as it is (null = no rewrite).
    // M12AOT_GENERICS_DUMP=<file> saves the rewritten image (for ildasm etc.).
    byte[] dllImage = File.ReadAllBytes(dllPath);
    byte[]? instantiated = M12.AOT.Generics.GenericInstantiator.Expand(dllImage, Console.WriteLine);
    if (instantiated != null && Environment.GetEnvironmentVariable("M12AOT_GENERICS_DUMP") is { Length: > 0 } dumpPath)
        File.WriteAllBytes(dumpPath, instantiated);
    using var peReader = new PEReader(System.Collections.Immutable.ImmutableArray.Create(instantiated ?? dllImage));
    var mdReader = peReader.GetMetadataReader();
    EnumTypes.Collect(mdReader);
    Sig.Collect(mdReader);

    // Resolve each type's own label-facing name ONCE, up front - short
    // name alone unless another type in this assembly shares it (see
    // SymbolMangler.ResolveTypeNames's own doc comment for why this matters -
    // hand-written boot asm and the build script hardcode a number of
    // unqualified entry-point labels, e.g. m12_Kernel_Init/m12_Shell_Main).
    // Pure metadata read, no dependency on anything computed below.
    var typeNameInfo = new Dictionary<TypeDefinitionHandle, (string Namespace, string ShortName)>();
    foreach (var typeHandleForNames in mdReader.TypeDefinitions)
    {
        var typeForNames = mdReader.GetTypeDefinition(typeHandleForNames);
        // A nested type has no namespace of its own: its "namespace" for
        // collision resolution is the enclosing type's full name, so two
        // compiler-generated `<>c` (lambda caches of different classes) get
        // distinct labels instead of one duplicate symbol.
        string nsForNames = mdReader.GetString(typeForNames.Namespace);
        for (var enc = typeForNames; enc.IsNested;)
        {
            enc = mdReader.GetTypeDefinition(enc.GetDeclaringType());
            nsForNames = (mdReader.GetString(enc.Namespace) is { Length: > 0 } encNs ? encNs + "." : "") + mdReader.GetString(enc.Name)
                + (nsForNames.Length > 0 ? "." + nsForNames : "");
        }
        typeNameInfo[typeHandleForNames] = (nsForNames, mdReader.GetString(typeForNames.Name));
    }
    var qualifiedTypeName = M12.AOT.CodeGen.SymbolMangler.ResolveTypeNames(typeNameInfo);

    // Step 1: inheritance hierarchy.
    // baseHandleOf maps every type to the metadata handle of its base class
    // (not just its name) - the layout step (step 3) reads the base's size
    // straight from typeObjectSize. It is set only when the base is defined in
    // this same assembly; a base outside it (System.Object, ...) means "root
    // class, no local base".
    // isInterfaceOf: newobj / typeObjectSize / fieldOffset never apply to an
    // interface (it is never instantiated) - step 3 skips them.
    var baseHandleOf = new Dictionary<TypeDefinitionHandle, TypeDefinitionHandle?>();
    var isInterfaceOf = new Dictionary<TypeDefinitionHandle, bool>();

    foreach (var typeHandle in mdReader.TypeDefinitions)
    {
        var type = mdReader.GetTypeDefinition(typeHandle);
        isInterfaceOf[typeHandle] = (type.Attributes & System.Reflection.TypeAttributes.Interface) != 0;

        // BaseClass resolution - only set when the base is defined in this
        // same assembly (a TypeDefinition, not a TypeReference like
        // System.Object) - external bases mean "root class, no local base".
        baseHandleOf[typeHandle] = null;
        // (no try/catch: the cast is guarded by Kind - bad metadata must surface)
        if (!type.BaseType.IsNil && type.BaseType.Kind == HandleKind.TypeDefinition)
            baseHandleOf[typeHandle] = (TypeDefinitionHandle)type.BaseType;
    }

    // Step 1.5: struct sizes (value types of this assembly, derived from
    // System.ValueType), computed before anything else because step 2 (struct
    // parameters / returns) and step 3 (struct fields inside classes, arrays
    // of structs) need them. A struct may contain another struct; sizes are
    // computed in rounds below. A field type that cannot be laid out is a
    // clear NotSupportedException from ResolveTypeSize, never a wrong size.
    var isStructType = new Dictionary<TypeDefinitionHandle, bool>();
    var structSizes = new Dictionary<TypeDefinitionHandle, int>();
    // Aggregate struct-by-value support: per-struct-type ordered field list
    // (offset/size/GcRefKind), populated inside ComputeLayoutFor below
    // (which already computes per-field offset+size) - used by
    // StructAbi.ClassifyEightbytes for the stack-map groundwork.
    var structFields = new Dictionary<TypeDefinitionHandle, StructFieldInfo[]>();

    foreach (var typeHandle in mdReader.TypeDefinitions)
        isStructType[typeHandle] = IsValueType(mdReader, mdReader.GetTypeDefinition(typeHandle));

    // Struct sizes. A struct may contain another struct (nested), which can
    // be declared later in the metadata, so sizes are computed in rounds:
    // a struct whose field types are not all known yet waits for the next
    // round. No progress in a round = a cycle (a struct containing itself),
    // reported by ResolveTypeSize's own error below.
    var pendingStructs = mdReader.TypeDefinitions.Where(t => isStructType[t]).ToList();
    while (pendingStructs.Count > 0)
    {
        var next = new List<TypeDefinitionHandle>();
        foreach (var typeHandle in pendingStructs)
        {
            var type = mdReader.GetTypeDefinition(typeHandle);
            int soffset = 0;
            int smaxAlign = 1;
            bool ready = true;
            foreach (var fieldHandle in type.GetFields())
            {
                var field = mdReader.GetFieldDefinition(fieldHandle);
                if ((field.Attributes & System.Reflection.FieldAttributes.Static) != 0)
                    continue;

                var sblob = mdReader.GetBlobReader(field.Signature);
                sblob.ReadSignatureHeader();
                if (!StructFieldTypeKnown(sblob, structSizes))
                {
                    ready = false;
                    break;
                }
                int fsize = ResolveTypeSize(ref sblob, structSizes, out _, out _, out _, out _, out _);

                // natural alignment, at most 8 - a nested struct field (16,
                // 24, ... bytes) aligns like its widest member, not like its
                // whole size (same rule as ComputeLayoutFor below)
                int falign = Math.Min(fsize, 8);
                soffset = AlignUp(soffset, falign);
                soffset += fsize;
                if (falign > smaxAlign) smaxAlign = falign;
            }
            if (ready)
                structSizes[typeHandle] = AlignUp(soffset, smaxAlign);
            else
                next.Add(typeHandle);
        }
        if (next.Count == pendingStructs.Count)
        {
            // no progress: let ResolveTypeSize report the offending field
            foreach (var typeHandle in next)
                foreach (var fieldHandle in mdReader.GetTypeDefinition(typeHandle).GetFields())
                {
                    var field = mdReader.GetFieldDefinition(fieldHandle);
                    if ((field.Attributes & System.Reflection.FieldAttributes.Static) != 0)
                        continue;
                    var sblob = mdReader.GetBlobReader(field.Signature);
                    sblob.ReadSignatureHeader();
                    ResolveTypeSize(ref sblob, structSizes, out _, out _, out _, out _, out _);
                }
            break;
        }
        pendingStructs = next;
    }

    // Step 2: method metadata, with virtual-method tracking.
    var methodInfo = new Dictionary<int, (string Label, int ArgCount, bool ReturnsVoid, bool IsStatic, bool IsInstance, bool IsSupportedSig, bool IsVirtual)>();

    // Virtual dispatch: every virtual instance method (of a class or of an
    // interface - both carry the same Virtual flag in metadata) gets one
    // global slot per (name, parameter count): every (name, parameter count)
    // that appears as virtual anywhere in this assembly has exactly one slot
    // number, whichever type declares it. Every concrete class (not an
    // interface, not a struct) gets a vtable with that many slots (built below,
    // once the whole hierarchy is known); each slot holds the nearest
    // implementation in that class's own inheritance chain (itself, or the
    // first base that defines it), so overriding works. A callvirt to an
    // interface method resolves the same way: its (name, parameter count) maps
    // to the same slot, and dispatch reads the vtable of the real `this`.
    // Generic corlib interface methods get a slot per instantiation
    // (ObjectModel.SlotName: name + "|" + the instantiation).
    // Known limit: the slot key is (name, parameter count), not the declaring
    // type, so two unrelated virtual methods in separate hierarchies with the
    // same name and parameter count share one slot (correct, since each
    // vtable holds its own implementation; it only widens every vtable).
    var virtualSlot = new Dictionary<(string Name, int ParamCount), int>();
    var methodTokenVirtualSlot = new Dictionary<int, int>();
    var ownVirtualMethodsOf = new Dictionary<TypeDefinitionHandle, Dictionary<(string Name, int ParamCount), string>>();
    // System.Object's virtual methods own slots 0..2 in every unit (the
    // object model's defaults fill them for a type that does not override).
    virtualSlot[("ToString", 0)] = 0;
    virtualSlot[("Equals", 1)] = 1;
    virtualSlot[("GetHashCode", 0)] = 2;
    var om = new M12.AOT.ObjectModel(mdReader, unitTag, isStructType, isInterfaceOf, baseHandleOf, structSizes, qualifiedTypeName);

    // Intrinsics outside this assembly (real BCL members, not one of M12's own
    // classes): the two that the C# lowering of `fixed (char* p = someString)`
    // may emit. Unlike the intrinsics above (which must also be declared, even
    // empty, as a TypeDefinition in this assembly), these are only
    // MemberReferences to corelib. M12 strings have no header or length
    // before the data (LdStr points at the first ASCII byte), so both are
    // identity / zero:
    //   - String.GetPinnableReference()           -> returns `this` (offset 0)
    //   - RuntimeHelpers.get_OffsetToStringData() -> always 0 (older lowering)
    // IsInstance is explicit here because, unlike above, there is no real
    // MethodDefinition whose Attributes.Static could be read.
    var externalIntrinsics = new Dictionary<(string Type, string Method), (string Label, int ArgCount, bool ReturnsVoid, bool IsInstance)>
    {
        [("String", "GetPinnableReference")] = ("m12_rt_string_get_pinnable_reference", 1, false, true),
        [("RuntimeHelpers", "get_OffsetToStringData")] = ("m12_rt_offset_to_string_data", 0, false, false),
    };

    // Compute every method/ctor/cctor's FINAL (collision-resolved) label
    // in one lightweight pre-pass, BEFORE the real step-2 loop below runs -
    // that loop both stores the label into methodInfo[token] AND (for virtual
    // methods) into ownVirtualMethodsOf[...][key] a few lines apart; patching
    // two independent dictionaries after the fact, if a later collision-
    // resolution pass changed a label, would risk them disagreeing. Doing the
    // resolution first means the loop below just looks up an already-final
    // string - see SymbolMangler.cs for the actual namespace+signature
    // disambiguation logic and why most labels never need more than the
    // namespace added.
    var baseLabelByToken = new Dictionary<int, string>();
    var isInstanceByToken = new Dictionary<int, bool>();
    foreach (var typeHandlePre in mdReader.TypeDefinitions)
    {
        var typePre = mdReader.GetTypeDefinition(typeHandlePre);
        string qNamePre = qualifiedTypeName[typeHandlePre];
        foreach (var methodHandlePre in typePre.GetMethods())
        {
            var methodPre = mdReader.GetMethodDefinition(methodHandlePre);
            string methodNamePre = mdReader.GetString(methodPre.Name);
            bool isStaticPre = (methodPre.Attributes & System.Reflection.MethodAttributes.Static) != 0;
            int tokenPre = MetadataTokens.GetToken(methodHandlePre);
            baseLabelByToken[tokenPre] = M12.AOT.CodeGen.SymbolMangler.MethodBase(qNamePre, methodNamePre);
            isInstanceByToken[tokenPre] = !isStaticPre;
        }
    }
    var finalMethodLabels = M12.AOT.CodeGen.SymbolMangler.ResolveCollisions(baseLabelByToken, token =>
    {
        var handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(token);
        var m = mdReader.GetMethodDefinition(handle);
        var kinds = GetParamRefKinds(mdReader, m, structSizes, isInstanceByToken[token], out var widths, out _, out _);
        int skip = isInstanceByToken[token] ? 1 : 0; // exclude the synthetic `this` slot
        return M12.AOT.CodeGen.SymbolMangler.SignatureShorthand(kinds, widths, skip);
    });

    foreach (var typeHandle in mdReader.TypeDefinitions)
    {
        var type = mdReader.GetTypeDefinition(typeHandle);
        string typeName = mdReader.GetString(type.Name);

        foreach (var methodHandle in type.GetMethods())
        {
            var method = mdReader.GetMethodDefinition(methodHandle);
            string methodName = mdReader.GetString(method.Name);

            bool isStatic = (method.Attributes & System.Reflection.MethodAttributes.Static) != 0;
            bool isVirtual = (method.Attributes & System.Reflection.MethodAttributes.Virtual) != 0;
            int paramCount = SigParamCount(mdReader, method);
            int argCountForCC = isStatic ? paramCount : paramCount + 1;
            bool returnsVoid = GetReturnsVoid(mdReader, method);
            int token = MetadataTokens.GetToken(methodHandle);

            // Namespace-qualified, collision-resolved label - already
            // computed by the pre-pass above (see SymbolMangler.cs).
            string label = finalMethodLabels[token];

            // A struct parameter of any size is supported (>8 bytes: passed
            // by reference and copied by the callee). A struct return >8
            // bytes is returned through a hidden buffer argument.
            bool hasStructReturn = MethodHasStructReturn(mdReader, method, structSizes);
            // struct return >8 bytes: one hidden argument, LAST (so the IL's
            // own ldarg numbering is unchanged) - the caller's buffer
            if (hasStructReturn)
                argCountForCC = argCountForCC + 1;

            bool isSupportedSig = argCountForCC <= M12.AOT.CodeGen.X64Abi.MaxArgCount;

            if (intrinsics.TryGetValue((typeName, methodName), out var intr))
            {
                label = intr.Label;
                // RegisterStaticRoots' real target is per-unit
                // (m12_gc_register_static_roots_<unitTag>) - the intrinsics
                // table can't express that (see its own comment above this
                // entry), so it's resolved here instead, now that unitTag
                // (this specific DLL's) is actually known.
                if (typeName == "Gc" && methodName == "RegisterStaticRoots")
                    label = $"m12_gc_register_static_roots_{unitTag}";
                argCountForCC = intr.ArgCount;
                // (Found by the Verifier's typed stack simulation.)
                // `returnsVoid` was already computed a few lines up from
                // this method's REAL declared signature (GetReturnsVoid) -
                // overriding it with the intrinsics table's own ReturnsVoid
                // field is redundant when they agree and a real, silent bug
                // when they don't. They didn't: Sys.WriteErr is declared
                // `void WriteErr(string s)` but its table entry said `false`
                // (non-void) - X64CodeGenerator would then push a phantom
                // return value after every `Sys.WriteErr(...);` bare-
                // statement call that the caller's IL never pops, an actual
                // stack imbalance in the generated code. Harmless in
                // practice only because this compiler's function epilogues
                // restore rsp from rbp wholesale rather than balancing pops
                // against pushes - the Verifier has no such excuse. The
                // intrinsics table's ArgCount field is still a legitimate
                // override (the real ABI arg count can genuinely differ
                // from the C# declared parameter count); ReturnsVoid never
                // has a reason to.
                isSupportedSig = true;
            }

            // A delegate type's .ctor / Invoke are runtime-implemented (no IL
            // body): the generic stubs of the object-model runtime.
            if (om.IsDelegateType(typeHandle) && method.RelativeVirtualAddress == 0)
            {
                if (methodName == ".ctor")
                    label = "m12_rt_dlg_ctor";
                else if (methodName == "Invoke")
                    label = $"m12_rt_dlg_invoke{argCountForCC}";
                isVirtual = false;
            }

            if (isVirtual && !isStatic)
            {
                var key = (methodName, paramCount);
                if (!virtualSlot.TryGetValue(key, out var slot))
                {
                    slot = virtualSlot.Count;
                    virtualSlot[key] = slot;
                }
                methodTokenVirtualSlot[token] = slot;

                if (!ownVirtualMethodsOf.TryGetValue(typeHandle, out var owns))
                    ownVirtualMethodsOf[typeHandle] = owns = new Dictionary<(string, int), string>();
                // An abstract / interface method (RelativeVirtualAddress == 0)
                // has no body to jump to - only a real implementation takes
                // part in the final vtable built below.
                if (method.RelativeVirtualAddress != 0)
                    owns[key] = label;
            }

            methodInfo[token] = (label, argCountForCC, returnsVoid, isStatic, !isStatic, isSupportedSig, isVirtual);
        }
    }

    // Explicit interface implementations (`void IDisposable.Dispose()`): the
    // body has its own mangled name, so the MethodImpl table says which
    // interface method it fills - that slot gets the body.
    foreach (var typeHandle in mdReader.TypeDefinitions)
        foreach (var implHandle in mdReader.GetTypeDefinition(typeHandle).GetMethodImplementations())
        {
            var impl = mdReader.GetMethodImplementation(implHandle);
            if (impl.MethodBody.Kind != HandleKind.MethodDefinition)
                continue;
            var bodyDef = mdReader.GetMethodDefinition((MethodDefinitionHandle)impl.MethodBody);
            if (bodyDef.RelativeVirtualAddress == 0 || !methodInfo.TryGetValue(MetadataTokens.GetToken(impl.MethodBody), out var bodyInfo))
                continue;
            (string, int) declKey;
            if (impl.MethodDeclaration.Kind == HandleKind.MethodDefinition)
            {
                var dd = mdReader.GetMethodDefinition((MethodDefinitionHandle)impl.MethodDeclaration);
                declKey = (mdReader.GetString(dd.Name), SigParamCount(mdReader, dd));
            }
            else if (impl.MethodDeclaration.Kind == HandleKind.MemberReference)
            {
                var dr = mdReader.GetMemberReference((MemberReferenceHandle)impl.MethodDeclaration);
                var db = mdReader.GetBlobReader(dr.Signature);
                var dh = db.ReadSignatureHeader();
                if (dh.IsGeneric)
                    db.ReadCompressedInteger();
                declKey = (om.SlotName((MemberReferenceHandle)impl.MethodDeclaration), db.ReadCompressedInteger());
            }
            else
                continue;
            if (!virtualSlot.ContainsKey(declKey))
                virtualSlot[declKey] = virtualSlot.Count;
            if (!ownVirtualMethodsOf.TryGetValue(typeHandle, out var owns2))
                ownVirtualMethodsOf[typeHandle] = owns2 = new Dictionary<(string, int), string>();
            owns2[declKey] = bodyInfo.Label;
        }

    // Step 2.5: MemberReferences to corlib methods. Two sources: the
    // externalIntrinsics whitelist above (String.GetPinnableReference /
    // RuntimeHelpers.get_OffsetToStringData), and everything the object
    // model implements (ObjectModel.MapMemberRef: Object/Type/Exception/
    // primitive methods, delegates, interface slots). Any other MemberRef
    // still fails when a method calling it is compiled ("outside this assembly").
    foreach (var mrefHandle in mdReader.MemberReferences)
    {
        var mref = mdReader.GetMemberReference(mrefHandle);
        if (mref.GetKind() != MemberReferenceKind.Method)
            continue;
        int extToken0 = MetadataTokens.GetToken(mrefHandle);
        bool viaTypeRef = mref.Parent.Kind == HandleKind.TypeReference;
        string extTypeName = viaTypeRef ? mdReader.GetString(mdReader.GetTypeReference((TypeReferenceHandle)mref.Parent).Name) : "";
        string extMethodName = mdReader.GetString(mref.Name);
        if (!viaTypeRef || !externalIntrinsics.ContainsKey((extTypeName, extMethodName)))
        {
            // corlib methods the object model implements (ObjectModel.MapMemberRef)
            if (om.MapMemberRef(mrefHandle, virtualSlot) is { } em)
            {
                methodInfo[extToken0] = (em.Label, em.ArgCount, em.ReturnsVoid, !em.IsInstance, em.IsInstance, true, em.IsVirtual);
                if (em.IsVirtual)
                    methodTokenVirtualSlot[extToken0] = em.VirtualSlot;
            }
            continue;
        }

        if (!externalIntrinsics.TryGetValue((extTypeName, extMethodName), out var ext))
            continue;

        int extToken = MetadataTokens.GetToken(mrefHandle);
        methodInfo[extToken] = (ext.Label, ext.ArgCount, ext.ReturnsVoid, !ext.IsInstance, ext.IsInstance, true, false);
    }

    // Implicit implementations of generic corlib interface methods: a slot of
    // one instantiation ("get_Current|<IEnumerator`1<int32>>", see
    // ObjectModel.SlotName) that a type implementing that instantiation did
    // not fill explicitly (MethodImpl, above) gets the type's own virtual
    // method of the same name and parameter count - C#'s implicit interface
    // implementation, found the way the CLR's interface map finds it.
    foreach (var typeHandle in mdReader.TypeDefinitions)
    {
        var implemented = om.GenericInterfacesOf(typeHandle).ToHashSet(StringComparer.Ordinal);
        if (implemented.Count == 0)
            continue;
        foreach (var (slotName, slotPc) in virtualSlot.Keys.ToList())
        {
            int bar = slotName.IndexOf('|');
            if (bar < 0 || !implemented.Contains(slotName.Substring(bar + 1)))
                continue;
            string plain = slotName.Substring(0, bar);
            bool filled = false;
            string? implicitImpl = null;
            for (TypeDefinitionHandle? cur = typeHandle; cur.HasValue && !filled; cur = baseHandleOf.TryGetValue(cur.Value, out var bh) ? bh : null)
            {
                if (!ownVirtualMethodsOf.TryGetValue(cur.Value, out var owns))
                    continue;
                if (owns.ContainsKey((slotName, slotPc)))
                    filled = true;
                else if (implicitImpl == null && owns.TryGetValue((plain, slotPc), out var lbl))
                    implicitImpl = lbl;
            }
            if (filled || implicitImpl == null)
                continue;
            if (!ownVirtualMethodsOf.TryGetValue(typeHandle, out var mine))
                ownVirtualMethodsOf[typeHandle] = mine = new Dictionary<(string, int), string>();
            mine[(slotName, slotPc)] = implicitImpl;
        }
    }

    // Step 3: metadata (field offsets, type sizes, constructors).
    var fieldOffset = new Dictionary<int, int>();
    // A field's byte size and signedness are not kept here: X64CodeGenerator
    // reads them off instr.ResultType (set by Verifier.cs's resolveFieldKind
    // from the same ResolveTypeSize data this step computes offsets from).
    var typeObjectSize = new Dictionary<TypeDefinitionHandle, int>();
    var ctorDeclaringType = new Dictionary<int, TypeDefinitionHandle>();

    // A static field belongs to no instance and is not part of any object's
    // layout: each one gets its own symbol, m12_sfld_{Type}_{Field} (defined
    // in step 7), sized to its real type. Its initial value is zero, the
    // constant a simple .cctor stores (staticFieldInitValue), or whatever a
    // real .cctor stores when it runs (lazily, on first access).
    var staticFieldLabel = new Dictionary<int, string>();
    // Real byte size of each static field (1/2/4/8, or a struct's size):
    // step 7 reserves exactly this much storage, and LdSFld/StSFld access it
    // at that width (their size and signedness come from instr.ResultType).
    var staticFieldSize = new Dictionary<int, int>();

    // Initial values of static fields whose .cctor is only "ldc.i4 X; stsfld
    // F" pairs (e.g. `public static bool DebugMode = false;`, `= true;`, any
    // int/bool/byte constant): resolved by the compiler and written straight
    // into .data (instead of .bss, which is zero) - no code runs for them. A
    // .cctor that does anything else is compiled and runs lazily
    // (realCctors, ObjectModel.EmitCctorFile).
    var staticFieldInitValue = new Dictionary<int, int>();

    // Labels of static fields that hold a heap-managed reference
    // (Object/Array - see GcRefKind): registered as GC roots in step 9.
    // Without them the first collection would free every array that lives
    // only in a static field (the kernel's permanent tables) - data corruption.
    var gcStaticRootLabels = new List<string>();
    // struct-typed static fields: (label, struct type) - their inner object
    // references are added to gcStaticRootLabels as label+offset once every
    // layout is known (after the ComputeLayoutFor loop)
    var staticStructRoots = new List<(string Label, TypeDefinitionHandle Type)>();

    // Instance fields are laid out with their real sizes (ResolveTypeSize):
    // each field is aligned to its own size (at most 8) and the type's total
    // size is rounded up to its largest alignment, as for a C struct.
    //
    // Inheritance-aware layout: every class (not a struct, not an interface)
    // starts with its header (offset 0: the type descriptor pointer that
    // newobj writes and callvirt reads); its own fields start after the
    // header (a root class) or after the end of its base's fields (a derived
    // class - typeObjectSize of the base, computed recursively and memoized
    // here). A struct has no header and no base.

    var layoutComputed = new HashSet<TypeDefinitionHandle>();

    int ComputeLayoutFor(TypeDefinitionHandle typeHandle)
    {
        if (layoutComputed.Contains(typeHandle))
            return typeObjectSize.TryGetValue(typeHandle, out var cached) ? cached : 0;
        layoutComputed.Add(typeHandle); // before recursing: a broken / cyclic hierarchy cannot loop

        var type = mdReader.GetTypeDefinition(typeHandle);
        string typeNameForFields = mdReader.GetString(type.Name); // short name - kept for diagnostics only
        string qNameForFields = qualifiedTypeName[typeHandle];
        bool isStructHere = isStructType.TryGetValue(typeHandle, out var s) && s;
        bool isInterfaceHere = isInterfaceOf.TryGetValue(typeHandle, out var i) && i;
        var structFieldList = new List<StructFieldInfo>();

        int offset;
        if (isStructHere || isInterfaceHere)
        {
            offset = 0;
        }
        else if (baseHandleOf.TryGetValue(typeHandle, out var baseHandle) && baseHandle.HasValue)
        {
            offset = ComputeLayoutFor(baseHandle.Value);
        }
        else
        {
            offset = om.ExternalBaseSize(typeHandle);   // header (+ exception message / delegate target+function)
        }

        int maxAlign = 1;
        foreach (var fieldHandle in type.GetFields())
        {
            var field = mdReader.GetFieldDefinition(fieldHandle);
            int ftoken = MetadataTokens.GetToken(fieldHandle);

            if ((field.Attributes & System.Reflection.FieldAttributes.Static) != 0)
            {
                // A literal field (a const, or an enum member such as
                // VGAColor.Black = 0) needs no storage: the C# compiler
                // substitutes its value (ldc.i4) at every use and never emits
                // ldsfld for it. Without this check an enum's members (typed
                // as the enum itself, a value type) would be mistaken for
                // struct-typed static fields.
                if ((field.Attributes & (System.Reflection.FieldAttributes.Literal | System.Reflection.FieldAttributes.HasFieldRVA)) != 0)   // const, or array-initializer data (read only via ldtoken: m12_fdata_*)
                    continue;

                string fieldName = mdReader.GetString(field.Name);
                var sblob = mdReader.GetBlobReader(field.Signature);
                sblob.ReadSignatureHeader();
                var peekReader = sblob; // BlobReader is a struct: this is an independent copy
                byte peek = peekReader.ReadByte();
                string sfldLabel = M12.AOT.CodeGen.SymbolMangler.StaticField(qNameForFields, fieldName);
                // A struct-typed static is plain storage of the struct's size
                // (LdSFld/StSFld treat it like a struct field: address +
                // copy). Object references INSIDE it become GC static roots
                // after all layouts are known (staticStructRoots below). This
                // used to throw - and abort the whole compilation.
                if (peek == 0x11 && peekReader.ReadTypeHandle() is { Kind: HandleKind.TypeDefinition } sth
                    && isStructType.TryGetValue((TypeDefinitionHandle)sth, out var sIsStruct) && sIsStruct)
                    staticStructRoots.Add((sfldLabel, (TypeDefinitionHandle)sth));
                staticFieldLabel[ftoken] = sfldLabel;

                // Read the signature once more with ResolveTypeSize: the
                // reference kind (GC roots) and the real size of the field.
                var rkBlob = mdReader.GetBlobReader(field.Signature);
                rkBlob.ReadSignatureHeader();
                int sfldSize = ResolveTypeSize(ref rkBlob, structSizes, out var sfldRefKind, out _, out _, out _, out _);
                staticFieldSize[ftoken] = sfldSize;
                if (sfldRefKind != GcRefKind.None)
                    gcStaticRootLabels.Add(sfldLabel);
                continue;
            }

            var blob = mdReader.GetBlobReader(field.Signature);
            blob.ReadSignatureHeader();
            // Only the size is needed for the layout here: a field's
            // kind / width / signedness are resolved by Verifier.cs's
            // resolveFieldKind when the field is accessed. A struct also
            // records each field's GcRefKind (structFields - see
            // StructAbi.ClassifyEightbytes); a nested struct field is
            // flattened into its own reference fields.
            int size = ResolveTypeSize(ref blob, structSizes, out var fieldKind, out _, out _, out _, out _);

            // natural alignment, at most 8 (a nested struct field aligns like
            // its widest member - same rule as the struct-size pre-pass)
            int falign = Math.Min(size, 8);
            offset = AlignUp(offset, falign);
            fieldOffset[ftoken] = offset;
            if (isStructHere)
            {
                var nb = mdReader.GetBlobReader(field.Signature);
                nb.ReadSignatureHeader();
                if (nb.ReadByte() == 0x11 && nb.ReadTypeHandle() is { Kind: HandleKind.TypeDefinition } nth
                    && isStructType.TryGetValue((TypeDefinitionHandle)nth, out var nIsStruct) && nIsStruct)
                {
                    ComputeLayoutFor((TypeDefinitionHandle)nth);
                    foreach (var inner in structFields[(TypeDefinitionHandle)nth])
                        structFieldList.Add(new StructFieldInfo(offset + inner.Offset, inner.Size, inner.Kind));
                }
                else
                    structFieldList.Add(new StructFieldInfo(offset, size, fieldKind));
            }
            offset += size;
            if (falign > maxAlign) maxAlign = falign;
        }

        if (isStructHere)
            structFields[typeHandle] = structFieldList.ToArray();

        int total = AlignUp(offset, maxAlign);
        typeObjectSize[typeHandle] = total;
        return total;
    }

    foreach (var typeHandle in mdReader.TypeDefinitions)
    {
        ComputeLayoutFor(typeHandle);

        var type = mdReader.GetTypeDefinition(typeHandle);
        foreach (var methodHandle in type.GetMethods())
        {
            var method = mdReader.GetMethodDefinition(methodHandle);
            string methodName = mdReader.GetString(method.Name);
            if (methodName != ".ctor")
                continue;

            int ctorToken = MetadataTokens.GetToken(methodHandle);
            ctorDeclaringType[ctorToken] = typeHandle;
        }
    }

    // GC roots inside struct-typed statics: every object/array reference
    // field of the struct, recursively through nested structs, registered
    // as `label+offset` (the GC root list holds slot ADDRESSES).
    void AddStructRefOffsets(TypeDefinitionHandle th, int baseOff, List<int> acc)
    {
        foreach (var fh in mdReader.GetTypeDefinition(th).GetFields())
        {
            var fd = mdReader.GetFieldDefinition(fh);
            if ((fd.Attributes & System.Reflection.FieldAttributes.Static) != 0)
                continue;
            int off = baseOff + fieldOffset[MetadataTokens.GetToken(fh)];
            var fb = mdReader.GetBlobReader(fd.Signature);
            fb.ReadSignatureHeader();
            var peekB = fb;
            if (peekB.ReadByte() == 0x11 && peekB.ReadTypeHandle() is { Kind: HandleKind.TypeDefinition } nth
                && isStructType.TryGetValue((TypeDefinitionHandle)nth, out var nIsStruct) && nIsStruct)
            {
                AddStructRefOffsets((TypeDefinitionHandle)nth, off, acc);
                continue;
            }
            ResolveTypeSize(ref fb, structSizes, out var rk, out _, out _, out _, out _);
            if (rk != GcRefKind.None)
                acc.Add(off);
        }
    }
    foreach (var (label, sty) in staticStructRoots)
    {
        var offs = new List<int>();
        AddStructRefOffsets(sty, 0, offs);
        foreach (int off in offs)
            gcStaticRootLabels.Add(off == 0 ? label : $"{label}+{off}");
    }

    // Heap layouts for the collector (docs/EN/GC.md §12): which 8-byte words of
    // a block may hold a reference. A C# program's newobj / newarr / box
    // store the block's layout in its header (X64CodeGenerator.EmitGcLayout)
    // and m12_gc_scan_object reads only those words - an int[] or a string
    // is not scanned at all. A word is listed unless its type certainly
    // holds no reference: string, class, object, array, pointer, byref,
    // native int and anything unknown are listed. The kernel too (since
    // 2026-11-03: GC.md §13) - set M12_GC_CONSERVATIVE_KERNEL=1 to build it
    // without layouts (every word scanned, as before).
    bool gcPreciseHeap = unitTag != "M12_Kernel" || Environment.GetEnvironmentVariable("M12_GC_CONSERVATIVE_KERNEL") != "1";
    var gcLayouts = new SortedDictionary<string, (int Stride, int[] Offsets)>(StringComparer.Ordinal);

    // the words of one value of a field / element signature type at baseOff
    void SigRefOffsets(BlobReader b, int baseOff, int size, List<int> acc)
    {
        byte code = b.ReadByte();
        while (code == 0x1F || code == 0x20 || code == 0x45)   // modreq / modopt (+ a type) / pinned
        {
            if (code != 0x45)
                b.ReadTypeHandle();
            code = b.ReadByte();
        }
        if ((code >= 0x02 && code <= 0x0D) || code == 0x1B)    // bool, char, integers, floats, function pointer
            return;
        if (code == 0x11)
        {
            var vth = b.ReadTypeHandle();
            if (vth.Kind == HandleKind.TypeDefinition)
            {
                var vdef = (TypeDefinitionHandle)vth;
                if (EnumTypes.Underlying.ContainsKey(vdef))
                    return;
                if (isStructType.TryGetValue(vdef, out var vs) && vs)
                {
                    StructRefOffsets(vdef, baseOff, acc);
                    return;
                }
            }
        }
        for (int o = 0; o + 8 <= size; o += 8)
            acc.Add(baseOff + o);
    }
    void StructRefOffsets(TypeDefinitionHandle th, int baseOff, List<int> acc)
    {
        foreach (var fh in mdReader.GetTypeDefinition(th).GetFields())
        {
            var fd = mdReader.GetFieldDefinition(fh);
            if ((fd.Attributes & System.Reflection.FieldAttributes.Static) != 0)
                continue;
            var sb0 = mdReader.GetBlobReader(fd.Signature);
            sb0.ReadSignatureHeader();
            var sizeBlob = sb0;
            int fsize = ResolveTypeSize(ref sizeBlob, structSizes, out _, out _, out _, out _, out _);
            SigRefOffsets(sb0, baseOff + fieldOffset[MetadataTokens.GetToken(fh)], fsize, acc);
        }
    }
    // The precise stack (docs/EN/GC.md §14-15 - the kernel and every C#
    // program): a compiled method's
    // frame map says which of its argument words and which words of its
    // declared locals may hold a reference - the heap layouts' rule
    // (SigRefOffsets). m12_gc_scan_stack reads the rest of the stack
    // conservatively. M12_GC_CONSERVATIVE_STACK=1 builds without (the
    // negative control of `test kgc`).
    bool gcPreciseStack = Environment.GetEnvironmentVariable("M12_GC_CONSERVATIVE_STACK") != "1";
    // per argument (`this` first): whether its word may hold a reference
    bool[] FrameArgRefsOf(MethodDefinition md, bool isInstance)
    {
        var b = mdReader.GetBlobReader(md.Signature);
        var hdr = b.ReadSignatureHeader();
        if (hdr.IsGeneric)
            b.ReadCompressedInteger();
        int pc = b.ReadCompressedInteger();
        ResolveTypeSize(ref b, structSizes, out _, out _, out _, out _, out _);    // the return type
        int argBase = isInstance ? 1 : 0;
        var r = new bool[argBase + pc];
        if (isInstance)
            r[0] = true;                     // an object, or a struct method's managed pointer
        for (int i = 0; i < pc; i++)
        {
            var pb = b;
            int size = ResolveTypeSize(ref b, structSizes, out _, out _, out _, out _, out _);
            var acc = new List<int>();
            SigRefOffsets(pb, 0, Math.Max(size, 8), acc);
            r[argBase + i] = size > 8 || acc.Count > 0;    // a struct > 8 bytes: the address of its copy
        }
        return r;
    }
    // per declared local: the offsets of its words that may hold a reference
    // (null: every word - its slot is not the size this type resolves to)
    List<int>?[] FrameLocalRefsOf(MethodBodyBlock body, int[] slotSizes)
    {
        int count = GetLocalVarCount(mdReader, body);
        var r = new List<int>?[count];
        if (count == 0)
            return r;
        var b = mdReader.GetBlobReader(mdReader.GetStandaloneSignature(body.LocalSignature).Signature);
        b.ReadSignatureHeader();
        b.ReadCompressedInteger();
        for (int i = 0; i < count; i++)
        {
            var lb = b;
            int size = ResolveTypeSize(ref b, structSizes, out _, out _, out _, out _, out _);
            var acc = new List<int>();
            SigRefOffsets(lb, 0, Math.Max(size, 8), acc);
            r[i] = i < slotSizes.Length && slotSizes[i] == (size > 8 ? AlignUp(size, 8) : 8) ? acc : null;
        }
        return r;
    }
    string GcLayoutLabel(int stride, List<int> offsets)
    {
        var offs = offsets.Distinct().OrderBy(o => o).ToArray();
        if (offs.Length == 0)
            stride = 0;
        string label = offs.Length == 0 ? "m12_gcl_none"
            : (stride == 0 ? "m12_gcl_o" : $"m12_gcl_a{stride}") + "_" + string.Join("_", offs);
        if (label.Length > 120)
        {
            ulong h = 14695981039346656037UL;
            foreach (char c in label)
                h = (h ^ c) * 1099511628211UL;
            label = $"m12_gcl_h{h:x16}";
        }
        gcLayouts[label] = (stride, offs);
        return label;
    }
    // a class instance: its own and inherited fields, plus the corlib base's
    // words past the header (an exception's message, a delegate's target)
    string? GcLayoutOfClass(TypeDefinitionHandle th)
    {
        if (!gcPreciseHeap)
            return null;
        var acc = new List<int>();
        var cur = th;
        for (int guard = 0; guard < 64; guard++)
        {
            StructRefOffsets(cur, 0, acc);
            if (baseHandleOf.TryGetValue(cur, out var bh) && bh.HasValue)
            {
                cur = bh.Value;
                continue;
            }
            for (int o = 8; o < om.ExternalBaseSize(cur); o += 8)
                acc.Add(o);
            return GcLayoutLabel(0, acc);
        }
        return null;
    }
    // an array's elements (newarr's element type token)
    string? GcLayoutOfArray(int elemToken)
    {
        if (!gcPreciseHeap)
            return null;
        var h = MetadataTokens.EntityHandle(elemToken);
        int stride = ResolveArrayElemSize(mdReader, elemToken, structSizes);
        var acc = new List<int>();
        if (h.Kind == HandleKind.TypeDefinition)
        {
            var th = (TypeDefinitionHandle)h;
            if (EnumTypes.Underlying.ContainsKey(th))
                return GcLayoutLabel(0, acc);
            if (isStructType.TryGetValue(th, out var st) && st)
            {
                StructRefOffsets(th, 0, acc);
                return GcLayoutLabel(stride, acc);
            }
        }
        else if (h.Kind == HandleKind.TypeReference)
        {
            string name = mdReader.GetString(mdReader.GetTypeReference((TypeReferenceHandle)h).Name);
            if (name is "Boolean" or "SByte" or "Byte" or "Char" or "Int16" or "UInt16" or "Int32" or "UInt32"
                or "Int64" or "UInt64" or "Single" or "Double")
                return GcLayoutLabel(0, acc);
        }
        for (int o = 0; o + 8 <= stride; o += 8)
            acc.Add(o);
        return GcLayoutLabel(stride, acc);
    }
    // a boxed value (box's type token): its descriptor, then the value at +8
    string? GcLayoutOfBox(int typeToken)
    {
        if (!gcPreciseHeap)
            return null;
        var h = MetadataTokens.EntityHandle(typeToken);
        var acc = new List<int>();
        if (h.Kind == HandleKind.TypeDefinition)
        {
            var th = (TypeDefinitionHandle)h;
            if (EnumTypes.Underlying.ContainsKey(th))
                return GcLayoutLabel(0, acc);
            if (isStructType.TryGetValue(th, out var st) && st)
            {
                StructRefOffsets(th, 8, acc);
                return GcLayoutLabel(0, acc);
            }
            return null;
        }
        if (h.Kind == HandleKind.TypeReference
            && mdReader.GetString(mdReader.GetTypeReference((TypeReferenceHandle)h).Name) is "Boolean" or "SByte" or "Byte"
                or "Char" or "Int16" or "UInt16" or "Int32" or "UInt32" or "Int64" or "UInt64" or "Single" or "Double")
            return GcLayoutLabel(0, acc);
        return null;
    }

    // Step 3.5: every type's descriptor (= vtable, ObjectModel.cs) - classes,
    // structs and enums (for boxing), interfaces (cast targets), delegates.
    // For each global slot, walk from the type up to its root (baseHandleOf):
    // the first type on the way with a real body (not an interface/abstract
    // declaration) for that (name, parameter count) wins - a real override.
    // Slots 0..2 nobody overrides get the System.Object defaults (a value
    // type's: the boxed-value defaults); any other unfilled slot is 0 (a
    // detectable null call - C# type checking means callvirt never reaches it).
    // A struct's own override is reached through a box, so its slot holds an
    // unboxing stub (m12_unbox_X: this += 8).
    var vtableLabelOf = new Dictionary<TypeDefinitionHandle, string>();
    var vtableContents = new Dictionary<TypeDefinitionHandle, string[]>();
    int slotCount = virtualSlot.Count;

    foreach (var typeHandle in mdReader.TypeDefinitions)
    {
        if (om.IsModuleType(typeHandle))
            continue;
        bool isValueHere = (isStructType.TryGetValue(typeHandle, out var s) && s) || EnumTypes.Underlying.ContainsKey(typeHandle);

        var slots = new string[slotCount];
        TypeDefinitionHandle? cur = typeHandle;
        while (cur.HasValue)
        {
            if (ownVirtualMethodsOf.TryGetValue(cur.Value, out var owns))
            {
                foreach (var kv in owns)
                {
                    int slot = virtualSlot[kv.Key];
                    if (slots[slot] == null)
                        slots[slot] = isValueHere ? "m12_unbox_" + kv.Value : kv.Value;
                }
            }
            cur = baseHandleOf.TryGetValue(cur.Value, out var bh) ? bh : null;
        }
        slots[0] ??= "m12_rt_obj_tostring";
        slots[1] ??= isValueHere ? "m12_rt_box_equals" : "m12_rt_obj_equals";
        slots[2] ??= isValueHere ? "m12_rt_box_hash_struct" : "m12_rt_obj_hash";
        for (int k = 0; k < slotCount; k++)
            slots[k] ??= "0";

        vtableLabelOf[typeHandle] = om.DescriptorOf(typeHandle);
        vtableContents[typeHandle] = slots;
    }

    // Step 4: the string pool.
    var stringPool = new StringPool();
    foreach (var typeHandle in mdReader.TypeDefinitions)
    {
        var type = mdReader.GetTypeDefinition(typeHandle);
        foreach (var methodHandle in type.GetMethods())
        {
            var method = mdReader.GetMethodDefinition(methodHandle);
            if (method.RelativeVirtualAddress == 0)
                continue;

            try
            {
                var body = peReader.GetMethodBody(method.RelativeVirtualAddress);
                var instrs = ILReader.Decode(body.GetILContent().ToArray());

                foreach (var instr in instrs)
                {
                    if (instr.Op == M12Op.LdStr)
                    {
                        // No catch here: a literal that does not reach the pool used to
                        // be swallowed and surfaced only at link time as an undefined
                        // m12_str_* reference. Now it stops the compiler, naming it.
                        try
                        {
                            var userStringHandle = (UserStringHandle)MetadataTokens.Handle((int)instr.IntOperand);
                            var userStrings = mdReader.GetUserString(userStringHandle);
                            stringPool.AddString(userStrings);
                        }
                        catch (Exception ex) when (ex is not InvalidOperationException)
                        {
                            throw new InvalidOperationException(
                                $"string pool: ldstr token 0x{instr.IntOperand:X8} at IL_{instr.Offset:X4} in {mdReader.GetString(type.Name)}.{mdReader.GetString(method.Name)}: {ex.Message}", ex);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                // A body that does not decode: this method cannot be emitted at all
                // (step 5 reports it as skipped), so its literals are not needed -
                // but it is said, not silent.
                Console.WriteLine($"[STRINGPOOL] {mdReader.GetString(type.Name)}.{mdReader.GetString(method.Name)}: body not decoded ({ex.GetType().Name}: {ex.Message}) - its literals are not pooled");
            }
        }
    }

    // Step 5: compilation.
    int compiled = 0, skipped = 0, hardSkipped = 0;
    // Real IRPhi nodes IRGraphBuilder.Build created across the unit - a
    // diagnostic, printed at the end.
    int totalPhiCount = 0;
    // SSA local optimization: Dominators -> SSA.PlacePhis/Rename -> ConstProp
    // -> CopyProp -> StrengthReduction -> CSE -> DceLocals -> phi strip, run per
    // method by SsaOptPipeline.TryRun behind two safety gates (every block
    // reachable; no local ever has its address taken) - see SsaOptPipeline.cs.
    // These counters are diagnostics.
    int totalSsaMethodsOptimized = 0;
    int totalSsaMethodsSkippedUnreachable = 0;
    int totalSsaMethodsSkippedLocalAddr = 0;
    int totalSsaConstFolded = 0;
    int totalSsaCopiesPropagated = 0;
    int totalStrengthReduced = 0;
    int totalCseEliminated = 0;
    int totalCseTempsCreated = 0;
    int totalSsaStoresKilled = 0;
    int totalSsaPhisPlaced = 0;
    int totalSsaPhisStripped = 0;
    // Whether any method allocates (newobj / newarr): step 9 emits the GC
    // runtime only then - a binary that never allocates does not carry it.
    bool anyHeapAllocation = false;

    // A .cctor that only stores constants is folded into .data below; any
    // other one is REAL and runs lazily (ObjectModel.EmitCctorFile): before
    // the first static field access from outside it, and - for a precise
    // type (no beforefieldinit: an explicit static constructor) - before
    // its first static method call or instance construction. Found in a
    // pre-pass, since methods of other types are compiled before it.
    (bool AllSimple, Dictionary<int, int> Resolved) AnalyzeCctor(MethodDefinition cm)
    {
        var pending = new Stack<long>();
        var resolved = new Dictionary<int, int>();
        try
        {
            var cctorBody = peReader.GetMethodBody(cm.RelativeVirtualAddress);
            foreach (var ci in ILReader.Decode(cctorBody.GetILContent().ToArray()))
            {
                switch (ci.Op)
                {
                    case M12Op.Nop:
                    case M12Op.Ret:
                        break;
                    case M12Op.LdcI4:
                        pending.Push(ci.IntOperand);
                        break;
                    case M12Op.StSFld:
                        if (pending.Count == 0 || !staticFieldLabel.ContainsKey((int)ci.IntOperand))
                            return (false, resolved);
                        resolved[(int)ci.IntOperand] = (int)pending.Pop();
                        break;
                    default:
                        return (false, resolved);
                }
            }
        }
        catch
        {
            return (false, resolved);
        }
        return (true, resolved);
    }
    var realCctors = new Dictionary<TypeDefinitionHandle, (string Base, string Cctor)>();
    foreach (var th in mdReader.TypeDefinitions)
        foreach (var mh in mdReader.GetTypeDefinition(th).GetMethods())
        {
            var cm = mdReader.GetMethodDefinition(mh);
            if (mdReader.GetString(cm.Name) == ".cctor" && cm.RelativeVirtualAddress != 0 && !AnalyzeCctor(cm).AllSimple)
                realCctors[th] = ($"m12_cctor_{M12.AOT.ObjectModel.Sanitize(qualifiedTypeName[th])}", methodInfo[MetadataTokens.GetToken(mh)].Label);
        }
    var fieldDataBlobs = new List<(string Label, byte[] Data)>();
    var fieldDataLabel = new Dictionary<int, string>();
    // ldtoken <field> for an array initializer: the field's RVA bytes
    // (`new int[] { 1, 2, 3 }` = newarr + ldtoken + RuntimeHelpers.InitializeArray).
    string FieldDataOf(int ftok)
    {
        if (fieldDataLabel.TryGetValue(ftok, out var known))
            return known;
        var fd = mdReader.GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.EntityHandle(ftok));
        int rva = fd.GetRelativeVirtualAddress();
        if (rva == 0)
            throw new NotSupportedException($"ldtoken of field 0x{ftok:X}: it has no RVA data");
        var fb = mdReader.GetBlobReader(fd.Signature);
        fb.ReadSignatureHeader();
        byte et = fb.ReadByte();
        int size;
        if (et == 0x11)
        {
            var th = fb.ReadTypeHandle();
            size = th.Kind == HandleKind.TypeDefinition ? mdReader.GetTypeDefinition((TypeDefinitionHandle)th).GetLayout().Size : 0;
        }
        else
            size = et switch { 0x02 or 0x04 or 0x05 => 1, 0x03 or 0x06 or 0x07 => 2, 0x08 or 0x09 => 4, 0x0A or 0x0B => 8, _ => 0 };
        if (size <= 0)
            throw new NotSupportedException($"ldtoken of field 0x{ftok:X}: unknown data size");
        var bytes = peReader.GetSectionData(rva).GetContent(0, size).ToArray();
        string label = $"m12_fdata_{unitTag}_{ftok:X}";
        fieldDataLabel[ftok] = label;
        fieldDataBlobs.Add((label, bytes));
        return label;
    }

    // `constrained. T callvirt M` on a value type T: T's own M (a struct's
    // override, or the runtime routine of a primitive), null = box `this`.
    string? ConstrainedImplOf(int ctok, int mtok)
    {
        var mh = MetadataTokens.EntityHandle(mtok);
        string mname;
        int mpc;
        if (mh.Kind == HandleKind.MethodDefinition)
        {
            var md0 = mdReader.GetMethodDefinition((MethodDefinitionHandle)mh);
            mname = mdReader.GetString(md0.Name);
            mpc = SigParamCount(mdReader, md0);
        }
        else if (mh.Kind == HandleKind.MemberReference)
        {
            var mr = mdReader.GetMemberReference((MemberReferenceHandle)mh);
            var sb0 = mdReader.GetBlobReader(mr.Signature);
            var hd = sb0.ReadSignatureHeader();
            if (hd.IsGeneric)
                sb0.ReadCompressedInteger();
            mname = mdReader.GetString(mr.Name);
            mpc = sb0.ReadCompressedInteger();
        }
        else
            return null;
        var th = MetadataTokens.EntityHandle(ctok);
        if (th.Kind == HandleKind.TypeDefinition)
        {
            foreach (var cand in mdReader.GetTypeDefinition((TypeDefinitionHandle)th).GetMethods())
            {
                var cd = mdReader.GetMethodDefinition(cand);
                if (cd.RelativeVirtualAddress != 0 && mdReader.GetString(cd.Name) == mname && SigParamCount(mdReader, cd) == mpc)
                    return methodInfo[MetadataTokens.GetToken(cand)].Label;
            }
            return null;
        }
        if (th.Kind == HandleKind.TypeReference)
        {
            var (ns0, n0) = Sig.TypeRefNames[(TypeReferenceHandle)th];
            if (ns0 != "System" || n0 is "Object" or "String")
                return null;
            string k0 = M12.AOT.ObjectModel.PrimKind(n0);
            return (mname, mpc) switch
            {
                ("ToString", 0) => $"m12_rt_{k0}_tostring",
                ("GetHashCode", 0) => $"m12_rt_{k0}_hash",
                ("Equals", 1) => $"m12_rt_{k0}_equals_obj",
                _ => null,
            };
        }
        return null;
    }

    foreach (var typeHandle in mdReader.TypeDefinitions)
    {
        var type = mdReader.GetTypeDefinition(typeHandle);
        string typeName = mdReader.GetString(type.Name);

        foreach (var methodHandle in type.GetMethods())
        {
            var method = mdReader.GetMethodDefinition(methodHandle);
            string methodName = mdReader.GetString(method.Name);
            int token = MetadataTokens.GetToken(methodHandle);
            var info = methodInfo[token];

            if (method.RelativeVirtualAddress == 0)
                continue;
            if (methodName == ".cctor")
            {
                // A static constructor that only stores constants into static
                // fields of this assembly (ldc.i4 X + stsfld, any number, any
                // order, then ret) is folded: the values go into
                // staticFieldInitValue and step 7 writes them into .data, so
                // `= false` / `= true` / `= 5` runs no code at all. Any other
                // body (calls, newobj, strings, arrays, ...) is compiled like
                // any static void method and runs lazily (realCctors).
                var (allSimple, resolved) = AnalyzeCctor(method);
                if (allSimple && resolved.Count > 0)
                {
                    foreach (var kv in resolved)
                        staticFieldInitValue[kv.Key] = kv.Value;
                    Console.WriteLine($"[OK]     {typeName}.cctor: {resolved.Count} simple constant static-field initializer(s) resolved at compile time");
                    skipped++;
                    continue;
                }
                if (allSimple)
                {
                    // truly empty (just Nop*/Ret, nothing assigned) - nothing to fold, nothing to run.
                    Console.WriteLine($"[OK]     {typeName}.cctor: empty, nothing to do");
                    skipped++;
                    continue;
                }
                // Not a simple-constant pattern: compiled below like any
                // other method; it runs lazily through m12_cctor_* (realCctors).
                Console.WriteLine($"[OK]     {typeName}.cctor: has real side effects - compiled; runs lazily on first access (m12_cctor_*)");
            }
            if (intrinsics.ContainsKey((typeName, methodName)))
            {
                // The body of this method (empty in C#) is not compiled: every
                // call goes straight to the hand-written runtime routine (e.g.
                // m12_rt_print). Compiling it too would define the same label
                // twice at link time.
                Console.WriteLine($"[INTRINSIC] {typeName}.{methodName} -> {info.Label} (Implemented in runtime.asm)");
                continue;
            }

            if (!info.IsSupportedSig)
            {
                Console.WriteLine($"[SKIPPED] {typeName}.{methodName}: {info.ArgCount} arguments exceeds maximum {M12.AOT.CodeGen.X64Abi.MaxArgCount} (including this). Method will be MISSING at link time — fix signature or split params.");
                skipped++;
                hardSkipped++;
                continue;
            }

            try
            {
                var body = peReader.GetMethodBody(method.RelativeVirtualAddress);
                var il = body.GetILContent();
                var instrs = ILReader.Decode(il.ToArray(), stringPool);

                bool isCtor = methodName == ".ctor";
                string? chainedCtorLabel = null;
                bool declIsStruct = isStructType.TryGetValue(typeHandle, out var dis) && dis;
                if (isCtor && !declIsStruct)   // a struct constructor chains to nothing
                {
                    // Every constructor starts with ldarg.0 + [arguments] + call:
                    // either base() outside this assembly (usually
                    // Object::.ctor, which does nothing and is dropped) or
                    // this(...) / base(...) to a constructor of this assembly,
                    // which runs. The decision is ProcessCtorChainCall's.
                    var (body2, chainLabel) = ProcessCtorChainCall(instrs, methodInfo, ctorDeclaringType, typeHandle, mdReader);
                    instrs = body2;
                    chainedCtorLabel = chainLabel;
                }

                int[] localSizes = GetLocalSizes(mdReader, body, structSizes, out var localRefKinds, out var localWidths, out var localStructTokens);
                var argRefKinds = GetParamRefKinds(mdReader, method, structSizes, info.IsInstance, out var argWidths, out var argStructTokens, out var argSizes);
                if (info.IsInstance && declIsStruct)
                    argRefKinds[0] = GcRefKind.None;   // a struct method's `this` is a managed pointer, not an object

                // The try/catch/finally/fault regions of this method: the raw
                // EH metadata (fat method header, extra sections) is already
                // decoded by System.Reflection.Metadata; BuildEhRegions
                // translates it into the compiler's own model
                // (IL/ExceptionHandler.cs).
                var ehRegions = BuildEhRegions(body, typeName, methodName, om);

                // Any newobj / newarr: this binary needs the GC (step 9).
                if (!anyHeapAllocation && instrs.Any(i => i.Op == M12.AOT.IL.M12Op.NewObj || i.Op == M12.AOT.IL.M12Op.NewArr))
                    anyHeapAllocation = true;

                // (lightweight verification pass - see IL/Verifier.cs):
                // catches malformed IL (bad branch targets, out-of-range
                // arg/local indices, fall-off-the-end bodies) right here with
                // a clear IL-offset message, before X64CodeGenerator can turn
                // any of it into a silent miscompile or a cryptic NASM-stage
                // failure. Runs inside this method's existing try/catch, so a
                // verification failure is reported exactly like any other
                // NotSupportedException below: [SKIPPED] + hard failure count.
                //
                // Typed stack simulation: the three resolver closures
                // below mirror the ones passed to X64CodeGenerator further
                // down (callToken/fieldToken/ctorToken) - same tokens, same
                // metadata, just resolved to a GcRefKind shape instead of a
                // NASM label/offset, since that's the only extra information
                // the Verifier needs that codegen doesn't already look up.
                GcRefKind currentReturnKind = GetReturnRefKind(mdReader, method, structSizes, out bool currentReturnWide);
                // struct return types: this method's own, and a call target's
                // (intrinsics / external BCL never return structs)
                var currentReturnStruct = ReturnStructOf(mdReader, method, structSizes);
                (int StructToken, int Size) CallReturnStruct(int callToken)
                {
                    var h = MetadataTokens.EntityHandle(callToken);
                    if (h.Kind != HandleKind.MethodDefinition)
                        return (0, 0);
                    return ReturnStructOf(mdReader, mdReader.GetMethodDefinition((MethodDefinitionHandle)h), structSizes);
                }
                // The Verifier's view of a call's return: CallReturnStruct, or the float
                // sentinel of a float / double return (codegen keeps CallReturnStruct:
                // a float comes back in rax like any 8-byte scalar).
                (int StructToken, int Size) VerifierReturn(int callToken)
                {
                    var h = MetadataTokens.EntityHandle(callToken);
                    if (h.Kind == HandleKind.StandaloneSignature)
                    {
                        var ss = om.StandaloneMethodSig(callToken);
                        return (ss.RetToken, ss.RetSize);
                    }
                    var rs = CallReturnStruct(callToken);
                    if (rs.StructToken != 0)
                        return rs;
                    if (h.Kind == HandleKind.MethodDefinition)
                        return (ReturnFloatTok(mdReader, mdReader.GetMethodDefinition((MethodDefinitionHandle)h).Signature, structSizes), 8);
                    if (h.Kind == HandleKind.MemberReference)
                        return (ReturnFloatTok(mdReader, mdReader.GetMemberReference((MemberReferenceHandle)h).Signature, structSizes), 8);
                    return (0, 0);
                }
                // resolveCall / resolveCtor are named so IRGraphBuilder.Build
                // below reuses the exact same resolution logic - it needs the
                // real parameter count for Call/CallVirt/NewObj (to know how many
                // stack values to pop into a node's Args list), which is
                // metadata Verifier already resolves for its own PopArgs but
                // that isn't available from the instruction stream alone.
                Func<int, (GcRefKind[] ParamKinds, bool[] ParamWidths, int[] ParamSizes, int[] ParamStructTokens, GcRefKind ReturnKind, bool ReturnWide, bool ReturnsVoid)> resolveCall = token =>
                {
                    if (MetadataTokens.EntityHandle(token).Kind == HandleKind.StandaloneSignature)
                    {
                        // calli: the function pointer's own signature
                        var ss = om.StandaloneMethodSig(token);
                        return (ss.Kinds, ss.Widths, ss.Sizes, ss.StructTokens, ss.RetKind, ss.RetWide, ss.ReturnsVoid);
                    }
                    // Mirrors codegen's OWN callToken resolver just
                    // below (methodInfo first) rather than assuming every
                    // call token is a MethodDefinitionHandle - a `fixed
                    // (char* p = someString)` compiles to a call to
                    // String.GetPinnableReference() via a MemberReference
                    // token, resolved not through mdReader.GetMethodDefinition
                    // but through the externalIntrinsics whitelist at step
                    // 2.5 above (methodInfo[extToken] there). Getting this
                    // wrong doesn't just misreport one call - VGA.Write/
                    // DebugWrite/DebugLine/InfoWrite (and anything else
                    // using `fixed` on a string) would hard-fail to
                    // "compile" at all, caught the moment this was run
                    // against the real kernel DLL.
                    if (!methodInfo.TryGetValue(token, out var target))
                        throw new NotSupportedException($"Call to method outside this assembly (token 0x{token:X})");
                    var handle = MetadataTokens.EntityHandle(token);
                    if (handle.Kind == HandleKind.MethodDefinition)
                    {
                        var targetDef = mdReader.GetMethodDefinition((MethodDefinitionHandle)handle);
                        var paramKinds = GetParamRefKinds(mdReader, targetDef, structSizes, target.IsInstance, out var paramWidths, out var paramStructTokens, out var paramSizes);
                        if (target.IsInstance && isStructType.TryGetValue(targetDef.GetDeclaringType(), out var tis) && tis)
                            paramKinds[0] = GcRefKind.None;
                        var retKind = GetReturnRefKind(mdReader, targetDef, structSizes, out var retWide);
                        return (paramKinds, paramWidths, paramSizes, paramStructTokens, retKind, retWide, target.ReturnsVoid);
                    }
                    // The only other possibility methodInfo could contain
                    // this token for is one of the two whitelisted
                    // external-BCL intrinsics (see externalIntrinsics
                    // above) - both take and return only plain,
                    // non-heap-tracked, non-wide values (a string's own
                    // GcRefKind is None too - see ResolveTypeSize's
                    // String case; neither takes/returns a long/ulong).
                    if (handle.Kind == HandleKind.MemberReference && !target.Label.StartsWith("m12_rt_string") && target.Label != "m12_rt_offset_to_string_data")
                    {
                        var ms = om.MemberRefSig((MemberReferenceHandle)handle);
                        return (ms.Kinds, ms.Widths, ms.Sizes, ms.StructTokens, ms.RetKind, ms.RetWide, target.ReturnsVoid);
                    }
                    var flatSizes = new int[target.ArgCount];
                    for (int k = 0; k < flatSizes.Length; k++) flatSizes[k] = 8;
                    return (new GcRefKind[target.ArgCount], new bool[target.ArgCount], flatSizes, new int[target.ArgCount], GcRefKind.None, false, target.ReturnsVoid);
                };
                Func<int, (GcRefKind[] ParamKinds, bool[] ParamWidths, int[] ParamSizes, int[] ParamStructTokens, GcRefKind ReturnKind)> resolveCtor = token =>
                {
                    if (!methodInfo.TryGetValue(token, out var ctorTarget))
                        throw new NotSupportedException($"Constructor outside this assembly (token 0x{token:X})");
                    var handle = MetadataTokens.EntityHandle(token);
                    if (handle.Kind == HandleKind.MemberReference)
                    {
                        // a corlib constructor (exception, delegate): its explicit parameters
                        var ms = om.MemberRefSig((MemberReferenceHandle)handle);
                        return (ms.Kinds[1..], ms.Widths[1..], ms.Sizes[1..], ms.StructTokens[1..], GcRefKind.Object);
                    }
                    if (handle.Kind != HandleKind.MethodDefinition)
                        throw new NotSupportedException($"Constructor via unexpected token kind (token 0x{token:X})");
                    var ctor = mdReader.GetMethodDefinition((MethodDefinitionHandle)handle);
                    // isInstance:false - NewObj pops only the EXPLICIT
                    // constructor arguments (the `this` being constructed
                    // doesn't exist on the stack yet), so no synthetic
                    // this-slot should be prepended here - see
                    // Program.cs's own ctorToken resolver a bit further
                    // down for the same "ArgCount - 1" reasoning.
                    var paramKinds = GetParamRefKinds(mdReader, ctor, structSizes, isInstance: false, out var paramWidths, out var paramStructTokens, out var paramSizes);
                    return (paramKinds, paramWidths, paramSizes, paramStructTokens, GcRefKind.Object);
                };
                Verifier.Verify(
                    $"{typeName}.{methodName}", instrs, info.ArgCount, localSizes.Length,
                    argRefKinds, argWidths, argSizes, argStructTokens, localRefKinds, localWidths, localSizes, localStructTokens,
                    currentReturnKind, currentReturnWide, info.ReturnsVoid, ehRegions,
                    resolveCall: resolveCall,
                    resolveCtor: resolveCtor,
                    resolveFieldKind: token =>
                    {
                        var kind = GetFieldRefKind(mdReader, token, structSizes, out var wide, out var size, out var signed, out var structToken, out var numericKind);
                        return (kind, numericKind, size, signed, structToken);
                    },
                    resolveReturnStruct: VerifierReturn,
                    currentReturnStruct: currentReturnStruct.StructToken != 0 ? currentReturnStruct : (ReturnFloatTok(mdReader, method.Signature, structSizes), 8),
                    resolveElemStruct: t =>
                    {
                        var eh = MetadataTokens.EntityHandle(t);
                        if (eh.Kind == HandleKind.TypeDefinition && structSizes.TryGetValue((TypeDefinitionHandle)eh, out int esz))
                            return (t, esz);
                        return (0, 0);
                    },
                    entryDepths: out var entryDepths,
                    exitDepths: out var exitDepths,
                    resolveType: t => om.TypeOf(t).Verify,
                    resolveCtorValue: t => ctorDeclaringType.TryGetValue(t, out var vct) && isStructType.TryGetValue(vct, out var vcs) && vcs
                        ? om.TypeOf(MetadataTokens.GetToken(vct)).Verify.Value
                        : null);

                // Pure control-flow geometry over the same, already-verified
                // instruction list (VerifyStack above remains the sole
                // source of truth for stack-shape/type correctness) - now
                // consumed below (X64CodeGenerator iterates blocks in this
                // order instead of the old flat instrs list).
                var blocks = BasicBlockBuilder.Build(instrs, ehRegions);

                // X64CodeGenerator iterates
                // `blocks` and dispatches on each block's own emission-order
                // node list (irGraph) instead of switching on raw M12Op off
                // the flat instrs list - see X64CodeGenerator.cs's own class
                // doc comment and docs/EN/CompilerArchitecture.md's node-based
                // IR section for the full design (why this is scoped
                // per-block, and why it deliberately does not walk
                // Left/Right/Args to drive emission order).
                var irGraph = IRGraphBuilder.Build(blocks, resolveCall, resolveCtor, info.ReturnsVoid, entryDepths, out int methodPhiCount);
                totalPhiCount += methodPhiCount;

                // SSA local optimization - see SsaOptPipeline.TryRun's own
                // doc comment for the two safety gates. Purely additive: a
                // method that doesn't qualify compiles exactly as it did
                // before this pipeline existed.
                // -O0 (see OptLevel): the whole pipeline - SSA, ConstProp,
                // CopyProp, StrengthReduction, CSE, DceLocals - is skipped; the
                // code generator then works on the IR exactly as built.
                var ssaResult = optimize
                    ? SSAOptPipeline.TryRun(irGraph, blocks, localSizes.Length)
                    : SSAOptPipeline.Result.Disabled;
                if (ssaResult.Ran)
                {
                    totalSsaMethodsOptimized++;
                    totalSsaConstFolded += ssaResult.ConstFolded;
                    totalSsaCopiesPropagated += ssaResult.CopiesPropagated;
                    totalStrengthReduced += ssaResult.StrengthReduced;
                    totalSsaStoresKilled += ssaResult.StoresKilled;
                    totalSsaPhisPlaced += ssaResult.PhisPlaced;
                    totalSsaPhisStripped += ssaResult.PhisStripped;

                    // CSE temps don't exist in the real CIL LocalVarSig - a
                    // brand-new "temp" slot has to be appended to the two
                    // arrays X64CodeGenerator actually consumes (localSizes
                    // for frame-size/offset math, localRefKinds for GC
                    // classification - Verifier already finished running
                    // above, and nothing else downstream assumes these
                    // arrays' length matches the original CIL local count).
                    if (ssaResult.CseNewTemps.Count > 0)
                    {
                        int oldCount = localSizes.Length;
                        int newCount = oldCount + ssaResult.CseNewTemps.Count;
                        Array.Resize(ref localSizes, newCount);
                        Array.Resize(ref localRefKinds, newCount);
                        for (int t = 0; t < ssaResult.CseNewTemps.Count; t++)
                        {
                            var ty = ssaResult.CseNewTemps[t];
                            localSizes[oldCount + t] = ty.ByteSize > 8 ? AlignUp(ty.ByteSize, 8) : 8;
                            localRefKinds[oldCount + t] = ty.Kind switch
                            {
                                TypeKind.Object => GcRefKind.Object,
                                TypeKind.Array => GcRefKind.Array,
                                _ => GcRefKind.None
                            };
                        }
                        totalCseEliminated += ssaResult.CseEliminated;
                        totalCseTempsCreated += ssaResult.CseNewTemps.Count;
                    }
                }
                else
                {
                    if (!ssaResult.AllBlocksReachable)
                        totalSsaMethodsSkippedUnreachable++;
                    if (ssaResult.HadLocalAddr)
                        totalSsaMethodsSkippedLocalAddr++;
                }

                // `throw;` (rethrow): every catch handler that contains one
                // gets a hidden object local; its prologue saves the caught
                // object there (X64CodeGenerator.RethrowSlots). Appended
                // after every real local (and CSE temp), so no existing
                // slot moves.
                var rethrowSlots = new Dictionary<int, int>();
                foreach (var ri in instrs)
                {
                    if (ri.Op != M12Op.Rethrow)
                        continue;
                    var handler = ehRegions
                        .Where(eh => eh.Kind == EhKind.Catch && eh.HandlerStart <= ri.Offset && ri.Offset < eh.HandlerEnd)
                        .OrderBy(eh => eh.HandlerEnd - eh.HandlerStart)
                        .FirstOrDefault();
                    if (handler == null)
                        throw new NotSupportedException($"rethrow at IL_{ri.Offset:X4} is not inside a catch handler");
                    if (rethrowSlots.ContainsKey(handler.HandlerStart))
                        continue;
                    int slotIndex = localSizes.Length;
                    Array.Resize(ref localSizes, slotIndex + 1);
                    Array.Resize(ref localRefKinds, slotIndex + 1);
                    localSizes[slotIndex] = 8;
                    localRefKinds[slotIndex] = GcRefKind.Object;
                    rethrowSlots[handler.HandlerStart] = slotIndex;
                }

                var gen = new X64CodeGenerator(
                    info.Label,
                    info.ArgCount,
                    localSizes,
                    info.ReturnsVoid,
                    blocks,
                    irGraph,
                    callToken =>
                    {
                        if (!methodInfo.TryGetValue(callToken, out var target))
                            throw new NotSupportedException(
                                $"Call to method outside this assembly (token 0x{callToken:X})");
                        if (!target.IsSupportedSig)
                            throw new NotSupportedException(
                                $"Call to {target.Label}: more than {M12.AOT.CodeGen.X64Abi.MaxArgCount} arguments (this + explicit params), or a struct param/return, or an instance method declared directly on a struct");
                        // callvirt to a really virtual method (of a class or an
                        // interface): also return its global slot, so EmitCall
                        // dispatches through the vtable of `this` instead of
                        // calling target.Label directly. A non-virtual method
                        // (even called through callvirt, which C# uses for its
                        // free null check) gets -1 and is called directly - it
                        // has exactly one implementation.
                        int vslot = target.IsVirtual && methodTokenVirtualSlot.TryGetValue(callToken, out var vs) ? vs : -1;
                        return (target.Label, target.ArgCount, target.ReturnsVoid, target.IsInstance, target.IsVirtual, vslot);
                    },
                    fieldToken =>
                    {
                        if (!fieldOffset.TryGetValue(fieldToken, out var off))
                            throw new NotSupportedException($"Access to field outside this assembly (token 0x{fieldToken:X})");
                        // Only the offset: size and signedness come from
                        // instr.ResultType (Verifier.cs's resolveFieldKind, via
                        // GetFieldRefKind).
                        return off;
                    },
                    ctorToken =>
                    {
                        if (!methodInfo.TryGetValue(ctorToken, out var ctor))
                            throw new NotSupportedException(
                                $"Constructor outside this assembly (token 0x{ctorToken:X})");
                        var ctorHandle0 = MetadataTokens.EntityHandle(ctorToken);
                        if (ctorHandle0.Kind == HandleKind.MemberReference)
                        {
                            // a corlib exception / delegate: header + message (16) or
                            // header + target + function (24), the synthetic descriptor
                            var mr0 = mdReader.GetMemberReference((MemberReferenceHandle)ctorHandle0);
                            var g0 = Sig.GenericTypeOf(mdReader, mr0.Parent);
                            var nm0 = g0.Kind == HandleKind.TypeReference ? Sig.TypeRefNames[(TypeReferenceHandle)g0] : ("", "");
                            var ms0 = om.MemberRefSig((MemberReferenceHandle)ctorHandle0);
                            bool dlg = M12.AOT.ObjectModel.IsDelegateName(nm0.Item2);
                            return (dlg ? 24 : 16, ctor.Label, ctor.ArgCount - 1, om.External(nm0.Item1, nm0.Item2), ms0.Kinds[1..]);
                        }
                        if (!ctorDeclaringType.TryGetValue(ctorToken, out var declType))
                            throw new NotSupportedException(
                                $"Could not resolve declaring type for constructor (token 0x{ctorToken:X})");
                        if (!ctor.IsSupportedSig)
                            throw new NotSupportedException(
                                $"Constructor {ctor.Label}: more than {M12.AOT.CodeGen.X64Abi.MaxArgCount} arguments (this + explicit params), or a struct param/return, or an instance method declared directly on a struct");

                        int explicitParamCount = ctor.ArgCount - 1; // minus `this`
                        // the type's own descriptor (vtable) label; "" = nothing
                        // to write into the object header (newobj skips it)
                        string vtableLabel = vtableLabelOf.TryGetValue(declType, out var vl) ? vl : "";
                        // The constructor's explicit-parameter GcRefKinds:
                        // EmitNewObj records which Object/Array arguments are
                        // live in the argument area at the `call m12_rt_alloc`
                        // instant (its per-call-site safepoint table).
                        var handle = MetadataTokens.EntityHandle(ctorToken);
                        var ctorDef = mdReader.GetMethodDefinition((MethodDefinitionHandle)handle);
                        var ctorParamKinds = GetParamRefKinds(mdReader, ctorDef, structSizes, isInstance: false, out _, out _, out _);
                        return (typeObjectSize[declType], ctor.Label, explicitParamCount, vtableLabel, ctorParamKinds);
                    },
                    stringToken =>
                    {
                        try
                        {
                            var userStringHandle = (UserStringHandle)MetadataTokens.Handle(stringToken);
                            var userStr = mdReader.GetUserString(userStringHandle);
                            return StrLabel(stringPool.GetOffset(userStr));
                        }
                        catch
                        {
                            throw new NotSupportedException($"String resolution failed for token 0x{stringToken:X}");
                        }
                    },
                    staticFieldToken =>
                    {
                        if (!staticFieldLabel.TryGetValue(staticFieldToken, out var label))
                            throw new NotSupportedException($"Access to static field outside this assembly (token 0x{staticFieldToken:X})");
                        // Only the label: size and signedness come from
                        // instr.ResultType, as for instance fields.
                        return label;
                    },
                    // initobj T: zero one value of T - a struct's size, a
                    // primitive's or an enum's, or one reference (a class type:
                    // `default(T)` of a generic method specialized to a class).
                    initobjToken => ResolveArrayElemSize(mdReader, initobjToken, structSizes),
                    elemToken => ResolveArrayElemSize(mdReader, elemToken, structSizes),
                    // A direct `call` (not callvirt) to an instance method is
                    // refused unless its label is in this list. The exceptions:
                    //   - `fixed (char* p = someString)` calls
                    //     String.GetPinnableReference() directly (a safe
                    //     intrinsic that only returns `this`);
                    //   - this(...) / base(...) chained by this constructor, a
                    //     direct call to another constructor.
                    chainedCtorLabel != null
                        ? new HashSet<string> { "m12_rt_string_get_pinnable_reference", chainedCtorLabel }
                        : new HashSet<string> { "m12_rt_string_get_pinnable_reference" },
                    argRefKinds: argRefKinds,
                    localRefKinds: localRefKinds,
                    ehRegions: ehRegions,
                    argStructCopyBytes: StructCopySizes(argStructTokens, argSizes),
                    ilEntryDepths: entryDepths,
                    ilExitDepths: exitDepths,
                    // struct returns >8 bytes: hidden buffer (last argument)
                    structReturnSize: currentReturnStruct.Size > 8 ? currentReturnStruct.Size : 0,
                    resolveCallReturnSize: t => { var rs = CallReturnStruct(t); return rs.Size > 8 ? rs.Size : 0; });

                gen.RethrowSlots = rethrowSlots;
                if (gcPreciseStack)
                {
                    gen.FrameArgRefs = FrameArgRefsOf(method, info.IsInstance);
                    gen.FrameLocalRefs = FrameLocalRefsOf(body, localSizes);
                }
                // object model (ObjectModel.cs / CodeGen/X64Features.cs)
                gen.TypeInfoOf = t => om.TypeOf(t).Gen;
                // heap layouts (C# programs only - see GcLayoutOfClass):
                // a corlib exception's / delegate's one reference is at +8
                gen.GcLayoutOfNewObj = t => ctorDeclaringType.TryGetValue(t, out var lt) ? GcLayoutOfClass(lt)
                    : gcPreciseHeap && MetadataTokens.EntityHandle(t).Kind == HandleKind.MemberReference ? GcLayoutLabel(0, new List<int> { 8 }) : null;
                gen.GcLayoutOfArray = GcLayoutOfArray;
                gen.GcLayoutOfBox = GcLayoutOfBox;
                gen.ResolveCalliSig = t =>
                {
                    var ss = om.StandaloneMethodSig(t);
                    if (ss.RetToken > 0 && ss.RetSize > 8)
                        throw new NotSupportedException("calli returning a struct larger than 8 bytes is not supported");
                    return (ss.Kinds.Length, ss.ReturnsVoid);
                };
                gen.CatchTypeDescriptor = om.CatchDescriptor;
                gen.MethodLabelOf = t => methodInfo.TryGetValue(t, out var mi) ? mi.Label : throw new NotSupportedException($"ldftn of a method outside this assembly (token 0x{t:X})");
                gen.VirtualSlotOf = t => methodInfo.TryGetValue(t, out var mi2) && mi2.IsVirtual && methodTokenVirtualSlot.TryGetValue(t, out var vs2) ? vs2 : -1;
                gen.CtorIsValueType = t => ctorDeclaringType.TryGetValue(t, out var ct) && isStructType.TryGetValue(ct, out var cs) && cs;
                gen.ConstrainedImpl = (ct, mt) => ConstrainedImplOf(ct, mt);
                gen.FieldDataOf = FieldDataOf;
                gen.HardwareFaultExceptions = unitTag != "M12_Kernel";
                gen.CctorOfStaticField = ft =>
                {
                    var fh = MetadataTokens.EntityHandle(ft);
                    if (fh.Kind != HandleKind.FieldDefinition)
                        return null;
                    var dt = mdReader.GetFieldDefinition((FieldDefinitionHandle)fh).GetDeclaringType();
                    return realCctors.TryGetValue(dt, out var rc) ? rc.Base : null;
                };
                if (realCctors.TryGetValue(typeHandle, out var ownCctor))
                {
                    if (methodName == ".cctor")
                        gen.CurrentCctorBase = ownCctor.Base;
                    else if ((type.Attributes & System.Reflection.TypeAttributes.BeforeFieldInit) == 0 && (info.IsStatic || methodName == ".ctor"))
                        gen.PrologueCctorBase = ownCctor.Base;
                }
                string asm = gen.Generate();
                string outFile = Path.Combine(outDir, $"{info.Label}.asm");
                File.WriteAllText(outFile, asm);
                string methodType = info.IsInstance ? "instance" : "static";
                string virtualFlag = info.IsVirtual ? " [virtual]" : "";
                Console.WriteLine($"[OK]     {typeName}.{methodName} ({methodType}){virtualFlag} -> {outFile}");
                compiled++;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SKIPPED] {typeName}.{methodName}: {ex.Message} (method will be MISSING at link time)");
                skipped++;
                hardSkipped++;
            }
        }
    }

    Console.WriteLine();
    Console.WriteLine($"Result: Compiled {compiled} - Skipped {skipped} (hard failures: {hardSkipped}).");
    if (hardSkipped > 0)
        Console.WriteLine($"WARNING: {hardSkipped} method(s) missing — link may fail (undefined reference).");
    Console.WriteLine($"IR block-entry merges: {totalPhiCount} real phi node(s) created (diagnostic only - nothing consumes this yet)");
    Console.WriteLine($"SSA local opt: {totalSsaMethodsOptimized} method(s) optimized, {totalSsaMethodsSkippedUnreachable} skipped (unreachable block - EH or dead code), {totalSsaMethodsSkippedLocalAddr} skipped (local address taken) - {totalSsaConstFolded} load(s) const-folded, {totalSsaCopiesPropagated} copy(s) propagated, {totalStrengthReduced} mul/div/rem reduced to shift/and, {totalCseEliminated} common subexpression(s) eliminated ({totalCseTempsCreated} new temp local(s)), {totalSsaStoresKilled} dead store(s) removed, {totalSsaPhisPlaced} phi(s) placed, {totalSsaPhisStripped} phi(s) stripped before lowering");
    Console.WriteLine($"Stack balance (generated code vs IL, CodeGen/StackBalance.cs): {X64CodeGenerator.StackMethods} method(s), {X64CodeGenerator.StackInstructions} instruction boundaries checked - call {X64CodeGenerator.StackCalls}, newobj {X64CodeGenerator.StackNewObjs}, ret {X64CodeGenerator.StackRets} (rsp restored), throw {X64CodeGenerator.StackThrows}, leave {X64CodeGenerator.StackLeaves}, endfinally {X64CodeGenerator.StackEndFinallys}, catch entry {X64CodeGenerator.StackCatchEntries}; a mismatch is a hard failure of that method");
    X64CodeGenerator.ResetStackTotals();
    Console.WriteLine($"Strings in pool: {stringPool.GetAllStrings().Count}, Total size: {stringPool.TotalSize} bytes");

    // Step 6: the bytes of every string literal, in one shared .rodata file.
    if (stringPool.GetAllStrings().Count > 0)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("; ==== Automatic Generation: All User String Pool Constants ====");
        sb.AppendLine("bits 64");

        var labels = stringPool.GetAllStrings()
            .Select(s => StrLabel(stringPool.GetOffset(s)))
            .ToList();
        foreach (var label in labels)
            sb.AppendLine($"global {label}");

        sb.AppendLine("section .rodata");

        foreach (var s in stringPool.GetAllStrings())
        {
            // Non-ASCII literals compile: the byte string (what every M12 string
            // API reads) holds '?' for each such character - the VGA text mode
            // has no Unicode glyphs - and the exact UTF-16 text follows as
            // <label>_w (dw ..., 0) for a future Unicode-aware consumer.
            bool nonAscii = s.Any(ch => ch > 0x7F);

            string label = StrLabel(stringPool.GetOffset(s));
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes(s);
            if (bytes.Length == 0)
            {
                sb.AppendLine($"{label}: db 0");
            }
            else
            {
                string byteList = string.Join(",", bytes.Select(b => b.ToString()));
                sb.AppendLine($"{label}: db {byteList},0");
            }
            if (nonAscii)
            {
                sb.AppendLine($"global {label}_w");
                sb.AppendLine($"{label}_w: dw {string.Join(",", s.Select(ch => ((int)ch).ToString()))},0");
            }
        }

        string stringsFile = Path.Combine(outDir, $"m12_strings_{unitTag}.asm");
        File.WriteAllText(stringsFile, sb.ToString());
        Console.WriteLine($"[OK]     {stringsFile} ({stringPool.GetAllStrings().Count} strings)");
    }

    // Step 7: the symbols of all static fields, in one shared .bss/.data file.
    if (staticFieldLabel.Count > 0)
    {
        // A field whose initial value was resolved (staticFieldInitValue)
        // goes into .data with that value instead of .bss (always zero).
        var labelInitValue = new Dictionary<string, int>();
        foreach (var kv in staticFieldLabel)
            if (staticFieldInitValue.TryGetValue(kv.Key, out var v) && v != 0)
                labelInitValue[kv.Value] = v;

        // Each field's real byte size (1/2/4/8, or a struct's size).
        var labelSize = new Dictionary<string, int>();
        foreach (var kv in staticFieldLabel)
            labelSize[kv.Value] = staticFieldSize.TryGetValue(kv.Key, out var sz) ? sz : 4;

        var labels = staticFieldLabel.Values.Distinct().OrderBy(l => l, StringComparer.Ordinal).ToList();
        var zeroLabels = labels.Where(l => !labelInitValue.ContainsKey(l)).ToList();
        var initLabels = labels.Where(l => labelInitValue.ContainsKey(l)).ToList();

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("; ==== Automatic Generation: All Static Fields (.bss/.data) ====");
        sb.AppendLine("bits 64");
        foreach (var label in labels)
            sb.AppendLine($"global {label}");

        if (zeroLabels.Count > 0)
        {
            sb.AppendLine("section .bss");
            // Every label is aligned on its own (fields have any mix of
            // sizes; one alignment at the top would only align the first).
            // ALIGNB, not ALIGN: ALIGN pads with data bytes, which .bss does
            // not allow (NASM warns "attempt to initialize memory in BSS
            // section"); ALIGNB pads with reservations.
            foreach (var label in zeroLabels)
            {
                int sz = labelSize[label];
                sb.AppendLine($"alignb {Math.Max(1, Math.Min(sz, 8))}");   // a struct static (16, 24, ... bytes) aligns to 8
                sb.AppendLine($"{label}: resb {sz}");
            }
        }

        if (initLabels.Count > 0)
        {
            // fields whose non-zero initial value a simple .cctor provided (e.g. "= true")
            sb.AppendLine("section .data");
            sb.AppendLine("align 4");
            foreach (var label in initLabels)
                sb.AppendLine($"{label}: dd {labelInitValue[label]}");
        }

        string staticFieldsFile = Path.Combine(outDir, $"m12_static_fields_{unitTag}.asm");
        File.WriteAllText(staticFieldsFile, sb.ToString());
        Console.WriteLine($"[OK]     {staticFieldsFile} ({labels.Count} static fields, {initLabels.Count} with resolved non-zero initializer)");
    }

    // Step 7.5: the object model's files (ObjectModel.cs). One descriptor
    // file per type (the archive then links only the types a program uses,
    // with their virtual methods); the synthetic corlib descriptors and the
    // runtime routines (casts, runtime exceptions, Object/primitive methods,
    // delegates, ...) in one file each; one file per lazy static constructor
    // and per array-initializer blob.
    {
        var typeFiles = om.EmitTypeFiles(vtableLabelOf.Keys.OrderBy(t => vtableLabelOf[t], StringComparer.Ordinal), t => vtableContents[t]);
        foreach (var (file, text) in typeFiles)
            File.WriteAllText(Path.Combine(outDir, file), text);
        var (rtCore, rtFmt) = om.EmitRuntime();
        var (extOther, extPrim) = om.EmitExternalTypes(slotCount);
        File.WriteAllText(Path.Combine(outDir, $"m12_objrt_{unitTag}.asm"), rtCore);
        File.WriteAllText(Path.Combine(outDir, $"m12_objrt_fmt_{unitTag}.asm"), rtFmt);
        File.WriteAllText(Path.Combine(outDir, $"m12_types_ext_{unitTag}.asm"), extOther);
        File.WriteAllText(Path.Combine(outDir, $"m12_types_prim_{unitTag}.asm"), extPrim);
        foreach (var (b, cl) in realCctors.Values)
            File.WriteAllText(Path.Combine(outDir, $"{b}.asm"), M12.AOT.ObjectModel.EmitCctorFile(b, cl));
        foreach (var (label, data) in fieldDataBlobs)
            File.WriteAllText(Path.Combine(outDir, $"{label}.asm"), M12.AOT.ObjectModel.EmitFieldDataFile(label, data));
        Console.WriteLine($"[OK]     object model: {typeFiles.Count} type descriptor(s) ({slotCount} virtual slot(s)), " +
            $"{realCctors.Count} lazy static constructor(s), {fieldDataBlobs.Count} array initializer(s)");
    }

    // Step 7.6: m12_<unitTag>_run_cctors - runs every real static
    // constructor now (through its lazy-init function, so each runs once
    // even if first touched earlier). Nothing has to call it: a static
    // constructor runs on its own at first access (docs/EN/CompilerFeatures.md).
    if (realCctors.Count > 0)
    {
        var csb = new System.Text.StringBuilder();
        csb.AppendLine("; ==== Automatic Generation: Static Constructor Runner ====");
        csb.AppendLine("bits 64");
        foreach (var (b, _) in realCctors.Values)
            csb.AppendLine($"extern {b}");
        string runnerLabel = $"m12_{unitTag}_run_cctors";
        csb.AppendLine($"global {runnerLabel}");
        csb.AppendLine("section .text");
        csb.AppendLine($"{runnerLabel}:");
        foreach (var (b, _) in realCctors.Values)
            csb.AppendLine($"    call {b}");
        csb.AppendLine("    ret");

        string cctorsFile = Path.Combine(outDir, $"m12_cctors_{unitTag}.asm");
        File.WriteAllText(cctorsFile, csb.ToString());
        Console.WriteLine($"[OK]     {cctorsFile} ({realCctors.Count} static constructor(s), each also runs lazily on first access)");
    }

    // Step 8: the shared exception-handling runtime (SJLJ frame stack +
    // the m12_ex_throw dispatcher). The object-model runtime throws (bounds,
    // null, casts, overflow), so every unit carries it, try/catch or not.
    {
        string exFile = Path.Combine(outDir, $"m12_exceptions_{unitTag}.asm");
        File.WriteAllText(exFile, BuildExceptionsRuntimeAsm());
        Console.WriteLine($"[OK]     {exFile} (SJLJ exception-handling runtime)");
    }

    // Step 9: the GC runtime, only when this binary allocates somewhere
    // (newobj/newarr). It refers to m12_heap / m12_heap_cursor /
    // m12_free_list, which runtime.asm must declare global.
    if (anyHeapAllocation)
    {
        var gcSb = new System.Text.StringBuilder();
        var gcGen = new GarbageCollectorCodeGenerator(gcSb);
        gcGen.EmitGCSetup();
        gcGen.EmitMarkPhase();
        gcGen.EmitSweepPhase();
        gcGen.EmitFullCollection();

        // Always emitted, even with no static roots (then
        // m12_gc_register_static_roots_<unitTag> is just `ret`), so its caller
        // (Gc.RegisterStaticRoots) always has a symbol to link against.
        var sortedRootLabels = gcStaticRootLabels.OrderBy(l => l, StringComparer.Ordinal).ToList();
        gcGen.EmitStaticRootRegistration(unitTag, sortedRootLabels);
        gcGen.EmitLayouts(gcLayouts);
        gcGen.EmitStackScan(gcPreciseStack);

        string gcFile = Path.Combine(outDir, $"m12_gc_{unitTag}.asm");
        File.WriteAllText(gcFile, gcSb.ToString());
        Console.WriteLine($"[OK]     {gcFile} (Mark & Sweep GC runtime, {sortedRootLabels.Count} static root(s) auto-registered)");
    }

    Console.WriteLine("Done: " + dllPath);
    if (hardSkipped > 0)
        return 1;
    return 0;
} // CompileOne

int exitCode = 0;
foreach (var job in jobs)
{
    int ec = CompileOne(job.Dll, job.OutDir);
    if (ec != 0) { exitCode = ec; break; }
}
return exitCode;

/// <summary>
/// Decides what happens to the base() / this() call at the start of a
/// constructor.
///
/// The IL is always: ldarg.0, zero or more instructions computing the
/// arguments, then the call - the first `call` to a constructor after the
/// ldarg.0 (field initializers run before it and may call other methods).
///
/// Cases:
///   1. this(...) to another constructor of the same type, or base(...) to a
///      constructor of a type declared in this assembly: kept, compiled as a
///      direct call (the caller puts its label in the direct-call
///      allowlist). Layout is inheritance-aware (ComputeLayoutFor), so the
///      base constructor initializes the base's fields at their real offsets.
///   2. A parameterless base() to a type outside this assembly (Object):
///      dropped - it does nothing. Field initializers before it are kept.
///   3. base(args) to a type outside this assembly: rejected with a clear
///      error - there is no compiled implementation to call.
/// </summary>
static (List<ILInstruction> Body, string? ChainedCtorLabel) ProcessCtorChainCall(
    List<ILInstruction> instrs,
    Dictionary<int, (string Label, int ArgCount, bool ReturnsVoid, bool IsStatic, bool IsInstance, bool IsSupportedSig, bool IsVirtual)> methodInfo,
    Dictionary<int, TypeDefinitionHandle> ctorDeclaringType,
    TypeDefinitionHandle currentType,
    MetadataReader mdReader)
{
    int i = 0;
    while (i < instrs.Count && instrs[i].Op == M12Op.Nop) i++;

    if (i >= instrs.Count || instrs[i].Op != M12Op.LdArg || instrs[i].IntOperand != 0)
        throw new NotSupportedException(
            "The constructor must start with ldarg.0 (this) - unexpected pattern at the beginning of ctor");
    int ldarg0Index = i;
    i++;

    int callIdx = -1;
    for (int j = i; j < instrs.Count; j++)
    {
        // the chained constructor call: the first `call` of a .ctor - field
        // initializers run before it and may call other methods themselves
        if (instrs[j].Op == M12Op.Call && IsCtorToken(mdReader, (int)instrs[j].IntOperand)) { callIdx = j; break; }
    }
    if (callIdx < 0)
        throw new NotSupportedException(
            "After ldarg.0 at the beginning of the constructor, a call to the base or this constructor is " +
            "expected - none found (unexpected constructor pattern)");

    int chainedToken = (int)instrs[callIdx].IntOperand;
    bool isInternal = methodInfo.TryGetValue(chainedToken, out var chainedInfo);
    bool isSameType = isInternal
        && ctorDeclaringType.TryGetValue(chainedToken, out var declType)
        && declType.Equals(currentType);
    bool hasExplicitArgs = callIdx > ldarg0Index + 1;

    var rest = instrs.Skip(callIdx + 1).ToList();

    if (isSameType)
        return (instrs, chainedInfo.Label); // this(...): keep and compile as a real call

    // base(...) to a class declared in this assembly: kept, like this(...) -
    // ComputeLayoutFor lays a derived class's own fields out after its
    // base's, so the base constructor initializes the base's fields at their
    // real offsets within the derived object.
    if (isInternal)
        return (instrs, chainedInfo.Label);

    if (!hasExplicitArgs)
        return (rest, null); // parameterless base() to an external type (Object): no-op, drop it

    // Field initializers before a parameterless external base() (`int Tag = 7;`
    // runs before Object::.ctor): keep them, and drop only the base call and
    // its `this` (ldarg.0 right before it) - as nops, so no offset moves.
    if (instrs[callIdx - 1].Op == M12Op.LdArg && instrs[callIdx - 1].IntOperand == 0 && CtorParamCount(mdReader, chainedToken) == 0)
    {
        var kept = new List<ILInstruction>(instrs);
        for (int k = callIdx - 1; k <= callIdx; k++)
            kept[k] = new ILInstruction { Offset = instrs[k].Offset, NextOffset = instrs[k].NextOffset, Op = M12Op.Nop };
        return (kept, null);
    }

    throw new NotSupportedException(
        "Constructor chaining with explicit arguments to a base class outside this assembly is not supported - " +
        "M12 has no compiled implementation to call for a base class it didn't itself compile. Only a " +
        "parameterless base() to an external/unsupported base, this(...) within the same type, or base(...) to " +
        "another type declared in this assembly, are supported.");
}

static bool IsCtorToken(MetadataReader reader, int token)
{
    var h = MetadataTokens.EntityHandle(token);
    if (h.Kind == HandleKind.MethodDefinition)
        return reader.GetString(reader.GetMethodDefinition((MethodDefinitionHandle)h).Name) == ".ctor";
    if (h.Kind == HandleKind.MemberReference)
        return reader.GetString(reader.GetMemberReference((MemberReferenceHandle)h).Name) == ".ctor";
    return false;
}

static int CtorParamCount(MetadataReader reader, int token)
{
    var h = MetadataTokens.EntityHandle(token);
    BlobHandle sig = h.Kind == HandleKind.MethodDefinition ? reader.GetMethodDefinition((MethodDefinitionHandle)h).Signature
        : reader.GetMemberReference((MemberReferenceHandle)h).Signature;
    var blob = reader.GetBlobReader(sig);
    blob.ReadSignatureHeader();
    return blob.ReadCompressedInteger();
}

/// <summary>
/// The raw ExceptionRegions of a method (decoded by System.Reflection.Metadata)
/// -> the compiler's own model (IL/ExceptionHandler.cs): typed catch clauses,
/// `when` filters, finally and fault - see EhKind.
/// </summary>
static List<ExceptionHandler> BuildEhRegions(MethodBodyBlock body, string typeName, string methodName, M12.AOT.ObjectModel om)
{
    var result = new List<ExceptionHandler>();
    if (body.ExceptionRegions.Length == 0)
        return result;

    foreach (var region in body.ExceptionRegions)
    {
        var eh = new ExceptionHandler
        {
            Kind = region.Kind switch
            {
                ExceptionRegionKind.Catch or ExceptionRegionKind.Filter => EhKind.Catch,
                ExceptionRegionKind.Finally => EhKind.Finally,
                ExceptionRegionKind.Fault => EhKind.Fault,
                _ => throw new NotSupportedException(
                    $"{typeName}.{methodName}: unknown exception region kind {region.Kind}"),
            },
            TryStart = region.TryOffset,
            TryEnd = region.TryOffset + region.TryLength,
            HandlerStart = region.HandlerOffset,
            HandlerEnd = region.HandlerOffset + region.HandlerLength,
        };
        if (region.Kind == ExceptionRegionKind.Catch)
            eh.CatchType = region.CatchType.IsNil ? 0 : MetadataTokens.GetToken(region.CatchType);
        if (region.Kind == ExceptionRegionKind.Filter)
            eh.FilterStart = region.FilterOffset;
        result.Add(eh);
    }

    // The catch clauses of one try (metadata order = the order C# tests
    // them) share ONE frame, owned by the first; a dispatch stub tests them
    // when any is typed, filtered, or there are several. A lone catch-all
    // (catch {} / catch (Exception)) keeps the direct frame -> handler jump.
    foreach (var g in result.Where(r => r.Kind == EhKind.Catch).GroupBy(r => (r.TryStart, r.TryEnd)))
    {
        var clauses = g.ToList();
        for (int k = 1; k < clauses.Count; k++)
            clauses[k].OwnsFrame = false;
        clauses[0].Dispatch = clauses.Count > 1 || clauses[0].FilterStart >= 0 || !om.IsCatchAll(clauses[0].CatchType);
    }

    foreach (var eh in result.Where(r => r.Kind == EhKind.Finally))
    {
        eh.HasSiblingCatch = result.Any(sib =>
            sib.Kind == EhKind.Catch && sib.TryStart == eh.TryStart && sib.TryEnd == eh.TryEnd);
    }

    return result;
}

/// <summary>
/// The shared exception-handling runtime, defined once per binary (not per
/// method), like m12_strings_*.asm / m12_static_fields_*.asm:
///   - m12_ex_current (the exception being thrown), m12_ex_sp (the number of
///     active frames) and m12_ex_frames / m12_ex_kinds (the frame stack - a
///     fixed array, not heap-allocated; every process has a private copy of
///     this .bss, since its image is a private copy);
///   - m12_ex_throw, the unwind dispatcher: walks the frame stack from the
///     innermost frame outward. At a Catch frame it restores rbp/rsp and
///     jumps to the handler (unwinding stops); at a Finally frame it restores
///     rbp/rsp, calls the finally block (it returns through endfinally) and
///     keeps walking. When no frame is left it jumps to
///     m12_rt_unhandled_exception, which each binary defines itself: the
///     kernel panics (runtime.asm), a user process exits (user_sys.asm).
/// </summary>
static string BuildExceptionsRuntimeAsm()
{
    var sb = new System.Text.StringBuilder();
    sb.AppendLine("; ==== Automatic Generation: Exception-handling runtime (SJLJ) ====");
    sb.AppendLine("; Global setjmp/longjmp-style frame stack for try/catch/finally.");
    sb.AppendLine("; Design: compiler/AOT/IL/ExceptionHandler.cs and CodeGen/X64CodeGenerator.cs.");
    sb.AppendLine("bits 64");
    sb.AppendLine();
    sb.AppendLine("M12_EX_MAX_FRAMES equ 64");
    sb.AppendLine();
    sb.AppendLine("section .bss");
    sb.AppendLine("alignb 8");
    sb.AppendLine("global m12_ex_current");
    sb.AppendLine("global m12_ex_sp");
    sb.AppendLine("global m12_ex_frames");
    sb.AppendLine("global m12_ex_kinds");
    sb.AppendLine("m12_ex_current: resq 1               ; pointer to the in-flight exception object");
    sb.AppendLine("m12_ex_sp:      resq 1                ; number of active frames (next free index)");
    sb.AppendLine("m12_ex_frames:  resq (M12_EX_MAX_FRAMES*3)   ; per frame: [rbp, rsp, handler_addr]");
    sb.AppendLine("m12_ex_kinds:   resb M12_EX_MAX_FRAMES ; per frame: 0=Catch (stop) 1=Finally (continue)");
    sb.AppendLine();
    sb.AppendLine("section .text");
    sb.AppendLine("global m12_ex_throw");
    sb.AppendLine("extern m12_rt_unhandled_exception     ; kernel: panic (runtime.asm) / user: sys_exit (user_sys.asm)");
    sb.AppendLine("m12_ex_throw:");
    sb.AppendLine(".loop:");
    sb.AppendLine("    mov rax, [rel m12_ex_sp]");
    sb.AppendLine("    cmp rax, 0");
    sb.AppendLine("    je m12_rt_unhandled_exception      ; no active handler anywhere on the call chain");
    sb.AppendLine("    dec rax");
    sb.AppendLine("    mov [rel m12_ex_sp], rax           ; consume this frame either way (catch or finally)");
    sb.AppendLine("    lea rbx, [rel m12_ex_frames]");
    sb.AppendLine("    mov rcx, rax");
    sb.AppendLine("    imul rcx, rcx, 24");
    sb.AppendLine("    add rbx, rcx");
    sb.AppendLine("    mov rbp, [rbx]                     ; restore rbp at try-entry (constant across the method)");
    sb.AppendLine("    mov rsp, [rbx+8]                   ; restore rsp at try-entry (discards deeper call frames)");
    sb.AppendLine("    mov r10, [rbx+16]                  ; handler label address");
    sb.AppendLine("    lea rbx, [rel m12_ex_kinds]");
    sb.AppendLine("    add rbx, rax");
    sb.AppendLine("    movzx ecx, byte [rbx]");
    sb.AppendLine("    cmp ecx, 0");
    sb.AppendLine("    je .dispatch_catch");
    sb.AppendLine("    call r10                           ; Finally: run cleanup (ret via endfinally)...");
    sb.AppendLine("    jmp .loop                          ; ...then keep propagating to the next-outer frame");
    sb.AppendLine(".dispatch_catch:");
    sb.AppendLine("    jmp r10                             ; Catch: resume execution there - unwind stops here");
    return sb.ToString();
}

static int GetLocalVarCount(MetadataReader reader, MethodBodyBlock body)
{
    if (body.LocalSignature.IsNil)
        return 0;

    var sig = reader.GetStandaloneSignature(body.LocalSignature);
    var blob = reader.GetBlobReader(sig.Signature);
    blob.ReadSignatureHeader();
    return blob.ReadCompressedInteger();
}

// The size of every local, in bytes: 8 (one slot) for every ordinary local
// (int, bool, string, object, ...), a struct's real size rounded up to 8 for
// a struct local (it occupies several slots of the frame).
// widths[i]: the local is long/ulong (64-bit arithmetic - see
// ResolveTypeSize on why native int/uint are not). Verifier.cs reads it.
// structTokens[i]: the local's struct-type token (or a float sentinel,
// Sig.FloatTok), 0 otherwise - Verifier.cs builds TypedValue.FromStruct
// from it for a struct >8 bytes.
static int[] GetLocalSizes(MetadataReader reader, MethodBodyBlock body, Dictionary<TypeDefinitionHandle, int> structSizes, out GcRefKind[] refKinds, out bool[] widths, out int[] structTokens)
{
    int count = GetLocalVarCount(reader, body);
    var sizes = new int[count];
    refKinds = new GcRefKind[count];
    widths = new bool[count];
    structTokens = new int[count];
    for (int i = 0; i < count; i++) sizes[i] = 8;
    if (count == 0)
        return sizes;

    var sig = reader.GetStandaloneSignature(body.LocalSignature);
    var blob = reader.GetBlobReader(sig.Signature);
    blob.ReadSignatureHeader();
    blob.ReadCompressedInteger(); // the count again - skipped

    for (int i = 0; i < count; i++)
    {
        int size = ResolveTypeSize(ref blob, structSizes, out var kind, out var wide, out _, out var structToken, out var nk);
        refKinds[i] = kind;
        widths[i] = wide;
        structTokens[i] = structToken != 0 ? structToken : Sig.FloatTok(nk);
        if (size > 8)
            sizes[i] = AlignUp(size, 8);
    }
    return sizes;
}

// Byte size of each parameter that is a struct >8 bytes, 0 for the rest -
// X64CodeGenerator copies those on entry (see EmitPrologue).
static int[] StructCopySizes(int[] structTokens, int[] sizes)
{
    var r = new int[sizes.Length];
    for (int i = 0; i < sizes.Length; i++)
        r[i] = structTokens[i] != 0 && sizes[i] > 8 ? sizes[i] : 0;
    return r;
}

// The reference kind of every argument (including `this` for an instance
// method), in the slot numbering X64CodeGenerator's ArgAddr uses (`this` is
// always slot 0). widths / structTokens / sizes: as in GetLocalSizes, per
// argument (a struct >8 bytes is passed as the address of the caller's
// struct and copied by the callee on entry - see StructCopySizes /
// X64CodeGenerator.EmitPrologue).
static GcRefKind[] GetParamRefKinds(MetadataReader reader, MethodDefinition method, Dictionary<TypeDefinitionHandle, int> structSizes, bool isInstance, out bool[] widths, out int[] structTokens, out int[] sizes)
{
    var blob = reader.GetBlobReader(method.Signature);
    var header = blob.ReadSignatureHeader();
    if (header.IsGeneric)
        blob.ReadCompressedInteger();
    int paramCount = blob.ReadCompressedInteger();
    ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out _, out _); // the return type - skipped, not a stack slot

    int argBase = isInstance ? 1 : 0;
    var kinds = new GcRefKind[argBase + paramCount];
    widths = new bool[argBase + paramCount];
    structTokens = new int[argBase + paramCount];
    sizes = new int[argBase + paramCount];
    for (int k = 0; k < argBase + paramCount; k++) sizes[k] = 8;
    if (isInstance)
        // `this` of a class method is an object reference; Program.cs
        // overrides it with None for a struct method (`this` is then a
        // managed pointer to the struct).
        kinds[0] = GcRefKind.Object;
    for (int i = 0; i < paramCount; i++)
    {
        int size = ResolveTypeSize(ref blob, structSizes, out kinds[argBase + i], out widths[argBase + i], out _, out structTokens[argBase + i], out var pnk);
        if (structTokens[argBase + i] == 0)
            structTokens[argBase + i] = Sig.FloatTok(pnk);
        if (size > 8)
            sizes[argBase + i] = AlignUp(size, 8);
    }
    return kinds;
}

// A method's real parameter count, from its signature. Not the number of
// Param rows: a row with sequence 0 describes the RETURN value (Roslyn emits
// one for an iterator's GetEnumerator, among others), and a parameter
// without name or attributes may have no row at all.
static int SigParamCount(MetadataReader reader, MethodDefinition method)
{
    var blob = reader.GetBlobReader(method.Signature);
    var header = blob.ReadSignatureHeader();
    if (header.IsGeneric)
        blob.ReadCompressedInteger();
    return blob.ReadCompressedInteger();
}

static bool IsValueType(MetadataReader reader, TypeDefinition type)
{
    if (type.BaseType.IsNil)
        return false;
    try
    {
        string baseName = type.BaseType.Kind switch
        {
            HandleKind.TypeReference => reader.GetString(reader.GetTypeReference((TypeReferenceHandle)type.BaseType).Name),
            HandleKind.TypeDefinition => reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)type.BaseType).Name),
            _ => "",
        };
        return baseName == "ValueType";
    }
    catch
    {
        return false;
    }
}

// Struct-size rounds (see the struct pre-pass): false while a field is a
// struct whose own size is not known yet. `blob` is a copy - not advanced.
static bool StructFieldTypeKnown(BlobReader blob, Dictionary<TypeDefinitionHandle, int> structSizes)
{
    byte b = blob.ReadByte();
    if (b != 0x11) // VALUETYPE
        return true;
    var th = blob.ReadTypeHandle();
    return th.Kind != HandleKind.TypeDefinition || structSizes.ContainsKey((TypeDefinitionHandle)th);
}

// The size of one type in a signature blob, plus what kind of GC reference it
// is (for the GC root tables; a caller that does not need it passes `_`):
//   - GcRefKind.Object -> a class (0x12) or System.Object (0x1C): the raw
//     objref from m12_rt_alloc (its header at objref-16, runtime.asm);
//   - GcRefKind.Array  -> an SzArray (0x1D): its header at arrRef-24 (the
//     8-byte length precedes the elements - runtime.asm);
//   - GcRefKind.None   -> everything else, including String (0x0E): M12
//     strings are raw pointers to their bytes, not heap-managed.
// isWide: true only for I8 (0x0A) and U8 (0x0B), the 64-bit-arithmetic
// primitives. Not for native int (0x18) / native uint (0x19): they are
// 8-byte STORAGE (like object/array/string), but this compiler keeps
// addresses below 4 GB and does 32-bit arithmetic on them.
// structTypeToken: the resolved struct's metadata token (0 otherwise), so a
// caller can identify the struct without parsing the blob again.
// get that identity without re-parsing the signature blob a second time.
static int ResolveTypeSize(ref BlobReader blob, Dictionary<TypeDefinitionHandle, int> structSizes, out GcRefKind refKind, out bool isWide, out bool isSigned, out int structTypeToken, out TypeKind numericKind) =>
    Sig.ResolveTypeSize(ref blob, structSizes, out refKind, out isWide, out isSigned, out structTypeToken, out numericKind);   // compiler/AOT/IL/Signatures.cs

// The float sentinel (TypedValue.F32Token / F64Token) of a method signature's
// return type, 0 when it is not float / double.
static int ReturnFloatTok(MetadataReader reader, BlobHandle signature, Dictionary<TypeDefinitionHandle, int> structSizes)
{
    var blob = reader.GetBlobReader(signature);
    var header = blob.ReadSignatureHeader();
    if (header.Kind != SignatureKind.Method)
        return 0;
    if (header.IsGeneric)
        blob.ReadCompressedInteger();
    blob.ReadCompressedInteger();
    var peek = blob;
    if (peek.ReadSignatureTypeCode() == SignatureTypeCode.Void)
        return 0;
    ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out _, out var nk);
    return Sig.FloatTok(nk);
}

// (struct token, size) of a method's return type, (0, 0) if it is not a
// struct. A struct >8 bytes is returned through a hidden buffer pointer
// passed as an extra LAST argument (see methodInfo's ArgCount and
// X64CodeGenerator: EmitCall / IRReturn); <=8 bytes comes back in rax.
static (int StructToken, int Size) ReturnStructOf(MetadataReader reader, MethodDefinition method, Dictionary<TypeDefinitionHandle, int> structSizes)
{
    var blob = reader.GetBlobReader(method.Signature);
    var header = blob.ReadSignatureHeader();
    if (header.IsGeneric)
        blob.ReadCompressedInteger();
    blob.ReadCompressedInteger();
    int size = ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out var structToken, out _);
    return structToken != 0 ? (structToken, size) : (0, 0);
}

static bool MethodHasStructReturn(MetadataReader reader, MethodDefinition method, Dictionary<TypeDefinitionHandle, int> structSizes)
{
    var blob = reader.GetBlobReader(method.Signature);
    var header = blob.ReadSignatureHeader();
    if (header.IsGeneric)
        blob.ReadCompressedInteger();
    blob.ReadCompressedInteger(); // param count - skipped, only the return type matters
    int size = ResolveTypeSize(ref blob, structSizes, out _, out _, out _, out var structToken, out _);
    return structToken != 0 && size > 8;
}

static int ResolveArrayElemSize(MetadataReader reader, int token, Dictionary<TypeDefinitionHandle, int> structSizes)
{
    var handle = MetadataTokens.EntityHandle(token);
    if (handle.Kind == HandleKind.TypeDefinition)
    {
        var th = (TypeDefinitionHandle)handle;
        if (structSizes.TryGetValue(th, out int sz))
            return sz;
        if (EnumTypes.Underlying.TryGetValue(th, out byte ub))
            return EnumTypes.PrimitiveSize(ub, out _, out _, out _);
        return 8;   // a class: one reference
    }
    if (handle.Kind == HandleKind.TypeSpecification)
    {
        // an array (T[][]), a corlib generic class (IEnumerable<int>): one
        // reference. A corlib generic VALUE type is not supported.
        var sb = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)handle).Signature);
        if (sb.ReadByte() == 0x15 && sb.ReadByte() == 0x11)
            throw new NotSupportedException($"array / initobj of a corlib generic value type (token 0x{token:X})");
        return 8;
    }
    if (handle.Kind == HandleKind.TypeReference)
    {
        string name = reader.GetString(reader.GetTypeReference((TypeReferenceHandle)handle).Name);
        return name switch
        {
            "Boolean" or "SByte" or "Byte" => 1,
            "Char" or "Int16" or "UInt16" => 2,
            "Int32" or "UInt32" => 4,
            "Single" => 4,
            "Double" => 8,
            "Int64" or "UInt64" or "IntPtr" or "UIntPtr" => 8,
            _ => 8,
        };
    }
    return 4;
}

static int AlignUp(int value, int align) => align <= 1 ? value : (value + align - 1) / align * align;

static bool GetReturnsVoid(MetadataReader reader, MethodDefinition method)
{
    var blob = reader.GetBlobReader(method.Signature);
    var header = blob.ReadSignatureHeader();

    if (header.IsGeneric)
        blob.ReadCompressedInteger();

    blob.ReadCompressedInteger();

    var typeCode = blob.ReadSignatureTypeCode();
    return typeCode == SignatureTypeCode.Void;
}

// A method's return GcRefKind (and width): the same signature walk as
// GetParamRefKinds' return-type skip, keeping the kind - Call / CallVirt
// need to know what they push. (Local functions of a top-level-statements
// file cannot be overloaded, hence the one form; callers pass `out _`.)
static GcRefKind GetReturnRefKind(MetadataReader reader, MethodDefinition method, Dictionary<TypeDefinitionHandle, int> structSizes, out bool isWide)
{
    var blob = reader.GetBlobReader(method.Signature);
    var header = blob.ReadSignatureHeader();
    if (header.IsGeneric)
        blob.ReadCompressedInteger();
    blob.ReadCompressedInteger(); // param count
    ResolveTypeSize(ref blob, structSizes, out var kind, out isWide, out _, out _, out _);
    return kind;
}

// A field's GcRefKind, width, byte size (1/2/4/8 or a struct's), signedness,
// struct token and numeric kind, straight from its signature - the resolver
// behind Verifier.cs's resolveFieldKind (LdFld/StFld/Ldflda/LdSFld/StSFld; a
// static FieldDefinition looks the same as an instance one here).
// X64CodeGenerator reads size/signedness off instr.ResultType from it.
static GcRefKind GetFieldRefKind(MetadataReader reader, int fieldToken, Dictionary<TypeDefinitionHandle, int> structSizes, out bool isWide, out int size, out bool isSigned, out int structToken, out TypeKind numericKind)
{
    var handle = MetadataTokens.EntityHandle(fieldToken);
    if (handle.Kind != HandleKind.FieldDefinition)
        throw new NotSupportedException($"Field access outside this assembly (token 0x{fieldToken:X})");
    var field = reader.GetFieldDefinition((FieldDefinitionHandle)handle);
    var blob = reader.GetBlobReader(field.Signature);
    blob.ReadSignatureHeader();
    size = ResolveTypeSize(ref blob, structSizes, out var kind, out isWide, out isSigned, out structToken, out numericKind);
    return kind;
}


// The kind of heap-managed reference a slot (argument / local / field) holds,
// if any - for the GC root tables (see ResolveTypeSize and docs/EN/GC.md).
// Declared after every top-level statement and local function ("Top-level
// statements must precede namespace and type declarations"), and public
// because X64CodeGenerator (another namespace / file) takes it as a
// parameter type.
public enum GcRefKind { None, Object, Array }

// One field's (offset, size, GcRefKind) within its declaring struct type -
// captured by ComputeLayoutFor, used to classify each 8-byte slot of a
// struct >8 bytes (StructAbi.ClassifyEightbytes). A nested struct field is
// flattened into its own fields at their offsets, so every entry is a
// primitive / pointer / reference <=8 bytes, and a GcRefKind entry is an
// 8-byte reference at a naturally aligned offset: it never shares an
// eightbyte with another field.
public readonly record struct StructFieldInfo(int Offset, int Size, GcRefKind Kind);

// One GcRefKind per 8-byte slot of a struct type, for the (currently
// unconsumed - see EmitStackMapSection) per-eightbyte stack-map groundwork.
public static class StructAbi
{
    public static GcRefKind[] ClassifyEightbytes(StructFieldInfo[] fields, int structSize)
    {
        var kinds = new GcRefKind[structSize / 8];
        foreach (var f in fields)
            if (f.Kind != GcRefKind.None)
                kinds[f.Offset / 8] = f.Kind;
        return kinds;
    }
}
// Enums of the assembly being compiled: TypeDefinition -> the element-type
// byte of its underlying integer type (the type of its instance field
// `value__`). An enum value is that integer in IL, so a field, local,
// parameter or return of an enum type resolves to it (ResolveTypeSize's
// VALUETYPE case). Refilled per assembly - TypeDefinitionHandles are only
// meaningful for one MetadataReader. Enums of other assemblies
// (System.ConsoleColor, ...) stay unsupported.
static class EnumTypes
{
    public static readonly Dictionary<TypeDefinitionHandle, byte> Underlying = new();

    public static void Collect(MetadataReader reader)
    {
        Underlying.Clear();
        foreach (var th in reader.TypeDefinitions)
        {
            var td = reader.GetTypeDefinition(th);
            if (td.BaseType.Kind != HandleKind.TypeReference)
                continue;
            var baseRef = reader.GetTypeReference((TypeReferenceHandle)td.BaseType);
            if (reader.GetString(baseRef.Name) != "Enum" || reader.GetString(baseRef.Namespace) != "System")
                continue;
            foreach (var fh in td.GetFields())
            {
                var fd = reader.GetFieldDefinition(fh);
                if ((fd.Attributes & System.Reflection.FieldAttributes.Static) != 0)
                    continue;
                var blob = reader.GetBlobReader(fd.Signature);
                blob.ReadSignatureHeader();
                Underlying[th] = blob.ReadByte();
            }
        }
    }

    public static int PrimitiveSize(byte b, out bool isWide, out bool isSigned, out TypeKind kind)
    {
        isWide = false;
        isSigned = false;
        kind = TypeKind.I32;
        switch (b)
        {
            case 0x02: kind = TypeKind.U32; return 1;
            case 0x03: kind = TypeKind.U32; return 2;
            case 0x04: isSigned = true; return 1;
            case 0x05: kind = TypeKind.U32; return 1;
            case 0x06: isSigned = true; return 2;
            case 0x07: kind = TypeKind.U32; return 2;
            case 0x08: return 4;
            case 0x09: kind = TypeKind.U32; return 4;
            case 0x0A: isWide = true; kind = TypeKind.I64; return 8;
            case 0x0B: isWide = true; kind = TypeKind.U64; return 8;
            default: throw new NotSupportedException($"enum with underlying element type 0x{b:X2}");
        }
    }
}
