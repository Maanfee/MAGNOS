; ============================================================
; M12 OS - memory.asm
; Physical/identity-mapped memory access (first 64GB: virt == phys - see
; Memory.MaxPhysMemSize's doc comment)
; ============================================================

bits 64

section .text

global m12_mem_read32
global m12_mem_write32
global m12_mem_invlpg
global m12_mem_zero_page
global m12_mem_read64
global m12_mem_write64

; ReadU32(addr) -> eax
; Addr now arrives as a full 64-bit physical address in rcx (the
; C# signature is `long addr` - see Memory.cs), not the 32-bit ecx this
; used before. The loaded VALUE is still a plain 32-bit int (eax) - most
; data this touches (VGA chars, ATA sector bytes, FAT32 cluster bytes,
; syscall args) is genuinely 32-bit; only the ADDRESS needed widening.
m12_mem_read32:
    mov eax, [rcx]
    ret

; WriteU32(addr, value)
m12_mem_write32:
    mov [rcx], edx
    ret

; WriteMmio16 / WriteMmio8(addr, value): a narrow store (device registers)
global m12_mem_write16
global m12_mem_write8
m12_mem_write16:
    mov [rcx], dx
    ret
m12_mem_write8:
    mov [rcx], dl
    ret

; Invlpg(addr) - addr stays a small VIRTUAL address (TLB invalidation is
; inherently virtual-address-scoped, and no virtual address in this
; kernel ever exceeds the small process/kernel layout regardless of how
; much physical RAM is identity-mapped - see docs/EN/MemoryLayout.md), so
; the C# signature stays `int`. Reading via [rcx] instead of [ecx] is
; still correct and harmless either way (this compiler always zero-
; extends an int-typed argument's upper 32 bits before a call, so both
; forms address the same location) - kept as rcx for consistency with
; the other primitives in this file.
m12_mem_invlpg:
    invlpg [rcx]
    ret

; ReadU64(addr) -> rax
; Stores/reads a full 64-bit page-table entry in ONE op - a single 64-bit
; value (bits 0-11 flags, 12-51
; physical address, 63 = NX).
m12_mem_read64:
    mov rax, [rcx]
    ret

; WriteU64(addr, value)
m12_mem_write64:
    mov [rcx], rdx
    ret

; ZeroPage(addr) - clears 4096 bytes at rcx (: full 64-bit physical
; address, was ecx before - addr can now be anywhere in the 64GB
; identity map, not just the old 1GB)
m12_mem_zero_page:
    push rdi
    push rax
    push rcx
    mov rdi, rcx
    xor eax, eax
    mov ecx, 4096 / 8
    rep stosq
    pop rcx
    pop rax
    pop rdi
    ret

; Copy one 4KB page from identity-mapped src to dst (: full 64-bit
; physical addresses - rcx/rdx already carried the full register before
; this change, no asm edit needed here, just the C# signature).
global m12_mem_copy_page
m12_mem_copy_page:
    ; rcx = src, rdx = dst
    push rsi
    push rdi
    mov rsi, rcx
    mov rdi, rdx
    mov ecx, 512
    rep movsq
    pop rdi
    pop rsi
    ret

; FillPage(addr, value): every dword of the 4KB frame at addr = value
; (Memory's free-frame poison). rcx = addr, edx = value.
global m12_mem_fill_page
m12_mem_fill_page:
    push rdi
    push rax
    push rcx
    cld
    mov rdi, rcx
    mov eax, edx
    mov ecx, 4096 / 4
    rep stosd
    pop rcx
    pop rax
    pop rdi
    ret

; CheckPage(addr, value) -> eax 1 iff every dword of the 4KB frame at addr
; is value (the poison is intact: nobody wrote to the frame while it was
; free). rcx = addr, edx = value.
global m12_mem_check_page
m12_mem_check_page:
    push rdi
    push rcx
    cld
    mov rdi, rcx
    mov eax, edx
    mov ecx, 4096 / 4
    repe scasd
    jne .cp_bad
    mov eax, 1
    pop rcx
    pop rdi
    ret
.cp_bad:
    xor eax, eax
    pop rcx
    pop rdi
    ret

; Copy(dst, src, len): len bytes from src to dst (identity-mapped kernel
; addresses, ranges do not overlap). rcx = dst, rdx = src, r8d = len.
global m12_mem_copy
m12_mem_copy:
    push rsi
    push rdi
    cld
    mov rdi, rcx
    mov rsi, rdx
    mov ecx, r8d
    rep movsb
    pop rdi
    pop rsi
    ret

; Zero(dst, len): len zero bytes at dst. rcx = dst, edx = len.
global m12_mem_zero
m12_mem_zero:
    push rdi
    push rax
    cld
    mov rdi, rcx
    xor eax, eax
    mov ecx, edx
    rep stosb
    pop rax
    pop rdi
    ret
