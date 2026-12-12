/* The network-driver contract (docs/EN/Network.md): a NIC driver (DRV/E1000.ELF
 * today; virtio-net or another card later) and the network stack (SRV/NET.ELF:
 * lwIP + the sockets) in two processes, frames between them in two rings of
 * shared memory - like BLOCK.ELF and a disk driver, but with no call per
 * frame.
 *
 * The stack owns the rings: two 64 KB shm objects (one receive ring the driver
 * fills, one send ring the driver empties), each a header page then ND_SLOTS
 * frame slots of ND_SLOT bytes. A ring is single-producer single-consumer;
 * head and tail are free-running counters (count = head - tail).
 *
 * Wiring (the PCI manager): it starts the driver and assigns it the device,
 * starts the stack and names it (DEV_NETSTACK), then tells the stack the
 * driver's pid (ND_MSG_DRIVER | pid, from the manager). The stack sends both
 * rings (SendShm, type ND_SHM_RX / ND_SHM_TX | handle) and ND_MSG_ATTACH; the
 * driver accepts them only from the named stack (DEV_INFO 14), publishes the
 * MAC and the link in the receive ring's header and sets `ready`. A new
 * driver (restart) gets the same rings again, reset; a new stack sends new
 * ones and the driver lets the old go.
 *
 * Waking (mailbox messages, never a call): a consumer about to sleep sets
 * `sleeping` and looks once more; a producer that published finds it set,
 * clears it and sends ND_MSG_WAKE. A producer that found the ring full sets
 * `full`; the consumer that frees a slot clears it and wakes the producer.
 * A full receive ring leaves frames in the NIC's own ring (nothing dropped
 * here); a full send ring is a send the stack refuses (lwIP retransmits). */
#ifndef NETDRV_H
#define NETDRV_H

#include <stdint.h>

#define ND_SHM_BYTES 65536
#define ND_HDR 4096
#define ND_SLOT 2048
#define ND_SLOTS ((ND_SHM_BYTES - ND_HDR) / ND_SLOT)    /* 30 */
#define ND_MAGIC 0x4E44524Eu                            /* "NRDN" */

/* mailbox messages (one int): tag << 24 | value */
#define ND_MSG_DRIVER (0x60 << 24)      /* manager -> stack: | the driver's pid */
#define ND_MSG_ATTACH (0x61 << 24)      /* stack -> driver: the rings were sent */
#define ND_MSG_WAKE   (0x62 << 24)      /* either way: look at the rings */
#define ND_MSG_RESET  (0x63 << 24)      /* stack -> driver: exit and be started again (recovery) */
#define ND_EXIT_RESET 3                 /* the driver's exit code then: not a crash for the manager */
#define ND_MSG_TAG(m) (((unsigned)(m) >> 24) & 0xFF)

/* SendShm types: which ring | its handle */
#define ND_SHM_RX (1 << 24)
#define ND_SHM_TX (2 << 24)

struct nd_ring {
    volatile uint32_t magic;
    volatile uint32_t head;             /* producer: frames published */
    volatile uint32_t tail;             /* consumer: frames taken */
    volatile uint32_t sleeping;         /* the consumer waits: wake it */
    volatile uint32_t full;             /* the producer waits for a slot: wake it */
    volatile uint32_t len[ND_SLOTS];
    /* the receive ring's header: what the driver publishes */
    volatile uint32_t ready;            /* the driver is attached */
    volatile uint32_t link;             /* 1 up */
    volatile uint8_t mac[8];
    volatile uint32_t driver;           /* its pid */
    volatile uint32_t rx_frames, tx_frames, irqs, drops;
};

static inline uint8_t *nd_slot(struct nd_ring *r, uint32_t i)
{
    return (uint8_t *)r + ND_HDR + (i % ND_SLOTS) * ND_SLOT;
}

static inline uint32_t nd_count(struct nd_ring *r) { return r->head - r->tail; }

/* a full barrier: a store (sleeping, head) seen before the load that follows */
static inline void nd_fence(void) { __atomic_thread_fence(__ATOMIC_SEQ_CST); }

static inline void nd_reset(struct nd_ring *r)
{
    r->head = 0;
    r->tail = 0;
    r->sleeping = 0;
    r->full = 0;
    r->magic = ND_MAGIC;
}

#endif
