using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.Compilation;
using M12.AOT.IL;
using static M12.AOT.Compilation.MethodBodyReader;
using static M12.AOT.Metadata.SignatureTypes;

namespace M12.AOT.Metadata;

/// <summary>What the collector is told of heap blocks and of stack frames.</summary>
internal sealed class GcLayouts(CompilationUnit unit, UnitTypes types, ObjectModel om, TypeLayouts layouts)
{
    private readonly MetadataReader mdReader = unit.Reader;

    // Heap layouts for the collector (docs/EN/GC.md §12): which 8-byte words of
    // a block may hold a reference. A C# program's newobj / newarr / box
    // store the block's layout in its header (X64CodeGenerator.EmitGcLayout)
    // and m12_gc_scan_object reads only those words - an int[] or a string
    // is not scanned at all. A word is listed unless its type certainly
    // holds no reference: string, class, object, array, pointer, byref,
    // native int and anything unknown are listed. The kernel too
    // (GC.md §13) - set M12_GC_CONSERVATIVE_KERNEL=1 to build it
    // without layouts (every word scanned).
    public readonly bool PreciseHeap = unit.Runtime.GcLayouts;
    /// <summary>Every layout named so far, by label.</summary>
    public readonly SortedDictionary<string, (int Stride, int[] Offsets)> Layouts = new(StringComparer.Ordinal);

    // The precise stack (docs/EN/GC.md §14-15 - the kernel and every C#
    // program): a compiled method's
    // frame map says which of its argument words and which words of its
    // declared locals may hold a reference - the heap layouts' rule
    // (SigRefOffsets). m12_gc_scan_stack reads the rest of the stack
    // conservatively. M12_GC_CONSERVATIVE_STACK=1 builds without (the
    // negative control of `test kgc`).
    public readonly bool PreciseStack = Environment.GetEnvironmentVariable("M12_GC_CONSERVATIVE_STACK") != "1";

    // the words of one value of a field / element signature type at baseOff
    private void SigRefOffsets(BlobReader b, int baseOff, int size, List<int> acc)
    {
        byte code = b.ReadByte();
        while (code == 0x1F || code == 0x20 || code == 0x45)   // modreq / modopt (+ a type) / pinned
        {
            if (code != 0x45)
                b.ReadTypeHandle();
            code = b.ReadByte();
        }
        if ((code >= 0x02 && code <= 0x0D) || code == 0x1B)    // bool, char, integers, floats, function pointer
            return;
        if (code == 0x11)
        {
            var vth = b.ReadTypeHandle();
            if (vth.Kind == HandleKind.TypeDefinition)
            {
                var vdef = (TypeDefinitionHandle)vth;
                if (EnumTypes.Underlying.ContainsKey(vdef))
                    return;
                if (types.IsStruct.TryGetValue(vdef, out var vs) && vs)
                {
                    StructRefOffsets(vdef, baseOff, acc);
                    return;
                }
            }
        }
        for (int o = 0; o + 8 <= size; o += 8)
            acc.Add(baseOff + o);
    }

    private void StructRefOffsets(TypeDefinitionHandle th, int baseOff, List<int> acc)
    {
        foreach (var fh in mdReader.GetTypeDefinition(th).GetFields())
        {
            var fd = mdReader.GetFieldDefinition(fh);
            if ((fd.Attributes & FieldAttributes.Static) != 0)
                continue;
            var sb0 = mdReader.GetBlobReader(fd.Signature);
            sb0.ReadSignatureHeader();
            var sizeBlob = sb0;
            int fsize = ResolveTypeSize(ref sizeBlob, types.StructSizes, out _, out _, out _, out _, out _);
            SigRefOffsets(sb0, baseOff + layouts.FieldOffset[MetadataTokens.GetToken(fh)], fsize, acc);
        }
    }

    // per argument (`this` first): whether its word may hold a reference
    public bool[] FrameArgRefs(MethodDefinition md, bool isInstance)
    {
        var b = mdReader.GetBlobReader(md.Signature);
        var hdr = b.ReadSignatureHeader();
        if (hdr.IsGeneric)
            b.ReadCompressedInteger();
        int pc = b.ReadCompressedInteger();
        ResolveTypeSize(ref b, types.StructSizes, out _, out _, out _, out _, out _);    // the return type
        int argBase = isInstance ? 1 : 0;
        var r = new bool[argBase + pc];
        if (isInstance)
            r[0] = true;                     // an object, or a struct method's managed pointer
        for (int i = 0; i < pc; i++)
        {
            var pb = b;
            int size = ResolveTypeSize(ref b, types.StructSizes, out _, out _, out _, out _, out _);
            var acc = new List<int>();
            SigRefOffsets(pb, 0, Math.Max(size, 8), acc);
            r[argBase + i] = !StackSlot.Fits(size) || acc.Count > 0;    // a struct > 8 bytes: the address of its copy
        }
        return r;
    }

    // per declared local: the offsets of its words that may hold a reference
    // (null: every word - its slot is not the size this type resolves to)
    public List<int>?[] FrameLocalRefs(MethodBodyBlock body, int[] slotSizes)
    {
        int count = GetLocalVarCount(mdReader, body);
        var r = new List<int>?[count];
        if (count == 0)
            return r;
        var b = mdReader.GetBlobReader(mdReader.GetStandaloneSignature(body.LocalSignature).Signature);
        b.ReadSignatureHeader();
        b.ReadCompressedInteger();
        for (int i = 0; i < count; i++)
        {
            var lb = b;
            int size = ResolveTypeSize(ref b, types.StructSizes, out _, out _, out _, out _, out _);
            var acc = new List<int>();
            SigRefOffsets(lb, 0, Math.Max(size, 8), acc);
            r[i] = i < slotSizes.Length && slotSizes[i] == StackSlot.Bytes(size) ? acc : null;
        }
        return r;
    }

    public string LayoutLabel(int stride, List<int> offsets)
    {
        var offs = offsets.Distinct().OrderBy(o => o).ToArray();
        if (offs.Length == 0)
            stride = 0;
        string label = offs.Length == 0 ? "m12_gcl_none"
            : (stride == 0 ? "m12_gcl_o" : $"m12_gcl_a{stride}") + "_" + string.Join("_", offs);
        if (label.Length > 120)
        {
            ulong h = 14695981039346656037UL;
            foreach (char c in label)
                h = (h ^ c) * 1099511628211UL;
            label = $"m12_gcl_h{h:x16}";
        }
        Layouts[label] = (stride, offs);
        return label;
    }

    // a class instance: its own and inherited fields, plus the corlib base's
    // words past the header (an exception's message, a delegate's target)
    public string? LayoutOfClass(TypeDefinitionHandle th)
    {
        if (!PreciseHeap)
            return null;
        var acc = new List<int>();
        var cur = th;
        for (int guard = 0; guard < 64; guard++)
        {
            StructRefOffsets(cur, 0, acc);
            if (types.BaseOf.TryGetValue(cur, out var bh) && bh.HasValue)
            {
                cur = bh.Value;
                continue;
            }
            for (int o = 8; o < om.ExternalBaseSize(cur); o += 8)
                acc.Add(o);
            return LayoutLabel(0, acc);
        }
        return null;
    }

    // an array's elements (newarr's element type token)
    public string? LayoutOfArray(int elemToken)
    {
        if (!PreciseHeap)
            return null;
        var h = MetadataTokens.EntityHandle(elemToken);
        int stride = ResolveArrayElemSize(mdReader, elemToken, types.StructSizes);
        var acc = new List<int>();
        if (h.Kind == HandleKind.TypeDefinition)
        {
            var th = (TypeDefinitionHandle)h;
            if (EnumTypes.Underlying.ContainsKey(th))
                return LayoutLabel(0, acc);
            if (types.IsStruct.TryGetValue(th, out var st) && st)
            {
                StructRefOffsets(th, 0, acc);
                return LayoutLabel(stride, acc);
            }
        }
        else if (h.Kind == HandleKind.TypeReference)
        {
            string name = mdReader.GetString(mdReader.GetTypeReference((TypeReferenceHandle)h).Name);
            if (name is "Boolean" or "SByte" or "Byte" or "Char" or "Int16" or "UInt16" or "Int32" or "UInt32"
                or "Int64" or "UInt64" or "Single" or "Double")
                return LayoutLabel(0, acc);
        }
        for (int o = 0; o + 8 <= stride; o += 8)
            acc.Add(o);
        return LayoutLabel(stride, acc);
    }

    // a boxed value (box's type token): its descriptor, then the value at +8
    public string? LayoutOfBox(int typeToken)
    {
        if (!PreciseHeap)
            return null;
        var h = MetadataTokens.EntityHandle(typeToken);
        var acc = new List<int>();
        if (h.Kind == HandleKind.TypeDefinition)
        {
            var th = (TypeDefinitionHandle)h;
            if (EnumTypes.Underlying.ContainsKey(th))
                return LayoutLabel(0, acc);
            if (types.IsStruct.TryGetValue(th, out var st) && st)
            {
                StructRefOffsets(th, 8, acc);
                return LayoutLabel(0, acc);
            }
            return null;
        }
        if (h.Kind == HandleKind.TypeReference
            && mdReader.GetString(mdReader.GetTypeReference((TypeReferenceHandle)h).Name) is "Boolean" or "SByte" or "Byte"
                or "Char" or "Int16" or "UInt16" or "Int32" or "UInt32" or "Int64" or "UInt64" or "Single" or "Double")
            return LayoutLabel(0, acc);
        return null;
    }
}
