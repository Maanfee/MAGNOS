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
; boot modules after it must stay below the frame metadata at 8 MB. 32 MB:
; the per-slot tables up to SLOT_LIMIT (docs/EN/ProcessList.md step 6) with room
; to double. Right after the kernel-stack window (KernelConstants.inc);
; Memory.Initialize reserves it.
%define KERNEL_HEAP_BASE 0x8000000
%define KERNEL_HEAP_SIZE 0x2000000

; user process address space (AddressSpace.cs, every user ELF's link
; address, the ELF loader's image window)
%define USER_IMAGE_BASE 0x20000000
%define USER_HEAP_BASE 0x28000000
; USER_HEAP_MAX_SIZE: 384 MiB - the heap reaches the end
; of the user pointer range (UserAccess.UserPtrMax, 1 GB)
%define USER_HEAP_MAX_SIZE 0x18000000
%define USER_STACK_BASE 0x3F00000
; USER_STACK_SIZE: 1 MiB a process (GNU programs need it: coreutils keep
; 256 KB I/O buffers on the stack)
%define USER_STACK_SIZE 0x100000
%define SHM_BASE 0x10000000
%define SHM_SLOT_SIZE 0x10000
; SHM_MAX_ATTACH: shm attach slots of one process (AddressSpace.ShmMaxAttachPerProc);
; each RPC channel is one on both ends - VFS.ELF alone holds 3 (FAT32, RAMFS,
; the disk server). Was 4 until 2026-11-28.
%define SHM_MAX_ATTACH 8
; MMAP_WINDOW_SIZE: from the end of the SHM window up to USER_IMAGE_BASE,
; ~256 MiB (0xFF80000: 0x10080000 to 0x20000000)
%define MMAP_WINDOW_SIZE (USER_IMAGE_BASE - SHM_BASE - SHM_MAX_ATTACH * SHM_SLOT_SIZE)
; the GC heap of a C# program (user_gc_runtime.asm), at the top of the mmap
; window (mmap fills it from the bottom): the heap grows up from its base by
; SYS_MMAP_FIXED, up to USER_GC_HEAP_MAX; its allocation bitmap (1 bit per
; 8 bytes, at most 2 MiB) right below it grows with it
%define USER_GC_BITMAP_BASE 0x17E00000
%define USER_GC_HEAP_BASE 0x18000000
%define USER_GC_HEAP_MAX 0x7000000

%endif
