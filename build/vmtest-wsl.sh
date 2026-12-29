#!/bin/bash
# The WSL side of build/vmtest.sh - a headless harness VM (build/m12vm.py:
# monitor socket, -display none), never the GTK run.sh one.
#   vmtest-wsl.sh build                 stage -> ~/m12-boot, build.sh (disk.img)
#   vmtest-wsl.sh start                 boot (M12_SMP, default 8), wait for the shell prompt;
#                                       DISK_SIZE=140G: sata.img grown sparse (m12vm.py)
#   vmtest-wsl.sh run TIMEOUT T1 T2 ... type "test T" each, wait for the prompt again, print
#                                       "T: <verdict>" ("all" = test all)
#   vmtest-wsl.sh clean                 the serial log without ANSI escapes -> ~/m12-boot/serial.clean
#   vmtest-wsl.sh lane                  M12_LANE=2: ~/m12-boot2 made new, with a copy of the built disk.img
#   vmtest-wsl.sh keep NAME             the cleaned serial log -> ~/m12-four/NAME.txt (vmtest.sh --four)
#   vmtest-wsl.sh stop                  quit the VM; DISK_SIZE set: sata.img back to 64 MiB
#                                       (build.sh's layout check wants its exact size)
HERE=$(cd "$(dirname "$0")" && pwd)
# M12_LANE=2: the second VM of vmtest.sh --four, a directory (images, monitor socket, log) of its own
BOOT=${M12_BOOT:-$HOME/m12-boot${M12_LANE:-}}
export M12_BOOT=$BOOT
VM="python3 $HERE/m12vm.py"
export M12_SMP=${M12_SMP:-8}

# shell prompts so far (Magnos/HOME>, Magnos>): one more = the command typed has finished
prompts() {
    sed 's/\x1b\[[0-9;]*[a-zA-Z]//g' "$BOOT/serial.txt" 2>/dev/null | grep -ao 'Magnos/[A-Z0-9/]*>\|Magnos>' | wc -l
}

# the last verdict line after byte $1 of the log (TestVerdict: [Passed] / [Failed] /
# [Skipped], coloured). Only this test's own output is read: a test that never started
# (exec ENOMEM) or was killed prints no verdict, and showed the one of the test before it.
verdict() {
    local v
    v=$(tail -c "+$(($1 + 1))" "$BOOT/serial.txt" | sed 's/\x1b\[[0-9;]*[a-zA-Z]//g' | tr -d '\r' | grep -a '\[Passed\]\|\[Failed\]\|\[Skipped\]' | tail -1)
    echo "${v:-[Failed] NO VERDICT - it did not start or was killed ($BOOT/serial.txt)}"
}

cmd=$1
shift
case "$cmd" in
build)
    $VM stop >/dev/null 2>&1
    $VM build
    ;;
start)
    $VM stop >/dev/null 2>&1
    rm -f "$BOOT/serial.txt"
    $VM start
    # The firmware's first boot of a new image (new NVRAM too) can fail to load
    # the USB boot disk - OVMF "BdsDxe: failed to load Boot000N ... Not Found",
    # its USB enumeration not finished; Magnos never starts ("no
    # shell prompt" on a fresh M12_PC=1 image, twice). Started once more, as
    # --reboot (which always booted): said in the report.
    again=0
    for i in $(seq 1 180); do
        [ "$(prompts)" -gt 0 ] && break
        if [ $again -eq 0 ] && grep -aq "BdsDxe: failed to load" "$BOOT/serial.txt" 2>/dev/null \
            && ! grep -aq "Magnos" "$BOOT/serial.txt" 2>/dev/null; then
            again=1
            echo "the firmware did not load the boot disk (OVMF, first boot) - started again"
            cp "$BOOT/serial.txt" "$BOOT/serial-firstboot.txt" 2>/dev/null
            $VM stop >/dev/null 2>&1
            rm -f "$BOOT/serial.txt"
            $VM start
        fi
        sleep 1
    done
    sleep 2
    [ "$(prompts)" -gt 0 ] || { echo "no shell prompt after 180 s"; exit 1; }
    ;;
run)
    to=$1
    shift
    # no VM = nothing to type into (a --nobuild run after the VM was stopped)
    if [ ! -S "$BOOT/mon.sock" ] || ! pgrep -f "qemu-system.*$BOOT/mon.sock" >/dev/null; then
        echo "no harness VM running (use --reboot, or --keep on the run before)"
        exit 3
    fi
    bad=0       # the exit code: 1 = a test did not pass (a skipped one is no failure)
    for t in "$@"; do
        before=$(prompts)
        from=$(stat -c %s "$BOOT/serial.txt")
        $VM type "test $t" >/dev/null
        # `test usbplug`: devices pulled out and plugged in while it runs (m12vm.py plug)
        [ "$t" = usbplug ] && { $VM plug >/dev/null 2>&1 & }
        end=$((SECONDS + to))
        while [ "$(prompts)" -le "$before" ] && [ $SECONDS -lt $end ]; do
            pgrep -f "qemu-system.*$BOOT/mon.sock" >/dev/null || break
            sleep 2
        done
        if [ "$(prompts)" -gt "$before" ]; then
            v=$(verdict "$from")
            echo "$t: $v"
            case $v in *"[Failed]"*) bad=1 ;; esac
            # `test all`: its time summary (the total and the 10 slowest - docs/MasterRoadmap.md 0.1.1)
            tail -c "+$((from + 1))" "$BOOT/serial.txt" | sed 's/\x1b\[[0-9;]*[a-zA-Z]//g' | tr -d '\r' | grep -a '^\[time\] ' || true
        elif ! pgrep -f "qemu-system.*$BOOT/mon.sock" >/dev/null; then
            echo "$t: VM GONE (QEMU exited; $BOOT/qemu.err)"
            exit 3
        else
            echo "$t: TIMEOUT"
            bad=1
        fi
    done
    # M12_REALDISKS=1 (disks without a test disk's serial number): nothing may have been
    # written on any disk but the boot disk (d0) - counted by QEMU, not by Magnos
    if [ "$M12_REALDISKS" = 1 ]; then
        w=$($VM writes)
        echo "writes by disk (QEMU): "$w
        if [ "$(echo "$w" | grep -c .)" -lt 4 ]; then
            echo "REALDISKS: FAILED - QEMU's counts not read"
            bad=1
        elif echo "$w" | grep -v '^d0 ' | grep -qv ' 0$'; then
            echo "REALDISKS: FAILED - a disk that is not a test disk was written"
            bad=1
        else
            echo "REALDISKS: ok - no disk but the boot disk was written"
        fi
    fi
    exit $bad
    ;;
lane)
    [ -n "$M12_LANE" ] || exit 2
    $VM stop >/dev/null 2>&1
    rm -rf "$BOOT"
    mkdir -p "$BOOT"
    # (no VM may have the source open: its disk would be copied in the middle of a write)
    pgrep -f "qemu-system.*$HOME/m12-boot/mon.sock" >/dev/null && { echo "the first lane's VM is running"; exit 1; }
    cp --sparse=always "$HOME/m12-boot/disk.img" "$BOOT/disk.img"
    ;;
keep)
    mkdir -p "$HOME/m12-four"
    sed 's/\x1b\[[0-9;]*[a-zA-Z]//g' "$BOOT/serial.txt" | tr -d '\r' > "$HOME/m12-four/$1.txt"
    ;;
clean)
    sed 's/\x1b\[[0-9;]*[a-zA-Z]//g' "$BOOT/serial.txt" | tr -d '\r' > "$BOOT/serial.clean"
    ;;
stop)
    $VM stop >/dev/null 2>&1
    if [ -n "$DISK_SIZE" ]; then
        truncate -s 67108864 "$BOOT/sata.img"
        ls -ls "$BOOT/sata.img"
    fi
    ;;
*)
    echo "usage: vmtest-wsl.sh build|start|run TIMEOUT tests...|clean|stop"
    exit 2
    ;;
esac
