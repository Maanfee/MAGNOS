using M12.AOT.Runtime;
using static M12.Abi.ObjectABI;
using At = M12.AOT.CodeGen.ObjectLayout;
using M12.AOT.Output;

namespace M12.AOT.X64;

/// <summary>Type tests and casts, of objects and arrays, and System.Type's and MemberInfo's reads of a descriptor.</summary>
public sealed class TypeSystemRuntimeGenerator : IRuntimeGenerator
{
    public string Name => "types";

    public void Generate(RuntimeGenerationContext context, RuntimeText text)
    {
        // the interface is not in the type's list: false - but for an array, a
        // string or a primitive against one it has in .NET, an exception
        // (IsArrayInterface, IsStringInterface, IsPrimitiveInterface)
        text.Add($"""
            ; m12_rt_iface_miss: r8 = a descriptor, rdx = an interface it does not list -> eax = 0. Clobbers r9.
            m12_rt_iface_miss:
                test qword [rdx{At.TypeFlags}], {TYPE_FLAG_ARRAY_IFACE}+{TYPE_FLAG_STRING_IFACE}+{TYPE_FLAG_PRIMITIVE_IFACE}
                jz .no
                test qword [rdx{At.TypeFlags}], {TYPE_FLAG_PRIMITIVE_IFACE}
                jz .str
                test qword [r8{At.TypeFlags}], {TYPE_FLAG_PRIMITIVE}
                jnz m12_rt_throw_notsup      ; a primitive
            .str:
                test qword [rdx{At.TypeFlags}], {TYPE_FLAG_STRING_IFACE}
                jz .arr
                lea r9, [rel m12_type_System_String]
                cmp r8, r9
                je m12_rt_throw_notsup
            .arr:
                test qword [rdx{At.TypeFlags}], {TYPE_FLAG_ARRAY_IFACE}
                jz .no
                test qword [r8{At.TypeFlags}], {TYPE_FLAG_ARRAY}
                jnz m12_rt_throw_notsup      ; an array
            .no:
                xor eax, eax
                ret
            """);

        // ---- casts
        text.Add($"""
            ; m12_rt_isinst: rcx = object (or 0), rdx = target descriptor -> rax = object or 0
            global m12_rt_isinst
            m12_rt_isinst:
                xor eax, eax
                test rcx, rcx
                jz .done
                call m12_rt_arr_desc         ; an array has no header: its type from arr-4
                test rax, rax
                jz .object
                mov r8, rax                  ; an array type: System.Array, Object (no interfaces)
                call m12_rt_desc_is
                test eax, eax
                jz .done
                mov rax, rcx
                ret
            .object:
                call m12_rt_is_type          ; a Type as an object: `is Type` / MemberInfo / object
                jz .typeobj
                mov r8, [rcx]                ; the object's descriptor
                test r8, r8
                jz .done
                test qword [rdx{At.TypeFlags}], {TYPE_FLAG_INTERFACE}       ; target is an interface?
                jnz .iface
            .walk:
                cmp r8, rdx
                je .yes
                mov r8, [r8{At.TypeParent}]               ; parent
                test r8, r8
                jnz .walk
                ret
            .iface:
                mov r9, [r8{At.TypeInterfaces}]              ; flattened interface list
                test r9, r9
                jz m12_rt_iface_miss
                mov r10, [r9]
            .il:
                test r10, r10
                jz m12_rt_iface_miss
                add r9, 8
                cmp [r9], rdx
                je .yes
                dec r10
                jmp .il
            .yes:
                mov rax, rcx
            .done:
                ret
            .typeobj:
            """);
        foreach (string baseOfType in new[] { context.TypeDescriptor("System", "Type"), context.TypeDescriptor("System.Reflection", "MemberInfo"), context.TypeDescriptor("System", "Object") })
        {
            text.Add($"""
                    lea r8, [rel {baseOfType}]
                    cmp rdx, r8
                    je .yes
                """);
        }
        text.Add("""
                xor eax, eax
                ret
            """);
        // the descriptors are the linker script's range m12_types_start .. _end
        // (the array types' in it too); an image whose script has none (the EFI
        // loader) has no Type as an object. An object is above the range (a heap,
        // .bss) or a literal below it.
        text.Weak(OutputSections.TypesStart);
        text.Weak(OutputSections.TypesEnd);
        text.Add($"""
            ; m12_rt_is_type: rcx = a reference -> ZF = 1 when it is a Type (a descriptor). Clobbers r8.
            global m12_rt_is_type
            m12_rt_is_type:
                mov r8, m12_types_end
                cmp rcx, r8
                jae .no
                mov r8, m12_types_start
                cmp rcx, r8
                jb .no
                cmp r8, r8                   ; ZF = 1
                ret
            .no:
                test rsp, rsp                ; ZF = 0
                ret

            ; m12_rt_castclass: as isinst, but a non-null object of another type throws InvalidCastException
            ; m12_rt_unbox_like: rax = a box, rbx = a primitive's descriptor, ecx = its element type code;
            ; returns when the box holds that primitive or an enum of it, else InvalidCastException (rax kept)
            global m12_rt_unbox_like
            m12_rt_unbox_like:
                push rcx
                push rax
                mov rcx, rax
                call m12_rt_gettype            ; (an array's descriptor is not in its first word)
                mov rdx, rax
                pop rax
                pop rcx
                cmp rdx, rbx
                je .r
                test dword [rdx{At.TypeFlags}], {TYPE_FLAG_ENUM}
                jz m12_rt_throw_cast
                mov rdx, [rdx{At.TypeEnumTable}]
                cmp [rdx+8], rcx
                jne m12_rt_throw_cast
            .r:
                ret
            global m12_rt_castclass
            m12_rt_castclass:
                xor eax, eax
                test rcx, rcx
                jz .r
                call m12_rt_isinst
                test rax, rax
                jz m12_rt_throw_cast
            .r:
                ret
            """);

        // ---- arrays (EmitArrayTypes: the descriptor in the dword at arr-4)
        text.Add($"""
            ; m12_rt_arr_desc: rcx = a reference (or 0) -> rax = its array type descriptor, 0 = not
            ; an array (or one without a descriptor). Only compares the dword at rcx-4 with the
            ; descriptor range - never reads through it. Clobbers rax, r8.
            global m12_rt_arr_desc
            m12_rt_arr_desc:
                xor eax, eax
                test rcx, rcx
                jz .r
                mov eax, dword [rcx{At.ArrayType}]
                lea r8, [rel m12_arrtypes_start]
                cmp rax, r8
                jb .no
                lea r8, [rel m12_arrtypes_end]
                cmp rax, r8
                jb .r
            .no:
                xor eax, eax
            .r:
                ret
            ; m12_rt_desc_is: r8 = a type descriptor, rdx = the target -> eax = 1 when r8 is
            ; rdx, derives from it or implements it. Clobbers r8, r9, r10.
            global m12_rt_desc_is
            m12_rt_desc_is:
                test qword [rdx{At.TypeFlags}], {TYPE_FLAG_INTERFACE}
                jnz .iface
            .walk:
                cmp r8, rdx
                je .yes
                mov r8, [r8{At.TypeParent}]
                test r8, r8
                jnz .walk
                xor eax, eax
                ret
            .iface:
                mov r9, [r8{At.TypeInterfaces}]
                test r9, r9
                jz m12_rt_iface_miss
                mov r10, [r9]
            .il:
                test r10, r10
                jz m12_rt_iface_miss
                add r9, 8
                cmp [r9], rdx
                je .yes
                dec r10
                jmp .il
            .yes:
                mov eax, 1
                ret
            ; m12_rt_arr_assignable: r8 = an array type, rdx = a target array type -> eax = 1 when
            ; an r8 array is an rdx array: the same type, or both with reference elements and
            ; r8's element is rdx's (covariance, ECMA I.8.7.1); value elements: the same reduced
            ; type ([+16]: int[] is uint[], an enum-of-int[] is int[]). Clobbers r8 - r11, rdx.
            global m12_rt_arr_assignable
            m12_rt_arr_assignable:
            .top:
                cmp r8, rdx
                je .yes
                mov r11, [r8{At.ArrayTypeRank}]              ; T[,] is no T[]
                cmp r11, [rdx{At.ArrayTypeRank}]
                jne .no
                mov r11, [r8{At.ArrayTypeReduced}]             ; 0 = reference element, else the reduced value type
                test r11, r11
                jz .refs
                cmp r11, [rdx{At.ArrayTypeReduced}]
                je .yes
                jmp .no
            .refs:
                cmp qword [rdx{At.ArrayTypeReduced}], 0
                jne .no
                mov r8, [r8]                 ; the element types
                mov rdx, [rdx]
                lea r11, [rel m12_type_System_Object]
                cmp rdx, r11
                je .yes
                lea r11, [rel m12_arrtypes_start]
                cmp rdx, r11
                jb .cls
                lea r11, [rel m12_arrtypes_end]
                cmp rdx, r11
                jae .cls
                lea r11, [rel m12_arrtypes_start]   ; the target's element is an array type:
                cmp r8, r11                          ; so must r8's be - one level down
                jb .no
                lea r11, [rel m12_arrtypes_end]
                cmp r8, r11
                jae .no
                jmp .top
            .cls:
                jmp m12_rt_desc_is
            .no:
                xor eax, eax
                ret
            .yes:
                mov eax, 1
                ret
            ; m12_rt_isinst_arr: rcx = object (or 0), rdx = target array type -> rax = object or 0
            global m12_rt_isinst_arr
            m12_rt_isinst_arr:
                call m12_rt_arr_desc
                test rax, rax
                jz .r
                mov r8, rax
                call m12_rt_arr_assignable
                test eax, eax
                jz .r
                mov rax, rcx
            .r:
                ret
            ; m12_rt_castclass_arr: as isinst_arr; a non-null object of another type throws InvalidCastException
            global m12_rt_castclass_arr
            m12_rt_castclass_arr:
                xor eax, eax
                test rcx, rcx
                jz .r
                call m12_rt_isinst_arr
                test rax, rax
                jz m12_rt_throw_cast
            .r:
                ret
            ; m12_rt_stelem_check: rax = array, rcx = the stored reference (not null): the array's
            ; element type must accept it (stelem.ref on a covariant array, ECMA III.4.26),
            ; else ArrayTypeMismatchException. Every register is kept.
            global m12_rt_stelem_check
            m12_rt_stelem_check:
                push rdx
                push r8
                push r9
                push r10
                push r11
                push rax
                push rcx
                mov rcx, rax
                call m12_rt_arr_desc
                test rax, rax
                jz .ok                       ; an array without a descriptor: unchecked
                mov rdx, [rax]               ; the element type
                lea r8, [rel m12_type_System_Object]
                cmp rdx, r8
                je .ok
                lea r8, [rel m12_type_System_Type]
                cmp rdx, r8                  ; a Type[]: its values are descriptors, not objects
                je .ok                       ; (typeof, GetGenericArguments - reflection 2.7)
                mov rcx, [rsp]               ; the value: an array itself?
                call m12_rt_arr_desc
                test rax, rax
                jz .obj
                mov r8, rax
                lea r9, [rel m12_arrtypes_start]
                cmp rdx, r9
                jb .cls
                lea r9, [rel m12_arrtypes_end]
                cmp rdx, r9
                jae .cls
                call m12_rt_arr_assignable
                jmp .test
            .obj:
                call m12_rt_is_type          ; a Type into a MemberInfo[] ...
                jnz .own
                call m12_rt_isinst
                test rax, rax
                jz m12_rt_throw_arrtype
                jmp .ok
            .own:
                mov r8, [rcx]                ; the value's descriptor
            .cls:
                call m12_rt_desc_is
            .test:
                test eax, eax
                jz m12_rt_throw_arrtype
            .ok:
                pop rcx
                pop rax
                pop r11
                pop r10
                pop r9
                pop r8
                pop rdx
                ret
            """);

        text.Add($"""
            global m12_rt_gettype
            m12_rt_gettype:                 ; rcx = this -> rax = its descriptor (a Type); an array's from arr-4
                test rcx, rcx
                jz m12_rt_throw_null
                call m12_rt_arr_desc
                test rax, rax
                jnz .r
                call m12_rt_is_type
                jz .t
                mov rax, [rcx]
            .r:
                ret
            .t:
                lea rax, [rel {context.TypeDescriptor("System", "Type")}]   ; a Type's own type
                ret
            """);

        // MemberInfo.Name / DeclaringType (see the mapping above): a reflection
        // object carries REFL_MEMBER_MARK at +8; a descriptor's +8 is slot 1 (a
        // code address below 4 GB) - never the marker
        text.Add($"""
            global m12_rt_member_name
            m12_rt_member_name:             ; rcx = a Type or a ReflMember -> rax = its name
                mov rax, 0x{REFL_MEMBER_MARK:X}
                cmp [rcx{At.MemberMarker}], rax
                jne .type
                mov rax, [rcx{At.MemberName}]
                ret
            .type:
                mov rax, [rcx{At.TypeName}]
                ret
            global m12_rt_member_declaring
            m12_rt_member_declaring:        ; rcx = a Type or a ReflMember -> rax = the declaring type
                mov rax, 0x{REFL_MEMBER_MARK:X}
                cmp [rcx{At.MemberMarker}], rax
                jne .type
                mov rax, [rcx{At.MemberDeclaring}]
                ret
            .type:
                mov rax, [rcx{At.TypeReflection}]            ; Type.DeclaringType: its reflection table's word (ReflectionTables.cs)
                test rax, rax
                jz m12_rt_throw_notsup       ; a type without one
                mov rax, [rax{At.ReflectionDeclaring}]
                ret
            """);
        // the reflection tables of the program, gathered by its linker script (build.sh
        // make_ld); weak: the kernel and the EFI loader have none
        text.Weak(OutputSections.ReflectionIndexStart);
        text.Weak(OutputSections.ReflectionIndexEnd);
        text.Add("""
            global m12_rt_refl_index
            m12_rt_refl_index:              ; ecx = 0: the first word, 1: past the last
                mov rax, m12_refl_index_start
                test ecx, ecx
                jz .i
                mov rax, m12_refl_index_end
            .i:
                ret
            global m12_rt_type_from_handle
            m12_rt_type_from_handle:        ; RuntimeTypeHandle == Type == the descriptor
                mov rax, rcx
                ret
            """);

        text.Add($"""
            global m12_rt_type_ne
            m12_rt_type_ne:
                xor eax, eax
                cmp rcx, rdx
                setne al
                ret
            global m12_rt_type_name
            m12_rt_type_name:
                mov rax, [rcx{At.TypeName}]
                ret
            global m12_rt_type_fullname
            m12_rt_type_fullname:
                mov rax, [rcx{At.TypeFullName}]
                ret
            global m12_rt_type_isarray
            m12_rt_type_isarray:            ; Type.IsArray: the descriptor's TYPE_FLAG_ARRAY
                xor eax, eax
                test qword [rcx{At.TypeFlags}], {TYPE_FLAG_ARRAY}
                setnz al
                ret
            global m12_rt_type_elem
            m12_rt_type_elem:               ; Type.GetElementType(): an array type's element, else null
                xor eax, eax
                test qword [rcx{At.TypeFlags}], {TYPE_FLAG_ARRAY}
                jz .r
                mov rax, [rcx]
            .r:
                ret
            """);
    }
}
