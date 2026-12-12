; ============================================================
; User-mode syscall stubs (int 0x80) + GetEntry* for C# user programs
; ============================================================
bits 64

; Syscall numbers: the ABI contract (abi/SyscallABI.inc) - never a literal here.
%include "SyscallABI.inc"

section .text

global m12_sys_write
global m12_sys_writechar
global m12_sys_exit
global m12_sys_exit_status
global m12_sys_yield
global m12_sys_send
global m12_sys_recv
global m12_sys_spawn
global m12_sys_port_create
global m12_sys_port_send
global m12_sys_port_recv
global m12_sys_wait
global m12_sys_getpid
global m12_sys_memfree
global m12_sys_memtotal
global m12_sys_uptime
global m12_user_probe_read
global m12_user_probe_write

; Console stream backpressure (UserDriver.cs): SYS_WRITE returns how many
; bytes it took. A full console stream takes fewer (0 = none) - yield and
; resubmit the rest, so a fast writer waits for fb.elf instead of
; losing text. A negative result (redirected stdout error) ends the write.
m12_sys_write:
    push rbx
    mov rbx, rcx                ; rest of the string
.again:
    cmp byte [rbx], 0
    je .done
    mov eax, SYS_WRITE
    mov rcx, rbx
    xor edx, edx
    int 0x80
    test eax, eax
    js .done
    jz .full
    add rbx, rax                ; eax >= 0: upper half already zero
    jmp .again
.full:
    mov eax, SYS_YIELD
    xor ecx, ecx
    xor edx, edx
    int 0x80
    jmp .again
.done:
    pop rbx
    xor eax, eax
    ret

; SYS_WRITECHAR returns 1 when the byte was taken, 0 = stream full: retry.
m12_sys_writechar:
    push rbx
    mov rbx, rcx
.again:
    mov eax, SYS_WRITECHAR
    mov rcx, rbx
    xor edx, edx
    int 0x80
    test eax, eax
    jnz .done
    mov eax, SYS_YIELD
    xor ecx, ecx
    xor edx, edx
    int 0x80
    jmp .again
.done:
    pop rbx
    ret

m12_sys_exit:
    mov eax, SYS_EXIT
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret

; Sys.ExitStatus(status) - Sys.Exit with an explicit exit code (read by the
; parent through SYS_WAIT_STATUS). `test all` uses it for per-test verdicts.
; Like m12_sys_exit this never returns to the caller: SYS_EXIT_STATUS makes
; the current process a zombie and switches to the next one.
m12_sys_exit_status:
    mov eax, SYS_EXIT_STATUS
    ; status is already in ecx (compiler CC: arg1 = rcx) = the syscall's arg1
    xor edx, edx
    int 0x80
    ret

; Sys.ExitAddr() -> address of m12_sys_exit (not a syscall). The C# subset
; cannot take a method's address, but a signal handler must be a real user
; code address (CheckHandler: Present+User+!NX). Installed as a handler,
; this one just exits the process - safe even if it is ever delivered.
global m12_sys_exit_addr
m12_sys_exit_addr:
    lea rax, [rel m12_sys_exit]
    ret

;============================================================
; m12_rt_unhandled_exception - reached by the AOT-generated exception
; runtime (m12_ex_throw, in m12_exceptions_*.asm) when a C# `throw` inside
; this user process unwinds every active try/catch without being caught.
; Unlike the kernel side (runtime.asm), a Ring 3 process must never panic
; the whole machine for its own uncaught exception - only itself should die,
; exactly like any other fatal user-mode fault (see Process.OnUserFault /
; ExitCurrent in the kernel). Exit status 134 (128 + SIGABRT, what .NET on
; Linux ends an unhandled exception with): it used to be plain SYS_EXIT,
; status 0 - an uncaught exception looked like success to the parent and to
; `test all` (0 = EXIT_PASSED). Found by `test arith`, whose MinValue / -1
; children now throw OverflowException instead of trapping. Never returns.
;============================================================
global m12_rt_unhandled_exception
m12_rt_unhandled_exception:
    mov ecx, 134
    call m12_sys_exit_status
    ret

;============================================================
; (pre-existing gap, surfaced by the userland GC self-test's array
; writes): m12_rt_null_fail/m12_rt_bounds_fail were never defined anywhere
; reachable to user binaries at all - only Lib/runtime.asm (kernel-only) had
; them. No user program ever happened to exercise a reachable callvirt-on-
; possibly-null or array bounds check before, so nothing caught the gap
; until the (since removed) userland GC self-test's `new int[16]` + store needed
; m12_rt_bounds_fail and every user ELF failed to link. Same fix as
; m12_rt_unhandled_exception right above and for the same reason: a Ring 3
; process must never panic the whole machine for its own fault - only itself
; dies (SYS_EXIT), never the kernel's m12_rt_panic message+halt.
;============================================================
; m12_sys_ex_handler(handler, &m12_ex_sp) - SYS_EX_HANDLER: the compiler's
; runtime (m12_ex_first_frame, generated m12_objrt_*.asm) registers its
; hardware-fault routine once, when the process first enters a try block.
global m12_sys_ex_handler
m12_sys_ex_handler:
    mov eax, SYS_EX_HANDLER
    int 0x80
    ret

global m12_rt_null_fail
m12_rt_null_fail:
    call m12_sys_exit
    ret

global m12_rt_bounds_fail
m12_rt_bounds_fail:
    call m12_sys_exit
    ret

; m12_rt_array_size_fail - NewArr's own invalid-size guard (negative length,
; or a true length*elementSize+8 that doesn't fit the allocator's 32-bit
; size parameter). Same reasoning as m12_rt_bounds_fail/m12_rt_null_fail
; right above: a Ring 3 process must never panic the whole machine for its
; own invalid request - only itself dies (SYS_EXIT).
global m12_rt_array_size_fail
m12_rt_array_size_fail:
    call m12_sys_exit
    ret

; Trivial and OS-independent (same body the kernel uses in
; Lib/runtime.asm) - not currently reached by any known user code path, but
; cheap to provide now rather than surprise a future `fixed (char* p = s)`
; user program with the exact same "undefined reference" class of failure.
global m12_rt_string_get_pinnable_reference
m12_rt_string_get_pinnable_reference:
    mov eax, ecx
    ret

global m12_rt_offset_to_string_data
m12_rt_offset_to_string_data:
    xor eax, eax
    ret

m12_sys_yield:
    mov eax, SYS_YIELD
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret

m12_sys_send:
    mov eax, SYS_SEND
    int 0x80
    ret

m12_sys_recv:
    mov eax, SYS_RECV
    xor edx, edx
    int 0x80
    ret

m12_sys_spawn:
    mov eax, SYS_SPAWN
    xor edx, edx
    int 0x80
    ret

m12_sys_port_create:
    mov eax, SYS_PORT_CREATE
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret

m12_sys_port_send:
    mov eax, SYS_PORT_SEND
    int 0x80
    ret

m12_sys_port_recv:
    mov eax, SYS_PORT_RECV
    int 0x80
    ret

m12_sys_wait:
    mov eax, SYS_WAIT
    xor edx, edx
    int 0x80
    ret

; ---- Ring-3 memory probes (isolation tests) ----
; These intentionally execute the memory access in user mode, not in the kernel.
global m12_user_probe_read
m12_user_probe_read:
    mov eax, [ecx]
    ret

global m12_user_probe_write
m12_user_probe_write:
    mov [ecx], edx
    xor eax, eax
    ret

; ---- GetEntry → C# labels ----

global m12_Process_GetEntryA
extern m12_Init_Main

m12_Process_GetEntryA:
    lea eax, [rel m12_Init_Main]
    ret

; ---- Sys service / shell entry addresses (user image) ----
; NOTE: Console/FS/Keyboard/Input/Shell/PipeCat/test-children are all
; standalone ELFs now (Sys.Exec("BIN/X.ELF")), so only the kernel's own
; PID-1 bootstrap entry (Init) still needs a fixed address here.

; Kernel-side GetEntryA also present in kernel_entries.asm (absolute).
; Keep user_sys aliases for any in-image calls:
global m12_Process_GetEntryInit
m12_Process_GetEntryInit:
    lea eax, [rel m12_Init_Main]
    ret


global m12_sys_getpid
m12_sys_getpid:
    mov eax, SYS_GETPID
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret

; Fork() -> eax (0 in the child, child's pid in the parent - see
; Process.Fork's own doc comment for how the two return values are
; delivered: the child's via CopyContext+ProcessSetReturnValue before it
; ever runs this stub's own iretq-return path, the parent's via this
; syscall's own ordinary synchronous return).
global m12_sys_fork
m12_sys_fork:
    mov eax, SYS_FORK
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret

; signal(sig, handler) -> old handler, or -1/errno. 2 args - ecx/edx already
; hold sig/handler per the compiler's own calling convention, no shuffle
; needed (same shape as m12_sys_send/m12_sys_protect).
global m12_sys_signal
m12_sys_signal:
    mov eax, SYS_SIGNAL
    int 0x80
    ret

; sigaction(sig, actPtr, oldActPtr) -> 0, or -1/errno. 3 args - arg3
; (oldActPtr) arrives in r8d per the compiler's convention, int 0x80 wants
; it in ebx (same shuffle as m12_sys_mmap/m12_sys_read/...).
global m12_sys_sigaction
m12_sys_sigaction:
    mov eax, SYS_SIGACTION
    mov ebx, r8d
    int 0x80
    ret

; kill(pid, sig) -> 0, or -1/errno - the real POSIX-shaped kill(), separate
; from the existing single-arg m12_sys_kill (SYS_KILL=20, untouched - see
; docs/EN/SyscallABI.md). 2 args, no shuffle needed.
global m12_sys_killsig
m12_sys_killsig:
    mov eax, SYS_KILLSIG
    int 0x80
    ret

global m12_sys_memfree
m12_sys_memfree:
    mov eax, SYS_MEMFREE
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret

global m12_sys_memtotal
m12_sys_memtotal:
    mov eax, SYS_MEMTOTAL
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret


global m12_sys_uptime
m12_sys_uptime:
    mov eax, SYS_UPTIME
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret

; (userland GC): SYS_GET_STACK_TOP = 55 - see Process.GetUserStackTop()
; (kernel) and Sys.GetStackTop() (M12.User). Sole caller is m12_rt_stack_top
; below, for conservative GC stack scanning.
global m12_sys_get_stack_top
m12_sys_get_stack_top:
    mov eax, SYS_GET_STACK_TOP
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret
; ---- sbrk (SYS_SBRK = 16) ----
global m12_sys_sbrk
m12_sys_sbrk:
    mov eax, SYS_SBRK
    ; ecx already holds delta from caller
    xor edx, edx
    int 0x80
    ret

; ---- getppid (SYS_GETPPID = 17) ----
global m12_sys_getppid
m12_sys_getppid:
    mov eax, SYS_GETPPID
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret


; ---- User Sys.* aliases (AOT may emit m12_Sys_* names) ----
global m12_Sys_GetPpid
global m12_Sys_Sbrk
global m12_Sys_GetPid
global m12_Sys_MemFree
global m12_Sys_Uptime

m12_Sys_GetPpid:
    jmp m12_sys_getppid
m12_Sys_Sbrk:
    jmp m12_sys_sbrk
m12_Sys_GetPid:
    jmp m12_sys_getpid
m12_Sys_MemFree:
    jmp m12_sys_memfree
global m12_Sys_MemTotal
m12_Sys_MemTotal:
    jmp m12_sys_memtotal
m12_Sys_Uptime:
    jmp m12_sys_uptime

; ---- sleep (SYS_SLEEP = 18) ----
global m12_sys_sleep
m12_sys_sleep:
    mov eax, SYS_SLEEP
    ; ecx = ms
    xor edx, edx
    int 0x80
    ret

global m12_Sys_Sleep
m12_Sys_Sleep:
    jmp m12_sys_sleep

; ---- Protect / Kill / VFS (SYS 19..24) ----
global m12_sys_protect
global m12_sys_kill
global m12_sys_open
global m12_sys_read
global m12_sys_fwrite
global m12_sys_close

m12_sys_protect:
    mov eax, SYS_PROTECT
    int 0x80
    ret

m12_sys_kill:
    mov eax, SYS_KILL
    xor edx, edx
    int 0x80
    ret

m12_sys_open:
    mov eax, SYS_OPEN
    int 0x80
    ret

global m12_sys_readdir
m12_sys_readdir:
    mov eax, SYS_READDIR
    mov ebx, r8d
    int 0x80
    ret

m12_sys_read:
    mov eax, SYS_READ
    mov ebx, r8d
    int 0x80
    ret

m12_sys_fwrite:
    mov eax, SYS_FWRITE
    mov ebx, r8d
    int 0x80
    ret

m12_sys_close:
    mov eax, SYS_CLOSE
    int 0x80
    ret

global m12_Sys_Protect
m12_Sys_Protect:
    jmp m12_sys_protect
global m12_Sys_Kill
m12_Sys_Kill:
    jmp m12_sys_kill
global m12_Sys_Open
m12_Sys_Open:
    jmp m12_sys_open
global m12_Sys_Read
m12_Sys_Read:
    jmp m12_sys_read
global m12_Sys_FWrite
m12_Sys_FWrite:
    jmp m12_sys_fwrite
global m12_Sys_Close
m12_Sys_Close:
    jmp m12_sys_close

global m12_sys_fat_list
global m12_sys_fat_read
m12_sys_fat_list:
    mov eax, SYS_FAT_LIST
    int 0x80
    ret
m12_sys_fat_read:
    mov eax, SYS_FAT_READ
    ; ecx=path, edx=buf  (kernel reads up to 256)
    int 0x80
    ret
global m12_Sys_FatList
m12_Sys_FatList:
    jmp m12_sys_fat_list
global m12_Sys_FatRead
m12_Sys_FatRead:
    jmp m12_sys_fat_read

global m12_sys_blk_read
global m12_sys_blk_write
m12_sys_blk_read:
    mov eax, SYS_BLK_READ
    int 0x80
    ret
m12_sys_blk_write:
    mov eax, SYS_BLK_WRITE
    int 0x80
    ret
global m12_sys_exec
m12_sys_exec:
    mov eax, SYS_EXEC
    int 0x80
    ret

; ExecV(path, argvPtr): spawn with arguments, caller continues (SYS_EXECV);
; no envp (ebx 0): the default environment
global m12_sys_execv
m12_sys_execv:
    mov eax, SYS_EXECV
    xor ebx, ebx
    int 0x80
    ret

; ExecVEnv(path, argvPtr, envpPtr): the same with an environment (4-byte
; pointers to "NAME=value", NULL-terminated)
global m12_sys_execv_env
m12_sys_execv_env:
    mov eax, SYS_EXECV
    mov ebx, r8d
    int 0x80
    ret

; ExecveEnv(path, argvPtr, envpPtr): execve with an environment
global m12_sys_execve_env
m12_sys_execve_env:
    mov eax, SYS_EXECVE
    mov ebx, r8d
    int 0x80
    ret

; WaitQCheck(): number of kernel wait-state invariant violations (SYS_WAITQ_CHECK)
global m12_sys_waitq_check
m12_sys_waitq_check:
    mov eax, SYS_WAITQ_CHECK
    int 0x80
    ret

; MemVerify(): number of memory-verifier violations (SYS_MEM_VERIFY)
global m12_sys_mem_verify
m12_sys_mem_verify:
    mov eax, SYS_MEM_VERIFY
    int 0x80
    ret

; ecx = what (0 run now, 1 total violations, 2 run count)
global m12_sys_sched_verify
m12_sys_sched_verify:
    mov eax, SYS_SCHED_VERIFY
    int 0x80
    ret

; ecx = fd, edx = what (see VFS.FdInfo)
global m12_sys_fd_info
m12_sys_fd_info:
    mov eax, SYS_FD_INFO
    int 0x80
    ret

; exit status of the child the last Wait reaped (0, or 128+signal)
global m12_sys_wait_status
m12_sys_wait_status:
    mov eax, SYS_WAIT_STATUS
    int 0x80
    ret

; ecx = what (see Syscall.VmaInfo)
global m12_sys_vma_info
m12_sys_vma_info:
    mov eax, SYS_VMA_INFO
    int 0x80
    ret

; argv
global m12_sys_execve
m12_sys_execve:
    mov eax, SYS_EXECVE
    xor ebx, ebx
    int 0x80
    ret

global m12_sys_getargc
m12_sys_getargc:
    mov eax, SYS_GETARGC
    xor ecx, ecx
    xor edx, edx
    xor ebx, ebx
    int 0x80
    ret

global m12_sys_getarg
m12_sys_getarg:
    mov eax, SYS_GETARG
    mov ebx, r8d
    int 0x80
    ret

global m12_Sys_Execve
m12_Sys_Execve:
    jmp m12_sys_execve
global m12_Sys_GetArgc
m12_Sys_GetArgc:
    jmp m12_sys_getargc
global m12_Sys_GetArg
m12_Sys_GetArg:
    jmp m12_sys_getarg

global m12_sys_mkdir
m12_sys_mkdir:
    mov eax, SYS_MKDIR
    int 0x80
    ret

global m12_sys_fat_list_dir
m12_sys_fat_list_dir:
    mov eax, SYS_FAT_LIST_DIR
    mov ebx, r8d
    int 0x80
    ret

global m12_sys_fat_read_len
m12_sys_fat_read_len:
    mov eax, SYS_FAT_READ_LEN
    mov ebx, r8d
    int 0x80
    ret

global m12_sys_fat_write_file
m12_sys_fat_write_file:
    mov eax, SYS_FAT_WRITE_FILE
    mov ebx, r8d
    int 0x80
    ret

global m12_sys_fat_delete
m12_sys_fat_delete:
    mov eax, SYS_FAT_DELETE
    int 0x80
    ret

global m12_sys_fat_rmdir
m12_sys_fat_rmdir:
    mov eax, SYS_FAT_RMDIR
    int 0x80
    ret
; ---- POSIX identity / errno (41..43) ----
global m12_sys_getuid
m12_sys_getuid:
    mov eax, SYS_GETUID
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret

global m12_sys_geteuid
m12_sys_geteuid:
    mov eax, SYS_GETEUID
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret

global m12_sys_errno
m12_sys_errno:
    mov eax, SYS_ERRNO
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret

; ============================================================
; (Shm.cs) - real shared memory, Mach-style out-of-line IPC memory.
; See os/M12.Kernel/Shm.cs's own doc comment for the design.
; ============================================================
global m12_sys_shm_create
m12_sys_shm_create:
    mov eax, SYS_SHM_CREATE
    ; ecx already holds sizeBytes from caller
    xor edx, edx
    int 0x80
    ret

global m12_sys_shm_destroy
m12_sys_shm_destroy:
    mov eax, SYS_SHM_DESTROY
    ; ecx already holds id from caller
    xor edx, edx
    int 0x80
    ret

global m12_sys_shm_detach
m12_sys_shm_detach:
    mov eax, SYS_SHM_DETACH
    ; ecx already holds id from caller
    xor edx, edx
    int 0x80
    ret

; 3-arg syscalls: compiler ABI passes arg3 in r8d, but int 0x80's frame
; decoder (syscall.asm) reads arg3 from ebx - same reshuffle as
; m12_sys_fat_read_len/m12_sys_fat_write_file above.
global m12_sys_send_shm
m12_sys_send_shm:
    mov eax, SYS_SEND_SHM
    mov ebx, r8d
    int 0x80
    ret

global m12_sys_recv_shm
m12_sys_recv_shm:
    mov eax, SYS_RECV_SHM
    mov ebx, r8d
    int 0x80
    ret

; ============================================================
; (Vma.cs) - mmap/munmap (SYS 62/63): MAP_ANONYMOUS, MAP_PRIVATE or MAP_SHARED.
; See os/M12.Kernel/Memory/Vma.cs's own doc comment for the design.
; ============================================================
global m12_sys_mmap
global m12_sys_munmap
global m12_Sys_Mmap
global m12_Sys_Munmap

m12_sys_mmap:
    mov eax, SYS_MMAP
    mov ebx, r8d      ; arg3 (flags) - compiler CC puts it in r8d, int 0x80 wants ebx
    int 0x80
    ret

m12_sys_munmap:
    mov eax, SYS_MUNMAP
    int 0x80
    ret

m12_Sys_Mmap:
    jmp m12_sys_mmap
m12_Sys_Munmap:
    jmp m12_sys_munmap

; RawSyscall(number, arg1, arg2): unlike every other stub here, the
; syscall NUMBER itself is a caller-supplied argument, not hardcoded.
; Compiler CC for a 3-int-arg call places number/arg1/arg2 in ecx/edx/r8d;
; shuffle them into the eax/ecx/edx that int 0x80 actually expects.
global m12_sys_raw_syscall
m12_sys_raw_syscall:
    mov eax, ecx      ; number
    mov ecx, edx      ; arg1
    mov edx, r8d      ; arg2
    int 0x80
    ret

global m12_sys_pipe
m12_sys_pipe:
    mov eax, SYS_PIPE
    int 0x80
    ret

global m12_sys_dup2
m12_sys_dup2:
    mov eax, SYS_DUP2
    int 0x80
    ret

global m12_sys_writeerr
m12_sys_writeerr:
    push rbx
    mov rbx, rcx                ; same retry rule as m12_sys_write
.again:
    cmp byte [rbx], 0
    je .done
    mov eax, SYS_WRITEERR
    mov rcx, rbx
    xor edx, edx
    int 0x80
    test eax, eax
    js .done
    jz .full
    add rbx, rax
    jmp .again
.full:
    mov eax, SYS_YIELD
    xor ecx, ecx
    xor edx, edx
    int 0x80
    jmp .again
.done:
    pop rbx
    xor eax, eax
    ret

global m12_sys_lseek
m12_sys_lseek:
    mov eax, SYS_LSEEK
    mov ebx, r8d
    int 0x80
    ret

global m12_sys_fstat
m12_sys_fstat:
    mov eax, SYS_FSTAT
    int 0x80
    ret

global m12_sys_stat
m12_sys_stat:
    mov eax, SYS_STAT
    int 0x80
    ret

; 64-bit offset/size variants: arg2 (rdx) points at an 8-byte user buffer.
global m12_sys_lseek64
m12_sys_lseek64:
    mov eax, SYS_LSEEK64
    mov ebx, r8d
    int 0x80
    ret

global m12_sys_fstat64
m12_sys_fstat64:
    mov eax, SYS_FSTAT64
    int 0x80
    ret

global m12_sys_stat64
m12_sys_stat64:
    mov eax, SYS_STAT64
    int 0x80
    ret

global m12_sys_inherited_fd
m12_sys_inherited_fd:
    mov eax, SYS_INHERITED_FD
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret

global m12_sys_set_pending_share
m12_sys_set_pending_share:
    mov eax, SYS_SET_PENDING_SHARE
    int 0x80
    ret

global m12_sys_register_entry
m12_sys_register_entry:
    mov eax, SYS_REGISTER_ENTRY
    int 0x80
    ret

global m12_sys_chmod
m12_sys_chmod:
    mov eax, SYS_CHMOD
    int 0x80
    ret

global m12_sys_stat_mode
m12_sys_stat_mode:
    mov eax, SYS_STAT_MODE
    int 0x80
    ret

; ListDir root: same ABI as fat_list (ecx=buf, edx=maxLen).
; Kernel SYS_FAT_LIST calls VFS.ListDir(0, arg1, arg2).
global m12_sys_list_dir
m12_sys_list_dir:
    mov eax, SYS_FAT_LIST
    int 0x80
    ret

; (userland GC): m12_heap/m12_rt_alloc/m12_rt_free/m12_rt_stack_top/etc.
; used to live here, but were split into user_gc_runtime.asm (its own object,
; only linked into a program that actually needs it - see that file's doc
; comment for why and how build.sh's archive-based linking makes that lazy).

; ListDir with path: ecx=path, edx=buf, r8/ebx=maxLen
global m12_sys_list_dir_ptr
m12_sys_list_dir_ptr:
    mov eax, SYS_FAT_LIST_DIR
    mov ebx, r8d
    int 0x80
    ret

; ------------------------------------------------------------
; Atomics (Interlocked-style), for M12.User.X64. Identical to the
; kernel-side implementations in X64/x64.asm - lock cmpxchg/xadd and
; memory-operand xchg need no elevated privilege, so ring-3 code can
; use the exact same instructions directly, no syscall trap needed.
; All addresses are 32-bit (ecx), matching this kernel's sub-4GB
; pointer convention. [rcx] (not [ecx], not valid addressing in
; 64-bit mode) is safe: writing ecx already zero-extends into the
; full 64-bit rcx.
; ------------------------------------------------------------
global m12_x86_interlocked_cmpxchg
global m12_x86_interlocked_exchange
global m12_x86_interlocked_add
global m12_x86_interlocked_increment
global m12_x86_interlocked_decrement
global m12_x86_interlocked_cmpxchg64
global m12_x86_interlocked_exchange64
global m12_x86_interlocked_add64
global m12_x86_interlocked_increment64
global m12_x86_interlocked_decrement64

; InterlockedCompareExchange(addr, value, comparand) -> eax = ORIGINAL [addr]
; ecx=addr, edx=value, r8d=comparand
m12_x86_interlocked_cmpxchg:
    mov eax, r8d
    lock cmpxchg [rcx], edx
    ret

; InterlockedExchange(addr, value) -> eax = ORIGINAL [addr]
; ecx=addr, edx=value
m12_x86_interlocked_exchange:
    mov eax, edx
    xchg [rcx], eax
    ret

; InterlockedAdd(addr, value) -> eax = NEW value
; ecx=addr, edx=value
m12_x86_interlocked_add:
    mov eax, edx
    lock xadd [rcx], eax
    add eax, edx
    ret

; InterlockedIncrement(addr) -> eax = NEW value
m12_x86_interlocked_increment:
    mov eax, SYS_EXIT
    lock xadd [rcx], eax
    inc eax
    ret

; InterlockedDecrement(addr) -> eax = NEW value
m12_x86_interlocked_decrement:
    mov eax, -1
    lock xadd [rcx], eax
    dec eax
    ret

; -- 64-bit variants: ecx=addr (still 32-bit), rdx/r8=64-bit value/comparand --

; InterlockedCompareExchange64(addr, value, comparand) -> rax = ORIGINAL [addr]
m12_x86_interlocked_cmpxchg64:
    mov rax, r8
    lock cmpxchg [rcx], rdx
    ret

; InterlockedExchange64(addr, value) -> rax = ORIGINAL [addr]
m12_x86_interlocked_exchange64:
    mov rax, rdx
    xchg [rcx], rax
    ret

; InterlockedAdd64(addr, value) -> rax = NEW value
m12_x86_interlocked_add64:
    mov rax, rdx
    lock xadd [rcx], rax
    add rax, rdx
    ret

; InterlockedIncrement64(addr) -> rax = NEW value
m12_x86_interlocked_increment64:
    mov rax, 1
    lock xadd [rcx], rax
    inc rax
    ret

; InterlockedDecrement64(addr) -> rax = NEW value
m12_x86_interlocked_decrement64:
    mov rax, -1
    lock xadd [rcx], rax
    dec rax
    ret

; ---- rename (70) ----
global m12_sys_rename
m12_sys_rename:
    mov eax, SYS_RENAME
    int 0x80
    ret

global m12_sys_unlink
m12_sys_unlink:
    mov eax, SYS_FAT_DELETE
    int 0x80
    ret

global m12_sys_link
m12_sys_link:
    mov eax, SYS_LINK
    int 0x80
    ret

global m12_sys_mount
m12_sys_mount:
    mov eax, SYS_MOUNT
    int 0x80
    ret

global m12_sys_unmount
m12_sys_unmount:
    mov eax, SYS_UNMOUNT
    int 0x80
    ret

; ---- test ptr helpers ----
; raw syscall with three arguments: ecx = number, edx/r8d/r9d = arg1..3
global m12_sys_raw_syscall3
m12_sys_raw_syscall3:
    mov eax, ecx
    mov ecx, edx
    mov edx, r8d
    mov ebx, r9d
    int 0x80
    ret

; address of a string literal (strings are passed as pointers to their
; NUL-terminated bytes) - lets a test copy text to an exact address
global m12_sys_str_ptr
m12_sys_str_ptr:
    mov eax, ecx
    ret

; ============================================================
; Signal test handler (`test sigs`, `test wake`) - the C# subset cannot
; take a method's address, so a real handler has to be asm.
; m12_test_sig_log (64 dwords):
;   [0]      entries logged so far
;   [1..60]  the log: on entry the signal number, on exit 100 + it
;   [62]     a signal to raise from inside the handler (nesting tests)
;   [63]     how many more times to raise it (decremented per raise)
; Entered with ecx = the signal (Process.PushFrame -> SetContextForSignal),
; returns with `ret` into the sigreturn trampoline.
; ============================================================
; m12_noop_sig_handler: a handler that does nothing - the shell catches
; SIGINT with it (Ctrl-C at the prompt interrupts its terminal read, EINTR,
; instead of killing it; a caught handler resets to SIG_DFL across exec, so
; the shell's jobs still die of Ctrl-C).
global m12_noop_sig_handler_addr
global m12_test_sig_handler_addr
global m12_test_sig_log_addr
section .bss
alignb 4
m12_test_sig_log: resd 64
section .text

m12_test_sig_handler_addr:
    lea rax, [rel m12_test_sig_handler]
    ret

m12_noop_sig_handler_addr:
    lea rax, [rel m12_noop_sig_handler]
    ret

m12_noop_sig_handler:
    ret

m12_test_sig_log_addr:
    lea rax, [rel m12_test_sig_log]
    ret

m12_test_sig_handler:
    push rbx
    push r12
    sub rsp, 8                       ; keep the call alignment for int 0x80 (none needed, tidy)
    mov ebx, ecx                     ; the signal
    lea r12, [rel m12_test_sig_log]
    mov ecx, ebx
    call .log
    mov eax, [r12 + 63 * 4]          ; raise again?
    test eax, eax
    jz .done
    dec eax
    mov [r12 + 63 * 4], eax
    mov eax, SYS_GETPID
    int 0x80
    mov ecx, eax                     ; kill(getpid(), log[62])
    mov edx, [r12 + 62 * 4]
    mov eax, SYS_KILLSIG
    int 0x80
.done:
    lea ecx, [ebx + 100]
    call .log
    add rsp, 8
    pop r12
    pop rbx
    ret
.log:                                ; log ecx
    mov eax, [r12]
    cmp eax, 60
    jae .full
    mov [r12 + rax * 4 + 4], ecx
    inc eax
    mov [r12], eax
.full:
    ret

; ------------------------------------------------------------
; `test fpu`: the per-process CPU state the kernel must keep apart.
; m12_test_regkeep(rounds, seed) -> eax = how many of r12-r15, xmm0-15
; (both halves) and MXCSR came back different. Fills them from seed,
; yields `rounds` times (other processes run - and so do signal handlers
; that clobber everything: m12_test_fpu_clobber), then compares.
; ------------------------------------------------------------
global m12_test_regkeep
global m12_test_fpu_clobber_addr

%macro REGPAT 2                       ; %1 = dest gpr, %2 = index: seed ^ index*0x0101010101010101
    mov %1, 0x0101010101010101
    imul %1, %1, %2
    xor %1, rbx
%endmacro

m12_test_regkeep:
    push rbx
    push rbp
    push r12
    push r13
    push r14
    push r15
    sub rsp, 24
    mov rbx, rdx                      ; seed
    mov ebp, ecx                      ; rounds
    stmxcsr [rsp]
    mov dword [rsp + 4], 0x7F80       ; round toward zero, all masked: not the default
    ldmxcsr [rsp + 4]
    REGPAT r12, 1
    REGPAT r13, 2
    REGPAT r14, 3
    REGPAT r15, 4
%assign i 0
%rep 16
    REGPAT rax, (i + 16)
    movq xmm %+ i, rax
    pshufd xmm %+ i, xmm %+ i, 0x44
%assign i i + 1
%endrep
.loop:
    mov eax, SYS_YIELD
    int 0x80
    dec ebp
    jnz .loop
    xor ecx, ecx                      ; mismatches
    REGPAT rax, 1
    cmp r12, rax
    setne dl
    movzx edx, dl
    add ecx, edx
    REGPAT rax, 2
    cmp r13, rax
    setne dl
    movzx edx, dl
    add ecx, edx
    REGPAT rax, 3
    cmp r14, rax
    setne dl
    movzx edx, dl
    add ecx, edx
    REGPAT rax, 4
    cmp r15, rax
    setne dl
    movzx edx, dl
    add ecx, edx
%assign i 0
%rep 16
    REGPAT rax, (i + 16)
    movq rdx, xmm %+ i
    cmp rdx, rax
    setne dl
    movzx edx, dl
    add ecx, edx
    pshufd xmm %+ i, xmm %+ i, 0x4E   ; the high half
    movq rdx, xmm %+ i
    cmp rdx, rax
    setne dl
    movzx edx, dl
    add ecx, edx
%assign i i + 1
%endrep
    stmxcsr [rsp + 8]
    mov eax, [rsp + 8]
    cmp eax, 0x7F80
    setne dl
    movzx edx, dl
    add ecx, edx
    ldmxcsr [rsp]                     ; the caller's MXCSR back
    mov eax, ecx
    add rsp, 24
    pop r15
    pop r14
    pop r13
    pop r12
    pop rbp
    pop rbx
    ret

m12_test_fpu_clobber_addr:
    lea rax, [rel m12_test_fpu_clobber]
    ret

global m12_test_fpu_clobbers
m12_test_fpu_clobbers:                ; how many times the handler below ran
    mov eax, [rel m12_fpu_clobber_count]
    ret

section .bss
alignb 4
m12_fpu_clobber_count: resd 1
section .text

; A signal handler that destroys everything the interrupted code may hold
; in r12-r15, xmm0-15, the x87 stack and MXCSR - sigreturn must bring all of
; it back (the kernel's signal frame: context + FXSAVE image).
m12_test_fpu_clobber:
    inc dword [rel m12_fpu_clobber_count]
    mov r12, -1
    mov r13, -1
    mov r14, -1
    mov r15, -1
    pcmpeqd xmm0, xmm0
%assign i 1
%rep 15
    movdqa xmm %+ i, xmm0
%assign i i + 1
%endrep
    fninit
    fld1
    sub rsp, 8
    mov dword [rsp], 0x3F80           ; round down - another value than regkeep's
    ldmxcsr [rsp]
    add rsp, 8
    ret

; ------------------------------------------------------------
; MmioRead32(addr) -> eax / MmioWrite32(addr, value): one 32-bit access to a
; device register (a BAR mapped uncached by SYS_DEV MAP_BAR). A call of its
; own: the compiler can neither cache, merge nor reorder it against other
; register accesses - every read and write reaches the device, in program
; order (uncached memory is not reordered by the CPU either).
; ------------------------------------------------------------
global m12_sys_mmio_read32
m12_sys_mmio_read32:
    mov ecx, ecx                  ; an int address: zero-extend
    mov eax, [rcx]
    ret

global m12_sys_mmio_write32
m12_sys_mmio_write32:
    mov ecx, ecx
    mov [rcx], edx
    ret

; m12_rt_gc_roots_full - a GC root could not be registered (the root table is
; full): a static reference would not be a root and its object could be
; collected while live. A user program does not run on like that - it ends
; with status 134 (as by SIGABRT). See the kernel's runtime.asm.
global m12_rt_gc_roots_full
m12_rt_gc_roots_full:
    mov ecx, 134
    call m12_sys_exit_status
    ret
