; ============================================================
; The heap's allocator: m12_rt_alloc / m12_rt_free, the same code for the
; kernel and for every C# program (lib/M12.GC/README.md, docs/GC.md §16).
; First-fit free list, then the bump pointer. The blocks, the flags and the
; allocation bitmap are the collector's (GcABI.inc, gc_core.asm).
;
; What differs between the kernel (runtime.asm) and the programs
; (user_gc_runtime.asm) is the
; host's: where the heap lies, whether its unused memory reads zero, and what
; to do when it is full (m12_rt_heap_more).
; ============================================================
bits 64

%include "GcABI.inc"

; --- from the host ---
extern m12_heap_base        ; the heap's first block (0: not mapped yet)
extern m12_heap_cursor      ; the bump pointer
extern m12_heap_end         ; the end of the heap
extern m12_gc_bitmap_base   ; the allocation bitmap: a bit per 8 bytes, set = a
                            ; block header starts there (m12_gc_find_block)
extern m12_heap_zeroed      ; dd: 1 = memory past the cursor reads zero (fresh
                            ; mapped pages), 0 = it has to be zeroed here
; A request does not fit. ecx = how many times this request came here before,
; rbx = its size (data bytes, without the header). The host makes room - a
; collection, a bigger heap - and returns eax = 1 to try again, or 0: no
; memory (it must return 0 some time). Keeps rbx and r10 - r15.
extern m12_rt_heap_more
; one thread at a time in the heap (docs/Threads.md); keep every register
extern m12_rt_gc_lock
extern m12_rt_gc_unlock

; --- from the collector ---
extern m12_free_list
extern m12_gc_sweep_in_progress
extern m12_gc_collect_held

section .text

;============================================================
; m12_rt_alloc - ecx = size in bytes -> rax = a zeroed, 8-aligned block, 0 = no
; memory. The header (16 bytes) lies before it. Keeps every register but rax
; and r10: newobj with up to 3 constructor arguments loads them into rdx/r8/r9
; BEFORE this call, and the collector uses r8 (a stale one once gave the
; constructor a pointer into a freed block, test gcstress).
;============================================================
global m12_rt_alloc
m12_rt_alloc:
    push rbx
    push rcx
    push rdx
    push rsi
    push rdi
    push r8
    push r9

    xor r10d, r10d                      ; m12_rt_heap_more calls for this request
    mov ebx, ecx                        ; size = align8(ecx), at least 8
    add ebx, 7
    and ebx, 0xFFFFFFF8
    jnz .sized
    mov ebx, 8
.sized:
    call m12_rt_gc_lock

.try_alloc:
    lea rdi, [rel m12_free_list]        ; rdi = the link that leads to rsi
    mov rsi, [rdi]
.ff_loop:
    test rsi, rsi
    jz .bump
    mov eax, [rsi]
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
    cmp rcx, GC_HDR_SIZE + 8
    jb .ff_whole
    lea r8, [rsi + GC_HDR_SIZE]
    add r8, rbx                         ; r8 = remainder block
    sub rcx, GC_HDR_SIZE
    mov [r8], rcx                       ; remainder size
    mov [r8 + 8], rdx                   ; remainder links to our old successor
    mov [rdi], r8
    mov [rsi], rbx                      ; this block shrinks to the request
    sub r8, [rel m12_heap_base]
    shr r8, 3
    mov rdx, [rel m12_gc_bitmap_base]
    bts qword [rdx], r8
    jmp .ff_take
.ff_whole:
    mov [rdi], rdx
.ff_take:
    ; A free-list block still holds its previous occupant's bytes (sweep and
    ; m12_rt_free only relink it). C# requires new objects/arrays to start
    ; zeroed and the generated code relies on it (it writes only the vtable
    ; or the array length), so zero the whole data area.
    lea rdi, [rsi + GC_HDR_SIZE]
    mov ecx, [rsi]
    shr ecx, 3
    xor eax, eax
    cld
    rep stosq
    jmp .take
.ff_next:
    lea rdi, [rsi + 8]
    mov rsi, [rsi + 8]
    jmp .ff_loop

.bump:
    mov rsi, [rel m12_heap_cursor]
    lea rdx, [rsi + GC_HDR_SIZE]
    add rdx, rbx
    cmp rdx, [rel m12_heap_end]
    ja .full
    mov [rel m12_heap_cursor], rdx
    mov [rsi], rbx
    mov rcx, rsi                        ; a new header: its bitmap bit
    sub rcx, [rel m12_heap_base]
    shr rcx, 3
    mov rdx, [rel m12_gc_bitmap_base]
    bts qword [rdx], rcx
    cmp dword [rel m12_heap_zeroed], 0
    jne .take
    lea rdi, [rsi + GC_HDR_SIZE]
    mov rcx, rbx
    shr rcx, 3
    xor eax, eax
    cld
    rep stosq

.take:                                  ; rsi = the block's header
    mov dword [rsi + GC_HDR_SYNC], 0    ; (a free block may keep its last occupant's)
    mov qword [rsi + 8], GC_USED        ; (no layout yet: newobj / newarr store it)
    ; allocate black: an object made after this cycle's mark phase must not
    ; look like garbage to the rest of the sweep (m12_gc_sweep_start)
    cmp dword [rel m12_gc_sweep_in_progress], 0
    je .no_barrier
    or qword [rsi + 8], GC_MARK
.no_barrier:
    lea rax, [rsi + GC_HDR_SIZE]
    jmp .done

.full:
    ; rsi is the bump pointer, the last block's end: saved on the stack by the
    ; collection, the stack scan would keep that block alive (docs/GC.md §18)
    xor esi, esi
    mov ecx, r10d
    inc r10d
    call m12_rt_heap_more
    test eax, eax
    jnz .try_alloc
    xor eax, eax
.done:
    call m12_rt_gc_unlock
    pop r9
    pop r8
    pop rdi
    pop rsi
    pop rdx
    pop rcx
    pop rbx
    ret

;============================================================
; m12_rt_free - rcx = a block m12_rt_alloc returned; anything else (0, outside
; the heap, a block already free) is ignored. Keeps every register but rax.
;============================================================
global m12_rt_free
m12_rt_free:
    test rcx, rcx
    jz .free_none
    push rbx
    call m12_rt_gc_lock
    mov rbx, rcx                        ; the block whole (step 4.7: the heap is
    sub rbx, GC_HDR_SIZE                ; above 128 GB)
    cmp rbx, [rel m12_heap_base]
    jb .free_done
    cmp rbx, [rel m12_heap_cursor]
    jae .free_done
    ; in use = bit 0 (MARK 2 / SCANNED 4 of a GC cycle may be set too - a
    ; plain compare with 1 made such a block's free a silent leak); a free
    ; block holds its 8-aligned free-list link here: bit 0 clear (double free)
    test qword [rbx + 8], GC_USED
    jz .free_done

    ; Coalescing: when the block right after this one is free too, unlink it
    ; from the free list and merge it, so first-fit sees one bigger block.
    push rcx
    push rdx
    push rsi
    push rdi
    mov rax, rbx
    add rax, GC_HDR_SIZE
    mov ecx, [rbx]
    add rax, rcx                        ; rax = the address right after this block
    cmp rax, [rel m12_heap_cursor]
    jae .no_merge                       ; nothing follows within the heap
    test qword [rax + 8], GC_USED
    jnz .no_merge
    lea rdi, [rel m12_free_list]
    mov rsi, [rdi]
.free_scan:
    test rsi, rsi
    jz .no_merge                        ; not in the list (cannot happen): never merge blind
    cmp rsi, rax
    je .free_found
    lea rdi, [rsi + 8]
    mov rsi, [rsi + 8]
    jmp .free_scan
.free_found:
    mov rdx, [rsi + 8]
    mov [rdi], rdx
    mov edx, [rsi]                      ; size of the block being merged in
    add edx, GC_HDR_SIZE
    add [rbx], edx
    sub rsi, [rel m12_heap_base]        ; its header is interior bytes now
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
    call m12_rt_gc_unlock
    pop rbx
.free_none:
    ret

;============================================================
; m12_rt_collect - a collection for a host's m12_rt_heap_more (the heap's
; lock is held: m12_rt_alloc has it): with the
; registers m12_rt_alloc did not push on the stack, so the stack scan sees
; whatever the allocation's caller keeps in one. Keeps every register it
; pushes; the others (rcx, rdx, rsi, rdi, r8, r9) are m12_rt_alloc's to keep.
;============================================================
global m12_rt_collect
m12_rt_collect:
    push rax
    push rbx
    push r10
    push r11
    push r12
    push r13
    push r14
    push r15
    call m12_gc_collect_held
    pop r15
    pop r14
    pop r13
    pop r12
    pop r11
    pop r10
    pop rbx
    pop rax
    ret
