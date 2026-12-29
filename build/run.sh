#!/bin/bash
set -e
# M12 boots from the hard disk image alone (no ISO / CD-ROM), on UEFI firmware
# (OVMF; Magnos is UEFI only - no BIOS, no GRUB): disk.img is
# GPT with one EFI System Partition (FAT32) holding EFI/BOOT/BOOTX64.EFI (the
# Magnos EFI loader), BOOT/MAGNOS.CFG, BOOT/M12.BIN, BOOT/USER.ELF and the
# rootfs. build.sh creates/updates it (and recreates an old-format one);
# this script never formats anything itself.
if [ ! -f disk.img ]; then
    echo "ERROR: disk.img not found - run build.sh first (it creates the bootable image)." >&2
    exit 1
fi
# Sanity check: catch a silently-broken disk.img now instead of a mystery
# boot hang/failure later (the protective MBR's 0xEE entry + the GPT header).
sz=$(stat -c%s disk.img 2>/dev/null || echo 0)
sig=$(od -An -tx1 -j510 -N2 disk.img | tr -d ' \n')
ptype=$(od -An -tx1 -j450 -N1 disk.img | tr -d ' \n')
gpt=$(od -An -c -j512 -N8 disk.img | tr -d ' \n')
if [ "$sz" -lt 33554432 ] || [ "$sig" != "55aa" ] || [ "$ptype" != "ee" ] || [ "$gpt" != "EFIPART" ]; then
    echo "ERROR: disk.img is not the bootable GPT image ($sz bytes, sig=$sig, type=$ptype, header=$gpt)." >&2
    echo "  Re-run build.sh (it recreates disk.img in the new layout)." >&2
    exit 1
fi
# The firmware: OVMF (Ubuntu's ovmf package), no secure boot; its variables
# from a fresh copy every start.
OVMF_CODE=/usr/share/OVMF/OVMF_CODE_4M.fd
OVMF_VARS=/usr/share/OVMF/OVMF_VARS_4M.fd
if [ ! -f "$OVMF_CODE" ] || [ ! -f "$OVMF_VARS" ]; then
    echo "ERROR: $OVMF_CODE / $OVMF_VARS not found - the UEFI firmware (sudo apt install -y ovmf)." >&2
    exit 1
fi
cp "$OVMF_VARS" /tmp/m12-ovmf-vars.fd
# KVM + x2apic + tsc-deadline: M12's local APIC runs in x2APIC mode only and
# its timer is the TSC-deadline timer only (docs/EN/SmpPlan.md) - QEMU's TCG
# does not offer tsc-deadline, so KVM is required (the WSL user in the kvm
# group). -svm: the qemu64 model asks for AMD-V, which an Intel host cannot
# give under KVM ("host doesn't support requested feature ... svm", once per
# CPU); M12 does not use it.
#
# The machine is q35, a PCI Express board (the ACPI MCFG table gives the ECAM
# window; the old i440fx board has none, and M12 then falls back to the ports
# 0xCF8/0xCFC). The two root ports with an e1000e behind each are for `test msi`
# (MSI-X, extended configuration space); nobody drives those cards.
#
# Magnos boots from the USB disk: disk.img is a usb-storage
# device on the xHCI controller and OVMF boots from it (bootindex 0); its
# FAT32 partition is the root volume (SRV/BLOCK.ELF, SRV/USBDISK.ELF,
# DRV/XHCI.ELF - docs/EN/Devices.md). The AHCI (SATA) and NVMe disks are
# secondary volumes, mounted at /SATA and /NVME.
#
# The keyboard is a USB keyboard on an xHCI controller (DRV/KEYBOARD.ELF,
# os/M12.User/Drivers/xHCI.cs); QEMU sends this window's keys to it. There is
# no PS/2 keyboard driver.
#
# Network (as the test harness has it): three e1000e (82574, MSI-X) behind root
# ports - the PCI manager gives the first to DRV/E1000.ELF (M12's network), the
# other two are free for `test msi` and `test pci`. No e1000 (82540EM): it has only
# a line (INTx), and no line is used. `test net` / `test sock` fetch a page from
# 10.0.2.2:8099, which QEMU forwards to this host's 127.0.0.1:8099: a small
# HTTP server for that runs while QEMU does (an empty directory, reachable
# from this machine only), unless something already listens there.
HTTP_PID=
if command -v python3 >/dev/null 2>&1 && ! (ss -ltn 2>/dev/null | grep -q '127.0.0.1:8099 '); then
    mkdir -p /tmp/m12-http
    (cd /tmp/m12-http && exec python3 -m http.server 8099 --bind 127.0.0.1 >/dev/null 2>&1) &
    HTTP_PID=$!
fi
# The secondary volumes' disks (made here once, 64 MiB each, an MBR with one
# FAT32 partition that ends 3 MiB before the disk: the disk tests write - and
# put back - its last sectors): sata.img on the AHCI controller's first port
# (/SATA) and nvme.img on an NVMe controller behind a PCI Express root port
# (/NVME; 4 KB blocks - the driver serves them as 512e). As build/m12vm.py.
make_vol_img() {
    [ -f "$1" ] && [ "$(stat -c%s "$1")" -ge 67108864 ] && return 0
    rm -f "$1"
    truncate -s 64M "$1"
    printf 'label: dos\nlabel-id: 0x%s\nunit: sectors\nstart=2048, size=122880, type=c\n' "$3" \
        | sfdisk --quiet --no-reread --no-tell-kernel "$1"
    mformat -i "$1@@1048576" -F -c 1 -v "$2" -N "$3" -H 2048 -T 122880 -h 64 -s 32 ::
}
make_vol_img sata.img M12SATA 4d313253
make_vol_img nvme.img M12NVME 4d31324e
# Two more AHCI disks for `test ahci` (made here once): disk3.img (64 MiB, empty) on
# the second port - DRV/AHCI.ELF serves every SATA port as a disk of its own (a
# unit) - and a slow one, disk4.img (16 MiB), on the third: QEMU holds its requests
# back (throttling.iops-total=100), so queued (NCQ) commands stay in the disk and
# `test ahci` can see several at once (its serial m12slowncq marks it; Magnos does
# nothing different for it - on real hardware there is no such disk).
[ -f disk3.img ] || truncate -s 64M disk3.img
[ -f disk4.img ] || truncate -s 16M disk4.img
# Every disk's serial number begins m12test or m12slow: only such a disk is written
# by the tests that write raw sectors (TestDisk in DiskTestProtocol.cs).
# (disk2.img and usb.img of older layouts are no longer used.)
qemu-system-x86_64 \
    -machine q35 \
    -drive if=pflash,format=raw,unit=0,readonly=on,file=$OVMF_CODE \
    -drive if=pflash,format=raw,unit=1,file=/tmp/m12-ovmf-vars.fd \
    -accel kvm \
    -smp 8 \
    -cpu qemu64,+x2apic,+tsc-deadline,+invtsc,-svm \
    -drive id=d2,file=sata.img,format=raw,if=none \
    -device ide-hd,drive=d2,bus=ide.0,serial=m12testsata \
    -drive id=d3,file=disk3.img,format=raw,if=none \
    -device ide-hd,drive=d3,bus=ide.1,serial=m12testdisk3 \
    -drive id=d4,file=disk4.img,format=raw,if=none,throttling.iops-total=100 \
    -device ide-hd,drive=d4,bus=ide.2,serial=m12slowncq \
    -drive id=d1,file=nvme.img,format=raw,if=none \
    -device pcie-root-port,id=rpn,chassis=3,slot=6 \
    -device nvme,serial=m12testnvme,drive=d1,bus=rpn,logical_block_size=4096,physical_block_size=4096 \
    -device qemu-xhci,id=xhci \
    -device usb-kbd,bus=xhci.0 \
    -drive id=d0,file=disk.img,format=raw,if=none \
    -device usb-storage,bus=xhci.0,drive=d0,serial=m12testusb,bootindex=0 \
    -device pcie-root-port,id=rp0,chassis=1,slot=4 \
    -netdev user,id=n9 \
    -device e1000e,bus=rp0,netdev=n9 \
    -device pcie-root-port,id=rp1,chassis=2,slot=5 \
    -netdev user,id=n10 \
    -device e1000e,bus=rp1,netdev=n10 \
    -device pcie-root-port,id=rp2,chassis=4,slot=7 \
    -netdev user,id=n0 \
    -device e1000e,bus=rp2,netdev=n0 \
    -boot order=c \
    -m 6G \
    -serial file:_output.txt \
    -display gtk &
QEMU_PID=$!
wait $QEMU_PID || true
if [ -n "$HTTP_PID" ]; then
    kill "$HTTP_PID" 2>/dev/null || true
fi
sleep 2
echo "QEMU exited"

echo "🔄 Shutdown WSL shutting down ..."
# `|| true`: wsl.exe --shutdown, called from *inside* the WSL instance it's
# killing, reliably returns a non-zero/abnormal exit here. Without this,
# `set -e` turns that into a failing run.sh exit code regardless of whether
# QEMU/the OS actually booted fine -- which is why M12.Bootstrapper was
# reporting "Run failed!" on otherwise-successful boots.
wsl.exe --shutdown || true
