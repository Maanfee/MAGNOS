/* HELLOC.ELF - C programs on M12: static glibc over the LAL
 * (docs/EN/Toolchain.md, docs/EN/AbiTarget.md). Run by `test helloc`.
 * Exit status 0 = every check passed, otherwise the number of the first
 * that failed (its line is printed too). The checks follow the LAL
 * review: real behaviour or an honest error, never a fake success.
 *   1-5   TLS, malloc, errno, clocks + nanosleep, fork + waitpid
 *   6-13  rt_sigaction / rt_sigprocmask / signal handlers
 *   14-18 mmap / mprotect (ranges, atomicity, PROT_NONE) / munmap
 *   19-22 clocks (REALTIME, TIMER_ABSTIME, rem), getrandom, AT_RANDOM
 *   23-28 stat, getdents64, fcntl, O_EXCL / O_APPEND, envp + FD_CLOEXEC
 *   29-30 SA_NOCLDSTOP (stop vs exit SIGCHLD), getrandom short count on a fault
 *   31-32 mmap flag decisions (MAP_POPULATE measured), RNG seeding status
 *   33-35 TLS across fork + CLONE_SETTLS (both sides), clone tid pointers,
 *         time at PIT precision, file-syscall errors (dir fd, locks, cwd)
 *   36-38 open flag decisions, getdents64 counts + /TMP, FD_CLOEXEC (pipe2,
 *         dup3, dup), and group 35 now real openat/fstatat on a dir fd
 * The program counts the groups that ran (HELLO_GROUPS) and separates checks
 * of a working feature from LIMIT checks of an honest refusal.
 * argv[1] = "child-exec": the execve half of check 27. */
#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <sched.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/auxv.h>
#include <sys/mman.h>
#include <sys/random.h>
#include <sys/resource.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <sys/utsname.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

static __thread int tls_counter = 40;          /* PT_TLS + FS base */

/* Every CHECK marks its group as run; the end of main verifies that groups
 * 1..HELLO_GROUPS all ran - the one count the report uses. */
#define HELLO_GROUPS 39
static unsigned long long groups_seen;
static int checks_run;
#define CHECK(n, cond) do { groups_seen |= 1ULL << (n); checks_run++; if (!(cond)) { printf("helloc: check %d failed: %s (errno %d)\n", (n), #cond, errno); return (n); } } while (0)
/* LIMIT: a check that a feature M12 does NOT have is refused with the right
 * error - it proves an honest refusal, not that the feature works. Counted
 * and listed apart in the summary. */
static int limits_run;
static char limits_seen[4096];
static void limit_note(const char *what)
{
    limits_run++;
    if (strlen(limits_seen) + strlen(what) + 8 < sizeof limits_seen) {
        strcat(limits_seen, "\n    ");
        strcat(limits_seen, what);
    }
}
#define LIMIT(n, cond) do { limit_note(#cond); CHECK(n, cond); } while (0)

/* the kernel's struct sigaction (rt_sigaction), not glibc's */
struct ksigaction { void *handler; unsigned long flags; void *restorer; unsigned long mask; };

static long raw_sigaction(long sig, const struct ksigaction *act, struct ksigaction *old, long size)
{
    return syscall(SYS_rt_sigaction, sig, act, old, size);
}

static volatile int got_sig, got_info_signo;

static void on_usr1(int sig, siginfo_t *si, void *uc)
{
    (void)uc;
    got_sig++;
    got_info_signo = si ? si->si_signo : -1;
    if (sig != SIGUSR1)
        got_info_signo = -2;
}

static void on_dummy(int sig) { (void)sig; }

/* A native M12 syscall (`int 0x80`: eax number, ecx/edx/ebx arguments,
 * docs/EN/SyscallABI.md) - only for what Linux has no call for: free frames,
 * the kernel's own status queries. */
#define M12_SYS_MEMFREE 13
#define M12_SYS_INVARIANTS 105
#define M12_PI_ENTROPY 12
/* A raw Linux syscall: rax = -errno on failure, no errno, no TLS - safe in
 * a clone child whose FS base is not glibc's (group 33). */
#define ARCH_SET_FS_ 0x1002
#define ARCH_GET_FS_ 0x1003
__attribute__((noinline, no_stack_protector))
static long raw_syscall(long nr, long a1, long a2, long a3, long a4, long a5)
{
    long r;
    register long r10 __asm__("r10") = a4;
    register long r8 __asm__("r8") = a5;
    __asm__ volatile("syscall" : "=a"(r) : "a"(nr), "D"(a1), "S"(a2), "d"(a3), "r"(r10), "r"(r8)
                     : "rcx", "r11", "memory");
    return r;
}

static long m12_native(long nr, long a, long b, long c)
{
    long r;
    __asm__ volatile("int $0x80" : "=a"(r) : "a"(nr), "c"(a), "d"(b), "b"(c) : "memory");
    return (int)r;
}

static volatile int got_chld;

static void on_chld(int sig) { (void)sig; got_chld++; }

/* fork a child that touches p; its fate (status from waitpid) */
static int touch_in_child(volatile char *p, int write)
{
    pid_t c = fork();
    if (c == 0) {
        if (write)
            p[0] = 9;
        else
            (void)p[0];
        _exit(0);
    }
    int st = 0;
    waitpid(c, &st, 0);
    return st;
}

static double now_ms(clockid_t id)
{
    struct timespec t;
    clock_gettime(id, &t);
    return t.tv_sec * 1e3 + t.tv_nsec / 1e6;
}

static int child_exec(int argc, char **argv)
{
    /* check 27, the new image: envp arrived, the FD_CLOEXEC fd is gone, the
     * other one is still open */
    if (argc < 4)
        return 71;
    const char *v = getenv("M12TEST");
    if (v == NULL || strcmp(v, "yes") != 0)
        return 72;
    int cfd = atoi(argv[2]), kfd = atoi(argv[3]);
    errno = 0;
    if (fcntl(cfd, F_GETFD) != -1 || errno != EBADF)
        return 73;
    if (fcntl(kfd, F_GETFD) != 0)
        return 74;
    return 0;
}

int main(int argc, char **argv)
{
    if (argc > 1 && strcmp(argv[1], "child-exec") == 0)
        return child_exec(argc, argv);
    setvbuf(stdout, NULL, _IOLBF, 0);          /* forks below: nothing left in the buffer */

    printf("hello from C on M12 (static glibc): argc=%d\n", argc);
    for (int i = 0; i < argc; i++)
        printf("  argv[%d] = %s\n", i, argv[i]);

    /* ---- 1-5: the basics ---- */
    tls_counter += 2;
    CHECK(1, tls_counter == 42);

    char *p = malloc(200000);                   /* brk / mmap */
    CHECK(2, p != NULL);
    memset(p, 7, 200000);
    CHECK(2, p[199999] == 7);
    free(p);

    errno = 0;                                  /* errno lives in TLS */
    CHECK(3, write(77, "x", 1) == -1 && errno == EBADF);

    struct timespec nap = { 0, 20000000 };
    double t0 = now_ms(CLOCK_MONOTONIC);
    nanosleep(&nap, NULL);
    double slept = now_ms(CLOCK_MONOTONIC) - t0;
    printf("slept %.1f ms\n", slept);           /* printf of a double: SSE */
    CHECK(4, slept >= 15.0);

    pid_t c = fork();
    if (c == 0)
        _exit(5);
    int st = 0;
    CHECK(5, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 5);

    /* ---- 6-13: signals ---- */
    struct ksigaction ka = { (void *)on_dummy, 0, NULL, 0 }, ko;
    long bad[] = { 0, -1, 24, 64, 65, 1000000, 0x7fffffffL, -0x80000000L };
    for (unsigned i = 0; i < sizeof bad / sizeof bad[0]; i++) {
        errno = 0;
        CHECK(6, raw_sigaction(bad[i], &ka, NULL, 8) == -1 && errno == EINVAL);
    }
    ka.handler = SIG_IGN;
    errno = 0;
    CHECK(7, raw_sigaction(SIGKILL, &ka, NULL, 8) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(7, raw_sigaction(SIGSTOP, &ka, NULL, 8) == -1 && errno == EINVAL);
    CHECK(7, raw_sigaction(SIGKILL, NULL, &ko, 8) == 0 && ko.handler == SIG_DFL);
    errno = 0;
    CHECK(8, raw_sigaction(SIGUSR2, &ka, NULL, 4) == -1 && errno == EINVAL);
    ka.flags = 2;                               /* SA_NOCLDWAIT: not implemented */
    errno = 0;
    CHECK(9, raw_sigaction(SIGCHLD, &ka, NULL, 8) == -1 && errno == EINVAL);

    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_sigaction = on_usr1;
    sa.sa_flags = SA_SIGINFO;
    CHECK(10, sigaction(SIGUSR1, &sa, NULL) == 0);
    raise(SIGUSR1);
    CHECK(10, got_sig == 1 && got_info_signo == SIGUSR1);
    struct sigaction so;
    CHECK(10, sigaction(SIGUSR1, NULL, &so) == 0 && so.sa_sigaction == on_usr1 && (so.sa_flags & SA_SIGINFO));

    struct sigaction ss;
    memset(&ss, 0, sizeof ss);
    ss.sa_handler = on_dummy;
    errno = 0;
    LIMIT(11, sigaction(SIGSEGV, &ss, NULL) == -1 && errno == ENOSYS);

    sigset_t blk, cur;
    sigemptyset(&blk);
    sigaddset(&blk, SIGUSR1);
    CHECK(12, sigprocmask(SIG_BLOCK, &blk, NULL) == 0);
    raise(SIGUSR1);
    CHECK(12, got_sig == 1);                    /* blocked: pending */
    CHECK(12, sigprocmask(SIG_BLOCK, NULL, &cur) == 0 && sigismember(&cur, SIGUSR1) == 1);
    CHECK(12, sigprocmask(SIG_UNBLOCK, &blk, NULL) == 0);
    CHECK(12, got_sig == 2);                    /* delivered before sigprocmask returned */

    errno = 0;
    CHECK(13, sigprocmask(99, &blk, NULL) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(13, syscall(SYS_rt_sigprocmask, SIG_BLOCK, &blk, NULL, 4) == -1 && errno == EINVAL);

    /* ---- 14-18: memory ---- */
    errno = 0;
    void *shm14 = mmap(NULL, 4096, PROT_READ, MAP_SHARED | MAP_ANONYMOUS, -1, 0);   /* real since 2026-10-18 (test cmap) */
    CHECK(14, shm14 != MAP_FAILED && munmap(shm14, 4096) == 0);
    errno = 0;
    CHECK(14, mmap(NULL, 4096, PROT_READ, MAP_ANONYMOUS, -1, 0) == MAP_FAILED && errno == EINVAL);
    errno = 0;
    CHECK(14, mmap(NULL, 4096, PROT_READ, MAP_PRIVATE, 0, 0) == MAP_FAILED && errno == ENODEV);   /* a terminal cannot be mapped (files can: test cdyn) */
    errno = 0;
    CHECK(14, mmap(NULL, 0, PROT_READ, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0) == MAP_FAILED && errno == EINVAL);
    errno = 0;
    CHECK(14, mmap(NULL, 4096, PROT_READ, MAP_PRIVATE | MAP_ANONYMOUS, -1, 100) == MAP_FAILED && errno == EINVAL);
    errno = 0;
    CHECK(14, mmap(NULL, 4096, PROT_READ, MAP_PRIVATE | MAP_ANONYMOUS | MAP_GROWSDOWN, -1, 0) == MAP_FAILED && errno == EINVAL);
    errno = 0;
    CHECK(14, mmap(NULL, 4096, 8, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0) == MAP_FAILED && errno == EINVAL);

    enum { PG = 4096, N = 2100 };                /* > 2 x VMA.VMA_LIMIT (1024) rows: the rows grow on demand up to it */
    char *m = mmap(NULL, N * PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(15, m != MAP_FAILED);
    for (int i = 0; i < N; i++)
        m[i * PG] = (char)i;
    CHECK(15, mprotect(m, N * PG, PROT_READ) == 0);          /* the whole range, one call */
    st = touch_in_child(m + 5 * PG, 1);
    CHECK(15, WIFSIGNALED(st) && WTERMSIG(st) == SIGSEGV);    /* read-only now */
    CHECK(15, mprotect(m, N * PG, PROT_READ | PROT_WRITE) == 0);
    m[5 * PG] = 55;
    CHECK(15, m[5 * PG] == 55 && m[(N - 1) * PG] == (char)(N - 1));
    /* fragment until a call needs more rows than exist: that call fails
     * with ENOMEM and changes nothing */
    int failed_at = -1;
    for (int i = 1; i < N - 1; i += 2) {
        if (mprotect(m + i * PG, PG, PROT_READ) != 0) {
            CHECK(16, errno == ENOMEM);
            failed_at = i;
            break;
        }
    }
    CHECK(16, failed_at > 0);
    m[failed_at * PG] = 77;                     /* still writable: nothing changed */
    CHECK(16, m[failed_at * PG] == 77);
    CHECK(16, mprotect(m, N * PG, PROT_READ | PROT_WRITE) == 0);   /* merges back */
    CHECK(16, mprotect(m + 3 * PG, 2 * PG, PROT_READ) == 0);       /* rows free again */
    CHECK(16, mprotect(m, N * PG, PROT_READ | PROT_WRITE) == 0);

    m[0] = 42;
    CHECK(17, mprotect(m, PG, PROT_NONE) == 0);
    st = touch_in_child(m, 0);
    CHECK(17, WIFSIGNALED(st) && WTERMSIG(st) == SIGSEGV);    /* even a read faults */
    CHECK(17, mprotect(m, PG, PROT_READ | PROT_WRITE) == 0);
    CHECK(17, m[0] == 42);                                     /* the frame stayed */
    char *g = mmap(NULL, PG, PROT_NONE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(17, g != MAP_FAILED);
    st = touch_in_child(g, 0);
    CHECK(17, WIFSIGNALED(st) && WTERMSIG(st) == SIGSEGV);
    CHECK(17, mprotect(g, PG, PROT_READ | PROT_WRITE) == 0);
    g[100] = 1;
    CHECK(17, g[100] == 1 && munmap(g, PG) == 0);

    errno = 0;
    CHECK(18, mprotect(m + 1, PG, PROT_READ) == -1 && errno == EINVAL);
    CHECK(18, mprotect(m, 0, PROT_READ) == 0);                 /* Linux: empty range */
    errno = 0;
    CHECK(18, mprotect(m, PG, 8) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(18, mprotect(m, 0x7ffffffffffff000UL, PROT_READ) == -1 && errno == ENOMEM);
    errno = 0;
    CHECK(18, mprotect(m + N * PG, PG, PROT_READ) == -1 && errno == ENOMEM);   /* unmapped */
    errno = 0;
    CHECK(18, munmap(m + 1, PG) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(18, munmap(m, 0) == -1 && errno == EINVAL);
    CHECK(18, munmap(m, N * PG) == 0);

    /* ---- 19-22: time, randomness ---- */
    struct timespec rt, t1x;
    CHECK(19, clock_gettime(CLOCK_REALTIME, &rt) == 0);
    printf("CLOCK_REALTIME %lld s\n", (long long)rt.tv_sec);
    CHECK(19, rt.tv_sec > 1600000000LL && rt.tv_sec < 4000000000LL);   /* the RTC, not boot time */
    CHECK(19, time(NULL) - rt.tv_sec <= 2);
    errno = 0;
    CHECK(19, clock_gettime(99, &rt) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(19, clock_gettime(CLOCK_PROCESS_CPUTIME_ID, &rt) == -1 && errno == EINVAL);
    CHECK(19, clock_getres(CLOCK_MONOTONIC, &rt) == 0 && rt.tv_sec == 0 && rt.tv_nsec == 1000000);

    struct timespec target;
    clock_gettime(CLOCK_MONOTONIC, &target);
    target.tv_nsec += 30000000;
    if (target.tv_nsec >= 1000000000) { target.tv_sec++; target.tv_nsec -= 1000000000; }
    CHECK(20, clock_nanosleep(CLOCK_MONOTONIC, TIMER_ABSTIME, &target, NULL) == 0);
    struct timespec after;
    clock_gettime(CLOCK_MONOTONIC, &after);
    CHECK(20, after.tv_sec > target.tv_sec || (after.tv_sec == target.tv_sec && after.tv_nsec >= target.tv_nsec));
    CHECK(20, clock_nanosleep(CLOCK_MONOTONIC, 2, &nap, NULL) == EINVAL);

    /* nanosleep interrupted by a caught signal: EINTR and the time left.
     * The parent signals the child (M12: a signal goes to your own child,
     * or needs CAP_KILL) */
    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_dummy;                   /* no SA_RESTART */
    CHECK(21, sigaction(SIGUSR2, &sa, NULL) == 0);
    c = fork();
    if (c == 0) {
        struct timespec two = { 2, 0 }, rem = { 0, 0 };
        errno = 0;
        if (nanosleep(&two, &rem) != -1 || errno != EINTR)
            _exit(1);
        printf("nanosleep: interrupted, %lld.%03ld s left\n", (long long)rem.tv_sec, rem.tv_nsec / 1000000);
        fflush(stdout);                         /* _exit does not flush */
        if (rem.tv_sec < 1 || rem.tv_sec > 2)
            _exit(2);
        _exit(0);
    }
    struct timespec d200 = { 0, 200000000 };
    nanosleep(&d200, NULL);                     /* the child is asleep by now */
    CHECK(21, kill(c, SIGUSR2) == 0);
    CHECK(21, waitpid(c, &st, 0) == c && WIFEXITED(st));
    if (WEXITSTATUS(st) != 0)
        printf("helloc: sleeping child said %d\n", WEXITSTATUS(st));
    CHECK(21, WEXITSTATUS(st) == 0);

    unsigned char r1[32], r2[32], zero[32] = { 0 };
    CHECK(22, getrandom(r1, sizeof r1, 0) == 32 && getrandom(r2, sizeof r2, 0) == 32);
    CHECK(22, memcmp(r1, r2, 32) != 0 && memcmp(r1, zero, 32) != 0);
    errno = 0;
    CHECK(22, getrandom(r1, 8, 8) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(22, getrandom(r1, 8, GRND_RANDOM | GRND_INSECURE) == -1 && errno == EINVAL);
    CHECK(22, getrandom(r1, 0, 0) == 0);
    /* a big request is a bounded short count (the kernel caps one call so
     * it never holds interrupts off for long); up to 256 bytes always whole */
    static unsigned char bigr[100000];
    long got = getrandom(bigr, sizeof bigr, 0);
    struct timespec gr0, gr1;
    clock_gettime(CLOCK_MONOTONIC, &gr0);
    for (int i = 0; i < 20; i++)
        if (getrandom(bigr, sizeof bigr, 0) < 0)
            break;
    clock_gettime(CLOCK_MONOTONIC, &gr1);
    printf("getrandom(100000) -> %ld bytes; 20 more calls took %ld ms\n", got,
           (long)((gr1.tv_sec - gr0.tv_sec) * 1000 + (gr1.tv_nsec - gr0.tv_nsec) / 1000000));
    CHECK(22, got >= 256 && got <= 4096);
    CHECK(22, getrandom(bigr, 256, 0) == 256);
    unsigned char *ar = (unsigned char *)getauxval(AT_RANDOM);
    CHECK(22, ar != NULL && memcmp(ar, zero, 16) != 0);

    /* ---- 23-28: files ---- */
    struct stat sf, sd, sfd;
    CHECK(23, stat("/BIN/ECHO.ELF", &sf) == 0 && S_ISREG(sf.st_mode) && sf.st_size > 0);
    CHECK(23, lstat("/BIN/ECHO.ELF", &sf) == 0 && S_ISREG(sf.st_mode));
    CHECK(23, stat("/BIN", &sd) == 0 && S_ISDIR(sd.st_mode));
    errno = 0;
    CHECK(23, stat("/BIN/NO_SUCH.ELF", &sd) == -1 && errno == ENOENT);
    int fd = open("/BIN/ECHO.ELF", O_RDONLY | O_CLOEXEC);
    CHECK(23, fd >= 0 && fstat(fd, &sfd) == 0);
    if (sfd.st_ino != sf.st_ino || sfd.st_size != sf.st_size)
        printf("helloc: stat ino %llx size %lld, fstat ino %llx size %lld\n", (unsigned long long)sf.st_ino,
               (long long)sf.st_size, (unsigned long long)sfd.st_ino, (long long)sfd.st_size);
    CHECK(23, sfd.st_ino == sf.st_ino && sfd.st_size == sf.st_size);
    errno = 0;
    CHECK(23, open("/BIN/ECHO.ELF", O_RDONLY | O_DIRECTORY) == -1 && errno == ENOTDIR);

    DIR *d = opendir("/BIN");
    CHECK(24, d != NULL);
    int seen_dot = 0, seen_echo = 0, n = 0;
    struct dirent *e;
    while ((e = readdir(d)) != NULL) {
        n++;
        if (strcmp(e->d_name, ".") == 0 && e->d_type == DT_DIR)
            seen_dot = 1;
        if (strcmp(e->d_name, "ECHO.ELF") == 0 && e->d_type == DT_REG)
            seen_echo = 1;
    }
    closedir(d);
    printf("readdir /BIN: %d entries\n", n);
    CHECK(24, seen_dot && seen_echo && n > 3);

    CHECK(25, fcntl(fd, F_GETFD) == FD_CLOEXEC);
    CHECK(25, fcntl(fd, F_SETFD, 0) == 0 && fcntl(fd, F_GETFD) == 0);
    CHECK(25, fcntl(fd, F_SETFD, FD_CLOEXEC) == 0 && fcntl(fd, F_GETFD) == FD_CLOEXEC);
    CHECK(25, (fcntl(fd, F_GETFL) & O_ACCMODE) == O_RDONLY);
    int d10 = fcntl(fd, F_DUPFD, 10);
    CHECK(25, d10 >= 10 && fcntl(d10, F_GETFD) == 0);          /* a dup has no FD_CLOEXEC */
    int dc = fcntl(fd, F_DUPFD_CLOEXEC, 0);
    CHECK(25, dc >= 0 && fcntl(dc, F_GETFD) == FD_CLOEXEC);
    close(dc);
    errno = 0;
    CHECK(25, fcntl(fd, F_SETFL, O_NONBLOCK) == -1 && errno == EINVAL);
    struct flock fl;
    memset(&fl, 0, sizeof fl);
    errno = 0;
    LIMIT(25, fcntl(fd, F_GETLK, &fl) == -1 && errno == ENOLCK);   /* valid command, no locks on M12 */

    errno = 0;
    CHECK(26, open("/BIN/ECHO.ELF", O_WRONLY | O_CREAT | O_EXCL, 0644) == -1 && errno == EEXIST);
    int t = open("/TMP/HELLOC.TMP", O_WRONLY | O_CREAT | O_TRUNC, 0644);
    CHECK(26, t >= 0 && write(t, "ab", 2) == 2);
    close(t);
    t = open("/TMP/HELLOC.TMP", O_WRONLY | O_APPEND);
    CHECK(26, t >= 0 && lseek(t, 0, SEEK_SET) == 0 && write(t, "c", 1) == 1);  /* O_APPEND wins */
    struct stat sa2;
    CHECK(26, fstat(t, &sa2) == 0 && sa2.st_size == 3);
    CHECK(26, (fcntl(t, F_GETFL) & O_APPEND) != 0);
    close(t);
    unlink("/TMP/HELLOC.TMP");                     /* /TMP (RamFS) holds 8 files: leave none */

    /* a failed execve keeps every fd, FD_CLOEXEC ones too */
    char *noargv[] = { "nope", NULL };
    errno = 0;
    CHECK(27, execve("/BIN/NO_SUCH.ELF", noargv, NULL) == -1 && errno == ENOENT);
    CHECK(27, fcntl(fd, F_GETFD) == FD_CLOEXEC);
    char a2s[16], a3s[16];
    snprintf(a2s, sizeof a2s, "%d", fd);        /* FD_CLOEXEC: gone after exec */
    snprintf(a3s, sizeof a3s, "%d", d10);       /* no FD_CLOEXEC: stays */
    char *cargv[] = { "helloc", "child-exec", a2s, a3s, NULL };
    char *cenv[] = { "M12TEST=yes", "OTHER=1", NULL };
    c = fork();
    if (c == 0) {
        execve("/BIN/HELLOC.ELF", cargv, cenv);
        _exit(70);
    }
    CHECK(27, waitpid(c, &st, 0) == c && WIFEXITED(st));
    if (WEXITSTATUS(st) != 0)
        printf("helloc: exec child said %d\n", WEXITSTATUS(st));
    CHECK(27, WEXITSTATUS(st) == 0);
    close(fd);
    close(d10);

    struct utsname u;
    CHECK(28, uname(&u) == 0 && strcmp(u.sysname, "M12") == 0);
    int tidword = 5;
    CHECK(28, syscall(SYS_set_tid_address, &tidword) == getpid());

    /* 29: SA_NOCLDSTOP - a child that stops: WUNTRACED reports it either
     * way, SIGCHLD only without the flag; the exit always sends SIGCHLD */
    for (int nocldstop = 1; nocldstop >= 0; nocldstop--) {
        memset(&sa, 0, sizeof sa);
        sa.sa_handler = on_chld;
        sa.sa_flags = nocldstop ? SA_NOCLDSTOP : 0;
        CHECK(29, sigaction(SIGCHLD, &sa, NULL) == 0);
        CHECK(29, sigaction(SIGCHLD, NULL, &so) == 0 && ((so.sa_flags & SA_NOCLDSTOP) != 0) == nocldstop);
        got_chld = 0;
        c = fork();
        if (c == 0) {
            raise(SIGSTOP);
            _exit(29);
        }
        CHECK(29, waitpid(c, &st, WUNTRACED) == c && WIFSTOPPED(st) && WSTOPSIG(st) == SIGSTOP);
        int after_stop = got_chld;
        CHECK(29, kill(c, SIGCONT) == 0);
        CHECK(29, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 29);
        if (after_stop != (nocldstop ? 0 : 1) || got_chld != after_stop + 1)
            printf("helloc: SA_NOCLDSTOP=%d: SIGCHLD after stop %d, after exit %d\n", nocldstop, after_stop, got_chld);
        CHECK(29, after_stop == (nocldstop ? 0 : 1));
        CHECK(29, got_chld == after_stop + 1);
    }
    signal(SIGCHLD, SIG_DFL);

    /* 30: getrandom over a writable page followed by a read-only one: the
     * bytes that fit, then a short count; nothing writable: EFAULT */
    char *two = mmap(NULL, 2 * PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(30, two != MAP_FAILED && mprotect(two + PG, PG, PROT_READ) == 0);
    memset(two + PG - 16, 0, 16);
    CHECK(30, getrandom(two + PG - 16, 64, 0) == 16);
    CHECK(30, memcmp(two + PG - 16, zero, 16) != 0);
    errno = 0;
    CHECK(30, getrandom(two + PG, 8, 0) == -1 && errno == EFAULT);
    CHECK(30, munmap(two, 2 * PG) == 0);

    /* 31: mmap flags - each accepted one has a decided meaning.
     * MAP_POPULATE faults the pages in now (free frames drop by them),
     * MAP_NORESERVE / MAP_STACK are exact no-ops on M12 (nothing is ever
     * reserved; no huge pages), unknown ones are refused. */
    enum { POP = 64 };
    /* the free-frame count is the whole system's: with several CPUs other
     * processes allocate and free meanwhile - up to three tries, the first
     * clean one counts */
    long f0 = 0, f1 = 0, f2 = 0;
    char *lazy = MAP_FAILED, *pop = MAP_FAILED;
    for (int t = 0; t < 3; t++) {
        if (t > 0) {
            munmap(pop, POP * PG);
            munmap(lazy, POP * PG);
        }
        f0 = m12_native(M12_SYS_MEMFREE, 0, 0, 0);
        lazy = mmap(NULL, POP * PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE, -1, 0);
        f1 = m12_native(M12_SYS_MEMFREE, 0, 0, 0);
        pop = mmap(NULL, POP * PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_POPULATE, -1, 0);
        f2 = m12_native(M12_SYS_MEMFREE, 0, 0, 0);
        if (f0 - f1 < POP / 2 && f1 - f2 >= POP)
            break;
    }
    printf("mmap %d pages: lazy took %ld frames, MAP_POPULATE %ld\n", POP, f0 - f1, f1 - f2);
    CHECK(31, lazy != MAP_FAILED && pop != MAP_FAILED);
    CHECK(31, f0 - f1 < POP / 2 && f1 - f2 >= POP);
    CHECK(31, pop[0] == 0 && pop[POP * PG - 1] == 0);
    pop[5 * PG] = 1;
    lazy[5 * PG] = 2;
    CHECK(31, pop[5 * PG] == 1 && lazy[5 * PG] == 2);
    CHECK(31, munmap(pop, POP * PG) == 0 && munmap(lazy, POP * PG) == 0);
    char *stk = mmap(NULL, 4 * PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_STACK, -1, 0);
    CHECK(31, stk != MAP_FAILED);
    stk[4 * PG - 1] = 3;
    CHECK(31, stk[4 * PG - 1] == 3 && munmap(stk, 4 * PG) == 0);
    errno = 0;
    CHECK(31, mmap(NULL, PG, PROT_READ, MAP_PRIVATE | MAP_ANONYMOUS | MAP_LOCKED, -1, 0) == MAP_FAILED && errno == EINVAL);
    errno = 0;
    CHECK(31, mmap(NULL, PG, PROT_READ, MAP_PRIVATE | MAP_ANONYMOUS | MAP_HUGETLB, -1, 0) == MAP_FAILED && errno == EINVAL);
    errno = 0;
    char *fx = mmap(NULL, 2 * PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(31, fx != MAP_FAILED);
    errno = 0;
    CHECK(31, mmap(fx, PG, PROT_READ, MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED_NOREPLACE, -1, 0) == MAP_FAILED && errno == EEXIST);
    fx[PG] = 9;
    CHECK(31, mmap(fx + PG, PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED, -1, 0) == fx + PG && fx[PG] == 0);   /* replaced: fresh zero page */
    CHECK(31, munmap(fx, 2 * PG) == 0);
    errno = 0;
    LIMIT(31, mmap((void *)0x30000000, PG, PROT_READ, MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED_NOREPLACE, -1, 0) == MAP_FAILED && errno == ENOMEM);   /* outside the mmap window */

    /* 32: the RNG behind AT_RANDOM / getrandom was seeded before this
     * process started (PI_ENTROPY) - verified hardware or 256 credited
     * jitter bits, and no AT_RANDOM was handed out unseeded */
    long rdy = m12_native(M12_SYS_INVARIANTS, M12_PI_ENTROPY, 0, 0);
    long hwsrc = m12_native(M12_SYS_INVARIANTS, M12_PI_ENTROPY, 1, 0);
    long bits = m12_native(M12_SYS_INVARIANTS, M12_PI_ENTROPY, 2, 0);
    long fails = m12_native(M12_SYS_INVARIANTS, M12_PI_ENTROPY, 3, 0);
    long unseeded = m12_native(M12_SYS_INVARIANTS, M12_PI_ENTROPY, 4, 0);
    printf("rng: ready %ld, hardware %ld (0 none, 1 RDRAND, 2 RDSEED), jitter bits %ld, health failures %ld, unseeded AT_RANDOM %ld\n",
           rdy, hwsrc, bits, fails, unseeded);
    CHECK(32, rdy == 1 && unseeded == 0);
    CHECK(32, hwsrc != 0 || bits >= 256);
    CHECK(32, getrandom(r1, 8, GRND_NONBLOCK) == 8);

    /* 33: TLS across fork and clone. The FS base: the same in parent and
     * child after fork; with CLONE_SETTLS the child starts with the given
     * one and the parent keeps its own. The child of a raw clone runs with
     * that foreign FS base, so it uses raw syscalls only (no glibc, which
     * finds its TLS through FS) and puts the real one back before exiting. */
    unsigned long fs0 = 0, fs1 = 0;
    CHECK(33, raw_syscall(SYS_arch_prctl, ARCH_GET_FS_, (long)&fs0, 0, 0, 0) == 0 && fs0 != 0);
    c = fork();
    if (c == 0) {
        unsigned long fsc = 0;
        raw_syscall(SYS_arch_prctl, ARCH_GET_FS_, (long)&fsc, 0, 0, 0);
        _exit(fsc == fs0 ? 0 : 1);
    }
    CHECK(33, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 0);
    CHECK(33, raw_syscall(SYS_arch_prctl, ARCH_GET_FS_, (long)&fs1, 0, 0, 0) == 0 && fs1 == fs0);

    static unsigned long fake_tls[64];          /* the child's FS base: any user address */
    unsigned long want_tls = (unsigned long)&fake_tls[32];
    static volatile int ptid, ctid;
    ptid = 0;
    ctid = 0;
    long cr = raw_syscall(SYS_clone, CLONE_SETTLS | CLONE_PARENT_SETTID | CLONE_CHILD_SETTID | SIGCHLD,
                          0, (long)&ptid, (long)&ctid, (long)want_tls);
    if (cr == 0) {
        /* the child: raw syscalls only until FS is ours again */
        unsigned long fsc = 0;
        raw_syscall(SYS_arch_prctl, ARCH_GET_FS_, (long)&fsc, 0, 0, 0);
        long me = raw_syscall(SYS_getpid, 0, 0, 0, 0, 0);
        int code = 0;
        if (fsc != want_tls)
            code = 1;
        else if (ctid != me)
            code = 2;                           /* CLONE_CHILD_SETTID: in the child's memory */
        raw_syscall(SYS_arch_prctl, ARCH_SET_FS_, (long)fs0, 0, 0, 0);
        raw_syscall(SYS_exit_group, code, 0, 0, 0, 0);
    }
    CHECK(33, cr > 0 && ptid == cr);             /* CLONE_PARENT_SETTID: in the parent's memory */
    CHECK(33, ctid == 0);                       /* the parent's copy untouched */
    CHECK(33, raw_syscall(SYS_arch_prctl, ARCH_GET_FS_, (long)&fs1, 0, 0, 0) == 0 && fs1 == fs0);
    CHECK(33, waitpid((pid_t)cr, &st, 0) == cr && WIFEXITED(st));
    if (WEXITSTATUS(st) != 0)
        printf("helloc: CLONE_SETTLS child said %d\n", WEXITSTATUS(st));
    CHECK(33, WEXITSTATUS(st) == 0);

    /* 34: clone's tid pointers: checked before a child exists - a bad or
     * read-only one is EFAULT and no child is made; a word across two
     * writable pages works, across writable|read-only is EFAULT */
    char *tp = mmap(NULL, 2 * PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(34, tp != MAP_FAILED);
    long cflags = CLONE_PARENT_SETTID | CLONE_CHILD_SETTID | SIGCHLD;
    CHECK(34, raw_syscall(SYS_clone, cflags, 0, 16, (long)&ctid, 0) == -EFAULT);
    CHECK(34, raw_syscall(SYS_clone, cflags, 0, (long)&ptid, 16, 0) == -EFAULT);
    CHECK(34, waitpid(-1, NULL, WNOHANG) == -1 && errno == ECHILD);   /* no child was made */
    int *across = (int *)(tp + PG - 2);         /* 2 bytes in each page */
    *across = 0;
    cr = raw_syscall(SYS_clone, CLONE_CHILD_SETTID | SIGCHLD, 0, 0, (long)across, 0);
    if (cr == 0)
        _exit(*across == getpid() ? 0 : 1);
    CHECK(34, cr > 0 && waitpid((pid_t)cr, &st, 0) == cr && WIFEXITED(st) && WEXITSTATUS(st) == 0);
    CHECK(34, mprotect(tp + PG, PG, PROT_READ) == 0);
    CHECK(34, raw_syscall(SYS_clone, CLONE_CHILD_SETTID | SIGCHLD, 0, 0, (long)across, 0) == -EFAULT);
    CHECK(34, raw_syscall(SYS_clone, CLONE_PARENT_SETTID | SIGCHLD, 0, (long)(tp + PG), 0, 0) == -EFAULT);
    CHECK(34, waitpid(-1, NULL, WNOHANG) == -1 && errno == ECHILD);
    CHECK(34, munmap(tp, 2 * PG) == 0);
    LIMIT(34, raw_syscall(SYS_clone, CLONE_VM | SIGCHLD, 0, 0, 0, 0) == -ENOSYS);   /* threads: not yet */

    /* 35: time at the PIT's real precision, and file syscalls' honest
     * errors (relative to a directory fd, locks, cwd) */
    struct timespec res, mono;
    CHECK(35, clock_getres(CLOCK_REALTIME, &res) == 0 && res.tv_sec == 0 && res.tv_nsec == 1000000);
    CHECK(35, clock_gettime(CLOCK_MONOTONIC, &mono) == 0 && mono.tv_nsec % 1000000 == 0);
    clock_gettime(CLOCK_MONOTONIC, &t1x);
    clock_gettime(CLOCK_REALTIME, &rt);
    long long off1 = (long long)rt.tv_sec - t1x.tv_sec;
    nanosleep(&nap, NULL);
    clock_gettime(CLOCK_MONOTONIC, &t1x);
    clock_gettime(CLOCK_REALTIME, &rt);
    long long off2 = (long long)rt.tv_sec - t1x.tv_sec;
    CHECK(35, off1 > 1600000000LL && (off2 - off1 <= 1 && off1 - off2 <= 1));   /* two clocks, a fixed offset */
    struct timespec past = { 0, 0 };
    CHECK(35, clock_nanosleep(CLOCK_MONOTONIC, TIMER_ABSTIME, &past, NULL) == 0);
    c = fork();
    if (c == 0) {
        struct timespec forever = { 0x7fffffffffffffffL, 999999999 };
        nanosleep(&forever, NULL);              /* valid: it sleeps (no EINVAL) */
        _exit(1);
    }
    struct timespec d50 = { 0, 50000000 };
    nanosleep(&d50, NULL);
    CHECK(35, kill(c, SIGKILL) == 0 && waitpid(c, &st, 0) == c && WIFSIGNALED(st) && WTERMSIG(st) == SIGKILL);

    int dfd = open("/BIN", O_RDONLY | O_DIRECTORY);
    int ffd = open("/BIN/ECHO.ELF", O_RDONLY);
    CHECK(35, dfd >= 0 && ffd >= 0);
    /* relative to a directory fd: the VFS server keeps the directory's path */
    struct stat sa35, sb35;
    int at = openat(dfd, "ECHO.ELF", O_RDONLY);
    CHECK(35, at >= 0 && fstat(at, &sa35) == 0 && stat("/BIN/ECHO.ELF", &sb35) == 0 && sa35.st_ino == sb35.st_ino);
    close(at);
    at = openat(dfd, "./../BIN//ECHO.ELF", O_RDONLY);          /* normalized: . .. // */
    CHECK(35, at >= 0 && close(at) == 0);
    CHECK(35, fstatat(dfd, "ECHO.ELF", &sa35, 0) == 0 && sa35.st_ino == sb35.st_ino && S_ISREG(sa35.st_mode));
    CHECK(35, fstatat(dfd, "..", &sa35, 0) == 0 && S_ISDIR(sa35.st_mode));   /* / */
    int sub = openat(dfd, ".", O_RDONLY | O_DIRECTORY);                     /* a dir fd from a dir fd */
    CHECK(35, sub >= 0 && openat(sub, "ECHO.ELF", O_RDONLY) >= 0);
    errno = 0;
    CHECK(35, openat(dfd, "NO_SUCH.ELF", O_RDONLY) == -1 && errno == ENOENT);
    errno = 0;
    CHECK(35, openat(ffd, "ECHO.ELF", O_RDONLY) == -1 && errno == ENOTDIR);
    errno = 0;
    CHECK(35, openat(999, "ECHO.ELF", O_RDONLY) == -1 && errno == EBADF);
    errno = 0;
    CHECK(35, fstatat(ffd, "ECHO.ELF", &sf, 0) == -1 && errno == ENOTDIR);
    errno = 0;
    CHECK(35, openat(dfd, (char *)16, O_RDONLY) == -1 && errno == EFAULT);   /* the path first */
    int ab = openat(999, "/BIN/ECHO.ELF", O_RDONLY);                       /* absolute: dirfd ignored */
    CHECK(35, ab >= 0 && close(ab) == 0);
    int rel = openat(AT_FDCWD, "BIN/ECHO.ELF", O_RDONLY);                  /* the cwd is / */
    CHECK(35, rel >= 0 && close(rel) == 0);
    /* AT_EMPTY_PATH: the fd itself; with AT_FDCWD the working directory /;
     * an empty path without it is ENOENT; a bad fd EBADF */
    CHECK(35, fstatat(ffd, "", &sa35, AT_EMPTY_PATH) == 0 && sa35.st_ino == sb35.st_ino);
    CHECK(35, fstatat(AT_FDCWD, "", &sa35, AT_EMPTY_PATH) == 0 && S_ISDIR(sa35.st_mode));
    CHECK(35, stat("/", &sb35) == 0 && S_ISDIR(sb35.st_mode) && sb35.st_ino == sa35.st_ino);
    errno = 0;
    CHECK(35, fstatat(999, "", &sa35, AT_EMPTY_PATH) == -1 && errno == EBADF);
    errno = 0;
    CHECK(35, fstatat(AT_FDCWD, "", &sa35, 0) == -1 && errno == ENOENT);
    char cwd[8];
    CHECK(35, getcwd(cwd, sizeof cwd) != NULL && strcmp(cwd, "/") == 0);
    errno = 0;
    CHECK(35, getcwd(cwd, 1) == NULL && errno == ERANGE);
    struct flock lk;
    memset(&lk, 0, sizeof lk);
    lk.l_type = F_WRLCK;
    errno = 0;
    LIMIT(35, fcntl(ffd, F_SETLK, &lk) == -1 && errno == ENOLCK);
    /* a real working directory: relative paths resolve from it, ".." and
     * "." too; chdir to a file is ENOTDIR, to nothing ENOENT */
    char wd[64];
    struct stat echo35;
    CHECK(35, stat("/BIN/ECHO.ELF", &echo35) == 0);
    CHECK(35, chdir("/BIN") == 0 && getcwd(wd, sizeof wd) != NULL && strcmp(wd, "/BIN") == 0);
    rel = open("ECHO.ELF", O_RDONLY);
    CHECK(35, rel >= 0 && fstat(rel, &sa35) == 0 && sa35.st_ino == echo35.st_ino && close(rel) == 0);
    CHECK(35, stat("./ECHO.ELF", &sa35) == 0 && sa35.st_ino == echo35.st_ino);
    CHECK(35, fstatat(AT_FDCWD, "", &sa35, AT_EMPTY_PATH) == 0 && S_ISDIR(sa35.st_mode));
    CHECK(35, stat("/BIN", &sb35) == 0 && S_ISDIR(sb35.st_mode));
    CHECK(35, sa35.st_ino == sb35.st_ino);
    errno = 0;
    CHECK(35, chdir("ECHO.ELF") == -1 && errno == ENOTDIR);
    errno = 0;
    CHECK(35, chdir("NO_SUCH_DIR") == -1 && errno == ENOENT && getcwd(wd, sizeof wd) && strcmp(wd, "/BIN") == 0);
    CHECK(35, chdir("../BIN/./..") == 0 && getcwd(wd, sizeof wd) != NULL && strcmp(wd, "/") == 0);
    c = fork();                                 /* the child inherits it */
    if (c == 0)
        _exit(chdir("/BIN") == 0 && access("ECHO.ELF", R_OK) == 0 ? 0 : 1);
    CHECK(35, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 0
              && getcwd(wd, sizeof wd) != NULL && strcmp(wd, "/") == 0);
    close(sub);
    /* fchdir: the directory open on an fd becomes the working directory */
    int fdd = open("/BIN", O_RDONLY | O_DIRECTORY);
    int fdf = open("/BIN/ECHO.ELF", O_RDONLY);
    CHECK(35, fdd >= 0 && fdf >= 0 && fchdir(fdd) == 0 && getcwd(wd, sizeof wd) != NULL && strcmp(wd, "/BIN") == 0);
    CHECK(35, access("ECHO.ELF", R_OK) == 0);            /* relative to it */
    errno = 0;
    CHECK(35, fchdir(fdf) == -1 && errno == ENOTDIR && getcwd(wd, sizeof wd) && strcmp(wd, "/BIN") == 0);
    errno = 0;
    CHECK(35, fchdir(999) == -1 && errno == EBADF);
    CHECK(35, chdir("/") == 0 && close(fdd) == 0 && close(fdf) == 0);
    /* a directory stat'ed before anything opened it is a directory */
    CHECK(35, stat("/SRV", &sb35) == 0 && S_ISDIR(sb35.st_mode));
    /* a seek past the end is legal and a write there leaves a gap of zeros
     * (assemblers and linkers lay files out this way) */
    int sk = open("/VAR/TMP/SEEK35.TMP", O_RDWR | O_CREAT | O_TRUNC, 0644);
    char g35[16];
    CHECK(35, sk >= 0 && write(sk, "ab", 2) == 2 && lseek(sk, 5000, SEEK_SET) == 5000 && write(sk, "c", 1) == 1);
    CHECK(35, fstat(sk, &sa35) == 0 && sa35.st_size == 5001);
    CHECK(35, pread(sk, g35, 16, 4990) == 11 && g35[0] == 0 && g35[9] == 0 && g35[10] == 'c');
    CHECK(35, lseek(sk, 9000, SEEK_SET) == 9000 && read(sk, g35, 4) == 0);
    close(sk);
    unlink("/VAR/TMP/SEEK35.TMP");

    /* 36: every open flag that is accepted has a decided meaning (see
     * OpenFlags in the kernel): exact no-ops work, refused ones are EINVAL */
    int nf = open("/BIN/ECHO.ELF", O_RDONLY | O_NOFOLLOW | O_NOATIME | O_NOCTTY | O_LARGEFILE);
    CHECK(36, nf >= 0);
    char rb[16];
    struct stat s36a, s36b;
    CHECK(36, fstat(nf, &s36a) == 0 && read(nf, rb, sizeof rb) == sizeof rb && fstat(nf, &s36b) == 0);
    CHECK(36, s36a.st_atime == s36b.st_atime);           /* O_NOATIME holds: reads change no time */
    close(nf);
    int nd = open("/BIN", O_RDONLY | O_NONBLOCK | O_DIRECTORY);   /* opendir's flags */
    CHECK(36, nd >= 0 && close(nd) == 0);
    errno = 0;
    /* a regular file never blocks: O_NONBLOCK changes nothing (as on Linux);
     * a terminal would need non-blocking reads, which M12 has not */
    int nb = open("/BIN/ECHO.ELF", O_RDONLY | O_NONBLOCK);
    CHECK(36, nb >= 0 && close(nb) == 0);
    errno = 0;
    LIMIT(36, open("/dev/tty1", O_RDWR | O_NONBLOCK) == -1 && errno == EINVAL);
    errno = 0;
    LIMIT(36, open("/BIN/ECHO.ELF", O_RDONLY | O_SYNC) == -1 && errno == EINVAL);
    errno = 0;
    LIMIT(36, open("/BIN/ECHO.ELF", O_RDONLY | O_DIRECT) == -1 && errno == EINVAL);
    int opf = open("/BIN", O_PATH | O_DIRECTORY | O_CLOEXEC);   /* a directory operand (cp, mv) */
    struct stat ops;
    CHECK(36, opf >= 0 && fstat(opf, &ops) == 0 && S_ISDIR(ops.st_mode) && fcntl(opf, F_GETFD) == FD_CLOEXEC);
    CHECK(36, fstatat(opf, "ECHO.ELF", &ops, 0) == 0 && S_ISREG(ops.st_mode));
    close(opf);
    errno = 0;
    LIMIT(36, open("/TMP", O_RDWR | O_TMPFILE, 0600) == -1 && errno == EINVAL);

    /* 37: getdents64 - count is an unsigned int and only an upper bound:
     * 0 and less than one record are EINVAL; only the bytes really written
     * must be writable (a huge count, or one running past the end of the
     * mapping, works when the entries fit - as on Linux); a fault leaves the
     * directory position where it was; /TMP lists too */
    static char dents[65536];
    errno = 0;
    CHECK(37, raw_syscall(SYS_getdents64, dfd, (long)dents, 0, 0, 0) == -EINVAL);
    CHECK(37, raw_syscall(SYS_getdents64, dfd, (long)dents, 10, 0, 0) == -EINVAL);
    CHECK(37, raw_syscall(SYS_getdents64, ffd, (long)dents, sizeof dents, 0, 0) == -ENOTDIR);
    CHECK(37, raw_syscall(SYS_getdents64, 999, (long)dents, sizeof dents, 0, 0) == -EBADF);
    int g37 = open("/BIN", O_RDONLY | O_DIRECTORY);
    CHECK(37, g37 >= 0);
    /* an invalid pointer: EFAULT, and nothing consumed - "." still comes first */
    CHECK(37, raw_syscall(SYS_getdents64, g37, 16, sizeof dents, 0, 0) == -EFAULT);
    /* a buffer of exactly one record ("." = 19 + 2 bytes, 8-aligned: 24) */
    CHECK(37, raw_syscall(SYS_getdents64, g37, (long)dents, 24, 0, 0) == 24 && strcmp(dents + 19, ".") == 0);
    CHECK(37, raw_syscall(SYS_getdents64, g37, (long)dents, 24, 0, 0) == 24 && strcmp(dents + 19, "..") == 0);
    /* the rest with a huge count (0xffffffff: more than any mapping) */
    long got37 = raw_syscall(SYS_getdents64, g37, (long)dents, 0xffffffffL, 0, 0);
    CHECK(37, got37 > 0 && strcmp(dents + 19, ".") != 0 && strcmp(dents + 19, "..") != 0);
    while (got37 > 0)
        got37 = raw_syscall(SYS_getdents64, g37, (long)dents, sizeof dents, 0, 0);
    /* end of the directory: 0, and 0 again */
    CHECK(37, got37 == 0 && raw_syscall(SYS_getdents64, g37, (long)dents, sizeof dents, 0, 0) == 0);
    close(g37);
    /* a count running past the end of the mapping: the entries fit in the
     * mapped page, so it works (the old code checked all 8192 bytes: EFAULT) */
    char *pg37 = mmap(NULL, 8192, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(37, pg37 != MAP_FAILED && munmap(pg37 + 4096, 4096) == 0);
    g37 = open("/TMP", O_RDONLY | O_DIRECTORY);    /* a short listing: always well under a page */
    CHECK(37, g37 >= 0 && raw_syscall(SYS_getdents64, g37, (long)pg37, 8192, 0, 0) > 0 && strcmp(pg37 + 19, ".") == 0);
    close(g37);
    munmap(pg37, 4096);
    int tf = open("/TMP/LISTME.TMP", O_WRONLY | O_CREAT | O_TRUNC, 0644);
    CHECK(37, tf >= 0 && close(tf) == 0);
    DIR *td = opendir("/TMP");
    CHECK(37, td != NULL);
    int saw = 0, ents = 0;
    while ((e = readdir(td)) != NULL) {
        ents++;
        if (strcmp(e->d_name, "LISTME.TMP") == 0 && e->d_type == DT_REG)
            saw = 1;
    }
    closedir(td);
    CHECK(37, saw == 1 && ents >= 3);
    unlink("/TMP/LISTME.TMP");
    CHECK(37, stat("/TMP", &s36a) == 0 && S_ISDIR(s36a.st_mode));

    /* 38: FD_CLOEXEC everywhere the same: pipe2(O_CLOEXEC) on both ends,
     * dup3(O_CLOEXEC), and dup / dup2 / F_DUPFD giving a plain fd */
    int pc[2];
    CHECK(38, pipe2(pc, O_CLOEXEC) == 0 && fcntl(pc[0], F_GETFD) == FD_CLOEXEC && fcntl(pc[1], F_GETFD) == FD_CLOEXEC);
    CHECK(38, write(pc[1], "ok", 2) == 2 && read(pc[0], rb, 2) == 2 && rb[0] == 'o');
    /* the fd table: what RLIMIT_NOFILE says is what dup2/dup3 enforce */
    struct rlimit nofile;
    CHECK(38, getrlimit(RLIMIT_NOFILE, &nofile) == 0 && nofile.rlim_cur == 4096 && nofile.rlim_max == 4096);   /* FD_LIMIT */
    int d3 = dup3(pc[0], 10, O_CLOEXEC);
    CHECK(38, d3 == 10 && fcntl(10, F_GETFD) == FD_CLOEXEC);
    CHECK(38, dup2(pc[0], 10) == 10 && fcntl(10, F_GETFD) == 0);        /* dup2: never inherits it */
    errno = 0;
    LIMIT(38, dup3(pc[0], (int)nofile.rlim_cur, 0) == -1 && errno == EBADF);   /* FD_LIMIT fds a process */
    int dd = dup(pc[0]);
    CHECK(38, dd >= 0 && fcntl(dd, F_GETFD) == 0);
    errno = 0;
    CHECK(38, dup3(pc[0], pc[0], 0) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(38, dup3(pc[0], 21, 0x4000) == -1 && errno == EINVAL);
    errno = 0;
    LIMIT(38, pipe2(pc, O_NONBLOCK) == -1 && errno == EINVAL);
    close(dd);
    close(10);
    close(pc[0]);
    close(pc[1]);
    close(dfd);
    close(ffd);

    /* 39: directories and names on FAT through LAL: mkdir(at), unlink(at)
     * (AT_REMOVEDIR), rename(at2) with RENAME_NOREPLACE, chmod - relative to
     * a directory fd as well as by absolute path */
    rmdir("/h39/sub");
    unlink("/h39/g");
    rmdir("/h39");
    CHECK(39, mkdir("/h39", 0755) == 0);
    errno = 0;
    CHECK(39, mkdir("/h39", 0755) == -1 && errno == EEXIST);
    int hd = open("/h39", O_RDONLY | O_DIRECTORY);
    CHECK(39, hd >= 0 && mkdirat(hd, "sub", 0755) == 0);
    struct stat hs;
    CHECK(39, stat("/h39/sub", &hs) == 0 && S_ISDIR(hs.st_mode));
    int hf = openat(hd, "f", O_WRONLY | O_CREAT | O_TRUNC, 0644);
    CHECK(39, hf >= 0 && write(hf, "x", 1) == 1 && close(hf) == 0);
    CHECK(39, renameat2(hd, "f", hd, "g", RENAME_NOREPLACE) == 0);
    CHECK(39, stat("/h39/g", &hs) == 0 && hs.st_size == 1 && stat("/h39/f", &hs) == -1);
    hf = open("/h39/f", O_WRONLY | O_CREAT, 0644);
    CHECK(39, hf >= 0 && close(hf) == 0);
    errno = 0;
    CHECK(39, renameat2(hd, "f", AT_FDCWD, "/h39/g", RENAME_NOREPLACE) == -1 && errno == EEXIST);
    errno = 0;
    LIMIT(39, renameat2(hd, "f", hd, "g", RENAME_EXCHANGE) == -1 && errno == EINVAL);
    CHECK(39, chmod("/h39/g", 0444) == 0 && chmod("/h39/g", 0644) == 0);
    CHECK(39, unlinkat(hd, "f", 0) == 0 && unlinkat(hd, "g", 0) == 0);
    errno = 0;
    CHECK(39, unlink("/h39/g") == -1 && errno == ENOENT);
    errno = 0;
    CHECK(39, unlinkat(hd, "sub", 0x1) == -1 && errno == EINVAL);
    CHECK(39, unlinkat(hd, "sub", AT_REMOVEDIR) == 0 && stat("/h39/sub", &hs) == -1);
    errno = 0;
    CHECK(39, unlinkat(99, "x", 0) == -1 && errno == EBADF);
    close(hd);
    CHECK(39, rmdir("/h39") == 0 && access("/h39", F_OK) == -1 && errno == ENOENT);

    unsigned long long want = ((1ULL << (HELLO_GROUPS + 1)) - 1) & ~1ULL;
    if (groups_seen != want) {
        printf("helloc: groups run %llx, expected %llx\n", groups_seen, want);
        return 99;
    }
    printf("helloc: all %d groups passed - %d checks: %d of a working feature, %d of an honest refusal\n",
           HELLO_GROUPS, checks_run, checks_run - limits_run, limits_run);
    printf("helloc: refused as not implemented (documented limits, each with its error):%s\n", limits_seen);
    return 0;
}
