;============================================================
; M12 Runtime Functions - must be linked with output files
;============================================================
bits 64

%include "MemoryLayout.inc"
%include "GcABI.inc"
HEAP_SIZE equ KERNEL_HEAP_SIZE   ; 64MB heap (free-list + bump) - abi/MemoryLayout.inc

section .kheap nobits alloc write align=16
m12_heap: resb HEAP_SIZE          ; at KERNEL_HEAP_BASE (build/linker.ld)

section .bss

; (GC allocation bitmap): 1 bit per 8-byte granule of m12_heap - a set
; bit means "a block header starts here". This is what lets m12_gc_find_block
; (gc_core.asm) locate the block a candidate pointer belongs to in O(1) instead
; of a linear walk of every block between heap_start and heap_cursor (which,
; for a large heap with many live objects, made a full mark phase roughly
; O(references_scanned x blocks_in_heap) - not for a heap this big). Every real header sits at an exact
; multiple of 8 bytes from m12_heap (GC_HDR_SIZE=16 plus a size already rounded
; up to a multiple of 8 - m12_rt_alloc, gc_alloc.asm), so 8-byte
; granularity never misses or misaligns a real header.
;
; Owned here, like the heap itself (the library gets its address from
; m12_gc_bitmap_base). A bit is set by m12_rt_alloc when a header is created
; (bump, or the rest of a split free block), and cleared where two headers
; merge into one (m12_rt_free, the collector's coalescing).
alignb 8
m12_gc_alloc_bitmap: resb (HEAP_SIZE / 64)
global m12_gc_alloc_bitmap

section .gcdata write progbits alloc noexec align=8
align 8
; The heap as the garbage collector library reads it (lib/M12.GC/README.md):
; fixed here, in a C# program mapped and grown at run time.
global m12_heap_base, m12_heap_cursor, m12_heap_end, m12_gc_bitmap_base, m12_heap_zeroed
m12_heap_base:      dq m12_heap
m12_heap_cursor:    dq m12_heap
m12_heap_end:       dq m12_heap + HEAP_SIZE
m12_gc_bitmap_base: dq m12_gc_alloc_bitmap
; the heap is its own segment (.kheap): nothing guarantees it reads zero
m12_heap_zeroed:    dd 0

extern m12_rt_collect
extern m12_gc_ready

section .text

; The kernel's roots are all registered (its statics; m12_gc_mark scans the
; stack): nothing more to scan.
; The collector's lock and stop of the other threads (gc_core.asm): the kernel
; heap is used under the big kernel lock only, with interrupts off.
global m12_rt_gc_lock
global m12_rt_gc_unlock
global m12_rt_gc_stop_world
global m12_rt_gc_resume_world
m12_rt_gc_lock:
m12_rt_gc_unlock:
m12_rt_gc_stop_world:
m12_rt_gc_resume_world:
    ret

global m12_rt_gc_extra_roots
m12_rt_gc_extra_roots:
    ret

;============================================================
; m12_rt_panic - the message drawn on the screen by the kernel itself
; (Core/PanicScreen.cs) and sent to COM1; then the system halts completely.
; Input: rsi = null-terminated ASCII message
;
; Guarded by a one-shot atomic flag so a nested panic (a fault occurring
; while already printing an earlier panic's message) can never overwrite
; the first, real message - the loser just halts immediately.
; (Not through the text page, which DRV/FB.ELF draws - a
; program, and no program runs after a panic: on a computer without COM1 a kernel
; error was a machine that hung with nothing said.)
;============================================================
global m12_rt_panic
extern m12_PanicScreen_OnPanic
m12_rt_panic:
    mov eax, 1
    xchg [rel panic_lock], eax          ; eax = OLD value (0 = we won)
    test eax, eax
    jnz .hang                           ; someone else already panicked first

    ; the screen first (C#, Core/PanicScreen.cs: no lock, no allocation). It may
    ; change every register: rsi and rsp are kept in memory (one panic only)
    cli
    mov [rel panic_msg], rsi
    mov [rel panic_rsp], rsp
    mov rcx, rsi
    and rsp, -16
    sub rsp, 32
    call m12_PanicScreen_OnPanic
    mov rsp, [rel panic_rsp]
    mov rsi, [rel panic_msg]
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
    mov ecx, 100000                     ; (a port that never gets ready must not hold the halt up)
.thr:
    in al, dx
    test al, 0x20
    loopz .thr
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
alignb 8
panic_msg: resq 1
panic_rsp: resq 1

section .text

;============================================================
; m12_rt_heap_more - the kernel heap is full (m12_rt_alloc, lib/M12.GC/X64/
; gc_alloc.asm; ecx = calls before this one for the request). It does not
; grow: one collection, then no memory. A burst of allocations can fill the
; heap between two scheduled sweeps (Scheduler.OnTimerTick), so a failed
; allocation is worth one cycle first - but never before the static roots are
; registered (m12_gc_ready): it would free every live block.
;
; cli/popfq: allocation runs with IF already 0 in practice (inside a syscall
; or an interrupt), but a nested interrupt in the middle of a collection would
; be a real hazard - explicit rather than assumed.
;============================================================
global m12_rt_heap_more
m12_rt_heap_more:
    xor eax, eax
    test ecx, ecx
    jnz .done
    cmp dword [rel m12_gc_ready], 0
    je .done
    pushfq
    cli
    call m12_rt_collect
    popfq
    mov eax, 1
.done:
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
; m12_rt_unhandled_exception - where every C# `throw` of the kernel ends
; (m12_ex_throw, in m12_objrt_dispatch_*.asm): kernel code has no try blocks (a
; compile error), and no supervisor above it to hand the fault to. The same
; fixed-message panic as for null / bounds faults; never returns.
;============================================================
global m12_rt_unhandled_exception
m12_rt_unhandled_exception:
    mov rsi, unhandled_ex_msg
    jmp m12_rt_panic

;============================================================
; m12_rt_stack_top - (GC conservative stack scanning): returns (in rax)
; the exclusive upper bound of whatever stack is currently active, so
; m12_gc_mark (gc_core.asm) can conservatively scan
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
; The GC library (lib/M12.GC) looks this symbol up as an extern, so every
; binary that carries it defines it: the right source of the stack's top is
; different per binary (a C# program asks the kernel: user_gc_runtime.asm).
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
