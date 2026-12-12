/* CCC.ELF - the native toolchain on M12: GCC 15.1.0 and binutils 2.44 built
 * for x86_64-pc-linux-m12 and running ON M12 compile, assemble and link C
 * programs, which then run. Run by `test cc`.
 *   1  the toolchain is there: gcc -dumpmachine / -dumpversion, as and ld
 *      answer --version
 *   2  the stages one by one: -E (with __m12__), -S, -c, an ELF relocatable
 *   3  a static program: gcc -static, no PT_INTERP, runs
 *   4  a dynamic program: PT_INTERP = M12's ld.so, runs
 *   5  a larger program: three files compiled separately and linked with
 *      libm (structs, recursion, qsort, malloc, stdio, doubles, a static
 *      and a dynamic build) - output compared with the expected text
 *   6  a compile error is reported (exit status 1, a diagnostic on stderr)
 * The sources are written to the work directory (default /VAR/TMP/cc) by
 * this program. Usage: ccc [bin-dir work-dir]; with no arguments
 * /usr/bin and /VAR/TMP/cc. Exit 0 = every group ran and passed. */
#define _GNU_SOURCE
#include <elf.h>
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

#ifndef __m12__
#error "build with the M12 toolchain: x86_64-pc-linux-m12-gcc"
#endif

#define M12_INTERP "/lib64/ld-m12-x86-64.so.1"
#define GROUPS 6
#define TIMEOUT_S 900                   /* per command */

static int checks, fails;
static unsigned groups_seen, groups_failed;
static char out[65536];
static const char *bindir = "/usr/bin", *work = "/VAR/TMP/cc";
static char *env[] = { "PATH=/usr/bin:/bin", "TMPDIR=/VAR/TMP", NULL };

static double now_s(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return ts.tv_sec + ts.tv_nsec / 1e9;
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
        groups_failed |= 1u << g;
        printf("ccc: [%d] %s\n", g, what);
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
        if (chdir(work) != 0) {
            printf("chdir %s: %s\n", work, strerror(errno));
            fflush(stdout);
            _exit(126);
        }
        execve(path, argv, env);
        printf("execve %s: %s\n", path, strerror(errno));
        fflush(stdout);
        _exit(127);
    }
    close(p[1]);
    /* a watchdog: a command that hangs is killed after TIMEOUT_S seconds,
     * which closes its end of the pipe and ends the read below */
    pid_t w = fork();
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
        printf("ccc: %s killed after %d s (hung)\n", path, TIMEOUT_S);
    return st;
}

static int ok_exit(int st, int code) { return st != -1 && WIFEXITED(st) && WEXITSTATUS(st) == code; }

/* run, then require exit status `code` and (want != NULL) the exact output */
static int expect(int g, const char *path, const char *const *args, const char *want, int code)
{
    double t0 = now_s();
    printf("ccc: %s %s ...\n", path, args && args[0] ? args[0] : "");
    int st = run(path, args);
    int ok = ok_exit(st, code) && (want == NULL || strcmp(out, want) == 0);
    char what[1400];
    snprintf(what, sizeof what, "%s: status %#x, output \"%s\"", path, st, esc(out));
    if (!ok && want)
        snprintf(what + strlen(what), sizeof what - strlen(what), " (want \"%s\", exit %d)", esc(want), code);
    check(g, ok, what);
    printf("ccc:   %-44s %.1f s\n", path, now_s() - t0);
    return ok;
}

#define A(...) ((const char *const[]){ __VA_ARGS__, NULL })

static char gcc[256], as_[256], ld[256];

static int write_file(const char *name, const char *text)
{
    char path[512];
    snprintf(path, sizeof path, "%s/%s", work, name);
    int fd = open(path, O_WRONLY | O_CREAT | O_TRUNC, 0644);
    if (fd < 0)
        return -1;
    size_t len = strlen(text);
    int ok = write(fd, text, len) == (ssize_t)len;
    close(fd);
    return ok ? 0 : -1;
}

static int read_head(const char *name, void *buf, size_t n)
{
    char path[512];
    snprintf(path, sizeof path, "%s/%s", work, name);
    int fd = open(path, O_RDONLY);
    if (fd < 0)
        return -1;
    int r = read(fd, buf, n);
    close(fd);
    return r;
}

/* the PT_INTERP of work/name: 1 + copy, 0 none, -1 unreadable */
static int interp_of(const char *name, char *buf, size_t max)
{
    char path[512];
    snprintf(path, sizeof path, "%s/%s", work, name);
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

static const char hello_c[] =
    "#include <stdio.h>\n"
    "int main(int argc, char **argv)\n"
    "{\n"
    "#ifdef __m12__\n"
    "    printf(\"hello from gcc on M12, argc=%d\\n\", argc);\n"
    "#endif\n"
    "    return 0;\n"
    "}\n";
static const char hello_out[] = "hello from gcc on M12, argc=1\n";

/* group 5: a program of three files */
static const char shapes_h[] =
    "#ifndef SHAPES_H\n#define SHAPES_H\n"
    "struct shape { const char *name; double w, h; int sides; };\n"
    "double shape_area(const struct shape *s);\n"
    "int shape_cmp(const void *a, const void *b);\n"
    "long fib(int n);\n"
    "unsigned checksum(const char *s);\n"
    "#endif\n";
static const char shapes_c[] =
    "#include <math.h>\n#include <string.h>\n#include \"shapes.h\"\n"
    "double shape_area(const struct shape *s)\n"
    "{\n"
    "    if (s->sides == 0) return M_PI * s->w * s->w;          /* circle, w = radius */\n"
    "    if (s->sides == 3) return 0.5 * s->w * s->h;\n"
    "    if (s->sides == 6) return 1.5 * sqrt(3.0) * s->w * s->w;\n"
    "    return s->w * s->h;\n"
    "}\n"
    "int shape_cmp(const void *a, const void *b)\n"
    "{\n"
    "    double x = shape_area(a), y = shape_area(b);\n"
    "    return x < y ? -1 : x > y ? 1 : strcmp(((const struct shape *)a)->name, ((const struct shape *)b)->name);\n"
    "}\n";
static const char util_c[] =
    "#include \"shapes.h\"\n"
    "long fib(int n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); }\n"
    "unsigned checksum(const char *s)\n"
    "{\n"
    "    unsigned h = 2166136261u;\n"
    "    while (*s) { h ^= (unsigned char)*s++; h *= 16777619u; }\n"
    "    return h;\n"
    "}\n";
static const char main_c[] =
    "#include <stdio.h>\n#include <stdlib.h>\n#include <string.h>\n#include \"shapes.h\"\n"
    "int main(void)\n"
    "{\n"
    "    struct shape s[] = {\n"
    "        { \"square\", 3, 3, 4 }, { \"circle\", 2, 0, 0 }, { \"triangle\", 4, 5, 3 },\n"
    "        { \"hexagon\", 2, 0, 6 }, { \"strip\", 9, 0.5, 4 },\n"
    "    };\n"
    "    int n = sizeof s / sizeof s[0];\n"
    "    qsort(s, n, sizeof s[0], shape_cmp);\n"
    "    char *text = malloc(4096);\n"
    "    size_t len = 0;\n"
    "    for (int i = 0; i < n; i++)\n"
    "        len += snprintf(text + len, 4096 - len, \"%s=%.3f \", s[i].name, shape_area(&s[i]));\n"
    "    printf(\"%s\\n\", text);\n"
    "    printf(\"fib(25)=%ld\\n\", fib(25));\n"
    "    int primes = 0;\n"
    "    char *sieve = calloc(100001, 1);\n"
    "    for (int i = 2; i <= 100000; i++)\n"
    "        if (!sieve[i]) { primes++; for (long j = (long)i * i; j <= 100000; j += i) sieve[j] = 1; }\n"
    "    printf(\"primes<=100000: %d\\n\", primes);\n"
    "    printf(\"checksum=%08x\\n\", checksum(text));\n"
    "    free(sieve);\n"
    "    free(text);\n"
    "    return 0;\n"
    "}\n";
static const char main_out[] =
    "strip=4.500 square=9.000 triangle=10.000 hexagon=10.392 circle=12.566 \n"
    "fib(25)=75025\n"
    "primes<=100000: 9592\n";
static const char bad_c[] = "int main(void) { return undeclared_name; }\n";

int main(int argc, char **argv)
{
    if (argc == 3) {
        bindir = argv[1];
        work = argv[2];
    }
    snprintf(gcc, sizeof gcc, "%s/gcc", bindir);
    snprintf(as_, sizeof as_, "%s/as", bindir);
    snprintf(ld, sizeof ld, "%s/ld", bindir);
    setvbuf(stdout, NULL, _IOLBF, 0);          /* progress shows as it happens */
    mkdir(work, 0755);
    /* the work directory survives reboots: no output of an earlier run may
     * make a failed step look successful */
    static const char *const outputs[] = { "hello.s", "hello.o", "hello-static", "hello-dyn", "shapes.o",
                                           "util.o", "main.o", "shapes-dyn", "shapes-static", "bad.o" };
    for (size_t i = 0; i < sizeof outputs / sizeof outputs[0]; i++) {
        char p[512];
        snprintf(p, sizeof p, "%s/%s", work, outputs[i]);
        unlink(p);
    }
    double t0 = now_s();

    /* 1 - the toolchain answers */
    expect(1, gcc, A("-dumpmachine"), "x86_64-pc-linux-m12\n", 0);
    expect(1, gcc, A("-dumpversion"), "15.1.0\n", 0);
    expect(1, as_, A("--version"), NULL, 0);
    check(1, strncmp(out, "GNU assembler (GNU Binutils) 2.44", 33) == 0, "as --version");
    expect(1, ld, A("--version"), NULL, 0);
    check(1, strncmp(out, "GNU ld (GNU Binutils) 2.44", 26) == 0, "ld --version");

    /* 2 - preprocess, compile, assemble */
    check(2, write_file("hello.c", hello_c) == 0, "write hello.c");
    expect(2, gcc, A("-E", "-P", "-dM", "hello.c"), NULL, 0);
    check(2, strstr(out, "#define __m12__ 1") != NULL, "gcc -E -dM: __m12__ is predefined");
    expect(2, gcc, A("-S", "-O2", "hello.c", "-o", "hello.s"), "", 0);
    char head[64];
    int r = read_head("hello.s", head, sizeof head - 1);
    check(2, r > 0, "hello.s was written");
    expect(2, gcc, A("-c", "-O2", "hello.c", "-o", "hello.o"), "", 0);
    Elf64_Ehdr eh;
    check(2, read_head("hello.o", &eh, sizeof eh) == sizeof eh && memcmp(eh.e_ident, ELFMAG, SELFMAG) == 0
                 && eh.e_type == ET_REL && eh.e_machine == EM_X86_64, "hello.o is an x86-64 ELF relocatable");

    /* 3 - static */
    char ip[256];
    char hs[512], hd[512];
    snprintf(hs, sizeof hs, "%s/hello-static", work);
    snprintf(hd, sizeof hd, "%s/hello-dyn", work);
    if (expect(3, gcc, A("-static", "-O2", "hello.c", "-o", "hello-static"), "", 0)) {
        check(3, interp_of("hello-static", ip, sizeof ip) == 0, "the static program has no PT_INTERP");
        expect(3, hs, NULL, hello_out, 0);
    }

    /* 4 - dynamic (the default: PIE + M12's ld.so) */
    if (expect(4, gcc, A("-O2", "hello.o", "-o", "hello-dyn"), "", 0)) {
        check(4, interp_of("hello-dyn", ip, sizeof ip) == 1 && strcmp(ip, M12_INTERP) == 0,
              "the dynamic program's PT_INTERP is " M12_INTERP);
        expect(4, hd, NULL, hello_out, 0);
    }

    /* 5 - a program of three files, compiled separately, linked with libm */
    check(5, write_file("shapes.h", shapes_h) == 0 && write_file("shapes.c", shapes_c) == 0
                 && write_file("util.c", util_c) == 0 && write_file("main.c", main_c) == 0,
          "write the sources");
    int built = 1;
    built &= expect(5, gcc, A("-c", "-O2", "-Wall", "shapes.c"), "", 0);
    built &= expect(5, gcc, A("-c", "-O2", "-Wall", "util.c"), "", 0);
    built &= expect(5, gcc, A("-c", "-O2", "-Wall", "main.c"), "", 0);
    if (built) {
        char prog[512];
        if (expect(5, gcc, A("main.o", "shapes.o", "util.o", "-lm", "-o", "shapes-dyn"), "", 0)) {
            snprintf(prog, sizeof prog, "%s/shapes-dyn", work);
            if (expect(5, prog, NULL, NULL, 0)) {
                check(5, strncmp(out, main_out, strlen(main_out)) == 0, "shapes-dyn output");
                check(5, strstr(out, "checksum=") != NULL, "shapes-dyn checksum line");
            }
        }
        char dyn_out[4096];
        snprintf(dyn_out, sizeof dyn_out, "%s", out);
        if (expect(5, gcc, A("-static", "main.o", "shapes.o", "util.o", "-lm", "-o", "shapes-static"), "", 0)) {
            snprintf(prog, sizeof prog, "%s/shapes-static", work);
            expect(5, prog, NULL, dyn_out, 0);
        }
    }

    /* 6 - a compile error is an error */
    check(6, write_file("bad.c", bad_c) == 0, "write bad.c");
    expect(6, gcc, A("-c", "bad.c", "-o", "bad.o"), NULL, 1);
    check(6, strstr(out, "undeclared_name") != NULL && strstr(out, "error") != NULL,
          "gcc reports the error on stderr");

    for (int g = 1; g <= GROUPS; g++)
        if (!(groups_seen & (1u << g)))
            printf("ccc: group %d did not run\n", g);
    printf("ccc: %d checks, %d failed, %.0f s\n", checks, fails, now_s() - t0);
    return fails == 0 && groups_seen == ((1u << (GROUPS + 1)) - 2) ? 0 : 1;
}
