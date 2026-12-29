/* CSIG.ELF - the Linux signal ABI and the process lifecycle of M12's LAL
 * personality, against static glibc (docs/EN/Toolchain.md). Run by `test csig`.
 * Exit 0 = every group ran and passed; otherwise the failing group's number
 * (its line is printed).
 *   1  siginfo_t: si_signo / si_code (SI_USER kill, SI_TKILL raise, CLD_EXITED
 *      and CLD_KILLED for SIGCHLD) / si_pid / si_uid / si_status
 *   2  ucontext_t: the interrupted registers and mask are in the frame, and
 *      what the handler changes there (a register, uc_sigmask) is what
 *      resumes; the SSE registers survive a handler that clobbers them
 *   3  sigaltstack + SA_ONSTACK: errors (ENOMEM, EINVAL, EPERM while on it),
 *      SS_ONSTACK inside the handler, nested frames on the alternate stack,
 *      SS_AUTODISARM, SS_DISABLE, kept across fork, cleared by execve
 *   4  delivery: SA_RESTART (a blocked read goes on) versus EINTR, pending
 *      while blocked, rt_sigsuspend, pause, SA_RESETHAND, SA_NODEFER, sa_mask
 *   5  fork / execve / wait4 error paths and their cleanup: ECHILD, WNOHANG,
 *      EINVAL, EFAULT (child still reaped), ENOENT / EFAULT / ENOEXEC from
 *      execve with the caller intact, EAGAIN from a full process table; free
 *      memory (sysinfo) identical before and after each repeated cycle
 *   6  a slot reused: processes killed in select, poll and an interrupted
 *      read (SIGUSR1 then SIGKILL) leave no call state behind (M12: the
 *      kernel's PI_CHECK); the next processes' poll / select time out when
 *      asked, select empties its sets, and an SA_RESTART handler outside
 *      any call runs once and the program goes on
 *   7  poll, ppoll, select, pselect6 interrupted by a caught signal: EINTR
 *      even with SA_RESTART (Linux: never restarted) */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <poll.h>
#include <sys/select.h>
#include <sys/time.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/syscall.h>
#include <sys/sysinfo.h>
#include <sys/utsname.h>
#include <sys/wait.h>
#include <time.h>
#include <ucontext.h>
#include <unistd.h>

#ifndef SS_AUTODISARM
#define SS_AUTODISARM (1U << 31)       /* linux/signal.h; not in every glibc header */
#endif

#define CSIG_GROUPS 7
static unsigned long long groups_seen;
static int checks_run;
#define CHECK(n, cond) do { groups_seen |= 1ULL << (n); checks_run++; if (!(cond)) { printf("csig: check %d failed (line %d): %s (errno %d)\n", (n), __LINE__, #cond, errno); return (n); } } while (0)

static const char *self_path = "/BIN/CSIG.ELF";    /* argv[0] when given */
static char notelf[64] = "/BIN/NOTELF.TXT";       /* /tmp on the Linux oracle run */

/* exact free-memory equality is an M12 property; on the Linux oracle run
 * (page cache, other processes) it is only printed */
static int on_m12;

static void nap_ms(long ms)
{
    struct timespec t = { ms / 1000, (ms % 1000) * 1000000 };
    while (nanosleep(&t, &t) != 0 && errno == EINTR)
        ;
}

/* ---------------------------------------------------------------- 1 */

static volatile int info_signo, info_code, info_pid, info_uid, info_status, info_hits;

static void on_info(int sig, siginfo_t *si, void *uc)
{
    (void)uc;
    info_signo = si->si_signo;
    info_code = si->si_code;
    info_pid = si->si_pid;
    info_uid = si->si_uid;
    info_status = si->si_status;
    info_hits++;
    (void)sig;
}

static int group_siginfo(void)
{
    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_sigaction = on_info;
    sa.sa_flags = SA_SIGINFO;
    CHECK(1, sigaction(SIGUSR1, &sa, NULL) == 0);
    CHECK(1, sigaction(SIGUSR2, &sa, NULL) == 0);
    CHECK(1, sigaction(SIGCHLD, &sa, NULL) == 0);

    raise(SIGUSR1);                                   /* glibc: tgkill */
    CHECK(1, info_hits == 1 && info_signo == SIGUSR1 && info_code == SI_TKILL);
    CHECK(1, info_pid == getpid() && info_uid == (int)getuid());

    kill(getpid(), SIGUSR2);
    CHECK(1, info_hits == 2 && info_signo == SIGUSR2 && info_code == SI_USER && info_pid == getpid());

    pid_t c = fork();
    if (c == 0)
        _exit(7);
    int st;
    CHECK(1, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 7);
    CHECK(1, info_signo == SIGCHLD && info_code == CLD_EXITED && info_pid == c && info_status == 7);

    c = fork();
    if (c == 0) {
        for (;;)
            pause();
    }
    nap_ms(50);
    CHECK(1, kill(c, SIGTERM) == 0);
    CHECK(1, waitpid(c, &st, 0) == c && WIFSIGNALED(st) && WTERMSIG(st) == SIGTERM);
    CHECK(1, info_signo == SIGCHLD && info_code == CLD_KILLED && info_pid == c && info_status == SIGTERM);

    signal(SIGCHLD, SIG_DFL);
    signal(SIGUSR1, SIG_DFL);
    signal(SIGUSR2, SIG_DFL);
    return 0;
}

/* ---------------------------------------------------------------- 2 */

static volatile long seen_rip, seen_usr2_blocked, seen_rdi;

static void on_ctx(int sig, siginfo_t *si, void *ucv)
{
    ucontext_t *uc = ucv;
    (void)sig;
    (void)si;
    seen_rip = uc->uc_mcontext.gregs[REG_RIP];
    seen_rdi = uc->uc_mcontext.gregs[REG_RDI];
    seen_usr2_blocked = sigismember(&uc->uc_sigmask, SIGUSR2);
    uc->uc_mcontext.gregs[REG_R12] = 0x12345678;      /* resumes with this r12 */
    sigaddset(&uc->uc_sigmask, SIGTERM);              /* ... and this mask */
    __asm__ volatile("pxor %%xmm7, %%xmm7" ::: "xmm7");  /* clobber: must not leak out */
}

static int group_ucontext(void)
{
    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_sigaction = on_ctx;
    sa.sa_flags = SA_SIGINFO;
    CHECK(2, sigaction(SIGUSR1, &sa, NULL) == 0);
    sigset_t m, cur;
    sigemptyset(&m);
    sigaddset(&m, SIGUSR2);
    CHECK(2, sigprocmask(SIG_BLOCK, &m, NULL) == 0);

    long r12 = 0, x7 = 0, pid = getpid();
    double d = 2.5;
    /* kill(getpid(), SIGUSR1) by hand: r12 and xmm7 are live across the
     * syscall - the handler runs on its way out */
    __asm__ volatile(
        "mov $1, %%r12\n\t"
        "movq %3, %%xmm7\n\t"
        "mov $62, %%eax\n\t"
        "syscall\n\t"
        "mov %%r12, %0\n\t"
        "movq %%xmm7, %1\n\t"
        : "=r"(r12), "=r"(x7)
        : "D"(pid), "r"(d), "S"((long)SIGUSR1)
        : "rax", "rcx", "rdx", "r11", "r12", "xmm7", "memory");
    double back;
    memcpy(&back, &x7, sizeof back);
    CHECK(2, seen_rip != 0 && seen_rdi == pid);       /* the interrupted registers */
    CHECK(2, seen_usr2_blocked == 1);                 /* the interrupted mask */
    CHECK(2, r12 == 0x12345678);                      /* edited in the frame -> real */
    CHECK(2, back == 2.5);                            /* FPU/SSE state restored */
    CHECK(2, sigprocmask(SIG_BLOCK, NULL, &cur) == 0 && sigismember(&cur, SIGTERM) == 1 && sigismember(&cur, SIGUSR2) == 1);
    sigaddset(&m, SIGTERM);
    CHECK(2, sigprocmask(SIG_UNBLOCK, &m, NULL) == 0);
    signal(SIGUSR1, SIG_DFL);
    return 0;
}

/* ---------------------------------------------------------------- 3 */

static char altbuf[3][32768] __attribute__((aligned(16)));
static volatile long on_alt_addr, on_alt_flags, alt_eperm, nested_addr, alt_depth, autodisarm_flags;

static int in_alt(long a, int k)
{
    return a > (long)altbuf[k] && a <= (long)altbuf[k] + (long)sizeof altbuf[k];
}

static void on_alt(int sig)
{
    volatile int local = 0;
    stack_t cur, nw;
    if (sig == SIGUSR1)
        on_alt_addr = (long)&local;
    sigaltstack(NULL, &cur);
    on_alt_flags = cur.ss_flags;
    if (cur.ss_flags & SS_ONSTACK) {
        memset(&nw, 0, sizeof nw);                    /* changing it while on it */
        nw.ss_sp = altbuf[1];
        nw.ss_size = sizeof altbuf[1];
        errno = 0;
        alt_eperm = sigaltstack(&nw, NULL) == -1 && errno == EPERM;
    }
    if (sig == SIGUSR1 && alt_depth++ == 0)
        raise(SIGUSR2);                               /* nested: also SA_ONSTACK */
    else if (sig == SIGUSR2)
        nested_addr = (long)&local;
}

static void on_autodisarm(int sig)
{
    stack_t cur;
    (void)sig;
    sigaltstack(NULL, &cur);
    autodisarm_flags = cur.ss_flags;
}

static int group_altstack(int argc, char **argv)
{
    stack_t ss, old;
    (void)argc;
    (void)argv;
    CHECK(3, sigaltstack(NULL, &old) == 0 && (old.ss_flags & SS_DISABLE));
    memset(&ss, 0, sizeof ss);
    ss.ss_sp = altbuf[0];
    ss.ss_size = 1024;
    errno = 0;
    CHECK(3, sigaltstack(&ss, NULL) == -1 && errno == ENOMEM);
    ss.ss_size = sizeof altbuf[0];
    ss.ss_flags = 0x40;
    errno = 0;
    CHECK(3, sigaltstack(&ss, NULL) == -1 && errno == EINVAL);
    ss.ss_flags = 0;
    CHECK(3, sigaltstack(&ss, &old) == 0 && (old.ss_flags & SS_DISABLE));
    CHECK(3, sigaltstack(NULL, &old) == 0 && old.ss_sp == altbuf[0] && old.ss_size == sizeof altbuf[0] && old.ss_flags == 0);

    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_alt;
    sa.sa_flags = SA_ONSTACK;
    CHECK(3, sigaction(SIGUSR1, &sa, NULL) == 0);
    CHECK(3, sigaction(SIGUSR2, &sa, NULL) == 0);
    raise(SIGUSR1);
    CHECK(3, in_alt(on_alt_addr, 0) && in_alt(nested_addr, 0));   /* both frames on it */
    CHECK(3, nested_addr < on_alt_addr);                           /* the nested one below */
    CHECK(3, (on_alt_flags & SS_ONSTACK) != 0 && alt_eperm == 1);
    CHECK(3, sigaltstack(NULL, &old) == 0 && old.ss_flags == 0);   /* off it again */

    sa.sa_flags = 0;                                  /* no SA_ONSTACK: the normal stack */
    CHECK(3, sigaction(SIGUSR1, &sa, NULL) == 0);
    alt_depth = 1;
    raise(SIGUSR1);
    CHECK(3, !in_alt(on_alt_addr, 0) && (on_alt_flags & SS_ONSTACK) == 0);

    /* fork keeps it, execve drops it (the child checks: exit 0) */
    pid_t c = fork();
    if (c == 0) {
        stack_t k;
        if (sigaltstack(NULL, &k) != 0)
            _exit(11);
        if (k.ss_sp != altbuf[0])
            _exit(12);
        char *av[] = { (char *)self_path, "child-alt", NULL };
        execv(self_path, av);
        _exit(100 + errno);
    }
    int st;
    if (waitpid(c, &st, 0) != c || !WIFEXITED(st) || WEXITSTATUS(st) != 0)
        printf("csig: fork/execve altstack child: status 0x%x\n", st);
    CHECK(3, WIFEXITED(st) && WEXITSTATUS(st) == 0);

    /* SS_AUTODISARM: disarmed while the handler runs, back after */
    ss.ss_sp = altbuf[2];
    ss.ss_size = sizeof altbuf[2];
    ss.ss_flags = SS_AUTODISARM;
    CHECK(3, sigaltstack(&ss, NULL) == 0);
    sa.sa_handler = on_autodisarm;
    sa.sa_flags = SA_ONSTACK;
    CHECK(3, sigaction(SIGUSR1, &sa, NULL) == 0);
    raise(SIGUSR1);
    CHECK(3, (autodisarm_flags & SS_DISABLE) != 0);
    CHECK(3, sigaltstack(NULL, &old) == 0 && old.ss_sp == altbuf[2] && (old.ss_flags & SS_AUTODISARM) != 0);

    ss.ss_flags = SS_DISABLE;
    CHECK(3, sigaltstack(&ss, NULL) == 0);
    CHECK(3, sigaltstack(NULL, &old) == 0 && (old.ss_flags & SS_DISABLE));
    signal(SIGUSR1, SIG_DFL);
    signal(SIGUSR2, SIG_DFL);
    return 0;
}

/* ---------------------------------------------------------------- 4 */

static volatile int hits4, nodefer_blocked = -1, samask_blocked = -1;
static volatile long restart_rax = -1, restart_insn = -1;

static void on_restart(int sig, siginfo_t *si, void *ucv)
{
    ucontext_t *uc = ucv;
    (void)sig;
    (void)si;
    restart_rax = uc->uc_mcontext.gregs[REG_RAX];   /* SA_RESTART: the syscall number again */
    restart_insn = *(unsigned short *)uc->uc_mcontext.gregs[REG_RIP];   /* ... at `syscall` (0x050F) */
    hits4++;
}

static void on_count(int sig)
{
    (void)sig;
    hits4++;
}

static void on_nodefer(int sig)
{
    sigset_t cur;
    sigprocmask(SIG_BLOCK, NULL, &cur);
    nodefer_blocked = sigismember(&cur, sig);
    samask_blocked = sigismember(&cur, SIGTERM);
    hits4++;
}

/* a child blocked in read(pipe) is signalled, then the data comes: with
 * SA_RESTART the read goes on and returns it, without it EINTR */
static int restart_case(int restart)
{
    int p[2];
    if (pipe(p) != 0)
        return -1;
    pid_t c = fork();
    if (c == 0) {
        struct sigaction sa;
        memset(&sa, 0, sizeof sa);
        sa.sa_sigaction = on_restart;
        sa.sa_flags = SA_SIGINFO | (restart ? SA_RESTART : 0);
        sigaction(SIGUSR1, &sa, NULL);
        close(p[1]);
        char b = 0;
        ssize_t r = read(p[0], &b, 1);
        if (restart) {
            if (r == 1 && b == 'x' && hits4 == 1)
                _exit(0);
            printf("csig: SA_RESTART child: read %zd, errno %d, handler ran %d time(s), saved rax %ld, insn 0x%lx\n", r, errno, hits4, restart_rax, restart_insn);
            fflush(stdout);
            _exit(1);
        }
        _exit(r == -1 && errno == EINTR && hits4 == 1 ? 0 : 1);
    }
    close(p[0]);
    nap_ms(150);                                      /* the child is in read() */
    kill(c, SIGUSR1);
    nap_ms(100);
    signal(SIGPIPE, SIG_IGN);
    if (write(p[1], "x", 1) != 1 && restart)     /* without it the child may be gone: EPIPE */
        return -1;
    close(p[1]);
    int st;
    if (waitpid(c, &st, 0) != c || !WIFEXITED(st))
        return -1;
    return WEXITSTATUS(st);
}

static int group_delivery(void)
{
    CHECK(4, restart_case(1) == 0);
    CHECK(4, restart_case(0) == 0);

    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_count;
    CHECK(4, sigaction(SIGUSR1, &sa, NULL) == 0);
    sigset_t m, empty, pend, cur;
    sigemptyset(&m);
    sigemptyset(&empty);
    sigaddset(&m, SIGUSR1);
    CHECK(4, sigprocmask(SIG_BLOCK, &m, NULL) == 0);
    hits4 = 0;
    kill(getpid(), SIGUSR1);
    kill(getpid(), SIGUSR1);                          /* a standard signal does not queue */
    CHECK(4, hits4 == 0 && sigpending(&pend) == 0 && sigismember(&pend, SIGUSR1) == 1);
    errno = 0;
    CHECK(4, sigsuspend(&empty) == -1 && errno == EINTR && hits4 == 1);
    CHECK(4, sigprocmask(SIG_BLOCK, NULL, &cur) == 0 && sigismember(&cur, SIGUSR1) == 1);   /* mask back */
    CHECK(4, sigpending(&pend) == 0 && sigismember(&pend, SIGUSR1) == 0);
    CHECK(4, sigprocmask(SIG_UNBLOCK, &m, NULL) == 0 && hits4 == 1);

    pid_t c = fork();
    if (c == 0) {
        hits4 = 0;
        errno = 0;
        int r = pause();
        _exit(r == -1 && errno == EINTR && hits4 == 1 ? 0 : 1);
    }
    nap_ms(100);
    kill(c, SIGUSR1);
    int st;
    CHECK(4, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 0);

    sa.sa_flags = SA_RESETHAND;
    CHECK(4, sigaction(SIGUSR2, &sa, NULL) == 0);
    hits4 = 0;
    raise(SIGUSR2);
    struct sigaction now;
    CHECK(4, hits4 == 1 && sigaction(SIGUSR2, NULL, &now) == 0 && now.sa_handler == SIG_DFL);

    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_nodefer;
    sa.sa_flags = SA_NODEFER;
    sigemptyset(&sa.sa_mask);
    sigaddset(&sa.sa_mask, SIGTERM);
    CHECK(4, sigaction(SIGUSR1, &sa, NULL) == 0);
    raise(SIGUSR1);
    CHECK(4, nodefer_blocked == 0 && samask_blocked == 1);
    sa.sa_flags = 0;
    CHECK(4, sigaction(SIGUSR1, &sa, NULL) == 0);
    raise(SIGUSR1);
    CHECK(4, nodefer_blocked == 1);
    CHECK(4, sigprocmask(SIG_BLOCK, NULL, &cur) == 0 && sigismember(&cur, SIGTERM) == 0);   /* sa_mask only inside */
    signal(SIGUSR1, SIG_DFL);
    return 0;
}

/* ---------------------------------------------------------------- 5 */

static long free_ram(void)
{
    struct sysinfo si;
    if (sysinfo(&si) != 0)
        return -1;
    return (long)si.freeram * si.mem_unit;
}

static void cycle_fork_exit(int n)
{
    for (int i = 0; i < n; i++) {
        pid_t c = fork();
        if (c == 0)
            _exit(i & 127);
        waitpid(c, NULL, 0);
    }
}

static void cycle_exec_fail(int n)
{
    char *av[] = { "x", NULL };
    for (int i = 0; i < n; i++) {
        execv("/BIN/NO_SUCH.ELF", av);
        execv(notelf, av);
    }
}

static int fill_table(pid_t *kids, int max)
{
    int n = 0;
    while (n < max) {
        pid_t c = fork();
        if (c == 0) {
            for (;;)
                pause();
        }
        if (c < 0)
            break;
        kids[n++] = c;
    }
    return n;
}

static int group_lifecycle(void)
{
    int st;
    errno = 0;
    CHECK(5, waitpid(-1, &st, 0) == -1 && errno == ECHILD);
    errno = 0;
    CHECK(5, waitpid(1, &st, 0) == -1 && errno == ECHILD);           /* not ours */
    errno = 0;
    CHECK(5, waitpid(-1, &st, 0x100) == -1 && errno == EINVAL);         /* unknown option */

    pid_t c = fork();
    if (c == 0) {
        nap_ms(100);
        _exit(3);
    }
    CHECK(5, waitpid(c, &st, WNOHANG) == 0);                          /* still running */
    errno = 0;
    CHECK(5, syscall(SYS_wait4, c, (int *)16, 0, NULL) == -1 && errno == EFAULT);
    errno = 0;
    CHECK(5, waitpid(c, &st, 0) == -1 && errno == ECHILD);           /* it was reaped all the same */

    /* execve errors leave the caller as it was: a pipe still works */
    int p[2];
    CHECK(5, pipe(p) == 0);
    char *av[] = { "x", NULL };
    errno = 0;
    CHECK(5, execv("/BIN/NO_SUCH.ELF", av) == -1 && errno == ENOENT);
    errno = 0;
    CHECK(5, execv((char *)16, av) == -1 && errno == EFAULT);
    char *badav[] = { "x", (char *)16, NULL };
    errno = 0;
    CHECK(5, execv(self_path, badav) == -1 && errno == EFAULT);
    if (!on_m12) {                                    /* M12: BIN/NOTELF.TXT (toolchain/notelf.txt) */
        int t = open(notelf, O_WRONLY | O_CREAT | O_TRUNC, 0755);
        CHECK(5, t >= 0 && write(t, "not an elf, but longer than an ELF header is - 64 bytes or more.\n", 65) == 65 && close(t) == 0);
    }
    errno = 0;
    CHECK(5, execv(notelf, av) == -1 && errno == ENOEXEC);
    char b = 0;
    CHECK(5, write(p[1], "k", 1) == 1 && read(p[0], &b, 1) == 1 && b == 'k');

    /* a dead reader closes its end: the writer gets EPIPE */
    signal(SIGPIPE, SIG_IGN);
    int q[2];
    CHECK(5, pipe(q) == 0);
    c = fork();
    if (c == 0) {
        close(q[1]);
        char x;
        if (read(q[0], &x, 1) < 0)
            _exit(1);
        _exit(0);
    }
    close(q[0]);
    nap_ms(50);
    CHECK(5, kill(c, SIGKILL) == 0 && waitpid(c, &st, 0) == c && WIFSIGNALED(st) && WTERMSIG(st) == SIGKILL);
    errno = 0;
    CHECK(5, write(q[1], "z", 1) == -1 && errno == EPIPE);
    close(q[1]);
    close(p[0]);
    close(p[1]);

    /* repeated cycles leak nothing: the free memory after the second round
     * equals that after the first (the first one warms caches) */
    cycle_fork_exit(4);
    cycle_exec_fail(4);
    long m0 = free_ram();
    cycle_fork_exit(20);
    long m1 = free_ram();
    cycle_exec_fail(30);
    long m2 = free_ram();
    printf("csig: free memory %ld -> %ld (20 fork+exit) -> %ld (60 failed execve)\n", m0, m1, m2);
    CHECK(5, m0 > 0 && (!on_m12 || (m1 == m0 && m2 == m0)));

    /* all the slots (SLOT_LIMIT 1024, abi/KernelConstants.inc - there is no
       process table size since docs/EN/ProcessList.md step 6): EAGAIN, and
       everything comes back */
    if (!on_m12)
        return 0;                                     /* the Linux oracle has no such ceiling */
    static pid_t kids[1100];
    int n = fill_table(kids, 1100);
    int full_errno = errno;
    printf("csig: %d children until fork failed (errno %d)\n", n, full_errno);
    for (int i = 0; i < n; i++)
        kill(kids[i], SIGKILL);             /* before any check: left alive they keep their memory */
    int reaped = 0;
    for (int i = 0; i < n; i++)
        if (waitpid(kids[i], &st, 0) == kids[i] && WIFSIGNALED(st))
            reaped++;
    CHECK(5, reaped == n);
    CHECK(5, n > 900 && n < 1024 && full_errno == EAGAIN);
    long m3 = free_ram();
    int n2 = fill_table(kids, 1100);
    for (int i = 0; i < n2; i++)
        kill(kids[i], SIGKILL);
    for (int i = 0; i < n2; i++)
        waitpid(kids[i], &st, 0);
    long m4 = free_ram();
    printf("csig: second full table: %d children, free memory %ld -> %ld\n", n2, m3, m4);
    CHECK(5, n2 == n && (!on_m12 || m4 == m3));
    return 0;
}

/* ---------------------------------------------------------------- 6 */
static volatile int usr1_hits;
static void on_usr1(int sig) { (void)sig; usr1_hits++; }

/* M12's native ABI (int 0x80): SYS_INVARIANTS 105, op PI_CHECK (0) */
static long m12_check(void)
{
    long r;
    __asm__ volatile("int $0x80" : "=a"(r) : "a"(105L), "c"(0L), "d"(0L), "b"(0L) : "memory");
    return r;
}

static void restart_handler(void)
{
    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_usr1;
    sa.sa_flags = SA_RESTART;
    sigaction(SIGUSR1, &sa, NULL);
}

static long ms_between(struct timespec *a, struct timespec *b)
{
    return (b->tv_sec - a->tv_sec) * 1000 + (b->tv_nsec - a->tv_nsec) / 1000000;
}

static int group_slot_reuse(void)
{
    int p[2];
    CHECK(6, pipe(p) == 0);
    for (int round = 0; round < 24; round++) {
        pid_t c = fork();
        if (c == 0) {
            restart_handler();
            if (round % 3 == 0) {
                fd_set rd;
                FD_ZERO(&rd);
                FD_SET(p[0], &rd);
                struct timeval tv = { 5, 0 };
                select(p[0] + 1, &rd, NULL, NULL, &tv);
            } else if (round % 3 == 1) {
                struct pollfd pf = { p[0], POLLIN, 0 };
                poll(&pf, 1, 5000);
            } else {
                char b;
                if (read(p[0], &b, 1) < 0)
                    _exit(3);
            }
            _exit(0);
        }
        CHECK(6, c > 0);
        nap_ms(15 + round % 5);               /* in its call: a sleep of poll / select, a blocked read */
        kill(c, SIGUSR1);
        kill(c, SIGKILL);
        int st;
        CHECK(6, waitpid(c, &st, 0) == c);
    }
    if (on_m12)
        CHECK(6, m12_check() == 0);           /* every emptied slot without a call in flight */
    for (int round = 0; round < 6; round++) {
        pid_t c = fork();
        if (c == 0) {
            restart_handler();
            struct timespec a, b;
            clock_gettime(CLOCK_MONOTONIC, &a);
            int r1 = poll(NULL, 0, 120);
            fd_set rd;
            FD_ZERO(&rd);
            FD_SET(p[0], &rd);
            struct timeval tv = { 0, 120000 };
            int r2 = select(p[0] + 1, &rd, NULL, NULL, &tv);
            clock_gettime(CLOCK_MONOTONIC, &b);
            long ms = ms_between(&a, &b);
            raise(SIGUSR1);                   /* outside any call: nothing to restart */
            volatile long x = 0;
            for (int i = 0; i < 1000; i++)
                x += i;
            _exit(r1 == 0 && r2 == 0 && !FD_ISSET(p[0], &rd) && ms >= 200 && ms < 3000 && usr1_hits == 1 && x == 499500 ? 0 : 1);
        }
        CHECK(6, c > 0);
        int st;
        CHECK(6, waitpid(c, &st, 0) == c && WIFEXITED(st) && WEXITSTATUS(st) == 0);
    }
    close(p[0]);
    close(p[1]);
    return 0;
}

/* ---------------------------------------------------------------- 7 */
static volatile int alrm_hits;
static void on_alrm(int sig) { (void)sig; alrm_hits++; }

/* call k (0 poll, 1 ppoll, 2 select, 3 pselect6) with a 2 s timeout and an
 * SA_RESTART SIGALRM in 50 ms: its result, errno in *e, ms it took in *ms */
static long interrupted_wait(int k, int *e, long *ms)
{
    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_alrm;
    sa.sa_flags = SA_RESTART;
    sigaction(SIGALRM, &sa, NULL);
    struct itimerval it = { { 0, 0 }, { 0, 50000 } };
    struct timespec a, b;
    clock_gettime(CLOCK_MONOTONIC, &a);
    setitimer(ITIMER_REAL, &it, NULL);
    long r = 0;
    errno = 0;
    if (k == 0)
        r = poll(NULL, 0, 2000);
    else if (k == 1) {
        struct timespec t = { 2, 0 };
        r = ppoll(NULL, 0, &t, NULL);
    } else if (k == 2) {
        struct timeval t = { 2, 0 };
        r = select(0, NULL, NULL, NULL, &t);
    } else {
        struct timespec t = { 2, 0 };
        r = pselect(0, NULL, NULL, NULL, &t, NULL);
    }
    *e = errno;
    clock_gettime(CLOCK_MONOTONIC, &b);
    *ms = ms_between(&a, &b);
    signal(SIGALRM, SIG_DFL);
    return r;
}

static int group_no_restart(void)
{
    for (int k = 0; k < 4; k++) {
        int e;
        long ms;
        alrm_hits = 0;
        long r = interrupted_wait(k, &e, &ms);
        if (r != -1 || e != EINTR)
            printf("csig: call %d: %ld (errno %d) after %ld ms\n", k, r, e, ms);
        CHECK(7, r == -1 && e == EINTR && alrm_hits == 1 && ms < 1500);
    }
    return 0;
}

int main(int argc, char **argv)
{
    if (argc > 1 && strcmp(argv[1], "child-alt") == 0) {
        stack_t k;                                    /* execve: no alternate stack */
        if (sigaltstack(NULL, &k) != 0)
            return 14;
        return (k.ss_flags & SS_DISABLE) ? 0 : 15;
    }
    setvbuf(stdout, NULL, _IOLBF, 0);
    if (argc > 0 && argv[0][0] == '/')
        self_path = argv[0];
    else if (argc > 0 && realpath(argv[0], NULL) != NULL)
        self_path = realpath(argv[0], NULL);         /* M12's cwd is / */
    struct utsname u;
    on_m12 = uname(&u) == 0 && strstr(u.release, "m12") != NULL;
    if (!on_m12)
        strcpy(notelf, "/tmp/NOTELF.TXT");
    int r;
    if ((r = group_siginfo()) != 0)
        return r;
    if ((r = group_ucontext()) != 0)
        return r;
    if ((r = group_altstack(argc, argv)) != 0)
        return r;
    if ((r = group_delivery()) != 0)
        return r;
    if ((r = group_lifecycle()) != 0)
        return r;
    if ((r = group_slot_reuse()) != 0)
        return r;
    if ((r = group_no_restart()) != 0)
        return r;
    unsigned long long want = ((1ULL << (CSIG_GROUPS + 1)) - 1) & ~1ULL;
    if (groups_seen != want) {
        printf("csig: groups run %llx, expected %llx\n", groups_seen, want);
        return 99;
    }
    printf("csig: all %d groups passed - %d checks\n", CSIG_GROUPS, checks_run);
    return 0;
}
