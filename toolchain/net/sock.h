/* Sockets in netd (sock.c, docs/EN/Sockets.md). */
#ifndef SOCK_H
#define SOCK_H

#include <stdint.h>

void sock_init(void);                        /* NIO_REGISTER with the VFS server */
void sock_ifaddr(uint32_t addr, uint32_t mask);
void sock_service(void);                     /* M12_NOTIFY_NET: fetch the commands */
int sock_loop_pending(void);

#endif
