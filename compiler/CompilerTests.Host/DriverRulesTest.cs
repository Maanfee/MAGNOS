using M12.User;
using M12.User.DDK;

namespace M12.CompilerTests;

/// <summary>
/// The driver framework's rules (os/M12.User.DDK; docs/DriverFramework.md):
/// which driver a device gets, Magnos's own table, when a driver is started
/// again and when it is given up. They make no system call, so they run here on
/// .NET and in `test compiler` in ring 3 alike.
/// </summary>
public static class DriverRulesTest
{
    private const string Suite = "DriverRulesTest";
    private static int failures;

    private static void Eq(int check, long expected, long actual)
    {
        if (expected == actual)
            return;
        failures = failures + 1;
        CT.FailValues(Suite, "value", check, (int)expected, (int)actual);
    }

    private static void Is(int check, bool ok)
    {
        Eq(check, 1, ok ? 1 : 0);
    }

    private static void Text(int check, string expected, string actual)
    {
        if (!CT.SameText(Suite, check, expected, actual))
            failures = failures + 1;
    }

    public static int Run()
    {
        failures = 0;
        Matches();
        Find();
        Faults();
        System();
        Policy();
        Life();
        Endings();
        Stops();
        return failures == 0 ? 1 : 0;
    }

    private const int Card = 0x10D38086;           // vendor 8086, device 10D3

    private static void Matches()
    {
        DriverMatch id = DriverMatch.Id(0x8086, 0x10D3);
        Eq(1, DriverMatch.ById, id.Of(Card, 0x020000));
        Eq(2, DriverMatch.None, id.Of(0x10D38087, 0x020000));     // the vendor differs
        Eq(3, DriverMatch.None, id.Of(0x10D48086, 0x020000));     // the device differs
        // a device number above 0x7FFF: the id is negative as an int
        Eq(4, DriverMatch.ById, DriverMatch.Id(0x10EC, 0x8168).Of(unchecked((int)0x816810EC), 0x020000));
        DriverMatch cls = DriverMatch.Class(0x010601);
        Eq(5, DriverMatch.ByClass, cls.Of(1, 0x010601));
        Eq(6, DriverMatch.None, cls.Of(1, 0x010602));             // the interface differs
        DriverMatch sub = DriverMatch.Subclass(0x0106);
        Eq(7, DriverMatch.BySubclass, sub.Of(1, 0x010602));
        Eq(8, DriverMatch.None, sub.Of(1, 0x010802));
        Is(9, DriverMatch.Id(1, 0).Valid());                      // a device number may be 0, a vendor not
        Is(10, !DriverMatch.Id(0, 1).Valid());
        Is(11, !DriverMatch.Id(0xFFFF, 1).Valid());
        Is(12, !DriverMatch.Class(0x1000000).Valid());
        Is(13, !DriverMatch.Subclass(0x010601).Valid());          // a whole class code given as a subclass
        Is(14, !DriverMatch.Class(0x0106).Same(DriverMatch.Subclass(0x0106)));
    }

    private static DriverEntry Row(string name, DriverMatch match)
    {
        return new DriverEntry(name, match, "DRV/" + name + ".ELF", DriverKind.Block);
    }

    private static string NameOf(DriverEntry e)
    {
        return e == null ? "none" : e.Name;
    }

    private static void Find()
    {
        // the least exact first: the order alone must not decide
        DriverTable t = new DriverTable(new DriverEntry[]
        {
            Row("sub", DriverMatch.Subclass(0x0200)),
            Row("cls", DriverMatch.Class(0x020000)),
            Row("id", DriverMatch.Id(0x8086, 0x10D3)),
            Row("late", DriverMatch.Class(0x020000)),
        });
        Text(20, "id", NameOf(t.Find(Card, 0x020000)));
        Text(21, "cls", NameOf(t.Find(1, 0x020000)));             // before "late": the first of one strength
        Text(22, "sub", NameOf(t.Find(1, 0x020001)));
        Text(23, "none", NameOf(t.Find(1, 0x030000)));
        Text(24, "none", NameOf(new DriverTable(new DriverEntry[0]).Find(Card, 0x020000)));
    }

    private static string Fault(params DriverEntry[] rows)
    {
        return new DriverTable(rows).Check() ?? "right";
    }

    private static void Faults()
    {
        DriverMatch id = DriverMatch.Id(1, 2);
        Text(30, "right", Fault(Row("a", id), Row("b", DriverMatch.Class(2)), Row("c", DriverMatch.Subclass(2))));
        Text(31, "b: the same match as a", Fault(Row("a", id), Row("x", DriverMatch.Id(1, 3)), Row("b", DriverMatch.Id(1, 2))));
        Text(32, "a: two rows with this name", Fault(Row("a", id), Row("a", DriverMatch.Id(1, 3))));
        Text(33, "a: no device can match", Fault(Row("a", DriverMatch.Id(0xFFFF, 1))));
        Text(34, "a: neither a program nor a service", Fault(new DriverEntry("a", id, DriverEntry.NoService, DriverKind.Usb)));
        Text(35, "a: neither a program nor a service", Fault(new DriverEntry("a", id, "", DriverKind.Usb)));
        Text(36, "a: the limit is 0", Fault(new DriverEntry("a", id, "X", DriverKind.Usb, 0)));
        Text(37, "row 1 has no name", Fault(Row("a", id), Row("", DriverMatch.Id(1, 3))));
    }

    // Magnos's own table
    private static void System()
    {
        DriverTable t = SystemDrivers.Table();
        Text(40, "right", t.Check() ?? "right");
        Text(41, "ahci", NameOf(t.Find(0x29228086, 0x010601)));   // the controllers of the harness's machine
        Text(42, "nvme", NameOf(t.Find(0x00101B36, 0x010802)));
        Text(43, "xhci", NameOf(t.Find(0x000D1B36, 0x0C0330)));
        Text(44, "e1000e", NameOf(t.Find(Card, 0x020000)));
        Text(45, "none", NameOf(t.Find(0x100E8086, 0x020000)));   // the 82540EM: no messages, no driver
        Text(46, "none", NameOf(t.Find(0x29348086, 0x0C0300)));   // USB 1 (UHCI) is not xHCI
        int boot = 0;
        for (int i = 0; i < t.Count; i++)
            if (t[i].Boot)
                boot = boot + 1;
        Eq(47, 3, boot);
        DriverEntry card = t.Find(Card, 0x020000);
        Is(48, card != null && !card.Boot);
    }

    private static void Policy()
    {
        RestartPolicy p = new RestartPolicy(false);
        Eq(50, 0, p.Failed(10));
        Eq(51, 1000, p.Failed(10));
        Eq(52, 4000, p.Failed(59999));                            // not a clean run yet
        Eq(53, RestartPolicy.GiveUp, p.Failed(10));
        Eq(54, RestartPolicy.GiveUp, p.Failed(10));               // and it stays so
        // three failures, a clean minute, and the count begins again
        p = new RestartPolicy(false);
        p.Failed(1);
        p.Failed(1);
        p.Failed(1);
        Eq(55, 0, p.Failed(60000));
        Eq(56, 1000, p.Failed(1));
        // a year of a driver that dies once a week
        p = new RestartPolicy(false);
        int wrong = 0;
        for (int week = 0; week < 52; week++)
            if (p.Failed(7L * 24 * 3600 * 1000) != 0)
                wrong = wrong + 1;
        Eq(57, 0, wrong);
        // a critical one is never given up, and never without its pause
        p = new RestartPolicy(true);
        Eq(58, 0, p.Failed(1));
        Eq(59, 1000, p.Failed(1));
        for (int i = 0; i < 100; i++)
            if (p.Failed(1) != 4000)
                wrong = wrong + 1;
        Eq(60, 0, wrong);
    }

    private static void At(int check, DriverLife d, DriverState state, DriverAction next, long now)
    {
        Eq(check, (int)state, (int)d.State);
        Eq(check + 1, (int)next, (int)d.Next(now));
    }

    // starts, dies four times in a row, is given up. The clock is past 2^31 ms
    // (25 days): nothing may keep a time in an int
    private static void Life()
    {
        long t = 3000000000L;
        DriverLife d = new DriverLife(false, 2000);
        At(100, d, DriverState.Unbound, DriverAction.None, t);
        Is(102, d.NextAt() == long.MaxValue);
        Is(103, !d.Ready());                                      // nothing was started
        d.Bind(t);
        At(104, d, DriverState.Waiting, DriverAction.Start, t);
        d.Started(t);
        At(106, d, DriverState.Starting, DriverAction.None, t + 1999);
        Is(108, d.NextAt() == t + 2000);
        Is(109, d.Ready());
        At(110, d, DriverState.Running, DriverAction.None, t + 1000000);
        Is(112, d.NextAt() == long.MaxValue);
        Is(113, !d.Ready());                                      // said twice

        d.Exited(139, t + 5000);                                  // a crash: at once
        At(114, d, DriverState.Waiting, DriverAction.Start, t + 5000);
        d.Started(t + 5000);
        d.Ready();
        d.Exited(DriverExit.Hardware, t + 6000);                  // after 1 s
        At(116, d, DriverState.Waiting, DriverAction.None, t + 6999);
        Is(118, d.NextAt() == t + 7000);
        At(119, d, DriverState.Waiting, DriverAction.Start, t + 7000);
        d.Started(t + 7000);
        // not ready in time: ended, once, and its end is the third failure
        At(121, d, DriverState.Starting, DriverAction.Kill, t + 9000);
        At(123, d, DriverState.Starting, DriverAction.None, t + 9001);
        Is(125, !d.Ready());                                      // too late
        d.Exited(137, t + 9010);
        At(126, d, DriverState.Waiting, DriverAction.None, t + 13009);
        At(128, d, DriverState.Waiting, DriverAction.Start, t + 13010);
        d.Started(t + 13010);
        Is(130, d.Ready());                                       // the new one is not the old one's "too late"
        d.Exited(139, t + 13020);
        At(131, d, DriverState.Failed, DriverAction.None, t + 9000000);
        Eq(133, 4, d.Starts);
        d.Exited(139, t + 13030);                                 // told again: nothing
        Eq(134, (int)DriverState.Failed, (int)d.State);
    }

    private static DriverLife Up(bool critical, bool ready)
    {
        DriverLife d = new DriverLife(critical, 2000);
        d.Bind(0);
        d.Started(0);
        if (ready)
            d.Ready();
        return d;
    }

    // what each exit code brings
    private static void Endings()
    {
        DriverLife d = Up(false, true);
        d.Exited(DriverExit.Done, 10);
        At(200, d, DriverState.Stopped, DriverAction.None, 100000);
        d = Up(false, false);
        d.Exited(DriverExit.NotSupported, 10);                    // no second try
        At(202, d, DriverState.Failed, DriverAction.None, 100000);
        Eq(204, 1, d.Starts);

        // resets of a driver that was up: at once, however many
        d = Up(false, true);
        int wrong = 0;
        for (int i = 1; i <= 20; i++)
        {
            d.Exited(DriverExit.Reset, i);
            if (d.Next(i) != DriverAction.Start)
                wrong = wrong + 1;
            d.Started(i);
            d.Ready();
        }
        Eq(205, 0, wrong);
        // one that asks for a reset before it was ever ready: a failure
        d = Up(false, false);
        d.Exited(DriverExit.Reset, 1);
        d.Started(1);
        d.Exited(DriverExit.Reset, 2);
        At(206, d, DriverState.Waiting, DriverAction.None, 1001);

        // the shell's end (0) is no reason to stay without a shell
        d = Up(true, true);
        d.Exited(DriverExit.Done, 10);
        At(208, d, DriverState.Waiting, DriverAction.Start, 10);
        d = Up(true, true);
        d.Exited(DriverExit.NotSupported, 10);
        At(210, d, DriverState.Waiting, DriverAction.Start, 10);

        // the program is not there
        d = new DriverLife(false, 2000);
        d.Bind(0);
        d.StartFailed();
        At(212, d, DriverState.Failed, DriverAction.None, 100000);
        Eq(214, 0, d.Starts);
    }

    private static void Stops()
    {
        DriverLife d = Up(false, true);
        Is(220, d.Stop());                                        // a process to end
        Eq(221, (int)DriverState.Running, (int)d.State);          // not before it is gone
        d.Exited(137, 10);
        At(222, d, DriverState.Stopped, DriverAction.None, 100000);
        d = Up(false, false);
        Is(224, d.Stop());
        Is(225, !d.Ready());                                      // ready, but being ended
        d.Exited(137, 10);
        Eq(226, (int)DriverState.Stopped, (int)d.State);
        d = Up(false, true);
        d.Exited(139, 10);
        d.Exited(139, 10);
        Is(227, !d.Stop());                                       // between two starts: no process
        At(228, d, DriverState.Stopped, DriverAction.None, 100000);
    }
}
