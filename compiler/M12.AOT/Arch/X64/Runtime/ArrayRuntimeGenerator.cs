using M12.AOT.Runtime;
using At = M12.AOT.CodeGen.ObjectLayout;

namespace M12.AOT.X64;

/// <summary>Array.Length and Rank, the program's array types, and array initializers.</summary>
public sealed class ArrayRuntimeGenerator : IRuntimeGenerator
{
    public string Name => "arrays";

    public void Generate(RuntimeGenerationContext context, RuntimeText text)
    {
        text.Add($"""
            global m12_rt_arr_length
            m12_rt_arr_length:              ; Array.Length
                test rcx, rcx
                jz m12_rt_throw_null
                mov eax, dword [rcx{At.ArrayLength}]
                ret
            global m12_rt_arr_rank
            m12_rt_arr_rank:                ; Array.Rank
                test rcx, rcx
                jz m12_rt_throw_null
                mov eax, dword [rcx{At.ArrayType}]          ; its type's descriptor: element, rank, ...
                mov eax, dword [rax{At.ArrayTypeRank}]
                ret
            """);

        // every array type's descriptor of the program: ArrayTypeWords qwords each
        // from the first address on (Bcl/CorlibArray.cs CreateInstance)
        text.Add("""
            global m12_rt_arrtypes
            m12_rt_arrtypes:                ; ecx = 0: the first, 1: past the last
                lea rax, [rel m12_arrtypes_start]
                test ecx, ecx
                jz .r
                lea rax, [rel m12_arrtypes_end]
            .r:
                ret
            """);

        // ---- array initializers (RuntimeHelpers.InitializeArray)
        text.Add("""
            global m12_rt_init_array
            m12_rt_init_array:              ; rcx = array data, rdx = field data (its byte count at [rdx-8])
                mov rdi, rcx
                mov rsi, rdx
                mov rcx, [rdx-8]
                cld
                rep movsb
                ret
            """);
    }
}
