/* lwIP 2.2 for netd (toolchain/net): NO_SYS - one thread, the raw API
 * driven by netd's event loop (device interrupts, control messages, a
 * 50 ms timer tick). IPv4: ARP, ICMP, UDP, TCP, DHCP, DNS. */
#ifndef LWIPOPTS_H
#define LWIPOPTS_H

#define NO_SYS                  1
#define LWIP_SOCKET             0
#define LWIP_NETCONN            0
#define LWIP_TIMERS             1
#define SYS_LIGHTWEIGHT_PROT    0

#define LWIP_IPV4               1
#define LWIP_IPV6               0
#define LWIP_ARP                1
#define LWIP_ETHERNET           1
#define LWIP_ICMP               1
#define LWIP_RAW                1
#define LWIP_UDP                1
#define LWIP_TCP                1
#define LWIP_DHCP               1
#define LWIP_DNS                1
#define LWIP_IGMP               0
#define LWIP_AUTOIP             0
#define LWIP_ACD                0
#define LWIP_DHCP_DOES_ACD_CHECK 0

#define MEM_ALIGNMENT           8
#define MEM_SIZE                (1024 * 1024)
#define MEMP_NUM_PBUF           256
#define MEMP_NUM_TCP_PCB        80
#define MEMP_NUM_TCP_PCB_LISTEN 32
#define MEMP_NUM_TCP_SEG        512
#define MEMP_NUM_UDP_PCB        40
#define MEMP_NUM_RAW_PCB        4
#define PBUF_POOL_SIZE          512
#define PBUF_POOL_BUFSIZE       1600

#define TCP_MSS                 1460
#define TCP_WND                 (32 * TCP_MSS)
#define TCP_SND_BUF             (32 * TCP_MSS)
#define TCP_SND_QUEUELEN        (4 * TCP_SND_BUF / TCP_MSS)
#define LWIP_WND_SCALE          1
#define TCP_RCV_SCALE           2

#define LWIP_NETIF_STATUS_CALLBACK 1
#define LWIP_NETIF_LINK_CALLBACK   1
#define LWIP_DHCP_GET_NTP_SRV   0

/* sockets (sock.c, docs/EN/Sockets.md): 127.0.0.1 and our own address loop
 * back (netif_poll_all in the event loop); SOF_REUSEADDR so a port the VFS
 * hands out again is not refused for a connection still in TIME_WAIT; the
 * listen backlog counted by lwIP */
#define LWIP_NETIF_LOOPBACK     1
#define LWIP_HAVE_LOOPIF        1
#define SO_REUSE                1
#define TCP_LISTEN_BACKLOG      1
#define DNS_MAX_SERVERS         2

#define LWIP_STATS              1
#define LWIP_STATS_DISPLAY      0
#define LWIP_DEBUG              0
#define LWIP_PROVIDE_ERRNO      0
#define LWIP_ERRNO_STDINCLUDE   1

#define CHECKSUM_GEN_IP         1
#define CHECKSUM_GEN_UDP        1
#define CHECKSUM_GEN_TCP        1
#define CHECKSUM_GEN_ICMP       1
#define CHECKSUM_CHECK_IP       1
#define CHECKSUM_CHECK_UDP      1
#define CHECKSUM_CHECK_TCP      1

#endif
