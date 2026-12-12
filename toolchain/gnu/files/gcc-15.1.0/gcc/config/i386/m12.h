/* Target definitions for x86_64-pc-linux-m12: the Linux x86-64 ABI
   (System V AMD64, Linux syscall numbers and -errno, glibc) on the M12
   kernel's LAL.  See docs/EN/AbiTarget.md in the M12 tree.
   Included after i386/linux64.h; only what differs from
   x86_64-linux-gnu is here.  */

/* M12's own glibc build: a dynamic linker of its own, so an M12 program
   never picks up a Linux ld.so that happens to be on the same disk.  */
#undef GLIBC_DYNAMIC_LINKER64
#define GLIBC_DYNAMIC_LINKER64 "/lib64/ld-m12-x86-64.so.1"

/* ld's M12 emulation: a non-PIE executable is linked at M12's user
   image window (USER_IMAGE_BASE = 0x20000000) instead of 0x400000.  */
#undef GNU_USER_LINK_EMULATION64
#define GNU_USER_LINK_EMULATION64 "elf_x86_64_m12"

/* __linux__ and friends stay: the ABI programs see is Linux's.  __m12__
   tells code that it runs on M12 (no vDSO; MAP_SHARED works, through
   M12's page cache; user pointers below 1 GB).  */
#undef TARGET_OS_CPP_BUILTINS
#define TARGET_OS_CPP_BUILTINS()		\
  do						\
    {						\
      GNU_USER_TARGET_OS_CPP_BUILTINS ();	\
      builtin_define ("__m12__");		\
      builtin_assert ("system=m12");		\
    }						\
  while (0)
