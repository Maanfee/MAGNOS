; ============================================================
; (userland GC, split from user_sys.asm): the per-binary runtime pieces
; the garbage collector library (lib/M12.GC/X64) needs every
; carrying binary to supply itself: the heap (m12_heap_base, _cursor, _end,
; _zeroed, m12_gc_bitmap_base), what to do when it is full (m12_rt_heap_more),
; m12_rt_stack_top and m12_rt_gc_extra_roots. The kernel's runtime.asm
; satisfies the same contract (lib/M12.GC/README.md).
;
; WHY THIS IS ITS OWN FILE (not part of user_sys.asm): user_sys.asm's object
; is linked directly into every user ELF; this one sits in libuser_all.a
; alongside every AOT-generated gen_user_*.o, so ld only pulls it into a
; program whose entry point transitively reaches m12_rt_alloc/m12_rt_free
; (i.e. some method in that program's own call graph uses `new`/`new T[]`).
;
; The heap (docs/EN/GC.md): not a .bss array any more but a region of the mmap
; window, USER_GC_HEAP_BASE (MemoryLayout.inc). The first allocation maps
; HEAP_FIRST bytes of it and touches them (as the old .bss heap was: a
; program pays its first heap up front, the frame-count checks of the tests
; see no change), with the allocation bitmap below it at USER_GC_BITMAP_BASE.
; When a request does not fit:
;   1. collect (the collector is on in every program - no Gc.Init /
;      RegisterStaticRoots needed: m12_rt_gc_extra_roots below finds the
;      roots itself), and if less than half of the heap came back free, grow
;      it as well - the heap stays about twice the live data;
;   2. grow: map the next piece right after the heap (SYS_GC_MAP, the only
;      way into the GC range; what is mapped there already stays), as big as
;      the heap already is (or the request),
;      up to USER_GC_HEAP_MAX; the bitmap grows with it. Pages past the first
;      piece are zero pages until written (VMA.cs);
;   3. nothing: null (the caller's NullReference / OOM path).
; The heap is in the high window (64-bit plan step 4.7, MemoryLayout.inc): a
; reference is a whole qword - every scan below reads 8 bytes (at 4-byte
; steps, a reference may sit in a 4-aligned slot).
;============================================================

%include "SyscallABI.inc"
%include "MemoryLayout.inc"
%include "GcABI.inc"
%include "ThreadABI.inc"

%ifndef HEAP_SIZE_BYTES
%define HEAP_SIZE_BYTES 1048576
%endif
HEAP_FIRST equ HEAP_SIZE_BYTES  ; the first piece: 1MB (room for the object model's
                        ; boxes, delegates, exceptions and ToString strings). The
                        ; VFS server's is 8MB (build.sh: -DHEAP_SIZE_BYTES,
                        ; libuser_vfs.a): its fd rows, open file descriptions,
                        ; inodes and pipes grow on demand (FD_LIMIT, OFD_LIMIT ...).
PAGE      equ 4096

; where the heap is (64-bit plan step 4.7): the high window, for every
; program - init, the servers and the drivers too since step 5 (they had a low
; one: -DGC_HEAP_LOW, libuser_low.a).
%define GC_BITMAP_AT USER_GC_BITMAP_BASE
%define GC_HEAP_AT USER_GC_HEAP_BASE

section .gcdata write progbits alloc noexec align=8   ; not scanned for roots (gc_core.asm)
align 8
m12_heap_base:      dq 0        ; USER_GC_HEAP_BASE once the first piece is mapped
m12_heap_cursor:    dq 0        ; bump pointer
m12_heap_end:       dq 0        ; end of the mapped heap
m12_gc_bitmap_base: dq GC_BITMAP_AT
m12_bitmap_end:     dq GC_BITMAP_AT   ; end of the mapped bitmap
; fresh pages read zero: the allocator does not touch them again
m12_heap_zeroed:    dd 1
global m12_heap_base
global m12_heap_cursor
global m12_heap_end
global m12_gc_bitmap_base
global m12_heap_zeroed

extern m12_rt_collect
extern m12_gc_mark_object
extern m12_gc_find_block
extern m12_gc_scan_stack
extern m12_thread_list              ; user_sys.asm
extern m12_tls_start                ; the linker script's: the [ThreadStatic] fields
extern m12_tls_end
extern m12_gc_last_free
extern m12_gc_worklist
extern m12_gc_worklist_end
extern m12_sys_sbrk
; the linker script's (build.sh make_ld): the program's .data + .bss
extern _user_data_start
extern _user_end

section .text

; The end of the running thread's stack, for the collector's scan of it.
; ThreadRuntime.SyncSlot(object) (CorlibMonitor.cs) -> rax: where the block of
; a heap object keeps the reference to its lock (GC_HDR_SYNC), 0: not a heap
; object. No lock: a live object's header does not move, and the headers
; before it do not matter (m12_gc_find_block looks back from the object).
global m12_rt_sync_slot
m12_rt_sync_slot:
    mov rax, rcx
    call m12_gc_find_block
    test rax, rax
    jz .r
    add rax, GC_HDR_SYNC
.r:
    ret

; ThreadRuntime.SyncBase() -> rax: what a GC_HDR_SYNC offset is from (GcABI 3)
global m12_rt_sync_base
m12_rt_sync_base:
    mov rax, [rel m12_heap_base]
    ret

; ThreadRuntime.AddressOf / ObjectAt: a reference is its object's address
global m12_rt_identity
m12_rt_identity:
    mov rax, rcx
    ret

global m12_rt_stack_top
m12_rt_stack_top:
    mov rax, [fs:TCB_STACK_TOP]
    ret

; The program's own roots, scanned conservatively (the qword at every 4 bytes
; is "maybe a pointer", like the stack): its .data and .bss - every static
; field, of any class it links - except the collector's worklist (stale
; entries of an earlier cycle; its own heap pointers are before
; _user_data_start: .gcdata), and its sbrk heap [USER_HEAP_BASE, break)
; - Heap.Alloc memory may hold a reference too. Then its other threads, which
; are stopped (m12_rt_gc_stop_world): each one's stack, registers, TCB and
; copy of the [ThreadStatic] fields. Called by m12_gc_mark; keeps every
; register but rax.
global m12_rt_gc_extra_roots
m12_rt_gc_extra_roots:
    push rbx
    push rcx
    push rdx
    push rsi
    push rdi
    ; this thread's own registers are on its stack; what its TCB holds of an
    ; earlier stop would keep dead objects alive
    mov rbx, [fs:TCB_SELF]
    lea rdi, [rbx + TCB_REGS]
    mov ecx, TCB_REG_COUNT
    xor eax, eax
    cld
    rep stosq
    lea rsi, [rel _user_data_start]
    lea rbx, [rel _user_end]
    lea rdi, [rel m12_gc_worklist]
    lea rdx, [rel m12_gc_worklist_end]
.data_loop:
    cmp rsi, rbx
    jae .sbrk
    cmp rsi, rdi
    jb .data_slot
    cmp rsi, rdx
    jae .data_slot
    mov rsi, rdx                        ; past the worklist
    jmp .data_loop
.data_slot:
    lea rax, [rsi + 8]
    cmp rax, rbx
    ja .sbrk                            ; (a last 4 bytes: no whole reference)
    mov rax, [rsi]
    call m12_gc_mark_object
    add rsi, 4
    jmp .data_loop
.sbrk:
    xor ecx, ecx
    call m12_sys_sbrk                   ; rax = the break (delta 0), all 64 bits
    test rax, rax
    js .done                            ; -1: no break to scan
    mov rsi, USER_HEAP_BASE             ; (in the high window)
    cmp rax, rsi
    jbe .done
    mov rbx, rax
.sbrk_loop:
    lea rax, [rsi + 8]
    cmp rax, rbx
    ja .done
    mov rax, [rsi]
    call m12_gc_mark_object
    add rsi, 4
    jmp .sbrk_loop
.done:
    call m12_rt_gc_thread_roots
    pop rdi
    pop rsi
    pop rdx
    pop rcx
    pop rbx
    ret

; Every thread of m12_thread_list (user_sys.asm). Uses rax, rbx, rcx, rdx,
; rsi, rdi. The main thread's TCB and [ThreadStatic] fields are in .bss, which
; was scanned; the running thread's stack is m12_gc_mark's to scan.
m12_rt_gc_thread_roots:
    push rbp
    push r12
    push r13
    mov r12, [rel m12_thread_list]
.thread:
    test r12, r12
    jz .end
    cmp dword [r12 + TCB_TID], 0
    je .next                            ; ended, or not started: it runs no code
    mov rax, [r12 + TCB_THREAD]
    call m12_gc_mark_object
    mov rax, [r12 + TCB_EX_CURRENT]
    call m12_gc_mark_object
    ; its [ThreadStatic] fields
    mov rdx, [r12 + TCB_TLS_DELTA]
    test rdx, rdx
    jz .tls_done
    lea rsi, [rel m12_tls_start]
    lea rdi, [rel m12_tls_end]
    add rsi, rdx
    add rdi, rdx
.tls:
    lea rax, [rsi + 8]
    cmp rax, rdi
    ja .tls_done
    mov rax, [rsi]
    call m12_gc_mark_object
    add rsi, 4
    jmp .tls
.tls_done:
    cmp r12, [fs:TCB_SELF]
    je .next
    xor r13d, r13d
.reg:
    mov rax, [r12 + TCB_REGS + r13*8]
    call m12_gc_mark_object
    inc r13d
    cmp r13d, TCB_REG_COUNT
    jb .reg
    mov rsi, [r12 + TCB_RSP]
    mov rbx, [r12 + TCB_STACK_TOP]
    mov rbp, [r12 + TCB_RBP]
    and rsi, -4
    cmp rsi, [r12 + TCB_STACK_LOW]
    jb .next                            ; not its stack: nothing to read there
    call m12_gc_scan_stack
.next:
    mov r12, [r12 + TCB_NEXT]
    jmp .thread
.end:
    pop r13
    pop r12
    pop rbp
    ret

; Map [rcx, rcx + edx) of the GC range read/write (SYS_GC_MAP, the address
; whole through int 0x81: the heap is above 128 GB; a part mapped already
; stays as it is). eax = 0, or -1 when it could not. Keeps every other register.
m12_rt_map_fixed:
    push rbx
    push rcx
    push rdx
    mov eax, SYS_GC_MAP
    movsxd rdx, edx
    int 0x81
    pop rdx
    pop rcx
    cmp rax, rcx
    pop rbx
    jne .no
    xor eax, eax
    ret
.no:
    mov eax, -1
    ret

; The first piece of the heap and its bitmap, both touched (one write per
; page: real frames now, like the .bss heap before). eax = 0 / -1.
m12_heap_init:
    push rcx
    push rdx
    push rdi
    mov rcx, GC_BITMAP_AT
    mov edx, ((HEAP_FIRST / 64) + PAGE - 1) & -PAGE
    call m12_rt_map_fixed
    test eax, eax
    jnz .fail
    mov rcx, GC_HEAP_AT
    mov edx, HEAP_FIRST
    call m12_rt_map_fixed
    test eax, eax
    jnz .fail
    mov rdi, GC_BITMAP_AT
.touch_bitmap:
    mov qword [rdi], 0
    add rdi, PAGE
    mov rax, GC_BITMAP_AT + (((HEAP_FIRST / 64) + PAGE - 1) & -PAGE)
    cmp rdi, rax
    jb .touch_bitmap
    mov [rel m12_bitmap_end], rdi
    mov rdi, GC_HEAP_AT
.touch_heap:
    mov qword [rdi], 0
    add rdi, PAGE
    mov rax, GC_HEAP_AT + HEAP_FIRST
    cmp rdi, rax
    jb .touch_heap
    mov [rel m12_heap_end], rdi
    mov rdi, GC_HEAP_AT
    mov [rel m12_heap_cursor], rdi
    mov [rel m12_heap_base], rdi
    xor eax, eax
    jmp .out
.fail:
    mov eax, -1
.out:
    pop rdi
    pop rdx
    pop rcx
    ret

; Grow the heap for a request of ebx bytes: by as much as the heap already
; is, at least the request (+ header), within USER_GC_HEAP_MAX; the bitmap
; first, so a heap byte never lacks its bit. eax = 0 / -1 (nothing changed
; but maybe some bitmap pages - harmless, they are reused next time).
m12_heap_grow:
    push rcx
    push rdx
    push rsi
    push rdi
    push r8
    mov rsi, [rel m12_heap_end]
    mov rdi, rsi
    sub rdi, [rel m12_heap_base]        ; rdi = the heap's size = the step
    lea rdx, [rbx + GC_HDR_SIZE + PAGE - 1]
    and rdx, -PAGE                      ; rdx = what the request needs
    cmp rdi, rdx
    jae .have_step
    mov rdi, rdx
.have_step:
    mov rax, GC_HEAP_AT + USER_GC_HEAP_MAX
    sub rax, rsi                        ; room left
    cmp rdi, rax
    jbe .fits
    cmp rdx, rax
    ja .fail                            ; not even the request fits
    mov rdi, rax
.fits:
    test rdi, rdi
    jz .fail
    ; the bitmap: 1 bit per 8 bytes of [heap_base, heap_end + step)
    lea rax, [rsi + rdi]
    sub rax, [rel m12_heap_base]
    shr rax, 6
    add rax, PAGE - 1
    and rax, -PAGE
    add rax, [rel m12_gc_bitmap_base]
    mov r8, rax                         ; r8 = the bitmap end wanted
    mov rcx, [rel m12_bitmap_end]
    cmp r8, rcx
    jbe .bitmap_ok
    mov rdx, r8
    sub rdx, rcx
    call m12_rt_map_fixed
    test eax, eax
    jnz .fail
    mov [rel m12_bitmap_end], r8
.bitmap_ok:
    mov rcx, rsi
    mov rdx, rdi
    call m12_rt_map_fixed
    test eax, eax
    jnz .fail
    add rsi, rdi
    mov [rel m12_heap_end], rsi
    xor eax, eax
    jmp .out
.fail:
    mov eax, -1
.out:
    pop r8
    pop rdi
    pop rsi
    pop rdx
    pop rcx
    ret

; m12_rt_heap_more - a request does not fit (m12_rt_alloc, lib/M12.GC/X64/
; gc_alloc.asm; ecx = calls before this one for the request, rbx = its size):
; the policy at the top of this file. eax = 1 try again, 0 no memory.
; The heap's lock is held (m12_rt_alloc): no other thread is in here.
global m12_rt_heap_more
m12_rt_heap_more:
    cmp qword [rel m12_heap_base], 0
    je .init                            ; the program's first allocation
    cmp ecx, 1
    je .grow
    ja .no
    call m12_rt_collect
    ; less than half the heap free after a collection: grow now, or every
    ; later allocation would collect again for a few bytes
    mov rax, [rel m12_heap_end]
    sub rax, [rel m12_heap_base]
    shr rax, 1
    cmp [rel m12_gc_last_free], rax
    jae .again
    call m12_heap_grow                  ; (not possible: the retry may still fit)
.again:
    mov eax, 1
    ret
.init:
    call m12_heap_init
    jmp .result
.grow:
    call m12_heap_grow
.result:                                ; 0 = done -> 1, -1 = failed -> 0
    inc eax
    ret
.no:
    xor eax, eax
    ret
