using System.Text;

namespace M12.AOT.CodeGen;

/// <summary>
/// Garbage collection support - Mark &amp; Sweep on the actual free-list allocator
/// of runtime.asm (m12_rt_alloc/m12_rt_free), not on a separate heap.
///
/// Precise heap, conservative roots (docs/EN/GC.md §12): in a C# program each
/// block made by newobj / newarr / box / a string helper carries a layout
/// (EmitLayouts; m12_gc_scan_object) naming the words that may hold a
/// reference - an int[], a byte[] or a string is not scanned at all. The
/// roots - the registered ones, the stack, and a C# program's data, bss and
/// sbrk heap - and every block without a layout (the kernel's) are still
/// scanned conservatively: every 4-byte slot is "maybe a pointer"
/// (Boehm-style). A raw int there that falls inside the heap may keep a
/// dead block alive (false retention); a live object is never freed. No
/// return-address -> stack-map lookup is consumed at collection time (the
/// m12_stackmap_* / m12_safepoint_ctor_* tables X64CodeGenerator emits are
/// data for a future precise stack scan).
///
/// Roots: the static reference fields of the unit, registered automatically
/// (EmitStaticRootRegistration); anything else with
/// m12_gc_register_root/m12_gc_unregister_root; and the active stack, scanned
/// from rsp up to m12_rt_stack_top (locals and arguments).
///
/// External dependency, from the runtime the binary links (runtime.asm for
/// the kernel, user_gc_runtime.asm for a C# program): m12_heap_base and
/// m12_gc_bitmap_base (variables: a C# program maps its heap at run time and
/// grows it), m12_heap_cursor, m12_free_list, m12_rt_stack_top and
/// m12_rt_gc_extra_roots (roots the runtime finds itself - a C# program
/// scans its data, bss and sbrk heap, so its collector is on without any
/// registration). m12_gc_last_free (here) tells the runtime how much the
/// last collection left free.
/// </summary>
public sealed class GarbageCollectorCodeGenerator
{
    private readonly StringBuilder _sb;

    // These two are only for explicitly documenting the fixed capacity (instead of
    // magic numbers scattered in several places in asm) - the limits themselves are
    // emitted to the output with these same values.
    private const int MaxRoots = 512;
    private const int MaxWorklist = 4096;

    public GarbageCollectorCodeGenerator(StringBuilder sb)
    {
        _sb = sb;
    }

    public void EmitGCSetup()
    {
        _sb.Append($@"
; --- Garbage Collector Setup - Mark &amp; Sweep, conservative ---
bits 64

extern m12_heap_base                ; the heap's first block (a variable, not a label: a C#
                                    ; program's heap is mapped at run time and grows -
                                    ; user_gc_runtime.asm; the kernel's is m12_heap)
extern m12_heap_cursor
extern m12_free_list
extern m12_gc_sweep_in_progress     ; owned by runtime.asm (see its doc comment) - the
                                    ; allocate-black write barrier m12_rt_alloc uses during
                                    ; an in-progress incremental sweep (m12_gc_sweep_step)
extern m12_rt_stack_top             ; (conservative stack scanning) - each binary that
                                    ; carries this GC must define it (same per-binary-
                                    ; specific-implementation pattern as m12_rt_unhandled_
                                    ; exception); see its doc comment in runtime.asm
extern m12_gc_bitmap_base           ; (O(1) find_block) the allocation bitmap's address -
                                    ; owned by the runtime, like m12_heap_base above
extern m12_rt_gc_extra_roots        ; the runtime's own roots, scanned by m12_gc_mark after
                                    ; the registered ones (the kernel: none; a C# program:
                                    ; its data and bss and its sbrk heap)

; Must match HDR_SIZE/HDR_USED in runtime.asm exactly - these two are
; emitted independently (not include), since these two files are compiled
; separately; if one side changes without the other, the GC will misread
; blocks - this is a documented limitation (not a silent bug). Same goes for
; the bare ""2"" (M12_GC_MARK's value) hardcoded in runtime.asm's write barrier -
; it can't reference this equ across files either.
M12_GC_HDR_SIZE  equ 16      ; = HDR_SIZE in runtime.asm
M12_GC_USED      equ 1       ; = HDR_USED in runtime.asm
M12_GC_MARK      equ 2       ; GC bit: this block is reachable from roots
M12_GC_SCANNED   equ 4       ; GC bit: its body has already been scanned for children

M12_GC_MAX_ROOTS     equ {MaxRoots}
M12_GC_MAX_WORKLIST  equ {MaxWorklist}

; Incremental sweep: how many blocks m12_gc_sweep_step advances per
; call, so each call (made once per timer tick - see Scheduler.OnTimerTick) does
; a small, roughly constant amount of work instead of one linear pass over the
; entire heap. Tune down if a single tick's sweep work is still noticeable,
; tune up if a full sweep pass is taking too many ticks (too long to actually
; reclaim anything) on a heap that has grown large.
M12_GC_SWEEP_CHUNK equ 64

section .data
align 8
m12_gc_roots_count:   dd 0
m12_gc_worklist_top:  dd 0
m12_gc_sweep_cursor:  dq 0     ; v(GC): where m12_gc_sweep_step left off - see its doc comment
; bytes on the free list after the last m12_gc_collect (m12_gc_coalesce
; counts them): a C# program's heap grows when a collection freed little
global m12_gc_last_free
m12_gc_last_free:     dq 0

section .bss
alignb 8
m12_gc_roots_table: resq M12_GC_MAX_ROOTS     ; each entry: address of a slot (not the pointer itself)
; explicit stack for iterative DFS (not recursive). Global with its end: a
; runtime that scans its whole data/bss for roots skips it (stale entries
; of an earlier cycle would keep dead blocks alive)
global m12_gc_worklist
global m12_gc_worklist_end
m12_gc_worklist:    resq M12_GC_MAX_WORKLIST
m12_gc_worklist_end:

section .text

;============================================================
; m12_gc_init - must be called exactly once, before the first register_root/collect
; (e.g., in Kernel.Initialize or equivalent user code).
;============================================================
global m12_gc_init
m12_gc_init:
    mov dword [rel m12_gc_roots_count], 0
    ret

;============================================================
; m12_gc_register_root - registers the address of a memory slot (not the pointer
; itself, but the address of the slot - e.g., a local on the stack or a static
; global), so that each time m12_gc_mark is called it is read from again.
; Uses the same calling convention as the rest of m12_rt_* (first argument in
; ecx - see comment above X64CodeGenerator - not System V rdi/rsi), so it can
; be called from both manual asm and compiled M12 code (extern).
; Input:  ecx = slot address
; Output: eax = 1 success, 0 = root table full (M12_GC_MAX_ROOTS)
;============================================================
global m12_gc_register_root
m12_gc_register_root:
    push rbx
    mov eax, [rel m12_gc_roots_count]
    cmp eax, M12_GC_MAX_ROOTS
    jae .full
    lea rbx, [rel m12_gc_roots_table]
    mov [rbx + rax*8], rcx
    inc eax
    mov [rel m12_gc_roots_count], eax
    mov eax, 1
    jmp .done
.full:
    xor eax, eax
.done:
    pop rbx
    ret

;============================================================
; m12_gc_unregister_root - removes the root table entry whose address == ecx
; (swap-with-last - root order is irrelevant). If ecx is not in the table,
; does nothing (idempotent) - unregistering a root that was already removed
; is not an error.
; Input: ecx = same slot address that was given to register_root
;============================================================
global m12_gc_unregister_root
m12_gc_unregister_root:
    push rbx
    push rsi
    push rdx
    mov edx, [rel m12_gc_roots_count]
    lea rbx, [rel m12_gc_roots_table]
    xor esi, esi
.scan:
    cmp esi, edx
    jae .done
    cmp [rbx + rsi*8], rcx
    je .found
    inc esi
    jmp .scan
.found:
    mov eax, edx
    dec eax
    mov rdx, [rbx + rax*8]
    mov [rbx + rsi*8], rdx
    mov [rel m12_gc_roots_count], eax
.done:
    pop rdx
    pop rsi
    pop rbx
    ret

;============================================================
; m12_gc_root_count - debug/observability helper only (see EmitMarkPhase /
; EmitSweepPhase for the functions that actually matter for correctness).
; Lets callers (e.g. Kernel.Init after RegisterStaticRoots) confirm how many
; roots actually got registered, instead of just hoping.
; Output: eax = current value of m12_gc_roots_count
;============================================================
global m12_gc_root_count
m12_gc_root_count:
    mov eax, [rel m12_gc_roots_count]
    ret

;============================================================
; m12_gc_heap_used - debug/observability only, same as m12_gc_root_count above.
; Returns how far the bump cursor has moved from the base of m12_heap - i.e.
; ""total bytes ever bumped"", NOT ""bytes currently live"" (a block returned to
; m12_free_list by sweep still counts here forever, since the cursor itself
; never moves back - only a later m12_rt_alloc reusing that freed block via
; the free-list path avoids moving the cursor further).
; This is exactly why it's useful as a reclaim check: allocate a batch, note
; this value, run the same batch again - if the second run reuses the
; free-list instead of bumping further, this value won't have grown.
; Output: eax = (m12_heap_cursor - m12_heap_base), low 32 bits
;============================================================
global m12_gc_heap_used
m12_gc_heap_used:
    mov rax, [rel m12_heap_cursor]
    mov rcx, [rel m12_heap_base]
    sub rax, rcx
    ret
");
    }

    public void EmitMarkPhase()
    {
        _sb.Append(@"
;============================================================
; m12_gc_find_block - finds the header of the block that candidate points
; into: either the exact allocation start (object/array, as before), or any
; interior byte address that falls within that block's live data range
; (e.g. an Ldelema result into the middle of an array, or the address of a
; field taken via Ldflda - both real, already-emitted opcodes in
; X64CodeGenerator - not a hypothetical case).
;
; Backward bitmap scan instead of a single exact bit-test: starting at
; candidate's own granule, walks the allocation bitmap backward 64 granules
; (one qword) at a time using bsr, to find the header-start bit nearest to
; (at or before) candidate. Real allocations are small relative to the
; heap, so this terminates almost immediately for the overwhelming common
; case (a candidate inside, or right at the start of, its own small block);
; worst case (one block spanning nearly the whole heap) costs a scan
; proportional to heap_size/64 words - acceptable at today's 1MB heap, the
; same caveat already documented for the O(1) exact-match lookup this
; replaces, at a much bigger heap size.
;
; Whatever header the backward scan lands on is then verified for real,
; against that header's own actual stored size (read fresh from heap, never
; assumed) - this is what correctly rejects a candidate that isn't really
; inside any block (e.g. it landed on an earlier, unrelated block because
; the true owning region is free/unallocated space between two blocks).
;
; The data-range check is deliberately inclusive on both ends
; ([allocPtr, allocPtr+size], not exclusive at the top): this keeps exactly
; the old exact-match behavior for the object case (candidate == allocPtr)
; and the array case (candidate == allocPtr+8, arrRef) including a
; zero-length array (size==8, so arrRef sits exactly at the inclusive upper
; bound), and additionally now accepts a one-past-the-end interior pointer -
; always the safe direction for a conservative GC (more retention, never
; less).
;
; SAFETY: candidate is an arbitrary conservatively-scanned word (a raw int,
; a saved register, uninitialized stack content - see m12_gc_mark's stack
; scan), not guaranteed to be anywhere near the heap. It is bounds-checked
; against [heap_start, heap_cursor) before the bitmap is ever touched, and
; the header found by the backward scan is only ever trusted after its own
; stored size has confirmed candidate genuinely falls inside it.
;
; Input:  eax = candidate (32-bit pointer, zero-extended - per convention of
;         this codebase where all heap pointers fit in the lower 32 bits)
; Output: rax = header address if found, 0 if not
;============================================================
global m12_gc_find_block
m12_gc_find_block:
    push rbx
    push rcx
    push rdx
    push rsi
    push rdi
    push r8
    push r9

    mov ebx, eax                       ; ebx = candidate (since eax gets clobbered)
    cmp ebx, 0
    je .nf                              ; NULL is never a valid block

    mov rcx, [rel m12_heap_base]
    mov rdx, [rel m12_heap_cursor]
    cmp rbx, rcx
    jb .nf
    cmp rbx, rdx
    jae .nf

    ; granule = (candidate - heap_start) / 8 ; word = granule/64 ; bit = granule%64
    mov rsi, rbx
    sub rsi, rcx
    mov rdi, rsi
    shr rdi, 3                         ; rdi = candidate's granule index
    mov r8, rdi
    shr r8, 6                          ; r8 = word index into the bitmap
    mov r9, rdi
    and r9, 63                         ; r9 = bit index within that word

    mov rsi, [rel m12_gc_bitmap_base]
    mov rax, [rsi + r8*8]
    cmp r9, 63
    je .have_first                     ; all 64 bits already at-or-before candidate
    mov ecx, r9d
    inc ecx
    mov rdx, 1
    shl rdx, cl
    dec rdx
    and rax, rdx                       ; keep only bits <= candidate's own bit index
.have_first:
    test rax, rax
    jnz .found_in_word
.back_loop:
    cmp r8, 0
    je .nf                              ; ran off the start of the heap - no header found
    dec r8
    mov rax, [rsi + r8*8]
    test rax, rax
    jnz .found_in_word
    jmp .back_loop

.found_in_word:
    bsr rcx, rax                       ; rcx = highest set-bit index within this word
    mov rdx, r8
    shl rdx, 6
    add rdx, rcx                       ; rdx = header's granule index
    shl rdx, 3                         ; rdx = header's byte offset from heap_start
    add rdx, [rel m12_heap_base]   ; rdx = header address H

    mov r8, [rdx]                      ; r8 = this block's real stored size
    lea rcx, [rdx + M12_GC_HDR_SIZE]   ; rcx = data start (allocPtr)
    add r8, rcx                        ; r8 = data start + size (inclusive upper bound)
    cmp rbx, rcx
    jb .nf                              ; candidate is before this block's data - not inside it
    cmp rbx, r8
    ja .nf                              ; candidate is past this block's real end - not inside it
    mov rax, rdx                       ; found: rax = header address
    jmp .done

.nf:
    xor eax, eax
.done:
    pop r9
    pop r8
    pop rdi
    pop rsi
    pop rdx
    pop rcx
    pop rbx
    ret

;============================================================
; m12_gc_mark_object - for a candidate, if it is actually the header of a used
; unmarked block, marks it and (if space is available) pushes it to the worklist
; for scanning its body.
; Input: eax = candidate
;============================================================
global m12_gc_mark_object
m12_gc_mark_object:
    push rbx
    push rcx
    push rdx
    call m12_gc_find_block              ; rax = header or 0 (eax input remains as it was)
    cmp rax, 0
    je .done
    mov rbx, rax                        ; rbx = header address
    mov ecx, [rbx + 8]
    test ecx, M12_GC_USED
    jz .done                            ; it's in the free-list, not a live object
    test ecx, M12_GC_MARK
    jnz .done                           ; already marked
    or ecx, M12_GC_MARK
    mov [rbx + 8], ecx
    mov eax, [rel m12_gc_worklist_top]
    cmp eax, M12_GC_MAX_WORKLIST
    jae .done                           ; overflow - harmless: m12_gc_mark has a
                                         ; fallback pass that will find and
                                         ; complete this later (see below)
    lea rcx, [rel m12_gc_worklist]
    lea rdx, [rbx + M12_GC_HDR_SIZE]    ; allocPtr of this block
    mov [rcx + rax*8], rdx
    inc eax
    mov [rel m12_gc_worklist_top], eax
.done:
    pop rdx
    pop rcx
    pop rbx
    ret

;============================================================
; m12_gc_scan_object - passes the words of a live block that may hold a
; reference to m12_gc_mark_object, then sets its SCANNED bit.
;
; Which words: the block's layout (docs/EN/GC.md §12), in the high half of its
; header's flag word - an m12_gcl_* record the compiler emitted for the
; newobj / newarr / box / string that made the block:
;   dd stride   0 = one object: each offset is from allocPtr; else an array
;               (its length at allocPtr, its elements from allocPtr+8, this
;               many bytes apart): each offset is within every element
;   dd count, then count dd offsets
; A layout with no offsets (m12_gcl_none: int[], byte[], a string) is not
; scanned at all. No layout (0: the kernel, a block an asm helper made)
; means every 4-byte word is ""maybe a pointer"" (conservative).
; Input: rdi = allocPtr (output of m12_gc_find_block + M12_GC_HDR_SIZE - not
;        necessarily the same value that was sitting in the stack/global, because
;        for arrays arrRef = allocPtr+8)
;============================================================
global m12_gc_scan_object
m12_gc_scan_object:
    push rbx
    push rsi
    push rdi
    push rdx
    push r8
    push r9
    push r10
    push r11
    ; freed (m12_rt_free) since it was marked: its flag word is a free-list
    ; link now - nothing to scan, and OR-ing SCANNED in would corrupt the link
    mov ecx, [rdi - M12_GC_HDR_SIZE + 8]
    test ecx, M12_GC_USED
    jz .scan_skip
    mov ebx, [rdi - M12_GC_HDR_SIZE]    ; size (from the same m12_rt_alloc header)
    mov edx, [rdi - M12_GC_HDR_SIZE + 12]   ; layout, 0 = none
    test edx, edx
    jnz .precise
    xor esi, esi
.loop:
    cmp esi, ebx
    jae .mark_scanned
    mov eax, [rdi + rsi]
    call m12_gc_mark_object
    add esi, 4
    jmp .loop
.precise:
    mov r8d, [rdx]                      ; stride
    mov r9d, [rdx + 4]                  ; offsets
    test r9d, r9d
    jz .mark_scanned
    test r8d, r8d
    jnz .array
    xor esi, esi
.obj_loop:
    cmp esi, r9d
    jae .mark_scanned
    mov eax, [rdx + 8 + rsi*4]
    lea ecx, [eax + 8]
    cmp ecx, ebx
    ja .obj_next                        ; never past the block (a bad layout)
    mov eax, [rdi + rax]
    call m12_gc_mark_object
.obj_next:
    inc esi
    jmp .obj_loop
.array:
    mov eax, [rdi]                      ; length
    imul rax, r8
    lea r10, [rdi + 8]                  ; r10 = this element
    lea r11, [r10 + rax]                ; r11 = end of the elements
    lea rax, [rdi + rbx]
    cmp r11, rax
    jbe .el_loop
    mov r11, rax                        ; never past the block
.el_loop:
    lea rax, [r10 + r8]
    cmp rax, r11
    ja .mark_scanned
    xor esi, esi
.el_off:
    cmp esi, r9d
    jae .el_next
    mov eax, [rdx + 8 + rsi*4]
    mov eax, [r10 + rax]
    call m12_gc_mark_object
    inc esi
    jmp .el_off
.el_next:
    add r10, r8
    jmp .el_loop
.mark_scanned:
    mov rax, rdi
    sub rax, M12_GC_HDR_SIZE
    mov ecx, [rax + 8]
    or ecx, M12_GC_SCANNED
    mov [rax + 8], ecx
.scan_skip:
    pop r11
    pop r10
    pop r9
    pop r8
    pop rdx
    pop rdi
    pop rsi
    pop rbx
    ret

;============================================================
; m12_gc_mark - full mark phase: reads all registered roots, conservatively
; scans the currently active stack, marks every reachable object, and follows
; their bodies with an iterative DFS (not recursive - safer for deep graphs
; on the kernel stack) using m12_gc_worklist.
;
; If the worklist fills up during tracing, no object is incorrectly collected -
; because marking happens before push; only the tracing of its children is
; deferred. The fallback pass below linearly scans the heap looking for blocks
; that are ""marked but not yet scanned"", scans each one, and if those scans
; fill the worklist again, it alternates drain/fallback - this loop is
; guaranteed to terminate because each block is SCANNED at most once.
;
; Conservative stack scanning: explicit root registration (below) covers
; static fields; locals and arguments live on the stack, which is scanned the
; same way m12_gc_scan_object scans a live object's body: every 4-byte-aligned
; slot from here up to the top of the active stack (m12_rt_stack_top) is
; ""maybe a pointer"". A raw int that looks like a block address may cause
; one extra cycle of false retention (safe); a live reference is never
; missed. No stack map and no per-type field map are needed.
;============================================================
global m12_gc_mark
m12_gc_mark:
    push rbx
    push rsi
    push rdi
    mov dword [rel m12_gc_worklist_top], 0

    ; --- Roots ---
    mov ecx, [rel m12_gc_roots_count]
    lea rbx, [rel m12_gc_roots_table]
    xor esi, esi
.roots_loop:
    cmp esi, ecx
    jae .stack_scan
    mov rdi, [rbx + rsi*8]              ; rdi = root slot address
    mov eax, [rdi]                      ; eax = value inside the slot (the pointer itself)
    call m12_gc_mark_object
    inc esi
    jmp .roots_loop

    ; --- Stack (m12_gc_scan_stack: conservative, or precise frames - §14) ---
.stack_scan:
    call m12_rt_gc_extra_roots          ; the runtime's own roots (it keeps rbx/rsi/rdi)
    call m12_rt_stack_top               ; rax = exclusive upper bound of the active stack
    mov rbx, rax
    mov rsi, rsp                        ; deliberately NOT adjusted to skip this
                                         ; function's own saved regs/return address -
                                         ; scanning a few extra words that aren't real
                                         ; user locals is harmless (same safe-false-
                                         ; retention tradeoff as everywhere else here),
                                         ; and trying to trim them precisely would only
                                         ; add fragile assumptions about this function's
                                         ; own prologue for no real benefit.
    call m12_gc_scan_stack              ; every word of [rsi, rbx) that may be a reference

.drain:
    mov eax, [rel m12_gc_worklist_top]
    cmp eax, 0
    je .fallback_pass
    dec eax
    mov [rel m12_gc_worklist_top], eax
    lea rdi, [rel m12_gc_worklist]
    mov rdi, [rdi + rax*8]
    call m12_gc_scan_object
    jmp .drain

.fallback_pass:
    xor ebx, ebx                        ; ebx = found_any in this pass (0/1)
    mov rsi, [rel m12_heap_base]
.fb_loop:
    mov rax, [rel m12_heap_cursor]
    cmp rsi, rax
    jae .fb_pass_done
    mov ecx, [rsi + 8]
    mov eax, ecx
    and eax, (M12_GC_USED | M12_GC_MARK | M12_GC_SCANNED)
    cmp eax, (M12_GC_USED | M12_GC_MARK)
    jne .fb_next
    lea rdi, [rsi + M12_GC_HDR_SIZE]
    call m12_gc_scan_object
    mov ebx, 1
.fb_next:
    mov eax, [rsi]
    add rsi, M12_GC_HDR_SIZE
    add rsi, rax
    jmp .fb_loop
.fb_pass_done:
    cmp ebx, 0
    je .mark_done
    jmp .drain                          ; scans in this pass may have filled the
                                         ; worklist - drain first, then another
                                         ; fallback pass
.mark_done:
    pop rdi
    pop rsi
    pop rbx
    ret
");
    }

    public void EmitSweepPhase()
    {
        _sb.Append(@"
;============================================================
; m12_gc_sweep_start / m12_gc_sweep_step - incremental sweep.
;
; Why incremental: a plain linear sweep over the whole heap is O(total heap
; size ever bumped), not O(live data) - see m12_gc_heap_used's doc comment for
; why that only ever grows. Doing that in one shot inside a timer-IRQ handler
; (interrupt gate -> IF stays 0 the whole time, see idt.asm's set_idt_entry)
; means every other interrupt is blacked out for however long that scan takes -
; harmless when the heap is small, but growing without bound as it fills.
; Splitting it into fixed-size steps (M12_GC_SWEEP_CHUNK blocks per call,
; driven once per tick - see Scheduler.OnTimerTick) keeps each individual
; blackout small and roughly constant, at the cost of a sweep pass now taking
; several ticks to finish instead of one.
;
; This opens a real hazard incremental collectors always have: an object
; allocated *after* m12_gc_mark already ran for this cycle was never marked,
; so if m12_gc_sweep_step later scans past it, it looks exactly like garbage.
; Fixed with the standard ""allocate black"" write barrier: m12_rt_alloc (see
; runtime.asm) checks m12_gc_sweep_in_progress and, if a sweep is running,
; marks every new block as already-survived instead of just used - so it's
; immune no matter when in the pass it happens to get scanned.
;============================================================
global m12_gc_sweep_start
m12_gc_sweep_start:
    mov rax, [rel m12_heap_base]
    mov [rel m12_gc_sweep_cursor], rax
    mov dword [rel m12_gc_sweep_in_progress], 1
    ret

;============================================================
; m12_gc_sweep_step - advances the sweep by up to M12_GC_SWEEP_CHUNK blocks
; from where it left off (m12_gc_sweep_cursor). Safe to call even when no
; sweep is in progress (returns 0 immediately, does nothing) - Scheduler calls
; this unconditionally every tick.
;
; Coalescing: as this walks the heap left-to-right, it keeps r8 = the
; address of a free block that's still ""growable"" (0 if there isn't one right
; now). When the block about to be reclaimed sits exactly where that growable
; block ends, it's merged into it in place (grow the size field, push nothing
; new onto the free list) instead of becoming a second separate free-list
; entry right next to the first. A survivor or an already-free block breaks
; the run (r8 reset to 0), since whatever comes after it is no longer
; physically adjacent to the old free block.
;
; This is scoped to just one call (r8 always starts at 0, never persisted in
; m12_gc_sweep_cursor or anywhere else across ticks) - deliberately, to avoid
; a real hazard: between two sweep_step calls, a normal m12_rt_alloc can
; reuse exactly the free block a cross-call r8 would still be pointing at, and
; then a later merge into it would silently corrupt a block that's actually
; back in use. Scoping to one call sidesteps that entirely (nothing else runs
; while this function executes), at the cost of occasionally leaving two
; blocks instead of one when a contiguous run of garbage happens to straddle
; an M12_GC_SWEEP_CHUNK boundary - a minor loss, not a correctness issue (see
; m12_rt_free's own forward-coalescing below for the other place fragmentation
; can come from).
;
; Output: eax = 1 only on the call that reaches the end of the heap and
;         therefore finishes this sweep pass (transition, not level - a
;         caller wanting a one-shot ""sweep just finished"" signal, e.g. to log
;         it, can just check for eax == 1). eax = 0 in every other case
;         (nothing was running, or more work remains).
;============================================================
global m12_gc_sweep_step
m12_gc_sweep_step:
    push rbx
    push rcx
    push rsi
    push rdx
    cmp dword [rel m12_gc_sweep_in_progress], 0
    je .not_running
    mov rsi, [rel m12_gc_sweep_cursor]
    xor edx, edx                        ; edx = blocks processed this call
    xor r8, r8                          ; r8 = growable free block, see doc comment above
.loop:
    mov rax, [rel m12_heap_cursor]
    cmp rsi, rax
    jae .finish                         ; reached the end - this pass is done
    cmp edx, M12_GC_SWEEP_CHUNK
    jae .pause                          ; did enough for this tick - remember where and return
    mov eax, [rsi]                      ; size of this block (read it before
                                         ; touching [rsi+8] - reclaim below will
                                         ; overwrite that same cell)
    mov ecx, [rsi + 8]
    test ecx, M12_GC_USED
    jz .breaks_run                      ; already in free-list, leave it alone
    test ecx, M12_GC_MARK
    jnz .survive
    ; garbage - reclaim it, merging into r8's block if it's physically adjacent
    cmp r8, 0
    je .reclaim_fresh
    mov rbx, r8
    add rbx, M12_GC_HDR_SIZE
    add rbx, [r8]
    cmp rbx, rsi
    jne .reclaim_fresh
    add qword [r8], M12_GC_HDR_SIZE
    add qword [r8], rax
    ; Allocation bitmap: rsi's header is now interior bytes of r8's
    ; bigger block - clear its bit. rbx is free to clobber here (already
    ; scratch in this branch, not needed again before .next); rsi/rax must
    ; stay intact (.next uses them to advance the walk).
    mov rbx, rsi
    sub rbx, [rel m12_heap_base]
    shr rbx, 3
    mov rcx, [rel m12_gc_bitmap_base]   ; rcx is scratch here too (the flag word is used)
    btr qword [rcx], rbx
    jmp .next
.reclaim_fresh:
    mov rbx, [rel m12_free_list]
    mov [rsi + 8], rbx
    mov [rel m12_free_list], rsi
    mov r8, rsi
    jmp .next
.survive:
    mov dword [rsi + 8], M12_GC_USED
.breaks_run:
    xor r8, r8
.next:
    add rsi, M12_GC_HDR_SIZE
    add rsi, rax
    inc edx
    jmp .loop
.pause:
    mov [rel m12_gc_sweep_cursor], rsi
    xor eax, eax
    jmp .done
.finish:
    mov dword [rel m12_gc_sweep_in_progress], 0
    mov qword [rel m12_gc_sweep_cursor], 0
    mov eax, 1
    jmp .done
.not_running:
    xor eax, eax
.done:
    pop rdx
    pop rsi
    pop rcx
    pop rbx
    ret
");
    }

    public void EmitFullCollection()
    {
        _sb.Append(@"
;============================================================
; m12_gc_start_cycle - runs mark, then starts (but does not finish) an
; incremental sweep. Used by the periodic path (Scheduler.OnTimerTick calls
; this at the GC_TICKS boundary, then Gc.SweepStep() every tick afterward
; until it finishes) - see m12_gc_sweep_start's doc comment for why sweeping
; itself is spread out while marking is not (mark's cost tracks live-object
; count, which doesn't have the same unbounded-growth problem).
;============================================================
global m12_gc_start_cycle
m12_gc_start_cycle:
    call m12_gc_mark
    call m12_gc_sweep_start
    ret

;============================================================
; m12_gc_collect - a full GC cycle, blocking until completely finished (mark,
; then the entire sweep pass in one call, draining m12_gc_sweep_step in a tight
; loop instead of spreading it across ticks). Same external contract as
; before incremental sweep existed - use this when you specifically want ""one
; call, fully done"" (e.g. Kernel's reclaim self-test); use
; m12_gc_start_cycle + m12_gc_sweep_step instead when spreading the cost over
; time matters (e.g. anything running on the timer-IRQ path).
;============================================================
global m12_gc_collect
m12_gc_collect:
    call m12_gc_mark
    call m12_gc_sweep_start
.drain:
    call m12_gc_sweep_step
    cmp eax, 0
    je .drain
    call m12_gc_coalesce
    ret

;============================================================
; m12_gc_coalesce - rebuild the free list from a walk of the whole heap,
; merging every run of adjacent free blocks into one block.
; Why: the (incremental) sweep only merges blocks that die in the SAME pass,
; next to each other; a block that was already free (an earlier sweep's,
; or a split remainder from m12_rt_alloc) breaks the run, and free blocks
; never merge with each other later. Over many collections the heap turned
; into small free pieces: mid-sized requests failed (OOM) and even an empty
; heap could not satisfy a 16KB array (test gcstress). Stop-the-world only:
; called at the end of m12_gc_collect, when no sweep is in progress and
; nothing allocates concurrently. The walk is the source of truth (a block
; is free iff its USED bit is clear); absorbed blocks lose their bitmap bit.
;============================================================
global m12_gc_coalesce
m12_gc_coalesce:
    push rbx
    push rcx
    push rdx
    push rsi
    push rdi
    push r8
    push r9
    mov qword [rel m12_free_list], 0
    xor r8, r8                          ; head of the current free run, 0 = none
    xor r9, r9                          ; free bytes (m12_gc_last_free)
    mov rdi, [rel m12_gc_bitmap_base]
    mov rsi, [rel m12_heap_base]
    mov rdx, [rel m12_heap_cursor]
.c_loop:
    cmp rsi, rdx
    jae .c_done
    mov rax, [rsi]                      ; size
    lea rbx, [rsi + M12_GC_HDR_SIZE]
    add rbx, rax                        ; rbx = next block
    test qword [rsi + 8], M12_GC_USED
    jnz .c_used
    add r9, rax
    cmp r8, 0
    je .c_newrun
    add r9, M12_GC_HDR_SIZE             ; an absorbed header is free bytes too
    add rax, M12_GC_HDR_SIZE
    add [r8], rax                       ; run head absorbs this block (header too)
    mov rcx, rsi
    sub rcx, [rel m12_heap_base]
    shr rcx, 3
    btr qword [rdi], rcx
    jmp .c_next
.c_newrun:
    mov r8, rsi
    mov rcx, [rel m12_free_list]
    mov [rsi + 8], rcx
    mov [rel m12_free_list], rsi
    jmp .c_next
.c_used:
    xor r8, r8
.c_next:
    mov rsi, rbx
    jmp .c_loop
.c_done:
    mov [rel m12_gc_last_free], r9
    pop r9
    pop r8
    pop rdi
    pop rsi
    pop rdx
    pop rcx
    pop rbx
    ret

;============================================================
; m12_gc_free_bytes - m12_gc_last_free (Gc.FreeBytes()): the bytes the last
; m12_gc_collect left free.
;============================================================
global m12_gc_free_bytes
m12_gc_free_bytes:
    mov rax, [rel m12_gc_last_free]
    ret

;============================================================
; m12_gc_largest_free - size in bytes of the largest free-list block
; (Gc.LargestFree(); diagnostics for fragmentation). Bounded walk.
;============================================================
global m12_gc_largest_free
m12_gc_largest_free:
    push rsi
    push rcx
    push rdx
    xor eax, eax
    xor ecx, ecx
    mov rsi, [rel m12_free_list]
.lf_loop:
    test rsi, rsi
    jz .lf_done
    inc ecx
    cmp ecx, 200000
    ja .lf_done
    mov rdx, [rsi]
    cmp rdx, rax
    jbe .lf_next
    mov rax, rdx
.lf_next:
    mov rsi, [rsi + 8]
    jmp .lf_loop
.lf_done:
    pop rdx
    pop rcx
    pop rsi
    ret

;============================================================
; m12_gc_verify - heap integrity checker, read-only (Gc.Verify()).
; Counts problems:
;   - walking every block from m12_heap_base to m12_heap_cursor: a size that is
;     0, not 8-aligned, or runs past the cursor (the walk stops there);
;   - a block start whose allocation-bitmap bit is clear, or set bitmap
;     bits that are not block starts (total set bits != blocks walked) -
;     m12_gc_find_block trusts that bitmap for every conservative lookup;
;   - a used block (odd next/used word) still carrying MARK/SCANNED bits
;     while no sweep is in progress (every cycle must clear them);
;   - the free list: a node outside the heap, misaligned, not a block
;     start, marked used, or more nodes than blocks (a cycle).
; Output: eax = number of problems (0 = consistent)
;============================================================
global m12_gc_verify
m12_gc_verify:
    push rbx
    push rcx
    push rdx
    push rsi
    push rdi
    push r8
    push r9
    push r10
    mov r10, [rel m12_gc_bitmap_base]
    xor r8d, r8d                        ; problems
    xor r9d, r9d                        ; blocks walked
    mov rsi, [rel m12_heap_base]
    mov rdx, [rel m12_heap_cursor]
.v_walk:
    cmp rsi, rdx
    jae .v_bits
    mov rax, [rsi]                      ; block size
    test rax, rax
    jz .v_broken
    test rax, 7
    jnz .v_broken
    lea rbx, [rsi + M12_GC_HDR_SIZE]
    add rbx, rax                        ; rbx = next block
    cmp rbx, rdx
    ja .v_broken
    mov rcx, rsi
    mov rdi, [rel m12_heap_base]
    sub rcx, rdi
    shr rcx, 3
    bt qword [r10], rcx
    jc .v_bit_ok
    inc r8d                             ; block start not in the bitmap
.v_bit_ok:
    mov rcx, [rsi + 8]
    test ecx, M12_GC_USED
    jz .v_next                          ; free block: this word is the free-list link
    cmp dword [rel m12_gc_sweep_in_progress], 0
    jne .v_next
    cmp ecx, M12_GC_USED                ; (the high half is the block's layout)
    je .v_next
    inc r8d                             ; stray GC bits outside a cycle
.v_next:
    inc r9d
    mov rsi, rbx
    jmp .v_walk
.v_broken:
    inc r8d
    jmp .v_free
.v_bits:
    ; every set bitmap bit below the cursor must be one of the walked block starts
    mov rcx, rdx
    mov rax, [rel m12_heap_base]
    sub rcx, rax
    shr rcx, 3                          ; granules below the cursor
    xor esi, esi
    xor edi, edi                        ; set bits seen
.v_bits_loop:
    cmp rsi, rcx
    jae .v_bits_done
    bt qword [r10], rsi
    jnc .v_bits_next
    inc edi
.v_bits_next:
    inc rsi
    jmp .v_bits_loop
.v_bits_done:
    cmp edi, r9d
    je .v_free
    inc r8d
.v_free:
    mov rsi, [rel m12_free_list]
    xor edi, edi                        ; nodes followed
.v_fl:
    test rsi, rsi
    jz .v_done
    inc edi
    cmp edi, r9d
    ja .v_fl_bad                        ; more nodes than blocks: a cycle or a wild link
    mov rax, [rel m12_heap_base]
    cmp rsi, rax
    jb .v_fl_bad
    cmp rsi, rdx
    jae .v_fl_bad
    test rsi, 7
    jnz .v_fl_bad
    mov rcx, rsi
    sub rcx, rax
    shr rcx, 3
    bt qword [r10], rcx
    jnc .v_fl_bad
    test qword [rsi + 8], M12_GC_USED
    jnz .v_fl_bad
    mov rsi, [rsi + 8]
    jmp .v_fl
.v_fl_bad:
    inc r8d                             ; stop following a bad list
.v_done:
    mov eax, r8d
    pop r10
    pop r9
    pop r8
    pop rdi
    pop rsi
    pop rdx
    pop rcx
    pop rbx
    ret
");
    }

    /// <summary>
    /// (GC pipeline wiring): auto-generated per-unit function that registers
    /// every static field of this compilation unit whose type is actually a
    /// heap-managed reference (GcRefKind.Object/Array - see ResolveTypeSize in
    /// Program.cs) as a GC root, via repeated calls to m12_gc_register_root
    /// (defined above, same file, so no extern needed for it) - then sets
    /// m12_gc_ready (owned by runtime.asm, see its doc comment) to 1, since
    /// this is the exact point at which every root this collector needs
    /// actually exists.
    ///
    /// Why this is necessary (not just a nicety): with zero roots registered,
    /// m12_gc_mark finds nothing reachable, and m12_gc_collect's sweep would
    /// then free every single live block on the heap - including the "permanent"
    /// arrays this OS allocates once at Initialize() time and never expects to
    /// lose (e.g. Process.Cr3, VFS.fileUsed, Ipc.MailData, Scheduler.ReadyQueue).
    /// Calling m12_gc_collect for real without this would corrupt kernel state
    /// on the very first cycle. This function must therefore be called once
    /// (after m12_gc_init, and after every subsystem that owns one of these
    /// fields has already run its Initialize()) before m12_gc_collect is ever
    /// called for real - see Gc.RegisterStaticRoots() in Kernel/GC.cs and its
    /// call site in Kernel.Init(). m12_gc_ready is what lets m12_rt_alloc's
    /// OOM-triggered collect (see runtime.asm) know it's safe to do so on its
    /// own, without anyone having to call Collect()/StartCycle() first.
    ///
    /// This covers static fields only; locals and arguments are found by
    /// m12_gc_mark's conservative stack scan, and anything else (a reference
    /// held only in raw memory) is registered with
    /// m12_gc_register_root/unregister_root.
    /// </summary>
    /// <summary>
    /// The heap layouts the unit's newobj / newarr / box sites store in their
    /// blocks (Program.cs GcLayoutOfClass / GcLayoutOfArray / GcLayoutOfBox;
    /// format: m12_gc_scan_object). m12_gcl_none (no reference at all - also
    /// what the runtime's string helpers store) always exists.
    /// </summary>
    public void EmitLayouts(IReadOnlyDictionary<string, (int Stride, int[] Offsets)> layouts)
    {
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine("; ==== GC heap layouts: which words of a block may hold a reference (m12_gc_scan_object) ====");
        sb.AppendLine("section .rodata");
        sb.AppendLine("align 4");
        if (!layouts.ContainsKey("m12_gcl_none"))
        {
            sb.AppendLine("global m12_gcl_none");
            sb.AppendLine("m12_gcl_none: dd 0, 0");
        }
        foreach (var (label, (stride, offsets)) in layouts)
        {
            sb.AppendLine($"global {label}");
            sb.Append($"{label}: dd {stride}, {offsets.Length}");
            foreach (int o in offsets)
                sb.Append($", {o}");
            sb.AppendLine();
        }
        _sb.Append(sb);
    }

    /// <summary>
    /// m12_gc_scan_stack (m12_gc_mark): rsi = the lowest word, rbx = the
    /// stack's top (exclusive); marks every word of [rsi, rbx) that may hold
    /// a reference. precise false: every 4-byte word (conservative).
    /// Otherwise (docs/EN/GC.md §14-15) the frames of compiled methods are read
    /// precisely. Each frame is found on the rbp chain, and its method by
    /// the return address its callee saved: the frame table (each linked
    /// method's entry start, end, m12_fmap_label in section m12_frames,
    /// X64CodeGenerator.EmitFrameMap; the linker script puts them between
    /// m12_gc_frames_start and m12_gc_frames_end). Its argument and declared-local words
    /// are read only where their type may hold a reference. Every other word
    /// stays conservative: the innermost frame (its method is unknown),
    /// assembly frames, the evaluation stack, temporaries, struct copies, and
    /// a frame overlapping the one below it. A word is left out only when its
    /// declared type certainly holds no reference, the rule of the heap
    /// layouts (§12).
    /// m12_gc_stack_info(what): 0 the frames read precisely by the last scan,
    /// 1 the words left out since boot.
    /// </summary>
    public void EmitStackScan(bool precise)
    {
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine("; ==== GC stack scan (m12_gc_mark) ====");
        sb.AppendLine("%define M12_GC_MAX_FRAMES 256        ; frames recorded per scan (the rest: conservative)");
        sb.AppendLine("section .bss");
        sb.AppendLine("alignb 8");
        sb.AppendLine("m12_gc_words_skipped: resq 1");
        sb.AppendLine("m12_gc_precise_frames_last: resd 1");
        if (precise)
        {
            sb.AppendLine("alignb 8");
            sb.AppendLine("m12_gc_fr_base: resq M12_GC_MAX_FRAMES");
            sb.AppendLine("m12_gc_fr_map: resq M12_GC_MAX_FRAMES");
        }
        sb.AppendLine("section .text");
        sb.AppendLine("global m12_gc_stack_info");
        sb.AppendLine("m12_gc_stack_info:                  ; ecx = what");
        sb.AppendLine("    mov eax, [rel m12_gc_precise_frames_last]");
        sb.AppendLine("    cmp ecx, 1");
        sb.AppendLine("    jne .r");
        sb.AppendLine("    mov rax, [rel m12_gc_words_skipped]");
        sb.AppendLine(".r:");
        sb.AppendLine("    ret");
        if (!precise)
        {
            sb.Append(@"
global m12_gc_scan_stack
m12_gc_scan_stack:                      ; conservative: every 4-byte word
    cmp rsi, rbx
    jae .done
    mov eax, [rsi]
    call m12_gc_mark_object
    add rsi, 4
    jmp m12_gc_scan_stack
.done:
    ret
");
            _sb.Append(sb);
            return;
        }
        sb.AppendLine("extern m12_gc_frames_start, m12_gc_frames_end");
        sb.Append(@"
global m12_gc_scan_stack
m12_gc_scan_stack:
    push r12
    push r13
    push r14
    push r15
    ; 1. the frames whose method is known, on the rbp chain (in address
    ; order: each caller's frame is above its callee's)
    xor r12d, r12d                      ; frames recorded
    mov r13, rbp                        ; a frame; its own method is not known here
.walk:
    cmp r12d, M12_GC_MAX_FRAMES
    jae .walked
    cmp r13, rsi
    jb .walked
    test r13, 7
    jnz .walked
    lea rax, [r13 + 16]
    cmp rax, rbx
    ja .walked
    mov r14, [r13]                      ; the caller's frame
    cmp r14, r13
    jbe .walked
    test r14, 7
    jnz .walked
    lea rax, [r14 + 16]
    cmp rax, rbx
    ja .walked
    mov rax, [r13 + 8]                  ; the return address: in the caller's code
    call m12_gc_frame_map               ; rax = the caller's frame map, 0 = not listed
    test rax, rax
    jz .walk_next
    lea rcx, [rel m12_gc_fr_base]
    mov [rcx + r12*8], r14
    lea rcx, [rel m12_gc_fr_map]
    mov [rcx + r12*8], rax
    inc r12d
.walk_next:
    mov r13, r14
    jmp .walk
.walked:
    mov [rel m12_gc_precise_frames_last], r12d
    ; 2. the words from rsi up: conservative, except the precise words of
    ; each recorded frame
    xor r13d, r13d                      ; the next recorded frame
.frame:
    cmp r13d, r12d
    jae .tail
    lea rcx, [rel m12_gc_fr_base]
    mov r14, [rcx + r13*8]              ; F: the frame's rbp
    lea rcx, [rel m12_gc_fr_map]
    mov r15, [rcx + r13*8]              ; its map: dd low words, high words; then the bits
    inc r13d
    mov eax, [r15]
    shl rax, 3
    mov rdi, r14
    sub rdi, rax                        ; the low region: [F - 8 * low, F)
    cmp rdi, rsi
    jb .frame                           ; overlaps what was scanned: left conservative
    call .cons                          ; [rsi, rdi)
    mov ecx, [r15]                      ; the word at F - 8(j+1) is bit j
.low:
    test ecx, ecx
    jz .low_done
    dec ecx
    bt dword [r15 + 8], ecx
    jnc .low_skip
    mov eax, [rsi]
    call m12_gc_mark_object
    mov eax, [rsi + 4]
    call m12_gc_mark_object
    jmp .low_next
.low_skip:
    add qword [rel m12_gc_words_skipped], 1
.low_next:
    add rsi, 8
    jmp .low
.low_done:
    lea rdi, [r14 + 16]                 ; the saved rbp and the return address
    call .cons
    mov ecx, [r15 + 4]                  ; the stack-passed arguments: the word at
    mov edx, [r15]                      ; F + 16 + 8j is bit low + j
.high:
    test ecx, ecx
    jz .frame
    lea rax, [rsi + 8]
    cmp rax, rbx
    ja .frame
    bt dword [r15 + 8], edx
    jnc .high_skip
    mov eax, [rsi]
    call m12_gc_mark_object
    mov eax, [rsi + 4]
    call m12_gc_mark_object
    jmp .high_next
.high_skip:
    add qword [rel m12_gc_words_skipped], 1
.high_next:
    add rsi, 8
    inc edx
    dec ecx
    jmp .high
.tail:
    mov rdi, rbx
    call .cons
    pop r15
    pop r14
    pop r13
    pop r12
    ret
.cons:                                  ; every 4-byte word of [rsi, rdi)
    cmp rsi, rdi
    jae .cons_done
    mov eax, [rsi]
    call m12_gc_mark_object
    add rsi, 4
    jmp .cons
.cons_done:
    ret

; m12_gc_frame_map: rax = a code address -> rax = the frame map of the
; linked method whose code holds it, 0 = none (a linear search: a few
; thousand entries, a few dozen frames, once per cycle)
m12_gc_frame_map:
    push rcx
    push rdx
    lea rcx, [rel m12_gc_frames_start]
    lea rdx, [rel m12_gc_frames_end]
.fm_loop:
    cmp rcx, rdx
    jae .fm_none
    cmp rax, [rcx]
    jb .fm_next
    cmp rax, [rcx + 8]
    jae .fm_next
    mov rax, [rcx + 16]
    pop rdx
    pop rcx
    ret
.fm_next:
    add rcx, 24
    jmp .fm_loop
.fm_none:
    xor eax, eax
    pop rdx
    pop rcx
    ret
");
        _sb.Append(sb);
    }

    public void EmitStaticRootRegistration(string unitTag, IReadOnlyList<string> staticRootLabels)
    {
        // The root table is fixed (M12_GC_MAX_ROOTS): a unit whose own static
        // roots alone exceed it can never run correctly - a compile error, not
        // a root silently missing at run time.
        if (staticRootLabels.Count > MaxRoots)
            throw new InvalidOperationException(
                $"GC: unit '{unitTag}' has {staticRootLabels.Count} heap-managed static fields, more than the root table holds ({MaxRoots}, M12_GC_MAX_ROOTS)");
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine($"; ==== GC static-root registration for unit '{unitTag}' - auto-generated, one lea+call per heap-managed static field ====");
        sb.AppendLine("section .text");
        sb.AppendLine("extern m12_gc_ready");
        sb.AppendLine("extern m12_rt_gc_roots_full");
        // a root may be `label+offset` (an object reference inside a
        // struct-typed static) - extern names only the label itself
        foreach (var label in staticRootLabels.Select(l => l.Split('+')[0]).Distinct())
            sb.AppendLine($"extern {label}");
        sb.AppendLine($"global m12_gc_register_static_roots_{unitTag}");
        sb.AppendLine($"m12_gc_register_static_roots_{unitTag}:");
        // rcx is caller-clobbered per this codebase's own convention (ecx carries
        // arg0 into every m12_rt_*/m12_gc_* call) - nothing here needs saving.
        foreach (var label in staticRootLabels)
        {
            sb.AppendLine($"    lea rcx, [rel {label}]");
            sb.AppendLine("    call m12_gc_register_root");
            // 0 = the table is full (roots registered at run time count too):
            // never go on with a static that is not a root
            sb.AppendLine("    test eax, eax");
            sb.AppendLine("    jz m12_rt_gc_roots_full");
        }
        sb.AppendLine("    mov dword [rel m12_gc_ready], 1");
        sb.AppendLine("    ret");
        _sb.Append(sb);
    }
}