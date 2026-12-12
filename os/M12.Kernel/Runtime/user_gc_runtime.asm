; ============================================================
; (userland GC, split from user_sys.asm): the per-binary runtime pieces
; the compiler-generated Mark & Sweep collector (GarbageCollectorCodeGenerator.cs,
; emitted into m12_gc_<unitTag>.asm only once some method in that unit
; actually uses `new` - see anyHeapAllocation in Program.cs) needs every
; carrying binary to supply itself: m12_heap_base/m12_heap_cursor/
; m12_free_list/m12_gc_bitmap_base, m12_rt_alloc/m12_rt_free,
; m12_rt_stack_top and m12_rt_gc_extra_roots. The kernel's runtime.asm
; satisfies the same contract (see that file's doc comments on each).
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
;   2. grow: map the next piece right after the heap (SYS_MMAP_FIXED, never
;      replacing anything), as big as the heap already is (or the request),
;      up to USER_GC_HEAP_MAX; the bitmap grows with it. Pages past the first
;      piece are zero pages until written (VMA.cs);
;   3. nothing: null (the caller's NullReference / OOM path).
; Heap pointers stay below 4 GB (the generated code keeps them in 32 bits).
;============================================================

%include "SyscallABI.inc"
%include "MemoryLayout.inc"

%ifndef HEAP_SIZE_BYTES
%define HEAP_SIZE_BYTES 1048576
%endif
HEAP_FIRST equ HEAP_SIZE_BYTES  ; the first piece: 1MB (room for the object model's
                        ; boxes, delegates, exceptions and ToString strings). The
                        ; VFS server's is 8MB (build.sh: -DHEAP_SIZE_BYTES,
                        ; libuser_vfs.a): its fd rows, open file descriptions,
                        ; inodes and pipes grow on demand (FD_LIMIT, OFD_LIMIT ...).
HDR_SIZE  equ 16
HDR_USED  equ 1
PAGE      equ 4096

section .data
align 8
m12_heap_base:      dq 0        ; USER_GC_HEAP_BASE once the first piece is mapped
m12_heap_cursor:    dq 0        ; bump pointer
m12_heap_end:       dq 0        ; end of the mapped heap
m12_gc_bitmap_base: dq USER_GC_BITMAP_BASE
m12_bitmap_end:     dq USER_GC_BITMAP_BASE   ; end of the mapped bitmap
m12_free_list:      dq 0
global m12_heap_base
global m12_heap_cursor
global m12_heap_end
global m12_gc_bitmap_base
global m12_free_list

m12_gc_sweep_in_progress: dd 0
global m12_gc_sweep_in_progress

; 1 once the heap exists: the collector needs no registration here
; (m12_rt_gc_extra_roots), so the first allocation turns it on
m12_gc_ready: dd 0
global m12_gc_ready

extern m12_gc_collect
extern m12_gc_mark_object
extern m12_gc_last_free
extern m12_gc_worklist
extern m12_gc_worklist_end
extern m12_sys_sbrk
; the linker script's (build.sh make_ld): the program's .data + .bss
extern _user_data_start
extern _user_end

section .text

; (userland GC): conservative stack scanning's top-of-stack source for a
; ring-3 process. Unlike the kernel (which reads tss64 directly - see
; runtime.asm's m12_rt_stack_top), a user process has no access to that
; kernel structure at all, so it asks the kernel instead (SYS_GET_STACK_TOP -
; see Process.GetUserStackTop()). One extra syscall per m12_gc_mark call is
; an acceptable cost for a collector already conservative/stop-the-world.
extern m12_sys_get_stack_top
global m12_rt_stack_top
m12_rt_stack_top:
    jmp m12_sys_get_stack_top

; The program's own roots, scanned conservatively (every 4-byte slot is
; "maybe a pointer", like the stack): its .data and .bss - every static
; field, of any class it links - except the collector's worklist (stale
; entries of an earlier cycle), and its sbrk heap [USER_HEAP_BASE, break)
; - Heap.Alloc memory may hold a reference too. Called by m12_gc_mark;
; keeps every register but rax.
global m12_rt_gc_extra_roots
m12_rt_gc_extra_roots:
    push rbx
    push rcx
    push rdx
    push rsi
    push rdi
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
    mov eax, [rsi]
    call m12_gc_mark_object
    add rsi, 4
    jmp .data_loop
.sbrk:
    xor ecx, ecx
    call m12_sys_sbrk                   ; eax = the break (delta 0)
    test eax, eax
    js .done                            ; -1: no break to scan
    cmp eax, USER_HEAP_BASE
    jbe .done
    mov ebx, eax
    mov esi, USER_HEAP_BASE
.sbrk_loop:
    cmp rsi, rbx
    jae .done
    mov eax, [rsi]
    call m12_gc_mark_object
    add rsi, 4
    jmp .sbrk_loop
.done:
    pop rdi
    pop rsi
    pop rdx
    pop rcx
    pop rbx
    ret

; Map [ecx, ecx + edx) read/write, never over anything (SYS_MMAP_FIXED).
; eax = 0, or -1 when it could not. Keeps every other register.
m12_rt_map_fixed:
    push rbx
    push rcx
    mov eax, SYS_MMAP_FIXED
    mov ebx, PROT_READ | PROT_WRITE
    int 0x80
    pop rcx
    cmp eax, ecx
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
    mov ecx, USER_GC_BITMAP_BASE
    mov edx, ((HEAP_FIRST / 64) + PAGE - 1) & -PAGE
    call m12_rt_map_fixed
    test eax, eax
    jnz .fail
    mov ecx, USER_GC_HEAP_BASE
    mov edx, HEAP_FIRST
    call m12_rt_map_fixed
    test eax, eax
    jnz .fail
    mov rdi, USER_GC_BITMAP_BASE
.touch_bitmap:
    mov qword [rdi], 0
    add rdi, PAGE
    cmp rdi, USER_GC_BITMAP_BASE + (((HEAP_FIRST / 64) + PAGE - 1) & -PAGE)
    jb .touch_bitmap
    mov [rel m12_bitmap_end], rdi
    mov rdi, USER_GC_HEAP_BASE
.touch_heap:
    mov qword [rdi], 0
    add rdi, PAGE
    cmp rdi, USER_GC_HEAP_BASE + HEAP_FIRST
    jb .touch_heap
    mov [rel m12_heap_end], rdi
    mov rdi, USER_GC_HEAP_BASE
    mov [rel m12_heap_cursor], rdi
    mov [rel m12_heap_base], rdi
    mov dword [rel m12_gc_ready], 1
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
    lea rdx, [rbx + HDR_SIZE + PAGE - 1]
    and rdx, -PAGE                      ; rdx = what the request needs
    cmp rdi, rdx
    jae .have_step
    mov rdi, rdx
.have_step:
    mov rax, USER_GC_HEAP_BASE + USER_GC_HEAP_MAX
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

; m12_gc_collect with every register on the stack: the conservative stack
; scan then sees whatever the caller kept in one.
m12_rt_collect:
    push rax
    push r10
    push r11
    push r12
    push r13
    push r14
    push r15
    call m12_gc_collect
    pop r15
    pop r14
    pop r13
    pop r12
    pop r11
    pop r10
    pop rax
    ret

; Same logic as runtime.asm's m12_rt_alloc - first-fit free list, then bump
; - with the heap's own growth policy when a request does not fit (see the
; top of this file). r10d = what was tried for this request: 0 nothing,
; 1 a collection, 2 a growth.
global m12_rt_alloc
m12_rt_alloc:
    push rbx
    push rcx
    push rdx
    push rsi
    push rdi
    ; r8/r9 too: newobj with <=3 ctor args loads them into rdx/r8/r9 BEFORE
    ; calling us and passes them to the ctor right after, so they must
    ; survive - and the collector (m12_gc_sweep_step) uses r8. Without this,
    ; an allocation that triggered a GC handed the ctor a stale pointer
    ; (test gcstress: GcPair.B pointed into a freed block).
    push r8
    push r9

    xor r10d, r10d

    cmp qword [rel m12_heap_base], 0
    jne .have_heap
    call m12_heap_init
    test eax, eax
    jnz .oom_final
.have_heap:

    mov ebx, ecx
    add ebx, 7
    and ebx, 0xFFFFFFF8
    cmp ebx, 0
    jne .sz_ok
    mov ebx, 8
.sz_ok:

.try_alloc:
    lea rdi, [rel m12_free_list]
    mov rsi, [rdi]
.ff_loop:
    cmp rsi, 0
    je .bump
    mov rax, [rsi]
    cmp rax, rbx
    jb .ff_next
    mov rdx, [rsi + 8]
    ; Split: sweep coalesces dead neighbours into large free runs, so taking
    ; a whole block for a small request would strand the rest until the next
    ; collection (a 24-byte object swallowing a 10KB run). If the leftover
    ; can hold a header + 8 bytes it becomes its own free block, taking this
    ; block's place in the list, with its own bitmap bit (a block start -
    ; m12_gc_find_block and m12_gc_verify rely on those bits).
    mov rcx, rax
    sub rcx, rbx
    cmp rcx, HDR_SIZE + 8
    jb .ff_whole
    push r11
    lea r11, [rsi + HDR_SIZE]
    add r11, rbx                        ; r11 = remainder block
    sub rcx, HDR_SIZE
    mov [r11], rcx                      ; remainder size
    mov [r11 + 8], rdx                  ; remainder links to our old successor
    mov [rdi], r11
    mov [rsi], rbx                      ; this block shrinks to the request
    mov rcx, r11
    sub rcx, [rel m12_heap_base]
    shr rcx, 3
    mov rdx, [rel m12_gc_bitmap_base]
    bts qword [rdx], rcx
    pop r11
    jmp .ff_take
.ff_whole:
    mov [rdi], rdx
.ff_take:
    mov qword [rsi + 8], HDR_USED
    cmp dword [rel m12_gc_sweep_in_progress], 0
    je .ff_no_barrier
    or qword [rsi + 8], 2
.ff_no_barrier:
    ; A free-list block still holds its previous occupant's bytes (sweep and
    ; m12_rt_free only relink it). C# requires new objects/arrays to start
    ; zeroed and the generated code relies on it (it writes only the vtable
    ; or the array length), so zero the whole data area here. The bump path
    ; below hands out never-used memory, which is already zero.
    lea rdi, [rsi + HDR_SIZE]
    mov rcx, [rsi]
    shr rcx, 3
    xor eax, eax
    cld
    rep stosq
    lea rax, [rsi + HDR_SIZE]
    jmp .alloc_done
.ff_next:
    lea rdi, [rsi + 8]
    mov rsi, [rsi + 8]
    jmp .ff_loop

.bump:
    mov rax, [rel m12_heap_cursor]
    mov rdx, rax
    add rdx, HDR_SIZE
    add rdx, rbx
    cmp rdx, [rel m12_heap_end]
    ja .full
    mov [rel m12_heap_cursor], rdx
    mov [rax], rbx
    mov qword [rax + 8], HDR_USED
    cmp dword [rel m12_gc_sweep_in_progress], 0
    je .bump_no_barrier
    or qword [rax + 8], 2
.bump_no_barrier:
    mov rcx, rax
    sub rcx, [rel m12_heap_base]
    shr rcx, 3
    mov rdx, [rel m12_gc_bitmap_base]
    bts qword [rdx], rcx
    add rax, HDR_SIZE
    jmp .alloc_done

.full:
    cmp r10d, 0
    jne .grow
    mov r10d, 1
    cmp dword [rel m12_gc_ready], 0
    je .grow
    ; No cli here (unlike runtime.asm's kernel copy): cli is privileged -
    ; in ring 3 it raises #GP. Nothing needs it: this heap belongs to this
    ; process alone (a fork child gets its own COW copy).
    call m12_rt_collect
    ; less than half the heap free after a collection: grow now, or every
    ; later allocation would collect again for a few bytes
    mov rax, [rel m12_heap_end]
    sub rax, [rel m12_heap_base]
    shr rax, 1
    cmp [rel m12_gc_last_free], rax
    jae .try_alloc
    call m12_heap_grow
    jmp .try_alloc
.grow:
    cmp r10d, 2
    jae .oom_final
    mov r10d, 2
    call m12_heap_grow
    test eax, eax
    jz .try_alloc
.oom_final:
    xor eax, eax
.alloc_done:
    pop r9
    pop r8
    pop rdi
    pop rsi
    pop rdx
    pop rcx
    pop rbx
    ret

; Same logic as runtime.asm's m12_rt_free - forward-coalesce with the next
; physical block, then push onto the free list. See that file for the full
; doc comment.
global m12_rt_free
m12_rt_free:
    push rbx
    cmp ecx, 0
    je .free_done
    mov ebx, ecx
    sub ebx, HDR_SIZE
    cmp rbx, [rel m12_heap_base]
    jb .free_done
    cmp rbx, [rel m12_heap_cursor]
    jae .free_done
    ; in use = bit 0 (MARK 2 / SCANNED 4 of a GC cycle may be set too - a
    ; plain compare with 1 made such a block's free a silent leak); a free
    ; block holds its 8-aligned free-list link here: bit 0 clear (double free)
    test qword [rbx + 8], HDR_USED
    jz .free_done

    push rcx
    push rdx
    push rsi
    push rdi
    mov rax, rbx
    add rax, HDR_SIZE
    add rax, [rbx]
    mov rcx, [rel m12_heap_cursor]
    cmp rax, rcx
    jae .no_merge
    mov ecx, [rax + 8]
    test ecx, HDR_USED
    jnz .no_merge
    lea rdi, [rel m12_free_list]
    mov rsi, [rdi]
.free_scan:
    cmp rsi, 0
    je .no_merge
    cmp rsi, rax
    je .free_found
    lea rdi, [rsi + 8]
    mov rsi, [rsi + 8]
    jmp .free_scan
.free_found:
    mov rdx, [rsi + 8]
    mov [rdi], rdx
    mov rdx, [rsi]
    add qword [rbx], HDR_SIZE
    add qword [rbx], rdx
    sub rsi, [rel m12_heap_base]
    shr rsi, 3
    mov rax, [rel m12_gc_bitmap_base]
    btr qword [rax], rsi
.no_merge:
    pop rdi
    pop rsi
    pop rdx
    pop rcx

    mov rax, [rel m12_free_list]
    mov [rbx + 8], rax
    mov [rel m12_free_list], rbx
.free_done:
    pop rbx
    ret
