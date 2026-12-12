; ============================================================
; M12 OS - longmode.asm
; After boot.asm (the kernel entry, already in 64-bit mode - the Magnos EFI
; loader enters it in long mode): CS reloaded with the kernel's code segment,
; then here: zero the data segment registers, set up the 64-bit stack,
; and call kernel_main.
; ============================================================

bits 64

section .bss
alignb 16
stack64_bottom:
    resb 65536          ; 64KB 64-bit stack
stack64_top:

section .text
global long_mode_start
extern kernel_main

long_mode_start:
    ; In Long Mode, data segment registers are almost irrelevant,
    ; but we zero them out just to be safe
    mov ax, 0
    mov ss, ax
    mov ds, ax
    mov es, ax
    mov fs, ax
    mov gs, ax

    mov rsp, stack64_top   ; Set up the real 64-bit stack

    call kernel_main        ; Enter the C# world (currently manual NASM)

    ; If kernel_main returns (it shouldn't), halt the system
.hang:
    cli
    hlt
    jmp .hang