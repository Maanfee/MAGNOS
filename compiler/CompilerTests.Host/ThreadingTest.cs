using System.Threading;

namespace M12.CompilerTests;

/// <summary>
/// System.Threading (C# roadmap phase 3, docs/CSharpCompatibility.md 3.x).
/// Like every shared suite (CT.cs): the host CLR is the oracle of the expected
/// values, then the same source runs on Magnos.
///
///   41xx  3.4 Interlocked, Volatile, MemoryBarrier, the `volatile` modifier,
///         `event` fields (their add / remove use Interlocked.CompareExchange)
///   43xx - 45xx  ThreadTest.cs: Thread, Monitor, [ThreadStatic]
///   46xx - 47xx  TaskTest.cs: Task, cancellation, async / await
/// </summary>
public static partial class ThreadingTest
{
    private static int pass;

    private static void Check(int id, int expected, int actual)
    {
        if (expected != actual)
        {
            CT.FailValues("ThreadingTest", "check", id, expected, actual);
            pass = 0;
        }
    }

    private static void Check(int id, bool ok)
    {
        Check(id, 1, ok ? 1 : 0);
    }

    public static int Run()
    {
        pass = 1;
        Interlockeds();
        Volatiles();
        Events();
        Threads();
        Monitors();
        ThreadStatics();
        Tasks();
        Asyncs();
        return pass;
    }

    // ------------------------------------------------- 41xx  3.4 Interlocked

    private enum TtColor : short { Red = 1, Green = 2, Blue = 3 }

    private sealed class TtNode
    {
        public int Id;
        public TtNode Next;

        public TtNode(int id)
        {
            Id = id;
        }
    }

    private static int shared;
    private static long sharedLong;
    private static TtNode head;
    private static string label;

    private static void Interlockeds()
    {
        int i = 5;
        Check(4101, 6, Interlocked.Increment(ref i));
        Check(4102, 5, Interlocked.Decrement(ref i));
        Check(4103, 12, Interlocked.Add(ref i, 7));
        Check(4104, 12, Interlocked.Exchange(ref i, 40));
        Check(4105, i == 40 && Interlocked.CompareExchange(ref i, 41, 40) == 40 && i == 41);
        // the comparand does not match: the value is returned, nothing changes
        Check(4106, Interlocked.CompareExchange(ref i, 99, 40) == 41 && i == 41);
        i = int.MaxValue;
        Check(4107, int.MinValue, Interlocked.Increment(ref i));       // wraps, as .NET
        Check(4108, int.MaxValue, Interlocked.Decrement(ref i));
        i = 0b1100;
        Check(4109, Interlocked.And(ref i, 0b0110) == 0b1100 && i == 0b0100);
        Check(4110, Interlocked.Or(ref i, 0b0011) == 0b0100 && i == 0b0111);

        uint u = uint.MaxValue;
        Check(4111, Interlocked.Increment(ref u) == 0 && Interlocked.Decrement(ref u) == uint.MaxValue);
        Check(4112, Interlocked.Add(ref u, 3) == 2 && Interlocked.Exchange(ref u, 0x80000001) == 2
            && Interlocked.CompareExchange(ref u, 7, 0x80000001) == 0x80000001 && u == 7);

        long l = 0xFFFFFFFFL;
        Check(4113, Interlocked.Increment(ref l) == 0x100000000L && Interlocked.Add(ref l, 1L << 40) == 0x10100000000L);
        Check(4114, Interlocked.Decrement(ref l) == 0x100FFFFFFFFL && Interlocked.Read(ref l) == 0x100FFFFFFFFL);
        Check(4115, Interlocked.Exchange(ref l, -5L) == 0x100FFFFFFFFL && Interlocked.CompareExchange(ref l, 6L, -5L) == -5L && l == 6L);
        Check(4116, Interlocked.CompareExchange(ref l, 9L, 6L + (1L << 32)) == 6L && l == 6L);   // all 64 bits are compared
        Check(4117, Interlocked.And(ref l, 4L) == 6L && Interlocked.Or(ref l, 1L << 50) == 4L && l == (1L << 50) + 4);
        ulong ul = ulong.MaxValue;
        Check(4118, Interlocked.Increment(ref ul) == 0 && Interlocked.Exchange(ref ul, 8) == 0 && Interlocked.Read(ref ul) == 8);

        double d = 1.5;
        Check(4119, Interlocked.Exchange(ref d, 2.5) == 1.5 && Interlocked.CompareExchange(ref d, -0.25, 2.5) == 2.5 && d == -0.25);
        float f = 0.5f;
        Check(4120, Interlocked.Exchange(ref f, 4f) == 0.5f && Interlocked.CompareExchange(ref f, 8f, 3f) == 4f && f == 4f);

        // the small ones leave their neighbours alone
        byte[] bytes = { 1, 2, 3, 4 };
        Check(4121, Interlocked.Exchange(ref bytes[1], (byte)200) == 2 && Interlocked.CompareExchange(ref bytes[2], (byte)201, (byte)3) == 3);
        Check(4122, bytes[0] == 1 && bytes[1] == 200 && bytes[2] == 201 && bytes[3] == 4);
        short[] shorts = { -1, -2, -3 };
        Check(4123, Interlocked.Exchange(ref shorts[1], (short)-300) == -2 && Interlocked.CompareExchange(ref shorts[1], (short)7, (short)-300) == -300
            && shorts[0] == -1 && shorts[1] == 7 && shorts[2] == -3);

        // references: by identity; fields, array elements, strings, enums
        var a = new TtNode(1);
        var b = new TtNode(2);
        TtNode slot = a;
        Check(4124, Interlocked.Exchange(ref slot, b) == a && slot == b);
        Check(4125, Interlocked.CompareExchange(ref slot, a, a) == b && slot == b && Interlocked.CompareExchange(ref slot, a, b) == b && slot == a);
        Check(4126, Interlocked.CompareExchange(ref slot, null, a) == a && slot == null && Interlocked.CompareExchange(ref slot, b, null) == null && slot.Id == 2);
        var nodes = new TtNode[2];
        Interlocked.Exchange(ref nodes[1], a);
        Check(4127, nodes[0] == null && nodes[1] == a);
        object o = a;
        Check(4128, Interlocked.Exchange(ref o, b) == a && Interlocked.CompareExchange(ref o, null, b) == b && o == null);
        label = "one";
        string one = label;
        Check(4129, CT.Text("one"), CT.Text(Interlocked.Exchange(ref label, "two")));
        Check(4130, Interlocked.CompareExchange(ref label, "three", one) != one && CT.Text(label) == CT.Text("two"));
        TtColor color = TtColor.Red;
        Check(4131, Interlocked.CompareExchange(ref color, TtColor.Blue, TtColor.Red) == TtColor.Red && color == TtColor.Blue);
        bool flag = false;
        Check(4132, !Interlocked.Exchange(ref flag, true) && flag);

        // statics and a lock-free push / pop
        shared = 0;
        sharedLong = 0;
        for (int k = 0; k < 1000; k++)
        {
            Interlocked.Increment(ref shared);
            Interlocked.Add(ref sharedLong, k);
        }
        Check(4133, shared == 1000 && sharedLong == 499500);
        head = null;
        for (int k = 1; k <= 5; k++)
            Push(new TtNode(k));
        int order = 0;
        for (TtNode n = Pop(); n != null; n = Pop())
            order = order * 10 + n.Id;
        Check(4134, 54321, order);

        // a null location is a NullReferenceException, not a write to address 0
        int thrown = 0;
        TtNode none = null;
        try
        {
            Interlocked.Increment(ref none.Id);
        }
        catch (System.NullReferenceException)
        {
            thrown = 1;
        }
        Check(4135, 1, thrown);
    }

    private static void Push(TtNode n)
    {
        TtNode seen;
        do
        {
            seen = Volatile.Read(ref head);
            n.Next = seen;
        }
        while (Interlocked.CompareExchange(ref head, n, seen) != seen);
    }

    private static TtNode Pop()
    {
        while (true)
        {
            TtNode seen = Volatile.Read(ref head);
            if (seen == null || Interlocked.CompareExchange(ref head, seen.Next, seen) == seen)
                return seen;
        }
    }

    private static volatile int vInt;
    private static volatile bool vFlag;
    private static volatile TtNode vNode;

    private sealed class TtVolatile
    {
        public volatile int Count;
        public volatile byte Small;
    }

    private static void Volatiles()
    {
        int i = 3;
        long l = 1L << 40;
        double d = 0.125;
        bool b = true;
        var n = new TtNode(9);
        TtNode r = n;
        Volatile.Write(ref i, Volatile.Read(ref i) + 1);
        Volatile.Write(ref l, Volatile.Read(ref l) + 1);
        Volatile.Write(ref d, Volatile.Read(ref d) * 2);
        Volatile.Write(ref b, !Volatile.Read(ref b));
        Check(4141, i == 4 && l == (1L << 40) + 1 && d == 0.25 && !b);
        Check(4142, 9, Volatile.Read(ref r).Id);
        Volatile.Write(ref r, null);
        Check(4143, r == null);
        Interlocked.MemoryBarrier();
        Thread.MemoryBarrier();
        // the modifier: statics, fields, small fields
        vInt = 10;
        vInt += 5;
        vFlag = true;
        vNode = n;
        var v = new TtVolatile();
        v.Count = vInt;
        v.Count++;
        v.Small = 255;
        v.Small++;
        Check(4144, vInt == 15 && vFlag && vNode.Id == 9 && v.Count == 16 && v.Small == 0);
#pragma warning disable CS0420   // a volatile field by reference: what Interlocked is for
        Check(4145, 16, Interlocked.Increment(ref vInt));
#pragma warning restore CS0420
    }

    // `event` without accessors: add / remove in a CompareExchange loop
    private delegate void TtHandler(int x);

    private sealed class TtSource
    {
        public event TtHandler Changed;
        public event System.Action Done;
        public static event TtHandler Global;

        public void Raise(int x)
        {
            if (Changed != null)
                Changed(x);
            Done?.Invoke();
        }

        public static void RaiseGlobal(int x)
        {
            Global?.Invoke(x);
        }
    }

    private static int events;

    private static void AddTen(int x)
    {
        events += x * 10;
    }

    private static void Events()
    {
        events = 0;
        var s = new TtSource();
        s.Raise(1);                                  // no subscriber
        Check(4151, 0, events);
        s.Changed += AddTen;
        s.Changed += x => events += x;
        s.Done += () => events += 1000;
        s.Raise(2);
        Check(4152, 1022, events);
        s.Changed -= AddTen;
        s.Raise(3);
        Check(4153, 2025, events);
        s.Changed -= AddTen;                         // not there: no change
        TtSource.Global += AddTen;
        TtSource.RaiseGlobal(5);
        TtSource.Global -= AddTen;
        TtSource.RaiseGlobal(5);
        Check(4154, 2075, events);
    }
}
