/* M12's native syscalls (int 0x80) for a LAL program: eax = number,
 * rcx / rdx / rbx = arguments, eax = the result (-1 + SYS_ERRNO on failure).
 * Pointers passed here are 32-bit user addresses - every address of an M12
 * process is below 1 GB. Numbers: abi/SyscallABI.inc. */
#ifndef M12_H
#define M12_H

#ifndef _GNU_SOURCE
#define _GNU_SOURCE                     /* fopencookie */
#endif
#include <fcntl.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <sys/types.h>

#define M12_SYS_SEND 3
#define M12_SYS_RECV 4
#define M12_SYS_ERRNO 43
#define M12_SYS_NOTIFY_WAIT 91
#define M12_SYS_DEV 128

#define M12_NOTIFY_MSG (1 << 30)
#define M12_NOTIFY_NET (1 << 29)    /* the VFS server has socket commands (docs/EN/Sockets.md) */

/* sockets: the network service's side (SYS_NETIO, served by the VFS server;
 * abi/SyscallABI.inc NIO_* / NC_* / NE_* / NO_*) */
#define M12_SYS_NETIO 130
#define NIO_REGISTER 1
#define NIO_FETCH 2
#define NIO_TXPULL 3
#define NIO_RXPUSH 4
#define NIO_EVENT 5
#define NIO_NEWCONN 6
#define NIO_CLOSED 7
#define NIO_CMD_BYTES 32
#define NIO_DGRAM_HDR 12
#define NC_OPEN 1
#define NC_BIND 2
#define NC_CONNECT 4
#define NC_LISTEN 8
#define NC_TX 16
#define NC_RXSPACE 32
#define NC_SHUTWR 64
#define NC_CLOSE 128
#define NC_ABORT 256
#define NC_OPTS 512
#define NO_NODELAY 1
#define NO_KEEPALIVE 2
#define NO_REUSEADDR 4
#define NE_CONNECTED 1
#define NE_ERROR 2
#define NE_EOF 3
#define NE_IFADDR 4

#define DEV_MANAGER 0
#define DEV_CFG_READ 1
#define DEV_CFG_WRITE 2
#define DEV_ADD 3
#define DEV_ASSIGN 4
#define DEV_INFO 5
#define DEV_MAP_BAR 6
#define DEV_COMMAND 7
#define DEV_DMA_ALLOC 10
#define DEV_DMA_FREE 11
#define DEV_RELEASE 12
#define DEV_MSI_BIND 14

static inline int m12_sys(int nr, long a1, long a2, long a3)
{
    long r;
    __asm__ volatile("int $0x80" : "=a"(r) : "a"((long)nr), "c"(a1), "d"(a2), "b"(a3) : "memory");
    return (int)r;
}

static inline int m12_errno(void) { return m12_sys(M12_SYS_ERRNO, 0, 0, 0); }

/* one wait for device interrupts (their bits), messages (M12_NOTIFY_MSG) and
 * signals (-1, EINTR) */
static inline int m12_notify_wait(int flags) { return m12_sys(M12_SYS_NOTIFY_WAIT, flags, 0, 0); }

/* the console stream (SYS_WRITE: a NUL-terminated string -> the bytes taken,
 * 0 = the stream is full: yield and go on) - for a service with no stdout */
#define M12_SYS_WRITE 0
#define M12_SYS_YIELD 2
static inline void m12_console(const char *s)
{
    while (*s) {
        int n = m12_sys(M12_SYS_WRITE, (long)(uintptr_t)s, 0, 0);
        if (n < 0)
            return;
        if (n == 0)
            m12_sys(M12_SYS_YIELD, 0, 0, 0);
        s += n;
    }
}

/* stdout / stderr when the process was started without them (the PCI
 * manager gives its drivers and services no fds): the console stream */
static inline ssize_t m12_console_write(void *cookie, const char *buf, size_t n)
{
    (void)cookie;
    char part[256];
    size_t done = 0;
    while (done < n) {
        size_t k = n - done < sizeof part - 1 ? n - done : sizeof part - 1;
        memcpy(part, buf + done, k);
        part[k] = 0;
        m12_console(part);
        done += k;
    }
    return (ssize_t)n;
}

static inline void m12_console_stdio(void)
{
    if (fcntl(1, F_GETFD) >= 0)
        return;
    cookie_io_functions_t io = { NULL, m12_console_write, NULL, NULL };
    FILE *f = fopencookie(NULL, "w", io);
    if (f != NULL) {
        stdout = f;
        stderr = f;
    }
}

/* shared memory (Mach-style: a message carries it, mapped on receipt) */
#define M12_SYS_SHM_CREATE 56
#define M12_SYS_SHM_DETACH 58
#define M12_SYS_SEND_SHM 59
#define M12_SYS_RECV_SHM 60
static inline int m12_shm_create(int bytes) { return m12_sys(M12_SYS_SHM_CREATE, bytes, 0, 0); }
static inline int m12_shm_detach(int handle) { return m12_sys(M12_SYS_SHM_DETACH, handle, 0, 0); }
static inline int m12_send_shm(int pid, int type, int handle) { return m12_sys(M12_SYS_SEND_SHM, pid, type, handle); }
/* the next shm message: its address in this process; sender / type / length out.
 * The whole rax: the shm window is in the high window. */
static inline void *m12_recv_shm(int *sender, int *type, int *len)
{
    long r;
    __asm__ volatile("int $0x80" : "=a"(r) : "a"((long)M12_SYS_RECV_SHM), "c"((long)(uintptr_t)sender), "d"((long)(uintptr_t)type), "b"((long)(uintptr_t)len) : "memory");
    if (r == -1)
        return NULL;
    return (void *)(uintptr_t)r;
}

/* SYS_NETIO(op | id << 8, buf, len): the count, or -1 (errno: m12_errno).
 * The timer's SIGALRM (no SA_RESTART: it must end the event wait) can take
 * back a call the VFS has not started yet - EINTR, nothing done: again. */
static inline int m12_netio(int op, int id, void *buf, int len)
{
    int r;
    do
        r = m12_sys(M12_SYS_NETIO, op | (id << 8), (long)(uintptr_t)buf, len);
    while (r == -1 && m12_errno() == 4);
    return r;
}

/* the mailbox: one int a message */
static inline int m12_send(int pid, int data) { return m12_sys(M12_SYS_SEND, pid, data, 0); }
static inline int m12_recv(int *sender) { return m12_sys(M12_SYS_RECV, (long)(uintptr_t)sender, 0, 0); }

/* SYS_DEV with its 8-int block (block[6]/[7]: DMA_ALLOC's bus address) */
static int m12_devblk[8];
static inline int m12_dev(int op, int a, int b, int c)
{
    m12_devblk[0] = a;
    m12_devblk[1] = b;
    m12_devblk[2] = c;
    m12_devblk[3] = 0;
    m12_devblk[6] = 0;
    m12_devblk[7] = 0;
    return m12_sys(M12_SYS_DEV, op, (long)(uintptr_t)m12_devblk, 0);
}
/* DEV_MAP_BAR / DEV_DMA_ALLOC: the address, whole (device windows are in the
 * high window, where m12_dev's int cut them), or -1 */
static inline long m12_dev_addr(int op, int a, int b, int c)
{
    long r;
    m12_devblk[0] = a;
    m12_devblk[1] = b;
    m12_devblk[2] = c;
    m12_devblk[3] = 0;
    m12_devblk[6] = 0;
    m12_devblk[7] = 0;
    __asm__ volatile("int $0x80" : "=a"(r) : "a"((long)M12_SYS_DEV), "c"((long)op), "d"((long)(uintptr_t)m12_devblk), "b"(0L) : "memory");
    return r;
}
static inline uint64_t m12_dev_phys(void)
{
    return (uint32_t)m12_devblk[6] | ((uint64_t)(uint32_t)m12_devblk[7] << 32);
}

/* device registers: one access each, never cached or reordered by the
 * compiler (the BAR is mapped uncached, so neither by the CPU) */
static inline uint32_t mmio_rd(volatile void *base, uint32_t off)
{
    uint32_t v = *(volatile uint32_t *)((volatile char *)base + off);
    __asm__ volatile("" ::: "memory");
    return v;
}
static inline void mmio_wr(volatile void *base, uint32_t off, uint32_t v)
{
    __asm__ volatile("" ::: "memory");   /* descriptors written before the doorbell */
    *(volatile uint32_t *)((volatile char *)base + off) = v;
}

#endif
