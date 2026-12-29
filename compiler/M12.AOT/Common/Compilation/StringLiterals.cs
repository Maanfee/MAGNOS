using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.CodeGen;
using M12.AOT.IL;
using M12.AOT.Metadata;
using M12.AOT.Output;

namespace M12.AOT.Compilation;

/// <summary>Step 4 and 6: the unit's string literals.</summary>
internal sealed class StringLiterals(CompilationUnit unit, ObjectModel om, UnitMethods methods)
{
    private readonly MetadataReader mdReader = unit.Reader;
    private readonly SortedSet<int> utf8Literals = new();

    public readonly StringPool Pool = new();

    /// <summary>The label of the string object at this offset of the pool.</summary>
    public string StrLabel(int offset) => $"m12_str_{unit.Tag}_{offset:X}";
    /// <summary>... of the UTF-8 bytes of a literal under Sys.StrPtr("...").</summary>
    public string Utf8Label(int offset) => $"m12_u8_{unit.Tag}_{offset:X}";

    /// <summary>Every literal a method of the unit loads, into the pool.</summary>
    public void Collect()
    {
        foreach (var typeHandle in mdReader.TypeDefinitions)
        {
            var type = mdReader.GetTypeDefinition(typeHandle);
            foreach (var methodHandle in type.GetMethods())
            {
                var method = mdReader.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0)
                    continue;

                try
                {
                    var body = unit.PeReader.GetMethodBody(method.RelativeVirtualAddress);
                    var instrs = ILReader.Decode(body.GetILContent().ToArray());

                    foreach (var instr in instrs)
                    {
                        if (instr.Op == M12Op.LdStr)
                        {
                            // No catch here: a literal that does not reach the pool used to
                            // be swallowed and surfaced only at link time as an undefined
                            // m12_str_* reference. Now it stops the compiler, naming it.
                            try
                            {
                                var userStringHandle = (UserStringHandle)MetadataTokens.Handle((int)instr.IntOperand);
                                var userStrings = mdReader.GetUserString(userStringHandle);
                                Pool.AddString(userStrings);
                            }
                            catch (Exception ex) when (ex is not InvalidOperationException)
                            {
                                throw new InvalidOperationException(
                                    $"string pool: ldstr token 0x{instr.IntOperand:X8} at IL_{instr.Offset:X4} in {mdReader.GetString(type.Name)}.{mdReader.GetString(method.Name)}: {ex.Message}", ex);
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is not InvalidOperationException)
                {
                    // A body that does not decode: this method cannot be emitted at all
                    // (step 5 reports it as skipped), so its literals are not needed -
                    // but it is said, not silent.
                    Console.WriteLine($"[STRINGPOOL] {mdReader.GetString(type.Name)}.{mdReader.GetString(method.Name)}: body not decoded ({ex.GetType().Name}: {ex.Message}) - its literals are not pooled");
                }
            }
        }
    }

    // Sys.StrPtr("..."): the address of the literal's UTF-8 bytes, NUL-terminated,
    // made here - a string object holds UTF-16. The pair ldstr + call becomes one
    // ldstr with Aux 1. Any other argument has no such bytes: an error, never the
    // address of an object.
    public void TakeUtf8Literals(List<ILInstruction> code)
    {
        bool IsStrPtr(ILInstruction x) => x.Op == M12Op.Call && methods.Info.TryGetValue((int)x.IntOperand, out var mi) && mi.Label == "m12_sys_str_ptr";
        if (!code.Any(IsStrPtr))
            return;
        var targets = new HashSet<int>();
        foreach (var x in code)
        {
            targets.Add(x.BranchTarget);
            foreach (int t in x.SwitchTargets ?? Array.Empty<int>())
                targets.Add(t);
        }
        for (int i = code.Count - 1; i >= 0; i--)
        {
            if (!IsStrPtr(code[i]))
                continue;
            if (i == 0 || code[i - 1].Op != M12Op.LdStr || targets.Contains(code[i].Offset))
                throw new NotSupportedException($"IL_{code[i].Offset:X4}: Sys.StrPtr takes a string literal; the bytes of any other string come from Utf8 (M12.CoreLib)");
            string s = mdReader.GetUserString((UserStringHandle)MetadataTokens.Handle((int)code[i - 1].IntOperand));
            if (s.Contains('\0'))
                throw new NotSupportedException($"IL_{code[i].Offset:X4}: Sys.StrPtr of a literal with a NUL character");
            utf8Literals.Add(Pool.GetOffset(s));
            code[i - 1].Aux = 1;
            code[i - 1].NextOffset = code[i].NextOffset;
            code.RemoveAt(i);
        }
    }

    /// <summary>Step 6: the literals and the UTF-8 bytes of those under Sys.StrPtr, in one shared file.</summary>
    public void Emit()
    {
        var strings = Pool.GetAllStrings();
        if (strings.Count == 0)
            return;
        string file = unit.Output.Write(OutputKind.StaticData, $"m12_strings_{unit.Tag}", StaticDataGenerator.Strings(om.External("System", "String"), strings.Select(s =>
        {
            int offset = Pool.GetOffset(s);
            return new StaticDataGenerator.Literal(StrLabel(offset), s, utf8Literals.Contains(offset) ? Utf8Label(offset) : null);
        }), unit.Target.LinkerSections));
        Console.WriteLine($"[OK]     {file} ({strings.Count} strings, {utf8Literals.Count} as UTF-8)");
    }
}
