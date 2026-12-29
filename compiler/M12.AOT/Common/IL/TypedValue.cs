namespace M12.AOT.IL;

/// <summary>
/// Typed IR, Stage 1 (see docs/EN/CompilerArchitecture.md's Typed IR roadmap):
/// promoted out of Verifier.cs, where this exact enum previously lived as a
/// private `VKind` used only for that pass's own typed-stack simulation, with
/// the computed result thrown away except for one smuggled-out bool (what
/// used to be ILInstruction.Wide). Now public so the same computation can be persisted
/// on the instruction itself instead - see ILInstruction.ResultType.
///
/// Real `TypeKind` split (see docs/EN/CompilerArchitecture.md):
/// renamed from `ValueKind`, and the single `Value` member (which used to
/// collapse int/uint/long/ulong/native-int/native-uint/pointer into one kind
/// distinguished only by a bare `Wide` bool) is split into 7 real scalar
/// members. `TypeKindExtensions.IsScalar` names what `Value` used to mean -
/// use it anywhere code used to check `Kind == Value`, not an exhaustive
/// enumeration of the 7 members by hand.
///
/// Object/Array/AnyZero/Null/Struct are unchanged - see Verifier.cs's own
/// class doc comment for why they're this coarse.
/// </summary>
public enum TypeKind { I32, U32, I64, U64, NativeInt, NativeUInt, Pointer, Object, Array, AnyZero, Null, F32, F64, Struct }
// Struct (aggregate struct-by-value support): a struct value >8 bytes,
// represented on the simulated IL stack as its ADDRESS (never its raw
// bytes - see TypedValue's own StructToken field and X64CodeGenerator's
// LdLoc/LdFld/LdSFld codegen). A struct <=8 bytes stays on the pre-existing
// plain scalar path unchanged - this kind exists only for the >8-byte case.
// F32/F64: float / double - the value's IEEE bits in one 8-byte
// stack slot; SSE2 codegen in Arch/X64/CodeGen/X64Float.cs (docs/EN/CompilerFeatures.md �9).

/// <summary>Predicates over TypeKind, centralizing what used to be a bare
/// `Kind == ValueKind.Value` check scattered (and, in a couple of places,
/// duplicated rather than shared) across Verifier.cs before the TypeKind
/// split - see docs/EN/CompilerArchitecture.md's writeup of that migration for
/// why centralizing this mattered (two call sites had drifted out of sync
/// with the third, centralized one).</summary>
public static class TypeKindExtensions
{
    /// <summary>Every "ordinary value" kind - exactly what `ValueKind.Value`
    /// used to mean before the split. Object/Array/AnyZero/Null/Struct/F32/F64
    /// are never scalar.</summary>
    public static bool IsScalar(this TypeKind k) => k is
        TypeKind.I32 or TypeKind.U32 or TypeKind.I64 or TypeKind.U64 or
        TypeKind.NativeInt or TypeKind.NativeUInt or TypeKind.Pointer;
}

/// <summary>
/// One value's kind + width - promoted from Verifier.cs's private `Slot`
/// (same two original fields, same static factory members).
///
/// Real `TypeKind` split: `Wide` is no longer its own stored
/// field - it's computed from `Kind` (`I64`/`U64` only), so it can never
/// disagree with the kind that produced it. This reproduces exactly the set
/// of ECMA element-type bytes that ever set the old `isWide=true`
/// (`SignatureTypes.ResolveTypeSize`: only I8/U8) - `NativeInt`/`NativeUInt`/
/// `Pointer` stay non-wide (32-bit arithmetic) even though their storage is
/// 8 bytes, matching this compiler's existing, already-documented design
/// choice for those three.
///
/// Separation of concerns: `Wide` is a *Verifier* stack-width
/// convenience only. The backend lowers from semantic type:
///   IR node Type = I64  →  machine rax/rbx
///   IR node Type = I32  →  machine eax/ebx
/// X64CodeGenerator uses Uses64BitArith/Acc/Scratch (Kind-based), never
/// scatters `.Wide` decisions. Semantic type stays pure; machine form is a
/// pure lowering step.
///
/// Real node-based IR, Phase A (see docs/EN/CompilerArchitecture.md): gained
/// `ByteSize`/`Signed` on top of the original two fields - real per-field
/// data (1/2/4/8 bytes, sign-extend or zero-extend on a narrow load) that
/// X64CodeGenerator's field/static resolvers always had but Verifier used to
/// discard down to just Kind+Wide (see SignatureTypes.GetFieldRefKind, which
/// used to throw away ResolveTypeSize's own return value and `isSigned`
/// out-param via `out _` - the exact same "already computed, just discarded"
/// shape Stage 1 found for Wide, one level over). Defaulted (`ByteSize = 4,
/// Signed = false`) so every pre-existing static member below stays
/// correct without individually needing updates - only I64/U64 need their
/// ByteSize corrected to 8 explicitly. Signed is meaningful ONLY for narrow
/// field/static loads (movsx vs movzx) - arithmetic/comparison signedness
/// stays opcode-encoded (Div/DivUn etc., see M12Op.cs), untouched by this;
/// a `false` default elsewhere is inert, never read.
/// </summary>
public readonly record struct TypedValue(TypeKind Kind, int ByteSize = 4, bool Signed = false, int StructToken = 0)
{
    /// <summary>64-bit arithmetic width: I64/U64 and
    /// NativeInt/NativeUInt/Pointer too (8-byte storage, 64-bit arithmetic:
    /// `(byte*)someLong` keeps all 64 bits - it used to be cut to 32).
    /// CodeGen reads it through Uses64BitArith only.</summary>
    public bool Wide => Kind is TypeKind.I64 or TypeKind.U64 or TypeKind.NativeInt or TypeKind.NativeUInt or TypeKind.Pointer;

    public static readonly TypedValue I32 = new(TypeKind.I32);
    public static readonly TypedValue U32 = new(TypeKind.U32);
    public static readonly TypedValue I64 = new(TypeKind.I64, ByteSize: 8);
    public static readonly TypedValue U64 = new(TypeKind.U64, ByteSize: 8);
    public static readonly TypedValue NativeInt = new(TypeKind.NativeInt, ByteSize: 8);
    public static readonly TypedValue NativeUInt = new(TypeKind.NativeUInt, ByteSize: 8);
    public static readonly TypedValue Pointer = new(TypeKind.Pointer, ByteSize: 8);
    public static readonly TypedValue AnyZero = new(TypeKind.AnyZero);
    public static readonly TypedValue Obj = new(TypeKind.Object);
    public static readonly TypedValue Arr = new(TypeKind.Array);
    public static readonly TypedValue Null = new(TypeKind.Null);
    public static readonly TypedValue F32 = new(TypeKind.F32, ByteSize: 4);
    public static readonly TypedValue F64 = new(TypeKind.F64, ByteSize: 8);

    // float / double locals, arguments and returns reach the Verifier through
    // the struct-token channel (MethodBodyReader.GetLocalSizes / GetParamRefKinds /
    // the return-struct resolver): these two sentinels, never a real token.
    public const int F32Token = -32;
    public const int F64Token = -64;
    public static bool IsFloat(TypeKind k) => k is TypeKind.F32 or TypeKind.F64;
    // A reference whose exact kind (object vs array) the IL does not say -
    // the result of ldind.ref / ldelem.ref / isinst ... on an unknown
    // element type. Shares Null's lattice point on purpose: compatible with
    // any reference (Object, Array) and refined at a join, never with a
    // plain value.
    public static readonly TypedValue AnyRef = new(TypeKind.Null);

    // Aggregate struct-by-value support: a struct value >8 bytes, always
    // represented as its address (see TypeKind.Struct's own doc comment).
    // `token` identifies WHICH struct type (two different struct types must
    // never be considered interchangeable even though both are TypeKind.
    // Struct - see Verifier.cs's Compatible, which checks this token
    // explicitly, unlike Object/Array which don't need a sub-kind check).
    public static TypedValue FromStruct(int token, int size) => new(TypeKind.Struct, size, false, token);

    // Real node-based IR, Phase A: the one place a field/static's REAL
    // byte-size+signedness (not just the coarse Wide bit) becomes a
    // TypedValue - see Verifier.cs's LdFld/StFld/LdSFld/StSFld cases, the
    // only opcodes with this information available (see this file's class
    // doc comment - the compiler's local/arg classification has no equivalent
    // finer data to give, so nothing else ever calls this).
    //
    // Real TypeKind split: `numericKind` is taken as-is from
    // ResolveTypeSize's own new out-param, NOT re-derived from `size == 8` -
    // the same real, caught-before-shipping bug Phase A already found once
    // (see below) would resurface if this were re-derived instead of
    // threaded through: ResolveTypeSize deliberately reports NativeInt/
    // NativeUInt/Pointer/String-as-NativeInt with 8-byte storage but
    // non-wide arithmetic (this compiler keeps their ARITHMETIC width at 32
    // bits by design, even though their storage is 8 bytes - see that
    // function's own doc comment). Deriving Wide from size alone would
    // silently widen any arithmetic performed on a value loaded from such a
    // field - exactly the bug Phase A's own byte-identical .asm diff caught
    // once already (a static field of one of these types loading as `mov
    // rax` instead of the correct `mov eax`).
    //
    // Object/Array must NOT collapse to the shared `Obj`/`Arr` singletons
    // above - those default ByteSize to 4 for the general (non-field) case,
    // where nothing ever reads it. A field's real STORAGE is 8 bytes for a
    // reference too (ResolveTypeSize's Class/Array/Object cases all return
    // size=8, same as long/string/pointer - see LdFld's own long-standing
    // comment: "a 4-byte-only read here used to silently truncate every
    // long/double/reference field to its low 4 bytes").
    public static TypedValue FromField(GcRefKind kind, TypeKind numericKind, int size, bool signed) => new(
        kind switch { GcRefKind.Object => TypeKind.Object, GcRefKind.Array => TypeKind.Array, _ => numericKind },
        size, signed);

    // Aggregate struct-by-value support: same as FromField above, but for a
    // field/local/param whose declared type might be a struct - `structToken`
    // is 0 for anything that isn't (in which case this is identical to
    // FromField). A struct <=8 bytes still routes through the plain scalar
    // path above (unchanged, already-working behavior) - only >8 bytes
    // becomes TypeKind.Struct.
    public static TypedValue FromFieldOrStruct(GcRefKind kind, TypeKind numericKind, int size, bool signed, int structToken) =>
        structToken != 0 && !StackSlot.Fits(size) ? FromStruct(structToken, size)
            // a struct <=8 bytes stays a scalar but keeps its StructToken
            // (ldfld on the VALUE reads the field out of its stack slot)
            : FromField(kind, numericKind, size, signed) with { StructToken = structToken };
}

/// <summary>
/// What a type token (ldobj/stobj/box/unbox/isinst/castclass/sizeof/... operand)
/// means to the stack machine: the TypedValue a value of that type has on the
/// evaluation stack, its storage size in bytes, and its category.
/// </summary>
public readonly record struct TypeTokenInfo(TypedValue Value, int Size, bool IsValueType, bool IsArray);
