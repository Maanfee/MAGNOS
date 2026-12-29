# M12 ABI contract

Every value that more than one side of M12 must agree on — C# kernel/user
code, hand-written NASM, the linker scripts, the syscall ABI, the ELF loader —
is written down **once**, here. Nothing else may hold its own copy.

| File | Contents | Read by |
|---|---|---|
| `KernelConstants.inc` | `MAX_PROCESSES`, identity-map size, kernel-stack window, page sizes | `process.asm`, `boot.asm`, `isr.asm`; C# `Process`, `Paging`, `Memory`, `KernelStacks` |
| `ProcessContext.inc` | saved-context slot layout (`CTX_*`), GDT selectors | `process.asm`, `gdt.asm`, `idt.asm` |
| `MemoryLayout.inc` | kernel load address, user address-space windows | `build.sh` (linker scripts), C# `AddressSpace`, `VmaDevice`, `ElfFuzz` |
| `GcABI.inc` | the garbage collector's record formats (block header, layouts, static roots, frame maps) and its version | `lib/M12.GC/X64/*.asm`, `runtime.asm`, `user_gc_runtime.asm`; C# M12AOT (`GcMetadataGenerator`). `X64CodeGenerator.EmitFrameMap` writes the frame maps in this order - change both together, and `GC_ABI_VERSION` |
| `ObjectABI.inc` | the layouts of objects, type descriptors, arrays, strings, delegates and exceptions | C# M12AOT (`CodeGen/ObjectLayout.cs`: `ObjectModel`, the backend), `M12.CoreLib` (`Bcl`, `Reflection`) |
| `ReflectionABI.inc` | the reflection tables: a type, its methods, parameters, fields and properties; their flags and the value kinds | C# M12AOT (`Metadata/ReflectionTables.cs`, `ReflectionMetadataCollector.cs`), `M12.CoreLib/Reflection` |
| `ThreadABI.inc` | a C# thread's control block (`TCB_*`, at fs:0) and the `SYS_THREAD_CTL` operations | `user_sys.asm`, `user_gc_runtime.asm`; C# M12AOT, `M12.CoreLib/Threading`, `NativeThread.cs` |
| `SyscallABI.inc` | syscall numbers, errno, open/mmap/prot flags, capabilities, signals, sub-op codes of the driver/diagnostic syscalls | `user_sys.asm`, C# `Syscall`, `Sys`, `Capability`, `UserDriver`, ... |

## How each side reads it

- **NASM**: `%include "SyscallABI.inc"` (the build stages `abi/*.inc` next to
  the asm files: `build/Check-Deterministic.ps1`, the Bootstrapper's
  "Copy to WSL").
- **C#**: `abi/Abi.targets` (imported by `M12.Kernel.csproj`,
  `M12.AOT.csproj`, `CompilerTests.Host.csproj` and
  `M12.User.csproj`) generates `obj/AbiContract.g.cs` before every compile:
  one `public static class <FileName>` per `.inc` in namespace `M12.Abi`, e.g.
  `M12.Abi.SyscallABI.SYS_WRITE`. Existing C# names stay as references:
  `public const int MAX_PROCESSES = M12.Abi.KernelConstants.MAX_PROCESSES;`.
- **Linker**: `build.sh` reads `USER_IMAGE_BASE` / `KERNEL_LOAD_ADDR` from
  `MemoryLayout.inc` (`abi_value`) and fills `linker.ld` / the per-program
  user scripts.

## Rules for the .inc files

- One value per line: `%define NAME value ; optional comment`.
- `value` is a decimal or `0x` hex number, or an expression of numbers and
  names defined **earlier in the same file** using `+ - * / << >> | & ~ ( )`
  (valid NASM and valid C#). Values the linker needs stay plain numbers.
- A value past `int.MaxValue` (or an expression using such a name) becomes a
  C# `long`; every other value an `int`.
- Comment lines directly above a `%define` become its C# `<summary>`.
- Names starting with `ABI_` are include guards (not exported).
- Never renumber a released syscall; add new ones at the end of the list and
  bump `SYS_COUNT`.

## Guard

`abi/Check-Abi.ps1` (run by `Check-Deterministic.ps1` before building) fails
the build if a contract name is defined again in any `.asm`, if
`user_sys.asm` uses a literal syscall number, or if C# holds a literal
syscall number or a literal-valued const of a contract name.
