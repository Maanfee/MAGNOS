// Groups 23-26 of BclTest: files, readers and writers, threads and async (C#
// roadmap 4.1). Paths are shown with '/', line ends as '/'.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace M12.CompilerTests;

public static partial class BclTest
{
    private static string _dir = "(no directory yet)";

    // the error's type; its message without the directory
    private static void E(string name, Func<object?> f)
    {
        try
        {
            P(name, f());
        }
        catch (Exception e)
        {
            L(name + "=" + e.GetType().Name);
        }
    }

    private static string S(string path) { return path.Replace(_dir, "@").Replace('\\', '/'); }
    private static IEnumerable<string> Names(IEnumerable<string> paths) { return paths.Select(S).OrderBy(x => x, StringComparer.Ordinal); }

    // ---- 23: files and directories

    private static void Files()
    {
        foreach (string p in new[] { "a/b/c.txt", "c", "a/", "", ".x", "a.b/c", "a/b.tar.gz", "a/b." })
        {
            P(p, Path.GetFileName(p), Path.GetExtension(p), Path.GetFileNameWithoutExtension(p), S(Path.GetDirectoryName(p) ?? "null"));
            P(Path.HasExtension(p), S(Path.ChangeExtension(p, "z")!), S(Path.Combine(p, "q")), S(Path.Join(p, "/r")), Path.IsPathRooted(p));
        }
        P(S(Path.Combine("a", "/b")), S(Path.Combine("a", "b", "c")), Path.EndsInDirectorySeparator("a/"), Path.TrimEndingDirectorySeparator("a/"), S(Path.GetRelativePath("a/b", "a/c/d")));
        _dir = Path.Combine(Path.GetTempPath(), "M12BCL");
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
        P(Directory.Exists(_dir), Directory.CreateDirectory(_dir).Exists, Directory.Exists(_dir));
        string f = Path.Combine(_dir, "ONE.TXT");
        P(File.Exists(f), File.Exists(_dir), Directory.Exists(f));
        File.WriteAllText(f, "héllo\nworld");
        P(File.Exists(f), File.ReadAllText(f), File.ReadAllBytes(f).Length, new FileInfo(f).Length, File.ReadAllLines(f));
        File.AppendAllText(f, "\r\nmore\n");
        P("lines", File.ReadAllLines(f), File.ReadLines(f).Count());
        File.WriteAllLines(f, new[] { "x", "y" });
        P("written", File.ReadAllText(f).Replace("\r\n", "\n"));
        File.WriteAllText(f, "é", Encoding.Unicode);
        P("unicode", Hex(File.ReadAllBytes(f)), File.ReadAllText(f), File.ReadAllText(f, Encoding.UTF8));
        File.WriteAllBytes(f, new byte[] { 1, 2, 3 });
        P("bytes", Hex(File.ReadAllBytes(f)));
        string g = Path.Combine(_dir, "TWO.BIN");
        File.Copy(f, g);
        E("copy again", () => { File.Copy(f, g); return 1; });
        File.Copy(f, g, true);
        E("move over", () => { File.Move(f, g); return 1; });
        File.Move(f, g, true);
        P("moved", File.Exists(f), Hex(File.ReadAllBytes(g)));
        File.Delete(f);
        E("read missing", () => File.ReadAllText(f));
        E("open missing dir", () => File.ReadAllText(Path.Combine(_dir, "NO/X")));
        E("read directory", () => File.ReadAllText(_dir));
        E("delete in missing", () => { File.Delete(Path.Combine(_dir, "NO/X")); return 1; });
        E("empty name", () => File.ReadAllText(""));
        E("null name", () => File.ReadAllText(null!));
        E("new again", () => new FileStream(g, FileMode.CreateNew));
        E("truncate missing", () => new FileStream(f, FileMode.Truncate));
        E("mode", () => new FileStream(g, FileMode.Create, FileAccess.Read));
        Directory.CreateDirectory(Path.Combine(_dir, "SUB/DEEP"));
        File.WriteAllText(Path.Combine(_dir, "SUB/A.TXT"), "a");
        File.WriteAllText(Path.Combine(_dir, "SUB/DEEP/B.TXT"), "b");
        P("files", Names(Directory.GetFiles(_dir)), Names(Directory.GetFiles(_dir, "*.TXT", SearchOption.AllDirectories)));
        P("directories", Names(Directory.GetDirectories(_dir)), Names(Directory.GetDirectories(_dir, "*", SearchOption.AllDirectories)), Names(Directory.GetFileSystemEntries(_dir)));
        P("pattern", Names(Directory.GetFiles(_dir, "T?O.*")), Names(Directory.EnumerateFiles(_dir, "*X*")));
        E("not empty", () => { Directory.Delete(Path.Combine(_dir, "SUB")); return 1; });
        E("no directory", () => { Directory.Delete(Path.Combine(_dir, "NONE")); return 1; });
        E("list missing", () => Directory.GetFiles(Path.Combine(_dir, "NONE")));
        E("make on file", () => Directory.CreateDirectory(g));
        Directory.Move(Path.Combine(_dir, "SUB"), Path.Combine(_dir, "NEW"));
        P("moved directory", Names(Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)));
        var info = new FileInfo(g);
        P(info.Name, info.Extension, info.Exists, info.Directory!.Name, (info.Attributes & FileAttributes.Directory) == 0);
        E("missing length", () => new FileInfo(f).Length);
        var when = new DateTime(2020, 5, 6, 7, 8, 10, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(g, when);
        P("time", File.GetLastWriteTimeUtc(g), File.GetLastWriteTimeUtc(f).Year);
        P("attributes", (File.GetAttributes(_dir) & FileAttributes.Directory) != 0);
        string was = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_dir);
        P("current", File.Exists("TWO.BIN"), Path.GetFileName(Path.GetFullPath("./x/../TWO.BIN")), S(Path.GetFullPath("Q")));
        Directory.SetCurrentDirectory(was);
        E("current missing", () => { Directory.SetCurrentDirectory(Path.Combine(_dir, "NONE")); return 1; });
        string t = Path.GetTempFileName();
        P("temp", File.Exists(t), new FileInfo(t).Length);
        File.Delete(t);
        Directory.Delete(_dir, true);
        P("gone", Directory.Exists(_dir));
    }

    // ---- 24: streams, readers, writers

    private static void Streams()
    {
        string f = Path.Combine(Path.GetTempPath(), "M12BCL.BIN");
        using (var w = new FileStream(f, FileMode.Create))
        {
            for (int i = 0; i < 10000; i++)
                w.WriteByte((byte)i);
            P(w.Position, w.Length, w.CanRead, w.CanSeek, w.Seek(-5, SeekOrigin.End));
            P(w.ReadByte(), w.ReadByte(), w.Position);
            w.Position = 100;
            w.Write(new byte[] { 200, 201 }, 0, 2);
            P("at 122", w.ReadByte(), w.Position);
            w.Position = 99;
            var three = new byte[4];
            P("at 125", w.Read(three, 0, 4), Hex(three));
            w.SetLength(5000);
            P("at 127", w.Length, w.Position);
            w.Seek(0, SeekOrigin.End);
            P("at 129", w.Read(three, 0, 4), w.ReadByte());
            w.Position = 5010;
            w.WriteByte(7);
            P("hole", w.Length);
        }
        byte[] all = File.ReadAllBytes(f);
        P(all.Length, all[4999], all[5005], all[5010]);
        using (var a = new FileStream(f, FileMode.Append))
            a.Write(new byte[9000], 0, 9000);
        P("append", new FileInfo(f).Length);
        E("append read", () => { using var a = new FileStream(f, FileMode.Append); return a.ReadByte(); });
        E("append back", () => { using var a = new FileStream(f, FileMode.Append); return a.Seek(0, SeekOrigin.Begin); });
        E("closed", () => { var a = new FileStream(f, FileMode.Open); a.Dispose(); return a.ReadByte(); });
        E("read only", () => { using var a = File.OpenRead(f); a.WriteByte(1); return 1; });
        E("before", () => { using var a = File.OpenRead(f); return a.Seek(-1, SeekOrigin.Begin); });
        E("range", () => { using var a = File.OpenRead(f); return a.Read(new byte[3], 1, 3); });
        File.Delete(f);

        var m = new MemoryStream();
        m.Write(new byte[] { 1, 2, 3, 4 }, 0, 4);
        m.Position = 1;
        P(m.ReadByte(), m.Length, m.Position, Hex(m.ToArray()), m.Seek(6, SeekOrigin.Begin));
        m.WriteByte(9);
        P("memory", Hex(m.ToArray()), m.Capacity);
        E("fixed", () => { new MemoryStream(new byte[2]).Write(new byte[3], 0, 3); return 1; });
        E("buffer", () => new MemoryStream(new byte[2]).GetBuffer());
        var copy = new MemoryStream();
        m.Position = 2;
        m.CopyTo(copy);
        P("copied", Hex(copy.ToArray()));
        E("exactly", () => { new MemoryStream(new byte[2]).ReadExactly(new byte[3], 0, 3); return 1; });

        var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, true))
        {
            bw.Write(1);
            bw.Write((short)-2);
            bw.Write(3.5);
            bw.Write("héy");
            bw.Write(true);
            bw.Write('é');
            bw.Write(ulong.MaxValue);
            bw.Write(1.25f);
            bw.Write7BitEncodedInt(300);
        }
        P("binary", Hex(ms.ToArray()));
        ms.Position = 0;
        using (var br = new BinaryReader(ms))
        {
            P(br.ReadInt32(), br.ReadInt16(), br.ReadDouble(), br.ReadString(), br.ReadBoolean());
            P(br.ReadChar(), br.ReadUInt64(), br.ReadSingle(), br.Read7BitEncodedInt());
            E("end", () => br.ReadByte());
        }

        var sr = new StringReader("one\ntwo\r\nthree\rfour");
        P(sr.ReadLine(), sr.ReadLine(), (char)sr.Peek(), (char)sr.Read(), sr.ReadLine());
        P(sr.ReadToEnd(), sr.ReadLine(), sr.Read(), sr.Peek());
        var sw = new StringWriter();
        sw.NewLine = "/";
        sw.Write("{0}-{1}", 1, "b");
        sw.Write(2.5);
        sw.Write('c');
        sw.WriteLine();
        sw.WriteLine(true);
        sw.WriteLine("{0,4}", 7);
        sw.Write((object?)null);
        P("writer", sw);

        var bytes = new MemoryStream();
        using (var tw = new StreamWriter(bytes, new UTF8Encoding(true), 128, true))
        {
            tw.NewLine = "\n";
            for (int i = 0; i < 300; i++)
                tw.WriteLine("€" + i + "😀");
        }
        P("at 204", bytes.Length, Hex(bytes.ToArray().Take(9).ToArray()));
        bytes.Position = 0;
        using (var tr = new StreamReader(bytes))
        {
            int n = 0;
            int bad = 0;
            string? line;
            while ((line = tr.ReadLine()) != null)
                if (line != "€" + n++ + "😀")
                    bad++;
            P(n, bad, tr.EndOfStream, tr.CurrentEncoding.WebName);
        }
        P("detected", new StreamReader(new MemoryStream(new byte[] { 0xFF, 0xFE, 0x41, 0, 0x42, 0 })).ReadToEnd(), new StreamReader(new MemoryStream(new byte[] { 0xFE, 0xFF, 0, 0x41 })).ReadToEnd(), new StreamReader(new MemoryStream(new byte[] { 0x41, 0xC3 })).ReadToEnd());
        var o = Console.Out;
        var captured = new StringWriter();
        Console.SetOut(captured);
        Console.Write("a");
        Console.Write("{0}b", 1);
        Console.Write(2.5);
        Console.WriteLine();
        Console.WriteLine($"x{3}");
        Console.SetOut(o);
        P("console", captured.ToString().Replace("\r\n", "\n").Replace('\n', '/'));
    }

    // ---- 25: events, semaphores, locks

    private static void Handles()
    {
        var auto = new AutoResetEvent(false);
        var manual = new ManualResetEvent(true);
        P(auto.WaitOne(0), manual.WaitOne(0), manual.WaitOne(5), auto.Set(), auto.WaitOne(1000));
        P(WaitHandle.WaitAny(new WaitHandle[] { auto, manual }), WaitHandle.WaitAny(new WaitHandle[] { auto }, 10) == WaitHandle.WaitTimeout, WaitHandle.WaitAll(new WaitHandle[] { auto, manual }, 10));
        int seen = 0;
        var threads = new Thread[4];
        var go = new ManualResetEventSlim();
        var done = new CountdownEvent(4);
        for (int i = 0; i < 4; i++)
        {
            threads[i] = new Thread(() => { go.Wait(); Interlocked.Increment(ref seen); done.Signal(); });
            threads[i].Start();
        }
        Thread.Sleep(10);
        P(seen, go.IsSet, done.CurrentCount);
        go.Set();
        P(done.Wait(10000), seen, done.IsSet);
        foreach (Thread t in threads)
            t.Join();
        X("below zero", () => done.Signal());
        var sem = new SemaphoreSlim(1, 2);
        P(sem.Wait(0), sem.Wait(10), sem.CurrentCount, sem.Release(2), sem.CurrentCount);
        X("full", () => sem.Release());
        sem.Wait();
        sem.Wait();
        Task w = sem.WaitAsync();
        Task<bool> late = sem.WaitAsync(20);
        P(w.IsCompleted, late.Result, w.IsCompleted);
        sem.Release();
        P("at 262", w.Wait(10000), w.Status);
        var cts = new CancellationTokenSource();
        Task canceled = sem.WaitAsync(cts.Token);
        cts.Cancel();
        X("canceled", () => { canceled.GetAwaiter().GetResult(); return 1; });
        X("canceled 2", () => { sem.Wait(cts.Token); return 1; });
        int inside = 0;
        int most = 0;
        var gate = new SemaphoreSlim(2);
        Parallel.For(0, 40, i =>
        {
            gate.Wait();
            int now = Interlocked.Increment(ref inside);
            lock (gate)
                most = Math.Max(most, now);
            Thread.Yield();
            Interlocked.Decrement(ref inside);
            gate.Release();
        });
        P("gate", most <= 2, gate.CurrentCount);
        var rw = new ReaderWriterLockSlim();
        rw.EnterReadLock();
        P(rw.IsReadLockHeld, rw.CurrentReadCount, rw.IsWriteLockHeld);
        X("recursion", () => { rw.EnterReadLock(); return 1; });
        X("upgrade", () => { rw.EnterWriteLock(); return 1; });
        bool other = true;
        var th = new Thread(() => { other = rw.TryEnterWriteLock(20); });
        th.Start();
        th.Join();
        rw.ExitReadLock();
        P(other, rw.TryEnterWriteLock(0), rw.IsWriteLockHeld);
        rw.ExitWriteLock();
        X("not held", () => { rw.ExitWriteLock(); return 1; });
        rw.EnterUpgradeableReadLock();
        rw.EnterWriteLock();
        P("at 297", rw.IsUpgradeableReadLockHeld, rw.IsWriteLockHeld);
        rw.ExitWriteLock();
        rw.ExitUpgradeableReadLock();
        int total = 0;
        Parallel.For(0, 200, i =>
        {
            if (i % 4 == 0)
            {
                rw.EnterWriteLock();
                total++;
                rw.ExitWriteLock();
            }
            else
            {
                rw.EnterReadLock();
                rw.ExitReadLock();
            }
        });
        P("writers", total);
        var l = new Lock();
        int count = 0;
        Parallel.For(0, 1000, i =>
        {
            lock (l)
                count++;
        });
        using (l.EnterScope())
            P("lock", count, l.IsHeldByCurrentThread);
        P(l.IsHeldByCurrentThread, l.TryEnter(), l.IsHeldByCurrentThread);
        l.Exit();
        var mutex = new Mutex();
        P("at 328", mutex.WaitOne(), mutex.WaitOne());
        mutex.ReleaseMutex();
        mutex.ReleaseMutex();
        X("not owner", () => { mutex.ReleaseMutex(); return 1; });
        string phases = "";
        var barrier = new Barrier(3, b => phases += b.CurrentPhaseNumber);
        var bt = new Thread[3];
        for (int i = 0; i < 3; i++)
        {
            bt[i] = new Thread(() => { for (int k = 0; k < 4; k++) barrier.SignalAndWait(); });
            bt[i].Start();
        }
        foreach (Thread t in bt)
            t.Join();
        P("barrier", phases);
        int ticks = 0;
        var enough = new ManualResetEventSlim();
        using (new Timer(_ => { if (Interlocked.Increment(ref ticks) == 3) enough.Set(); }, null, 1, 2))
            P("timer", enough.Wait(10000));
        P("span", TimeSpan.FromMilliseconds(5).TotalMilliseconds, auto.WaitOne(TimeSpan.FromMilliseconds(5)), Task.Delay(TimeSpan.FromMilliseconds(1)).Wait(TimeSpan.FromSeconds(10)));
        Thread.Sleep(TimeSpan.FromMilliseconds(1));
    }

    // ---- 26: ValueTask, await foreach, Parallel, concurrent collections

    private static async ValueTask<int> Quick(int x, bool wait)
    {
        if (wait)
            await Task.Delay(1);
        return x * 2;
    }

    private static async ValueTask Failing(bool wait)
    {
        if (wait)
            await Task.Yield();
        throw new FormatException("bad");
    }

    private static async IAsyncEnumerable<int> Numbers(int n, List<string> log, [EnumeratorCancellation] CancellationToken token = default)
    {
        try
        {
            for (int i = 0; i < n; i++)
            {
                token.ThrowIfCancellationRequested();
                if (i % 2 == 1)
                    await Task.Delay(1);
                yield return i;
            }
        }
        finally
        {
            log.Add("closed");
        }
    }

    private sealed class Closing : IAsyncDisposable
    {
        private readonly List<string> _log;
        public Closing(List<string> log) { _log = log; }

        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            _log.Add("disposed");
        }
    }

    private static async Task<string> AsyncBody()
    {
        var log = new List<string>();
        int sum = await Quick(1, false) + await Quick(2, true);
        log.Add("sum " + sum);
        ValueTask<int> q = Quick(5, false);
        log.Add("quick " + q.IsCompletedSuccessfully + " " + await q.AsTask());
        try
        {
            await Failing(true);
        }
        catch (FormatException e)
        {
            log.Add("caught " + e.Message);
        }
        ValueTask bad = Failing(false);
        log.Add("faulted " + bad.IsFaulted);
        await foreach (int x in Numbers(5, log))
            log.Add("got " + x);
        await foreach (int x in Numbers(100, log))
            if (x == 3)
                break;
        var cts = new CancellationTokenSource();
        try
        {
            await foreach (int x in Numbers(100, log).WithCancellation(cts.Token).ConfigureAwait(false))
                if (x == 2)
                    cts.Cancel();
        }
        catch (OperationCanceledException)
        {
            log.Add("canceled");
        }
        await using (new Closing(log))
            log.Add("using");
        await using (var c = new Closing(log).ConfigureAwait(false))
            log.Add("using 2");
        await new ValueTask();
        log.Add("read " + await new MemoryStream(new byte[] { 1, 2, 3 }).ReadAsync(new byte[5], 0, 5));
        return string.Join("|", log);
    }

    private static void Async()
    {
        P("async", AsyncBody().Result);
        long sum = 0;
        ParallelLoopResult r = Parallel.For(0, 1000, i => Interlocked.Add(ref sum, i));
        P(sum, r.IsCompleted, r.LowestBreakIteration);
        sum = 0;
        Parallel.ForEach(Enumerable.Range(1, 100), new ParallelOptions { MaxDegreeOfParallelism = 2 }, i => Interlocked.Add(ref sum, i));
        P("each", sum);
        r = Parallel.For(0, 1000, (i, s) => { if (i == 10) s.Break(); });
        P("at 449", r.IsCompleted, r.LowestBreakIteration);
        X("parallel fails", () => Parallel.For(0, 10, i => { if (i == 3) throw new FormatException(); }));
        int calls = 0;
        Parallel.Invoke(() => Interlocked.Increment(ref calls), () => Interlocked.Increment(ref calls), () => Interlocked.Increment(ref calls));
        P("invoke", calls);

        var d = new ConcurrentDictionary<string, int>();
        Parallel.For(0, 1000, i => d.AddOrUpdate("k" + i % 10, 1, (k, v) => v + 1));
        P(d.Count, d.Values.Sum(), d["k3"], d.GetOrAdd("new", k => k.Length), d.TryAdd("new", 1));
        P(d.TryUpdate("new", 9, 3), d.TryRemove("new", out int gone), gone, d.TryGetValue("new", out _), d.Keys.OrderBy(k => k).First());
        X("missing", () => d["none"]);
        var q = new ConcurrentQueue<int>(new[] { 1, 2 });
        q.Enqueue(3);
        P(q.TryDequeue(out int first), first, q.Count, q, q.TryPeek(out int p) ? p : -1);
        var st = new ConcurrentStack<int>(new[] { 1, 2 });
        st.Push(3);
        P(st.TryPop(out int top), top, st, st.IsEmpty);
        var bag = new ConcurrentBag<int> { 1, 2, 3 };
        P(bag.Count, bag.Sum(), bag.TryTake(out _), bag.Count);
        var line = new BlockingCollection<int>(3);
        long got = 0;
        var consumer = new Thread(() => { foreach (int x in line.GetConsumingEnumerable()) got = got * 3 + x; });
        consumer.Start();
        for (int i = 0; i < 20; i++)
            line.Add(i % 3);
        line.CompleteAdding();
        consumer.Join();
        P(got, line.IsCompleted, line.TryTake(out _), line.BoundedCapacity);
        X("take", () => line.Take());
        X("add", () => { line.Add(1); return 1; });
        P("bounded", new BlockingCollection<int>(1).TryAdd(1), Bounded());
    }

    private static bool Bounded()
    {
        var c = new BlockingCollection<int>(1);
        c.Add(1);
        return c.TryAdd(2, 5);
    }
}
