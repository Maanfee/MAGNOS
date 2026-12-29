#!/bin/bash
# M12 OS build — cut hybrid: kernel without gen_user_all; user.elf as boot module 0 (MAGNOS.CFG)
set -e

# ---- Read-only sources, staged build ----
# The directory this script runs in holds the build INPUTS (hand-written and
# AOT-generated *.asm, user/ and user_o0/, abi *.inc, linker.ld) and is never
# written to - except disk.img, the persistent boot image (see the image
# section). Every run copies the inputs into a FRESH build directory
# ($M12_BUILD_DIR, default _build) and does all its work there: linker
# scripts, objects, archives, ELFs
# and M12.bin land there. So no run can change what the next one sees, and
# nothing left over by an earlier run (a stale *.o, an edited asm) can get
# into the link. Same relative names inside the build directory => the
# objects are byte-identical to an in-place build (nasm records the source
# name as given). On exit the sources are hashed again and compared with the
# hashes taken before the build: any change fails the build.
SRC_DIR=$(pwd)
B=${M12_BUILD_DIR:-_build}
case "$B" in /*) ;; *) B="$SRC_DIR/$B" ;; esac
B=${B%/}
case "$B" in "$SRC_DIR"|"$SRC_DIR/."|"$SRC_DIR/user"|"$SRC_DIR/user_o0"|/) echo "Error: M12_BUILD_DIR must be its own directory ($B)"; exit 1 ;; esac

# The source set: what is staged plus the build scripts themselves.
source_list() {
    ( cd "$SRC_DIR"
      find . -maxdepth 1 -type f \( -name '*.asm' -o -name '*.inc' -o -name '*.ld' -o -name '*.sh' \)
      for d in user user_o0; do
          if [ -d "$d" ]; then find "./$d" -maxdepth 1 -type f -name '*.asm'; fi
      done
      if [ -d toolchain ]; then find ./toolchain -maxdepth 1 -type f; fi   # C programs + m12-cc
      if [ -d toolchain/net ]; then find ./toolchain/net -type f; fi       # netd + its lwIP port (arch/)
      if [ -d gc ]; then find ./gc -maxdepth 1 -type f -name '*.asm'; fi       # the garbage collector library (lib/M12.GC/X64)
      if [ -d boot ]; then find ./boot -maxdepth 1 -type f -name '*.asm'; fi   # the EFI loader (BOOTX64.EFI): M12AOT output
      true ) | LC_ALL=C sort
}
source_digest() { ( cd "$SRC_DIR" && source_list | xargs -r sha256sum ); }

IMG_IN_BUILD=0
on_exit() {
    local rc=$?
    # disk.img is only borrowed by the build directory (image section)
    if [ "$IMG_IN_BUILD" = 1 ] && [ -f "$B/disk.img" ]; then mv -f "$B/disk.img" "$SRC_DIR/disk.img"; fi
    local after
    after=$(source_digest)
    if [ "$after" != "$SRC_BEFORE" ]; then
        echo "Error: the build changed its source files (they must stay read-only):"
        diff <(echo "$SRC_BEFORE") <(echo "$after") | head -20
        exit 1
    fi
    [ "$rc" != 0 ] || echo "    sources unchanged: $(echo "$SRC_BEFORE" | wc -l) files, sha256 before = after"
    exit "$rc"
}

# a run killed while it had disk.img in the build directory: take it back
if [ -f "$B/disk.img" ] && [ ! -f "$SRC_DIR/disk.img" ]; then mv "$B/disk.img" "$SRC_DIR/disk.img"; fi
SRC_BEFORE=$(source_digest)
trap on_exit EXIT
# M12_IMAGE_ONLY=1: only the image, from what M12_SKIP_IMAGE=1 linked in the build
# directory from these very sources (the harness: Check-Deterministic.ps1 has just
# built them - it was a second whole build, a minute; docs/MasterRoadmap.md 0.1.5).
# The stamp is written when everything is linked, and names the sources: a build
# that failed, or one of other sources, makes no image.
LINKED="$B/.linked"
source_stamp() { echo "$SRC_BEFORE" | sha256sum | cut -d' ' -f1; }
if [ "${M12_IMAGE_ONLY:-0}" = 1 ]; then
    [ "$(cat "$LINKED" 2>/dev/null)" = "$(source_stamp)" ] \
        || { echo "Error: M12_IMAGE_ONLY=1, but $B was not linked from these sources (run build.sh with M12_SKIP_IMAGE=1 first)"; exit 1; }
    cd "$B"
else        # ---- everything up to the image (not indented: its here-documents) ----
rm -rf "$B"
mkdir -p "$B"
( cd "$SRC_DIR" && source_list | grep -E '\.(asm|inc)$|^\./linker\.ld$|^\./toolchain/' | tar -cf - -T - ) | tar -C "$B" -xf -
cd "$B"
echo "    staged $(find . -type f | wc -l) source files -> $B (sources are read-only)"

# Addresses the linker needs come from the ABI contract (abi/MemoryLayout.inc,
# staged next to this script) - the same definitions AddressSpace.cs / the ELF
# loader (C#) are generated from. Never write them here as literals.
abi_value() { awk -v n="$1" '$1=="%define" && $2==n { print $3; exit }' MemoryLayout.inc; }
USER_IMAGE_BASE=$(abi_value USER_IMAGE_BASE)
KERNEL_LOAD_ADDR=$(abi_value KERNEL_LOAD_ADDR)
KERNEL_HEAP_BASE=$(abi_value KERNEL_HEAP_BASE)
if [ -z "$USER_IMAGE_BASE" ] || [ -z "$KERNEL_LOAD_ADDR" ] || [ -z "$KERNEL_HEAP_BASE" ]; then
    echo "! MemoryLayout.inc not found next to build.sh - stage abi/*.inc with the asm files"
    exit 1
fi

echo "[1/4] Assembling boot.asm..."
nasm -f elf64 boot.asm -o boot.o

echo "[2/4] Assembling longmode.asm..."
nasm -f elf64 longmode.asm -o longmode.o

echo "[3/4] Assembling kernel files ..."

# Every kernel asm is used exactly as staged: nothing here rewrites, stubs or
# generates one (Boot/multiboot_ptr.asm is the one home of
# m12_Multiboot_GetInfoPtr).
KERNEL_ASMS="init.asm runtime.asm idt.asm isr.asm irq.asm x64.asm syscall.asm gdt.asm process.asm multiboot_ptr.asm ApTrampoline.asm"
# NOTE: user_sys.asm is NOT in kernel link (cut hybrid)
missing=""
for f in $KERNEL_ASMS; do
    [ -f "$f" ] || missing="$missing $f"
done
if [ -n "$missing" ]; then
    echo "Error: missing kernel asm:$missing (cwd=$(pwd))"
    ls -la; exit 1
fi

for f in $KERNEL_ASMS; do
    nasm -f elf64 "$f" -o "$(basename "$f" .asm).o"
done

# The garbage collector (lib/M12.GC/X64, staged in gc/): one object for the
# kernel (linked below like every top-level *.o) and for the programs (in
# each archive). M12AOT emits only each unit's data (m12_gc_roots_<unit>.asm, m12_gc_layouts_<unit>.asm); a
# unit that still brought its own collector would be a second copy.
[ -f gc/gc_core.asm ] || { echo "Error: gc/gc_core.asm missing (lib/M12.GC/X64)"; exit 1; }
GC_O=""
for f in gc/*.asm; do
    o=$(basename "$f" .asm).o
    ( cd gc && nasm -f elf64 -I../ "$(basename "$f")" -o "../$o" ) || { echo "Error: $f did not assemble"; exit 1; }
    GC_O="$GC_O $o"
done
for f in m12_gc_*.asm user/m12_gc_*.asm user_o0/m12_gc_*.asm; do
    [ -e "$f" ] || continue
    ! grep -q "^m12_gc_mark:" "$f" || { echo "Error: $f defines the collector itself - it is gc/gc_core.asm (files of an older build left in bin/asm: Bootstrapper, Delete Bin, then Compile again)"; exit 1; }
done

echo "    + assembling AOT-generated..."
# In parallel (~22000 files a unit):
# each file is its own object, so the objects are the same in any order; one
# that fails stops the build (xargs passes the status on).
assemble_all() {   # PREFIX of the objects, the files' names on stdin
    xargs -r -P "$(nproc 2>/dev/null || echo 4)" -n 32 sh -c 'p=$1; shift
        for f; do o=${f##*/}; nasm -f elf64 "$f" -o "$p${o%.asm}.o" || { echo "Error: $f did not assemble" >&2; exit 255; }; done' _ "$1"
}
KERNEL_GEN=$(find . -maxdepth 1 -name 'm12_*.asm' -printf '%f\n' | LC_ALL=C sort)
USER_GEN=""
[ ! -d user ] || USER_GEN=$(find user -maxdepth 1 -name 'm12_*.asm' | LC_ALL=C sort)
echo "$KERNEL_GEN" | assemble_all gen_
echo "$USER_GEN" | assemble_all gen_user_
generated_count=$(printf '%s\n%s\n' "$KERNEL_GEN" "$USER_GEN" | grep -c .)
echo "    + $generated_count files"
[ "$generated_count" -gt 0 ] || { echo "Error: no m12_*.asm"; exit 1; }
[ -f gen_m12_Kernel_Init.o ] || { echo "Error: missing Kernel_Init"; exit 1; }
[ -f gen_user_m12_Shell_Main.o ] || { echo "Error: missing Shell_Main"; exit 1; }
[ -f gen_user_m12_Init_Main.o ] || { echo "Error: missing Init_Main (AOT Init.cs)"; exit 1; }

echo "[3b/4] Linking separate userland ELFs..."
# True multi-ELF userland: each image is linked from the dependency closure of
# its own entry point, instead of linking all user services into every ELF.
#
# This used to be a hand-rolled Python script (nm -g each object, build
# a symbol->provider map, BFS from `entry`, pass the resulting object list to
# ld) reimplementing something the linker already does natively for archives:
# `ld` only extracts an archive MEMBER when it's still needed to resolve an
# outstanding undefined symbol, repeating until nothing new resolves. Putting
# every AOT-generated object into one archive and linking against it gets the
# exact same per-program dependency-closure behavior - no Python, no manual
# symbol-table walking - via plain binutils (ar ships in the same package as
# ld/nm, already required by this script). This is also what let
# user_gc_runtime.o (userland GC - see that file) become opt-in per program
# instead of a fixed cost paid by every user ELF: a program whose entry point
# never transitively calls `new` never pulls m12_rt_alloc's object out of the
# archive at all, so it pays zero .bss for the GC heap.
# The user programs' own runtime (os/M12.User/Runtime, staged in
# user/): user_sys.asm (system call
# stubs, the m12_rt_* routines a program needs) and user_gc_runtime.asm (the
# heap and collector glue). Assembled from inside user/ so that their file
# symbol stays "user_sys.asm" (the objects - and every ELF - as before); the
# objects stay at the top level, where link_user_program takes them (the
# kernel link skips them, below).
[ -f user/user_sys.asm ] || { echo "Error: user/user_sys.asm missing (os/M12.User/Runtime)"; exit 1; }
[ -f user/user_gc_runtime.asm ] || { echo "Error: user/user_gc_runtime.asm missing (os/M12.User/Runtime)"; exit 1; }
( cd user && nasm -f elf64 -I../ user_sys.asm -o ../user_sys.o ) || { echo "Error: user_sys.asm did not assemble"; exit 1; }
( cd user && nasm -f elf64 -I../ user_gc_runtime.asm -o ../user_gc_runtime.o ) || { echo "Error: user_gc_runtime.asm did not assemble"; exit 1; }

# make_lib LIB OBJECT...: a library in parts of 3000 objects, made at once - ar
# takes quadratic time in the number of members (26000: 40 s, 3000: 0.6 s). LIB
# itself is a linker script that names the parts.
make_lib() {
  local lib="$1" stem="${1%.a}" p parts=""
  shift
  rm -f "$lib" "$stem".part.*
  printf '%s\n' "$@" | split -l 3000 -a 3 -d - "$stem.part."
  for p in "$stem".part.???; do ( ar qcs "$p.a" "@$p" ) & done
  wait
  for p in "$stem".part.???; do
    [ -f "$p.a" ] || { echo "Error: $p.a was not made"; exit 1; }
    parts="$parts $p.a"
  done
  echo "GROUP($parts )" > "$lib"
}
# printf is the shell's own: 29000 names are more than a command line may hold (2 MB)
USER_OBJS=$(printf '%s\n' gen_user_*.o | grep -v '^gen_user_all\.o$')
make_lib libuser_all.a user_gc_runtime.o $GC_O $USER_OBJS
# the VFS server: the same runtime with an 8MB first heap piece (its fd rows, open file
# descriptions, inodes and pipes grow on demand - docs/EN/VFSContract.md)
( cd user && nasm -f elf64 -I../ -DHEAP_SIZE_BYTES=8388608 user_gc_runtime.asm -o ../user_gc_runtime_vfs.o ) || { echo "Error: user_gc_runtime.asm (VFS) did not assemble"; exit 1; }
make_lib libuser_vfs.a user_gc_runtime_vfs.o $GC_O $USER_OBJS

# link_user_program starts a link (LINK_JOBS at a time: each reads the whole
# archive, one after another took minutes) and link_wait ends the build unless
# every one finished: a program that did not leaves no .linked file.
LINK_JOBS=$(( $(nproc 2>/dev/null || echo 4) / 2 )); [ "$LINK_JOBS" -ge 1 ] || LINK_JOBS=1
LINKS=""
link_user_program() {
  while [ "$(jobs -rp | wc -l)" -ge "$LINK_JOBS" ]; do sleep 0.05; done
  rm -f "$1" "$1.linked"
  LINKS="$LINKS $1"
  ( set -e; link_program "$@"; : > "$1.linked" ) &
}
link_wait() {
  wait
  local e bad=0
  for e in $LINKS; do
    [ -f "$e.linked" ] || { echo "Error: $e was not linked"; bad=1; }
    rm -f "$e.linked"
  done
  LINKS=""
  [ "$bad" = 0 ] || exit 1
}
link_program() {
  local out="$1" entry="$2" ldscript="$3" lib="${4:-libuser_all.a}"
  # -u "$entry": ENTRY() in the linker script already names this symbol, but
  # -u makes it explicit to ld as a starting undefined reference - the thing
  # that actually triggers archive-member extraction, rather than relying on
  # ENTRY() alone to do it. --start-group/--end-group: lets ld repeatedly
  # rescan the archive, needed because user_gc_runtime.o and the collector
  # (gc_core.o) depend on each other's symbols
  # (m12_rt_alloc calls m12_gc_collect; the GC file needs m12_heap_base/
  # m12_rt_stack_top back) - a single left-to-right pass wouldn't resolve a
  # cycle like that.
  # Dropping -n once broke boot ("Kernel is loading init..." then a kernel
  # #GP). The cause was that PTE->address extraction used `& -4096L`, which
  # keeps the NX bit: the first ELF
  # image page ever mapped NX came back as a non-canonical "address" and
  # LoadElfIntoAs's copy pass #GP'd on it. Fixed via Paging.PhysMask. -n
  # is kept anyway - W^X doesn't need it removed (see make_ld below).
  # --gc-sections is for the string literals (one object with a section each:
  # .rodata.m12_str_*, the UTF-8 copies .rodata.m12_u8_*) and the runtime's
  # routines (.text.<routine>): a program keeps those it names. make_ld KEEPs
  # every other section.
  ld -n --gc-sections -T "$ldscript" -u "$entry" -o "$out" user_sys.o --start-group "$lib" --end-group
  # Reflection (C# roadmap 2.7, compiler/M12.AOT/Common/Metadata/ReflectionTables.cs): a descriptor
  # points at its type's reflection table WEAKLY, so a program links the
  # tables only if it uses reflection (M12.CoreLib's ReflectionRuntime).
  # Such a program is linked again with -u for the table of every
  # descriptor it has, until no new one comes in (a table names its
  # members' code and types, which bring more descriptors).
  if nm "$out" | grep -q '_ReflectionRuntime_'; then
    local tables prev="" cur
    tables=$(nm -A "${lib%.a}".part.???.a 2>/dev/null | awk '$2 ~ /^[DR]$/ && $3 ~ /__refl$/ {print $3}' | sort -u)
    while :; do
      cur=$(nm "$out" | awk '$2 ~ /^[DR]$/ && $3 ~ /^m12_(vtable|type)_/ && $3 !~ /__refl$/ {print $3 "__refl"}' | sort -u | comm -12 - <(echo "$tables"))
      [ "$cur" = "$prev" ] && break
      prev="$cur"
      # shellcheck disable=SC2046
      ld -n --gc-sections -T "$ldscript" -u "$entry" $(printf -- '-u %s ' $cur) -o "$out" user_sys.o --start-group "$lib" --end-group
    done
  fi
  # ld only WARNS when the entry symbol is missing ("cannot find entry
  # symbol; defaulting to ...") and still writes an ELF that would jump
  # into whatever code happens to come first. A missing entry point means
  # the program's source is missing or its class was renamed: fail here.
  if ! nm "$out" | grep -q " T $entry\$"; then
    echo "Error: $out: entry symbol $entry not defined (source class missing/renamed?)"
    exit 1
  fi
}
# W^X: three separate PT_LOAD segments (text RX, rodata R, data+bss RW),
# each section starting on its own page, so no page ever carries both W
# and X - LoadElfIntoAs rejects any page that would. -n (NMAGIC) is kept
# on purpose (see link_user_program's
# comment), and it only affects FILE-offset alignment, which the loader
# doesn't depend on (it copies p_offset -> p_vaddr as independent bases).
# The explicit ALIGN(0x1000) below still page-aligns the VADDRs regardless.
# FLAGS: PF_X=1, PF_W=2, PF_R=4.
# The image starts in user_sys.asm's m12_user_start, which calls the program's
# Main ($entry, m12_user_main here) - docs/Threads.md. m12_tls: the
# [ThreadStatic] fields, the main thread's copy; every other thread has its own.
make_ld() {
  local file="$1" entry="$2"
  cat > "$file" <<EOF
OUTPUT_FORMAT(elf64-x86-64)
ENTRY(m12_user_start)
m12_user_main = $entry;
PHDRS
{
    text   PT_LOAD FLAGS(5);
    rodata PT_LOAD FLAGS(4);
    data   PT_LOAD FLAGS(6);
}
SECTIONS
{
    . = $USER_IMAGE_BASE;
    . = ALIGN(0x1000);
    PROVIDE(_user_start = .);
    .text   : { KEEP(*(.text)) *(.text.*) } :text   /* .text.*: a runtime routine each (compiler Runtime/RuntimeText.cs) */
    . = ALIGN(0x1000);
    .rodata : { KEEP(*(.rodata)) *(.rodata.*) . = ALIGN(8); m12_refl_index_start = .; KEEP(*(m12_refl_index)) m12_refl_index_end = .; m12_gc_frames_start = .; KEEP(*(m12_frames)) m12_gc_frames_end = .; } :rodata   /* m12_frames: the GC's frame table (docs/EN/GC.md §15) */
    . = ALIGN(0x1000);
    .gcdata : { KEEP(*(.gcdata)) } :data   /* the collector's own pointers into the heap: before the data it scans for roots */
    . = ALIGN(16);
    PROVIDE(_user_data_start = .);
    .data   : { KEEP(*(.data)) . = ALIGN(8); m12_types_start = .; KEEP(*(.data.m12_types)) . = ALIGN(8); m12_arrtypes_start = .; KEEP(*(.data.m12_arrtypes)) m12_arrtypes_end = .; m12_types_end = .; } :data   /* the array types the program names (compiler ObjectModel.EmitArrayTypes) */
    .bss    : { . = ALIGN(16); m12_tls_start = .; KEEP(*(m12_tls)) . = ALIGN(16); m12_tls_end = .; KEEP(*(.bss .bss.*)) *(COMMON) } :data
    . = ALIGN(0x1000);
    PROVIDE(_user_end = .);
}
EOF
}
# True multi-ELF rootfs programs (POSIX-like /bin/* as BIN/*.ELF on FAT)
make_ld user.ld m12_Init_Main
# Device drivers (DRV/*.ELF): the screen (DRV/FB.ELF)
# and the keyboard are separate user programs.
make_ld fb.ld m12_Framebuffer_Main
make_ld keyboard.ld m12_Keyboard_Main
make_ld xhci.ld m12_xHCI_Main
make_ld pci.ld m12_PCIManager_Main
# The file-system stack (os/M12.User/Servers): five servers from SRV/, boot
# modules 1..5, and the AHCI controller's driver from DRV/, module 6, in this
# order (= the kernel's SVC_* ids), started by the
# kernel: VFS (fd tables, pipes, mounts) -> FAT32 (driver + cache + journal)
# -> BLOCK (volume, partition, RAM-disk fallback) -> SRV/AHCI (the disk server)
# -> DRV/AHCI (the SATA controller), and
# RAMFS. They talk over RPC (os/M12.User/Servers/Common/RPC*.cs).
make_ld vfs.ld m12_VFSServer_Main
make_ld block.ld m12_BlockServer_Main
make_ld fat32.ld m12_Fat32Server_Main
make_ld ramfs.ld m12_RamFsServer_Main
make_ld ahcisrv.ld m12_AHCIServer_Main
make_ld ahci.ld m12_AHCIDriver_Main
# the NVMe disk: SRV/NVME.ELF (the same disk server code, Servers/DiskServer.cs)
# and DRV/NVME.ELF (the controller), boot modules 7 and 8 (SVC_NVME_DISK, SVC_NVME)
make_ld nvmesrv.ld m12_NVMeServer_Main
make_ld nvme.ld m12_NVMeDriver_Main
# the USB disk's server: SRV/USBDISK.ELF (the same disk server code), boot module
# 9 (SVC_USB_DISK); its driver is DRV/XHCI.ELF, boot module 10 (SVC_USB)
make_ld usbdisk.ld m12_UsbDiskServer_Main
# the secondary volumes (the root volume is on the USB disk): a block
# layer + FAT32 server pair each (the same code as SRV/BLOCK.ELF / SRV/FAT32.ELF,
# Servers/VolumeServers.cs) - the AHCI disks' (/SATA, boot modules 11 + 12:
# SVC_SATA_BLOCK, SVC_SATA_FAT) and the NVMe disk's (/NVME, 13 + 14)
make_ld satablk.ld m12_SataBlockServer_Main
make_ld satafat.ld m12_SataFat32Server_Main
make_ld nvmeblk.ld m12_NvmeBlockServer_Main
make_ld nvmefat.ld m12_NvmeFat32Server_Main
make_ld input.ld m12_InputManager_Main
make_ld shell.ld m12_Shell_Main
make_ld hello.ld m12_Hello_Main
make_ld echo.ld m12_Echo_Main
make_ld info.ld m12_Info_Main
make_ld test.ld m12_Test_Main
make_ld ctest.ld m12_CompilerTestMain_Main
make_ld threadt.ld m12_ThreadProgram_Main
make_ld cat.ld m12_Cat_Main
make_ld ls.ld m12_Ls_Main
make_ld mkdir.ld m12_Mkdir_Main
make_ld rm.ld m12_Rm_Main
make_ld cp.ld m12_Cp_Main
link_user_program user.elf m12_Init_Main user.ld
link_user_program fb.elf m12_Framebuffer_Main fb.ld
link_user_program keyboard.elf m12_Keyboard_Main keyboard.ld
link_user_program xhci.elf m12_xHCI_Main xhci.ld
link_user_program pci.elf m12_PCIManager_Main pci.ld
link_user_program vfs.elf m12_VFSServer_Main vfs.ld libuser_vfs.a
link_user_program block.elf m12_BlockServer_Main block.ld
link_user_program fat32.elf m12_Fat32Server_Main fat32.ld
link_user_program ramfs.elf m12_RamFsServer_Main ramfs.ld
link_user_program ahcisrv.elf m12_AHCIServer_Main ahcisrv.ld
link_user_program ahci.elf m12_AHCIDriver_Main ahci.ld
link_user_program nvmesrv.elf m12_NVMeServer_Main nvmesrv.ld
link_user_program nvme.elf m12_NVMeDriver_Main nvme.ld
link_user_program usbdisk.elf m12_UsbDiskServer_Main usbdisk.ld
link_user_program satablk.elf m12_SataBlockServer_Main satablk.ld
link_user_program satafat.elf m12_SataFat32Server_Main satafat.ld
link_user_program nvmeblk.elf m12_NvmeBlockServer_Main nvmeblk.ld
link_user_program nvmefat.elf m12_NvmeFat32Server_Main nvmefat.ld
link_user_program input.elf m12_InputManager_Main input.ld
link_user_program shell.elf m12_Shell_Main shell.ld
link_user_program hello.elf m12_Hello_Main hello.ld
link_user_program echo.elf m12_Echo_Main echo.ld
link_user_program info.elf m12_Info_Main info.ld
link_user_program test.elf m12_Test_Main test.ld
# Layer 2 of the compiler tests: linking the shared suites (compiler/CompilerTests.Host)
# into their own ELF must succeed. Layer 3 runs it: `test compiler`.
link_user_program ctest.elf m12_CompilerTestMain_Main ctest.ld
# C# threads: the collector with several, how a program ends (`test threads`)
link_user_program threadt.elf m12_ThreadProgram_Main threadt.ld
# Optimizer ON/OFF equivalence: the same user DLL compiled with -O0
# (asm/user_o0 - see Check-Deterministic.ps1 / the launcher) linked into
# ctest0.elf. `test opt` in M12 runs it next to ctest.elf (-O1) and
# compares their whole output byte for byte. Assembled in parallel: this is a
# second full copy of the user code. Only ctest0's dependency closure is
# linked (archive extraction, as above).
if [ -d user_o0 ]; then
    echo "    + assembling user_o0 (-O0) for ctest0.elf ..."
    rm -f gen_o0_*.o
    printf '%s\n' user_o0/m12_*.asm | xargs -P "$(nproc 2>/dev/null || echo 4)" -n 32 \
        sh -c 'for f; do b=${f##*/}; nasm -f elf64 "$f" -o "gen_o0_${b%.asm}.o" || exit 1; done' _
    make_lib libuser_o0.a user_gc_runtime.o $GC_O gen_o0_*.o
    link_user_program ctest0.elf m12_CompilerTestMain_Main ctest.ld libuser_o0.a
    link_wait
    echo "    /bin/ctest0   <- ctest0.elf ($(wc -c < ctest0.elf) bytes) [same suites, optimizer off: -O0]"
else
    echo "    (no user_o0: BIN/CTEST0.ELF not built; test opt = SKIP)"
fi
link_user_program cat.elf m12_Cat_Main cat.ld
link_user_program ls.elf m12_Ls_Main ls.ld
link_user_program mkdir.elf m12_Mkdir_Main mkdir.ld
link_user_program rm.elf m12_Rm_Main rm.ld
link_user_program cp.elf m12_Cp_Main cp.ld
link_wait
# LALT.ELF: the LAL's own test (os/M12.User/Lal, NASM, no C
# runtime) - linked the way a C program is: GNU ld's default layout at the
# user image base, headers inside the first PT_LOAD (AT_PHDR), entry _start.
if [ -f user/laltest.asm ]; then
    mkdir -p lal                     # its own folder: the kernel link takes every ./*.o
    nasm -f elf64 user/laltest.asm -o lal/laltest.o
    ld -static -nostdlib -e _start -Ttext-segment=$USER_IMAGE_BASE -z max-page-size=4096 -z noexecstack -o lalt.elf lal/laltest.o
    echo "    /bin/lalt    <- lalt.elf ($(wc -c < lalt.elf) bytes) [LAL: syscall + SysV stack]"
fi
# HELLOC.ELF: a C program on static glibc (toolchain/m12-cc) - only when the
# host has gcc + libc6-dev (libc.a); docs/EN/Toolchain.md. The wrapper runs
# through bash with CR stripped (a copy from Windows has CRLF and no x bit).
# With gcc + libc.a present, a C file that does not build fails the build:
# a silent skip would let `test helloc` report SKIP for a broken toolchain.
if [ -f toolchain/hello.c ] && command -v gcc >/dev/null 2>&1 && [ -f "$(gcc -print-file-name=libc.a)" ]; then
    tr -d '\r' < toolchain/m12-cc > m12-cc.sh
    M12_IMAGE_BASE=$USER_IMAGE_BASE bash m12-cc.sh -O2 -o helloc.elf toolchain/hello.c || { echo "Error: toolchain/hello.c did not build"; exit 1; }
    echo "    /bin/helloc  <- helloc.elf ($(wc -c < helloc.elf) bytes) [C + static glibc]"
    M12_IMAGE_BASE=$USER_IMAGE_BASE bash m12-cc.sh -O2 -o cstress.elf toolchain/cstress.c || { echo "Error: toolchain/cstress.c did not build"; exit 1; }
    echo "    /bin/cstress <- cstress.elf ($(wc -c < cstress.elf) bytes) [C + static glibc: stress]"
    M12_IMAGE_BASE=$USER_IMAGE_BASE bash m12-cc.sh -O2 -o csig.elf toolchain/csig.c || { echo "Error: toolchain/csig.c did not build"; exit 1; }
    echo "    /bin/csig    <- csig.elf ($(wc -c < csig.elf) bytes) [C + static glibc: signal ABI + process lifecycle]"
    M12_IMAGE_BASE=$USER_IMAGE_BASE bash m12-cc.sh -O2 -pthread -o cthread.elf toolchain/cthread.c || { echo "Error: toolchain/cthread.c did not build"; exit 1; }
    echo "    /bin/cthread <- cthread.elf ($(wc -c < cthread.elf) bytes) [C + static glibc: pthreads, futex]"
    M12_IMAGE_BASE=$USER_IMAGE_BASE bash m12-cc.sh -O2 -pthread -o cmap.elf toolchain/cmap.c || { echo "Error: toolchain/cmap.c did not build"; exit 1; }
    echo "    /bin/cmap    <- cmap.elf ($(wc -c < cmap.elf) bytes) [C + static glibc: MAP_SHARED, page cache]"
    M12_IMAGE_BASE=$USER_IMAGE_BASE bash m12-cc.sh -O2 -o cspawn.elf toolchain/cspawn.c || { echo "Error: toolchain/cspawn.c did not build"; exit 1; }
    echo "    /bin/cspawn  <- cspawn.elf ($(wc -c < cspawn.elf) bytes) [C + static glibc: /dev nodes, vfork/posix_spawn, rusage, big memory + image, TMPDIR]"
    # Dynamic linking (`test cdyn`): a PIE linked against libc.so.6, libm.so.6
    # and two of our own shared libraries; at run time the REAL glibc
    # dynamic linker (its PT_INTERP) maps and relocates them. Plus a
    # static-pie program (ET_DYN, no interpreter). The host's ld.so / libc /
    # libm go onto the disk at their standard paths below.
    if [ -f "$(gcc -print-file-name=libc.so)" ]; then
        dynf="-O2 -Wl,-z,max-page-size=4096 -Wl,--build-id=none"
        gcc $dynf -fPIC -shared -o libm12b.so toolchain/m12libb.c \
            && gcc $dynf -fPIC -shared -o libm12a.so toolchain/m12liba.c -L. -lm12b \
            && gcc $dynf -fPIC -shared -o libm12dl.so toolchain/m12libdl.c \
            && gcc $dynf -fPIE -pie -o cdyn.elf toolchain/cdyn.c -L. -lm12a -lm12b -lm -pthread \
            && gcc $dynf -static-pie -o cspie.elf toolchain/cspie.c \
            || { echo "Error: the dynamic-linking test programs did not build"; exit 1; }
        echo "    /bin/cdyn    <- cdyn.elf ($(wc -c < cdyn.elf) bytes) [C, dynamic: ld.so + libc.so.6 + own DSOs]"
        echo "    /bin/cspie   <- cspie.elf ($(wc -c < cspie.elf) bytes) [C, static-pie]"
    fi
else
    echo "    (no gcc + static glibc on this host: BIN/HELLOC.ELF not built; test helloc = SKIP)"
fi
# The M12 toolchain (x86_64-pc-linux-m12: binutils + GCC + M12's own glibc,
# toolchain/gnu/build-gnu.sh) and GNU coreutils built with it, if present
# (M12_GNU, default ~/m12-gnu): CGNU.ELF (`test gnu`) is compiled here by
# that toolchain; M12's ld.so + libraries, the dynamic coreutils and a
# static subset go onto the disk below. Without it `test gnu` = SKIP.
M12_GNU=${M12_GNU:-$HOME/m12-gnu}
GNU_T=x86_64-pc-linux-m12
GNU_STATIC="echo seq sort factor sha256sum cat head true false yes rm mkdir cp ls"
# every dynamic coreutils program (but "[", which FAT cannot name), else the old list
GNU_DYN=$(ls "$M12_GNU/coreutils/dyn/usr/bin" 2>/dev/null | grep -v '^\[$' | tr '\n' ' ')
[ -n "$GNU_DYN" ] || GNU_DYN="$GNU_STATIC printf expr basename dirname uniq wc tr cut od tail md5sum date env sleep nproc uname mv stat tee rmdir"
if [ -x "$M12_GNU/tools/bin/$GNU_T-gcc" ] && [ -x "$M12_GNU/coreutils/dyn/usr/bin/ls" ] && [ -x "$M12_GNU/coreutils/static/usr/bin/ls" ]; then
    "$M12_GNU/tools/bin/$GNU_T-gcc" -O2 -Wl,--build-id=none -o cgnu.elf toolchain/cgnu.c \
        || { echo "Error: toolchain/cgnu.c did not build with the M12 toolchain"; exit 1; }
    echo "    /bin/cgnu    <- cgnu.elf ($(wc -c < cgnu.elf) bytes) [C, M12 toolchain: dynamic, M12's ld.so]"
    # sockets (docs/EN/Sockets.md): `test sock`
    "$M12_GNU/tools/bin/$GNU_T-gcc" -O2 -Wl,--build-id=none -o csock.elf toolchain/csock.c \
        || { echo "Error: toolchain/csock.c did not build with the M12 toolchain"; exit 1; }
    echo "    /bin/csock   <- csock.elf ($(wc -c < csock.elf) bytes) [C sockets, M12 toolchain]"
    # the libc / TLS / pthread / signal / mapping suites once more, built by the
    # M12 toolchain against M12's own glibc (dynamic, M12's ld.so): `test glibcm`
    for t in cthread csig cmap; do
        "$M12_GNU/tools/bin/$GNU_T-gcc" -O2 -pthread -Wl,--build-id=none -o ${t}m.elf toolchain/$t.c \
            || { echo "Error: toolchain/$t.c did not build with the M12 toolchain"; exit 1; }
    done
    echo "    /bin/cthreadm, csigm, cmapm <- the same suites on M12's glibc (dynamic)"
    rm -rf gnu && mkdir -p gnu/bin gnu/static gnu/lib64
    for p in $GNU_DYN; do
        "$M12_GNU/tools/bin/$GNU_T-strip" -o gnu/bin/$p "$M12_GNU/coreutils/dyn/usr/bin/$p"
    done
    for p in $GNU_STATIC; do
        "$M12_GNU/tools/bin/$GNU_T-strip" -o gnu/static/$p "$M12_GNU/coreutils/static/usr/bin/$p"
    done
    # every library the dynamic programs need (DT_NEEDED), from M12's sysroot
    for lib in ld-m12-x86-64.so.1 $( "$M12_GNU/tools/bin/$GNU_T-readelf" -d gnu/bin/* cgnu.elf cthreadm.elf csigm.elf cmapm.elf \
            | sed -n 's/.*Shared library: \[\(.*\)\]/\1/p' | sort -u ); do
        src=$(readlink -f "$M12_GNU/sysroot/lib64/$lib")
        [ -f "$src" ] || { echo "Error: $lib is not in $M12_GNU/sysroot/lib64"; exit 1; }
        "$M12_GNU/tools/bin/$GNU_T-strip" --strip-debug -o gnu/lib64/$lib "$src"
    done
    # libgcc_s.so.1 is dlopen()ed, not DT_NEEDED: glibc loads it for unwinding
    # (pthread_exit / pthread_cancel - "libgcc_s.so.1 must be installed",
    # abort, `test glibcm` cthreadm). GCC installs it beside its tools.
    gcc_s=$(readlink -f "$M12_GNU/tools/$GNU_T/lib64/libgcc_s.so.1")
    [ -f "$gcc_s" ] || { echo "Error: libgcc_s.so.1 is not in $M12_GNU/tools/$GNU_T/lib64"; exit 1; }
    "$M12_GNU/tools/bin/$GNU_T-strip" --strip-debug -o gnu/lib64/libgcc_s.so.1 "$gcc_s"
    echo "    /usr/bin <- $(echo $GNU_DYN | wc -w) dynamic coreutils ($(cat gnu/bin/* | wc -c) bytes), /usr/static <- $(echo $GNU_STATIC | wc -w) static ($(cat gnu/static/* | wc -c) bytes), /lib64 <- $(ls gnu/lib64 | tr '\n' ' ')"
else
    echo "    (no M12 toolchain + coreutils in $M12_GNU: BIN/CGNU.ELF not built; test gnu = SKIP - toolchain/gnu/build-gnu.sh)"
fi
# The native toolchain (build-gnu.sh stages binutils-native, gcc-native:
# static binutils + GCC that run ON M12) goes onto the disk as a normal
# /usr tree: gcc/cpp and binutils in /usr/bin, cc1/collect2 in
# /usr/libexec/gcc, GCC's headers + crt*.o + libgcc in /usr/lib/gcc, glibc's
# headers in /usr/include and its startup files / libraries in /usr/lib.
# CCC.ELF (`test cc`) compiles and runs programs with it.
GNU_V=15.1.0
GNU_CCBIN="as ld ar ranlib nm objdump objcopy readelf strip size strings"
GNU_GLIBC_LIBS="crt1.o crti.o crtn.o Scrt1.o rcrt1.o libc.a libc.so libc_nonshared.a libm.a libm.so libm-2.43.a libmvec.a libmvec.so libpthread.a libdl.a librt.a libutil.a"
if [ -f cgnu.elf ] && [ -x "$M12_GNU/native.gcc/usr/bin/gcc" ] && [ -x "$M12_GNU/native.binutils/usr/bin/as" ]; then
    S="$M12_GNU/tools/bin/$GNU_T-strip"
    "$M12_GNU/tools/bin/$GNU_T-gcc" -O2 -Wl,--build-id=none -o ccc.elf toolchain/ccc.c \
        || { echo "Error: toolchain/ccc.c did not build with the M12 toolchain"; exit 1; }
    C=gnu/cc/usr
    rm -rf gnu/cc
    mkdir -p $C/bin $C/libexec/gcc/$GNU_T/$GNU_V $C/lib/gcc/$GNU_T/$GNU_V $C/include
    for p in gcc cpp; do "$S" -o $C/bin/$p "$M12_GNU/native.gcc/usr/bin/$p"; done
    for p in $GNU_CCBIN; do "$S" -o $C/bin/$p "$M12_GNU/native.binutils/usr/bin/$p"; done
    for p in cc1 collect2; do "$S" -o $C/libexec/gcc/$GNU_T/$GNU_V/$p "$M12_GNU/native.gcc/usr/libexec/gcc/$GNU_T/$GNU_V/$p"; done
    cp -r "$M12_GNU/native.gcc/usr/lib/gcc/$GNU_T/$GNU_V/include" "$M12_GNU/native.gcc/usr/lib/gcc/$GNU_T/$GNU_V/include-fixed" \
        $C/lib/gcc/$GNU_T/$GNU_V/
    # libgcc and GCC's startup files: the cross build's (same GCC, same configuration)
    # (strip -D: no build time in the .a files, two builds are identical)
    for f in crtbegin.o crtbeginS.o crtbeginT.o crtend.o crtendS.o libgcc.a libgcc_eh.a; do
        "$S" -D --strip-debug -o $C/lib/gcc/$GNU_T/$GNU_V/$f "$M12_GNU/tools/lib/gcc/$GNU_T/$GNU_V/$f"
    done
    # libgcc_s for linking (the .so.1 itself is in /lib64, see gnu/lib64)
    "$S" --strip-debug -o $C/lib/libgcc_s.so "$(readlink -f "$M12_GNU/tools/$GNU_T/lib64/libgcc_s.so.1")"
    for f in $GNU_GLIBC_LIBS; do
        src=$(readlink -f "$M12_GNU/sysroot/usr/lib/$f")
        [ -f "$src" ] || { echo "Error: $f is not in $M12_GNU/sysroot/usr/lib"; exit 1; }
        case "$f" in
            *.a|*.o) "$S" -D --strip-debug -o $C/lib/$f "$src" 2>/dev/null || cp "$src" $C/lib/$f ;;
            *) cp "$src" $C/lib/$f ;;   # libc.so / libm.so / libmvec.so: linker scripts
        esac
    done
    for lib in libm.so.6 libmvec.so.1; do
        "$S" --strip-debug -o gnu/lib64/$lib "$(readlink -f "$M12_GNU/sysroot/lib64/$lib")"
    done
    # glibc's headers + the Linux UAPI headers - without netfilter, whose
    # names differ only in case (xt_MARK.h / xt_mark.h): FAT32 is
    # case-insensitive, and nothing outside netfilter code includes them
    cp -r "$M12_GNU/sysroot/usr/include/." $C/include/
    rm -rf $C/include/linux/netfilter $C/include/linux/netfilter_ipv4 $C/include/linux/netfilter_ipv6 \
        $C/include/linux/netfilter_bridge $C/include/linux/netfilter_arp
    # grep, sed, gawk, findutils, diffutils, tar, gzip (static; their shell
    # scripts - gunzip, zcat, egrep, ... - as they are) into /usr/bin
    if [ -d "$M12_GNU/tools-gnu/usr/bin" ]; then
        for f in "$M12_GNU/tools-gnu/usr/bin/"*; do
            b=$(basename "$f")
            "$S" -o $C/bin/$b "$f" 2>/dev/null || cp -L "$f" $C/bin/$b
        done
        echo "    /usr/bin <- $(ls "$M12_GNU/tools-gnu/usr/bin" | wc -l) programs of grep sed gawk findutils diffutils tar gzip"
    fi
    # GNU make in /usr/bin and bash as /bin/bash and /bin/sh (image step),
    # both static (build-gnu.sh stages bash, make), + BIN/CBM.ELF (test bash)
    rm -f bash.elf cbm.elf
    if [ -x "$M12_GNU/make/usr/bin/make" ] && [ -x "$M12_GNU/bash/usr/bin/bash" ]; then
        "$S" -o $C/bin/make "$M12_GNU/make/usr/bin/make"
        "$S" -o bash.elf "$M12_GNU/bash/usr/bin/bash"
        "$M12_GNU/tools/bin/$GNU_T-gcc" -O2 -Wl,--build-id=none -o cbm.elf toolchain/cbm.c \
            || { echo "Error: toolchain/cbm.c did not build with the M12 toolchain"; exit 1; }
        echo "    /bin/bash = /bin/sh <- bash 5.2 ($(wc -c < bash.elf) bytes), /usr/bin/make <- make 4.4, /bin/cbm <- cbm.elf"
    fi
    # the network (toolchain/net, docs/EN/Network.md), static, both started by
    # the PCI manager: SRV/NET.ELF - the stack (lwIP 2.2 + the sockets'
    # protocol side) - and DRV/E1000.ELF - the e1000 driver; frames between
    # them in the shared rings of netdrv.h
    rm -f net.elf e1000.elf
    LWIP="$M12_GNU/src/lwip-2.2.0/src"
    if [ -d "$LWIP/core" ] && [ -f toolchain/net/netd.c ]; then
        "$M12_GNU/tools/bin/$GNU_T-gcc" -O2 -static -Wl,--build-id=none -I toolchain/net -I "$LWIP/include" \
            -o net.elf toolchain/net/netd.c toolchain/net/sock.c "$LWIP"/core/*.c "$LWIP"/core/ipv4/*.c "$LWIP"/netif/ethernet.c \
            || { echo "Error: toolchain/net (netd) did not build with the M12 toolchain"; exit 1; }
        "$S" net.elf
        "$M12_GNU/tools/bin/$GNU_T-gcc" -O2 -static -Wl,--build-id=none -I toolchain/net \
            -o e1000.elf toolchain/net/e1000d.c toolchain/net/e1000.c \
            || { echo "Error: toolchain/net (the e1000 driver) did not build with the M12 toolchain"; exit 1; }
        "$S" e1000.elf
        echo "    /srv/net <- net.elf (the stack: lwIP 2.2 + sockets, $(wc -c < net.elf) bytes); /drv/e1000 <- e1000.elf ($(wc -c < e1000.elf) bytes)"
    fi
    dups=$(cd gnu/cc && find . | tr 'A-Z' 'a-z' | sort | uniq -d)
    [ -z "$dups" ] || { echo "Error: names that differ only in case (FAT32): $dups"; exit 1; }
    echo "    /bin/ccc <- ccc.elf; /usr <- native gcc $GNU_V + binutils 2.44 + glibc headers/libraries ($(du -sm gnu/cc | cut -f1) MB, $(find gnu/cc -type f | wc -l) files)"
else
    echo "    (no native toolchain in $M12_GNU/native.*: BIN/CCC.ELF not built; test cc = SKIP - build-gnu.sh stages gcc-native, binutils-native)"
    rm -f ccc.elf
fi
echo "    /bin/init     <- user.elf ($(wc -c < user.elf) bytes) [boot module]"
echo "    /drv/fb       <- fb.elf ($(wc -c < fb.elf) bytes)"
echo "    /drv/keyboard <- keyboard.elf ($(wc -c < keyboard.elf) bytes)"
echo "    /drv/xhci     <- xhci.elf ($(wc -c < xhci.elf) bytes) [boot module 10]"
echo "    /srv/vfs      <- vfs.elf ($(wc -c < vfs.elf) bytes) [boot module 1]"
echo "    /srv/block    <- block.elf ($(wc -c < block.elf) bytes) [boot module 3]"
echo "    /srv/fat32    <- fat32.elf ($(wc -c < fat32.elf) bytes) [boot module 4]"
echo "    /srv/ramfs    <- ramfs.elf ($(wc -c < ramfs.elf) bytes) [boot module 5]"
echo "    /srv/ahci     <- ahcisrv.elf ($(wc -c < ahcisrv.elf) bytes) [boot module 2]"
echo "    /drv/ahci     <- ahci.elf ($(wc -c < ahci.elf) bytes) [boot module 6]"
echo "    /srv/nvme     <- nvmesrv.elf ($(wc -c < nvmesrv.elf) bytes) [boot module 7]"
echo "    /drv/nvme     <- nvme.elf ($(wc -c < nvme.elf) bytes) [boot module 8]"
echo "    /srv/usbdisk  <- usbdisk.elf ($(wc -c < usbdisk.elf) bytes) [boot module 9]"
echo "    /srv/satablk  <- satablk.elf ($(wc -c < satablk.elf) bytes) [boot module 11]"
echo "    /srv/satafat  <- satafat.elf ($(wc -c < satafat.elf) bytes) [boot module 12]"
echo "    /srv/nvmeblk  <- nvmeblk.elf ($(wc -c < nvmeblk.elf) bytes) [boot module 13]"
echo "    /srv/nvmefat  <- nvmefat.elf ($(wc -c < nvmefat.elf) bytes) [boot module 14]"
echo "    /srv/input    <- input.elf ($(wc -c < input.elf) bytes)"
echo "    /bin/shell    <- shell.elf ($(wc -c < shell.elf) bytes)"
echo "    /bin/hello    <- hello.elf ($(wc -c < hello.elf) bytes)"
echo "    /bin/echo     <- echo.elf ($(wc -c < echo.elf) bytes)"
echo "    /bin/info     <- info.elf ($(wc -c < info.elf) bytes)"
echo "    /bin/test     <- test.elf ($(wc -c < test.elf) bytes) [all userland tests + their helper child]"
echo "    /bin/ctest    <- ctest.elf ($(wc -c < ctest.elf) bytes) [compiler-correctness suites, layer 3]"
echo "    /bin/threadt  <- threadt.elf ($(wc -c < threadt.elf) bytes) [test threads]"
echo "    /bin/cat     <- cat.elf ($(wc -c < cat.elf) bytes)"
echo "    /bin/ls      <- ls.elf ($(wc -c < ls.elf) bytes)"
echo "    /bin/mkdir  <- mkdir.elf ($(wc -c < mkdir.elf) bytes)"
echo "    /bin/rm     <- rm.elf ($(wc -c < rm.elf) bytes)"
echo "    /bin/cp     <- cp.elf ($(wc -c < cp.elf) bytes)"

echo "[4/4] Linking kernel (NO gen_user_all — cut hybrid)..."
KERNEL_O=""
for f in *.o; do
    [ -e "$f" ] || continue
    case "$f" in
        gen_user_*.o|gen_o0_*.o|user_sys.o|gen_user_all.o|user_gc_runtime.o|user_gc_runtime_vfs.o|user_gc_runtime_low.o) continue ;;   # gen_o0_*: -O0 user code for ctest0
        *) KERNEL_O="$KERNEL_O $f" ;;
    esac
done
# the kernel link address is the ABI contract's KERNEL_LOAD_ADDR
sed -e "s/@KERNEL_LOAD_ADDR@/$KERNEL_LOAD_ADDR/" -e "s/@KERNEL_HEAP_BASE@/$KERNEL_HEAP_BASE/" linker.ld > kernel.gen.ld
ld -n --gc-sections -T kernel.gen.ld -o M12.bin $KERNEL_O
# The Magnos EFI loader (\EFI\BOOT\BOOTX64.EFI; the only boot path:
# no BIOS, no GRUB): a UEFI application that enters the kernel
# in 64-bit long mode (boot.asm _start) with the boot information in the
# Multiboot2 tag format. C# (os/M12.Boot):
# boot/ holds what M12AOT --target magnos-efi
# made of M12.Boot.dll - all of the loader, its entry efi_main
# too ([UnmanagedCallersOnly]). Assembled in boot/ (never a
# top-level *.o: those are the kernel's) and linked straight to PE32+ by
# GNU ld's i386pep emulation; position independent (RIP-relative code,
# 64-bit data addresses -> PE base relocations): the firmware may load it
# anywhere; --no-insert-timestamp: the same bytes every build. Without
# i386pep: no bootable disk - an error.
[ ! -f boot/efi.asm ] || { echo "Error: boot/efi.asm is a file of an older build (the loader has no hand-written assembly): Bootstrapper, Delete Bin, then Compile again"; exit 1; }
[ -f boot/m12_Loader_Main.asm ] || { echo "Error: boot/m12_Loader_Main.asm missing (M12AOT --target magnos-efi M12.Boot.dll -o asm/boot)"; exit 1; }
ld -V 2>/dev/null | grep -qw i386pep || { echo "Error: this ld has no i386pep emulation (PE32+) - the EFI loader cannot be linked (GNU binutils for x86-64 Linux has it)"; exit 1; }
for f in boot/*.asm; do
    nasm -f elf64 "$f" -o "${f%.asm}.o" || { echo "Error: the EFI loader did not assemble ($f)"; exit 1; }
done
# position independent: no 32-bit absolute address anywhere (PE has no base
# relocation for one - it would point into the link-time image)
if objdump -r boot/*.o | grep -qE 'R_X86_64_(32|32S|16|8) '; then
    echo "Error: the EFI loader has 32-bit absolute relocations:"; objdump -r boot/*.o | grep -E 'R_X86_64_(32|32S|16|8) ' | head -5; exit 1
fi
# first one object of what efi_main reaches (the runtime routines and corlib
# descriptors no code of the loader names stay out: ld drops sections only
# among ELF objects); -s: no COFF symbol table (the firmware never loads it)
ld -r --gc-sections -e efi_main -o boot/loader.rel boot/*.o || { echo "Error: the EFI loader did not link (one object)"; exit 1; }
ld -m i386pep --subsystem 10 -e efi_main --image-base 0x10000000 --enable-reloc-section --dynamicbase \
    --no-insert-timestamp -nostdlib -s -o magnosx64.efi boot/loader.rel \
    || { echo "Error: the EFI loader did not link"; exit 1; }
echo "    EFI loader: magnosx64.efi ($(stat -c %s magnosx64.efi) bytes, C#)"
# verify no user shell symbol in kernel
if nm M12.bin 2>/dev/null | grep -q 'm12_Shell_Main'; then
    echo "WARNING: m12_Shell_Main still in kernel image"
else
    echo "    OK: no Shell_Main in kernel"
fi
# Hand-written intrinsics the C# side only declares (their C# bodies throw):
# each must be defined exactly once, by its .asm object - never by a
# generated gen_*.o (a lost intrinsic binding would make the call reach a
# compiled stub instead). The FS base ones are what LAL TLS stands on.
for sym in m12_Process_SetFsBase m12_Process_GetFsBase m12_Process_LoadFsBase; do
    defs=$(nm -A $KERNEL_O 2>/dev/null | grep -c " T $sym\$")
    owner=$(nm -A $KERNEL_O 2>/dev/null | grep " T $sym\$" | cut -d: -f1)
    if [ "$defs" != 1 ] || [ "$owner" != "process.o" ]; then
        echo "Error: intrinsic $sym defined $defs time(s), by '$owner' (must be process.o once)"
        exit 1
    fi
done
echo "    OK: FS-base intrinsics bound to process.o"

# Reproducibility check (build/Check-Deterministic.ps1) stops here: it
# compares kernel, user ELFs, runtime objects and generated assembly; the
# disk.img embeds timestamps and is not part of that contract.
source_stamp > "$LINKED"
fi          # ---- M12_IMAGE_ONLY ----
if [ "${M12_SKIP_IMAGE:-0}" = "1" ]; then
    echo "M12_SKIP_IMAGE=1: stopping after link (no disk.img)"
    exit 0
fi

# ---- Bootable hard disk image (no ISO / CD-ROM) ----
# QEMU boots from disk.img alone, on UEFI firmware (OVMF) - Magnos is UEFI
# only: no BIOS boot, no GRUB. Layout (512-byte
# sectors; GPT):
#   LBA 0                protective MBR: one entry of type 0xEE over the disk,
#                        not active (no boot code), 55AA
#   LBA 1                the GPT header; LBA 2 .. 33 its 128 entries
#   LBA 2048 .. end-34   partition 1: EFI System Partition (C12A7328-F81F-
#                        11D2-BA4B-00A0C93EC93B) - the Magnos volume, FAT32
#                        (BPB at partition LBA 0, HiddSec = 2048)
#   the last 33 LBAs     the entries' copy and the backup GPT header
# Disk and partition GUIDs fixed (4D313221-...): the same bytes every build.
# Inside the volume:
#   EFI/BOOT/BOOTX64.EFI (the Magnos EFI loader - the removable-media path
#   every UEFI firmware boots), BOOT/MAGNOS.CFG (its list: the kernel and the
#   boot modules), BOOT/M12.BIN, BOOT/USER.ELF (init, boot module 0),
#   BIN/*.ELF, SRV/*.ELF, DRV/*.ELF, USR, FUZZ/*, README.TXT, M12JRNL.SYS (kernel).
# Magnos finds the volume itself: SRV/BLOCK.ELF reads the MBR - a protective
# one: the GPT (FS/Gpt.cs, checked; the backup header when the primary fails)
# - and addresses the FAT32 partition (Servers/BlockServer.cs), so nothing here is shared
# with C# as a literal.
# Everything is done with plain file tools (sfdisk, mtools image@@offset,
# dd) - no loop device, no mount, no sudo.
# disk.img is persistent (updated in place, recreated only when its layout is
# wrong) and run.sh boots it from the source directory: it is borrowed into
# the build directory for this section and moved back on exit (on_exit, also
# after a failure).
if [ -f "$SRC_DIR/disk.img" ]; then mv -f "$SRC_DIR/disk.img" disk.img; fi
IMG_IN_BUILD=1
DISK_SECTORS=1048576                     # 512 MiB
PART_START=2048                          # 1 MiB alignment
PART_SECTORS=$((DISK_SECTORS - PART_START - 33))   # to the last usable LBA (the backup GPT after it)
IMG="disk.img@@$((PART_START * 512))"    # mtools: the FAT32 volume inside disk.img

for tool in sfdisk mformat mcopy mmd mdel minfo mshowfat dd od; do
    if ! command -v $tool >/dev/null 2>&1; then
        echo "Error: $tool not found (sudo apt install -y fdisk mtools)"
        exit 1
    fi
done

# The image is kept across builds (files the OS wrote survive a rebuild);
# it is only (re)created when missing or not in this layout - e.g. an older
# build's 40M superfloppy (FAT32 at LBA 0, no partition table).
disk_layout_ok() {
    [ -f disk.img ] || return 1
    [ "$(stat -c%s disk.img)" = "$((DISK_SECTORS * 512))" ] || return 1
    [ "$(od -An -tx1 -j510 -N2 disk.img | tr -d ' \n')" = "55aa" ] || return 1
    # GPT: the protective MBR's entry (not active: a disk with GRUB's BIOS boot
    # code is recreated), the header's signature,
    # partition 1's LBAs, no partition 2 (a BIOS boot partition's layout)
    [ "$(od -An -tx1 -j446 -N1 disk.img | tr -d ' \n')" = "00" ] || return 1
    [ "$(od -An -tx1 -j450 -N1 disk.img | tr -d ' \n')" = "ee" ] || return 1
    [ "$(od -An -c -j512 -N8 disk.img | tr -d ' \n')" = "EFIPART" ] || return 1
    [ "$(od -An -tu8 -j$((1024 + 32)) -N8 disk.img | tr -d ' \n')" = "$PART_START" ] || return 1
    [ "$(od -An -tu8 -j$((1024 + 40)) -N8 disk.img | tr -d ' \n')" = "$((PART_START + PART_SECTORS - 1))" ] || return 1
    [ "$(od -An -tu8 -j$((1024 + 128 + 32)) -N8 disk.img | tr -d ' \n')" = "0" ] || return 1
    minfo -i "$IMG" :: 2>/dev/null | grep -q 'disk type="FAT32' || return 1
    # 8 sectors (4 KB) a cluster - see mformat below
    [ "$(od -An -tu1 -j$((PART_START * 512 + 13)) -N1 disk.img | tr -d ' \n')" = "8" ] || return 1
}
if ! disk_layout_ok; then
    [ -f disk.img ] && echo "    disk.img is not this layout (an MBR one, a superfloppy?) - recreating"
    echo "    creating disk.img (512M: GPT - EFI System Partition (FAT32) at LBA $PART_START)"
    rm -f disk.img
    truncate -s $((DISK_SECTORS * 512)) disk.img
    # fixed disk and partition GUIDs and FAT serial: the same layout bytes every time
    printf 'label: gpt\nlabel-id: 4D313221-0000-4000-8000-4D61676E6F73\nunit: sectors\n%s\n' \
        "start=$PART_START, size=$PART_SECTORS, type=C12A7328-F81F-11D2-BA4B-00A0C93EC93B, uuid=4D313221-0001-4000-8000-4D61676E6F73, name=\"Magnos\"" \
        | sfdisk --quiet --no-reread --no-tell-kernel disk.img || { echo "Error: sfdisk (GPT) failed"; exit 1; }
    # -H: hidden sectors (= partition start) in the BPB; -T: volume size.
    # -c 8: 4 KB clusters, ~131000 of them (FAT32.cs needs >= 65525 and reads
    # secPerClus from the BPB; -s/-h here are the CHS geometry, NOT cluster
    # size). With 1 sector a cluster (as the 48M image had) 512M is ~1M
    # clusters: whole-FAT scans (fsck, crashfs) ran past the FAT server's
    # RPC deadline and it was restarted mid-check.
    mformat -i "$IMG" -F -c 8 -v M12DISK -N 4d313221 -H $PART_START -T $PART_SECTORS -h 64 -s 32 ::
    disk_layout_ok || { echo "Error: freshly created disk.img fails the layout check"; exit 1; }
fi

# M12's FAT32 journal (M12JRNL.SYS, os/M12.User/FS/Block.cs) keeps its last
# commit record committed: every mount replays it (idempotent - the same
# sectors written again). But this build changes the volume from outside
# (mtools below): the next boot would write that record's old FAT and directory
# sectors back over the new ones - a file's chain cut, clusters lost
# (BOOT/M12.BIN broken, 519 clusters lost, so fsck, crashfs, fserr
# and vfscontract failed - every one first wants a clean volume). So a committed
# record is applied here first, exactly as the mount would apply it (only with
# a valid checksum - Block.TxChecksum), and marked applied (state 0): the
# volume is then as M12 would see it after its mount, and nothing is replayed
# over what follows.
journal_settle() {
    local jc v rsv nfat fsz spc jl h magic state seq n sum s i home w ok
    jc=$(mshowfat -i "$IMG" ::/M12JRNL.SYS 2>/dev/null | sed -n 's/.*<\([0-9]*\).*/\1/p' | head -1)
    [ -n "$jc" ] || return 0                          # no journal (a fresh image)
    u() { od -An -tu"$2" -j$(( $1 )) -N"$2" disk.img | tr -d ' \n'; }
    v=$((PART_START * 512))
    rsv=$(u $((v + 14)) 2); nfat=$(u $((v + 16)) 1); fsz=$(u $((v + 36)) 4); spc=$(u $((v + 13)) 1)
    jl=$((rsv + nfat * fsz + (jc - 2) * spc))        # volume-relative (FAT32.ClusterToLba)
    h=$(( (PART_START + jl) * 512 ))
    magic=$(u $h 4); state=$(u $((h + 4)) 4); seq=$(u $((h + 8)) 4); n=$(u $((h + 12)) 4); sum=$(u $((h + 16)) 4)
    [ "$magic" = "$((0x4A32314D))" ] && [ "$state" = 1 ] || return 0   # nothing committed
    ok=1
    [ "$n" -ge 1 ] && [ "$n" -le 64 ] || ok=0
    s=$(( (seq * 31 + n) & 0xFFFFFFFF ))
    i=0
    while [ $ok = 1 ] && [ $i -lt "$n" ]; do
        home=$(u $((h + 20 + i * 4)) 4)
        if [ "$home" -le 0 ] || [ "$home" -ge $PART_SECTORS ] || { [ "$home" -ge $jl ] && [ "$home" -lt $((jl + 65)) ]; }; then
            ok=0
            break
        fi
        s=$(( (s * 31 + home) & 0xFFFFFFFF ))
        for w in $(od -An -tu4 -v -j$(( (PART_START + jl + 1 + i) * 512 )) -N512 disk.img); do
            s=$(( (s * 31 + w) & 0xFFFFFFFF ))
        done
        i=$((i + 1))
    done
    [ $ok = 1 ] && [ "$s" = "$sum" ] || ok=0
    if [ $ok = 1 ]; then
        i=0
        while [ $i -lt "$n" ]; do
            home=$(u $((h + 20 + i * 4)) 4)
            dd if=disk.img of=disk.img bs=512 skip=$((PART_START + jl + 1 + i)) seek=$((PART_START + home)) \
                count=1 conv=notrunc status=none
            i=$((i + 1))
        done
        echo "    disk.img: M12's committed journal record ($n sectors) applied before the image is changed"
    else
        echo "    disk.img: M12's journal record does not check out - not applied (as its mount would not)"
    fi
    printf '\000\000\000\000' | dd of=disk.img bs=1 seek=$((h + 4)) conv=notrunc status=none   # state 0: applied
}
journal_settle

echo "    GPT: FAT32 (EFI System Partition, partition 1): LBA $PART_START..$((PART_START + PART_SECTORS - 1))"

echo "Copying files to image"
sz=$(stat -c%s disk.img 2>/dev/null || echo 0)
if [ "$sz" -lt 33554432 ]; then
    echo "    ! disk.img is only $sz bytes (need >=33MB) -- skipping copy, see above"
else
    # mtools writes straight into the partition (image@@offset) -- no
    # mount/root/sudo needed, and FAT32.cs reads the on-disk BPB at boot
    # instead of assuming a fixed layout.
    # Boot files: the EFI loader, its list, the kernel + init.
    # mmd on an existing directory does not fail - it asks interactively
    # what to do about the name clash and hangs a build that has a
    # terminal on stdin. Create a directory only when it is missing.
    img_mkdir() {
        mdir -i "$IMG" "::$1" >/dev/null 2>&1 || mmd -i "$IMG" "::$1" </dev/null \
            || { echo "Error: mmd $1 failed"; exit 1; }
    }
    img_mkdir BOOT
    img_mkdir EFI
    img_mkdir EFI/BOOT
    # The loader's list (os/M12.Boot BootConfig.Parse): the kernel and its
    # command line, then the boot modules in order - module index = service id
    # (USER.ELF 0, VFS 1, ...; SyscallABI.inc SVC_*).
    cat > magnos.cfg << 'MAGNOSCFG'
# Magnos boot list - read by \EFI\BOOT\BOOTX64.EFI (the Magnos EFI loader).
#   kernel <path> <command line>
#   module <path>          (in order: the module index is the service id)
# root=: the FAT serial of the volume the loader was started from (XXXX-XXXX) -
# only the USB disk volume with it becomes Magnos's root (SRV/BLOCK.ELF; another
# stick with FAT32 is not). A $bootvol whose serial the loader cannot read stops
# the boot. Without root= at all: the first USB disk with FAT32.
# rtcoffset=: the hardware clock's offset from UTC in minutes (-1440 .. 1440),
# used when the firmware gives no time zone (EFI TimeZone 2047) and for the CMOS
# clock: 0 = the clock keeps UTC (Linux's default); a PC that keeps local time,
# e.g. +210 for UTC+3:30.
kernel /BOOT/M12.BIN root=$bootvol rtcoffset=0
module /BOOT/USER.ELF
module /SRV/VFS.ELF
module /SRV/AHCI.ELF
module /SRV/BLOCK.ELF
module /SRV/FAT32.ELF
module /SRV/RAMFS.ELF
module /DRV/AHCI.ELF
module /SRV/NVME.ELF
module /DRV/NVME.ELF
module /SRV/USBDISK.ELF
module /DRV/XHCI.ELF
module /SRV/SATABLK.ELF
module /SRV/SATAFAT.ELF
module /SRV/NVMEBLK.ELF
module /SRV/NVMEFAT.ELF
MAGNOSCFG
    for pair in M12.bin:BOOT/M12.BIN user.elf:BOOT/USER.ELF magnos.cfg:BOOT/MAGNOS.CFG magnosx64.efi:EFI/BOOT/BOOTX64.EFI; do
        src="${pair%%:*}"
        dst="${pair##*:}"
        mcopy -i "$IMG" -o "$src" "::$dst" || { echo "Error: mcopy $src -> $dst failed"; exit 1; }
        echo "    $src -> $dst"
    done
    rm -f magnos.cfg
    # rootfs layout (FAT 8.3): BIN/*  ~=  /bin/*, SRV/* servers, DRV/* drivers, DEV/ device nodes (VFS-made)
    img_mkdir BIN
    img_mkdir DEV
    img_mkdir SRV
    img_mkdir DRV
    img_mkdir USR
    # /VAR/TMP: the temporary directory on the FAT volume (TMPDIR - see
    # Process.StageDefaultEnv): directories, rename, delete and file sizes
    # the 8-file RamFS at /TMP has not got (a native GCC writes MBs there)
    img_mkdir VAR
    img_mkdir VAR/TMP
    # /HOME: the user's directory - the boot shell starts there (a C example
    # and how to compile it with M12's own GCC)
    img_mkdir HOME
    for f in hello.c readme.txt; do
        if [ -f "toolchain/home_$f" ]; then
            tr -d '\r' < "toolchain/home_$f" > "home_$f"
            mcopy -i "$IMG" -o "home_$f" "::HOME/$f" 2>mtools.err \
                || { echo "Error: mcopy toolchain/home_$f failed"; cat mtools.err; exit 1; }
            rm -f "home_$f"
            echo "    toolchain/home_$f -> HOME/$f"
        fi
    done
    # /etc: name resolution for glibc (docs/EN/Sockets.md) - QEMU's user network
    # answers DNS at 10.0.2.3; files first (localhost, this machine, the gateway)
    img_mkdir etc
    for f in resolv.conf hosts nsswitch.conf; do
        tr -d '\r' < "toolchain/etc_$f" > "etc_$f"
        mcopy -i "$IMG" -o "etc_$f" "::etc/$f" 2>mtools.err \
            || { echo "Error: mcopy toolchain/etc_$f failed"; cat mtools.err; exit 1; }
        rm -f "etc_$f"
        echo "    toolchain/etc_$f -> /etc/$f"
    done
    # Programs that are gone: drop them from images built before they went
    # (disk.img is kept between builds while its layout is right; one that
    # has not the GPT layout is made anew, so only programs removed
    # since then need a line): the screen driver DRV/VGA.ELF became DRV/FB.ELF;
    # nothing uses BIN/PIPECAT.ELF, a pipe's reader.
    mdel -i "$IMG" ::DRV/VGA.ELF 2>/dev/null || true
    mdel -i "$IMG" ::BIN/PIPECAT.ELF 2>/dev/null || true
    # built without the -O0 copy: never compare with an older build's
    [ -f ctest0.elf ] || mdel -i "$IMG" ::BIN/CTEST0.ELF 2>/dev/null || true
    for pair in \
        vfs.elf:SRV/VFS.ELF \
        block.elf:SRV/BLOCK.ELF \
        fat32.elf:SRV/FAT32.ELF \
        ramfs.elf:SRV/RAMFS.ELF \
        input.elf:SRV/INPUT.ELF \
        ahcisrv.elf:SRV/AHCI.ELF \
        ahci.elf:DRV/AHCI.ELF \
        nvmesrv.elf:SRV/NVME.ELF \
        nvme.elf:DRV/NVME.ELF \
        usbdisk.elf:SRV/USBDISK.ELF \
        satablk.elf:SRV/SATABLK.ELF \
        satafat.elf:SRV/SATAFAT.ELF \
        nvmeblk.elf:SRV/NVMEBLK.ELF \
        nvmefat.elf:SRV/NVMEFAT.ELF \
        fb.elf:DRV/FB.ELF \
        keyboard.elf:DRV/KEYBOARD.ELF \
        xhci.elf:DRV/XHCI.ELF \
        pci.elf:DRV/PCI.ELF \
        shell.elf:BIN/SHELL.ELF \
        hello.elf:BIN/HELLO.ELF \
        echo.elf:BIN/ECHO.ELF \
        info.elf:BIN/INFO.ELF \
        test.elf:BIN/TEST.ELF \
        ctest.elf:BIN/CTEST.ELF \
        threadt.elf:BIN/THREADT.ELF \
        ctest0.elf:BIN/CTEST0.ELF \
        cat.elf:BIN/CAT.ELF \
        ls.elf:BIN/LS.ELF \
        mkdir.elf:BIN/MKDIR.ELF \
        rm.elf:BIN/RM.ELF \
        cp.elf:BIN/CP.ELF \
        lalt.elf:BIN/LALT.ELF \
        helloc.elf:BIN/HELLOC.ELF \
        cstress.elf:BIN/CSTRESS.ELF \
        csig.elf:BIN/CSIG.ELF \
        cthread.elf:BIN/CTHREAD.ELF \
        cmap.elf:BIN/CMAP.ELF \
        cspawn.elf:BIN/CSPAWN.ELF \
        cdyn.elf:BIN/CDYN.ELF \
        cspie.elf:BIN/CSPIE.ELF \
        toolchain/notelf.txt:BIN/NOTELF.TXT
    do
        src="${pair%%:*}"
        dst="${pair##*:}"
        [ -f "$src" ] || continue
        if mcopy -i "$IMG" -o "$src" "::$dst" 2>mtools.err; then
            echo "    $src -> $dst  (/$(echo "${dst%.ELF}" | tr A-Z a-z))"
        else
            echo "    ! mcopy $src failed"; cat mtools.err
        fi
    done
    # The dynamic linker and the shared libraries, at the paths a glibc
    # program expects (its PT_INTERP; ld.so's default search directory) -
    # long FAT names (VFAT LFN). The host's own files, as built against.
    if [ -f cdyn.elf ]; then
        img_mkdir lib64
        img_mkdir lib
        img_mkdir lib/x86_64-linux-gnu
        for pair in \
            "$(readlink -f /lib64/ld-linux-x86-64.so.2):lib64/ld-linux-x86-64.so.2" \
            "$(readlink -f /lib/x86_64-linux-gnu/libc.so.6):lib/x86_64-linux-gnu/libc.so.6" \
            "$(readlink -f /lib/x86_64-linux-gnu/libm.so.6):lib/x86_64-linux-gnu/libm.so.6" \
            "libm12a.so:lib/x86_64-linux-gnu/libm12a.so" \
            "libm12b.so:lib/x86_64-linux-gnu/libm12b.so" \
            "libm12dl.so:lib/x86_64-linux-gnu/libm12dl.so"
        do
            src="${pair%%:*}"
            dst="${pair##*:}"
            mcopy -i "$IMG" -o "$src" "::$dst" 2>mtools.err \
                && echo "    $src -> /$dst" \
                || { echo "Error: mcopy $src failed"; cat mtools.err; exit 1; }
        done
    fi
    # The M12 toolchain's programs (above): M12's ld.so and libraries in
    # /lib64 (its own slibdir - the host's libc stays in
    # /lib/x86_64-linux-gnu, never searched by M12's ld.so first),
    # coreutils in /usr/bin (dynamic) and /usr/static, and BIN/CGNU.ELF.
    if [ -f cgnu.elf ]; then
        img_mkdir lib64
        img_mkdir usr
        img_mkdir usr/bin
        img_mkdir usr/static
        mcopy -i "$IMG" -o gnu/lib64/* ::lib64/ 2>mtools.err \
            && mcopy -i "$IMG" -o gnu/bin/* ::usr/bin/ 2>>mtools.err \
            && mcopy -i "$IMG" -o gnu/static/* ::usr/static/ 2>>mtools.err \
            && mcopy -i "$IMG" -o cgnu.elf ::BIN/CGNU.ELF 2>>mtools.err \
            && mcopy -i "$IMG" -o csock.elf ::BIN/CSOCK.ELF 2>>mtools.err \
            && mcopy -i "$IMG" -o cthreadm.elf ::BIN/CTHREADM.ELF 2>>mtools.err \
            && mcopy -i "$IMG" -o csigm.elf ::BIN/CSIGM.ELF 2>>mtools.err \
            && mcopy -i "$IMG" -o cmapm.elf ::BIN/CMAPM.ELF 2>>mtools.err \
            || { echo "Error: mcopy of the M12 toolchain's programs failed"; cat mtools.err; exit 1; }
        echo "    gnu/lib64, gnu/bin, gnu/static, cgnu.elf -> /lib64, /usr/bin, /usr/static, BIN/CGNU.ELF"
    fi
    # The native toolchain tree (gnu/cc/usr -> /usr), one mcopy per directory
    if [ -f ccc.elf ]; then
        (cd gnu/cc && find . -mindepth 1 -type d | sort) | while read -r d; do img_mkdir "${d#./}"; done
        (cd gnu/cc && find . -type d | sort) | while read -r d; do
            d=${d#./}
            files=$(cd gnu/cc && find "$d" -maxdepth 1 -type f | sort)
            [ -n "$files" ] || continue
            (cd gnu/cc && mcopy -i "../../$IMG" -o $files "::$d/") 2>mtools.err \
                || { echo "Error: mcopy of gnu/cc/$d failed"; cat mtools.err; exit 1; }
        done
        mcopy -i "$IMG" -o ccc.elf ::BIN/CCC.ELF 2>mtools.err \
            || { echo "Error: mcopy ccc.elf failed"; cat mtools.err; exit 1; }
        if [ -f bash.elf ]; then
            for dst in BIN/bash BIN/sh; do
                mcopy -i "$IMG" -o bash.elf "::$dst" 2>mtools.err \
                    || { echo "Error: mcopy bash.elf -> $dst failed"; cat mtools.err; exit 1; }
            done
            mcopy -i "$IMG" -o cbm.elf ::BIN/CBM.ELF 2>mtools.err \
                || { echo "Error: mcopy cbm.elf failed"; cat mtools.err; exit 1; }
            echo "    bash.elf -> BIN/bash, BIN/sh; cbm.elf -> BIN/CBM.ELF"
        fi
        if [ -f net.elf ]; then
            mcopy -i "$IMG" -o net.elf ::SRV/NET.ELF 2>mtools.err \
                || { echo "Error: mcopy net.elf failed"; cat mtools.err; exit 1; }
            echo "    net.elf -> SRV/NET.ELF"
        fi
        if [ -f e1000.elf ]; then
            mcopy -i "$IMG" -o e1000.elf ::DRV/E1000.ELF 2>mtools.err \
                || { echo "Error: mcopy e1000.elf failed"; cat mtools.err; exit 1; }
            echo "    e1000.elf -> DRV/E1000.ELF"
        fi
        echo "    gnu/cc -> /usr (native gcc, binutils, glibc headers and libraries), ccc.elf -> BIN/CCC.ELF"
    fi
    # ELF mutants for `test elfmut` (host-side ELF fuzzer): the REAL
    # toolchain output hello.elf, copied ELFMUT_COUNT times with random byte
    # mutations, into FUZZ/M00.ELF .. FUZZ/Mnn.ELF. Deterministic (fixed
    # LCG seed) so a failing mutant can be rebuilt bit-for-bit; every
    # change is logged to elfmut/manifest.txt ("Mnn kind off=old->new").
    # Mutation kinds by index mod 5: 0 ELF header (bytes 0..63), 1 program
    # header table, 2 anywhere in the file, 3 one 32-bit "interesting value"
    # (0, -1, INT_MAX, INT_MIN, 0x1000, file size) at a 4-aligned header or
    # phdr offset, 4 code bytes of the entry function (e_entry up to the
    # next symbol) so garbage really runs. Every 8th mutant is
    # also truncated to a random length.
    # In M12, `test elfmut` execs each one: refused, ran, or died - the
    # kernel must stay intact either way.
    ELFMUT_COUNT=64
    if [ -f hello.elf ]; then
        rm -rf elfmut; mkdir -p elfmut
        seed=1212
        fsize=$(stat -c%s hello.elf)
        phoff=$(od -An -tu8 -j32 -N8 hello.elf | tr -d ' ')
        phnum=$(od -An -tu2 -j56 -N2 hello.elf | tr -d ' ')
        phlen=$((phnum * 56))
        rnd() { seed=$(( (seed * 1103515245 + 12345) & 0x7FFFFFFF )); R=$(( (seed >> 8) % $1 )); }   # no subshell: result in R
        # code window for kind 4: the bytes that REALLY execute - from e_entry
        # to the next symbol (nm -n); hello.elf is mostly runtime library
        # that a run never reaches, so mutating "the code segment" would
        # mostly change nothing. msize falls back to 64 without nm.
        msize=64
        ehex=$(printf "%016x" $(od -An -tu8 -j24 -N8 hello.elf | tr -d " "))
        nxt=$(nm -n hello.elf 2>/dev/null | awk -v e="$ehex" '$1 > e { print $1; exit }')
        if [ -n "$nxt" ]; then msize=$(( 0x$nxt - 0x$ehex )); fi
        [ $msize -gt 0 ] || msize=64
        entry=$(od -An -tu8 -j24 -N8 hello.elf | tr -d ' ')
        cstart=0; cend=0; eoff=0
        j=0
        while [ $j -lt $phnum ]; do
            ph=$((phoff + j * 56))
            ptype=$(od -An -tu4 -j$ph -N4 hello.elf | tr -d ' ')
            poff=$(od -An -tu8 -j$((ph + 8)) -N8 hello.elf | tr -d ' ')
            pvad=$(od -An -tu8 -j$((ph + 16)) -N8 hello.elf | tr -d ' ')
            pfsz=$(od -An -tu8 -j$((ph + 32)) -N8 hello.elf | tr -d ' ')
            if [ "$ptype" = 1 ] && [ $entry -ge $pvad ] && [ $entry -lt $((pvad + pfsz)) ]; then
                cstart=$poff; cend=$((poff + pfsz)); eoff=$((poff + entry - pvad))
            fi
            j=$((j + 1))
        done
        putb() { printf "\\x$(printf %02x $(($3 & 255)))" | dd of="$1" bs=1 seek="$2" conv=notrunc status=none; }
        i=0
        while [ $i -lt $ELFMUT_COUNT ]; do
            name=$(printf "M%02d.ELF" $i)
            f="elfmut/$name"
            cp -f hello.elf "$f"
            kind=$((i % 5))
            [ $kind -eq 4 ] && [ $cend -eq 0 ] && kind=2   # no code segment found
            rnd 4; n=$((1 + R))
            if [ $kind -eq 2 ]; then rnd 8; n=$((1 + R)); fi
            [ $kind -eq 3 ] && n=1
            k=0
            while [ $k -lt $n ]; do
                case $kind in
                    0) rnd 64; off=$R ;;
                    1) rnd $phlen; off=$((phoff + R)) ;;
                    4) rnd $msize; off=$((eoff + R))
                       [ $off -lt $cstart ] && off=$cstart
                       [ $off -ge $cend ] && off=$((cend - 1)) ;;
                    *) rnd $fsize; off=$R ;;
                esac
                if [ $kind -eq 3 ]; then
                    rnd $((64 + phlen)); off=$((R & ~3))
                    [ $off -ge 64 ] && off=$((phoff + off - 64))
                    rnd 6; case $R in
                        0) v=0 ;; 1) v=4294967295 ;; 2) v=2147483647 ;;
                        3) v=2147483648 ;; 4) v=4096 ;; *) v=$fsize ;;
                    esac
                    old=$(od -An -tu4 -j$off -N4 "$f" | tr -d ' ')
                    putb "$f" $off $v; putb "$f" $((off + 1)) $((v >> 8))
                    putb "$f" $((off + 2)) $((v >> 16)); putb "$f" $((off + 3)) $((v >> 24))
                    echo "$name k$kind u32 off=$off $old->$v" >> elfmut/manifest.txt
                else
                    old=$(od -An -tu1 -j$off -N1 "$f" | tr -d ' ')
                    rnd 256; v=$R
                    putb "$f" $off $v
                    echo "$name k$kind byte off=$off $old->$v" >> elfmut/manifest.txt
                fi
                k=$((k + 1))
            done
            if [ $((i % 8)) -eq 7 ]; then
                rnd $fsize; t=$R
                truncate -s $t "$f"
                echo "$name truncate $fsize->$t" >> elfmut/manifest.txt
            fi
            i=$((i + 1))
        done
        img_mkdir FUZZ
        if mcopy -i "$IMG" -o elfmut/M*.ELF ::FUZZ/ 2>mtools.err; then
            echo "    elfmut: $ELFMUT_COUNT mutants of hello.elf ($fsize bytes, $phnum phdrs) -> FUZZ/ (log: elfmut/manifest.txt)"
        else
            echo "    ! mcopy elfmut failed"; cat mtools.err
        fi
    fi
    # Demo file (`test notice`, `test wp` read it). The kernel's own SeedIfEmpty
    # only fires on a completely empty root, which never happens with this
    # script (volume label + BIN/DEV/USR exist before first boot), so it is
    # created host-side, on every build (-o), same content as the seed.
    # README.TXT replaced HELLO.TXT: drop the old demo file from older images.
    mdel -i "$IMG" ::HELLO.TXT 2>/dev/null || true
    printf 'M12 is an x64 microkernel-based POSIX compatible OS implemented in C#.\n' > readme.txt
    if mcopy -i "$IMG" -o readme.txt ::README.TXT 2>mtools.err; then
        echo "    readme.txt -> README.TXT ($(wc -c < readme.txt) bytes)"
    else
        echo "    ! mcopy readme.txt failed"; cat mtools.err
    fi
    rm -f readme.txt
    rm -f mtools.err
fi
echo "Build completed: disk.img (bootable on UEFI: GPT - the Magnos EFI loader on the EFI System Partition (FAT32), no ISO)"

echo "Run: ./run.sh"
