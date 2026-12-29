// Runtime reflection for Magnos (C# roadmap 2.7;
// docs/CompilerFeatures.md "Reflection", docs/CSharpCompatibility.md 2.7).
//
// The compiler writes a table per type (compiler/M12.AOT/Common/Metadata/ReflectionTables.cs - the
// layout is documented there; the offsets below follow it) and the type's
// descriptor points at it from d-56 through a weak reference: a program
// links the tables only when it uses this code (build.sh relinks it with the
// table of every type it has). The instantiator replaces corlib's
// System.Reflection.MethodBase / MethodInfo / FieldInfo / PropertyInfo /
// ParameterInfo with the classes below (by name; a member they lack is a
// compile error), and binds System.Type's GetMethods / GetFields / ... and
// Activator.CreateInstance(Type) to CorlibType / CorlibActivator (static
// shims, `this` first). Not MemberInfo: a Type is a descriptor on Magnos,
// and MemberInfo.Name / DeclaringType are runtime routines that tell a
// descriptor from these objects by ReflMember.marker (ObjectModel).
//
// What .NET does, this does; what Magnos cannot do throws
// NotSupportedException - never a wrong answer:
//   - a type Magnos cannot name (a type parameter, a pointer, a byref, a
//     corlib generic instantiation) - its Type, or a value of it;
//   - a type without a table: corlib types (Exception, List<T>, int's
//     methods, ...) - members of them, or inherited from them;
//   - a generic instantiation the program does not have (MakeGenericType):
//     nothing makes code at run time.
// Member lists follow declaration order (.NET's order is unspecified), the
// declared members first, then the inherited ones.
//
// M12.User only (os/M12.User/M12.User.csproj): the kernel has no reflection.

using static M12.Abi.ObjectABI;
using static M12.Abi.ReflectionABI;
using System;

namespace M12.CoreLib.Reflection
{
    /// <summary>The runtime's side: intrinsics (CoreRuntimeIntrinsics.cs) and
    /// the tables' layout.</summary>
    internal static unsafe class ReflectionRuntime
    {
        // intrinsics: never run on the CLR
        internal static long TypeAddr(Type t) { return 0; }
        internal static Type AsType(long a) { return typeof(object); }
        internal static long ObjAddr(object o) { return 0; }
        internal static object AsObject(long a) { return new object(); }
        internal static string AsString(long a) { return ""; }
        internal static object NewRaw(long desc, int size, long layout) { return new object(); }
        internal static long IsInst(object o, long desc) { return 0; }

        // the first index of c in s, -1 none
        internal static int IndexOf(string s, int c)
        {
            for (int i = 0; i < s.Length; i++)
                if (s[i] == c)
                    return i;
            return -1;
        }

        // the namespace of a full name "Ns.Outer+Inner" / "Ns.G`1[...]": up to
        // the last '.' before the first '+', '`' or '['; null when none
        internal static string? NamespaceOf(string full)
        {
            int dot = -1;
            for (int i = 0; i < full.Length; i++)
            {
                char b = full[i];
                if (b == '+' || b == '`' || b == '[')
                    break;
                if (b == '.')
                    dot = i;
            }
            if (dot < 0)
                return null;
            fixed (char* c = full)
            {
                return CorlibString.Make(c, dot);
            }
        }

        internal const long Marker = REFL_MEMBER_MARK;

        // value kinds and flags (abi/ReflectionABI.inc)
        internal const int RkUnknown = RKIND_UNKNOWN, RkVoid = RKIND_VOID, RkRef = RKIND_REF, RkBool = RKIND_BOOL, RkChar = RKIND_CHAR,
            RkI1 = RKIND_I1, RkU1 = RKIND_U1, RkI2 = RKIND_I2, RkU2 = RKIND_U2, RkI4 = RKIND_I4, RkU4 = RKIND_U4, RkI8 = RKIND_I8, RkU8 = RKIND_U8,
            RkR4 = RKIND_R4, RkR8 = RKIND_R8, RkI = RKIND_I, RkU = RKIND_U, RkEnum = RKIND_ENUM, RkStruct = RKIND_STRUCT;
        internal const int TypeEnum = RTYPE_FLAG_ENUM, TypeAbstract = RTYPE_FLAG_ABSTRACT, TypeSealed = RTYPE_FLAG_SEALED, TypeGeneric = RTYPE_FLAG_GENERIC,
            TypeInterface = RTYPE_FLAG_INTERFACE, TypeValue = RTYPE_FLAG_VALUE, TypeDefinition = RTYPE_FLAG_DEFINITION;
        internal const int MStatic = RMETHOD_FLAG_STATIC, MPublic = RMETHOD_FLAG_PUBLIC, MVirtual = RMETHOD_FLAG_VIRTUAL, MAbstract = RMETHOD_FLAG_ABSTRACT,
            MSpecial = RMETHOD_FLAG_SPECIAL_NAME, MGenericDef = RMETHOD_FLAG_DEFINITION, MFinal = RMETHOD_FLAG_FINAL;
        internal const int FStatic = RFIELD_FLAG_STATIC, FPublic = RFIELD_FLAG_PUBLIC, FInitOnly = RFIELD_FLAG_INIT_ONLY, FLiteral = RFIELD_FLAG_LITERAL;
        // a type descriptor (abi/ObjectABI.inc)
        internal const int DescFlagInterface = TYPE_FLAG_INTERFACE, DescFlagValue = TYPE_FLAG_VALUE, DescFlagDelegate = TYPE_FLAG_DELEGATE, DescFlagArray = TYPE_FLAG_ARRAY;

        internal static long Q(long a) { return *(long*)a; }

        internal static long Table(long desc) { return desc == 0 ? 0 : Q(desc + TYPE_REFLECTION); }
        internal static long DescFlags(long desc) { return Q(desc + TYPE_FLAGS); }
        internal static long Parent(long desc) { return Q(desc + TYPE_PARENT); }
        internal static string FullNameOf(long desc) { return AsString(Q(desc + TYPE_FULL_NAME)); }

        internal static Type TypeOrThrow(long desc)
        {
            if (desc == 0)
                throw new NotSupportedException("Magnos reflection: a type Magnos cannot name (a type parameter, pointer, byref or corlib generic instantiation)");
            return AsType(desc);
        }

        internal static long TableOrThrow(long desc)
        {
            long t = Table(desc);
            if (t == 0)
                throw new NotSupportedException("Magnos reflection: no metadata for " + FullNameOf(desc) + " (a corlib type, or an array)");
            return t;
        }

        // the primitive a descriptor is (its kind), 0: none
        internal static int PrimKind(long desc)
        {
            if (desc == TypeAddr(typeof(int))) return RkI4;
            if (desc == TypeAddr(typeof(long))) return RkI8;
            if (desc == TypeAddr(typeof(bool))) return RkBool;
            if (desc == TypeAddr(typeof(double))) return RkR8;
            if (desc == TypeAddr(typeof(byte))) return RkU1;
            if (desc == TypeAddr(typeof(char))) return RkChar;
            if (desc == TypeAddr(typeof(short))) return RkI2;
            if (desc == TypeAddr(typeof(ushort))) return RkU2;
            if (desc == TypeAddr(typeof(uint))) return RkU4;
            if (desc == TypeAddr(typeof(ulong))) return RkU8;
            if (desc == TypeAddr(typeof(sbyte))) return RkI1;
            if (desc == TypeAddr(typeof(float))) return RkR4;
            if (desc == TypeAddr(typeof(nint))) return RkI;
            if (desc == TypeAddr(typeof(nuint))) return RkU;
            return 0;
        }

        internal static long PrimOf(int kind)
        {
            switch (kind)
            {
                case RkI8: return TypeAddr(typeof(long));
                case RkU1: return TypeAddr(typeof(byte));
                case RkI2: return TypeAddr(typeof(short));
                case RkU2: return TypeAddr(typeof(ushort));
                case RkU4: return TypeAddr(typeof(uint));
                case RkU8: return TypeAddr(typeof(ulong));
                case RkI1: return TypeAddr(typeof(sbyte));
                default: return TypeAddr(typeof(int));
            }
        }

        // a type in a member's ToString: "Int32", "System.String"
        internal static string ShortOrFull(Type t)
        {
            return PrimKind(TypeAddr(t)) != 0 || t == typeof(void) ? t.Name : t.ToString();
        }

        internal static int Size(int kind)
        {
            switch (kind)
            {
                case RkBool: case RkI1: case RkU1: return 1;
                case RkChar: case RkI2: case RkU2: return 2;
                case RkI4: case RkU4: case RkR4: return 4;
                default: return 8;
            }
        }

        // the element kind of a value (an enum: its underlying kind)
        internal static int ElementKind(int kind, long desc)
        {
            if (kind == RkEnum)
            {
                int ek = (int)Q(TableOrThrow(desc) + RTYPE_ENUM_KIND);
                if (ek == 0)
                    throw new NotSupportedException("Magnos reflection: enum " + FullNameOf(desc));
                return ek;
            }
            return kind;
        }

        // the low `size` bytes at addr, sign- or zero-extended as the kind says
        internal static long Read(long addr, int kind)
        {
            switch (kind)
            {
                case RkBool: case RkU1: return *(byte*)addr;
                case RkI1: return *(sbyte*)addr;
                case RkI2: return *(short*)addr;
                case RkChar: case RkU2: return *(ushort*)addr;
                case RkI4: return *(int*)addr;
                case RkU4: case RkR4: return *(uint*)addr;
                default: return *(long*)addr;
            }
        }

        internal static void Write(long addr, int kind, long bits)
        {
            switch (Size(kind))
            {
                case 1: *(byte*)addr = (byte)bits; break;
                case 2: *(ushort*)addr = (ushort)bits; break;
                case 4: *(uint*)addr = (uint)bits; break;
                default: *(long*)addr = bits; break;
            }
        }

        internal static void Copy(long from, long to, int size)
        {
            for (int i = 0; i < size; i++)
                *(byte*)(to + i) = *(byte*)(from + i);
        }

        // .NET's widening of a primitive argument (CoreCLR InvokeUtils /
        // CanPrimitiveWiden): the destination kinds each source reaches
        internal static bool CanWiden(int from, int to)
        {
            if (from == to)
                return true;
            switch (from)
            {
                case RkChar: return to == RkU2 || to == RkU4 || to == RkI4 || to == RkU8 || to == RkI8 || to == RkR4 || to == RkR8;
                case RkI1: return to == RkI2 || to == RkI4 || to == RkI8 || to == RkR4 || to == RkR8;
                case RkU1: return to == RkChar || to == RkU2 || to == RkI2 || to == RkU4 || to == RkI4 || to == RkU8 || to == RkI8 || to == RkR4 || to == RkR8;
                case RkI2: return to == RkI4 || to == RkI8 || to == RkR4 || to == RkR8;
                case RkU2: return to == RkChar || to == RkU4 || to == RkI4 || to == RkU8 || to == RkI8 || to == RkR4 || to == RkR8;
                case RkI4: return to == RkI8 || to == RkR4 || to == RkR8;
                case RkU4: return to == RkU8 || to == RkI8 || to == RkR4 || to == RkR8;
                case RkI8: return to == RkR4 || to == RkR8;
                case RkU8: return to == RkR4 || to == RkR8;
                case RkR4: return to == RkR8;
                default: return false;
            }
        }

        internal static bool Unsigned(int k) { return k == RkChar || k == RkU1 || k == RkU2 || k == RkU4 || k == RkU8 || k == RkU || k == RkBool; }

        // a value of kind `from` as kind `to` (CanWiden holds)
        internal static long Widen(long bits, int from, int to)
        {
            if (from == to)
                return bits;
            if (to == RkR8 || to == RkR4)
            {
                double d;
                if (from == RkR4)
                {
                    uint b32 = (uint)bits;
                    d = *(float*)&b32;
                }
                else if (from == RkU8)
                    d = (double)(ulong)bits;
                else
                    d = (double)bits;
                if (to == RkR8)
                    return *(long*)&d;
                float f = (float)d;
                return *(uint*)&f;
            }
            return bits;   // integers: already extended by Read
        }

        // a value of a field / result into an object
        internal static object? Box(int kind, long desc, long addr)
        {
            switch (kind)
            {
                case RkRef:
                    return AsObject(Q(addr));
                case RkStruct:
                    {
                        long t = TableOrThrow(desc);
                        int size = (int)Q(t + RTYPE_SIZE);
                        object box = NewRaw(desc, 8 + ((size + 7) & ~7), Q(t + RTYPE_LAYOUT));
                        Copy(addr, ObjAddr(box) + 8, size);
                        return box;
                    }
                case RkUnknown:
                case RkVoid:
                    throw new NotSupportedException("Magnos reflection: a value of a type Magnos cannot name");
                default:
                    {
                        if (kind == RkEnum)
                            ElementKind(kind, desc);
                        object box = NewRaw(desc, 16, 0);
                        Copy(addr, ObjAddr(box) + 8, Size(ElementKind(kind, desc)));
                        return box;
                    }
            }
        }

        internal static object? BoxBits(int kind, long desc, long bits)
        {
            long* slot = stackalloc long[1];
            *slot = bits;
            return Box(kind, desc, (long)slot);
        }

        // an object for a parameter / field of (kind, desc): the 8-byte slot
        // the calling convention passes (a struct over 8 bytes: its address,
        // kept alive by `keep`) - ArgumentException when .NET's would be
        internal static long Unbox(object? value, int kind, long desc, ref object? keep)
        {
            if (kind == RkUnknown || kind == RkVoid)
                throw new NotSupportedException("Magnos reflection: a parameter / field of a type Magnos cannot name");
            if (kind == RkStruct)
            {
                long t = TableOrThrow(desc);
                int size = (int)Q(t + RTYPE_SIZE);
                long a;
                if (value == null)
                {
                    keep = NewRaw(desc, 8 + ((size + 7) & ~7), Q(t + RTYPE_LAYOUT));
                    a = ObjAddr(keep);
                }
                else
                {
                    a = ObjAddr(value);
                    if (Q(a) != desc)
                        throw new ArgumentException("Object of type '" + value.GetType().FullName + "' cannot be converted to type '" + FullNameOf(desc) + "'.");
                    keep = value;
                }
                if (size <= 8)
                    return Q(a + 8);
                return a + 8;
            }
            if (value == null)
                return 0;
            if (kind == RkRef)
            {
                if (desc == 0)
                    throw new NotSupportedException("Magnos reflection: a parameter / field of a type Magnos cannot name");
                if (IsInst(value, desc) == 0)
                    throw new ArgumentException("Object of type '" + value.GetType().FullName + "' cannot be converted to type '" + FullNameOf(desc) + "'.");
                return ObjAddr(value);
            }
            // a primitive / enum: the box's element kind, widened
            long box = ObjAddr(value);
            long vdesc = Q(box);
            int from = PrimKind(vdesc);
            if (from == 0 && Table(vdesc) != 0 && (Q(Table(vdesc) + RTYPE_FLAGS) & TypeEnum) != 0)
                from = (int)Q(Table(vdesc) + RTYPE_ENUM_KIND);
            int to = ElementKind(kind, desc);
            if (from == 0 || !CanWiden(from, to))
                throw new ArgumentException("Object of type '" + value.GetType().FullName + "' cannot be converted to type '" + FullNameOf(desc) + "'.");
            return Widen(Read(box + 8, from), from, to);
        }

        // obj as an instance of the type at `owner`
        internal static void CheckTarget(object? obj, long owner, bool field)
        {
            if (obj == null)
                throw new System.Reflection.TargetException(field ? "Non-static field requires a target." : "Non-static method requires a target.");
            if (obj.GetType().IsArray)
                throw new NotSupportedException("Magnos reflection: an array as the target");
            if ((DescFlags(owner) & DescFlagValue) != 0 ? Q(ObjAddr(obj)) != owner : IsInst(obj, owner) == 0)
            {
                if (field)
                    throw new ArgumentException("Field is not a field on the target object which is of type '" + obj.GetType().FullName + "'.");
                throw new System.Reflection.TargetException("Object does not match target type.");
            }
        }

        internal static void RunCctor(long table)
        {
            long c = Q(table + RTYPE_CCTOR);
            if (c != 0)
                ((delegate*<void>)c)();
        }

        internal static long Call(long fn, long* a, int n)
        {
            switch (n)
            {
                case 0: return ((delegate*<long>)fn)();
                case 1: return ((delegate*<long, long>)fn)(a[0]);
                case 2: return ((delegate*<long, long, long>)fn)(a[0], a[1]);
                case 3: return ((delegate*<long, long, long, long>)fn)(a[0], a[1], a[2]);
                case 4: return ((delegate*<long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3]);
                case 5: return ((delegate*<long, long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3], a[4]);
                case 6: return ((delegate*<long, long, long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3], a[4], a[5]);
                case 7: return ((delegate*<long, long, long, long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3], a[4], a[5], a[6]);
                case 8: return ((delegate*<long, long, long, long, long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7]);
                case 9: return ((delegate*<long, long, long, long, long, long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8]);
                case 10: return ((delegate*<long, long, long, long, long, long, long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9]);
                case 11: return ((delegate*<long, long, long, long, long, long, long, long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10]);
                case 12: return ((delegate*<long, long, long, long, long, long, long, long, long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11]);
                case 13: return ((delegate*<long, long, long, long, long, long, long, long, long, long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11], a[12]);
                case 14: return ((delegate*<long, long, long, long, long, long, long, long, long, long, long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11], a[12], a[13]);
                case 15: return ((delegate*<long, long, long, long, long, long, long, long, long, long, long, long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11], a[12], a[13], a[14]);
                case 16: return ((delegate*<long, long, long, long, long, long, long, long, long, long, long, long, long, long, long, long, long>)fn)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11], a[12], a[13], a[14], a[15]);
                default: throw new NotSupportedException("Magnos reflection: more than 16 arguments (with this and a struct result's buffer)");
            }
        }

        // ---- the members of a type and its bases
        internal const int Methods = 0, Fields = 1, Properties = 2, Constructors = 3;
        // BindingFlags
        internal const int IgnoreCase = 1, DeclaredOnly = 2, Instance = 4, Static = 8, Public = 16, NonPublic = 32, Flatten = 64, Default = Instance | Static | Public;

        private static int CountAt(int what) { return what == Constructors ? RTYPE_CTORS : RTYPE_METHODS + what * (RTYPE_FIELDS - RTYPE_METHODS); }
        private static int SizeOf(int what) { return what == Methods || what == Constructors ? RMETHOD_BYTES : RFIELD_BYTES; }

        private static bool IsStatic(long r, int what)
        {
            if (what == Fields)
                return (Q(r + RFIELD_FLAGS) & FStatic) != 0;
            if (what == Properties)
                return (Q((Q(r + RPROP_GETTER) != 0 ? Q(r + RPROP_GETTER) : Q(r + RPROP_SETTER)) + RMETHOD_FLAGS) & MStatic) != 0;
            return (Q(r + RMETHOD_FLAGS) & MStatic) != 0;
        }

        private static bool IsPublic(long r, int what)
        {
            if (what == Fields)
                return (Q(r + RFIELD_FLAGS) & FPublic) != 0;
            if (what == Properties)
                return Q(r + RPROP_GETTER) != 0 && IsPublic(Q(r + RPROP_GETTER), Methods) || Q(r + RPROP_SETTER) != 0 && IsPublic(Q(r + RPROP_SETTER), Methods);
            return (Q(r + RMETHOD_FLAGS) & MPublic) != 0;
        }

        // private: not inherited
        private static bool IsPrivate(long r, int what)
        {
            if (what == Fields)
                return ((int)(Q(r + RFIELD_FLAGS) >> 32) & 7) == 1;
            if (what == Properties)
                return (Q(r + RPROP_GETTER) == 0 || IsPrivate(Q(r + RPROP_GETTER), Methods)) && (Q(r + RPROP_SETTER) == 0 || IsPrivate(Q(r + RPROP_SETTER), Methods));
            return ((int)Q(r + RMETHOD_ATTRIBUTES) & 7) == 1;
        }

        /// <summary>What the BindingFlags ask for, the declared members first, then
        /// the bases': a base's private member is not one of the type's, its
        /// static one only with FlattenHierarchy, and one with the signature (a
        /// method) or name of a more derived one is hidden.</summary>
        internal static long[] Records(long desc, int what, int flags, out long[] owners)
        {
            int total = 0;
            int size = SizeOf(what);
            for (long d = desc; d != 0; d = Next(d, what, flags))
                total = total + (int)Q(TableOrThrow(d) + CountAt(what));
            var recs = new long[total];
            var own = new long[total];
            int n = 0;
            for (long d = desc; d != 0; d = Next(d, what, flags))
            {
                long t = TableOrThrow(d);
                long count = Q(t + CountAt(what));
                long at = Q(t + CountAt(what) + (RTYPE_METHODS_AT - RTYPE_METHODS));
                int level = n;
                for (long i = 0; i < count; i++)
                {
                    long r = at + i * size;
                    bool isStatic = IsStatic(r, what);
                    if ((flags & (IsPublic(r, what) ? Public : NonPublic)) == 0 || (flags & (isStatic ? Static : Instance)) == 0)
                        continue;
                    if (d != desc && (IsPrivate(r, what) || isStatic && (flags & Flatten) == 0))
                        continue;
                    if (what != Constructors && Hidden(recs, level, r, what))
                        continue;
                    recs[n] = r;
                    own[n] = d;
                    n++;
                }
            }
            owners = new long[n];
            var result = new long[n];
            for (int i = 0; i < n; i++)
            {
                result[i] = recs[i];
                owners[i] = own[i];
            }
            return result;
        }

        private static long Next(long d, int what, int flags)
        {
            return what == Constructors || (flags & DeclaredOnly) != 0 || (DescFlags(d) & DescFlagInterface) != 0 ? 0 : Parent(d);
        }

        private static bool Hidden(long[] recs, int n, long r, int what)
        {
            // methods: the signature key; fields and properties: the name
            int key = what == Methods ? RMETHOD_KEY : RFIELD_NAME;
            string k = AsString(Q(r + key));
            for (int i = 0; i < n; i++)
                if (AsString(Q(recs[i] + key)) == k)
                    return true;
            return false;
        }

        internal static bool SameName(string a, string b, int flags)
        {
            return a == b || (flags & IgnoreCase) != 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        // the parameters' types are exactly these
        internal static bool Takes(long rec, Type[] types)
        {
            if (Q(rec + RMETHOD_PARAMETERS) != types.Length)
                return false;
            for (int i = 0; i < types.Length; i++)
                if (Q(Q(rec + RMETHOD_PARAMETERS_AT) + i * RPARAM_BYTES + RPARAM_TYPE) != TypeAddr(types[i]))
                    return false;
            return true;
        }

        /// <summary>A new object by a constructor's record.</summary>
        internal static object Construct(long rec, long owner, object?[]? parameters)
        {
            long t = TableOrThrow(owner);
            if ((Q(t + RTYPE_FLAGS) & (TypeAbstract | TypeInterface)) != 0)
                throw new MemberAccessException("Cannot create an abstract class.");
            if ((DescFlags(owner) & DescFlagDelegate) != 0)
                throw new NotSupportedException("Magnos reflection: a delegate made by its constructor");
            int size = (int)Q(t + RTYPE_SIZE);
            if ((DescFlags(owner) & DescFlagValue) != 0)
                size = 8 + ((size + 7) & ~7);
            object o = NewRaw(owner, size, Q(t + RTYPE_LAYOUT));
            RunCctor(t);
            InvokeRecord(rec, owner, o, parameters);
            return o;
        }

        // ---- the program's types (section m12_refl_index: the tables' addresses)
        internal static long Index(int end) { return 0; }       // intrinsic

        /// <summary>The array type of these elements, 0: not in the program.</summary>
        internal static long ArrayOf(long element) { return Bcl.CorlibArray.ArrayTypeOf(element); }

        /// <summary>A type by its full name, without an assembly's: 0 none.</summary>
        internal static long Named(string name, bool ignoreCase, bool definition)
        {
            StringComparison how = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            for (long p = Index(0); p < Index(1); p += 8)
            {
                long t = Q(p);
                if (((Q(t + RTYPE_FLAGS) & TypeDefinition) != 0) == definition && (definition || (Q(t + RTYPE_FLAGS) & TypeGeneric) == 0)
                    && string.Equals(FullNameOf(Q(t)), name, how))
                    return Q(t);
            }
            if (definition)
                return 0;
            Type[] known = { typeof(int), typeof(string), typeof(object), typeof(bool), typeof(long), typeof(double), typeof(byte), typeof(char), typeof(short),
                typeof(ushort), typeof(uint), typeof(ulong), typeof(sbyte), typeof(float), typeof(nint), typeof(nuint), typeof(void) };
            for (int i = 0; i < known.Length; i++)
                if (string.Equals(known[i].FullName, name, how))
                    return TypeAddr(known[i]);
            return 0;
        }

        /// <summary>The definition's instantiation with these arguments, 0: the
        /// program has none (there is no code to make for a new one).</summary>
        internal static long Instantiation(long definition, Type[] args)
        {
            for (long p = Index(0); p < Index(1); p += 8)
            {
                long t = Q(p);
                if (Q(t + RTYPE_DEFINITION) != definition || Q(t) == definition || Q(t + RTYPE_ARGUMENTS) != args.Length)
                    continue;
                bool same = true;
                for (int i = 0; i < args.Length && same; i++)
                    same = Q(Q(t + RTYPE_ARGUMENTS_AT) + i * 8) == TypeAddr(args[i]);
                if (same)
                    return Q(t);
            }
            return 0;
        }

        // ---- attributes
        /// <summary>What a factory makes (compiler: GenericInstantiator.Attributes.cs), 0: nothing.</summary>
        internal static object[] Attributes(long factory)
        {
            return factory == 0 ? new object[0] : ((delegate*<object[]>)factory)();
        }

        internal static object? InvokeRecord(long rec, long owner, object? obj, object?[]? parameters)
        {
            long flags = Q(rec + RMETHOD_FLAGS);
            if ((flags & MGenericDef) != 0)
                throw new InvalidOperationException("Late bound operations cannot be performed on types or methods for which ContainsGenericParameters is true.");
            int n = (int)Q(rec + RMETHOD_PARAMETERS);
            int given = parameters == null ? 0 : parameters.Length;
            if (given != n)
                throw new System.Reflection.TargetParameterCountException("Parameter count mismatch.");
            bool isStatic = (flags & MStatic) != 0;
            long vslot = Q(rec + RMETHOD_SLOT);
            long fn = Q(rec + RMETHOD_CODE);
            long* a = stackalloc long[16];
            int at = 0;
            if (!isStatic)
            {
                CheckTarget(obj, owner, false);
                long self = ObjAddr(obj!);
                if (vslot >= 0)
                    fn = Q(Q(self) + vslot * 8);
                else if ((DescFlags(owner) & DescFlagValue) != 0)
                    self = self + 8;
                a[at] = self;
                at++;
            }
            if (fn == 0)
                throw new NotSupportedException("Magnos reflection: " + AsString(Q(rec)) + " has no code in this program (a generic method or a method the compiler skipped)");
            long ps = Q(rec + RMETHOD_PARAMETERS_AT);
            var keep = new object?[n + 1];
            for (int i = 0; i < n; i++)
            {
                object? k = null;
                a[at] = Unbox(parameters![i], (int)Q(ps + i * RPARAM_BYTES + RPARAM_KIND), Q(ps + i * RPARAM_BYTES + RPARAM_TYPE), ref k);
                keep[i] = k;
                at++;
            }
            int rk = (int)Q(rec + RMETHOD_RETURN_KIND);
            long rdesc = Q(rec + RMETHOD_RETURN_TYPE);
            object? retBox = null;
            if (rk == RkStruct)
            {
                long rt = TableOrThrow(rdesc);
                int rsize = (int)Q(rt + RTYPE_SIZE);
                retBox = NewRaw(rdesc, 8 + ((rsize + 7) & ~7), Q(rt + RTYPE_LAYOUT));
                if (rsize > 8)
                {
                    a[at] = ObjAddr(retBox) + 8;   // the hidden return buffer: the last argument
                    at++;
                }
            }
            else if (rk == RkUnknown)
                throw new NotSupportedException("Magnos reflection: a result of a type Magnos cannot name");
            keep[n] = retBox;
            long result;
            try
            {
                result = Call(fn, a, at);
            }
            catch (Exception e)
            {
                throw new System.Reflection.TargetInvocationException(e);
            }
            if (rk == RkVoid)
                return null;
            if (rk == RkStruct)
            {
                long rsz = Q(TableOrThrow(rdesc) + RTYPE_SIZE);
                if (rsz <= 8)
                    Write(ObjAddr(retBox!) + 8, RkI8, result);
                return retBox;
            }
            return BoxBits(rk, rdesc, result);
        }
    }

    /// <summary>The fields every reflection object starts with: the runtime
    /// routines of MemberInfo.Name / DeclaringType read them (+8 marker, +16
    /// name, +24 declaring type) - keep them first, in this order.</summary>
    public abstract class ReflMember : System.Reflection.MemberInfo
    {
        internal long marker;
        internal string name;
        internal Type declaring;
        internal long rec;
        internal long reflected;

        internal ReflMember(long rec, long owner, long reflected, string name)
        {
            marker = ReflectionRuntime.Marker;
            this.name = name;
            declaring = ReflectionRuntime.AsType(owner);
            this.rec = rec;
            this.reflected = reflected;
        }

        public override string Name { get { return name; } }
        public override Type DeclaringType { get { return declaring; } }
        public override Type ReflectedType { get { return ReflectionRuntime.AsType(reflected); } }

        /// <summary>The method that makes the member's attributes, 0 none.</summary>
        internal abstract long Factory { get; }

        // (by another name: MemberInfo.MemberType itself is CorlibMemberInfo's,
        // which asks here - it would call itself)
        internal abstract System.Reflection.MemberTypes TypeOfMember { get; }
        public override System.Reflection.MemberTypes MemberType { get { return TypeOfMember; } }

        public override object[] GetCustomAttributes(bool inherit) { return AttributeSearch.Of(this, null, inherit, false); }
        public override object[] GetCustomAttributes(Type attributeType, bool inherit) { return AttributeSearch.Of(this, attributeType, inherit, false); }
        public override bool IsDefined(Type attributeType, bool inherit) { return AttributeSearch.Of(this, attributeType, inherit, false).Length != 0; }

        public override bool Equals(object? obj)
        {
            ReflMember? o = obj as ReflMember;
            return o != null && o.rec == rec && o.reflected == reflected;
        }

        public override int GetHashCode()
        {
            return (int)rec;
        }
    }

    /// <summary>The attributes of a type or member, as Attribute.GetCustomAttributes
    /// (a property's base too) and MemberInfo.GetCustomAttributes look for them.</summary>
    internal static unsafe class AttributeSearch
    {
        /// <summary>member: a Type (its descriptor) or one of the classes here.</summary>
        internal static object[] Of(System.Reflection.MemberInfo member, Type? wanted, bool inherit, bool properties)
        {
            if ((object?)member == null)
                throw new ArgumentNullException("element");
            long a = ReflectionRuntime.ObjAddr(member);
            var found = new System.Collections.Generic.List<object>();
            if (ReflectionRuntime.Q(a + REFL_MEMBER_MARKER) != ReflectionRuntime.Marker)
            {
                for (long d = a; d != 0; d = inherit ? ReflectionRuntime.Parent(d) : 0)
                {
                    long t = ReflectionRuntime.Table(d);
                    if (t != 0)
                        Add(found, ReflectionRuntime.Attributes(ReflectionRuntime.Q(t + RTYPE_MAKER)), wanted, d != a);
                }
            }
            else
            {
                ReflMember m = (ReflMember)ReflectionRuntime.AsObject(a);
                Add(found, ReflectionRuntime.Attributes(m.Factory), wanted, false);
                if (inherit && (m is MethodInfo || properties && m is PropertyInfo))
                    Bases(found, m, wanted);
            }
            if (wanted == null || ReflectionRuntime.ArrayOf(ReflectionRuntime.TypeAddr(wanted)) == 0)
                return found.ToArray();
            // .NET's array is of the attribute's type: (MyAttribute[])member.GetCustomAttributes(...)
            object[] typed = (object[])Bcl.CorlibArray.CreateInstance(wanted, found.Count);
            for (int i = 0; i < typed.Length; i++)
                typed[i] = found[i];
            return typed;
        }

        // the methods m overrides (or the property's accessors do)
        private static void Bases(System.Collections.Generic.List<object> found, ReflMember m, Type? wanted)
        {
            bool property = m is PropertyInfo;
            long mine = property ? AccessorOf(m.rec) : m.rec;
            if ((ReflectionRuntime.Q(mine + RMETHOD_FLAGS) & ReflectionRuntime.MVirtual) == 0)
                return;
            long slot = ReflectionRuntime.Q(mine + RMETHOD_SLOT);
            for (long d = ReflectionRuntime.Parent(ReflectionRuntime.TypeAddr(m.declaring)); d != 0; d = ReflectionRuntime.Parent(d))
            {
                long t = ReflectionRuntime.Table(d);
                if (t == 0)
                    return;
                long count = ReflectionRuntime.Q(t + (property ? RTYPE_PROPERTIES : RTYPE_METHODS));
                long at = ReflectionRuntime.Q(t + (property ? RTYPE_PROPERTIES_AT : RTYPE_METHODS_AT));
                for (long i = 0; i < count; i++)
                {
                    long r = at + i * (property ? 64 : 96);
                    long method = property ? AccessorOf(r) : r;
                    if ((ReflectionRuntime.Q(method + RMETHOD_FLAGS) & ReflectionRuntime.MVirtual) != 0 && ReflectionRuntime.Q(method + RMETHOD_SLOT) == slot
                        && ReflectionRuntime.AsString(ReflectionRuntime.Q(method + RMETHOD_KEY)) == ReflectionRuntime.AsString(ReflectionRuntime.Q(mine + RMETHOD_KEY)))
                        Add(found, ReflectionRuntime.Attributes(ReflectionRuntime.Q(r + (property ? RPROP_MAKER : RMETHOD_MAKER))), wanted, true);
                }
            }
        }

        private static long AccessorOf(long property)
        {
            return ReflectionRuntime.Q(property + RPROP_GETTER) != 0 ? ReflectionRuntime.Q(property + RPROP_GETTER) : ReflectionRuntime.Q(property + RPROP_SETTER);
        }

        private static void Add(System.Collections.Generic.List<object> found, object[] attributes, Type? wanted, bool inherited)
        {
            int before = found.Count;
            for (int i = 0; i < attributes.Length; i++)
            {
                object a = attributes[i];
                if (wanted != null && ReflectionRuntime.IsInst(a, ReflectionRuntime.TypeAddr(wanted)) == 0)
                    continue;
                if (inherited)
                {
                    int usage = Usage(ReflectionRuntime.Q(ReflectionRuntime.ObjAddr(a)));
                    if ((usage & 2) == 0)
                        continue;
                    bool known = false;
                    if ((usage & 1) == 0)
                        for (int k = 0; k < before; k++)
                            known |= found[k].GetType() == a.GetType();
                    if (known)
                        continue;
                }
                found.Add(a);
            }
        }

        // AttributeUsage of an attribute's class: 1 AllowMultiple, 2 Inherited (the default)
        private static int Usage(long desc)
        {
            for (long d = desc; d != 0; d = ReflectionRuntime.Parent(d))
            {
                Type t = ReflectionRuntime.AsType(d);
                if (t == typeof(ObsoleteAttribute) || t == typeof(FlagsAttribute))
                    return 0;           // the library's own: not in its tables
                long table = ReflectionRuntime.Table(d);
                object[] on = table == 0 ? new object[0] : ReflectionRuntime.Attributes(ReflectionRuntime.Q(table + RTYPE_MAKER));
                for (int i = 0; i < on.Length; i++)
                    if (on[i] is AttributeUsageAttribute u)
                        return (u.AllowMultiple ? 1 : 0) | (u.Inherited ? 2 : 0);
            }
            return 2;
        }
    }

    public sealed class ParameterInfo
    {
        private readonly long rec;
        private readonly int position;

        internal ParameterInfo(long rec, int position)
        {
            this.rec = rec;
            this.position = position;
        }

        public string Name
        {
            get { return ReflectionRuntime.AsString(ReflectionRuntime.Q(rec)); }
        }

        public Type ParameterType
        {
            get { return ReflectionRuntime.TypeOrThrow(ReflectionRuntime.Q(rec + RPARAM_TYPE)); }
        }

        public int Position
        {
            get { return position; }
        }

        public override string ToString()
        {
            return ParameterType.Name + " " + Name;
        }
    }

    public abstract class MethodBase : ReflMember
    {
        internal MethodBase(long rec, long owner, long reflected)
            : base(rec, owner, reflected, ReflectionRuntime.AsString(ReflectionRuntime.Q(rec)))
        {
        }

        private long Flags
        {
            get { return ReflectionRuntime.Q(rec + RMETHOD_FLAGS); }
        }

        internal override long Factory { get { return ReflectionRuntime.Q(rec + RMETHOD_MAKER); } }

        private int Access { get { return IsPublic ? 6 : (int)ReflectionRuntime.Q(rec + RMETHOD_ATTRIBUTES) & 7; } }
        public bool IsPrivate { get { return Access == 1; } }
        public bool IsFamilyAndAssembly { get { return Access == 2; } }
        public bool IsAssembly { get { return Access == 3; } }
        public bool IsFamily { get { return Access == 4; } }
        public bool IsFamilyOrAssembly { get { return Access == 5; } }
        public bool IsConstructor { get { return Name == ".ctor"; } }
        public bool IsGenericMethod { get { return false; } }

        public bool IsStatic { get { return (Flags & ReflectionRuntime.MStatic) != 0; } }
        public bool IsPublic { get { return (Flags & ReflectionRuntime.MPublic) != 0; } }
        public bool IsVirtual { get { return (Flags & ReflectionRuntime.MVirtual) != 0; } }
        public bool IsAbstract { get { return (Flags & ReflectionRuntime.MAbstract) != 0; } }
        public bool IsFinal { get { return (Flags & ReflectionRuntime.MFinal) != 0; } }
        public bool IsSpecialName { get { return (Flags & ReflectionRuntime.MSpecial) != 0; } }
        public bool IsGenericMethodDefinition { get { return (Flags & ReflectionRuntime.MGenericDef) != 0; } }
        public bool ContainsGenericParameters { get { return (Flags & ReflectionRuntime.MGenericDef) != 0; } }

        public ParameterInfo[] GetParameters()
        {
            int n = (int)ReflectionRuntime.Q(rec + RMETHOD_PARAMETERS);
            long ps = ReflectionRuntime.Q(rec + RMETHOD_PARAMETERS_AT);
            var r = new ParameterInfo[n];
            for (int i = 0; i < n; i++)
                r[i] = new ParameterInfo(ps + i * RPARAM_BYTES, i);
            return r;
        }

        public object? Invoke(object? obj, object?[]? parameters)
        {
            return ReflectionRuntime.InvokeRecord(rec, ReflectionRuntime.TypeAddr(declaring), obj, parameters);
        }

        // "Int32, System.String": .NET names a primitive, an enum's or a class's full name
        internal string ParameterList()
        {
            string s = "";
            var ps = GetParameters();
            for (int i = 0; i < ps.Length; i++)
                s = s + (i > 0 ? ", " : "") + ReflectionRuntime.ShortOrFull(ps[i].ParameterType);
            return s;
        }
    }

    public sealed class ConstructorInfo : MethodBase
    {
        internal ConstructorInfo(long rec, long owner)
            : base(rec, owner, owner)
        {
        }

        internal override System.Reflection.MemberTypes TypeOfMember { get { return System.Reflection.MemberTypes.Constructor; } }

        public object Invoke(object?[]? parameters)
        {
            return ReflectionRuntime.Construct(rec, ReflectionRuntime.TypeAddr(declaring), parameters);
        }

        // .NET's form: "Void .ctor(Int32)"
        public override string ToString() { return "Void .ctor(" + ParameterList() + ")"; }

        public static bool operator ==(ConstructorInfo? left, ConstructorInfo? right)
        {
            if ((object?)left == null)
                return (object?)right == null;
            return left.Equals(right);
        }

        public static bool operator !=(ConstructorInfo? left, ConstructorInfo? right) { return !(left == right); }

        public override bool Equals(object? obj) { return base.Equals(obj); }
        public override int GetHashCode() { return base.GetHashCode(); }
    }

    public sealed class MethodInfo : MethodBase
    {
        internal MethodInfo(long rec, long owner, long reflected)
            : base(rec, owner, reflected)
        {
        }

        public Type ReturnType
        {
            get { return ReflectionRuntime.TypeOrThrow(ReflectionRuntime.Q(rec + RMETHOD_RETURN_TYPE)); }
        }

        // .NET's form: "Int32 Add(Int32, Int32)"
        public override string ToString()
        {
            return ReflectionRuntime.ShortOrFull(ReturnType) + " " + Name + "(" + ParameterList() + ")";
        }

        internal override System.Reflection.MemberTypes TypeOfMember { get { return System.Reflection.MemberTypes.Method; } }

        public MethodInfo GetBaseDefinition()
        {
            long owner = ReflectionRuntime.TypeAddr(declaring);
            long best = rec;
            long slot = ReflectionRuntime.Q(rec + RMETHOD_SLOT);
            if (IsVirtual && slot >= 0 && (ReflectionRuntime.DescFlags(owner) & ReflectionRuntime.DescFlagInterface) == 0)
                for (long d = ReflectionRuntime.Parent(owner); d != 0; d = ReflectionRuntime.Parent(d))
                {
                    long t = ReflectionRuntime.TableOrThrow(d);
                    for (long i = 0; i < ReflectionRuntime.Q(t + RTYPE_METHODS); i++)
                    {
                        long r = ReflectionRuntime.Q(t + RTYPE_METHODS_AT) + i * RMETHOD_BYTES;
                        if (ReflectionRuntime.Q(r + RMETHOD_SLOT) == slot && ReflectionRuntime.AsString(ReflectionRuntime.Q(r + RMETHOD_KEY)) == ReflectionRuntime.AsString(ReflectionRuntime.Q(rec + RMETHOD_KEY)))
                        {
                            best = r;
                            owner = d;
                        }
                    }
                }
            return new MethodInfo(best, owner, owner);
        }

        public static bool operator ==(MethodInfo? left, MethodInfo? right)
        {
            if ((object?)left == null)
                return (object?)right == null;
            return left.Equals(right);
        }

        public static bool operator !=(MethodInfo? left, MethodInfo? right)
        {
            return !(left == right);
        }

        public override bool Equals(object? obj) { return base.Equals(obj); }
        public override int GetHashCode() { return base.GetHashCode(); }
    }

    public sealed unsafe class FieldInfo : ReflMember
    {
        internal FieldInfo(long rec, long owner, long reflected)
            : base(rec, owner, reflected, ReflectionRuntime.AsString(ReflectionRuntime.Q(rec)))
        {
        }

        private long Flags
        {
            get { return ReflectionRuntime.Q(rec + RFIELD_FLAGS); }
        }

        internal override long Factory { get { return ReflectionRuntime.Q(rec + RFIELD_MAKER); } }
        internal override System.Reflection.MemberTypes TypeOfMember { get { return System.Reflection.MemberTypes.Field; } }

        private int Access { get { return (int)(Flags >> 32) & 7; } }
        public bool IsPrivate { get { return Access == 1; } }
        public bool IsFamilyAndAssembly { get { return Access == 2; } }
        public bool IsAssembly { get { return Access == 3; } }
        public bool IsFamily { get { return Access == 4; } }
        public bool IsFamilyOrAssembly { get { return Access == 5; } }

        public object? GetRawConstantValue()
        {
            if (!IsLiteral)
                throw new InvalidOperationException("Operation is not valid due to the current state of the object.");
            long d = ReflectionRuntime.Q(rec + RFIELD_TYPE);
            if (Kind != ReflectionRuntime.RkEnum)
                return GetValue(null);
            int kind = ReflectionRuntime.ElementKind(Kind, d);
            return ReflectionRuntime.BoxBits(kind, ReflectionRuntime.PrimOf(kind), ReflectionRuntime.Q(rec + RFIELD_CONSTANT));
        }

        public Type FieldType { get { return ReflectionRuntime.TypeOrThrow(ReflectionRuntime.Q(rec + RFIELD_TYPE)); } }
        public bool IsStatic { get { return (Flags & ReflectionRuntime.FStatic) != 0; } }
        public bool IsPublic { get { return (Flags & ReflectionRuntime.FPublic) != 0; } }
        public bool IsInitOnly { get { return (Flags & ReflectionRuntime.FInitOnly) != 0; } }
        public bool IsLiteral { get { return (Flags & ReflectionRuntime.FLiteral) != 0; } }

        private int Kind { get { return (int)ReflectionRuntime.Q(rec + RFIELD_KIND); } }

        private long Address(object? obj)
        {
            long owner = ReflectionRuntime.TypeAddr(declaring);
            if (IsStatic)
            {
                ReflectionRuntime.RunCctor(ReflectionRuntime.TableOrThrow(owner));
                long sa = ReflectionRuntime.Q(rec + RFIELD_STATIC);
                if (sa == 0)
                    throw new NotSupportedException("Magnos reflection: static field " + name + " has no storage in this program");
                return sa;
            }
            ReflectionRuntime.CheckTarget(obj, owner, true);
            long a = ReflectionRuntime.ObjAddr(obj!) + ReflectionRuntime.Q(rec + RFIELD_OFFSET);
            if ((ReflectionRuntime.DescFlags(owner) & ReflectionRuntime.DescFlagValue) != 0)
                a = a + 8;
            return a;
        }

        public object? GetValue(object? obj)
        {
            if (IsLiteral)
                return ReflectionRuntime.BoxBits(Kind, ReflectionRuntime.Q(rec + RFIELD_TYPE), ReflectionRuntime.Q(rec + RFIELD_CONSTANT));
            return ReflectionRuntime.Box(Kind, ReflectionRuntime.Q(rec + RFIELD_TYPE), Address(obj));
        }

        public void SetValue(object? obj, object? value)
        {
            if (IsLiteral)
                throw new FieldAccessException("Cannot set a constant field.");
            if (IsStatic && IsInitOnly)
                throw new FieldAccessException("Cannot set initonly static field '" + name + "' after type '" + declaring.FullName + "' is initialized.");
            long a = Address(obj);
            object? keep = null;
            long desc = ReflectionRuntime.Q(rec + RFIELD_TYPE);
            long slot = ReflectionRuntime.Unbox(value, Kind, desc, ref keep);
            if (Kind == ReflectionRuntime.RkStruct)
            {
                int size = (int)ReflectionRuntime.Q(ReflectionRuntime.TableOrThrow(desc) + RTYPE_SIZE);
                if (size <= 8)
                {
                    long* s = stackalloc long[1];
                    *s = slot;
                    ReflectionRuntime.Copy((long)s, a, size);
                }
                else
                    ReflectionRuntime.Copy(slot, a, size);
                return;
            }
            if (Kind == ReflectionRuntime.RkRef)
                ReflectionRuntime.Write(a, ReflectionRuntime.RkI8, slot);
            else
                ReflectionRuntime.Write(a, ReflectionRuntime.ElementKind(Kind, desc), slot);
        }

        public override string ToString()
        {
            return ReflectionRuntime.ShortOrFull(FieldType) + " " + name;
        }

        public static bool operator ==(FieldInfo? left, FieldInfo? right)
        {
            if ((object?)left == null)
                return (object?)right == null;
            return left.Equals(right);
        }

        public static bool operator !=(FieldInfo? left, FieldInfo? right)
        {
            return !(left == right);
        }

        public override bool Equals(object? obj) { return base.Equals(obj); }
        public override int GetHashCode() { return base.GetHashCode(); }
    }

    public sealed class PropertyInfo : ReflMember
    {
        internal PropertyInfo(long rec, long owner, long reflected)
            : base(rec, owner, reflected, ReflectionRuntime.AsString(ReflectionRuntime.Q(rec)))
        {
        }

        internal override long Factory { get { return ReflectionRuntime.Q(rec + RPROP_MAKER); } }
        internal override System.Reflection.MemberTypes TypeOfMember { get { return System.Reflection.MemberTypes.Property; } }

        public MethodInfo? GetGetMethod(bool nonPublic) { return Accessor(RPROP_GETTER, !nonPublic); }
        public MethodInfo? GetSetMethod(bool nonPublic) { return Accessor(RPROP_SETTER, !nonPublic); }

        public MethodInfo[] GetAccessors() { return GetAccessors(false); }

        public MethodInfo[] GetAccessors(bool nonPublic)
        {
            var l = new System.Collections.Generic.List<MethodInfo>();
            MethodInfo? g = Accessor(RPROP_GETTER, !nonPublic), s = Accessor(RPROP_SETTER, !nonPublic);
            if ((object?)g != null)
                l.Add(g);
            if ((object?)s != null)
                l.Add(s);
            return l.ToArray();
        }

        public Type PropertyType { get { return ReflectionRuntime.TypeOrThrow(ReflectionRuntime.Q(rec + RPROP_TYPE)); } }
        public bool CanRead { get { return ReflectionRuntime.Q(rec + RPROP_GETTER) != 0; } }
        public bool CanWrite { get { return ReflectionRuntime.Q(rec + RPROP_SETTER) != 0; } }

        private MethodInfo? Accessor(int at, bool publicOnly)
        {
            long m = ReflectionRuntime.Q(rec + at);
            if (m == 0)
                return null;
            if (publicOnly && (ReflectionRuntime.Q(m + RMETHOD_FLAGS) & ReflectionRuntime.MPublic) == 0)
                return null;
            return new MethodInfo(m, ReflectionRuntime.TypeAddr(declaring), reflected);
        }

        public MethodInfo? GetMethod { get { return Accessor(RPROP_GETTER, false); } }
        public MethodInfo? SetMethod { get { return Accessor(RPROP_SETTER, false); } }
        public MethodInfo? GetGetMethod() { return Accessor(RPROP_GETTER, true); }
        public MethodInfo? GetSetMethod() { return Accessor(RPROP_SETTER, true); }

        public ParameterInfo[] GetIndexParameters()
        {
            MethodInfo? g = GetMethod;
            if (g != null)
                return g.GetParameters();
            int n = (int)ReflectionRuntime.Q(rec + RPROP_INDEXES);
            var all = SetMethod!.GetParameters();
            var r = new ParameterInfo[n];
            for (int i = 0; i < n; i++)
                r[i] = all[i];
            return r;
        }

        public object? GetValue(object? obj, object?[]? index)
        {
            MethodInfo? g = GetMethod;
            if (g == null)
                throw new ArgumentException("Property get method not found.");
            return g.Invoke(obj, index);
        }

        public void SetValue(object? obj, object? value, object?[]? index)
        {
            MethodInfo? s = SetMethod;
            if (s == null)
                throw new ArgumentException("Property set method not found.");
            int n = index == null ? 0 : index.Length;
            var all = new object?[n + 1];
            for (int i = 0; i < n; i++)
                all[i] = index![i];
            all[n] = value;
            s.Invoke(obj, all);
        }

        public object? GetValue(object? obj)
        {
            MethodInfo? g = GetMethod;
            if (g == null)
                throw new ArgumentException("Property get method not found.");
            if (ReflectionRuntime.Q(rec + RPROP_INDEXES) != 0)
                throw new System.Reflection.TargetParameterCountException("Parameter count mismatch.");
            return g.Invoke(obj, null);
        }

        public void SetValue(object? obj, object? value)
        {
            MethodInfo? s = SetMethod;
            if (s == null)
                throw new ArgumentException("Property set method not found.");
            if (ReflectionRuntime.Q(rec + RPROP_INDEXES) != 0)
                throw new System.Reflection.TargetParameterCountException("Parameter count mismatch.");
            s.Invoke(obj, new object?[] { value });
        }

        public override string ToString()
        {
            string s = ReflectionRuntime.ShortOrFull(PropertyType) + " " + name;
            if (ReflectionRuntime.Q(rec + RPROP_INDEXES) == 0)
                return s;
            var ps = GetIndexParameters();
            for (int i = 0; i < ps.Length; i++)
                s = s + (i == 0 ? " [" : ", ") + ReflectionRuntime.ShortOrFull(ps[i].ParameterType);
            return s + "]";
        }

        public static bool operator ==(PropertyInfo? left, PropertyInfo? right)
        {
            if ((object?)left == null)
                return (object?)right == null;
            return left.Equals(right);
        }

        public static bool operator !=(PropertyInfo? left, PropertyInfo? right)
        {
            return !(left == right);
        }

        public override bool Equals(object? obj) { return base.Equals(obj); }
        public override int GetHashCode() { return base.GetHashCode(); }
    }
}

namespace M12.CoreLib
{
    using M12.CoreLib.Reflection;

    /// <summary>System.Type's members on Magnos (a Type is its descriptor):
    /// bound by the instantiator's static shim, `this` first.</summary>
    public static unsafe class CorlibType
    {
        private static long D(Type t)
        {
            return ReflectionRuntime.TypeAddr(t);
        }

        private static long Flags(Type t)
        {
            return ReflectionRuntime.DescFlags(D(t));
        }

        private static long TableFlags(Type t)
        {
            return ReflectionRuntime.Q(ReflectionRuntime.TableOrThrow(D(t)) + RTYPE_FLAGS);
        }

        // a type without a table: a corlib type - what its descriptor says,
        // else NotSupportedException
        private static bool Known(Type t)
        {
            return ReflectionRuntime.Table(D(t)) != 0;
        }

        public static bool get_IsValueType(Type t)
        {
            if (t.FullName == "System.Void")
                return true;
            // a generic definition has the flag in its table only
            return (Flags(t) & ReflectionRuntime.DescFlagValue) != 0 || ReflectionRuntime.Table(D(t)) != 0 && (TableFlags(t) & 96) == 96;
        }

        public static bool get_IsInterface(Type t)
        {
            return (Flags(t) & ReflectionRuntime.DescFlagInterface) != 0;
        }

        public static bool get_IsClass(Type t)
        {
            return !get_IsValueType(t) && !get_IsInterface(t);
        }

        public static bool get_IsEnum(Type t)
        {
            if (Known(t))
                return (TableFlags(t) & ReflectionRuntime.TypeEnum) != 0;
            if (ReflectionRuntime.PrimKind(D(t)) != 0 || !get_IsValueType(t))
                return false;
            throw new NotSupportedException("Magnos reflection: IsEnum of " + t.FullName);
        }

        public static bool get_IsPrimitive(Type t)
        {
            return ReflectionRuntime.PrimKind(D(t)) != 0;
        }

        public static bool get_IsAbstract(Type t)
        {
            if (Known(t))
                return (TableFlags(t) & ReflectionRuntime.TypeAbstract) != 0 || get_IsInterface(t);
            if (t == typeof(object) || t.IsArray || ReflectionRuntime.PrimKind(D(t)) != 0)
                return false;
            throw new NotSupportedException("Magnos reflection: IsAbstract of " + t.FullName);
        }

        public static bool get_IsSealed(Type t)
        {
            if (Known(t))
                return (TableFlags(t) & ReflectionRuntime.TypeSealed) != 0;
            if (t == typeof(object))
                return false;
            if (t.IsArray || ReflectionRuntime.PrimKind(D(t)) != 0)
                return true;
            throw new NotSupportedException("Magnos reflection: IsSealed of " + t.FullName);
        }

        public static bool get_IsGenericType(Type t)
        {
            if (Known(t))
                return (TableFlags(t) & ReflectionRuntime.TypeGeneric) != 0;
            if (ReflectionRuntime.IndexOf(t.Name, 96) < 0)
                return false;
            throw new NotSupportedException("Magnos reflection: IsGenericType of " + t.FullName);
        }

        public static Type[] GetGenericArguments(Type t)
        {
            if (!Known(t))
            {
                if (ReflectionRuntime.IndexOf(t.Name, 96) < 0)
                    return new Type[0];
                throw new NotSupportedException("Magnos reflection: GetGenericArguments of " + t.FullName);
            }
            long tb = ReflectionRuntime.TableOrThrow(D(t));
            int n = (int)ReflectionRuntime.Q(tb + RTYPE_ARGUMENTS);
            long at = ReflectionRuntime.Q(tb + RTYPE_ARGUMENTS_AT);
            var r = new Type[n];
            for (int i = 0; i < n; i++)
                r[i] = ReflectionRuntime.TypeOrThrow(ReflectionRuntime.Q(at + i * 8));
            return r;
        }

        public static Type? get_BaseType(Type t)
        {
            if (get_IsInterface(t))
                return null;
            long p = ReflectionRuntime.Parent(D(t));
            if (p == 0)
                return null;
            return ReflectionRuntime.AsType(p);
        }

        public static string? get_Namespace(Type t)
        {
            return ReflectionRuntime.NamespaceOf(t.FullName!);
        }

        // ---- members: BindingFlags as .NET's (ReflectionRuntime.Records)
        private const int Every = ReflectionRuntime.Default;

        public static readonly Type[] EmptyTypes = new Type[0];

        public static MethodInfo[] GetMethods(Type t) { return Methods(t, Every); }
        public static MethodInfo[] GetMethods(Type t, System.Reflection.BindingFlags bindingAttr) { return Methods(t, (int)bindingAttr); }
        public static FieldInfo[] GetFields(Type t) { return Fields(t, Every); }
        public static FieldInfo[] GetFields(Type t, System.Reflection.BindingFlags bindingAttr) { return Fields(t, (int)bindingAttr); }
        public static PropertyInfo[] GetProperties(Type t) { return Properties(t, Every); }
        public static PropertyInfo[] GetProperties(Type t, System.Reflection.BindingFlags bindingAttr) { return Properties(t, (int)bindingAttr); }
        public static ConstructorInfo[] GetConstructors(Type t) { return Constructors(t, ReflectionRuntime.Instance | ReflectionRuntime.Public); }
        public static ConstructorInfo[] GetConstructors(Type t, System.Reflection.BindingFlags bindingAttr) { return Constructors(t, (int)bindingAttr); }

        private static MethodInfo[] Methods(Type t, int flags)
        {
            long[] owners;
            var recs = ReflectionRuntime.Records(D(t), ReflectionRuntime.Methods, flags, out owners);
            var r = new MethodInfo[recs.Length];
            for (int i = 0; i < recs.Length; i++)
                r[i] = new MethodInfo(recs[i], owners[i], D(t));
            return r;
        }

        private static FieldInfo[] Fields(Type t, int flags)
        {
            long[] owners;
            var recs = ReflectionRuntime.Records(D(t), ReflectionRuntime.Fields, flags, out owners);
            var r = new FieldInfo[recs.Length];
            for (int i = 0; i < recs.Length; i++)
                r[i] = new FieldInfo(recs[i], owners[i], D(t));
            return r;
        }

        private static PropertyInfo[] Properties(Type t, int flags)
        {
            long[] owners;
            var recs = ReflectionRuntime.Records(D(t), ReflectionRuntime.Properties, flags, out owners);
            var r = new PropertyInfo[recs.Length];
            for (int i = 0; i < recs.Length; i++)
                r[i] = new PropertyInfo(recs[i], owners[i], D(t));
            return r;
        }

        private static ConstructorInfo[] Constructors(Type t, int flags)
        {
            long[] owners;
            var recs = ReflectionRuntime.Records(D(t), ReflectionRuntime.Constructors, flags, out owners);
            var r = new ConstructorInfo[recs.Length];
            for (int i = 0; i < recs.Length; i++)
                r[i] = new ConstructorInfo(recs[i], owners[i]);
            return r;
        }

        public static System.Reflection.MemberInfo[] GetMembers(Type t) { return GetMembers(t, (System.Reflection.BindingFlags)Every); }

        // .NET's order: methods, constructors, properties, fields (events and nested types: not recorded)
        public static System.Reflection.MemberInfo[] GetMembers(Type t, System.Reflection.BindingFlags bindingAttr)
        {
            var l = new System.Collections.Generic.List<System.Reflection.MemberInfo>();
            int flags = (int)bindingAttr;
            foreach (MethodInfo m in Methods(t, flags))
                l.Add(m);
            foreach (ConstructorInfo c in Constructors(t, flags))
                l.Add(c);
            foreach (PropertyInfo p in Properties(t, flags))
                l.Add(p);
            foreach (FieldInfo f in Fields(t, flags))
                l.Add(f);
            return l.ToArray();
        }

        private static System.Reflection.AmbiguousMatchException Ambiguous(Type t, string name)
        {
            return new System.Reflection.AmbiguousMatchException("Ambiguous match found for '" + t.FullName + " " + name + "'.");
        }

        private static void NotNull(object? o, string name)
        {
            if (o == null)
                throw new ArgumentNullException(name);
        }

        public static MethodInfo? GetMethod(Type t, string name) { return Method(t, name, Every, null); }
        public static MethodInfo? GetMethod(Type t, string name, System.Reflection.BindingFlags bindingAttr) { return Method(t, name, (int)bindingAttr, null); }

        public static MethodInfo? GetMethod(Type t, string name, Type[] types)
        {
            NotNull(types, "types");
            return Method(t, name, Every, types);
        }

        public static MethodInfo? GetMethod(Type t, string name, System.Reflection.BindingFlags bindingAttr, Type[] types)
        {
            NotNull(types, "types");
            return Method(t, name, (int)bindingAttr, types);
        }

        private static MethodInfo? Method(Type t, string name, int flags, Type[]? types)
        {
            NotNull(name, "name");
            MethodInfo? found = null;
            var all = Methods(t, flags);
            for (int i = 0; i < all.Length; i++)
            {
                if (!ReflectionRuntime.SameName(all[i].Name, name, flags) || types != null && !ReflectionRuntime.Takes(all[i].rec, types))
                    continue;
                if (types != null)
                    return all[i];
                if ((object?)found != null)
                    throw Ambiguous(t, name);
                found = all[i];
            }
            return found;
        }

        public static FieldInfo? GetField(Type t, string name) { return GetField(t, name, (System.Reflection.BindingFlags)Every); }

        public static FieldInfo? GetField(Type t, string name, System.Reflection.BindingFlags bindingAttr)
        {
            NotNull(name, "name");
            var all = Fields(t, (int)bindingAttr);
            for (int i = 0; i < all.Length; i++)
                if (ReflectionRuntime.SameName(all[i].Name, name, (int)bindingAttr))
                    return all[i];
            return null;
        }

        public static PropertyInfo? GetProperty(Type t, string name) { return Property(t, name, Every, null, null); }
        public static PropertyInfo? GetProperty(Type t, string name, System.Reflection.BindingFlags bindingAttr) { return Property(t, name, (int)bindingAttr, null, null); }
        public static PropertyInfo? GetProperty(Type t, string name, Type? returnType) { return Property(t, name, Every, returnType, null); }

        public static PropertyInfo? GetProperty(Type t, string name, Type[] types)
        {
            NotNull(types, "types");
            return Property(t, name, Every, null, types);
        }

        public static PropertyInfo? GetProperty(Type t, string name, Type? returnType, Type[] types)
        {
            NotNull(types, "types");
            return Property(t, name, Every, returnType, types);
        }

        private static PropertyInfo? Property(Type t, string name, int flags, Type? type, Type[]? index)
        {
            NotNull(name, "name");
            PropertyInfo? found = null;
            var all = Properties(t, flags);
            for (int i = 0; i < all.Length; i++)
            {
                if (!ReflectionRuntime.SameName(all[i].Name, name, flags) || type != null && all[i].PropertyType != type)
                    continue;
                if (index != null)
                {
                    var ps = all[i].GetIndexParameters();
                    bool same = ps.Length == index.Length;
                    for (int k = 0; same && k < ps.Length; k++)
                        same = ps[k].ParameterType == index[k];
                    if (!same)
                        continue;
                }
                if ((object?)found != null)
                    throw Ambiguous(t, name);
                found = all[i];
            }
            return found;
        }

        public static ConstructorInfo? GetConstructor(Type t, Type[] types) { return GetConstructor(t, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public, types); }

        public static ConstructorInfo? GetConstructor(Type t, System.Reflection.BindingFlags bindingAttr, Type[] types)
        {
            NotNull(types, "types");
            var all = Constructors(t, (int)bindingAttr);
            for (int i = 0; i < all.Length; i++)
                if (ReflectionRuntime.Takes(all[i].rec, types))
                    return all[i];
            return null;
        }

        // ---- relations between types

        public static Type[] GetInterfaces(Type t)
        {
            long table = ReflectionRuntime.TableOrThrow(D(t));
            var r = new Type[(int)ReflectionRuntime.Q(table + RTYPE_INTERFACES)];
            for (int i = 0; i < r.Length; i++)
                r[i] = ReflectionRuntime.TypeOrThrow(ReflectionRuntime.Q(ReflectionRuntime.Q(table + RTYPE_INTERFACES_AT) + i * 8));
            return r;
        }

        public static Type? GetInterface(Type t, string name) { return GetInterface(t, name, false); }

        // a full name, or a simple one
        public static Type? GetInterface(Type t, string name, bool ignoreCase)
        {
            NotNull(name, "name");
            Type? found = null;
            foreach (Type i in GetInterfaces(t))
            {
                if (!ReflectionRuntime.SameName(name.Contains('.') ? i.FullName! : i.Name, name, ignoreCase ? 1 : 0))
                    continue;
                if (found != null)
                    throw Ambiguous(t, name);
                found = i;
            }
            return found;
        }

        public static bool IsSubclassOf(Type t, Type c)
        {
            NotNull(c, "c");
            for (long d = ReflectionRuntime.Parent(D(t)); d != 0; d = ReflectionRuntime.Parent(d))
                if (d == D(c))
                    return true;
            return get_IsInterface(t) && c == typeof(object);
        }

        public static bool IsInstanceOfType(Type t, object? o)
        {
            if (o == null)
                return false;
            return o.GetType() == t || ReflectionRuntime.IsInst(o, D(t)) != 0 || IsAssignableFrom(t, o.GetType());
        }

        public static bool IsAssignableTo(Type t, Type? targetType) { return targetType != null && IsAssignableFrom(targetType, t); }

        public static bool IsAssignableFrom(Type t, Type? c)
        {
            if (c == null)
                return false;
            if (c == t || t == typeof(object) || IsSubclassOf(c, t))
                return true;
            if (t.IsArray)
                // of references: covariant; of values: the same (or its unsigned twin, enum - ECMA I.8.7.1: not here)
                return c.IsArray && !get_IsValueType(c.GetElementType()!) && !get_IsValueType(t.GetElementType()!) && IsAssignableFrom(t.GetElementType()!, c.GetElementType()!);
            if (c.IsArray)
                return t == typeof(Array) || get_IsInterface(t) && ArrayHas(c, t);
            if (get_IsInterface(t))
            {
                long table = ReflectionRuntime.Table(D(c));
                if (table != 0)
                {
                    for (int i = 0; i < ReflectionRuntime.Q(table + RTYPE_INTERFACES); i++)
                        if (ReflectionRuntime.Q(ReflectionRuntime.Q(table + RTYPE_INTERFACES_AT) + i * 8) == D(t))
                            return true;
                }
                // the descriptor's own list: a corlib type's, and variant interfaces
                long list = ReflectionRuntime.Q(D(c) + TYPE_INTERFACES);
                for (long i = 0; list != 0 && i < ReflectionRuntime.Q(list); i++)
                    if (ReflectionRuntime.Q(list + 8 + i * 8) == D(t))
                        return true;
                return false;
            }
            return get_IsGenericType(t) && !get_IsGenericTypeDefinition(t) && t.Name == "Nullable`1" && GetGenericArguments(t)[0] == c;
        }

        // an array's interfaces: asked of an empty array of the type
        private static bool ArrayHas(Type array, Type iface)
        {
            return ReflectionRuntime.IsInst(Bcl.CorlibArray.CreateInstance(array.GetElementType()!, 0), D(iface)) != 0;
        }

        // ---- generic types

        public static bool get_IsGenericTypeDefinition(Type t) { return Known(t) && (TableFlags(t) & ReflectionRuntime.TypeDefinition) != 0; }
        public static bool get_ContainsGenericParameters(Type t) { return get_IsGenericTypeDefinition(t); }
        public static bool get_IsConstructedGenericType(Type t) { return get_IsGenericType(t) && !get_IsGenericTypeDefinition(t); }

        public static Type GetGenericTypeDefinition(Type t)
        {
            if (!get_IsGenericType(t))
                throw new InvalidOperationException("This operation is only valid on generic types.");
            return ReflectionRuntime.TypeOrThrow(ReflectionRuntime.Q(ReflectionRuntime.TableOrThrow(D(t)) + RTYPE_DEFINITION));
        }

        public static Type MakeGenericType(Type t, params Type[] typeArguments)
        {
            NotNull(typeArguments, "instantiation");
            if (!get_IsGenericTypeDefinition(t))
                throw new InvalidOperationException(t + " is not a GenericTypeDefinition. MakeGenericType may only be called on a type for which Type.IsGenericTypeDefinition is true.");
            for (int i = 0; i < typeArguments.Length; i++)
                NotNull(typeArguments[i], "instantiation");
            string name = t.Name;
            if (int.Parse(name.Substring(name.IndexOf('`') + 1)) != typeArguments.Length)
                throw new ArgumentException("The number of generic arguments provided doesn't equal the arity of the generic type definition.", "instantiation");
            long d = ReflectionRuntime.Instantiation(D(t), typeArguments);
            if (d == 0)
                throw new NotSupportedException("Magnos reflection: " + t.FullName + " with these arguments is not in this program (code is compiled ahead of time)");
            return ReflectionRuntime.AsType(d);
        }

        public static Type MakeArrayType(Type t)
        {
            long d = ReflectionRuntime.ArrayOf(D(t));
            if (d == 0)
                throw new NotSupportedException("Magnos reflection: " + t.FullName + "[] is not in this program (code is compiled ahead of time)");
            return ReflectionRuntime.AsType(d);
        }

        public static Type MakeArrayType(Type t, int rank)
        {
            if (rank <= 0)
                throw new IndexOutOfRangeException();
            long d = Bcl.CorlibArray.ArrayTypeOf(D(t), rank);
            if (d == 0 || rank == 1)
                throw new NotSupportedException("Magnos reflection: " + t.FullName + "[" + new string(',', rank - 1) + "] is not in this program (code is compiled ahead of time)");
            return ReflectionRuntime.AsType(d);
        }

        public static unsafe int GetArrayRank(Type t)
        {
            if (!t.IsArray)
                throw new ArgumentException("Must be an array type.");
            return (int)*(long*)(D(t) + ATYPE_RANK);
        }

        public static bool get_IsSZArray(Type t) { return t.IsArray && GetArrayRank(t) == 1; }

        // ---- a type by its name

        public static Type? GetType(string typeName) { return GetType(typeName, false, false); }
        public static Type? GetType(string typeName, bool throwOnError) { return GetType(typeName, throwOnError, false); }

        /// <summary>"Ns.Outer+Inner`1[[System.Int32, Lib]][], Lib": a type of this
        /// program. An assembly's name is read and not used: a program is one
        /// unit. A name of corlib's that is not in the program cannot be told
        /// from one that does not exist: NotSupportedException.</summary>
        public static Type? GetType(string typeName, bool throwOnError, bool ignoreCase)
        {
            NotNull(typeName, "typeName");
            int at = 0;
            string missing = "";
            long d = Parse(typeName, ref at, ignoreCase, ref missing);
            if (d != 0 && (at == typeName.Length || typeName[at] == ','))
                return ReflectionRuntime.AsType(d);
            if (missing.StartsWith("System."))
                throw new NotSupportedException("Magnos reflection: " + missing + " is not in this program");
            if (throwOnError)
                throw new TypeLoadException("Could not load type '" + typeName + "'.");
            return null;
        }

        private static long Parse(string s, ref int at, bool ignoreCase, ref string missing)
        {
            int from = at;
            while (at < s.Length && s[at] != '[' && s[at] != ']' && s[at] != ',')
                at++;
            string name = s.Substring(from, at - from).Trim();
            bool args = at + 1 < s.Length && s[at] == '[' && s[at + 1] != ']';
            long d = ReflectionRuntime.Named(name, ignoreCase, args || name.LastIndexOf('`') > name.LastIndexOf('+'));
            if (d == 0)
                missing = name;
            if (args)
            {
                var l = new System.Collections.Generic.List<Type>();
                at++;
                while (at < s.Length && s[at] != ']')
                {
                    bool quoted = s[at] == '[';         // with its assembly
                    if (quoted)
                        at++;
                    long a = Parse(s, ref at, ignoreCase, ref missing);
                    if (quoted)
                    {
                        while (at < s.Length && s[at] != ']')
                            at++;
                        at++;
                    }
                    if (a == 0)
                        return 0;
                    l.Add(ReflectionRuntime.AsType(a));
                    if (at < s.Length && s[at] == ',')
                        at++;
                }
                at++;
                if (d == 0)
                    return 0;
                d = ReflectionRuntime.AsType(d) == null ? 0 : ReflectionRuntime.Instantiation(d, l.ToArray());
                if (d == 0)
                    throw new NotSupportedException("Magnos reflection: " + s + " is not in this program (code is compiled ahead of time)");
            }
            while (d != 0 && at + 1 < s.Length && s[at] == '[' && s[at + 1] == ']')
            {
                at += 2;
                d = ReflectionRuntime.ArrayOf(d);
                if (d == 0)
                    throw new NotSupportedException("Magnos reflection: " + s + " is not in this program (code is compiled ahead of time)");
            }
            return d;
        }

        // ---- what kind of type

        private static int Raw(Type t) { return (int)ReflectionRuntime.Q(ReflectionRuntime.TableOrThrow(D(t)) + RTYPE_ATTRIBUTES); }
        public static bool get_IsNested(Type t) { return ReflectionRuntime.Q(ReflectionRuntime.TableOrThrow(D(t)) + RTYPE_DECLARING) != 0; }
        public static bool get_IsPublic(Type t) { return ReflectionRuntime.PrimKind(D(t)) != 0 || (Raw(t) & 7) == 1; }
        public static bool get_IsNotPublic(Type t) { return ReflectionRuntime.PrimKind(D(t)) == 0 && (Raw(t) & 7) == 0; }
        public static bool get_IsNestedPublic(Type t) { return (Raw(t) & 7) == 2; }
        public static bool get_IsNestedPrivate(Type t) { return (Raw(t) & 7) == 3; }
        public static bool get_IsNestedAssembly(Type t) { return (Raw(t) & 7) == 5; }
        public static bool get_HasElementType(Type t) { return t.IsArray; }
        public static bool get_IsByRef(Type t) { return false; }        // Magnos has no Type of a byref or pointer
        public static bool get_IsPointer(Type t) { return false; }
        public static bool get_IsGenericParameter(Type t) { return false; }
        public static System.Reflection.MemberTypes get_MemberType(Type t) { return get_IsNested(t) ? System.Reflection.MemberTypes.NestedType : System.Reflection.MemberTypes.TypeInfo; }
    }

    /// <summary>Activator.CreateInstance(Type) on Magnos.</summary>
    public static unsafe class CorlibActivator
    {
        public static object? CreateInstance(Type type, bool nonPublic)
        {
            if (type == null)
                throw new ArgumentNullException("type");
            if (nonPublic && !CorlibType.get_IsValueType(type) && !CorlibType.get_IsAbstract(type))
                foreach (ConstructorInfo c in CorlibType.GetConstructors(type, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                    if (c.GetParameters().Length == 0)
                        return c.Invoke(null);
            return CreateInstance(type);
        }

        /// <summary>The public constructor that takes these arguments: one whose
        /// parameters are the arguments' own types first, else the only one
        /// they convert to.</summary>
        public static object? CreateInstance(Type type, params object?[]? args)
        {
            if (type == null)
                throw new ArgumentNullException("type");
            if (args == null || args.Length == 0)
                return CreateInstance(type);
            ConstructorInfo? found = null;
            bool exact = false, two = false;
            if (!CorlibType.get_IsAbstract(type))
                foreach (ConstructorInfo c in CorlibType.GetConstructors(type))
                {
                    var ps = c.GetParameters();
                    if (ps.Length != args.Length)
                        continue;
                    bool fits = true, same = true;
                    for (int i = 0; i < ps.Length && fits; i++)
                    {
                        Type p = ps[i].ParameterType;
                        same &= args[i] != null && args[i]!.GetType() == p;
                        fits = args[i] == null ? !CorlibType.get_IsValueType(p) : CorlibType.IsInstanceOfType(p, args[i]) || Widens(args[i]!, p);
                    }
                    if (!fits || exact && !same)
                        continue;
                    two = (object?)found != null && !same;
                    found = c;
                    exact = same;
                }
            if ((object?)found == null)
                throw new MissingMethodException("Constructor on type '" + type.FullName + "' not found.");
            if (two)
                throw new System.Reflection.AmbiguousMatchException("Ambiguous match found for '" + type.FullName + " Void .ctor'.");
            return found.Invoke(args);
        }

        private static bool Widens(object value, Type to)
        {
            int from = ReflectionRuntime.PrimKind(ReflectionRuntime.TypeAddr(value.GetType()));
            int k = ReflectionRuntime.PrimKind(ReflectionRuntime.TypeAddr(to));
            return from != 0 && k != 0 && ReflectionRuntime.CanWiden(from, k);
        }

        public static object? CreateInstance(Type type)
        {
            if (type == null)
                throw new ArgumentNullException("type");
            long d = ReflectionRuntime.TypeAddr(type);
            long flags = ReflectionRuntime.DescFlags(d);
            if ((flags & ReflectionRuntime.DescFlagInterface) != 0)
                throw new MissingMethodException("Cannot dynamically create an instance of type '" + type.FullName + "'. Reason: Cannot create an instance of an interface.");
            long t = ReflectionRuntime.Table(d);
            if ((flags & ReflectionRuntime.DescFlagValue) != 0)
            {
                int pk = ReflectionRuntime.PrimKind(d);
                if (pk != 0)
                    return ReflectionRuntime.BoxBits(pk, d, 0);
                if (t == 0)
                    throw new NotSupportedException("Magnos reflection: no metadata for " + type.FullName);
                if ((ReflectionRuntime.Q(t + RTYPE_FLAGS) & ReflectionRuntime.TypeEnum) != 0)
                    return ReflectionRuntime.BoxBits(ReflectionRuntime.RkEnum, d, 0);
                int size = (int)ReflectionRuntime.Q(t + RTYPE_SIZE);
                return ReflectionRuntime.NewRaw(d, 8 + ((size + 7) & ~7), ReflectionRuntime.Q(t + RTYPE_LAYOUT));
            }
            if (t == 0)
                throw new NotSupportedException("Magnos reflection: no metadata for " + type.FullName);
            if ((ReflectionRuntime.Q(t + RTYPE_FLAGS) & ReflectionRuntime.TypeAbstract) != 0)
                throw new MissingMethodException("Cannot dynamically create an instance of type '" + type.FullName + "'. Reason: Cannot create an abstract class.");
            long ctor = ReflectionRuntime.Q(t + RTYPE_CTOR);
            if (ctor == 0)
                throw new MissingMethodException("Cannot dynamically create an instance of type '" + type.FullName + "'. Reason: No parameterless constructor defined.");
            object o = ReflectionRuntime.NewRaw(d, (int)ReflectionRuntime.Q(t + RTYPE_SIZE), ReflectionRuntime.Q(t + RTYPE_LAYOUT));
            if (ReflectionRuntime.ObjAddr(o) == 0)
                throw new OutOfMemoryException();
            ReflectionRuntime.RunCctor(t);
            try
            {
                ((delegate*<long, void>)ctor)(ReflectionRuntime.ObjAddr(o));
            }
            catch (Exception e)
            {
                throw new System.Reflection.TargetInvocationException(e);
            }
            return o;
        }
    }
}
