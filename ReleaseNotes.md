
### Version 1.2.0

| Changes | 
|---|
| Security: the keyboard driver takes its wiring (input port, xHCI driver pid) only from Init |
| Security: the Input Manager takes key bytes only from the keyboard driver Init names, and control words only from Init - before, any process could type into the admin console |
| Init waits for each service with a real deadline (no hang when one never announces), keeps 16-bit port numbers, and never wires a made-up port |
| New test `inputauth` (`test all` = 81) |
| Several xHCI controllers: one driver runs every controller (up to 4) - a boot stick, disk or keyboard on a second controller is found; Magnos boots from it |
| New test `usbctrl` (`test all` = 82) |
| Hot plug: a USB keyboard, stick or hub plugged in or pulled out while Magnos runs is set up or detached - on any controller's root port or a hub's port; a stick pulled out is gone for good (its requests fail at once), plugged in again it is a new disk |
| New test `usbplug` (run by the harness, which plugs and unplugs devices; not in `test all`) |
| USB disk faster: a command's transfers queued with fewer waits - 4 KB reads 12% and writes 23% faster |
| New test `usbperf` - the USB disk measured (`test all` = 83) |
| Magnos boots on UEFI computers (through GRUB for UEFI) as well as on BIOS ones - the same disk boots both |
| On UEFI the console is drawn on the graphics screen (GOP framebuffer) with its own font, colours and cursor |
| The ACPI tables are found through the boot loader (needed on UEFI, where the old BIOS areas have none) |
| Boot fixes found on UEFI: the kernel's memory tables no longer land on firmware-reserved memory, and a boot module the loader put on a page the kernel needs is moved off first |
| SATA disks are found on UEFI computers too - the firmware leaves the disk controller reset, and the driver used to miss every disk then |
| A kernel panic message also goes to the serial port |
| New tests `fb` (the screen) and `bootinfo` (what the kernel took from the boot loader) (`test all` = 85) |
| On UEFI computers the clock is read from the firmware (with its time zone and daylight saving); on BIOS ones from the CMOS clock as before |
| New test `walltime` - date conversion and where this boot's time came from (`test all` = 86) |
| The screen is drawn faster on real hardware: the framebuffer is mapped write-combining (PAT) |
| Magnos has its own UEFI boot loader (BOOTX64.EFI) - UEFI computers boot without GRUB; GRUB for UEFI is still on the disk |
| VGA text mode removed: BIOS computers also boot into a graphics mode (VBE) and draw the console like UEFI ones; without any graphics mode the console is on the serial port |
| The boot disk uses a GPT partition table (BIOS boot partition for GRUB, EFI System Partition for Magnos); Magnos reads GPT disks, checks them, and falls back to the backup table if the main one is damaged |
| New test `gpt` (`test all` = 87) |
| UEFI only: the BIOS boot and GRUB are removed - the disk has just the EFI System Partition, and Magnos's own loader reads `BOOT/MAGNOS.CFG` and starts the kernel directly in 64-bit mode |
| `build/run.sh` boots with UEFI firmware (OVMF); the build needs gcc for the loader instead of the GRUB packages |
| No "VGA" left in the code: the kernel's console page is `TextPage`, the screen driver is DRV/FB.ELF (was DRV/VGA.ELF), and the console page is mapped with its own call instead of the old VGA address 0xB8000 |
| The console uses the whole screen: as many characters as fit at the normal 8x16 font (160 columns x 50 rows on a 1280x800 screen) instead of 80x25 drawn twice as large; Linux programs see the same size (TIOCGWINSZ), and the boot logo is centred |
| The untested native Windows build (MSYS2: `build-windows.ps1`, `run-windows.ps1`) is removed; Magnos is built in WSL |
| Boot: the loader keeps the kernel's boot modules, boot info and memory map below 2 GiB, and the kernel refuses a module at 2 GiB or above instead of reading a wrong address |
| Boot: `root=$bootvol` with a boot volume serial the loader cannot read now stops the boot with a message (before, any FAT32 USB disk could become the root); the loader takes at most 16 modules, as the kernel |
| Screen: GOP modes with colour channels wider than 8 bits (10:10:10) draw in colour instead of black; a framebuffer smaller than its mode says, or with odd colour masks, is not used (serial console) |
| Screen: the framebuffer never has a cached and a write-combining mapping at once - one above 4 GiB is made uncached in the kernel's map too; an indexed-colour screen is no longer taken as graphics |
| GPT: the partition entries may not overlap the usable area and the backup header's place is checked |
| USB hubs: a stale event is ignored; a failed hub status transfer is recovered (Reset/Stop Endpoint) instead of stopping hot plug for good; ports above 64 are seen |
| Clock: an EFI time without a time zone is the hardware clock's local time, and `rtcoffset=<minutes>` in `MAGNOS.CFG` says its offset from UTC (0 by default: the clock keeps UTC) - also for the CMOS clock |
| Unused code removed (old image-bound intrinsics, an unused kernel helper) |
| USB hubs: a recovery that could not clear a halt is no longer counted as a success; a device record whose slot could not be disabled is never reused for a new device |
| Screen: whether the framebuffer shares its pages with RAM is decided from the memory map's RAM regions themselves (a reserved gap above 4 GiB is no longer taken for RAM) |
| Screen: each 4 KB page of the framebuffer gets its own memory type - RAM pages normal cached, the graphics card's pages write-combining - instead of one type for all; a framebuffer in system memory is no longer handed out as free memory |
| Screen: the check of that per-page split also runs on a made-up memory map, so it is tested on every machine; a machine with no such mixed page no longer fails `test fb` |
| Boot: no module can end exactly at 2 GiB (the loader stays one page below and checks each module's end) |
| GPT: a partition table at an absurd LBA can no longer slip past the checks through an overflow |
| Tests: `fb` accepts the right mapping type on machines without write-combining; `usbhub` checks that the root volume's serial is the loader's `root=` |


### Version 1.1.0

| Changes | 
|---|
| **Boot and volumes** |
| Magnos boots from a USB disk. The root volume is the USB volume GRUB booted from: GRUB passes its FAT serial on the kernel command line (`root=`), and a stick plugged in next to it is never taken as the root (`SVC_BOOTVOL`) |
| DRV/XHCI.ELF is a GRUB module (`SVC_USB`), started by the kernel before Init. Init restarts it if it dies |
| AHCI and NVMe disks are secondary volumes, mounted at `/SATA` and `/NVME` (own BLOCK + FAT32 server pair each; VFS keeps one FAT channel per volume) |
| Fixed: the kernel overwrote GRUB modules loaded above 8 MiB |
| `build.sh` settles the FAT32 journal before changing the image with mtools. Before, the next boot replayed an old journal record over the build's changes and broke a rebuilt image |
| **USB** |
| USB disks (Bulk-Only, SCSI) in DRV/XHCI.ELF, served by SRV/USBDISK.ELF. Up to 8 USB disks, each a unit of its own |
| USB hubs: devices behind a hub (keyboard, disks, more hubs, up to 5 tiers) are found and used. Algorithm: `docs/EN/UsbHubs.md` |
| xHCI: up to 16 USB devices, each with its own slot, rings and buffers |
| Security: Init learns the xHCI driver's pid from the kernel instead of from a message, so a forged announce can no longer get the keyboard |
| A USB endpoint that cannot be confirmed stopped takes the disk offline, so its buffers are never reused while the controller may still write them |
| **Disks** |
| AHCI: several disks in one server, vectored reads and writes (`READV` / `WRITEV`), several commands in flight, NCQ with error recovery |
| AHCI: works around QEMU's stale NCQ "finished" tags after an error |
| NVMe: DRV/NVME.ELF + SRV/NVME.ELF; 4 KB-block drives (512e); a controller slow to start is waited for instead of dropped |
| FAT32 write-back is sent to the disk as vectors |
| **Interrupts and network** |
| Removes legacy INTx. system uses MSI-X |
| Devices interrupt by message only (MSI-X, plain MSI where a device has nothing else, e.g. the ICH9 AHCI); otherwise polled |
| Network card: Intel 82574 (e1000e) on MSI-X; the 82540EM is no longer supported |
| **Kernel** |
| Fixed a rare total freeze on SMP: a CPU was stopped (INIT) while holding a lock. `SMP.Stop` now parks the CPU first |
| The Linux ABI layer is renamed LAL (Linux Abstraction Layer); it was "the LP64 personality" |
| **Tests** |
| New tests: `diskperf`, `usbdisk`, `volfs`, `usbhub`. `test all` = 80 tests, all passing on 8 CPUs and on 2 CPUs |
| `test ahci` and `test nvme` also run on a second disk (no skip) |
| A slow, throttled test disk for QEMU, which requires several NCQ commands in flight at once |
| Fixed: `test proclist` check 83 was timing-dependent |
