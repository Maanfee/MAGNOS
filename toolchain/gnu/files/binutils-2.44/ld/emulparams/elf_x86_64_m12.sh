# x86_64-pc-linux-m12: the Linux x86-64 ABI on M12's LAL
# (docs/EN/AbiTarget.md, "x86_64-pc-linux-m12"). Same as elf_x86_64 except
# that a non-PIE executable lives in M12's user image window
# (USER_IMAGE_BASE, abi/SyscallABI.inc) instead of 0x400000. PIEs and
# shared objects are placed by the loader / ld.so as on Linux.
source_sh ${srcdir}/emulparams/elf_x86_64.sh
TEXT_START_ADDR=0x20000000
