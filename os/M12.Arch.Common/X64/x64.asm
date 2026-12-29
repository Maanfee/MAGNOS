; ============================================================
; M12 OS - x64.asm
; The kernel's CPU routines that must stay assembly: accesses whose page fault
; is recovered at a known address (isr.asm's exception table) and the call into
; the firmware. The instructions are X64.cs: the compiler puts the
; instruction at the call (compiler/M12.AOT/Arch/X64/CodeGen/X64Intrinsics.cs).
; Calling convention: arg1=ecx, arg2=edx, return=eax
; ============================================================

bits 64

section .text

; ------------------------------------------------------------
; WpProbeWrite(addr, value) -> eax: 0 = the byte was written, 1 = the
; write faulted. Input: ecx = address (zero-extended), dl = byte.
; One ring-0 byte store whose fault is RECOVERABLE: isr.asm's page-fault
; path checks the faulting RIP against m12_wp_probe_insn and, on a match,
; resumes at m12_wp_probe_fixup instead of panicking (a one-entry
; exception table). Only for SYS_WP_TEST: it proves CR0.WP really stops
; ring 0 at a read-only page. Every other kernel write fault stays fatal.
; ------------------------------------------------------------
global m12_x64_wp_probe_write
global m12_wp_probe_insn
global m12_wp_probe_fixup
m12_x64_wp_probe_write:
    mov eax, ecx
m12_wp_probe_insn:
    mov byte [rax], dl
    xor eax, eax
    ret
m12_wp_probe_fixup:
    mov eax, 1
    ret

; ============================================================
; User-memory access (UserCopy's primitives) - the ONLY instructions that
; dereference a user address on a process's behalf.
;
; Why here and not "validate, then a plain load/store": the page tables can
; change between a validation and the access that trusts it (TOCTOU - an
; unmap, a COW split, on SMP another CPU). These routines need no prior
; validation of the mapping: UserCopy only checks that the range lies in
; one of the process's user windows (pure arithmetic - those windows hold
; no kernel mappings, see UserAccess.UserWindowEnd), and every access
; below is covered by an exception table:
;   a page fault with RIP in [m12_uaccess_begin, m12_uaccess_end) on a
;   user-window address is handled by Paging.HandleFault (inUaccess=1):
;     - write to a still copy-on-write page -> private copy made, the
;       instruction is retried (rep movsb resumes with rsi/rdi/rcx intact);
;     - anything else (not present, read-only, gone) -> isr.asm resumes at
;       m12_uaccess_fixup, which returns -1 (EFAULT).
;   A fault on the KERNEL operand (cr2 outside the user windows) is a
;   kernel bug and still panics.
; All three share one prologue (push rsi; push rdi) so the one fixup can
; unwind any of them.
; Compiler CC: rcx, rdx, r8 = args 1..3; result in eax.
; ============================================================
global m12_x64_uaccess_copy
global m12_x64_uaccess_strncpy
global m12_x64_uaccess_strnlen
global m12_uaccess_begin
global m12_uaccess_end
global m12_uaccess_fixup

; UaccessCopy(long dst, long src, int len) -> 0, or -1 if a user page
; faulted (dst may hold a prefix of the bytes).
m12_x64_uaccess_copy:
    push rsi
    push rdi
    mov rdi, rcx
    mov rsi, rdx
    mov ecx, r8d
    cld
m12_uaccess_begin:
    rep movsb
    xor eax, eax
    pop rdi
    pop rsi
    ret

; UaccessStrncpy(long dst, long src, int max) - copy a NUL-terminated
; string, at most max bytes including the NUL. -> length (NUL found, dst
; terminated), -2 (no NUL in max bytes; dst[max-1] = 0), -1 (fault).
; max >= 1.
m12_x64_uaccess_strncpy:
    push rsi
    push rdi
    mov rdi, rcx
    mov rsi, rdx
    mov ecx, r8d
    xor edx, edx
.sc_loop:
    cmp edx, ecx
    jae .sc_long
    movzx eax, byte [rsi + rdx]
    mov [rdi + rdx], al
    test al, al
    jz .sc_done
    inc edx
    jmp .sc_loop
.sc_done:
    mov eax, edx
    pop rdi
    pop rsi
    ret
.sc_long:
    mov byte [rdi + rcx - 1], 0
    mov eax, -2
    pop rdi
    pop rsi
    ret

; UaccessStrnlen(long src, int max) -> length before the NUL, -2 (no NUL
; in max bytes), -1 (fault).
m12_x64_uaccess_strnlen:
    push rsi
    push rdi
    mov rsi, rcx
    mov ecx, edx
    xor edx, edx
.sl_loop:
    cmp edx, ecx
    jae .sl_long
    movzx eax, byte [rsi + rdx]
    test al, al
    jz .sl_done
    inc edx
    jmp .sl_loop
.sl_done:
    mov eax, edx
    pop rdi
    pop rsi
    ret
.sl_long:
    mov eax, -2
    pop rdi
    pop rsi
    ret
m12_uaccess_end:

; Fault fixup for every routine above (isr.asm sets the saved RIP here):
; same stack as at the faulting instruction - undo the shared prologue.
m12_uaccess_fixup:
    mov eax, -1
    pop rdi
    pop rsi
    ret

; ---------------------------------------------------------------------------
; EFI runtime GetTime (X64/EfiRuntime.cs): rcx = the
; function (EFI_RUNTIME_SERVICES.GetTime, physical = virtual: the identity map,
; SetVirtualAddressMap never called). Called once at boot, before interrupts
; and the APs. The firmware's calling convention (Microsoft x64): arguments
; rcx, rdx; rsp 16-aligned with 32 bytes of shadow space at the call; rax,
; rcx, rdx, r8 - r11, xmm0 - xmm5 not preserved - saved here, with every
; other general register, so no caller's assumption can break. Out:
; m12_efi_time (EFI_TIME, 16 bytes), m12_efi_caps (EFI_TIME_CAPABILITIES,
; 12); rax = EFI_STATUS (0 success).
; ---------------------------------------------------------------------------
section .bss
alignb 16
global m12_efi_time
m12_efi_time: resb 16
global m12_efi_caps
m12_efi_caps: resb 16

section .text
global m12_efi_get_time
m12_efi_get_time:
    push rbp
    mov rbp, rsp
    push rbx
    push rsi
    push rdi
    push r8
    push r9
    push r10
    push r11
    push r12
    push r13
    push r14
    push r15
    sub rsp, 96
    movdqu [rsp], xmm0
    movdqu [rsp + 16], xmm1
    movdqu [rsp + 32], xmm2
    movdqu [rsp + 48], xmm3
    movdqu [rsp + 64], xmm4
    movdqu [rsp + 80], xmm5
    mov rbx, rsp                ; the saved xmm area (rbx is kept by the callee)
    and rsp, -16
    sub rsp, 32                 ; shadow space
    mov rax, rcx
    lea rcx, [rel m12_efi_time]
    lea rdx, [rel m12_efi_caps]
    cld
    call rax
    mov rsp, rbx
    movdqu xmm0, [rsp]
    movdqu xmm1, [rsp + 16]
    movdqu xmm2, [rsp + 32]
    movdqu xmm3, [rsp + 48]
    movdqu xmm4, [rsp + 64]
    movdqu xmm5, [rsp + 80]
    add rsp, 96
    pop r15
    pop r14
    pop r13
    pop r12
    pop r11
    pop r10
    pop r9
    pop r8
    pop rdi
    pop rsi
    pop rbx
    pop rbp
    ret

global m12_efi_time_buf
m12_efi_time_buf:
    lea rax, [rel m12_efi_time]
    ret
