using M12.Abi;

namespace M12.AOT.CodeGen;

/// <summary>
/// The offsets of abi/ObjectABI.inc (and the layout word of abi/GcABI.inc) as
/// they stand in an address: <c>[rdx{At.TypeFlags}]</c> (using At = ObjectLayout) is <c>[rdx-32]</c>. Every
/// place of the compiler that writes such an address names the word here;
/// M12.CoreLib reads the same words through M12.Abi.ObjectABI. Always written
/// with the class: ObjectModel has members of the same names.
/// </summary>
internal static class ObjectLayout
{
    // a type descriptor
    public static readonly string TypeEnumTable = Text(ObjectABI.TYPE_ENUM_TABLE);
    public static readonly string TypeReflection = Text(ObjectABI.TYPE_REFLECTION);
    public static readonly string TypeFullName = Text(ObjectABI.TYPE_FULL_NAME);
    public static readonly string TypeName = Text(ObjectABI.TYPE_NAME);
    public static readonly string TypeFlags = Text(ObjectABI.TYPE_FLAGS);
    public static readonly string TypeValueSize = Text(ObjectABI.TYPE_VALUE_SIZE);
    public static readonly string TypeInterfaces = Text(ObjectABI.TYPE_INTERFACES);
    public static readonly string TypeParent = Text(ObjectABI.TYPE_PARENT);
    // an array type's
    public static readonly string ArrayTypeRank = Text(ObjectABI.ATYPE_RANK);
    public static readonly string ArrayTypeReduced = Text(ObjectABI.ATYPE_REDUCED);
    // an array, from its first element
    public static readonly string ArrayLength = Text(ObjectABI.ARR_LENGTH);
    public static readonly string ArrayType = Text(ObjectABI.ARR_TYPE);
    // ... from the start of its block (the length)
    public static readonly string BlockArrayType = Text(ObjectABI.ARR_TYPE - ObjectABI.ARR_LENGTH);
    public static readonly string BlockElements = Text(-ObjectABI.ARR_LENGTH);
    // the value in a box, and back
    public static readonly string BoxValue = Text(ObjectABI.OBJ_HEADER);
    public static readonly string BoxOfValue = Text(-ObjectABI.OBJ_HEADER);
    // a delegate
    public static readonly string DelegateTarget = Text(ObjectABI.DLG_TARGET);
    public static readonly string DelegateFunction = Text(ObjectABI.DLG_FUNCTION);
    // an exception
    public static readonly string ExceptionMessage = Text(ObjectABI.EXC_MESSAGE);
    public static readonly string ExceptionInner = Text(ObjectABI.EXC_INNER);
    // a type's reflection table
    public static readonly string ReflectionDeclaring = Text(M12.Abi.ReflectionABI.RTYPE_DECLARING);
    // a reflection object of M12.CoreLib
    public static readonly string MemberMarker = Text(ObjectABI.REFL_MEMBER_MARKER);
    public static readonly string MemberName = Text(ObjectABI.REFL_MEMBER_NAME);
    public static readonly string MemberDeclaring = Text(ObjectABI.REFL_MEMBER_DECLARING);
    // the collector's layout of a block, from the object in it
    public static readonly string GcLayout = Text(GcABI.GC_HDR_LAYOUT - GcABI.GC_HDR_SIZE);

    private static string Text(int offset) => offset == 0 ? "" : offset > 0 ? "+" + offset : offset.ToString();
}
