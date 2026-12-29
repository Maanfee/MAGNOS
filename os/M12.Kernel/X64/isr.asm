; ============================================================
; M12 OS - isr.asm
; CPU Exception stubs (vectors 0-31) + common handler + Page Fault recovery.
; ============================================================

bits 64

section .data
align 16

; Panic message templates (filled at runtime)
exc_msg_template:
    db "EXCEPTION 0x"
exc_msg_hex:
    db "?? RIP=0x"
exc_rip_hex:
    db "00000000", 0

; no terminator: continues into pf_msg_template (see page_fault_panic)
pf_wp_template:
    db "WRITE-PROTECT VIOLATION (CR0.WP, ring-0 write to a read-only page) "
pf_msg_template:
    db "PAGE FAULT CR2=0x"
pf_msg_hex:
    db "0000000000000000", " RIP=0x"
pf_rip_hex:
    db "00000000", " CALLER=0x"
pf_caller_hex:
    db "00000000", " BT="
pf_bt_hex:
    db "00000000 00000000 00000000", 0
; (old terminator follows, now unused)
pf_old_end:
    db "00000000", 0

kso_msg_template:
    db "KERNEL STACK OVERFLOW (guard page hit) CR2=0x"
kso_msg_hex:
    db "00000000", 0

; Kernel-stack window: abi/KernelConstants.inc (KernelStacks.cs reads the same).
%include "KernelConstants.inc"
%define KSTACK_WINDOW_END (KSTACK_WINDOW_BASE + KSTACK_WINDOW_SIZE)

; SMP: an exception in the kernel with GS.base 0 (the user's) - a missing swapgs
gsbad_msg: db "M12 PANIC: kernel entered with user GS - vec "
gsbad_vec: db "00 RIP "
gsbad_rip: db "00000000 CPU MSR", 0

section .text

; Public stubs needed by idt.asm
global isr_stub_0
global isr_stub_1
global isr_stub_2
global isr_stub_3
global isr_stub_4
global isr_stub_5
global isr_stub_6
global isr_stub_7
global isr_stub_8
global isr_stub_9
global isr_stub_10
global isr_stub_11
global isr_stub_12
global isr_stub_13
global isr_stub_14
global isr_stub_15
global isr_stub_16
global isr_stub_17
global isr_stub_18
global isr_stub_19
global isr_stub_20
global isr_stub_21
global isr_stub_22
global isr_stub_23
global isr_stub_24
global isr_stub_25
global isr_stub_26
global isr_stub_27
global isr_stub_28
global isr_stub_29
global isr_stub_30
global isr_stub_31
global default_isr_stub

extern m12_rt_panic
extern m12_Paging_HandleFault
extern m12_wp_probe_insn
extern m12_wp_probe_fixup
extern m12_uaccess_begin
extern m12_uaccess_end
extern m12_uaccess_fixup
extern m12_Process_ExitCurrent
extern m12_Bkl_Enter
extern m12_Bkl_Exit
extern m12_Process_DiagNmi

; ============================================================
; Exception stubs
; WITH error code from CPU: 8, 10, 11, 12, 13, 14, 17
; ============================================================

; SMP (stage 6): swapgs when the exception came from ring 3 (GS.base = this
; CPU's area in the kernel) - CS is at [rsp + 8] without an error code,
; [rsp + 16] with one; back in page_fault_return before the iretq.
%macro ISR_NOERR 1
isr_stub_%1:
    test byte [rsp + 8], 3
    jz %%kernel
    swapgs
%%kernel:
    push qword 0
    push qword %1
    jmp isr_common
%endmacro

%macro ISR_ERR 1
isr_stub_%1:
    test byte [rsp + 16], 3
    jz %%kernel
    swapgs
%%kernel:
    push qword %1
    jmp isr_common
%endmacro

ISR_NOERR 0
ISR_NOERR 1
ISR_NOERR 2
ISR_NOERR 3
ISR_NOERR 4
ISR_NOERR 5
ISR_NOERR 6
ISR_NOERR 7
ISR_ERR   8
ISR_NOERR 9
ISR_ERR   10
ISR_ERR   11
ISR_ERR   12
ISR_ERR   13
ISR_ERR   14
ISR_NOERR 15
ISR_NOERR 16
ISR_ERR   17
ISR_NOERR 18
ISR_NOERR 19
ISR_NOERR 20
ISR_NOERR 21
ISR_NOERR 22
ISR_NOERR 23
ISR_NOERR 24
ISR_NOERR 25
ISR_NOERR 26
ISR_NOERR 27
ISR_NOERR 28
ISR_NOERR 29
ISR_NOERR 30
ISR_NOERR 31

; ------------------------------------------------------------
; isr_common — generic exceptions panic; vector 14 may recover
; Stack on entry (before our pushes):
;   [rsp]=vector, [rsp+8]=error, [rsp+16]=RIP, ...
; ------------------------------------------------------------
isr_common:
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
    ; vector 2 (NMI - QEMU monitor `nmi`): the state dump (Process/
    ; ProcessDiag.cs) - no lock (any CPU may hold it), then straight back
    cmp qword [rsp + 80], 2
    je nmi_dump
    ; SMP: GS.base must be this CPU's area here - 0 means a path reached the
    ; kernel with the user GS (a missing swapgs): say where, instead of
    ; faulting again on the first per-CPU access (a triple fault)
    mov ecx, 0xC0000101
    rdmsr
    or eax, edx
    jnz .gs_ok
    mov eax, [rsp + 96]
    lea rdi, [rel gsbad_rip]
    mov ecx, 8
.gs_rip:
    rol eax, 4
    mov ebx, eax
    and ebx, 0x0F
    add bl, '0'
    cmp bl, '9'
    jbe .gs_d
    add bl, 7
.gs_d:
    mov [rdi], bl
    inc rdi
    loop .gs_rip
    mov eax, [rsp + 80]
    mov ebx, eax
    shr ebx, 4
    and ebx, 0x0F
    add bl, '0'
    cmp bl, '9'
    jbe .gs_v1
    add bl, 7
.gs_v1:
    mov [rel gsbad_vec], bl
    and eax, 0x0F
    add al, '0'
    cmp al, '9'
    jbe .gs_v2
    add al, 7
.gs_v2:
    mov [rel gsbad_vec + 1], al
    lea rsi, [rel gsbad_msg]
    call m12_rt_panic
.gs_ok:
    ; the big kernel lock (Core/SMP/Bkl.cs): a fault inside the kernel
    ; (ring 0, a user-memory access) re-enters without waiting
    call m12_Bkl_Enter

    ; Layout after 10 register pushes (rax..r11):
    ;   [rsp+0 .. +72] = r11..rax
    ;   [rsp+80]       = vector
    ;   [rsp+88]       = error code
    ;   [rsp+96]       = RIP
    ;   [rsp+104]      = CS
    ; Privilege change also pushes RSP/SS below, but vector stays at +80.

    mov rax, [rsp + 80]          ; vector

    cmp rax, 14
    je page_fault_entry

    ; A fault on any OTHER vector (divide error, invalid opcode, GP
    ; fault, ...) used to panic unconditionally here, even when it came
    ; from a ring-3 process - one bad instruction in ANY user program
    ; (a single `div` by zero, a stray `ud2`) could halt the whole OS.
    ; Mirror the page-fault path below: a ring-3 fault kills only that
    ; process; a ring-0 fault is still a real kernel bug and must still
    ; panic hard.
    mov rbx, rax                  ; save vector (rax is clobbered below)
    movzx ecx, word [rsp + 104]   ; CS
    and ecx, 3
    cmp ecx, 3
    je user_exception_kill

    ; A ring-0 fault (typically the #DF a stack overflow escalates to, on
    ; its IST1 stack) whose CR2 is inside the kernel-stack window: say so.
    call kstack_guard_check

    ; ---- generic EXCEPTION 0xNN (ring 0 only - real kernel bug) ----
    mov rax, rbx
    and al, 0x0F
    cmp al, 10
    jl .lo_digit
    add al, 'A' - 10
    jmp .lo_done
.lo_digit:
    add al, '0'
.lo_done:
    mov [rel exc_msg_hex + 1], al
    mov rax, rbx
    shr al, 4
    and al, 0x0F
    cmp al, 10
    jl .hi_digit
    add al, 'A' - 10
    jmp .hi_done
.hi_digit:
    add al, '0'
.hi_done:
    mov [rel exc_msg_hex], al

    ; RIP at [rsp+96] after 10 pushes + vector/error
    mov eax, [rsp + 96]
    lea rdi, [rel exc_rip_hex]
    mov ecx, 8
.exc_rip_loop:
    rol eax, 4
    mov ebx, eax
    and ebx, 0x0F
    cmp bl, 10
    jl .exc_rip_digit
    add bl, 'A' - 10
    jmp .exc_rip_store
.exc_rip_digit:
    add bl, '0'
.exc_rip_store:
    mov [rdi], bl
    inc rdi
    loop .exc_rip_loop

    lea rsi, [rel exc_msg_template]
    call m12_rt_panic

; ------------------------------------------------------------
; Ring-3 fault on a non-page-fault vector: kill only that process.
; Never returns (Process.ExitCurrent() switches to another process);
; the hlt loop below is an unreachable safety net, same as the page
; fault kill path.
; ------------------------------------------------------------
user_exception_kill:
    extern m12_Process_OnUserException
    extern m12_Process_UserFaultRedirect
    ; Hardware faults -> exceptions (Process/ProcessFault.cs): a process
    ; with an active try frame resumes at its runtime's fault routine.
    mov ecx, ebx                  ; arg1 = vector
    xor edx, edx                  ; arg2 = fault address (none)
    mov r8d, [rsp + 96]           ; arg3 = RIP
    call m12_Process_UserFaultRedirect
    test eax, eax
    jnz user_fault_resume
    mov rbx, [rsp + 80]           ; vector again (the call clobbered rbx)
    mov ecx, ebx                  ; arg1 = vector
    mov edx, [rsp + 96]           ; arg2 = RIP of the faulting instruction
    call m12_Process_OnUserException
.user_exc_halt:
    hlt
    jmp .user_exc_halt

; ------------------------------------------------------------
; Page Fault — try Paging.HandleFault(cr2, errorCode)
; Returns 0 = handled → iretq; nonzero = panic with CR2
; ------------------------------------------------------------
; %1 = the whole fault address (64-bit plan step 4.2; the handlers take a long).
; Cut to an int, its low 32 bits could name a page the process has:
; "resolved already, try again", and the process would fault for ever. An address
; the page-table walkers cannot name (AddressSpace.WalkLimit) is refused in
; Paging.HandleFault before any walk. Uses rax.
%macro FAULT_ADDRESS 1
    mov rax, cr2
    mov %1, rax
%endmacro
page_fault_entry:
    FAULT_ADDRESS rcx            ; arg1 = CR2
    mov edx, [rsp + 88]          ; arg2 = error code
    ; arg3 = 1 if a ring-0 fault inside the user-access routines (x64.asm,
    ; [m12_uaccess_begin, m12_uaccess_end)): their faults are expected.
    xor r8d, r8d
    movzx eax, word [rsp + 104]
    and eax, 3
    jnz .pf_args_done
    mov rax, [rsp + 96]
    lea rbx, [rel m12_uaccess_begin]
    cmp rax, rbx
    jb .pf_args_done
    lea rbx, [rel m12_uaccess_end]
    cmp rax, rbx
    jae .pf_args_done
    mov r8d, 1
.pf_args_done:

    call m12_Paging_HandleFault
    cmp eax, 2
    je page_fault_user_kill
    test eax, eax
    jz page_fault_return
    ; 3: a user-access fault that cannot be resolved (not present, read-
    ; only, ...): resume at the routines' fixup, which returns -1 (EFAULT).
    cmp eax, 3
    jne .pf_not_uaccess
    lea rbx, [rel m12_uaccess_fixup]
    mov [rsp + 96], rbx
    jmp page_fault_return
.pf_not_uaccess:

    ; A fatal ring-0 fault - unless it is the one recoverable kernel store,
    ; Syscall WpProbeWrite (x64.asm, SYS_WP_TEST): resume at its fixup, which
    ; returns 1 = "faulted". Ring 0 only (CS RPL 0).
    movzx ecx, word [rsp + 104]
    and ecx, 3
    jnz page_fault_panic
    lea rbx, [rel m12_wp_probe_insn]
    cmp [rsp + 96], rbx
    jne page_fault_panic
    lea rbx, [rel m12_wp_probe_fixup]
    mov [rsp + 96], rbx

page_fault_return:
    ; handled — restore and return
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
    add rsp, 16                  ; drop vector + error code
    test byte [rsp + 8], 3       ; back to ring 3: the user GS again
    jz .pf_ret_kernel
    swapgs
.pf_ret_kernel:
    iretq

nmi_dump:
    mov rcx, [rsp + 96]          ; where it was: RIP, RBP, CS
    mov rdx, rbp
    mov r8, [rsp + 104]
    call m12_Process_DiagNmi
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
    add rsp, 16
    test byte [rsp + 8], 3
    jz .nmi_kernel
    swapgs
.nmi_kernel:
    iretq

page_fault_user_kill:
    extern m12_Process_OnUserFault
    mov ecx, 14                   ; arg1 = vector
    FAULT_ADDRESS rdx             ; arg2 = fault address
    mov r8d, [rsp + 96]           ; arg3 = RIP
    call m12_Process_UserFaultRedirect
    test eax, eax
    jnz user_fault_resume
    FAULT_ADDRESS rcx
    mov edx, [rsp + 96]           ; CHANGED: RIP of the faulting instruction (see layout above)
    call m12_Process_OnUserFault
.user_kill_halt:
    hlt
    jmp .user_kill_halt

; Resume a faulting ring-3 process at its fault routine (eax = its
; address): rcx = vector, rdx = fault address (CR2 for a #PF, else 0).
user_fault_resume:
    mov eax, eax
    mov [rsp + 96], rax           ; iretq lands in the routine
    mov rcx, [rsp + 80]
    mov [rsp + 56], rcx           ; saved rcx = vector
    xor edx, edx
    cmp ecx, 14
    jne .no_cr2
    mov rdx, cr2
.no_cr2:
    mov [rsp + 48], rdx           ; saved rdx = fault address
    jmp page_fault_return

page_fault_panic:
    call kstack_guard_check
    mov rax, cr2
    lea rdi, [rel pf_msg_hex]
    mov ecx, 16
.pf_hex_loop:
    rol rax, 4
    mov ebx, eax
    and ebx, 0x0F
    cmp bl, 10
    jl .pf_digit
    add bl, 'A' - 10
    jmp .pf_store
.pf_digit:
    add bl, '0'
.pf_store:
    mov [rdi], bl
    inc rdi
    loop .pf_hex_loop
    ; ... and the faulting kernel RIP (same frame slot page_fault_user_kill
    ; reads), so a ring-0 fault names the instruction, not just the address
    mov eax, [rsp + 96]
    lea rdi, [rel pf_rip_hex]
    mov ecx, 8
.pf_rip_loop:
    rol eax, 4
    mov ebx, eax
    and ebx, 0x0F
    cmp bl, 10
    jl .pf_rip_digit
    add bl, 'A' - 10
    jmp .pf_rip_store
.pf_rip_digit:
    add bl, '0'
.pf_rip_store:
    mov [rdi], bl
    inc rdi
    loop .pf_rip_loop
    ; ... and the return address on top of the interrupted stack (saved
    ; RSP at [rsp + 120]): names the caller when RIP is in a leaf
    ; routine
    mov rax, [rsp + 120]
    mov eax, [rax]
    lea rdi, [rel pf_caller_hex]
    mov ecx, 8
.pf_caller_loop:
    rol eax, 4
    mov ebx, eax
    and ebx, 0x0F
    cmp bl, 10
    jl .pf_caller_digit
    add bl, 'A' - 10
    jmp .pf_caller_store
.pf_caller_digit:
    add bl, '0'
.pf_caller_store:
    mov [rdi], bl
    inc rdi
    loop .pf_caller_loop
    ; ... and up to 3 more return addresses from the rbp chain (compiled
    ; code keeps rbp frames: [rbp] = caller's rbp, [rbp+8] = return
    ; address). Followed only while rbp stays inside the kernel-stack
    ; window, so a garbage rbp cannot fault again here.
    mov rdx, rbp
    lea rdi, [rel pf_bt_hex]
    mov r8d, 3
.pf_bt_frame:
    cmp rdx, KSTACK_WINDOW_BASE
    jb .pf_bt_done
    cmp rdx, KSTACK_WINDOW_END - 16
    jae .pf_bt_done
    mov eax, [rdx + 8]
    mov ecx, 8
.pf_bt_loop:
    rol eax, 4
    mov ebx, eax
    and ebx, 0x0F
    cmp bl, 10
    jl .pf_bt_digit
    add bl, 'A' - 10
    jmp .pf_bt_store
.pf_bt_digit:
    add bl, '0'
.pf_bt_store:
    mov [rdi], bl
    inc rdi
    loop .pf_bt_loop
    inc rdi                      ; skip the separating space
    mov rdx, [rdx]
    dec r8d
    jnz .pf_bt_frame
.pf_bt_done:
    lea rsi, [rel pf_msg_template]
    ; error code P=1 W=1 U=0: ring 0 wrote a present page it may not
    ; write - only possible with CR0.WP=1 (kernel memory is mapped
    ; writable), so this is a kernel write that bypassed UserCopy into a
    ; read-only / copy-on-write user page. Same message, named prefix
    ; (pf_wp_template runs straight into pf_msg_template).
    mov eax, [rsp + 88]
    and eax, 7
    cmp eax, 3
    jne .pf_panic
    lea rsi, [rel pf_wp_template]
.pf_panic:
    call m12_rt_panic

; ------------------------------------------------------------
; kstack_guard_check - called on a ring-0 panic path: if CR2 lies in the
; kernel-stack window (only guard pages there are ever unmapped), panic
; with KERNEL STACK OVERFLOW; otherwise return and let the caller print
; its generic message. Never returns in the overflow case.
; ------------------------------------------------------------
kstack_guard_check:
    mov rax, cr2
    cmp rax, KSTACK_WINDOW_BASE
    jb .not_guard
    cmp rax, KSTACK_WINDOW_END
    jae .not_guard
    lea rdi, [rel kso_msg_hex]
    mov ecx, 8
.kso_hex_loop:
    rol eax, 4
    mov ebx, eax
    and ebx, 0x0F
    cmp bl, 10
    jl .kso_digit
    add bl, 'A' - 10
    jmp .kso_store
.kso_digit:
    add bl, '0'
.kso_store:
    mov [rdi], bl
    inc rdi
    loop .kso_hex_loop
    lea rsi, [rel kso_msg_template]
    call m12_rt_panic
.not_guard:
    ret

; ------------------------------------------------------------
; Default handler for unhandled vectors: InterruptController.OnStray
; counts it (the APICs need no acknowledgement for it: a masked or spurious
; source; the 8259s are masked for good and never used)
; ------------------------------------------------------------
extern m12_InterruptController_OnStray
default_isr_stub:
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
    call m12_InterruptController_OnStray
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
    iretq