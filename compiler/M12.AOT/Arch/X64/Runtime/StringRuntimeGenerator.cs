using M12.AOT.Runtime;
using M12.AOT.CodeGen;
using static M12.Abi.ObjectABI;
using At = M12.AOT.CodeGen.ObjectLayout;
using M12.AOT.Output;

namespace M12.AOT.X64;

/// <summary>New strings, ToString and GetHashCode of the primitives (`this` is a pointer to the value), and
/// System.Math's cores.</summary>
public sealed class StringRuntimeGenerator : IRuntimeGenerator
{
    public string Name => "strings";

    private const int StringMaxLength = 0x3FFFFFDF;     // .NET's

    public void Generate(RuntimeGenerationContext context, RuntimeText text)
    {
        // `fixed (char* p = s)`: String.GetPinnableReference (or, in older C#,
        // the string's address + RuntimeHelpers.OffsetToStringData)
        text.Add($"""
            global m12_rt_string_get_pinnable_reference
            m12_rt_string_get_pinnable_reference:
                lea rax, [rcx+{STR_CHARS}]
                ret
            global m12_rt_offset_to_string_data
            m12_rt_offset_to_string_data:
                mov eax, {STR_CHARS}
                ret
            """);

        // Every new string comes from here (StringObject is the layout).
        text.Add($"""
            ; m12_rt_str_new: ecx = length -> rax = a new string of that many NUL characters,
            ; 0: no memory, or a length .NET refuses too. Keeps every register but rax, r10, r11.
            global m12_rt_str_new
            m12_rt_str_new:
                cmp ecx, 0x{StringMaxLength:X}
                ja .no
                push rcx
                lea ecx, [rcx*2 + {STR_CHARS + 2}]     ; the characters and the NUL
                call m12_rt_alloc            ; zeroed
                pop rcx
                test rax, rax
                jz .r
            """);
        // a string's block holds no reference (docs/GC.md section 12); r11 is free here
        if (context.Runtime.GcLayouts)
            text.Add($"""
                    lea r11, [rel m12_gcl_none]
                    mov [rax{At.GcLayout}], r11d            ; GC layout: no references
                """);
        text.Add($"""
                lea r11, [rel m12_type_System_String]
                mov [rax], r11
                mov [rax+{STR_LENGTH}], ecx
            .r:
                ret
            .no:
                xor eax, eax
                ret
            ; m12_rt_fmt_dec: rax = magnitude (unsigned), r8b = 1 for a '-' -> rax = new string
            global m12_rt_fmt_dec
            m12_rt_fmt_dec:
                push rbx
                sub rsp, 32
                lea r9, [rsp+32]
                mov ebx, 10
            .d:
                xor edx, edx
                div rbx
                add dl, 48
                dec r9
                mov [r9], dl
                test rax, rax
                jnz .d
                test r8b, r8b
                jz .ns
                dec r9
                mov byte [r9], 45
            .ns:
                lea rcx, [rsp+32]
                sub rcx, r9                  ; length
                call m12_rt_str_new          ; preserves rcx and r9
                test rax, rax
                jz .done
                lea r10, [rax+{STR_CHARS}]
            .w:
                movzx edx, byte [r9]
                mov [r10], dx
                inc r9
                add r10, 2
                dec ecx
                jnz .w
            .done:
                add rsp, 32
                pop rbx
                ret
            global m12_rt_fmt_signed
            m12_rt_fmt_signed:              ; rax = signed 64-bit value
                xor r8d, r8d
                test rax, rax
                jns m12_rt_fmt_dec
                neg rax
                mov r8b, 1
                jmp m12_rt_fmt_dec
            """);
        foreach (var (k, load, signed) in new[] {
                     ("i4", "movsxd rax, dword [rcx]", true), ("u4", "mov eax, dword [rcx]", false),
                     ("i8", "mov rax, qword [rcx]", true), ("u8", "mov rax, qword [rcx]", false),
                     ("i2", "movsx rax, word [rcx]", true), ("u2", "movzx eax, word [rcx]", false),
                     ("i1", "movsx rax, byte [rcx]", true), ("u1", "movzx eax, byte [rcx]", false) })
        {
            text.Add($"""
                global m12_rt_{k}_tostring
                m12_rt_{k}_tostring:
                    {load}
                """);
            if (signed)
                text.Add("    jmp m12_rt_fmt_signed");
            else
            {
                text.Add("""
                        xor r8d, r8d
                        jmp m12_rt_fmt_dec
                    """);
            }
        }
        text.Add($"""
            global m12_rt_bool_tostring
            m12_rt_bool_tostring:
                lea rax, [rel m12_rt_str_false]
                cmp byte [rcx], 0
                je .r
                lea rax, [rel m12_rt_str_true]
            .r:
                ret
            global m12_rt_char_tostring
            m12_rt_char_tostring:           ; a one-character string
                movzx edx, word [rcx]
                mov ecx, 1
                call m12_rt_str_new          ; preserves rdx
                test rax, rax
                jz .r
                mov [rax+{STR_CHARS}], dx
            .r:
                ret
            """);

        // System.Math's cores (M12.CoreLib's CorlibMath, intrinsics): a
        // double is its bits in rcx / rdx / rax (X64Float). Sqrt: sqrtsd,
        // correctly rounded. Exp / Log / Log10 / Pow: the x87 with 64-bit
        // significands (control word 0x037F for the call: round to nearest,
        // extended precision, all masked), stored once to a double; the
        // special cases are CorlibMath's own (C#).
        text.Add("""
            global m12_rt_f_sqrt
            m12_rt_f_sqrt:                  ; rcx = x -> rax = sqrt(x)
                movq xmm0, rcx
                sqrtsd xmm0, xmm0
                movq rax, xmm0
                ret
            m12_rt_f_enter:                 ; [rsp+8] = the frame of the caller below: cw saved at +16, set 0x037F
                fstcw [rsp+8+16]
                mov word [rsp+8+18], 0x037F
                fldcw [rsp+8+18]
                ret
            m12_rt_f_exp2:                  ; st0 = t -> st0 = 2^t
                fld st0
                frndint                     ; n (to nearest: |t - n| <= 1/2)
                fsub st1, st0               ; st1 = t - n
                fxch st1
                f2xm1
                fld1
                faddp st1, st0              ; 2^(t - n)
                fscale                      ; * 2^n
                fstp st1
                ret
            global m12_rt_f_ln
            m12_rt_f_ln:                    ; rcx = x > 0 -> rax = ln x
                sub rsp, 24
                mov [rsp], rcx
                call m12_rt_f_enter
                fldln2
                fld qword [rsp]
                fyl2x                       ; ln2 * log2 x
                jmp m12_rt_f_leave
            global m12_rt_f_log10
            m12_rt_f_log10:                 ; rcx = x > 0 -> rax = log10 x
                sub rsp, 24
                mov [rsp], rcx
                call m12_rt_f_enter
                fldlg2
                fld qword [rsp]
                fyl2x                       ; log10(2) * log2 x
                jmp m12_rt_f_leave
            global m12_rt_f_exp
            m12_rt_f_exp:                   ; rcx = x (finite, not past the limits) -> rax = e^x
                sub rsp, 24
                mov [rsp], rcx
                call m12_rt_f_enter
                fldl2e
                fmul qword [rsp]            ; x * log2 e
                call m12_rt_f_exp2
                jmp m12_rt_f_leave
            global m12_rt_f_pow
            m12_rt_f_pow:                   ; rcx = x > 0 finite, rdx = y finite -> rax = x^y
                sub rsp, 24
                mov [rsp], rcx
                mov [rsp+8], rdx
                call m12_rt_f_enter
                fld qword [rsp+8]
                fld qword [rsp]
                fyl2x                       ; y * log2 x
                call m12_rt_f_exp2
            m12_rt_f_leave:                 ; st0 = the result -> rax, the caller's control word back
                fstp qword [rsp]
                fldcw [rsp+16]
                mov rax, [rsp]
                add rsp, 24
                ret
            """);
        // GetHashCode exactly as the CLR computes it for each primitive
        var hashes = new (string K, string[] Body)[] {
            ("i4", new[] { "mov eax, dword [rcx]" }),
            ("u4", new[] { "mov eax, dword [rcx]" }),
            ("i8", new[] { "mov rax, qword [rcx]", "mov rdx, rax", "shr rdx, 32", "xor eax, edx" }),
            ("u8", new[] { "mov rax, qword [rcx]", "mov rdx, rax", "shr rdx, 32", "xor eax, edx" }),
            ("i2", new[] { "movsx eax, word [rcx]" }),   // .NET Core: the value itself
            ("u2", new[] { "movzx eax, word [rcx]" }),
            ("i1", new[] { "movsx eax, byte [rcx]" }),
            ("u1", new[] { "movzx eax, byte [rcx]" }),
            ("bool", new[] { "movzx eax, byte [rcx]", "test eax, eax", "setnz al" }),
            ("char", new[] { "movzx eax, word [rcx]", "mov edx, eax", "shl edx, 16", "or eax, edx" }),
        };
        foreach (var (k, body) in hashes)
        {
            text.Add($"""
                global m12_rt_{k}_hash
                m12_rt_{k}_hash:
                """);
            foreach (var line in body)
                text.Add("    " + line);
            text.Add("    ret");
        }

        text.Add(OutputSections.Constants);
        text.Add(StaticDataGenerator.StringObject("m12_rt_str_true", "True"));
        text.Add(StaticDataGenerator.StringObject("m12_rt_str_false", "False"));
    }
}
