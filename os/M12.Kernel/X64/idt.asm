; ============================================================
; M12 OS - idt.asm
; IDT table + initialization.
; Exception stubs live in isr.asm, IRQ stubs live in irq.asm.
; ============================================================

bits 64

%include "ProcessContext.inc"   ; SEL_KERNEL_CODE

section .bss
alignb 16
idt_start: resb 16 * 256

section .data
align 16
global idt_pointer
idt_pointer:
    dw 16*256 - 1
    dq idt_start

section .text
global idt_init

; Exception stubs (isr.asm)
extern isr_stub_0
extern isr_stub_1
extern isr_stub_2
extern isr_stub_3
extern isr_stub_4
extern isr_stub_5
extern isr_stub_6
extern isr_stub_7
extern isr_stub_8
extern isr_stub_9
extern isr_stub_10
extern isr_stub_11
extern isr_stub_12
extern isr_stub_13
extern isr_stub_14
extern isr_stub_15
extern isr_stub_16
extern isr_stub_17
extern isr_stub_18
extern isr_stub_19
extern isr_stub_20
extern isr_stub_21
extern isr_stub_22
extern isr_stub_23
extern isr_stub_24
extern isr_stub_25
extern isr_stub_26
extern isr_stub_27
extern isr_stub_28
extern isr_stub_29
extern isr_stub_30
extern isr_stub_31
extern default_isr_stub

; IRQ stubs (irq.asm)
extern spurious_isr_stub
extern local_timer_stub
extern reschedule_ipi_stub
extern tlb_shootdown_stub
extern irq_stub_table
extern msi_stub_table
extern msi_sync_stub

; Syscall stub (syscall.asm)
extern syscall_stub
extern syscall_stub_wide

; ------------------------------------------------------------
; idt_init
; ------------------------------------------------------------
idt_init:
    push rbx
    push rcx

    ; 1) default handler for all 256 vectors
    xor rcx, rcx
.fill_loop:
    mov rax, rcx
    lea rbx, [rel default_isr_stub]
    call set_idt_entry
    inc rcx
    cmp rcx, 256
    jl .fill_loop

    ; 2) exception vectors 0-31 -> individual stubs
    mov rax, 0
    lea rbx, [rel isr_stub_0]
    call set_idt_entry
    mov rax, 1
    lea rbx, [rel isr_stub_1]
    call set_idt_entry
    mov rax, 2
    lea rbx, [rel isr_stub_2]
    call set_idt_entry
    mov rax, 3
    lea rbx, [rel isr_stub_3]
    call set_idt_entry
    mov rax, 4
    lea rbx, [rel isr_stub_4]
    call set_idt_entry
    mov rax, 5
    lea rbx, [rel isr_stub_5]
    call set_idt_entry
    mov rax, 6
    lea rbx, [rel isr_stub_6]
    call set_idt_entry
    mov rax, 7
    lea rbx, [rel isr_stub_7]
    call set_idt_entry
    mov rax, 8
    lea rbx, [rel isr_stub_8]
    call set_idt_entry
    mov rax, 9
    lea rbx, [rel isr_stub_9]
    call set_idt_entry
    mov rax, 10
    lea rbx, [rel isr_stub_10]
    call set_idt_entry
    mov rax, 11
    lea rbx, [rel isr_stub_11]
    call set_idt_entry
    mov rax, 12
    lea rbx, [rel isr_stub_12]
    call set_idt_entry
    mov rax, 13
    lea rbx, [rel isr_stub_13]
    call set_idt_entry
    mov rax, 14
    lea rbx, [rel isr_stub_14]
    call set_idt_entry
    mov rax, 15
    lea rbx, [rel isr_stub_15]
    call set_idt_entry
    mov rax, 16
    lea rbx, [rel isr_stub_16]
    call set_idt_entry
    mov rax, 17
    lea rbx, [rel isr_stub_17]
    call set_idt_entry
    mov rax, 18
    lea rbx, [rel isr_stub_18]
    call set_idt_entry
    mov rax, 19
    lea rbx, [rel isr_stub_19]
    call set_idt_entry
    mov rax, 20
    lea rbx, [rel isr_stub_20]
    call set_idt_entry
    mov rax, 21
    lea rbx, [rel isr_stub_21]
    call set_idt_entry
    mov rax, 22
    lea rbx, [rel isr_stub_22]
    call set_idt_entry
    mov rax, 23
    lea rbx, [rel isr_stub_23]
    call set_idt_entry
    mov rax, 24
    lea rbx, [rel isr_stub_24]
    call set_idt_entry
    mov rax, 25
    lea rbx, [rel isr_stub_25]
    call set_idt_entry
    mov rax, 26
    lea rbx, [rel isr_stub_26]
    call set_idt_entry
    mov rax, 27
    lea rbx, [rel isr_stub_27]
    call set_idt_entry
    mov rax, 28
    lea rbx, [rel isr_stub_28]
    call set_idt_entry
    mov rax, 29
    lea rbx, [rel isr_stub_29]
    call set_idt_entry
    mov rax, 30
    lea rbx, [rel isr_stub_30]
    call set_idt_entry
    mov rax, 31
    lea rbx, [rel isr_stub_31]
    call set_idt_entry

    ; 3+4) IRQ lines 0-23 -> 0x20-0x37 (irq_stub_table, InterruptController)
    xor ecx, ecx
.irq_loop:
    lea rax, [rel irq_stub_table]
    mov rbx, [rax + rcx * 8]
    lea rax, [rcx + 0x20]
    call set_idt_entry
    inc rcx
    cmp rcx, 24
    jl .irq_loop

    ; message-signaled interrupts: 64 vectors, 0x40-0x7F (msi_stub_table, MSI.cs)
    xor ecx, ecx
.msi_loop:
    lea rax, [rel msi_stub_table]
    mov rbx, [rax + rcx * 8]
    lea rax, [rcx + 0x40]
    call set_idt_entry
    inc rcx
    cmp rcx, 64
    jl .msi_loop

    ; MSI sync IPI 0x38 (MSI.cs)
    mov rax, 0x38
    lea rbx, [rel msi_sync_stub]
    call set_idt_entry

    ; TLB shootdown IPI 0xFB (Memory/SMP/TLBShootdown.cs)
    mov rax, 0xFB
    lea rbx, [rel tlb_shootdown_stub]
    call set_idt_entry

    ; reschedule IPI 0xFD (SMP.cs)
    mov rax, 0xFD
    lea rbx, [rel reschedule_ipi_stub]
    call set_idt_entry

    ; local APIC timer (TSC deadline) 0xFC
    mov rax, 0xFC
    lea rbx, [rel local_timer_stub]
    call set_idt_entry

    ; local APIC spurious vector 0xFF: no EOI
    mov rax, 0xFF
    lea rbx, [rel spurious_isr_stub]
    call set_idt_entry

    ; 5) System Call -> 0x80 (DPL=3 so user mode can call it)
    mov rax, 0x80
    lea rbx, [rel syscall_stub]
    call set_idt_entry

    ; Patch type byte of vector 0x80 to 0xEE (Interrupt Gate, DPL=3)
    ; Each IDT entry is 16 bytes. Type byte is at offset +5.
    lea rdi, [rel idt_start]
    add rdi, 0x80 * 16 + 5
    mov byte [rdi], 0xEE

    ; 0x81: the native calls with 64-bit arguments (NATIVE_WIDE, syscall.asm), DPL 3 too
    mov rax, 0x81
    lea rbx, [rel syscall_stub_wide]
    call set_idt_entry
    lea rdi, [rel idt_start]
    add rdi, 0x81 * 16 + 5
    mov byte [rdi], 0xEE

    ; #DF (vector 8) runs on IST1 (gdt.asm df_stack): a kernel stack that
    ; overflowed into its guard page cannot take the fault itself. IST
    ; index is byte +4 of the entry.
    lea rdi, [rel idt_start]
    add rdi, 8 * 16 + 4
    mov byte [rdi], 1

    lidt [rel idt_pointer]

    pop rcx
    pop rbx
    ret

; ------------------------------------------------------------
set_idt_entry:
    push rdi
    push rax
    push rbx

    mov rdi, idt_start
    imul rax, rax, 16
    add rdi, rax

    mov [rdi], bx
    mov word [rdi+2], SEL_KERNEL_CODE
    mov byte [rdi+4], 0
    mov byte [rdi+5], 0x8E
    shr rbx, 16
    mov [rdi+6], bx
    shr rbx, 16
    mov [rdi+8], ebx
    mov dword [rdi+12], 0

    pop rbx
    pop rax
    pop rdi
    ret
