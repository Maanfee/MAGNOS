### Version 1.9.4

| Type | Changes |
|---|---|
| Bug | Kernel: a program whose `execve` was refused because of a damaged file, or for lack of memory, was killed by a page fault instead of getting the error |
| Bug | Compiler: a program that allocates only by boxing a value or turning a number into text did not link. A routine the EFI loader does not have is a compile error now also when only a type's method table names it |
| Bug | Drivers: on a computer with more than 32 PCI functions the rest got no driver, without a message - a network card behind a bridge is among the last ones. The list has no limit now |
| Feature | EFI loader: written in C# to the last line, no hand-written assembly. The compiler can call code with the Microsoft x64 convention (`delegate* unmanaged`) and be called by it (`[UnmanagedCallersOnly]`) |
| Bug | Compiler: `n.ToString()` in the EFI loader compiled, although the text needs a heap, which the loader does not have. It is a compile error now, with the path to what is missing |
| Bug | Kernel: while a page shared after `fork` was being copied for a write, threads of one process on several CPUs could see two different values of the same memory |
| Bug | Kernel: two CPUs that stopped with an error at the same moment could draw over each other's message |
| Bug | Kernel: in a program that had used the Linux system call instruction, a native `fork` that had to wait could answer 0 to the parent, which then went on as if it were the child |
| Bug | Kernel: every `fork` of a program that had mapped and released gigabytes held the whole kernel for seconds (6.5 s after 6 GB; about 30 ms now) |
| Bug | C#: `Math.ScaleB` looped up to two million times for a large exponent, and a result below the normal range could be off by its last bit |
| Bug | C#: `Math.Atanh(1)` was NaN instead of infinity; `Math.Log2` just below 1 and `Math.Atanh` near -1 lost most of their digits |
| Bug | Kernel: a kernel error while another CPU was drawing the lock watcher's warning did not reach the screen |
| Feature | Compiler: a unit says itself what it is (`[assembly: UnitRuntime(RuntimeKind.Kernel)]` or `Loader`, else a program), and what its runtime does not have is a compile error: `new` in the EFI loader, `[ThreadStatic]` in the kernel, a runtime routine that does not exist |
| Bug | C#: `Encoding.Unicode` and `BigEndianUnicode` crashed the program on a long string: they took stack space for every character |
| Feature | Smaller images: the kernel, the programs and the EFI loader keep only the runtime routines they use (the loader is 30 KB, it was 51 KB). Two garbage collector tables that nothing read are gone from every program (238 KB in `CTEST.ELF`) |
| Feature | Compiler: a `try` block (also `using`, `lock`, `foreach` over an enumerator) in the kernel or the EFI loader is a compile error; its frames were one stack for all CPUs |
| Feature | One class of CPU instructions, `X64Instructions`, for the kernel, the programs and the EFI loader. The page copies and the atomics of the kernel and of `Interlocked` no longer need hand-written assembly, and `Interlocked` no longer costs a call for its instruction |
| Feature | Compiler: `[Intrinsic]` puts machine instructions in place of a call and `[Native]` binds a method to an assembly routine; an `extern` method without a valid one is a compile error. The kernel's CPU instructions (`hlt`, `cpuid`, atomics, ...) no longer need hand-written assembly |
| Feature | Clock: the boot warns when the CPU does not promise a time-stamp counter of constant rate |
| Bug | Garbage collector: a program's last heap block stayed alive after it was dropped, whatever its size (a 16 MB array too) |
| Bug | Memory: `SYS_GC_MAP` with a length past the end of the address space answered success without mapping anything; it is EINVAL now |
| Bug | EFI loader: a file's size is checked before it is loaded (boot list 64 KB, kernel 256 MB, module 512 MB); a false size could write past the buffer |
| Bug | EFI loader: a `kernel` or `module` line without a path in `MAGNOS.CFG` stops the boot with a message; an empty `kernel` line was taken |
| Bug | Scheduler: with every CPU busy a process that woke up waited for the end of the running one's time slice, up to 80 ms; it runs within about 1 ms now |
| Bug | Kernel: page fault on a real computer in `test bootinfo` - the boot modules were read through the calling program's page tables; the kernel's own now |
| Bug | Memory: a `MAP_FIXED` mapping that fails (row limit, no memory) leaves the old mapping as it was; it was already unmapped |
| Bug | Memory: `mprotect` with the kernel heap full answers ENOMEM instead of a kernel page fault |
| Bug | Shell: two loops cut the addresses of matched names and words to 32 bits |
| Feature | 64-bit: init, the servers and the drivers keep their GC heap and buffers above 128 GB, as every program - the last step of the 64-bit plan |
| Bug | Tests: the harness reported a test that never started, or was killed, with the result of the test before it; it is a failure now |
| Feature | Tests: `M12_LOWRAM=1G` runs the VM with a real computer's memory layout (boot modules inside the user windows, 6 GB in all) |
| Bug | LAL: `statfs` and `newfstatat` relative to a directory refused a path above 2 GB (EFAULT) |
| Bug | Network: without a supported network card the network stack was not started, so sockets over 127.0.0.1 failed too; it runs for 127.0.0.1 alone now, any other address is ENETUNREACH |
| Bug | Compiler: `(long)(uint)x` of an `int` returned by an assembly function kept the bits above 32 (`pci` listed 0xffffffff80200000) |
| Bug | Tests: `irq`, `usbhub`, `pci`, `msi` and `net` required QEMU's hardware; they check what the computer has now, `net` is skipped without a supported network card |
| Feature | Tests: `M12_PC=1` runs the VM with an ordinary computer's hardware (no supported network card, USB on MSI, a hub with one stick) |
| Bug | Disks: the first look at `/SATA` or `/NVME` wrote Magnos's journal file into the EFI System Partition of the computer's own system; that partition is never mounted now, and another system's volume is read-only until `mount` |
| Feature | Shell: `mount /SATA` and `mount /NVME` mount a volume for writing, `umount` takes it away |
| Feature | C#: the base class library - `Dictionary`, `HashSet`, `Queue`, `Stack`, sorted and concurrent collections, `Linq`, `StringBuilder`, `Encoding`, `File` / `Directory` / `Path` / streams, `DateTime`, `TimeSpan`, `Guid`, `Random`, `Convert`, `Enum`, the members of `string` and `char`, the numbers with `Parse` (docs/BaseClassLibrary.md) |
| Feature | C#: `ValueTask`, `Parallel`, `await foreach`, `SemaphoreSlim`, `Mutex`, `Timer`, `Lock`, `Barrier` and the other wait handles |
| Feature | C#: programs can use external assemblies - a referenced library (and what it references) is compiled into the program, with version checks (`-r`, `AssemblyMerger`) |
| Feature | C#: reflection with `BindingFlags`, non-public members, constructors, attributes, `Type.GetType(string)`, `MakeGenericType`, strings as arguments and results, and over the class library's types |
| Feature | C#: `int[,]` arrays (rank 2 to 4), static abstract interface members, module initializers, `[StructLayout]` with `[FieldOffset]`, `Pack`, `Size` |
| Feature | Compiler: the review of ECMA-335 - every instruction and metadata table classified (docs/Ecma335.md); what is not supported is refused with a message that names it, checked by `build/check-aot-rejects.sh` |
| Bug | Garbage collector: an empty array in use could be collected - its address is the end of its block, where the next one begins |
| Bug | Compiler: a call of a default interface method reached a wrong method |
| Bug | Compiler: an interface method implemented by an abstract class's method was not found through the interface |
| Bug | Compiler: explicit layouts and module initializers were ignored without a message, and a finalizer was accepted though nothing runs it (refused now) |
| Bug | Compiler: unboxing an enum as its underlying type threw `InvalidCastException` |
| Bug | Compiler: `init` accessors did not compile; a `Type` in an `object` was taken for an object of that type |
| Bug | Compiler: a library's method called from a program without generic types was not found |
| Feature | Build: the programs are linked in parallel and the libraries made in parts - more code, less time |
| Feature | Compiler: a `foreach` that narrows its element (`foreach (int x in List<nint>)`) is a compile error, M12001 - C# allows it and cuts the value (new Roslyn analyzer `compiler/M12.Analyzers`) |
| Bug | Kernel: a plain mmap could take the C# runtime's GC range (its bitmap and heap), so the heap could not start or grow; the range is now the runtime's alone |
| Bug | EFI loader: a kernel segment with no memory but file bytes was copied without any check; the whole ELF is checked first (program header size, segments in the file and below 4 GiB, the entry in an executable segment) |
| Bug | Threads: a thread could run without its stack guard page when the kernel refused it; Start now fails with OutOfMemoryException |
| Bug | Kernel: any program could still map, unmap or protect pages of the C# runtime's GC range (SYS_MMAP_FIXED, SYS_MUNMAP, SYS_PROTECT); the runtime has its own call now, SYS_GC_MAP, and the others are refused there |
| Feature | EFI loader: the kernel's ELF header is checked too (little-endian, ELF version 1, 64-byte header, an executable) |
| Bug | Kernel: the GC range's pages could still be unmapped, protected or zeroed (madvise) through the Linux door (the `syscall` instruction, open to any program); the check is now in the memory functions every door uses |
| Bug | `Sys.Uptime` is 64 bits: it turned negative after 24.8 days up |
| Feature | 64-bit: `SYS_READDIR` and `SYS_NETIO` take buffers anywhere; file offsets past 2 GiB (lseek, pread64, pwrite64, truncate - up to FAT32's 4 GiB); mappings bigger than 2 GiB (mmap, munmap, mprotect) |
| Feature | 64-bit: the program heap (sbrk, brk, `Heap.Alloc`) is in the high window, up to 8 GB (384 MB below 1 GB before); every call that takes a buffer from it takes the address whole |
| Feature | 64-bit: device registers and DMA buffers are mapped in the high window, their address whole in every driver |
| Bug | Tests: `test all`'s report and an isolation check cut addresses to 32 bits |
| Feature | Disks: a FAT32 volume can be up to 2 TB (FAT32's own limit); it was 1 TB |
| Feature | 64-bit: shared memory (every server's RPC channel) is mapped in the high window, its address whole in every program; the low window is free of it |
| Bug | Kernel: the result of a blocked system call was cut to 32 bits for a program reading the whole register (a -1 came back as 4294967295) |
| Bug | Memory: a program with nearly all of its 1024 mapping rows used could be told there is no room for a new mapping when there was |
| Bug | USB: on a real computer a USB command that timed out could not be cancelled, and USB commands and keyboard setup requests stopped working after it |
				
### Version 1.5.0

| Type | Changes |
|---|---|
| Feature | Compiler: target profile boundary - the intrinsics table moved out of `Program.cs` into `IntrinsicRegistry`, filled by the compiler runtime's own provider and the MAGNOS profile's (`KernelProfile`, `KernelIntrinsics`); same 243 entries, byte-identical output |
| Feature | Compiler: `--target <id>` - the entry point resolves the target by identifier (`TargetResolver`; default and only target `magnos`); an unknown identifier is a clear error (exit status 1) |
| Feature | Compiler: a target names its CPU separately - `TargetArchitecture` (`X64` only), `TargetProfile.Architecture`; MAGNOS declares X64 and the log says `Target: magnos, architecture: X64`; output unchanged |
| Feature | Build: the solution builds without warnings (about 540 before) - nullable warnings off in the OS and test projects (`<Nullable>annotations</Nullable>`), deliberate NaN tests and test fields marked at the line; DLLs and generated assembly unchanged |
| Feature | Compiler: the target profile says which unit is its kernel (`TargetProfile.IsKernelUnit`; MAGNOS: `M12.Kernel.dll`) - the compiler no longer checks the name `M12_Kernel` itself; output unchanged |
| Feature | Compiler: code generation behind a back-end contract - `ICodeGenerator`, `CodeGeneratorFactory` picks the generator by the target's architecture (X64 only), `MethodCodeGenRequest` carries a method's inputs; `Program.cs` no longer constructs the x64 generator; an architecture without a generator is a clear error (exit status 1); output unchanged |
| Feature | Boot: the Magnos EFI loader (`\EFI\BOOT\BOOTX64.EFI`) is written in C# - `os/M12.Boot` (`Uefi/`, `Loader/`, `X64/`; ARM64 later), compiled by M12AOT with the new target `magnos-efi` and linked to PE32+ by `ld -m i386pep`; the C loader (`os/M12.EfiLoader/loader.c`) removed, gcc no longer needed for it; the same boot contract - the boot information is byte for byte the C loader's |
| Bug | Repository: `.gitignore`'s `x64/` rule (meant for build output) also hid the source folders `os/M12.Kernel/X64` and `os/M12.Boot/X64` - git on Windows matches without case - so they were never committed; re-included (`!os/**/X64/`) |
| Feature | Source: the user programs' runtime (`user_sys.asm`, `user_gc_runtime.asm`) moved from the kernel's tree to `os/M12.User/Runtime`; output unchanged |
| Feature | Boot: the EFI loader is linked without its symbol table (`ld -s`) - 87 KB -> 39 KB |
| Feature | Cleanup: unused `BIN/PIPECAT.ELF`, 15 dead `Process.GetEntry*` stubs (and 14 intrinsics) and dead `build.sh` lines removed - every C# program about 16 KB smaller (they no longer carry Init's code) |
| Feature | Bootstrapper: "Image to USB" writes the boot image (`bin\magnos-usb.img`, copied there by each build) to a USB disk and verifies it |
| Feature | Garbage collector: a library of its own, `lib/M12.Gc` - one collector and one allocator (`X64/gc_core.asm`, `X64/gc_alloc.asm`) and one `Gc` class for the kernel and every C# program; the compiler emits only each unit's data; shared formats in `abi/GcABI.inc`, a version mismatch is a link error; a C# program that allocates is about 7 KB smaller |
| Feature | Tests: `test kgc` also fills the kernel's heap (40 MB of garbage in 32 MB) and checks that the allocator collects by itself |
| Feature | Compiler: the calling convention is a property of the target, separate from its CPU (`TargetAbi`, `TargetProfile.Abi`); the compiler core no longer depends on `X64Abi`; a convention the back end does not implement is a clear error; output unchanged |
| Bug | Repository: `.gitignore`'s `x64/` rule hid `lib/M12.Gc/X64` too; re-included (`!lib/**/X64/`) |
| Feature | C#: programs and the kernel write plain `List<T>` - the compiler maps corlib's `List<T>` (and its enumerator) to Magnos's own; a member Magnos lacks is a compile error |
| Feature | C#: `List<T>` gains `IndexOf`, `Contains`, `Remove`, `CopyTo` and corlib's generic interfaces (`IList<T>`, `IReadOnlyList<T>`, `IEnumerable<T>`, ...); `List<string>` compares items by text |
| Bug | Compiler: a class with an explicit `object IEnumerator.Current` and its own `T Current` returned a box pointer through `IEnumerator<T>.Current` |
| Bug | Compiler: interface methods have slots of their own, apart from a class's own virtual methods - a class with its own `int Current` and an explicit `object IEnumerator.Current` returned a box pointer when `Current` was read through the class itself (or a pattern-based `foreach`) |
| Feature | C#: `string.Concat` with any number of parts (arrays, `params` spans, objects, nulls) |
| Feature | C#: `$"..."` holes and `ToString(format)` format numbers exactly as .NET does in the invariant culture - D, X, B, N, F, E, G, P, R with precision, alignment; doubles and floats from their exact binary value (`0.1:F20` = `0.10000000000000000555`, ties to even) |
| Feature | C#: `double` / `float` `ToString`, `Equals` (NaN equals NaN), `CompareTo`, `GetHashCode`, `IsNaN`, `IsInfinity`, `IsFinite`, `IsNegative`, `IsNormal`, `IsSubnormal` |
| Feature | C#: generic code with T = `string` compiles: `typeof(T)`, `ToString` / `Equals` / `GetHashCode` on the value, `default`, arrays of T |
| Bug | `$"..."`: every format except D and X was silently ignored (`{x:F2}` printed `x` unformatted) |
| Bug | A boxed `double` / `float` printed its raw bits from `ToString()` and treated 0 and -0 as different |
| Bug | `double` / `float` to `byte`, `sbyte`, `short`, `ushort` now saturates to that type's range, as .NET 11 does (`(byte)300.7` = 255, was 44) |
| Bug | Tests: the host oracle ran in the machine's culture (a Persian locale expected `2/5` for 2.5); it runs in the invariant culture now, as Magnos does |
| Feature | C#: `System.Math` - `Abs`, `Min`, `Max`, `Sign`, `Sqrt`, `Floor`, `Ceiling`, `Truncate`, `Round` (every overload) give .NET's exact results; `Sin`, `Cos`, `Tan`, `Exp`, `Log`, `Log10`, `Pow` within one unit in the last place, also for huge angles (`Math.Sin(1e300)`) |
| Bug | Number formatting: a shift of the internal big number by a multiple of 32 bits could keep a leftover word from an earlier number (found by `Math.Round` with more than 15 digits) |
| Feature | C#: multicast delegates - `+=` / `-=` with any number of subscribers, called in order (the last one's result; an exception stops the rest), `==` / `!=` compare by value, `GetInvocationList()` |
| Feature | C#: `Array.Empty<T>()` - one shared empty array per element type; a `params` method called without arguments compiles now |
| Bug | Compiler: the result of `Func<double>` (and any corlib generic delegate returning `double` / `float`) was typed as an integer, so storing it in a `double` variable did not compile |
| Feature | C#: tuples - `(1, "John")`, named elements, deconstruction (`var (a, b) = ...`, swap), `==` / `!=`, `Equals`, `ToString` "(1, John)", any number of elements, `ValueTuple.Create` |
| Feature | C#: `string ==`, `!=` and `string.Equals` compare by text |
| Feature | C#: `s.Length` - the number of characters of a string (null throws `NullReferenceException`) |
| Bug | Build: the build also copied Claude Code worktrees (`.claude`) and could take their old hand-written assembly files instead of the real ones |
| Feature | C#: `KeyValuePair<TKey, TValue>` - `Key`, `Value`, deconstruction, `KeyValuePair.Create`, `ToString` "[Age, 30]", value-type copies |
| Feature | C#: arrays know their type - `a.GetType() == typeof(int[])`, `Type.Name` "Int32[]", `FullName`, `IsArray`, `GetElementType()`, `Array.Length` / `Rank`, an array's `ToString()` through `object` is "System.Int32[]" |
| Feature | C#: array covariance - a `string[]` or `Dog[]` used as `object[]` / `Animal[]`; storing a value of the wrong type throws `ArrayTypeMismatchException`; arrays of value types stay invariant |
| Feature | C#: `is` / `as` / casts to array types (`value is string[]`, `(string[])value`, pattern matching), with covariance; `int[]` and `uint[]` (and an enum's array and its underlying type's) are compatible as in .NET |
| Feature | C#: `new object()` |
| Bug | Compiler: corlib delegate types (`Action`, `Func<...>`) had `Object` instead of `MulticastDelegate` as their base type at run time |
| Feature | C#: a class can implement one generic interface several times (`IStore<int>` and `IStore<long>`), each call reaching its own method; `is` / casts tell `IEnumerable<int>` from `IEnumerable<string>` |
| Feature | C#: generic variance - `IEnumerable<Animal>` over a `List<Dog>`, `IComparer<in T>`, the program's own `out T` / `in T` interfaces |
| Bug | Compiler: virtual methods with the same name and number of parameters (`F(int)` and `F(long)`) shared one vtable slot - every call reached the same one |
| Feature | C#: `int?` and other nullables in full - `as int?`, `is int?`, lifted operators, `bool?` logic, nullables in generic code, arrays, lists and fields |
| Bug | Compiler: a nullable enum (`Color?`) - or any struct with an enum field - made the compiler fail with "unsupported struct type" |
| Bug | `typeof(List<int>).Name` was "List`1[System.Int32]"; it is "List`1" as in .NET |
| Feature | C#: generic structs work in full - one layout, set of statics and runtime type per instantiation, boxing, interfaces, nesting (`KeyValuePair<string, (int, long)>`, `(int, long)?`) |
| Feature | C#: the static `object.Equals(a, b)` |
| Bug | Compiler: a struct inside another struct was aligned by its whole size, not by its widest field - `struct { int; struct { short; int } }` took 16 bytes instead of 12, unlike .NET and C |
| Bug | Compiler: a struct with its own `Equals(S)` next to `override Equals(object)` was never found by `List<S>.Contains` / `IndexOf` (the typed `Equals` got the boxed argument) |
| Bug | Build: a generic type with many type arguments (a 10-element tuple) made `.asm` file names so long that the build's determinism check failed on Windows paths over 260 characters |
| Feature | C#: reflection in user programs - type information (`Name`, `FullName`, `Namespace`, `BaseType`, `IsClass`, `IsEnum`, ..., generic arguments), `GetMethods` / `GetFields` / `GetProperties`, `MethodInfo.Invoke`, `FieldInfo.GetValue` / `SetValue`, `PropertyInfo.GetValue` / `SetValue`, `Activator.CreateInstance(Type)`, with .NET's exceptions. Only programs that use reflection carry its tables |
| Feature | C#: `Exception.InnerException` and `new Exception(message, inner)` |
| Bug | A user program that died of an uncaught null reference, index out of range or invalid array size ended with exit status 0, so its parent - and `test all` - took it as passed. It now ends with status 134, like every other uncaught exception |
| Bug | Compiler: `const` values and properties were missing from the metadata the compiler works on whenever the program used generics |
| Bug | Compiler: a corlib exception that Magnos did not list (`ApplicationException`, `MissingMethodException`, ...) did not derive from `Exception`, so `catch (Exception)` did not catch it |
| Feature | C#: threads in user programs - `Thread` (`Start`, `Join`, `Sleep`, background threads, ...), each with its own stack and guard page; five new system calls (136-140) |
| Feature | C#: `lock` and `Monitor` (`Enter`, `TryEnter`, `Wait`, `Pulse`, `PulseAll`) |
| Feature | C#: `Interlocked`, `Volatile`, memory barriers; `event` fields compile now |
| Feature | C#: `[ThreadStatic]` and `ThreadLocal<T>` |
| Feature | C#: `Task`, `Task<T>`, `TaskCompletionSource`, cancellation tokens, `Task.Delay`, `WhenAll` / `WhenAny`, continuations, the thread pool |
| Feature | C#: `async` / `await` |
| Feature | Garbage collector: works with several threads - one lock for the heap, all threads of the program stopped while it marks, every thread's stack and registers read |
| Feature | Tests: `test threads` |
| Bug | Compiler: a `Func<T>` or a corlib interface property that returns a struct over 8 bytes did not compile |
| Bug | Compiler: a struct without fields had size 0; it is 1 as in .NET |
| Bug | C#: an exception made with a name and a message (`new ArgumentNullException(name, message)`, ...) had the wrong message |
| Bug | Kernel: the memory check (`SYS_MEM_VERIFY`) counted the pages of an address space once for every thread in it and reported errors that were none |
| Bug | Build: two builds of the same sources differed in six GCC / glibc library files on the disk (the build time was written into them) |
| Bug | Repository: `.gitignore`'s `*.user` rule hid the source folder `os/M12.User` (132 files), so it was never committed; re-included (`!os/M12.User/`) |
| Bug | Tests: the disk tests wrote raw sectors on any disk they found, a real computer's own disks too; they write only on test disks now (serial number `m12test...` / `m12slow...`), any other disk is only read |
| Feature | C#: a string is .NET's - an object with a length and UTF-16 characters: `s[i]`, `foreach`, `fixed`, `string.Empty`, `switch`, a string as `object` (`is`, `as`, casts, `object[]`, generics, `lock`, reflection); non-ASCII literals keep their characters (they were `?`) |
| Feature | Text leaves and enters a program as UTF-8 (`Console`, paths, arguments), converted exactly as .NET's `Encoding.UTF8`; Persian file names work in C# programs |
| Feature | Compiler: every corlib and array type descriptor is linked only into the programs that use it - `hello.elf` 236 KB -> 172 KB, all programs together 61 MB -> 40 MB |
| Feature | Tests: `test text`; the shared suite `StringObjectTest` in `test compiler` |
| Bug | A path with a NUL character in it was cut there and named another file; it is refused (`EFAULT`) |
| Feature | Kernel: its last message is drawn on the screen by the kernel itself (a red box: the error, the CPU, the process, the kernel lock) - on a computer without COM1 a kernel error was a machine that hung with nothing said |
| Feature | Kernel: the big kernel lock is watched - held for 10 s, where every CPU is gets drawn on the screen; 40 s, the machine stops with that report |
| Feature | Tests: `panicfault`, `panicstop`, `lockup`, `lockupstop` and `build/check-panic.sh` (the kernel stops on purpose, the screen is read back); `test ahci` says what it does next |
| Bug | Kernel: a program that touched an address past 4 GB whose low 32 bits were a page of its own faulted for ever instead of SIGSEGV |
| Bug | AHCI: after a reset of the controller at the start the ports are powered up again, and every disk that was there is waited for, not only the first |
| Bug | Boot: the EFI loader's files are read below 4 GB always - their address was cut to 32 bits |
| Bug | Kernel: a service restarted from its boot module (`SVC_RESTART`) read the boot module through the caller's page tables - on a computer whose firmware put the modules inside the user windows the kernel stopped (seen at `test ahci` on a real computer), or read the caller's memory as the program |
| Feature | Tests: `M12_MEM` sets the harness VM's memory (1G puts the boot modules where that computer had them); `test threads` checks that a thread with a stack the program may not write is refused |
| Feature | Compiler: `nint`, `nuint`, pointers, `ref`s and addresses are 64-bit values - `(byte*)someLong` keeps the whole address, pointer compares and `p + n` use all 64 bits (an `int` operand sign-extended); test `NativeIntTest` in `test compiler` |
| Bug | EFI loader: a kernel segment that joined two others left two overlapping page ranges, and the boot stopped with "is not free" |
| Bug | EFI loader: a `MAGNOS.CFG` path over 127 bytes was cut short (the boot failed later with "cannot open"); a path or kernel arguments that do not fit are now refused with the line |
| Bug | Kernel: the lock watcher kept its warning when the big kernel lock was let go and nobody took it again |
| Feature | Kernel: `int 0x81` takes the native system calls with 64-bit arguments; an argument wider than an int (an address above 2 GB) is refused with `EFAULT` instead of being cut to its low half |
| Feature | User runtime: the file calls (`Sys.OpenPtr`, `Read`, `FWrite`, `Stat`, `Fstat64`, `Exec*` and the rest) take their addresses as `nint` and pass them whole through `int 0x81`; an address the kernel cannot take is `EFAULT`, never cut to its low half |
| Feature | User runtime: `Sys.Protect`, `Sys.Munmap`, `UserProbeRead`/`UserProbeWrite` and `MmioRead32`/`MmioWrite32` use their addresses whole (`nint`, `int 0x81`) instead of cutting them to 32 bits |
| Feature | User runtime: `Sys.RawSyscall`/`RawSyscall3` take `nint` arguments and `Recv`, `PortRecv`, `Signal` `nint` addresses, all through `int 0x81` - an address passes whole |
| Feature | User runtime: the thread runtime (futex waits and wakes, thread creation, the thread's TCB, the fault handler) passes its addresses whole through `int 0x81` |
| Feature | User runtime: `Heap.Alloc`, `Heap.Utf8` and `Sys.StrPtr` give `nint` addresses and the heap keeps 64-bit addresses in its block headers; the user programs hold heap and string addresses as `nint` |
| Feature | Syscall entry: both traps share one body; the kernel gets all 64 bits of each argument, refuses one a call does not take whole with `EFAULT`, and returns a 64-bit result |
| Feature | Kernel memory layer: page tables, page faults, user copies, VMA rows and TLB shootdowns handle 64-bit user addresses |
| Feature | A second mmap window of 64 GiB at 128 GiB, above the identity map: fixed mappings, munmap and mprotect there, with page directories each process makes on first use and frees on exit (`test himem`) |
| Bug | `Sys.RawSyscallWide` overwrote the callee-saved register `rbx` |
| Feature | File calls take a buffer or a path above 4 GB: the VFS request record and the server's copy operations carry 64-bit addresses (read, write, pread/pwrite, stat, fstat, lseek64, getdents64, pipe) |
| Feature | The kernel's own calls take a data pointer above 4 GB: the console write string, the receive calls' sender words, futex words, the argument copy buffer, a thread's stack and TCB |
| Feature | The plain mmap maps above 128 GB and returns a 64-bit address; `MAP_32BIT` asks for the low window. C# thread stacks live in the high window |
| Bug | A trap saved the user RIP and RSP in 32 bits: a thread on a stack above 4 GB that blocked or was preempted came back on a cut stack. The collector's register copy and the native signal frame cut or refused addresses above 1 GB too |
| Feature | exec takes argv and envp as 8-byte pointer arrays (native calls as well as the LAL), the arrays and their strings anywhere in the user windows, above 4 GB too |
| Feature | A C# program's GC heap lives above 128 GB; the collector handles 64-bit references (GC ABI 3: the lock word is an offset from the heap's base) |
| Bug | Generated code passed `this` to a constructor and to a virtual method in 32 bits, and tested an allocation result and the `callvirt` null check in 32 bits, and `newarr` made the array reference in 32 bits; `m12_rt_free` cut the block address; the FAT test calls took their buffer as an int (`test fserr`) |
| Feature | The LAL takes every pointer whole: a Linux program's buffers, paths, structs, signal stacks and frames above 4 GB work (only the socket, poll and select arguments the VFS server gets in 4 bytes are still refused there, never cut) |
| Bug | A LAL signal frame, rt_sigreturn and a robust futex list took their stack or list pointer in 32 bits; madvise, msync and mprotect refused any range above 1 GB |
| Feature | A Linux program's socket calls, poll and select take their buffers, addresses and sets above 4 GB: the VFS request record carries every argument in 8 bytes |
| Bug | A blocking `accept` never wrote the peer's address: the address pointers were kept where the retry did not read them |
| Feature | A Linux program's mmap uses the memory above 128 GB: its shared libraries, heaps and thread stacks live there, and a signal handler in a library works; `MAP_32BIT` still maps below 2 GB |
| Bug | A program with hundreds of threads crashed the kernel when the process and memory tables grew past what the kernel heap held: the kernel heap is 64 MB, and a table that cannot grow now refuses the new thread (EAGAIN) |
| Bug | A Linux program's fstatat, fstatfs and statfs refused a buffer above 2 GB |
| Bug | Writes to a shared file mapping above 4 GB were lost when it was unmapped without msync: the dirty-page scan read the page tables at the address's low half |

### Version 1.2.0

| Changes | 
|---|
| Security: the keyboard driver takes its wiring (input port, xHCI driver pid) only from Init |
| Security: the Input Manager takes key bytes only from the keyboard driver Init names, and control words only from Init - before, any process could type into the admin console |
| Init waits for each service with a real deadline (no hang when one never announces), keeps 16-bit port numbers, and never wires a made-up port |
| New test `inputauth` (`test all` = 81) |
| Several xHCI controllers: one driver runs every controller (up to 4) - a boot stick, disk or keyboard on a second controller is found; Magnos boots from it |
| New test `usbctrl` (`test all` = 82) |
| Hot plug: a USB keyboard, stick or hub plugged in or pulled out while Magnos runs is set up or detached - on any controller's root port or a hub's port; a stick pulled out is gone for good (its requests fail at once), plugged in again it is a new disk |
| New test `usbplug` (run by the harness, which plugs and unplugs devices; not in `test all`) |
| USB disk faster: a command's transfers queued with fewer waits - 4 KB reads 12% and writes 23% faster |
| New test `usbperf` - the USB disk measured (`test all` = 83) |
| Magnos boots on UEFI computers (through GRUB for UEFI) as well as on BIOS ones - the same disk boots both |
| On UEFI the console is drawn on the graphics screen (GOP framebuffer) with its own font, colours and cursor |
| The ACPI tables are found through the boot loader (needed on UEFI, where the old BIOS areas have none) |
| Boot fixes found on UEFI: the kernel's memory tables no longer land on firmware-reserved memory, and a boot module the loader put on a page the kernel needs is moved off first |
| SATA disks are found on UEFI computers too - the firmware leaves the disk controller reset, and the driver used to miss every disk then |
| A kernel panic message also goes to the serial port |
| New tests `fb` (the screen) and `bootinfo` (what the kernel took from the boot loader) (`test all` = 85) |
| On UEFI computers the clock is read from the firmware (with its time zone and daylight saving); on BIOS ones from the CMOS clock as before |
| New test `walltime` - date conversion and where this boot's time came from (`test all` = 86) |
| The screen is drawn faster on real hardware: the framebuffer is mapped write-combining (PAT) |
| Magnos has its own UEFI boot loader (BOOTX64.EFI) - UEFI computers boot without GRUB; GRUB for UEFI is still on the disk |
| VGA text mode removed: BIOS computers also boot into a graphics mode (VBE) and draw the console like UEFI ones; without any graphics mode the console is on the serial port |
| The boot disk uses a GPT partition table (BIOS boot partition for GRUB, EFI System Partition for Magnos); Magnos reads GPT disks, checks them, and falls back to the backup table if the main one is damaged |
| New test `gpt` (`test all` = 87) |
| UEFI only: the BIOS boot and GRUB are removed - the disk has just the EFI System Partition, and Magnos's own loader reads `BOOT/MAGNOS.CFG` and starts the kernel directly in 64-bit mode |
| `build/run.sh` boots with UEFI firmware (OVMF); the build needs gcc for the loader instead of the GRUB packages |
| No "VGA" left in the code: the kernel's console page is `TextPage`, the screen driver is DRV/FB.ELF (was DRV/VGA.ELF), and the console page is mapped with its own call instead of the old VGA address 0xB8000 |
| The console uses the whole screen: as many characters as fit at the normal 8x16 font (160 columns x 50 rows on a 1280x800 screen) instead of 80x25 drawn twice as large; Linux programs see the same size (TIOCGWINSZ), and the boot logo is centred |
| The untested native Windows build (MSYS2: `build-windows.ps1`, `run-windows.ps1`) is removed; Magnos is built in WSL |
| Boot: the loader keeps the kernel's boot modules, boot info and memory map below 2 GiB, and the kernel refuses a module at 2 GiB or above instead of reading a wrong address |
| Boot: `root=$bootvol` with a boot volume serial the loader cannot read now stops the boot with a message (before, any FAT32 USB disk could become the root); the loader takes at most 16 modules, as the kernel |
| Screen: GOP modes with colour channels wider than 8 bits (10:10:10) draw in colour instead of black; a framebuffer smaller than its mode says, or with odd colour masks, is not used (serial console) |
| Screen: the framebuffer never has a cached and a write-combining mapping at once - one above 4 GiB is made uncached in the kernel's map too; an indexed-colour screen is no longer taken as graphics |
| GPT: the partition entries may not overlap the usable area and the backup header's place is checked |
| USB hubs: a stale event is ignored; a failed hub status transfer is recovered (Reset/Stop Endpoint) instead of stopping hot plug for good; ports above 64 are seen |
| Clock: an EFI time without a time zone is the hardware clock's local time, and `rtcoffset=<minutes>` in `MAGNOS.CFG` says its offset from UTC (0 by default: the clock keeps UTC) - also for the CMOS clock |
| Unused code removed (old image-bound intrinsics, an unused kernel helper) |
| USB hubs: a recovery that could not clear a halt is no longer counted as a success; a device record whose slot could not be disabled is never reused for a new device |
| Screen: whether the framebuffer shares its pages with RAM is decided from the memory map's RAM regions themselves (a reserved gap above 4 GiB is no longer taken for RAM) |
| Screen: each 4 KB page of the framebuffer gets its own memory type - RAM pages normal cached, the graphics card's pages write-combining - instead of one type for all; a framebuffer in system memory is no longer handed out as free memory |
| Screen: the check of that per-page split also runs on a made-up memory map, so it is tested on every machine; a machine with no such mixed page no longer fails `test fb` |
| Boot: no module can end exactly at 2 GiB (the loader stays one page below and checks each module's end) |
| GPT: a partition table at an absurd LBA can no longer slip past the checks through an overflow |
| Tests: `fb` accepts the right mapping type on machines without write-combining; `usbhub` checks that the root volume's serial is the loader's `root=` |


### Version 1.1.0

| Changes | 
|---|
| **Boot and volumes** |
| Magnos boots from a USB disk. The root volume is the USB volume GRUB booted from: GRUB passes its FAT serial on the kernel command line (`root=`), and a stick plugged in next to it is never taken as the root (`SVC_BOOTVOL`) |
| DRV/XHCI.ELF is a GRUB module (`SVC_USB`), started by the kernel before Init. Init restarts it if it dies |
| AHCI and NVMe disks are secondary volumes, mounted at `/SATA` and `/NVME` (own BLOCK + FAT32 server pair each; VFS keeps one FAT channel per volume) |
| Fixed: the kernel overwrote GRUB modules loaded above 8 MiB |
| `build.sh` settles the FAT32 journal before changing the image with mtools. Before, the next boot replayed an old journal record over the build's changes and broke a rebuilt image |
| **USB** |
| USB disks (Bulk-Only, SCSI) in DRV/XHCI.ELF, served by SRV/USBDISK.ELF. Up to 8 USB disks, each a unit of its own |
| USB hubs: devices behind a hub (keyboard, disks, more hubs, up to 5 tiers) are found and used. Algorithm: `docs/EN/UsbHubs.md` |
| xHCI: up to 16 USB devices, each with its own slot, rings and buffers |
| Security: Init learns the xHCI driver's pid from the kernel instead of from a message, so a forged announce can no longer get the keyboard |
| A USB endpoint that cannot be confirmed stopped takes the disk offline, so its buffers are never reused while the controller may still write them |
| **Disks** |
| AHCI: several disks in one server, vectored reads and writes (`READV` / `WRITEV`), several commands in flight, NCQ with error recovery |
| AHCI: works around QEMU's stale NCQ "finished" tags after an error |
| NVMe: DRV/NVME.ELF + SRV/NVME.ELF; 4 KB-block drives (512e); a controller slow to start is waited for instead of dropped |
| FAT32 write-back is sent to the disk as vectors |
| **Interrupts and network** |
| Removes legacy INTx. system uses MSI-X |
| Devices interrupt by message only (MSI-X, plain MSI where a device has nothing else, e.g. the ICH9 AHCI); otherwise polled |
| Network card: Intel 82574 (e1000e) on MSI-X; the 82540EM is no longer supported |
| **Kernel** |
| Fixed a rare total freeze on SMP: a CPU was stopped (INIT) while holding a lock. `SMP.Stop` now parks the CPU first |
| The Linux ABI layer is renamed LAL (Linux Abstraction Layer); it was "the LP64 personality" |
| **Tests** |
| New tests: `diskperf`, `usbdisk`, `volfs`, `usbhub`. `test all` = 80 tests, all passing on 8 CPUs and on 2 CPUs |
| `test ahci` and `test nvme` also run on a second disk (no skip) |
| A slow, throttled test disk for QEMU, which requires several NCQ commands in flight at once |
| Fixed: `test proclist` check 83 was timing-dependent |
