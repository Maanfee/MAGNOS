#!/bin/bash
# Manual boot check: the shell's line editing with the arrow keys, typed into
# a headless harness VM (build/m12vm.py: QEMU sendkey, monitor socket) - never
# the GTK run.sh VM. Verified on the serial log (the console mirrors to it)
# and a VGA screenshot: ~/m12-boot/arrows.png, ~/m12-boot/arrows-serial.txt.
# Expected: echo one / echo two / Up Up Enter = echo one / Up Left x3 X End Y
# Enter = echo XoneY / Up Down = an empty line, then echo after / history.
export MSYS_NO_PATHCONV=1
HERE=$(cd "$(dirname "$0")" && pwd)
WHERE=$(wsl -d Ubuntu -e wslpath -a "$(cygpath -w "$HERE")")
wsl -d Ubuntu -e bash -c "
cd '$WHERE'
python3 m12vm.py stop >/dev/null 2>&1
rm -f ~/m12-boot/serial.txt
M12_SMP=8 python3 m12vm.py start
for i in \$(seq 1 120); do grep -aq 'Magnos/HOME>' ~/m12-boot/serial.txt 2>/dev/null && break; sleep 1; done
sleep 2
python3 m12vm.py type 'echo one'; sleep 1
python3 m12vm.py type 'echo two'; sleep 1
python3 m12vm.py keys up up ret; sleep 1
python3 m12vm.py keys up left left left shift-x end shift-y ret; sleep 1
python3 m12vm.py keys up down; python3 m12vm.py type 'echo after'; sleep 1
python3 m12vm.py type 'history'; sleep 2
python3 m12vm.py shot ~/m12-boot/arrows.png
sleep 1
python3 m12vm.py stop
sed 's/\x1b\[[0-9;]*[a-zA-Z]//g' ~/m12-boot/serial.txt | tr -d '\r' | grep -a -A40 'echo one' | head -60 > ~/m12-boot/arrows-serial.txt
cat ~/m12-boot/arrows-serial.txt
"
