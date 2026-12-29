; ============================================================
; M12 OS - gdt.asm
; Global Descriptor Table + TSS for User Mode support
; ============================================================
;
; Selectors:
;   0x00  Null
;   0x08  Kernel Code  (Ring 0)
;   0x10  Kernel Data  (Ring 0)
;   0x18  User Code    (Ring 3)
;   0x20  User Data    (Ring 3)
;   0x28  TSS
; ============================================================

bits 64

; selectors: abi/ProcessContext.inc (the order of the table below must match)
%include "ProcessContext.inc"

TSS_SIZE equ 104        ; standard AMD64 TSS size (one entry, see layout below)

; ------------------------------------------------------------
; TSS structure (minimal for x64) - single core, single TSS.
; ------------------------------------------------------------
section .bss
alignb 16
global tss64
tss64:
    resb TSS_SIZE
; Layout (offsets relative to tss64):
;   +0   resd 1   reserved
;   +4   resq 1   RSP0 (kernel stack for ring 0)
;   +12  resq 1   RSP1
;   +20  resq 1   RSP2
;   +28  resq 1   reserved
;   +36  resq 1   IST1
;   +44  resq 1   IST2
;   +52  resq 1   IST3
;   +60  resq 1   IST4
;   +68  resq 1   IST5
;   +76  resq 1   IST6
;   +84  resq 1   IST7
;   +92  resq 1   reserved
;   +100 resw 1   reserved
;   +102 resw 1   IOPB offset
;   = 104 bytes total (TSS_SIZE)

; Kernel stack that will be used when entering from user mode
alignb 16
kernel_stack_bottom:
    resb 16384              ; 16 KB
kernel_stack_top:

; IST1: a separate stack for #DF (idt.asm routes vector 8 here). A kernel
; stack overflow runs into its guard page; the CPU cannot push the #PF
; frame there, escalates to #DF, and #DF needs a stack that still works -
; without one that is a triple fault (silent reset). Never used otherwise.
alignb 16
df_stack_bottom:
    resb 8192
df_stack_top:

; ------------------------------------------------------------
; GDT
; ------------------------------------------------------------
section .data
align 16

global gdt64_start
gdt64_start:
    ; 0x00 Null
    dq 0

    ; 0x08 Kernel Code (Ring 0) - 64-bit
    ; Flags: Present | Code | Executable | Long Mode | Readable
    dq (1 << 41) | (1 << 43) | (1 << 44) | (1 << 47) | (1 << 53)  ; Kernel Code + Readable

    ; 0x10 Kernel Data (Ring 0)
    ; Flags: Present | Data | Writable
    dq (1 << 41) | (1 << 44) | (1 << 47)

    ; 0x18 User Code (Ring 3) - 64-bit
    ; Flags: Present | Code | Executable | Long Mode | Readable | DPL=3
    dq (1 << 41) | (1 << 43) | (1 << 44) | (1 << 45) | (1 << 46) | (1 << 47) | (1 << 53)  ; User Code + Readable

    ; 0x20 User Data (Ring 3)
    ; Flags: Present | Data | Writable | DPL=3
    dq (1 << 41) | (1 << 44) | (1 << 45) | (1 << 46) | (1 << 47)

    ; 0x28 TSS descriptor (system segment, 16 bytes in long mode) - filled
    ; at runtime by gdt_init with tss64's own base/limit.
global tss_descriptor
tss_descriptor:
    times 16 db 0
gdt64_end:

global gdt64_pointer
gdt64_pointer:
    dw gdt64_end - gdt64_start - 1
    dq gdt64_start

; ------------------------------------------------------------
section .text

global gdt_init
global enter_user_mode

; ------------------------------------------------------------
; gdt_init
; Called once from Kernel.Init: loads the GDT, reloads segment registers
; (incl. CS via far jump), fills and loads the single TSS (RSP0 = the
; kernel boot stack), and clears CR0.EM/TS.
; ------------------------------------------------------------
gdt_init:
    push rax

    lgdt [rel gdt64_pointer]

    mov ax, SEL_KERNEL_DATA
    mov ds, ax
    mov es, ax
    mov fs, ax
    mov gs, ax
    mov ss, ax

    push SEL_KERNEL_CODE
    lea rax, [rel .reload_cs]
    push rax
    retfq
.reload_cs:

    ; Fill the TSS descriptor (0x28) with tss64's own base/limit. Byte-
    ; shuffle done as sequential 8-bit shifts + al only (never ah) - ah
    ; cannot be used in any instruction that also has a REX-prefixed
    ; operand, and [rel tss_descriptor+N] (a bare label, no index register)
    ; never needs one, so this stays simple.
    mov word [rel tss_descriptor], TSS_SIZE - 1      ; limit
    lea rax, [rel tss64]                             ; rax = tss base
    mov [rel tss_descriptor + 2], ax                 ; base 15:0
    shr rax, 16
    mov [rel tss_descriptor + 4], al                 ; base 23:16
    mov byte [rel tss_descriptor + 5], 0x89          ; type=9 (available 64-bit TSS), present
    mov byte [rel tss_descriptor + 6], 0             ; limit_high/flags
    shr rax, 8
    mov [rel tss_descriptor + 7], al                 ; base 31:24
    shr rax, 8
    mov [rel tss_descriptor + 8], eax                ; base 63:32
    mov dword [rel tss_descriptor + 12], 0           ; reserved

    ; TSS.RSP0 = kernel_stack_top
    lea rax, [rel kernel_stack_top]
    mov [rel tss64 + 4], rax

    ; TSS.IST1 = the #DF stack (see df_stack above)
    lea rax, [rel df_stack_top]
    mov [rel tss64 + 36], rax

    mov ax, SEL_TSS
    ltr ax

    ; Clear CR0.EM (bit2) and CR0.TS (bit3) to avoid EXCEPTION 0x07 (#NM)
    ; when user/kernel code runs without FPU context switches.
    mov rax, cr0
    and rax, ~0x0C
    mov cr0, rax

    pop rax
    ret

; ------------------------------------------------------------
; enter_user_mode(entry_point, user_stack)
; Compiler CC: ecx = entry_point, edx = user_stack
; Switches to Ring 3 and jumps to entry_point with user stack.
; ------------------------------------------------------------
enter_user_mode:
    ; Build an iretq frame on the *current* (kernel) stack, then iretq.
    ; Frame layout (top to bottom as seen by iretq):
    ;   RIP, CS, RFLAGS, RSP, SS

    cli                               ; disable interrupts during transition

    ; Align user stack to 16 bytes (required by SysV ABI / good practice)
    and rdx, ~0xF

    mov ax, SEL_USER_DATA | RPL_USER                  ; User Data + RPL=3
    mov ds, ax
    mov es, ax
    mov fs, ax
    mov gs, ax

    push SEL_USER_DATA | RPL_USER                     ; SS
    push rdx                          ; RSP (user stack, aligned)
    push 0x202                        ; RFLAGS (IF=1, reserved bit 1 set)
    push SEL_USER_CODE | RPL_USER                     ; CS (User Code + RPL=3)
    push rcx                          ; RIP

    iretq

; ------------------------------------------------------------
; Test strings for sys_write
; ------------------------------------------------------------
section .rodata
user_hello_msg:
    db "Hello from USER mode (Ring 3)!", 10, 0

; ------------------------------------------------------------
; user_mode_test - runs in Ring 3
; Calls sys_write with a real string, then sys_exit
; ------------------------------------------------------------
section .text
global user_mode_test
user_mode_test:
    ; sys_write (number=0, arg1 = pointer to string)
    mov eax, 0                      ; SYS_WRITE
    lea ecx, [rel user_hello_msg]   ; arg1 = string pointer
    xor edx, edx                    ; arg2 = 0
    int 0x80

    ; sys_exit (number=1)
    mov eax, 1
    xor ecx, ecx
    xor edx, edx
    int 0x80

.hang:
    jmp .hang

; ------------------------------------------------------------
; m12_GDT_EnterUserModeTest
; Prepares a temporary user stack and jumps to user_mode_test
; ------------------------------------------------------------
section .bss
alignb 16
user_stack_bottom:
    resb 8192
user_stack_top:

section .text
global m12_GDT_EnterUserModeTest
m12_GDT_EnterUserModeTest:
    lea ecx, [rel user_mode_test]     ; entry point
    lea edx, [rel user_stack_top]     ; user stack
    jmp enter_user_mode
