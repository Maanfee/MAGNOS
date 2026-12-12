#!/bin/bash
# Manual check: the whole machine stands still in the middle of disk work. A
# headless harness VM (build/m12vm.py - never the GTK run.sh VM) runs `test
# crashfs` while QEMU is stopped for 12 s, several times (longer than any time
# limit of the disk path, Servers/Protocol/DiskTimes.cs). The time it stood still
# must use up none of them (Clock.RunMs): no server is taken for hung and started
# again, the disk does not go offline, the test passes.
#   build/check-pause.sh [RUNS]        (default 3; boots the image already built:
#                                       run build/vmtest.sh first)
# Exit 0 = held. Serial log: ~/m12-boot/serial.txt.
export MSYS_NO_PATHCONV=1
HERE=$(cd "$(dirname "$0")" && pwd)
RUNS=${1:-3}
WHERE=$(wsl -d Ubuntu -e wslpath -a "$(cygpath -w "$HERE")")
wsl -d Ubuntu -e bash -c "
cd '$WHERE'
mon() { python3 m12vm.py mon \"\$1\" >/dev/null; }
clean() { sed 's/\x1b\[[0-9;]*[a-zA-Z]//g' ~/m12-boot/serial.txt | tr -d '\r'; }
M12_SMP=\${M12_SMP:-8} bash vmtest-wsl.sh start || exit 2
bad=0
for r in \$(seq 1 $RUNS); do
    before=\$(clean | grep -ac '^\[Passed\]\|^\[Failed\]')
    python3 m12vm.py type 'test crashfs' >/dev/null
    sleep 3
    for p in 1 2 3 4; do
        mon stop; sleep 12; mon cont; sleep 1.5
    done
    for i in \$(seq 1 200); do
        [ \"\$(clean | grep -ac '^\[Passed\]\|^\[Failed\]')\" -gt \"\$before\" ] && break
        sleep 1
    done
    v=\$(clean | grep -a '^\[Passed\]\|^\[Failed\]' | tail -1)
    echo \"run \$r: crashfs with 4 stops of 12 s: \$v\"
    [ \"\$v\" = '[Passed] ' ] || [ \"\$v\" = '[Passed]' ] || bad=1
done
lost=\$(clean | grep -ac 'did not answer\|the disk is offline')
echo \"services taken for hung, disks offline: \$lost\"
clean | grep -a 'did not answer\|the disk is offline' | head -5
[ \"\$lost\" = 0 ] || bad=1
python3 m12vm.py stop >/dev/null
exit \$bad
"
