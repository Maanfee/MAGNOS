/* CTHREAD.ELF - real threads on M12's LAL: glibc's pthreads
 * (clone CLONE_VM|CLONE_THREAD|..., futex, set_robust_list, TLS through
 * arch_prctl / CLONE_SETTLS). Run by `test cthread`. Exit 0 = every group
 * ran and passed; otherwise the failing group's number (its line printed).
 *   1  create / join: results, distinct tids, getpid = the group, gettid
 *   2  TLS: __thread variables and errno, one copy per thread
 *   3  mutex: a contended counter stays exact, trylock, recursive
 *   4  condition variables: a bounded queue (wait / signal / broadcast),
 *      timedwait times out with ETIMEDOUT
 *   5  termination: pthread_exit values, detached threads, a thread's exit
 *      closes nothing (the fd table and memory are the process's)
 *   6  futex directly: EAGAIN, ETIMEDOUT (relative and absolute), wake
 *      counts, EFAULT, EINVAL
 *   7  robust mutex: its owner dies -> EOWNERDEAD, consistent, usable again
 *   8  signals: pthread_kill reaches that thread, per-thread masks,
 *      a handler shared by the whole group
 *   9  process exit: exit() from a thread ends every thread with its
 *      status; a fatal signal kills the group; main's pthread_exit lets the
 *      others finish; memory comes back after create/join cycles
 *  10  FUTEX_REQUEUE / CMP_REQUEUE: woken + requeued, requeued wake only
 *      from the second address, a failed compare moves nothing
 *  11  futex addresses: unmapped, read-only (private ok, shared EFAULT),
 *      outside user space, no waiter
 *  12  process- vs thread-directed signals: kill() once to a thread that
 *      does not block it (or pending for the process), tgkill stays with its
 *      thread, kill(-pgid) once per multithreaded process
 *  13  thread stacks: exactly its mapping above a guard page; on M12 the
 *      stacks clone refuses (0, unmapped, read-only, kernel); threads until
 *      the process table is full (EAGAIN), then creation works again
 *  14  set_tid_address, WAIT_BITSET selective wakes and absolute timeouts
 *      (REALTIME and MONOTONIC), pthread_exit deep in a call chain, join of a
 *      detached thread (EINVAL), 40 rounds x 6 create/join
 *  15  clone's tid pointers that cannot be written: EFAULT, nothing created
 *      (M12 only)
 *  16  copy-on-write under threads: after fork, threads of the child write
 *      one page at the same moment, page after page (on SMP their faults
 *      race: the second must find the copy made and just retry)
 *  ...
 *  21  SIGTSTP with different masks: one thread that does not block it
 *      takes it, then all four stop (the one blocking it too), SIGCONT
 *      resumes all four; all blocking it: nothing stops, pending for the
 *      process until one unblocks it */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <linux/futex.h>
#include <pthread.h>
#include <sched.h>
#include <signal.h>
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/syscall.h>
#include <sys/sysinfo.h>
#include <sys/utsname.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

#define CTHREAD_GROUPS 21
static unsigned long long groups_seen;
static int checks_run;
static int on_m12;
#define CHECK(n, cond) do { groups_seen |= 1ULL << (n); checks_run++; if (!(cond)) { printf("cthread: check %d failed (line %d): %s (errno %d)\n", (n), __LINE__, #cond, errno); return (n); } } while (0)

static pid_t gettid_(void) { return (pid_t)syscall(SYS_gettid); }

static long futex(atomic_int *addr, int op, int val, const struct timespec *ts, int *addr2, int val3)
{
    return syscall(SYS_futex, addr, op, val, ts, addr2, val3);
}

static void nap_ms(long ms)
{
    struct timespec t = { ms / 1000, (ms % 1000) * 1000000 };
    while (nanosleep(&t, &t) != 0 && errno == EINTR)
        ;
}

/* ---------------------------------------------------------------- 1 */

struct job { int from, to; long sum; pid_t tid, pid; };
static pthread_barrier_t all_alive;   /* tids are unique among LIVE threads */

static void *summer(void *arg)
{
    struct job *j = arg;
    long s = 0;
    for (int i = j->from; i < j->to; i++)
        s += i;
    j->sum = s;
    j->tid = gettid_();
    j->pid = getpid();
    pthread_barrier_wait(&all_alive);
    return (void *)(long)(j->to - j->from);
}

static int group_create(void)
{
    enum { N = 4 };
    pthread_t th[N];
    struct job jobs[N];
    CHECK(1, pthread_barrier_init(&all_alive, NULL, N + 1) == 0);
    for (int i = 0; i < N; i++) {
        jobs[i].from = i * 1000;
        jobs[i].to = (i + 1) * 1000;
        CHECK(1, pthread_create(&th[i], NULL, summer, &jobs[i]) == 0);
    }
    pthread_barrier_wait(&all_alive);               /* all N exist at once now */
    long total = 0;
    for (int i = 0; i < N; i++) {
        void *ret = NULL;
        CHECK(1, pthread_join(th[i], &ret) == 0 && (long)ret == 1000);
        total += jobs[i].sum;
        CHECK(1, jobs[i].pid == getpid() && jobs[i].tid != getpid() && jobs[i].tid > 0);
        for (int k = 0; k < i; k++)
            CHECK(1, jobs[k].tid != jobs[i].tid);
    }
    CHECK(1, total == 3999L * 4000 / 2);
    CHECK(1, gettid_() == getpid());                  /* the main thread is the leader */
    return 0;
}

/* ---------------------------------------------------------------- 2 */

static __thread int tls_val = 5;
static __thread char tls_buf[64];

static void *tls_worker(void *arg)
{
    long k = (long)arg;
    int ok = tls_val == 5;                            /* the initial image, per thread */
    tls_val = (int)(100 + k);
    snprintf(tls_buf, sizeof tls_buf, "thread %ld", k);
    errno = 0;
    if (write(-1, "", 0) != -1 || errno != EBADF)     /* errno is per thread too */
        ok = 0;
    nap_ms(20);
    ok = ok && tls_val == 100 + k && strcmp(tls_buf, "thread") > 0 && tls_buf[7] == (char)('0' + k);
    return (void *)(long)ok;
}

static int group_tls(void)
{
    pthread_t th[3];
    tls_val = 42;
    errno = 0;
    for (long k = 0; k < 3; k++)
        CHECK(2, pthread_create(&th[k], NULL, tls_worker, (void *)k) == 0);
    for (int k = 0; k < 3; k++) {
        void *ok;
        CHECK(2, pthread_join(th[k], &ok) == 0 && (long)ok == 1);
    }
    CHECK(2, tls_val == 42 && errno == 0);           /* main's own copies untouched */
    return 0;
}

/* ---------------------------------------------------------------- 3 */

static pthread_mutex_t mtx = PTHREAD_MUTEX_INITIALIZER;
static long counter;

static void *incrementer(void *arg)
{
    long n = (long)arg;
    for (long i = 0; i < n; i++) {
        pthread_mutex_lock(&mtx);
        long c = counter;
        if ((i & 255) == 0)
            sched_yield();                            /* inside the lock: contention */
        counter = c + 1;
        pthread_mutex_unlock(&mtx);
    }
    return NULL;
}

static void *try_from_other(void *arg)
{
    pthread_mutex_t *m = arg;
    return (void *)(long)pthread_mutex_trylock(m);
}

static int group_mutex(void)
{
    enum { N = 4, PER = 5000 };
    pthread_t th[N];
    counter = 0;
    for (int i = 0; i < N; i++)
        CHECK(3, pthread_create(&th[i], NULL, incrementer, (void *)(long)PER) == 0);
    for (int i = 0; i < N; i++)
        CHECK(3, pthread_join(th[i], NULL) == 0);
    CHECK(3, counter == (long)N * PER);

    CHECK(3, pthread_mutex_lock(&mtx) == 0);
    pthread_t t;
    void *r;
    CHECK(3, pthread_create(&t, NULL, try_from_other, &mtx) == 0 && pthread_join(t, &r) == 0 && (long)r == EBUSY);
    CHECK(3, pthread_mutex_unlock(&mtx) == 0);

    pthread_mutexattr_t a;
    pthread_mutex_t rm;
    pthread_mutexattr_init(&a);
    pthread_mutexattr_settype(&a, PTHREAD_MUTEX_RECURSIVE);
    CHECK(3, pthread_mutex_init(&rm, &a) == 0);
    CHECK(3, pthread_mutex_lock(&rm) == 0 && pthread_mutex_lock(&rm) == 0);
    CHECK(3, pthread_create(&t, NULL, try_from_other, &rm) == 0 && pthread_join(t, &r) == 0 && (long)r == EBUSY);
    CHECK(3, pthread_mutex_unlock(&rm) == 0 && pthread_mutex_unlock(&rm) == 0);
    CHECK(3, pthread_create(&t, NULL, try_from_other, &rm) == 0 && pthread_join(t, &r) == 0 && (long)r == 0);
    return 0;
}

/* ---------------------------------------------------------------- 4 */

enum { QCAP = 4, ITEMS = 200 };
static int queue[QCAP], qhead, qcount, qdone;
static pthread_mutex_t qm = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t not_empty = PTHREAD_COND_INITIALIZER, not_full = PTHREAD_COND_INITIALIZER;

static void *producer(void *arg)
{
    (void)arg;
    for (int i = 1; i <= ITEMS; i++) {
        pthread_mutex_lock(&qm);
        while (qcount == QCAP)
            pthread_cond_wait(&not_full, &qm);
        queue[(qhead + qcount) % QCAP] = i;
        qcount++;
        pthread_cond_signal(&not_empty);
        pthread_mutex_unlock(&qm);
    }
    pthread_mutex_lock(&qm);
    qdone = 1;
    pthread_cond_broadcast(&not_empty);
    pthread_mutex_unlock(&qm);
    return NULL;
}

static void *consumer(void *arg)
{
    long sum = 0;
    (void)arg;
    for (;;) {
        pthread_mutex_lock(&qm);
        while (qcount == 0 && !qdone)
            pthread_cond_wait(&not_empty, &qm);
        if (qcount == 0 && qdone) {
            pthread_mutex_unlock(&qm);
            break;
        }
        sum += queue[qhead];
        qhead = (qhead + 1) % QCAP;
        qcount--;
        pthread_cond_signal(&not_full);
        pthread_mutex_unlock(&qm);
    }
    return (void *)sum;
}

static int group_cond(void)
{
    pthread_t p, c1, c2;
    CHECK(4, pthread_create(&c1, NULL, consumer, NULL) == 0);
    CHECK(4, pthread_create(&c2, NULL, consumer, NULL) == 0);
    CHECK(4, pthread_create(&p, NULL, producer, NULL) == 0);
    void *s1, *s2;
    CHECK(4, pthread_join(p, NULL) == 0 && pthread_join(c1, &s1) == 0 && pthread_join(c2, &s2) == 0);
    CHECK(4, (long)s1 + (long)s2 == (long)ITEMS * (ITEMS + 1) / 2);

    pthread_mutex_t m = PTHREAD_MUTEX_INITIALIZER;
    pthread_cond_t cv = PTHREAD_COND_INITIALIZER;
    struct timespec t0, dl, t1;
    clock_gettime(CLOCK_REALTIME, &t0);
    dl = t0;
    dl.tv_nsec += 80000000;
    if (dl.tv_nsec >= 1000000000) { dl.tv_sec++; dl.tv_nsec -= 1000000000; }
    pthread_mutex_lock(&m);
    CHECK(4, pthread_cond_timedwait(&cv, &m, &dl) == ETIMEDOUT);
    pthread_mutex_unlock(&m);
    clock_gettime(CLOCK_REALTIME, &t1);
    long ms = (t1.tv_sec - t0.tv_sec) * 1000 + (t1.tv_nsec - t0.tv_nsec) / 1000000;
    CHECK(4, ms >= 70 && ms < 2000);
    return 0;
}

/* ---------------------------------------------------------------- 5 */

static int shared_fd = -1;
static char *shared_mem;

static void *exiter(void *arg)
{
    shared_fd = open(on_m12 ? "/TMP/CTHREAD.TMP" : "/tmp/CTHREAD.TMP", O_RDWR | O_CREAT | O_TRUNC, 0644);
    if (write(shared_fd, "from a thread", 13) != 13)
        pthread_exit((void *)1L);
    shared_mem = malloc(4096);
    strcpy(shared_mem, "heap of the group");
    pthread_exit((void *)(long)arg);                  /* not a return: pthread_exit */
}

static atomic_int detached_ran;

static void *detached(void *arg)
{
    (void)arg;
    atomic_fetch_add(&detached_ran, 1);
    return NULL;
}

static int group_exit(void)
{
    pthread_t t;
    void *v;
    CHECK(5, pthread_create(&t, NULL, exiter, (void *)77L) == 0 && pthread_join(t, &v) == 0 && (long)v == 77);
    char b[16] = { 0 };
    CHECK(5, shared_fd >= 0 && lseek(shared_fd, 0, SEEK_SET) == 0 && read(shared_fd, b, 13) == 13 && strcmp(b, "from a thread") == 0);
    CHECK(5, close(shared_fd) == 0);
    unlink(on_m12 ? "/TMP/CTHREAD.TMP" : "/tmp/CTHREAD.TMP");   /* /TMP (RamFS) holds 8 files: leave none */
    CHECK(5, strcmp(shared_mem, "heap of the group") == 0);
    free(shared_mem);

    pthread_attr_t a;
    pthread_attr_init(&a);
    pthread_attr_setdetachstate(&a, PTHREAD_CREATE_DETACHED);
    for (int i = 0; i < 3; i++)
        CHECK(5, pthread_create(&t, &a, detached, NULL) == 0);
    for (int i = 0; i < 100 && atomic_load(&detached_ran) < 3; i++)
        nap_ms(10);
    CHECK(5, atomic_load(&detached_ran) == 3);

    int p[2];
    CHECK(5, pipe(p) == 0);                           /* a thread reads the main thread's pipe */
    CHECK(5, write(p[1], "pp", 2) == 2);
    return 0;
}

/* ---------------------------------------------------------------- 6 */

static atomic_int fword;
static atomic_int woken_count;

static void *futex_waiter(void *arg)
{
    (void)arg;
    long r = futex(&fword, FUTEX_WAIT_PRIVATE, 0, NULL, NULL, 0);
    if (r == 0)
        atomic_fetch_add(&woken_count, 1);
    return NULL;
}

static int group_futex(void)
{
    atomic_store(&fword, 1);
    errno = 0;
    CHECK(6, futex(&fword, FUTEX_WAIT_PRIVATE, 0, NULL, NULL, 0) == -1 && errno == EAGAIN);
    struct timespec rel = { 0, 50000000 };
    errno = 0;
    CHECK(6, futex(&fword, FUTEX_WAIT_PRIVATE, 1, &rel, NULL, 0) == -1 && errno == ETIMEDOUT);
    struct timespec abs;
    clock_gettime(CLOCK_MONOTONIC, &abs);
    abs.tv_nsec += 30000000;
    if (abs.tv_nsec >= 1000000000) { abs.tv_sec++; abs.tv_nsec -= 1000000000; }
    errno = 0;
    CHECK(6, futex(&fword, FUTEX_WAIT_BITSET_PRIVATE, 1, &abs, NULL, FUTEX_BITSET_MATCH_ANY) == -1 && errno == ETIMEDOUT);
    errno = 0;
    CHECK(6, futex((atomic_int *)16, FUTEX_WAIT_PRIVATE, 0, NULL, NULL, 0) == -1 && errno == EFAULT);
    errno = 0;
    CHECK(6, futex((atomic_int *)((char *)&fword + 1), FUTEX_WAIT_PRIVATE, 0, NULL, NULL, 0) == -1 && errno == EINVAL);
    CHECK(6, futex(&fword, FUTEX_WAKE_PRIVATE, 5, NULL, NULL, 0) == 0);   /* nobody waits */

    atomic_store(&fword, 0);
    atomic_store(&woken_count, 0);
    pthread_t th[3];
    for (int i = 0; i < 3; i++)
        CHECK(6, pthread_create(&th[i], NULL, futex_waiter, NULL) == 0);
    nap_ms(100);                                      /* all three are waiting */
    CHECK(6, futex(&fword, FUTEX_WAKE_PRIVATE, 2, NULL, NULL, 0) == 2);
    nap_ms(50);
    CHECK(6, atomic_load(&woken_count) == 2);
    CHECK(6, futex(&fword, FUTEX_WAKE_PRIVATE, 10, NULL, NULL, 0) == 1);
    for (int i = 0; i < 3; i++)
        CHECK(6, pthread_join(th[i], NULL) == 0);
    CHECK(6, atomic_load(&woken_count) == 3);
    return 0;
}

/* ---------------------------------------------------------------- 7 */

static pthread_mutex_t robust;

static void *die_holding(void *arg)
{
    (void)arg;
    pthread_mutex_lock(&robust);
    return NULL;                                      /* ends with the lock held */
}

static int group_robust(void)
{
    pthread_mutexattr_t a;
    pthread_mutexattr_init(&a);
    pthread_mutexattr_setrobust(&a, PTHREAD_MUTEX_ROBUST);
    CHECK(7, pthread_mutex_init(&robust, &a) == 0);
    pthread_t t;
    CHECK(7, pthread_create(&t, NULL, die_holding, NULL) == 0 && pthread_join(t, NULL) == 0);
    CHECK(7, pthread_mutex_lock(&robust) == EOWNERDEAD);
    CHECK(7, pthread_mutex_consistent(&robust) == 0);
    CHECK(7, pthread_mutex_unlock(&robust) == 0);
    CHECK(7, pthread_mutex_lock(&robust) == 0 && pthread_mutex_unlock(&robust) == 0);
    return 0;
}

/* ---------------------------------------------------------------- 8 */

static volatile pid_t handler_tid;
static volatile int handler_hits;
static atomic_int sig_ready, sig_go;

static void on_usr1(int sig)
{
    (void)sig;
    handler_tid = gettid_();
    handler_hits++;
}

static void *sig_target(void *arg)
{
    (void)arg;
    atomic_store(&sig_ready, 1);
    while (!atomic_load(&sig_go))
        nap_ms(5);
    return (void *)(long)gettid_();
}

static void *blocks_usr2(void *arg)
{
    (void)arg;
    sigset_t m, cur;
    sigemptyset(&m);
    sigaddset(&m, SIGUSR2);
    pthread_sigmask(SIG_BLOCK, &m, NULL);
    pthread_sigmask(SIG_BLOCK, NULL, &cur);
    return (void *)(long)sigismember(&cur, SIGUSR2);
}

static int group_signals(void)
{
    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_usr1;
    CHECK(8, sigaction(SIGUSR1, &sa, NULL) == 0);     /* one handler for the whole group */
    pthread_t t;
    atomic_store(&sig_ready, 0);
    atomic_store(&sig_go, 0);
    CHECK(8, pthread_create(&t, NULL, sig_target, NULL) == 0);
    while (!atomic_load(&sig_ready))
        nap_ms(5);
    CHECK(8, pthread_kill(t, SIGUSR1) == 0);
    nap_ms(50);
    atomic_store(&sig_go, 1);
    void *tid;
    CHECK(8, pthread_join(t, &tid) == 0);
    CHECK(8, handler_hits == 1 && handler_tid == (pid_t)(long)tid && handler_tid != getpid());

    void *blocked;
    CHECK(8, pthread_create(&t, NULL, blocks_usr2, NULL) == 0 && pthread_join(t, &blocked) == 0 && (long)blocked == 1);
    sigset_t cur;
    CHECK(8, pthread_sigmask(SIG_BLOCK, NULL, &cur) == 0 && sigismember(&cur, SIGUSR2) == 0);   /* main's mask its own */
    signal(SIGUSR1, SIG_DFL);
    return 0;
}

/* ---------------------------------------------------------------- 9 */

static void *exit_whole(void *arg)
{
    (void)arg;
    nap_ms(20);
    exit(7);
}

static void *sleeper(void *arg)
{
    (void)arg;
    for (;;)
        nap_ms(1000);
    return NULL;
}

static void *finish_late(void *arg)
{
    (void)arg;
    nap_ms(80);
    printf("cthread: the last thread finishes after main's pthread_exit\n");
    fflush(stdout);
    return NULL;
}

static void *raise_term(void *arg)
{
    (void)arg;
    nap_ms(20);
    kill(getpid(), SIGTERM);
    for (;;)
        nap_ms(1000);
    return NULL;
}

static long free_ram(void)
{
    struct sysinfo si;
    if (sysinfo(&si) != 0)
        return -1;
    return (long)si.freeram * si.mem_unit;
}

static void *nop_thread(void *arg)
{
    return arg;
}

static void cycle_threads(int n)
{
    for (int i = 0; i < n; i++) {
        pthread_t t;
        if (pthread_create(&t, NULL, nop_thread, NULL) == 0)
            pthread_join(t, NULL);
    }
}

static int group_process(void)
{
    int st;
    pid_t c = fork();
    if (c == 0) {
        pthread_t a, b;
        pthread_create(&a, NULL, sleeper, NULL);
        pthread_create(&b, NULL, exit_whole, NULL);
        for (;;)
            nap_ms(1000);
    }
    CHECK(9, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 7);

    c = fork();
    if (c == 0) {
        pthread_t a, b;
        pthread_create(&a, NULL, sleeper, NULL);
        pthread_create(&b, NULL, raise_term, NULL);
        for (;;)
            nap_ms(1000);
    }
    CHECK(9, waitpid(c, &st, 0) == c && WIFSIGNALED(st) && WTERMSIG(st) == SIGTERM);

    c = fork();
    if (c == 0) {
        pthread_t a;
        pthread_create(&a, NULL, finish_late, NULL);
        pthread_exit(NULL);                           /* the process lives on */
    }
    CHECK(9, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 0);

    c = fork();
    if (c == 0) {                                     /* the parent kills a threaded child */
        pthread_t a;
        pthread_create(&a, NULL, sleeper, NULL);
        for (;;)
            nap_ms(1000);
    }
    nap_ms(50);
    CHECK(9, kill(c, SIGKILL) == 0 && waitpid(c, &st, 0) == c && WIFSIGNALED(st) && WTERMSIG(st) == SIGKILL);

    cycle_threads(4);
    long m0 = free_ram();
    cycle_threads(30);
    long m1 = free_ram();
    printf("cthread: free memory %ld -> %ld after 30 create/join cycles\n", m0, m1);
    CHECK(9, m0 > 0 && (!on_m12 || m1 == m0));
    return 0;
}

/* ---------------------------------------------------------------- 10 */
/* FUTEX_REQUEUE / FUTEX_CMP_REQUEUE: return woken + requeued; the requeued
 * waiters wake only from the second address */

static atomic_int fa, fb;
static atomic_int rq_woken;

static void *rq_waiter(void *arg)
{
    (void)arg;
    if (futex(&fa, FUTEX_WAIT_PRIVATE, 0, NULL, NULL, 0) == 0)
        atomic_fetch_add(&rq_woken, 1);
    return NULL;
}

static int requeue_case(int cmp)
{
    atomic_store(&fa, 0);
    atomic_store(&fb, 0);
    atomic_store(&rq_woken, 0);
    pthread_t th[3];
    for (int i = 0; i < 3; i++)
        CHECK(10, pthread_create(&th[i], NULL, rq_waiter, NULL) == 0);
    nap_ms(100);                                      /* all three wait on fa */
    long r;
    if (cmp) {
        errno = 0;
        CHECK(10, futex(&fa, FUTEX_CMP_REQUEUE_PRIVATE, 1, (struct timespec *)2L, (int *)&fb, 1) == -1 && errno == EAGAIN);
        nap_ms(30);
        CHECK(10, atomic_load(&rq_woken) == 0);       /* the compare failed: nothing moved */
        r = futex(&fa, FUTEX_CMP_REQUEUE_PRIVATE, 1, (struct timespec *)2L, (int *)&fb, 0);
    } else
        r = futex(&fa, FUTEX_REQUEUE_PRIVATE, 1, (struct timespec *)2L, (int *)&fb, 0);
    CHECK(10, r == 3);                                /* 1 woken + 2 requeued */
    nap_ms(50);
    CHECK(10, atomic_load(&rq_woken) == 1);
    CHECK(10, futex(&fa, FUTEX_WAKE_PRIVATE, 10, NULL, NULL, 0) == 0);   /* none left on fa */
    nap_ms(30);
    CHECK(10, atomic_load(&rq_woken) == 1);
    CHECK(10, futex(&fb, FUTEX_WAKE_PRIVATE, 10, NULL, NULL, 0) == 2);   /* the requeued two */
    for (int i = 0; i < 3; i++)
        CHECK(10, pthread_join(th[i], NULL) == 0);
    CHECK(10, atomic_load(&rq_woken) == 3);
    return 0;
}

static int group_requeue(void)
{
    int r = requeue_case(0);
    if (r == 0)
        r = requeue_case(1);
    return r;
}

/* ---------------------------------------------------------------- 11 */
/* futex addresses (Linux get_futex_key): outside user space EFAULT; a shared
 * futex needs a mapped page (read-only is fine); a private FUTEX_WAKE on an
 * unmapped word finds nobody (0); a valid word without waiters 0 */

static int group_futex_addr(void)
{
    long pg = sysconf(_SC_PAGESIZE);
    atomic_int *gone = mmap(NULL, pg, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(11, gone != MAP_FAILED && munmap(gone, pg) == 0);
    CHECK(11, futex(gone, FUTEX_WAKE_PRIVATE, 1, NULL, NULL, 0) == 0);
    errno = 0;
    CHECK(11, futex(gone, FUTEX_WAKE, 1, NULL, NULL, 0) == -1 && errno == EFAULT);
    errno = 0;
    CHECK(11, futex(gone, FUTEX_WAIT_PRIVATE, 0, NULL, NULL, 0) == -1 && errno == EFAULT);
    atomic_int *ro = mmap(NULL, pg, PROT_READ, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(11, ro != MAP_FAILED);
    /* read-only anonymous memory: a private futex is only an address (it
     * waits - the word is readable); a shared one needs a writable page */
    CHECK(11, futex(ro, FUTEX_WAKE_PRIVATE, 1, NULL, NULL, 0) == 0);
    struct timespec t20 = { 0, 20000000 };
    errno = 0;
    CHECK(11, futex(ro, FUTEX_WAIT_PRIVATE, 0, &t20, NULL, 0) == -1 && errno == ETIMEDOUT);
    errno = 0;
    CHECK(11, futex(ro, FUTEX_WAKE, 1, NULL, NULL, 0) == -1 && errno == EFAULT);
    errno = 0;
    CHECK(11, futex(ro, FUTEX_WAIT, 0, &t20, NULL, 0) == -1 && errno == EFAULT);
    atomic_int *kern = (atomic_int *)0xffff800000000000UL;                             /* aligned, not user */
    errno = 0;
    CHECK(11, futex(kern, FUTEX_WAKE_PRIVATE, 1, NULL, NULL, 0) == -1 && errno == EFAULT);
    errno = 0;
    CHECK(11, futex(kern, FUTEX_WAKE, 1, NULL, NULL, 0) == -1 && errno == EFAULT);
    atomic_int ok = 0;
    CHECK(11, futex(&ok, FUTEX_WAKE_PRIVATE, 1, NULL, NULL, 0) == 0 && futex(&ok, FUTEX_WAKE, 1, NULL, NULL, 0) == 0);
    errno = 0;
    CHECK(11, futex(&ok, FUTEX_REQUEUE_PRIVATE, 1, (struct timespec *)1L, (int *)kern, 0) == -1 && errno == EFAULT);
    errno = 0;
    CHECK(11, futex(&ok, FUTEX_REQUEUE, 1, (struct timespec *)1L, (int *)gone, 0) == -1 && errno == EFAULT);
    munmap(ro, pg);
    return 0;
}

/* ---------------------------------------------------------------- 12 */
/* process-directed (kill, kill(-pgid)) vs thread-directed (tgkill) signals:
 * a kill() is delivered once, to a thread that does not block it, or stays
 * pending for the process until one unblocks it; tgkill stays with its thread */

static atomic_int u1_hits;
static atomic_int u1_tid;
static atomic_int w_block[2], w_acked[2], w_stop;
static atomic_int w_tid[2];

static void on_u1(int sig)
{
    (void)sig;
    atomic_store(&u1_tid, gettid_());
    atomic_fetch_add(&u1_hits, 1);
}

static void *u1_worker(void *arg)
{
    int me = (int)(long)arg;
    atomic_store(&w_tid[me], gettid_());
    int cur = 0;
    while (!atomic_load(&w_stop)) {
        int want = atomic_load(&w_block[me]);
        if (want != cur) {
            sigset_t s;
            sigemptyset(&s);
            sigaddset(&s, SIGUSR1);
            pthread_sigmask(want ? SIG_BLOCK : SIG_UNBLOCK, &s, NULL);
            cur = want;
        }
        atomic_store(&w_acked[me], cur);
        nap_ms(2);
    }
    return NULL;
}

static void set_worker_block(int me, int b)
{
    atomic_store(&w_block[me], b);
    while (atomic_load(&w_acked[me]) != b)
        nap_ms(1);
}

static void main_block(int b)
{
    sigset_t s;
    sigemptyset(&s);
    sigaddset(&s, SIGUSR1);
    pthread_sigmask(b ? SIG_BLOCK : SIG_UNBLOCK, &s, NULL);
}

#define XCHECK(cond) do { if (!(cond)) { printf("cthread: [12] line %d: %s (hits %d)\n", __LINE__, #cond, atomic_load(&u1_hits)); _exit(1); } } while (0)

/* one child process, three threads: the cases above; exit 0 = all held */
static void signal_model_child(void)
{
    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_u1;
    sigaction(SIGUSR1, &sa, NULL);
    pthread_t w[2];
    for (int i = 0; i < 2; i++)
        pthread_create(&w[i], NULL, u1_worker, (void *)(long)i);
    while (!atomic_load(&w_tid[0]) || !atomic_load(&w_tid[1]))
        nap_ms(1);
    pid_t me = gettid_();
    /* a: kill(pid): exactly one delivery */
    kill(getpid(), SIGUSR1);
    nap_ms(60);
    XCHECK(atomic_load(&u1_hits) == 1);
    /* b: the leader blocks it - another thread takes it */
    main_block(1);
    kill(getpid(), SIGUSR1);
    nap_ms(60);
    XCHECK(atomic_load(&u1_hits) == 2 && atomic_load(&u1_tid) != me);
    /* c: every thread blocks it - pending for the process; the first to
     * unblock takes it */
    set_worker_block(0, 1);
    set_worker_block(1, 1);
    kill(getpid(), SIGUSR1);
    nap_ms(60);
    sigset_t pend;
    sigpending(&pend);
    XCHECK(atomic_load(&u1_hits) == 2 && sigismember(&pend, SIGUSR1));
    set_worker_block(0, 0);
    nap_ms(60);
    XCHECK(atomic_load(&u1_hits) == 3 && atomic_load(&u1_tid) == atomic_load(&w_tid[0]));
    /* d: tgkill to a thread that blocks it: stays with that thread */
    set_worker_block(0, 1);
    main_block(0);
    syscall(SYS_tgkill, getpid(), atomic_load(&w_tid[1]), SIGUSR1);
    nap_ms(60);
    XCHECK(atomic_load(&u1_hits) == 3);               /* not the unblocked leader */
    set_worker_block(1, 0);
    nap_ms(60);
    XCHECK(atomic_load(&u1_hits) == 4 && atomic_load(&u1_tid) == atomic_load(&w_tid[1]));
    atomic_store(&w_stop, 1);
    for (int i = 0; i < 2; i++)
        pthread_join(w[i], NULL);
    _exit(0);
}

/* a member of a group: three threads, counts SIGUSR1 deliveries; its exit
 * status is the count */
static void pg_member(int ready_w)
{
    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_u1;
    sigaction(SIGUSR1, &sa, NULL);
    pthread_t w[2];
    for (int i = 0; i < 2; i++)
        pthread_create(&w[i], NULL, u1_worker, (void *)(long)i);
    while (!atomic_load(&w_tid[0]) || !atomic_load(&w_tid[1]))
        nap_ms(1);
    if (write(ready_w, "r", 1) != 1)
        _exit(90);
    for (int i = 0; i < 150 && atomic_load(&u1_hits) == 0; i++)
        nap_ms(2);
    nap_ms(100);                                      /* a second delivery would show now */
    _exit(atomic_load(&u1_hits));
}

static int group_sigmodel(void)
{
    int st;
    pid_t c = fork();
    if (c == 0)
        signal_model_child();
    CHECK(12, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 0);

    int rp[2];
    CHECK(12, pipe(rp) == 0);
    pid_t a = fork();
    if (a == 0) {
        setpgid(0, 0);
        pg_member(rp[1]);
    }
    CHECK(12, setpgid(a, a) == 0 || errno == EACCES);  /* either side may set it first */
    pid_t b = fork();
    if (b == 0) {
        setpgid(0, a);
        pg_member(rp[1]);
    }
    CHECK(12, setpgid(b, a) == 0 || errno == EACCES);
    char x[2];
    CHECK(12, read(rp[0], x, 1) == 1 && read(rp[0], x + 1, 1) == 1);
    CHECK(12, getpgid(a) == a && getpgid(b) == a);
    CHECK(12, kill(-a, SIGUSR1) == 0);
    CHECK(12, waitpid(a, &st, 0) == a && WIFEXITED(st) && WEXITSTATUS(st) == 1);
    CHECK(12, waitpid(b, &st, 0) == b && WIFEXITED(st) && WEXITSTATUS(st) == 1);
    close(rp[0]);
    close(rp[1]);
    return 0;
}

/* ---------------------------------------------------------------- 13 */
/* thread stacks: one exactly the size of its own mapping (a guard page
 * below), and on M12 the stacks clone refuses up front (Linux accepts them
 * and the thread dies of SIGSEGV on first use - not run there); then threads
 * until the process table is full: EAGAIN, nothing leaked, creation works
 * again */

static void *stack_user(void *arg)
{
    volatile char buf[8192];
    for (int i = 0; i < (int)sizeof buf; i += 512)
        buf[i] = (char)i;
    return (void *)(long)(buf[512] + (long)arg);
}

static void *idle_until(void *arg)
{
    while (!atomic_load((atomic_int *)arg))
        nap_ms(5);
    return NULL;
}

static int group_stacks(void)
{
    long pg = sysconf(_SC_PAGESIZE);
    size_t sz = 64 * 1024;
    char *m = mmap(NULL, sz + pg, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(13, m != MAP_FAILED && mprotect(m, pg, PROT_NONE) == 0);       /* guard page */
    pthread_attr_t at;
    pthread_attr_init(&at);
    CHECK(13, pthread_attr_setstack(&at, m + pg, sz) == 0);
    pthread_t t;
    void *res;
    CHECK(13, pthread_create(&t, &at, stack_user, (void *)1L) == 0 && pthread_join(t, &res) == 0);
    CHECK(13, (long)res == 1 + (char)512);
    pthread_attr_destroy(&at);
    munmap(m, sz + pg);

    if (on_m12) {
        long fl = CLONE_VM | CLONE_FS | CLONE_FILES | CLONE_SIGHAND | CLONE_THREAD | CLONE_SYSVSEM;
        errno = 0;
        CHECK(13, syscall(SYS_clone, fl, 0L, NULL, NULL, 0L) == -1 && errno == EINVAL);   /* the caller's stack */
        char *gone = mmap(NULL, pg, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
        munmap(gone, pg);
        errno = 0;
        CHECK(13, syscall(SYS_clone, fl, gone + pg, NULL, NULL, 0L) == -1 && errno == EFAULT);
        char *ro = mmap(NULL, pg, PROT_READ, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
        errno = 0;
        CHECK(13, syscall(SYS_clone, fl, ro + pg, NULL, NULL, 0L) == -1 && errno == EFAULT);
        munmap(ro, pg);
        errno = 0;
        CHECK(13, syscall(SYS_clone, fl, 0xffff800000001000L, NULL, NULL, 0L) == -1 && errno == EFAULT);
        errno = 0;
        CHECK(13, syscall(SYS_clone, fl & ~CLONE_SIGHAND, 0x7ff000L, NULL, NULL, 0L) == -1 && errno == EINVAL);
    }

    return 0;
}

/* ---------------------------------------------------------------- 16 */
/* copy-on-write under threads: after fork every page of cow_area is
 * copy-on-write in the child. COW_THREADS threads of the child write one
 * page at the same moment, page after page: one CPU makes the copy while
 * the others' faults wait for it, and those must then simply retry (M12
 * killed the process there - group 12 died of it once on 8 CPUs). */
#define COW_PAGES 64
#define COW_THREADS 6
static char cow_area[COW_PAGES * 4096] __attribute__((aligned(4096)));
static atomic_int cow_go, cow_done;

static void *cow_writer(void *arg)
{
    int id = (int)(long)arg;
    for (int p = 0; p < COW_PAGES; p++) {
        while (atomic_load(&cow_go) <= p)
            sched_yield();                         /* (on as many CPUs, it returns at once) */
        cow_area[p * 4096 + id * 8] = (char)(id + 1);
        atomic_fetch_add(&cow_done, 1);
    }
    return NULL;
}

static void cow_child(void)
{
    pthread_t w[COW_THREADS];
    atomic_store(&cow_go, 0);
    atomic_store(&cow_done, 0);
    for (int i = 0; i < COW_THREADS; i++)
        if (pthread_create(&w[i], NULL, cow_writer, (void *)(long)i) != 0)
            _exit(3);
    for (int p = 0; p < COW_PAGES; p++) {
        atomic_store(&cow_go, p + 1);              /* every writer at page p at once */
        while (atomic_load(&cow_done) < (p + 1) * COW_THREADS)
            sched_yield();
    }
    for (int i = 0; i < COW_THREADS; i++)
        pthread_join(w[i], NULL);
    for (int p = 0; p < COW_PAGES; p++)
        for (int i = 0; i < COW_THREADS; i++)
            if (cow_area[p * 4096 + i * 8] != (char)(i + 1))
                _exit(4);
    _exit(0);
}

static int group_cow_race(void)
{
    for (int round = 0; round < 4; round++) {
        memset(cow_area, round, sizeof cow_area);   /* the parent's own frames: copy-on-write after fork */
        pid_t c = fork();
        CHECK(16, c >= 0);
        if (c == 0)
            cow_child();
        int st;
        CHECK(16, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 0);
        CHECK(16, cow_area[4096 + 8] == (char)round);   /* the child's writes stayed its own */
    }
    return 0;
}

/* threads until creation fails (part of group 13, run last: it uses up what
   bounds threads - the mmap window and the process's VMA rows (they grow up to
   VMA_LIMIT 1024; a thread stack is two) - and glibc keeps the joined threads' stacks mapped in its
   stack cache, so nothing after it in this process could map anything) */
static int group_fill(void)
{
    pthread_attr_t at;
    pthread_t t;
    void *res;
    static atomic_int release;
    atomic_store(&release, 0);
    pthread_attr_init(&at);
    static pthread_t many[1100];
    int n = 0, err = 0;
    while (n < 1100) {
        err = pthread_create(&many[n], &at, idle_until, &release);
        if (err != 0)
            break;
        n++;
    }
    printf("cthread: %d threads until pthread_create failed (%d)\n", n, err);
    if (on_m12)
        /* not the slots (SLOT_LIMIT 1024) bind first: a thread's stack is two VMA
           rows (stack + guard, up to VMA_LIMIT 1024 rows) in a 256 MB mmap
           window - EAGAIN from glibc (it was the 24-slot table: 9, then the
           fixed 64 rows: ~30) */
        CHECK(13, n > 16 && n < 1024 && (err == EAGAIN || err == ENOMEM));
    atomic_store(&release, 1);
    for (int i = 0; i < n; i++)
        CHECK(13, pthread_join(many[i], NULL) == 0);
    CHECK(13, pthread_create(&t, &at, stack_user, (void *)2L) == 0 && pthread_join(t, &res) == 0);
    pthread_attr_destroy(&at);           /* (memory: glibc keeps joined stacks cached - group 9 checks it) */
    return 0;
}

/* ---------------------------------------------------------------- 14 */
/* threads and futex in depth: set_tid_address, WAIT_BITSET selective wakes
 * and absolute timeouts on both clocks, pthread_exit from deep inside,
 * detached threads, and a create/join stress */

static atomic_int bw, bw_got[2];

static void *bits_waiter(void *arg)
{
    int which = (int)(long)arg;
    if (futex(&bw, FUTEX_WAIT_BITSET_PRIVATE, 0, NULL, NULL, 1 << which) == 0)
        atomic_store(&bw_got[which], 1);
    return NULL;
}

static void deep_exit(int depth)
{
    if (depth == 0)
        pthread_exit((void *)77L);
    deep_exit(depth - 1);
}

static void *exits_deep(void *arg)
{
    (void)arg;
    deep_exit(20);
    return NULL;
}

static atomic_long stress_sum;

static void *adder(void *arg)
{
    atomic_fetch_add(&stress_sum, (long)arg);
    return arg;
}

static int group_depth(void)
{
    /* set_tid_address returns the caller's tid */
    static int dummy;
    CHECK(14, syscall(SYS_set_tid_address, &dummy) == gettid_());

    /* WAIT_BITSET: a wake for bit 1 wakes only the bit-1 waiter */
    atomic_store(&bw, 0);
    atomic_store(&bw_got[0], 0);
    atomic_store(&bw_got[1], 0);
    pthread_t b0, b1;
    CHECK(14, pthread_create(&b0, NULL, bits_waiter, (void *)0L) == 0 && pthread_create(&b1, NULL, bits_waiter, (void *)1L) == 0);
    nap_ms(80);
    CHECK(14, futex(&bw, FUTEX_WAKE_BITSET_PRIVATE, 10, NULL, NULL, 1 << 1) == 1);
    nap_ms(40);
    CHECK(14, atomic_load(&bw_got[1]) == 1 && atomic_load(&bw_got[0]) == 0);
    CHECK(14, futex(&bw, FUTEX_WAKE_BITSET_PRIVATE, 10, NULL, NULL, FUTEX_BITSET_MATCH_ANY) == 1);
    CHECK(14, pthread_join(b0, NULL) == 0 && pthread_join(b1, NULL) == 0 && atomic_load(&bw_got[0]) == 1);

    /* absolute deadlines on CLOCK_REALTIME and CLOCK_MONOTONIC */
    struct timespec t0, dl;
    clock_gettime(CLOCK_REALTIME, &dl);
    dl.tv_nsec += 40000000;
    if (dl.tv_nsec >= 1000000000) { dl.tv_sec++; dl.tv_nsec -= 1000000000; }
    clock_gettime(CLOCK_MONOTONIC, &t0);
    errno = 0;
    CHECK(14, futex(&bw, FUTEX_WAIT_BITSET_PRIVATE | FUTEX_CLOCK_REALTIME, 0, &dl, NULL, FUTEX_BITSET_MATCH_ANY) == -1 && errno == ETIMEDOUT);
    struct timespec t1;
    clock_gettime(CLOCK_MONOTONIC, &t1);
    long waited = (t1.tv_sec - t0.tv_sec) * 1000 + (t1.tv_nsec - t0.tv_nsec) / 1000000;
    CHECK(14, waited >= 20 && waited < 2000);
    clock_gettime(CLOCK_MONOTONIC, &dl);
    dl.tv_sec -= 1;                                           /* already past */
    errno = 0;
    CHECK(14, futex(&bw, FUTEX_WAIT_BITSET_PRIVATE, 0, &dl, NULL, FUTEX_BITSET_MATCH_ANY) == -1 && errno == ETIMEDOUT);
    errno = 0;
    CHECK(14, futex(&bw, FUTEX_WAIT_BITSET_PRIVATE, 0, NULL, NULL, 0) == -1 && errno == EINVAL);   /* empty bitset */

    /* pthread_exit from 20 calls deep; joining a detached thread */
    pthread_t t;
    void *res;
    CHECK(14, pthread_create(&t, NULL, exits_deep, NULL) == 0 && pthread_join(t, &res) == 0 && (long)res == 77);
    pthread_attr_t at;
    pthread_attr_init(&at);
    pthread_attr_setdetachstate(&at, PTHREAD_CREATE_DETACHED);
    CHECK(14, pthread_create(&t, &at, adder, (void *)0L) == 0);
    pthread_attr_destroy(&at);
    CHECK(14, pthread_join(t, NULL) == EINVAL);
    nap_ms(20);

    /* stress: 40 rounds of 6 threads, every one joined and counted */
    atomic_store(&stress_sum, 0);
    long want = 0;
    for (int r = 0; r < 40; r++) {
        pthread_t th[6];
        int made = 0;
        for (int i = 0; i < 6; i++) {
            if (pthread_create(&th[i], NULL, adder, (void *)(long)(i + 1)) != 0)
                break;
            made++;
            want += i + 1;
        }
        for (int i = 0; i < made; i++) {
            void *v;
            CHECK(14, pthread_join(th[i], &v) == 0 && (long)v == i + 1);
        }
        CHECK(14, made == 6);
    }
    CHECK(14, atomic_load(&stress_sum) == want);
    return 0;
}

/* ---------------------------------------------------------------- 15 */
/* clone's tid pointers (M12 only - Linux ignores a failed write there and
 * starts the thread anyway): one that cannot be written fails the clone with
 * EFAULT and creates nothing */

static int group_clone_tid(void)
{
    if (!on_m12) {
        groups_seen |= 1ULL << 15;
        return 0;
    }
    long pg = sysconf(_SC_PAGESIZE);
    long fl = CLONE_VM | CLONE_FS | CLONE_FILES | CLONE_SIGHAND | CLONE_THREAD | CLONE_SYSVSEM;
    char *stk = mmap(NULL, 4 * pg, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    int *ro = mmap(NULL, pg, PROT_READ, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    int *gone = mmap(NULL, pg, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(15, stk != MAP_FAILED && ro != MAP_FAILED && gone != MAP_FAILED && munmap(gone, pg) == 0);
    struct sysinfo s0, s1;
    CHECK(15, sysinfo(&s0) == 0);
    errno = 0;
    CHECK(15, syscall(SYS_clone, fl | CLONE_PARENT_SETTID, stk + 4 * pg, ro, NULL, 0L) == -1 && errno == EFAULT);
    errno = 0;
    CHECK(15, syscall(SYS_clone, fl | CLONE_PARENT_SETTID, stk + 4 * pg, gone, NULL, 0L) == -1 && errno == EFAULT);
    errno = 0;
    CHECK(15, syscall(SYS_clone, fl | CLONE_CHILD_SETTID, stk + 4 * pg, NULL, ro, 0L) == -1 && errno == EFAULT);
    errno = 0;
    CHECK(15, syscall(SYS_clone, fl | CLONE_CHILD_CLEARTID, stk + 4 * pg, NULL, gone, 0L) == -1 && errno == EFAULT);
    CHECK(15, sysinfo(&s1) == 0 && s1.procs == s0.procs);   /* no thread was made */
    pthread_t t;
    CHECK(15, pthread_create(&t, NULL, nop_thread, NULL) == 0 && pthread_join(t, NULL) == 0);
    munmap(stk, 4 * pg);
    munmap(ro, pg);
    return 0;
}

/* ---------------------------------------------------------------- 17 */
/* shared memory and threads (M12 only, native ABI): an attach is the
 * address space's - a thread that maps one and exits leaves it to its group
 * (the others use it, detach it); an object a thread creates is the
 * process's. Keyed by the thread's own slot they stayed on it after its
 * exit - for the next process to get that slot. */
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
#define M12_SIGACTION_EX 101          /* act = { handler, flags, mask } (32-bit) */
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

static volatile int shm_go;
static volatile long shm_seen_va;
static volatile long shm_made;
static volatile pid_t shm_tid;

static void *shm_taker(void *arg)
{
    (void)arg;
    shm_tid = gettid_();
    while (!shm_go)
        sched_yield();
    long va = m12_recv_shm();              /* main sent it: queued for this thread */
    if (va > 0)
        *(volatile char *)va = 0x5A;
    shm_seen_va = va;
    shm_made = m12_call(M12_SHM_CREATE, 4096, 0, 0);
    return NULL;
}

static int group_shm(void)
{
    if (!on_m12) {
        groups_seen |= 1ULL << 17;
        return 0;
    }
    long h = m12_call(M12_SHM_CREATE, 8192, 0, 0);
    CHECK(17, h >= 0);
    pthread_t t;
    shm_go = 0;
    shm_tid = 0;
    CHECK(17, pthread_create(&t, NULL, shm_taker, NULL) == 0);
    while (shm_tid == 0)
        sched_yield();
    CHECK(17, m12_call(M12_SEND_SHM, shm_tid, 3, h) == 0);
    shm_go = 1;
    CHECK(17, pthread_join(t, NULL) == 0);
    long va = shm_seen_va;
    CHECK(17, va > 0 && shm_type == 3 && shm_len == 8192);
    CHECK(17, *(volatile char *)va == 0x5A);          /* the group's mapping outlives the thread */
    CHECK(17, m12_call(M12_INVARIANTS, 0, 0, 0) == 0); /* nothing left on the dead thread's slot */
    CHECK(17, m12_call(M12_SHM_DETACH, h, 0, 0) == 0); /* main detaches the thread's attach */
    CHECK(17, unmapped_at(va));
    CHECK(17, shm_made >= 0 && m12_call(M12_SHM_DESTROY, shm_made, 0, 0) == 0);   /* the process's object */
    CHECK(17, m12_call(M12_SHM_DESTROY, h, 0, 0) == 0);
    CHECK(17, m12_call(M12_INVARIANTS, 0, 0, 0) == 0);
    return 0;
}

/* ---------------------------------------------------------------- 18 */
/* a read / write blocked on a pipe whose buffer another thread unmaps:
 * the call comes back (EFAULT, or what was written so far) when the other
 * side moves - it is never left waiting for good (checked on Linux first) */
static int bpipe[2];
static char *bmap;
static volatile long bres;
static volatile int berr;
static volatile int bstarted;

static void *blocked_reader(void *arg)
{
    (void)arg;
    bstarted = 1;
    bres = read(bpipe[0], bmap, 100);
    berr = errno;
    return NULL;
}

static void *blocked_writer(void *arg)
{
    long total = (long)arg;
    bstarted = 1;
    bres = write(bpipe[1], bmap, total);
    berr = errno;
    return NULL;
}

/* 1 if t ended within ms */
static int joined_within(pthread_t t, long ms)
{
    struct timespec ts;
    clock_gettime(CLOCK_REALTIME, &ts);
    ts.tv_sec += ms / 1000;
    ts.tv_nsec += (ms % 1000) * 1000000L;
    if (ts.tv_nsec >= 1000000000L) {
        ts.tv_sec++;
        ts.tv_nsec -= 1000000000L;
    }
    return pthread_timedjoin_np(t, NULL, &ts) == 0;
}

static int group_pipe_unmap(void)
{
    long pg = sysconf(_SC_PAGESIZE);
    /* the reader */
    CHECK(18, pipe(bpipe) == 0);
    bmap = mmap(NULL, pg, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(18, bmap != MAP_FAILED);
    pthread_t t;
    bstarted = 0;
    CHECK(18, pthread_create(&t, NULL, blocked_reader, NULL) == 0);
    while (!bstarted)
        sched_yield();
    nap_ms(50);                                   /* in its read, blocked */
    CHECK(18, munmap(bmap, pg) == 0);
    CHECK(18, write(bpipe[1], "x", 1) == 1);
    CHECK(18, joined_within(t, 5000));            /* it came back */
    CHECK(18, bres == -1 && berr == EFAULT);
    char c;
    CHECK(18, read(bpipe[0], &c, 1) == 1 && c == 'x');    /* nothing was consumed */
    close(bpipe[0]);
    close(bpipe[1]);
    /* the writer: more than the pipe holds (M12 4 KB, Linux 64 KB) */
    long total = 256 * 1024;
    CHECK(18, pipe(bpipe) == 0);
    bmap = mmap(NULL, total, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(18, bmap != MAP_FAILED);
    memset(bmap, 'w', total);
    bstarted = 0;
    CHECK(18, pthread_create(&t, NULL, blocked_writer, (void *)total) == 0);
    while (!bstarted)
        sched_yield();
    nap_ms(50);                                   /* the pipe full, the rest waiting */
    CHECK(18, munmap(bmap, total) == 0);
    static char drain[64 * 1024];
    long got = 0;
    int fl = fcntl(bpipe[0], F_GETFL);
    fcntl(bpipe[0], F_SETFL, fl | O_NONBLOCK);
    for (int round = 0; round < 200 && !joined_within(t, 10); round++) {
        long r = read(bpipe[0], drain, sizeof drain);
        if (r > 0)
            got += r;
    }
    CHECK(18, joined_within(t, 5000) || bres != 0);
    CHECK(18, (bres > 0 && bres < total) || (bres == -1 && berr == EFAULT));
    close(bpipe[0]);
    close(bpipe[1]);
    (void)got;
    return 0;
}

/* ---------------------------------------------------------------- 19 */
/* job control is the whole thread group's: SIGSTOP stops all four threads
 * (none goes on counting), SIGCONT resumes all four (checked on Linux first) */
static volatile long *jc_count;          /* shared with the parent: MAP_SHARED */
static pid_t jc_parent;

static void *jc_spin(void *arg)
{
    long k = (long)arg;
    for (;;) {
        jc_count[k]++;
        if ((jc_count[k] & 0xFFFFF) == 0 && getppid() != jc_parent)
            _exit(0);                            /* the test failed and left: go too (four
                                                    spinning threads slowed every test after it) */
    }
    return NULL;
}

/* how many of the four counters [0..3] moved past before[] within ms (looked
 * at every 5 ms until all four did): a thread that counts but was not run in
 * one short window (2 CPUs, four spinning threads) is not taken for stopped */
static int moved_within(volatile long *cnt, long *before, int ms)
{
    int moved = 0;
    for (int t = 0; t <= ms; t += 5) {
        moved = 0;
        for (int k = 0; k < 4; k++)
            if (cnt[k] != before[k])
                moved++;
        if (moved == 4)
            break;
        nap_ms(5);
    }
    return moved;
}

static int jc_sum_changed(long *before)
{
    int moved = 0;
    for (int k = 0; k < 4; k++)
        if (jc_count[k] != before[k])
            moved++;
    return moved;
}

static int group_job_control(void)
{
    jc_count = mmap(NULL, 4096, PROT_READ | PROT_WRITE, MAP_SHARED | MAP_ANONYMOUS, -1, 0);
    CHECK(19, jc_count != MAP_FAILED);
    for (int k = 0; k < 4; k++)
        jc_count[k] = 0;
    jc_parent = getpid();
    pid_t c = fork();
    if (c == 0) {
        /* four threads counting; the leader blocked (pause): the stop must
         * not be reported when it reaches the leader, only once the four
         * counting ones are stopped too */
        pthread_t t[4];
        for (long k = 0; k < 4; k++)
            pthread_create(&t[k], NULL, jc_spin, (void *)k);
        for (;;)
            pause();
    }
    CHECK(19, c > 0);
    long a[4];
    for (int k = 0; k < 4; k++)
        a[k] = jc_count[k];
    CHECK(19, moved_within(jc_count, a, 3000) == 4);   /* all four counting */
    long early0 = on_m12 ? m12_call(M12_INVARIANTS, 18, 15, 0) : 0;   /* PI_PROC 15 */
    CHECK(19, kill(c, SIGSTOP) == 0);
    int st;
    CHECK(19, waitpid(c, &st, WUNTRACED) == c && WIFSTOPPED(st));
    for (int k = 0; k < 4; k++)                   /* at once: the report means all are stopped */
        a[k] = jc_count[k];
    if (on_m12)                                   /* and the kernel says so at the report itself */
        CHECK(19, m12_call(M12_INVARIANTS, 18, 15, 0) == early0);
    nap_ms(300);
    int moved = jc_sum_changed(a);
    if (moved != 0)
        printf("cthread: %d of 4 threads still ran after SIGSTOP\n", moved);
    CHECK(19, moved == 0);
    CHECK(19, kill(c, SIGCONT) == 0);
    CHECK(19, moved_within(jc_count, a, 3000) == 4);   /* all four again */
    kill(c, SIGKILL);
    CHECK(19, waitpid(c, &st, 0) == c);
    munmap((void *)jc_count, 4096);
    return 0;
}

/* ---------------------------------------------------------------- 21 */
/* SIGTSTP (default action stop) with different masks: it is taken by a
 * thread that does not block it, and then EVERY thread stops - a thread that
 * blocks it as well; when every thread blocks it, nothing stops and it stays
 * pending for the process, until one unblocks it (checked on Linux first) */
static volatile long *ts_count;          /* [0..3] counters, [8] unblock now, [9] which may */
static pid_t ts_parent;

static void *ts_spin(void *arg)
{
    long k = (long)arg;
    int unblocked = 0;
    for (;;) {
        ts_count[k]++;
        if ((ts_count[k] & 0xFFFFF) == 0 && getppid() != ts_parent)
            _exit(0);                            /* the test failed and left: go too */
        if (!unblocked && (ts_count[9] & (1L << k)) && ts_count[8]) {
            sigset_t m;
            sigemptyset(&m);
            sigaddset(&m, SIGTSTP);
            pthread_sigmask(SIG_UNBLOCK, &m, NULL);
            unblocked = 1;
        }
    }
    return NULL;
}

static int ts_moved(long *before)
{
    int moved = 0;
    for (int k = 0; k < 4; k++)
        if (ts_count[k] != before[k])
            moved++;
    return moved;
}

static void ts_snap(long *a)
{
    for (int k = 0; k < 4; k++)
        a[k] = ts_count[k];
}

/* waitpid(WUNTRACED) with a time limit: c's status, 0 if not stopped by then */
static int ts_wait_stop(pid_t c, int *st, int ms)
{
    for (int i = 0; i < ms; i++) {
        pid_t w = waitpid(c, st, WUNTRACED | WNOHANG);
        if (w == c)
            return 1;
        if (w < 0)
            return -1;
        nap_ms(1);
    }
    return 0;
}

/* a child: the leader in pause() with SIGTSTP blocked, four threads
 * counting (they inherit the mask); the ones in `may` unblock it - at once
 * if `now`, else when the parent sets ts_count[8] */
static pid_t ts_child(long may, long now)
{
    for (int k = 0; k < 10; k++)
        ts_count[k] = 0;
    ts_count[9] = may;
    ts_count[8] = now;
    ts_parent = getpid();
    pid_t c = fork();
    if (c > 0)
        setpgid(c, c);
    if (c == 0) {
        /* a process group of its own, its parent outside it: not orphaned
         * (Linux discards SIGTSTP to an orphaned group) */
        setpgid(0, 0);
        sigset_t m;
        sigemptyset(&m);
        sigaddset(&m, SIGTSTP);
        sigprocmask(SIG_BLOCK, &m, NULL);
        pthread_t t[4];
        for (long k = 0; k < 4; k++)
            pthread_create(&t[k], NULL, ts_spin, (void *)k);
        for (;;)
            pause();
    }
    return c;
}

static int group_stop_masks(void)
{
    ts_count = mmap(NULL, 4096, PROT_READ | PROT_WRITE, MAP_SHARED | MAP_ANONYMOUS, -1, 0);
    CHECK(21, ts_count != MAP_FAILED);
    long a[4];
    int st;

    /* A: thread 0 (and the leader) block SIGTSTP, threads 1-3 do not */
    pid_t c = ts_child(0xE, 1);
    CHECK(21, c > 0);
    ts_snap(a);
    CHECK(21, moved_within(ts_count, a, 3000) == 4);   /* all four counting */
    nap_ms(100);                                  /* threads 1-3 have unblocked it */
    long early0 = on_m12 ? m12_call(M12_INVARIANTS, 18, 15, 0) : 0;
    CHECK(21, kill(c, SIGTSTP) == 0);
    int w = ts_wait_stop(c, &st, 3000);
    if (w != 1)
        printf("cthread: SIGTSTP with one thread blocking it: no stop reported\n");
    CHECK(21, w == 1 && WIFSTOPPED(st) && WSTOPSIG(st) == SIGTSTP);
    ts_snap(a);                                   /* at once: all four are stopped */
    if (on_m12)
        CHECK(21, m12_call(M12_INVARIANTS, 18, 15, 0) == early0);
    nap_ms(300);
    int moved = ts_moved(a);
    if (moved != 0)
        printf("cthread: %d of 4 threads still ran after SIGTSTP\n", moved);
    CHECK(21, moved == 0);                        /* the one blocking it too */
    CHECK(21, kill(c, SIGCONT) == 0);
    CHECK(21, moved_within(ts_count, a, 3000) == 4);   /* all four again */
    nap_ms(100);                                  /* nothing left pending stops them again */
    ts_snap(a);
    CHECK(21, moved_within(ts_count, a, 3000) == 4);
    CHECK(21, waitpid(c, &st, WUNTRACED | WNOHANG) == 0);
    kill(c, SIGKILL);
    CHECK(21, waitpid(c, &st, 0) == c);

    /* B: every thread blocks it: nothing stops, it stays pending for the
     * process; thread 2 unblocks it - it takes it, and the group stops */
    c = ts_child(0x4, 0);
    CHECK(21, c > 0);
    ts_snap(a);
    CHECK(21, moved_within(ts_count, a, 3000) == 4);   /* all four counting */
    early0 = on_m12 ? m12_call(M12_INVARIANTS, 18, 15, 0) : 0;
    CHECK(21, kill(c, SIGTSTP) == 0);
    CHECK(21, ts_wait_stop(c, &st, 300) == 0);   /* not stopped */
    ts_snap(a);
    CHECK(21, moved_within(ts_count, a, 3000) == 4);   /* all four still count */
    ts_count[8] = 1;                              /* thread 2: unblock */
    w = ts_wait_stop(c, &st, 3000);
    if (w != 1)
        printf("cthread: the pending SIGTSTP, once unblocked: no stop reported\n");
    CHECK(21, w == 1 && WIFSTOPPED(st) && WSTOPSIG(st) == SIGTSTP);
    ts_snap(a);
    if (on_m12)
        CHECK(21, m12_call(M12_INVARIANTS, 18, 15, 0) == early0);
    nap_ms(300);
    CHECK(21, ts_moved(a) == 0);
    CHECK(21, kill(c, SIGCONT) == 0);
    CHECK(21, moved_within(ts_count, a, 3000) == 4);
    kill(c, SIGKILL);
    CHECK(21, waitpid(c, &st, 0) == c);
    munmap((void *)ts_count, 4096);
    return 0;
}

/* ---------------------------------------------------------------- 20 */
/* a native handler (M12's own SYS_SIGACTION_EX) and a second thread never
 * meet - its frames go to the one signal stack page of the address space:
 * refused while there is a thread, and a thread refused while there is a
 * native handler; LAL handlers (rt_sigaction) are not limited (M12 only) */
static void native_handler(int sig) { (void)sig; }
static volatile int nh_go;
static void *nh_wait(void *arg) { (void)arg; while (!nh_go) sched_yield(); return NULL; }

static int group_native_handler(void)
{
    if (!on_m12) {
        groups_seen |= 1ULL << 20;
        return 0;
    }
    int act[3] = { (int)(long)native_handler, 0, 0 };
    int dfl[3] = { 0, 0, 0 };                     /* SIG_DFL */
    pthread_t t;
    nh_go = 0;
    CHECK(20, pthread_create(&t, NULL, nh_wait, NULL) == 0);
    CHECK(20, m12_call(M12_SIGACTION_EX, SIGUSR2, (long)act, 0) == -1);     /* two threads: refused */
    nh_go = 1;
    CHECK(20, pthread_join(t, NULL) == 0);
    nap_ms(20);
    CHECK(20, m12_call(M12_SIGACTION_EX, SIGUSR2, (long)act, 0) == 0);      /* one thread: fine */
    CHECK(20, pthread_create(&t, NULL, nh_wait, NULL) == EOPNOTSUPP);       /* and now no thread */
    CHECK(20, m12_call(M12_SIGACTION_EX, SIGUSR2, (long)dfl, 0) == 0);
    nh_go = 0;
    CHECK(20, pthread_create(&t, NULL, nh_wait, NULL) == 0);                /* back to default: threads again */
    nh_go = 1;
    CHECK(20, pthread_join(t, NULL) == 0);
    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_handler = native_handler;
    CHECK(20, sigaction(SIGUSR2, &sa, NULL) == 0);                           /* a LAL handler ... */
    nh_go = 0;
    CHECK(20, pthread_create(&t, NULL, nh_wait, NULL) == 0);                /* ... is no limit */
    nh_go = 1;
    CHECK(20, pthread_join(t, NULL) == 0);
    signal(SIGUSR2, SIG_DFL);
    return 0;
}

/* Runs one group; one that takes long says so (24 s on two CPUs
 * against 5 s on eight, and nothing told which group). */
static int timed(int (*group)(void), const char *name)
{
    struct timespec a, b;
    clock_gettime(CLOCK_MONOTONIC, &a);
    int r = group();
    clock_gettime(CLOCK_MONOTONIC, &b);
    long ms = (b.tv_sec - a.tv_sec) * 1000 + (b.tv_nsec - a.tv_nsec) / 1000000;
    if (ms >= 300)
        printf("cthread: %s took %ld ms\n", name, ms);
    return r;
}

int main(void)
{
    setvbuf(stdout, NULL, _IOLBF, 0);
    struct utsname u;
    on_m12 = uname(&u) == 0 && strstr(u.release, "m12") != NULL;
    int r;
    if ((r = timed(group_create, "group_create")) != 0)
        return r;
    if ((r = timed(group_tls, "group_tls")) != 0)
        return r;
    if ((r = timed(group_mutex, "group_mutex")) != 0)
        return r;
    if ((r = timed(group_cond, "group_cond")) != 0)
        return r;
    if ((r = timed(group_exit, "group_exit")) != 0)
        return r;
    if ((r = timed(group_futex, "group_futex")) != 0)
        return r;
    if ((r = timed(group_robust, "group_robust")) != 0)
        return r;
    if ((r = timed(group_signals, "group_signals")) != 0)
        return r;
    if ((r = timed(group_process, "group_process")) != 0)
        return r;
    if ((r = timed(group_requeue, "group_requeue")) != 0)
        return r;
    if ((r = timed(group_futex_addr, "group_futex_addr")) != 0)
        return r;
    if ((r = timed(group_sigmodel, "group_sigmodel")) != 0)
        return r;
    if ((r = timed(group_stacks, "group_stacks")) != 0)
        return r;
    if ((r = timed(group_depth, "group_depth")) != 0)
        return r;
    if ((r = timed(group_clone_tid, "group_clone_tid")) != 0)
        return r;
    if ((r = timed(group_cow_race, "group_cow_race")) != 0)
        return r;
    if ((r = timed(group_shm, "group_shm")) != 0)
        return r;
    if ((r = timed(group_pipe_unmap, "group_pipe_unmap")) != 0)
        return r;
    if ((r = timed(group_job_control, "group_job_control")) != 0)
        return r;
    if ((r = timed(group_native_handler, "group_native_handler")) != 0)
        return r;
    if ((r = timed(group_stop_masks, "group_stop_masks")) != 0)
        return r;
    if ((r = timed(group_fill, "group_fill")) != 0)          /* last: it exhausts the VMA rows */
        return r;
    unsigned long long want = ((1ULL << (CTHREAD_GROUPS + 1)) - 1) & ~1ULL;
    if (groups_seen != want) {
        printf("cthread: groups run %llx, expected %llx\n", groups_seen, want);
        return 99;
    }
    printf("cthread: all %d groups passed - %d checks\n", CTHREAD_GROUPS, checks_run);
    return 0;
}
