/* CSTRESS.ELF - independent LAL/glibc checks beyond helloc's happy paths
 * (docs/EN/Toolchain.md). Run by `test cstress`. Exit 0 = every check passed,
 * otherwise the number of the first that failed (its line is printed).
 *   1  invalid inputs: NULL / unmapped / kernel / non-canonical pointers,
 *      bad lengths and flags - every one an error, nothing changed
 *   2  memory boundaries: the last byte of a mapping, the next page, a
 *      gap, the edges of the brk heap
 *   3  churn: thousands of malloc/free, mmap/munmap, mprotect - contents
 *      kept, no frame lost
 *   4  fork with pending and masked signals (POSIX: the child keeps the
 *      mask and the handlers, not the pending set), and signals into a
 *      stream of forked children
 *   5  half-done syscalls: write / read on a buffer that runs into a
 *      PROT_NONE page - a short count with the file offset matching it, or
 *      EFAULT with nothing done; never both, never silently more
 *   6  glibc paths a real program uses: stdio files, qsort / bsearch,
 *      strtod / printf of doubles, setjmp / longjmp, setenv / getenv,
 *      strftime(gmtime), realloc / calloc, atexit (in a child)
 *   7  (M12) the process at its limit of mappings (1024): MAP_FIXED over the
 *      middle of a mapping, which needs two rows more, with one free -
 *      ENOMEM with the old mapping and its bytes whole; one that needs no
 *      row more still works on a full table */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <setjmp.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/random.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

/* Every CHECK marks its group as run; main verifies all CSTRESS_GROUPS ran. */
#define CSTRESS_GROUPS 7
static unsigned long long groups_seen;
#define CHECK(n, cond) do { groups_seen |= 1ULL << (n); if (!(cond)) { printf("cstress: check %d failed: %s (errno %d)\n", (n), #cond, errno); return (n); } } while (0)

enum { PG = 4096 };

#define M12_SYS_MEMFREE 13
static long m12_native(long nr, long a, long b, long c)
{
    long r;
    __asm__ volatile("int $0x80" : "=a"(r) : "a"(nr), "c"(a), "d"(b), "b"(c) : "memory");
    return (int)r;
}

static long sc_err(long r) { return r < 0 ? -1 : r; }   /* syscall(): -1 + errno */

/* a raw syscall with every register as given (rax = -errno on failure) */
static long raw6(long nr, long a1, long a2, long a3, long a4, long a5, long a6)
{
    long r;
    register long r10 __asm__("r10") = a4;
    register long r8 __asm__("r8") = a5;
    register long r9 __asm__("r9") = a6;
    __asm__ volatile("syscall" : "=a"(r) : "a"(nr), "D"(a1), "S"(a2), "d"(a3), "r"(r10), "r"(r8), "r"(r9)
                     : "rcx", "r11", "memory");
    return r;
}

static unsigned rng = 12345;
static unsigned next(void) { rng = rng * 1103515245u + 12345u; return rng >> 8; }

static volatile int usr1, usr2;
static void on_usr1(int s) { (void)s; usr1++; }
static void on_usr2(int s) { (void)s; usr2++; }

static int cmp_int(const void *a, const void *b)
{
    int x = *(const int *)a, y = *(const int *)b;
    return (x > y) - (x < y);
}

static jmp_buf jb;
static void jump_back(int depth) { if (depth == 0) longjmp(jb, 42); jump_back(depth - 1); }

static void at_exit_msg(void) { static const char m[] = "atexit ran\n"; write(1, m, sizeof m - 1); }

static int invalid_inputs(void)
{
    char *kern = (char *)0xffffffff80000000UL, *noncanon = (char *)0x0000800000000000UL;
    char *high = (char *)0x00007ffffffff000UL;
    char *bad[] = { NULL, (char *)16, high, kern, noncanon };
    for (unsigned i = 0; i < sizeof bad / sizeof bad[0]; i++) {
        errno = 0;
        CHECK(1, write(1, bad[i], 4) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, read(0, bad[i], 4) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_clock_gettime, CLOCK_MONOTONIC, bad[i])) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_open, bad[i], O_RDONLY)) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_getrandom, bad[i], 8, 0)) == -1 && errno == EFAULT);
        errno = 0;                                 /* act NULL is a query, not a fault */
        CHECK(1, bad[i] == NULL || (sc_err(syscall(SYS_rt_sigaction, SIGUSR1, bad[i], NULL, 8)) == -1 && errno == EFAULT));
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_nanosleep, bad[i], NULL)) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_pipe, bad[i])) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_uname, bad[i])) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_fstat, 1, bad[i])) == -1 && errno == EFAULT);
        /* every other pointer-taking call this personality serves; where
         * NULL means "none" on Linux (time, gettimeofday, clock_getres,
         * prlimit64's old, sigprocmask's set) only the non-NULL ones */
        struct stat sb;
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_stat, bad[i], &sb)) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_lstat, bad[i], &sb)) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_stat, "/BIN/ECHO.ELF", bad[i])) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_newfstatat, AT_FDCWD, bad[i], &sb, 0)) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_access, bad[i], 0)) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_getcwd, bad[i], 64)) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_execve, bad[i], NULL, NULL)) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_rt_sigpending, bad[i], 8)) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_arch_prctl, 0x1003, bad[i])) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(1, sc_err(syscall(SYS_writev, 1, bad[i], 1)) == -1 && errno == EFAULT);
        if (bad[i] != NULL) {
            errno = 0;
            CHECK(1, sc_err(syscall(SYS_rt_sigprocmask, SIG_BLOCK, bad[i], NULL, 8)) == -1 && errno == EFAULT);
            errno = 0;
            CHECK(1, sc_err(syscall(SYS_rt_sigprocmask, SIG_BLOCK, NULL, bad[i], 8)) == -1 && errno == EFAULT);
            errno = 0;
            CHECK(1, sc_err(syscall(SYS_clock_getres, CLOCK_MONOTONIC, bad[i])) == -1 && errno == EFAULT);
            errno = 0;
            CHECK(1, sc_err(syscall(SYS_gettimeofday, bad[i], NULL)) == -1 && errno == EFAULT);
            errno = 0;
            CHECK(1, sc_err(syscall(SYS_time, bad[i])) == -1 && errno == EFAULT);
            errno = 0;
            CHECK(1, sc_err(syscall(SYS_prlimit64, 0, 3, NULL, bad[i])) == -1 && errno == EFAULT);
            errno = 0;
            CHECK(1, sc_err(syscall(SYS_rt_sigaction, SIGUSR1, NULL, bad[i], 8)) == -1 && errno == EFAULT);
            errno = 0;
            CHECK(1, sc_err(syscall(SYS_wait4, -1, bad[i], WNOHANG, NULL)) == -1 && (errno == EFAULT || errno == ECHILD));
        }
    }
    /* int-typed arguments are the low 32 bits of their register (Linux):
     * garbage in the upper half must change nothing */
    const long hi = 0x5a5a5a5a00000000L;
    errno = 0;
    CHECK(1, raw6(SYS_wait4, hi | 0xffffffffL, 0, hi | WNOHANG, 0, 0, 0) == -ECHILD);   /* pid -1 */
    void *g = (void *)raw6(SYS_mmap, 0, PG, hi | PROT_READ | PROT_WRITE, hi | MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    /* a user address (on M12 above 128 GB since step 4.10 of the 64-bit plan) */
    if ((long)g <= 0 || (long)g >= 0x800000000000L || ((long)g & (PG - 1)) != 0)
        printf("cstress: mmap with upper-half garbage returned %ld\n", (long)g);
    CHECK(1, (long)g > 0 && (long)g < 0x800000000000L && ((long)g & (PG - 1)) == 0);
    ((char *)g)[0] = 1;
    CHECK(1, raw6(SYS_mprotect, (long)g, PG, hi | PROT_READ, 0, 0, 0) == 0 && raw6(SYS_munmap, (long)g, PG, 0, 0, 0, 0) == 0);
    CHECK(1, raw6(SYS_close, hi | 12345, 0, 0, 0, 0, 0) == -EBADF);
    CHECK(1, raw6(SYS_kill, hi | (unsigned)getpid(), hi | 0, 0, 0, 0, 0) == 0);   /* signal 0: exists */
    struct timespec ts = { 0, 1000000000L };
    errno = 0;
    CHECK(1, nanosleep(&ts, NULL) == -1 && errno == EINVAL);
    ts.tv_sec = -1; ts.tv_nsec = 0;
    errno = 0;
    CHECK(1, nanosleep(&ts, NULL) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(1, write(-1, "x", 1) == -1 && errno == EBADF);
    errno = 0;
    CHECK(1, close(12345) == -1 && errno == EBADF);
    errno = 0;
    CHECK(1, sc_err(syscall(SYS_dup2, 1, -5)) == -1 && errno == EBADF);
    errno = 0;
    CHECK(1, mmap(NULL, (size_t)1 << 40, PROT_READ, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0) == MAP_FAILED && errno == ENOMEM);
    errno = 0;
    CHECK(1, sc_err(syscall(SYS_lseek, 1, 0, 99)) == -1);
    errno = 0;
    CHECK(1, sc_err(syscall(SYS_wait4, -1, NULL, 0x40000000, NULL)) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(1, sc_err(syscall(SYS_kill, getpid(), 99)) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(1, sc_err(syscall(SYS_arch_prctl, 0x9999, 0)) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(1, sc_err(syscall(SYS_fcntl, 1, 9999, 0)) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(1, sc_err(syscall(SYS_rt_sigprocmask, SIG_BLOCK, NULL, NULL, 16)) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(1, sc_err(syscall(9999)) == -1 && errno == ENOSYS);
    /* wait4 with a status pointer it cannot write: EFAULT (the child is reaped) */
    pid_t c = fork();
    if (c == 0)
        _exit(0);
    errno = 0;
    CHECK(1, sc_err(syscall(SYS_wait4, c, (int *)16, 0, NULL)) == -1 && errno == EFAULT);
    errno = 0;
    CHECK(1, waitpid(c, NULL, WNOHANG) == -1 && errno == ECHILD);
    return 0;
}

static int boundaries(void)
{
    char *m = mmap(NULL, 3 * PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(2, m != MAP_FAILED);
    CHECK(2, munmap(m + PG, PG) == 0);            /* a hole in the middle */
    m[PG - 1] = 1;                                 /* last byte before the hole */
    m[2 * PG] = 2;                                 /* first byte after it */
    CHECK(2, m[PG - 1] == 1 && m[2 * PG] == 2);
    errno = 0;
    CHECK(2, write(1, m + PG - 2, 4) == -1 && errno == EFAULT);   /* runs into the hole */
    errno = 0;
    CHECK(2, mprotect(m, 3 * PG, PROT_READ) == -1 && errno == ENOMEM);   /* covers the hole */
    m[0] = 3;                                      /* ... and changed nothing */
    errno = 0;
    CHECK(2, getrandom(m + PG, 4, 0) == -1 && errno == EFAULT);
    CHECK(2, munmap(m, 3 * PG) == 0);
    /* the brk heap: the break is a hard edge */
    char *b0 = sbrk(0);
    CHECK(2, b0 != (char *)-1 && sbrk(PG) == b0);
    b0[PG - 1] = 7;
    CHECK(2, b0[PG - 1] == 7 && sbrk(-PG) == b0 + PG && sbrk(0) == b0);
    CHECK(2, (char *)syscall(SYS_brk, 0x1000) == b0);   /* below the start: unchanged */
    return 0;
}

// one round: the same allocation pattern for the same seed
static int churn_round(unsigned seed)
{
    rng = seed;
    enum { SLOTS = 256 };
    static char *ptrs[SLOTS];
    static size_t sizes[SLOTS];
    for (int i = 0; i < 6000; i++) {
        int s = next() % SLOTS;
        if (ptrs[s]) {
            for (size_t k = 0; k < sizes[s]; k += 97)
                CHECK(3, ptrs[s][k] == (char)(s + k));
            free(ptrs[s]);
            ptrs[s] = NULL;
        } else {
            sizes[s] = 1 + next() % (i % 50 == 0 ? 200000 : 2000);
            ptrs[s] = malloc(sizes[s]);
            CHECK(3, ptrs[s] != NULL);
            for (size_t k = 0; k < sizes[s]; k += 97)
                ptrs[s][k] = (char)(s + k);
        }
    }
    for (int s = 0; s < SLOTS; s++) {
        free(ptrs[s]);
        ptrs[s] = NULL;
    }
    for (int i = 0; i < 2000; i++) {
        size_t n = (1 + next() % 16) * PG;
        char *m = mmap(NULL, n, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
        CHECK(3, m != MAP_FAILED);
        m[0] = 1;
        m[n - 1] = 2;
        if (i % 3 == 0)
            CHECK(3, mprotect(m, n, PROT_READ) == 0 && mprotect(m, n / 2 & ~(size_t)(PG - 1), PROT_READ | PROT_WRITE) == 0);
        CHECK(3, m[0] == 1 && m[n - 1] == 2);
        CHECK(3, munmap(m, n) == 0);
    }
    return 0;
}

/* A leak shows as frames lost per round: the first round (warm-up) grows
 * what is kept on purpose - glibc's heap high-water mark, the page tables
 * of the mmap window - so the SAME round again must cost (almost) nothing. */
static int churn(void)
{
    int r = churn_round(777);
    if (r != 0)
        return r;
    long f0 = m12_native(M12_SYS_MEMFREE, 0, 0, 0);
    r = churn_round(777);
    if (r != 0)
        return r;
    long f1 = m12_native(M12_SYS_MEMFREE, 0, 0, 0);
    printf("churn: 2 x (6000 malloc/free, 2000 mmap/mprotect/munmap); second round frames %ld -> %ld\n", f0, f1);
    CHECK(3, f0 - f1 <= 4);          /* nothing lost per round */
    return 0;
}

static int fork_signals(void)
{
    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_usr1;
    CHECK(4, sigaction(SIGUSR1, &sa, NULL) == 0);
    sigset_t blk, pend, cur;
    sigemptyset(&blk);
    sigaddset(&blk, SIGUSR1);
    CHECK(4, sigprocmask(SIG_BLOCK, &blk, NULL) == 0);
    usr1 = 0;
    raise(SIGUSR1);
    CHECK(4, usr1 == 0 && sigpending(&pend) == 0 && sigismember(&pend, SIGUSR1) == 1);
    pid_t c = fork();
    if (c == 0) {
        /* the child: same mask, same handler, but nothing pending */
        if (sigpending(&pend) != 0 || sigismember(&pend, SIGUSR1) != 0)
            _exit(1);
        if (sigprocmask(SIG_BLOCK, NULL, &cur) != 0 || sigismember(&cur, SIGUSR1) != 1)
            _exit(2);
        sigprocmask(SIG_UNBLOCK, &blk, NULL);
        if (usr1 != 0)
            _exit(3);
        raise(SIGUSR1);                            /* the inherited handler runs */
        _exit(usr1 == 1 ? 0 : 4);
    }
    int st;
    CHECK(4, waitpid(c, &st, 0) == c && WIFEXITED(st));
    if (WEXITSTATUS(st) != 0)
        printf("cstress: fork child said %d\n", WEXITSTATUS(st));
    CHECK(4, WEXITSTATUS(st) == 0);
    CHECK(4, sigprocmask(SIG_UNBLOCK, &blk, NULL) == 0 && usr1 == 1);   /* the parent's pending one */

    /* a stream of children, each sent a caught signal while it waits */
    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_usr2;
    CHECK(4, sigaction(SIGUSR2, &sa, NULL) == 0);
    int ok = 0;
    for (int i = 0; i < 100; i++) {
        usr2 = 0;
        c = fork();
        if (c == 0) {
            struct timespec t = { 5, 0 };
            int r = nanosleep(&t, NULL);           /* until the signal comes */
            int e = errno;                          /* 1 slept it all, 2 another error, 3 EINTR without the handler */
            /* usr2 may be 2: the parent kills until it sees the exit, and on
             * SMP one kill can land before the sleep began (its handler runs
             * then) and the next one ends the sleep */
            _exit(r == -1 && e == EINTR && usr2 >= 1 ? 0 : r == 0 ? 1 : e != EINTR ? 2 : 3);
        }
        struct timespec d = { 0, 2000000 };
        int tries = 0, kr = 0, ke = 0, firstOk = -1, w = 0;
        do {                                        /* until it sleeps: retry the kill */
            nanosleep(&d, NULL);
            errno = 0;
            kr = kill(c, SIGUSR2);
            ke = errno;
            if (kr == 0 && firstOk < 0)
                firstOk = tries;
            tries++;
        } while ((w = waitpid(c, &st, WNOHANG)) == 0 && tries < 50);
        if (tries >= 50 && w == 0)
            w = waitpid(c, &st, 0);
        if (WIFEXITED(st) && WEXITSTATUS(st) == 0)
            ok++;
        else if (i - ok < 4)                        /* the first few failures: what happened */
            printf("cstress: stream child %d (pid %d): tries %d, first kill ok at %d, last kill %d errno %d, waitpid %d, status %s %d\n",
                   i, c, tries, firstOk, kr, ke, w, WIFEXITED(st) ? "exit" : "signal",
                   WIFEXITED(st) ? WEXITSTATUS(st) : WTERMSIG(st));
    }
    printf("fork+signal stream: %d of 100 children woke by their signal\n", ok);
    CHECK(4, ok == 100);
    return 0;
}

static int half_done(void)
{
    /* a buffer whose second page is PROT_NONE */
    char *m = mmap(NULL, 2 * PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(5, m != MAP_FAILED);
    memset(m, 'w', PG);
    CHECK(5, mprotect(m + PG, PG, PROT_NONE) == 0);
    int fd = open("/TMP/CSTRESS.TMP", O_RDWR | O_CREAT | O_TRUNC, 0644);
    CHECK(5, fd >= 0);
    errno = 0;
    ssize_t w = write(fd, m + PG - 100, 200);        /* 100 readable, then PROT_NONE */
    off_t pos = lseek(fd, 0, SEEK_CUR);
    printf("half-done write: %zd (errno %d), offset %lld\n", w, errno, (long long)pos);
    CHECK(5, (w == -1 && errno == EFAULT && pos == 0) || (w > 0 && w <= 100 && pos == w));
    /* read back into the same straddling buffer */
    /* (/TMP is RamFS: 256 bytes per file - a longer write is short) */
    CHECK(5, lseek(fd, 0, SEEK_SET) == 0 && write(fd, m, 250) == 250 && lseek(fd, 0, SEEK_SET) == 0);
    errno = 0;
    ssize_t r = read(fd, m + PG - 100, 200);
    pos = lseek(fd, 0, SEEK_CUR);
    printf("half-done read: %zd (errno %d), offset %lld\n", r, errno, (long long)pos);
    CHECK(5, (r == -1 && errno == EFAULT && pos == 0) || (r > 0 && r <= 100 && pos == r));
    /* a full file: a short count, then EFBIG - never 0 (a loop would spin) */
    CHECK(5, lseek(fd, 0, SEEK_SET) == 0);
    ssize_t big = write(fd, m, 300);
    errno = 0;
    ssize_t more = write(fd, m, 10);
    printf("full file: write 300 -> %zd, then %zd (errno %d)\n", big, more, errno);
    CHECK(5, big == 256 && more == -1 && errno == EFBIG);
    close(fd);
    unlink("/TMP/CSTRESS.TMP");                    /* /TMP (RamFS) holds 8 files: leave none */
    CHECK(5, mprotect(m + PG, PG, PROT_READ | PROT_WRITE) == 0 && munmap(m, 2 * PG) == 0);
    /* mmap that cannot fit: ENOMEM and no half-made mapping left behind -
     * 2 GB with MAP_32BIT (0x40: the low window, ~256 MB on M12; Linux's
     * first 2 GB hold the program too) - without it the mapping fits on M12
     * since step 4.10 of the 64-bit plan (a 64 GB window above 128 GB) */
    errno = 0;
    CHECK(5, mmap(NULL, 0x7ff00000, PROT_READ, MAP_PRIVATE | MAP_ANONYMOUS | 0x40, -1, 0) == MAP_FAILED && errno == ENOMEM);
    char *after = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(5, after != MAP_FAILED && munmap(after, PG) == 0);
    return 0;
}

static int real_program(void)
{
    /* stdio on a file */
    FILE *f = fopen("/TMP/CSTRESS.TXT", "w");
    CHECK(6, f != NULL);
    for (int i = 0; i < 10; i++)              /* /TMP (RamFS) holds 256 bytes a file */
        fprintf(f, "line %d %.3f %s\n", i, i / 7.0, i % 2 ? "odd" : "even");
    CHECK(6, fclose(f) == 0);
    f = fopen("/TMP/CSTRESS.TXT", "r");
    CHECK(6, f != NULL);
    char buf[128], word[16];
    int n = 0, idx;
    double d;
    while (fgets(buf, sizeof buf, f)) {
        CHECK(6, sscanf(buf, "line %d %lf %15s", &idx, &d, word) == 3);
        CHECK(6, idx == n && (int)(d * 7.0 + 0.5) == n && strcmp(word, n % 2 ? "odd" : "even") == 0);
        n++;
    }
    CHECK(6, n == 10 && feof(f) && fclose(f) == 0);
    unlink("/TMP/CSTRESS.TXT");
    /* qsort / bsearch */
    enum { N = 20000 };
    int *a = malloc(N * sizeof *a);
    CHECK(6, a != NULL);
    for (int i = 0; i < N; i++)
        a[i] = (int)(next() % 1000000);
    qsort(a, N, sizeof *a, cmp_int);
    for (int i = 1; i < N; i++)
        CHECK(6, a[i - 1] <= a[i]);
    int key = a[N / 3];
    CHECK(6, bsearch(&key, a, N, sizeof *a, cmp_int) != NULL);
    a = realloc(a, 4 * N * sizeof *a);
    CHECK(6, a != NULL && a[N / 3] == key);
    free(a);
    int *z = calloc(1000, sizeof *z);
    for (int i = 0; i < 1000; i++)
        CHECK(6, z[i] == 0);
    free(z);
    /* numbers */
    char num[64];
    snprintf(num, sizeof num, "%.17g", 3.141592653589793);
    CHECK(6, strtod(num, NULL) == 3.141592653589793);
    CHECK(6, strtol("-12345", NULL, 10) == -12345 && strtoul("ff", NULL, 16) == 255);
    snprintf(num, sizeof num, "%*.*f|%-6d|%x", 10, 3, -2.5, 42, 255);
    CHECK(6, strcmp(num, "    -2.500|42    |ff") == 0);
    /* setjmp / longjmp out of a deep call */
    int v = setjmp(jb);
    if (v == 0)
        jump_back(50);
    CHECK(6, v == 42);
    /* environment */
    CHECK(6, setenv("CSTRESS", "1", 1) == 0 && strcmp(getenv("CSTRESS"), "1") == 0);
    CHECK(6, unsetenv("CSTRESS") == 0 && getenv("CSTRESS") == NULL);
    /* time formatting (UTC: no /etc/localtime on M12) */
    time_t t = 0;
    struct tm *tm = gmtime(&t);
    CHECK(6, tm && strftime(num, sizeof num, "%Y-%m-%d %H:%M:%S", tm) && strcmp(num, "1970-01-01 00:00:00") == 0);
    t = time(NULL);
    tm = gmtime(&t);
    CHECK(6, tm && tm->tm_year + 1900 >= 2024);
    /* atexit + exit() in a child: the handler runs, the status is kept */
    fflush(stdout);
    pid_t c = fork();
    if (c == 0) {
        atexit(at_exit_msg);
        exit(7);
    }
    int st;
    CHECK(6, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 7);
    return 0;
}

#define MAX_MAPS 1100
static char *maps[MAX_MAPS];

static int full_table(void)
{
    /* neighbours of one protection are one row (as on Linux): m stands
     * between PROT_NONE pages, the others alternate, what is put into m
     * is read-only */
    const int rw = PROT_READ | PROT_WRITE, ro = PROT_READ, pa = MAP_PRIVATE | MAP_ANONYMOUS;
    char *b = mmap(NULL, 5 * PG, PROT_NONE, pa, -1, 0);
    CHECK(7, b != MAP_FAILED);
    char *m = b + PG;
    CHECK(7, mprotect(m, 3 * PG, rw) == 0);
    for (int i = 0; i < 3; i++)
        m[i * PG] = (char)(i + 1);
    int n = 0;
    while (n < MAX_MAPS) {
        errno = 0;
        char *p = mmap(NULL, PG, n & 1 ? rw : ro, pa, -1, 0);
        if (p == MAP_FAILED)
            break;
        maps[n++] = p;
    }
    int e = errno;
    CHECK(7, n > 0 && n < MAX_MAPS && e == ENOMEM);              /* the table is full */
    CHECK(7, munmap(maps[--n], PG) == 0);                        /* one row free */
    errno = 0;
    char *f = mmap(m + PG, PG, ro, pa | MAP_FIXED, -1, 0);       /* needs two */
    e = errno;
    CHECK(7, f == MAP_FAILED && e == ENOMEM);
    CHECK(7, madvise(m, 3 * PG, MADV_NORMAL) == 0);              /* mapped whole */
    CHECK(7, m[0] == 1 && m[PG] == 2 && m[2 * PG] == 3);
    m[PG] = 7;
    CHECK(7, m[PG] == 7);
    CHECK(7, mmap(m, PG, ro, pa | MAP_FIXED, -1, 0) == m);       /* its first page: one row more */
    CHECK(7, m[0] == 0 && m[PG] == 7 && m[2 * PG] == 3);
    errno = 0;
    f = mmap(NULL, PG, rw, pa, -1, 0);
    CHECK(7, f == MAP_FAILED && errno == ENOMEM);                /* full again */
    CHECK(7, mmap(m, 3 * PG, rw, pa | MAP_FIXED, -1, 0) == m);   /* the whole of it: a row fewer */
    CHECK(7, m[0] == 0 && m[PG] == 0 && m[2 * PG] == 0);
    CHECK(7, munmap(b, 5 * PG) == 0);
    printf("cstress: 7 %d mappings until ENOMEM\n", n + 1);
    while (n > 0)
        CHECK(7, munmap(maps[--n], PG) == 0);
    return 0;
}

int main(void)
{
    setvbuf(stdout, NULL, _IOLBF, 0);
    int r;
    if ((r = invalid_inputs()) != 0) return r;
    printf("cstress: 1 invalid inputs ok\n");
    if ((r = boundaries()) != 0) return r;
    printf("cstress: 2 boundaries ok\n");
    if ((r = churn()) != 0) return r;
    if ((r = fork_signals()) != 0) return r;
    if ((r = half_done()) != 0) return r;
    if ((r = real_program()) != 0) return r;
    if ((r = full_table()) != 0) return r;
    unsigned long long want = ((1ULL << (CSTRESS_GROUPS + 1)) - 1) & ~1ULL;
    if (groups_seen != want) {
        printf("cstress: groups run %llx, expected %llx\n", groups_seen, want);
        return 99;
    }
    printf("cstress: all %d groups passed\n", CSTRESS_GROUPS);
    return 0;
}
