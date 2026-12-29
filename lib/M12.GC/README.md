# M12.GC - the garbage collector library

The heap's allocator and the Mark & Sweep collector, the same code for the kernel and for every C# program. It is a library, not a process: each side links its own copy and has its own heap. How the collector works: `docs/GC.md`.

| File | Contents |
|---|---|
| `X64/gc_core.asm` | the collector: roots, stack scan (precise frames, conservative elsewhere), mark, incremental sweep, coalescing, `m12_gc_verify` |
| `X64/gc_roots.asm` | `m12_gc_register_static_roots`: gives the collector the unit's table |
| `X64/gc_alloc.asm` | `m12_rt_alloc`, `m12_rt_free`, `m12_rt_collect` |
| `Gc.cs` | `M12.Runtime.Gc`, the C# side; compiled as source into `M12.Kernel` and `M12.User` (every method is a compiler intrinsic) |
| `abi/GcABI.inc` | the record formats shared with the compiler and the hosts, and their version |

## What the host supplies

The kernel: `os/M12.Kernel/Runtime/runtime.asm`. A C# program: `os/M12.User/Runtime/user_gc_runtime.asm`.

| Symbol | Meaning | Kernel | C# program |
|---|---|---|---|
| `m12_heap_base`, `m12_heap_cursor`, `m12_heap_end` (dq) | the heap and its bump pointer | fixed (`.kheap`) | 0 until the first allocation, then mapped and grown |
| `m12_gc_bitmap_base` (dq) | the allocation bitmap, one bit per 8 bytes | in `.bss` | below the heap, grows with it |
| `m12_heap_zeroed` (dd) | 1: memory past the cursor reads zero | 0 | 1 (fresh pages) |
| `m12_rt_heap_more` | a request does not fit. `ecx` = earlier calls for it, `rbx` = its size; returns `eax` 1 = try again, 0 = no memory | one collection | map the heap; collect, and grow when less than half came back; grow |
| `m12_rt_stack_top` | the top of the running stack | the CPU's idle stack or RSP0 | the running thread's `TCB_STACK_TOP` |
| `m12_rt_gc_extra_roots` | roots beyond the registered ones | none | data, bss, the sbrk heap; the other threads' registers, stacks, TCBs and `[ThreadStatic]` fields |
| `m12_rt_gc_lock`, `m12_rt_gc_unlock` | one thread at a time in the heap; every register is kept | nothing (the kernel's own lock) | a futex mutex, skipped while there was only one thread |
| `m12_rt_gc_stop_world`, `m12_rt_gc_resume_world` | around marking; every register is kept | nothing | `SYS_THREAD_CTL` `TC_STOP` / `TC_RESUME` (docs/Threads.md) |

## What the compiler supplies

M12AOT emits data only, never collector code (`build.sh` refuses a unit that does):

- `m12_gc_layouts_<unit>.asm`: the layouts `m12_gcl_*`, and a reference to `m12_gc_abi_<version>`. A unit compiled for another version of `GcABI.inc` does not link.
- `m12_gc_roots_<unit>.asm`: `m12_gc_static_roots`, the table of the static words that hold a reference (a count, then addresses). `gc_roots.asm` names it. Only the kernel calls that; a program that does not call it links neither.
- a frame map with every method (section `m12_frames`).

## Another CPU

`X64/` holds everything that is x64. Another architecture is a folder next to it with the same symbols; `Gc.cs` and the contract above stay.
