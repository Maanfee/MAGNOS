#!/bin/bash
# Manual check: what is on the screen when the kernel stops. The
# kernel draws its last message itself (os/M12.Kernel/Core/PanicScreen.cs) - no
# program, the console's driver neither, runs any more then. Each case in a
# headless harness VM of its own; the picture QEMU gives is read back glyph by
# glyph (panic_screen.py):
#   panicfault   a page fault in the kernel
#   panicstop    the kernel's own "no way on"
#   panicbusy    a page fault in the kernel while the lock watcher's warning is being drawn
#   lockup       the kernel lock held for 15 s: after 10 s where every CPU is; it goes on
#   lockupstop   ... held for 60 s: after 40 s the machine stops
#   build/check-panic.sh        (boots the image already built: run build/vmtest.sh first)
# Exit 0 = every message was on the screen. Pictures: ~/m12-boot/panic-<case>.ppm.
export MSYS_NO_PATHCONV=1
HERE=$(cd "$(dirname "$0")" && pwd)
WHERE=$(wsl -d Ubuntu -e wslpath -a "$(cygpath -w "$HERE")")
wsl -d Ubuntu -e bash -c "
cd '$WHERE'
export M12_SMP=\${M12_SMP:-${M12_SMP:-8}}
bad=0
box() { python3 m12vm.py mon \"screendump \$HOME/m12-boot/panic-\$1.ppm\" >/dev/null; sleep 1
        python3 panic_screen.py ~/m12-boot/panic-\$1.ppm ../lib/M12.CoreLib/ConsoleFont.cs > ~/m12-boot/panic-\$1.txt; }
# case, seconds to wait, what its box must say (each a pattern)
one() {
    name=\$1; wait=\$2; shift 2
    bash vmtest-wsl.sh start >/dev/null || { echo \"\$name: the VM did not boot\"; bad=1; return; }
    python3 m12vm.py type \"test \$name\" >/dev/null
    sleep \$wait
    box \$name
    echo \"== \$name\"; cut -c1-200 ~/m12-boot/panic-\$name.txt
    for p in \"\$@\"; do
        grep -q \"\$p\" ~/m12-boot/panic-\$name.txt || { echo \"\$name: NOT on the screen: \$p\"; bad=1; }
    done
}
one panicfault 5 'MAGNOS STOPPED' 'PAGE FAULT CR2=0x00007E0000001000' 'RIP=' 'kernel lock: CPU [0-9]*, system call'
one panicstop 5 'MAGNOS STOPPED' 'test panicstop: the kernel stops on purpose' 'kernel lock: CPU'
one panicbusy 5 'MAGNOS STOPPED' 'PAGE FAULT CR2=0x00007E0000001000' 'kernel lock: CPU'
one lockup 14 'Magnos does not go on' 'Holder: CPU [0-9]*, system call' 'in the kernel at [0-9A-F]* <'
sleep 8
box lockup
grep -q 'Magnos went on' ~/m12-boot/panic-lockup.txt || { echo 'lockup: the machine did not go on'; bad=1; }
sed 's/\x1b\[[0-9;]*[a-zA-Z]//g' ~/m12-boot/serial.txt | grep -aq '^lockup (the kernel lock held' || { echo 'lockup: the test did not pass'; bad=1; }
one lockupstop 48 'MAGNOS STOPPED - the kernel lock is held for 4[0-9] s' 'Holder: CPU [0-9]*, system call'
python3 m12vm.py stop >/dev/null
[ \$bad = 0 ] && echo 'check-panic: every message was on the screen' || echo 'check-panic: FAILED'
exit \$bad
"
