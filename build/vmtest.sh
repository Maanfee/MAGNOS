#!/bin/bash
# Build M12 and run tests in a headless harness VM (Git Bash, Windows host).
#   build/vmtest.sh [options] test1 test2 ...      ("all" = test all;
# "quick" = all without its slowest tests, for the day's work: vmtest.sh quick ahci = that and what was changed)
# Options:
#   --nobuild    no build, no reboot: type into the harness VM still running
#                (a previous vmtest.sh --keep)
#                (it must be up: the run stops at once if it is not)
#   --reboot     no build, but boot the VM again
#   --no-o0      build without the -O0 copy of the user code (a third of the assembling);
#                `test opt` is skipped on that image. For the day's work, not for a proof
#   --keep       leave the VM running afterwards (for a --nobuild run)
#   --timeout S  per test (default 1800; "all" needs ~5400)
#   --disk SIZE  sata.img (the /SATA volume's AHCI disk) grown sparse to SIZE
#                (e.g. 140G: LBA48 past 2^28), shrunk back to 64 MiB at the end
#   --soak N     the tests N times in one boot (build once)
#   --four       the tests (default: all) in the four configurations every change is
#                proved in - PC hardware with 1 GB low memory, 1 GB low memory, plain (smp 8
#                each), smp 2 - two VMs at a time, each with its own copy of the disk
#                (~/m12-boot, ~/m12-boot2). Exit 0 = every test passed (or was skipped) in
#                all four. Logs: WSL ~/m12-four/<configuration>.txt. One VM at a time when WSL
#                has too little free memory for two, or with --serial
# Environment: M12_SMP (default 8); M12_MACHINE (default q35: PCI Express, ECAM;
# pc: the i440fx board). Magnos boots from the USB disk (disk.img, the root volume);
# sata.img (AHCI, /SATA) and nvme.img (NVMe, /NVME) are secondary volumes (M12_NVME=0:
# no NVMe disk). A decoy USB stick (usbx.img, FAT32, nothing on it) is enumerated before
# disk.img: only the volume the Magnos EFI loader started from is the root (M12_DECOY=0: none). A USB hub
# (QEMU's, full speed) with the keyboard and a third stick (usbh.img) behind it -
# `test usbhub` (M12_USBHUB=0: none; M12_USBHUB=boot: disk.img behind it too). A second
# xHCI controller with a fourth stick (usb2.img) - `test usbctrl` (M12_XHCI2=0: none;
# M12_XHCI2=boot: disk.img on it, Magnos boots from the second controller).
# The firmware is UEFI (OVMF) - Magnos is UEFI only (M12_UEFI and
# M12_EFI_LOADER are gone): the Magnos EFI loader boots disk.img, the console is on
# the GOP framebuffer (`test fb` checks its pixels).
# M12_MEM: the VM's memory (default 6G). M12_LOWRAM=1G: only 1 GB of it below 4 GB, so the boot
# modules are inside the user windows, as on some real computers. (M12_MEM=1G does that too, but
# leaves 77 MB free - the user windows' range is not handed out: too little for the tests that
# make 1000 processes.)
# M12_PC=1: an ordinary computer's hardware - no network card with a driver, no PCI
# device of QEMU's own, one USB controller (MSI only), the keyboard on a root port,
# one stick behind a hub (the other USB settings do not apply).
# `test net`, `usbctrl` and `usbperf` are skipped there, everything else must pass.
# M12_REALDISKS=1: the disks get serial numbers as a real computer's have them, not a
# test disk's (m12test... / m12slow...): the tests that write raw sectors must write
# nothing there - checked at the end from QEMU's own count of each disk's writes.
# M12_PCDISK=1: the SATA and NVMe disks as an installed system leaves them (GPT, an EFI
# System Partition, a FAT32 data partition): build/check-pcdisk.sh.
# M12_BIGVOL=1: /SATA's disk is bigsata.img - 1.125 TiB sparse, a FAT32 volume past
# 2^31 sectors with a file and a directory in its last clusters (`test bigvol`).
# M12_PCIFILL=N (at most 80): N more PCI functions with no driver (a long device list).
# M12_DISK is no longer used. Output: one "test: verdict" line each;
# the cleaned serial log in WSL ~/m12-boot/serial.clean.
# The build: build/Check-Deterministic.ps1 -Runs 1 (compile, assemble, link), then
# m12vm.py build (the image, from the same objects). Not hashed: the reproducibility
# check is Check-Deterministic.ps1 without options.
# Never touches the user's own run.sh VM (GTK, build/disk.img).
export MSYS_NO_PATHCONV=1
HERE=$(cd "$(dirname "$0")" && pwd)
WHERE=$(wsl -d Ubuntu -e wslpath -a "$(cygpath -w "$HERE")")
SMP=${M12_SMP:-8}
build=1; boot=1; keep=0; to=1800; disk=""; soak=1; four=0; lanes=2; noo0=""
while [ $# -gt 0 ]; do
    case "$1" in
    --nobuild) build=0; boot=0; shift ;;
    --reboot) build=0; shift ;;
    --keep) keep=1; shift ;;
    --no-o0) noo0=-NoO0; shift ;;
    --timeout) to=$2; shift 2 ;;
    --disk) disk=$2; shift 2 ;;
    --soak) soak=$2; shift 2 ;;
    --four) four=1; shift ;;
    --serial) lanes=1; shift ;;
    *) break ;;
    esac
done
[ $four = 1 ] && [ $# = 0 ] && set -- all
for t in "$@"; do [ "$t" = all ] && [ "$to" -lt 5400 ] && to=5400; done

wslrun() {
    wsl -d Ubuntu -e env M12_SMP=$SMP M12_MACHINE=${M12_MACHINE:-q35} M12_NVME=${M12_NVME:-1} M12_DECOY=${M12_DECOY:-1} M12_USBHUB=${M12_USBHUB:-1} M12_XHCI2=${M12_XHCI2:-1} M12_NVME_SLOW=${M12_NVME_SLOW:-} M12_REALDISKS=${M12_REALDISKS:-} M12_MEM=${M12_MEM:-6G} M12_LOWRAM=${M12_LOWRAM:-} M12_NETDUMP=${M12_NETDUMP:-} M12_PC=${M12_PC:-} M12_BIGVOL=${M12_BIGVOL:-} M12_PCIFILL=${M12_PCIFILL:-} M12_LANE=${M12_LANE:-} DISK_SIZE=$disk bash "$WHERE/vmtest-wsl.sh" "$@"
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
    powershell -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$HERE/Check-Deterministic.ps1")" -Runs 1 $noo0 > "$LOG" 2>&1 \
        || { echo "BUILD FAILED (Check-Deterministic):"; tail -8 "$LOG"; exit 1; }
    wslrun build > "$LOG.image" || { echo "BUILD FAILED (the image):"; tail -8 "$LOG.image"; exit 1; }
    tail -3 "$LOG.image"
fi
# --four: one configuration in this lane's VM, its report -> $FOUR/NAME
FOUR="$TEMP/m12-vmtest-four"
config() {      # NAME SMP PC LOWRAM tests...
    local name=$1
    SMP=$2; export M12_PC=$3 M12_LOWRAM=$4
    shift 4
    local t0=$SECONDS
    # (through one pipe: wsl.exe's output and errors into the file itself wrote over each other)
    { wslrun start && wslrun run "$to" "$@"; wslrun keep "$name"; } 2>&1 | cat > "$FOUR/$name"
    wslrun stop 2>/dev/null
    echo "$((SECONDS - t0))" > "$FOUR/$name.s"
}
if [ $four = 1 ]; then
    rm -rf "$FOUR"; mkdir -p "$FOUR"
    t0=$SECONDS
    wslrun stop 2>/dev/null
    if [ $lanes = 2 ]; then
        # measured: a VM takes 0.5 GiB of its 6 at most in `test all`
        avail=$(wsl -d Ubuntu -e awk '/MemAvailable/ {print int($2 / 1024)}' /proc/meminfo 2>/dev/null | tr -d '\r\000')
        [ "${avail:-0}" -ge 4096 ] || { echo "WSL has ${avail:-?} MiB free, two VMs get 4096 at least: one at a time"; lanes=1; }
    fi
    if [ $lanes = 2 ]; then
        M12_LANE=2 wslrun lane 2>/dev/null || { echo "the second VM's directory could not be made"; exit 1; }
        ( config pc-lowram-smp8 8 1 1G "$@"; config smp8 8 "" "" "$@" ) &
        a=$!
        ( export M12_LANE=2; config smp2 2 "" "" "$@"; config lowram-smp8 8 "" 1G "$@" ) &
        wait $a $!
    else
        config pc-lowram-smp8 8 1 1G "$@"
        config lowram-smp8 8 "" 1G "$@"
        config smp8 8 "" "" "$@"
        config smp2 2 "" "" "$@"
    fi
    bad=0
    for name in pc-lowram-smp8 lowram-smp8 smp8 smp2; do
        echo "== $name ($(cat "$FOUR/$name.s" 2>/dev/null) s)"
        tr -d '\000' < "$FOUR/$name" | grep -av 'localhost proxy\|^started\|^[[:space:]]*$'
        # every test asked for has its line, and each says passed or skipped
        for t in "$@"; do
            tr -d '\000' < "$FOUR/$name" | grep -aq "^$t: \[Passed\]\|^$t: \[Skipped\]" || { bad=$((bad + 1)); echo "NOT PASSED: $name: $t"; }
        done
    done
    echo "four configurations: $([ $bad = 0 ] && echo passed || echo "FAILED ($bad)") in $((SECONDS - t0)) s, $lanes VM(s) at a time"
    [ $bad = 0 ]
    exit
fi
if [ $boot = 1 ]; then
    wslrun start || exit 1
fi
r=1
rc=0
while [ $r -le $soak ]; do
    [ $soak -gt 1 ] && echo "== run $r"
    wslrun run "$to" "$@" || rc=1
    r=$((r + 1))
done
wslrun clean
if [ $keep = 0 ]; then
    wslrun stop
fi
exit $rc
