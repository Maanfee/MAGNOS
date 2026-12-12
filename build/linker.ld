OUTPUT_FORMAT(elf64-x86-64)
ENTRY(_start)
PHDRS {
    text PT_LOAD FLAGS(5); rodata PT_LOAD FLAGS(4); data PT_LOAD FLAGS(6); bss PT_LOAD FLAGS(6);
    kheap PT_LOAD FLAGS(6);
}
/* @KERNEL_LOAD_ADDR@ and @KERNEL_HEAP_BASE@ are filled in by build.sh from abi/MemoryLayout.inc */
SECTIONS {
    . = @KERNEL_LOAD_ADDR@;
    .text   : { *(.text .text.*) } :text
    .rodata : { *(.rodata .rodata.*) . = ALIGN(8); m12_gc_frames_start = .; KEEP(*(m12_frames)) m12_gc_frames_end = .; } :rodata   /* m12_frames: the GC's frame table (docs/GC.md §15) */
    .data   : { *(.data .data.*) } :data
    .bss    : {
        *(.bss .bss.*)
        *(COMMON)
    } :bss
    . = ALIGN(0x1000);
    PROVIDE(_end = .);
    /* the C# heap: its own zero-filled segment (the Magnos EFI loader zeroes it), not part of the image */
    .kheap @KERNEL_HEAP_BASE@ (NOLOAD) : { *(.kheap) } :kheap
}
