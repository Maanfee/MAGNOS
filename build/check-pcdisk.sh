#!/bin/bash
# A real computer's internal disks are left alone: the VM's SATA and
# NVMe disks as an installed system leaves them (M12_PCDISK=1, m12vm.py pc_disk:
# GPT, an EFI System Partition, on the SATA disk a FAT32 data partition after it).
#   1 looked at (ls, stat, mkdir, a file): nothing at all written - the two images
#     are byte for byte the same, QEMU counted 0 writes on both;
#   2 `mount /SATA`, then a directory made: it is there, in the data partition; the
#     EFI System Partitions still byte for byte the same.
# Needs a built image (vmtest.sh). From Git Bash:
#   MSYS_NO_PATHCONV=1 wsl -e bash /mnt/c/.../m12/build/check-pcdisk.sh
HERE=$(cd "$(dirname "$0")" && pwd)
BOOT=${M12_BOOT:-$HOME/m12-boot}
export M12_PCDISK=1 M12_REALDISKS=1 M12_SMP=${M12_SMP:-8}
VM="python3 $HERE/m12vm.py"
bad=0
say() { if [ "$2" = "$3" ]; then echo "ok   $1"; else echo "FAIL $1 (got '$2', expected '$3')"; bad=1; fi; }
esp() { dd if="$1" bs=512 skip=2048 count=81920 2>/dev/null | sha256sum | cut -c1-16; }
whole() { sha256sum "$1" | cut -c1-16; }
cln() { sed 's/\x1b\[[0-9;]*[a-zA-Z]//g' "$BOOT/serial.txt" | tr -d '\r'; }
prompts() { cln | grep -ao 'Magnos/[A-Z0-9/]*>\|Magnos>' | wc -l; }
# one shell command, its output
sh_() {
    local n=$(prompts) from=$(stat -c %s "$BOOT/serial.txt") i
    $VM type "$1" >/dev/null
    for i in $(seq 1 60); do [ "$(prompts)" -gt "$n" ] && break; sleep 0.5; done
    tail -c "+$((from + 1))" "$BOOT/serial.txt" | sed 's/\x1b\[[0-9;]*[a-zA-Z]//g' | tr -d '\r'
}
bash "$HERE/vmtest-wsl.sh" start || exit 1
S=$BOOT/pcsata.img
N=$BOOT/pcnvme.img
s0=$(whole $S); n0=$(whole $N); e0=$(esp $S)
out=$(sh_ "ls /SATA")
say "ls /SATA shows the data partition" "$(echo "$out" | grep -c 'M12SATA.TXT')" 1
say "ls /SATA does not show the EFI System Partition" "$(echo "$out" | grep -c 'PCESP.TXT')" 0
out=$(sh_ "cat /SATA/M12SATA.TXT")
say "a file there reads" "$(echo "$out" | grep -c 'this is M12SATA')" 1
out=$(sh_ "mkdir /SATA/NEWDIR")
say "mkdir /SATA/NEWDIR before mount: EROFS" "$(echo "$out" | grep -c 'errno=30')" 1
out=$(sh_ "ls /NVME")
say "ls /NVME: no volume there (only an EFI System Partition)" "$(echo "$out" | grep -c 'PCESP.TXT')" 0
out=$(sh_ "mkdir /NVME/NEWDIR")
sleep 1
say "/SATA said to be read-only" "$(cln | grep -c 'mounted at /SATA read-only')" 1
say "writes on the SATA and NVMe disks (QEMU)" "$($VM writes | grep '^d[12] ' | tr '\n' ' ')" "d2 0 d1 0 "
say "the SATA disk unchanged" "$(whole $S)" "$s0"
say "the NVMe disk unchanged" "$(whole $N)" "$n0"
out=$(sh_ "mount /SATA")
say "mount /SATA" "$(echo "$out" | grep -c '^OK')" 1
out=$(sh_ "mkdir /SATA/NEWDIR")
say "mkdir /SATA/NEWDIR after mount" "$(echo "$out" | grep -c '^OK')" 1
out=$(sh_ "mount /NVME")
say "mount /NVME: no volume (ENODEV)" "$(echo "$out" | grep -c 'errno=19')" 1
sleep 1
$VM stop >/dev/null
say "the directory is in the data partition" "$(mdir -b -i "$S@@$((83968 * 512))" :: | grep -c NEWDIR)" 1
say "the SATA disk's EFI System Partition unchanged" "$(esp $S)" "$e0"
say "the NVMe disk unchanged" "$(whole $N)" "$n0"
rm -f "$S" "$N"
[ $bad = 0 ] && echo "PCDISK: ok" || echo "PCDISK: FAILED"
exit $bad
