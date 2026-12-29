using M12.Compiler.Core;

// Compiled by M12AOT with the EFI loader's runtime: the kernel's rules, no
// heap and no exceptions - `new` of a class, `throw`, an array index are compile errors (docs/RuntimeArchitecture.md).
[assembly: UnitRuntime(RuntimeKind.Loader)]
