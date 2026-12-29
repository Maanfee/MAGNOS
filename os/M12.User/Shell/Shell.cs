using IntList = System.Collections.Generic.List<int>;
using NintList = System.Collections.Generic.List<nint>;   // C strings' addresses

namespace M12.User;

/// <summary>
/// The M12 shell: built-in commands (a table, see BuildCommands), programs
/// from /usr/bin and /bin, `|`, `&gt;`/`&gt;&gt;`/`&lt;`, job control, and
/// line editing with a command history on its terminal (Up/Down recall,
/// Left/Right/Home/End/Delete edit).
///
/// Text lives in M12.CoreLib lists of character codes: the command
/// line, the current directory and the history. C strings (Heap) are made
/// only for the syscalls that take one.
/// </summary>
public static class Shell
{
    private static string Version = "1.9.4";
    private const int MaxLine = 1024;        // characters in one command line
    private const int HistoryMax = 1000;     // commands kept ...
    private const int HistoryChars = 65536;  // ... and their characters: past either, the oldest go

    // keys the editor decodes from the terminal's ANSI sequences
    private const int KeyUp = 0x101;
    private const int KeyDown = 0x102;
    private const int KeyRight = 0x103;
    private const int KeyLeft = 0x104;
    private const int KeyHome = 0x105;
    private const int KeyEnd = 0x106;
    private const int KeyDelete = 0x107;

    private static IntList line;        // the command line
    private static IntList cwd;         // the current directory without its leading '/' ("HOME/BIN"); empty = root
    private static IntList histText;    // every command kept, each ending in '\n', oldest first
    private static IntList histStart;   // where each of them starts in histText
    private static IntList draft;       // the new line while Up/Down show older ones
    private static List<Command> commands;
    private static List<ShVar> vars;   // NAME=value; the exported ones are the programs' environment
    private static int lastStatus;      // $?: the last command's exit status
    private static nint senderBuf;       // 4-byte outSender for Sys.Recv
    private static char[] stage;        // output staging: one write per key / redraw
    private static int staged;

    public static void Main()
    {
        // The lists grow as needed: the collector takes back the arrays a
        // growing list leaves behind (docs/EN/GC.md §11).
        line = new IntList(128);
        cwd = new IntList(64);
        histText = new IntList(1024);
        histStart = new IntList(64);
        draft = new IntList(128);
        stage = new char[128];
        senderBuf = Heap.Alloc(4);
        commands = BuildCommands();
        // the environment a program got before the shell had variables
        // (the kernel's default, ProcessArgs.StageDefaultEnv)
        vars = new List<ShVar>(16);
        SetVar(Chars("PATH"), Chars("/usr/bin:/bin"), 1);
        SetVar(Chars("HOME"), Chars("/HOME"), 1);
        SetVar(Chars("TMPDIR"), Chars("/VAR/TMP"), 1);

        // Init's 0x4D12 map (console port) arrives first; the shell needs
        // none of its ports (output is Console/stdout, files go through the
        // kernel to the VFS server) - it just consumes the message.
        // (only a shell Init started gets one - a shell started on a PTY by
        // some other process would wait for it forever)
        int mapSpins = Sys.GetPpid() == 1 ? 0 : 100;
        while (mapSpins < 100)
        {
            int m = Sys.Recv(senderBuf);
            if (m < 0)
            {
                Sys.Yield();
                mapSpins++;
                continue;
            }
            if (((m >> 16) & 0xFFFF) == 0x4D12)
                break;
            mapSpins++;
        }
        TtyAttach();
        if (Sys.GetPpid() == 1)
            StartInHome();
        Console.Clear();
        if (Sys.GetPpid() == 1)
            Banner();                   // the boot shell only (a PTY shell's output stays as it was)
        Console.WriteLine($"Welcome to Magnos : Version {Version}");
        Console.WriteLine("type help ");
        while (true)
        {
            ReapJobs();
            ReadLine();
            if (line.Count == 0)
                continue;
            HistoryAdd();
            RunLine();
        }
    }

    // The boot banner: the name in ASCII, centred on 80 columns - the art is
    // 40 wide (20 in), the full name 74 (3 in) - and those 80 centred on the
    // screen's grid (as wide as the screen, 160 columns at
    // 1280x800; it was 80x25). White as the logo's letters, the full name in
    // light blue as its orbit (ESC[38;5;Nm = palette colour N: 15 white, 9
    // light blue - the logo's blue, Framebuffer.Rgb)
    private static void Banner()
    {
        int pad = (Console.WindowWidth - 80) / 2;
        Console.Write("\u001b[38;5;15m");
        BannerLine(pad, "                      __  __    _    ____ _   _  ___  ____");
        BannerLine(pad, "                     |  \\/  |  / \\  / ___| \\ | |/ _ \\/ ___|");
        BannerLine(pad, "                     | |\\/| | / _ \\| |  _|  \\| | | | \\___ \\");
        BannerLine(pad, "                     | |  | |/ ___ \\ |_| | |\\  | |_| |___) |");
        BannerLine(pad, "                     |_|  |_/_/   \\_\\____|_| \\_|\\___/|____/");
        Console.Write("\u001b[38;5;9m");
        BannerLine(pad, "   Microkernel Architecture for General-purpose, Networked, Optimized Systems\u001b[38;5;15m");
        Console.WriteLine("");
    }

    // pad spaces (none if negative), then the line
    private static void BannerLine(int pad, string s)
    {
        int i = 0;
        while (i < pad)
        {
            Console.Write(" ");
            i = i + 1;
        }
        Console.WriteLine(s);
    }

    private static List<Command> BuildCommands()
    {
        var t = new List<Command>(32);
        t.Add(new Command("help", 1, RunHelp));
        t.Add(new Command("history", 1, RunHistory));
        t.Add(new Command("test", 0, RunTestCmd));
        t.Add(new Command("clear", 1, Console.Clear));
        t.Add(new Command("pid", 1, RunPid));
        t.Add(new Command("mem", 1, RunMem));
        t.Add(new Command("info", 1, RunInfo));
        t.Add(new Command("uptime", 1, RunUptime));
        t.Add(new Command("lsbin", 1, RunLsBin));
        t.Add(new Command("run", 0, RunRun));
        t.Add(new Command("mkdir", 0, RunMkDir));
        t.Add(new Command("ls", 0, RunLs));
        t.Add(new Command("rm", 0, RunRm));
        t.Add(new Command("cp", 0, RunCp));
        t.Add(new Command("mv", 0, RunMv));
        t.Add(new Command("rmdir", 0, RunRmDir));
        t.Add(new Command("mount", 0, RunMount));
        t.Add(new Command("umount", 0, RunUmount));
        t.Add(new Command("pwd", 1, RunPwd));
        t.Add(new Command("cd", 0, RunCd));
        t.Add(new Command("sleep", 0, RunSleep));
        t.Add(new Command("exit", 1, RunExit));
        t.Add(new Command("echo", 0, RunEcho));
        t.Add(new Command("cat", 0, RunCat));
        t.Add(new Command("stat", 0, RunStat));
        t.Add(new Command("jobs", 1, RunJobs));
        t.Add(new Command("fg", 0, RunFgCmd));
        t.Add(new Command("bg", 0, RunBgCmd));
        t.Add(new Command("export", 0, RunExport));
        t.Add(new Command("unset", 0, RunUnset));
        t.Add(new Command("set", 1, RunSet));
        return t;
    }

    /// <summary>The line as a list of commands: `a ; b` runs both, `a &&
    /// b` runs b only if a succeeded (status 0), `a || b` only if it
    /// failed; `a &` runs a in the background. Each command gets its `$`
    /// expansions just before it runs (so `x=1 ; echo $x` sees the 1).</summary>
    private static void RunLine()
    {
        IntList whole = new IntList(line.Count);
        CopyList(line, whole);
        int i = 0;
        bool run = true;
        while (i < whole.Count)
        {
            int start = i;
            int quote = 0;
            int op = 0;                 // after it: 0 the end, 1 `;`, 2 `&&`, 3 `||`, 4 `&`
            while (i < whole.Count)
            {
                int c = whole[i];
                if (quote != 0)
                {
                    if (c == quote)
                        quote = 0;
                }
                else if (c == 34 || c == 39)
                    quote = c;
                else if (c == 59)
                {
                    op = 1;
                    break;
                }
                else if (c == 38)
                {
                    op = i + 1 < whole.Count && whole[i + 1] == 38 ? 2 : 4;
                    break;
                }
                else if (c == 124 && i + 1 < whole.Count && whole[i + 1] == 124)
                {
                    op = 3;
                    break;
                }
                i++;
            }
            int end = i;
            if (op == 2 || op == 3)
                i += 2;
            else if (op != 0)
                i++;
            line.Clear();
            for (int k = start; k < end; k++)
                line.Add(whole[k]);
            Trim();
            if (line.Count == 0)
            {
                if (op >= 2)
                {
                    Console.WriteLine("sh: a command is missing before && || &");
                    lastStatus = 2;
                    return;
                }
                continue;
            }
            if (run)
            {
                Expand();
                if (line.Count > 0)
                    Execute(op == 4);
            }
            // a skipped command leaves $? as it was: `false && x || y` runs y
            if (op == 2)
                run = lastStatus == 0;
            else if (op == 3)
                run = lastStatus != 0;
            else
                run = true;
        }
    }

    private static void Execute(bool background)
    {
        if (Assignment())
            return;
        if (background || NeedsPipeline())
        {
            RunPipeline(background);
            return;
        }
        foreach (Command c in commands)
        {
            if (Matches(c.Name, c.Exact))
            {
                Unquote();
                c.Run();
                lastStatus = 0;
                return;
            }
        }
        if (RunExternal() == 0)
        {
            int e = SkipWord(0);
            for (int k = 0; k < e; k++)
                Console.Write((char)line[k]);
            Console.WriteLine(": command not found (try help)");
            lastStatus = 127;
        }
    }

    // line without its leading and trailing spaces
    private static void Trim()
    {
        int e = line.Count;
        while (e > 0 && line[e - 1] == 32)
            e--;
        line.RemoveRange(e, line.Count - e);
        int s = 0;
        while (s < line.Count && line[s] == 32)
            s++;
        line.RemoveRange(0, s);
    }

    // ---- variables: NAME=value, $NAME / ${NAME} / $?, export, unset, set ----

    /// <summary>A shell variable; an exported one is in every program's environment.</summary>
    private sealed class ShVar
    {
        public IntList Name = new IntList(16);
        public IntList Value = new IntList(32);
        public int Export;
    }

    // a name's characters (ASCII: a variable's) as a list
    private static IntList Chars(string s)
    {
        IntList l = new IntList(16);
        foreach (char c in s)
            l.Add(c);
        return l;
    }

    private static bool SameChars(IntList a, IntList b)
    {
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i])
                return false;
        return true;
    }

    private static ShVar FindVar(IntList name)
    {
        foreach (ShVar v in vars)
            if (SameChars(v.Name, name))
                return v;
        return null;
    }

    // export: 1 export it, 0 leave its export as it was
    private static void SetVar(IntList name, IntList value, int export)
    {
        ShVar v = FindVar(name);
        if (v == null)
        {
            v = new ShVar();
            CopyList(name, v.Name);
            vars.Add(v);
        }
        CopyList(value, v.Value);
        if (export != 0)
            v.Export = 1;
    }

    private static bool NameStart(int c)
    {
        return (c >= 65 && c <= 90) || (c >= 97 && c <= 122) || c == 95;
    }

    private static bool NameChar(int c)
    {
        return NameStart(c) || (c >= 48 && c <= 57);
    }

    // [s, e) of `line` is NAME=value (a valid name): the index of '=', else -1
    private static int AssignAt(int s, int e)
    {
        if (s >= e || !NameStart(line[s]))
            return -1;
        int k = s + 1;
        while (k < e && NameChar(line[k]))
            k++;
        return k < e && line[k] == 61 ? k : -1;
    }

    // The value after '=' up to e, without its quotes.
    private static IntList ValueAt(int from, int e)
    {
        IntList v = new IntList(e - from + 1);
        int quote = 0;
        for (int k = from; k < e; k++)
        {
            int c = line[k];
            if (quote != 0 && c == quote)
                quote = 0;
            else if (quote == 0 && (c == 34 || c == 39))
                quote = c;
            else
                v.Add(c);
        }
        return v;
    }

    /// <summary>`NAME=value` alone on the line sets a shell variable
    /// (exported if it already was); true when the line was one.</summary>
    private static bool Assignment()
    {
        int eq = AssignAt(0, line.Count);
        if (eq < 0)
            return false;
        // one word: a space outside quotes makes it a command (`a=b ls` is not supported)
        int quote = 0;
        for (int k = eq; k < line.Count; k++)
        {
            int c = line[k];
            if (quote != 0)
            {
                if (c == quote)
                    quote = 0;
            }
            else if (c == 34 || c == 39)
                quote = c;
            else if (c == 32)
                return false;
        }
        IntList name = new IntList(eq);
        for (int k = 0; k < eq; k++)
            name.Add(line[k]);
        SetVar(name, ValueAt(eq + 1, line.Count), 0);
        lastStatus = 0;
        return true;
    }

    /// <summary>`export NAME=value ...` / `export NAME`: into the environment
    /// of every program started after it.</summary>
    private static void RunExport()
    {
        int i = SkipSpaces(6);
        lastStatus = 0;
        while (i < line.Count)
        {
            int e = i;
            int quote = 0;
            while (e < line.Count && (quote != 0 || line[e] != 32))
            {
                if (quote != 0 && line[e] == quote)
                    quote = 0;
                else if (quote == 0 && (line[e] == 34 || line[e] == 39))
                    quote = line[e];
                e++;
            }
            int eq = AssignAt(i, e);
            IntList name = new IntList(16);
            int nameEnd = eq >= 0 ? eq : e;
            for (int k = i; k < nameEnd; k++)
                name.Add(line[k]);
            if (eq >= 0)
                SetVar(name, ValueAt(eq + 1, e), 1);
            else if (name.Count > 0 && NameStart(name[0]))
            {
                ShVar v = FindVar(name);
                if (v == null)
                    SetVar(name, new IntList(1), 1);
                else
                    v.Export = 1;
            }
            else
            {
                Console.WriteLine("export: not a variable name");
                lastStatus = 1;
            }
            i = SkipSpaces(e);
        }
    }

    private static void RunUnset()
    {
        int i = SkipSpaces(5);
        while (i < line.Count)
        {
            int e = SkipWord(i);
            IntList name = new IntList(e - i);
            for (int k = i; k < e; k++)
                name.Add(line[k]);
            for (int k = 0; k < vars.Count; k++)
            {
                if (SameChars(vars[k].Name, name))
                {
                    vars.RemoveAt(k);
                    break;
                }
            }
            i = SkipSpaces(e);
        }
    }

    // `set`: every variable, `export` before the exported ones
    private static void RunSet()
    {
        foreach (ShVar v in vars)
        {
            if (v.Export != 0)
                PutStr("export ");
            foreach (int c in v.Name)
                Put(c);
            Put(61);
            foreach (int c in v.Value)
                Put(c);
            Put(10);
            Flush();
        }
    }

    /// <summary>`$NAME`, `${NAME}` and `$?` in the line become their values
    /// (an unset variable: nothing), except inside '...'. A `$` followed by
    /// anything else stays.</summary>
    private static void Expand()
    {
        if (FindChar(36, 0) < 0)
            return;
        IntList o = new IntList(line.Count + 16);
        bool single = false;
        bool dbl = false;
        int i = 0;
        while (i < line.Count)
        {
            int c = line[i];
            if (c == 39 && !dbl)
                single = !single;
            else if (c == 34 && !single)
                dbl = !dbl;
            if (c != 36 || single || i + 1 >= line.Count)
            {
                o.Add(c);
                i++;
                continue;
            }
            int n = line[i + 1];
            if (n == 63)
            {
                AddNumber(o, lastStatus);
                i += 2;
                continue;
            }
            int s = i + 1;
            bool brace = n == 123;
            if (brace)
                s++;
            if (s >= line.Count || !NameStart(line[s]))
            {
                o.Add(c);
                i++;
                continue;
            }
            int e = s + 1;
            while (e < line.Count && NameChar(line[e]))
                e++;
            if (brace && (e >= line.Count || line[e] != 125))
            {
                o.Add(c);
                i++;
                continue;
            }
            IntList name = new IntList(e - s);
            for (int k = s; k < e; k++)
                name.Add(line[k]);
            ShVar v = FindVar(name);
            if (v != null)
                foreach (int ch in v.Value)
                    o.Add(ch);
            i = brace ? e + 1 : e;
        }
        CopyList(o, line);
    }

    private static void AddNumber(IntList o, int n)
    {
        if (n < 0)
        {
            o.Add(45);
            n = -n;
        }
        int div = 1;
        while (n / div >= 10)
            div = div * 10;
        while (div > 0)
        {
            o.Add(48 + n / div % 10);
            div = div / 10;
        }
    }

    /// <summary>The environment for a program: "NAME=value" C strings of
    /// the exported variables, a NULL-terminated array of them (FreeEnvp).</summary>
    private static nint BuildEnvp()
    {
        int n = 0;
        foreach (ShVar v in vars)
            if (v.Export != 0)
                n++;
        nint envp = Heap.Alloc(8 * (n + 1));
        if (envp == 0)
            return 0;
        int k = 0;
        foreach (ShVar v in vars)
        {
            if (v.Export == 0)
                continue;
            nint s = Heap.Alloc(v.Name.Count + v.Value.Count + 2);
            if (s == 0)
                break;
            int p = 0;
            foreach (int c in v.Name)
                PokeByte(s + p++, c);
            PokeByte(s + p++, 61);
            foreach (int c in v.Value)
                PokeByte(s + p++, c);
            PokeByte(s + p, 0);
            PokePtr(envp + 8 * k, s);
            k++;
        }
        PokePtr(envp + 8 * k, 0);
        return envp;
    }

    private static void FreeEnvp(nint envp)
    {
        if (envp == 0)
            return;
        for (int k = 0; PeekPtr(envp + 8 * k) != 0; k++)
            Heap.Free(PeekPtr(envp + 8 * k));
        Heap.Free(envp);
    }

    /// <summary>A built-in sees its words without quotes ("a  b" stays one
    /// word with its spaces): the line rebuilt from them.</summary>
    private static void Unquote()
    {
        if (FindChar(34, 0) < 0 && FindChar(39, 0) < 0)
            return;
        List<Stage> stages = ParseStages(false);
        if (stages == null)
            return;
        line.Clear();
        Stage st = stages[0];
        for (int w = 0; w < st.Words.Count; w++)
        {
            if (w > 0)
                line.Add(32);
            nint p = st.Words[w];
            for (int i = 0; PeekByte(p + i) != 0; i++)
                line.Add(PeekByte(p + i));
        }
        FreeStages(stages);
    }

    // 1 if the line is the command `name` (exact), or `name` then the end or a space.
    private static bool Matches(string name, int exact)
    {
        int n = 0;
        for (; n < name.Length; n++)
            if (At(n) != name[n])
                return false;
        if (line.Count == n)
            return true;
        return exact == 0 && At(n) == 32;
    }

    private static void RunHelp()
    {
        Console.WriteLine("cmds: help clear echo cat ls pwd cd mkdir rmdir rm cp mv jobs fg bg");
        Console.WriteLine("      stat run lsbin mem info pid uptime sleep history exit export unset set");
        Console.WriteLine("      mount /SATA (/NVME: an internal disk, for writing)  umount /SATA");
        Console.WriteLine("redir: > >> < and pipelines: ls | grep x | wc -l   (\"...\" '...' quote)");
        Console.WriteLine("lists: a ; b   a && b   a || b   a &      vars: X=1  echo $X ${X} $?");
        Console.WriteLine("patterns: *.c  /BIN/C*.ELF  a?.txt (for programs and pipelines)");
        Console.WriteLine("keys: Up/Down history, Left/Right/Home/End/Delete edit the line");
        Console.WriteLine("programs: a name in /usr/bin or /bin, or a path: gcc hello.c -o hello, ./hello");
        Console.WriteLine("test:  test   |  test <name>  |  test all (report)");
    }

    private static void RunPid()
    {
        Console.WriteLine($"pid={Sys.GetPid()}");
    }

    private static void RunMem()
    {
        Console.WriteLine($"free frames={Sys.MemFree()}");
    }

    private static void RunUptime()
    {
        Console.WriteLine($"ticks={Sys.Uptime()}");
    }

    private static void RunExit()
    {
        Console.WriteLine("bye");
        Sys.Exit();
    }

    // ---- the command line ----

    // Character i of the line, 0 past its end.
    private static int At(int i)
    {
        if (i < 0 || i >= line.Count)
            return 0;
        return line[i];
    }

    // First index >= from holding character c, or -1.
    private static int FindChar(int c, int from)
    {
        for (int i = from; i < line.Count; i++)
        {
            if (line[i] == c)
                return i;
        }
        return -1;
    }

    private static int SkipSpaces(int i)
    {
        while (i < line.Count && line[i] == 32)
            i++;
        return i;
    }

    private static int SkipWord(int i)
    {
        while (i < line.Count && line[i] != 32)
            i++;
        return i;
    }

    private static void CopyList(IntList from, IntList to)
    {
        to.Clear();
        for (int i = 0; i < from.Count; i++)
            to.Add(from[i]);
    }

    // ---- line editing and history ----

    /// <summary>The prompt, then one command line into `line`. On a
    /// terminal the shell edits the line itself (raw mode, its own echo)
    /// and gives the terminal back in canonical mode for the command - the
    /// mode every job expects. If raw mode is refused, the terminal edits
    /// (no history). Without a terminal: keys from the mailbox.</summary>
    private static void ReadLine()
    {
        if (ttyFd >= 0)
        {
            // raw before the prompt: whatever is typed once it shows is the editor's
            if (Sys.TtyCtl(0, M12.Abi.SyscallABI.TC_SETMODE, M12.Abi.SyscallABI.TTY_ISIG) < 0)
            {
                Prompt();
                ReadTtyLine();
                return;
            }
            Prompt();
            EditLine();
            Sys.TtyCtl(0, M12.Abi.SyscallABI.TC_SETMODE,
                M12.Abi.SyscallABI.TTY_ICANON | M12.Abi.SyscallABI.TTY_ECHO | M12.Abi.SyscallABI.TTY_ISIG);
            return;
        }
        Prompt();
        EditLine();
    }

    // "Magnos>", or "Magnos/HOME/BIN>" away from the root (Magnos: the
    // product name; M12 stays the code name - uname, namespaces, triple)
    private static void Prompt()
    {
        PutStr("Magnos");
        if (cwd.Count > 0)
        {
            Put(47);
            foreach (int c in cwd)
                Put(c);
        }
        Put(62);
        Flush();
    }

    private static void EditLine()
    {
        line.Clear();
        int cur = 0;                       // the cursor, an index into line
        int shown = histStart.Count;       // the history entry on screen; Count = the new line
        while (true)
        {
            int k = NextKey();
            if (k < 0)
            {
                // EOF, or Ctrl-C / Ctrl-Z at the prompt (a signal): a fresh prompt
                line.Clear();
                Put(10);
                Flush();
                return;
            }
            if (k == 10 || k == 13)
            {
                Put(10);
                Flush();
                return;
            }
            if (k == 3)
            {
                // Ctrl-C without a terminal (on one it is a SIGINT)
                PutStr("^C");
                Put(10);
                Flush();
                line.Clear();
                return;
            }
            if (k == 8 || k == 127)
            {
                if (cur > 0)
                {
                    cur--;
                    Put(8);
                    line.RemoveAt(cur);
                    Tail(cur, 1, cur);
                }
            }
            else if (k == KeyDelete)
            {
                if (cur < line.Count)
                {
                    line.RemoveAt(cur);
                    Tail(cur, 1, cur);
                }
            }
            else if (k == KeyLeft)
            {
                if (cur > 0)
                {
                    cur--;
                    Put(8);
                }
            }
            else if (k == KeyRight)
            {
                if (cur < line.Count)
                {
                    Put(line[cur]);
                    cur++;
                }
            }
            else if (k == KeyHome || k == 1)              // Home, Ctrl-A
            {
                PutRep(8, cur);
                cur = 0;
            }
            else if (k == KeyEnd || k == 5)               // End, Ctrl-E
            {
                Tail(cur, 0, line.Count);
                cur = line.Count;
            }
            else if (k == 21)                             // Ctrl-U: the whole line
            {
                int old = line.Count;
                line.Clear();
                cur = Redraw(cur, old);
            }
            else if (k == KeyUp)
            {
                if (shown > 0)
                {
                    if (shown == histStart.Count)
                        CopyList(line, draft);
                    int old = line.Count;
                    shown--;
                    HistoryLoad(shown);
                    cur = Redraw(cur, old);
                }
            }
            else if (k == KeyDown)
            {
                if (shown < histStart.Count)
                {
                    int old = line.Count;
                    shown++;
                    if (shown == histStart.Count)
                        CopyList(draft, line);
                    else
                        HistoryLoad(shown);
                    cur = Redraw(cur, old);
                }
            }
            else if (k >= 32 && k < 127)
            {
                if (line.Count >= MaxLine)
                    Put(7);
                else
                {
                    line.Insert(cur, k);
                    Tail(cur, 0, cur + 1);
                    cur++;
                }
            }
            Flush();
        }
    }

    // Writes line[from..] and `erased` blanks after it (characters that
    // went away), then moves the screen cursor back to index `stopAt`.
    private static void Tail(int from, int erased, int stopAt)
    {
        for (int i = from; i < line.Count; i++)
            Put(line[i]);
        PutRep(32, erased);
        PutRep(8, line.Count + erased - stopAt);
    }

    // The whole line replaced on screen (it was `oldLen` long, the cursor
    // at `cur`); the cursor ends after it - the new cursor.
    private static int Redraw(int cur, int oldLen)
    {
        PutRep(8, cur);
        int erased = 0;
        if (oldLen > line.Count)
            erased = oldLen - line.Count;
        Tail(0, erased, line.Count);
        return line.Count;
    }

    // One key: a byte, or an arrow/Home/End/Delete decoded from its ANSI
    // sequence (ESC [ A-D/H/F, ESC [ 3 ~; others give 0, ignored); -1 at
    // EOF or on a signal.
    private static int NextKey()
    {
        int b = NextByte();
        if (b != 27)
            return b;
        b = NextByte();
        if (b != 91)
            return b < 0 ? b : 0;
        b = NextByte();
        if (b == 65) return KeyUp;
        if (b == 66) return KeyDown;
        if (b == 67) return KeyRight;
        if (b == 68) return KeyLeft;
        if (b == 72) return KeyHome;
        if (b == 70) return KeyEnd;
        if (b == 51)
        {
            b = NextByte();
            if (b == 126)
                return KeyDelete;
        }
        return b < 0 ? b : 0;
    }

    // One byte at a time from the terminal: what follows the Enter stays
    // queued for the command that runs next, as with a canonical read.
    private static int NextByte()
    {
        if (ttyFd < 0)
        {
            // Input via Input Manager (shared queue) -> shell mailbox. The
            // shell never owns the input port or talks to keyboard.elf.
            while (true)
            {
                int ch = Sys.Recv(senderBuf);
                if (ch < 0)
                {
                    Sys.Yield();
                    continue;
                }
                if (ch <= 255)
                    return ch;              // (above: a tagged service message)
            }
        }
        if (Sys.Read(0, lineBuf, 1) <= 0)
            return -1;
        return PeekByte(lineBuf);
    }

    /// <summary>The line just entered joins the history (every non-empty
    /// line, unless it repeats the one before). Past HistoryMax commands or
    /// HistoryChars characters the oldest leave.</summary>
    private static void HistoryAdd()
    {
        if (histStart.Count > 0 && SameAsLast())
            return;
        while (histStart.Count > 0
            && (histStart.Count >= HistoryMax || histText.Count + line.Count + 1 > HistoryChars))
            HistoryDropOldest();
        histStart.Add(histText.Count);
        foreach (int c in line)
            histText.Add(c);
        histText.Add(10);
    }

    // line equals the newest history entry
    private static bool SameAsLast()
    {
        int p = histStart[histStart.Count - 1];
        if (histText.Count - p - 1 != line.Count)
            return false;
        for (int i = 0; i < line.Count; i++)
            if (histText[p + i] != line[i])
                return false;
        return true;
    }

    private static void HistoryDropOldest()
    {
        int n = histStart.Count > 1 ? histStart[1] : histText.Count;
        histText.RemoveRange(0, n);
        histStart.RemoveAt(0);
        for (int i = 0; i < histStart.Count; i++)
            histStart[i] = histStart[i] - n;
    }

    // History entry i (0 = the oldest) into line.
    private static void HistoryLoad(int i)
    {
        line.Clear();
        for (int p = histStart[i]; histText[p] != 10; p++)
            line.Add(histText[p]);
    }

    /// <summary>`history`: the commands kept, oldest first, numbered.</summary>
    private static void RunHistory()
    {
        for (int i = 0; i < histStart.Count; i++)
        {
            PutNum(i + 1, 5);
            PutStr("  ");
            for (int p = histStart[i]; histText[p] != 10; p++)
                Put(histText[p]);
            Put(10);
            Flush();
        }
    }

    // ---- output staging ----

    private static void Put(nint c)
    {
        if (staged >= stage.Length)
            Flush();
        stage[staged] = (char)c;
        staged++;
    }

    private static void PutRep(nint c, int n)
    {
        for (int i = 0; i < n; i++)
            Put(c);
    }

    private static void PutStr(string s)
    {
        foreach (char c in s)
            Put(c);
    }

    // n right-aligned in `width` columns
    private static void PutNum(int n, int width)
    {
        int digits = 1;
        for (int v = n; v >= 10; v = v / 10)
            digits++;
        PutRep(32, width - digits);
        int div = 1;
        for (int d = 1; d < digits; d++)
            div = div * 10;
        while (div > 0)
        {
            Put(48 + (n / div) % 10);
            div = div / 10;
        }
    }

    private static void Flush()
    {
        if (staged > 0)
            Console.Write(stage, 0, staged);
        staged = 0;
    }

    // ---- programs: "gcc hello.c -o hello", "./hello" (as a Unix shell) ----

    /// <summary>Runs the line as a program: the first word is the program -
    /// a path (one with a "/"; relative ones from the current directory) or
    /// a name looked up in /usr/bin, then /bin (NAME, then NAME.ELF, M12's
    /// own programs) - and the other words are its arguments: quotes and
    /// `*` / `?` patterns as in a pipeline (ParseStages). It runs in the
    /// foreground in the shell's current directory with the exported
    /// variables as its environment. 1 when the first word named a program
    /// (it ran, or failed with a message), 0 when it is not a program either.</summary>
    private static int RunExternal()
    {
        List<Stage> stages = ParseStages(true);
        if (stages == null)
        {
            lastStatus = 2;
            return 1;
        }
        Stage st = stages[0];
        nint path = FindProgram(st.Words[0]);
        if (path == 0)
        {
            FreeStages(stages);
            return 0;
        }
        nint argv = BuildArgv(st);
        nint envp = BuildEnvp();
        // A child starts in the kernel working directory of its parent. The
        // shell's own stays "/" (its built-in commands pass root-relative
        // paths), so it moves to the current directory only for the spawn.
        nint dir = CwdCString(1);
        if (dir != 0)
            Sys.Chdir(dir);
        int pid = argv == 0 ? -1 : Sys.ExecVEnv(path, argv, envp);
        int err = Sys.Errno();
        Sys.Chdir(Sys.StrPtr("/"));
        if (pid < 0)
        {
            WriteCString(path);
            Console.Write(": cannot run it (errno ");
            Console.Write(err);
            Console.WriteLine(")");
            lastStatus = 126;
        }
        else if (Fg(pid) == pid)
            lastStatus = Sys.WaitStatus();
        else
            lastStatus = 1;
        if (argv != 0)
            Heap.Free(argv);
        FreeEnvp(envp);
        FreeStages(stages);
        Heap.Free(path);
        if (dir != 0)
            Heap.Free(dir);
        return 1;
    }

    // The words of the line from index `from` (at most max) as heap C
    // strings into argv, NULL-terminated; their count (`test`).
    private static int CollectWords(int from, nint argv, int max)
    {
        int count = 0;
        int i = from;
        while (count < max)
        {
            i = SkipSpaces(i);
            if (i >= line.Count)
                break;
            int start = i;
            i = SkipWord(i);
            nint word = CopyWord(start, i);
            if (word == 0)
                break;
            PokePtr(argv + count * 8, word);
            count++;
        }
        PokePtr(argv + count * 8, 0);
        return count;
    }

    private static void FreeWords(nint argv, int count)
    {
        for (int k = 0; k < count; k++)
            Heap.Free(PeekPtr(argv + k * 8));
        Heap.Free(argv);
    }

    // The words after the program as an argv (no argv[0]: the path is),
    // NULL-terminated; the words stay the stage's. 0 = no memory.
    private static nint BuildArgv(Stage st)
    {
        nint argv = Heap.Alloc(8 * st.Words.Count);
        if (argv == 0)
            return 0;
        for (int w = 1; w < st.Words.Count; w++)
            PokePtr(argv + (w - 1) * 8, st.Words[w]);
        PokePtr(argv + (st.Words.Count - 1) * 8, 0);
        return argv;
    }

    /// <summary>The program the word (a C string) names (a new heap C
    /// string), or 0. A word with a "/" is a path as written - a relative
    /// one resolves in the current directory, the kernel's for the spawn;
    /// the exec reports a missing file. A bare name must be a file in
    /// /usr/bin or /bin.</summary>
    private static nint FindProgram(nint word)
    {
        for (int i = 0; PeekByte(word + i) != 0; i++)
            if (PeekByte(word + i) == 47)
                return Candidate("", word, 0);
        nint c = Candidate("/usr/bin/", word, 0);
        if (IsProgramFile(c) != 0)
            return c;
        c = Candidate("/bin/", word, 0);
        if (IsProgramFile(c) != 0)
            return c;
        c = Candidate("/bin/", word, 1);
        if (IsProgramFile(c) != 0)
            return c;
        return 0;
    }

    // prefix + word (+ ".ELF" when elf != 0), a heap C string or 0
    private static nint Candidate(string prefix, nint word, int elf)
    {
        int pn = prefix.Length;
        int wn = 0;
        while (PeekByte(word + wn) != 0)
            wn++;
        nint buf = Heap.Alloc(pn + wn + 5);
        if (buf == 0)
            return 0;
        int k = 0;
        for (; k < pn; k++)
            PokeByte(buf + k, prefix[k]);
        for (int j = 0; j < wn; j++)
        {
            PokeByte(buf + k, PeekByte(word + j));
            k++;
        }
        if (elf != 0)
        {
            PokeByte(buf + k, 46);
            PokeByte(buf + k + 1, 69);
            PokeByte(buf + k + 2, 76);
            PokeByte(buf + k + 3, 70);
            k += 4;
        }
        PokeByte(buf + k, 0);
        return buf;
    }

    // 1 if p (freed when it is not) is an existing file, not a directory
    private static int IsProgramFile(nint p)
    {
        if (p == 0)
            return 0;
        int mode = Sys.StatMode(p);
        if (mode >= 0 && (mode & 0x4000) == 0)
            return 1;
        Heap.Free(p);
        return 0;
    }

    private static void WriteCString(nint p)
    {
        for (int i = 0; PeekByte(p + i) != 0; i++)
            Console.Write((char)PeekByte(p + i));
    }

    /// <summary>The boot shell (Init's) starts in /HOME, as a login shell
    /// starts in the user's home directory; it stays at / when there is no
    /// /HOME.</summary>
    private static void StartInHome()
    {
        int mode = Sys.StatMode(Sys.StrPtr("/HOME"));
        if (mode < 0 || (mode & 0x4000) == 0)
            return;
        cwd.Clear();
        nint p = Sys.StrPtr("HOME");
        for (int i = 0; PeekByte(p + i) != 0; i++)
            cwd.Add(PeekByte(p + i));
    }

    /// <summary>
    /// "sleep" or "sleep N" (N in decimal ms). Bare "sleep" runs a 50ms self-test.
    /// </summary>
    private static void RunSleep()
    {
        int ms = 50; // default for bare "sleep" self-test
        if (line.Count > 5)
        {
            ms = ParseUint(6);
            if (ms < 0)
            {
                Console.WriteLine("usage: sleep [ms]");
                return;
            }
        }

        long t0 = Sys.Uptime();
        int rc = Sys.Sleep(ms);
        long t1 = Sys.Uptime();
        if (rc != 0)
        {
            Console.WriteLine("sleep failed");
            return;
        }

        // Bare "sleep" -> self-test: [Passed] / [Failed]
        if (line.Count == 5)
        {
            Console.Write(t1 - t0 >= 40 ? "[Passed]" : "[Failed]");
            Console.WriteLine();
            return;
        }

        // "sleep N" -> report elapsed ticks
        Console.Write("slept ticks=");
        Console.Write(t1 - t0);
        Console.WriteLine();
    }

    /// <summary>
    /// Parse decimal unsigned int starting at index. Returns -1 on empty/invalid.
    /// </summary>
    private static int ParseUint(int start)
    {
        int n = 0;
        int i = start;
        while (i < line.Count && line[i] >= 48 && line[i] <= 57)
        {
            n = n * 10 + (line[i] - 48);
            i++;
        }
        if (i == start)
            return -1;
        return n;
    }

    /// <summary>
    /// test [name [arg]]: the tests live in BIN/TEST.ELF (Tests/Test.cs).
    /// Runs it with the words after `test` as argv[1..] and waits, like info.
    ///
    /// `test all` is the one form the shell takes over: it runs TEST.ELF as
    /// `all --summary`, which runs every test, one child process each,
    /// clears the screen and prints only the pass/fail report (matching the
    /// shell's own usage list, which separates its words with `|`, not
    /// `,` - the reason this branch exists instead of a generic form).
    /// </summary>
    private static void RunTestCmd()
    {
        int first = SkipSpaces(4);
        if (first + 3 == line.Count && At(first) == 97 && At(first + 1) == 108 && At(first + 2) == 108)
        {
            RunTestAll("all");
            return;
        }
        if (first + 5 == line.Count && At(first) == 113 && At(first + 1) == 117 && At(first + 2) == 105 && At(first + 3) == 99 && At(first + 4) == 107)
        {
            RunTestAll("quick");                 // the suite without its slowest tests
            return;
        }
        nint argv = Heap.Alloc(32); // up to 3 word pointers + terminating 0 (8 bytes each)
        if (argv == 0)
        {
            Console.WriteLine("F");
            return;
        }
        int count = CollectWords(4, argv, 3);
        int pid = Sys.ExecV("BIN/TEST.ELF", argv);
        if (pid >= 0 && count > 0 && NeedsAdmin(PeekPtr(argv)) != 0)
            Sys.CapGrant(pid, Sys.CAP_SYS_ADMIN);
        if (pid < 0)
            WriteErrnoFail();
        else
            Fg(pid);
        FreeWords(argv, count);
    }

    /// <summary>
    /// 1 if test `name` (a C string) needs the CAP_SYS_ADMIN this shell holds
    /// (Init grants it): fsck and crashfs inject on-disk faults / cut the
    /// simulated power, fserr fails disk requests on purpose, lba48 writes
    /// and reads back the disk past LBA28,
    /// caps checks a granted capability end to end, himem makes the kernel's
    /// next allocation for an mprotect fail,
    /// kstackguard drives a debug kernel into its stack guard page, panicfault ..
    /// lockupstop stop the kernel to see what it draws. Every
    /// other test runs with none - an exec'd program starts with none.
    /// </summary>
    private static int NeedsAdmin(nint name)
    {
        if (WordIs(name, "fsck") != 0 || WordIs(name, "crashfs") != 0 || WordIs(name, "caps") != 0 || WordIs(name, "pci") != 0 || WordIs(name, "proclist") != 0 || WordIs(name, "ipccontract") != 0
            || WordIs(name, "kstackguard") != 0 || WordIs(name, "vfscontract") != 0 || WordIs(name, "lba48") != 0 || WordIs(name, "bigvol") != 0 || WordIs(name, "fserr") != 0 || WordIs(name, "ahci") != 0 || WordIs(name, "nvme") != 0 || WordIs(name, "diskperf") != 0 || WordIs(name, "usbdisk") != 0 || WordIs(name, "usbperf") != 0 || WordIs(name, "usbhub") != 0 || WordIs(name, "usbctrl") != 0 || WordIs(name, "usbplug") != 0 || WordIs(name, "volfs") != 0 || WordIs(name, "gpt") != 0 || WordIs(name, "msi") != 0 || WordIs(name, "himem") != 0
            || WordIs(name, "panicfault") != 0 || WordIs(name, "panicstop") != 0 || WordIs(name, "panicbusy") != 0 || WordIs(name, "lockup") != 0 || WordIs(name, "lockupstop") != 0 || WordIs(name, "threads") != 0)
            return 1;
        return 0;
    }

    private static int WordIs(nint p, string s)
    {
        for (int i = 0; i < s.Length; i++)
            if (PeekByte(p + i) != s[i])
                return 0;
        return PeekByte(p + s.Length) == 0 ? 1 : 0;
    }

    /// <summary>
    /// `test all`: run BIN/TEST.ELF as `all --summary` - every test, one
    /// process each, then the screen is cleared and the coloured pass/fail
    /// report is printed (see Test.RunAll). Waits for it like any other test.
    /// </summary>
    private static void RunTestAll(string which)
    {
        nint argv = Heap.Alloc(24);
        nint name = Word(which);
        nint flag = Word("--summary");
        if (argv == 0 || name == 0 || flag == 0)
        {
            if (name != 0)
                Heap.Free(name);
            if (flag != 0)
                Heap.Free(flag);
            if (argv != 0)
                Heap.Free(argv);
            Console.WriteLine("F");
            return;
        }
        PokePtr(argv + 0, name);
        PokePtr(argv + 8, flag);
        PokePtr(argv + 16, 0);
        int pid = Sys.ExecV("BIN/TEST.ELF", argv);
        // the runner hands it on to the tests that need it (Test.RunAll)
        if (pid >= 0)
            Sys.CapGrant(pid, Sys.CAP_SYS_ADMIN);
        if (pid < 0)
            WriteErrnoFail();
        else
            Fg(pid);
        FreeWords(argv, 2);
    }

    // A fresh Heap C string holding `s`.
    private static nint Word(string s)
    {
        return Heap.Utf8(s);
    }

    // Command-line characters [start, end) as a fresh Heap C string, or 0.
    private static nint CopyWord(int start, int end)
    {
        nint p = Heap.Alloc(end - start + 1);
        if (p == 0)
            return 0;
        int k = 0;
        for (; start + k < end; k++)
            PokeByte(p + k, line[start + k]);
        PokeByte(p + k, 0);
        return p;
    }

    // Little-endian 32-bit access built from bytes (addr need not be aligned).
    private static void PokeLE32(nint addr, int val)
    {
        PokeByte(addr, val);
        PokeByte(addr + 1, val >> 8);
        PokeByte(addr + 2, val >> 16);
        PokeByte(addr + 3, val >> 24);
    }

    private static int PeekLE32(nint addr)
    {
        return PeekByte(addr) | (PeekByte(addr + 1) << 8) | (PeekByte(addr + 2) << 16) | (PeekByte(addr + 3) << 24);
    }

    // One slot of an argv / envp array: an 8-byte pointer (64-bit plan step
    // 4.6 - the native exec ABI had 4-byte slots; a heap string may be above 4 GB).
    private static unsafe void PokePtr(nint addr, nint val)
    {
        *(long*)addr = val;
    }

    private static unsafe nint PeekPtr(nint addr)
    {
        return (nint)(*(long*)addr);
    }

    private static void RunInfo()
    {
        int pid = Sys.Exec("BIN/INFO.ELF");
        if (pid < 0)
        {
            WriteErrnoFail();
            return;
        }
        Fg(pid);
    }

    // ---- pipelines and redirections: `a | b | c`, `< in`, `> out`, `>> out` ----

    private const int MaxStages = 8;

    /// <summary>One command of a pipeline: its words (heap C strings, the
    /// command first) and the files its stdin / stdout come from / go to.</summary>
    private sealed class Stage
    {
        public NintList Words = new NintList(8);
        public nint InPath;       // C string; 0 = the pipe before it, or the terminal
        public nint OutPath;      // C string; 0 = the pipe after it, or the terminal
        public int Append;       // 1: `>>`
    }

    /// <summary>The line goes to RunPipeline: it has a `|`, `<` or `>`
    /// (every redirection is applied in a fork, also a built-in's).
    /// Quoted characters do not count.</summary>
    private static bool NeedsPipeline()
    {
        int quote = 0;
        bool redirect = false;
        for (int i = 0; i < line.Count; i++)
        {
            int c = line[i];
            if (quote != 0)
            {
                if (c == quote)
                    quote = 0;
            }
            else if (c == 34 || c == 39)
                quote = c;
            else if (c == 124)
                return true;
            else if (c == 60 || c == 62)
                redirect = true;
        }
        return redirect;
    }

    /// <summary>
    /// The line as a pipeline, the way a Unix shell runs one: every command
    /// in its own process - forked from the shell; a built-in runs in that
    /// fork, a program replaces it (execve) - with the stdout of each going
    /// into the stdin of the next through a pipe, and each command's own
    /// `<` / `>` / `>>` applied in its process. All of them are one process
    /// group, the terminal's foreground group until every one has ended
    /// (or stopped: Ctrl-Z makes the pipeline a job). In the background
    /// (`&`) it is a running job at once and the shell goes on.
    /// </summary>
    private static void RunPipeline(bool background)
    {
        List<Stage> stages = ParseStages(true);
        if (stages == null)
        {
            lastStatus = 2;
            return;
        }
        int n = stages.Count;
        IntList pids = new IntList(n);
        nint pair = Heap.Alloc(8);
        int prevRead = -1;
        int leader = 0;
        for (int k = 0; k < n && pair != 0; k++)
        {
            int rd = -1;
            int wr = -1;
            if (k + 1 < n)
            {
                if (Sys.Pipe(pair) != 0)
                {
                    WriteErrnoFail();
                    break;
                }
                rd = PeekLE32(pair);
                wr = PeekLE32(pair + 4);
            }
            int pid = Sys.Fork();
            if (pid == 0)
                RunStage(stages[k], prevRead, wr, rd, leader);     // does not return
            if (pid < 0)
            {
                WriteErrnoFail();
                if (rd >= 0)
                    Sys.Close(rd);
                if (wr >= 0)
                    Sys.Close(wr);
                break;
            }
            if (leader == 0)
                leader = pid;
            if (ttyFd >= 0)
                Sys.SetPgid(pid, leader);       // the child sets it too: whichever runs first
            pids.Add(pid);
            // the shell keeps no pipe end: a reader sees EOF once its writer is gone
            if (prevRead >= 0)
                Sys.Close(prevRead);
            if (wr >= 0)
                Sys.Close(wr);
            prevRead = rd;
        }
        if (prevRead >= 0)
            Sys.Close(prevRead);
        if (pair != 0)
            Heap.Free(pair);
        else
            Console.WriteLine("F");
        FreeStages(stages);
        if (pids.Count == 0)
        {
            lastStatus = 1;
            return;
        }
        if (!background)
        {
            WaitPipeline(pids, leader);
            return;
        }
        lastStatus = 0;
        int j = AddJob(leader);
        if (j >= 0)
        {
            jobs[j].State = 1;
            PrintJob(j, "Running");
        }
        else
            Console.WriteLine("sh: no free job slot - it runs, but jobs does not list it");
    }

    /// <summary>In the fork for one stage: its process group, its stdin /
    /// stdout (the pipes, then its own redirections), then the command - a
    /// built-in, or a program by execve. Never returns.</summary>
    private static void RunStage(Stage st, int inFd, int outFd, int otherFd, int leader)
    {
        int me = Sys.GetPid();
        if (ttyFd >= 0)
            Sys.SetPgid(me, leader == 0 ? me : leader);
        // the shell's own catches (Ctrl-C / Ctrl-Z at the prompt) are not the command's
        Sys.Signal(Sys.SIGINT, Sys.SIG_DFL);
        Sys.Signal(Sys.SIGTSTP, Sys.SIG_DFL);
        if (otherFd >= 0)
            Sys.Close(otherFd);                 // the next stage's read end
        if (inFd >= 0)
        {
            Sys.Dup2(inFd, 0);
            Sys.Close(inFd);
        }
        if (outFd >= 0)
        {
            Sys.Dup2(outFd, 1);
            Sys.Close(outFd);
        }
        if (st.InPath != 0)
            RedirectTo(st.InPath, 0, 0);
        if (st.OutPath != 0)
            RedirectTo(st.OutPath, st.Append != 0 ? 21 : 13, 1);    // O_WRONLY|O_CREAT|O_APPEND / |O_TRUNC

        // the stage's words are the line: a built-in reads its arguments there
        line.Clear();
        for (int w = 0; w < st.Words.Count; w++)
        {
            if (w > 0)
                line.Add(32);
            nint p = st.Words[w];
            for (int i = 0; PeekByte(p + i) != 0; i++)
                line.Add(PeekByte(p + i));
        }
        foreach (Command c in commands)
        {
            if (Matches(c.Name, c.Exact))
            {
                c.Run();
                Sys.ExitStatus(0);
            }
        }
        nint path = FindProgram(st.Words[0]);
        if (path == 0)
        {
            WriteCString(st.Words[0]);
            Console.WriteLine(": command not found");
            Sys.ExitStatus(127);
        }
        // the arguments after the program (execve's argv has no argv[0]: the path is)
        nint argv = Heap.Alloc(8 * st.Words.Count);
        if (argv == 0)
            Sys.ExitStatus(126);
        for (int w = 1; w < st.Words.Count; w++)
            PokePtr(argv + (w - 1) * 8, st.Words[w]);
        PokePtr(argv + (st.Words.Count - 1) * 8, 0);
        // a program runs in the shell's current directory (built-ins keep "/")
        nint dir = CwdCString(1);
        if (dir != 0)
            Sys.Chdir(dir);
        Sys.ExecveEnv(path, argv, BuildEnvp());
        int err = Sys.Errno();
        WriteCString(path);
        Console.Write(": cannot run it (errno ");
        Console.Write(err);
        Console.WriteLine(")");
        Sys.ExitStatus(126);
    }

    // Open path (relative to the shell's current directory) as fd target; on
    // failure the stage ends with status 1.
    private static void RedirectTo(nint path, int flags, int target)
    {
        nint full = AbsolutePath(path);
        int fd = full == 0 ? -1 : Sys.OpenPtr(full, flags);
        if (fd < 0)
        {
            int err = Sys.Errno();
            WriteCString(path);
            Console.Write(": cannot open it (errno ");
            Console.Write(err);
            Console.WriteLine(")");
            Sys.ExitStatus(1);
        }
        if (fd != target)
        {
            Sys.Dup2(fd, target);
            Sys.Close(fd);
        }
    }

    // A word naming a file, as an absolute path (a new heap C string): as
    // written when it starts with '/', else under the current directory.
    private static nint AbsolutePath(nint p)
    {
        int len = 0;
        while (PeekByte(p + len) != 0)
            len++;
        nint buf = Heap.Alloc(cwd.Count + len + 3);
        if (buf == 0)
            return 0;
        int k = 0;
        if (PeekByte(p) != 47)
        {
            PokeByte(buf, 47);
            k = 1;
            foreach (int c in cwd)
            {
                PokeByte(buf + k, c);
                k++;
            }
            if (cwd.Count > 0)
            {
                PokeByte(buf + k, 47);
                k++;
            }
        }
        for (int i = 0; i < len; i++)
            PokeByte(buf + k + i, PeekByte(p + i));
        PokeByte(buf + k + len, 0);
        return buf;
    }

    /// <summary>Wait for every process of a foreground pipeline; the
    /// terminal belongs to its group meanwhile. If they stopped (Ctrl-Z)
    /// the pipeline becomes a stopped job, led by its first process.</summary>
    private static void WaitPipeline(IntList pids, int leader)
    {
        if (ttyFd >= 0)
            Sys.TtyCtl(0, M12.Abi.SyscallABI.TC_SETPGRP, leader);
        bool stopped = false;
        for (int k = 0; k < pids.Count; k++)
        {
            int r;
            if (ttyFd < 0)
                r = Sys.Wait(pids[k]);
            else
            {
                r = Sys.WaitEx(pids[k], Sys.WUNTRACED);
                while (r == -1 && Sys.Errno() == 4)
                    r = Sys.WaitEx(pids[k], Sys.WUNTRACED);
                if (r == pids[k] && (Sys.WaitStatus() & Sys.W_STOPPED) != 0)
                    stopped = true;
            }
            // $? is the last command's status, as in a Unix shell
            if (k == pids.Count - 1)
                lastStatus = r == pids[k] ? Sys.WaitStatus() : 1;
        }
        if (ttyFd < 0)
            return;
        Sys.TtyCtl(0, M12.Abi.SyscallABI.TC_SETPGRP, Sys.GetPgid(0));
        if (stopped)
        {
            int j = AddJob(leader);
            if (j >= 0)
            {
                jobs[j].State = 2;
                PrintJob(j, "Stopped");
            }
        }
    }

    /// <summary>The line split into stages at `|`: words separated by
    /// spaces, '...' and "..." keep spaces and the special characters in a
    /// word, `< f`, `> f`, `>> f` name a stage's files. Null (after a
    /// message) when the line is not a valid pipeline. With glob, an argument with an
    /// unquoted `*` or `?` becomes the names it matches (AddGlob).</summary>
    private static List<Stage> ParseStages(bool glob)
    {
        List<Stage> stages = new List<Stage>(4);
        Stage st = new Stage();
        stages.Add(st);
        IntList word = new IntList(32);
        bool inWord = false;
        bool wild = false;       // an unquoted * or ? in the word
        int target = 0;          // the next word is 0 an argument, 1 the `<` file, 2 the `>` file
        int quote = 0;
        int i = 0;
        while (i <= line.Count)
        {
            int c = i < line.Count ? line[i] : -1;
            i++;
            if (quote != 0)
            {
                if (c == -1)
                    return BadPipeline(stages, "sh: a quote is not closed");
                if (c == quote)
                    quote = 0;
                else
                    word.Add(c);
                continue;
            }
            if (c == 34 || c == 39)
            {
                quote = c;
                inWord = true;
                continue;
            }
            if (c != -1 && c != 32 && c != 124 && c != 60 && c != 62)
            {
                word.Add(c);
                if (c == 42 || c == 63)
                    wild = true;
                inWord = true;
                continue;
            }
            if (inWord && target == 0 && wild && glob && AddGlob(word, st.Words) > 0)
            {
                word.Clear();
                inWord = false;
            }
            wild = false;
            if (inWord)
            {
                nint s = Heap.Alloc(word.Count + 1);
                if (s == 0)
                    return BadPipeline(stages, "F");
                for (int k = 0; k < word.Count; k++)
                    PokeByte(s + k, word[k]);
                PokeByte(s + word.Count, 0);
                if (target == 1)
                {
                    if (st.InPath != 0)
                        Heap.Free(st.InPath);
                    st.InPath = s;
                }
                else if (target == 2)
                {
                    if (st.OutPath != 0)
                        Heap.Free(st.OutPath);
                    st.OutPath = s;
                }
                else
                    st.Words.Add(s);
                target = 0;
                word.Clear();
                inWord = false;
            }
            if (c == 32 || c == -1)
                continue;
            if (target != 0)
                return BadPipeline(stages, "sh: a file name must follow < and >");
            if (c == 124)
            {
                if (st.Words.Count == 0)
                    return BadPipeline(stages, "sh: a command is missing next to |");
                if (stages.Count >= MaxStages)
                    return BadPipeline(stages, "sh: too many commands in the pipeline");
                st = new Stage();
                stages.Add(st);
            }
            else if (c == 60)
                target = 1;
            else
            {
                target = 2;
                st.Append = 0;
                if (i < line.Count && line[i] == 62)
                {
                    st.Append = 1;
                    i++;
                }
            }
        }
        if (target != 0)
            return BadPipeline(stages, "sh: a file name must follow < and >");
        if (st.Words.Count == 0)
            return BadPipeline(stages, "sh: a command is missing next to |");
        return stages;
    }

    /// <summary>A word with `*` / `?`: the names in its directory (the part
    /// before its last '/', else the current one) that match the part
    /// after it, as words (heap C strings, sorted, with that directory part
    /// in front) into words. Case is ignored (FAT); names starting with
    /// '.' match only a pattern that does. The number added: 0 = none
    /// matched, the word stays as written (as in sh).</summary>
    private static int AddGlob(IntList word, NintList words)
    {
        int slash = -1;
        for (int i = 0; i < word.Count; i++)
            if (word[i] == 47)
                slash = i;
        // the directory to list, as the built-ins name paths: upper case,
        // under the current directory unless absolute; 0 = the root
        IntList dirPath = new IntList(64);
        if (slash < 0 || word[0] != 47)
            foreach (int c in cwd)
                dirPath.Add(c);
        if (slash >= 0)
        {
            if (dirPath.Count > 0 && word[0] != 47)
                dirPath.Add(47);
            for (int i = 0; i < slash; i++)
                dirPath.Add(Upper(word[i]));
        }
        nint buf = Heap.Alloc(LsBytes);
        if (buf == 0)
            return 0;
        int n;
        if (dirPath.Count == 0)
            n = Sys.FatList(buf, LsBytes);
        else
        {
            nint dp = Heap.Alloc(dirPath.Count + 1);
            if (dp == 0)
            {
                Heap.Free(buf);
                return 0;
            }
            for (int i = 0; i < dirPath.Count; i++)
                PokeByte(dp + i, dirPath[i]);
            PokeByte(dp + dirPath.Count, 0);
            n = Sys.FatListDirPtr(dp, buf, LsBytes);
            Heap.Free(dp);
        }
        IntList pattern = new IntList(word.Count);
        for (int i = slash + 1; i < word.Count; i++)
            pattern.Add(word[i]);
        NintList found = new NintList(16);    // C strings, sorted
        IntList name = new IntList(64);
        int pos = 0;
        while (pos < n)
        {
            // the listing: names separated by spaces, a directory's ending in '/'
            name.Clear();
            while (pos < n && PeekByte(buf + pos) != 32 && PeekByte(buf + pos) != 0)
            {
                name.Add(PeekByte(buf + pos));
                pos++;
            }
            pos++;
            if (name.Count > 0 && name[name.Count - 1] == 47)
                name.RemoveAt(name.Count - 1);
            if (name.Count == 0 || (name[0] == 46 && (pattern.Count == 0 || pattern[0] != 46)))
                continue;
            if (!GlobMatch(pattern, 0, name, 0))
                continue;
            nint s = Heap.Alloc(slash + 2 + name.Count);
            if (s == 0)
                break;
            int k = 0;
            for (; k <= slash; k++)
                PokeByte(s + k, word[k]);
            for (int j = 0; j < name.Count; j++)
                PokeByte(s + k + j, name[j]);
            PokeByte(s + k + name.Count, 0);
            int at = found.Count;
            while (at > 0 && CompareCStrings(found[at - 1], s) > 0)
                at--;
            found.Insert(at, s);
        }
        Heap.Free(buf);
        foreach (nint s in found)
            words.Add(s);
        return found.Count;
    }

    // pattern[pi..] matches name[ni..]: `*` any run, `?` one character, case ignored
    private static bool GlobMatch(IntList pattern, int pi, IntList name, int ni)
    {
        int starP = -1;
        int starN = 0;
        while (ni < name.Count)
        {
            if (pi < pattern.Count && (pattern[pi] == 63 || Upper(pattern[pi]) == Upper(name[ni])))
            {
                pi++;
                ni++;
            }
            else if (pi < pattern.Count && pattern[pi] == 42)
            {
                starP = pi;
                starN = ni;
                pi++;
            }
            else if (starP >= 0)
            {
                pi = starP + 1;
                starN++;
                ni = starN;
            }
            else
                return false;
        }
        while (pi < pattern.Count && pattern[pi] == 42)
            pi++;
        return pi == pattern.Count;
    }

    private static int CompareCStrings(nint a, nint b)
    {
        int i = 0;
        while (true)
        {
            int x = PeekByte(a + i);
            int y = PeekByte(b + i);
            if (x != y || x == 0)
                return x - y;
            i++;
        }
    }

    private static List<Stage> BadPipeline(List<Stage> stages, string why)
    {
        FreeStages(stages);
        Console.WriteLine(why);
        return null;
    }

    private static void FreeStages(List<Stage> stages)
    {
        foreach (Stage st in stages)
        {
            foreach (nint w in st.Words)
                Heap.Free(w);
            if (st.InPath != 0)
                Heap.Free(st.InPath);
            if (st.OutPath != 0)
                Heap.Free(st.OutPath);
        }
    }

    // n bytes at buf to stdout, in few writes (one per character made
    // `ls > file` a FAT write per character: seconds)
    private static void WriteBytes(nint buf, int n)
    {
        char[] chunk = new char[n < 512 ? n : 512];
        int done = 0;
        while (done < n)
        {
            int k = 0;
            while (k < chunk.Length && done + k < n)
            {
                chunk[k] = (char)PeekByte(buf + done + k);
                k++;
            }
            Console.Write(chunk, 0, k);
            done = done + k;
        }
    }

    // Everything fd has, to the console (256 bytes at a time): 0 at EOF,
    // -1 a read failed after some data, -2 before any, -3 no memory.
    private static int CopyFdToConsole(int fd)
    {
        nint buf = Heap.Alloc(256);
        if (buf == 0)
            return -3;
        int any = 0;
        int n;
        while ((n = Sys.Read(fd, buf, 256)) > 0)
        {
            any = 1;
            WriteBytes(buf, n);
        }
        Heap.Free(buf);
        if (n < 0)
            return any == 0 ? -2 : -1;
        return 0;
    }

    private static void RunEcho()
    {
        // a redirection `echo x > f` runs in a fork (RunPipeline): here the text only
        int i = 4;
        if (At(i) == 32)
            i++;
        for (; i < line.Count; i++)
            Console.Write((char)line[i]);
        Console.WriteLine();
    }

    // cat < path  OR  cat path  OR  cat (stdin fd 0)
    private static void RunCat()
    {
        int fd = 0;
        int pathStart = -1;
        int lt = FindChar(60, 0);
        if (lt >= 0)
        {
            pathStart = SkipSpaces(lt + 1);
            if (pathStart >= line.Count)
            {
                Console.WriteLine("usage: cat < path");
                return;
            }
        }
        else if (line.Count > 4)
            pathStart = 4;

        if (pathStart >= 0)
        {
            nint pathPtr = ResolvePathArg(pathStart, line.Count);
            if (pathPtr == 0) { Console.WriteLine("F"); return; }
            fd = Sys.OpenPtr(pathPtr, 0);
            Heap.Free(pathPtr);
            if (fd < 0) { WriteErrnoFail(); return; }
        }

        int r = CopyFdToConsole(fd);
        if (r == -3)
            Console.WriteLine("F");
        else if (r == -2 && pathStart < 0)
            Console.WriteLine("usage: cat <path> | cat < path");
        else if (r < 0)
            WriteErrnoFail();
        if (pathStart >= 0)
            Sys.Close(fd);
    }

    private static int ttyFd = -1;    // 0 once stdin is a terminal (docs/EN/TTY.md)
    private static nint lineBuf;

    /// <summary>
    /// The shell owns a terminal session: setsid, stdin = its terminal (the
    /// inherited fd 0 if that is one - a PTY - else /DEV/TTY0, the
    /// console), made the controlling terminal. The shell edits its own
    /// lines (ReadLine); jobs get the terminal in canonical mode. It catches
    /// SIGINT only to be interrupted by Ctrl-C at the prompt (a caught
    /// handler is reset by exec, so jobs still die of it). No terminal: the
    /// old mailbox input.
    /// </summary>
    private static void TtyAttach()
    {
        Sys.SetSid();
        int fd = -1;
        if (Sys.TtyCtl(0, M12.Abi.SyscallABI.TC_GETMODE, 0) >= 0)
        {
            fd = 0;
        }
        else
            fd = Sys.Open("/DEV/TTY0", 2);
        if (fd < 0)
            return;
        if (fd != 0)
        {
            Sys.Dup2(fd, 0);
            Sys.Close(fd);
        }
        // stdout/stderr: the terminal too (POSIX fds 0-2, inherited by every
        // job). On the console the kernel still writes them straight to the
        // console stream (VFS.StdioMask), on a PTY they go through it.
        Sys.Dup2(0, 1);
        Sys.Dup2(0, 2);
        Sys.TtyCtl(0, M12.Abi.SyscallABI.TC_SETCTTY, 0);
        Sys.Signal(Sys.SIGINT, Sys.NoopSigHandlerAddr());
        Sys.Signal(Sys.SIGTSTP, Sys.NoopSigHandlerAddr());   // Ctrl-Z at the prompt: same
        lineBuf = Heap.Alloc(MaxLine + 4);
        ttyFd = 0;
    }

    // A line from the terminal in canonical mode (it did the echo and editing).
    private static void ReadTtyLine()
    {
        line.Clear();
        int n = Sys.Read(0, lineBuf, MaxLine);
        // n <= 0: EOF (Ctrl-D) or EINTR (Ctrl-C): a fresh prompt
        for (int i = 0; i < n; i++)
        {
            int ch = PeekByte(lineBuf + i);
            if (ch == 10)
                break;
            if (ch >= 32 && ch < 127)
                line.Add(ch);
        }
    }

    /// <summary>Run job pid in the foreground: its own process group, the
    /// terminal's foreground group while the shell waits for it, then the
    /// terminal is the shell's again - also when it crashed or was killed.</summary>
    private static int Fg(int pid)
    {
        if (pid < 0)
            return pid;
        if (ttyFd >= 0)
        {
            Sys.SetPgid(pid, pid);
            Sys.TtyCtl(0, M12.Abi.SyscallABI.TC_SETPGRP, pid);
        }
        return WaitFg(pid, -1);
    }

    // ---- job control (docs/EN/TTY.md): Ctrl-Z, jobs, fg, bg ----

    private const int MaxJobs = 8;

    /// <summary>A job: a process group led by Pid.</summary>
    private sealed class Job
    {
        public int Pid;
        public int State;                       // 0 free, 1 running (background), 2 stopped
        public IntList Text = new IntList(64);  // its command line
    }

    private static Job[] jobs;                  // MaxJobs slots, made on first use

    /// <summary>Wait for foreground job pid; it either ends, or stops
    /// (Ctrl-Z: waitpid WUNTRACED) and becomes job n - stopped. Either way
    /// the terminal is the shell's again afterwards.</summary>
    private static int WaitFg(int pid, int job)
    {
        int r;
        if (ttyFd < 0)
            r = Sys.Wait(pid);
        else
        {
            r = Sys.WaitEx(pid, Sys.WUNTRACED);
            while (r == -1 && Sys.Errno() == 4)
                r = Sys.WaitEx(pid, Sys.WUNTRACED);
            Sys.TtyCtl(0, M12.Abi.SyscallABI.TC_SETPGRP, Sys.GetPgid(0));
        }
        if (r == pid && ttyFd >= 0 && (Sys.WaitStatus() & Sys.W_STOPPED) != 0)
        {
            if (job < 0)
                job = AddJob(pid);
            if (job >= 0)
            {
                jobs[job].State = 2;
                PrintJob(job, "Stopped");
            }
        }
        else if (job >= 0)
            jobs[job].State = 0;
        return r;
    }

    private static int AddJob(int pid)
    {
        if (jobs == null)
        {
            jobs = new Job[MaxJobs];
            for (int i = 0; i < MaxJobs; i++)
                jobs[i] = new Job();
        }
        for (int j = 0; j < MaxJobs; j++)
        {
            if (jobs[j].State == 0)
            {
                jobs[j].Pid = pid;
                CopyList(line, jobs[j].Text);
                return j;
            }
        }
        return -1;
    }

    private static void PrintJob(int j, string what)
    {
        Console.Write("[");
        Console.Write(j + 1);
        Console.Write("] ");
        Console.Write(what);
        Console.Write("  ");
        foreach (int c in jobs[j].Text)
            Console.Write((char)c);
        Console.WriteLine();
    }

    /// <summary>Before each prompt: background jobs that ended or stopped.</summary>
    private static void ReapJobs()
    {
        if (jobs == null)
            return;
        while (true)
        {
            int r = Sys.WaitEx(-1, Sys.WNOHANG | Sys.WUNTRACED);
            if (r <= 0)
                return;
            int st = Sys.WaitStatus();
            int j = 0;
            while (j < MaxJobs && (jobs[j].State == 0 || jobs[j].Pid != r))
                j++;
            if (j >= MaxJobs)
                continue;
            if ((st & Sys.W_STOPPED) != 0)
            {
                jobs[j].State = 2;
                PrintJob(j, "Stopped");
            }
            else
            {
                PrintJob(j, "Done");
                jobs[j].State = 0;
            }
        }
    }

    // The job a `fg`/`bg` names: "fg", "fg 2", "fg %2"; -1 none.
    private static int JobArg()
    {
        if (jobs == null)
            return -1;
        int i = 2;
        while (At(i) == 32 || At(i) == 37)
            i++;
        if (At(i) >= 49 && At(i) <= 56)
        {
            int j = At(i) - 49;
            return jobs[j].State != 0 ? j : -1;
        }
        for (int k = MaxJobs - 1; k >= 0; k--)
        {
            if (jobs[k].State != 0)
                return k;
        }
        return -1;
    }

    private static void RunJobs()
    {
        if (jobs == null)
            return;
        ReapJobs();                 // a job that ended meanwhile: "Done", not listed as running
        for (int j = 0; j < MaxJobs; j++)
        {
            if (jobs[j].State == 1)
                PrintJob(j, "Running");
            if (jobs[j].State == 2)
                PrintJob(j, "Stopped");
        }
    }

    private static void RunFgCmd()
    {
        int job = JobArg();
        if (job < 0 || ttyFd < 0)
        {
            Console.WriteLine("no such job");
            return;
        }
        int pid = jobs[job].Pid;
        PrintJob(job, "Continued");
        jobs[job].State = 1;
        Sys.TtyCtl(0, M12.Abi.SyscallABI.TC_SETPGRP, pid);
        Sys.KillSig(-pid, Sys.SIGCONT);
        WaitFg(pid, job);
    }

    private static void RunBgCmd()
    {
        int job = JobArg();
        if (job < 0 || ttyFd < 0)
        {
            Console.WriteLine("no such job");
            return;
        }
        jobs[job].State = 1;
        Sys.KillSig(-jobs[job].Pid, Sys.SIGCONT);
        PrintJob(job, "Running (background)");
    }

    // ---- bytes in this process's memory ----

    /// <summary>Write one byte to a user address via the direct-mov probes
    /// (Ring-3, no syscall - same pattern Heap.cs already uses).</summary>
    private static void PokeByte(nint addr, int val)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        int w = Sys.UserProbeRead(al);
        w = (w & ~(255 << sh)) | ((val & 255) << sh);
        Sys.UserProbeWrite(al, w);
    }

    private static int PeekByte(nint addr)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        return (Sys.UserProbeRead(al) >> sh) & 255;
    }

    // ---- paths ----

    private static int Upper(int c)
    {
        return c >= 97 && c <= 122 ? c - 32 : c;
    }

    /// <summary>Line characters [start, end) as an upper-case heap C string
    /// (FAT 8.3 is case-insensitive: stable paths), spaces and trailing
    /// '/' trimmed; 0 if empty or out of memory.</summary>
    private static nint BuildPathAt(int start, int end)
    {
        while (start < end && line[start] == 32)
            start++;
        while (end > start && (line[end - 1] == 32 || line[end - 1] == 47))
            end--;
        int n = end - start;
        if (n <= 0)
            return 0;
        nint buf = Heap.Alloc(n + 1);
        if (buf == 0)
            return 0;
        for (int i = 0; i < n; i++)
            PokeByte(buf + i, Upper(line[start + i]));
        PokeByte(buf + n, 0);
        return buf;
    }

    /// <summary>The current directory as a heap C string, with a leading
    /// "/" when slash != 0 ("/" alone at the root); 0 on no memory.</summary>
    private static nint CwdCString(int slash)
    {
        nint buf = Heap.Alloc(cwd.Count + 2);
        if (buf == 0)
            return 0;
        int k = 0;
        if (slash != 0)
        {
            PokeByte(buf, 47);
            k = 1;
        }
        foreach (int c in cwd)
        {
            PokeByte(buf + k, c);
            k++;
        }
        PokeByte(buf + k, 0);
        return buf;
    }

    /// <summary>
    /// Builds a path for a command-line argument, prefixing it with the
    /// current directory (from "cd") unless the argument already contains a
    /// "/" (an explicit path always wins over cwd). At root this is
    /// identical to BuildPathAt.
    /// </summary>
    private static nint ResolvePathArg(int start, int end)
    {
        int slash = FindChar(47, start);
        if (cwd.Count == 0 || (slash >= 0 && slash < end))
            return BuildPathAt(start, end);

        int n = end - start;
        int total = cwd.Count + 1 + n;
        nint buf = Heap.Alloc(total + 1);
        if (buf == 0)
            return 0;
        int k = 0;
        foreach (int c in cwd)
        {
            PokeByte(buf + k, c);
            k++;
        }
        PokeByte(buf + k, 47); // '/'
        for (int j = 0; j < n; j++)
            PokeByte(buf + k + 1 + j, Upper(line[start + j]));
        PokeByte(buf + total, 0);
        return buf;
    }

    private static void RunRun()
    {
        // run [path] - never auto-exec SHELL.ELF (that looked like shell reset)
        int pathStart = SkipSpaces(3);
        nint p = pathStart < line.Count ? ResolvePathArg(pathStart, line.Count) : Word("BIN/HELLO.ELF");
        if (p == 0)
        {
            Console.Error.Write("F");
            Console.WriteLine();
            return;
        }
        int pid = Sys.ExecPtr(p);
        Heap.Free(p);
        if (pid < 0)
        {
            WriteErrnoFail();
            return;
        }
        Console.WriteLine("OK");
        Fg(pid);
        Console.WriteLine("done");
    }

    private static void RunStat()
    {
        if (line.Count <= 5)
        {
            Console.Error.WriteLine("usage: stat <path>");
            return;
        }
        nint p = ResolvePathArg(5, line.Count);
        if (p == 0)
        {
            Console.Error.WriteLine("F");
            return;
        }
        int sz = Sys.Stat(p);
        Heap.Free(p);
        if (sz < 0)
        {
            WriteErrnoFail();
            return;
        }
        Console.Write("size=");
        Console.Write(sz);
        Console.WriteLine();
    }

    private static void WriteErrnoFail()
    {
        Console.Error.WriteLine($"F errno={Sys.Errno()}");
    }

    private static void RunMkDir()
    {
        if (line.Count <= 6)
        {
            Console.WriteLine("usage: mkdir <path>");
            return;
        }
        nint p = ResolvePathArg(6, line.Count);
        if (p == 0)
        {
            Console.WriteLine("F");
            return;
        }
        int r = Sys.MkDirPtr(p);
        Heap.Free(p);
        if (r == 0)
            Console.WriteLine("OK");
        else
            WriteErrnoFail();
    }

    /// <summary>"ls" (the current directory) or "ls &lt;path&gt;".</summary>
    private const int LsBytes = 16384;      // a listing (FAT stops at an entry that would not fit)

    private static void RunLs()
    {
        nint buf = Heap.Alloc(LsBytes);
        if (buf == 0)
        {
            Console.WriteLine("F");
            return;
        }
        int n;
        if (line.Count <= 3)
        {
            if (cwd.Count == 0)
                n = Sys.FatList(buf, LsBytes);
            else
            {
                nint cp = CwdCString(0);
                if (cp == 0)
                {
                    Heap.Free(buf);
                    Console.WriteLine("F");
                    return;
                }
                n = Sys.FatListDirPtr(cp, buf, LsBytes);
                Heap.Free(cp);
            }
        }
        else
        {
            nint p = ResolvePathArg(3, line.Count);
            if (p == 0)
            {
                Heap.Free(buf);
                Console.WriteLine("F");
                return;
            }
            n = Sys.FatListDirPtr(p, buf, LsBytes);
            Heap.Free(p);
        }
        if (n < 0)
        {
            Heap.Free(buf);
            Console.WriteLine("F");
            return;
        }
        WriteBytes(buf, n);
        Console.WriteLine();
        Heap.Free(buf);
    }

    /// <summary>"rm &lt;path&gt;" - files only (matches Lookup's semantics).</summary>
    private static void RunRm()
    {
        if (line.Count <= 3)
        {
            Console.WriteLine("usage: rm <path>");
            return;
        }
        nint p = ResolvePathArg(3, line.Count);
        if (p == 0)
        {
            Console.WriteLine("F");
            return;
        }
        int r = Sys.FatDelete(p);
        Heap.Free(p);
        Console.WriteLine(r == 0 ? "OK" : "F");
    }

    // Current whole-file size limit for cp/mv: both read the source fully
    // into one Heap buffer before writing it back out under the new name.
    private const int CopyCap = 8192;

    private static void RunCp()
    {
        CopyFile(0);
    }

    private static void RunMv()
    {
        CopyFile(1);
    }

    /// <summary>"cp &lt;src&gt; &lt;dst&gt;", and "mv" (move != 0): the copy,
    /// then the source is removed.</summary>
    private static void CopyFile(int move)
    {
        int sp = FindChar(32, 3);
        if (line.Count <= 3 || sp < 0 || sp + 1 >= line.Count)
        {
            Console.WriteLine(move != 0 ? "usage: mv <src> <dst>" : "usage: cp <src> <dst>");
            return;
        }

        nint srcPtr = ResolvePathArg(3, sp);
        nint dstPtr = ResolvePathArg(sp + 1, line.Count);
        nint buf = Heap.Alloc(CopyCap);
        int ok = 0;
        if (srcPtr == 0 || dstPtr == 0 || buf == 0)
            Console.WriteLine("F");
        else
        {
            int n = Sys.FatReadLen(srcPtr, buf, CopyCap);
            if (n < 0)
                Console.WriteLine("F not found");
            else if (Sys.FatWriteFile(dstPtr, buf, n) == n && (move == 0 || Sys.FatDelete(srcPtr) == 0))
                ok = 1;
            else
                Console.WriteLine("F");
        }
        if (ok != 0)
            Console.WriteLine("OK");
        if (buf != 0)
            Heap.Free(buf);
        if (srcPtr != 0)
            Heap.Free(srcPtr);
        if (dstPtr != 0)
            Heap.Free(dstPtr);
    }

    /// <summary>"rmdir &lt;path&gt;" - multi-level (e.g. rmdir A/B/C).</summary>
    private static void RunRmDir()
    {
        if (line.Count <= 6)
        {
            Console.WriteLine("usage: rmdir <path>");
            return;
        }
        nint p = ResolvePathArg(6, line.Count);
        if (p == 0)
        {
            Console.WriteLine("F");
            return;
        }
        int r = Sys.FatRmDir(p);
        Heap.Free(p);
        if (r == 0)
            Console.WriteLine("OK");
        else
            WriteErrnoFail();
    }

    /// <summary>"mount &lt;path&gt;": /SATA or /NVME - that disk's volume,
    /// for writing (a look at a path under it mounts it read-only if it is not
    /// Magnos's); any other path a RAM file system.</summary>
    private static void RunMount()
    {
        MountCmd(6, 0);
    }

    private static void RunUmount()
    {
        MountCmd(7, 1);
    }

    private static void MountCmd(int skip, int off)
    {
        nint p = line.Count <= skip ? 0 : ResolvePathArg(skip, line.Count);
        if (p == 0)
        {
            Console.WriteLine(off != 0 ? "usage: umount <path>" : "usage: mount <path>");
            return;
        }
        int r = off != 0 ? Sys.Unmount(p) : Sys.Mount(p);
        Heap.Free(p);
        if (r >= 0)
            Console.WriteLine("OK");
        else
            WriteErrnoFail();
    }

    /// <summary>"pwd": "/" or "/&lt;dir&gt;".</summary>
    private static void RunPwd()
    {
        Console.Write('/');
        foreach (int c in cwd)
            Console.Write((char)c);
        Console.WriteLine();
    }

    /// <summary>
    /// "cd" or "cd /": the root. "cd ..": up one level. "cd &lt;dir&gt;":
    /// into that directory (from the current one, or absolute with a
    /// leading "/") once it is known to exist. Any depth and length.
    /// </summary>
    private static void RunCd()
    {
        int arg = SkipSpaces(2);
        if (arg >= line.Count || (line.Count - arg == 1 && line[arg] == 47))
        {
            cwd.Clear();
            return;
        }

        if (line.Count - arg == 2 && line[arg] == 46 && line[arg + 1] == 46)
        {
            int i = cwd.Count - 1;
            while (i >= 0 && cwd[i] != 47)
                i--;
            if (i < 0)
                i = 0;
            cwd.RemoveRange(i, cwd.Count - i);
            return;
        }

        nint p = line[arg] == 47 ? BuildPathAt(arg, line.Count) : ResolvePathArg(arg, line.Count);
        if (p == 0)
        {
            Console.WriteLine("F");
            return;
        }

        nint buf = Heap.Alloc(32);
        int r = -1;
        if (buf != 0)
        {
            r = Sys.FatListDirPtr(p, buf, 32);
            Heap.Free(buf);
        }
        if (r < 0)
        {
            Heap.Free(p);
            Console.WriteLine("F no such directory");
            return;
        }

        // kept without the leading '/', upper case (FAT)
        cwd.Clear();
        nint src = PeekByte(p) == 47 ? p + 1 : p;
        for (int k = 0; PeekByte(src + k) != 0; k++)
            cwd.Add(Upper(PeekByte(src + k)));
        Heap.Free(p);
    }

    private static void RunLsBin()
    {
        nint buf = Heap.Alloc(128);
        if (buf == 0)
        {
            Console.WriteLine("F");
            return;
        }
        int n = Sys.FatListDir("BIN", buf, 128);
        for (int i = 0; i < n && PeekByte(buf + i) != 0; i++)
            Console.Write((char)PeekByte(buf + i));
        Console.WriteLine(n < 0 ? "F" : "");
        Heap.Free(buf);
    }
}
