/* The network card - DRV/E1000.ELF (e1000d.c) - in user space, on the kernel's
 * device grants (SYS_DEV, docs/EN/Devices.md): the Intel 82574L (8086:10d3,
 * QEMU's `e1000e`, a PCI Express card).
 *   - interrupts: MSI-X message 0. IVAR sends receive queue 0, transmit queue 0
 *     and "other" (the link) to that one message. No auto-clear (EIAC 0): a
 *     cause stays enabled, the driver clears it by writing back what it read
 *     from ICR, and the next event is a new message (QEMU's model: a message for
 *     each enabled cause that becomes pending). No message to be had (an MSI-X
 *     bind refused): polled - a 2 ms timed wait. No line (INTx) is ever used
 *     ; the 82540EM (QEMU's `e1000`, INTx only - no MSI) is not
 *     driven.
 * Otherwise (legacy descriptors):
 *   - the device: the one the PCI manager assigned to this process;
 *   - registers: BAR0 mapped uncached, every access through mmio_rd/wr;
 *   - receive / transmit rings and their buffers: DMA memory (contiguous,
 *     pinned, the bus address from the kernel); bus mastering is enabled
 *     only after the rings exist;
 *   - EITR0 caps the message rate (moderation), the receive loop takes a
 *     budget of frames a round (netd.c).
 * Legacy descriptors: 256 receive and 256 transmit, 2 KB buffers. */
#define _GNU_SOURCE
#include <errno.h>
#include <string.h>
#include <unistd.h>
#include "m12.h"
#include "e1000.h"

#define E1000E_ID 0x10D38086

#define CTRL   0x0000
#define STATUS 0x0008
#define ICR    0x00C0
#define ITR    0x00C4
#define IMS    0x00D0
#define IMC    0x00D8
#define RCTL   0x0100
#define TCTL   0x0400
#define TIPG   0x0410
#define RDBAL  0x2800
#define RDBAH  0x2804
#define RDLEN  0x2808
#define RDH    0x2810
#define RDT    0x2818
#define TDBAL  0x3800
#define TDBAH  0x3804
#define TDLEN  0x3808
#define TDH    0x3810
#define TDT    0x3818
#define MTA    0x5200
#define RAL0   0x5400
#define RAH0   0x5404
#define CTRL_EXT 0x0018
#define EIAC   0x00DC          /* 82574: causes a message clears */
#define IVAR   0x00E4          /* 82574: cause -> MSI-X message */
#define EITR0  0x00E8          /* 82574: message 0's moderation */
#define ICR_RXQ0  (1u << 20)
#define ICR_TXQ0  (1u << 22)
#define ICR_OTHER (1u << 24)
#define CTRL_EXT_PBA_CLR (1u << 31)

#define CTRL_ASDE    (1u << 5)
#define CTRL_SLU     (1u << 6)
#define CTRL_RST     (1u << 26)
#define CTRL_PHY_RST (1u << 31)
#define RCTL_EN      (1u << 1)
#define RCTL_BAM     (1u << 15)
#define RCTL_SECRC   (1u << 26)
#define TCTL_EN      (1u << 1)
#define TCTL_PSP     (1u << 3)

#define RXD_DD  0x01
#define RXD_EOP 0x02
#define TXD_EOP  0x01
#define TXD_IFCS 0x02
#define TXD_RS   0x08
#define TXD_DD   0x01

#define NRX 256
#define NTX 256
#define BUFSZ 2048

struct rxd {
    uint64_t addr;
    uint16_t len;
    uint16_t csum;
    uint8_t status;
    uint8_t errors;
    uint16_t special;
} __attribute__((packed));

struct txd {
    uint64_t addr;
    uint16_t len;
    uint8_t cso;
    uint8_t cmd;
    uint8_t status;
    uint8_t css;
    uint16_t special;
} __attribute__((packed));

static volatile void *regs;
static volatile struct rxd *rx;
static volatile struct txd *tx;
static uint8_t *rxbuf, *txbuf;
static unsigned rx_next, tx_tail;
static int dev = -1;
static int msix;                 /* 1: on MSI-X message 0; 0: polled */
static uint32_t ims_mask;        /* what IMS enables */

int e1000_msix(void)
{
    return msix;
}

static int dma(int bytes, void **va, uint64_t *phys)
{
    long a = m12_dev_addr(DEV_DMA_ALLOC, bytes, 4096, 4096);   /* below 4 GB: 64-bit descriptors, any is fine */
    if (a <= 0)
        return -1;
    *va = (void *)(uintptr_t)a;                      /* whole: the high window */
    *phys = m12_dev_phys();
    return 0;
}

int e1000_open(uint8_t mac[6], int *bit)
{
    int me = getpid();
    /* the PCI manager assigns the device right after starting us */
    int id = 0;
    for (int t = 0; t < 500 && dev < 0; t++) {
        int n = m12_dev(DEV_INFO, 0, 9, 0);
        for (int d = 0; d < n; d++) {
            int i = m12_dev(DEV_INFO, d, 1, 0);
            if (i == (int)E1000E_ID && m12_dev(DEV_INFO, d, 2, 0) == me) {
                dev = d;
                id = i;
            }
        }
        if (dev < 0)
            usleep(10000);
    }
    if (dev < 0)
        return -1;
    long r = m12_dev_addr(DEV_MAP_BAR, dev, 0, 0);
    if (r <= 0)
        return -2;
    regs = (volatile void *)(uintptr_t)r;            /* whole: the high window */
    m12_dev(DEV_COMMAND, dev, 2, 0);                 /* memory decoding; no bus master yet */

    /* reset: interrupts off, CTRL.RST self-clears */
    mmio_wr(regs, IMC, 0xFFFFFFFFu);
    mmio_wr(regs, CTRL, mmio_rd(regs, CTRL) | CTRL_RST);
    usleep(1000);
    for (int t = 0; t < 1000 && (mmio_rd(regs, CTRL) & CTRL_RST); t++)
        usleep(100);
    mmio_wr(regs, IMC, 0xFFFFFFFFu);
    (void)mmio_rd(regs, ICR);
    mmio_wr(regs, CTRL, (mmio_rd(regs, CTRL) | CTRL_SLU | CTRL_ASDE) & ~CTRL_PHY_RST);
    for (int i = 0; i < 128; i++)
        mmio_wr(regs, MTA + 4 * i, 0);

    uint32_t ral = mmio_rd(regs, RAL0), rah = mmio_rd(regs, RAH0);
    for (int i = 0; i < 4; i++)
        mac[i] = (uint8_t)(ral >> (8 * i));
    mac[4] = (uint8_t)rah;
    mac[5] = (uint8_t)(rah >> 8);

    void *v;
    uint64_t rxp, txp, rxbp, txbp;
    if (dma(NRX * 16, &v, &rxp))
        return -3;
    rx = v;
    if (dma(NRX * BUFSZ, &v, &rxbp))
        return -3;
    rxbuf = v;
    if (dma(NTX * 16, &v, &txp))
        return -3;
    tx = v;
    if (dma(NTX * BUFSZ, &v, &txbp))
        return -3;
    txbuf = v;

    for (int i = 0; i < NRX; i++) {
        rx[i].addr = rxbp + (uint64_t)i * BUFSZ;
        rx[i].status = 0;
    }
    mmio_wr(regs, RDBAL, (uint32_t)rxp);
    mmio_wr(regs, RDBAH, (uint32_t)(rxp >> 32));
    mmio_wr(regs, RDLEN, NRX * 16);
    mmio_wr(regs, RDH, 0);
    mmio_wr(regs, RDT, NRX - 1);                     /* all but one descriptor to the device */
    rx_next = 0;

    for (int i = 0; i < NTX; i++) {
        tx[i].addr = txbp + (uint64_t)i * BUFSZ;
        tx[i].cmd = 0;
        tx[i].status = TXD_DD;                       /* free */
    }
    mmio_wr(regs, TDBAL, (uint32_t)txp);
    mmio_wr(regs, TDBAH, (uint32_t)(txp >> 32));
    mmio_wr(regs, TDLEN, NTX * 16);
    mmio_wr(regs, TDH, 0);
    mmio_wr(regs, TDT, 0);
    tx_tail = 0;

    mmio_wr(regs, TIPG, 10 | (8 << 10) | (6 << 20));
    mmio_wr(regs, TCTL, TCTL_EN | TCTL_PSP | (0x0F << 4) | (0x40 << 12));
    mmio_wr(regs, RCTL, RCTL_EN | RCTL_BAM | RCTL_SECRC);   /* 2 KB buffers, broadcast */

    m12_dev(DEV_COMMAND, dev, 2 | 4, 0);             /* + bus master: the rings are ready */
    msix = 0;
    *bit = 0;
    (void)id;
    {
        /* MSI-X message 0 (a vector still being retired: EAGAIN, asked again for a second) */
        for (int t = 0; t < 100; t++) {
            *bit = m12_dev(DEV_MSI_BIND, dev, 0, 0);
            if (*bit > 0 || m12_errno() != EAGAIN)
                break;
            usleep(10000);
        }
        if (*bit > 0) {
            msix = 1;
            mmio_wr(regs, CTRL_EXT, mmio_rd(regs, CTRL_EXT) | CTRL_EXT_PBA_CLR);
            /* receive queue 0, transmit queue 0, other: message 0, each valid (bit 3 of its field) */
            mmio_wr(regs, IVAR, 0x8u | (0x8u << 16) | (0x8u << 28));
            mmio_wr(regs, EIAC, 0);              /* no auto-clear: a cause stays enabled; the driver clears ICR */
            mmio_wr(regs, EITR0, 1000);
            ims_mask = ICR_RXQ0 | ICR_TXQ0 | ICR_OTHER | E1000_ICR_LSC | E1000_ICR_RXO;
        }
    }
    if (!msix) {
        *bit = 0;                                    /* no message: polled (2 ms) - no line is used */
        ims_mask = 0;
    }
    mmio_wr(regs, IMS, ims_mask);
    return 0;
}

int e1000_link(void)
{
    return (mmio_rd(regs, STATUS) >> 1) & 1;
}

uint32_t e1000_cause(void)
{
    uint32_t c = mmio_rd(regs, ICR);
    mmio_wr(regs, ICR, c);                           /* a read does not clear it (MSI-X): written back */
    return c;
}

/* frames the card itself could not take (no receive descriptor free, or
 * missed): MPC + RNBC, both cleared by the read */
uint32_t e1000_card_drops(void)
{
    return mmio_rd(regs, 0x4010) + mmio_rd(regs, 0x40A0);
}

int e1000_rx(const void **data)
{
    volatile struct rxd *d = &rx[rx_next];
    if (!(d->status & RXD_DD))
        return -1;
    __asm__ volatile("" ::: "memory");               /* the descriptor before its buffer */
    int len = d->len;
    if (!(d->status & RXD_EOP) || d->errors || len > BUFSZ)
        len = 0;                                     /* a frame spread over buffers / bad: skip */
    *data = rxbuf + (size_t)rx_next * BUFSZ;
    return len;
}

void e1000_rx_done(void)
{
    unsigned done = rx_next;
    rx[done].status = 0;
    rx_next = (rx_next + 1) % NRX;
    mmio_wr(regs, RDT, done);                        /* the buffer belongs to the device again */
}

void *e1000_tx_buf(void)
{
    if (!(tx[tx_tail].status & TXD_DD))
        return NULL;                                 /* not sent yet: the ring is full */
    return txbuf + (size_t)tx_tail * BUFSZ;
}

void e1000_tx_go(int len)
{
    volatile struct txd *d = &tx[tx_tail];
    d->len = (uint16_t)len;
    d->cmd = TXD_EOP | TXD_IFCS | TXD_RS;
    d->status = 0;
    tx_tail = (tx_tail + 1) % NTX;
    mmio_wr(regs, TDT, tx_tail);                     /* the barrier in mmio_wr: descriptor first */
}
