/* The e1000 (Intel 82540EM): the device side of DRV/E1000.ELF - toolchain/net/e1000.c. */
#ifndef E1000_H
#define E1000_H

#include <stdint.h>

#define E1000_ICR_TXDW   (1u << 0)
#define E1000_ICR_LSC    (1u << 2)
#define E1000_ICR_RXDMT0 (1u << 4)
#define E1000_ICR_RXO    (1u << 6)
#define E1000_ICR_RXT0   (1u << 7)

/* find the device the PCI manager assigned to this process, bring it up;
 * 0, or < 0 (which step failed). *bit = its interrupt's notification bit */
int e1000_open(uint8_t mac[6], int *bit);
int e1000_link(void);
/* 1: on an MSI-X message; 0: polled (no message could be had) */
int e1000_msix(void);
/* an interrupt (or a polled round): the cause, cleared */
uint32_t e1000_cause(void);
/* frames the card could not take since the last call (MPC + RNBC) */
uint32_t e1000_card_drops(void);
/* the next received frame: its length (0 = a bad frame to skip), -1 none;
 * e1000_rx_done() hands its buffer back to the device */
int e1000_rx(const void **data);
void e1000_rx_done(void);
/* a free transmit buffer (NULL: the ring is full), then send len bytes of it */
void *e1000_tx_buf(void);
void e1000_tx_go(int len);

#endif
