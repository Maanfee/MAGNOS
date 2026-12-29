; ============================================================
; m12_gc_register_static_roots (Gc.RegisterStaticRoots): from here on the
; unit's static roots are roots, and the kernel's allocator may collect on its
; own (m12_gc_ready). Its own object: it names the unit's table, and the table
; names every static field that holds a reference - a program that never calls
; this (its runtime scans the whole data and bss) must not link them all.
; ============================================================
bits 64

%include "GcABI.inc"

extern m12_gc_static_roots          ; the unit's table (GcMetadataGenerator.EmitStaticRoots)
extern m12_gc_static_table          ; gc_core.asm
extern m12_gc_ready

section .text
global m12_gc_register_static_roots
m12_gc_register_static_roots:
    lea rax, [rel m12_gc_static_roots]
    mov [rel m12_gc_static_table], rax
    mov dword [rel m12_gc_ready], 1
    ret
