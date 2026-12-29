using M12.AOT.Runtime;
using At = M12.AOT.CodeGen.ObjectLayout;

namespace M12.AOT.X64;

/// <summary>System.Object's methods, Equals of boxed and plain primitives, and raw objects.</summary>
public sealed class ObjectRuntimeGenerator : IRuntimeGenerator
{
    public string Name => "objects";

    public void Generate(RuntimeGenerationContext context, RuntimeText text)
    {
        text.Add($"""
            global m12_rt_obj_tostring
            m12_rt_obj_tostring:            ; rcx = this -> the type's full name
                mov rax, [rcx]
                mov rax, [rax{At.TypeFullName}]
                ret
            global m12_rt_obj_equals
            m12_rt_obj_equals:              ; rcx, rdx -> eax = reference equality
                xor eax, eax
                cmp rcx, rdx
                sete al
                ret
            global m12_rt_obj_hash
            m12_rt_obj_hash:                ; rcx = this -> eax = address-derived hash
                mov rax, rcx
                shr rax, 3
                imul eax, eax, 0x9E3779B1
                ret
            """);

        // the System.Object virtual methods through a receiver that may be an
        // array (static type object / an array / System.Array): an array has
        // no header to dispatch through - ToString = its type's full name,
        // Equals = reference equality, GetHashCode = from its address, as
        // corlib's defaults; anything else dispatches through its slot 0..2.
        // A Type has none either: ToString = its full name, the others the same.
        foreach (var (name, slot, arrBody, typeBody) in new[] {
                     ("tostring", 0, new[] { $"    mov rax, [rax{At.TypeFullName}]" }, $"    mov rax, [rcx{At.TypeFullName}]"),
                     ("equals", 1, new[] { "    xor eax, eax", "    cmp rcx, rdx", "    sete al" }, ""),
                     ("hash", 2, new[] { "    mov rax, rcx", "    shr rax, 3", "    imul eax, eax, 0x9E3779B1" }, "") })
        {
            text.Add($"""
                global m12_rt_vobj_{name}
                m12_rt_vobj_{name}:           ; rcx = this (not null), rdx = argument
                    call m12_rt_arr_desc
                    test rax, rax
                    jnz .arr
                    call m12_rt_is_type
                """);
            text.Add(typeBody.Length > 0 ? "    jz .type" : "    jz .arr");
            text.Add($"""
                    mov rax, [rcx]
                    jmp [rax+{slot * 8}]
                """);
            if (typeBody.Length > 0)
            {
                text.Add(".type:");
                text.Add(typeBody);
                text.Add("    ret");
            }
            text.Add(".arr:");
            foreach (var line in arrBody)
                text.Add(line);
            text.Add("    ret");
        }
        // static object.Equals(a, b), corlib's rule: a == b -> true; either
        // null -> false; else a.Equals(b) (virtual; an array: reference)
        text.Add("""
            global m12_rt_obj_equals_static
            m12_rt_obj_equals_static:       ; rcx = a, rdx = b -> eax
                cmp rcx, rdx
                je .same
                test rcx, rcx
                jz .no
                test rdx, rdx
                jz .no
                jmp m12_rt_vobj_equals
            .same:
                mov eax, 1
                ret
            .no:
                xor eax, eax
                ret
            """);

        // Environment.CurrentManagedThreadId: an M12 process has one thread
        // (an iterator's GetEnumerator compares it with its creator's).
        text.Add("""
            global m12_rt_thread_id
            m12_rt_thread_id:
                mov eax, 1
                ret
            """);

        // ---- boxed values: Equals compares type + payload bytes
        text.Add($"""
            global m12_rt_box_equals
            m12_rt_box_equals:              ; rcx = box, rdx = other object -> eax
                xor eax, eax
                test rdx, rdx
                jz .r
                mov r8, [rcx]
                cmp r8, [rdx]
                jne .r
                mov r9, [r8{At.TypeValueSize}]              ; payload size
                xor r10d, r10d
            .l:
                cmp r10, r9
                jae .eq
                mov r11b, [rcx+r10{At.BoxValue}]
                cmp r11b, [rdx+r10{At.BoxValue}]
                jne .r
                inc r10
                jmp .l
            .eq:
                mov eax, 1
            .r:
                ret
            global m12_rt_box_hash_struct
            m12_rt_box_hash_struct:         ; rcx = boxed struct -> eax = hash of its first 4 bytes
                mov eax, [rcx{At.BoxValue}]
                ret
            """);

        // The reference in a slot (M12.CoreLib's CorlibString.SlotString /
        // SlotObject, intrinsics): a span element of a reference type, which
        // C# there sees as a Ref<R> (the instantiator: R itself), by address.
        text.Add("""
            global m12_rt_slot_load
            m12_rt_slot_load:               ; rcx = the slot's address -> rax = the reference in it
                mov rax, [rcx]
                ret
            """);

        foreach (var k in new[] { "i4", "u4", "i8", "u8", "i2", "u2", "i1", "u1", "bool", "char" })
        {
            // the boxed forms (vtable slots): `this` is the box
            text.Add($"""
                global m12_rt_box_tostring_{k}
                m12_rt_box_tostring_{k}:
                    add rcx, 8
                    jmp m12_rt_{k}_tostring
                global m12_rt_box_hash_{k}
                m12_rt_box_hash_{k}:
                    add rcx, 8
                    jmp m12_rt_{k}_hash
                """);
            // x.Equals(object o): o must be a boxed value of the same type
            text.Add($"""
                global m12_rt_{k}_equals_obj
                m12_rt_{k}_equals_obj:
                    sub rcx, 8                   ; as if it were boxed (only the payload at +8 is read)
                    lea rax, [rel m12_type_System_{PrimName(k)}]
                    xor r8d, r8d
                    test rdx, rdx
                    jz .no
                    cmp [rdx], rax
                    jne .no
                """);
            int sz = k switch { "i8" or "u8" => 8, "i4" or "u4" => 4, "i2" or "u2" or "char" => 2, _ => 1 };
            string reg = sz switch { 8 => "r9", 4 => "r9d", 2 => "r9w", _ => "r9b" };
            text.Add($"""
                    mov {reg}, [rcx{At.BoxValue}]
                    cmp {reg}, [rdx{At.BoxValue}]
                    sete r8b
                .no:
                    movzx eax, r8b
                    ret
                """);
        }

        foreach (var (sz, reg) in new[] { (1, "dl"), (2, "dx"), (4, "edx"), (8, "rdx") })
        {
            text.Add($"""
                global m12_rt_eq{sz}
                m12_rt_eq{sz}:                     ; x.Equals(T y): rcx = &x, rdx = y
                    xor eax, eax
                    cmp [rcx], {reg}
                    sete al
                    ret
                """);
        }

        // an object of a type known only at run time (reflection: Activator,
        // boxing a field / argument / result): rcx = descriptor, edx = bytes,
        // r8 = GC layout label or 0 -> rax = the zeroed object (0: no memory)
        text.Add($"""
            global m12_rt_new_raw
            m12_rt_new_raw:
                push rcx
                push r8
                mov ecx, edx
                call m12_rt_alloc
                pop r8
                pop rcx
                test rax, rax
                jz .done
                mov [rax], rcx
                test r8, r8
                jz .done
                mov dword [rax{At.GcLayout}], r8d       ; GC layout
            .done:
                ret
            """);
    }

    private static string PrimName(string k) => k switch
    {
        "i4" => "Int32", "u4" => "UInt32", "i8" => "Int64", "u8" => "UInt64", "i2" => "Int16", "u2" => "UInt16",
        "i1" => "SByte", "u1" => "Byte", "bool" => "Boolean", _ => "Char",
    };
}
