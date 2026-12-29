using M12.AOT.Runtime;
using M12.Abi;

namespace M12.AOT.X64;

public sealed class X64RuntimeStubs : IRuntimeStubs
{
    public string[] UnboxThunk(string label, string target) => new[] { $"{label}:", $"    add rcx, {ObjectABI.OBJ_HEADER}", $"    jmp {target}" };

    public string StaticConstructor(string label, string cctor, RuntimeProfile runtime) => CctorRuntimeGenerator.CctorFile(label, cctor, runtime);

    public string ModuleInitializer(string? cctor) => CctorRuntimeGenerator.ModuleInitFile(cctor);
}
