;============================================================
; M12 Kernel Main - 64-bit entry
;============================================================
bits 64
 
section .text
global kernel_main
extern m12_Kernel_Init
 
kernel_main:
    call m12_Kernel_Init
 
    ; halt the CPU and loop indefinitely
.hang:
    hlt
    jmp .hang
