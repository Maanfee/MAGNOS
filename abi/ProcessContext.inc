; ============================================================
; M12 ABI contract - ProcessContext
; ============================================================
; Saved user context of a process (process.asm proc_contexts, one CTX_SIZE
; slot per pid) and the GDT selectors every ring transition uses (gdt.asm,
; process.asm). C#: M12.Abi.ProcessContext.<NAME>.
%ifndef ABI_PROCESS_CONTEXT_INC
%define ABI_PROCESS_CONTEXT_INC

; byte offsets inside one context slot
%define CTX_RIP     0
%define CTX_RSP     8
%define CTX_RFLAGS  16
%define CTX_RAX     24
%define CTX_RBX     32
%define CTX_RCX     40
%define CTX_RDX     48
%define CTX_RSI     56
%define CTX_RDI     64
%define CTX_R8      72
%define CTX_R9      80
%define CTX_R10     88
%define CTX_R11     96
%define CTX_RBP     104
%define CTX_R12     112
%define CTX_R13     120
%define CTX_R14     128
%define CTX_R15     136
%define CTX_SIZE    144

; per-process FPU/SSE state (process.asm proc_fpu, FXSAVE64 image, 16-aligned)
%define FPU_AREA    512
%define MXCSR_DEFAULT 0x1F80

; GDT selectors (gdt.asm builds the table in this order)
%define SEL_KERNEL_CODE 0x08
%define SEL_KERNEL_DATA 0x10
%define SEL_USER_CODE   0x18
%define SEL_USER_DATA   0x20
%define SEL_TSS         0x28
%define RPL_USER        3

%endif
