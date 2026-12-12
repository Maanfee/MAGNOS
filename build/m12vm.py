#!/usr/bin/env python3
# Drive a headless M12 QEMU from WSL: build image, boot, type, screenshot.
#   m12vm.py build            copy /tmp/m12-determinism -> /tmp/m12-boot, full build.sh (bootable disk.img: GPT + EFI System Partition (FAT32) + the Magnos EFI loader, no ISO)
#   m12vm.py start            boot headless (monitor socket, serial to file)
#   m12vm.py type "test fat"  type a line + Enter
#   m12vm.py shot out.png     VGA screendump -> PNG
#   m12vm.py stop
import os, socket, subprocess, sys, time, zlib, struct

BOOT = os.environ.get("M12_BOOT", os.path.expanduser("~/m12-boot"))
# The staged asm + build scripts Check-Deterministic.ps1 leaves on the Windows side.
SRC = os.environ.get("M12_SRC", "/mnt/c/Users/gordon/AppData/Local/Temp/m12-determinism/src/bin/asm")
SOCK = BOOT + "/mon.sock"

KEYS = {" ": "spc", "\n": "ret", "-": "minus", ".": "dot", "/": "slash", "=": "equal",
        ",": "comma", ";": "semicolon", "'": "apostrophe", "_": "shift-minus",
        "!": "shift-1", "@": "shift-2", "~": "caps_lock", "|": "shift-backslash", ">": "shift-dot",
        "<": "shift-comma", '"': "shift-apostrophe", "*": "shift-8", "&": "shift-7", "$": "shift-4", "?": "shift-slash", ":": "shift-semicolon",
        "{": "shift-bracket_left", "}": "shift-bracket_right", "[": "bracket_left", "]": "bracket_right"}
for _c in "ABCDEFGHIJKLMNOPQRSTUVWXYZ":
    KEYS[_c] = "shift-" + _c.lower()

VOL_SECTORS = 131072                  # 64 MiB
VOL_PART_START = 2048
VOL_PART_SECTORS = VOL_SECTORS - VOL_PART_START - 6144


def make_vol_img(path, label, serial):
    """A secondary volume's disk (sata.img, nvme.img): an MBR with one FAT32
    (LBA) partition, formatted - 512-byte clusters (~120000 of them: FAT32
    needs >= 65525). It ends 3 MiB before the disk does: the disk tests write
    (and put back) its last sectors (DiskServer.RwTest, VecTest, DiskPerf)."""
    if os.path.exists(path):
        os.remove(path)
    subprocess.run(["truncate", "-s", str(VOL_SECTORS * 512), path], check=True)
    table = "label: dos\nlabel-id: 0x%s\nunit: sectors\nstart=%d, size=%d, type=c\n" % (
        serial, VOL_PART_START, VOL_PART_SECTORS)
    subprocess.run(["sfdisk", "--quiet", "--no-reread", "--no-tell-kernel", path],
                   input=table.encode(), check=True)
    subprocess.run(["mformat", "-i", "%s@@%d" % (path, VOL_PART_START * 512), "-F", "-c", "1",
                    "-v", label, "-N", serial, "-H", str(VOL_PART_START),
                    "-T", str(VOL_PART_SECTORS), "-h", "64", "-s", "32", "::"], check=True)


def vol_img(name, label, serial, grow=""):
    p = BOOT + "/" + name
    if not os.path.exists(p) or os.path.getsize(p) < VOL_SECTORS * 512:
        make_vol_img(p, label, serial)
    if grow:
        subprocess.run(["truncate", "-s", grow, p], check=True)      # sparse: `test lba48`
    return p


def mon(cmd, wait=0.05):
    s = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
    s.connect(SOCK)
    s.settimeout(2)
    try:
        s.recv(4096)
    except Exception:
        pass
    s.sendall((cmd + "\n").encode())
    time.sleep(wait)
    try:
        s.recv(65536)
    except Exception:
        pass
    s.close()

def ppm_to_png(ppm, png):
    data = open(ppm, "rb").read()
    parts = data.split(b"\n", 3)
    w, h = map(int, parts[1].split())
    pix = parts[3]
    raw = b"".join(b"\x00" + pix[y * w * 3:(y + 1) * w * 3] for y in range(h))
    def chunk(t, d):
        c = struct.pack(">I", len(d)) + t + d
        return c + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    out = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
    out += chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")
    open(png, "wb").write(out)

cmd = sys.argv[1]
if cmd == "build":
    subprocess.run(["rm", "-rf", BOOT])
    subprocess.run(["cp", "-r", SRC, BOOT], check=True)
    r = subprocess.run("cd %s && bash build.sh > build-full.log 2>&1; echo rc=$?; tail -5 build-full.log" % BOOT,
                       shell=True, capture_output=True, text=True)
    print(r.stdout, r.stderr)
elif cmd == "start":
    # test net: an HTTP server on the host side of QEMU's user network (10.0.2.2:8099)
    subprocess.run("ss -ltn | grep -q 127.0.0.1:8099 || (cd /tmp && setsid nohup python3 -m http.server 8099 --bind 127.0.0.1 >/dev/null 2>&1 &)", shell=True)
    accel = []
    cpu = "qemu64,+x2apic"
    if os.environ.get("M12_KVM", "") != "0":   # KVM: the TSC-deadline timer exists (TCG refuses it); M12_KVM=0 = TCG
        accel = ["-accel", "kvm"]
        cpu = "qemu64,+x2apic,+tsc-deadline,-svm"   # -svm: qemu64 asks for AMD-V, an Intel host has none (a warning per CPU)
    extra = []
    if os.environ.get("M12_DEBUG_RESET") == "1":  # a triple fault: the CPU state logged, no reboot
        extra = ["-no-reboot", "-d", "cpu_reset,guest_errors", "-D", BOOT + "/qemu-reset.log"]
    # the machine: q35 - PCI Express (ECAM: the MCFG table), its ICH9 chipset has
    # the AHCI controller (00:1f.2, bus ide.0). M12_MACHINE=pc: the i440fx board -
    # no ECAM, an AHCI card of its own.
    q35 = os.environ.get("M12_MACHINE", "q35") != "pc"
    machine = ["-machine", "q35" if q35 else "pc"]
    # UEFI firmware (OVMF, no secure boot) - Magnos is UEFI only since 2026-12-10
    # (1.2.0; M12_UEFI=1 before, SeaBIOS + GRUB the default): disk.img boots
    # through its EFI/BOOT/BOOTX64.EFI (the Magnos EFI loader) and the console is
    # drawn on the GOP framebuffer; the firmware's variables from a fresh copy
    # every boot (bootindex 0 picks disk.img - OVMF reads QEMU's boot order)
    subprocess.run(["cp", "/usr/share/OVMF/OVMF_VARS_4M.fd", BOOT + "/ovmf_vars.fd"], check=True)
    machine += ["-drive", "if=pflash,format=raw,unit=0,readonly=on,file=/usr/share/OVMF/OVMF_CODE_4M.fd",
                "-drive", "if=pflash,format=raw,unit=1,file=%s/ovmf_vars.fd" % BOOT]
    # M12_NVME_SLOW=<ms>: the NVMe disk's serial number "m12slow<ms>" - its driver
    # then behaves as a controller that needs <ms> to get ready (Drivers/NVMe.cs
    # SlowSerial): the boot's wait for a disk still starting, `test nvme`
    def nvserial(name):
        slow = os.environ.get("M12_NVME_SLOW", "")
        return "m12slow" + slow if slow else name
    # Magnos boots from the USB disk (since 2026-12-06): disk.img is a usb-storage
    # device on the xHCI controller, OVMF boots from it (bootindex 0); its FAT32
    # partition is the root volume (SRV/BLOCK.ELF over SRV/USBDISK.ELF over
    # DRV/XHCI.ELF). The keyboard is on the same controller (DRV/KEYBOARD.ELF; QEMU
    # sends the monitor's sendkey - `type`, `keys` - to it).
    # The USB ports (QEMU's port n is the controller's SuperSpeed port n and its
    # USB 2 port n + 4; the driver looks at them in that order) - 2026-12-06 review:
    #   1: a decoy stick, enumerated first (unit 0 of the USB disk server):
    #      usbx.img, 64 MiB, its own FAT32 volume (serial 4D31-3258), nothing on
    #      it - only the volume the loader started from (its serial on the kernel command
    #      line, root=) may be the root; were the decoy taken, no shell
    #      (M12_DECOY=0: none);
    #   2: a hub (QEMU's: full speed, 8 ports) with the keyboard on its port 1 and
    #      a third stick, usbh.img (FAT32, serial 4D31-3248), on its port 2 -
    #      Drivers/UsbHub.cs (M12_USBHUB=0: no hub, the keyboard on port 2);
    #   3: disk.img (M12_USBHUB=boot: on the hub's port 3 instead - full speed).
    # A second xHCI controller (2026-12-06, 1.2.0 - a PC often has two; DRV/XHCI.ELF
    # drives every one): usb2.img (FAT32, serial 4D31-3232) on its port 1 - `test
    # usbctrl` (M12_XHCI2=0: none; M12_XHCI2=boot: disk.img there instead, the boot
    # disk on the second controller, and usb2.img on the first one's port 3).
    hub = os.environ.get("M12_USBHUB", "1")
    x2 = os.environ.get("M12_XHCI2", "1")
    usb = ["-device", "qemu-xhci,id=xhci"]
    if os.environ.get("M12_DECOY", "1") != "0":
        usb += ["-drive", "id=dx,file=%s,format=raw,if=none" % vol_img("usbx.img", "M12DECOY", "4d313258"),
                "-device", "usb-storage,bus=xhci.0,port=1,drive=dx,serial=m12decoy"]
    if hub != "0":
        usb += ["-device", "usb-hub,bus=xhci.0,port=2",
                "-device", "usb-kbd,bus=xhci.0,port=2.1,id=m12kbd",
                "-drive", "id=dh,file=%s,format=raw,if=none" % vol_img("usbh.img", "M12HUB", "4d313248"),
                "-device", "usb-storage,bus=xhci.0,port=2.2,drive=dh,serial=m12hubdisk"]
    else:
        usb += ["-device", "usb-kbd,bus=xhci.0,port=2,id=m12kbd"]
    if x2 != "0":
        usb += ["-device", "qemu-xhci,id=xhci2",
                "-drive", "id=du2,file=%s,format=raw,if=none" % vol_img("usb2.img", "M12USB2", "4d313232"),
                "-device", "usb-storage,bus=%s,drive=du2,serial=m12usb2,id=m12usb2" % ("xhci.0,port=3" if x2 == "boot" else "xhci2.0,port=1")]
    if x2 == "boot":
        where = "xhci2.0,port=2"
    else:
        where = "xhci.0,port=%s" % ("2.3" if hub == "boot" else "3")
    usb += ["-drive", "id=d0,file=%s/disk.img,format=raw,if=none" % BOOT,
            "-device", "usb-storage,bus=%s,drive=d0,serial=m12usbdisk,bootindex=0" % where]
    # The AHCI disks (the board's controller, q35: ide.0 ..; pc: an AHCI card):
    # sata.img (64 MiB, a FAT32 partition) - the secondary volume /SATA
    # (SRV/SATABLK.ELF + SRV/SATAFAT.ELF over SRV/AHCI.ELF) - on port 0, then two
    # empty ones for `test ahci` (each disk a unit of DRV/AHCI.ELF): disk3.img
    # (64 MiB) and the slow disk4.img (16 MiB: QEMU holds its requests back -
    # throttling: M12_DISK4_IOPS a second, default 100 - so a queued (NCQ) command
    # stays in the disk long enough for the driver to see several at once; serial
    # "m12slowncq": `test ahci` finds it by that and requires several at once
    # there; Magnos itself does nothing different). M12_DISK3=0 / M12_DISK4=0:
    # none. DISK_SIZE (vmtest --disk, `test lba48`) grows sata.img sparse.
    bus = "ide" if q35 else "ahci"
    disk = [] if q35 else ["-device", "ahci,id=ahci"]
    disk += ["-drive", "id=d2,file=%s,format=raw,if=none" % vol_img("sata.img", "M12SATA", "4d313253", os.environ.get("DISK_SIZE", "")),
             "-device", "ide-hd,drive=d2,bus=%s.0" % bus]
    if os.environ.get("M12_DISK3", "1") != "0":
        d3 = BOOT + "/disk3.img"
        if not os.path.exists(d3):
            subprocess.run(["truncate", "-s", "64M", d3], check=True)
        disk += ["-drive", "id=d3,file=%s,format=raw,if=none" % d3,
                 "-device", "ide-hd,drive=d3,bus=%s.1" % bus]
        if os.environ.get("M12_DISK4", "1") != "0":
            d4 = BOOT + "/disk4.img"
            if not os.path.exists(d4):
                subprocess.run(["truncate", "-s", "16M", d4], check=True)
            iops = os.environ.get("M12_DISK4_IOPS", "100")
            disk += ["-drive", "id=d4,file=%s,format=raw,if=none,throttling.iops-total=%s" % (d4, iops),
                     "-device", "ide-hd,drive=d4,bus=%s.2,serial=m12slowncq" % bus]
    # The NVMe disk: nvme.img (64 MiB, a FAT32 partition; 4 KB blocks - the
    # driver's 512e) - the secondary volume /NVME (SRV/NVMEBLK.ELF +
    # SRV/NVMEFAT.ELF over SRV/NVME.ELF) - behind a PCI Express root port, as on a
    # real board (q35). M12_NVME=0: none.
    if os.environ.get("M12_NVME", "1") != "0":
        disk += ["-drive", "id=d1,file=%s,format=raw,if=none" % vol_img("nvme.img", "M12NVME", "4d31324e")]
        dev = "nvme,serial=%s,drive=d1,logical_block_size=4096,physical_block_size=4096" % nvserial("m12nvme")
        if q35:
            disk += ["-device", "pcie-root-port,id=rpn,chassis=3,slot=6", "-device", dev + ",bus=rpn"]
        else:
            disk += ["-device", dev]
    # PCI Express NICs (82574, e1000e) behind root ports: two nobody drives - extended
    # configuration space (ECAM) and MSI-X with 5 messages - `test msi`
    pcie = []
    if q35:
        pcie = ["-device", "pcie-root-port,id=rp0,chassis=1,slot=4",
                "-netdev", "user,id=n9", "-device", "e1000e,bus=rp0,netdev=n9",
                "-device", "pcie-root-port,id=rp1,chassis=2,slot=5",      # a second one: a vector's next owner
                "-netdev", "user,id=n10", "-device", "e1000e,bus=rp1,netdev=n10",
                # a third: M12's network card (the PCI manager prefers an e1000e - DRV/E1000.ELF
                # drives it on MSI-X; `test msi` takes the two free ones)
                "-device", "pcie-root-port,id=rp2,chassis=4,slot=7",
                "-netdev", "user,id=n0", "-device", "e1000e,bus=rp2,netdev=n0"]
    else:
        # the pc board (no PCI Express root ports): the three e1000e on its bus
        pcie = ["-netdev", "user,id=n9", "-device", "e1000e,netdev=n9",
                "-netdev", "user,id=n10", "-device", "e1000e,netdev=n10",
                "-netdev", "user,id=n0", "-device", "e1000e,netdev=n0"]
    # (no e1000 - the 82540EM has only a line, INTx, and no line is used since 2026-12-02)
    # M12_NETDUMP=<file>: every frame of the network card, with its time (a pcap)
    if os.environ.get("M12_NETDUMP"):
        for nd in ("n9", "n10", "n0"):     # (the network card is whichever e1000e the manager took first)
            pcie += ["-object", "filter-dump,id=fd%s,netdev=%s,file=%s.%s" % (nd, nd, os.environ["M12_NETDUMP"], nd)]
    subprocess.Popen(["qemu-system-x86_64"] + machine + accel + extra + ["-smp", os.environ.get("M12_SMP", "4"), "-m", "6G", "-cpu", cpu]
                     + disk + usb + pcie + [
                      "-boot", "order=c", "-display", "none",
                      "-monitor", "unix:%s,server,nowait" % SOCK,
                      "-serial", "file:%s/serial.txt" % BOOT],
                     stdout=subprocess.DEVNULL, stderr=open(BOOT + "/qemu.err", "w"), start_new_session=True)
    print("started")
elif cmd == "plug":
    # `test usbplug` (2026-12-06, hot plug): while the test watches - the stick on the
    # second controller's port 1 and the keyboard pulled out, then both plugged in
    # again and a new stick (usbp.img) on the hub's port 3 (QEMU: device_del /
    # device_add; a pulled-out stick's drive goes with it - a new one is added)
    x2 = os.environ.get("M12_XHCI2", "1")
    hub = os.environ.get("M12_USBHUB", "1")
    kport = "2.1" if hub != "0" else "2"
    time.sleep(5)
    if x2 == "1":
        mon("device_del m12usb2", 0.5)
    time.sleep(2)
    mon("device_del m12kbd", 0.5)
    time.sleep(8)
    if x2 == "1":
        mon("drive_add 0 if=none,id=du2b,file=%s,format=raw,file.locking=off" % (BOOT + "/usb2.img"), 0.5)
        mon("device_add usb-storage,bus=xhci2.0,port=1,drive=du2b,serial=m12usb2,id=m12usb2", 0.5)
    time.sleep(2)
    mon("device_add usb-kbd,bus=xhci.0,port=%s,id=m12kbd" % kport, 0.5)
    time.sleep(2)
    if hub == "1":
        mon("drive_add 0 if=none,id=dp,file=%s,format=raw,file.locking=off" % vol_img("usbp.img", "M12PLUG", "4d313250"), 0.5)
        mon("device_add usb-storage,bus=xhci.0,port=2.3,drive=dp,serial=m12plug,id=m12usbp", 0.5)
    print("plugged")
elif cmd == "type":
    for ch in sys.argv[2] + "\n":
        mon("sendkey " + KEYS.get(ch, ch))
    print("typed")
elif cmd == "keys":
    # raw QEMU key names: keys up up ret / keys ctrl-a / keys left
    for k in sys.argv[2:]:
        mon("sendkey " + k)
    print("keys")
elif cmd == "shot":
    mon("screendump %s/shot.ppm" % BOOT, 0.5)
    ppm_to_png(BOOT + "/shot.ppm", sys.argv[2])
    print("saved", sys.argv[2])
elif cmd == "mon":
    # one monitor command: mon stop (the machine stands still), mon cont
    mon(sys.argv[2], 0.3)
elif cmd == "stop":
    try:
        mon("quit")
    except Exception as e:
        print(e)
    # wait until this harness's QEMU (the one with our monitor socket) is gone:
    # a build must not write disk.img under a VM that still has it open
    for _ in range(50):
        if subprocess.run(["pgrep", "-f", SOCK], capture_output=True).returncode != 0:
            break
        time.sleep(0.2)
    print("stopped")
