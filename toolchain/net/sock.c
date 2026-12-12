/* Sockets in netd (docs/EN/Sockets.md): the protocol side of the sockets the
 * VFS server keeps. The VFS owns the fds, the buffers and the waiting
 * callers; this file owns the lwIP control blocks, one per VFS socket id.
 *
 * The VFS wakes netd with M12_NOTIFY_NET; netd then fetches the commands
 * (NIO_FETCH: NC_* bits per socket) and moves data with NIO_TXPULL /
 * NIO_RXPUSH, reporting with NIO_EVENT / NIO_NEWCONN / NIO_CLOSED. Every
 * NETIO call is answered at once by the VFS - netd never waits on it.
 *
 * Flow control: received TCP data stays in lwIP pbufs (and lwIP's window
 * stays closed for it) until the VFS takes it; NC_RXSPACE says there is
 * room again. Data to send is pulled only as far as lwIP can take it
 * (tcp_sndbuf); the rest waits in the VFS buffer for the next sent callback. */
#define _GNU_SOURCE
#include <stdint.h>
#include <string.h>

#include "lwip/ip_addr.h"
#include "lwip/netif.h"
#include "lwip/pbuf.h"
#include "lwip/tcp.h"
#include "lwip/udp.h"

#include "m12.h"
#include "sock.h"

#define NS_MAX 128                       /* = the VFS's SOCK_LIMIT */
#define TXCHUNK 16384

struct nsock {
    int used;
    int type;                            /* 1 TCP, 2 UDP */
    int listening;
    struct tcp_pcb *tcp;
    struct udp_pcb *udp;
    struct pbuf *rxq;                    /* received, not yet taken by the VFS */
    int eof;                             /* the peer closed: NE_EOF once rxq is empty */
    int txpend;                          /* the VFS may hold bytes to send */
    int shutwr;                          /* NC_SHUTWR: once everything is sent */
    int closing;                         /* NC_CLOSE: once everything is sent */
    int connecting;
};

static struct nsock ns[NS_MAX];
static int registered;
static uint8_t txbuf[TXCHUNK];
static uint8_t dgbuf[65536 + NIO_DGRAM_HDR];
static uint8_t cmds[64 * NIO_CMD_BYTES];

/* ---- talking to the VFS ---- */

static void event(int id, int kind, int a, int b)
{
    int ev[4] = { kind, a, b, 0 };
    m12_netio(NIO_EVENT, id, ev, sizeof ev);
}

static int errno_of(err_t e)
{
    switch (e) {
    case ERR_MEM: return 105;            /* ENOBUFS */
    case ERR_BUF: return 105;
    case ERR_TIMEOUT: return 110;        /* ETIMEDOUT */
    case ERR_RTE: return 101;            /* ENETUNREACH */
    case ERR_INPROGRESS: return 115;
    case ERR_VAL: return 22;
    case ERR_USE: return 98;             /* EADDRINUSE */
    case ERR_ALREADY: return 114;
    case ERR_ISCONN: return 106;
    case ERR_CONN: return 107;           /* ENOTCONN */
    case ERR_IF: return 100;             /* ENETDOWN */
    case ERR_ABRT: return 103;           /* ECONNABORTED */
    case ERR_RST: return 104;            /* ECONNRESET */
    case ERR_CLSD: return 107;
    case ERR_ARG: return 22;
    default: return 5;                   /* EIO */
    }
}

static uint32_t ip_of(const ip_addr_t *a) { return ip4_addr_get_u32(ip_2_ip4(a)); }

static void set_ip(ip_addr_t *a, uint32_t v) { ip_addr_set_ip4_u32(a, v); }

/* the local address a datagram to `peer` leaves from */
static uint32_t local_for(uint32_t peer)
{
    if ((peer & 0xFF) == 127)
        return peer;
    if (netif_default != NULL)
        return ip4_addr_get_u32(netif_ip4_addr(netif_default));
    return 0;
}

static void finish(int id)
{
    struct nsock *s = &ns[id];
    if (s->rxq != NULL)
        pbuf_free(s->rxq);
    memset(s, 0, sizeof *s);
    m12_netio(NIO_CLOSED, id, NULL, 0);
}

/* ---- TCP ---- */

static void tcp_detach(struct tcp_pcb *pcb)
{
    tcp_arg(pcb, NULL);
    if (pcb->state == LISTEN) {
        tcp_accept(pcb, NULL);           /* recv/sent/err on a listener: an lwIP assertion */
        return;
    }
    tcp_recv(pcb, NULL);
    tcp_sent(pcb, NULL);
    tcp_err(pcb, NULL);
}

static void close_now(int id)
{
    struct nsock *s = &ns[id];
    if (s->tcp != NULL) {
        tcp_detach(s->tcp);
        if (tcp_close(s->tcp) != ERR_OK)
            tcp_abort(s->tcp);
        s->tcp = NULL;
    }
    if (s->udp != NULL) {
        udp_remove(s->udp);
        s->udp = NULL;
    }
    finish(id);
}

static void abort_now(int id)
{
    struct nsock *s = &ns[id];
    if (s->tcp != NULL) {
        tcp_detach(s->tcp);
        tcp_abort(s->tcp);
        s->tcp = NULL;
    }
    close_now(id);
}

/* received bytes to the VFS, as far as it takes them */
static void pump_rx(int id)
{
    struct nsock *s = &ns[id];
    while (s->rxq != NULL) {
        int n = s->rxq->tot_len;
        if (n > TXCHUNK)
            n = TXCHUNK;
        pbuf_copy_partial(s->rxq, dgbuf, (u16_t)n, 0);
        int took = m12_netio(NIO_RXPUSH, id, dgbuf, n);
        if (took <= 0)
            return;                      /* full: NC_RXSPACE brings us back */
        s->rxq = pbuf_free_header(s->rxq, (u16_t)took);
        if (s->tcp != NULL)
            tcp_recved(s->tcp, (u16_t)took);
        if (took < n)
            return;
    }
    if (s->eof) {
        s->eof = 0;
        event(id, NE_EOF, 0, 0);
    }
}

/* bytes the VFS holds to send, as far as lwIP takes them */
static void pump_tx(int id)
{
    struct nsock *s = &ns[id];
    if (s->type == 2) {
        while (s->txpend) {
            int n = m12_netio(NIO_TXPULL, id, dgbuf, sizeof dgbuf);
            if (n < NIO_DGRAM_HDR) {
                s->txpend = 0;
                break;
            }
            uint32_t ip, port, len;
            memcpy(&ip, dgbuf, 4);
            memcpy(&port, dgbuf + 4, 4);
            memcpy(&len, dgbuf + 8, 4);
            struct pbuf *p = pbuf_alloc(PBUF_TRANSPORT, (u16_t)len, PBUF_RAM);
            if (p == NULL)
                continue;                /* UDP: dropped */
            pbuf_take(p, dgbuf + NIO_DGRAM_HDR, (u16_t)len);
            ip_addr_t to;
            set_ip(&to, ip);
            if (s->udp != NULL)
                udp_sendto(s->udp, p, &to, (u16_t)port);
            pbuf_free(p);
        }
        return;
    }
    if (s->tcp == NULL)
        return;
    while (s->txpend) {
        int room = tcp_sndbuf(s->tcp);
        if (room <= 0 || tcp_sndqueuelen(s->tcp) >= TCP_SND_QUEUELEN - 4)
            break;                       /* the sent callback brings us back */
        if (room > TXCHUNK)
            room = TXCHUNK;
        int n = m12_netio(NIO_TXPULL, id, txbuf, room);
        if (n <= 0) {
            s->txpend = 0;
            break;
        }
        if (tcp_write(s->tcp, txbuf, (u16_t)n, TCP_WRITE_FLAG_COPY) != ERR_OK) {
            /* lwIP refused what tcp_sndbuf allowed: the connection is broken */
            event(id, NE_ERROR, 105, 0);
            break;
        }
    }
    tcp_output(s->tcp);
    if (!s->txpend) {
        if (s->shutwr) {
            s->shutwr = 0;
            tcp_shutdown(s->tcp, 0, 1);
        }
        if (s->closing)
            close_now(id);
    }
}

static err_t on_recv(void *arg, struct tcp_pcb *pcb, struct pbuf *p, err_t err)
{
    (void)pcb; (void)err;
    int id = (int)(intptr_t)arg;
    struct nsock *s = &ns[id];
    if (p == NULL) {
        s->eof = 1;                      /* after what is still queued */
        pump_rx(id);
        return ERR_OK;
    }
    if (s->rxq == NULL)
        s->rxq = p;
    else
        pbuf_cat(s->rxq, p);
    pump_rx(id);
    return ERR_OK;
}

static err_t on_sent(void *arg, struct tcp_pcb *pcb, u16_t len)
{
    (void)pcb; (void)len;
    int id = (int)(intptr_t)arg;
    pump_tx(id);
    return ERR_OK;
}

static void on_err(void *arg, err_t err)
{
    int id = (int)(intptr_t)arg;
    struct nsock *s = &ns[id];
    s->tcp = NULL;                       /* lwIP freed it */
    if (s->closing) {
        finish(id);
        return;
    }
    int e = errno_of(err);
    if (s->connecting && err == ERR_RST)
        e = 111;                         /* ECONNREFUSED */
    if (s->connecting && err == ERR_ABRT)
        e = 110;                         /* ETIMEDOUT: the SYN was never answered */
    s->connecting = 0;
    event(id, NE_ERROR, e, 0);
}

static err_t on_connected(void *arg, struct tcp_pcb *pcb, err_t err)
{
    int id = (int)(intptr_t)arg;
    ns[id].connecting = 0;
    if (err != ERR_OK) {
        event(id, NE_ERROR, errno_of(err), 0);
        return ERR_OK;
    }
    event(id, NE_CONNECTED, (int)ip_of(&pcb->local_ip), pcb->local_port);
    pump_tx(id);
    return ERR_OK;
}

static void tcp_attach(int id, struct tcp_pcb *pcb)
{
    tcp_arg(pcb, (void *)(intptr_t)id);
    tcp_recv(pcb, on_recv);
    tcp_sent(pcb, on_sent);
    tcp_err(pcb, on_err);
}

static err_t on_accept(void *arg, struct tcp_pcb *newpcb, err_t err)
{
    int lid = (int)(intptr_t)arg;
    if (err != ERR_OK || newpcb == NULL)
        return ERR_VAL;
    int info[4] = { (int)ip_of(&newpcb->remote_ip), newpcb->remote_port,
                    (int)ip_of(&newpcb->local_ip), newpcb->local_port };
    int id = m12_netio(NIO_NEWCONN, lid, info, sizeof info);
    if (id < 0 || id >= NS_MAX) {
        tcp_abort(newpcb);               /* the backlog is full */
        return ERR_ABRT;
    }
    struct nsock *s = &ns[id];
    memset(s, 0, sizeof *s);
    s->used = 1;
    s->type = 1;
    s->tcp = newpcb;
    tcp_attach(id, newpcb);
    tcp_backlog_accepted(newpcb);        /* the VFS keeps the backlog (NIO_NEWCONN) */
    return ERR_OK;
}

/* ---- UDP ---- */

static void on_udp(void *arg, struct udp_pcb *pcb, struct pbuf *p, const ip_addr_t *addr, u16_t port)
{
    (void)pcb;
    int id = (int)(intptr_t)arg;
    uint32_t hdr[3] = { ip_of(addr), port, p->tot_len };
    memcpy(dgbuf, hdr, NIO_DGRAM_HDR);       /* tot_len <= 65535: it fits */
    pbuf_copy_partial(p, dgbuf + NIO_DGRAM_HDR, p->tot_len, 0);
    m12_netio(NIO_RXPUSH, id, dgbuf, NIO_DGRAM_HDR + p->tot_len);       /* full: dropped */
    pbuf_free(p);
}

/* ---- the commands ---- */

static void command(const int *r)
{
    int id = r[0], bits = r[1], type = r[2];
    uint32_t lip = (uint32_t)r[3], pip = (uint32_t)r[5];
    int lport = r[4], pport = r[6], backlog = r[7] & 0xFFFF, opts = (r[7] >> 16) & 0xFFFF;
    if (id < 0 || id >= NS_MAX)
        return;
    struct nsock *s = &ns[id];
    ip_addr_t a;

    if (bits & NC_OPEN) {
        if (s->used)
            abort_now(id);               /* a stale one (never happens): replaced */
        memset(s, 0, sizeof *s);
        s->used = 1;
        s->type = type;
        if (type == 1) {
            s->tcp = tcp_new();
            if (s->tcp != NULL) {
                ip_set_option(s->tcp, SOF_REUSEADDR);
                tcp_attach(id, s->tcp);
            }
        } else {
            s->udp = udp_new();
            if (s->udp != NULL) {
                ip_set_option(s->udp, SOF_REUSEADDR);
                udp_recv(s->udp, on_udp, (void *)(intptr_t)id);
            }
        }
        if (s->tcp == NULL && s->udp == NULL)
            event(id, NE_ERROR, 105, 0);
    }
    if (!s->used)
        return;
    if ((bits & NC_OPTS) && s->tcp != NULL) {
        if (opts & NO_NODELAY)
            tcp_nagle_disable(s->tcp);
        else
            tcp_nagle_enable(s->tcp);
        if (opts & NO_KEEPALIVE)
            ip_set_option(s->tcp, SOF_KEEPALIVE);
        else
            ip_reset_option(s->tcp, SOF_KEEPALIVE);
    }
    if (bits & NC_BIND) {
        set_ip(&a, lip);
        err_t e = ERR_VAL;
        if (s->tcp != NULL)
            e = tcp_bind(s->tcp, &a, (u16_t)lport);
        else if (s->udp != NULL)
            e = udp_bind(s->udp, &a, (u16_t)lport);
        if (e != ERR_OK)
            event(id, NE_ERROR, errno_of(e), 0);
    }
    if (bits & NC_CONNECT) {
        set_ip(&a, pip);
        if (s->tcp != NULL) {
            s->connecting = 1;
            err_t e = tcp_connect(s->tcp, &a, (u16_t)pport, on_connected);
            if (e != ERR_OK) {
                s->connecting = 0;
                event(id, NE_ERROR, errno_of(e), 0);
            }
        } else if (s->udp != NULL) {
            err_t e = udp_connect(s->udp, &a, (u16_t)pport);
            if (e != ERR_OK)
                event(id, NE_ERROR, errno_of(e), 0);
            else
                event(id, NE_CONNECTED, (int)local_for(pip), s->udp->local_port);
        }
    }
    if ((bits & NC_LISTEN) && s->tcp != NULL) {
        err_t e = ERR_OK;
        struct tcp_pcb *l = tcp_listen_with_backlog_and_err(s->tcp, (u8_t)(backlog > 0 ? backlog : 1), &e);
        if (l == NULL)
            event(id, NE_ERROR, errno_of(e), 0);
        else {
            s->tcp = l;
            s->listening = 1;
            tcp_arg(l, (void *)(intptr_t)id);
            tcp_accept(l, on_accept);
        }
    }
    if (bits & NC_RXSPACE)
        pump_rx(id);
    if (bits & NC_TX)
        s->txpend = 1;
    if (bits & NC_SHUTWR)
        s->shutwr = 1;
    if (bits & NC_ABORT) {
        abort_now(id);
        return;
    }
    if (bits & NC_CLOSE) {
        s->closing = 1;
        s->txpend = 1;                   /* send what is left, then close */
        if (s->listening || s->type == 2 || s->tcp == NULL) {
            close_now(id);
            return;
        }
    }
    if (s->txpend || s->shutwr || s->closing)
        pump_tx(id);
}

/* ---- the event loop's entry points ---- */

void sock_init(void)
{
    registered = m12_netio(NIO_REGISTER, 0, NULL, 0) == 0;
}

void sock_ifaddr(uint32_t addr, uint32_t mask)
{
    if (registered)
        event(0, NE_IFADDR, (int)addr, (int)mask);
}

/* the VFS has commands (M12_NOTIFY_NET): fetch them all */
void sock_service(void)
{
    if (!registered)
        return;
    for (;;) {
        int n = m12_netio(NIO_FETCH, 0, cmds, sizeof cmds);
        if (n <= 0)
            break;
        for (int i = 0; i < n; i++)
            command((const int *)(cmds + i * NIO_CMD_BYTES));
        if (n < 64)
            break;
    }
}

/* 1 if a loopback packet waits (127.0.0.1, our own address) */
int sock_loop_pending(void)
{
    struct netif *n;
    NETIF_FOREACH(n) {
        if (n->loop_first != NULL)
            return 1;
    }
    return 0;
}
