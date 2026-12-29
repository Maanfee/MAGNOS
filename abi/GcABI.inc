; ============================================================
; M12 ABI contract - GcABI
; ============================================================
; What the garbage collector library (lib/M12.GC/X64), its hosts (the
; kernel's runtime.asm, the programs' user_gc_runtime.asm) and the compiler
; (the layouts and frame maps it emits: GcMetadataGenerator.cs,
; X64CodeGenerator.EmitFrameMap) must agree on. C#: M12.Abi.GcABI.<NAME>.
%ifndef ABI_GC_ABI_INC
%define ABI_GC_ABI_INC

; The contract's version: the library defines m12_gc_abi_<version> and every
; unit's GC data refers to it, so a library and a compiler of different
; versions do not link. Add 1 whenever anything below changes meaning.
; 2: the size is a dword, GC_HDR_SYNC follows it.
; 3 (64-bit plan step 4.7): a reference is a whole qword (the
; programs' heap is above 128 GB); GC_HDR_SYNC holds the sync object's offset
; from m12_heap_base, not its address.
; 4: a unit's static roots are a table (GC_ROOTS_*), no longer code.
%define GC_ABI_VERSION 4

; A heap block: a 4-byte size (of the data), the block's sync object, then the flag word at +8 (a free
; block: its free-list link, bit 0 clear), then the data the program sees.
%define GC_HDR_SIZE 16
; dd: the object a Monitor keeps for this one (its lock and its waiters -
; M12.CoreLib/Threading/Monitor.cs) as its offset from m12_heap_base
; (ThreadRuntime.SyncBase; the heap is smaller than 4 GB), 0 = none. A
; reference: marked with the block. Zero in a new block; meaningless in a free one.
%define GC_HDR_SYNC 4
; offset of the block's layout (m12_gcl_*, 0 = none): the flag word's high half
%define GC_HDR_LAYOUT 12
; flag: the block is in use
%define GC_USED 1
; flag: reached by the running mark phase
%define GC_MARK 2
; flag: its body was already scanned for references
%define GC_SCANNED 4

; A layout: dd stride, count, then count offsets. Stride 0: one object, the
; offsets from its start; else an array, the offsets within each element.
%define GC_LAYOUT_STRIDE 0
%define GC_LAYOUT_COUNT 4
%define GC_LAYOUT_OFFSETS 8
; an array's elements begin here (its length is at 0)
%define GC_ARRAY_DATA 8

; An entry of the frame table (section m12_frames): the method's start, its
; end, its frame map.
%define GC_FRAME_START 0
%define GC_FRAME_END 8
%define GC_FRAME_MAP 16
%define GC_FRAME_SIZE 24
; A frame map: dd low words, high words, then one bit a word
%define GC_MAP_LOW 0
%define GC_MAP_HIGH 4
%define GC_MAP_BITS 8

; A unit's static roots (m12_gc_static_roots): dq count, then the address of
; every static word that holds a reference. The collector reads this table
; itself, whatever its length.
%define GC_ROOTS_COUNT 0
%define GC_ROOTS_DATA 8

; the roots registered at run time (Gc.RegisterRoot) the library has room for
%define GC_MAX_ROOTS 256

%endif
