; ============================================================
; User-mode syscall stubs (int 0x80) and runtime routines for C# user programs
; (os/M12.User/Runtime)
; ============================================================
bits 64

; Syscall numbers: the ABI contract (abi/SyscallABI.inc) - never a literal here.
%include "SyscallABI.inc"
%include "ThreadABI.inc"

; WIDE nr, a1, a2, a3 - a native call through int 0x81 (NATIVE_WIDE,
; SyscallABI.inc; 64-bit plan step 3). The compiler passes the
; arguments in rcx rdx r8, the kernel takes them in rcx rdx rbx; each one is
;   P - an address (nint): passed whole, all 64 bits - one the kernel cannot
;       take fails the call with EFAULT instead of being cut to 32 bits
;   I - an int: sign-extended (the compiler leaves the upper half undefined)
;   Z - not used: zero
; int 0x81 refuses an argument that is not an int's sign extension, so an
; unused register must never carry an upper half. rbx is the caller's
; (callee-saved): kept, like every other register but rax rcx rdx.
%macro WIDE 4
    push rbx
    mov eax, %1
%ifidn %2,I
    movsxd rcx, ecx
%elifidn %2,Z
    xor ecx, ecx
%endif
%ifidn %3,I
    movsxd rdx, edx
%elifidn %3,Z
    xor edx, edx
%endif
%ifidn %4,P
    mov rbx, r8
%elifidn %4,I
    movsxd rbx, r8d
%else
    xor ebx, ebx
%endif
    int 0x81
    pop rbx
    ret
%endmacro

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
    mov r10, rcx                ; rest of the string (kept by the kernel)
    xor ebx, ebx                ; arg3 unused: int 0x81 checks rbx too
.again:
    cmp byte [r10], 0
    je .done
    mov eax, SYS_WRITE
    mov rcx, r10                ; the address whole (int 0x81)
    xor edx, edx
    int 0x81
    test eax, eax
    js .done
    jz .full
    add r10, rax                ; eax >= 0: upper half already zero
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
; runtime (m12_ex_throw, in m12_objrt_dispatch_*.asm) when a C# `throw` inside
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
; m12_sys_ex_handler(handler, &TCB_EX_SP) - SYS_EX_HANDLER: the compiler's
; runtime (m12_ex_first_frame, generated m12_objrt_*.asm) registers its
; hardware-fault routine once a thread, when it first enters a try block.
global m12_sys_ex_handler
m12_sys_ex_handler:
    WIDE SYS_EX_HANDLER, P, P, Z

; An uncaught NullReferenceException / IndexOutOfRangeException / invalid
; array size ends the process like any uncaught exception: status 134.
; With status 0 a user program that died of a null call would look PASSED
; to its parent and to `test all` (EXIT_PASSED = 0).
global m12_rt_null_fail
m12_rt_null_fail:
    jmp m12_rt_unhandled_exception

global m12_rt_bounds_fail
m12_rt_bounds_fail:
    jmp m12_rt_unhandled_exception

; m12_rt_array_size_fail - NewArr's own invalid-size guard (negative length,
; or a true length*elementSize+8 that doesn't fit the allocator's 32-bit
; size parameter). Same reasoning as m12_rt_bounds_fail/m12_rt_null_fail
; right above: a Ring 3 process must never panic the whole machine for its
; own invalid request - only itself dies (SYS_EXIT).
global m12_rt_array_size_fail
m12_rt_array_size_fail:
    jmp m12_rt_unhandled_exception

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
    WIDE SYS_RECV, P, Z, Z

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
    WIDE SYS_PORT_RECV, I, P, Z

m12_sys_wait:
    mov eax, SYS_WAIT
    xor edx, edx
    int 0x80
    ret

; ---- Ring-3 memory probes (isolation tests) ----
; These intentionally execute the memory access in user mode, not in the kernel.
global m12_user_probe_read
m12_user_probe_read:
    mov eax, [rcx]              ; the address whole (nint)
    ret

global m12_user_probe_write
m12_user_probe_write:
    mov [rcx], edx
    xor eax, eax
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
; With threads: the child is the calling thread alone. The heap's lock is held
; across the call, so the child's copy of the heap is whole, and the child
; drops the others' TCBs.
global m12_sys_fork
m12_sys_fork:
    call m12_rt_gc_lock
    mov eax, SYS_FORK
    xor ecx, ecx
    xor edx, edx
    int 0x80
    test eax, eax
    jnz m12_rt_gc_unlock                ; the parent, or no child (-1)
    cmp dword [rel m12_rt_multi], 0
    je .alone
    call m12_rt_threads_forked
.alone:
    xor eax, eax
    ret

; signal(sig, handler) -> old handler, or -1/errno. 2 args - ecx/edx already
; hold sig/handler per the compiler's own calling convention, no shuffle
; needed (same shape as m12_sys_send/m12_sys_protect).
global m12_sys_signal
m12_sys_signal:
    WIDE SYS_SIGNAL, I, P, Z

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
    WIDE SYS_SBRK, P, Z, Z          ; the delta and the break whole (the heap is high)

; ---- getppid (SYS_GETPPID = 17) ----
global m12_sys_getppid
m12_sys_getppid:
    mov eax, SYS_GETPPID
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ret

; ---- User Sys.* aliases (AOT may emit m12_Sys_* names) ----

; ---- sleep (SYS_SLEEP = 18) ----
global m12_sys_sleep
m12_sys_sleep:
    mov eax, SYS_SLEEP
    ; ecx = ms
    xor edx, edx
    int 0x80
    ret

; ---- Protect / Kill / VFS (SYS 19..24) ----
global m12_sys_protect
global m12_sys_kill
global m12_sys_open
global m12_sys_read
global m12_sys_fwrite
global m12_sys_close

m12_sys_protect:
    WIDE SYS_PROTECT, P, I, Z

m12_sys_kill:
    mov eax, SYS_KILL
    xor edx, edx
    int 0x80
    ret

m12_sys_open:
    WIDE SYS_OPEN, P, I, Z

m12_sys_read:
    WIDE SYS_READ, I, P, I

m12_sys_fwrite:
    WIDE SYS_FWRITE, I, P, I

m12_sys_close:
    mov eax, SYS_CLOSE
    int 0x80
    ret

global m12_sys_fat_list
global m12_sys_fat_read
m12_sys_fat_list:
    WIDE SYS_FAT_LIST, P, I, Z
m12_sys_fat_read:
    ; rcx=path, rdx=buf  (kernel reads up to 256)
    WIDE SYS_FAT_READ, P, P, Z
global m12_sys_blk_read
m12_sys_blk_read:
    WIDE SYS_BLK_READ, I, P, Z
global m12_sys_exec
m12_sys_exec:
    WIDE SYS_EXEC, P, Z, Z

; ExecV(path, argvPtr): spawn with arguments, caller continues (SYS_EXECV);
; no envp (ebx 0): the default environment
global m12_sys_execv
m12_sys_execv:
    WIDE SYS_EXECV, P, P, Z

; ExecVEnv(path, argvPtr, envpPtr): the same with an environment (8-byte
; pointers to "NAME=value", NULL-terminated)
global m12_sys_execv_env
m12_sys_execv_env:
    WIDE SYS_EXECV, P, P, P

; ExecveEnv(path, argvPtr, envpPtr): execve with an environment
global m12_sys_execve_env
m12_sys_execve_env:
    WIDE SYS_EXECVE, P, P, P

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
    WIDE SYS_EXECVE, P, P, Z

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
    WIDE SYS_GETARG, I, P, I

global m12_sys_mkdir
m12_sys_mkdir:
    WIDE SYS_MKDIR, P, Z, Z

global m12_sys_fat_list_dir
m12_sys_fat_list_dir:
    WIDE SYS_FAT_LIST_DIR, P, P, I

global m12_sys_fat_read_len
m12_sys_fat_read_len:
    WIDE SYS_FAT_READ_LEN, P, P, I

global m12_sys_fat_write_file
m12_sys_fat_write_file:
    WIDE SYS_FAT_WRITE_FILE, P, P, I

global m12_sys_fat_delete
m12_sys_fat_delete:
    WIDE SYS_FAT_DELETE, P, Z, Z

global m12_sys_fat_rmdir
m12_sys_fat_rmdir:
    WIDE SYS_FAT_RMDIR, P, Z, Z
; ---- POSIX identity / errno (41..43) ----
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

global m12_sys_recv_shm
m12_sys_recv_shm:
    push rbx
    mov eax, SYS_RECV_SHM
    mov rbx, r8
    int 0x81
    pop rbx
    ret

; ============================================================
; (Vma.cs) - mmap/munmap (SYS 62/63): MAP_ANONYMOUS, MAP_PRIVATE or MAP_SHARED.
; See os/M12.Kernel/Memory/Vma.cs's own doc comment for the design.
; ============================================================
global m12_sys_mmap
global m12_sys_munmap

m12_sys_mmap:
    WIDE SYS_MMAP, I, I, I

m12_sys_munmap:
    WIDE SYS_MUNMAP, P, I, Z

global m12_sys_raw_syscall
m12_sys_raw_syscall:
    push rbx
    mov eax, ecx      ; number
    mov rcx, rdx      ; arg1
    mov rdx, r8       ; arg2
    xor ebx, ebx      ; unused: int 0x81 checks rbx too
    int 0x81
    pop rbx
    ret

global m12_sys_pipe
m12_sys_pipe:
    WIDE SYS_PIPE, P, Z, Z

global m12_sys_dup2
m12_sys_dup2:
    mov eax, SYS_DUP2
    int 0x80
    ret

global m12_sys_writeerr
m12_sys_writeerr:
    push rbx
    mov r10, rcx                ; same retry rule as m12_sys_write
    xor ebx, ebx
.again:
    cmp byte [r10], 0
    je .done
    mov eax, SYS_WRITEERR
    mov rcx, r10
    xor edx, edx
    int 0x81
    test eax, eax
    js .done
    jz .full
    add r10, rax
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
    WIDE SYS_STAT, P, Z, Z

; 64-bit offset/size variants: arg2 (rdx) points at an 8-byte user buffer.
global m12_sys_lseek64
m12_sys_lseek64:
    WIDE SYS_LSEEK64, I, P, I

global m12_sys_fstat64
m12_sys_fstat64:
    WIDE SYS_FSTAT64, I, P, Z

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

; ---- rename (70) ----
global m12_sys_unlink
m12_sys_unlink:
    WIDE SYS_FAT_DELETE, P, Z, Z

global m12_sys_link
m12_sys_link:
    WIDE SYS_LINK, P, P, Z

global m12_sys_mount
m12_sys_mount:
    WIDE SYS_MOUNT, P, Z, Z

global m12_sys_unmount
m12_sys_unmount:
    WIDE SYS_UNMOUNT, P, Z, Z

; ---- test ptr helpers ----
; raw syscall with three arguments: ecx = number, edx/r8d/r9d = arg1..3
global m12_sys_raw_syscall3
; Sys.LinuxSyscall3(nr, a1, a2, a3): the LAL's door (the `syscall`
; instruction) from a native program - any program can execute it, so tests
; check what it lets through (`test himem` 86-89). rax = the result or -errno.
global m12_sys_linux_syscall3
m12_sys_linux_syscall3:
    push rdi
    push rsi
    mov rax, rcx
    mov rdi, rdx
    mov rsi, r8
    mov rdx, r9
    syscall                       ; clobbers rcx, r11 (volatile)
    pop rsi
    pop rdi
    ret

; Sys.LinuxSyscall4(nr, a1, a2, a3, a4): the same with a 4th argument (r10;
; the 5th C# argument is on the stack - M12's convention has no shadow space
; (X64Abi): [rsp + 8] at entry, + 16 after the pushes)
global m12_sys_linux_syscall4
m12_sys_linux_syscall4:
    push rdi
    push rsi
    mov rax, rcx
    mov rdi, rdx
    mov rsi, r8
    mov rdx, r9
    mov r10, [rsp + 24]
    syscall
    pop rsi
    pop rdi
    ret

; Sys.LinuxSyscall6(nr, a1 .. a6): mmap's six (r10 r8 r9 from the stack:
; the C# arguments 5-7 at [rsp + 8 / 16 / 24] at entry, + 16 here)
global m12_sys_linux_syscall6
m12_sys_linux_syscall6:
    push rdi
    push rsi
    mov rax, rcx
    mov rdi, rdx
    mov rsi, r8
    mov rdx, r9
    mov r10, [rsp + 24]
    mov r8, [rsp + 32]
    mov r9, [rsp + 40]
    syscall
    pop rsi
    pop rdi
    ret

m12_sys_raw_syscall3:
    push rbx
    mov eax, ecx
    mov rcx, rdx      ; nint arguments, through int 0x81 (as RawSyscall)
    mov rdx, r8
    mov rbx, r9
    int 0x81
    pop rbx
    ret

; the same through int 0x81 (NATIVE_WIDE): rcx = number, rdx/r8/r9 = arg1..3
; in 64 bits - an argument that is not an int's sign extension: EFAULT
; Sys.RawSyscallWide (int result) and Sys.RawSyscallWideL (the whole rax -
; step 4.3: an address in the high window) are this one stub. rbx is
; callee-saved: kept.
global m12_sys_raw_syscall_wide
m12_sys_raw_syscall_wide:
    push rbx
    mov eax, ecx
    mov rcx, rdx
    mov rdx, r8
    mov rbx, r9
    int 0x81
    pop rbx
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
    mov eax, [rcx]                ; the address whole (nint)
    ret

global m12_sys_mmio_write32
m12_sys_mmio_write32:
    mov [rcx], edx
    ret

; ============================================================
; Threads (docs/Threads.md, abi/ThreadABI.inc): every thread's thread control
; block (TCB) is at fs:0 - the main thread's is here, the others' at the end of
; their stack mapping (M12.CoreLib/Threading/Thread.cs).
; ============================================================
section .bss
alignb 16
m12_main_tcb: resb TCB_SIZE
m12_first_rsp: resq 1
section .data
align 8
; the TCBs of the threads that run or may run user code (TCB_NEXT); changed
; under the heap's lock, read by the collector (user_gc_runtime.asm)
global m12_thread_list
m12_thread_list: dq m12_main_tcb
; dd: 1 once the program made a second thread: the heap's lock counts from then on
m12_rt_multi: dd 0
; dd: the heap's lock: 0 free, 1 held, 2 held and someone may wait (futex)
m12_heap_lock: dd 0
; dd: 1 while m12_rt_gc_stop_world holds the other threads
m12_world_stopped: dd 0
; dd: the threads that keep the program alive after Main returned (futex)
m12_rt_foreground: dd 0
section .text

; The program's entry point (build.sh's linker script; m12_user_main is its
; Main): the main thread's TCB, Main, then - if it returns - the end of the
; program once every foreground thread has ended.
global m12_user_start
extern m12_user_main
extern m12_module_init              ; [ModuleInitializer] methods (compiler: m12_module_init.asm)
m12_user_start:
    mov [rel m12_first_rsp], rsp        ; argc, argv, 0, envp, 0 (ProcessStart.SetInitialStack)
    lea rdx, [rel m12_main_tcb]
    mov [rdx + TCB_SELF], rdx
    mov dword [rdx + TCB_ID], 1
    mov eax, SYS_THREAD_CTL
    mov ecx, TC_SET_TCB
    xor ebx, ebx                        ; int 0x81: the TCB's address whole, rbx unused
    int 0x81
    mov [fs:TCB_STACK_TOP], rax
    call m12_module_init
    call m12_user_main
.threads:
    mov edx, [rel m12_rt_foreground]
    test edx, edx
    jz m12_sys_exit
    lea rcx, [rel m12_rt_foreground]    ; the whole address (was lea ecx: cut to 32 bits)
    mov r8d, -1
    call m12_sys_futex_wait
    jmp .threads

; Environment.GetCommandLineArgs / GetEnvironmentVariable (Bcl/Environment.cs)
global m12_rt_initial_stack
m12_rt_initial_stack:
    mov rax, [rel m12_first_rsp]
    ret

; Where a new thread starts (SYS_THREAD_CREATE): TCB_ENTRY(TCB_THREAD), then its
; end. The stack below is not used after SYS_THREAD_EXIT, which clears TCB_TID.
m12_rt_thread_start:
    mov rcx, [fs:TCB_THREAD]
    call qword [fs:TCB_ENTRY]
    mov eax, SYS_THREAD_EXIT
    xor ecx, ecx
    xor edx, edx
    int 0x80
    ud2

; m12_rt_thread_create(tcb) -> its id, -1. The TCB is filled in; it joins the
; list first, so the collector sees the thread from its first instruction.
global m12_rt_thread_create
m12_rt_thread_create:
    push rbx
    push rcx
    mov dword [rel m12_rt_multi], 1     ; (this thread alone set it: no lock is held)
    call m12_rt_gc_lock
    mov rax, [rel m12_thread_list]
    mov [rcx + TCB_NEXT], rax
    mov [rel m12_thread_list], rcx
    call m12_rt_gc_unlock
    mov rbx, rcx                        ; arg3: the TCB
    mov rdx, [rcx + TCB_STACK_TOP]      ; arg2 (a qword)
    lea rcx, [rel m12_rt_thread_start]  ; arg1
    mov eax, SYS_THREAD_CREATE
    int 0x81                            ; the three addresses whole
    pop rcx
    pop rbx
    test eax, eax
    jns .made
    push rax
    call m12_rt_thread_forget
    pop rax
.made:
    ret

; m12_rt_thread_forget(tcb): off the list - the thread has ended (TCB_TID 0)
; or was never made; its memory may go after this.
global m12_rt_thread_forget
m12_rt_thread_forget:
    call m12_rt_gc_lock
    lea rdx, [rel m12_thread_list]
.find:
    mov rax, [rdx]
    test rax, rax
    jz .out
    cmp rax, rcx
    je .found
    lea rdx, [rax + TCB_NEXT]
    jmp .find
.found:
    mov rax, [rcx + TCB_NEXT]
    mov [rdx], rax
.out:
    call m12_rt_gc_unlock
    ret

; In a fork child: the other threads do not exist here. Their TCBs (copies)
; read "ended", the list is this thread's, the locks of this file are free.
m12_rt_threads_forked:
    push rbx
    mov rbx, [fs:TCB_SELF]
    mov rax, [rel m12_thread_list]
.one:
    test rax, rax
    jz .done
    cmp rax, rbx
    je .next
    mov dword [rax + TCB_TID], 0
.next:
    mov rax, [rax + TCB_NEXT]
    jmp .one
.done:
    mov qword [rbx + TCB_NEXT], 0
    mov [rel m12_thread_list], rbx
    mov dword [rel m12_heap_lock], 0
    mov dword [rel m12_rt_multi], 0
    mov dword [rel m12_rt_foreground], 0
    mov eax, SYS_THREAD_CTL
    mov ecx, TC_TID
    xor edx, edx
    int 0x80
    mov [rbx + TCB_TID], eax
    pop rbx
    ret

; The heap's lock (lib/M12.GC), a futex mutex; nothing while the program has one
; thread. Both keep every register.
global m12_rt_gc_lock
global m12_rt_gc_unlock
m12_rt_gc_lock:
    cmp dword [rel m12_rt_multi], 0
    jne .multi
    ret
.multi:
    push rax
    push rcx
    push rdx
    push r8
    mov ecx, 1
    mov edx, 200                        ; tries before it sleeps
.try:
    xor eax, eax
    lock cmpxchg [rel m12_heap_lock], ecx
    jz .got
    pause
    dec edx
    jnz .try
.sleep:
    lea eax, [ecx + 1]                  ; 2
    xchg [rel m12_heap_lock], eax
    test eax, eax
    jz .got
    lea ecx, [rel m12_heap_lock]
    mov edx, 2
    mov r8d, -1
    call m12_sys_futex_wait
    mov ecx, 1
    jmp .sleep
.got:
    pop r8
    pop rdx
    pop rcx
    pop rax
    ret

m12_rt_gc_unlock:
    cmp dword [rel m12_rt_multi], 0
    jne .multi
    ret
.multi:
    push rax
    push rcx
    push rdx
    xor eax, eax
    xchg [rel m12_heap_lock], eax
    cmp eax, 2
    jne .out
    lea ecx, [rel m12_heap_lock]
    mov edx, 1
    call m12_sys_futex_wake
.out:
    pop rdx
    pop rcx
    pop rax
    ret

; The collector's mark phase (gc_core.asm): the program's other threads run no
; user code from here to m12_rt_gc_resume_world, and their registers are in
; their TCBs. The heap's lock is held: one thread at a time. Both keep
; every register.
global m12_rt_gc_stop_world
global m12_rt_gc_resume_world
m12_rt_gc_stop_world:
    cmp dword [rel m12_rt_multi], 0
    jne .multi
    ret
.multi:
    push rax
    push rcx
    push rdx
.stop:
    mov eax, SYS_THREAD_CTL
    mov ecx, TC_STOP
    xor edx, edx
    int 0x80
    test eax, eax
    jz .stopped
    js m12_rt_unhandled_exception       ; marking beside running threads would free live objects
    mov ecx, 200                        ; eax threads still on a CPU: the kernel kicked them
.wait:
    pause
    dec ecx
    jnz .wait
    jmp .stop
.stopped:
    mov dword [rel m12_world_stopped], 1
    pop rdx
    pop rcx
    pop rax
    ret

m12_rt_gc_resume_world:
    cmp dword [rel m12_world_stopped], 0
    jne .resume
    ret
.resume:
    push rax
    push rcx
    push rdx
    mov dword [rel m12_world_stopped], 0
    mov eax, SYS_THREAD_CTL
    mov ecx, TC_RESUME
    xor edx, edx
    int 0x80
    pop rdx
    pop rcx
    pop rax
    ret

; m12_sys_futex_wait(addr, value, ms): -1 = no limit -> 0, -1 (errno)
global m12_sys_futex_wait
m12_sys_futex_wait:
    WIDE SYS_FUTEX_WAIT, P, I, I

; m12_sys_futex_wake(addr, n) -> how many were woken
global m12_sys_futex_wake
m12_sys_futex_wake:
    WIDE SYS_FUTEX_WAKE, P, I, Z

; m12_sys_thread_ctl(op, a): TC_*
global m12_sys_thread_ctl
m12_sys_thread_ctl:
    WIDE SYS_THREAD_CTL, I, I, Z

; The running thread's TCB; the [ThreadStatic] fields' bytes; the address of
; the count of foreground threads (Thread.cs).
global m12_rt_tcb
m12_rt_tcb:
    mov rax, [fs:TCB_SELF]
    ret

extern m12_tls_start                    ; the linker script's
extern m12_tls_end
global m12_rt_tls_base
m12_rt_tls_base:
    lea rax, [rel m12_tls_start]
    ret

global m12_rt_tls_size
m12_rt_tls_size:
    lea rax, [rel m12_tls_end]
    lea rcx, [rel m12_tls_start]
    sub rax, rcx
    ret

global m12_rt_foreground_word
m12_rt_foreground_word:
    lea rax, [rel m12_rt_foreground]
    ret
