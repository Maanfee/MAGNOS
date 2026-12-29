using M12.AOT.Runtime;
using M12.Abi;

namespace M12.AOT.X64;

/// <summary>The bridge from a hardware fault to an exception, a program's only.</summary>
public sealed class HardwareFaultRuntimeGenerator : IRuntimeGenerator
{
    public string Name => "hwfault";

    public void Generate(RuntimeGenerationContext context, RuntimeText text)
    {
        if (!context.Runtime.Has(RuntimeCapability.HardwareFaults))
            return;

        // ---- hardware faults -> exceptions (user processes only). The
        // first try frame of each thread registers this handler with the kernel
        // (SYS_EX_HANDLER, user_sys.asm); a #DE or a null-page #PF with a
        // try frame active then resumes here instead of killing the process.
        text.Add($"""
            global m12_ex_first_frame
            m12_ex_first_frame:
                cmp dword [fs:{ThreadABI.TCB_EX_HOOKED}], 0
                jne .r
                mov dword [fs:{ThreadABI.TCB_EX_HOOKED}], 1
                lea rcx, [rel m12_rt_hw_fault]
                mov rdx, [fs:{ThreadABI.TCB_SELF}]
                add rdx, {ThreadABI.TCB_EX_SP}
                call m12_sys_ex_handler
            .r:
                ret
            global m12_rt_hw_fault
            m12_rt_hw_fault:                ; rcx = CPU vector (0 = #DE, 14 = #PF), rdx = fault address
                cmp ecx, 0
                jne .pf
                lea rcx, [rel m12_rt_exobj_div0]
                jmp .t
            .pf:
                lea rcx, [rel m12_rt_exobj_null]
            .t:
                lea rdx, [rel m12_rt_unhandled_exception]
                jmp m12_rt_throw_runtime
            """);
    }
}
