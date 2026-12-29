// Reflection (C# roadmap 4.3) against .NET's: BindingFlags, constructors,
// attributes, types by name, generic definitions, interfaces, the library's own
// types. Lists are sorted: .NET leaves their order open.

#pragma warning disable CS0618   // RxDerived is [Obsolete] on purpose: reflection reads that attribute

using System.Collections.Generic;
using System.Reflection;

namespace M12.CompilerTests;

[AttributeUsage(AttributeTargets.All, AllowMultiple = true)]
public sealed class NoteAttribute : Attribute
{
    public NoteAttribute(string text) { Text = text; }
    public NoteAttribute(string text, int level, params string[] tags) { Text = text; Level = level; Tags = tags; }
    public string Text { get; }
    public int Level { get; set; }
    public string[]? Tags { get; }
    public Type? About { get; set; }
    public ConsoleColor Color { get; set; }
    public object? Any;
    public override string ToString()
    {
        return Text + "/" + Level + "/" + (Tags == null ? "-" : string.Join("+", Tags)) + "/" + (About == null ? "-" : About.Name) + "/" + Color + "/" + (Any ?? "-");
    }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Property, Inherited = false)]
public sealed class OwnAttribute : Attribute
{
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Property)]
public sealed class OnceAttribute : Attribute
{
    public OnceAttribute(int v) { V = v; }
    public int V;
}

public interface IRxName
{
    string Name { get; }
}

public interface IRxBoth : IRxName, IComparable<int>
{
}

[Note("base", 3, "a", "b", About = typeof(RxOuter.Inner), Color = ConsoleColor.Red, Any = 5L)]
[Own]
[Once(1)]
public abstract class RxBase : IRxName
{
    private int hiddenInBase = 1;
    protected int family = 2;
    internal static string shared = "s";
    public static int Open = 3;
    protected RxBase() { }
    [Note("name")]
    [Once(10)]
    public virtual string Name { get { return "base" + hiddenInBase; } }
    [Note("m1"), Note("m2", Any = typeof(int))]
    [Own]
    [Once(11)]
    public virtual int Work(int x) { return x; }
    protected static int Twice(int x) { return x * 2; }
    private int Secret() { return family; }
    public static string Both(string a, string b) { return a + "|" + b; }
}

[Once(2)]
[Obsolete("old", false)]
public class RxDerived : RxBase, IRxBoth, ICloneable
{
    private readonly string text;
    private string? note;
    public int Number;

    public RxDerived() { text = "none"; }
    public RxDerived(string text) { this.text = text; }
    public RxDerived(string text, int number) { this.text = text; Number = number; }
    private RxDerived(long secret) { text = "secret" + secret; }

    [Once(20)]
    public override string Name { get { return text; } }
    [Note("derived")]
    public override int Work(int x) { return x + 1; }
    private string Hide(string s, int n) { return s + n + text; }
    internal static string? Maybe(string? s) { return s == null ? null : s + "!"; }
    public string? Note { get { return note; } private set { note = value; } }
    public int this[int i] { get { return i + Number; } set { Number = i * value; } }
    public int this[string s] { get { return s.Length; } }
    public int CompareTo(int other) { return 0; }
    public object Clone() { return MemberwiseClone(); }
}

public class RxOuter
{
    public class Inner { public int V = 4; }
    private struct Hidden { public int A; public Hidden(int a) { A = a; } }
    public static Type HiddenType { get { return typeof(Hidden); } }
}

public class RxBox<T>
{
    public T? Value;
    public RxBox() { }
    public RxBox(T v) { Value = v; }
    public T? Get() { return Value; }
}

public struct RxPair<TA, TB>
{
    public TA A;
    public TB B;
}

public static partial class BclTest
{
    private static string Names(MemberInfo[] members)
    {
        var l = new List<string>();
        foreach (MemberInfo m in members)
            if (m.DeclaringType != typeof(object))
                l.Add(m.Name);
        l.Sort(StringComparer.Ordinal);
        return string.Join(",", l);
    }

    private static string Sorted(IEnumerable<object> items)
    {
        var l = new List<string>();
        foreach (object o in items)
            // the C# compiler's own attributes are not in Magnos' tables
            if (!o.GetType().Name.StartsWith("Nullable") && o.GetType().Name != "DefaultMemberAttribute")
                l.Add(o is OnceAttribute once ? "once" + once.V : o is NoteAttribute ? "" + o : o.GetType().Name);
        l.Sort(StringComparer.Ordinal);
        return string.Join(" ", l);
    }

    private static string Types(IEnumerable<Type> types)
    {
        var l = new List<string>();
        foreach (Type t in types)
            l.Add(t.Name);
        l.Sort(StringComparer.Ordinal);
        return string.Join(",", l);
    }

    private static void Reflected()
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags own = all | BindingFlags.DeclaredOnly;
        Type b = typeof(RxBase), d = typeof(RxDerived);
        object o = new RxDerived("text", 7);

        // BindingFlags
        P("fields own", Names(d.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly | BindingFlags.Public).Where(f => !f.Name.StartsWith("<")).ToArray()));
        P("fields all", Names(d.GetFields(all)));
        P("fields flat", Names(d.GetFields(all | BindingFlags.FlattenHierarchy)));
        P("fields default", Names(d.GetFields()));
        P("fields none", d.GetFields(BindingFlags.Public).Length + " " + d.GetFields(BindingFlags.Instance).Length + " " + d.GetFields(BindingFlags.Default).Length);
        P("base methods", Names(b.GetMethods(own)));
        P("derived methods", Names(d.GetMethods(own)));
        P("derived all", Names(d.GetMethods(all)));
        P("static flat", Names(d.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy)));
        P("static", Names(d.GetMethods(BindingFlags.Static | BindingFlags.Public)));
        P("nonpublic", Names(d.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)));
        P("properties", Names(d.GetProperties()));
        P("properties own", Names(d.GetProperties(own)));
        P("members own", Names(d.GetMembers(own)));
        X("ignore case", () => d.GetMethod("wORK", BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase));
        X("case", () => d.GetMethod("wORK"));
        X("private default", () => d.GetMethod("Hide"));
        X("base private", () => d.GetMethod("Secret", all));
        X("base private own", () => b.GetMethod("Secret", all));

        // non-public members, strings
        X("hide", () => d.GetMethod("Hide", all)!.Invoke(o, new object[] { "n", 3 }));
        X("maybe", () => d.GetMethod("Maybe", all)!.Invoke(null, new object[] { "yes" }));
        X("maybe null", () => d.GetMethod("Maybe", all)!.Invoke(null, new object?[] { null }));
        X("twice", () => b.GetMethod("Twice", all)!.Invoke(null, new object[] { 21 }));
        X("both", () => b.GetMethod("Both")!.Invoke(null, new object[] { "a", "b" }));
        X("both wrong", () => b.GetMethod("Both")!.Invoke(null, new object[] { "a", 1 }));
        X("text", () => d.GetField("text", all)!.GetValue(o));
        X("shared", () => b.GetField("shared", all)!.GetValue(null));
        b.GetField("shared", all)!.SetValue(null, "changed");
        P("shared now", RxBase.shared);
        b.GetField("hiddenInBase", all)!.SetValue(o, 50);
        X("family", () => d.GetField("family", all)!.GetValue(o));
        X("base field of derived", () => d.GetField("hiddenInBase", all));
        PropertyInfo note = d.GetProperty("Note")!;
        note.SetValue(o, "set");
        X("note", () => note.GetValue(o));
        X("note setter", () => note.GetSetMethod());
        X("note setter all", () => note.GetSetMethod(true));
        X("accessors", () => note.GetAccessors().Length + " " + note.GetAccessors(true).Length);
        MethodInfo hide = d.GetMethod("Hide", all)!;
        P("access", hide.IsPrivate + " " + hide.IsPublic + " " + d.GetMethod("Maybe", all)!.IsAssembly + " " + b.GetMethod("Twice", all)!.IsFamily + " " + b.GetField("family", all)!.IsFamily + " " + d.GetField("text", all)!.IsInitOnly);

        // indexers
        PropertyInfo item = d.GetProperty("Item", new[] { typeof(int) })!;
        X("item", () => item.GetValue(o, new object[] { 5 }));
        item.SetValue(o, 6, new object[] { 7 });
        X("item set", () => ((RxDerived)o).Number);
        X("item string", () => d.GetProperty("Item", new[] { typeof(string) })!.GetValue(o, new object[] { "four" }));
        X("item two", () => d.GetProperty("Item"));
        X("item text", () => item);
        X("method text", () => hide);
        X("field text", () => d.GetField("text", all));
        X("ctor text", () => d.GetConstructor(new[] { typeof(string), typeof(int) }));

        // constructors
        P("ctors", d.GetConstructors().Length + " " + d.GetConstructors(all).Length + " " + b.GetConstructors().Length + " " + b.GetConstructors(own & ~BindingFlags.Static).Length);
        X("ctor", () => ((RxDerived)d.GetConstructor(new[] { typeof(string) })!.Invoke(new object[] { "made" })).Name);
        X("ctor none", () => d.GetConstructor(new[] { typeof(long) }));
        X("ctor private", () => ((RxDerived)d.GetConstructor(all, new[] { typeof(long) })!.Invoke(new object[] { 9L })).Name);
        X("ctor abstract", () => b.GetConstructor(all & ~BindingFlags.Static, Type.EmptyTypes)!.Invoke(null));
        X("ctor name", () => d.GetConstructor(Type.EmptyTypes)!.Name + " " + d.GetConstructor(Type.EmptyTypes)!.MemberType + " " + d.GetConstructor(Type.EmptyTypes)!.IsConstructor);
        X("create args", () => ((RxDerived)Activator.CreateInstance(d, "x", 5)!).Number);
        X("create one", () => ((RxDerived)Activator.CreateInstance(d, "only")!).Name);
        X("create none", () => ((RxDerived)Activator.CreateInstance(d)!).Name);
        X("create missing", () => Activator.CreateInstance(d, 1.5));
        X("create abstract", () => Activator.CreateInstance(b));
        Type hidden = RxOuter.HiddenType;
        X("struct ctor", () => hidden.GetField("A")!.GetValue(hidden.GetConstructor(new[] { typeof(int) })!.Invoke(new object[] { 12 })));
        X("struct create", () => hidden.GetField("A")!.GetValue(Activator.CreateInstance(hidden, 13)!));

        // attributes
        P("base attributes", Sorted(b.GetCustomAttributes(false)));
        P("derived attributes", Sorted(d.GetCustomAttributes(true)));
        P("derived own", Sorted(d.GetCustomAttributes(false)));
        P("typed", Sorted(d.GetCustomAttributes(typeof(NoteAttribute), true)));
        P("typed array", (d.GetCustomAttributes(typeof(NoteAttribute), true) is NoteAttribute[]).ToString());
        X("obsolete", () => d.GetCustomAttribute<ObsoleteAttribute>()!.Message + d.GetCustomAttribute<ObsoleteAttribute>()!.IsError);
        X("defined", () => d.IsDefined(typeof(OwnAttribute), true) + " " + b.IsDefined(typeof(OwnAttribute), true) + " " + d.IsDefined(typeof(NoteAttribute), false) + " " + Attribute.IsDefined(d, typeof(NoteAttribute)));
        MethodInfo work = d.GetMethod("Work")!;
        P("work", Sorted(work.GetCustomAttributes(false)));
        P("work inherited", Sorted(work.GetCustomAttributes(true)));
        P("name property", Sorted(d.GetProperty("Name")!.GetCustomAttributes(true)));
        P("name property all", Sorted(Attribute.GetCustomAttributes(d.GetProperty("Name")!)));
        X("many as one", () => b.GetMethod("Work")!.GetCustomAttribute<NoteAttribute>());
        P("extension", Sorted(b.GetMethod("Work")!.GetCustomAttributes<NoteAttribute>()));
        X("none", () => d.GetField("Number")!.GetCustomAttribute<NoteAttribute>());
        P("enum flags", Sorted(typeof(AttributeTargets).GetCustomAttributes(false)));
        P("usage", typeof(OwnAttribute).GetCustomAttribute<AttributeUsageAttribute>()!.ValidOn + " " + typeof(OwnAttribute).GetCustomAttribute<AttributeUsageAttribute>()!.Inherited);

        // types by name
        X("type", () => Type.GetType("M12.CompilerTests.RxDerived") == d);
        X("nested", () => Type.GetType("M12.CompilerTests.RxOuter+Inner") == typeof(RxOuter.Inner));
        X("system", () => Type.GetType("System.Int32") == typeof(int) && Type.GetType("System.String") == typeof(string));
        X("missing", () => Type.GetType("M12.CompilerTests.Nowhere"));
        X("missing throws", () => Type.GetType("M12.CompilerTests.Nowhere", true));
        X("ignore case", () => Type.GetType("m12.compilertests.rxderived", false, true) == d);
        X("definition", () => Type.GetType("M12.CompilerTests.RxBox`1") == typeof(RxBox<>));
        X("closed", () => Type.GetType("M12.CompilerTests.RxBox`1[System.Int32]") == typeof(RxBox<int>));
        X("array", () => Type.GetType("System.Int32[]") == typeof(int[]));

        // generic definitions
        Type box = typeof(RxBox<int>);
        P("definition", (box.GetGenericTypeDefinition() == typeof(RxBox<>)) + " " + typeof(RxBox<>).IsGenericTypeDefinition + " " + box.IsGenericTypeDefinition + " " + typeof(RxBox<>).IsGenericType + " " + box.IsConstructedGenericType);
        X("same definition", () => typeof(RxBox<string>).GetGenericTypeDefinition() == box.GetGenericTypeDefinition());
        X("names", () => typeof(RxBox<>).Name + " " + typeof(RxBox<>).FullName + " " + typeof(RxPair<,>).Name + " " + typeof(RxPair<,>).IsValueType);
        X("make", () => typeof(RxBox<>).MakeGenericType(typeof(int)) == box);
        object made = Activator.CreateInstance(typeof(RxBox<>).MakeGenericType(typeof(string)), "in")!;
        X("made", () => ((RxBox<string>)made).Get());
        X("made type", () => made.GetType().GetGenericArguments()[0].Name);
        X("not generic", () => d.GetGenericTypeDefinition());
        X("make not generic", () => d.MakeGenericType(typeof(int)));
        X("make two", () => typeof(RxBox<>).MakeGenericType(typeof(int), typeof(int)));
        X("make array", () => typeof(int).MakeArrayType() == typeof(int[]));
        X("list", () => new List<int>().GetType().GetGenericTypeDefinition() == typeof(List<>));

        // interfaces and relations
        P("interfaces", Types(d.GetInterfaces()));
        P("base interfaces", Types(b.GetInterfaces()));
        X("interface", () => d.GetInterface("IRxName") == typeof(IRxName));
        X("interface none", () => d.GetInterface("INothing"));
        P("assignable", b.IsAssignableFrom(d) + " " + d.IsAssignableFrom(b) + " " + typeof(IRxName).IsAssignableFrom(d) + " " + typeof(object).IsAssignableFrom(typeof(int)) + " "
            + typeof(object[]).IsAssignableFrom(typeof(string[])) + " " + typeof(long).IsAssignableFrom(typeof(int)) + " " + typeof(IComparable<int>).IsAssignableFrom(d) + " " + d.IsAssignableTo(b));
        P("instance", b.IsInstanceOfType(o) + " " + d.IsInstanceOfType("s") + " " + typeof(IRxBoth).IsInstanceOfType(o) + " " + d.IsInstanceOfType(null));
        P("subclass", d.IsSubclassOf(b) + " " + d.IsSubclassOf(d) + " " + d.IsSubclassOf(typeof(IRxName)) + " " + d.IsSubclassOf(typeof(object)));

        // what kind of type
        P("nested", typeof(RxOuter.Inner).IsNested + " " + typeof(RxOuter.Inner).IsNestedPublic + " " + hidden.IsNestedPrivate + " " + d.IsNested + " " + d.IsPublic + " " + hidden.IsPublic);
        P("declaring", typeof(RxOuter.Inner).DeclaringType!.Name + " " + (d.DeclaringType == null));
        P("member types", d.MemberType + " " + typeof(RxOuter.Inner).MemberType + " " + work.MemberType + " " + note.MemberType + " " + d.GetField("Number")!.MemberType);
        X("base definition", () => work.GetBaseDefinition().DeclaringType!.Name);
        X("reflected", () => d.GetField("Number")!.ReflectedType!.Name + " " + d.GetMethod("GetType")!.DeclaringType!.Name);

        // the library's own types
        object list = new List<string>();
        list.GetType().GetMethod("Add")!.Invoke(list, new object[] { "one" });
        list.GetType().GetMethod("Add")!.Invoke(list, new object[] { "two" });
        P("list", ((List<string>)list).Count + " " + list.GetType().GetProperty("Count")!.GetValue(list) + " " + list.GetType().GetProperty("Item")!.GetValue(list, new object[] { 1 }));
    }
}
