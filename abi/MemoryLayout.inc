; ============================================================
; M12 ABI contract - MemoryLayout
; ============================================================
; Physical and virtual addresses shared by the kernel (C#), the boot code,
; the linker scripts (build.sh passes these to ld) and the ELF loader.
; C#: M12.Abi.MemoryLayout.<NAME>. Linker-relevant values must stay plain
; numbers (build.sh reads them without evaluating expressions).
%ifndef ABI_MEMORY_LAYOUT_INC
%define ABI_MEMORY_LAYOUT_INC

; kernel image (linker.ld)
%define KERNEL_LOAD_ADDR 0x100000
; The kernel's C# heap (runtime.asm m12_heap): its own linker section and ELF
; segment here (build/linker.ld), not in the image's .bss - the image and the
; boot modules after it must stay below the frame metadata at 8 MB. 64 MB: the
; per-slot tables up to SLOT_LIMIT
; (docs/EN/ProcessList.md step 6) - the VMA rows alone are slots x rows x 20
; bytes, 20 MB at 1024 x 1024 since a row's start and end are 64-bit - with
; room for the old copy while one grows. Right after the kernel-stack window
; (KernelConstants.inc); Memory.Initialize reserves it.
%define KERNEL_HEAP_BASE 0x8000000
%define KERNEL_HEAP_SIZE 0x4000000

; user process address space (AddressSpace.cs, every user ELF's link
; address, the ELF loader's image window)
%define USER_IMAGE_BASE 0x20000000
; USER_IMAGE_LIMIT: an image ends below it (the ELF loader's window). Up to
; USER_LOW_END (1 GB) the low window is the process's (AddressSpace.Create
; leaves those 2 MB pages to it, Memory.Initialize keeps their frames) -
; [USER_IMAGE_LIMIT, USER_LOW_END) is empty: nothing is
; mapped there.
%define USER_IMAGE_LIMIT 0x28000000
%define USER_LOW_END 0x40000000
; the sbrk heap (Process.Sbrk; the LAL's brk, M12.User Heap.cs): in the high
; window, 48 GiB past its base (the plain mmap passes over
; it, MAP_FIXED there is ENOMEM - VMA.InHeapReserve); USER_HEAP_MAX_SIZE
; 8 GiB (it was 384 MiB at 0x28000000, below 1 GB). C# long.
%define USER_HEAP_BASE 0x2C00000000
%define USER_HEAP_MAX_SIZE 0x200000000
%define USER_STACK_BASE 0x3F00000
; USER_STACK_SIZE: 1 MiB a process (GNU programs need it: coreutils keep
; 256 KB I/O buffers on the stack)
%define USER_STACK_SIZE 0x100000
; SHM_BASE: the shm attach window - in the high window right after the sbrk
; heap's 8 GiB (0x2E00000000):
; one reserve with the heap that no VMA row takes
; (VMA.HeapReserveEnd). Its addresses are whole (nint) in every program. C# long.
%define SHM_BASE (USER_HEAP_BASE + USER_HEAP_MAX_SIZE)
%define SHM_SLOT_SIZE 0x10000
; SHM_MAX_ATTACH: shm attach slots of one process (AddressSpace.ShmMaxAttachPerProc);
; each RPC channel is one on both ends - VFS.ELF alone holds 3 (FAT32, RAMFS,
; the disk server).
%define SHM_MAX_ATTACH 8
; MMAP_BASE / MMAP_WINDOW_SIZE: the low mmap window, from 0x10080000 up to
; USER_IMAGE_BASE, ~256 MiB (0xFF80000); 0x10000000-0x10080000 is
; unused.
%define MMAP_BASE 0x10080000
%define MMAP_WINDOW_SIZE (USER_IMAGE_BASE - MMAP_BASE)
; USER_HIGH_BASE / USER_HIGH_SIZE: the high mapping window (64-bit plan step
; 4.3): 64 GiB from 128 GiB - past the kernel's identity map (64 GiB, PDPT
; entries 0-63), inside PML4 entry 0 (512 GiB, the only one the kernel's
; walkers read). Its PDPT entries (128-191) are each address space's own,
; made on first use. C# long.
%define USER_HIGH_BASE 0x2000000000
%define USER_HIGH_SIZE 0x1000000000
; the GC heap of a C# program (user_gc_runtime.asm), in the high window 32 GiB
; past its base (64-bit plan step 4.7; the plain mmap fills the window from
; the bottom): the heap grows up from its base by SYS_GC_MAP, up to
; USER_GC_HEAP_MAX; its allocation bitmap (1 bit per 8 bytes, at most 2 MiB)
; right below it grows with it. A reference is a whole qword (GcABI 3).
; C# long.
%define USER_GC_BITMAP_BASE 0x27FFE00000
%define USER_GC_HEAP_BASE 0x2800000000
%define USER_GC_HEAP_MAX 0x7000000

%endif
