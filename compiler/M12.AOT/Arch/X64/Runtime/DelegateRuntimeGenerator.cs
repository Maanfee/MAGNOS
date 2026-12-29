using M12.AOT.Runtime;
using At = M12.AOT.CodeGen.ObjectLayout;

namespace M12.AOT.X64;

/// <summary>Delegates: the constructor, one invocation routine per argument count, multicast.</summary>
public sealed class DelegateRuntimeGenerator : IRuntimeGenerator
{
    public string Name => "delegates";

    public void Generate(RuntimeGenerationContext context, RuntimeText text)
    {
        // ---- delegates: [+8] target (0 = static), [+16] function. A
        // multicast delegate (M12.CoreLib's CorlibDelegate.Combine) is
        // an object of the same type with [+16] = 0 and [+8] = its
        // invocation list, a Delegate[] of two or more single-cast delegates.
        text.Add($"""
            global m12_rt_dlg_ctor
            m12_rt_dlg_ctor:                ; rcx = delegate, rdx = target object (or 0), r8 = function
                mov [rcx{At.DelegateTarget}], rdx
                mov [rcx{At.DelegateFunction}], r8
                ret
            global m12_rt_dlg_target
            m12_rt_dlg_target:              ; rcx = delegate -> rax = [+8] (the target, or a multicast's list)
                mov rax, [rcx{At.DelegateTarget}]
                ret
            global m12_rt_dlg_function
            m12_rt_dlg_function:            ; rcx = delegate -> rax = [+16] (the code; 0 = multicast)
                mov rax, [rcx{At.DelegateFunction}]
                ret
            """);

        text.Add($"""
            global m12_rt_dlg_multi_new
            m12_rt_dlg_multi_new:           ; rcx = a delegate of the type, rdx = the list -> rax = a new multicast delegate (0: no memory)
                push rcx                    ; both on the stack across the allocation (a conservative region)
                push rdx
                mov ecx, 24
                call m12_rt_alloc
                pop rdx
                pop rcx
                test rax, rax
                jz .r
                mov r8, [rcx]
                mov [rax], r8               ; the same type (vtable)
                mov r8d, dword [rcx{At.GcLayout}]
                mov dword [rax{At.GcLayout}], r8d      ; the same GC layout ([+8] a reference)
                mov [rax{At.DelegateTarget}], rdx
                mov qword [rax{At.DelegateFunction}], 0
            .r:
                ret
            """);
        for (int n = 1; n <= context.Abi.MaxArgCount; n++)
        {
            // n = arguments including the delegate itself
            text.Add($"""
                global m12_rt_dlg_invoke{n}
                m12_rt_dlg_invoke{n}:
                    test rcx, rcx
                    jz m12_rt_throw_null
                    mov rax, [rcx{At.DelegateFunction}]
                    test rax, rax
                    jz near m12_rt_dlg_multi{n}     ; near: the distance grows with n (NASM label-redef-late)
                    mov r10, [rcx{At.DelegateTarget}]
                    test r10, r10
                    jz .static
                    mov rcx, r10                 ; closed over an instance: this = target
                    jmp rax
                .static:                         ; static target: every argument moves down one slot
                    mov rcx, rdx
                    mov rdx, r8
                    mov r8, r9
                """);
            if (n >= 5)
                text.Add("    mov r9, [rsp+8]");
            for (int k = 0; k < n - 5; k++)
            {
                text.Add($"""
                        mov r11, [rsp+{16 + 8 * k}]
                        mov [rsp+{8 + 8 * k}], r11
                    """);
            }
            text.Add("    jmp rax");
            // a multicast delegate: every delegate of the list in order with
            // the same arguments; the last one's result. An exception stops
            // the loop and unwinds through it (to the try frame's rsp). The
            // frame keeps no rbp: the GC reads it conservatively.
            int m = Math.Max(0, n - 4);         // stack-passed arguments, at [rsp+8+8k] on entry
            text.Add($"""
                m12_rt_dlg_multi{n}:             ; rcx = multicast delegate, its arguments in rdx r8 r9 [rsp+8..]
                    sub rsp, 48                 ; [0] list, [8] rdx, [16] r8, [24] r9, [32] next index, [40] result
                    mov rax, [rcx{At.DelegateTarget}]
                    mov [rsp], rax
                    mov [rsp+8], rdx
                    mov [rsp+16], r8
                    mov [rsp+24], r9
                    mov qword [rsp+32], 0
                    mov qword [rsp+40], 0
                .next:
                    mov rax, [rsp]
                    mov r10, [rsp+32]
                    cmp r10d, dword [rax{At.ArrayLength}]
                    jae near .done
                    mov rcx, [rax+r10*8]
                    inc r10
                    mov [rsp+32], r10
                """);
            if (m > 0)
            {
                text.Add("    lea r11, [rsp+56]           ; the caller's stack arguments");
                for (int k = m - 1; k >= 0; k--)
                    text.Add($"    push qword [r11+{8 * k}]");
            }
            text.Add($"""
                    mov rdx, [rsp+{8 + 8 * m}]
                    mov r8, [rsp+{16 + 8 * m}]
                    mov r9, [rsp+{24 + 8 * m}]
                    call m12_rt_dlg_invoke{n}
                """);
            if (m > 0)
                text.Add($"    add rsp, {8 * m}");
            text.Add("""
                    mov [rsp+40], rax
                    jmp .next
                .done:
                    mov rax, [rsp+40]
                    add rsp, 48
                    ret
                """);
        }
    }
}
