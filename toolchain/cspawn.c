/* CSPAWN.ELF - the process / memory / file-system surface a native GCC needs
 *, run by `test cspawn`. Checked on Linux first. Exit 0 = every
 * group ran and passed.
 *   1  /dev/null: writes vanish, reads are EOF; a character device
 *   2  /dev/zero: reads are zeros (any size), writes are accepted
 *   3  /dev/full: writes fail ENOSPC, reads are zeros
 *   4  vfork: the child runs in the parent's memory (its write is the
 *      parent's) and the parent waits until it exits / execs
 *   5  posix_spawn (clone CLONE_VM | CLONE_VFORK): a program runs and its
 *      status comes back; a missing program is the call's ENOENT (the
 *      child's error reaches the parent through the shared memory); file
 *      actions (stdout -> /dev/null)
 *   6  wait4 / getrusage: the child's CPU time comes back; waitid (siginfo)
 *   7  big memory: a 128 MB brk heap, a 150 MB malloc, a 200 MB mmap
 *   8  the temporary directory (TMPDIR, M12: /VAR/TMP on FAT): directories,
 *      a 3 MB file, rename, unlink, rmdir
 *   9  this program's image is over 3 MB (initialized data): the loader
 *      has no 2 MB limit - the data is all there, and writable
 *  10  vfork and shared memory (M12 only): what the child maps while it
 *      borrows the parent's address space goes when it exits or execs, and
 *      never takes or overwrites the parent's own mapping
 * argv[1] = "exit" N: a child image that exits N. */
#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <spawn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/resource.h>
#include <sys/stat.h>
#include <sys/utsname.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

extern char **environ;

#define CSPAWN_GROUPS 10
static unsigned long long groups_seen;
static int checks_run;
static int on_m12;
static const char *self;
#define CHECK(n, cond) do { groups_seen |= 1ULL << (n); checks_run++; if (!(cond)) { printf("cspawn: check %d failed (line %d): %s (errno %d)\n", (n), __LINE__, #cond, errno); return (n); } } while (0)

#define BIG (3 << 20)
static unsigned char big[BIG] = { 1, 2, 3, [BIG / 2] = 0x77, [BIG - 1] = 0x5A };

/* ---------------------------------------------------------------- 1 */
static int group_null(void)
{
    char b[64];
    int fd = open("/dev/null", O_RDWR);
    CHECK(1, fd >= 0);
    CHECK(1, write(fd, "hello", 5) == 5);
    CHECK(1, read(fd, b, sizeof b) == 0);
    CHECK(1, lseek(fd, 100, SEEK_SET) == 0 || lseek(fd, 0, SEEK_CUR) == 0);
    struct stat st;
    CHECK(1, fstat(fd, &st) == 0 && S_ISCHR(st.st_mode));
    CHECK(1, stat("/dev/null", &st) == 0 && S_ISCHR(st.st_mode));
    CHECK(1, access("/dev/null", R_OK | W_OK) == 0);
    CHECK(1, close(fd) == 0);
    FILE *f = fopen("/dev/null", "w");
    CHECK(1, f != NULL && fprintf(f, "%d\n", 42) == 3 && fclose(f) == 0);
    return 0;
}

/* ---------------------------------------------------------------- 2 */
static int group_zero(void)
{
    static char b[10000];
    memset(b, 0xAA, sizeof b);
    int fd = open("/dev/zero", O_RDONLY);
    CHECK(2, fd >= 0);
    CHECK(2, read(fd, b, sizeof b) == sizeof b);
    int nz = 0;
    for (int i = 0; i < (int)sizeof b; i++)
        nz += b[i] != 0;
    CHECK(2, nz == 0);
    CHECK(2, close(fd) == 0);
    fd = open("/dev/zero", O_WRONLY);
    CHECK(2, fd >= 0 && write(fd, b, 100) == 100 && close(fd) == 0);
    /* a private mapping of /dev/zero: zero memory */
    fd = open("/dev/zero", O_RDWR);
    char *m = mmap(NULL, 8192, PROT_READ | PROT_WRITE, MAP_PRIVATE, fd, 0);
    CHECK(2, m != MAP_FAILED && m[0] == 0 && m[8191] == 0);
    m[5] = 1;
    CHECK(2, munmap(m, 8192) == 0 && close(fd) == 0);
    return 0;
}

/* ---------------------------------------------------------------- 3 */
static int group_full(void)
{
    char b[16];
    int fd = open("/dev/full", O_RDWR);
    CHECK(3, fd >= 0);
    errno = 0;
    CHECK(3, write(fd, "x", 1) == -1 && errno == ENOSPC);
    memset(b, 1, sizeof b);
    CHECK(3, read(fd, b, sizeof b) == sizeof b && b[0] == 0 && b[15] == 0);
    CHECK(3, close(fd) == 0);
    return 0;
}

/* ---------------------------------------------------------------- 4 */
static volatile int shared_word;

static int group_vfork(void)
{
    shared_word = 1;
    pid_t c = vfork();
    if (c == 0) {
        shared_word = 2;                 /* the parent's memory */
        _exit(9);
    }
    CHECK(4, c > 0);
    CHECK(4, shared_word == 2);          /* it ran first, in our memory */
    int st;
    CHECK(4, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 9);
    /* vfork + exec: the parent goes on once the new image runs */
    c = vfork();
    if (c == 0) {
        char *av[] = { (char *)self, "exit", "7", NULL };
        execve(self, av, environ);
        _exit(127);
    }
    CHECK(4, c > 0);
    CHECK(4, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 7);
    /* our memory is intact after the child's exec */
    CHECK(4, shared_word == 2 && big[0] == 1);
    return 0;
}

/* ---------------------------------------------------------------- 5 */
static int group_spawn(void)
{
    pid_t c = -1;
    int st;
    char *av[] = { (char *)self, "exit", "42", NULL };
    CHECK(5, posix_spawn(&c, self, NULL, NULL, av, environ) == 0 && c > 0);
    CHECK(5, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 42);
    /* the child's exec error is the call's result (shared memory) */
    char *nv[] = { "nope", NULL };
    c = -1;
    CHECK(5, posix_spawn(&c, "/no/such/program", NULL, NULL, nv, environ) == ENOENT);
    /* file actions run in the child: stdout -> /dev/null */
    posix_spawn_file_actions_t fa;
    CHECK(5, posix_spawn_file_actions_init(&fa) == 0);
    CHECK(5, posix_spawn_file_actions_addopen(&fa, 1, "/dev/null", O_WRONLY, 0) == 0);
    char *av2[] = { (char *)self, "exit", "3", NULL };
    CHECK(5, posix_spawn(&c, self, &fa, NULL, av2, environ) == 0);
    CHECK(5, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 3);
    posix_spawn_file_actions_destroy(&fa);
    /* several at once */
    pid_t k[4];
    for (int i = 0; i < 4; i++) {
        char code[8];
        snprintf(code, sizeof code, "%d", 10 + i);
        char *a3[] = { (char *)self, "exit", code, NULL };
        CHECK(5, posix_spawn(&k[i], self, NULL, NULL, a3, environ) == 0);
    }
    for (int i = 0; i < 4; i++)
        CHECK(5, waitpid(k[i], &st, 0) == k[i] && WIFEXITED(st) && WEXITSTATUS(st) == 10 + i);
    /* the failed spawn's child was reaped by glibc (waitid): no zombie left */
    errno = 0;
    CHECK(5, waitpid(-1, &st, WNOHANG) == -1 && errno == ECHILD);
    return 0;
}

/* ---------------------------------------------------------------- 6 */
static long now_ms(void)
{
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return t.tv_sec * 1000L + t.tv_nsec / 1000000L;
}

static int group_rusage(void)
{
    pid_t c = fork();
    if (c == 0) {
        long t0 = now_ms();
        volatile unsigned long x = 0;
        while (now_ms() - t0 < 300)
            x += 1;
        _exit(0);
    }
    CHECK(6, c > 0);
    struct rusage ru;
    memset(&ru, 0xFF, sizeof ru);
    int st;
    CHECK(6, wait4(c, &st, 0, &ru) == c && WIFEXITED(st));
    long ms = ru.ru_utime.tv_sec * 1000L + ru.ru_utime.tv_usec / 1000L
            + ru.ru_stime.tv_sec * 1000L + ru.ru_stime.tv_usec / 1000L;
    CHECK(6, ru.ru_utime.tv_usec >= 0 && ru.ru_utime.tv_usec < 1000000);
    CHECK(6, ms >= 150 && ms <= 5000);
    struct rusage rc;
    CHECK(6, getrusage(RUSAGE_CHILDREN, &rc) == 0);
    long cms = rc.ru_utime.tv_sec * 1000L + rc.ru_utime.tv_usec / 1000L
             + rc.ru_stime.tv_sec * 1000L + rc.ru_stime.tv_usec / 1000L;
    CHECK(6, cms >= ms - 20);
    CHECK(6, getrusage(RUSAGE_SELF, &rc) == 0 && rc.ru_utime.tv_sec >= 0);
    errno = 0;
    CHECK(6, getrusage(5, &rc) == -1 && errno == EINVAL);
    /* waitid: siginfo of an exited and of a killed child; WNOHANG with none */
    pid_t w = fork();
    if (w == 0)
        _exit(5);
    siginfo_t si;
    memset(&si, 0xFF, sizeof si);
    CHECK(6, w > 0 && waitid(P_PID, w, &si, WEXITED) == 0);
    CHECK(6, si.si_signo == SIGCHLD && si.si_pid == w && si.si_code == CLD_EXITED && si.si_status == 5);
    w = fork();
    if (w == 0) {
        for (;;)
            pause();
    }
    CHECK(6, w > 0 && kill(w, SIGKILL) == 0);
    memset(&si, 0, sizeof si);
    CHECK(6, waitid(P_ALL, 0, &si, WEXITED) == 0 && si.si_pid == w && si.si_code == CLD_KILLED && si.si_status == SIGKILL);
    memset(&si, 0xFF, sizeof si);
    errno = 0;
    CHECK(6, waitid(P_ALL, 0, &si, WEXITED | WNOHANG) == -1 && errno == ECHILD);
    errno = 0;
    CHECK(6, waitid(P_PID, 1, &si, 0) == -1 && errno == EINVAL);
    return 0;
}

/* ---------------------------------------------------------------- 7 */
static int group_big_memory(void)
{
    long mb = 1L << 20;
    char *b0 = sbrk(0);
    CHECK(7, b0 != (char *)-1);
    CHECK(7, sbrk(128 * mb) == b0);
    for (long o = 0; o < 128 * mb; o += mb)
        b0[o] = (char)(o / mb);
    b0[128 * mb - 1] = 0x33;
    int ok = 1;
    for (long o = 0; o < 128 * mb; o += mb)
        ok &= b0[o] == (char)(o / mb);
    CHECK(7, ok && b0[128 * mb - 1] == 0x33);
    CHECK(7, sbrk(-128 * mb) != (char *)-1 && sbrk(0) == b0);

    char *m = malloc(150 * mb);
    CHECK(7, m != NULL);
    memset(m, 0x5C, 150 * mb);
    CHECK(7, m[0] == 0x5C && m[150 * mb - 1] == 0x5C);
    free(m);

    char *p = mmap(NULL, 200 * mb, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(7, p != MAP_FAILED);
    for (long o = 0; o < 200 * mb; o += 4 * mb)
        p[o] = 1;
    p[200 * mb - 1] = 2;
    CHECK(7, p[0] == 1 && p[200 * mb - 1] == 2 && p[4096] == 0);
    CHECK(7, munmap(p, 200 * mb) == 0);
    return 0;
}

/* ---------------------------------------------------------------- 8 */
static int group_tmp(void)
{
    const char *t = getenv("TMPDIR");
    if (on_m12)
        CHECK(8, t != NULL && strcmp(t, "/VAR/TMP") == 0);
    if (t == NULL)
        t = "/tmp";
    char d[256], f[300], g[300], sub[300];
    snprintf(d, sizeof d, "%s/csXXXXXX", t);
    CHECK(8, mkdtemp(d) != NULL);
    snprintf(sub, sizeof sub, "%s/sub", d);
    CHECK(8, mkdir(sub, 0755) == 0);
    snprintf(f, sizeof f, "%s/ccAbCd.s", d);
    int fd = open(f, O_RDWR | O_CREAT | O_EXCL, 0600);
    CHECK(8, fd >= 0);
    static char chunk[65536];
    for (int i = 0; i < (int)sizeof chunk; i++)
        chunk[i] = (char)(i * 7);
    for (int i = 0; i < 48; i++)
        CHECK(8, write(fd, chunk, sizeof chunk) == sizeof chunk);   /* 3 MB */
    CHECK(8, lseek(fd, 2 * 65536 + 5, SEEK_SET) == 2 * 65536 + 5);
    char c;
    CHECK(8, read(fd, &c, 1) == 1 && c == (char)(5 * 7));
    CHECK(8, close(fd) == 0);
    snprintf(g, sizeof g, "%s/sub/ccAbCd.o", d);
    CHECK(8, rename(f, g) == 0);
    struct stat st;
    CHECK(8, stat(g, &st) == 0 && st.st_size == 48 * 65536 && stat(f, &st) == -1 && errno == ENOENT);
    /* mkstemp in it */
    char tf[320];
    snprintf(tf, sizeof tf, "%s/ccXXXXXX", sub);
    int tfd = mkstemp(tf);
    CHECK(8, tfd >= 0 && write(tfd, "x", 1) == 1 && close(tfd) == 0);
    int n = 0;
    DIR *dp = opendir(sub);
    CHECK(8, dp != NULL);
    struct dirent *e;
    while ((e = readdir(dp)) != NULL)
        if (e->d_name[0] != '.')
            n++;
    closedir(dp);
    CHECK(8, n == 2);
    CHECK(8, unlink(g) == 0 && unlink(tf) == 0);
    CHECK(8, rmdir(sub) == 0 && rmdir(d) == 0);
    CHECK(8, stat(d, &st) == -1 && errno == ENOENT);
    return 0;
}

/* ---------------------------------------------------------------- 9 */
static int group_big_image(void)
{
    CHECK(9, big[0] == 1 && big[1] == 2 && big[2] == 3);
    CHECK(9, big[BIG / 2] == 0x77 && big[BIG - 1] == 0x5A && big[BIG / 3] == 0);
    big[BIG - 2] = 9;                      /* data is writable */
    CHECK(9, big[BIG - 2] == 9);
    return 0;
}

/* ---------------------------------------------------------------- 10 */
/* M12's native ABI (int 0x80: eax = number, ecx / edx / ebx = arguments) -
 * the shared-memory calls and the kernel's invariant check */
static long m12_call(long nr, long a, long b, long c)
{
    long r;
    __asm__ volatile("int $0x80" : "=a"(r) : "a"(nr), "c"(a), "d"(b), "b"(c) : "memory");
    return (long)(int)r;                    /* eax: a 32-bit result (-1 stays -1) */
}
#define M12_GETPID 12
#define M12_SHM_CREATE 56
#define M12_SHM_DESTROY 57
#define M12_SHM_DETACH 58
#define M12_SEND_SHM 59
#define M12_RECV_SHM 60
#define M12_INVARIANTS 105            /* op PI_CHECK (0): violations now */
static int shm_sender, shm_type, shm_len;
/* the whole rax: the shm window is in the high window (-1 is
 * sign-extended) */
static long m12_recv_shm(void)
{
    long r;
    __asm__ volatile("int $0x80" : "=a"(r) : "a"((long)M12_RECV_SHM), "c"((long)&shm_sender), "d"((long)&shm_type), "b"((long)&shm_len) : "memory");
    return r;
}
/* 1 if addr cannot be read by the kernel for this process (EFAULT): no mapping there */
static int unmapped_at(long addr)
{
    int p[2];
    if (pipe(p) != 0)
        return 0;
    long w = write(p[1], (void *)addr, 1);
    int e = errno;
    close(p[0]);
    close(p[1]);
    return w == -1 && e == EFAULT;
}

static volatile long child_va;

static int group_vfork_shm(void)
{
    if (!on_m12) {
        groups_seen |= 1ULL << 10;
        return 0;
    }
    int me = (int)m12_call(M12_GETPID, 0, 0, 0);
    long p = m12_call(M12_SHM_CREATE, 4096, 0, 0);
    CHECK(10, p >= 0 && m12_call(M12_SEND_SHM, me, 1, p) == 0);
    long pva = m12_recv_shm();
    CHECK(10, pva > 0);
    *(volatile char *)pva = 0x11;
    for (int round = 0; round < 2; round++) {
        child_va = 0;
        pid_t c = vfork();
        if (c == 0) {
            /* in the parent's address space: an object of its own, mapped */
            int cme = (int)m12_call(M12_GETPID, 0, 0, 0);
            long o = m12_call(M12_SHM_CREATE, 4096, 0, 0);
            if (o >= 0 && m12_call(M12_SEND_SHM, cme, 2, o) == 0) {
                long va = m12_recv_shm();
                if (va > 0)
                    *(volatile char *)va = 0x22;
                child_va = va;
            }
            if (round == 0)
                _exit(0);
            char *av[] = { (char *)self, "exit", "0", NULL };
            execve(self, av, environ);
            _exit(127);
        }
        CHECK(10, c > 0);
        int st;
        CHECK(10, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 0);
        CHECK(10, child_va > 0 && child_va != pva);           /* not the parent's VA */
        CHECK(10, *(volatile char *)pva == 0x11);             /* the parent's mapping as it was */
        CHECK(10, unmapped_at(child_va));                     /* the child's is gone with its borrow */
        CHECK(10, m12_call(M12_INVARIANTS, 0, 0, 0) == 0);
    }
    CHECK(10, m12_call(M12_SHM_DETACH, p, 0, 0) == 0 && m12_call(M12_SHM_DESTROY, p, 0, 0) == 0);
    CHECK(10, m12_call(M12_INVARIANTS, 0, 0, 0) == 0);
    return 0;
}

int main(int argc, char **argv)
{
    if (argc >= 3 && strcmp(argv[1], "exit") == 0)
        return atoi(argv[2]);
    setvbuf(stdout, NULL, _IOLBF, 0);
    struct utsname u;
    on_m12 = uname(&u) == 0 && strstr(u.release, "m12") != NULL;
    self = on_m12 ? "/BIN/CSPAWN.ELF" : "/proc/self/exe";
    int r;
    if ((r = group_null()) != 0) return r;
    if ((r = group_zero()) != 0) return r;
    if ((r = group_full()) != 0) return r;
    if ((r = group_vfork()) != 0) return r;
    if ((r = group_spawn()) != 0) return r;
    if ((r = group_rusage()) != 0) return r;
    if ((r = group_big_memory()) != 0) return r;
    if ((r = group_tmp()) != 0) return r;
    if ((r = group_big_image()) != 0) return r;
    if ((r = group_vfork_shm()) != 0) return r;
    unsigned long long want = ((1ULL << (CSPAWN_GROUPS + 1)) - 1) & ~1ULL;
    if (groups_seen != want) {
        printf("cspawn: groups run %llx, expected %llx\n", groups_seen, want);
        return 99;
    }
    printf("cspawn: all %d groups passed - %d checks\n", CSPAWN_GROUPS, checks_run);
    return 0;
}
