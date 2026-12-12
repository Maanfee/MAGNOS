# MAGNOS

<p align="center"><img src="docs/img/magnos-logo.webp" alt="Magnos logo" width="560"></p>

**Magnos** (**M**icrokernel **A**rchitecture for **G**eneral-purpose, **N**etworked, **O**ptimized **S**ystems; code name **M12** - Mashhad, 2012) is an x64 microkernel operating system written in C#. Its own ahead-of-time compiler (M12AOT) turns the C# of the kernel and of the system programs into NASM assembly, so the system runs on bare metal or under virtualization (QEMU) with no .NET runtime anywhere. Next to its native ABI, Magnos implements the Linux x86-64 syscall ABI (the LAL, Linux Abstraction Layer).

**Magnos runs GNU software.** GNU binutils 2.44, GCC 15.1, glibc 2.43, coreutils 9.7, bash 5.2, make, grep, sed, gawk, findutils, diffutils, tar and gzip are built for the `x86_64-pc-linux-m12` target and run unchanged on Magnos - including a native GCC that compiles, assembles and links C programs inside Magnos itself.

> **Magnos is built for modern hardware.** It drives the interfaces today's PCs have, not their legacy emulations and 
does not run on a single-core computer. It boots on UEFI firmware only, with its own EFI loader (no BIOS, no GRUB since 1.2.0).

<p align="center"><img src="docs/img/shell.png" alt="Magnos" width="560"></p>

## Documentation

**[Magnos Documentations and features](docs/EN/_TableOfContent.md)**

**[مستندات و ویژگی های مگنوس](docs/PA/_TableOfContent.md)**

## Capabilities

| Area | What Magnos provides |
|---|---|
| CPU | x86-64 long mode; SMP - processes run on every CPU at once (big kernel lock, per-CPU run queues with work stealing, reschedule IPIs) |
| Interrupts and time | x2APIC + I/O APIC; message-signaled interrupts (MSI, MSI-X): a vector of its own for each device and queue, spread over the CPUs; a TSC-deadline timer on every CPU; one clock (the TSC, calibrated against the ACPI PM timer); the 8259 PIC and the PIT are gone |
| Memory | 4-level paging, a private address space per process, copy-on-write, private and shared `mmap`, a page cache with write-back, TLB shootdown across CPUs |
| Processes and threads | `fork`, `vfork`, `posix_spawn`, `execve`, POSIX threads (clone, futex, TLS), Linux-ABI signals, job control, Pids independent of slots, up to 1024 processes and threads |
| File system | a user-space VFS server, FAT32 with a journal, RamFS, pipes, TTY and PTY, `/dev/null`, `/dev/zero`, `/dev/full`, up to 4096 fds per process |
| Linux programs | Magnos's own glibc and ld.so; static and dynamic programs (PIE, shared libraries, `dlopen`, static-pie) |
| GNU software | bash, coreutils, make, grep, sed, gawk, find, tar, gzip, and GCC + binutils running on Magnos |
| Network | Linux sockets for programs (TCP, UDP, blocking and non-blocking, poll/select, getaddrinfo + DNS) over an e1000 driver and lwIP in the netd service: DHCP, ARP, IPv4, ICMP, UDP, TCP, loopback |
| Devices | PCI Express configuration space by ECAM; a user-space PCI manager; user drivers with controlled access to BARs, DMA and IRQs: USB (Bulk-Only, several disks, hubs: Magnos boots from the USB volume its EFI loader started from - the root volume), AHCI (SATA) and NVMe disks (secondary volumes, /SATA and /NVME), a USB keyboard on xHCI, e1000 network cards |
| Security | capabilities (`CAP_SYS_ADMIN`, `CAP_SYS_RAWIO`, ...), CR0.WP, W^X, process memory isolation |
| Compiler | M12AOT: C# to x86-64 assembly - object model, generics, exceptions, iterators, floating point, SSA optimizer, a mark-and-sweep GC with precise heap scanning and stack frames |
| Tests | Run `test all` in the Magnos shell to execute the integrated test suite. Each test runs in an isolated process, covering core system functionality, Bash, GCC on Magnos, SMP, stress testing, and system contracts.
## Architecture at a glance

- **Kernel** (`os/M12.Kernel`): long mode, paging with a private address space per process, preemptive MLFQ scheduling on every CPU, processes and threads, fork/vfork/execve, POSIX signals and job control, IPC (mailboxes, ports, shared memory), capabilities, an ELF loader (static, PIE and dynamic programs), a page cache for `MAP_SHARED` file mappings, two syscall personalities (native `int 0x80`, Linux `syscall`).
- **User-space servers** (`os/M12.User`): the file system lives outside the kernel - VFS (`/SRV/VFS.ELF`), FAT32 with a journal, a block layer, RamFS, the AHCI (SATA), NVMe and USB disk servers and drivers - talking over RPC on shared memory. Terminals (TTY/PTY), pipes and device nodes are VFS backends. The USB keyboard (xHCI) and framebuffer drivers and the network service are user processes too.
- **Compiler** (`compiler/AOT`): CIL -> verifier -> CFG -> typed node IR -> SSA optimizer -> lowering -> x64 NASM, with an object model (descriptors, casts, boxing, delegates), real exceptions, generics, iterators, floating point and a mark-and-sweep GC that scans heap blocks and stack frames precisely.
- **Toolchain** (`toolchain/gnu`): patches and build scripts for binutils, GCC, glibc, coreutils and the other GNU packages on Magnos.

## Tests

- In the Magnos shell, `test all` runs the whole regression suite, each test in its own process.

## Support Magnos

Magnos is an independent, non-profit, open-source operating system project.
It is developed with the goal of building a reliable, efficient, and
modern operating system.

Developing an operating system from scratch requires a significant amount
of time, research, testing, and infrastructure.

Your support helps us continue development, improve system stability,
expand hardware support, maintain the toolchain, and build a stronger
ecosystem around Magnos.

If you believe in this project and would like to support its development,
you can make a contribution using the cryptocurrency addresses below.

### Cryptocurrency Donations

| Cryptocurrency | Network | Wallet Address |
|---|---|---|
| USDT | TRON | TVijTcxya2EWmk5nyjK3fvJWwkxp9s7ccg |
| USDC | Solana | 8cFYtLubvcHgGbEsViS5LvrBbF6J12kGqBUPCSPdyosr |

Every contribution, regardless of its size, is appreciated and helps
Magnos move forward.

**Thank you for supporting Magnos!**

## Magnos release notes

We're excited to announce the availability of the Magnos. 

**[Release notes](ReleaseNotes.md)**
