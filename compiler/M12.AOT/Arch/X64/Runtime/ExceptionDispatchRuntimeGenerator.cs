using M12.AOT.Runtime;
using M12.Abi;

namespace M12.AOT.X64;

/// <summary>m12_ex_throw: where every `throw` goes, the compiled code's and the runtime's.</summary>
public sealed class ExceptionDispatchRuntimeGenerator : IRuntimeGenerator
{
    public string Name => "dispatch";

    public void Generate(RuntimeGenerationContext context, RuntimeText text)
    {
        if (context.Runtime.Has(RuntimeCapability.ExceptionFrames))
            PerThread(text);
        else
            NoFrames(text);
    }

    /// <summary>
    /// A setjmp / longjmp-style dispatcher over the running thread's own frames
    /// (its thread control block, abi/ThreadABI.inc), so a throw in one thread
    /// never meets another's. It walks them from the innermost outward. At a
    /// Catch frame it restores rbp / rsp and jumps to the handler (unwinding
    /// stops); at a Finally frame it restores rbp / rsp, calls the finally block
    /// (it returns through endfinally) and keeps walking. When no frame is left:
    /// m12_rt_unhandled_exception (user_sys.asm: the process ends, status 134).
    /// The frames: IL/ExceptionHandler.cs, Arch/X64/CodeGen/X64Features.cs, docs/Threads.md.
    /// </summary>
    private static void PerThread(RuntimeText text)
    {
        text.Add($"""
            global m12_ex_throw
            m12_ex_throw:
            .loop:
                mov rax, [fs:{ThreadABI.TCB_EX_SP}]
                test rax, rax
                jz m12_rt_unhandled_exception      ; no active handler anywhere on this thread's call chain
                dec rax
                mov [fs:{ThreadABI.TCB_EX_SP}], rax           ; consume this frame either way (catch or finally)
                mov rbx, [fs:{ThreadABI.TCB_SELF}]
                movzx ecx, byte [rbx + rax + {ThreadABI.TCB_EX_KINDS}]
                lea rax, [rax + rax*2]
                lea rbx, [rbx + rax*8 + {ThreadABI.TCB_EX_FRAMES}]
                mov rbp, [rbx]                     ; restore rbp at try-entry (constant across the method)
                mov rsp, [rbx+8]                   ; restore rsp at try-entry (discards deeper call frames)
                mov r10, [rbx+16]                  ; handler label address
                test ecx, ecx
                jz .dispatch_catch
                call r10                           ; Finally: run cleanup (ret via endfinally)...
                jmp .loop                          ; ...then keep propagating to the next-outer frame
            .dispatch_catch:
                jmp r10                             ; Catch: resume execution there - unwind stops here
            """);
    }

    /// <summary>No method of the kernel has a try block: the host ends it
    /// (runtime.asm: the kernel panics). The loader has no exceptions at all: a `throw`
    /// there does not compile.</summary>
    private static void NoFrames(RuntimeText text)
    {
        text.Add("""
            global m12_ex_throw
            m12_ex_throw:
                jmp m12_rt_unhandled_exception
            section .bss
            alignb 8
            global m12_ex_current
            m12_ex_current: resq 1                ; the exception object thrown last (for a debugger; nothing reads it)
            section .text
            """);
    }
}
