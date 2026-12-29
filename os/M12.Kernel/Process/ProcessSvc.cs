using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// The file-system stack's servers (boot modules 1..8 = SRV/VFS.ELF,
/// AHCI.ELF (the disk server, SVC_DISK), BLOCK.ELF, FAT32.ELF, RAMFS.ELF,
/// DRV/AHCI.ELF (the AHCI controller's driver, SVC_AHCI), SRV/NVME.ELF (the
/// NVMe disk server, SVC_NVME_DISK) and DRV/NVME.ELF (its driver, SVC_NVME))
/// and their registry
/// (SYS_SERVICE). The kernel starts them at boot (BootUserland); each one
/// registers the port it serves on, and its clients find it here. Only
/// system servers may use any of this - an ordinary process can neither
/// look a server up nor talk to one (each server also checks that the
/// caller is the one client it serves: FAT32 and RAMFS serve VFS, BLOCK
/// serves FAT32, SRV/AHCI and SRV/NVME serve BLOCK and VFS, DRV/AHCI serves
/// SRV/AHCI, DRV/NVME serves SRV/NVME).
///
/// Failure handling, so a crashed or hung server costs an EIO, never a
/// hang of the whole file system:
///   * SVC_WATCH: the kernel posts SVC_MSG_DEAD to the watcher's port when
///     that server instance dies (any death: fault, exit);
///   * SVC_ALARM: a one-shot SVC_MSG_ALARM after N ms - an RPC timeout;
///   * SVC_RESTART: kill the instance (even a hung one - system servers are
///     otherwise unkillable) and start a fresh one from its module.
/// Only VFS has no restart: it holds every process's fd table.
/// </summary>
public static partial class Process
{
    private const int SVC_N = M12.Abi.SyscallABI.SVC_COUNT;
    private const int SVC_WATCHERS = 4;

    private static int[] svcPid;        // [id] current instance, -1
    private static int[] svcPort;       // [id] its registered port, -1
    private static int[] svcGen;        // [id] instance generation
    private static int[] svcKind;       // [id] SVC_KIND_*, 0 = none
    private static int[] svcRegSeq;     // [id] registration order (SVC_FIND)
    private static int svcRegCount;
    private static int[] svcWatchPid;   // [id * SVC_WATCHERS + k], -1
    private static int[] svcWatchPort;
    private static int svcAlarms;       // armed alarms (tick fast path)
    private static int svcForceKill;    // SVC_RESTART is killing a server
    private static int svcRestarts;

    private static void SvcEnsure()
    {
        if (svcPid != null)
            return;
        svcPid = new int[SVC_N];
        svcPort = new int[SVC_N];
        svcGen = new int[SVC_N];
        svcKind = new int[SVC_N];
        svcRegSeq = new int[SVC_N];
        svcWatchPid = new int[SVC_N * SVC_WATCHERS];
        svcWatchPort = new int[SVC_N * SVC_WATCHERS];
        svcServerSlot = new int[SLOT_LIMIT];
        int i = 0;
        while (i < SVC_N)
        {
            svcPid[i] = -1;
            svcPort[i] = -1;
            i = i + 1;
        }
        i = 0;
        while (i < SVC_N * SVC_WATCHERS)
        {
            svcWatchPid[i] = -1;
            i = i + 1;
        }
    }

    /// <summary>1 iff pid is a live system server (never MLFQ-demoted,
    /// never killed except by SVC_RESTART).</summary>
    public static int IsSystemServer(int pid)
    {
        if (Table == null || pid < 0 || pid >= SlotCap)
            return 0;
        return Table[pid].SvcIsServer;
    }

    /// <summary>pid of service id's current instance, or -1.</summary>
    public static int SvcPid(int id)
    {
        if (svcPid == null || id <= 0 || id >= SVC_N)
            return -1;
        return svcPid[id];
    }

    public static int SvcRestartCount() { return svcRestarts; }

    /// <summary>Start service id from boot module id. VFS (id 1) is root -
    /// it serves every process and checks their credentials; the others
    /// are plain uid 1 processes with no capabilities: a server is trusted
    /// by its clients through the registry, not through privilege.</summary>
    private static int SvcStart(int id)
    {
        SvcEnsure();
        int mod = ModuleOf(id);
        if (mod < 0 || Multiboot.GetModuleCount() <= mod)
            return -1;
        int p = CreateFromModule(mod);
        if (p < 0)
            return p;
        Table[p].Parent = INIT_PID;
        if (id != M12.Abi.SyscallABI.SVC_VFS)
            Capability.SetOnCreate(p, 0);
        Table[p].Pgid = Table[p].Pid;   // its own session and group: no terminal
        Table[p].Sid = Table[p].Pid;    // signal of anyone else's ever reaches it
        SetSvcServer(p, 1);
        svcPid[id] = p;
        svcPort[id] = -1;
        svcKind[id] = 0;
        svcGen[id] = svcGen[id] + 1;
        return p;
    }

    /// <summary>A process from boot module mod, read through the kernel's own
    /// page tables. The loader may put a module anywhere below 2 GB - also inside
    /// the user windows (the image area, the heap: 0x20000000..0x40000000), which
    /// no process's tables map to it. At boot the kernel's tables are loaded;
    /// SVC_RESTART runs in the caller's, and read the caller's own page there, or
    /// faulted (a real computer's firmware put the modules at about
    /// 760 MB, and `test ahci` stopped the kernel when the AHCI server restarted
    /// its driver; QEMU with 6 GB put them near 2 GB).</summary>
    private static int CreateFromModule(int mod)
    {
        long was = EnterKernelTables();
        int p = CreateFromElf(Multiboot.GetModulePtrAt(mod), Multiboot.GetModuleSizeAt(mod), 0);
        LeaveKernelTables(was);
        return p;
    }

    /// <summary>The boot module of service id: the id itself.</summary>
    public static int ModuleOf(int id)
    {
        return id;
    }

    /// <summary>Boot: the servers after VFS (modules 2..).</summary>
    private static void SvcBootRest(int vfsPid)
    {
        SvcEnsure();
        SetSvcServer(vfsPid, 1);
        svcPid[M12.Abi.SyscallABI.SVC_VFS] = vfsPid;
        svcGen[M12.Abi.SyscallABI.SVC_VFS] = 1;
        int id = M12.Abi.SyscallABI.SVC_DISK;
        while (id < SVC_N)
        {
            int p = SvcStart(id);
            Terminal.Write("Boot: service ");
            Terminal.Write(id);
            Terminal.Write(" pid=");
            Terminal.Write(p);
            Terminal.WriteLine();
            id = id + 1;
        }
    }

    /// <summary>pid died (any path - called from FsOnDeath): a server's
    /// watchers get SVC_MSG_DEAD; a dead watcher or alarm owner is dropped.</summary>
    private static void SvcOnDeath(int pid)
    {
        if (svcPid == null || pid < 0 || pid >= SlotCap)
            return;
        if (Table[pid].SvcAlarmPort >= 0)
        {
            Table[pid].SvcAlarmPort = -1;
            svcAlarms = svcAlarms - 1;
        }
        int k = 0;
        while (k < SVC_N * SVC_WATCHERS)
        {
            if (svcWatchPid[k] == pid)
                svcWatchPid[k] = -1;
            k = k + 1;
        }
        if (Table[pid].SvcIsServer == 0)
            return;
        SetSvcServer(pid, 0);
        int id = 1;
        while (id < SVC_N)
        {
            if (svcPid[id] == pid)
            {
                svcPid[id] = -1;
                svcPort[id] = -1;
                svcKind[id] = 0;
                Terminal.Write("kernel: service ");
                Terminal.Write(id);
                Terminal.WriteLine(" died");
                int msg = M12.Abi.SyscallABI.SVC_MSG_DEAD | ((svcGen[id] & 255) << 8) | id;
                int w = 0;
                while (w < SVC_WATCHERS)
                {
                    int s = id * SVC_WATCHERS + w;
                    if (svcWatchPid[s] >= 0)
                        IPC.PortPost(svcWatchPort[s], msg, id);         // reserved slot: never lost to a full queue
                    w = w + 1;
                }
            }
            id = id + 1;
        }
    }

    /// <summary>SysTimer.RunDue: fire due alarms (interrupts are off); the
    /// earliest alarm left (Clock ms), 0 none.</summary>
    public static long SvcTick()
    {
        if (svcAlarms <= 0 || Table == null)
            return 0;
        // (in running time: Clock.RunMs - a machine that stood still ends no alarm)
        long now = Clock.RunMs();
        long first = 0;
        int p = 0;
        while (p < SlotCap)
        {
            if (Table[p].SvcAlarmPort >= 0 && now >= Table[p].SvcAlarmAt)
            {
                int port = Table[p].SvcAlarmPort;
                Table[p].SvcAlarmPort = -1;
                svcAlarms = svcAlarms - 1;
                IPC.PortPost(port, Table[p].SvcAlarmMsg, 0); // -1 only if the port is gone: nobody to tell
            }
            else if (Table[p].SvcAlarmPort >= 0 && (first == 0 || Table[p].SvcAlarmAt < first))
                first = Table[p].SvcAlarmAt;
            p = p + 1;
        }
        if (first != 0)
            first = Clock.NowMs() + (first - now);              // the clock the timer is armed by
        return first;
    }

    /// <summary>SYS_SERVICE SVC_GEN without the big kernel lock (a TRY call,
    /// Syscall/SyscallLocal.cs): svcGen[id] - an array made once (SvcEnsure)
    /// whose words are only ever written whole, under the lock: one word
    /// read is its own snapshot. A bad id (errno) or no table yet: the
    /// shared path (NotLocal).</summary>
    public static int SvcGenLocal(int id)
    {
        int[] g = svcGen;
        int[] s = svcServerSlot;
        if (g == null || s == null || id <= 0 || id >= SVC_N)
            return SyscallLocal.NotLocal;
        // SYS_SERVICE is the system servers' alone, here as in Svc: anyone
        // else goes to the shared path, which refuses (EPERM, with errno) -
        // the same answer both ways. The flag from svcServerSlot, never the
        // process table (it may be replaced as it grows).
        int self = GetCurrentId();
        if (self < 0 || self >= s.Length || s[self] == 0)
            return SyscallLocal.NotLocal;
        return g[id];
    }

    /// <summary>SYS_SERVICE SVC_RUNTIME without the big kernel lock: two words
    /// behind a sequence count (Clock.RunMs). A system server's alone, as
    /// SvcGenLocal.</summary>
    public static int SvcRunTimeLocal(int us)
    {
        int[] s = svcServerSlot;
        int self = GetCurrentId();
        if (s == null || self < 0 || self >= s.Length || s[self] == 0)
            return SyscallLocal.NotLocal;
        if (us == 1)
            return (int)Clock.NowUs();
        return (int)Clock.RunMs();
    }

    // SvcIsServer of every slot again, for SvcGenLocal: an array made once
    // (SvcEnsure, SLOT_LIMIT words - never replaced, unlike the process
    // table) whose words are only ever written whole, with SvcIsServer
    // itself, under the big kernel lock (SetSvcServer).
    private static int[] svcServerSlot;

    private static void SetSvcServer(int pid, int v)
    {
        Table[pid].SvcIsServer = v;
        if (svcServerSlot != null && pid >= 0 && pid < svcServerSlot.Length)
            svcServerSlot[pid] = v;
    }

    // pid's one alarm: SVC_MSG_ALARM | token to `port` after ms (0 = cancel).
    private static void SvcArmAlarm(int pid, int port, int ms, int token)
    {
        int flags = X64.SaveFlagsAndCli();
        if (Table[pid].SvcAlarmPort >= 0)
        {
            Table[pid].SvcAlarmPort = -1;
            svcAlarms = svcAlarms - 1;
        }
        if (ms > 0)
        {
            Table[pid].SvcAlarmAt = Clock.RunMs() + ms;
            Table[pid].SvcAlarmMsg = M12.Abi.SyscallABI.SVC_MSG_ALARM | (token & 0xFFFF);
            Table[pid].SvcAlarmPort = port;
            svcAlarms = svcAlarms + 1;
            SysTimer.Note((Clock.NowMs() + ms) * 1000);
        }
        X64.RestoreFlags(flags);
    }

    /// <summary>SYS_INVARIANTS PI_NOTE_ALARM / PI_NOTE_DEAD (`test notice`):
    /// the real kernel-notice paths aimed at the CALLER's own port - an
    /// alarm through SvcTick, a death notice of service id exactly as
    /// SvcOnDeath posts it - so a test can fill its port and check that
    /// neither is lost. Own port only (like SVC_ALARM / SVC_WATCH): nothing
    /// reaches anyone else.</summary>
    public static int SvcTestNotice(int what, int port, int arg)
    {
        SvcEnsure();
        int self = GetCurrentId();
        if (OwnPort(self, port) == 0)
            return Capability.Fail(Capability.EPERM);
        if (what == 0)
        {
            SvcArmAlarm(self, port, 1, arg);
            return 0;
        }
        if (arg <= 0 || arg >= SVC_N)
            return Capability.Fail(Capability.EINVAL);
        int msg = M12.Abi.SyscallABI.SVC_MSG_DEAD | ((svcGen[arg] & 255) << 8) | arg;
        return IPC.PortPost(port, msg, arg);
    }

    /// <summary>PI_SVC_PORT (`test notice`): service id's registered port.
    /// Deliberately readable: a handle is a name, not a permission - the
    /// test shows that knowing it lets an ordinary process do nothing.</summary>
    public static int SvcPortOf(int id)
    {
        if (svcPort == null || id <= 0 || id >= SVC_N || svcPort[id] < 0)
            return Capability.Fail(Capability.ENOENT);
        return svcPort[id];
    }

    // 1 iff handle is a live port owned by pid.
    private static int OwnPort(int pid, int handle)
    {
        if (IPC.PortOwnerOf(handle) == pid)
            return 1;
        return 0;
    }

    /// <summary>The service (SVC_*) slot pid runs, -1 none (PanicScreen).</summary>
    public static int ServiceOfSlot(int pid)
    {
        return svcPid == null ? -1 : SvcIdOf(pid);
    }

    private static int SvcIdOf(int pid)
    {
        int id = 1;
        while (id < SVC_N)
        {
            if (svcPid[id] == pid)
                return id;
            id = id + 1;
        }
        return -1;
    }

    /// <summary>SVC_FIND: the n-th (0-based, in registration order) live,
    /// registered service of `kind`.</summary>
    private static int SvcFind(int kind, int n)
    {
        if (kind <= 0 || n < 0)
            return Capability.Fail(Capability.EINVAL);
        int last = 0;
        int k = 0;
        while (k <= n)
        {
            int best = -1;
            int id = 1;
            while (id < SVC_N)
            {
                if (svcPid[id] >= 0 && svcPort[id] >= 0 && svcKind[id] == kind && svcRegSeq[id] > last
                    && (best < 0 || svcRegSeq[id] < svcRegSeq[best]))
                    best = id;
                id = id + 1;
            }
            if (best < 0)
                return Capability.Fail(Capability.ENOENT);
            if (k == n)
                return best;
            last = svcRegSeq[best];
            k = k + 1;
        }
        return Capability.Fail(Capability.ENOENT);
    }

    /// <summary>SYS_SERVICE - see SyscallABI.inc.</summary>
    // SVC_BOOTINFO (anyone, read-only): what the boot made of the loader's info
    private static int BootInfo(int what)
    {
        if (what == M12.Abi.SyscallABI.BOOTINFO_MODULES)
            return Multiboot.GetModuleCount();
        if (what == M12.Abi.SyscallABI.BOOTINFO_MOVED)
            return Multiboot.ModulesMoved;
        if (what == M12.Abi.SyscallABI.BOOTINFO_CHANGED)
            return Multiboot.ModulesChanged();
        if (what == M12.Abi.SyscallABI.BOOTINFO_RSDP)
            return ACPI.RsdpFrom;
        if (what == M12.Abi.SyscallABI.BOOTINFO_FRAMETABLE)
            return Memory.FrameMetaInRam();
        if (what == M12.Abi.SyscallABI.BOOTINFO_TIME_SOURCE)
            return RTC.Source;
        if (what == M12.Abi.SyscallABI.BOOTINFO_EFI_TIME_STATUS)
            return EfiRuntime.Status;
        if (what == M12.Abi.SyscallABI.BOOTINFO_TIME_EFI)
            return (int)EfiRuntime.Epoch;
        if (what == M12.Abi.SyscallABI.BOOTINFO_TIME_CMOS)
            return (int)RTC.CmosEpoch;
        if (what == M12.Abi.SyscallABI.BOOTINFO_TIME_BOOT)
        {
            if (RTC.Valid() == 0)
                return -1;
            return (int)RTC.BootEpochSeconds();
        }
        if (what == M12.Abi.SyscallABI.BOOTINFO_EFI_ZONE)
            return EfiRuntime.Zone;
        if (what == M12.Abi.SyscallABI.BOOTINFO_EFI_DAYLIGHT)
            return EfiRuntime.Daylight;
        if (what == M12.Abi.SyscallABI.BOOTINFO_PAT)
            return Pat.State();
        if (what == M12.Abi.SyscallABI.BOOTINFO_FB_WC)
            return Pat.WcMappings;
        if (what == M12.Abi.SyscallABI.BOOTINFO_LOADER)
            return Multiboot.LoaderKind;
        if (what == M12.Abi.SyscallABI.BOOTINFO_RTC_OFFSET)
            return Multiboot.RtcOffset;
        if (what == M12.Abi.SyscallABI.BOOTINFO_RTC_OFFSET_GIVEN)
            return Multiboot.RtcOffsetGiven;
        if (what == M12.Abi.SyscallABI.BOOTINFO_FB_CACHE)
            return PciConfig.FbCache;
        if (what == M12.Abi.SyscallABI.BOOTINFO_FB_RAM_PAGES)
            return PciConfig.FbRamPages;
        if (what == M12.Abi.SyscallABI.BOOTINFO_FB_SPLITS)
            return PciConfig.FbSplits;
        if (what == M12.Abi.SyscallABI.BOOTINFO_FB_SPLIT_TEST)
            return PciConfig.SplitSelfTest;
        if (what == M12.Abi.SyscallABI.BOOTINFO_FB_SPLIT_SYNTH)
            return PciConfig.SplitSynthTest;
        if (what == M12.Abi.SyscallABI.BOOTINFO_PANIC_SCREEN)
            return PanicScreen.State();
        if (what == M12.Abi.SyscallABI.BOOTINFO_PANIC_MAP)
            return PanicScreen.MapSelfTest;
        if (what == M12.Abi.SyscallABI.BOOTINFO_BOOTVOL_LO || what == M12.Abi.SyscallABI.BOOTINFO_BOOTVOL_HI)
        {
            if (Multiboot.BootVolKnown == 0)
                return -1;
            if (what == M12.Abi.SyscallABI.BOOTINFO_BOOTVOL_HI)
                return (Multiboot.BootVol >> 16) & 0xFFFF;
            return Multiboot.BootVol & 0xFFFF;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    public static int Svc(int op, int a, int b)
    {
        SvcEnsure();
        int self = GetCurrentId();
        // Init (not a server) starts the USB host controller's driver again
        // when it reaped it and no client has (the keyboard needs it even
        // when nobody asks the USB disk for anything): only SVC_USB, only
        // while no instance lives - never a kill
        if (op == M12.Abi.SyscallABI.SVC_RESTART && a == M12.Abi.SyscallABI.SVC_USB && self == INIT_PID)
        {
            if (svcPid[a] >= 0)
                return 0;
            svcRestarts = svcRestarts + 1;
            return UserPidOfSlot(SvcStart(a));
        }
        // ... and learns its pid here, never from a message: anyone may send
        // Init one, and Init tells the keyboard whom to subscribe to (if
        // an announce's sender were taken, a forged one would win the keyboard)
        if (op == M12.Abi.SyscallABI.SVC_PID && a == M12.Abi.SyscallABI.SVC_USB && self == INIT_PID)
        {
            if (svcPid[a] < 0)
                return Capability.Fail(Capability.ESRCH);
            return UserPidOfSlot(svcPid[a]);
        }
        if (op == M12.Abi.SyscallABI.SVC_BOOTINFO)
            return BootInfo(a);
        if (IsSystemServer(self) == 0)
            return Capability.Fail(Capability.EPERM);
        if (op == M12.Abi.SyscallABI.SVC_RUNTIME)
            return a == 1 ? (int)Clock.NowUs() : (int)Clock.RunMs();
        if (op == M12.Abi.SyscallABI.SVC_BOOTVOL)
        {
            if (Multiboot.BootVolKnown == 0)
                return Capability.Fail(Capability.ENOENT);
            return a == 1 ? (Multiboot.BootVol >> 16) & 0xFFFF : Multiboot.BootVol & 0xFFFF;
        }
        // Every port handed in must be the caller's own (see IPC.PortOwnerOf).
        if (op == M12.Abi.SyscallABI.SVC_REGISTER && OwnPort(self, a) == 0)
            return Capability.Fail(Capability.EPERM);
        if (op == M12.Abi.SyscallABI.SVC_ALARM && OwnPort(self, a) == 0)
            return Capability.Fail(Capability.EPERM);
        if (op == M12.Abi.SyscallABI.SVC_WATCH && OwnPort(self, b) == 0)
            return Capability.Fail(Capability.EPERM);
        if (op == M12.Abi.SyscallABI.SVC_SETKIND)
        {
            int sid = SvcIdOf(self);
            if (sid < 0)
                return Capability.Fail(Capability.EPERM);
            svcKind[sid] = a;
            return 0;
        }
        if (op == M12.Abi.SyscallABI.SVC_FIND)
            return SvcFind(a, b);
        if (op == M12.Abi.SyscallABI.SVC_REGISTER)
        {
            int id = 1;
            while (id < SVC_N)
            {
                if (svcPid[id] == self)
                {
                    svcPort[id] = a;
                    svcRegCount = svcRegCount + 1;
                    svcRegSeq[id] = svcRegCount;
                    return id;
                }
                id = id + 1;
            }
            return Capability.Fail(Capability.EPERM);
        }
        if (op == M12.Abi.SyscallABI.SVC_ALARM)
        {
            SvcArmAlarm(self, a, b & 0xFFFF, (b >> 16) & 0xFFFF);
            return 0;
        }
        if (a <= 0 || a >= SVC_N)
            return Capability.Fail(Capability.EINVAL);
        if (op == M12.Abi.SyscallABI.SVC_LOOKUP)
        {
            if (svcPort[a] < 0)
                return Capability.Fail(Capability.EAGAIN);
            return svcPort[a];
        }
        if (op == M12.Abi.SyscallABI.SVC_PID)
        {
            if (svcPid[a] < 0)
                return Capability.Fail(Capability.ESRCH);
            return UserPidOfSlot(svcPid[a]);
        }
        if (op == M12.Abi.SyscallABI.SVC_GEN)
            return svcGen[a];
        if (op == M12.Abi.SyscallABI.SVC_WATCH)
        {
            int free = -1;
            int w = 0;
            while (w < SVC_WATCHERS)
            {
                int s = a * SVC_WATCHERS + w;
                if (svcWatchPid[s] == self || (free < 0 && svcWatchPid[s] < 0))
                    free = s;
                w = w + 1;
            }
            if (free < 0)
                return Capability.Fail(Capability.ENOMEM);
            svcWatchPid[free] = self;
            svcWatchPort[free] = b;
            return 0;
        }
        if (op == M12.Abi.SyscallABI.SVC_RESTART)
        {
            if (a == M12.Abi.SyscallABI.SVC_VFS)
                return Capability.Fail(Capability.EINVAL);
            if ((svcGen[a] & 255) != (b & 255))
                return 0;                         // already restarted by someone else
            int old = svcPid[a];
            if (old >= 0 && old != self)
            {
                svcForceKill = 1;
                KillOneWith(old, 128 + Signal.SIGKILL);   // a hung instance
                svcForceKill = 0;
            }
            svcRestarts = svcRestarts + 1;
            Terminal.Write("kernel: restarting service ");
            Terminal.Write(a);
            Terminal.WriteLine();
            return UserPidOfSlot(SvcStart(a));
        }
        return Capability.Fail(Capability.EINVAL);
    }
}
