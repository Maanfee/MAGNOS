; ============================================================
; M12 OS - irq.asm
; Hardware IRQ lines (InterruptController.cs): line L arrives as vector
; 0x20 + L. Every line has one shape (line 0, the ISA PIT's, is never
; enabled: the tick is the local APIC's TSC-deadline timer, local_timer_stub)
; - irq_stub_L calls InterruptController.OnLine(L). Every line is masked and
; given to nobody (devices interrupt by message, MSI.cs): one that
; fires anyway is a stray - counted, masked again, the EOI sent.
; ============================================================

bits 64

section .text

global local_timer_stub
global reschedule_ipi_stub
global tlb_shootdown_stub
global spurious_isr_stub
global irq_stub_table
global msi_stub_table
global msi_sync_stub

extern m12_InterruptController_OnLine
extern m12_MSI_OnMsi
extern m12_MSI_OnSync
extern m12_Timer_OnLocalTimer
extern m12_Timer_TickEntry
extern m12_Bkl_Enter
extern m12_Bkl_Exit

; SMP (stage 6): GS.base is this CPU's area in the kernel - swapgs when the
; interrupt came from ring 3 (CS RPL 3), and back before the iretq to it.
; [rsp + 8] = CS at the stub's first instruction and right before iretq.
%macro KENTRY 0
    test byte [rsp + 8], 3
    jz %%kernel
    swapgs
%%kernel:
%endmacro
%macro KEXIT 0
    test byte [rsp + 8], 3
    jz %%kernel
    swapgs
%%kernel:
%endmacro
extern m12_SMP_OnRescheduleIpi
extern m12_TLBShootdown_OnIpi
extern m12_Process_SaveFullContext

%macro IRQ_STUB 1
irq_stub_%1:
    KENTRY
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

    call m12_Bkl_Enter                ; the big kernel lock: a device line's work is kernel work
    mov ecx, %1
    call m12_InterruptController_OnLine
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
    KEXIT
    iretq
%endmacro

%assign i 0
%rep 24
IRQ_STUB i
%assign i i+1
%endrep

; ------------------------------------------------------------
; Vectors 0x40-0x7F (InterruptVectors.MsiBase, MsiCount): message-signaled
; interrupts - MSI.OnMsi(i) notifies the owner and sends the EOI.
; ------------------------------------------------------------
%macro MSI_STUB 1
msi_stub_%1:
    KENTRY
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

    call m12_Bkl_Enter
    mov ecx, %1
    call m12_MSI_OnMsi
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
    KEXIT
    iretq
%endmacro

%assign i 0
%rep 64
MSI_STUB i
%assign i i+1
%endrep

; ------------------------------------------------------------
; Vector 0xFC (InterruptVectors.LocalTimer): the local APIC timer in
; TSC-deadline mode (X64/SMP/Timer.cs), the only tick: EOI and the next
; deadline first (before a preemptive switch that never comes back), then (from ring 3) the user context, then
; the tick, which may switch away for good.
; ------------------------------------------------------------
local_timer_stub:
    KENTRY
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
    call m12_Timer_OnLocalTimer
    mov eax, [rsp + 88]
    and eax, 3
    cmp eax, 3
    jne .no_save
    mov rcx, [rsp + 80]           ; RIP (whole: step 4.5)
    mov rdx, [rsp + 104]          ; RSP (whole: a thread stack above 4 GB)
    mov r8d, [rsp + 96]           ; RFLAGS
    mov r9, rsp
    call m12_Process_SaveFullContext
.no_save:
    call m12_Timer_TickEntry      ; the lock and the tick; may never return (a preemptive switch)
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
    KEXIT
    iretq

; ------------------------------------------------------------
; Vector 0xFD (InterruptVectors.Reschedule): an IPI from another CPU - work
; was posted (SMP.cs; stage 6: a thread to run). Counted and acknowledged;
; the CPU's idle loop looks for the work once the hlt returns.
; ------------------------------------------------------------
reschedule_ipi_stub:
    KENTRY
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
    ; from ring 3: the process's context saved (the kick may switch it away
    ; or park this CPU); ecx = 1 from ring 3, 0 from the idle loop
    xor eax, eax
    test byte [rsp + 88], 3
    jz .from_kernel
    mov rcx, [rsp + 80]           ; RIP (whole: step 4.5)
    mov rdx, [rsp + 104]          ; RSP (whole: a thread stack above 4 GB)
    mov r8d, [rsp + 96]           ; RFLAGS
    mov r9, rsp
    call m12_Process_SaveFullContext
    mov eax, 1
.from_kernel:
    mov ecx, eax
    call m12_SMP_OnRescheduleIpi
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
    KEXIT
    iretq

; ------------------------------------------------------------
; Vector 0xFB (InterruptVectors.TlbShootdown): invalidate as the shared
; request says, acknowledge (Memory/SMP/TLBShootdown.cs).
; ------------------------------------------------------------
tlb_shootdown_stub:
    KENTRY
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
    call m12_TLBShootdown_OnIpi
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
    KEXIT
    iretq

; ------------------------------------------------------------
; Vector 0x38 (InterruptVectors.MsiSync): MSI.cs asked whether this CPU has any
; older message left. It has the lowest priority class of them all, so it is
; only taken once none is pending or in service here. Never the big kernel lock.
; ------------------------------------------------------------
msi_sync_stub:
    KENTRY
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
    call m12_MSI_OnSync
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
    KEXIT
    iretq

; ------------------------------------------------------------
; Vector 0xFF: the local APIC's spurious interrupt - never acknowledged
; (SDM: a spurious vector gets no EOI).
; ------------------------------------------------------------
spurious_isr_stub:
    iretq

section .data
align 8
; irq_stub_table[L] = irq_stub_L, L = 0..23 (idt.asm installs them at 0x20 + L)
%macro IRQ_ENTRY 1
    dq irq_stub_%1
%endmacro
irq_stub_table:
%assign i 0
%rep 24
IRQ_ENTRY i
%assign i i+1
%endrep

; msi_stub_table[i] = msi_stub_i, i = 0..63 (idt.asm installs them at 0x40 + i)
%macro MSI_ENTRY 1
    dq msi_stub_%1
%endmacro
msi_stub_table:
%assign i 0
%rep 64
MSI_ENTRY i
%assign i i+1
%endrep
