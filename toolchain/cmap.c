/* CMAP.ELF - MAP_SHARED on M12's LAL (VMA shared rows,
 * Memory/PageCache.cs): anonymous shared memory across fork, shared file
 * mappings through the page cache (one frame per file page, whoever maps
 * it), write-back to the file, MAP_PRIVATE kept apart. Run by `test cmap`.
 * Checked on Linux first. Exit 0 = every group ran and passed.
 *   1  anonymous: MAP_SHARED is shared with a fork child both ways;
 *      MAP_PRIVATE is copy-on-write (each side keeps its own)
 *   2  a file mapped by two processes independently: a write through one is
 *      seen through the other; msync(MS_SYNC) puts it in the file (read())
 *   3  MAP_PRIVATE of a file in two processes: neither the other nor the
 *      file sees a private write
 *   4  two mappings of one file: munmap of one leaves the other working;
 *      after the last munmap the data reaches the file (write-back)
 *   5  a process that wrote and exited (no msync): another mapper still
 *      sees it, and the file gets it
 *   6  a file shorter than the mapping: zeros after its end in the last
 *      page, SIGBUS past it, and the file never grows
 *   7  fork with a shared file mapping: one frame for both
 *   8  robust mutex in shared memory: the owner thread's process ends
 *      (exit_group from another thread; SIGKILL from outside) - the next
 *      locker gets EOWNERDEAD (every thread's exit work runs)
 *   9  errors: PROT_WRITE on a read-only fd (EACCES, also by mprotect), a
 *      directory (ENODEV); MAP_SHARED_VALIDATE maps; nothing leaks
 *  10  80 files mapped shared (more than any fixed table): one at a time
 *      with msync, all at once unmapped in reverse - every write reaches
 *  11  whole-page fill: a 1-byte mapping holds its page, a later full
 *      mapping of the page is complete, the last page is file then zeros,
 *      MAP_PRIVATE apart, a synced shared write is what a new mapping reads
 *  12  msync ranges: valid, unmapped, part mapped, wrapping, at the top of
 *      the address space (ENOMEM), unaligned (EINVAL), lengths near LONG_MAX
 *      whose page rounding would wrap (ENOMEM, the mapping untouched)
 *  13  1088 file pages in cycles all reach their files; held at once, the
 *      mapping that does not fit the page cache is refused (ENOMEM, M12)
 *  14  four processes write one shared file at the same time
 *  15  fork while dirty: the child's msync writes the parent's byte too
 *  16  one process unmaps / exits while another still maps the page
 *  17  a failed write-back is reported (EIO) and retried - also when the
 *      kernel cannot hand the page to the server (M12: injected)
 *  18  one cache: write() seen through the mapping, the mapping through
 *      read(); truncate and unlink while mapped (the fd closed, the fd
 *      open) - no late write-back
 *  19  madvise: DONTNEED zeroes private pages (COW ones too, not the other
 *      side), keeps shared ones; hints accepted; EINVAL / ENOMEM; lengths
 *      near LONG_MAX, zero, past the user addresses: refused, page untouched
 *  20  a write while an older copy of the page is being written back is not
 *      lost (M12: PI_PC_SLOW holds the server between copy and write)
 *  21  the write-back token against wrap (M12: PI_PC_WRAP, the kernel's own
 *      entry): 32768 and 65536 changes during a write-back keep the page
 *      dirty; an older copy never cleans; at most 32767 copies in flight;
 *      an entry goes only once every copy of it is back (Forget: its slot
 *      waits for them); a completion counts once per live token - repeated,
 *      never-issued and stale tokens change nothing */
#define _GNU_SOURCE
#include <errno.h>
#include <limits.h>
#include <fcntl.h>
#include <pthread.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/stat.h>
#include <sys/sysinfo.h>
#include <sys/utsname.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

#define CMAP_GROUPS 21
static unsigned long long groups_seen;
static int checks_run;
static int on_m12;
static long PG;
static char dir[64] = "/tmp";
#define CHECK(n, cond) do { groups_seen |= 1ULL << (n); checks_run++; if (!(cond)) { printf("cmap: check %d failed (line %d): %s (errno %d)\n", (n), __LINE__, #cond, errno); return (n); } } while (0)

static void nap_ms(long ms)
{
    struct timespec t = { ms / 1000, (ms % 1000) * 1000000 };
    while (nanosleep(&t, &t) != 0 && errno == EINTR)
        ;
}

static char path_buf[128];
static const char *fpath(const char *name)
{
    snprintf(path_buf, sizeof path_buf, "%s/%s", dir, name);
    return path_buf;
}

/* a file of n bytes, every byte c */
static int make_file(const char *p, long n, int c)
{
    int fd = open(p, O_RDWR | O_CREAT | O_TRUNC, 0644);
    if (fd < 0)
        return -1;
    char b[512];
    memset(b, c, sizeof b);
    for (long done = 0; done < n; ) {
        long k = n - done < 512 ? n - done : 512;
        if (write(fd, b, k) != k)
            return -1;
        done += k;
    }
    return fd;
}

/* the file's byte at off through read() (-1 on error) */
static int file_byte(const char *p, long off)
{
    int fd = open(p, O_RDONLY);
    if (fd < 0)
        return -1;
    unsigned char c;
    int r = pread(fd, &c, 1, off) == 1 ? c : -1;
    close(fd);
    return r;
}

/* write-back after munmap / exit is asynchronous on M12: wait for it */
static int file_byte_soon(const char *p, long off, int want)
{
    for (int i = 0; i < 200; i++) {
        if (file_byte(p, off) == want)
            return 1;
        nap_ms(10);
    }
    return 0;
}

static long free_ram(void)
{
    struct sysinfo si;
    if (sysinfo(&si) != 0)
        return -1;
    return (long)si.freeram * si.mem_unit;
}

static int wait_ok(pid_t c)
{
    int st;
    return waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 0;
}

/* ---------------------------------------------------------------- 1 */
static int group_anon(void)
{
    volatile int *sh = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED | MAP_ANONYMOUS, -1, 0);
    volatile int *pv = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(1, sh != MAP_FAILED && pv != MAP_FAILED);
    CHECK(1, sh[0] == 0 && sh[100] == 0);              /* zero-filled */
    sh[0] = 11;
    pv[0] = 11;
    pid_t c = fork();
    if (c == 0) {
        int ok = sh[0] == 11 && pv[0] == 11;
        sh[1] = 22;                                     /* the parent sees this */
        pv[1] = 22;                                     /* not this */
        while (sh[2] != 33)                             /* the parent's write reaches here */
            nap_ms(1);
        _exit(ok ? 0 : 1);
    }
    while (sh[1] != 22)
        nap_ms(1);
    sh[2] = 33;
    CHECK(1, wait_ok(c));
    CHECK(1, pv[1] == 0);
    CHECK(1, munmap((void *)sh, PG) == 0 && munmap((void *)pv, PG) == 0);
    /* PROT_READ shared anon, then mprotect to RW: still shared */
    volatile char *r = mmap(NULL, 2 * PG, PROT_READ, MAP_SHARED | MAP_ANONYMOUS, -1, 0);
    CHECK(1, r != MAP_FAILED && r[PG] == 0);
    CHECK(1, mprotect((void *)r, 2 * PG, PROT_READ | PROT_WRITE) == 0);
    c = fork();
    if (c == 0) {
        r[PG + 5] = 'k';
        _exit(0);
    }
    CHECK(1, wait_ok(c) && r[PG + 5] == 'k');
    CHECK(1, munmap((void *)r, 2 * PG) == 0);
    return 0;
}

/* ---------------------------------------------------------------- 2 */
static int group_file_two(void)
{
    const char *p = fpath("cmap2.bin");
    int fd = make_file(p, 3 * PG, 'a');
    CHECK(2, fd >= 0);
    volatile char *m = mmap(NULL, 3 * PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(2, m != MAP_FAILED);
    close(fd);                                          /* the mapping outlives the fd */
    CHECK(2, m[0] == 'a' && m[3 * PG - 1] == 'a');
    int sync[2];
    CHECK(2, pipe(sync) == 0);
    pid_t c = fork();
    if (c == 0) {
        /* not the inherited mapping: an independent one, from its own open */
        munmap((void *)m, 3 * PG);
        int f2 = open(path_buf, O_RDWR);
        volatile char *m2 = mmap(NULL, 2 * PG, PROT_READ | PROT_WRITE, MAP_SHARED, f2, PG);
        if (f2 < 0 || m2 == MAP_FAILED)
            _exit(1);
        m2[7] = 'C';                                     /* file offset PG + 7 */
        char x = 'w';
        if (write(sync[1], &x, 1) != 1)
            _exit(2);
        while (m2[PG + 9] != 'P')                        /* file offset 2PG + 9, from the parent */
            nap_ms(1);
        _exit(0);
    }
    char x;
    CHECK(2, read(sync[0], &x, 1) == 1);
    CHECK(2, m[PG + 7] == 'C');                          /* seen at once, no msync */
    m[2 * PG + 9] = 'P';
    CHECK(2, wait_ok(c));
    CHECK(2, msync((void *)m, 3 * PG, MS_SYNC) == 0);
    CHECK(2, file_byte(p, PG + 7) == 'C' && file_byte(p, 2 * PG + 9) == 'P' && file_byte(p, 0) == 'a');
    errno = 0;
    CHECK(2, msync((void *)m + 1, PG, MS_SYNC) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(2, msync((void *)m, PG, MS_SYNC | MS_ASYNC) == -1 && errno == EINVAL);
    CHECK(2, msync((void *)m, PG, MS_ASYNC) == 0 && msync((void *)m, PG, MS_INVALIDATE) == 0);
    /* every flags value 0..7 - Linux's answers (the oracle run checks them
       there too): only MS_SYNC with MS_ASYNC is EINVAL, and an unknown bit;
       0 and MS_INVALIDATE alone are accepted (POSIX would refuse them, Linux
       does not - M12 answers as Linux) */
    for (int f = 0; f < 8; f++) {
        errno = 0;
        int r = msync((void *)m, PG, f);
        if ((f & 5) == 5)
            CHECK(2, r == -1 && errno == EINVAL);
        else
            CHECK(2, r == 0);
    }
    errno = 0;
    CHECK(2, msync((void *)m, PG, 8) == -1 && errno == EINVAL);
    CHECK(2, munmap((void *)m, 3 * PG) == 0);
    close(sync[0]);
    close(sync[1]);
    unlink(p);
    return 0;
}

/* ---------------------------------------------------------------- 3 */
static int group_file_private(void)
{
    const char *p = fpath("cmap3.bin");
    int fd = make_file(p, PG, 'q');
    CHECK(3, fd >= 0);
    volatile char *m = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_PRIVATE, fd, 0);
    volatile char *s = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(3, m != MAP_FAILED && s != MAP_FAILED);
    m[3] = 'X';                                          /* private: nobody else */
    CHECK(3, s[3] == 'q');
    pid_t c = fork();
    if (c == 0) {
        volatile char *m2 = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_PRIVATE, fd, 0);
        int ok = m2 != MAP_FAILED && m2[3] == 'q' && m[3] == 'X';
        m2[4] = 'Y';
        m[5] = 'Z';                                      /* the inherited private copy: its own */
        _exit(ok && s[4] == 'q' ? 0 : 1);
    }
    CHECK(3, wait_ok(c));
    CHECK(3, m[5] != 'Z' && s[4] == 'q' && s[5] == 'q');
    CHECK(3, munmap((void *)m, PG) == 0 && munmap((void *)s, PG) == 0);
    CHECK(3, file_byte(p, 3) == 'q' && file_byte(p, 4) == 'q');
    close(fd);
    unlink(p);
    return 0;
}

/* ---------------------------------------------------------------- 4 */
static int group_two_maps(void)
{
    const char *p = fpath("cmap4.bin");
    int fd = make_file(p, 2 * PG, 'm');
    CHECK(4, fd >= 0);
    volatile char *a = mmap(NULL, 2 * PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    volatile char *b = mmap(NULL, 2 * PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(4, a != MAP_FAILED && b != MAP_FAILED && a != b);
    a[10] = '1';
    CHECK(4, b[10] == '1');                              /* one frame behind both */
    CHECK(4, munmap((void *)a, 2 * PG) == 0);
    CHECK(4, b[10] == '1');
    b[PG + 20] = '2';
    CHECK(4, munmap((void *)b, 2 * PG) == 0);           /* no msync: written back anyway */
    CHECK(4, file_byte_soon(p, 10, '1') && file_byte_soon(p, PG + 20, '2'));
    close(fd);
    unlink(p);
    return 0;
}

/* ---------------------------------------------------------------- 5 */
static int group_exit_writer(void)
{
    const char *p = fpath("cmap5.bin");
    int fd = make_file(p, PG, 'e');
    CHECK(5, fd >= 0);
    volatile char *m = mmap(NULL, PG, PROT_READ, MAP_SHARED, fd, 0);
    CHECK(5, m != MAP_FAILED);
    pid_t c = fork();
    if (c == 0) {
        volatile char *w = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
        if (w == MAP_FAILED)
            _exit(1);
        w[100] = 'D';
        _exit(0);                                        /* no msync, no munmap */
    }
    CHECK(5, wait_ok(c));
    CHECK(5, m[100] == 'D');                             /* the writer is gone, its write is not */
    CHECK(5, file_byte_soon(p, 100, 'D'));
    c = fork();
    if (c == 0) {                                        /* killed instead of exiting */
        volatile char *w = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
        w[200] = 'K';
        for (;;)
            pause();
    }
    for (int i = 0; i < 300 && m[200] != 'K'; i++)
        nap_ms(5);
    CHECK(5, m[200] == 'K');
    int st;
    CHECK(5, kill(c, SIGKILL) == 0 && waitpid(c, &st, 0) == c && WIFSIGNALED(st));
    CHECK(5, file_byte_soon(p, 200, 'K'));
    CHECK(5, munmap((void *)m, PG) == 0);
    close(fd);
    unlink(p);
    return 0;
}

/* ---------------------------------------------------------------- 6 */
static int group_short_file(void)
{
    const char *p = fpath("cmap6.bin");
    int fd = make_file(p, 100, 's');
    CHECK(6, fd >= 0);
    volatile char *m = mmap(NULL, 3 * PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(6, m != MAP_FAILED);
    CHECK(6, m[99] == 's' && m[100] == 0 && m[PG - 1] == 0);
    m[200] = 'z';                                        /* past the end, same page: never written */
    CHECK(6, msync((void *)m, PG, MS_SYNC) == 0);
    struct stat sb;
    CHECK(6, fstat(fd, &sb) == 0 && sb.st_size == 100);
    pid_t c = fork();
    if (c == 0) {
        volatile char x = m[PG + 1];                     /* a page wholly past the end */
        (void)x;
        _exit(0);
    }
    int st;
    CHECK(6, waitpid(c, &st, 0) == c && WIFSIGNALED(st) && WTERMSIG(st) == SIGBUS);
    CHECK(6, munmap((void *)m, 3 * PG) == 0);
    CHECK(6, file_byte(p, 99) == 's' && file_byte(p, 100) == -1);
    close(fd);
    unlink(p);
    return 0;
}

/* ---------------------------------------------------------------- 7 */
static int group_fork_file(void)
{
    const char *p = fpath("cmap7.bin");
    int fd = make_file(p, PG, 'f');
    CHECK(7, fd >= 0);
    volatile char *m = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(7, m != MAP_FAILED);
    pid_t c = fork();
    if (c == 0) {
        m[1] = 'c';
        while (m[2] != 'p')
            nap_ms(1);
        _exit(0);
    }
    while (m[1] != 'c')
        nap_ms(1);
    m[2] = 'p';
    CHECK(7, wait_ok(c));
    CHECK(7, msync((void *)m, PG, MS_SYNC) == 0 && file_byte(p, 1) == 'c' && file_byte(p, 2) == 'p');
    CHECK(7, munmap((void *)m, PG) == 0);
    close(fd);
    unlink(p);
    return 0;
}

/* ---------------------------------------------------------------- 8 */
struct robust_area { pthread_mutex_t mx; volatile int locked; };
static struct robust_area *ra;

static void *lock_and_hold(void *arg)
{
    (void)arg;
    pthread_mutex_lock(&ra->mx);
    ra->locked = 1;
    for (;;)
        pause();
    return NULL;
}

static int robust_case(int killed)
{
    pthread_mutexattr_t at;
    pthread_mutexattr_init(&at);
    pthread_mutexattr_setpshared(&at, PTHREAD_PROCESS_SHARED);
    pthread_mutexattr_setrobust(&at, PTHREAD_MUTEX_ROBUST);
    CHECK(8, pthread_mutex_init(&ra->mx, &at) == 0);
    ra->locked = 0;
    pid_t c = fork();
    if (c == 0) {
        pthread_t t;
        pthread_create(&t, NULL, lock_and_hold, NULL);
        while (!ra->locked)
            nap_ms(1);
        if (!killed)
            _exit(3);                                    /* exit_group from main: the holder dies too */
        for (;;)
            pause();
    }
    while (!ra->locked)
        nap_ms(1);
    int st;
    if (killed)
        CHECK(8, kill(c, SIGKILL) == 0);
    CHECK(8, waitpid(c, &st, 0) == c);
    CHECK(8, pthread_mutex_lock(&ra->mx) == EOWNERDEAD);
    CHECK(8, pthread_mutex_consistent(&ra->mx) == 0 && pthread_mutex_unlock(&ra->mx) == 0);
    CHECK(8, pthread_mutex_lock(&ra->mx) == 0 && pthread_mutex_unlock(&ra->mx) == 0);
    pthread_mutex_destroy(&ra->mx);
    return 0;
}

static int group_robust(void)
{
    ra = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED | MAP_ANONYMOUS, -1, 0);
    CHECK(8, ra != MAP_FAILED);
    int r = robust_case(0);
    if (r == 0)
        r = robust_case(1);
    munmap(ra, PG);
    return r;
}

/* ---------------------------------------------------------------- 9 */
static int errors_body(void)
{
    const char *p = fpath("cmap9.bin");
    int fd = make_file(p, PG, 'r');
    CHECK(9, fd >= 0);
    close(fd);
    int ro = open(p, O_RDONLY);
    CHECK(9, ro >= 0);
    errno = 0;
    CHECK(9, mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, ro, 0) == MAP_FAILED && errno == EACCES);
    volatile char *m = mmap(NULL, PG, PROT_READ, MAP_SHARED, ro, 0);
    CHECK(9, m != MAP_FAILED && m[0] == 'r');
    errno = 0;
    CHECK(9, mprotect((void *)m, PG, PROT_READ | PROT_WRITE) == -1 && errno == EACCES);
    CHECK(9, munmap((void *)m, PG) == 0);
    volatile char *pm = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_PRIVATE, ro, 0);   /* private: fine */
    CHECK(9, pm != MAP_FAILED);
    pm[0] = 'x';
    CHECK(9, munmap((void *)pm, PG) == 0 && file_byte(p, 0) == 'r');
    int d = open(dir, O_RDONLY | O_DIRECTORY);
    CHECK(9, d >= 0);
    errno = 0;
    CHECK(9, mmap(NULL, PG, PROT_READ, MAP_SHARED, d, 0) == MAP_FAILED && errno == ENODEV);
    close(d);
    volatile char *v = mmap(NULL, PG, PROT_READ, MAP_SHARED_VALIDATE, ro, 0);   /* shared, flags checked */
    CHECK(9, v != MAP_FAILED && v[1] == 'r' && munmap((void *)v, PG) == 0);
    close(ro);
    unlink(p);
    return 0;
}

/* in a child: the parent compares free memory before it and after it is
 * reaped - a process's own page tables go only with it, a leaked frame of
 * the kernel or of the page cache stays */
static int group_errors(void)
{
    /* once unmeasured: what the file servers allocate on first use (the
     * VFS server's buffer for directory paths, ...) is not a leak */
    pid_t w = fork();
    if (w == 0)
        _exit(errors_body());
    int wst;
    CHECK(9, waitpid(w, &wst, 0) == w && WIFEXITED(wst) && WEXITSTATUS(wst) == 0);
    long m0 = free_ram();
    pid_t c = fork();
    if (c == 0)
        _exit(errors_body());
    int st;
    CHECK(9, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 0);
    long m1 = free_ram();
    printf("cmap: free memory %ld -> %ld\n", m0, m1);
    CHECK(9, !on_m12 || m1 == m0);                       /* every refused or unmapped frame came back */
    return 0;
}

/* ---------------------------------------------------------------- 10 */
/* many files: more than any fixed table of files - every one's write-back
 * reaches its file, mapped one at a time (msync) and all at once (unmapped
 * in reverse order, no msync) */
#define NFILES 80

static int group_many_files(void)
{
    char name[32];
    for (int i = 0; i < NFILES; i++) {
        snprintf(name, sizeof name, "m%02d.bin", i);
        const char *p = fpath(name);
        int fd = make_file(p, PG, '.');
        CHECK(10, fd >= 0);
        volatile char *m = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
        CHECK(10, m != MAP_FAILED);
        m[i] = (char)('A' + i % 26);
        CHECK(10, msync((void *)m, PG, MS_SYNC) == 0 && munmap((void *)m, PG) == 0);
        close(fd);
    }
    for (int i = 0; i < NFILES; i++) {
        snprintf(name, sizeof name, "m%02d.bin", i);
        CHECK(10, file_byte(fpath(name), i) == 'A' + i % 26);
    }
    volatile char *all[NFILES];
    for (int i = 0; i < NFILES; i++) {
        snprintf(name, sizeof name, "m%02d.bin", i);
        int fd = open(fpath(name), O_RDWR);
        CHECK(10, fd >= 0);
        all[i] = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
        int me = errno;
        close(fd);
        if (all[i] == MAP_FAILED)
            printf("cmap: mapping %d of %d failed, errno %d\n", i, NFILES, me);
        CHECK(10, all[i] != MAP_FAILED && all[i][i] == 'A' + i % 26);
        all[i][PG - 1 - i] = (char)('a' + i % 26);
    }
    for (int i = NFILES - 1; i >= 0; i--)
        CHECK(10, munmap((void *)all[i], PG) == 0);
    for (int i = 0; i < NFILES; i++) {
        snprintf(name, sizeof name, "m%02d.bin", i);
        const char *p = fpath(name);
        CHECK(10, file_byte_soon(p, PG - 1 - i, 'a' + i % 26) && file_byte(p, i) == 'A' + i % 26);
        unlink(p);
    }
    return 0;
}

/* ---------------------------------------------------------------- 11 */
/* a mapping is filled in whole pages: a short mapping still holds the rest
 * of its page from the file, a later longer mapping of the same page gets
 * the same full page, the last page is the file then zeros */

static int pat(long i) { return (int)((i * 7) & 0x7F) | 1; }   /* never 0 */

static int group_page_fill(void)
{
    const char *p = fpath("cmap11.bin");
    long size = 2 * PG + 100;
    int fd = open(p, O_RDWR | O_CREAT | O_TRUNC, 0644);
    CHECK(11, fd >= 0);
    static char content[2 * 4096 + 100];
    for (long i = 0; i < size; i++)
        content[i] = (char)pat(i);
    CHECK(11, size <= (long)sizeof content && write(fd, content, size) == size);
    for (int sh = 0; sh < 2; sh++) {
        int type = sh ? MAP_SHARED : MAP_PRIVATE;
        volatile char *one = mmap(NULL, 1, PROT_READ | PROT_WRITE, type, fd, 0);   /* 1 byte */
        CHECK(11, one != MAP_FAILED && one[0] == pat(0) && one[PG - 1] == pat(PG - 1));
        volatile char *full = mmap(NULL, 3 * PG, PROT_READ | PROT_WRITE, type, fd, 0);
        CHECK(11, full != MAP_FAILED);
        int ok = 1;
        for (long i = 0; i < size; i++)
            if (full[i] != pat(i)) { ok = 0; break; }
        CHECK(11, ok);                                       /* the short mapping did not cut it short */
        CHECK(11, full[2 * PG + 100] == 0 && full[3 * PG - 1] == 0);   /* past the end: zeros */
        one[5] = 'S';
        if (sh)
            CHECK(11, full[5] == 'S');                       /* one frame for both */
        else
            CHECK(11, full[5] == pat(5));                    /* private: each its own */
        CHECK(11, munmap((void *)one, 1) == 0 && munmap((void *)full, 3 * PG) == 0);
    }
    /* the shared write, once synced, is what a new private mapping reads */
    volatile char *s = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(11, s != MAP_FAILED && s[5] == 'S');
    s[6] = 'T';
    CHECK(11, msync((void *)s, PG, MS_SYNC) == 0);
    volatile char *pv = mmap(NULL, PG, PROT_READ, MAP_PRIVATE, fd, 0);
    CHECK(11, pv != MAP_FAILED && pv[6] == 'T' && file_byte(p, 6) == 'T');
    CHECK(11, munmap((void *)s, PG) == 0 && munmap((void *)pv, PG) == 0);
    close(fd);
    unlink(p);
    return 0;
}

/* ---------------------------------------------------------------- 12 */
/* msync's range: valid, unmapped, part mapped, wrapping, near the end of
 * the address space - ENOMEM for anything not wholly mapped */
static int group_msync_range(void)
{
    char *m = mmap(NULL, 3 * PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(12, m != MAP_FAILED && munmap(m + 2 * PG, PG) == 0);   /* [m, m+2PG) mapped, then a hole */
    CHECK(12, msync(m, 2 * PG, MS_SYNC) == 0 && msync(m, 1, MS_ASYNC) == 0 && msync(m, 0, MS_SYNC) == 0);
    errno = 0;
    CHECK(12, msync(m + 2 * PG, PG, MS_SYNC) == -1 && errno == ENOMEM);   /* unmapped */
    errno = 0;
    CHECK(12, msync(m + PG, 2 * PG, MS_SYNC) == -1 && errno == ENOMEM);   /* part mapped */
    errno = 0;
    CHECK(12, msync(m, (size_t)-4096, MS_SYNC) == -1 && errno == ENOMEM); /* wraps */
    errno = 0;
    CHECK(12, msync((void *)0x7ffff000UL, 2 * PG, MS_SYNC) == -1 && errno == ENOMEM);
    errno = 0;
    /* the top of M12's user pointers (1 GB): last page below, first page at
     * it, and a range ending exactly there - unmapped, so ENOMEM everywhere */
    CHECK(12, msync((void *)0x3ffff000UL, PG, MS_SYNC) == -1 && errno == ENOMEM);
    errno = 0;
    CHECK(12, msync((void *)0x40000000UL, PG, MS_SYNC) == -1 && errno == ENOMEM);
    errno = 0;
    CHECK(12, msync((void *)0x3fffe000UL, 2 * PG, MS_ASYNC) == -1 && errno == ENOMEM);
    errno = 0;
    CHECK(12, msync(m + 1, PG, MS_SYNC) == -1 && errno == EINVAL);        /* unaligned */
    /* lengths whose rounding to pages would wrap a 64-bit sum: ENOMEM, not a
     * "synced" nothing; the mapping is untouched and still syncs */
    errno = 0;
    CHECK(12, msync(m, (size_t)LONG_MAX, MS_SYNC) == -1 && errno == ENOMEM);
    errno = 0;
    CHECK(12, msync(m, (size_t)LONG_MAX - 4094, MS_ASYNC) == -1 && errno == ENOMEM);
    CHECK(12, msync(m, 2 * PG, MS_SYNC) == 0);
    CHECK(12, munmap(m, 2 * PG) == 0);
    return 0;
}

/* ---------------------------------------------------------------- 13 */
/* more file pages than the page cache starts with (1024 on M12): mapped and
 * released in cycles they all reach their files; held all at once the cache
 * grows (up to 65536 pages or a quarter of RAM - past that M12 refuses the
 * mapping that does not fit, ENOMEM, instead of losing data) */
#define BIGF 17
#define BIGP 64

static int group_many_pages(void)
{
    char name[32];
    static char buf[BIGP * 4096];
    for (int f = 0; f < BIGF; f++) {
        snprintf(name, sizeof name, "big%02d.bin", f);
        int fd = open(fpath(name), O_RDWR | O_CREAT | O_TRUNC, 0644);
        memset(buf, '-', BIGP * PG);
        CHECK(13, fd >= 0 && write(fd, buf, BIGP * PG) == BIGP * PG);
        char *m = mmap(NULL, BIGP * PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
        CHECK(13, m != MAP_FAILED);
        for (int p = 0; p < BIGP; p++)
            m[p * PG + (f % 64)] = (char)('a' + (f + p) % 26);
        CHECK(13, msync(m, BIGP * PG, MS_SYNC) == 0 && munmap(m, BIGP * PG) == 0);
        close(fd);
    }
    for (int f = 0; f < BIGF; f++) {
        snprintf(name, sizeof name, "big%02d.bin", f);
        int fd = open(fpath(name), O_RDONLY);
        CHECK(13, fd >= 0 && read(fd, buf, BIGP * PG) == BIGP * PG);
        close(fd);
        for (int p = 0; p < BIGP; p++)
            CHECK(13, buf[p * PG + (f % 64)] == 'a' + (f + p) % 26 && buf[p * PG + 100] == '-');
    }
    /* all at once */
    char *held[BIGF];
    int refused = 0;
    for (int f = 0; f < BIGF; f++) {
        snprintf(name, sizeof name, "big%02d.bin", f);
        int fd = open(fpath(name), O_RDWR);
        CHECK(13, fd >= 0);
        held[f] = mmap(NULL, BIGP * PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
        close(fd);
        if (held[f] == MAP_FAILED) {
            CHECK(13, on_m12 && errno == ENOMEM);         /* the cache is full: said so */
            refused++;
            continue;
        }
        held[f][PG + 1] = 'H';
    }
    CHECK(13, refused == 0);                              /* the cache grew past its first 1024 pages */
    for (int f = BIGF - 1; f >= 0; f--)
        if (held[f] != MAP_FAILED)
            CHECK(13, munmap(held[f], BIGP * PG) == 0);
    for (int f = 0; f < BIGF; f++) {
        snprintf(name, sizeof name, "big%02d.bin", f);
        const char *p = fpath(name);
        if (held[f] != MAP_FAILED)
            CHECK(13, file_byte_soon(p, PG + 1, 'H'));    /* every write that was mapped landed */
        else
            CHECK(13, file_byte(p, PG + 1) == '-');       /* the refused one changed nothing */
        unlink(p);
    }
    return 0;
}

/* ---------------------------------------------------------------- 14 */
/* four processes write one shared file at once, each its own bytes */
static int group_concurrent(void)
{
    const char *p = fpath("cmap14.bin");
    int fd = make_file(p, 4 * PG, '0');
    CHECK(14, fd >= 0);
    volatile char *m = mmap(NULL, 4 * PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(14, m != MAP_FAILED);
    pid_t kid[4];
    for (int k = 0; k < 4; k++) {
        kid[k] = fork();
        if (kid[k] == 0) {
            int f2 = open(path_buf, O_RDWR);
            volatile char *w = mmap(NULL, 4 * PG, PROT_READ | PROT_WRITE, MAP_SHARED, f2, 0);
            if (w == MAP_FAILED)
                _exit(1);
            for (int r = 0; r < 200; r++)
                for (int i = 0; i < 4; i++)
                    w[i * PG + k * 16 + (r % 16)] = (char)('A' + k);
            _exit(0);
        }
    }
    for (int k = 0; k < 4; k++)
        CHECK(14, wait_ok(kid[k]));
    for (int k = 0; k < 4; k++)
        for (int i = 0; i < 4; i++)
            CHECK(14, m[i * PG + k * 16] == 'A' + k && m[i * PG + k * 16 + 15] == 'A' + k);
    CHECK(14, msync((void *)m, 4 * PG, MS_SYNC) == 0);
    CHECK(14, file_byte(p, 3 * PG + 3 * 16 + 7) == 'D' && file_byte(p, 200) == '0');
    CHECK(14, munmap((void *)m, 4 * PG) == 0);
    close(fd);
    unlink(p);
    return 0;
}

/* ---------------------------------------------------------------- 15 */
/* fork while the shared page is dirty: one frame, the child's msync writes
 * the parent's unsynced byte as well */
static int group_fork_dirty(void)
{
    const char *p = fpath("cmap15.bin");
    int fd = make_file(p, PG, '_');
    CHECK(15, fd >= 0);
    volatile char *m = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(15, m != MAP_FAILED);
    m[0] = 'D';                                         /* dirty, not synced */
    pid_t c = fork();
    if (c == 0) {
        int ok = m[0] == 'D';
        m[1] = 'E';
        _exit(ok && msync((void *)m, PG, MS_SYNC) == 0 ? 0 : 1);
    }
    CHECK(15, wait_ok(c) && m[1] == 'E');
    CHECK(15, file_byte(p, 0) == 'D' && file_byte(p, 1) == 'E');
    CHECK(15, munmap((void *)m, PG) == 0);
    close(fd);
    unlink(p);
    return 0;
}

/* ---------------------------------------------------------------- 16 */
/* one process unmaps (and exits) while another still maps the page */
static int group_unmap_other(void)
{
    const char *p = fpath("cmap16.bin");
    int fd = make_file(p, PG, 'u');
    CHECK(16, fd >= 0);
    volatile char *m = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(16, m != MAP_FAILED);
    pid_t c = fork();
    if (c == 0) {
        volatile char *w = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
        w[10] = 'X';
        munmap((void *)w, PG);                          /* no msync */
        _exit(0);
    }
    CHECK(16, wait_ok(c));
    CHECK(16, m[10] == 'X');                            /* still there for the other mapper */
    m[11] = 'Y';
    CHECK(16, file_byte_soon(p, 10, 'X'));
    CHECK(16, munmap((void *)m, PG) == 0 && file_byte_soon(p, 11, 'Y'));
    close(fd);
    unlink(p);
    return 0;
}

/* ---------------------------------------------------------------- 17 */
/* a write-back that fails is reported (msync EIO) and retried (M12 only:
 * the failure is injected through the kernel's PI_PC_FAULT) */
static long m12_native(long nr, long a, long b, long c)
{
    long r;
    /* M12's native ABI: eax = number, ecx / edx / ebx = arguments 1 / 2 / 3 */
    __asm__ volatile("int $0x80" : "=a"(r) : "a"(nr), "c"(a), "d"(b), "b"(c) : "memory");
    return r;
}

static int group_wb_fail(void)
{
    if (!on_m12) {
        groups_seen |= 1ULL << 17;
        return 0;
    }
    const char *p = fpath("cmap17.bin");
    int fd = make_file(p, PG, 'w');
    CHECK(17, fd >= 0);
    volatile char *m = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(17, m != MAP_FAILED);
    m[0] = 'F';
    CHECK(17, m12_native(105 /* SYS_INVARIANTS */, 14 /* PI_PC_FAULT */, 1, 0) == 0);
    errno = 0;
    CHECK(17, msync((void *)m, PG, MS_SYNC) == -1 && errno == EIO);   /* reported */
    /* the page stays dirty in the cache: read() (one cache, group 18) sees
     * the mapping's byte, not the disk's - and the retry writes it */
    CHECK(17, file_byte(p, 0) == 'F');
    CHECK(17, msync((void *)m, PG, MS_SYNC) == 0 && file_byte(p, 0) == 'F');   /* the retry */
    /* the kernel cannot hand the page to the server (PI_PC_COPYFAIL 22: its
     * copy fails): msync must fail too, not report a write that never
     * happened (review: VOP_WBNEXT's -2 ended the write-back as a success) */
    m[0] = 'G';
    CHECK(17, m12_native(105 /* SYS_INVARIANTS */, 22 /* PI_PC_COPYFAIL */, 1, 0) == 0);
    errno = 0;
    CHECK(17, msync((void *)m, PG, MS_SYNC) == -1 && errno == EIO);
    CHECK(17, m12_native(105, 22, -1, 0) == 0);                       /* used up */
    CHECK(17, msync((void *)m, PG, MS_SYNC) == 0 && file_byte(p, 0) == 'G');   /* still dirty: written now */
    CHECK(17, munmap((void *)m, PG) == 0);
    close(fd);
    unlink(p);
    return 0;
}

/* ---------------------------------------------------------------- 20 */
/* a write that arrives while an older copy of the page is on its way to the
 * disk is not lost (M12 only: the kernel's PI_PC_SLOW holds the server between
 * its copy and the write). One thread msyncs 'A' - the server copies it and
 * waits; once the copy is taken (the injected delay is used up) the other
 * thread writes 'B' and msyncs. Its change was collected while the first
 * write-back was in flight: the first one's completion must not clean the
 * page. After both, with the page unmapped (the cache lets it go once
 * clean), the file has 'B'. */
static volatile char *race_m;
static int race_rc;

static void *race_first(void *arg)
{
    (void)arg;
    race_rc = msync((void *)race_m, PG, MS_SYNC);
    return NULL;
}

static int group_wb_race(void)
{
    if (!on_m12) {
        groups_seen |= 1ULL << 20;
        return 0;
    }
    const char *p = fpath("cmap20.bin");
    int fd = make_file(p, PG, 'r');
    CHECK(20, fd >= 0);
    race_m = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(20, race_m != MAP_FAILED);
    race_m[0] = 'A';
    CHECK(20, m12_native(105 /* SYS_INVARIANTS */, 17 /* PI_PC_SLOW */, 1, 0) == 0);
    pthread_t t;
    CHECK(20, pthread_create(&t, NULL, race_first, NULL) == 0);
    int waited = 0;                                      /* until the server took its copy of 'A' */
    while (m12_native(105, 17, -1, 0) != 0 && waited < 3000) {
        nap_ms(2);
        waited += 2;
    }
    CHECK(20, waited < 3000);
    race_m[0] = 'B';                                     /* while 'A' is on its way */
    CHECK(20, msync((void *)race_m, PG, MS_SYNC) == 0);
    CHECK(20, pthread_join(t, NULL) == 0 && race_rc == 0);
    CHECK(20, munmap((void *)race_m, PG) == 0);
    CHECK(20, file_byte_soon(p, 0, 'B'));               /* the newer write reached the disk */
    close(fd);
    unlink(p);
    return 0;
}

/* ---------------------------------------------------------------- 21 */
/* the write-back token against wrap: a 15-bit generation in the token came
 * back equal after 32768 changes and a stale write-back cleaned a changed
 * page. The kernel tests it on an entry of its own (PI_PC_WRAP): the steps
 * are its, 0 = every one held. */
static int group_wb_wrap(void)
{
    if (!on_m12) {
        groups_seen |= 1ULL << 21;
        return 0;
    }
    static char buf[16 + 4096];
    long r = m12_native(105 /* SYS_INVARIANTS */, 21 /* PI_PC_WRAP */, (long)buf, 0);
    if (r != 0)
        printf("cmap: PI_PC_WRAP step %ld failed\n", r);
    CHECK(21, r == 0);
    return 0;
}

/* ---------------------------------------------------------------- 18 */
/* one cache for mappings and read()/write(): write() is seen through a
 * mapping, a mapping's write through read(); truncate and unlink while
 * mapped leave no late write-back behind */
static int group_coherent(void)
{
    const char *p = fpath("cmap18.bin");
    int fd = make_file(p, 2 * PG, 'c');
    CHECK(18, fd >= 0);
    volatile char *m = mmap(NULL, 2 * PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(18, m != MAP_FAILED);
    CHECK(18, pwrite(fd, "WRITE", 5, PG + 10) == 5);
    CHECK(18, memcmp((const char *)m + PG + 10, "WRITE", 5) == 0);   /* write() -> mapping */
    m[20] = 'M';
    char b[4] = { 0 };
    CHECK(18, pread(fd, b, 1, 20) == 1 && b[0] == 'M');            /* mapping -> read() */
    CHECK(18, msync((void *)m, 2 * PG, MS_SYNC) == 0);
    CHECK(18, pread(fd, b, 1, PG + 10) == 1 && b[0] == 'W');        /* both on disk */
    /* truncate while mapped: the mapping's later writes never land */
    m[30] = 'Z';
    int t = open(p, O_RDWR | O_TRUNC);
    CHECK(18, t >= 0 && write(t, "new", 3) == 3);
    close(t);
    struct stat sb;
    CHECK(18, munmap((void *)m, 2 * PG) == 0);
    nap_ms(300);                                         /* any write-back would be done */
    if (stat(p, &sb) != 0 || sb.st_size != 3 || file_byte(p, 0) != 'n' || file_byte(p, 2) != 'w')
        printf("cmap: after truncate: size %ld, bytes %d %d %d\n", (long)sb.st_size,
               file_byte(p, 0), file_byte(p, 2), file_byte(p, 30));
    CHECK(18, stat(p, &sb) == 0 && sb.st_size == 3 && file_byte(p, 0) == 'n' && file_byte(p, 2) == 'w');
    close(fd);
    /* unlink while mapped: a new file (maybe in the same clusters) stays intact */
    fd = make_file(p, PG, 'o');
    volatile char *u = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(18, u != MAP_FAILED);
    u[0] = 'S';
    close(fd);
    CHECK(18, unlink(p) == 0);
    const char *q = fpath("cmap18b.bin");
    int fd2 = make_file(q, PG, 'q');
    CHECK(18, fd2 >= 0);
    close(fd2);
    CHECK(18, munmap((void *)u, PG) == 0);
    nap_ms(300);
    CHECK(18, file_byte(q, 0) == 'q');                  /* no stale write-back into it */
    unlink(q);
    /* unlink while mapped AND open: the file lives on - mapping, msync, fd -
     * until the close; the mapping keeps its bytes until the munmap, and a
     * new file (maybe in the same clusters) never gets them */
    char pu[128], qu[128], q2[128];                      /* (fpath has one buffer) */
    snprintf(pu, sizeof pu, "%s", fpath("cmap18d.bin"));
    snprintf(qu, sizeof qu, "%s", fpath("cmap18e.bin"));
    snprintf(q2, sizeof q2, "%s", fpath("cmap18f.bin"));
    p = pu;
    q = qu;
    fd = make_file(p, PG, 'r');
    u = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    CHECK(18, u != MAP_FAILED);
    CHECK(18, unlink(p) == 0);
    CHECK(18, fstat(fd, &sb) == 0 && sb.st_nlink == 0 && sb.st_size == PG);
    fd2 = make_file(q, PG, 'q');
    CHECK(18, fd2 >= 0);
    u[0] = 'S';
    CHECK(18, msync((void *)u, PG, MS_SYNC) == 0);
    char r1 = 0;
    CHECK(18, pread(fd, &r1, 1, 0) == 1 && r1 == 'S');
    CHECK(18, pwrite(fd, "W", 1, 1) == 1 && u[1] == 'W');
    CHECK(18, file_byte(q, 0) == 'q' && file_byte(q, 1) == 'q');
    u[2] = 'T';                                          /* dirty at the close */
    close(fd);
    CHECK(18, u[0] == 'S' && u[1] == 'W' && u[2] == 'T' && u[3] == 'r');
    int fd3 = make_file(q2, PG, 'x');                    /* takes the freed clusters */
    CHECK(18, fd3 >= 0);
    close(fd3);
    u[3] = 'U';
    CHECK(18, munmap((void *)u, PG) == 0);
    nap_ms(300);
    CHECK(18, file_byte(q, 0) == 'q' && file_byte(q2, 0) == 'x' && file_byte(q2, 2) == 'x' && file_byte(q2, 3) == 'x');
    close(fd2);
    unlink(q);
    unlink(q2);
    return 0;
}

/* ---------------------------------------------------------------- 19 */
/* madvise (glibc's malloc and coreutils ask for it): DONTNEED zeroes private
 * pages - also COW-shared ones, without touching the other side - and keeps
 * shared ones; hints are accepted; bad input refused */
static int group_madvise(void)
{
    char *p = mmap(NULL, 2 * PG, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    char *s = mmap(NULL, PG, PROT_READ | PROT_WRITE, MAP_SHARED | MAP_ANONYMOUS, -1, 0);
    CHECK(19, p != MAP_FAILED && s != MAP_FAILED);
    p[0] = 'a';
    p[PG] = 'b';
    s[0] = 's';
    pid_t c = fork();                                  /* p is COW-shared now */
    if (c == 0) {
        nap_ms(100);
        _exit(p[0] == 'a' && p[PG] == 'b' ? 0 : 1);   /* the parent's DONTNEED is not ours */
    }
    CHECK(19, madvise(p, 2 * PG, MADV_DONTNEED) == 0 && p[0] == 0 && p[PG] == 0);
    CHECK(19, wait_ok(c));
    p[0] = 'c';
    CHECK(19, madvise(p, PG, MADV_DONTNEED) == 0 && p[0] == 0);   /* a page only we own */
    CHECK(19, madvise(s, PG, MADV_DONTNEED) == 0 && s[0] == 's');   /* shared: kept */
    CHECK(19, madvise(p, 2 * PG, MADV_WILLNEED) == 0 && madvise(p, PG, MADV_NORMAL) == 0
              && madvise(p, PG, MADV_SEQUENTIAL) == 0 && madvise(p, PG, MADV_RANDOM) == 0);
    errno = 0;
    CHECK(19, madvise(p + 1, PG, MADV_DONTNEED) == -1 && errno == EINVAL);
    errno = 0;
    CHECK(19, madvise(p, PG, 999) == -1 && errno == EINVAL);
    /* lengths whose rounding to pages would wrap a 64-bit sum, zero, and a
     * range past the end of the user addresses: refused, the page untouched
     * (a DONTNEED that ran would read back as 0). M12 only for the huge
     * lengths: Linux 6.18 does not refuse them first - it zaps every mapping
     * from p on (the process's own libraries and data) and then fails */
    p[0] = 'q';
    if (on_m12) {
        errno = 0;
        CHECK(19, madvise(p, (size_t)LONG_MAX, MADV_DONTNEED) == -1 && errno == EINVAL && p[0] == 'q');
        errno = 0;
        CHECK(19, madvise(p, (size_t)LONG_MAX - 4094, MADV_DONTNEED) == -1 && errno == EINVAL && p[0] == 'q');
        errno = 0;
        CHECK(19, madvise((void *)0x3ffff000UL, 2 * PG, MADV_DONTNEED) == -1 && errno == ENOMEM && p[0] == 'q');
    }
    CHECK(19, madvise(p, 0, MADV_DONTNEED) == 0 && p[0] == 'q');
    CHECK(19, munmap(p + PG, PG) == 0);
    errno = 0;
    CHECK(19, madvise(p, 2 * PG, MADV_DONTNEED) == -1 && errno == ENOMEM);   /* a hole */
    CHECK(19, munmap(p, PG) == 0 && munmap(s, PG) == 0);
    return 0;
}

int main(void)
{
    setvbuf(stdout, NULL, _IOLBF, 0);
    PG = sysconf(_SC_PAGESIZE);
    struct utsname u;
    on_m12 = uname(&u) == 0 && strstr(u.release, "m12") != NULL;
    if (on_m12)
        strcpy(dir, "/cmapd");                          /* FAT (write-back by file identity) */
    mkdir(dir, 0755);
    int r;
    if ((r = group_anon()) != 0) return r;
    if ((r = group_file_two()) != 0) return r;
    if ((r = group_file_private()) != 0) return r;
    if ((r = group_two_maps()) != 0) return r;
    if ((r = group_exit_writer()) != 0) return r;
    if ((r = group_short_file()) != 0) return r;
    if ((r = group_fork_file()) != 0) return r;
    if ((r = group_robust()) != 0) return r;
    if ((r = group_errors()) != 0) return r;
    if ((r = group_many_files()) != 0) return r;
    if ((r = group_page_fill()) != 0) return r;
    if ((r = group_msync_range()) != 0) return r;
    if ((r = group_many_pages()) != 0) return r;
    if ((r = group_concurrent()) != 0) return r;
    if ((r = group_fork_dirty()) != 0) return r;
    if ((r = group_unmap_other()) != 0) return r;
    if ((r = group_wb_fail()) != 0) return r;
    if ((r = group_coherent()) != 0) return r;
    if ((r = group_madvise()) != 0) return r;
    if ((r = group_wb_race()) != 0) return r;
    if ((r = group_wb_wrap()) != 0) return r;
    if (on_m12)
        rmdir(dir);
    unsigned long long want = ((1ULL << (CMAP_GROUPS + 1)) - 1) & ~1ULL;
    if (groups_seen != want) {
        printf("cmap: groups run %llx, expected %llx\n", groups_seen, want);
        return 99;
    }
    printf("cmap: all %d groups passed - %d checks\n", CMAP_GROUPS, checks_run);
    return 0;
}
