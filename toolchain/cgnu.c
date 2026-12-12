/* CGNU.ELF - GNU coreutils 9.7 on M12, dynamic and static, all built by the
 * M12 toolchain (x86_64-pc-linux-m12, toolchain/gnu/) - and so is this
 * program (dynamic: PT_INTERP = M12's own ld.so). Run by `test gnu`.
 * Each program runs with real arguments, stdin and stdout through pipes;
 * output and exit status are compared with what coreutils prints on Linux
 * (checked there first: the static build of this file runs on Linux).
 *   1  the toolchain: __m12__; this program and the dynamic coreutils start
 *      through /lib64/ld-m12-x86-64.so.1, the static ones have no PT_INTERP
 *   2  text tools: echo printf seq expr basename dirname factor sort uniq wc
 *      tr cut od head tail cat sha256sum md5sum date
 *   3  processes: true false env sleep uname nproc, yes | head (SIGPIPE)
 *   4  files on FAT: rm -rf, mkdir, cp, mv, ls, stat, cat, tee, rmdir
 *   5..7  2..4 again with the static coreutils (the subset on the disk)
 * Usage: cgnu [dyn-dir static-dir work-dir] ("-" skips a set). With no
 * arguments the M12 layout: /usr/bin, /usr/static, /gnuw. Exit 0 = every
 * group ran and passed. */
#define _GNU_SOURCE
#include <elf.h>
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/auxv.h>
#include <time.h>
#include <sys/utsname.h>
#include <sys/wait.h>
#include <unistd.h>

#ifndef __m12__
#error "build with the M12 toolchain: x86_64-pc-linux-m12-gcc"
#endif

#define M12_INTERP "/lib64/ld-m12-x86-64.so.1"

static unsigned long long groups_seen, groups_failed;
static int checks, fails, on_m12, missing;
static char out[65536];

static double now_s(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return ts.tv_sec + ts.tv_nsec / 1e9;
}
static int merge_err;                    /* diagnostics: the child's stderr into `out` too */

static const char *esc(const char *s)
{
    static char b[512];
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
    groups_seen |= 1ULL << g;
    checks++;
    if (!ok) {
        fails++;
        groups_failed |= 1ULL << g;
        printf("cgnu: [%d] %s\n", g, what);
    }
}

/* dir/prog args... with stdin `in` (NULL: empty); stdout -> out. Status. */
static int run(const char *dir, const char *prog, const char *const *args, const char *in, char **envp)
{
    char path[256];
    char *argv[16];
    int n = 0;
    snprintf(path, sizeof path, "%s/%s", dir, prog);
    argv[n++] = (char *)prog;
    for (; args && *args && n < 15; args++)
        argv[n++] = (char *)*args;
    argv[n] = NULL;
    out[0] = 0;
    if (access(path, X_OK) != 0) {       /* not a mismatch: the program is not there */
        missing++;
        printf("cgnu: required program missing: %s (%s)\n", path, strerror(errno));
        return -1;
    }
    int pin[2], pout[2];
    if (pipe(pin) != 0 || pipe(pout) != 0)
        return -1;
    pid_t c = fork();
    if (c == 0) {
        dup2(pin[0], 0);
        dup2(pout[1], 1);
        if (merge_err)
            dup2(pout[1], 2);
        close(pin[0]); close(pin[1]); close(pout[0]); close(pout[1]);
        if (envp)
            execve(path, argv, envp);
        else
            execv(path, argv);
        _exit(127);
    }
    close(pin[0]);
    close(pout[1]);
    if (in) {
        size_t len = strlen(in), off = 0;
        while (off < len) {
            ssize_t w = write(pin[1], in + off, len - off);
            if (w <= 0)
                break;
            off += w;
        }
    }
    close(pin[1]);
    size_t got = 0;
    ssize_t r;
    while ((r = read(pout[0], out + got, sizeof out - 1 - got)) > 0)
        got += r;
    out[got] = 0;
    close(pout[0]);
    int st = -1;
    waitpid(c, &st, 0);
    return st;
}

/* run and compare: exact stdout (NULL = any) and exit status */
static void expect(int g, const char *dir, const char *prog, const char *const *args,
                   const char *in, const char *want, int code)
{
    int st = run(dir, prog, args, in, NULL);
    int ok = st != -1 && WIFEXITED(st) && WEXITSTATUS(st) == code
             && (want == NULL || strcmp(out, want) == 0);
    char what[700];
    snprintf(what, sizeof what, "%s/%s: status %#x, output \"%s\"", dir, prog, st, esc(out));
    if (!ok && want)
        snprintf(what + strlen(what), sizeof what - strlen(what), " (want \"%s\", exit %d)", esc(want), code);
    check(g, ok, what);
    if (!ok) {                       /* once more, to show what it said on stderr */
        merge_err = 1;
        run(dir, prog, args, in, NULL);
        merge_err = 0;
        printf("cgnu:     (again, with stderr: \"%s\")\n", esc(out));
    }
}

#define A(...) ((const char *const[]){ __VA_ARGS__, NULL })

/* the PT_INTERP of an ELF file: 1 + copy, 0 none, -1 unreadable */
static int interp_of(const char *path, char *buf, size_t max)
{
    int fd = open(path, O_RDONLY);
    if (fd < 0)
        return -1;
    Elf64_Ehdr eh;
    int res = -1;
    if (pread(fd, &eh, sizeof eh, 0) == sizeof eh && memcmp(eh.e_ident, ELFMAG, SELFMAG) == 0) {
        res = 0;
        for (int i = 0; i < eh.e_phnum; i++) {
            Elf64_Phdr ph;
            if (pread(fd, &ph, sizeof ph, eh.e_phoff + (off_t)i * eh.e_phentsize) != sizeof ph) {
                res = -1;
                break;
            }
            if (ph.p_type == PT_INTERP && ph.p_filesz < max
                && pread(fd, buf, ph.p_filesz, ph.p_offset) == (ssize_t)ph.p_filesz) {
                buf[ph.p_filesz] = 0;
                res = 1;
            }
        }
    }
    close(fd);
    return res;
}

static void text_tools(int g, const char *d, int full)
{
    expect(g, d, "echo", A("hello", "M12"), NULL, "hello M12\n", 0);
    expect(g, d, "seq", A("-s,", "1", "5"), NULL, "1,2,3,4,5\n", 0);
    expect(g, d, "sort", A("-n"), "10\n9\n100\n", "9\n10\n100\n", 0);
    expect(g, d, "factor", A("360", "97"), NULL, "360: 2 2 2 3 3 5\n97: 97\n", 0);
    expect(g, d, "sha256sum", NULL, "abc",
           "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad  -\n", 0);
    expect(g, d, "cat", NULL, "line 1\nline 2\n", "line 1\nline 2\n", 0);
    expect(g, d, "head", A("-n", "2"), "1\n2\n3\n", "1\n2\n", 0);
    if (!full)
        return;
    expect(g, d, "printf", A("%05d|%s|%x\n", "42", "m12", "255"), NULL, "00042|m12|ff\n", 0);
    expect(g, d, "expr", A("6", "*", "7"), NULL, "42\n", 0);
    expect(g, d, "expr", A("1", "=", "2"), NULL, "0\n", 1);
    expect(g, d, "basename", A("/a/b/c.txt", ".txt"), NULL, "c\n", 0);
    expect(g, d, "dirname", A("/a/b/c"), NULL, "/a/b\n", 0);
    expect(g, d, "uniq", A("-c"), "a\na\nb\n", "      2 a\n      1 b\n", 0);
    expect(g, d, "wc", A("-l"), "x\ny\nz\n", "3\n", 0);
    expect(g, d, "tr", A("a-z", "A-Z"), "m12 gnu\n", "M12 GNU\n", 0);
    expect(g, d, "cut", A("-d:", "-f2"), "a:b:c\n", "b\n", 0);
    expect(g, d, "od", A("-An", "-tx1"), "AB", " 41 42\n", 0);
    expect(g, d, "tail", A("-n", "1"), "1\n2\n3\n", "3\n", 0);
    expect(g, d, "md5sum", NULL, "abc", "900150983cd24fb0d6963f7d28e17f72  -\n", 0);
    expect(g, d, "date", A("-u", "-d", "@86400", "+%F %T"), NULL, "1970-01-02 00:00:00\n", 0);
    expect(g, d, "seq", A("0.5", "0.25", "1"), NULL, "0.50\n0.75\n1.00\n", 0);
    expect(g, d, "sort", A("-t,", "-k2", "-r"), "a,1\nb,3\nc,2\n", "b,3\nc,2\na,1\n", 0);
}

static void process_tools(int g, const char *d, int full)
{
    expect(g, d, "true", NULL, NULL, "", 0);
    expect(g, d, "false", NULL, NULL, "", 1);
    /* yes | head -n 3: yes is killed by SIGPIPE once head has gone */
    int p[2], o[2];
    char path[256];
    if (pipe(p) == 0 && pipe(o) == 0) {
        pid_t y = fork();
        if (y == 0) {
            dup2(p[1], 1);
            close(p[0]); close(p[1]); close(o[0]); close(o[1]);
            snprintf(path, sizeof path, "%s/yes", d);
            execl(path, "yes", (char *)NULL);
            _exit(127);
        }
        pid_t h = fork();
        if (h == 0) {
            dup2(p[0], 0);
            dup2(o[1], 1);
            close(p[0]); close(p[1]); close(o[0]); close(o[1]);
            snprintf(path, sizeof path, "%s/head", d);
            execl(path, "head", "-n", "3", (char *)NULL);
            _exit(127);
        }
        close(p[0]); close(p[1]); close(o[1]);
        size_t got = 0;
        ssize_t r;
        while ((r = read(o[0], out + got, sizeof out - 1 - got)) > 0)
            got += r;
        out[got] = 0;
        close(o[0]);
        int sh = -1, sy = -1;
        waitpid(h, &sh, 0);
        waitpid(y, &sy, 0);
        check(g, strcmp(out, "y\ny\ny\n") == 0 && WIFEXITED(sh) && WEXITSTATUS(sh) == 0, "yes | head -n 3: output");
        check(g, WIFSIGNALED(sy) && WTERMSIG(sy) == SIGPIPE, "yes | head: yes not ended by SIGPIPE");
    }
    if (!full)
        return;
    char *envp[] = { "FOO=bar", "M12=1", NULL };
    int st = run(d, "env", NULL, NULL, envp);
    check(g, WIFEXITED(st) && WEXITSTATUS(st) == 0 && strcmp(out, "FOO=bar\nM12=1\n") == 0, "env: the environment it was given");
    expect(g, d, "env", A("-i", "A=1"), NULL, "A=1\n", 0);
    expect(g, d, "sleep", A("0.2"), NULL, "", 0);
    expect(g, d, "nproc", NULL, NULL, NULL, 0);
    check(g, atoi(out) >= 1, "nproc: at least 1");
    expect(g, d, "uname", A("-r"), NULL, NULL, 0);
    struct utsname u;
    uname(&u);
    char want[80];
    snprintf(want, sizeof want, "%s\n", u.release);
    check(g, strcmp(out, want) == 0, "uname -r: not the kernel's release");
    expect(g, d, "date", A("+%Y"), NULL, NULL, 0);
    check(g, strlen(out) == 5 && atoi(out) >= 2024, "date +%Y: the clock's year");
}

static void file_tools(int g, const char *d, const char *w, int full)
{
    char a[300], dd[300], b[300], t[300];
    snprintf(a, sizeof a, "%s/a.txt", w);
    snprintf(dd, sizeof dd, "%s/d", w);
    snprintf(b, sizeof b, "%s/d/b.txt", w);
    snprintf(t, sizeof t, "%s/t.txt", w);
    expect(g, d, "rm", A("-rf", w), NULL, "", 0);                 /* leftovers of an earlier run */
    expect(g, d, "mkdir", A(w), NULL, "", 0);
    expect(g, d, "mkdir", A(dd), NULL, "", 0);
    expect(g, d, "mkdir", A(dd), NULL, "", 1);                    /* exists */
    int fd = open(a, O_WRONLY | O_CREAT | O_TRUNC, 0644);
    check(g, fd >= 0 && write(fd, "hello\n", 6) == 6 && close(fd) == 0, "write a.txt");
    if (full) {
        expect(g, d, "cp", A(a, dd), NULL, "", 0);                /* into the directory */
        char da[300];
        snprintf(da, sizeof da, "%s/d/a.txt", w);
        expect(g, d, "mv", A(da, b), NULL, "", 0);
        expect(g, d, "stat", A("-c", "%s %F", b), NULL, "6 regular file\n", 0);
        expect(g, d, "tee", A(t), "tee\n", "tee\n", 0);
        expect(g, d, "cat", A(t), NULL, "tee\n", 0);
    } else
        expect(g, d, "cp", A(a, b), NULL, "", 0);
    expect(g, d, "ls", A(dd), NULL, "b.txt\n", 0);
    expect(g, d, "cat", A(b), NULL, "hello\n", 0);
    expect(g, d, "cat", A(dd), NULL, "", 1);                       /* a directory */
    expect(g, d, "rm", A(b), NULL, "", 0);
    expect(g, d, "ls", A(dd), NULL, "", 0);
    if (full)
        expect(g, d, "rmdir", A(dd), NULL, "", 0);
    expect(g, d, "rm", A("-r", w), NULL, "", 0);                   /* fts: openat + unlinkat(dirfd) */
    check(g, access(w, F_OK) != 0 && errno == ENOENT, "rm -r left the directory");
}

int main(int argc, char **argv)
{
    setvbuf(stdout, NULL, _IOLBF, 0);
    struct utsname u;
    on_m12 = uname(&u) == 0 && strstr(u.release, "m12") != NULL;
    const char *dyn = "/usr/bin", *sta = "/usr/static", *work = "/gnuw";
    if (argc == 4) {
        dyn = argv[1];
        sta = argv[2];
        work = argv[3];
    }
    char ip[128];

    /* 1 */
    check(1, __m12__ == 1, "__m12__");
    if (argc != 4) {          /* the M12 layout: what started what */
        check(1, interp_of(argv[0], ip, sizeof ip) == 1 && strcmp(ip, M12_INTERP) == 0, "this program's PT_INTERP");
        check(1, getauxval(AT_BASE) != 0, "AT_BASE: no interpreter ran");
        char p[256];
        snprintf(p, sizeof p, "%s/ls", dyn);
        check(1, interp_of(p, ip, sizeof ip) == 1 && strcmp(ip, M12_INTERP) == 0, "dynamic ls: PT_INTERP");
        snprintf(p, sizeof p, "%s/ls", sta);
        check(1, interp_of(p, ip, sizeof ip) == 0, "static ls: has a PT_INTERP");
    }
    double t0 = now_s();
    if (strcmp(dyn, "-") != 0) {
        text_tools(2, dyn, 1);
        process_tools(3, dyn, 1);
        file_tools(4, dyn, work, 1);
        printf("cgnu: dynamic set: %.1f s\n", now_s() - t0);
    }
    if (strcmp(sta, "-") != 0) {
        t0 = now_s();
        text_tools(5, sta, 0);
        process_tools(6, sta, 0);
        file_tools(7, sta, work, 0);
        printf("cgnu: static set: %.1f s\n", now_s() - t0);
    }

    unsigned long long want = 0;
    want |= 1ULL << 1;
    if (strcmp(dyn, "-") != 0)
        want |= (1ULL << 2) | (1ULL << 3) | (1ULL << 4);
    if (strcmp(sta, "-") != 0)
        want |= (1ULL << 5) | (1ULL << 6) | (1ULL << 7);
    if (groups_seen != want) {
        printf("cgnu: groups run %llx, expected %llx\n", groups_seen, want);
        return 99;
    }
    if (missing) {
        printf("cgnu: %d required program(s) missing - the coreutils install is incomplete\n", missing);
        return 98;
    }
    if (fails) {
        printf("cgnu: %d of %d checks failed (groups %llx)\n", fails, checks, groups_failed);
        for (int g = 1; g < 8; g++)
            if (groups_failed & (1ULL << g))
                return g;
    }
    printf("cgnu: all groups passed - %d checks (dynamic + static coreutils)\n", checks);
    return 0;
}
