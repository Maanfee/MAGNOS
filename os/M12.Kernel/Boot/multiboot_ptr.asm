; Single definition of Multiboot info pointer accessor
bits 64
section .text
global m12_Multiboot_GetInfoPtr
extern multiboot_info_ptr
m12_Multiboot_GetInfoPtr:
    xor rax, rax
    mov eax, dword [rel multiboot_info_ptr]
    ret

; The text page: the console's cells. There is no VGA text
; memory (UEFI only): Core/TextPage.cs writes
; the cells here; SYS_CONSOLE CON_TEXT_PAGE gives these pages to DRV/FB.ELF,
; which draws them into the framebuffer (none: nothing draws them - the console
; on COM1). CON_TEXT_PAGES pages (the grid follows the screen; one
; page while it was 80x25), the last one the header (cursor, drawing figures).
; In the kernel image (below 8 MB: reserved, never handed out).
%include "SyscallABI.inc"
section .bss
alignb 4096
global m12_text_page
m12_text_page: resb CON_TEXT_PAGES * 4096

section .text
; int TextPage.AsmTextPage(): the text page's address
global m12_text_page_base
m12_text_page_base:
    lea rax, [rel m12_text_page]
    ret

