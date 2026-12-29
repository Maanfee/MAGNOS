OUTPUT_FORMAT(elf64-x86-64)
ENTRY(_start)
PHDRS {
    text PT_LOAD FLAGS(5); rodata PT_LOAD FLAGS(4); data PT_LOAD FLAGS(6); bss PT_LOAD FLAGS(6);
    kheap PT_LOAD FLAGS(6);
}
/* Linked with --gc-sections: every section is KEPT but the runtime's routines
   (.text.<routine>, compiler RuntimeText.SectionPerRoutine), the string
   literals and the type descriptors - of those, what the kernel names. */
/* @KERNEL_LOAD_ADDR@ and @KERNEL_HEAP_BASE@ are filled in by build.sh from abi/MemoryLayout.inc */
SECTIONS {
    . = @KERNEL_LOAD_ADDR@;
    .text   : { KEEP(*(.text)) *(.text.*) } :text
    .rodata : { KEEP(*(.rodata)) *(.rodata.*) . = ALIGN(8); m12_gc_frames_start = .; KEEP(*(m12_frames)) m12_gc_frames_end = .; } :rodata   /* m12_frames: the GC's frame table (docs/GC.md §15) */
    .data   : { KEEP(*(.gcdata)) KEEP(*(.data)) . = ALIGN(8); m12_types_start = .; *(.data.m12_types) . = ALIGN(8); m12_arrtypes_start = .; KEEP(*(.data.m12_arrtypes)) m12_arrtypes_end = .; m12_types_end = .; } :data   /* array types: compiler ObjectModel.EmitArrayTypes */
    .bss    : {
        KEEP(*(.bss .bss.*))
        *(COMMON)
    } :bss
    . = ALIGN(0x1000);
    PROVIDE(_end = .);
    /* the C# heap: its own zero-filled segment (the Magnos EFI loader zeroes it), not part of the image */
    .kheap @KERNEL_HEAP_BASE@ (NOLOAD) : { KEEP(*(.kheap)) } :kheap
}
