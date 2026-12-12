#!/bin/bash
# Turns pristine binutils-2.44, gcc-15.1.0, glibc-2.43 (and coreutils-9.7) trees (side by side
# under $1) into the x86_64-pc-linux-m12 target (docs/EN/Toolchain.md, step 4).
# Idempotent: an already patched tree is left alone.
#   config.sub (all of them) OS `m12`, kernel-os `linux-m12`
#   ld                      emulation elf_x86_64_m12 (image window 0x20000000)
#   gcc/config.gcc          i386/m12.h after linux64.h (ld.so name, __m12__)
#   glibc                   sysdeps/unix/sysv/linux-m12 (searched before linux)
set -e
src=$(cd "${1:?usage: m12-patch.sh <dir with binutils-2.44 gcc-15.1.0 glibc-2.43>}" && pwd)
here=$(cd "$(dirname "$0")" && pwd)

cp -r "$here/files/." "$src/"

for f in binutils-2.44/config.sub gcc-15.1.0/config.sub glibc-2.43/scripts/config.sub coreutils-9.7/build-aux/config.sub; do
    [ -f "$src/$f" ] || continue
    grep -q 'linux-m12' "$src/$f" && continue
    perl -0pi -e '
        s/^(\t\| fiwix\* \\\n)/$1\t| m12* \\\n/m;              # one OS a line (binutils)
        s/\| fiwix\* \)/| fiwix* | m12* )/;                     # one list (gcc, glibc)
        s/(\| linux-ohos\*-)/$1 | linux-m12*-/;
        s/(\| linux-uclibc\*) \)/$1 | linux-m12* )/;
    ' "$src/$f"
    sh "$src/$f" x86_64-pc-linux-m12 >/dev/null
done

tgt=$src/binutils-2.44/ld/configure.tgt
grep -q 'linux-m12' "$tgt" || perl -0pi -e '
    s/^(x86_64-\*-linux-gnux32\))/x86_64-*-linux-m12*)\ttarg_emul=elf_x86_64_m12\n\t\t\ttarg_extra_emuls="elf_x86_64 elf_i386"\n\t\t\t;;\n$1/m or die "configure.tgt";
' "$tgt"
for f in Makefile.am Makefile.in; do
    mk=$src/binutils-2.44/ld/$f
    grep -q 'eelf_x86_64_m12' "$mk" || perl -0pi -e '
        s/^(\teelf_x86_64_haiku\.c \\\n)/$1\teelf_x86_64_m12.c \\\n/m or die "ld/'$f'";
    ' "$mk"
done

cg=$src/gcc-15.1.0/gcc/config.gcc
grep -q 'i386/m12.h' "$cg" || perl -0pi -e '
    s{(\tx86_64-\*-linux\*\)\n\t\ttm_file="\$\{tm_file\} linux\.h linux-android\.h i386/linux-common\.h i386/linux64\.h"\n)}{$1\t\tcase \${target} in\n\t\t*-linux-m12*) tm_file="\${tm_file} i386/m12.h" ;;\n\t\tesac\n} or die "config.gcc";
' "$cg"

echo "m12-patch: $src ready for x86_64-pc-linux-m12"

# every other package (bash, make, grep, sed, gawk, ...: built for M12 by
# build-gnu.sh): its config.sub is replaced by the patched one above (the
# same script, newer, knows linux-m12)
for f in $(cd "$src" && ls -d */support/config.sub */build-aux/config.sub 2>/dev/null); do
    [ -f "$src/$f" ] || continue
    grep -q 'linux-m12' "$src/$f" && continue
    cp "$src/coreutils-9.7/build-aux/config.sub" "$src/$f"
    chmod +x "$src/$f"
    sh "$src/$f" x86_64-pc-linux-m12 >/dev/null
done
