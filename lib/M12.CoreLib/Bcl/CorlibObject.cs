using M12.Abi;

namespace M12.CoreLib.Bcl;

/// <summary>System.Object's member the runtime routines do not have.</summary>
public static unsafe class CorlibObject
{
    /// <summary>The collector's layout of a block, from the object in it (a dword).</summary>
    internal const int GcLayout = GcABI.GC_HDR_LAYOUT - GcABI.GC_HDR_SIZE;

    /// <summary>A copy of the object's block, field by field as they are: its
    /// size and the collector's layout are in the block's header (abi/GcABI.inc).</summary>
    public static object MemberwiseClone(object self)
    {
        if (self is Array array)
            return array.Clone();
        long from = RawObject.AddressOf(self);
        int size = *(int*)(from - GcABI.GC_HDR_SIZE);
        object copy = RawObject.NewRaw(*(long*)from, size, *(uint*)(from + GcLayout));
        long to = RawObject.AddressOf(copy);
        for (int i = ObjectABI.OBJ_HEADER; i < size; i += 4)
            *(int*)(to + i) = *(int*)(from + i);
        return copy;
    }
}
