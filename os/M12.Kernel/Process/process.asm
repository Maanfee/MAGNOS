; ============================================================
; M12 OS - process.asm
; Context switch helpers only (user programs live in user/)
; ============================================================

bits 64

; MAX_PROCESSES, the context slot layout (CTX_*) and the GDT selectors come
; from the ABI contract (abi/KernelConstants.inc, abi/ProcessContext.inc) -
; the same files the C# side is generated from, so they can never disagree.
%include "KernelConstants.inc"
%include "ProcessContext.inc"
%include "PerCpu.inc"

section .bss
alignb 8
; ------------------------------------------------------------
; Each slot's machine state lives in its MACHINE AREA - one frame made
; with its control block (Process.NewBlock), reached through the table at
; MACHINE_AREA_TABLE (abi/KernelConstants.inc: one entry per slot):
;   +0            the saved context (CTX_SIZE, abi/ProcessContext.inc)
;   +AREA_FSBASE  the FS base (MSR 0xC0000100): TLS (arch_prctl)
;   +AREA_FPU     the FXSAVE64 image (16-aligned)
; ------------------------------------------------------------
%macro AREA 2                          ; %1 = the area of slot %2 (a 64-bit register, zero-extended)
    mov %1, MACHINE_AREA_TABLE
    mov %1, [%1 + %2*8]
%endmacro

; ------------------------------------------------------------
; FPU / SSE (x87 + XMM0-15 + MXCSR): one FXSAVE64 image per process.
; The kernel itself never touches x87/SSE (the compiler emits no float
; code for it, and nothing hand-written uses them), so the registers
; always hold the state of ONE process - this CPU's owner, gs:PCPU_FPU_OWNER
; (slot + 1; 0 = none - SMP: each CPU has its own registers). ProcessIretq
; switches it only when a different process is resumed: FXSAVE the owner's
; registers, FXRSTOR the next one's. An idle CPU saves its owner's first
; (FpuFlush), so a process that moves to another CPU finds its image
; current; a process that dies or is rewritten is forgotten on every CPU
; (Process.FpuForgetEverywhere).
; ------------------------------------------------------------
alignb 16
fpu_template: resb FPU_AREA          ; FNINIT + MXCSR_DEFAULT (FpuBoot)
alignb 8
fpu_scratch: resd 1

section .text

global m12_Process_FpuBoot
global m12_Process_FpuInit
global m12_Process_FpuFork
global m12_Process_FpuForget
global m12_Process_FpuSync
global m12_Process_FpuArea
global m12_Process_FpuMxcsrMask
global m12_Process_SetFsBase
global m12_Process_GetFsBase

; rdx = the FPU image of slot eax
%macro FPU_SLOT 0
    AREA rdx, rax
    add rdx, AREA_FPU
%endmacro

; ------------------------------------------------------------
; FpuBoot(): once, before the first process runs. CR0: MP=1 (WAIT/FWAIT
; honour TS), NE=1 (native x87 error reporting, #MF instead of IRQ13),
; EM=0 (x87 present), TS=0 (no lazy #NM: switching is eager, above).
; CR4: OSFXSR (FXSAVE/FXRSTOR + SSE instructions allowed - without it
; every SSE instruction is #UD), OSXMMEXCPT (unmasked SIMD exceptions
; are #XM, not #UD). Then the clean state every new process starts from.
; ------------------------------------------------------------
m12_Process_FpuBoot:
    mov rax, cr0
    and rax, ~((1 << 2) | (1 << 3))          ; EM, TS
    or rax, (1 << 1) | (1 << 5)              ; MP, NE
    mov cr0, rax
    mov rax, cr4
    or rax, (1 << 9) | (1 << 10)             ; OSFXSR, OSXMMEXCPT
    mov cr4, rax
    fninit
    mov dword [rel fpu_scratch], MXCSR_DEFAULT
    ldmxcsr [rel fpu_scratch]
    fxsave64 [rel fpu_template]
    ret

; FpuInit(pid)  ecx=pid: pid starts from the clean state (create, exec).
m12_Process_FpuInit:
    mov eax, [gs:PCPU_FPU_OWNER]
    dec eax
    cmp eax, ecx
    jne .copy
    mov dword [gs:PCPU_FPU_OWNER], 0             ; its registers are stale now
.copy:
    mov eax, ecx
    FPU_SLOT
    push rsi
    push rdi
    lea rsi, [rel fpu_template]
    mov rdi, rdx
    mov ecx, FPU_AREA / 8
    cld
    rep movsq
    pop rdi
    pop rsi
    ret

; FpuSync(pid)  ecx=pid: make pid's FPU image current (pid owns the registers:
; save them). Signal delivery, fork.
m12_Process_FpuSync:
    mov eax, [gs:PCPU_FPU_OWNER]
    dec eax
    cmp eax, ecx
    jne .done
    mov eax, ecx
    FPU_SLOT
    fxsave64 [rdx]
.done:
    ret

; FpuFork(parent, child)  ecx=parent edx=child: the child gets the parent's
; state as it is right now.
m12_Process_FpuFork:
    push rsi
    push rdi
    push rbx
    mov ebx, edx
    call m12_Process_FpuSync                 ; ecx = parent
    mov eax, [gs:PCPU_FPU_OWNER]
    dec eax
    cmp eax, ebx
    jne .nochild
    mov dword [gs:PCPU_FPU_OWNER], 0
.nochild:
    mov eax, ecx
    FPU_SLOT
    mov rsi, rdx
    mov eax, ebx
    FPU_SLOT
    mov rdi, rdx
    mov ecx, FPU_AREA / 8
    cld
    rep movsq
    pop rbx
    pop rdi
    pop rsi
    ret

; FpuForget(pid)  ecx=pid: pid died, or its image was rewritten (sigreturn):
; the registers no longer stand for it - reload from its FPU image next time.
m12_Process_FpuForget:
    mov eax, [gs:PCPU_FPU_OWNER]
    dec eax
    cmp eax, ecx
    jne .done
    mov dword [gs:PCPU_FPU_OWNER], 0
.done:
    ret

; FpuArea(pid) -> rax  ecx=pid: address of pid's FPU image (in its machine area).
m12_Process_FpuArea:
    mov eax, ecx
    FPU_SLOT
    mov rax, rdx
    ret

; FpuMxcsrMask() -> eax: the MXCSR bits this CPU accepts (FXSAVE's
; MXCSR_MASK; 0 there means the architectural default 0xFFBF). A MXCSR
; with any other bit set makes FXRSTOR #GP - sigreturn masks with this.
m12_Process_FpuMxcsrMask:
    mov eax, [rel fpu_template + 28]
    test eax, eax
    jnz .done
    mov eax, 0xFFBF
.done:
    ret

global m12_Process_ProcessIretq
global m12_Process_ProcessSetRsp0
global m12_Process_SetContextEntry
global m12_Process_SaveFullContext
global m12_Process_ProcessSetReturnValue
global m12_Process_CopyContext
global m12_Process_ContextAddr
global m12_Process_SetContextForSignal

extern tss64
extern m12_Process_GetCurrentId
extern m12_Bkl_Leave

; ------------------------------------------------------------
; SetContextEntry(pid, rip, rsp)  ecx=pid edx=rip r8d=rsp
; Called when a process is first created - builds its initial
; context (only rip/rsp/rflags default; general registers stay
; zero because it has never run to have any values yet).
; ------------------------------------------------------------
m12_Process_SetContextEntry:
    mov eax, ecx
    AREA rdi, rax

    mov eax, edx
    mov [rdi + CTX_RIP], rax
    mov eax, r8d
    mov [rdi + CTX_RSP], rax
    mov qword [rdi + CTX_RFLAGS], 0x202   ; IF=1 (interrupts enabled) + reserved bit

    ; Zero out general-purpose registers - this slot may have been
    ; used by another process before (.bss is only zeroed once at boot,
    ; not each time a pid is reused)
    mov qword [rdi + CTX_RAX], 0
    mov qword [rdi + CTX_RBX], 0
    mov qword [rdi + CTX_RCX], 0
    mov qword [rdi + CTX_RDX], 0
    mov qword [rdi + CTX_RSI], 0
    mov qword [rdi + CTX_RDI], 0
    mov qword [rdi + CTX_R8],  0
    mov qword [rdi + CTX_R9],  0
    mov qword [rdi + CTX_R10], 0
    mov qword [rdi + CTX_R11], 0
    mov qword [rdi + CTX_RBP], 0
    mov qword [rdi + CTX_R12], 0
    mov qword [rdi + CTX_R13], 0
    mov qword [rdi + CTX_R14], 0
    mov qword [rdi + CTX_R15], 0
    mov qword [rdi + AREA_FSBASE], 0  ; a new image starts without TLS
    jmp m12_Process_FpuInit           ; ecx = pid: a fresh context starts with a clean FPU/SSE state

; ------------------------------------------------------------
; SaveFullContext(rip, rsp, rflags, stackPtr)  rcx=rip rdx=rsp r8d=rflags r9=stackPtr
; Called from timer_isr_stub (irq.asm) and syscall_stub (syscall.asm),
; exactly when a user-mode process takes an interrupt/syscall. rip/rsp/rflags
; come directly from the interrupt frame; stackPtr (r9) points to the 10
; general-purpose registers that the caller already pushed onto the kernel
; stack (stack top = r11 after pushes; see offsets in SaveFullContext).
; Note: We don't get the pid ourselves - we ask GetCurrentId() (compiled
; C# output), because "which is the current process" logically belongs in
; Process/ProcessManager.cs.
; ------------------------------------------------------------
m12_Process_SaveFullContext:
    push rcx
    push rdx
    push r8
    push r9

    call m12_Process_GetCurrentId    ; eax = current pid

    pop r9
    pop r8
    pop rdx
    pop rcx

    cmp eax, 0
    jl .done                          ; no process currently running - nothing to do

    push rbx
    mov ebx, eax
    AREA rdi, rbx

    mov [rdi + CTX_RIP], rcx          ; whole (64-bit plan step 4.5: a C# thread's
    mov [rdi + CTX_RSP], rdx          ; stack is above 4 GB - cut, it came back elsewhere)
    mov eax, r8d
    mov [rdi + CTX_RFLAGS], rax

    ; Stub push order (syscall/timer): rax,rbx,rcx,rdx,rsi,rdi,r8,r9,r10,r11
    ; After 10 pushes, rsp points at r11 (last pushed):
    ;   [r9+0]=r11 [8]=r10 [16]=r9 [24]=r8 [32]=rdi [40]=rsi
    ;   [48]=rdx [56]=rcx [64]=rbx [72]=rax
    mov rax, [r9 + 72]
    mov [rdi + CTX_RAX], rax
    mov rax, [r9 + 64]
    mov [rdi + CTX_RBX], rax
    mov rax, [r9 + 56]
    mov [rdi + CTX_RCX], rax
    mov rax, [r9 + 48]
    mov [rdi + CTX_RDX], rax
    mov rax, [r9 + 40]
    mov [rdi + CTX_RSI], rax
    mov rax, [r9 + 32]
    mov [rdi + CTX_RDI], rax
    mov rax, [r9 + 24]
    mov [rdi + CTX_R8], rax
    mov rax, [r9 + 16]
    mov [rdi + CTX_R9], rax
    mov rax, [r9 + 8]
    mov [rdi + CTX_R10], rax
    mov rax, [r9 + 0]
    mov [rdi + CTX_R11], rax

    ; RBP not among the 10 pushes — still holds USER frame pointer here
    ; (SaveFullContext runs before C# Syscall.Handle clobbers it).
    mov [rdi + CTX_RBP], rbp
    ; r12-r15: not pushed either, and no kernel code uses them (the compiler
    ; never allocates them; the stubs and this file leave them alone) - so
    ; they still hold the user values too. GCC-built code keeps live values
    ; there across syscalls: without these four a switch handed them to
    ; whichever process ran next.
    mov [rdi + CTX_R12], r12
    mov [rdi + CTX_R13], r13
    mov [rdi + CTX_R14], r14
    mov [rdi + CTX_R15], r15

    pop rbx
.done:
    ret

; ------------------------------------------------------------
; ProcessIretq(pid)  ecx=pid
; Previously this function took (rip, rsp, rflags) directly as arguments -
; but the C# side (Process.SwitchTo) always passed only pid (because the
; intrinsic dictionary had ArgCount=1 from the start)! So they never worked
; together - if it even linked, pid (e.g., 0 or 1) would end up as the real
; rip and iretq would crash immediately. Now fixed: it reads the context from
; the slot's machine area itself, and also restores all 10 general-purpose
; registers (the previous version didn't do this at all).
; Note: Since this function never returns (it executes iretq), we use r15 as
; scratch without worrying about preserving it.
; ------------------------------------------------------------
m12_Process_ProcessIretq:
    cli
    ; SMP: off whatever kernel stack this ran on (the previous process's -
    ; another CPU may take that process the moment the lock is released)
    ; onto this CPU's own stack; nothing below returns.
    mov rsp, [gs:PCPU_KSTACK]
    and rsp, -16

    ; FPU/SSE: hand the registers to pid if another process owns them.
    mov eax, [gs:PCPU_FPU_OWNER]
    dec eax
    cmp eax, ecx
    je .fpu_ready
    test eax, eax
    js .fpu_load                       ; nobody: nothing to save
    FPU_SLOT
    fxsave64 [rdx]
.fpu_load:
    mov eax, ecx
    FPU_SLOT
    fxrstor64 [rdx]
    lea eax, [ecx + 1]
    mov [gs:PCPU_FPU_OWNER], eax
.fpu_ready:

    mov eax, ecx
    AREA r15, rax

    mov ax, SEL_USER_DATA | RPL_USER
    mov ds, ax
    mov es, ax
    mov fs, ax
    ; no `mov gs`: it would load GS.base = 0 over this CPU's area; the user
    ; GS (base 0) comes back with the swapgs below

    ; FS base (TLS - glibc's errno, TCB): loading fs above zeroed it
    mov rax, [r15 + AREA_FSBASE]
    mov rdx, rax
    shr rdx, 32
    push rcx
    mov ecx, 0xC0000100
    wrmsr
    pop rcx

    ; Build iretq frame on the current kernel stack
    mov rax, [r15 + CTX_RSP]
    ; no and ~0xF — preserves return address (else CR2=0 after Wait)
    push qword (SEL_USER_DATA | RPL_USER)          ; SS
    push rax                         ; RSP
    mov eax, dword [r15 + CTX_RFLAGS]
    ; only the arithmetic flags + DF come from the saved context (sigreturn
    ; restores a context from USER memory): never IOPL, TF, NT, AC, ...
    and eax, 0x0CD5                  ; = CF PF AF ZF SF DF OF (0x1 0x4 0x10 0x40 0x80 0x400 0x800): TF 0x100 is cleared
    or eax, 0x202
    push rax                         ; RFLAGS
    push qword (SEL_USER_CODE | RPL_USER)          ; CS
    push qword [r15 + CTX_RIP]     ; RIP

    ; the kernel is left here: the big kernel lock goes (Core/SMP/Bkl.cs) -
    ; after the frame is on this CPU's own stack, before any user register
    push r15
    call m12_Bkl_Leave
    pop r15

    ; Restore all GP registers (rax last - was scratch until now)
    mov rbx, [r15 + CTX_RBX]
    mov rcx, [r15 + CTX_RCX]
    mov rdx, [r15 + CTX_RDX]
    mov rsi, [r15 + CTX_RSI]
    mov rdi, [r15 + CTX_RDI]
    mov r8,  [r15 + CTX_R8]
    mov r9,  [r15 + CTX_R9]
    mov r10, [r15 + CTX_R10]
    mov r11, [r15 + CTX_R11]
    mov rbp, [r15 + CTX_RBP]
    mov r12, [r15 + CTX_R12]
    mov r13, [r15 + CTX_R13]
    mov r14, [r15 + CTX_R14]
    mov rax, [r15 + CTX_RAX]
    mov r15, [r15 + CTX_R15]           ; last: r15 was the slot pointer

    swapgs                             ; GS.base: this CPU's area -> the user's (0)
    iretq

; ProcessSetRsp0(long rsp0) ecx-slot arg -> rcx. Writes THIS CPU's TSS RSP0
; (the kernel stack of the next ring3->ring0 trap) - the BSP's tss64, an
; AP's own (gs:PCPU_TSS) - and gs:PCPU_RSP0 (the `syscall` entry, GC).
m12_Process_ProcessSetRsp0:
    mov rax, [gs:PCPU_TSS]
    test rax, rax
    jnz .own
    lea rax, [rel tss64]
.own:
    mov [rax + 4], rcx
    mov [gs:PCPU_RSP0], rcx
    ret

; FpuFlush(): this CPU goes idle - its owner's registers into the owner's
; image, no owner (the process may resume on another CPU).
global m12_Process_FpuFlush
m12_Process_FpuFlush:
    mov eax, [gs:PCPU_FPU_OWNER]
    dec eax
    js .none
    FPU_SLOT
    fxsave64 [rdx]
    mov dword [gs:PCPU_FPU_OWNER], 0
.none:
    ret

; FpuDropThis(): no owner on this CPU, nothing saved (its process dies).
global m12_Process_FpuDropThis
m12_Process_FpuDropThis:
    mov dword [gs:PCPU_FPU_OWNER], 0
    ret

; Scheduler.IdleOnOwnStack(): this CPU's own stack (gs:PCPU_KSTACK), then
; Scheduler.IdleBody - never returns. Off any process's kernel stack: the
; process may run on another CPU (and trap onto that stack) meanwhile.
global m12_cpu_idle_switch
extern m12_Scheduler_IdleBody
m12_cpu_idle_switch:
    cli
    mov rsp, [gs:PCPU_KSTACK]
    and rsp, -16
    call m12_Scheduler_IdleBody
.halt:
    hlt
    jmp .halt

; ------------------------------------------------------------
; ProcessSetReturnValue(pid, value)  ecx=pid rdx=value (long: the whole rax -
; a shm address in the high window, a -1 sign-extended)
; Directly modifies the CTX_RAX value in a process's saved context - this
; process is not necessarily running (usually it's another BLOCKED process
; that we're waking up with send()). When it later actually resumes with
; ProcessIretq, this value will land exactly in the eax register - so from
; the user code's perspective, it's as if sys_recv returned that value.
; Called from Process.Send() (in IPC, when the receiver is already waiting
; in Recv()).
; ------------------------------------------------------------
m12_Process_ProcessSetReturnValue:
    mov eax, ecx
    AREA rdi, rax
    mov [rdi + CTX_RAX], rdx
    ret

; ------------------------------------------------------------
; CopyContext(srcPid, destPid)  ecx=srcPid edx=destPid
; fork(): copies the ENTIRE 112-byte srcPid's saved context slot verbatim
; into destPid's saved context (RIP/RSP/RFLAGS/RAX/RBX/RCX/RDX/RSI/RDI/
; R8-R11/RBP). Since SaveFullContext already ran for the parent before
; this syscall's own body executes, srcPid's saved context at this point
; already holds the parent's exact post-int-0x80 RIP/RSP/RFLAGS/GPRs -
; after this copy, destPid resumes at exactly the same point. Caller
; must still overwrite destPid's CTX_RAX afterward (via
; ProcessSetReturnValue) since fork() returns 0 in the child, not
; whatever the parent's RAX happened to hold at trap time.
; ------------------------------------------------------------
m12_Process_CopyContext:
    push rcx
    push rdx
    mov eax, ecx
    AREA rsi, rax

    mov eax, edx
    AREA rdi, rax

    cld
    mov rcx, CTX_SIZE / 8
    rep movsq
    pop rdx
    pop rcx
    mov eax, ecx
    mov r8d, edx
    AREA r9, rax
    mov rax, [r9 + AREA_FSBASE]
    AREA r9, r8
    mov [r9 + AREA_FSBASE], rax       ; fork: the same TLS pointer
    jmp m12_Process_FpuFork           ; ecx = parent, edx = child: the same FPU/SSE state too

; ------------------------------------------------------------
; ContextAddr(pid) -> rax   ecx=pid
; Address of pid's saved context (CTX_SIZE bytes, CTX_* layout). Signals
; copy the interrupted context into a handler frame on the user's signal
; stack and back (Process/ProcessSignal.cs) - one frame per active
; handler, so handlers nest.
; ------------------------------------------------------------
m12_Process_ContextAddr:
    mov eax, ecx
    AREA rcx, rax
    mov rax, rcx
    ret

; ------------------------------------------------------------
; SetContextForSignal(pid, rip, rsp, sigArg)  ecx=pid rdx=rip (whole: a LAL handler
; in mmapped code - step 4.10) r8=rsp (whole: a LAL handler's frame is on the
; program's own stack, anywhere - step 4.8) r9d=sigArg
; Signals: narrowly overwrites ONLY CTX_RIP/CTX_RSP/CTX_RCX in a process's
; saved context - unlike SetContextEntry above (which ALSO zeroes every
; GPR, correct only for a brand-new process that has never run), this
; leaves RFLAGS and every OTHER GPR untouched. Safe specifically because
; the interrupted context is already saved in the handler frame on the
; user's signal stack (ProcessSignal.cs) before this runs - the handler function
; itself doesn't need or use the interrupted code's other registers,
; exactly like a real signal handler never does. CTX_RCX is set to the
; signal number so the redirected process's OWN arg0 register (this
; compiler's calling convention - see X64Abi.cs) holds it once
; ProcessIretq restores GPRs and jumps in - matching real POSIX's own
; `void handler(int sig)` signature.
; ------------------------------------------------------------
m12_Process_SetContextForSignal:
    mov eax, ecx
    AREA rdi, rax
    mov [rdi + CTX_RIP], rdx
    mov [rdi + CTX_RSP], r8
    mov eax, r9d
    mov [rdi + CTX_RCX], rax
    ret

; ============================================================
; User-mode tests: sys_spawn + multi-slot mailbox
; ============================================================
; SetFsBase(pid, base)  ecx=pid rdx=base: pid's FS base, loaded at its next
; ProcessIretq (arch_prctl ARCH_SET_FS). GetFsBase(pid) -> rax.
m12_Process_SetFsBase:
    mov eax, ecx
    AREA r8, rax
    mov [r8 + AREA_FSBASE], rdx
    ret

m12_Process_GetFsBase:
    mov eax, ecx
    AREA r8, rax
    mov rax, [r8 + AREA_FSBASE]
    ret

; LoadFsBase(pid)  ecx=pid: write pid's FS base into the MSR now (arch_prctl:
; the LAL syscall returns with iretq straight from its stub).
global m12_Process_LoadFsBase
m12_Process_LoadFsBase:
    mov eax, ecx
    AREA r8, rax
    mov rax, [r8 + AREA_FSBASE]
    mov rdx, rax
    shr rdx, 32
    mov ecx, 0xC0000100
    wrmsr
    ret
