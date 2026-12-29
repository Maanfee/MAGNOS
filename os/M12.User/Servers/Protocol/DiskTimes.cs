namespace M12.User;

// How long the disk path may take, in one place
// Protocol layer (docs/EN/UserLayout.md).

/// <summary>
/// The time limits of one disk request, from the hardware up (ms). Each layer
/// waits longer than the layer below may take at most, so the layer that can
/// handle a failure is the one that does: a command that hangs is recovered by
/// the driver (AHCI.RecoverPort), never by killing the driver in the middle
/// of it. Only a driver that breaks its own limit (a bug, a dead process) is
/// restarted by the layer above. The limits derive from each other here -
/// none is written down anywhere else.
///
///   the driver     one request: CommandMs + RestartMs + ResetMs = RequestMs, a
///                  hard limit (AHCI.Begin: every wait ends by it); bringing
///                  the port up is one, too
///   disk server -> driver       DriverMs  &gt; RequestMs
///   the disk server's own work for one request   ServerMs &gt; DriverMs
///   BLOCK.ELF -> disk server    BlockDrvMs &gt; ServerMs
///   BLOCK.ELF's own work for one request         BlockMs &gt; BlockDrvMs
///   FAT32.ELF -> BLOCK.ELF      BlockClientMs &gt; BlockMs
///   VFS.ELF -> FAT32.ELF        FsMs &gt; BlockClientMs
///
/// Work limits (ServerMs, BlockMs): a call starts only when all the time it may
/// take still fits (RPCClient.Deadline) - so a limit is kept without ever
/// taking a healthy service for a hung one; what does not fit is EIO.
/// All of it in running time (SVC.RunTime, the kernel's alarms too): a machine
/// that stood still - a paused VM, a host that slept - uses none of it up. A
/// process that is not run while the machine goes on does.
/// FsMs covers one slow disk request; a file system call that meets several is
/// taken for hung and FAT32.ELF restarted (its journal replays) - on purpose.
/// </summary>
public static class DiskTimes
{
    public const int CommandMs = 3000;       // one ATA command, the port's readiness before it included
    public const int RestartMs = 1000;       // recovery 1: stop and start the port
    public const int ResetMs = 4000;         // recovery 2: COMRESET, the link, the device ready, start
    public const int RequestMs = CommandMs + RestartMs + ResetMs;
    private const int StepMs = 1000;         // what a layer itself may need (scheduling, copying)

    public const int DriverMs = RequestMs + StepMs;
    public const int ServerMs = DriverMs + StepMs;
    public const int BlockDrvMs = ServerMs + StepMs;
    public const int BlockMs = BlockDrvMs + StepMs;
    public const int BlockClientMs = BlockMs + StepMs;
    public const int FsMs = BlockClientMs + StepMs;

    /// <summary>`test all` (docs/MasterRoadmap.md 0.1.2): a hang made on purpose
    /// ends at a limit this many times shorter - the same waits, the same steps,
    /// only while the hang is on (DrvOps.HANG with HangShort; SYS_FAT_CRASH 6
    /// with 1). `test ahci`, `nvme` and `vfscontract` run by name use the
    /// real limits, so the order of the layers' limits above is tested there.</summary>
    public const int HangDiv = 4;
    public const int HangShort = 4;          // DrvOps.HANG: a bit of its mode
}
