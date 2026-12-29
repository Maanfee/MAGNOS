using M12.AOT.Runtime;
using M12.Abi;
using At = M12.AOT.CodeGen.ObjectLayout;

namespace M12.AOT.X64;

/// <summary>The runtime's own exceptions (bounds, null, casts, ...), static objects so that a throw needs no
/// memory, and the constructors and properties of System.Exception. The dispatcher is not here (ExceptionDispatchRuntimeGenerator).</summary>
public sealed class ExceptionRuntimeGenerator : IRuntimeGenerator
{
    public string Name => "exceptions";

    public void Generate(RuntimeGenerationContext context, RuntimeText text)
    {
        // ---- runtime exceptions
        text.Add("""
            ; m12_rt_throw_runtime: rcx = the exception object - one static object per runtime
            ; exception type (no allocation: throwing works with a full heap, and a program
            ; that never uses `new` does not link the heap) - rdx = the old failure path for
            ; when no try frame is active (keeps the pre-exception behavior: exit / panic).
            global m12_rt_throw_runtime
            m12_rt_throw_runtime:
            """);
        if (context.Runtime.Has(RuntimeCapability.ExceptionFrames))                 // the kernel and the loader have no try frames
        {
            text.Add($"""
                    cmp qword [fs:{ThreadABI.TCB_EX_SP}], 0
                    je .nohandler
                    mov [fs:{ThreadABI.TCB_EX_CURRENT}], rcx
                    jmp m12_ex_throw
                .nohandler:
                """);
        }
        text.Add("    jmp rdx");
        foreach (var (name, type, fallback) in new[] {
                     ("overflow", "OverflowException", "m12_rt_unhandled_exception"),
                     ("bounds", "IndexOutOfRangeException", "m12_rt_bounds_fail"),
                     ("null", "NullReferenceException", "m12_rt_null_fail"),
                     ("cast", "InvalidCastException", "m12_rt_unhandled_exception"),
                     ("arith", "ArithmeticException", "m12_rt_unhandled_exception"),
                     ("arrtype", "ArrayTypeMismatchException", "m12_rt_unhandled_exception"),
                     ("notsup", "NotSupportedException", "m12_rt_unhandled_exception") })
        {
            text.Add($"""
                global m12_rt_throw_{name}
                m12_rt_throw_{name}:
                    lea rcx, [rel m12_rt_exobj_{name}]
                    lea rdx, [rel {fallback}]
                    jmp m12_rt_throw_runtime
                """);
        }

        // an interface slot a type never filled (TypeDescriptors): a
        // generic variance Magnos does not resolve - a clear exception
        text.Add("""
            global m12_rt_slot_missing
            m12_rt_slot_missing:
                jmp m12_rt_throw_notsup
            """);

        // ---- exceptions
        text.Add($"""
            global m12_rt_ex_ctor0
            m12_rt_ex_ctor0:                ; Exception() - no message
                ret
            global m12_rt_ex_ctor1
            m12_rt_ex_ctor1:                ; Exception(string message): message at +8
                mov [rcx{At.ExceptionMessage}], rdx
                ret
            global m12_rt_ex_ctor2
            m12_rt_ex_ctor2:                ; Exception(string message, Exception inner)
                mov [rcx{At.ExceptionMessage}], rdx
                mov [rcx{At.ExceptionInner}], r8
                ret
            global m12_rt_ex_ctor_named
            m12_rt_ex_ctor_named:           ; ArgumentNullException(string paramName, string message): the name at +16
                mov [rcx{At.ExceptionInner}], rdx
                mov [rcx{At.ExceptionMessage}], r8
                ret
            global m12_rt_ex_ctor_param
            m12_rt_ex_ctor_param:           ; ArgumentNullException(string paramName)
                mov [rcx{At.ExceptionInner}], rdx
                ret
            global m12_rt_ex_ctor_msgparam
            m12_rt_ex_ctor_msgparam:        ; ArgumentException(string message, string paramName)
                mov [rcx{At.ExceptionMessage}], rdx
                mov [rcx{At.ExceptionInner}], r8
                ret
            global m12_rt_ex_ctor_second
            m12_rt_ex_ctor_second:          ; another (string, string message)
                mov [rcx{At.ExceptionMessage}], r8
                ret
            global m12_rt_ex_ctor_inner
            m12_rt_ex_ctor_inner:           ; TargetInvocationException(Exception inner)
                mov [rcx{At.ExceptionInner}], rdx
                ret
            global m12_rt_ex_inner
            m12_rt_ex_inner:                ; Exception.InnerException
                mov rax, [rcx{At.ExceptionInner}]             ; a string there is ParamName / ObjectName, not an exception
                test rax, rax
                jz .done
                lea rcx, [rel {context.TypeDescriptor("System", "String")}]
                cmp [rax], rcx
                jne .done
                xor eax, eax
            .done:
                ret
            global m12_rt_ex_message
            m12_rt_ex_message:              ; Exception.Message (the type's full name when none was given)
                mov rax, [rcx{At.ExceptionMessage}]
                test rax, rax
                jnz .r
                mov rax, [rcx]
                mov rax, [rax{At.TypeFullName}]
            .r:
                ret
            """);

        text.Add("""
            section .data
            align 8
            """);
        foreach (var (name, type) in new[] { ("overflow", "OverflowException"), ("bounds", "IndexOutOfRangeException"),
                     ("null", "NullReferenceException"), ("cast", "InvalidCastException"), ("div0", "DivideByZeroException"), ("arith", "ArithmeticException"),
                     ("arrtype", "ArrayTypeMismatchException"), ("notsup", "NotSupportedException") })
            text.Add($"""
                global m12_rt_exobj_{name}
                m12_rt_exobj_{name}: dq m12_type_System_{type}, 0, 0   ; the runtime's {type} (header, no message, no inner)
                """);
    }
}
