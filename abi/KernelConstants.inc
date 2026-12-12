; ============================================================
; M12 ABI contract - KernelConstants
; ============================================================
; THE single definition of these values. NASM includes this file directly
; (%include "KernelConstants.inc"); the C# projects get them as
; M12.Abi.KernelConstants.<NAME>, generated at build time from this file by
; abi/Abi.targets. Never repeat a value from here anywhere else - reference
; the name. Format rules: see abi/README.md.
%ifndef ABI_KERNEL_CONSTANTS_INC
%define ABI_KERNEL_CONSTANTS_INC

; Process slots (docs/EN/ProcessList.md): the kernel works by slot, an index -
; a process's identity is its Pid. There is no process table size any more:
; SLOTS_AT_BOOT slots are made at boot, more on demand (Process.GrowSlots,
; doubling - Process.SlotCap) up to SLOT_LIMIT.
%define SLOTS_AT_BOOT 32
; SLOT_LIMIT: the most slots at once (processes + threads) - what the address
; layout reserves: the kernel-stack window and the machine-area table are
; sized by it, and so are the small per-slot index tables (scheduler, wait
; queues, the VFS server's).
%define SLOT_LIMIT 1024
; CPUs (docs/EN/SmpPlan.md): the most the kernel keeps per-CPU state for (the
; MADT may list more: the rest are not used)
%define CPU_LIMIT 64
; The machine-area table (process.asm): one 8-byte entry per slot, the
; physical (identity-mapped) address of the slot's machine area - one frame
; with its saved registers (CTX_*), FS base and FPU image - 0 = none.
; SLOT_LIMIT * 8 bytes, reserved by Memory.Initialize, just below the
; kernel-stack window.
%define MACHINE_AREA_TABLE 0x5FFE000
; offsets inside a machine area
%define AREA_FSBASE 144
%define AREA_FPU 256
; shared-memory objects in the whole system (SHM.MAX_SHM; 16 until 2026-11-28):
; every RPC channel is one (FAT32, RAMFS, BLOCK, the disk server and driver,
; the network, the console ...). At most 64: a handle keeps the object in 6
; bits (SHM.HandleIdBits). Each holds up to 64 KiB of frames while it lives.
%define SHM_LIMIT 64
; fds per process: the VFS server's fd table grows on demand up to this
; (FileDescriptorTable.cs - EMFILE past it); what LAL prlimit64(RLIMIT_NOFILE)
; reports. A power of two (an fd slot index is (owner << 12) | fd).
%define FD_LIMIT 4096

; Physical memory boot.asm identity-maps: 64 PDPT entries x 1GB = 64GB.
; Paging.IdentityMapPdptEntries / Memory.MaxPhysMemSize depend on it.
%define IDENTITY_MAP_PDPT_ENTRIES 64

; Guarded per-slot kernel stacks (KernelStacks.cs, isr.asm's page-fault
; panic): a 2MB-aligned window, one KSTACK_SLOT_SIZE slot per slot -
; SLOT_LIMIT * KSTACK_SLOT_SIZE bytes (16 page tables, shared by every
; address space).
%define KSTACK_WINDOW_BASE 0x6000000
%define KSTACK_WINDOW_SIZE 0x2000000
%define KSTACK_SLOT_SIZE 0x8000

; Page / large-page sizes.
%define PAGE_SIZE 4096
%define HUGE_PAGE_SIZE 0x200000

%endif
