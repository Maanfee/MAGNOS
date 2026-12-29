; ============================================================
; M12 ABI contract - ThreadABI
; ============================================================
; A thread of a C# program (docs/Threads.md): its thread control block (TCB),
; at fs:0 of every native thread. Shared by the programs' runtime
; (user_sys.asm, user_gc_runtime.asm), the compiler (try frames, [ThreadStatic]
; access, static constructors), M12.CoreLib/Threading and the kernel
; (NativeThread.cs writes TCB_REGS and clears TCB_TID). C#: M12.Abi.ThreadABI.
%ifndef ABI_THREAD_ABI_INC
%define ABI_THREAD_ABI_INC

; the TCB's own address
%define TCB_SELF 0
; the exception being thrown (a reference)
%define TCB_EX_CURRENT 8
; active try frames of this thread; non-zero: a #DE / null-page #PF resumes at
; the runtime's fault routine (SYS_EX_HANDLER)
%define TCB_EX_SP 16
; dd: 1 once this thread registered that routine
%define TCB_EX_HOOKED 24
; dd: the managed id (Thread.ManagedThreadId): 1 the main thread
%define TCB_ID 28
; what to add to a [ThreadStatic] field's address: this thread's copy minus the
; program's (section m12_tls, the main thread's: 0)
%define TCB_TLS_DELTA 32
; the end of the stack (exclusive) and its lowest usable address
%define TCB_STACK_TOP 40
%define TCB_STACK_LOW 48
; the next TCB of the program's thread list (m12_thread_list), 0 = the last
%define TCB_NEXT 56
; dd: the kernel's id of the thread; the kernel zeroes it and wakes its futex
; once the thread runs no user code any more (its stack may go)
%define TCB_TID 64
; dd: 1 the thread ends without anyone waiting for its memory (reserved)
%define TCB_FLAGS 68
; its Thread object (a reference), 0 = not made yet
%define TCB_THREAD 72
; the code a new thread starts in: a static C# method of one argument, TCB_THREAD
%define TCB_ENTRY 80
; the state word of the static constructor it waits for (m12_rt_cctor_run), 0 none
%define TCB_WAIT_CCTOR 88
; the registers at the last stop (SYS_THREAD_CTL TC_STOP, written by the kernel):
; rax rbx rcx rdx rsi rdi r8 .. r15, then rbp and rsp
%define TCB_REGS 96
%define TCB_REG_COUNT 16
%define TCB_RBP 208
%define TCB_RSP 216
; the part above, all the kernel and a new thread's setup touch
%define TCB_HEAD_SIZE 224
; the try frames: 24 bytes each (rbp, rsp, handler), then their kinds, a byte
; each (0 catch, 1 finally). An async method is a try, so a chain of calls has
; many. Their pages are touched as the depth grows; one more frame than these
; ends the program (status 134)
%define TCB_EX_MAX_FRAMES 1024
%define TCB_EX_FRAMES 224
%define TCB_EX_KINDS 24800
%define TCB_SIZE 25824

; SYS_THREAD_CTL(op, a, b)
; SET_TCB(tcb): the caller's FS base = tcb, its id in TCB_TID; returns the top of its stack (the
; main thread's, from the program's start code)
%define TC_SET_TCB 0
; STOP: every other thread of the program stops running user code: one that is
; blocked or ready does not return to it, one that runs is interrupted. Returns
; how many still run (call again), 0: all stopped and their registers are in
; their TCBs. EBUSY: another thread stopped the program
%define TC_STOP 1
; RESUME: they run on (only the thread that stopped them)
%define TC_RESUME 2
; TID: the caller's kernel id
%define TC_TID 3
; LIVE: threads of the caller's program
%define TC_LIVE 4
; STOPS: how many complete stops the program's kernel made since boot (diagnostic)
%define TC_STOPS 5
; CPUS: how many CPUs run
%define TC_CPUS 6
; CLOCK(which): microseconds in 64 bits (the whole rax, int 0x81): 0 since boot, never
; backwards; 1 since 1970-01-01 UTC, -1 when the machine's clock could not be read
%define TC_CLOCK 7
; CWD(buf, size): the caller's working directory and a NUL into buf; its length with the
; NUL. ERANGE: size is too small
%define TC_CWD 8

%endif
