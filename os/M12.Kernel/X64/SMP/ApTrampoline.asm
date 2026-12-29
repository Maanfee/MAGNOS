; ============================================================
; M12 OS - ApTrampoline.asm
; An AP's first instructions (docs/EN/SmpPlan.md stage 3). The blob between
; ap_tramp_start and ap_tramp_end is copied to AP_TRAMP_BASE (below 1 MB)
; by m12_ap_trampoline_install; the SIPI starts the AP in real mode at
; CS:IP = (AP_TRAMP_BASE >> 4):0. Straight from real mode to long mode:
; CR4 (PAE) / CR3 / EFER (LME, NXE) as the BSP has them, then CR0 with PE
; and PG together, and a far jump through the blob's own GDT into 64-bit
; code. There: its own entry of the start table, found by its x2APIC ID
; (CPUID, read in real mode) - its CPU index and the stack the BSP gave it,
; never the BSP's or another AP's; no entry (a CPU nobody is starting, a
; probe) = park at once, before touching a stack. Then the kernel's GDT and
; IDT and ApEntry.Run(cpu). An AP that answers late uses its own entry, so
; it cannot disturb the next AP's start (ApEntry then finds it Failed and
; parks it). The fields (abi/PerCpu.inc TRAMP_*) sit at fixed offsets.
; ============================================================
%include "PerCpu.inc"

extern m12_ApEntry_Run
extern gdt64_pointer
extern idt_pointer

global m12_ap_trampoline_install

section .text

bits 16
ap_tramp_start:
    cli
    cld
    mov ax, cs
    mov ds, ax                          ; data: offsets in the page
    xor eax, eax
    cpuid                               ; eax = the highest leaf
    cmp eax, 0x0B
    jb .leaf1
    mov eax, 0x0B
    xor ecx, ecx
    cpuid
    mov esi, edx                        ; the x2APIC ID (32 bits)
    jmp .have_id
.leaf1:
    mov eax, 1
    cpuid
    shr ebx, 24
    mov esi, ebx                        ; the initial APIC ID (8 bits)
.have_id:
    o32 lgdt [TRAMP_GDTR]
    mov eax, [TRAMP_CR4]
    and eax, ~(1 << 17)                 ; never PCIDE here: not settable outside long mode
    or eax, 1 << 5                      ; PAE
    mov cr4, eax
    mov eax, [TRAMP_CR3]                ; 32 bits: the install refused a PML4 above 4 GB
    mov cr3, eax
    mov ecx, 0xC0000080
    rdmsr
    or eax, (1 << 8) | (1 << 11)        ; LME, NXE (boot.asm sets both)
    wrmsr
    mov eax, [TRAMP_CR0]
    or eax, (1 << 31) | 1               ; PG + PE at once: long mode (compatibility)
    mov cr0, eax
    jmp dword 0x08:(AP_TRAMP_BASE + (ap_long - ap_tramp_start))
bits 64
ap_long:
    mov ax, 0x10
    mov ds, ax
    mov es, ax
    mov ss, ax
    xor eax, eax
    mov fs, ax
    mov gs, ax
    ; this CPU's entry (esi = its APIC ID): rdx -> {id, index, stack}
    mov ecx, [AP_TRAMP_BASE + TRAMP_COUNT]
    mov rdx, AP_TRAMP_BASE + TRAMP_TABLE
.find:
    test ecx, ecx
    jz .park64                          ; nobody is starting this CPU
    cmp [rdx], esi
    je .found
    add rdx, TRAMP_ENTRY_SIZE
    dec ecx
    jmp .find
.found:
    mov rax, [rdx + 8]
    test rax, rax
    jz .park64
    mov rsp, rax
    mov rax, [AP_TRAMP_BASE + TRAMP_KGDT]
    lgdt [rax]                          ; the kernel's GDT (no TSS load: stage 5)
    push 0x08
    lea rax, [rel .kernel_cs]           ; rip-relative: right in the copy too
    push rax
    retfq
.kernel_cs:
    mov ax, 0x10
    mov ds, ax
    mov es, ax
    mov ss, ax
    mov rax, [AP_TRAMP_BASE + TRAMP_IDT]
    lidt [rax]
    movsxd rcx, dword [rdx + 4]         ; its index
    mov rax, [AP_TRAMP_BASE + TRAMP_ENTRY]
    and rsp, -16
    call rax
.park64:
    cli
    hlt
    jmp .park64

    times TRAMP_CR3 - ($ - ap_tramp_start) db 0
    dq 0                                ; TRAMP_CR3   (install: the BSP's)
    dq 0                                ; TRAMP_CR4
    dq 0                                ; TRAMP_CR0
    dq gdt64_pointer                    ; TRAMP_KGDT
    dq idt_pointer                      ; TRAMP_IDT
    dq m12_ApEntry_Run                  ; TRAMP_ENTRY
    dd 0                                ; TRAMP_COUNT (the table's entries)
    times TRAMP_GDT - ($ - ap_tramp_start) db 0
    dq 0                                                        ; null
    dq (1 << 41) | (1 << 43) | (1 << 44) | (1 << 47) | (1 << 53) ; 0x08 code, 64-bit
    dq (1 << 41) | (1 << 44) | (1 << 47)                        ; 0x10 data
    times TRAMP_GDTR - ($ - ap_tramp_start) db 0
    dw 3 * 8 - 1
    dd AP_TRAMP_BASE + TRAMP_GDT
ap_tramp_end:

; ------------------------------------------------------------
; int m12_ap_trampoline_install(): copy the blob to its page AP_TRAMP_BASE
; and fill CR3 / CR4 / CR0 with this CPU's (the BSP's kernel values).
; Returns the blob's length; -1 (nothing installed) when the APs could not
; take these values: the PML4 above 4 GB (the trampoline loads CR3 in 32-bit
; mode), or CR4.PCIDE on (M12 uses no PCID; an AP could not match it).
; ------------------------------------------------------------
m12_ap_trampoline_install:
    mov rax, cr3
    shr rax, 32
    jnz .refuse
    mov rax, cr4
    test eax, 1 << 17
    jnz .refuse
    push rsi
    push rdi
    mov rdi, AP_TRAMP_BASE
    lea rsi, [rel ap_tramp_start]
    mov rcx, ap_tramp_end - ap_tramp_start
    rep movsb
    mov rax, cr3
    mov rdx, AP_TRAMP_BASE + TRAMP_CR3
    mov [rdx], rax
    mov rax, cr4
    mov [rdx + 8], rax
    mov rax, cr0
    mov [rdx + 16], rax
    mov eax, ap_tramp_end - ap_tramp_start
    pop rdi
    pop rsi
    ret
.refuse:
    mov eax, -1
    ret

; ------------------------------------------------------------
; void m12_cpu_load_gdt_tss(rcx = this CPU's area) - stage 5, on the CPU
; itself (ApEntry): its own GDT in its area (PCPU_GDT) - the kernel's five
; segments copied from gdt64_start, so every selector means what it means
; on the BSP - plus a TSS descriptor at 0x28 for its own TSS (PCPU_TSSAREA,
; RSP0 / IST1 already written by the BSP); lgdt, ltr 0x28. Two CPUs can
; never share one TSS (ltr marks it busy), hence one each.
; ------------------------------------------------------------
global m12_cpu_load_gdt_tss
extern gdt64_start
m12_cpu_load_gdt_tss:
    push rsi
    push rdi
    mov rdx, rcx
    lea rdi, [rdx + PCPU_GDT]
    lea rsi, [rel gdt64_start]
    mov ecx, 5 * 8
    rep movsb
    lea rax, [rdx + PCPU_TSSAREA]       ; the TSS's base
    mov r8, 103                         ; limit
    mov r9, rax
    and r9, 0xFFFFFF
    shl r9, 16
    or r8, r9                           ; base 23:0
    mov r9, 0x89
    shl r9, 40
    or r8, r9                           ; present, available 64-bit TSS
    mov r9, rax
    shr r9, 24
    and r9, 0xFF
    shl r9, 56
    or r8, r9                           ; base 31:24
    mov [rdx + PCPU_GDT + 0x28], r8
    mov r9, rax
    shr r9, 32
    mov [rdx + PCPU_GDT + 0x30], r9     ; base 63:32
    mov word [rdx + PCPU_GDTR], 7 * 8 - 1
    lea rax, [rdx + PCPU_GDT]
    mov [rdx + PCPU_GDTR + 2], rax
    lgdt [rdx + PCPU_GDTR]
    mov ax, 0x28
    ltr ax
    pop rdi
    pop rsi
    ret
