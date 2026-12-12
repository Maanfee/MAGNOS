#!/bin/bash
# The WSL side of build/vmtest.sh - a headless harness VM (build/m12vm.py:
# monitor socket, -display none), never the GTK run.sh one.
#   vmtest-wsl.sh build                 stage -> ~/m12-boot, build.sh (disk.img)
#   vmtest-wsl.sh start                 boot (M12_SMP, default 8), wait for the shell prompt;
#                                       DISK_SIZE=140G: sata.img grown sparse (m12vm.py)
#   vmtest-wsl.sh run TIMEOUT T1 T2 ... type "test T" each, wait for the prompt again, print
#                                       "T: <verdict>" ("all" = test all)
#   vmtest-wsl.sh clean                 the serial log without ANSI escapes -> ~/m12-boot/serial.clean
#   vmtest-wsl.sh stop                  quit the VM; DISK_SIZE set: sata.img back to 64 MiB
#                                       (build.sh's layout check wants its exact size)
HERE=$(cd "$(dirname "$0")" && pwd)
BOOT=${M12_BOOT:-$HOME/m12-boot}
VM="python3 $HERE/m12vm.py"
export M12_SMP=${M12_SMP:-8}

# shell prompts so far (Magnos/HOME>, Magnos>): one more = the command typed has finished
prompts() {
    sed 's/\x1b\[[0-9;]*[a-zA-Z]//g' "$BOOT/serial.txt" 2>/dev/null | grep -ao 'Magnos/[A-Z0-9/]*>\|Magnos>' | wc -l
}

# the last verdict line (TestVerdict: [Passed] / [Failed] / [Skipped], coloured; a skip
# was not looked for - a skipped test showed the verdict of the test before it)
verdict() {
    sed 's/\x1b\[[0-9;]*[a-zA-Z]//g' "$BOOT/serial.txt" | tr -d '\r' | grep -a '\[Passed\]\|\[Failed\]\|\[Skipped\]' | tail -1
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
    for i in $(seq 1 180); do
        [ "$(prompts)" -gt 0 ] && break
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
    for t in "$@"; do
        before=$(prompts)
        $VM type "test $t" >/dev/null
        # `test usbplug`: devices pulled out and plugged in while it runs (m12vm.py plug)
        [ "$t" = usbplug ] && { $VM plug >/dev/null 2>&1 & }
        end=$((SECONDS + to))
        while [ "$(prompts)" -le "$before" ] && [ $SECONDS -lt $end ]; do
            pgrep -f "qemu-system.*$BOOT/mon.sock" >/dev/null || break
            sleep 2
        done
        if [ "$(prompts)" -gt "$before" ]; then
            echo "$t: $(verdict)"
        elif ! pgrep -f "qemu-system.*$BOOT/mon.sock" >/dev/null; then
            echo "$t: VM GONE (QEMU exited; ~/m12-boot/qemu.err)"
            exit 3
        else
            echo "$t: TIMEOUT"
        fi
    done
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
