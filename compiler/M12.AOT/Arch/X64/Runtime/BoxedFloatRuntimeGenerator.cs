using M12.AOT.Runtime;

namespace M12.AOT.X64;

/// <summary>The slots of a boxed double / float: `this` is the box, the M12.CoreLib method behind
/// the slot takes a ref to the value, the payload at +8. A file of its own: it names C# methods,
/// which only a program that boxes such a value should link.</summary>
public sealed class BoxedFloatRuntimeGenerator : IRuntimeGenerator
{
    public string Name => "boxfloat";

    public void Generate(RuntimeGenerationContext context, RuntimeText text)
    {
        foreach (var (key, label) in context.BoxMethods.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            string type = key.Substring(0, key.IndexOf('/'));
            string op = key.Substring(key.IndexOf('/') + 1) switch { "ToString" => "tostring", "Equals" => "equals", _ => "hash" };
            string t = $"m12_rt_box_{op}_{(type == "Double" ? "r8" : "r4")}";
            text.Add($"""
                global {t}
                {t}:
                    add rcx, 8                   ; the box -> its payload (a ref to the value)
                    jmp {label}
                """);
        }
    }
}
