#!/bin/bash
# Build M12 and run tests in a headless harness VM (Git Bash, Windows host).
#   build/vmtest.sh [options] test1 test2 ...      ("all" = test all)
# Options:
#   --nobuild    no build, no reboot: type into the harness VM still running
#                (a previous vmtest.sh --keep)
#                (it must be up: the run stops at once if it is not)
#   --reboot     no build, but boot the VM again
#   --keep       leave the VM running afterwards (for a --nobuild run)
#   --timeout S  per test (default 1800; "all" needs ~5400)
#   --disk SIZE  sata.img (the /SATA volume's AHCI disk) grown sparse to SIZE
#                (e.g. 140G: LBA48 past 2^28), shrunk back to 64 MiB at the end
#   --soak N     the tests N times in one boot (build once)
# Environment: M12_SMP (default 8); M12_MACHINE (default q35: PCI Express, ECAM;
# pc: the i440fx board). Magnos boots from the USB disk (disk.img, the root volume);
# sata.img (AHCI, /SATA) and nvme.img (NVMe, /NVME) are secondary volumes (M12_NVME=0:
# no NVMe disk). A decoy USB stick (usbx.img, FAT32, nothing on it) is enumerated before
# disk.img: only the volume the Magnos EFI loader started from is the root (M12_DECOY=0: none). A USB hub
# (QEMU's, full speed) with the keyboard and a third stick (usbh.img) behind it -
# `test usbhub` (M12_USBHUB=0: none; M12_USBHUB=boot: disk.img behind it too). A second
# xHCI controller with a fourth stick (usb2.img) - `test usbctrl` (M12_XHCI2=0: none;
# M12_XHCI2=boot: disk.img on it, Magnos boots from the second controller).
# The firmware is UEFI (OVMF) - Magnos is UEFI only since 2026-12-10 (M12_UEFI and
# M12_EFI_LOADER are gone): the Magnos EFI loader boots disk.img, the console is on
# the GOP framebuffer (`test fb` checks its pixels).
# M12_DISK is no longer used (2026-12-06). Output: one "test: verdict" line each;
# the cleaned serial log in WSL ~/m12-boot/serial.clean.
# The build: build/Check-Deterministic.ps1 -Runs 1, then m12vm.py build.
# Never touches the user's own run.sh VM (GTK, build/disk.img).
export MSYS_NO_PATHCONV=1
HERE=$(cd "$(dirname "$0")" && pwd)
WHERE=$(wsl -d Ubuntu -e wslpath -a "$(cygpath -w "$HERE")")
SMP=${M12_SMP:-8}
build=1; boot=1; keep=0; to=1800; disk=""; soak=1
while [ $# -gt 0 ]; do
    case "$1" in
    --nobuild) build=0; boot=0; shift ;;
    --reboot) build=0; shift ;;
    --keep) keep=1; shift ;;
    --timeout) to=$2; shift 2 ;;
    --disk) disk=$2; shift 2 ;;
    --soak) soak=$2; shift 2 ;;
    *) break ;;
    esac
done
for t in "$@"; do [ "$t" = all ] && [ "$to" -lt 5400 ] && to=5400; done

wslrun() {
    wsl -d Ubuntu -e env M12_SMP=$SMP M12_MACHINE=${M12_MACHINE:-q35} M12_NVME=${M12_NVME:-1} M12_DECOY=${M12_DECOY:-1} M12_USBHUB=${M12_USBHUB:-1} M12_XHCI2=${M12_XHCI2:-1} M12_NVME_SLOW=${M12_NVME_SLOW:-} M12_NETDUMP=${M12_NETDUMP:-} DISK_SIZE=$disk bash "$WHERE/vmtest-wsl.sh" "$@"
}

# One harness at a time: every run shares ~/m12-boot and its VM (a second
# one would stop the first's VM, or type into it). Other sessions wait here;
# a lock left by a run that was killed (its pid gone) is taken over.
LOCK="$TEMP/m12-vmtest.lock"
said=0
while ! mkdir "$LOCK" 2>/dev/null; do
    owner=$(cat "$LOCK/pid" 2>/dev/null)
    if [ -n "$owner" ] && ! kill -0 "$owner" 2>/dev/null; then
        rm -rf "$LOCK"
        continue
    fi
    [ $said = 0 ] && echo "waiting for another vmtest.sh (pid ${owner:-?}) to finish..." && said=1
    sleep 5
done
echo $$ > "$LOCK/pid"

# WSL shuts its VM down (QEMU with it) once no wsl process is attached
wsl -d Ubuntu -e sleep 14400 >/dev/null 2>&1 &
KA=$!
trap "kill $KA 2>/dev/null; rm -rf '$LOCK'" EXIT

if [ $build = 1 ]; then
    LOG="$TEMP/m12-vmtest-build.txt"
    powershell -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$HERE/Check-Deterministic.ps1")" -Runs 1 > "$LOG" 2>&1 \
        || { echo "BUILD FAILED (Check-Deterministic):"; tail -8 "$LOG"; exit 1; }
    wslrun build | tail -3
fi
if [ $boot = 1 ]; then
    wslrun start || exit 1
fi
r=1
while [ $r -le $soak ]; do
    [ $soak -gt 1 ] && echo "== run $r"
    wslrun run "$to" "$@"
    r=$((r + 1))
done
wslrun clean
if [ $keep = 0 ]; then
    wslrun stop
fi
