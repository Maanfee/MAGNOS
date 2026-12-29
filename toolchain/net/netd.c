/* SRV/NET.ELF - netd, M12's network stack (docs/EN/Network.md): lwIP 2.2
 * TCP/IP and the sockets' protocol side (sock.c). The network card is
 * driven by its own process (DRV/E1000.ELF, e1000d.c); frames go between the
 * two through the rings of netdrv.h, which this process owns. The PCI
 * manager starts both, names this one the network stack (DEV_NETSTACK) and
 * tells it the driver's pid - again whenever the driver is restarted.
 * Pid 0: no card, or none with a driver that works. Then there is no
 * Ethernet interface, only lwIP's loopback: sockets over 127.0.0.1 work,
 * any other address is ENETUNREACH.
 *
 * One event loop, one wait (SYS_NOTIFY_WAIT with messages): a message
 * (the driver's ND_MSG_WAKE, the manager's ND_MSG_DRIVER, or a control
 * request), the VFS server's socket commands (NOTIFY_NET), or the 50 ms
 * timer (SIGALRM - the wait ends with EINTR) for lwIP's timers. Received
 * frames are taken a budget at a time; with frames left the loop goes round
 * again without waiting.
 *
 * Control messages (one int: op << 24 | arg; the answer is one int sent back
 * to the sender) - `test net`'s interface; applications use sockets
 * (sock.c, docs/EN/Sockets.md):
 *   1 STATUS          -> the IPv4 address (host order), 0 before DHCP
 *   2 PING  host      -> echo round trip in ms to (address & netmask) | host,
 *                        -1 no answer in 2 s
 *   3 DNS   name#     -> the address of a known name (0 example.com,
 *                        1 kernel.org), -1 not resolved
 *   4 HTTP  port      -> a TCP connection to the gateway (QEMU: the host's
 *                        127.0.0.1) port, "GET / HTTP/1.0": bytes received
 *                        when the reply starts with HTTP/1., -2 another
 *                        reply, -1 no connection
 *   5 STATS which     -> 0 frames received, 1 sent, 2 interrupts, 3 frames
 *                        dropped, 4 link up, 5 gateway, 6 netmask, 7 DNS
 *                        server, 8 the driver's pid
 *   6 RESETDRV        -> 0: the driver is asked to exit (the PCI manager starts
 *                        a new one, which gets the same rings), -1 none
 * One request of a kind at a time (-16 EBUSY otherwise). */
#define _GNU_SOURCE
#include <errno.h>
#include <execinfo.h>
#include <fcntl.h>
#include <signal.h>
#include <ucontext.h>
#include <stdio.h>
#include <string.h>
#include <sys/time.h>
#include <time.h>
#include <unistd.h>

#include "lwip/init.h"
#include "lwip/netif.h"
#include "lwip/etharp.h"
#include "lwip/dhcp.h"
#include "lwip/dns.h"
#include "lwip/raw.h"
#include "lwip/tcp.h"
#include "lwip/udp.h"
#include "lwip/timeouts.h"
#include "lwip/inet_chksum.h"
#include "lwip/prot/icmp.h"
#include "lwip/prot/ip4.h"
#include "netif/ethernet.h"

#include "m12.h"
#include "netdrv.h"
#include "sock.h"

#define RX_BUDGET 64
#define CMD_STATUS 1
#define CMD_PING 2
#define CMD_DNS 3
#define CMD_HTTP 4
#define CMD_STATS 5
#define CMD_RESETDRV 6
#define CMD_FLOOD 7                    /* test net: arg UDP frames to the gateway at once - the send ring fills */

static struct netif nif;
static uint8_t mac[6];
static unsigned long st_drop;          /* frames lwIP had no room for, or the send ring was full */
static unsigned long st_full;          /* of those: the send ring was full (test sock: a flood) */
static int reported;
static struct nd_ring *rxr, *txr;      /* receive: we consume; send: we produce */
static int rx_handle = -1, tx_handle = -1;
static int driver_pid = -1, manager_pid = -1;
static int no_card;                    /* the manager said so (pid 0): loopback only */
static uint32_t link_seen;

u32_t sys_now(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (u32_t)(ts.tv_sec * 1000 + ts.tv_nsec / 1000000);
}

static void on_tick(int sig)
{
    (void)sig;
}

/* a fatal signal: say where (the PCI manager restarts the service) */
static void on_fatal(int sig, siginfo_t *si, void *ctx)
{
    ucontext_t *uc = ctx;
    printf("net: fatal signal %d, address %p, rip %#llx, calls:", sig, si->si_addr,
           (unsigned long long)uc->uc_mcontext.gregs[REG_RIP]);
    void *frames[16];
    int n = backtrace(frames, 16);
    for (int i = 0; i < n; i++)
        printf(" %p", frames[i]);
    printf("\n");
    fflush(stdout);
    signal(sig, SIG_DFL);
    raise(sig);
}

/* ---- the driver's rings (netdrv.h) ---- */

static void wake_driver(void)
{
    if (driver_pid > 0)
        m12_send(driver_pid, ND_MSG_WAKE);    /* never blocks; a full mailbox already holds a wake */
}

/* a ring of ours: created, mapped here (sent to ourselves), reset */
static int ring_make(int *handle, struct nd_ring **ring)
{
    int h = m12_shm_create(ND_SHM_BYTES);
    if (h < 0 || m12_send_shm(getpid(), 0, h) != 0)
        return -1;
    int from = -1, type = 0, len = 0;
    void *va = m12_recv_shm(&from, &type, &len);
    if (va == NULL)
        return -1;
    *handle = h;
    *ring = va;
    nd_reset(*ring);
    return 0;
}

/* the rings, empty, to the driver (a new driver - also a restarted one) */
static void rings_to(int pid)
{
    driver_pid = pid;
    rxr->ready = 0;
    nd_reset(rxr);
    nd_reset(txr);
    m12_send_shm(pid, ND_SHM_RX | rx_handle, rx_handle);
    m12_send_shm(pid, ND_SHM_TX | tx_handle, tx_handle);
    m12_send(pid, ND_MSG_ATTACH);
}

/* a message of the driver's protocol: the manager's word on the driver, or
 * a driver's wake (nothing to do - the loop looks at the rings); 0 for
 * anything else (a control request) */
static int driver_msg(int sender, int msg)
{
    if (ND_MSG_TAG(msg) == ND_MSG_TAG(ND_MSG_DRIVER)) {
        if (sender == manager_pid) {
            if ((msg & 0xFFFFFF) == 0)
                no_card = driver_pid < 0;
            else
                rings_to(msg & 0xFFFFFF);
        }
        return 1;
    }
    return ND_MSG_TAG(msg) == ND_MSG_TAG(ND_MSG_WAKE);
}

/* ---- the netif: lwIP <-> the rings ---- */

static err_t linkoutput(struct netif *n, struct pbuf *p)
{
    (void)n;
    if (!rxr->ready || p->tot_len > ND_SLOT) {
        st_drop++;
        return ERR_MEM;
    }
    if (nd_count(txr) >= ND_SLOTS) {
        /* full: `full` first, then the count again (as pump_rx in e1000d.c).
         * The driver frees a slot, then reads `full`: freed between our
         * count and our store, it saw 0 and sent no wake - the slot is
         * taken now instead of the frame waiting for a retransmission */
        txr->full = 1;                           /* the driver wakes us when it frees a slot */
        nd_fence();
        if (nd_count(txr) >= ND_SLOTS) {
            st_drop++;
            st_full++;
            return ERR_MEM;                      /* TCP sends it again */
        }
        txr->full = 0;
    }
    uint32_t h = txr->head;
    txr->len[h % ND_SLOTS] = pbuf_copy_partial(p, nd_slot(txr, h), p->tot_len, 0);
    __asm__ volatile("" ::: "memory");           /* the frame before the head (x64: stores in order) */
    txr->head = h + 1;
    nd_fence();
    if (txr->sleeping) {
        txr->sleeping = 0;
        wake_driver();
    }
    return ERR_OK;
}

static err_t nif_init(struct netif *n)
{
    n->name[0] = 'e';
    n->name[1] = '0';
    n->output = etharp_output;
    n->linkoutput = linkoutput;
    n->mtu = 1500;
    n->hwaddr_len = 6;
    memcpy(n->hwaddr, mac, 6);
    n->flags = NETIF_FLAG_BROADCAST | NETIF_FLAG_ETHARP | NETIF_FLAG_ETHERNET;
    return ERR_OK;
}

/* the received frames, at most `budget`: 1 if some are left */
static int rx_poll(int budget)
{
    int took = 0;
    while (budget-- > 0 && rxr->ready && nd_count(rxr) > 0) {
        uint32_t t = rxr->tail;
        uint32_t len = rxr->len[t % ND_SLOTS];
        if (len > 0 && len <= ND_SLOT) {
            struct pbuf *p = pbuf_alloc(PBUF_RAW, (u16_t)len, PBUF_POOL);
            if (p != NULL) {
                pbuf_take(p, nd_slot(rxr, t), (u16_t)len);
                if (nif.input(p, &nif) != ERR_OK)
                    pbuf_free(p);
            } else
                st_drop++;
        }
        __asm__ volatile("" ::: "memory");
        rxr->tail = t + 1;
        took = 1;
    }
    if (took) {
        nd_fence();
        if (rxr->full) {
            rxr->full = 0;                       /* the driver left frames in the card: room now */
            wake_driver();
        }
    }
    return rxr->ready && nd_count(rxr) > 0;
}

/* the driver's link state, as it publishes it */
static void link_poll(void)
{
    if (!rxr->ready || rxr->link == link_seen)
        return;
    link_seen = rxr->link;
    if (link_seen)
        netif_set_link_up(&nif);
    else
        netif_set_link_down(&nif);
}

/* ---- control requests ---- */

struct pending {
    int sender;                 /* -1: none */
    u32_t deadline;
};

static struct pending pping = { -1, 0 }, pdns = { -1, 0 }, phttp = { -1, 0 };
static struct raw_pcb *icmp_pcb;
static u16_t ping_seq;
static u32_t ping_sent;
static struct tcp_pcb *http_pcb;
static int http_bytes, http_ok;
static char http_head[8];

static void answer(struct pending *pd, int value)
{
    if (pd->sender >= 0)
        m12_send(pd->sender, value);
    pd->sender = -1;
}

static int ping_err, icmp_seen, icmp_last;      /* diagnostics: STATS 9-12 */

static u8_t ping_recv(void *arg, struct raw_pcb *pcb, struct pbuf *p, const ip_addr_t *addr)
{
    (void)arg; (void)pcb; (void)addr;
    icmp_seen++;
    if (p->tot_len >= IP_HLEN + sizeof(struct icmp_echo_hdr)) {
        struct icmp_echo_hdr d;
        pbuf_copy_partial(p, &d, sizeof d, IP_HLEN);
        icmp_last = (d.type << 16) | lwip_ntohs(d.seqno);
    }
    if (pping.sender < 0 || p->tot_len < IP_HLEN + sizeof(struct icmp_echo_hdr))
        return 0;
    struct icmp_echo_hdr h;
    pbuf_copy_partial(p, &h, sizeof h, IP_HLEN);
    if (h.type != ICMP_ER || h.id != PP_HTONS(0x4D31) || h.seqno != lwip_htons(ping_seq))
        return 0;
    answer(&pping, (int)(sys_now() - ping_sent));
    pbuf_free(p);
    return 1;
}

static int ping_start(int host)
{
    ip_addr_t to;
    ip4_addr_set_u32(&to, (ip4_addr_get_u32(netif_ip4_addr(&nif)) & ip4_addr_get_u32(netif_ip4_netmask(&nif)))
                           | lwip_htonl((u32_t)host));
    struct pbuf *p = pbuf_alloc(PBUF_IP, sizeof(struct icmp_echo_hdr) + 32, PBUF_RAM);
    if (p == NULL)
        return -1;
    struct icmp_echo_hdr *h = p->payload;
    ICMPH_TYPE_SET(h, ICMP_ECHO);
    ICMPH_CODE_SET(h, 0);
    h->id = PP_HTONS(0x4D31);
    h->seqno = lwip_htons(++ping_seq);
    memset((char *)h + sizeof *h, 'm', 32);
    h->chksum = 0;
    h->chksum = inet_chksum(h, p->len);
    ping_sent = sys_now();
    err_t e = raw_sendto(icmp_pcb, p, &to);
    ping_err = e;
    pbuf_free(p);
    return e == ERR_OK ? 0 : -1;
}

static void dns_found(const char *name, const ip_addr_t *addr, void *arg)
{
    (void)name; (void)arg;
    answer(&pdns, addr ? (int)lwip_ntohl(ip4_addr_get_u32(addr)) : -1);
}

static const char *const dns_names[] = { "example.com", "kernel.org" };

static void http_done(int value)
{
    if (http_pcb != NULL) {
        tcp_arg(http_pcb, NULL);
        tcp_recv(http_pcb, NULL);
        tcp_err(http_pcb, NULL);
        if (tcp_close(http_pcb) != ERR_OK)
            tcp_abort(http_pcb);
        http_pcb = NULL;
    }
    answer(&phttp, value);
}

static err_t http_recv(void *arg, struct tcp_pcb *pcb, struct pbuf *p, err_t err)
{
    (void)arg; (void)err;
    if (p == NULL) {                                 /* the server closed: done */
        http_done(http_ok ? http_bytes : -2);
        return ERR_OK;
    }
    if (http_bytes < 7) {
        int n = p->tot_len < 7 - http_bytes ? p->tot_len : 7 - http_bytes;
        pbuf_copy_partial(p, http_head + http_bytes, (u16_t)n, 0);
        if (http_bytes + n >= 7)
            http_ok = memcmp(http_head, "HTTP/1.", 7) == 0;
    }
    http_bytes += p->tot_len;
    tcp_recved(pcb, p->tot_len);
    pbuf_free(p);
    return ERR_OK;
}

static void http_err(void *arg, err_t err)
{
    (void)arg; (void)err;
    http_pcb = NULL;                                 /* lwIP freed it */
    answer(&phttp, -1);
}

static err_t http_connected(void *arg, struct tcp_pcb *pcb, err_t err)
{
    (void)arg;
    static const char req[] = "GET / HTTP/1.0\r\nHost: m12\r\n\r\n";
    if (err != ERR_OK) {
        http_done(-1);
        return ERR_OK;
    }
    tcp_write(pcb, req, sizeof req - 1, TCP_WRITE_FLAG_COPY);
    tcp_output(pcb);
    return ERR_OK;
}

static int http_start(int port)
{
    http_pcb = tcp_new();
    if (http_pcb == NULL)
        return -1;
    http_bytes = 0;
    http_ok = 0;
    tcp_arg(http_pcb, NULL);
    tcp_recv(http_pcb, http_recv);
    tcp_err(http_pcb, http_err);
    if (tcp_connect(http_pcb, netif_ip4_gw(&nif), (u16_t)port, http_connected) != ERR_OK) {
        tcp_abort(http_pcb);
        http_pcb = NULL;
        return -1;
    }
    return 0;
}

static int stat_of(int which)
{
    switch (which) {
    /* the frame counters are the driver's (the receive ring's header) */
    case 0: return (int)rxr->rx_frames;
    case 1: return (int)rxr->tx_frames;
    case 2: return (int)rxr->irqs;
    case 3: return (int)(st_drop + rxr->drops);
    case 4: return rxr->ready ? (int)rxr->link : 0;
    case 8: return driver_pid;
    case 9: return ping_err;                     /* the last echo's raw_sendto result */
    case 10: return icmp_seen;                   /* ICMP packets that reached the ping pcb */
    case 11: return icmp_last;                   /* the last one: type << 16 | sequence */
    case 12: return ping_seq;
    case 13: return (int)st_full;                /* sends refused: the send ring was full */
    case 5: return (int)lwip_ntohl(ip4_addr_get_u32(netif_ip4_gw(&nif)));
    case 6: return (int)lwip_ntohl(ip4_addr_get_u32(netif_ip4_netmask(&nif)));
    case 7: return (int)lwip_ntohl(ip4_addr_get_u32(ip_2_ip4(dns_getserver(0))));
    }
    return -1;
}

/* test net: count UDP frames (512 bytes, to the gateway's discard port) as
 * fast as lwIP takes them - far more than the send ring holds, while the
 * driver empties it on another CPU: linkoutput's full path, again and
 * again. The answer: how many the full ring refused. */
static int flood(int count)
{
    static struct udp_pcb *fl;
    if (fl == NULL && (fl = udp_new()) == NULL)
        return -1;
    unsigned long before = st_full;
    for (int i = 0; i < count; i++) {
        struct pbuf *p = pbuf_alloc(PBUF_TRANSPORT, 512, PBUF_RAM);
        if (p == NULL)
            break;
        memset(p->payload, i & 255, 512);
        udp_sendto(fl, p, netif_ip4_gw(&nif), 9);
        pbuf_free(p);
    }
    return (int)(st_full - before);
}

static void report(void);

static void control(int sender, int msg)
{
    int op = (int)((unsigned)msg >> 24), arg = msg & 0xFFFFFF;
    int up = dhcp_supplied_address(&nif);
    switch (op) {
    case CMD_STATUS:
        /* the "net: ... (DHCP)" line before the answer: the PCI manager
         * waits for the address before Init starts the shell, so the
         * prompt is the last line of the boot */
        report();
        m12_send(sender, up ? (int)lwip_ntohl(ip4_addr_get_u32(netif_ip4_addr(&nif))) : 0);
        return;
    case CMD_RESETDRV:
        /* recovery (and `test net`): the driver exits, the manager starts a
         * new one and we hand it our rings - lwIP and the sockets stay */
        if (driver_pid > 0)
            m12_send(driver_pid, ND_MSG_RESET);
        m12_send(sender, driver_pid > 0 ? 0 : -1);
        return;
    case CMD_STATS:
        m12_send(sender, stat_of(arg));
        return;
    case CMD_PING:
        if (pping.sender >= 0 || !up) {
            m12_send(sender, pping.sender >= 0 ? -16 : -1);
            return;
        }
        pping.sender = sender;
        pping.deadline = sys_now() + 2000;
        if (ping_start(arg) != 0)
            answer(&pping, -1);
        return;
    case CMD_DNS: {
        if (pdns.sender >= 0 || !up || arg > 1) {
            m12_send(sender, pdns.sender >= 0 ? -16 : -1);
            return;
        }
        ip_addr_t a;
        pdns.sender = sender;
        pdns.deadline = sys_now() + 5000;
        err_t e = dns_gethostbyname(dns_names[arg], &a, dns_found, NULL);
        if (e == ERR_OK)
            answer(&pdns, (int)lwip_ntohl(ip4_addr_get_u32(&a)));
        else if (e != ERR_INPROGRESS)
            answer(&pdns, -1);
        return;
    }
    case CMD_FLOOD:
        m12_send(sender, up ? flood(arg) : -1);
        return;
    case CMD_HTTP:
        if (phttp.sender >= 0 || !up) {
            m12_send(sender, phttp.sender >= 0 ? -16 : -1);
            return;
        }
        phttp.sender = sender;
        phttp.deadline = sys_now() + 10000;
        if (http_start(arg) != 0)
            answer(&phttp, -1);
        return;
    }
    m12_send(sender, -22);
}

static void expire(void)
{
    u32_t now = sys_now();
    if (pping.sender >= 0 && (s32_t)(now - pping.deadline) >= 0)
        answer(&pping, -1);
    if (pdns.sender >= 0 && (s32_t)(now - pdns.deadline) >= 0)
        answer(&pdns, -1);
    if (phttp.sender >= 0 && (s32_t)(now - phttp.deadline) >= 0)
        http_done(-1);
}

static void report(void)
{
    if (reported || !dhcp_supplied_address(&nif))
        return;
    reported = 1;
    sock_ifaddr(ip4_addr_get_u32(netif_ip4_addr(&nif)), ip4_addr_get_u32(netif_ip4_netmask(&nif)));
    char addr[16], gw[16];                           /* ip4addr_ntoa has one static buffer */
    ip4addr_ntoa_r(netif_ip4_addr(&nif), addr, sizeof addr);
    ip4addr_ntoa_r(netif_ip4_gw(&nif), gw, sizeof gw);
    printf("net: %s/24 gw %s (DHCP)\n", addr, gw);
}

/* the start: our rings, the driver's pid from the manager, the rings to it,
 * its MAC once it attached them. 0 (no_card: the manager has no driver for
 * us), or -1 (no rings / no driver in time) */
static int connect_driver(void)
{
    manager_pid = m12_dev(DEV_INFO, 0, 11, 0);
    if (ring_make(&rx_handle, &rxr) != 0 || ring_make(&tx_handle, &txr) != 0) {
        printf("net: no shared memory for the driver's rings\n");
        return -1;
    }
    for (int waits = 0; waits < 1000 && !rxr->ready && !no_card; waits++) {
        if ((m12_notify_wait(1) & M12_NOTIFY_MSG) == 0)
            continue;
        int sender = -1;
        int msg = m12_recv(&sender);
        if (sender >= 0 && !driver_msg(sender, msg))
            m12_send(sender, -11);               /* a control request before we are up: EAGAIN */
    }
    if (no_card)
        return 0;
    if (!rxr->ready) {
        printf("net: no network driver attached the rings\n");
        return -1;
    }
    memcpy(mac, (const void *)rxr->mac, 6);
    return 0;
}

int main(void)
{
    m12_console_stdio();
    setvbuf(stdout, NULL, _IOLBF, 0);
    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_sigaction = on_fatal;
    sa.sa_flags = SA_SIGINFO;
    int fatal[] = { SIGSEGV, SIGBUS, SIGILL, SIGFPE, SIGABRT };
    for (unsigned i = 0; i < sizeof fatal / sizeof fatal[0]; i++)
        sigaction(fatal[i], &sa, NULL);
    signal(SIGPIPE, SIG_IGN);                        /* never this service's death */

    if (connect_driver() != 0)
        return 1;
    link_seen = rxr->link;
    if (no_card)
        printf("net: no network card - 127.0.0.1 only\n");
    else
        printf("net: driver pid %d, %02x:%02x:%02x:%02x:%02x:%02x, link %s\n", driver_pid,
               mac[0], mac[1], mac[2], mac[3], mac[4], mac[5], link_seen ? "up" : "down");

    lwip_init();
    if (!no_card) {
        netif_add(&nif, IP4_ADDR_ANY4, IP4_ADDR_ANY4, IP4_ADDR_ANY4, NULL, nif_init, ethernet_input);
        netif_set_default(&nif);
        netif_set_up(&nif);
        if (link_seen)
            netif_set_link_up(&nif);
    }
    icmp_pcb = raw_new(IP_PROTO_ICMP);
    raw_recv(icmp_pcb, ping_recv, NULL);
    raw_bind(icmp_pcb, IP4_ADDR_ANY);
    if (!no_card)
        dhcp_start(&nif);
    sock_init();                                     /* the VFS server's sockets (sock.c) */

    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_tick;                         /* no SA_RESTART: the wait ends */
    sigaction(SIGALRM, &sa, NULL);
    struct itimerval it = { { 0, 50000 }, { 0, 50000 } };
    setitimer(ITIMER_REAL, &it, NULL);

    for (;;) {
        int more = rx_poll(RX_BUDGET);
        link_poll();
        sys_check_timeouts();
        netif_poll_all();                            /* 127.0.0.1 and our own address */
        if (sock_loop_pending())
            more = 1;
        expire();
        report();
        if (more)
            continue;                                /* frames left: no wait */
        /* about to sleep: a frame the driver publishes now still wakes us */
        rxr->sleeping = 1;
        nd_fence();
        if (rxr->ready && nd_count(rxr) > 0) {
            rxr->sleeping = 0;
            continue;
        }
        int bits = m12_notify_wait(1);
        rxr->sleeping = 0;
        if (bits == -1)
            continue;                                /* the timer tick (EINTR) */
        if (bits & M12_NOTIFY_NET)
            sock_service();
        if (bits & M12_NOTIFY_MSG) {
            int sender = -1;
            int msg = m12_recv(&sender);
            if (sender >= 0 && !driver_msg(sender, msg))
                control(sender, msg);
        }
    }
}
