/* CSOCK.ELF - Linux sockets on M12 (docs/EN/Sockets.md), run by `test sock`.
 * Built by the M12 toolchain (dynamic, M12's glibc); the same source runs on
 * Linux (`gcc -O2 -static csock.c`), which is how its expectations were
 * checked. Everything goes over 127.0.0.1 - on M12 through the VFS server's
 * socket backend and netd (lwIP's loopback) - except group 9, which only
 * reports what the outside world answers.
 *   1  errors: families, types, a non-socket fd, bind twice, a port in
 *      use, connect refused, send/recv without a connection
 *   2  TCP, blocking: listen/accept/connect across fork, an echo, 256 KB each
 *      way (flow control through both buffers), shutdown -> EOF
 *   3  O_NONBLOCK: EINPROGRESS + poll POLLOUT + SO_ERROR, EAGAIN for
 *      recv/accept, select, MSG_DONTWAIT, accept4 flags
 *   4  UDP: sendto/recvfrom, datagram boundaries, MSG_PEEK, MSG_TRUNC,
 *      connected UDP, getsockname after connect
 *   5  names and options: getsockname/getpeername, SO_TYPE, SO_REUSEADDR,
 *      TCP_NODELAY, SO_ERROR, fstat S_IFSOCK, F_GETFL
 *   6  sendmsg/recvmsg (TCP and UDP, the sender's address); a read-only
 *      msghdr is EFAULT (M12: and the datagram is still there - Linux takes
 *      it off first)
 *   7  a closed peer: EOF, then EPIPE with MSG_NOSIGNAL, SIGPIPE without
 *   8  the resolver: getaddrinfo for localhost (/etc/hosts) and a number
 *   9  outside (reported, never failed): TCP to the gateway's port 8099
 *      (the test harness serves HTTP there), DNS for example.com
 * Exit 0 = every group ran and passed. */
#define _GNU_SOURCE
#include <arpa/inet.h>
#include <errno.h>
#include <fcntl.h>
#include <netdb.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <poll.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/select.h>
#include <sys/socket.h>
#include <sys/mman.h>
#include <sys/stat.h>
#include <sys/utsname.h>
#include <sys/wait.h>
#include <unistd.h>

static int checks, fails, group;

static void check(int id, long got, long want, const char *what)
{
    checks++;
    if (got != want) {
        fails++;
        printf("csock: FAIL %d.%d %s: got %ld, want %ld (errno %d %s)\n", group, id, what, got, want, errno, strerror(errno));
    }
}

#define CHECK(id, cond, what) check(id, (cond) ? 1 : 0, 1, what)
#define ERRNO(id, call, e, what) do { errno = 0; long r_ = (long)(call); check(id, r_ == -1 ? errno : 0, e, what); } while (0)

static void on_alarm(int sig)
{
    (void)sig;
    printf("csock: TIMEOUT in group %d (%d checks, %d failed so far)\n", group, checks, fails);
    fflush(stdout);
    _exit(99);
}

static struct sockaddr_in loop_addr(int port)
{
    struct sockaddr_in a;
    memset(&a, 0, sizeof a);
    a.sin_family = AF_INET;
    a.sin_port = htons((unsigned short)port);
    a.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    return a;
}

/* a listening TCP socket on 127.0.0.1, an ephemeral port: its port */
static int listener(int *port, int flags)
{
    int s = socket(AF_INET, SOCK_STREAM | flags, 0);
    struct sockaddr_in a = loop_addr(0);
    if (s < 0 || bind(s, (struct sockaddr *)&a, sizeof a) != 0 || listen(s, 8) != 0)
        return -1;
    socklen_t al = sizeof a;
    getsockname(s, (struct sockaddr *)&a, &al);
    *port = ntohs(a.sin_port);
    return s;
}

static int connect_to(int port, int flags)
{
    int s = socket(AF_INET, SOCK_STREAM | flags, 0);
    struct sockaddr_in a = loop_addr(port);
    if (s < 0)
        return -1;
    if (connect(s, (struct sockaddr *)&a, sizeof a) != 0 && errno != EINPROGRESS) {
        close(s);
        return -1;
    }
    return s;
}

static int write_all(int fd, const void *buf, size_t n)
{
    const char *p = buf;
    while (n > 0) {
        ssize_t w = write(fd, p, n);
        if (w <= 0)
            return -1;
        p += w;
        n -= (size_t)w;
    }
    return 0;
}

/* read until EOF or n bytes; the count */
static long read_all(int fd, void *buf, size_t n)
{
    char *p = buf;
    size_t got = 0;
    while (got < n) {
        ssize_t r = read(fd, p + got, n - got);
        if (r < 0)
            return -1;
        if (r == 0)
            break;
        got += (size_t)r;
    }
    return (long)got;
}

static unsigned char pattern(long i) { return (unsigned char)((i * 7 + (i >> 9)) & 255); }

static int child_status(pid_t p)
{
    int st = 0;
    if (waitpid(p, &st, 0) != p)
        return -1;
    if (WIFSIGNALED(st))
        return 1000 + WTERMSIG(st);
    return WEXITSTATUS(st);
}

/* ---- 1 errors ---- */
static void g_errors(void)
{
    group = 1;
    alarm(30);
    ERRNO(1, socket(9999, SOCK_STREAM, 0), EAFNOSUPPORT, "an unknown family");
    ERRNO(2, socket(AF_INET, SOCK_STREAM, IPPROTO_UDP), EPROTONOSUPPORT, "TCP with IPPROTO_UDP");
    int p[2];
    if (pipe(p) != 0)
        return;
    struct sockaddr_in a;
    socklen_t al = sizeof a;
    ERRNO(3, getsockname(p[0], (struct sockaddr *)&a, &al), ENOTSOCK, "getsockname of a pipe");
    ERRNO(4, listen(p[0], 1), ENOTSOCK, "listen on a pipe");
    close(p[0]);
    close(p[1]);
    ERRNO(5, getsockname(1000, (struct sockaddr *)&a, &al), EBADF, "getsockname of a closed fd");

    int s = socket(AF_INET, SOCK_STREAM, 0);
    CHECK(6, s >= 0, "socket(AF_INET, SOCK_STREAM)");
    a = loop_addr(0);
    check(7, bind(s, (struct sockaddr *)&a, sizeof a), 0, "bind 127.0.0.1:0");
    ERRNO(8, bind(s, (struct sockaddr *)&a, sizeof a), EINVAL, "bind twice");
    al = sizeof a;
    getsockname(s, (struct sockaddr *)&a, &al);
    CHECK(9, ntohs(a.sin_port) != 0, "an ephemeral port");
    int s2 = socket(AF_INET, SOCK_STREAM, 0);
    listen(s, 4);
    ERRNO(10, bind(s2, (struct sockaddr *)&a, sizeof a), EADDRINUSE, "bind a listening port");
    close(s2);
    close(s);

    struct sockaddr_in none = loop_addr(1);
    s = socket(AF_INET, SOCK_STREAM, 0);
    ERRNO(11, connect(s, (struct sockaddr *)&none, sizeof none), ECONNREFUSED, "connect to a closed port");
    close(s);

    s = socket(AF_INET, SOCK_STREAM, 0);
    char c = 'x';
    signal(SIGPIPE, SIG_IGN);
    ERRNO(12, send(s, &c, 1, 0), EPIPE, "send without a connection");
    ERRNO(13, recv(s, &c, 1, 0), ENOTCONN, "recv without a connection");
    ERRNO(14, accept(s, NULL, NULL), EINVAL, "accept without listen");
    signal(SIGPIPE, SIG_DFL);
    ERRNO(16, connect(s, (struct sockaddr *)&none, 4), EINVAL, "connect, short address");
    close(s);
}

/* ---- 2 TCP, blocking ---- */
#define BIG (256 * 1024)

static void g_tcp(void)
{
    group = 2;
    alarm(30);
    int port;
    int l = listener(&port, 0);
    CHECK(1, l >= 0, "listener");
    pid_t pid = fork();
    if (pid == 0) {
        int bad = 0;
        int s = connect_to(port, 0);
        if (s < 0)
            _exit(10);
        if (write_all(s, "hello m12", 9) != 0)
            bad++;
        char echo[16] = { 0 };
        if (read_all(s, echo, 9) != 9 || memcmp(echo, "hello m12", 9) != 0)
            bad++;
        static unsigned char big[BIG];
        for (long i = 0; i < BIG; i++)
            big[i] = pattern(i);
        if (write_all(s, big, BIG) != 0)
            bad++;
        memset(big, 0, BIG);
        if (read_all(s, big, BIG) != BIG)
            bad++;
        for (long i = 0; i < BIG; i++)
            if (big[i] != pattern(i + 1)) {
                bad++;
                break;
            }
        shutdown(s, SHUT_WR);
        char x;
        if (read(s, &x, 1) != 0)                  /* the server closes after our EOF */
            bad++;
        close(s);
        _exit(bad);
    }
    struct sockaddr_in peer;
    socklen_t pl = sizeof peer;
    int c = accept(l, (struct sockaddr *)&peer, &pl);
    CHECK(2, c >= 0, "accept");
    check(3, pl, sizeof peer, "accept's address length");
    check(4, peer.sin_family, AF_INET, "accept's address family");
    check(5, ntohl(peer.sin_addr.s_addr), INADDR_LOOPBACK, "the peer is 127.0.0.1");
    char buf[16] = { 0 };
    check(6, read_all(c, buf, 9), 9, "read the greeting");
    check(7, memcmp(buf, "hello m12", 9), 0, "the greeting");
    check(8, write_all(c, buf, 9), 0, "echo it");
    static unsigned char big[BIG];
    check(9, read_all(c, big, BIG), BIG, "256 KB from the client");
    long badb = 0;
    for (long i = 0; i < BIG; i++)
        if (big[i] != pattern(i))
            badb++;
    check(10, badb, 0, "256 KB intact");
    for (long i = 0; i < BIG; i++)
        big[i] = pattern(i + 1);
    check(11, write_all(c, big, BIG), 0, "256 KB back");
    char x;
    check(12, read(c, &x, 1), 0, "the client's shutdown: EOF");
    close(c);
    check(13, child_status(pid), 0, "the client's checks");
    close(l);
}

/* ---- 3 O_NONBLOCK ---- */
static void g_nonblock(void)
{
    group = 3;
    alarm(30);
    int port;
    int l = listener(&port, SOCK_NONBLOCK);
    CHECK(1, l >= 0, "a non-blocking listener");
    CHECK(2, (fcntl(l, F_GETFL) & O_NONBLOCK) != 0, "SOCK_NONBLOCK is O_NONBLOCK");
    ERRNO(3, accept(l, NULL, NULL), EAGAIN, "accept, nobody yet");

    int s = socket(AF_INET, SOCK_STREAM, 0);
    check(4, fcntl(s, F_SETFL, fcntl(s, F_GETFL) | O_NONBLOCK), 0, "F_SETFL O_NONBLOCK");
    struct sockaddr_in a = loop_addr(port);
    int r = connect(s, (struct sockaddr *)&a, sizeof a);
    CHECK(5, r == 0 || errno == EINPROGRESS, "connect: 0 or EINPROGRESS");
    struct pollfd pf = { s, POLLOUT, 0 };
    check(6, poll(&pf, 1, 5000), 1, "poll POLLOUT: connected");
    int err = -1;
    socklen_t el = sizeof err;
    getsockopt(s, SOL_SOCKET, SO_ERROR, &err, &el);
    check(7, err, 0, "SO_ERROR 0");
    struct pollfd lp = { l, POLLIN, 0 };
    check(8, poll(&lp, 1, 5000), 1, "poll POLLIN on the listener");
    int c = accept4(l, NULL, NULL, SOCK_NONBLOCK | SOCK_CLOEXEC);
    CHECK(9, c >= 0, "accept4");
    CHECK(10, (fcntl(c, F_GETFL) & O_NONBLOCK) != 0, "accept4 SOCK_NONBLOCK");
    CHECK(11, (fcntl(c, F_GETFD) & FD_CLOEXEC) != 0, "accept4 SOCK_CLOEXEC");
    char b[64];
    ERRNO(12, recv(c, b, sizeof b, 0), EAGAIN, "recv, nothing yet");
    int bl = socket(AF_INET, SOCK_STREAM, 0);
    ERRNO(13, recv(s, b, sizeof b, MSG_DONTWAIT), EAGAIN, "recv MSG_DONTWAIT");
    close(bl);
    check(14, send(s, "ping", 4, 0), 4, "send");
    fd_set rd;
    FD_ZERO(&rd);
    FD_SET(c, &rd);
    struct timeval tv = { 5, 0 };
    check(15, select(c + 1, &rd, NULL, NULL, &tv), 1, "select: readable");
    CHECK(16, FD_ISSET(c, &rd), "select sets the fd");
    check(17, recv(c, b, sizeof b, 0), 4, "recv the ping");
    pf.events = POLLIN;
    pf.revents = 0;
    check(18, poll(&pf, 1, 0), 0, "poll: nothing to read");
    close(c);
    pf.revents = 0;
    check(19, poll(&pf, 1, 5000), 1, "the peer closed: POLLIN");
    check(20, recv(s, b, sizeof b, 0), 0, "EOF");
    close(s);
    close(l);
}

/* ---- 4 UDP ---- */
static void g_udp(void)
{
    group = 4;
    alarm(30);
    int u1 = socket(AF_INET, SOCK_DGRAM, 0);
    int u2 = socket(AF_INET, SOCK_DGRAM, 0);
    struct sockaddr_in a1 = loop_addr(0), a2 = loop_addr(0);
    check(1, bind(u1, (struct sockaddr *)&a1, sizeof a1), 0, "bind u1");
    socklen_t al = sizeof a1;
    getsockname(u1, (struct sockaddr *)&a1, &al);
    check(2, sendto(u2, "one", 3, 0, (struct sockaddr *)&a1, sizeof a1), 3, "sendto (u2 unbound: autobind)");
    check(3, sendto(u2, "second", 6, 0, (struct sockaddr *)&a1, sizeof a1), 6, "sendto again");
    al = sizeof a2;
    getsockname(u2, (struct sockaddr *)&a2, &al);
    CHECK(4, ntohs(a2.sin_port) != 0, "u2 got a port");
    char b[64];
    struct sockaddr_in from;
    socklen_t fl = sizeof from;
    check(5, recvfrom(u1, b, sizeof b, MSG_PEEK, (struct sockaddr *)&from, &fl), 3, "MSG_PEEK");
    fl = sizeof from;
    memset(b, 0, sizeof b);
    check(6, recvfrom(u1, b, sizeof b, 0, (struct sockaddr *)&from, &fl), 3, "the first datagram");
    check(7, memcmp(b, "one", 3), 0, "its bytes");
    check(8, from.sin_port, a2.sin_port, "from u2's port");
    check(9, recv(u1, b, 2, MSG_TRUNC), 6, "MSG_TRUNC: the real length");
    check(10, connect(u2, (struct sockaddr *)&a1, sizeof a1), 0, "connect u2 to u1");
    check(11, send(u2, "conn", 4, 0), 4, "send on connected UDP");
    check(12, recv(u1, b, sizeof b, 0), 4, "received");
    struct sockaddr_in me;
    al = sizeof me;
    getsockname(u2, (struct sockaddr *)&me, &al);
    check(13, ntohl(me.sin_addr.s_addr), INADDR_LOOPBACK, "getsockname after connect: 127.0.0.1");
    ERRNO(14, sendto(u1, "x", 1, 0, NULL, 0), EDESTADDRREQ, "u1 has no peer");
    close(u1);
    close(u2);
}

/* ---- 5 names and options ---- */
static void g_names(void)
{
    group = 5;
    alarm(30);
    int port;
    int l = listener(&port, 0);
    int s = connect_to(port, 0);
    int c = accept(l, NULL, NULL);
    struct sockaddr_in a, b;
    socklen_t al = sizeof a, bl = sizeof b;
    check(1, getsockname(s, (struct sockaddr *)&a, &al), 0, "getsockname");
    check(2, getpeername(c, (struct sockaddr *)&b, &bl), 0, "getpeername");
    check(3, a.sin_port, b.sin_port, "one connection, both ends");
    al = sizeof a;
    getpeername(s, (struct sockaddr *)&a, &al);
    check(4, ntohs(a.sin_port), port, "the client's peer is the listener's port");
    ERRNO(5, getpeername(l, (struct sockaddr *)&a, &al), ENOTCONN, "a listener has no peer");
    int v = 0;
    socklen_t vl = sizeof v;
    getsockopt(s, SOL_SOCKET, SO_TYPE, &v, &vl);
    check(6, v, SOCK_STREAM, "SO_TYPE");
    v = 1;
    check(7, setsockopt(s, IPPROTO_TCP, TCP_NODELAY, &v, sizeof v), 0, "TCP_NODELAY");
    v = 0;
    getsockopt(s, IPPROTO_TCP, TCP_NODELAY, &v, &vl);
    CHECK(8, v != 0, "TCP_NODELAY reads back");
    v = 1;
    check(9, setsockopt(l, SOL_SOCKET, SO_REUSEADDR, &v, sizeof v), 0, "SO_REUSEADDR");
    struct stat st;
    check(10, fstat(s, &st), 0, "fstat");
    CHECK(11, S_ISSOCK(st.st_mode), "S_ISSOCK");
    CHECK(12, (fcntl(s, F_GETFL) & O_ACCMODE) == O_RDWR, "O_RDWR");
    v = 1;
    ERRNO(13, setsockopt(s, SOL_SOCKET, 9999, &v, sizeof v), ENOPROTOOPT, "an unknown option");
    close(c);
    close(s);
    close(l);
}

/* ---- 6 sendmsg / recvmsg ---- */
static void g_msg(void)
{
    group = 6;
    alarm(30);
    int port;
    int l = listener(&port, 0);
    int s = connect_to(port, 0);
    int c = accept(l, NULL, NULL);
    struct iovec iv = { "msg-tcp", 7 };
    struct msghdr m;
    memset(&m, 0, sizeof m);
    m.msg_iov = &iv;
    m.msg_iovlen = 1;
    check(1, sendmsg(s, &m, 0), 7, "sendmsg TCP");
    char b[32] = { 0 };
    struct iovec rv = { b, sizeof b };
    memset(&m, 0, sizeof m);
    m.msg_iov = &rv;
    m.msg_iovlen = 1;
    check(2, recvmsg(c, &m, 0), 7, "recvmsg TCP");
    check(3, memcmp(b, "msg-tcp", 7), 0, "its bytes");
    close(c);
    close(s);
    close(l);

    int u1 = socket(AF_INET, SOCK_DGRAM, 0), u2 = socket(AF_INET, SOCK_DGRAM, 0);
    struct sockaddr_in a = loop_addr(0), from;
    bind(u1, (struct sockaddr *)&a, sizeof a);
    socklen_t al = sizeof a;
    getsockname(u1, (struct sockaddr *)&a, &al);
    struct iovec dv = { "msg-udp", 7 };
    memset(&m, 0, sizeof m);
    m.msg_name = &a;
    m.msg_namelen = sizeof a;
    m.msg_iov = &dv;
    m.msg_iovlen = 1;
    check(4, sendmsg(u2, &m, 0), 7, "sendmsg UDP");
    memset(&m, 0, sizeof m);
    memset(b, 0, sizeof b);
    m.msg_name = &from;
    m.msg_namelen = sizeof from;
    m.msg_iov = &rv;
    m.msg_iovlen = 1;
    check(5, recvmsg(u1, &m, 0), 7, "recvmsg UDP");
    check(6, m.msg_namelen, sizeof from, "msg_namelen");
    check(7, ntohl(from.sin_addr.s_addr), INADDR_LOOPBACK, "the sender's address");

    /* a msghdr the caller cannot write: EFAULT, nothing taken (M12) */
    struct utsname un;
    int m12 = uname(&un) == 0 && strstr(un.release, "m12") != NULL;
    memset(&m, 0, sizeof m);
    m.msg_name = &a;
    m.msg_namelen = sizeof a;
    m.msg_iov = &dv;
    m.msg_iovlen = 1;
    struct iovec rov = { "ro-msgh", 7 };
    m.msg_iov = &rov;
    check(8, sendmsg(u2, &m, 0), 7, "sendmsg UDP (for a read-only header)");
    long pg = sysconf(_SC_PAGESIZE);
    struct msghdr *ro = mmap(NULL, pg, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    CHECK(9, ro != MAP_FAILED, "a page for the header");
    memset(b, 0, sizeof b);
    memset(ro, 0, sizeof *ro);
    ro->msg_iov = &rv;
    ro->msg_iovlen = 1;
    CHECK(10, mprotect(ro, pg, PROT_READ) == 0, "the header read-only");
    struct pollfd pu = { u1, POLLIN, 0 };
    check(14, poll(&pu, 1, 2000), 1, "the datagram arrived");     /* (M12: through netd - not at once) */
    ERRNO(11, recvmsg(u1, ro, MSG_DONTWAIT), EFAULT, "recvmsg into a read-only msghdr");
    if (m12) {
        memset(b, 0, sizeof b);
        check(12, recvfrom(u1, b, sizeof b, MSG_DONTWAIT, NULL, NULL), 7, "the datagram is still there");
        check(13, memcmp(b, "ro-msgh", 7), 0, "its bytes");
    }
    munmap(ro, pg);
    close(u1);
    close(u2);
}

/* ---- 7 a closed peer ---- */
static volatile int pipes;
static void on_pipe(int sig) { (void)sig; pipes++; }

static void g_closed(void)
{
    group = 7;
    alarm(30);
    int port;
    int l = listener(&port, 0);
    int s = connect_to(port, 0);
    int c = accept(l, NULL, NULL);
    close(c);
    char b[8];
    check(1, recv(s, b, sizeof b, 0), 0, "EOF after the peer's close");
    int e = 0;
    for (int i = 0; i < 200 && e == 0; i++) {
        if (send(s, "x", 1, MSG_NOSIGNAL) < 0)
            e = errno;
        usleep(5000);
    }
    CHECK(2, e == EPIPE || e == ECONNRESET, "MSG_NOSIGNAL: EPIPE (or ECONNRESET first)");
    signal(SIGPIPE, on_pipe);
    pipes = 0;
    errno = 0;
    long r = send(s, "x", 1, 0);
    check(3, r == -1 ? errno : 0, EPIPE, "then EPIPE");
    check(4, pipes, 1, "and SIGPIPE");
    signal(SIGPIPE, SIG_DFL);
    close(s);
    close(l);
}

/* ---- 8 the resolver ---- */
static void g_resolver(void)
{
    group = 8;
    alarm(30);
    struct addrinfo hint, *res = NULL;
    memset(&hint, 0, sizeof hint);
    hint.ai_family = AF_INET;
    hint.ai_socktype = SOCK_STREAM;
    check(1, getaddrinfo("localhost", "80", &hint, &res), 0, "getaddrinfo localhost");
    if (res != NULL) {
        struct sockaddr_in *a = (struct sockaddr_in *)res->ai_addr;
        check(2, ntohl(a->sin_addr.s_addr), INADDR_LOOPBACK, "localhost is 127.0.0.1");
        check(3, ntohs(a->sin_port), 80, "the port");
        freeaddrinfo(res);
    }
    hint.ai_flags = AI_NUMERICHOST;
    res = NULL;
    check(4, getaddrinfo("10.0.2.2", "8099", &hint, &res), 0, "getaddrinfo, a number");
    if (res != NULL)
        freeaddrinfo(res);
}

/* ---- 9 outside: reported only ---- */
static void g_outside(void)
{
    group = 9;
    alarm(40);                                  /* the resolver may try twice for 5 s */
    int s = socket(AF_INET, SOCK_STREAM, 0);
    struct sockaddr_in g;
    memset(&g, 0, sizeof g);
    g.sin_family = AF_INET;
    g.sin_port = htons(8099);
    inet_pton(AF_INET, "10.0.2.2", &g.sin_addr);
    fcntl(s, F_SETFL, O_NONBLOCK);
    int cr = connect(s, (struct sockaddr *)&g, sizeof g);
    struct pollfd pf = { s, POLLOUT, 0 };
    int err = cr == 0 ? 0 : -1;
    socklen_t el = sizeof err;
    if (cr != 0 && errno == EINPROGRESS && poll(&pf, 1, 3000) == 1)
        getsockopt(s, SOL_SOCKET, SO_ERROR, &err, &el);
    if (err == 0) {
        fcntl(s, F_SETFL, 0);
        const char req[] = "GET / HTTP/1.0\r\nHost: m12\r\n\r\n";
        write_all(s, req, sizeof req - 1);
        char b[16] = { 0 };
        long n = read_all(s, b, 12);
        printf("csock: outside: 10.0.2.2:8099 answered %ld bytes: %.12s\n", n, n > 0 ? b : "");
    } else
        printf("csock: outside: 10.0.2.2:8099 - %s (no HTTP server there: fine)\n", err > 0 ? strerror(err) : "no answer in 3 s");
    close(s);
    struct addrinfo hint, *res = NULL;
    memset(&hint, 0, sizeof hint);
    hint.ai_family = AF_INET;
    int r = getaddrinfo("example.com", "80", &hint, &res);
    if (r == 0 && res != NULL) {
        char t[32];
        inet_ntop(AF_INET, &((struct sockaddr_in *)res->ai_addr)->sin_addr, t, sizeof t);
        printf("csock: outside: example.com = %s (DNS through 10.0.2.3)\n", t);
        freeaddrinfo(res);
    } else
        printf("csock: outside: example.com not resolved: %s\n", gai_strerror(r));
}

int main(void)
{
    setvbuf(stdout, NULL, _IOLBF, 0);
    signal(SIGALRM, on_alarm);
    alarm(60);
    g_errors();
    g_tcp();
    g_nonblock();
    g_udp();
    g_names();
    g_msg();
    g_closed();
    g_resolver();
    g_outside();
    printf("csock: %d checks, %d failed\n", checks, fails);
    return fails == 0 ? 0 : 1;
}
