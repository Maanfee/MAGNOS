; ============================================================
; M12 ABI contract - SyscallABI
; ============================================================
; Everything a user program and the kernel must agree on across int 0x80:
; syscall numbers (eax), errno values, flag bits and the sub-operation codes
; of multi-purpose syscalls. Users: Syscall.cs (kernel dispatch),
; user_sys.asm (stubs), Sys.cs (C# bindings), the kernel subsystems behind
; each call. C#: M12.Abi.SyscallABI.<NAME>. docs/EN/SyscallABI.md explains each
; call; this file is the authority for the numbers. Never renumber a
; released syscall (independently linked ELFs would silently call the wrong
; one) - add new ones at the end.
%ifndef ABI_SYSCALL_INC
%define ABI_SYSCALL_INC

; ---- syscall numbers ----
%define SYS_WRITE 0
%define SYS_EXIT 1
%define SYS_YIELD 2
%define SYS_SEND 3
%define SYS_RECV 4
%define SYS_SPAWN 5
%define SYS_PORT_CREATE 6
%define SYS_PORT_SEND 7
%define SYS_PORT_RECV 8
%define SYS_WAIT 9
; 10 was SYS_KB_READ (retired: the keyboard driver is keyboard.elf) - never reuse
%define SYS_CLEAR 11
%define SYS_GETPID 12
%define SYS_MEMFREE 13
%define SYS_UPTIME 14
%define SYS_WRITECHAR 15
%define SYS_SBRK 16
%define SYS_GETPPID 17
%define SYS_SLEEP 18
%define SYS_PROTECT 19
%define SYS_KILL 20
%define SYS_OPEN 21
%define SYS_READ 22
%define SYS_FWRITE 23
%define SYS_CLOSE 24
%define SYS_READDIR 25
%define SYS_BLK_READ 26
%define SYS_BLK_WRITE 27
%define SYS_FAT_LIST 28
%define SYS_FAT_READ 29
%define SYS_EXEC 32
; retired (ENOSYS): copied a boot module onto the disk - the build installs
; every program itself. Numbers kept so nothing is renumbered.
%define SYS_INSTALL 33
%define SYS_INSTALL_AT 34
%define SYS_MKDIR 35
%define SYS_FAT_LIST_DIR 36
%define SYS_FAT_READ_LEN 37
%define SYS_FAT_WRITE_FILE 38
%define SYS_FAT_DELETE 39
%define SYS_FAT_RMDIR 40
%define SYS_GETUID 41
%define SYS_GETEUID 42
%define SYS_ERRNO 43
%define SYS_PIPE 44
%define SYS_DUP2 45
%define SYS_WRITEERR 46
%define SYS_LSEEK 47
%define SYS_FSTAT 48
%define SYS_STAT 49
%define SYS_INHERITED_FD 50
%define SYS_SET_PENDING_SHARE 51
%define SYS_REGISTER_ENTRY 52
%define SYS_CHMOD 53
%define SYS_STAT_MODE 54
%define SYS_GET_STACK_TOP 55
%define SYS_SHM_CREATE 56
%define SYS_SHM_DESTROY 57
%define SYS_SHM_DETACH 58
%define SYS_SEND_SHM 59
%define SYS_RECV_SHM 60
%define SYS_MEMTOTAL 61
%define SYS_MMAP 62
%define SYS_MUNMAP 63
%define SYS_FORK 64
%define SYS_GETARGC 65
%define SYS_GETARG 66
%define SYS_EXECVE 67
%define SYS_RENAME 70
%define SYS_LINK 71
%define SYS_MOUNT 72
%define SYS_UNMOUNT 73
%define SYS_SIGNAL 74
%define SYS_SIGACTION 75
%define SYS_KILLSIG 76
%define SYS_SIGRETURN 77
%define SYS_LSEEK64 78
%define SYS_FSTAT64 79
%define SYS_STAT64 80
%define SYS_EXECV 81
%define SYS_WAITQ_CHECK 82
%define SYS_MEM_VERIFY 83
%define SYS_SCHED_VERIFY 84
%define SYS_FD_INFO 85
%define SYS_WAIT_STATUS 86
%define SYS_VMA_INFO 87
%define SYS_TERM_TEST 88
%define SYS_FAT_VERIFY 89
%define SYS_FAT_CRASH 90
%define SYS_NOTIFY_WAIT 91
%define SYS_IRQ_BIND 92
%define SYS_IOPORT 93
%define SYS_MAP_DEVICE 94
%define SYS_CONSOLE 95
%define SYS_CAP_GRANT 96
%define SYS_WP_TEST 97
%define SYS_UACCESS_TEST 98
%define SYS_FRAME_TEST 99
; SYS_EXIT_STATUS(arg1 = status): like SYS_EXIT, but the process's exit code
; is `status` instead of 0 (read back by the parent through SYS_WAIT_STATUS
; after Wait). Needed by `test all`: each test runs as its own process and
; tells the runner its verdict through this code (0 = pass, 1 = fail),
; because a verdict cannot ride on stdout once that has to stay live on the
; console. New number, added at the end - nothing renumbered.
%define SYS_EXIT_STATUS 100
; POSIX signal API (ProcessSignal.cs): sigaction with flags + mask
; (act/oldact = { int handler; int flags; int mask }), sigprocmask(how,
; set, oldset), sigpending(set), sigsuspend(mask).
%define SYS_SIGACTION_EX 101
%define SYS_SIGPROCMASK 102
%define SYS_SIGPENDING 103
%define SYS_SIGSUSPEND 104
; Kernel invariant counters (`test sigs`, `test wake`, `test forkclone`): arg1 = PI_*.
%define SYS_INVARIANTS 105
; The user-space VFS server (os/M12.User/Servers/VfsServer.cs): every file syscall
; is forwarded to it; it serves them through this call. arg1 = VOP_*,
; arg2 = a server-side pointer (record buffer or VOP parameter block).
%define SYS_VFS 106
; Capability introspection (Process/Capability.cs: Info): arg1 = CI_*,
; arg2 = pid, arg3 = value (CI_PROBE_SET only). Read-only for any live pid,
; like /proc/<pid>/status; CI_PROBE_SET is Init's (pid 1) alone.
%define SYS_CAP_INFO 107
; The file-system stack's service registry (Process/ProcessSvc.cs): the
; servers the boot loader loads (MAGNOS.CFG) (VFS, ATA, BLOCK, FAT32, RAMFS) find each
; other, watch each other's death, arm RPC timeouts and restart a dead or
; hung server. arg1 = SVC_* op. System servers only (EPERM otherwise).
%define SYS_SERVICE 108
; Process groups and sessions (Process/ProcessGroup.cs): arg1 = PG_*, arg2 =
; pid (0 = the caller), arg3 = pgid (PG_SETPGID).
%define SYS_PROCGRP 109
; Terminal control (docs/EN/TTY.md; served by the VFS server like any file
; syscall): arg1 = fd, arg2 = TC_*, arg3 = the op's argument.
%define SYS_TTY 110
; waitpid(pid, options): arg1 = pid (-1 any child), arg2 = WNOHANG | WUNTRACED.
; Returns the pid (0: WNOHANG and nothing to report); SYS_WAIT_STATUS then
; holds its status - the exit code, or W_STOPPED | signal for a stopped
; child (WUNTRACED; reported once per stop). SYS_WAIT = this with options 0.
%define SYS_WAIT_EX 111
; Hardware faults -> exceptions (docs/EN/CompilerFeatures.md): arg1 = the user
; routine to resume at (m12_rt_hw_fault: rcx = vector, rdx = fault address),
; arg2 = the address of the process's m12_ex_sp. A #DE, or a #PF on the null
; page (< 64 KB), while that word is non-zero (a try frame is active) resumes
; there instead of killing the process. Registered once by the compiler's
; runtime (m12_ex_first_frame); arg1 = 0 unregisters. Cleared by exec.
%define SYS_EX_HANDLER 112
; SYS_FSTAT_LINUX(fd, statPtr): Linux x86-64 `struct stat` (144 bytes) of fd -
; mode (S_IFREG / S_IFIFO / S_IFCHR for a terminal), size, blksize, blocks,
; ino, nlink - what the LAL's fstat / newfstatat return (served
; by the VFS server, so it is one forwarded operation). 0 / -1.
%define SYS_FSTAT_LINUX 113
; SYS_STAT_LINUX(path, statPtr): the same `struct stat` for a path (stat / lstat /
; newfstatat with a path; no symlinks exist, so lstat = stat). 0 / -1.
%define SYS_STAT_LINUX 114
; SYS_GETDENTS64(fd, buf, len): Linux `struct linux_dirent64` records of the
; directory open on fd, from its position on (".", "..", then the entries);
; bytes written, 0 at the end, -1 (EINVAL: buf too small for one record).
%define SYS_GETDENTS64 115
; SYS_FCNTL(fd, cmd, arg): F_DUPFD, F_GETFD, F_SETFD (FD_CLOEXEC), F_GETFL,
; F_SETFL (O_APPEND only), F_DUPFD_CLOEXEC - Linux command numbers.
%define SYS_FCNTL 116
%define F_DUPFD 0
%define F_GETFD 1
%define F_SETFD 2
%define F_GETFL 3
%define F_SETFL 4
%define F_DUPFD_CLOEXEC 1030
%define FD_CLOEXEC 1
; kernel-internal (LAL dup3): arg = newfd | 0x10000 for FD_CLOEXEC
%define F_M12_DUP3 19762
; SYS_OPENAT(dirfd, path, flags): open relative to an open directory (the VFS
; server keeps each directory fd's absolute path); an absolute path ignores
; dirfd. Flags as SYS_OPEN. EBADF / ENOTDIR for a bad dirfd, ENAMETOOLONG.
%define SYS_OPENAT 117
; SYS_FSTATAT(dirfd, path, statPtr): SYS_STAT_LINUX relative to dirfd; an
; empty path is dirfd itself (AT_EMPTY_PATH, checked by the kernel), with
; AT_FDCWD (-100) the working directory, which is /.
%define SYS_FSTATAT 118
; SYS_PIPE2(fdPairPtr, flags): SYS_PIPE with O_CLOEXEC on both ends.
%define SYS_PIPE2 119
; SYS_PREAD(fd, buf, len) at the file offset in the request record's
; VR_OTHER (the kernel puts it there): pread64 for LAL, and the file
; mappings the kernel builds (mmap of a file: read into fresh pages). The
; open file's own offset does not move. ESPIPE on a pipe or terminal.
%define SYS_PREAD 120
; SYS_PATHAT(code, path1, path2): a path operation relative to directory fds
; (LAL mkdir(at) / unlink(at) / rmdir / rename(at)(2) / chmod / fchmodat).
; code = op | dirfd1 << 8 | dirfd2 << 16, a dirfd byte of 255 = AT_FDCWD
; (the working directory, /); an absolute path ignores its dirfd. The VFS
; server joins and normalizes each path as SYS_OPENAT does. path2: RENAME's
; new path, else 0. VR_OTHER (set by the kernel): CHMOD's mode, RENAME's
; flags (PATHAT_NOREPLACE: EEXIST if the new path exists).
%define SYS_PATHAT 121
%define PATHAT_MKDIR 1
%define PATHAT_UNLINK 2
%define PATHAT_RMDIR 3
%define PATHAT_RENAME 4
%define PATHAT_CHMOD 5
%define PATHAT_NOREPLACE 1
; SYS_MSYNC(only): every dirty MAP_SHARED file page (of file `only`, 0 = all)
; is written to its file before the call returns - the VFS server pulls
; them (VOP_WBNEXT) and answers when done. LAL msync(MS_SYNC).
%define SYS_MSYNC 122
; SYS_PWRITE(fd, buf, len) at the file offset in VR_OTHER, as SYS_PREAD: LAL
; pwrite64. The open file's own offset does not move. ESPIPE on a pipe or
; terminal.
%define SYS_PWRITE 123
; SYS_CHDIR(path): the caller's working directory becomes path (a directory,
; checked by the VFS server). Every relative path a process passes is joined
; with its working directory by the kernel; fork, spawn and exec inherit it.
; LAL chdir; getcwd reads it.
%define SYS_CHDIR 124
; SYS_FCHDIR(fd): the caller's working directory becomes the directory open
; on fd (the VFS server keeps every directory fd's absolute path and hands it
; over with VOP_SETPATH). EBADF, ENOTDIR. LAL fchdir.
%define SYS_FCHDIR 125
; SYS_FDOP(fd, op, arg) / SYS_PATHOP(path, op, arg): file operations on an
; open file or a path (VFS server, FS/VFS/FileOps.cs) - FO_TRUNCATE(length:
; grow with zeros or cut; EINVAL a negative length, EFBIG past 2 GB - 1, a
; read-only fd EINVAL), FO_UTIME(seconds since 1970; -1 = now), FO_CHMOD
; (permission bits; fd only), FO_STATFS(struct statfs * - Linux, 120 bytes).
; LAL ftruncate/truncate, futimens/utimensat, fchmod, fstatfs/statfs.
%define SYS_FDOP 126
%define SYS_PATHOP 127
%define FO_TRUNCATE 1
%define FO_UTIME 2
%define FO_CHMOD 3
%define FO_STATFS 4
; FO_POLL (fd = nfds, arg = struct pollfd *): every revents set now, the
; number ready. FO_SELECT (fd = nfds, arg = the read fd_set, the request's
; VR_OTHER = the write fd_set): the sets keep the ready fds, the number of
; bits left; with nothing ready the sets stay as they are (the LAL layer
; empties them at a timeout). Neither waits: LAL poll/select re-issue them
; (10 ms sleeps) until something is ready or the timeout passes.
%define FO_POLL 5
%define FO_SELECT 6
; SYS_DEV(op, block, 0): PCI devices for user-space drivers (Core/Devices.cs,
; docs/EN/Devices.md). block = int[8] in / out. The kernel is the authority over
; the hardware: the PCI manager (one, CAP_SYS_RAWIO) reads config space and
; proposes; the kernel sizes BARs itself, checks every grant, maps registers
; uncached, owns DMA memory and quiesces a device (bus mastering off) before
; its owner's DMA memory is freed.
%define SYS_DEV 128
; DEV_MANAGER: the caller becomes the PCI manager.
%define DEV_MANAGER 0
; DEV_CFG_READ {bdf, off, width}: config space (manager). bdf = bus<<8 | dev<<3 | fn;
; off < DEV_INFO 21 (4096 with ECAM, else 256).
%define DEV_CFG_READ 1
; DEV_CFG_WRITE {bdf, off, width, value} (manager; EBUSY for the command,
; BAR and ROM registers of an assigned device, and for the MSI / MSI-X
; capabilities of a listed one).
%define DEV_CFG_WRITE 2
; DEV_ADD {bdf}: the kernel probes the function, sizes its BARs (decoding off
; meanwhile, everything restored) and lists it -> device index (manager).
; No limit: every function that answers can be listed, once.
%define DEV_ADD 3
; DEV_ASSIGN {dev, pid}: pid's process owns dev - by the manager, by the
; current owner (hand-over), or a CAP_SYS_ADMIN caller claiming a free
; device for itself (diagnostics, `test pci`).
%define DEV_ASSIGN 4
; DEV_INFO {dev, what, i} (anyone): 0 bdf, 1 vendor | device << 16, 2 owner
; pid (-1), 3 -1 (it was the IRQ line: no line is used), 4/5 BAR i base low/high, 6/7 BAR i size low/high,
; 8 BAR i kind (0 none, 1 mem32, 2 mem64, 3 io, 4 upper half), 9 devices
; listed, 10 class code (class << 16 | subclass << 8 | prog-if), 11 manager
; pid, 12 the caller's DMA regions, 13 its driver is up (a message bound), 14 the network stack's
; pid (DEV_NETSTACK; -1 none), 15 DMA buffers quarantined, 16 lost, 19 its last
; stop was not confirmed, 21 configuration space a function (4096 with ECAM, else
; 256), 22 ECAM: i 0/1 base low/high, 2/3 first/last bus (0 without), 23 its
; messages (0 none, 1 MSI, 2 MSI-X), 24 how many, 25/26/27 message i: its
; interrupt vector, its CPU, interrupts taken (-1 not bound). 17, 18, 20:
; `test pci`'s hooks, 28: the configuration dword at i, 30 - 36 `test msi`'s
; (CAP_SYS_ADMIN).
%define DEV_INFO 5
; DEV_MAP_BAR {dev, bar} (owner): memory BAR i mapped uncached into the
; caller -> its address (in the high window: the whole rax,
; M12.User Dev.Addr).
%define DEV_MAP_BAR 6
; DEV_COMMAND {dev, bits} (owner): the command register's I/O (1), memory (2),
; bus master (4) bits = bits -> the new register; INTx disable (0x400) is always
; set (its line is never used: messages only). Bus mastering: EIO
; while messages of the device that nobody bound cannot be confirmed off.
%define DEV_COMMAND 7
; DEV_IRQ_BIND / DEV_IRQ_ACK: retired - a device's line (INTx) is
; never used, devices interrupt by message (DEV_MSI_BIND) or are polled. ENOSYS;
; the numbers stay reserved.
%define DEV_IRQ_BIND 8
%define DEV_IRQ_ACK 9
; DEV_DMA_ALLOC {bytes, align, limit MB (0 = 4096)} (a device owner):
; physically contiguous, zeroed, pinned, mapped cacheable -> the address (the
; high window, whole, as DEV_MAP_BAR's); block[6]/[7] = the physical (bus)
; address low / high.
%define DEV_DMA_ALLOC 10
; DEV_DMA_FREE {addr low, addr high} (its owner; the device must no longer use
; it). Both halves: the buffer is in the high window.
%define DEV_DMA_FREE 11
; DEV_RELEASE {dev} (owner or manager): quiesced (command bits off, its
; messages off, register mappings revoked) and free again.
%define DEV_RELEASE 12
; DEV_NETSTACK {pid} (manager): pid (a Pid) is the network stack (SRV/NET.ELF,
; docs/EN/Network.md) - the one process SYS_NETIO serves; DEV_INFO 14 reads it.
%define DEV_NETSTACK 13
; DEV_MSI_BIND {dev, index} (owner): message `index` of the device (MSI-X table
; entry; MSI: 0 only) gets an interrupt vector of its own, delivered to the caller
; as a notification bit of its own (returned); no ack. ENODEV: no MSI / MSI-X
; (the device is polled - no line is used), EINVAL: no such message or memory
; decoding off, ENOSPC: no vector / bit left, EAGAIN: none now, retired vectors
; will be (try again), EIO: the device did not take it - the message is off
; again (its line stays off).
%define DEV_MSI_BIND 14
; the class codes (DEV_INFO 10) of the controllers whose drivers are boot modules:
; what the kernel lets each take before there is a PCI manager
; (PCI.IsDiskFunction), what each looks for, and their rows in the driver table
; (SystemDrivers): SATA with AHCI 1.0, NVM Express, USB with xHCI
%define PCI_CLASS_AHCI 0x010601
%define PCI_CLASS_NVME 0x010802
%define PCI_CLASS_XHCI 0x0C0330
; SYS_SOCKCALL: a socket operation (docs/EN/Sockets.md), served by the VFS
; server's socket backend (FS/VFS/SocketManager.cs). The LAL
; issues it for socket/bind/connect/listen/accept4/sendto/recvfrom/sendmsg/
; recvmsg/shutdown/getsockname/getpeername/setsockopt/getsockopt; the six
; Linux arguments travel in the record: VR_A1 = SK_* op, VR_A2 = the fd
; (socket: the domain), then VR_A3, VR_OTHER, VR_X1, VR_X2, VR_X3.
%define SYS_SOCKCALL 129
; SYS_NETIO(op | id << 8, buf, len): the network service's side of the
; sockets (NIO_*), served by the VFS server; only the network stack the PCI
; manager named (DEV_NETSTACK) may issue it (EPERM).
%define SYS_NETIO 130
%define SK_SOCKET 1
%define SK_BIND 2
%define SK_CONNECT 3
%define SK_LISTEN 4
%define SK_ACCEPT 5
%define SK_SENDTO 6
%define SK_RECVFROM 7
%define SK_SENDMSG 8
%define SK_RECVMSG 9
%define SK_SHUTDOWN 10
%define SK_GETSOCKNAME 11
%define SK_GETPEERNAME 12
%define SK_SETSOCKOPT 13
%define SK_GETSOCKOPT 14
; NIO_REGISTER: the caller is the network service (sockets made before it
; get ENETDOWN). NIO_FETCH(buf, len): the commands waiting for it (NC_*
; records). NIO_TXPULL(id, buf, len): bytes (a datagram: with its NIO_DGRAM
; header) to send. NIO_RXPUSH(id, buf, len): received bytes (a datagram:
; header + data) -> the bytes taken. NIO_EVENT(id, buf): one NE_* record.
; NIO_NEWCONN(listener id, buf): a connection was accepted -> its new id
; (-1: the backlog is full). NIO_CLOSED(id): the service is done with id.
%define NIO_REGISTER 1
%define NIO_FETCH 2
%define NIO_TXPULL 3
%define NIO_RXPUSH 4
%define NIO_EVENT 5
%define NIO_NEWCONN 6
%define NIO_CLOSED 7
; An address is an IPv4 address as in sockaddr_in (network byte order, read
; as a little-endian int) and a port in host order.
; NIO_FETCH record: 8 ints - id, NC_* bits, type (SOCK_STREAM 1 / SOCK_DGRAM
; 2), local address, local port, peer address, peer port, backlog | NO_* << 16
%define NIO_CMD_BYTES 32
%define NC_OPEN 1
%define NC_BIND 2
%define NC_CONNECT 4
%define NC_LISTEN 8
%define NC_TX 16
%define NC_RXSPACE 32
%define NC_SHUTWR 64
%define NC_CLOSE 128
%define NC_ABORT 256
%define NC_OPTS 512
; socket options the service applies (NIO_FETCH record word 7, bits 16+)
%define NO_NODELAY 1
%define NO_KEEPALIVE 2
%define NO_REUSEADDR 4
; NIO_EVENT record: 4 ints - kind, a, b, c
%define NE_CONNECTED 1
%define NE_ERROR 2
%define NE_EOF 3
%define NE_IFADDR 4
; NE_CONNECTED(local address, local port); NE_ERROR(errno); NE_EOF: the
; peer will send no more; NE_IFADDR(address, netmask): the interface's
; address (DHCP)
; NIO_NEWCONN buffer: 4 ints - peer address, peer port, local address, port
; a datagram (NIO_TXPULL / NIO_RXPUSH): 3 ints - address, port, length - then its bytes
%define NIO_DGRAM_HDR 12
; SYS_MMAP_FIXED(addr, length, prot): private anonymous zero pages at exactly
; [addr, addr+length) - EEXIST if anything is mapped there (MAP_FIXED_NOREPLACE);
; never in the GC range (ENOMEM: SYS_GC_MAP is the runtime's way there)
%define SYS_MMAP_FIXED 131
; SYS_PORT_IO 132 is retired: it was the IDE (ATA) driver's port I/O,
; removed with DRV/ATA.ELF - the disk is AHCI (MMIO). The number stays
; reserved (ENOSYS).
%define SYS_PORT_IO 132
; SYS_PORT_CALL(handles, message, outSenderPtr): one RPC half in one call - a
; port send, then a port receive (blocking, as SYS_PORT_RECV): handles = the
; send port << 16 | the receive port (16 bits each), outSenderPtr optional
; (0). A failed send returns its error (-1, errno) and receives nothing. Never
; restarted by SA_RESTART (its send already happened): an interrupted
; receive is EINTR - go on with SYS_PORT_RECV. SYS_PORT_REPLY_RECV: the same,
; but the send is best effort (a server's reply, then its next request).
; Half the IPC syscalls of an RPC (docs/EN/SmpPlan.md "Finer locking", step 5).
%define SYS_PORT_CALL 133
%define SYS_PORT_REPLY_RECV 134
; SYS_RECV_SHM_FROM(fromPid, outTypePtr, outLenPtr): the oldest pending
; shm-message sent by Pid fromPid, mapped (the VA, as SYS_RECV_SHM); the
; caller's other pending ones stay queued in their order. Never blocks:
; EAGAIN when fromPid has none pending (IPC.RecvShmFrom). An RPC channel's own
; shm (sent to itself) and the one a client sent before its HELLO are taken
; this way - SYS_RECV_SHM took whichever came first.
%define SYS_RECV_SHM_FROM 135
; Threads of a C# program (docs/Threads.md, ThreadABI.inc, NativeThread.cs).
; SYS_THREAD_CREATE(entry, stackTop, tcb): a new thread of the caller's program
; at entry, rsp = stackTop, FS base = tcb, its id in the dword tcb + TCB_TID (and
; returned). It shares the address space, the fds and the signal actions. EAGAIN:
; no slot; EINVAL / EFAULT: the stack or the TCB; EOPNOTSUPP: the program has a
; native signal handler (one signal stack per address space).
%define SYS_THREAD_CREATE 136
; SYS_THREAD_EXIT(): the calling thread ends (the program's last one: the program,
; status 0); TCB_TID becomes 0 and its futex is woken. Never returns.
%define SYS_THREAD_EXIT 137
; SYS_FUTEX_WAIT(addr, value, ms): blocks while the dword at addr is value, until
; SYS_FUTEX_WAKE on it (0), ms milliseconds (-1: ETIMEDOUT; ms < 0 = no limit) or
; a signal (EINTR); EAGAIN at once when it is not value
%define SYS_FUTEX_WAIT 138
; SYS_FUTEX_WAKE(addr, n): wakes up to n threads of the program waiting on addr, the
; first come first; returns how many
%define SYS_FUTEX_WAKE 139
; SYS_THREAD_CTL(op, a, b): TC_* (ThreadABI.inc)
%define SYS_THREAD_CTL 140
; SYS_GC_MAP(addr, length): the C# runtime's only way into its GC range (the
; bitmap [USER_GC_BITMAP_BASE, USER_GC_HEAP_BASE), the heap [USER_GC_HEAP_BASE,
; + USER_GC_HEAP_MAX), MemoryLayout.inc): [addr, addr+length) inside one of the
; two, page-aligned, no gap after what is mapped there already; maps the part
; not yet mapped (read/write zero pages), so asking again or for less is no
; error. addr / -1 (EINVAL/ENOMEM). SYS_MMAP_FIXED is ENOMEM there, SYS_MUNMAP
; and SYS_PROTECT EPERM.
%define SYS_GC_MAP 141
; one past the highest number above (the kernel's dispatch table size)
%define SYS_COUNT 142

; ---- ABI personalities (docs/EN/AbiTarget.md) ----
; LAL = the Linux Abstraction Layer (LP64
; is its data model, below).
; NATIVE: this file's SYS_* numbers through `int 0x80`, 32-bit pointers
; and arguments - frozen, used by everything M12AOT builds. LAL: the
; x86-64 SysV psABI target for GCC/glibc - the `syscall` instruction, Linux
; x86-64 syscall numbers (their own namespace: no SYS_* number changes),
; 64-bit pointers / long / size_t / off_t, -errno in rax.
%define M12_ABI_NATIVE_V1 1
%define M12_ABI_LAL 2
; NATIVE_WIDE (step 2 of the 64-bit plan): the same SYS_* numbers
; through `int 0x81`, eax = the number, rcx rdx rbx = the three arguments in 64
; bits. Each must be the sign extension of its low 32 bits - what the native
; calls take today - or the call fails with EFAULT and does nothing: an address
; above 2 GB is refused, never cut to its low half (through int 0x80 the upper
; halves are not even seen). The result as for int 0x80.
%define M12_ABI_NATIVE_WIDE 3
%define NATIVE_WIDE_VECTOR 0x81
; the number the int 0x81 entry gives a call it refuses (Syscall.Dispatch: EFAULT)
%define SYS_WIDE_REFUSED 0x7FFF
; LP64 data model sizes (bytes)
%define LP64_SIZEOF_LONG 8
%define LP64_SIZEOF_POINTER 8
%define LP64_SIZEOF_SIZE_T 8
%define LP64_SIZEOF_OFF_T 8
; LAL syscall return: -errno in [-LAL_ERRNO_MAX, -1]
%define LAL_ERRNO_MAX 4095

; ---- errno (Sys.Errno / Capability.Fail) ----
%define EPERM 1
%define ENOENT 2
%define ESRCH 3
%define EINTR 4
%define EIO 5
; argv longer than the kernel holds (MAX_ARGS entries, execv/execve)
%define E2BIG 7
; exec of a file that is not an executable this kernel loads (not an ELF64
; x86-64 ET_EXEC / ET_DYN)
%define ENOEXEC 8
%define EBADF 9
%define ECHILD 10
%define EAGAIN 11
%define ENOMEM 12
%define EACCES 13
%define EFAULT 14
%define EBUSY 16
%define EEXIST 17
%define ENOTDIR 20
%define EISDIR 21
%define EINVAL 22
; too many open files (the per-process fd table is full: fcntl F_DUPFD)
%define EMFILE 24
; the VFS has no inode slot left (every one held open or mapped)
%define ENFILE 23
; LAL ioctl on something that is not a terminal
%define ENOTTY 25
; LAL mmap of a file: no file-backed mappings yet
%define ENODEV 19
; a file at its size limit (RamFS: RamOps.MAX_SIZE bytes) - write never returns 0
%define EFBIG 27
; /DEV/FULL: every write fails (Linux)
%define ENOSPC 28
; getcwd: the buffer is too small
%define ERANGE 34
; fcntl record locks: not implemented on M12 (POSIX: "no locks available")
%define ENOLCK 37
; a path longer than the VFS can hold (openat's joined path)
%define ENAMETOOLONG 36
%define ESPIPE 29
; the file system took no change (a commit failed: read-only until it is
; mounted again - FS/Block.cs, the failed state)
%define EROFS 30
%define EPIPE 32
%define ENOSYS 38
%define ENOTEMPTY 39
%define EOVERFLOW 75
; LAL futex wait whose timeout passed
%define ETIMEDOUT 110
; sockets (Linux numbers)
%define ENOTSOCK 88
%define EDESTADDRREQ 89
%define EMSGSIZE 90
%define EPROTOTYPE 91
%define ENOPROTOOPT 92
%define EPROTONOSUPPORT 93
%define EOPNOTSUPP 95
%define EAFNOSUPPORT 97
%define EADDRINUSE 98
%define EADDRNOTAVAIL 99
%define ENETDOWN 100
%define ENETUNREACH 101
%define ECONNABORTED 103
%define ECONNRESET 104
%define ENOBUFS 105
%define EISCONN 106
%define ENOTCONN 107
%define ECONNREFUSED 111
%define EHOSTUNREACH 113
%define EALREADY 114
%define EINPROGRESS 115

; ---- open() flags ----
%define O_RDONLY 0
%define O_WRONLY 1
%define O_RDWR 2
%define O_CREAT 4
%define O_TRUNC 8
%define O_APPEND 16
%define O_DIRECTORY 32
; close this fd when the process execs (FD_CLOEXEC)
%define O_CLOEXEC 64
; with O_CREAT: fail with EEXIST if the path exists
%define O_EXCL 128
; a socket's calls never wait (EAGAIN / EINPROGRESS) - F_SETFL, SOCK_NONBLOCK;
; other fds refuse it (EINVAL)
%define O_NONBLOCK 256

; ---- mmap / mprotect ----
%define PROT_READ 1
%define PROT_WRITE 2
%define PROT_EXEC 4
%define MAP_PRIVATE 0
%define MAP_ANONYMOUS 1
%define MAP_SHARED 2
; MAP_32BIT (Linux's value): the low mmap window, below 512 MB - an address
; that fits an int. Without it SYS_MMAP picks the high window at 128 GB
; (64-bit plan step 4.5); code that keeps addresses in ints asks for this.
%define MAP_32BIT 0x40

; ---- capabilities (SYS_CAP_GRANT, Syscall meta) ----
%define CAP_KILL 1
%define CAP_SYS_RAWIO 2
%define CAP_SYS_ADMIN 4
%define CAP_DAC_OVERRIDE 8
%define CAP_IPC_OWNER 16
%define CAP_SETUID 32
%define CAP_ALL 63

; ---- SYS_CAP_INFO ops ----
; CI_CAPS / CI_UID / CI_EUID / CI_PARENT of a live pid (ESRCH otherwise).
; CI_PROBE_GET: result of Init's boot-time root probe (-1 = never ran,
; 0 = every check held, n = n checks failed); CI_PROBE_SET stores it.
%define CI_CAPS 0
%define CI_UID 1
%define CI_EUID 2
%define CI_PARENT 3
%define CI_PROBE_GET 4
%define CI_PROBE_SET 5

; ---- SYS_PROCGRP ops ----
%define PG_SETPGID 0
%define PG_GETPGID 1
%define PG_SETSID 2
%define PG_GETSID 3

; ---- SYS_WAIT_EX options / status ----
%define WNOHANG 1
%define WUNTRACED 2
%define W_STOPPED 0x10000

; ---- SYS_TTY ops (TC_*) and terminal mode bits ----
; TC_GETMODE / TC_SETMODE(bits): TTY_ICANON (line at a time, erase, EOF),
; TTY_ECHO, TTY_ISIG (Ctrl-C -> SIGINT to the foreground group).
; TC_GETPGRP / TC_SETPGRP(pgid): the foreground process group.
; TC_SETCTTY: make this terminal the caller's session's (session leader).
; TC_PTSNUM: the terminal index of a PTY master (its slave: /DEV/TTY<n>).
; TC_STAT(what): 0 input bytes queued, 1 output bytes queued (PTY), 2 the
; session, 3 input bytes refused because the queue was full.
%define TC_GETMODE 0
%define TC_SETMODE 1
%define TC_GETPGRP 2
%define TC_SETPGRP 3
%define TC_SETCTTY 4
%define TC_PTSNUM 5
%define TC_STAT 6
; TC_GRANT(pid) - master fd only: pid may open this PTY's slave by path
; (/DEV/TTY<n>) until it exits or the PTY is freed (docs/EN/TTY.md §8).
%define TC_GRANT 7
%define TTY_ICANON 1
%define TTY_ECHO 2
%define TTY_ISIG 4

; ---- SYS_SERVICE ops / service ids ----
; SVC_REGISTER(port): the caller's own service is served on `port`.
; SVC_LOOKUP(id): that service's port (-1/EAGAIN: not registered yet).
; SVC_PID(id) / SVC_GEN(id): its pid / instance generation.
; SVC_WATCH(id, port): when that instance dies, the kernel posts
;   SVC_MSG_DEAD | gen << 8 | id to `port` (sender 0).
; SVC_ALARM(port, token << 16 | ms): post SVC_MSG_ALARM | token to `port`
;   after ms milliseconds (one alarm per process; ms = 0 cancels).
; SVC_RESTART(id, gen): if instance `gen` is still the current one, kill
;   it (if alive) and start a fresh one from its boot module. Not VFS.
%define SVC_REGISTER 0
%define SVC_LOOKUP 1
%define SVC_PID 2
%define SVC_WATCH 3
%define SVC_ALARM 4
%define SVC_RESTART 5
%define SVC_GEN 6
; SVC_SETKIND(kind): what the caller's service is (SVC_KIND_*); SVC_FIND(kind,
; n): the service id of the n-th registered service of that kind (-1/ENOENT).
%define SVC_FIND 7
%define SVC_SETKIND 8
; SVC_RUNTIME: the running time (ms, low 32 bits): SYS_UPTIME without the time
; the whole machine stood still. SVC_ALARM counts in it. SVC_RUNTIME(1): the
; clock in microseconds instead (Clock.NowUs, low 32 bits - wraps in 71 min;
; machine stops not taken out): for measuring short intervals (`test diskperf`),
; never a time limit.
%define SVC_RUNTIME 9
; 10: was SVC_CLAIM (DRV/XHCI.ELF, Init's child, claimed
; SVC_USB); every service is a boot module now - EPERM / EINVAL. Not reused.
; SVC_RESTART(SVC_USB) is also open to Init (not a server): only while no
; instance of it lives (Init reaped it), never a kill - the keyboard needs the
; driver even when no client of the USB disk restarts it. SVC_PID(SVC_USB) is
; open to Init too: it learns the driver's pid there, never from a message.
; SVC_BOOTVOL(half): the FAT volume serial the loader started from - its kernel command
; line `root=XXXX-XXXX` (MAGNOS.CFG: $bootvol) - half 0 the low 16 bits,
; 1 the high 16; -1/ENOENT: the loader named none. SRV/BLOCK.ELF takes only the USB
; disk volume with that serial as the root volume (the first
; USB disk with FAT32 was taken - a second stick could be the root).
%define SVC_BOOTVOL 11
; SVC_BOOTINFO(what) (anyone, read-only - `test bootinfo`):
; 0 the boot modules kept; 1 those moved off a page the kernel uses (the AP
; trampoline's - a UEFI loader may put one there: Multiboot.MoveModulesOff); 2 those
; whose bytes differ now from when the boot info was read (a checksum each);
; 3 where the RSDP came from (1 the loader's copy, tag 14/15; 0 none; 2 was
; the BIOS areas); 4: 1 if the frame table lies whole in RAM the memory map calls
; available and on no module (Memory.FrameMetaPlace).
; 12 the page attribute table (X64/Pat.cs): 1 every CPU's read back with entry
; 4 write-combining, 0 one's not, -1 no PAT; 13 framebuffer mappings made
; write-combining (VMA.MapDevice).
; The boot time (`test walltime`): 5 its source (X64/RTC.cs: 1 EFI
; GetTime, 2 the CMOS clock, 0 none); 6 the EFI read's status
; (X64/EfiRuntime.cs: 0 read, 1 no EFI system table from the loader, 2 a check
; of the tables failed, 3 GetTime failed, 4 its time not valid); 7 the EFI
; time, 8 the CMOS clock's, 9 the wall clock's at boot - UTC seconds since
; 1970 (-1 none; an int: until 2038); 10 the EFI TimeZone field (2047
; unspecified), 11 its Daylight field.
%define SVC_BOOTINFO 12
%define BOOTINFO_MODULES 0
%define BOOTINFO_MOVED 1
%define BOOTINFO_CHANGED 2
%define BOOTINFO_RSDP 3
%define BOOTINFO_FRAMETABLE 4
%define BOOTINFO_TIME_SOURCE 5
%define BOOTINFO_EFI_TIME_STATUS 6
%define BOOTINFO_TIME_EFI 7
%define BOOTINFO_TIME_CMOS 8
%define BOOTINFO_TIME_BOOT 9
%define BOOTINFO_EFI_ZONE 10
%define BOOTINFO_EFI_DAYLIGHT 11
%define BOOTINFO_PAT 12
%define BOOTINFO_FB_WC 13
; 14 the boot loader (Multiboot2 tag 2): 2 the Magnos EFI loader, 0 unknown (1 was GRUB).
%define BOOTINFO_LOADER 14
; 15 the hardware clock's offset from UTC in minutes for an EFI time without a zone
; (TimeZone 2047) and the CMOS clock: the command line's rtcoffset= (MAGNOS.CFG;
; 0 when not given - the hardware clock keeps UTC); 16: 1 if the line gave one.
%define BOOTINFO_RTC_OFFSET 15
%define BOOTINFO_RTC_OFFSET_GIVEN 16
; 17 the boot framebuffer's pages (M12.CoreLib.FbCache.Summary,
; PciConfig.FbCache): 0 no framebuffer, 1 no RAM, in the uncached PCI hole, 2 no RAM, its
; identity pages made uncached at boot, 3 every page RAM - WB everywhere, 4 no RAM, past
; the identity map, 5 RAM and device pages - each its own type (RAM WB, the device's WC).
%define BOOTINFO_FB_CACHE 17
; 18 / 19 the boot volume the command line names (root=, MAGNOS.CFG $bootvol): its FAT
; serial, low / high 16 bits; -1 none (`test usbhub` checks the
; root volume against it - SVC_BOOTVOL is the system servers' only; a serial is no secret).
%define BOOTINFO_BOOTVOL_LO 18
%define BOOTINFO_BOOTVOL_HI 19
; 20 the framebuffer's 4 KB pages that are RAM (the memory map's available regions:
; WB in every mapping); 21 the identity map's 2 MB pages split into 4 KB entries for
; it (RAM pages WB, the device's UC); 22 the split's self-test at boot
; (Paging.SplitIdentitySelfTest: 0 ok, a step, 0xFF not applicable - no mixed 2 MB page in the map).
; Each framebuffer page has its own type.
%define BOOTINFO_FB_RAM_PAGES 20
%define BOOTINFO_FB_SPLITS 21
%define BOOTINFO_FB_SPLIT_TEST 22
; 23 the split's self-test on a made-up map, on every machine (Paging.SplitSyntheticSelfTest:
; a 2 MB page at 2 GiB, RAM for 1 MB and one page; 0 ok, else the step) - with 22 0xFF the
; split is tested by this one alone.
%define BOOTINFO_FB_SPLIT_SYNTH 23
; 24 the kernel's own screen for its last message (Core/PanicScreen.cs): 0 it
; cannot draw (no graphics framebuffer), 1 the framebuffer is in its identity map,
; 2 past it, mapped at boot; 25 that mapping's self-test (0 ok, else the step).
%define BOOTINFO_PANIC_SCREEN 24
%define BOOTINFO_PANIC_MAP 25
%define SVC_KIND_BLOCKDRV 1
; ids = boot module index (MAGNOS.CFG order: USER.ELF, then these)
%define SVC_VFS 1
; the disk server (SRV/AHCI.ELF, Servers/AHCIServer.cs): the block-driver contract
; over the AHCI controller's driver (SVC_AHCI)
%define SVC_DISK 2
; the root volume's block layer (SRV/BLOCK.ELF) and FAT32 server (SRV/FAT32.ELF):
; on the USB disk only (SVC_USB_DISK) - Magnos boots from it;
; the AHCI and NVMe disks are secondary volumes (SVC_SATA_*, SVC_NVME_*)
%define SVC_BLOCK 3
%define SVC_FAT32 4
%define SVC_RAMFS 5
; the AHCI controller's driver (DRV/AHCI.ELF, Drivers/AHCI.cs); serves SVC_DISK only
%define SVC_AHCI 6
; the NVMe disk server (SRV/NVME.ELF, Servers/NVMeServer.cs): the block-driver
; contract over the NVMe controller's driver (SVC_NVME) - the same server code
; as SVC_DISK (Servers/DiskServer.cs)
%define SVC_NVME_DISK 7
; the NVMe controller's driver (DRV/NVME.ELF, Drivers/NVMe.cs); serves SVC_NVME_DISK only
%define SVC_NVME 8
; the USB disk server (SRV/USBDISK.ELF, Servers/UsbDiskServer.cs): the
; block-driver contract over the USB host controller's driver (SVC_USB) - the
; same server code as SVC_DISK (Servers/DiskServer.cs)
%define SVC_USB_DISK 9
; the USB host controller's driver (DRV/XHCI.ELF, Drivers/xHCI.cs) as the USB
; disk's driver and the USB keyboard's host controller: a boot
; module; serves SVC_USB_DISK only
%define SVC_USB 10
; the secondary volumes: a block layer + FAT32 server pair each, the
; same code as SVC_BLOCK / SVC_FAT32 - the AHCI disks' first FAT32 volume
; (SRV/SATABLK.ELF over SVC_DISK, SRV/SATAFAT.ELF; VFS mounts it at /SATA) and
; the NVMe disk's (SRV/NVMEBLK.ELF over SVC_NVME_DISK, SRV/NVMEFAT.ELF; /NVME).
; (The USB disk holds
; the root volume.)
%define SVC_SATA_BLOCK 11
%define SVC_SATA_FAT 12
%define SVC_NVME_BLOCK 13
%define SVC_NVME_FAT 14
; 15: later boot modules (more drivers) - module index = id
%define SVC_COUNT 15
%define SVC_MSG_DEAD 0x44000000
%define SVC_MSG_ALARM 0x41000000

; ---- signals ----
%define SIGINT 2
%define SIGILL 4
%define SIGFPE 8
%define SIGKILL 9
%define SIGUSR1 10
%define SIGSEGV 11
%define SIGUSR2 12
%define SIGPIPE 13
%define SIGALRM 14
%define SIGTERM 15
%define SIGCHLD 17
; job control: SIGCONT resumes a stopped process; SIGSTOP (uncatchable) and
; SIGTSTP (the terminal's Ctrl-Z) stop it.
%define SIGCONT 18
%define SIGSTOP 19
%define SIGTSTP 20
%define SIG_DFL 0
%define SIG_IGN 1
; sigaction flags (SYS_SIGACTION_EX)
%define SA_RESTART 1
%define SA_NODEFER 2
%define SA_RESETHAND 4
; SA_NOCLDSTOP (SIGCHLD only): no SIGCHLD when a child stops - waitpid with
; WUNTRACED still reports the stop.
%define SA_NOCLDSTOP 8
; sigprocmask how
%define SIG_BLOCK 0
%define SIG_UNBLOCK 1
%define SIG_SETMASK 2

; ---- SYS_NOTIFY_WAIT bits: IRQ n = bit n ----
%define NOTIFY_CONSOLE (1 << 16)
; SYS_NOTIFY_WAIT(flags): flags 1 = also return when a message waits in the
; caller's mailbox (Send) - as this bit; the message itself is taken with Recv.
; One wait for device interrupts, control messages (and signals: EINTR).
; flags >> 8 = at most that many ms (0 = no limit): then the result is 0.
%define NOTIFY_MSG (1 << 30)
; the VFS server has socket commands for the network service (VOP_NETKICK)
%define NOTIFY_NET (1 << 29)
; flags 2 = also return when a message (or a kernel notice) waits in one of the
; caller's own ports - as this bit; it is taken with SYS_PORT_RECV
; (PORT_RECV_NOWAIT). One wait for a driver's interrupt, its mailbox and its RPC
; port (DRV/XHCI.ELF: the keyboard's reports and the USB disk's requests).
; Device messages (DEV_MSI_BIND) get bits 27 and below.
%define NOTIFY_PORT (1 << 28)

; ---- SYS_PORT_RECV ----
; handle | PORT_RECV_NOWAIT: take a queued message, never block - an empty
; port is EAGAIN (a handle itself is 16 bits)
%define PORT_RECV_NOWAIT 0x10000
; SYS_RECV(outSender, flags): RECV_NOWAIT - the same for the mailbox
%define RECV_NOWAIT 1

; ---- SYS_CONSOLE ops and published info keys ----
%define CON_REGISTER 0
%define CON_READ 1
%define CON_INFO_GET 2
%define CON_INFO_SET 3
%define CON_WRITTEN 4
%define CON_OWNER 5
%define CON_PEEK 6
%define CONINFO_CURSOR_X 0
%define CONINFO_CURSOR_Y 1
%define CONINFO_CAPS 2
%define CONINFO_NUM 3
%define CONINFO_WIDTH 4
%define CONINFO_HEIGHT 5
%define CONINFO_RENDERED 6
%define CONINFO_COUNT 8
; The boot framebuffer (Multiboot2 tag 8): CON_FB(field) -
; its FB_* fields, anyone; CON_FB_PEEK(byte offset) - the dword of the
; framebuffer there (a graphics one only; read-only, as CON_PEEK: `test fb`).
; FB_TYPE: -1 no tag, 0 indexed colour, 1 RGB (the UEFI GOP), 2 EGA text (not drawn: no text mode).
; A graphics framebuffer: SYS_MAP_DEVICE(addr lo, length, addr hi) maps it.
%define CON_FB 7
%define CON_FB_PEEK 8
%define FB_TYPE 0
%define FB_ADDR_LO 1
%define FB_ADDR_HI 2
%define FB_PITCH 3
%define FB_WIDTH 4
%define FB_HEIGHT 5
%define FB_BPP 6
%define FB_RED_POS 7
%define FB_RED_SIZE 8
%define FB_GREEN_POS 9
%define FB_GREEN_SIZE 10
%define FB_BLUE_POS 11
%define FB_BLUE_SIZE 12
%define FB_FIELDS 13
%define FB_TYPE_INDEXED 0
%define FB_TYPE_RGB 1
%define FB_TYPE_EGA_TEXT 2
; The text page's header (the grid follows the screen, so the
; cells may fill CON_TEXT_PAGES - 1 pages; the header is the last page): the
; cursor at CON_TEXT_CURSOR, the drawing figures at CON_GFX_STATS_AT. Plain
; numbers (31 * 4096, + 8): the C# side reads them without evaluating.
%define CON_TEXT_CURSOR 126976
%define CON_TEXT_CURSOR_MAGIC 0x53525543
; CON_GFX_STATS(what) (anyone, read-only - `test fb`): what the
; screen driver published after the cursor (CON_GFX_STATS_AT, the magic first):
; 0 the magic, 1 its flushes that drew at least 1000 cells, 2 their cells, 3
; their ms (SYS_UPTIME). A graphics framebuffer only (else EINVAL).
%define CON_GFX_STATS 9
%define CON_GFX_STATS_AT 126984
%define CON_GFX_STATS_MAGIC 0x53584647
; CON_TEXT_PAGE() (CAP_SYS_RAWIO - the screen driver,
; DRV/FB.ELF): maps the console's text page (Core/TextPage.cs - CON_TEXT_PAGES
; pages: the cells, a char and an attribute byte each, row by row, from offset
; 0; the cursor at CON_TEXT_CURSOR: CON_TEXT_CURSOR_MAGIC, then row * columns
; + column; the drawing figures at CON_GFX_STATS_AT) into the caller (a
; PROT_DEVICE row) and returns its user address. Before it
; SYS_MAP_DEVICE(0xB8000) - the old VGA text memory's address - named the
; page; that address is refused (EINVAL) like any non-device
; memory.
%define CON_TEXT_PAGE 10
; The grid (80x25 before, whatever the screen): one cell a
; glyph of the 8x16 console font, as many as the framebuffer holds - columns =
; width / 8 (even: two cells a dword), rows = height / 16 (1280x800: 160x50);
; if that is more than CON_TEXT_MAX_CELLS the font is scaled 2x, 3x, ... until
; it fits (3840x2160: 240x67 at 2x). Never fewer than CON_TEXT_MIN_COLS x
; CON_TEXT_MIN_ROWS: no framebuffer (the console on COM1 only) or one smaller
; than 640x400 gets 80x25 (nothing drawn). The size: SYS_CONSOLE CON_INFO_GET
; CONINFO_WIDTH / CONINFO_HEIGHT, the LAL's TIOCGWINSZ.
%define CON_TEXT_PAGES 32
%define CON_TEXT_MAX_CELLS 63488
%define CON_TEXT_MIN_COLS 80
%define CON_TEXT_MIN_ROWS 25

; ---- SYS_VMA_INFO 'what' (and VMA checker op ids) ----
%define VMA_VERIFY 0
%define VMA_TOTAL 1
%define VMA_SELFTEST 2
%define VMA_ROWS 3
%define VMA_CHECKS 10
; row i of the caller: VMA_ROW_START / END / PROT + i - a range of 0x10000 each
; (a process has up to VMA.VMA_LIMIT rows - they grow on demand)
%define VMA_ROW_START 0x10000
%define VMA_ROW_END 0x20000
%define VMA_ROW_PROT 0x30000
%define VMA_OP_QUERY 0
%define VMA_OP_MMAP 1
%define VMA_OP_MUNMAP 2
%define VMA_OP_MPROTECT 3
%define VMA_OP_FORK 4
%define VMA_OP_EXEC 5
%define VMA_OP_EXIT 6
%define VMA_OP_COWFAULT 7
%define VMA_OP_TICK 8
%define VMA_OP_COUNT 9

; ---- SYS_WP_TEST ops (CR0.WP diagnostics, `test wp`) ----
; WP_STATUS: 1 if CR0.WP is set. WP_PROBE(addr, byte): one recoverable
; ring-0 byte store into the caller's own page - 0 = written, 1 = faulted.
; WP_IS_COW(addr): 1 if the caller's page is still copy-on-write.
; WP_PROBE_FAULTS: probes that faulted so far (kernel-wide).
%define WP_STATUS 0
%define WP_PROBE 1
%define WP_IS_COW 2
%define WP_PROBE_FAULTS 3
; WP_TABLE_FRAMES: the frames the caller's own page tables use (a munmap keeps
; emptied tables until exit - `test wp` counts free frames apart from them).
%define WP_TABLE_FRAMES 4

; ---- SYS_UACCESS_TEST ops (`test uaccess`) ----
; The UserCopy primitives called directly, with NO early validation in
; front - what a syscall sees when the mapping changed after its checks:
; UA_COPY_TO(addr, len): copy_to_user of len bytes 0xA5 -> 0 / -1.
; UA_COPY_FROM(addr, len): copy_from_user -> byte sum / -1.
; UA_STRLEN(addr) -> length / -1. UA_STRCPY(addr) -> copy into a 64-byte
; kernel buffer: length / -1 fault / -2 too long.
; UA_FAULTS: user-access faults turned into EFAULT so far (kernel-wide).
; len <= 4096.
%define UA_COPY_TO 0
%define UA_COPY_FROM 1
%define UA_STRLEN 2
%define UA_STRCPY 3
%define UA_FAULTS 4

; ---- SYS_FRAME_TEST ops (frame allocator, `test frames`) ----
; FT_SELFTEST: in-kernel self-test of the ownership contract (every legal
; op and every refused misuse) -> failed checks (0 = pass).
; FT_REFUSED: misuses the last self-test saw refused. FT_BUGS: real
; ownership misuses since boot (double free, ...; 0 = none). FT_LAST:
; kind of the last one (Memory.BUG_*). FT_FREE: free frames now.
%define FT_SELFTEST 0
%define FT_REFUSED 1
%define FT_BUGS 2
%define FT_LAST 3
%define FT_FREE 4
%define FT_LAST_PHYS 5
; FT_SIGFAIL(1 = arm, 0 = disarm): the next signal-window reservation
; (fork / exec / spawn) fails as if out of frames (`test notice`).
%define FT_SIGFAIL 6
; FT_OUTSIDE_RAM(0): free frames in no available region of the memory map
; (must be 0: every gap of the map is reserved - Memory.MarkGap); (1): the
; frames of those gaps reserved at boot.
%define FT_OUTSIDE_RAM 7

; ---- SYS_INVARIANTS ops ----
; PI_CHECK: CheckWaitInvariants + Scheduler.Verify violations now + address
; spaces found in use when their dead process was reaped (0 = all hold). PI_FORKS / PI_FORK_BUGS: forks checked by VerifyForkClone /
; differences found. PI_DOUBLE_WAKES / PI_RET_BUGS: wakes of a process
; that was not blocked / wakes whose result was not set exactly once.
; PI_MSG_SENT / PI_MSG_DELIVERED: IPC messages accepted / received.
; PI_SIG_REJECTS: malformed sigreturn frames (each killed its process).
%define PI_CHECK 0
%define PI_FORKS 1
%define PI_FORK_BUGS 2
%define PI_DOUBLE_WAKES 3
%define PI_RET_BUGS 4
%define PI_MSG_SENT 5
%define PI_MSG_DELIVERED 6
%define PI_SIG_REJECTS 7
; PI_NOTE_ALARM(port, token) / PI_NOTE_DEAD(port, id) (`test notice`): the
; kernel's real alarm / service-death notice, aimed at the caller's OWN port
; (EPERM otherwise) - a full queue must not lose either (IPC.PortNote).
; PI_SVC_PORT(id): service id's port - a handle is a name, not a permission.
%define PI_NOTE_ALARM 8
%define PI_NOTE_DEAD 9
%define PI_SVC_PORT 10
; PI_LAST_FAULT(what): the last user process killed by a CPU fault - what 0
; its pid (-1 none yet), 1 rip, 2 the fault address (page fault) or the
; vector (other exceptions, as -1 - vector). Kernel messages are DebugMode
; only, so a test reports a crash it caused with this.
%define PI_LAST_FAULT 11
; PI_ENTROPY(what): the kernel RNG (Core/Entropy.cs) - 0 ready, 1 verified
; hardware source (0 none, 1 RDRAND, 2 RDSEED), 2 credited jitter bits, 3
; health-test failures, 4 AT_RANDOM values produced before ready.
%define PI_ENTROPY 12
; PI_LAL_ENOSYS(i): the i-th distinct LAL call answered ENOSYS since boot (a
; Linux number; a futex op as 0x10000 | op), -1 past the last - which
; syscalls real programs still miss (ProcessLal.cs, test output).
%define PI_LAL_ENOSYS 13
; PI_PC_FAULT(n): the next n MAP_SHARED write-backs fail (test: msync EIO,
; the page stays dirty, a retry writes it); n < 0 reads the count left.
%define PI_PC_FAULT 14
; PI_REALTIME: the wall clock (RTC), seconds since 1970-01-01 UTC as an
; unsigned 32-bit value - file times (the FAT server stamps entries with it).
%define PI_REALTIME 15
; PI_IRQ(what, line): the interrupt controller (X64/SMP/InterruptController.cs)
; - 0 mode (0 none - no x2APIC + I/O APIC, 1 local + I/O APIC; the 8259 PIC is never used), 1 interrupts taken on line, 2
; strays (lines / vectors that fired anyway - every line is masked), 3 line's GSI (-1 none),
; 4 the line's entry mode (1 level, 2 active low; always masked), 5 its I/O APIC
; entry (low dword), 6 I/O APICs, 7 MADT ISA overrides, 8 KLock slots taken
; again by their holder (Core/KLock.cs - a would-be SMP deadlock; must be 0),
; 9 the local APIC is up in x2APIC mode (1), 10 - 12 -1 (retired with the
; lines' owners), 13 / 14 / 15
; message-signaled interrupts (MSI.cs): vectors in use, strays, interrupts taken,
; 16 vectors retired (freed, an old message not yet ruled out), 17 lost.
%define PI_IRQ 16
; PI_PC_SLOW(n): the next n MAP_SHARED write-backs are delayed by the VFS
; server between the kernel's copy (VOP_WBNEXT) and writing it - the window
; in which a new write to the page must stay dirty (`test cmap` group 20);
; n < 0 reads the count left.
%define PI_PC_SLOW 17
; PI_PROC(what, arg): the process registry (Process/ProcessRegistry.cs) - 0
; registered, 1 invariant violations (0 expected), 2 the slot of Pid arg (-1),
; 3 the Pid of slot arg (0 free), 4 the next Pid offered, 5 PidMax, 6 set the
; counter to arg (CAP_SYS_ADMIN; `test proclist`'s wrap check), 7 the slot of
; the caller (since step 3 every syscall names processes by Pid), 8 how often
; the slots grew (step 6: Process.GrowSlots), 9 the slots made (SlotCap),
; 10 the next arg StopGroups fail as when a CPU does not answer (CAP_SYS_ADMIN;
; `test proclist` G), 11 kills deferred now (Process.KillPending), 12 kills
; deferred since boot, 14 / 13 (CAP_SYS_ADMIN, `test ipccontract`): 14 names a
; child of the caller, 13 leaves in it - blocked - a sender id waiting to be
; written at arg (the Pid the counter offers next), as a direct delivery does;
; 15 stops of a thread group reported while one of its threads was not yet
; stopped (must stay 0: TryGroupStop), 16 the CPU time of Pid arg (ms, as
; getrusage counts it; -1 no such process).
%define PI_PROC 18
; PI_SMP(what, cpu): the CPUs (X64/SMP/SMP.cs, docs/EN/SmpPlan.md) - 0 CPUs in the
; table, 1 Online, 2 cpu's x2APIC ID, 3 cpu's state (abi/PerCpu.inc CPU_*), 4
; the BSP's MADT entry (-1 absent), 5 MADT CPU entries, 6 duplicate APIC IDs
; dropped, 7 online-capable entries, 8 x2APIC up, 9 I/O APICs, 10 cpu's area
; index word, 11 discovery ran, 12 CPU_LIMIT; stage 3: 13 CPUs that did not
; answer, 14 start a CPU that does not exist (its final state: Failed), 15 the
; last start's microseconds, 16 cpu parked idle, 17 trampoline installed, 18
; TSC counts per ms; stage 4: 19 the clock's reference (1 ACPI PM timer, 2
; CPUID), 20 the timer (1 TSC deadline), 21 now in ms, 22 cpu's timer
; ticks, 23 the ACPI PM timer port, (24 unused), 25
; the CMOS clock's seconds now (mod 10^6); stage 5: 26 a reschedule IPI to cpu
; taken (1), 27 cpu's clock minus this CPU's (ms), 28 IPIs cpu took, 29 cpu's
; TSS address, 30 CPUs in the last parallel run (PI_SPIN 11-13); stage 7: 31 a
; TLB shootdown (cpu 1 = full flush, else one page) - the CPUs that acknowledged,
; 32 shootdown timeouts, 33 cpu's last acknowledged generation, 34 the late-AP
; test (0 = held, else its failed step; -1 fewer than 3 CPUs), 35 late APs, 36
; shootdowns done, 37 shootdown IPIs sent, 38 the last shootdown's generation;
; stage 6: 39 steals, 40 processes queued on another CPU than the caller's, 41
; big-kernel-lock acquisitions that waited, 42 remote stops, 43 cpu's run queue
; length, 44 the CPU running slot cpu (-1), 45 the slot cpu runs (-1), 46 other
; CPUs failing a reschedule IPI, 47 the largest clock skew to an idle CPU (ms),
; 48 AP ticks handled without the kernel lock, 49 other CPUs behind a fresh
; shared-table shootdown. 160 (CAP_SYS_ADMIN) the kernel stops on purpose
; (Core/SMP/Lockup.cs Test): 1 a kernel page fault, 2 its own stop, n >= 1000 the
; big kernel lock held n ms - drawn by the kernel itself (PanicScreen); 3 nothing
; stops: 1 if the watcher's "hold ended" rule passes its self-test; 5: 0 if the
; box is one CPU's at a time (PanicScreen.ClaimTest). 161
; (CAP_SYS_ADMIN) the next mprotect does not get its scratch array `cpu` (1..3).
; 162 process slot cpu's mappings: low mmap window << 16 | high window (its own
; memory - not the signal pages, not device memory); -1 no live process there.
; 167 slot cpu's page tables loaded here for a moment: 1 if they count as in
; use then (Process.AddressSpaceUser), -1 no waiting process there. 168 fork's
; check of the child's memory on two made-up address spaces: 0, or the step
; that counted wrong. 169 the ms the caller's reaped children (and theirs)
; waited in the ready queues.
; 165 the CPU promises a TSC of constant rate (1; CPUID 80000007h EDX bit 8).
%define PI_SMP 19
; PI_SPIN(what, arg): atomics, spinlocks, preemption (Core/SMP/SpinLock.cs Info)
; - 0 self-test (0 passed, else the failed check), 1 arg locked read-pause-write
; increments of a test counter, 2 the counter, 3 reset it, 4 KLock slots are
; spinlocks, 5 this CPU's preemption count, 6 the test lock's waits, 7 long
; waits, 8 preemption underflows, 9 deferred preemptions, 10 this CPU's index;
; 11 / 12 / 13 arg rounds of locked / atomic / unlocked increments on every
; Online CPU at once (the total; -2 an AP did not finish).
%define PI_SPIN 20
; PI_PC_WRAP(buf): the page cache's write-back token against wrap
; (Memory/PageCache.cs WrapSelfTest; `test cmap` group 21) - buf: 16 + 4096
; bytes of the caller's; 0 = held, else the failed step.
%define PI_PC_WRAP 21
; PI_PC_COPYFAIL(n): the next n VOP_WBNEXT copies fail as if the server's
; buffer could not be written (-2): msync(MS_SYNC) must fail with EIO and the
; page stay dirty (`test cmap` group 17); n < 0 reads the count left.
%define PI_PC_COPYFAIL 22
; PI_KGC(what): the kernel collector's precise heap and stack scans
; (Core/KernelGcTest.cs, `test kgc`) - 0 runs it (0 = passed, else the first
; failed check); of the last run: 1 the bytes part 1 left taken, 2 the
; failed checks, 3 the bytes the stack part left taken, 4 the frames read
; precisely; 5 the stack words left out since boot.
%define PI_KGC 23

; ---- SYS_VFS ops (VfsServer <-> kernel, Process/FsServer.cs) ----
; Parameter block (arg2) = int[8]: pid, seq, a, b, c, d (VOP-specific).
%define VOP_REGISTER 0
%define VOP_RECV 1
%define VOP_REPLY 2
%define VOP_COPYIN 3
%define VOP_COPYOUT 4
%define VOP_STRIN 5
%define VOP_CHECK 6
%define VOP_SIGNAL 7
%define VOP_QUERY 8
; VOP_IMAGE(pid, seq, src, size, interpOff, script): the exec image is complete
; (interpOff: where its PT_INTERP interpreter starts, 0 = none). script != 0:
; the file was a #! script, the image is its interpreter, and script is the
; server's "interp\0arg\0" - the loader makes argv "interp [arg] path argv[1..]".
%define VOP_IMAGE 9
%define VOP_SETSTDIO 10
; VOP_MODULE and VQ_MODCOUNT/VQ_MODSIZE are retired (were the install path)
%define VOP_MODULE 11
; VOP_INB / OUTB / INSW / OUTSW are retired: the IDE driver's port
; access, removed with DRV/ATA.ELF (EPERM: no service may use them)
%define VOP_INB 12
%define VOP_OUTB 13
%define VOP_INSW 14
%define VOP_OUTSW 15
; VOP_KILLPG(pgid, sig): a terminal signal to a whole process group (TTY).
%define VOP_KILLPG 16
; VOP_WBNEXT(only, buf): the next dirty MAP_SHARED file page (PageCache.cs) of
; file `only` (0 = any) into the server's buf: header {ident, page, len,
; token} then len bytes. Returns the copy's token (> 0, each issued once),
; 0 when none is dirty, a negative value on failure (-2 the copy to buf
; failed, -3 tokens used up; -1 a bad call) - the page stays dirty and the
; write-back must report the failure.
%define VOP_WBNEXT 17
; VOP_WBDONE(entry, ok): that page was written (ok = 1) - clean again.
%define VOP_WBDONE 18
; VOP_PCFORGET(id): file id was deleted / truncated - its cached pages go (dirty
; ones discarded), never written back into a recycled cluster.
%define VOP_PCFORGET 19
; VOP_PCWRITE(pid, seq, id, off, len, buf): write() of pid's buf reached file id
; at off - the cached pages of the range take the same bytes.
%define VOP_PCWRITE 20
; VOP_PCREAD(pid, seq, id, off, len, buf): read() put len bytes at pid's buf -
; cached pages of the range replace them (the frames are always newest).
%define VOP_PCREAD 21
; VOP_IMAGEPART(pid, seq, src, len, off): exec staging - len bytes of the program
; file (at file offset off) from the server's src into the kernel's staged image
; (Process/ElfImage.cs); VOP_IMAGE with src = 0 then commits what was staged.
; EBUSY while another client's image is staged or being staged.
%define VOP_IMAGEPART 22
; VOP_SETPATH(pid, seq, src): the absolute path at the server's src (at most
; the kernel's CWD_MAX bytes) for pid's SYS_FCHDIR - a successful reply then
; makes it pid's working directory. ESRCH for any other request.
%define VOP_SETPATH 23
; VOP_NETKICK(pid): NOTIFY_NET for pid, the network service (socket commands wait)
%define VOP_NETKICK 24
; VOP_PCMAP(pid, seq, id, off, len, buf): pid's private file mapping at buf is
; being filled (its SYS_PREAD with VR_X1 = PREAD_MAPFILL): if every page of
; file id from off for len bytes is in the page cache, those frames are mapped
; there copy-on-write instead of a read - 1; else 0 and nothing changed.
%define VOP_PCMAP 25
; VR_X1 of the SYS_PREAD the kernel sends to fill a private file mapping
%define PREAD_MAPFILL 1
; VR_X1 of a SYS_LSEEK from the LAL (lseek): the offset is VR_OTHER,
; all 64 bits, and the position comes back whole - the reply's value its low
; 32 bits, the aux word its high 31 with bit 31 set (an error: aux 0)
%define LSEEK_WIDE 2
; request record kinds (VOP_RECV): a forwarded syscall, a fork / spawn
; notice (child held until acknowledged), a death (fds closed; pid not
; reused until acknowledged), a cancel (signal for an in-service client),
; an exec image request.
%define VK_REQ 1
%define VK_FORK 2
%define VK_SPAWN 3
; VK_EXIT: VR_OTHER is its Pid (the process may be reaped before the server
; sees the notice; its slot is not reused until acknowledged)
%define VK_EXIT 4
%define VK_CANCEL 5
%define VK_EXEC 6
; VK_EXECED: pid has exec'd (past the point of no return) - close its
; FD_CLOEXEC fds; the process is held until acknowledged
%define VK_EXECED 7
; VK_CLONE: pid is a new thread (clone CLONE_THREAD) of VR_OTHER - it shares
; that process's fd table (CLONE_FILES); its VK_EXIT closes nothing
%define VK_CLONE 8
; VK_WRITEBACK: dirty MAP_SHARED file pages wait (no client: VR_PID 0) - pull
; them with VOP_WBNEXT, write each by its file identity, VOP_WBDONE
%define VK_WRITEBACK 9
; record layout (VOP_RECV): int fields - the three arguments 8 bytes each
; (64-bit plan step 4.4: a client's buffer may be above 4 GB), VR_OTHER and
; VR_X1..X3 8 bytes each too (step 4.9: a LAL socket call's pointers, select's
; write set) - then two path strings
%define VR_KIND 0
%define VR_PID 4
%define VR_SEQ 8
%define VR_NUM 12
%define VR_A1 16
%define VR_A2 24
%define VR_A3 32
%define VR_PATHS 40
%define VR_UID 44
%define VR_EUID 48
%define VR_CAPS 52
%define VR_OTHER 56
; SYS_SOCKCALL's arguments 4..6 (0 for every other request)
%define VR_X1 64
%define VR_X2 72
%define VR_X3 80
%define VR_PATH0 88
%define VR_PATH1 4184
%define VR_SIZE 8280
; VOP_QUERY 'what' (block a)
%define VQ_SIGTERM 0
%define VQ_DEADLOCK 1
%define VQ_CAPS 2
%define VQ_EUID 3
%define VQ_MODCOUNT 4
%define VQ_MODSIZE 5
%define VQ_UID 6
%define VQ_PGID 7
%define VQ_SID 8
; VQ_INSESSION(pgid, sid): 1 iff group pgid has a live member in session sid
%define VQ_INSESSION 9
; The server names its clients by slot (the kernel's forwarding), user space
; names processes by Pid (docs/EN/ProcessList.md step 3); groups and sessions
; are Pids. VQ_PID(slot): the Pid there (0 free); VQ_SLOT(pid): its slot (-1).
%define VQ_PID 10
%define VQ_SLOT 11
; stdio mask bits (VOP_SETSTDIO): fd 1 / fd 2 open in the server
%define STDIO_OUT 1
%define STDIO_ERR 2

; ---- SYS_FD_INFO 'what' ----
%define FD_REFS 0
%define FD_PIPE_READERS 1
%define FD_PIPE_WRITERS 2
%define FD_OFD 3
%define FD_VERIFY 4
%define FD_VERIFY_TOTAL 5

; ---- SYS_FAT_VERIFY categories (FAT32.Verify) ----
%define FSCK_BADCLUS 0
%define FSCK_FREECHAIN 1
%define FSCK_CROSSLINK 2
%define FSCK_CYCLE 3
%define FSCK_SIZE 4
%define FSCK_DIRENT 5
%define FSCK_LOST 6
%define FSCK_FATCOPY 7
%define FSCK_RESERVED 8
%define FSCK_LIMIT 9
%define FSCK_KINDS 10

%endif
