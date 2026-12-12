/* CBM.ELF - GNU bash 5.2 and GNU make 4.4 on M12 (both static, built with
 * the x86_64-pc-linux-m12 toolchain). Run by `test bash`.
 *   1  bash -c: arithmetic, a loop, $BASH_VERSION
 *   2  a bash script: functions, case, arrays, while read, a pipe to tr,
 *      $(...), a redirect read back, $?, [[ ]], ${x%.c}
 *   3  /bin/sh is bash: sh -c
 *   4  make decides by file times: builds, then "up to date", then rebuilds
 *      after its input changed (FAT write times, 2 s resolution)
 *   5  make builds a C program with gcc (an implicit-style rule), which runs
 *   6  grep, sed and gawk in a pipeline
 *   7  find, xargs, diff, cmp
 *   8  tar and gzip: an archive round trip (gunzip is a shell script)
 *   9  file syscalls through coreutils: touch -d (utimensat), truncate,
 *      chmod, stat -f (statfs), ln (EPERM: FAT has no hard links)
 *  10  poll / select directly: a timeout on an empty pipe, data, POLLOUT,
 *      POLLHUP, POLLNVAL, select's EBADF, nfds 0 as a sleep
 *  11  alarm / setitimer / getitimer (ITIMER_REAL): what is left, a
 *      SIGALRM handler, an interval timer, EINVAL, the default action
 *  12  #! scripts through execve (sh, gawk -f with its argument, env bash,
 *      a script smaller than an ELF header, ENOEXEC, ENOENT) and the signal
 *      mask of ppoll / pselect (a pending signal let through runs its
 *      handler, the caller's mask is back after; one kept blocked stays
 *      pending)
 * Work directory /VAR/TMP/bm; PATH=/usr/bin:/bin. Exit 0 = every group ran
 * and passed. */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <poll.h>
#include <sys/select.h>
#include <sys/time.h>
#include <time.h>
#include <unistd.h>

#ifndef __m12__
#error "build with the M12 toolchain: x86_64-pc-linux-m12-gcc"
#endif

#define GROUPS 12
#define TIMEOUT_S 900                   /* per command */

static int checks, fails;
static unsigned groups_seen;
static char out[65536];
static const char *work = "/VAR/TMP/bm";
static char *env[] = { "PATH=/usr/bin:/bin", "TMPDIR=/VAR/TMP", "HOME=/HOME", NULL };

static volatile int alarms;
static void on_alarm(int sig) { (void)sig; alarms++; }

static volatile int usr1s, usr1_masked;
static void on_usr1(int sig)
{
    (void)sig;
    sigset_t cur;
    sigprocmask(SIG_BLOCK, NULL, &cur);
    usr1_masked = sigismember(&cur, SIGUSR2);   /* the call's mask while it runs */
    usr1s++;
}

static int blocked(int sig)
{
    sigset_t cur;
    sigprocmask(SIG_BLOCK, NULL, &cur);
    return sigismember(&cur, sig);
}

/* waits (up to ms) until at least n SIGALRMs came */
static int wait_alarms(int n, int ms)
{
    while (alarms < n && ms > 0) {
        poll(NULL, 0, 5);
        ms -= 5;
    }
    return alarms >= n;
}

static const char *esc(const char *s)
{
    static char b[1024];
    size_t n = 0;
    for (; *s && n < sizeof b - 3; s++) {
        if (*s == '\n') { b[n++] = '\\'; b[n++] = 'n'; }
        else b[n++] = *s;
    }
    b[n] = 0;
    return b;
}

static void check(int g, int ok, const char *what)
{
    groups_seen |= 1u << g;
    checks++;
    if (!ok) {
        fails++;
        printf("cbm: [%d] %s\n", g, what);
    }
}

/* path args... in the work directory; stdout and stderr -> out. Status. */
static int run(const char *path, const char *const *args)
{
    char *argv[32];
    int n = 0;
    const char *base = strrchr(path, '/');
    argv[n++] = (char *)(base ? base + 1 : path);
    for (; args && *args && n < 31; args++)
        argv[n++] = (char *)*args;
    argv[n] = NULL;
    int p[2];
    if (pipe(p) != 0)
        return -1;
    pid_t c = fork();
    if (c == 0) {
        dup2(p[1], 1);
        dup2(p[1], 2);
        close(p[0]);
        close(p[1]);
        if (chdir(work) != 0)
            _exit(126);
        execve(path, argv, env);
        printf("execve %s: %s\n", path, strerror(errno));
        fflush(stdout);
        _exit(127);
    }
    close(p[1]);
    pid_t w = fork();                   /* watchdog: a hung command is killed */
    if (w == 0) {
        close(p[0]);
        sleep(TIMEOUT_S);
        kill(c, SIGKILL);
        _exit(0);
    }
    size_t got = 0;
    ssize_t r;
    while ((r = read(p[0], out + got, sizeof out - 1 - got)) > 0)
        got += r;
    out[got] = 0;
    close(p[0]);
    int st = -1;
    waitpid(c, &st, 0);
    if (w > 0) {
        kill(w, SIGKILL);
        waitpid(w, NULL, 0);
    }
    if (st != -1 && WIFSIGNALED(st) && WTERMSIG(st) == SIGKILL)
        printf("cbm: %s killed after %d s (hung)\n", path, TIMEOUT_S);
    return st;
}

/* run, then require exit status `code` and (want != NULL) the exact output */
static int expect(int g, const char *path, const char *const *args, const char *want, int code)
{
    printf("cbm: %s %s ...\n", path, args && args[0] ? args[0] : "");
    int st = run(path, args);
    int ok = st != -1 && WIFEXITED(st) && WEXITSTATUS(st) == code && (want == NULL || strcmp(out, want) == 0);
    char what[1400];
    snprintf(what, sizeof what, "%s: status %#x, output \"%s\"", path, st, esc(out));
    if (!ok && want)
        snprintf(what + strlen(what), sizeof what - strlen(what), " (want \"%s\", exit %d)", esc(want), code);
    check(g, ok, what);
    return ok;
}

#define A(...) ((const char *const[]){ __VA_ARGS__, NULL })

static int write_file(const char *name, const char *text)
{
    char path[512];
    snprintf(path, sizeof path, "%s/%s", work, name);
    int fd = open(path, O_WRONLY | O_CREAT | O_TRUNC, 0755);
    if (fd < 0)
        return -1;
    size_t len = strlen(text);
    int ok = write(fd, text, len) == (ssize_t)len;
    close(fd);
    return ok ? 0 : -1;
}

static int read_file(const char *name, char *buf, size_t n)
{
    char path[512];
    snprintf(path, sizeof path, "%s/%s", work, name);
    int fd = open(path, O_RDONLY);
    if (fd < 0)
        return -1;
    int r = read(fd, buf, n - 1);
    close(fd);
    buf[r < 0 ? 0 : r] = 0;
    return r;
}

static const char script[] =
    "#!/bin/bash\n"
    "greet() { echo \"hello, $1\"; }\n"
    "greet world\n"
    "for f in a.c b.h c.txt; do\n"
    "  case $f in\n"
    "    *.c) echo \"$f: C source (${f%.c})\" ;;\n"
    "    *.h) echo \"$f: header\" ;;\n"
    "    *) echo \"$f: other\" ;;\n"
    "  esac\n"
    "done\n"
    "arr=(one two three)\n"
    "echo \"${#arr[@]} ${arr[1]}\"\n"
    "printf 'x 1\\ny 2\\n' | while read k v; do echo \"$k=$v\"; done\n"
    "echo m12 | tr a-z A-Z\n"
    "n=$(echo 3 + 4 | wc -w)\n"
    "echo \"words: $n\"\n"
    "echo saved > note.txt; read line < note.txt; echo \"read: $line\"\n"
    "false; echo \"status: $?\"\n"
    "[[ abc == a* ]] && echo match\n"
    "exit 3\n";
static const char script_out[] =
    "hello, world\n"
    "a.c: C source (a)\n"
    "b.h: header\n"
    "c.txt: other\n"
    "3 two\n"
    "x=1\n"
    "y=2\n"
    "M12\n"
    "words: 3\n"
    "read: saved\n"
    "status: 1\n"
    "match\n";

static const char mk1[] =
    "out.txt: in.txt\n"
    "\tcat in.txt in.txt > out.txt\n";
static const char mk2[] =
    "CC = gcc\n"
    "hello: hello.c\n"
    "\t$(CC) -O2 -o hello hello.c\n";
static const char hello_c[] =
    "#include <stdio.h>\n"
    "int main(void) { printf(\"hello from make\\n\"); return 0; }\n";

int main(void)
{
    setvbuf(stdout, NULL, _IOLBF, 0);
    mkdir(work, 0755);
    static const char *const old[] = { "note.txt", "in.txt", "out.txt", "hello", "hello.c", "Makefile", "mk2", "t.sh",
                                       "p", "q", "t.tar", "t.tar.gz", "f1", "f2" };
    for (size_t i = 0; i < sizeof old / sizeof old[0]; i++) {
        char p[512];
        snprintf(p, sizeof p, "%s/%s", work, old[i]);
        unlink(p);
    }

    /* 1 - bash -c */
    expect(1, "/bin/bash", A("-c", "echo $((6*7)); for i in 1 2 3; do printf %s $i; done; echo"), "42\n123\n", 0);
    expect(1, "/bin/bash", A("-c", "echo ${BASH_VERSION%%.*}"), "5\n", 0);

    /* 2 - a script */
    check(2, write_file("t.sh", script) == 0, "write t.sh");
    expect(2, "/bin/bash", A("t.sh"), script_out, 3);

    /* 3 - /bin/sh */
    expect(3, "/bin/sh", A("-c", "echo $0 $((2+2))"), "sh 4\n", 0);

    /* 4 - make by file times */
    char buf[256];
    struct stat st;
    check(4, write_file("Makefile", mk1) == 0 && write_file("in.txt", "a\n") == 0, "write Makefile, in.txt");
    expect(4, "/usr/bin/make", NULL, "cat in.txt in.txt > out.txt\n", 0);
    check(4, read_file("out.txt", buf, sizeof buf) > 0 && strcmp(buf, "a\na\n") == 0, "out.txt built");
    expect(4, "/usr/bin/make", NULL, "make: 'out.txt' is up to date.\n", 0);
    char ip[512];
    snprintf(ip, sizeof ip, "%s/in.txt", work);
    check(4, stat(ip, &st) == 0 && st.st_mtime > 1700000000, "in.txt has a real modification time");
    sleep(3);                                   /* FAT keeps 2-second times */
    check(4, write_file("in.txt", "b\n") == 0, "rewrite in.txt");
    expect(4, "/usr/bin/make", NULL, "cat in.txt in.txt > out.txt\n", 0);
    check(4, read_file("out.txt", buf, sizeof buf) > 0 && strcmp(buf, "b\nb\n") == 0, "out.txt rebuilt");

    /* 5 - make + gcc */
    check(5, write_file("mk2", mk2) == 0 && write_file("hello.c", hello_c) == 0, "write mk2, hello.c");
    expect(5, "/usr/bin/make", A("-f", "mk2"), "gcc -O2 -o hello hello.c\n", 0);
    char hp[512];
    snprintf(hp, sizeof hp, "%s/hello", work);
    expect(5, hp, NULL, "hello from make\n", 0);

    /* 6 - grep, sed, gawk */
    expect(6, "/bin/bash", A("-c", "printf 'apple\\nbanana\\ncherry\\n' | grep an | sed s/a/A/g | gawk '{print length($0), $0}'"),
           "6 bAnAnA\n", 0);
    expect(6, "/bin/bash", A("-c", "seq 1 10 | awk '{s += $1} END {print s}'"), "55\n", 0);

    /* 7 - find, xargs, diff, cmp */
    expect(7, "/bin/bash", A("-c", "rm -rf d; mkdir -p d/e; echo x > d/e/f.txt; echo y > d/g.c; "
                                   "find d -name '*.txt'; find d -type f | sort | xargs cat"),
           "d/e/f.txt\nx\ny\n", 0);
    expect(7, "/bin/bash", A("-c", "printf 'a\\nb\\n' > p; printf 'a\\nc\\n' > q; diff p q; echo diff=$?; cmp -s p p; echo cmp=$?"),
           "2c2\n< b\n---\n> c\ndiff=1\ncmp=0\n", 0);

    /* 8 - tar, gzip (gunzip is a shell script) */
    expect(8, "/bin/bash", A("-c", "tar cf t.tar d && gzip -c t.tar > t.tar.gz && rm -rf d && gunzip -c t.tar.gz | tar xf - "
                                   "&& cat d/e/f.txt d/g.c && tar tf t.tar | sort"),
           "x\ny\nd/\nd/e/\nd/e/f.txt\nd/g.c\n", 0);

    /* 9 - utimensat, truncate, chmod, statfs, link through coreutils */
    expect(9, "/bin/bash", A("-c", "echo data > f1; touch -d @1800000000 f1; stat -c %Y f1; truncate -s 5000 f1; stat -c %s f1; "
                                   "truncate -s 2 f1; cat f1; echo; chmod 600 f1; stat -c %a f1"),
           "1800000000\n5000\nda\n600\n", 0);
    expect(9, "/bin/bash", A("-c", "stat -f -c '%b %a' /VAR/TMP | awk '{print ($1 > 0) && ($2 > 0)}'; ln f1 f2 2>/dev/null; echo ln=$?"),
           "1\nln=1\n", 0);


    /* 10 - poll and select */
    {
        int pp[2];
        check(10, pipe(pp) == 0, "pipe");
        struct timespec t0, t1;
        struct pollfd pf[2] = { { pp[0], POLLIN, 0 }, { 999, POLLIN, 0 } };
        clock_gettime(CLOCK_MONOTONIC, &t0);
        int r = poll(pf, 1, 60);
        clock_gettime(CLOCK_MONOTONIC, &t1);
        long ms = (t1.tv_sec - t0.tv_sec) * 1000 + (t1.tv_nsec - t0.tv_nsec) / 1000000;
        check(10, r == 0 && pf[0].revents == 0 && ms >= 50, "poll on an empty pipe times out (60 ms)");
        check(10, write(pp[1], "z", 1) == 1 && poll(pf, 2, 1000) == 2 && pf[0].revents == POLLIN && pf[1].revents == POLLNVAL,
              "poll: data -> POLLIN, a bad fd -> POLLNVAL");
        struct pollfd pw = { pp[1], POLLOUT, 0 };
        check(10, poll(&pw, 1, 0) == 1 && pw.revents == POLLOUT, "poll: the write end -> POLLOUT");
        fd_set rs, ws;
        FD_ZERO(&rs); FD_ZERO(&ws);
        FD_SET(pp[0], &rs); FD_SET(pp[1], &ws);
        struct timeval tv = { 1, 0 };
        check(10, select(pp[1] + 1, &rs, &ws, NULL, &tv) == 2 && FD_ISSET(pp[0], &rs) && FD_ISSET(pp[1], &ws),
              "select: both ready");
        char c;
        check(10, read(pp[0], &c, 1) == 1, "drain");
        FD_ZERO(&rs);
        FD_SET(pp[0], &rs);
        tv.tv_sec = 0; tv.tv_usec = 30000;
        check(10, select(pp[0] + 1, &rs, NULL, NULL, &tv) == 0 && !FD_ISSET(pp[0], &rs), "select times out (30 ms)");
        FD_ZERO(&rs);
        FD_SET(900, &rs);
        errno = 0;
        check(10, select(901, &rs, NULL, NULL, &tv) == -1 && errno == EBADF, "select: a bad fd is EBADF");
        close(pp[1]);
        pf[0].revents = 0;
        check(10, poll(pf, 1, 1000) == 1 && (pf[0].revents & POLLHUP), "poll: writer gone -> POLLHUP");
        close(pp[0]);
        clock_gettime(CLOCK_MONOTONIC, &t0);
        check(10, poll(NULL, 0, 40) == 0, "poll(NULL, 0, 40)");
        clock_gettime(CLOCK_MONOTONIC, &t1);
        ms = (t1.tv_sec - t0.tv_sec) * 1000 + (t1.tv_nsec - t0.tv_nsec) / 1000000;
        check(10, ms >= 30, "poll with no fds sleeps");
    }

    /* 11 - alarm and the real-time interval timer */
    {
        struct sigaction sa;
        memset(&sa, 0, sizeof sa);
        sa.sa_handler = on_alarm;
        sigaction(SIGALRM, &sa, NULL);
        check(11, alarm(0) == 0 && alarm(5) == 0 && alarm(0) == 5, "alarm returns the seconds left");
        struct itimerval it = { { 0, 0 }, { 0, 50000 } }, cur;
        alarms = 0;
        check(11, setitimer(ITIMER_REAL, &it, NULL) == 0 && wait_alarms(1, 3000) && alarms == 1,
              "a one-shot 50 ms timer raises SIGALRM once");
        poll(NULL, 0, 100);
        check(11, alarms == 1 && getitimer(ITIMER_REAL, &cur) == 0 && cur.it_value.tv_sec == 0 && cur.it_value.tv_usec == 0,
              "it does not fire again; getitimer: disarmed");
        struct itimerval iv = { { 0, 20000 }, { 0, 20000 } };
        alarms = 0;
        check(11, setitimer(ITIMER_REAL, &iv, NULL) == 0 && getitimer(ITIMER_REAL, &cur) == 0 &&
              cur.it_interval.tv_usec == 20000 && cur.it_value.tv_usec > 0 && cur.it_value.tv_usec <= 20000,
              "getitimer: interval and value");
        check(11, wait_alarms(3, 3000), "a 20 ms interval timer fires again and again");
        struct itimerval off = { { 0, 0 }, { 0, 0 } };
        check(11, setitimer(ITIMER_REAL, &off, &cur) == 0 && cur.it_interval.tv_usec == 20000, "disarm returns the old timer");
        int seen = alarms;
        poll(NULL, 0, 80);
        check(11, alarms == seen, "a disarmed timer stays quiet");
        struct itimerval bad = { { 0, 0 }, { 0, 1000000 } };
        errno = 0;
        check(11, setitimer(ITIMER_REAL, &bad, NULL) == -1 && errno == EINVAL, "tv_usec 1000000 is EINVAL");
        signal(SIGALRM, SIG_DFL);
        pid_t c = fork();
        if (c == 0) {
            struct itimerval once = { { 0, 0 }, { 0, 30000 } };
            setitimer(ITIMER_REAL, &once, NULL);
            for (int i = 0; i < 400; i++)
                poll(NULL, 0, 5);
            _exit(0);
        }
        int st = 0;
        check(11, c > 0 && waitpid(c, &st, 0) == c && WIFSIGNALED(st) && WTERMSIG(st) == SIGALRM,
              "SIGALRM's default action ends the process");
    }

    /* 12 - #! scripts, and the signal mask of ppoll / pselect */
    {
        char p[256];
        write_file("s.sh", "#!/bin/sh\necho \"s:$0:$1\"\n");
        snprintf(p, sizeof p, "%s/s.sh", work);
        char want[300];
        snprintf(want, sizeof want, "s:%s:x\n", p);
        expect(12, p, A("x"), want, 0);
        write_file("a.awk", "#!/usr/bin/gawk -f\nBEGIN { print \"awk:\" ARGV[1] }\n");
        snprintf(p, sizeof p, "%s/a.awk", work);
        expect(12, p, A("q"), "awk:q\n", 0);
        write_file("e.sh", "#!/usr/bin/env bash\necho \"env:${BASH_VERSINFO[0]}\"\n");
        snprintf(p, sizeof p, "%s/e.sh", work);
        expect(12, p, A("-"), "env:5\n", 0);
        write_file("t.sh", "#! /bin/sh  \nexit 7\n");      /* blanks around it, 21 bytes */
        snprintf(p, sizeof p, "%s/t.sh", work);
        expect(12, p, A("-"), "", 7);
        write_file("n.sh", "#!\necho no\n");
        snprintf(p, sizeof p, "%s/n.sh", work);
        snprintf(want, sizeof want, "execve %s: Exec format error\n", p);
        expect(12, p, A("-"), want, 127);
        write_file("m.sh", "#!/nonexistent/sh\necho no\n");
        snprintf(p, sizeof p, "%s/m.sh", work);
        snprintf(want, sizeof want, "execve %s: No such file or directory\n", p);
        expect(12, p, A("-"), want, 127);

        struct sigaction sa;
        memset(&sa, 0, sizeof sa);
        sa.sa_handler = on_usr1;
        sigaction(SIGUSR1, &sa, NULL);
        sigset_t b, m;
        sigemptyset(&b);
        sigaddset(&b, SIGUSR1);
        sigprocmask(SIG_BLOCK, &b, NULL);
        usr1s = 0;
        kill(getpid(), SIGUSR1);                          /* pending: blocked */
        check(12, usr1s == 0, "SIGUSR1 blocked: pending");
        sigemptyset(&m);
        sigaddset(&m, SIGUSR2);                           /* the call's mask: USR1 let through */
        struct timespec ts = { 2, 0 };
        errno = 0;
        int r = ppoll(NULL, 0, &ts, &m);
        check(12, r == -1 && errno == EINTR && usr1s == 1 && usr1_masked == 1,
              "ppoll's mask lets the pending signal in: its handler ran with that mask, EINTR");
        check(12, blocked(SIGUSR1) && !blocked(SIGUSR2), "after ppoll: the caller's mask is back");
        kill(getpid(), SIGUSR1);
        sigaddset(&m, SIGUSR1);                           /* now the call keeps it blocked too */
        ts.tv_sec = 0;
        ts.tv_nsec = 50000000;
        r = ppoll(NULL, 0, &ts, &m);
        check(12, r == 0 && usr1s == 1, "ppoll's mask keeps it blocked: a timeout, still pending");
        sigdelset(&m, SIGUSR1);
        errno = 0;
        r = pselect(0, NULL, NULL, NULL, &ts, &m);
        check(12, r == -1 && errno == EINTR && usr1s == 2 && usr1_masked == 1,
              "pselect's mask lets it in: handler, EINTR");
        check(12, blocked(SIGUSR1) && !blocked(SIGUSR2), "after pselect: the caller's mask is back");
        r = pselect(0, NULL, NULL, NULL, &ts, NULL);
        check(12, r == 0, "pselect without a mask: a plain timeout");
        sigprocmask(SIG_UNBLOCK, &b, NULL);
    }

    for (int g = 1; g <= GROUPS; g++)
        if (!(groups_seen & (1u << g)))
            printf("cbm: group %d did not run\n", g);
    printf("cbm: %d checks, %d failed\n", checks, fails);
    return fails == 0 && groups_seen == ((1u << (GROUPS + 1)) - 2) ? 0 : 1;
}
