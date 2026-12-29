using M12.AOT.Runtime;
using M12.AOT.Output;
using M12.Abi;

namespace M12.AOT.X64;

/// <summary>Lazy static constructors.</summary>
public sealed class CctorRuntimeGenerator : IRuntimeGenerator
{
    public string Name => "cctor";

    /// <summary>
    /// m12_rt_cctor_run(state, .cctor), a program's: the .cctor runs once, in
    /// the first thread that gets here. State (dword): 0 not run, 1 running, 2
    /// done, 3 it threw (the exception went to that thread; every later access
    /// sees the statics as they are). Another thread waits (futex on the state)
    /// until it is 2 or 3. The running thread itself goes on at once - and so
    /// does a thread whose wait would close a circle of threads that wait for
    /// each other's static constructors (ECMA-335 II.10.5.3.3): TCB_WAIT_CCTOR
    /// says what each one waits for; the chain is read under the heap's lock,
    /// which a thread's TCB needs to go away.
    /// </summary>
    public void Generate(RuntimeGenerationContext context, RuntimeText text)
    {
        if (!context.Runtime.Has(RuntimeCapability.LockedStaticConstructors))
            return;

        string self = $"[fs:{ThreadABI.TCB_SELF}]", depth = $"[fs:{ThreadABI.TCB_EX_SP}]",
            waits = $"[fs:{ThreadABI.TCB_WAIT_CCTOR}]";
        text.Add($"""
            global m12_rt_cctor_run
            m12_rt_cctor_run:
                push rcx
                mov rbx, rcx
                xor eax, eax
                mov ecx, 1
                lock cmpxchg [rbx], ecx
                jnz .other
                mov rdi, {self}
                mov [rbx + 8], rdi
                ; a finally frame around it: .failed, if it throws
                mov rax, {depth}
                test rax, rax
                jnz .hooked
                push rdx
                call m12_ex_first_frame
                pop rdx
                xor eax, eax
            .hooked:
                cmp rax, {ThreadABI.TCB_EX_MAX_FRAMES}
                jae m12_rt_unhandled_exception
                lea rcx, [rax + rax*2]
                lea rcx, [rdi + rcx*8 + {ThreadABI.TCB_EX_FRAMES}]
                mov [rcx], rbp
                mov [rcx + 8], rsp
                lea rsi, [rel .failed]
                mov [rcx + 16], rsi
                mov byte [rdi + rax + {ThreadABI.TCB_EX_KINDS}], 1
                inc rax
                mov {depth}, rax
                call rdx
                dec qword {depth}
                mov rbx, [rsp]
                mov ecx, 2
                call .finish
            .r:
                pop rcx
                ret
            .failed:                         ; called by m12_ex_throw, rsp as at the frame's push
                mov rbx, [rsp + 8]
                mov ecx, 3
            .finish:
                mov qword [rbx + 8], 0
                xchg [rbx], ecx
                cmp dword [rbx + 4], 0
                je .nobody
                mov rcx, rbx
                mov edx, 0x7FFFFFFF
                call m12_sys_futex_wake
            .nobody:
                ret
            .other:                          ; eax = the state
                cmp eax, 1
                jne .go                        ; it has run
                mov rdi, {self}
                cmp [rbx + 8], rdi
                je .go                         ; by this thread, now: a recursive access
                mov {waits}, rbx
                lock inc dword [rbx + 4]
                call m12_rt_gc_lock
                mov rsi, rbx
                mov ecx, 1024
            .chain:
                mov rax, [rsi + 8]             ; who runs it
                test rax, rax
                jz .wait
                cmp rax, rdi
                je .circle
                mov rsi, [rax + {ThreadABI.TCB_WAIT_CCTOR}]             ; what that thread waits for
                test rsi, rsi
                jz .wait
                dec ecx
                jnz .chain
            .wait:
                call m12_rt_gc_unlock
                mov rcx, rbx
                mov edx, 1
                mov r8d, 20                    ; ms: two threads may close a circle at once - look again
                call m12_sys_futex_wait
                lock dec dword [rbx + 4]
                mov eax, [rbx]
                jmp .other
            .circle:
                call m12_rt_gc_unlock
                lock dec dword [rbx + 4]
            .go:
                mov qword {waits}, 0
                jmp .r
            """);
    }

    /// <summary>One lazy static constructor: m12_cctor_X runs the .cctor once
    /// (state byte m12_cctor_X_state: 0 -> 1 running -> 2 done; 1 returns at
    /// once - a recursive access sees the partly initialized statics, as ECMA
    /// has it). Its own file: only code touching the type links its .cctor.
    /// In a program m12_rt_cctor_run does it, for several threads: one runs
    /// it, the others wait.</summary>
    public static string CctorFile(string b, string cctorLabel, RuntimeProfile runtime)
    {
        const string head = "; ==== Automatic Generation: lazy static constructor - see compiler/M12.AOT/Arch/X64/Runtime/CctorRuntimeGenerator.cs ====";
        return runtime.Has(RuntimeCapability.LockedStaticConstructors)
            ? $"""
              {head}
              bits 64
              extern {cctorLabel}
              extern m12_rt_cctor_run
              global {b}
              global {b}_state
              {OutputSections.Code}
              {b}:
                  lea rcx, [rel {b}_state]
                  lea rdx, [rel {cctorLabel}]
                  jmp m12_rt_cctor_run
              {OutputSections.Zero}
              alignb 8
              {b}_state: resd 2                 ; the state; threads waiting for it
                  resq 1                         ; the TCB of the thread that runs it

              """
            : $"""
              {head}
              bits 64
              extern {cctorLabel}
              global {b}
              global {b}_state
              {OutputSections.Code}
              {b}:
                  cmp byte [rel {b}_state], 0
                  jne .r
                  mov byte [rel {b}_state], 1
                  call {cctorLabel}
                  mov byte [rel {b}_state], 2
              .r:
                  ret
              {OutputSections.Zero}
              {b}_state: resb 1

              """;
    }

    /// <summary>m12_module_init: the unit's module initializers; user_sys.asm calls it before Main.</summary>
    public static string ModuleInitFile(string? moduleCctor) => "; ==== Automatic Generation: the module initializers (compiler/M12.AOT/Arch/X64/Runtime/CctorRuntimeGenerator.cs) ====\nbits 64\n"
        + (moduleCctor != null ? $"extern {moduleCctor}\n" : "") + "global m12_module_init\n" + OutputSections.Code + "\nm12_module_init:\n    " + (moduleCctor != null ? $"jmp {moduleCctor}" : "ret") + "\n";
}
