/* DRV/E1000.ELF - the e1000 driver (docs/EN/Network.md): the device the PCI
 * manager assigned to this process (e1000.c), and the frames between it and
 * the network stack (SRV/NET.ELF) through the two rings of netdrv.h. It
 * knows nothing of IP: a frame received goes into the receive ring, a frame
 * in the send ring goes out. It publishes the MAC, the link and its counters
 * in the receive ring's header.
 *
 * One wait (SYS_NOTIFY_WAIT with messages): the device's interrupt (frames
 * in, frames sent - TXDW -, a link change) or a message (ND_MSG_ATTACH: the
 * stack's rings; ND_MSG_WAKE: look at the rings). A full receive ring leaves
 * frames in the device's own ring until the stack frees a slot; nothing is
 * dropped here. Without a stack yet, received frames are dropped (counted). */
#define _GNU_SOURCE
#include <execinfo.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <ucontext.h>
#include <unistd.h>

#include "m12.h"
#include "e1000.h"
#include "netdrv.h"

static struct nd_ring *rxr, *txr;      /* receive: we produce; send: we consume */
static int rx_handle = -1, tx_handle = -1;
static int stack_pid = -1;
static uint8_t mac[6];
static uint32_t dropped;               /* before a stack attached */

static void on_fatal(int sig, siginfo_t *si, void *ctx)
{
    ucontext_t *uc = ctx;
    printf("e1000: fatal signal %d, address %p, rip %#llx, calls:", sig, si->si_addr,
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

static void wake_stack(void)
{
    if (stack_pid > 0)
        m12_send(stack_pid, ND_MSG_WAKE);   /* never blocks; a full mailbox already holds a wake */
}

/* the stack's rings (ND_MSG_ATTACH): only from the stack the manager named */
static void attach(int sender)
{
    if (sender <= 0 || sender != m12_dev(DEV_INFO, 0, 14, 0))
        return;
    for (int k = 0; k < 2; k++) {
        int from = -1, type = 0, len = 0;
        void *va = m12_recv_shm(&from, &type, &len);
        if (va == NULL || from != sender || len < ND_SHM_BYTES)
            continue;
        int which = type & (0xFF << 24), handle = type & 0xFFFFFF;
        if (which == ND_SHM_RX) {
            if (rxr != NULL && rx_handle != handle)
                m12_shm_detach(rx_handle);       /* the previous stack's ring */
            rxr = va;
            rx_handle = handle;
        } else if (which == ND_SHM_TX) {
            if (txr != NULL && tx_handle != handle)
                m12_shm_detach(tx_handle);
            txr = va;
            tx_handle = handle;
        }
    }
    if (rxr == NULL || txr == NULL || rxr->magic != ND_MAGIC || txr->magic != ND_MAGIC)
        return;
    stack_pid = sender;
    memcpy((void *)rxr->mac, mac, 6);
    rxr->link = (uint32_t)e1000_link();
    rxr->driver = (uint32_t)getpid();
    rxr->drops += dropped;
    dropped = 0;
    nd_fence();
    rxr->ready = 1;
    printf("e1000: rings of the network stack (pid %d) attached\n", sender);
    wake_stack();
}

/* frames received -> the receive ring, while it has room */
static void pump_rx(void)
{
    int published = 0;
    for (;;) {
        if (rxr != NULL && nd_count(rxr) >= ND_SLOTS) {
            rxr->full = 1;                       /* the stack wakes us when it frees a slot */
            nd_fence();
            if (nd_count(rxr) >= ND_SLOTS)
                break;
            rxr->full = 0;
        }
        const void *data;
        int len = e1000_rx(&data);
        if (len < 0)
            break;
        if (rxr == NULL || len == 0 || len > ND_SLOT) {
            if (rxr != NULL)
                rxr->drops++;
            else
                dropped++;
        } else {
            uint32_t h = rxr->head;
            memcpy(nd_slot(rxr, h), data, (size_t)len);
            rxr->len[h % ND_SLOTS] = (uint32_t)len;
            __asm__ volatile("" ::: "memory");   /* the frame before the head (x86: stores in order) */
            rxr->head = h + 1;
            rxr->rx_frames++;
            published = 1;
        }
        e1000_rx_done();
    }
    if (published) {
        nd_fence();
        if (rxr->sleeping) {
            rxr->sleeping = 0;
            wake_stack();
        }
    }
}

/* the send ring -> the device, while its ring has room (TXDW brings us back) */
static void pump_tx(void)
{
    int freed = 0;
    while (txr != NULL && nd_count(txr) > 0) {
        void *b = e1000_tx_buf();
        if (b == NULL)
            break;
        uint32_t t = txr->tail;
        uint32_t len = txr->len[t % ND_SLOTS];
        if (len > ND_SLOT)
            len = 0;
        if (len > 0) {
            memcpy(b, nd_slot(txr, t), len);
            e1000_tx_go((int)len);
            rxr->tx_frames++;
        }
        __asm__ volatile("" ::: "memory");
        txr->tail = t + 1;
        freed = 1;
    }
    if (freed) {
        nd_fence();
        if (txr->full) {
            txr->full = 0;
            wake_stack();
        }
    }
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
    signal(SIGPIPE, SIG_IGN);

    int irqbit = 0;
    int r = e1000_open(mac, &irqbit);
    if (r != 0) {
        printf("e1000: no device to drive (step %d)\n", r);
        return 1;
    }
    printf("e1000: %02x:%02x:%02x:%02x:%02x:%02x, link %s, %s\n", mac[0], mac[1], mac[2], mac[3], mac[4], mac[5],
           e1000_link() ? "up" : "down", e1000_msix() ? "82574 (e1000e) on MSI-X" : "82574 (e1000e), polled");

    for (;;) {
        pump_rx();
        pump_tx();
        /* about to sleep: a frame the stack publishes now still wakes us */
        if (txr != NULL) {
            txr->sleeping = 1;
            nd_fence();
            if (nd_count(txr) > 0) {
                txr->sleeping = 0;
                continue;
            }
        }
        /* on MSI-X: its message or a message; polled: at most 2 ms */
        int bits = m12_notify_wait(irqbit ? 1 : (1 | (2 << 8)));
        if (txr != NULL)
            txr->sleeping = 0;
        if (bits == -1)
            continue;                            /* a signal */
        if (irqbit == 0 || (bits & irqbit)) {
            uint32_t cause = e1000_cause();      /* read and cleared */
            uint32_t lost = e1000_card_drops();  /* the card's own: no descriptor free / missed */
            if (rxr != NULL) {
                if (bits & irqbit)
                    rxr->irqs++;             /* a message (a polled round is none) */
                rxr->drops += lost;
            } else
                dropped += lost;
            if ((cause & E1000_ICR_LSC) && rxr != NULL) {
                rxr->link = (uint32_t)e1000_link();
                wake_stack();
            }
        }
        if (bits & M12_NOTIFY_MSG) {
            int sender = -1;
            int msg = m12_recv(&sender);
            if (sender > 0 && ND_MSG_TAG(msg) == ND_MSG_TAG(ND_MSG_ATTACH))
                attach(sender);
            if (sender > 0 && sender == stack_pid && ND_MSG_TAG(msg) == ND_MSG_TAG(ND_MSG_RESET)) {
                printf("e1000: reset asked by the stack - exiting (the manager starts a new driver)\n");
                fflush(stdout);
                exit(ND_EXIT_RESET);                 /* the kernel quiesces the device */
            }
            /* ND_MSG_WAKE: the loop looks at both rings anyway */
        }
    }
}
