; ============================================================
; M12 OS - boot.asm
; The kernel's entry point (_start, the ELF entry), entered in 64-bit long
; mode by the Magnos EFI loader (\EFI\BOOT\BOOTX64.EFI, os/M12.EfiLoader)
; after ExitBootServices. UEFI only since 2026-12-10 (1.2.0): no BIOS boot,
; no GRUB, no 32-bit entry - the loader leaves the firmware's long mode as it
; is and jumps here with
;   eax = 0x36D76289 (the Multiboot2 magic: the boot information's format),
;   rbx = the boot information (Multiboot2 tags, below 2 GiB - the kernel
;         keeps its address in a 32-bit signed int; 4 GiB until the
;         2026-12-10 review),
;   interrupts off, the firmware's page tables (identity), GDT and IDT.
; Here: the kernel's own GDT, a null IDT (an exception before Kernel.Init
; loads the real one resets the machine instead of running firmware code
; that is no longer there), the kernel's own identity map (the firmware's
; tables are in boot-services memory, free from now on), CR4/EFER/CR0 in the
; state the kernel expects, then long_mode_start (longmode.asm: segments,
; the 64-bit stack, kernel_main).
; ============================================================

bits 64

; Page Tables for identity-mapping physical memory: IDENTITY_MAP_PDPT_ENTRIES
; PD tables, one per PDPT entry, 512 2 MB pages each - IDENTITY_MAP_PDPT_ENTRIES
; GB of identity map (256 KB of .bss; the loader zeroes the segment). The count
; is IDENTITY_MAP_PDPT_ENTRIES from the ABI contract (abi/KernelConstants.inc),
; the same definition Paging.IdentityMapPdptEntries (C#) is generated from.
%include "KernelConstants.inc"

section .bss
alignb 4096
pml4_table:      resb 4096
pdpt_table:       resb 4096
pd_tables:        resb 4096 * IDENTITY_MAP_PDPT_ENTRIES

; ------------------------------------------------------------
section .text
global _start
extern long_mode_start

_start:
    cli
    cld
    mov [rel multiboot_info_ptr], ebx   ; the boot information (below 2 GiB)
    cmp eax, 0x36D76289
    jne .no_multiboot
    mov rax, rbx
    shr rax, 31
    jnz .no_multiboot                   ; 2 GiB or above: not a Magnos loader's

    ; 5-level paging cannot be left in long mode (the loader refuses to
    ; start the kernel with it on - checked again here)
    mov rax, cr4
    test eax, 1 << 12                   ; LA57
    jnz .la57

    lgdt [rel gdt64.pointer]
    lidt [rel null_idt]

    call setup_page_tables

    ; CR4 = PAE only (as a fresh long-mode entry: the kernel turns on what it
    ; uses itself - Process.FpuBoot OSFXSR/OSXMMEXCPT, ...). Clearing PGE
    ; flushes every TLB entry, global ones too; PCIDE, SMEP, SMAP, CET... the
    ; firmware may have set go off.
    mov eax, 1 << 5
    mov cr4, rax
    lea rax, [rel pml4_table]
    mov cr3, rax

    ; EFER: LME/LMA stay; NXE (bit 11) on - setting the NX bit (63) on any
    ; PTE while NXE=0 is reserved and faults (#GP). See Paging.cs's
    ; NoExecute flag, the only place that bit ever gets set.
    mov ecx, 0xC0000080
    rdmsr
    or eax, 1 << 11
    wrmsr

    ; CR0: WP (bit 16) - ring 0 obeys the Writable bit too, so a kernel write
    ; to a read-only page (a copy-on-write user page, a PROT_READ mapping,
    ; user code) faults instead of silently going through. Kernel writes into
    ; user memory go through UserCopy (which resolves COW and checks Writable
    ; first); anything else is a kernel bug and panics with "WRITE-PROTECT
    ; VIOLATION" (isr.asm). Kernel.Init checks the bit is still set
    ; (X64.ReadCR0). CD/NW (30/29) off: caches on.
    mov rax, cr0
    or eax, 1 << 16
    and eax, ~((1 << 30) | (1 << 29))
    mov cr0, rax

    ; the kernel's code segment (gdt64, selector 8): a far return reloads CS
    push 8
    lea rax, [rel long_mode_start]
    push rax
    retfq

.no_multiboot:
    mov al, "0"
    jmp error
.la57:
    mov al, "3"
    jmp error

; ------------------------------------------------------------
; Identity map: PML4[0] -> PDPT; PDPT[i] -> pd_tables + i*4096 (i <
; IDENTITY_MAP_PDPT_ENTRIES); PD entry j of table i maps (i*512 + j) * 2 MB
; (present + writable + user + huge).
; ------------------------------------------------------------
setup_page_tables:
    lea rdi, [rel pml4_table]
    lea rax, [rel pdpt_table]
    or rax, 0b111                       ; present + writable + user
    mov [rdi], rax

    lea rdi, [rel pdpt_table]
    lea rax, [rel pd_tables]
    or rax, 0b111
    mov ecx, IDENTITY_MAP_PDPT_ENTRIES
.pdpt:
    mov [rdi], rax
    add rdi, 8
    add rax, 4096
    dec ecx
    jnz .pdpt

    lea rdi, [rel pd_tables]
    mov eax, 0b10000111                 ; present + writable + user + huge (2 MB)
    mov ecx, 512 * IDENTITY_MAP_PDPT_ENTRIES
.pd:
    mov [rdi], rax
    add rdi, 8
    add rax, 0x200000
    dec ecx
    jnz .pd
    ret

; ------------------------------------------------------------
; The entry failed: "ERR: <code>" on COM1 (0x3F8), then halt (0: not the
; Magnos loader's handover - the magic or the boot information's address;
; 3: 5-level paging on). There is no screen to write to this early: the
; framebuffer is drawn only by DRV/FB.ELF, much later.
; ------------------------------------------------------------
error:
    mov bl, al
    mov dx, 0x3F8
    mov al, "E"
    out dx, al
    mov al, "R"
    out dx, al
    out dx, al
    mov al, ":"
    out dx, al
    mov al, " "
    out dx, al
    mov al, bl
    out dx, al
    mov al, 13
    out dx, al
    mov al, 10
    out dx, al
.halt:
    cli
    hlt
    jmp .halt

section .rodata
align 8
gdt64:
    dq 0                                            ; null descriptor
.code_segment: equ $ - gdt64
    dq (1<<43) | (1<<44) | (1<<47) | (1<<53)         ; 64-bit code: executable, code/data, present, long-mode
.pointer:
    dw $ - gdt64 - 1
    dq gdt64

align 8
null_idt:
    dw 0
    dq 0

section .data
global multiboot_info_ptr
multiboot_info_ptr: dd 0
