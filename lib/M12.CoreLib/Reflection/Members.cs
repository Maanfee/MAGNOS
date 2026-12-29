// System.Reflection's enums, and the members of corlib's MemberInfo, Attribute
// and CustomAttributeExtensions (C# roadmap 4.3).

namespace M12.CoreLib.Bcl.Reflection
{
    [Flags]
    public enum BindingFlags
    {
        Default = 0,
        IgnoreCase = 1,
        DeclaredOnly = 2,
        Instance = 4,
        Static = 8,
        Public = 16,
        NonPublic = 32,
        FlattenHierarchy = 64,
        InvokeMethod = 256,
        CreateInstance = 512,
        GetField = 1024,
        SetField = 2048,
        GetProperty = 4096,
        SetProperty = 8192,
        PutDispProperty = 16384,
        PutRefDispProperty = 32768,
        ExactBinding = 65536,
        SuppressChangeType = 131072,
        OptionalParamBinding = 262144,
        IgnoreReturn = 16777216,
        DoNotWrapExceptions = 33554432
    }

    [Flags]
    public enum MemberTypes
    {
        Constructor = 1,
        Event = 2,
        Field = 4,
        Method = 8,
        Property = 16,
        TypeInfo = 32,
        Custom = 64,
        NestedType = 128,
        All = 191
    }

    /// <summary>MemberInfo's members: the receiver is a Type (its descriptor) or
    /// one of M12.CoreLib.Reflection's classes.</summary>
    public static class CorlibMemberInfo
    {
        private static bool IsType(System.Reflection.MemberInfo m)
        {
            return M12.CoreLib.Reflection.ReflectionRuntime.Q(M12.CoreLib.Reflection.ReflectionRuntime.ObjAddr(m) + 8) != M12.CoreLib.Reflection.ReflectionRuntime.Marker;
        }

        private static Type AsType(System.Reflection.MemberInfo m)
        {
            return M12.CoreLib.Reflection.ReflectionRuntime.AsType(M12.CoreLib.Reflection.ReflectionRuntime.ObjAddr(m));
        }

        private static M12.CoreLib.Reflection.ReflMember AsMember(System.Reflection.MemberInfo m)
        {
            return (M12.CoreLib.Reflection.ReflMember)(object)m;
        }

        public static object[] GetCustomAttributes(System.Reflection.MemberInfo self, bool inherit)
        {
            return M12.CoreLib.Reflection.AttributeSearch.Of(self, null, inherit, false);
        }

        public static object[] GetCustomAttributes(System.Reflection.MemberInfo self, Type attributeType, bool inherit)
        {
            if (attributeType == null)
                throw new ArgumentNullException("attributeType");
            return M12.CoreLib.Reflection.AttributeSearch.Of(self, attributeType, inherit, false);
        }

        public static bool IsDefined(System.Reflection.MemberInfo self, Type attributeType, bool inherit)
        {
            return GetCustomAttributes(self, attributeType, inherit).Length != 0;
        }

        public static System.Reflection.MemberTypes get_MemberType(System.Reflection.MemberInfo self)
        {
            return IsType(self) ? CorlibType.get_MemberType(AsType(self)) : AsMember(self).TypeOfMember;
        }

        public static Type? get_ReflectedType(System.Reflection.MemberInfo self)
        {
            return IsType(self) ? AsType(self).DeclaringType : M12.CoreLib.Reflection.ReflectionRuntime.AsType(AsMember(self).reflected);
        }

        public static bool op_Equality(System.Reflection.MemberInfo? left, System.Reflection.MemberInfo? right)
        {
            if ((object?)left == null || (object?)right == null)
                return (object?)left == (object?)right;
            return (object)left == (object)right || !IsType(left) && !IsType(right) && AsMember(left).Equals((object)right);
        }

        public static bool op_Inequality(System.Reflection.MemberInfo? left, System.Reflection.MemberInfo? right) { return !op_Equality(left, right); }
    }

    /// <summary>member.GetCustomAttribute&lt;T&gt;() ...: a property's base counts too.</summary>
    public static class CorlibCustomAttributeExtensions
    {
        private static object[] Of(System.Reflection.MemberInfo element, Type attributeType, bool inherit)
        {
            if (attributeType == null)
                throw new ArgumentNullException("attributeType");
            return M12.CoreLib.Reflection.AttributeSearch.Of(element, attributeType, inherit, true);
        }

        internal static System.Attribute? One(System.Reflection.MemberInfo element, Type attributeType, bool inherit)
        {
            object[] all = Of(element, attributeType, inherit);
            if (all.Length > 1)
                throw new System.Reflection.AmbiguousMatchException("Multiple custom attributes of the same type '" + attributeType.FullName + "' found.");
            return all.Length == 0 ? null : (System.Attribute)all[0];
        }

        internal static System.Attribute[] Many(System.Reflection.MemberInfo element, Type attributeType, bool inherit)
        {
            object[] all = Of(element, attributeType, inherit);
            var r = new System.Attribute[all.Length];
            for (int i = 0; i < r.Length; i++)
                r[i] = (System.Attribute)all[i];
            return r;
        }

        public static System.Attribute? GetCustomAttribute(System.Reflection.MemberInfo element, Type attributeType) { return One(element, attributeType, true); }
        public static System.Attribute? GetCustomAttribute(System.Reflection.MemberInfo element, Type attributeType, bool inherit) { return One(element, attributeType, inherit); }
        public static T? GetCustomAttribute<T>(System.Reflection.MemberInfo element) where T : System.Attribute { return (T?)One(element, typeof(T), true); }
        public static T? GetCustomAttribute<T>(System.Reflection.MemberInfo element, bool inherit) where T : System.Attribute { return (T?)One(element, typeof(T), inherit); }
        public static IEnumerable<System.Attribute> GetCustomAttributes(System.Reflection.MemberInfo element) { return Many(element, typeof(System.Attribute), true); }
        public static IEnumerable<System.Attribute> GetCustomAttributes(System.Reflection.MemberInfo element, bool inherit) { return Many(element, typeof(System.Attribute), inherit); }
        public static IEnumerable<System.Attribute> GetCustomAttributes(System.Reflection.MemberInfo element, Type attributeType) { return Many(element, attributeType, true); }
        public static IEnumerable<System.Attribute> GetCustomAttributes(System.Reflection.MemberInfo element, Type attributeType, bool inherit) { return Many(element, attributeType, inherit); }
        public static IEnumerable<T> GetCustomAttributes<T>(System.Reflection.MemberInfo element) where T : System.Attribute { return GetCustomAttributes<T>(element, true); }

        public static IEnumerable<T> GetCustomAttributes<T>(System.Reflection.MemberInfo element, bool inherit) where T : System.Attribute
        {
            object[] all = Of(element, typeof(T), inherit);
            var r = new T[all.Length];
            for (int i = 0; i < r.Length; i++)
                r[i] = (T)all[i];
            return r;
        }

        public static bool IsDefined(System.Reflection.MemberInfo element, Type attributeType) { return Of(element, attributeType, true).Length != 0; }
        public static bool IsDefined(System.Reflection.MemberInfo element, Type attributeType, bool inherit) { return Of(element, attributeType, inherit).Length != 0; }
    }
}

namespace M12.CoreLib.Bcl
{
    using M12.CoreLib.Bcl.Reflection;

    // its static members
    public abstract partial class Attribute
    {
        public static System.Attribute? GetCustomAttribute(System.Reflection.MemberInfo element, Type attributeType) { return CorlibCustomAttributeExtensions.One(element, attributeType, true); }
        public static System.Attribute? GetCustomAttribute(System.Reflection.MemberInfo element, Type attributeType, bool inherit) { return CorlibCustomAttributeExtensions.One(element, attributeType, inherit); }
        public static System.Attribute[] GetCustomAttributes(System.Reflection.MemberInfo element) { return CorlibCustomAttributeExtensions.Many(element, typeof(System.Attribute), true); }
        public static System.Attribute[] GetCustomAttributes(System.Reflection.MemberInfo element, bool inherit) { return CorlibCustomAttributeExtensions.Many(element, typeof(System.Attribute), inherit); }
        public static System.Attribute[] GetCustomAttributes(System.Reflection.MemberInfo element, Type attributeType) { return CorlibCustomAttributeExtensions.Many(element, attributeType, true); }
        public static System.Attribute[] GetCustomAttributes(System.Reflection.MemberInfo element, Type attributeType, bool inherit) { return CorlibCustomAttributeExtensions.Many(element, attributeType, inherit); }
        public static bool IsDefined(System.Reflection.MemberInfo element, Type attributeType) { return CorlibCustomAttributeExtensions.IsDefined(element, attributeType, true); }
        public static bool IsDefined(System.Reflection.MemberInfo element, Type attributeType, bool inherit) { return CorlibCustomAttributeExtensions.IsDefined(element, attributeType, inherit); }
    }
}
