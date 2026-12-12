; Single definition of Multiboot info pointer accessor
bits 64
section .text
global m12_Multiboot_GetInfoPtr
extern multiboot_info_ptr
m12_Multiboot_GetInfoPtr:
    xor rax, rax
    mov eax, dword [rel multiboot_info_ptr]
    ret

; The text page (2026-12-06, 1.2.0): the console's cells. There is no VGA text
; memory (since 2026-12-09; UEFI only since 2026-12-10): Core/TextPage.cs writes
; the cells here; SYS_CONSOLE CON_TEXT_PAGE gives these pages to DRV/FB.ELF,
; which draws them into the framebuffer (none: nothing draws them - the console
; on COM1). CON_TEXT_PAGES pages (2026-12-10: the grid follows the screen; one
; page while it was 80x25), the last one the header (cursor, drawing figures).
; In the kernel image (below 8 MB: reserved, never handed out).
%include "SyscallABI.inc"
section .bss
alignb 4096
global m12_text_page
m12_text_page: resb CON_TEXT_PAGES * 4096

; where m12_rt_panic (runtime.asm) writes its line: the text page (also before
; TextPage.Initialize; TextPage.AsmSetPanicText may move it)
section .data
align 8
global m12_text_base
m12_text_base: dq m12_text_page

section .text
; int TextPage.AsmTextPage(): the text page's address
global m12_text_page_base
m12_text_page_base:
    lea rax, [rel m12_text_page]
    ret

; void TextPage.AsmSetPanicText(long base)
global m12_text_page_set_panic
m12_text_page_set_panic:
    mov [rel m12_text_base], rcx
    ret
