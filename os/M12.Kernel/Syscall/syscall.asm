; ============================================================
; M12 OS - syscall.asm
; Kernel int 0x80 entry ONLY. User stubs → user_sys.asm
; ============================================================
bits 64
section .text

%include "SyscallABI.inc"
global syscall_stub
global syscall_stub_wide
extern m12_Syscall_HandleEntry
extern m12_SyscallLocal_Dispatch

; The syscall path in parts (Syscall/SyscallLocal.cs): Entry here, then by
; syscall_class[nr]: SHARED (0, the default) - Syscall.Handle under the big
; kernel lock; LOCAL (1) - SyscallLocal.Dispatch, no lock, no context save;
; TRY (2) - SyscallLocal.Dispatch first, and SHARED when it answers
; SYSCALL_NOT_LOCAL (a sub-operation or a case it leaves to the lock). Exit =
; the result in rax, iretq. One place says which call is LOCAL;
; SyscallLocal.cs states what such a call may do.
SYSCALL_LOCAL equ 1
SYSCALL_TRY equ 2
SYSCALL_NOT_LOCAL equ 0x80000000         ; SyscallLocal.NotLocal
section .rodata
syscall_class:
%assign nr 0
%rep SYS_COUNT
%if nr == SYS_SERVICE
    db SYSCALL_TRY                    ; SVC_GEN: a word read (RPCClient.Call, every call)
%else
    db 0
%endif
%assign nr nr+1
%endrep
section .text
extern m12_Process_SaveFullContext
extern m12_Bkl_Enter
extern m12_Bkl_Exit

; SMP (docs/EN/SmpPlan.md stage 6): from ring 3 swapgs first (GS.base = this
; CPU's area in the kernel) and back right before the iretq; the big kernel
; lock (Core/SMP/Bkl.cs) after the context is saved, released before the
; registers come back. A switch away inside the handler never returns here
; (ProcessIretq releases the lock and swaps GS itself).

; After 10 pushes:
; [rsp+0]=r11 ... [72]=rax [80]=RIP [88]=CS [96]=RFLAGS [104]=RSP [112]=SS
;
; One body for both doors (64-bit plan step 4.1): int 0x80 hands
; Syscall.HandleEntry its arguments as ints sign-extended to 64 bits (what the
; handlers always read), int 0x81 all 64 bits of rcx rdx rbx. Which arguments
; a call takes whole is the kernel's to say (Syscall.WideArgs); any other one
; must be an int's sign extension or the call is EFAULT, nothing done - never
; cut (it was refused here, before the kernel, in step 2). The result goes
; back as the whole rax.
%macro SYSCALL_BODY 1
    test byte [rsp + 8], 3            ; from ring 3 (DPL 3) - checked anyway
    jz %%k_in
    swapgs
%%k_in:
    push rax
    push rbx
    push rcx
    push rdx
    push rsi
    push rdi
    push r8
    push r9
    push r10
    push r11

    ; LOCAL, TRY or SHARED (syscall_class above)
    mov eax, [rsp + 72]
    cmp eax, SYS_COUNT
    jae %%shared
%if %1
    ; the LOCAL path takes ints: an argument with an upper half goes to the
    ; shared one, where Syscall.Dispatch refuses it
    movsxd rcx, dword [rsp + 56]
    cmp rcx, [rsp + 56]
    jne %%shared
    movsxd rcx, dword [rsp + 48]
    cmp rcx, [rsp + 48]
    jne %%shared
    movsxd rcx, dword [rsp + 64]
    cmp rcx, [rsp + 64]
    jne %%shared
%endif
    lea rcx, [rel syscall_class]
    cmp byte [rcx + rax], 0
    jne %%local
%%shared:

    mov rcx, [rsp + 80]                ; RIP whole (step 4.5: thread stacks above 4 GB)
    mov rdx, [rsp + 104]               ; RSP whole
    mov r8d, [rsp + 96]
    mov r9, rsp
    call m12_Process_SaveFullContext
    call m12_Bkl_Enter

    mov ecx, [rsp + 72]
%if %1
    mov rdx, [rsp + 56]               ; int 0x81: arg1..3 whole
    mov r8, [rsp + 48]
    mov r9, [rsp + 64]
%else
    movsxd rdx, dword [rsp + 56]      ; int 0x80: arg1..3 as ints
    movsxd r8, dword [rsp + 48]
    movsxd r9, dword [rsp + 64]
%endif
    call m12_Syscall_HandleEntry
    mov [rsp + 72], rax               ; the whole result
    call m12_Bkl_Exit

%%out:
    pop r11
    pop r10
    pop r9
    pop r8
    pop rdi
    pop rsi
    pop rdx
    pop rcx
    pop rbx
    pop rax
    test byte [rsp + 8], 3
    jz %%k_out
    swapgs
%%k_out:
    iretq

%%local:
    mov ecx, [rsp + 72]               ; the number
    mov edx, [rsp + 56]               ; arg1..3 as Syscall.Handle gets them
    mov r8d, [rsp + 48]
    mov r9d, [rsp + 64]
    call m12_SyscallLocal_Dispatch
    cmp eax, SYSCALL_NOT_LOCAL
    je %%shared                       ; TRY: left to the shared path (the stack is as it was)
    movsxd rax, eax
    mov [rsp + 72], rax
    jmp %%out
%endmacro

syscall_stub:
    SYSCALL_BODY 0

; ============================================================
; int 0x81 - NATIVE_WIDE (SyscallABI.inc): the native calls with their three
; arguments in 64 bits (rcx rdx rbx). Same frame, same path as int 0x80; the
; kernel takes whole the arguments a call is ready for (Syscall.WideArgs) and
; refuses any other one that is not an int's sign extension with EFAULT.
; ============================================================
syscall_stub_wide:
    SYSCALL_BODY 1

; ============================================================
; LAL (docs/EN/AbiTarget.md): the `syscall` instruction.
; rax = Linux x86-64 number, rdi rsi rdx r10 r8 r9 = arguments, rax =
; result or -errno; rcx / r11 are clobbered (the instruction's own).
; The CPU has put the user RIP in rcx and RFLAGS in r11 and is still on the
; user stack with IF = 0 (FMASK). This stub moves to the process's kernel
; stack (TSS RSP0) and builds exactly the frame `int 0x80` leaves - an
; iretq frame + the same 10 pushes - so SaveFullContext, blocking and the
; resume through ProcessIretq work unchanged; it returns with iretq too
; (sysret would need the user data selector right below user code in
; the GDT - ours is the other way round).
; ============================================================
%include "ProcessContext.inc"
%include "PerCpu.inc"
extern m12_Process_LalHandle
global m12_syscall_entry64
global m12_syscall_init_fast_entry

section .text

; SMP: the user RSP and this CPU's RSP0 through GS (swapgs first) - one
; syscall in flight per CPU, not one for the machine
m12_syscall_entry64:
    swapgs
    mov [gs:PCPU_SCRATCH], rsp
    mov rsp, [gs:PCPU_RSP0]           ; RSP0 = this process's kernel stack top
    push qword (SEL_USER_DATA | RPL_USER)   ; SS
    push qword [gs:PCPU_SCRATCH]      ; RSP
    push r11                          ; RFLAGS
    push qword (SEL_USER_CODE | RPL_USER)   ; CS
    push rcx                          ; RIP (after the syscall instruction)
    push rax
    push rbx
    push rcx
    push rdx
    push rsi
    push rdi
    push r8
    push r9
    push r10
    push r11
    ; [rsp+0]=r11 +8=r10 +16=r9 +24=r8 +32=rdi +40=rsi +48=rdx +56=rcx
    ; +64=rbx +72=rax +80=RIP +88=CS +96=RFLAGS +104=RSP +112=SS
    mov rcx, [rsp + 80]                ; RIP whole (step 4.5: thread stacks above 4 GB)
    mov rdx, [rsp + 104]               ; RSP whole
    mov r8d, [rsp + 96]
    mov r9, rsp
    call m12_Process_SaveFullContext
    call m12_Bkl_Enter
    ; LalHandle(nr, a1, a2, a3 | a4, a5, a6 on the stack, a4 nearest)
    mov rcx, [rsp + 72]               ; nr  (rax)
    mov rdx, [rsp + 32]               ; a1  (rdi)
    mov r8, [rsp + 40]                ; a2  (rsi)
    mov r9, [rsp + 48]                ; a3  (rdx)
    push qword [rsp + 16]             ; a6  (r9)
    push qword [rsp + 32]             ; a5  (r8:  +24, one push deeper)
    push qword [rsp + 24]             ; a4  (r10: +8, two pushes deeper)
    call m12_Process_LalHandle
    add rsp, 24
    mov [rsp + 72], rax               ; the full 64-bit result
    call m12_Bkl_Exit
    pop r11
    pop r10
    pop r9
    pop r8
    pop rdi
    pop rsi
    pop rdx
    pop rcx
    pop rbx
    pop rax
    swapgs
    iretq

; InitFastEntry(): EFER.SCE, STAR (kernel CS 0x08 -> SS 0x10 on entry),
; LSTAR = the stub above, FMASK clears IF TF DF NT AC on entry.
m12_syscall_init_fast_entry:
    mov ecx, 0xC0000080               ; EFER
    rdmsr
    or eax, 1                         ; SCE
    wrmsr
    mov ecx, 0xC0000081               ; STAR
    xor eax, eax
    mov edx, 0x00000008               ; [47:32] = kernel CS ([63:48] sysret: unused)
    wrmsr
    mov ecx, 0xC0000082               ; LSTAR
    lea rax, [rel m12_syscall_entry64]
    mov rdx, rax
    shr rdx, 32
    wrmsr
    mov ecx, 0xC0000084               ; FMASK
    mov eax, 0x44700                  ; IF | TF | DF | NT | AC
    xor edx, edx
    wrmsr
    ret
