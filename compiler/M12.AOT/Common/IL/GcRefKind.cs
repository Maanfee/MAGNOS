namespace M12.AOT.IL;

// The kind of heap-managed reference a slot (argument / local / field) holds,
// if any - for the GC root tables (see ResolveTypeSize and docs/EN/GC.md).
public enum GcRefKind { None, Object, Array }

// One field's (offset, size, GcRefKind) within its declaring struct type -
// captured by ComputeLayoutFor. A nested struct field is
// flattened into its own fields at their offsets, so every entry is a
// primitive / pointer / reference <=8 bytes, and a GcRefKind entry is an
// 8-byte reference at a naturally aligned offset: it never shares an
// eightbyte with another field.
public readonly record struct StructFieldInfo(int Offset, int Size, GcRefKind Kind);
