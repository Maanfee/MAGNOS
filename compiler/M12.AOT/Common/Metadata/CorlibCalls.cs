using System.Reflection.Metadata;
using M12.AOT.IL;

namespace M12.AOT.Metadata;

/// <summary>Calls to corlib methods the runtime implements (Arch/X64/Runtime) or a virtual slot answers.</summary>
public static class CorlibCalls
{
    public readonly record struct ExternalMethod(string Label, int ArgCount, bool ReturnsVoid, bool IsInstance, bool IsVirtual, int VirtualSlot);

    /// <summary>
    /// A call to a corlib method (MemberRef) -> the runtime routine that
    /// implements it here, or a virtual slot. null = not supported (the call
    /// site then fails to compile, as before).
    /// </summary>
    public static ExternalMethod? Map(MetadataReader md, ObjectModel om, MemberReferenceHandle h, Dictionary<(string Name, int ParamCount), int> virtualSlot)
    {
        var mr = md.GetMemberReference(h);
        if (mr.GetKind() != MemberReferenceKind.Method)
            return null;
        string method = md.GetString(mr.Name);
        var parent = mr.Parent;
        var gen = Sig.GenericTypeOf(md, parent);
        string ns = "", type = "";
        if (gen.Kind == HandleKind.TypeReference)
            (ns, type) = Sig.TypeRefNames[(TypeReferenceHandle)gen];
        else if (gen.Kind == HandleKind.TypeDefinition)
        {
            var td = md.GetTypeDefinition((TypeDefinitionHandle)gen);
            (ns, type) = (md.GetString(td.Namespace), md.GetString(td.Name));
        }
        else
            return null;
        var blob = md.GetBlobReader(mr.Signature);
        var header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
            return null;   // generic methods are not supported
        int pc = blob.ReadCompressedInteger();
        bool hasThis = header.IsInstance;
        bool returnsVoid = Sig.ReadsVoid(ref blob);
        int argc = pc + (hasThis ? 1 : 0);

        if (hasThis && CorlibTypes.IsDelegateName(type))
        {
            if (method == ".ctor" && pc == 2)
                return new ExternalMethod("m12_rt_dlg_ctor", 3, true, true, false, -1);
            if (method == "Invoke")
                return new ExternalMethod($"m12_rt_dlg_invoke{argc}", argc, returnsVoid, true, false, -1);
            return null;
        }
        if (hasThis && method == ".ctor" && CorlibTypes.IsExceptionName(type) && pc <= 2)
        {
            // (), (string message), (Exception inner) - TargetInvocationException -
            // and (string message, Exception inner) (2.7)
            var pb = blob;
            var first = pc == 0 ? SignatureTypeCode.Invalid : pb.ReadSignatureTypeCode();
            if (pc == 0)
                return new ExternalMethod("m12_rt_ex_ctor0", argc, true, true, false, -1);
            if (pc == 1 && first == SignatureTypeCode.String && type is "ArgumentNullException" or "ArgumentOutOfRangeException" or "ObjectDisposedException")
                return new ExternalMethod("m12_rt_ex_ctor_param", argc, true, true, false, -1);
            if (pc == 1 && first == SignatureTypeCode.String)
                return new ExternalMethod("m12_rt_ex_ctor1", argc, true, true, false, -1);
            if (pc == 1 && first == SignatureTypeCode.TypeHandle)
                return new ExternalMethod("m12_rt_ex_ctor_inner", argc, true, true, false, -1);
            // two texts: ArgumentException(message, paramName), the others
            // (paramName or objectName, message); the name is kept in the inner
            // exception's place (M12.CoreLib.Bcl.CorlibException)
            if (pc == 2 && first == SignatureTypeCode.String && pb.ReadSignatureTypeCode() == SignatureTypeCode.String)
                return new ExternalMethod(type == "ArgumentException" ? "m12_rt_ex_ctor_msgparam" : type is "ArgumentNullException" or "ArgumentOutOfRangeException" or "ObjectDisposedException" ? "m12_rt_ex_ctor_named" : "m12_rt_ex_ctor_second", argc, true, true, false, -1);
            if (pc == 2 && first == SignatureTypeCode.String)
                return new ExternalMethod("m12_rt_ex_ctor2", argc, true, true, false, -1);
            return null;
        }
        if (hasThis && method == "GetType" && pc == 0 && CorlibTypes.IsExceptionName(type))    // Exception declares its own
            return new ExternalMethod("m12_rt_gettype", 1, false, true, false, -1);
        // virtual where a class of the unit overrides it (TypeDescriptors fills the
        // slot of every other exception type)
        if (hasThis && method == "get_Message" && CorlibTypes.IsExceptionName(type))
            return virtualSlot.TryGetValue(("get_Message", 0), out int ms) ? new ExternalMethod(om.ExceptionMessage, 1, false, true, true, ms)
                : new ExternalMethod(om.ExceptionMessage, 1, false, true, false, -1);
        if (hasThis && method == "get_InnerException" && pc == 0 && CorlibTypes.IsExceptionName(type))
            return new ExternalMethod("m12_rt_ex_inner", 1, false, true, false, -1);

        if (ns == "System" && (type == "Object" || type == "ValueType"))
        {
            if (method == "GetType" && pc == 0)
                return new ExternalMethod("m12_rt_gettype", 1, false, true, false, -1);
            if (method == "ReferenceEquals" && pc == 2 && !hasThis)
                return new ExternalMethod("m12_rt_obj_equals", 2, false, false, false, -1);
            // static object.Equals(a, b): same reference, else both non-null
            // and a.Equals(b) (C# roadmap 2.6)
            if (method == "Equals" && pc == 2 && !hasThis)
                return new ExternalMethod("m12_rt_obj_equals_static", 2, false, false, false, -1);
            if (hasThis && virtualSlot.TryGetValue((method + om.Names.SlotSuffix(h), pc), out int vs))
            {
                // the receiver may be an array (no header to dispatch through):
                // m12_rt_vobj_* checks for one, else dispatches
                // through the very slot (always 0..2: UnitMethods.Slots seeds them)
                string vobj = method switch { "ToString" => "m12_rt_vobj_tostring", "Equals" => "m12_rt_vobj_equals", "GetHashCode" => "m12_rt_vobj_hash", _ => "" };
                int vslot = method switch { "ToString" => 0, "Equals" => 1, _ => 2 };
                if (vobj.Length > 0 && vs == vslot)
                    return new ExternalMethod(vobj, argc, returnsVoid, true, false, -1);
                string dflt = method switch { "ToString" => "m12_rt_obj_tostring", "Equals" => "m12_rt_obj_equals", "GetHashCode" => "m12_rt_obj_hash", _ => "" };
                if (dflt.Length > 0)
                    return new ExternalMethod(dflt, argc, returnsVoid, true, true, vs);
            }
            return null;
        }
        // MemberInfo.Name / DeclaringType: the receiver is a Type (a descriptor)
        // or a reflection object of M12.CoreLib (CorlibReflection.cs's
        // ReflMember: marker at +8, name +16, declaring type +24) - the routine
        // tells them apart by the marker (2.7)
        if (ns == "System.Reflection" && type == "MemberInfo" && hasThis && pc == 0 && method is "get_Name" or "get_DeclaringType")
            return new ExternalMethod(method == "get_Name" ? "m12_rt_member_name" : "m12_rt_member_declaring", 1, false, true, false, -1);
        if ((ns == "System" && type == "Type") || (ns == "System.Reflection" && type == "MemberInfo"))
        {
            return (method, pc) switch
            {
                ("GetTypeFromHandle", 1) => new ExternalMethod("m12_rt_type_from_handle", 1, false, false, false, -1),
                ("op_Equality", 2) => new ExternalMethod("m12_rt_obj_equals", 2, false, false, false, -1),
                ("op_Inequality", 2) => new ExternalMethod("m12_rt_type_ne", 2, false, false, false, -1),
                ("get_Name", 0) => new ExternalMethod("m12_rt_type_name", 1, false, true, false, -1),
                ("get_FullName", 0) => new ExternalMethod("m12_rt_type_fullname", 1, false, true, false, -1),
                ("get_IsArray", 0) => new ExternalMethod("m12_rt_type_isarray", 1, false, true, false, -1),
                ("GetElementType", 0) => new ExternalMethod("m12_rt_type_elem", 1, false, true, false, -1),
                _ => null,
            };
        }
        // System.Array through a receiver typed Array (an array of any type)
        if (ns == "System" && type == "Array" && hasThis)
        {
            return (method, pc) switch
            {
                ("get_Length", 0) => new ExternalMethod("m12_rt_arr_length", 1, false, true, false, -1),
                ("get_Rank", 0) => new ExternalMethod("m12_rt_arr_rank", 1, false, true, false, -1),
                _ => null,
            };
        }
        if (ns == "System" && type == "Environment" && method == "get_CurrentManagedThreadId" && pc == 0 && !hasThis)
            return new ExternalMethod("m12_rt_thread_id", 0, false, false, false, -1);
        if (ns == "System.Runtime.CompilerServices" && type == "RuntimeHelpers" && method == "InitializeArray" && pc == 2)
            return new ExternalMethod("m12_rt_init_array", 2, true, false, false, -1);
        // float / double instance methods (ToString, Equals, ...) have no runtime
        // routine yet: not supported (the call site fails to compile).
        if (ns == "System" && (type == "Single" || type == "Double"))
            return null;
        if (ns == "System" && hasThis && CorlibTypes.PrimitiveSize(type, out _, out _) > 0)
        {
            string k = CorlibTypes.PrimKind(type);
            if (method == "ToString" && pc == 0)
                return new ExternalMethod($"m12_rt_{k}_tostring", 1, false, true, false, -1);
            if (method == "GetHashCode" && pc == 0)
                return new ExternalMethod($"m12_rt_{k}_hash", 1, false, true, false, -1);
            if (method == "Equals" && pc == 1)
            {
                var pb = blob;
                byte et = pb.ReadByte();
                if (et == 0x1C)
                    return new ExternalMethod($"m12_rt_{k}_equals_obj", 2, false, true, false, -1);
                int size = CorlibTypes.PrimitiveSize(type, out _, out _);
                return new ExternalMethod($"m12_rt_eq{size}", 2, false, true, false, -1);
            }
            return null;
        }
        // An interface / base method of an external type (IDisposable.Dispose,
        // IEnumerator.MoveNext, ...): dispatch through its slot. A method of
        // an interface some type of the unit implements has a slot of its own
        // (SlotName: name + "|" + the interface - its full name, or for a
        // generic corlib instantiation IEnumerator`1<int32>::get_Current the
        // instantiation), never a class's own virtual method of the same
        // name: created here, filled by the MethodImpl table (explicit) and
        // by InterfaceImplementations.ResolveImplicit. Any other external
        // instance method keeps the plain (name, parameter count) slot.
        string slotName = om.Names.SlotName(h);
        string plainSlot = method + om.Names.SlotSuffix(h);   // the name + parameter types, no interface
        if (hasThis && slotName != plainSlot && !virtualSlot.ContainsKey((slotName, pc))
            && om.Names.MayHaveSlot(slotName.Substring(plainSlot.Length + 1)))
            virtualSlot[(slotName, pc)] = virtualSlot.Count;
        if (hasThis && virtualSlot.TryGetValue((slotName, pc), out int slot))
            return new ExternalMethod("0", argc, returnsVoid, true, true, slot);
        return null;
    }
}
