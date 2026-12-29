using M12.AOT.Runtime;
using M12.AOT.Targets;
using M12.Compiler.Core;

namespace M12.AOT.X64;

// The Magnos EFI loader (target "magnos-efi", TargetResolver.cs): os/M12.Boot,
// \EFI\BOOT\BOOTX64.EFI, on x64. Its unit runs on the firmware, not on
// Magnos: it has no system calls under it and no heap (Runtime/RuntimeProfile.cs,
// LoaderRuntime). Its own methods call each
// other with Magnos's convention (Abi); the firmware calls and is called with
// the Microsoft x64 one (UnmanagedAbi).
public sealed class EfiLoaderProfile : TargetProfile
{
    public override string Name => "magnos-efi";

    public override TargetArchitecture Architecture => TargetArchitecture.X64;

    public override TargetAbi Abi => M12X64Abi.Instance;

    public override TargetAbi? UnmanagedAbi => MicrosoftX64Abi.Instance;

    public override IReadOnlyList<RuntimeKind> Runtimes { get; } = new[] { RuntimeKind.Loader };

    public override bool LinkerSections => false;
}
