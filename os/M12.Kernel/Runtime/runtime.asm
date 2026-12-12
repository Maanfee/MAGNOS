;============================================================
; M12 Runtime Functions - must be linked with output files
;============================================================
bits 64

%include "MemoryLayout.inc"
HEAP_SIZE equ KERNEL_HEAP_SIZE   ; 32MB heap (free-list + bump) - abi/MemoryLayout.inc
HDR_SIZE  equ 16
HDR_USED  equ 1

section .kheap nobits alloc write align=16
m12_heap: resb HEAP_SIZE          ; at KERNEL_HEAP_BASE (build/linker.ld)

section .bss

; (GC allocation bitmap): 1 bit per 8-byte granule of m12_heap - a set
; bit means "a block header starts here". This is what lets m12_gc_find_block
; (GC file) locate the block a candidate pointer belongs to in O(1) instead
; of a linear walk of every block between heap_start and heap_cursor (which,
; for a large heap with many live objects, made a full mark phase roughly
; O(references_scanned x blocks_in_heap) - fine for this kernel's current
; 1MB heap, not for a much bigger one). Every real header sits at an exact
; multiple of 8 bytes from m12_heap (HDR_SIZE=16 plus a size already rounded
; up to a multiple of 8 - see the align8 in m12_rt_alloc below), so 8-byte
; granularity never misses or misaligns a real header.
;
; Owned here (not the GC file) so it always exists regardless of whether a
; given binary ends up carrying m12_gc_*.asm at all - same reasoning as
; m12_heap/m12_heap_cursor/m12_free_list already being owned here and merely
; extern'd by the GC file (see its own doc comment). A binary with no heap
; allocation (e.g. M12.User today) just never touches it.
;
; Set once by m12_rt_alloc, at the exact moment a header is created (either
; by extending the heap - NOT on free-list reuse, since reusing
; an existing header doesn't create a new one; its bit is already set and
; stays set until a coalesce removes it). Cleared wherever two headers merge
; into one (m12_rt_free's own forward-coalescing below, and m12_gc_sweep_
; step's separate version in the GC file) - the absorbed header's address
; stops being a valid block start once it becomes interior bytes of the
; surviving, now-bigger block.
alignb 8
m12_gc_alloc_bitmap: resb (HEAP_SIZE / 64)
global m12_gc_alloc_bitmap

section .data
align 8
m12_heap_cursor: dq m12_heap
m12_free_list:   dq 0         ; free-list head (hdr pointers)

; (GC, incremental sweep): write barrier flag - see EmitSweepPhase's
; incremental design in GarbageCollectorCodeGenerator.cs. m12_gc_sweep_step
; sets this to 1 while a sweep pass is in progress (spread across many ticks)
; and back to 0 when that pass finishes. While it's 1, m12_rt_alloc below
; marks every newly-handed-out block as if it had already survived this
; cycle's mark phase (M12_GC_MARK bit, hardcoded 2 - see the HDR_SIZE/HDR_USED
; comment right below for why these constants are duplicated instead of
; shared). Without this, an object allocated mid-sweep - after mark already
; ran, so it was never actually marked - would look identical to real garbage
; to whatever's left of the sweep pass and get freed while still alive.
m12_gc_sweep_in_progress: dd 0
global m12_gc_sweep_in_progress

; (GC, allocation-triggered collect): set to 1 exactly once, at the end
; of m12_gc_register_static_roots_<unitTag> (see
; GarbageCollectorCodeGenerator.EmitStaticRootRegistration) - i.e. only once
; every root this collector needs is actually registered. m12_rt_alloc below
; checks this before ever calling m12_gc_collect on its own: calling collect
; before roots exist (e.g. from one of the Initialize() calls in Kernel.Init()
; that run before Gc.Init()/RegisterStaticRoots()) would mark nothing
; reachable and free every live allocation made so far - this flag is what
; stops that from happening. Owned here (not in the GC file) for the same
; reason m12_gc_sweep_in_progress is - m12_rt_alloc needs to read it and
; runtime.asm always exists, whereas the GC file only exists when this unit
; has any heap allocation at all.
m12_gc_ready: dd 0
global m12_gc_ready

; These three were previously local (because until now only this file needed them).
; m12_gc.asm (Mark & Sweep GC - see GarbageCollectorCodeGenerator.cs)
; needs to see the real heap/free-list - not a separate copy - otherwise the GC
; will never find the actually allocated blocks. Without these three lines, linking
; m12_gc.asm fails with "symbol not defined" (m12_heap/m12_heap_cursor/m12_free_list).
global m12_heap
global m12_heap_cursor
global m12_free_list

; The GC reads the heap's and the bitmap's addresses from these (a C#
; program's heap is mapped at run time - user_gc_runtime.asm); here they
; are the fixed kernel heap.
m12_heap_base:      dq m12_heap
m12_gc_bitmap_base: dq m12_gc_alloc_bitmap
global m12_heap_base
global m12_gc_bitmap_base

; (GC, allocation-triggered collect): m12_rt_alloc's OOM path below calls
; back into the GC file to try reclaiming before actually giving up. This is
; the reverse of the three externs above (there, the GC file depends on this
; file; here, this file depends on the GC file) - meaning runtime.asm can no
; longer link completely standalone. In practice this is not a new fragility:
; the GC file is only ever generated (see anyHeapAllocation in Program.cs) for
; a unit that already has newobj/newarr, and runtime.asm is never linked into
; a unit that doesn't - so the pairing always holds for M12.Kernel today.
extern m12_gc_collect

section .text

; The kernel's roots are all registered (its statics; m12_gc_mark scans the
; stack): nothing more to scan.
global m12_rt_gc_extra_roots
m12_rt_gc_extra_roots:
    ret

;============================================================
; m12_rt_panic - Prints a fixed message (white on red) on the last line of the screen
; and halts the system completely. Kept separate from System.Debug because during a panic
; we don't want to rely on cursor state or heap integrity - just a guaranteed fixed address.
; Input: rsi = null-terminated ASCII message
;
; Guarded by a one-shot atomic flag so a nested panic (a fault occurring
; while already printing an earlier panic's message) can never overwrite
; the first, real message - the loser just halts immediately without
; touching video memory.
; The line goes to the text page (m12_text_base, Boot/multiboot_ptr.asm - there
; is no VGA text memory since 2026-12-09), which nothing draws any more after a
; panic: so the message is also sent to COM1 (2026-12-06, 1.2.0).
;============================================================
global m12_rt_panic
extern m12_x86_interlocked_exchange
extern m12_text_base
m12_rt_panic:
    push rcx
    push rdx
    lea ecx, [rel panic_lock]
    mov edx, 1
    call m12_x86_interlocked_exchange   ; eax = OLD value (0 = we won)
    pop rdx
    pop rcx
    test eax, eax
    jnz .hang                           ; someone else already panicked first

    push rsi
    mov rdi, [rel m12_text_base]
    add rdi, 24*80*2
.loop:
    mov al, [rsi]
    cmp al, 0
    je .serial
    mov ah, 0x4f
    mov [rdi], ax
    add rdi, 2
    inc rsi
    jmp .loop
.serial:
    pop rsi
    mov ah, 13
    call .com1
    mov ah, 10
    call .com1
.sloop:
    mov ah, [rsi]
    test ah, ah
    jz .halt
    call .com1
    inc rsi
    jmp .sloop
; one byte (ah) to COM1 once its transmitter is empty (no port: 0xFF, bit 5 set)
.com1:
    mov dx, 0x3FD
.thr:
    in al, dx
    test al, 0x20
    jz .thr
    mov dx, 0x3F8
    mov al, ah
    out dx, al
    ret
.halt:
    mov ah, 13
    call .com1
    mov ah, 10
    call .com1
    cli
.hang:
    cli
    hlt
    jmp .hang

section .bss
alignb 4
global panic_lock
panic_lock: resd 1

section .text

;============================================================
; Free-list heap
; Header (16 bytes): size (8) + next/used (8)
; User pointer = header + 16
;============================================================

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
    ; an allocation that triggered a GC handed the ctor a stale pointer.
    push r8
    push r9

    xor r10d, r10d          ; (GC): "already retried after a collect" flag -
                             ; see .oom below. r10 is never touched by any of the
                             ; m12_gc_* functions (checked), so it survives the
                             ; call to m12_gc_collect untouched.

    ; size = align8(ecx); min 8
    mov ebx, ecx
    add ebx, 7
    and ebx, 0xFFFFFFF8
    cmp ebx, 0
    jne .sz_ok
    mov ebx, 8
.sz_ok:

.try_alloc:
    ; first-fit free list
    lea rdi, [rel m12_free_list]
    mov rsi, [rdi]
.ff_loop:
    cmp rsi, 0
    je .bump
    mov rax, [rsi]
    cmp rax, rbx
    jb .ff_next
    ; unlink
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
    lea rdx, [rel m12_heap]
    sub rcx, rdx
    shr rcx, 3
    bts qword [rel m12_gc_alloc_bitmap], rcx
    pop r11
    jmp .ff_take
.ff_whole:
    mov [rdi], rdx
.ff_take:
    mov qword [rsi + 8], HDR_USED
    cmp dword [rel m12_gc_sweep_in_progress], 0
    je .ff_no_barrier
    or qword [rsi + 8], 2      ; M12_GC_MARK - see the comment on m12_gc_sweep_in_progress above
.ff_no_barrier:
    ; A free-list block still holds its previous occupant's bytes (sweep and
    ; m12_rt_free only relink it). C# requires new objects/arrays to start
    ; zeroed and the generated code relies on it (it writes only the vtable
    ; or the array length), so zero the whole data area here. The bump path
    ; below zeroes its never-used block too.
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
    lea rcx, [rel m12_heap]
    add rcx, HEAP_SIZE
    cmp rdx, rcx
    ja .oom
    mov [rel m12_heap_cursor], rdx
    mov [rax], rbx
    mov qword [rax + 8], HDR_USED
    cmp dword [rel m12_gc_sweep_in_progress], 0
    je .bump_no_barrier
    or qword [rax + 8], 2      ; M12_GC_MARK - see the comment on m12_gc_sweep_in_progress above
.bump_no_barrier:
    ; (allocation bitmap): mark this new header's granule - see the
    ; m12_gc_alloc_bitmap doc comment above. rax is still the header address
    ; here (not yet advanced past it); rcx/rdx are free to clobber - nothing
    ; below this point (just .alloc_done's pops, which restore the caller's
    ; original values regardless) needs their current values again.
    lea rdx, [rel m12_heap]
    mov rcx, rax
    sub rcx, rdx
    shr rcx, 3
    bts qword [rel m12_gc_alloc_bitmap], rcx
    ; never-used heap: zero it here - the heap is its own segment (.kheap),
    ; so nothing but this guarantees a fresh block starts zeroed
    push rax
    lea rdi, [rax + HDR_SIZE]
    mov rcx, rbx
    shr rcx, 3
    xor eax, eax
    cld
    rep stosq
    pop rax
    add rax, HDR_SIZE
    jmp .alloc_done

;============================================================
; (GC, allocation-triggered collect): before actually giving up, try one
; real GC cycle and retry once - a burst of allocations can fill the heap
; between two scheduled sweep passes (Scheduler.OnTimerTick only starts a new
; pass every GC_TICKS ticks), and it's cheap to check before failing an
; allocation the caller might have otherwise handled by just crashing/panicking.
; Guarded by m12_gc_ready (see its doc comment above) so this can never fire
; before roots actually exist - and by r10 so it only ever retries once per
; call (a GC cycle that still doesn't free enough is a real OOM, not a
; transient one - looping here would just hang instead of returning 0).
;
; cli/popfq around the call: every caller of m12_rt_alloc runs with IF
; already 0 in practice (allocation happens inside a syscall/IRQ path,
; never with interrupts freshly enabled mid-call), so this is mostly
; defensive - but explicit rather than assumed, since a nested interrupt
; landing mid-collect (touching m12_gc_sweep_cursor/m12_free_list while
; this collect is still using them) would otherwise be a real hazard.
;============================================================
.oom:
    cmp r10d, 0
    jne .oom_final
    cmp dword [rel m12_gc_ready], 0
    je .oom_final
    mov r10d, 1
    pushfq
    cli
    call m12_gc_collect
    popfq
    jmp .try_alloc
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

global m12_rt_free
m12_rt_free:
    push rbx
    cmp ecx, 0
    je .free_done
    mov ebx, ecx
    sub ebx, HDR_SIZE
    lea rax, [rel m12_heap]
    cmp rbx, rax
    jb .free_done
    lea rax, [rel m12_heap]
    add rax, HEAP_SIZE
    cmp rbx, rax
    jae .free_done
    ; in use = bit 0 (MARK 2 / SCANNED 4 of a GC cycle may be set too - a
    ; plain compare with 1 made such a block's free a silent leak); a free
    ; block holds its 8-aligned free-list link here: bit 0 clear (double free)
    test qword [rbx + 8], HDR_USED
    jz .free_done

    ; coalescing: before pushing this block onto the free list, check if
    ; the block physically immediately following it is ALSO currently free -
    ; if so, find it in the free list, unlink it, and merge it into this one,
    ; so m12_rt_alloc's first-fit sees one bigger block instead of two smaller
    ; ones. This is a one-off scan-and-unlink (this function isn't called in a
    ; tight loop anywhere today, unlike m12_gc_sweep_step's own version of this
    ; above, which tracks adjacency as it walks instead of re-scanning - a scan
    ; per call is fine for a function that's only ever called once at a time).
    push rcx
    push rdx
    push rsi
    push rdi
    mov rax, rbx
    add rax, HDR_SIZE
    add rax, [rbx]                      ; rax = address immediately after this block
    mov rcx, [rel m12_heap_cursor]
    cmp rax, rcx
    jae .no_merge                       ; nothing physically follows within the heap
    mov ecx, [rax + 8]
    test ecx, HDR_USED
    jnz .no_merge                       ; the next block is in use - nothing to merge
    lea rdi, [rel m12_free_list]
    mov rsi, [rdi]
.free_scan:
    cmp rsi, 0
    je .no_merge                        ; not found - shouldn't happen given the USED check above, but don't merge blind
    cmp rsi, rax
    je .free_found
    lea rdi, [rsi + 8]
    mov rsi, [rsi + 8]
    jmp .free_scan
.free_found:
    mov rdx, [rsi + 8]
    mov [rdi], rdx
    mov rdx, [rsi]                      ; size of the block being merged in
    add qword [rbx], HDR_SIZE
    add qword [rbx], rdx
    ; allocation bitmap: rsi's header is now interior bytes of rbx's
    ; bigger block, not a block start anymore - clear its bit. rax is free
    ; to clobber (overwritten again right after .no_merge regardless, from
    ; m12_free_list); rsi too - the "pop rsi" right below restores it before
    ; anything else needs it.
    lea rax, [rel m12_heap]
    sub rsi, rax
    shr rsi, 3
    btr qword [rel m12_gc_alloc_bitmap], rsi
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

;============================================================
; String.GetPinnableReference() -> m12_rt_string_get_pinnable_reference
; fixed (char* p = someString) relies on this (Roslyn for net10.0 calls
; this instead of the old RuntimeHelpers.get_OffsetToStringData). Since
; M12 strings have no header/length before them (LdStr points directly to
; the first ASCII byte - see StringPool/LdStr codegen), this function just
; returns this (ecx) unchanged: pinnable reference == the string pointer itself.
; Input: ecx = this (string pointer)
;============================================================
global m12_rt_string_get_pinnable_reference
m12_rt_string_get_pinnable_reference:
    mov eax, ecx
    ret

;============================================================
; RuntimeHelpers.get_OffsetToStringData() -> m12_rt_offset_to_string_data
; Older lowering of the fixed statement on strings (before GetPinnableReference)
; used this. In the real CLR this is the offset of (object header + length) before
; the first character; in M12 since there is no such header at all (string = raw
; pointer to first byte), this offset is always zero. Kept only for compatibility
; if that older pattern is ever emitted somewhere.
;============================================================
global m12_rt_offset_to_string_data
m12_rt_offset_to_string_data:
    xor eax, eax
    ret

;============================================================
; m12_rt_null_fail - NullReferenceException error (callvirt on this=null)
;============================================================
global m12_rt_null_fail
m12_rt_null_fail:
    mov rsi, null_msg
    jmp m12_rt_panic

;============================================================
; m12_rt_bounds_fail - Array bounds check error (ldelem.i4/stelem.i4)
;============================================================
global m12_rt_bounds_fail
m12_rt_bounds_fail:
    mov rsi, bounds_msg
    jmp m12_rt_panic

;============================================================
; m12_rt_array_size_fail - reached by NewArr's codegen (X64CodeGenerator.cs)
; when the requested array length is negative, or the true
; length*elementSize+8 doesn't fit in m12_rt_alloc's 32-bit size parameter -
; both cases the old codegen used to silently wrap/truncate into a small
; allocation while the array's header still recorded the huge/negative
; length, a real heap-corruption primitive. Same "not recoverable, panic"
; treatment as m12_rt_bounds_fail - this can only happen for a genuinely
; invalid request, never a legitimate one.
;============================================================
global m12_rt_array_size_fail
m12_rt_array_size_fail:
    mov rsi, array_size_msg
    jmp m12_rt_panic

;============================================================
; m12_rt_unhandled_exception - reached by the AOT-generated exception
; runtime (m12_ex_throw, in m12_exceptions_*.asm) when a C# `throw` unwinds
; the whole call chain without finding any active `catch`. Kernel code has
; no supervisor above it to hand the fault to, so the only sound choice is
; the same fixed-message panic used for null/bounds faults - not a silent
; "keep going with a stale exception object" or a return to garbage rsp/rbp.
; Deliberately never returns (matches m12_rt_panic).
;============================================================
global m12_rt_unhandled_exception
m12_rt_unhandled_exception:
    mov rsi, unhandled_ex_msg
    jmp m12_rt_panic

;============================================================
; m12_rt_stack_top - (GC conservative stack scanning): returns (in rax)
; the exclusive upper bound of whatever stack is currently active, so
; m12_gc_mark (GarbageCollectorCodeGenerator.cs) can conservatively scan
; every word from the current rsp up to this bound as an extra source of GC
; roots - closing the gap where an object referenced only by a local
; variable or method argument (no matching static field) had no root at all
; and could be collected while still in use.
;
; For the kernel, "currently active stack" is the current process's kernel
; stack, whose top is exactly what tss64+4 (RSP0, standard AMD64 TSS layout -
; see ProcessSetRsp0 in process.asm, the only other place that touches this
; field) already tracks: the same value the CPU itself would load into rsp on
; the next ring3->ring0 transition, i.e. the top of whichever kernel stack is
; live right now, whether that's a syscall in progress or the original boot
; stack (Process.SetCurrentId/ProcessSetRsp0 keep it current at every switch).
;
; This symbol is looked up as an extern by the shared GC generator, so ANY
; binary that ends up carrying m12_gc_*.asm (currently only M12.Kernel - see
; anyHeapAllocation in Program.cs) must define it - exactly the same pattern
; m12_rt_unhandled_exception above already uses, because the right stack-top
; source is different per binary (a future user-space GC would use its
; process's fixed user-stack range instead of tss64, which is a kernel-only
; concept).
; SMP (stage 6): the stack in use is per CPU - this CPU's own idle stack
; (gs:PCPU_KSTACK, 64 KB: the scheduler idles there, ProcessIretq builds
; its frame there) when rsp is inside it, else its RSP0 (gs:PCPU_RSP0, the
; running process's kernel stack); before GS is set up (boot) the BSP's TSS.
%include "PerCpu.inc"
global m12_rt_stack_top
extern tss64
m12_rt_stack_top:
    mov ecx, 0xC0000101               ; IA32_GS_BASE: 0 until SMP.Discover
    rdmsr
    or eax, edx
    jz .tss
    mov rax, [gs:PCPU_KSTACK]
    test rax, rax
    jz .rsp0
    cmp rsp, rax
    jae .rsp0
    lea rcx, [rax - 65536]               ; SMP.cs StackFrames (16) x 4 KB
    cmp rsp, rcx
    jb .rsp0
    ret                               ; on the idle stack: its top
.rsp0:
    mov rax, [gs:PCPU_RSP0]
    test rax, rax
    jnz .done
.tss:
    mov rax, [rel tss64 + 4]
.done:
    ret

section .rodata
null_msg: db "M12 PANIC: null reference (callvirt on null this)", 0
bounds_msg: db "M12 PANIC: array index out of bounds", 0
array_size_msg: db "M12 PANIC: array allocation size invalid (negative length or size overflow)", 0
unhandled_ex_msg: db "M12 PANIC: unhandled exception (uncaught throw)", 0
; m12_Multiboot_GetInfoPtr lives in Boot/multiboot_ptr.asm only (it used to be
; duplicated here and build.sh stripped this copy on every build).
; ------------------------------------------------------------
; m12_rt_gc_roots_full - a GC root could not be registered: the root table
; (M12_GC_MAX_ROOTS) is full. The object only that static field reaches
; would be collected while live - the kernel stops here instead
; (GarbageCollectorCodeGenerator.EmitStaticRootRegistration checks every
; m12_gc_register_root). Never returns.
; ------------------------------------------------------------
section .rodata
gc_roots_full_msg: db "GC: root table full (M12_GC_MAX_ROOTS) - a static reference would not be a root", 0
section .text
global m12_rt_gc_roots_full
m12_rt_gc_roots_full:
    lea rsi, [rel gc_roots_full_msg]
    call m12_rt_panic
.hang:
    hlt
    jmp .hang
