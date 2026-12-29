// Crash-consistency support: simulated power loss + remount
// (SYS_FAT_CRASH, `test crashfs`).
//
// The disk driver's power cut (Drivers/DiskFaults.cs ArmPowerCut(n)) lets exactly n more sector writes reach the disk and
// silently drops everything after - the operation under test keeps running
// against its in-memory state, like a machine whose disk lost power. Remount()
// is then the reboot: every RAM-only structure is thrown away (Block's cache
// and open transaction, the VFS dentry cache, FAT32's own state) and the
// volume is mounted again from what is really on disk, journal replay
// included. The test then checks the result with Verify() and the
// operation's own atomicity rule.
namespace M12.User;

public static partial class FAT32
{
    /// <summary>"Reboot" the FAT volume after a simulated power cut. Returns
    /// the number of journal sectors replayed (0 = journal was clean), or -1
    /// if the volume did not mount again.</summary>
    public static int Remount()
    {
        // The power cut is disarmed and the VFS dentry cache purged by
        // VFS.ELF around this call (FatClient.Remount) - other processes.
        Block.DropVolatileState();
        lastReplayed = 0;
        quietMount = 1;
        Initialize();
        quietMount = 0;
        if (ready == 0)
            return -1;
        return lastReplayed;
    }

    public static int OrphansFinished;   // interrupted chain frees completed at mount (since boot)

    /// <summary>
    /// Mount-time recovery, right after journal replay: a chain a crash left
    /// unlinked but not (fully) freed is recorded in the journal header's
    /// orphan field (Block.SetOrphan) - free the rest of it now. Without this
    /// those clusters stay allocated forever with no owner (lost clusters).
    /// </summary>
    private static void FinishOrphan()
    {
        if (journalClus == 0)
            return;
        int o = Block.GetOrphan();
        if (o == 0)
            return;
        if (IsValidClus(o) == 0)
        {
            Block.SetOrphan(0);       // garbage record: drop it, never walk it
            Block.TxBegin();
            Block.TxEnd();
            return;
        }
        Block.TxBegin();
        FreeChain(o);
        Block.TxEnd();
        OrphansFinished = OrphansFinished + 1;
        if (quietMount == 0)
            Console.WriteLine("Fat: finished freeing a chain an unclean shutdown left unlinked");
    }
}
