; ============================================================
; M12 ABI contract - ReflectionABI
; ============================================================
; The reflection tables: the compiler writes them (Metadata/ReflectionTables.cs), M12.CoreLib
; reads them (Reflection/CorlibReflection.cs). C#: M12.Abi.ReflectionABI.<NAME>. Every word is a
; qword. A list is its count, then (_AT) the address of its records, 0 if there are none.
; A type's word is its descriptor, 0 = a type Magnos cannot name.
%ifndef ABI_REFLECTION_ABI_INC
%define ABI_REFLECTION_ABI_INC

; The table of a type.
%define RTYPE_DESCRIPTOR 0
%define RTYPE_FLAGS 8
; a class: the object with its header; a value type: the value
%define RTYPE_SIZE 16
; the collector's layout of its objects (a value type: of its boxes), 0 = none
%define RTYPE_LAYOUT 24
; the public constructor without parameters, 0 = none
%define RTYPE_CTOR 32
; the lazy static constructor, 0 = none
%define RTYPE_CCTOR 40
%define RTYPE_METHODS 48
%define RTYPE_METHODS_AT 56
%define RTYPE_FIELDS 64
%define RTYPE_FIELDS_AT 72
%define RTYPE_PROPERTIES 80
%define RTYPE_PROPERTIES_AT 88
; descriptors
%define RTYPE_ARGUMENTS 96
%define RTYPE_ARGUMENTS_AT 104
; the kind of an enum's integer
%define RTYPE_ENUM_KIND 112
; method records
%define RTYPE_CTORS 120
%define RTYPE_CTORS_AT 128
; descriptors, the inherited ones too
%define RTYPE_INTERFACES 136
%define RTYPE_INTERFACES_AT 144
; the method that makes its attributes, 0 = none
%define RTYPE_MAKER 152
; its generic definition, 0 = none
%define RTYPE_DEFINITION 160
; the type it is nested in, 0 = none (the runtime reads this word itself: Type.DeclaringType)
%define RTYPE_DECLARING 168
; TypeAttributes
%define RTYPE_ATTRIBUTES 176
%define RTYPE_BYTES 184

%define RTYPE_FLAG_ENUM 1
%define RTYPE_FLAG_ABSTRACT 2
%define RTYPE_FLAG_SEALED 4
%define RTYPE_FLAG_GENERIC 8
%define RTYPE_FLAG_INTERFACE 16
%define RTYPE_FLAG_VALUE 32
%define RTYPE_FLAG_DEFINITION 64
; the class library's: only its public members
%define RTYPE_FLAG_LIBRARY 128

; A method or constructor.
%define RMETHOD_NAME 0
; 0: a generic definition, or a method that was not compiled
%define RMETHOD_CODE 8
%define RMETHOD_FLAGS 16
; the virtual slot, -1 = none
%define RMETHOD_SLOT 24
%define RMETHOD_RETURN_TYPE 32
%define RMETHOD_RETURN_KIND 40
%define RMETHOD_PARAMETERS 48
%define RMETHOD_PARAMETERS_AT 56
; "Name(System.Int32,...)": an override hides the base's
%define RMETHOD_KEY 64
%define RMETHOD_MAKER 72
; MethodAttributes
%define RMETHOD_ATTRIBUTES 80
; always 0
%define RMETHOD_UNUSED 88
%define RMETHOD_BYTES 96

%define RMETHOD_FLAG_STATIC 1
%define RMETHOD_FLAG_PUBLIC 2
%define RMETHOD_FLAG_VIRTUAL 4
%define RMETHOD_FLAG_ABSTRACT 8
%define RMETHOD_FLAG_SPECIAL_NAME 16
%define RMETHOD_FLAG_DEFINITION 32
%define RMETHOD_FLAG_FINAL 64

%define RPARAM_NAME 0
%define RPARAM_TYPE 8
%define RPARAM_KIND 16
; ParameterAttributes
%define RPARAM_ATTRIBUTES 24
%define RPARAM_BYTES 32

%define RFIELD_NAME 0
%define RFIELD_TYPE 8
%define RFIELD_KIND 16
; the high dword: FieldAttributes
%define RFIELD_FLAGS 24
; a class: from the object; a struct: from the value
%define RFIELD_OFFSET 32
; a static field's address, 0 = none
%define RFIELD_STATIC 40
%define RFIELD_CONSTANT 48
%define RFIELD_MAKER 56
%define RFIELD_BYTES 64

%define RFIELD_FLAG_STATIC 1
%define RFIELD_FLAG_PUBLIC 2
%define RFIELD_FLAG_INIT_ONLY 4
%define RFIELD_FLAG_LITERAL 8

%define RPROP_NAME 0
%define RPROP_TYPE 8
%define RPROP_KIND 16
; the accessors' method records, 0 = none
%define RPROP_GETTER 24
%define RPROP_SETTER 32
; the number of index parameters
%define RPROP_INDEXES 40
%define RPROP_MAKER 48
; PropertyAttributes
%define RPROP_ATTRIBUTES 56
%define RPROP_BYTES 64

; How a value of a type is held.
%define RKIND_UNKNOWN 0
%define RKIND_VOID 1
%define RKIND_REF 2
%define RKIND_BOOL 4
%define RKIND_CHAR 5
%define RKIND_I1 6
%define RKIND_U1 7
%define RKIND_I2 8
%define RKIND_U2 9
%define RKIND_I4 10
%define RKIND_U4 11
%define RKIND_I8 12
%define RKIND_U8 13
%define RKIND_R4 14
%define RKIND_R8 15
%define RKIND_I 16
%define RKIND_U 17
%define RKIND_ENUM 18
%define RKIND_STRUCT 19

%endif
