#!/bin/bash
# check-loader.sh: the border between the EFI loader and the firmware - two
# calling conventions, and the compiler writes the code between them (`delegate*
# unmanaged`, [UnmanagedCallersOnly]: compiler/M12.AOT/Arch/X64/CodeGen/X64Unmanaged.cs).
# The loader's object code, made of bin/M12.Boot.dll by bin/M12AOT.dll, runs as a
# Linux process against a firmware written in C (check-loader.c). A mistake here
# may go unseen on QEMU's firmware and stop a computer.
# Then the same with that code broken in one place: each must be found.
# From the repo root (Git Bash), after a build. ~10 s. Exit 0 = all as expected.
set -u
[ -f bin/M12.Boot.dll ] && [ -f bin/M12AOT.dll ] || { echo "bin/M12.Boot.dll or bin/M12AOT.dll is missing: build them first"; exit 2; }
D="$(mktemp -d)"; trap 'rm -rf "$D"' EXIT
mkdir "$D/asm"
dotnet "$(cygpath -w bin/M12AOT.dll)" --target magnos-efi "$(cygpath -w bin/M12.Boot.dll)" -o "$(cygpath -w "$D/asm")" > "$D/aot.txt" 2>&1 || { echo "M12AOT refused the loader:"; grep -a "SKIPPED\|rror" "$D/aot.txt" | head -5; exit 1; }
cp build/check-loader.c "$D/asm/"
cat > "$D/asm/run.sh" <<'W'
d=$(mktemp -d); trap 'rm -rf $d' EXIT; cd $d; tar xf -
build() { nasm -f elf64 $1/m12_Efi_Call.asm -o $1/e.o && nasm -f elf64 $1/m12_Loader_Main.asm -o $1/l.o \
    && ld -r --gc-sections -e efi_main -o $1/loader.rel $(ls o/*.o | grep -v 'm12_Efi_Call\|m12_Loader_Main') $1/e.o $1/l.o \
    && gcc -static -no-pie -o $1/loader h.o $1/loader.rel -Wl,--unresolved-symbols=ignore-all 2>$1/ld.txt || { cat $1/ld.txt; return 1; }; }
sed -i 's|\r$||' *.asm
# after Main every register is as a Magnos method may leave it: efi_main must bring back those of its caller
{ echo '    call m12_Loader_Main'; for r in rbx rbp rsi rdi r12 r13 r14 r15; do echo "    not $r"; done; for x in 6 7 8 9 10 11 12 13 14 15; do echo "    pcmpeqd xmm$x, xmm$x"; done; } > used.txt
sed -i -e '/^    call m12_Loader_Main$/{r used.txt' -e 'd}' m12_Loader_Main.asm; grep -q pcmpeqd m12_Loader_Main.asm || exit 1
gcc -O1 -g -fno-toplevel-reorder -fno-stack-protector -mno-red-zone -Wall -c check-loader.c -o h.o || exit 1
mkdir o; ls *.asm | xargs -P 8 -I F nasm -f elf64 F -o o/F.o || exit 1
mkdir t; cp m12_Efi_Call.asm m12_Loader_Main.asm t; build t || exit 1
bad=0
# WHAT SCREEN [ARGUMENT]: the loader itself, no convention broken, that text on the screen
run() { t/loader ${3:-} > out.txt 2>&1; rc=$?
  if [ $rc = 0 ] && grep -qF -- "$2" out.txt; then echo "ok   $1:$(head -1 out.txt)"; else echo "FAIL $1 (exit $rc)"; cat out.txt; bad=1; fi; }
run "a whole start" "Magnos loader: starting the kernel"
grep -q "kernel entered" out.txt || { echo "FAIL the kernel was not entered"; bad=1; }
run "no boot volume" "cannot open the boot volume (0x8000000000000007)" OpenVolume
run "a module that is missing" "cannot open /BOOT/B.ELF" /BOOT/B.ELF
run "a bad configuration" "not a kernel / module line: modul /BOOT/A.ELF" config
run "5-level paging" "5-level paging is on" LA57
# WHAT FILE SED MESSAGE: the compiler's code with one mistake, the message that finds it
n=0
broken() { n=$((n+1)); mkdir b$n; cp m12_Efi_Call.asm m12_Loader_Main.asm b$n; sed -i "$3" b$n/$2
  cmp -s $2 b$n/$2 && { echo "FAIL broken: $1: nothing changed"; bad=1; return; }
  build b$n || { bad=1; return; }
  { timeout 10 b$n/loader; timeout 10 b$n/loader OpenVolume; } > out.txt 2>&1
  if grep -q "WRONG: .*$4" out.txt; then echo "ok   found: $1:$(grep -m1 "WRONG: .*$4" out.txt)"; else echo "FAIL broken: $1: not found"; head -5 out.txt; bad=1; fi; }
broken "no stack alignment" m12_Efi_Call.asm '/and rsp, -16/d' "not 16-byte aligned"
broken "no fifth argument" m12_Efi_Call.asm '/mov \[rsp + 32\], rax/d' "ReadBlocks"
broken "the direction flag" m12_Efi_Call.asm 's/^    cld$/    std/' "direction flag"
broken "no shadow space" m12_Efi_Call.asm 's/sub rsp, 48 .*/sub rsp, 16/; s/mov \[rsp + 32\], rax/mov [rsp], rax/' "ReadBlocks"
broken "rsi not kept" m12_Loader_Main.asm 's/^    pop rsi$/    pop rax/' "did not keep rsi"
broken "xmm15 not kept" m12_Loader_Main.asm '/movdqu xmm15, /d' "did not keep xmm15"
exit $bad
W
tar cf - -C "$D/asm" . | MSYS_NO_PATHCONV=1 wsl -d Ubuntu -e bash -c 'f=$(mktemp -d); trap "rm -rf $f" EXIT; cat > $f/t; tar xOf $f/t ./run.sh > $f/run.sh; bash $f/run.sh < $f/t' 2>&1 | tr -d '\0' | grep -av '^wsl: ' | tee "$D/out.txt"
[ "${PIPESTATUS[1]}" = 0 ] && [ "$(grep -c '^ok' "$D/out.txt")" = 11 ] || { echo "check-loader: FAILED"; exit 1; }
echo "check-loader: ok (11 checks)"
