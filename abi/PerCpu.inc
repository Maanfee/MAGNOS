; ============================================================
; M12 ABI contract - PerCpu
; ============================================================
; One CPU's own state (docs/EN/SmpPlan.md): a frame per CPU (X64/SMP/PerCpu.cs),
; identity-mapped, the same layout for C# and the entry stubs. In the kernel
; GS.base holds its address (gs:PCPU_SELF reads it back) once the CPU runs
; kernel code; what was "the current process" in a global becomes a field
; here. C#: M12.Abi.PerCpu.<NAME>.
%ifndef ABI_PER_CPU_INC
%define ABI_PER_CPU_INC

; the area's own address (gs:0 -> a plain pointer)
%define PCPU_SELF 0
; this CPU's index in SMP's table (0 = the BSP)
%define PCPU_INDEX 8
; its x2APIC ID
%define PCPU_APIC_ID 12
; its state (CPU_*), changed only with an atomic compare-exchange
%define PCPU_STATE 16
; the slot of the process or thread it runs, -1 none (idle)
%define PCPU_CURRENT 20
; top of its kernel stack (the AP's boot / idle stack)
%define PCPU_KSTACK 24
; top of its interrupt stack (IST: double fault, NMI)
%define PCPU_ISTACK 32
; interrupt nesting depth
%define PCPU_IRQ_NEST 40
; preemption-off count (Core/SMP/Preemption.cs)
%define PCPU_PREEMPT 44
; 1 = a reschedule is due on this CPU
%define PCPU_RESCHED 48
; 1 = idle (halted, waiting for work)
%define PCPU_IDLE 52
; its TSS (physical = virtual address)
%define PCPU_TSS 56
; ticks this CPU took (its timer)
%define PCPU_TICKS 64
; scratch for the entry stubs (the user RSP across a syscall)
%define PCPU_SCRATCH 72
; the next TSC deadline of its timer (X64/SMP/Timer.cs)
%define PCPU_DEADLINE 80
; reschedule IPIs it took (stage 5)
%define PCPU_IPIS 88
; work posted to an idle AP (SMP.cs: 0 none) and its argument; done = the
; posted sequence number once finished
%define PCPU_WORK 92
%define PCPU_WORK_ARG 96
%define PCPU_WORK_SEQ 100
%define PCPU_WORK_DONE 104
; the last TLB shootdown generation it carried out (Memory/SMP/TLBShootdown.cs)
%define PCPU_TLB_ACK 108
; the address space it has loaded (the TLB shootdown's targets) and 1 if it
; runs processes - it may hold any address space's translations
%define PCPU_CR3 112
%define PCPU_USERSPACES 120
; stage 6: the FPU/SSE registers' owner on this CPU (slot + 1, 0 none -
; process.asm), the big kernel lock's depth here (Core/SMP/Bkl.cs), a stop
; request from another CPU (the slot it must drop + 1), the kernel stack top
; of the process it runs (its TSS RSP0 - the `syscall` entry reads it here)
; and the scheduler's slice left on this CPU
%define PCPU_FPU_OWNER 128
%define PCPU_BKL_DEPTH 132
%define PCPU_STOP_REQ 136
%define PCPU_RSP0 144
%define PCPU_SLICE 152
; ticks of CPU time its process ran since the last kernel entry (Timer.TickEntry
; counts them without the kernel lock; Bkl.Enter adds them to the process)
%define PCPU_ACCT 156
; 1 while this CPU spins for the big kernel lock in a kernel entry
; (interrupts off: an IPI waits in its LAPIC - SMP.IpiProbe must not count
; that as a CPU that does not take IPIs)
%define PCPU_BKL_WAIT 160
; bytes in use by the fields (the area is one frame)
%define PCPU_SIZE 164
; stage 5: in the same frame, past the fields - this CPU's own GDT (the
; kernel's five segments + its TSS descriptor at 0x28), its GDTR, its TSS
; (RSP0 = PCPU_KSTACK, IST1 = its own #DF stack)
%define PCPU_GDT 256
%define PCPU_GDTR 320
%define PCPU_TSSAREA 384

; CPU states (SMP.cs): Discovered -> Prepared -> Starting -> Online ->
; Offline; Failed (did not answer) is final until a reboot
%define CPU_DISCOVERED 1
%define CPU_PREPARED 2
%define CPU_STARTING 3
%define CPU_ONLINE 4
%define CPU_OFFLINE 5
%define CPU_FAILED 6

; The AP trampoline (X64/SMP/ApTrampoline.asm): one page below 1 MB, the
; SIPI vector is its page number. Fixed fields (TRAMP_CR3 .. TRAMP_ENTRY)
; are written once at install; each AP finds its OWN start data in a table
; by its x2APIC ID (CPUID) - its index and its stack - so an AP answering
; late can never take another CPU's start or stack.
%define AP_TRAMP_BASE 0x8000
%define TRAMP_CR3 0xF00
%define TRAMP_CR4 0xF08
%define TRAMP_CR0 0xF10
%define TRAMP_KGDT 0xF18
%define TRAMP_IDT 0xF20
%define TRAMP_ENTRY 0xF28
; entries in the table (written after the entry itself)
%define TRAMP_COUNT 0xF30
%define TRAMP_GDT 0xF40
%define TRAMP_GDTR 0xF60
; the table: CPU_LIMIT entries of TRAMP_ENTRY_SIZE - x2APIC ID (dword),
; CPU index (dword), stack top (qword; 0 = no start: park)
%define TRAMP_TABLE 0x800
%define TRAMP_ENTRY_SIZE 16

%endif
