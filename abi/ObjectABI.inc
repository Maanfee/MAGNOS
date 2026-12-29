; ============================================================
; M12 ABI contract - ObjectABI
; ============================================================
; The layout of objects in memory, which the compiler (ObjectModel.cs: type
; descriptors and the runtime's routines; the backend: arrays, boxes) and
; M12.CoreLib (Bcl, Reflection) must agree on. C#: M12.Abi.ObjectABI.<NAME>;
; the compiler's text forms: CodeGen/ObjectLayout.cs. The heap block's own header, below the
; object, is GcABI.inc's.
%ifndef ABI_OBJECT_ABI_INC
%define ABI_OBJECT_ABI_INC

; An object: the address of its type descriptor, then its fields.
%define OBJ_TYPE 0
; the header's size: the first field, and the value inside a box
%define OBJ_HEADER 8

; A type descriptor: its label is the vtable; the type's data lies below it.
; the constants of an enum (TYPE_FLAG_ENUM only)
%define TYPE_ENUM_TABLE -64
; the reflection table (ReflectionABI.inc), 0 unless the program links it
%define TYPE_REFLECTION -56
; "Namespace.Outer+Inner", a string
%define TYPE_FULL_NAME -48
; Type.Name, a string
%define TYPE_NAME -40
%define TYPE_FLAGS -32
; the bytes of a boxed value, 0 for a class
%define TYPE_VALUE_SIZE -24
; the interfaces, the inherited ones too: a count, then descriptors; 0 = none
%define TYPE_INTERFACES -16
; 0 for System.Object and for an interface
%define TYPE_PARENT -8
%define TYPE_SLOTS 0

%define TYPE_FLAG_INTERFACE 1
%define TYPE_FLAG_VALUE 2
%define TYPE_FLAG_DELEGATE 4
%define TYPE_FLAG_ARRAY 8
; an interface arrays have in .NET
%define TYPE_FLAG_ARRAY_IFACE 16
; an interface string has in .NET
%define TYPE_FLAG_STRING_IFACE 32
%define TYPE_FLAG_PRIMITIVE 64
; an interface the primitives have in .NET
%define TYPE_FLAG_PRIMITIVE_IFACE 128
%define TYPE_FLAG_ENUM 256

; The descriptor of an array type has these words in place of slots.
%define ATYPE_ELEMENT 0
%define ATYPE_RANK 8
; 0 = the elements are references, else their type (an enum: its integer)
%define ATYPE_REDUCED 16
; the collector's layout of a boxed element, 0 = none known
%define ATYPE_BOX_LAYOUT 24
; the elements are Nullable<X>: X, and the offset of the value in it
%define ATYPE_NULLABLE_OF 32
%define ATYPE_NULLABLE_AT 40
; the words of one array type: from TYPE_REFLECTION to here
%define ATYPE_END 48

; A reference to an array is the address of its first element (dwords below it).
%define ARR_LENGTH -8
%define ARR_TYPE -4
; the words before the first element
%define ARR_HEADER 8

; A string: length (dword), then the UTF-16 characters and a NUL.
%define STR_LENGTH 8
%define STR_CHARS 12

; A delegate: its target (a multicast delegate: the list) and its code (a multicast one: 0).
%define DLG_TARGET 8
%define DLG_FUNCTION 16

; An exception: its message; its inner exception, or the parameter's name.
%define EXC_MESSAGE 8
%define EXC_INNER 16

; A MemberInfo of M12.CoreLib (CorlibReflection.cs ReflMember: its first fields
; in this order): the marker "M12REFL1", which tells it from a Type; Name; DeclaringType.
%define REFL_MEMBER_MARKER 8
%define REFL_MEMBER_NAME 16
%define REFL_MEMBER_DECLARING 24
%define REFL_MEMBER_MARK 0x4D31325245464C31

%endif
