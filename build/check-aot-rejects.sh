#!/bin/bash
# check-aot-rejects.sh: what the compiler does not support must stop it with a
# message that names it - never a program that does something else (C# roadmap
# 4.2, 4.4; docs/Ecma335.md). Small units, each compiled by csc and M12AOT.
# Also the analyzer M12001 (compiler/M12.Analyzers): csc with it refuses a
# foreach that narrows its element (docs/CompilerFeatures.md "Analyzers").
# From the repo root (Git Bash), after a build (bin/M12AOT.dll). ~5 s.
set -u
AOT="$(cygpath -w "$PWD/bin/M12AOT.dll")"
[ -f bin/M12AOT.dll ] || { echo "bin/M12AOT.dll is missing: build compiler/M12.AOT first"; exit 2; }
AN=compiler/M12.Analyzers/bin/Debug/netstandard2.0/M12.Analyzers.dll
[ -f "$AN" ] || dotnet build compiler/M12.Analyzers/M12.Analyzers.csproj -nologo -v q > /dev/null || { echo "the analyzer did not build"; exit 2; }
SDK="$(dotnet --list-sdks | tail -1 | sed 's/\([^ ]*\) \[\(.*\)\]/\2\\\1/')"
REF="$(cygpath -u "$SDK")/../../packs/Microsoft.NETCore.App.Ref"
REF="$(ls -d "$REF"/11.*/ref/net11.0 | tail -1)"
CSC="$SDK\\Roslyn\\bincore\\csc.dll"
D="$(mktemp -d)"; trap 'rm -rf "$D"' EXIT
for r in System.Runtime System.Collections System.Console System.Runtime.InteropServices; do echo "-r:\"$(cygpath -w "$REF/$r.dll")\""; done > "$D/refs.rsp"

csc() { dotnet "$CSC" -nologo -noconfig -nostdlib -unsafe -langversion:latest -deterministic -nowarn:CS0465,CS1691,CS0169,CS0649 "$@" "@$(cygpath -w "$D/refs.rsp")"; }

# one CASE MESSAGE < source: the unit must be refused with the message ("" = must compile);
# TARGET="--target magnos-efi" before it: for the EFI loader's target;
# GCDATA=1 / 0: the output has / has not the unit's GC data
one() {
  local n="$1" want="$2" d="$D/$1" rc; shift 2
  mkdir -p "$d/out"; cat > "$d/u.cs"
  if ! csc -t:library "-out:$(cygpath -w "$d/$n.dll")" "$@" "$(cygpath -w "$d/u.cs")" > "$d/csc.txt" 2>&1; then echo "FAIL $n: the C# compiler refused it: $(head -1 "$d/csc.txt")"; return; fi
  [ -f "$d/after.sh" ] && . "$d/after.sh"
  dotnet "$AOT" ${TARGET:-} "$(cygpath -w "$d/$n.dll")" -o "$(cygpath -w "$d/out")" > "$d/aot.txt" 2>&1; rc=$?
  if [ $rc != 0 ] && [ -n "$(ls -A "$d/out")" ]; then echo "FAIL $n: refused, but $(ls -A "$d/out" | wc -l) files are in the output"
  elif [ $rc = 0 ] && [ -n "${GCDATA:-}" ] && [ "$(ls "$d/out" | grep -c '^m12_gc_\(roots\|layouts\)_')" != $((GCDATA * 2)) ]; then echo "FAIL $n: GC data files: $(ls "$d/out" | grep '^m12_gc_' | tr '\n' ' ')"
  elif [ -z "$want" ]; then
    [ $rc = 0 ] && echo "ok   $n compiles" || echo "FAIL $n: refused: $(grep -am1 'SKIPPED\|rror\|xception' "$d/aot.txt")"
  elif [ $rc != 0 ] && grep -aqF -- "$want" "$d/aot.txt"; then echo "ok   $n: $(grep -aF -m1 -- "$want" "$d/aot.txt" | cut -c1-170)"
  else echo "FAIL $n: exit $rc, no \"$want\": $(grep -am1 'SKIPPED\|rror\|xception\|Result' "$d/aot.txt" | cut -c1-200)"; fi
}

# The output directory (Output/NasmOutput.cs): one unit compiled again and again into a
# directory that also holds a hand-written file and another unit's directory.
outdir() {
  local d="$D/outdir" k; mkdir -p "$d/out/other"; echo "; mine" > "$d/out/hand.asm"; echo "; mine" > "$d/out/other/m12_P_B.asm"
  echo 'public static class P { static int A() { return 1; } static int B() { return 2; } public static int Main() { return A() + B(); } }' > "$d/ab.cs"
  echo 'public static class P { static int A() { return 1; } public static int Main() { return A(); } }' > "$d/a.cs"
  echo 'public class R { ~R() { } } public static class P { static int A() { return 1; } public static int Main() { return A(); } }' > "$d/bad.cs"
  for k in ab a bad; do mkdir -p "$d/$k"; csc -t:library "-out:$(cygpath -w "$d/$k/U.dll")" "$(cygpath -w "$d/$k.cs")" > /dev/null & done; wait
  into() { dotnet "$AOT" "$(cygpath -w "$d/$1/U.dll")" -o "$(cygpath -w "$d/out")" > "$d/$1.txt" 2>&1; }
  others() { [ "$(cat "$d/out/hand.asm" "$d/out/other/m12_P_B.asm" 2>/dev/null | grep -c mine)" = 2 ]; }
  say() { if [ "$2" = 0 ]; then echo "ok   $1"; else echo "FAIL $1: $(ls "$d/out" | tr '\n' ' ' | cut -c1-200)"; fi; }
  into ab; [ $? = 0 ] && [ -f "$d/out/m12_P_A.asm" ] && [ -f "$d/out/m12_P_B.asm" ] && others; say "OutDir: every file of the unit" $?
  into a; [ $? = 0 ] && [ -f "$d/out/m12_P_A.asm" ] && [ ! -e "$d/out/m12_P_B.asm" ] && others; say "OutDir: the file of a method that is gone goes too, others stay" $?
  into bad; [ $? != 0 ] && [ "$(ls -A "$d/out" | tr '\n' ' ')" = "hand.asm other " ] && others; say "OutDir: a unit that fails leaves none of its files, others stay" $?
  dotnet "$AOT" "$(cygpath -w "$d/a/U.dll")" -o "$(cygpath -w "$d/out")" "$(cygpath -w "$d/ab/U.dll")" -o "$(cygpath -w "$d/out/")" > "$d/two.txt" 2>&1
  [ $? != 0 ] && grep -q "Two units have the same output" "$d/two.txt"; say "OutDir: two units into one directory are refused" $?
}

# an CASE ID WITH < source: csc alone, with the analyzer (WITH=1) or without; ID "" = must compile
an() {
  local n="$1" want="$2" d="$D/an_$1" a=""; mkdir -p "$d"; cat > "$d/u.cs"
  [ "$3" = 1 ] && a="-analyzer:$(cygpath -w "$PWD/$AN")"
  if csc -t:library "-out:$(cygpath -w "$d/u.dll")" $a "$(cygpath -w "$d/u.cs")" > "$d/csc.txt" 2>&1; then
    [ -z "$want" ] && echo "ok   $n compiles" || echo "FAIL $n: compiled, no $want"
  elif [ -n "$want" ] && grep -aq "error $want" "$d/csc.txt"; then echo "ok   $n: $(grep -a -m1 "error $want" "$d/csc.txt" | sed 's/.*error //' | cut -c1-150)"
  else echo "FAIL $n: $(grep -a -m1 error "$d/csc.txt" | cut -c1-200)"; fi
}
CORE="-r:$(cygpath -w "$PWD/bin/M12.Compiler.Core.dll")"
NARROW='using System.Collections.Generic; public static class P { public static int F(List<nint> l) { int s = 0; foreach (int x in l) s += x; return s; } }'

{
  an NarrowList M12001 1 <<< "$NARROW" &
  an NarrowArray M12001 1 <<'C' &
public static class P { public static int F(long[] a) { int s = 0; foreach (int x in a) s += x; return s; } }
C
  an WideLoops "" 1 <<'C' &
using System.Collections.Generic;
public static class P { public static long F(List<nint> l, int[] a, object[] o) { long s = 0; foreach (nint x in l) s += (int)x; foreach (long y in a) s += y; foreach (var z in l) s += z; foreach (string t in o) s += t.Length; return s; } }
C
  an NoAnalyzer "" 0 <<< "$NARROW" &
  wait
  one Plain "" <<'C' &
public static class P { public static int Main() { return 3; } }
C
  one Finalizer "a finalizer (~Res) is not supported" <<'C' &
public class Res { ~Res() { } } public static class P { public static int Main() { new Res(); return 0; } }
C
  one Inline "[InlineArray] struct is not supported" <<'C' &
[System.Runtime.CompilerServices.InlineArray(4)] public struct Four { int a; } public static class P { public static int Main() { Four f = default; return f.GetHashCode(); } }
C
  # extern methods (docs/CompilerArchitecture.md 1.3): never an empty method
  M="using M12.Compiler.Core; using static M12.Compiler.Core.TargetArchitecture; public static unsafe class P {"; E="public static extern"
  one Machine "" "$CORE" <<< "$M [Intrinsic(X64, \"pause\")] $E void Wait(); [Intrinsic(X64, \"add32\")] $E int Add(long a, int v); [Native(X64, \"m12_far\")] $E int Far(long a); public static int Main() { Wait(); return Add(8, 1) + Far(2); } }" &
  one ExternBare "an extern method needs [Intrinsic] or [Native] for X64" <<< "public static class P { public static extern void F(); public static int Main() { F(); return 0; } }" &
  one ExternBody "are for an extern method: this one has a body" "$CORE" <<< "$M [Intrinsic(X64, \"hlt\")] public static void F() { } public static int Main() { F(); return 0; } }" &
  one ExternName "X64 has no intrinsic \"hltt\"" "$CORE" <<< "$M [Intrinsic(X64, \"hltt\")] $E void F(); public static int Main() { F(); return 0; } }" &
  one ExternSig "\"rdmsr\" is System.Int64(System.Int32), the method is System.Int32(System.Int32)" "$CORE" <<< "$M [Intrinsic(X64, \"rdmsr\")] $E int F(int m); public static int Main() { return F(1); } }" &
  one ExternTwice "more than one [Intrinsic] / [Native] for X64" "$CORE" <<< "$M [Intrinsic(X64, \"hlt\"), Native(X64, \"f\")] $E void F(); public static int Main() { F(); return 0; } }" &
  one ExternLabel "is not a label" "$CORE" <<< "$M [Native(X64, \"f: hlt\")] $E void F(); public static int Main() { F(); return 0; } }" &
  one ExternThis "an extern method must be static" "$CORE" <<< "$M public class C { [Native(X64, \"f\")] public extern void F(); } public static int Main() { new C().F(); return 0; } }" &
  one ExternAddr "has no address: it can only be called" "$CORE" <<< "$M [Intrinsic(X64, \"hlt\")] $E void F(); public static int Main() { delegate*<void> f = &F; f(); return 0; } }" &
  # the same through the generics pass, which writes the unit's image again
  one MachineGeneric "" "$CORE" <<< "$M class G<T> { public T V; } [Intrinsic(X64, \"nop\")] $E void F(); public static int Main() { F(); return new G<int>().V; } }" &
  one ExternGeneric "X64 has no intrinsic \"no\"" "$CORE" <<< "$M class G<T> { public T V; } [Intrinsic(X64, \"no\")] $E void F(); public static int Main() { F(); return new G<int>().V; } }" &
  # the kernel has no exception frames: a try block there is refused, in a program it is not
  T='public class D : System.IDisposable { public void Dispose() { } } public static class P { public static int F(int a) { using (new D()) return 6 / a; } public static int Main() { try { return F(2); } catch { return 1; } } }'
  K='[assembly: M12.Compiler.Core.UnitRuntime(M12.Compiler.Core.RuntimeKind.Kernel)]'; L="${K/Kernel/Loader}"
  one TryKernel "P.F: a try block" "$CORE" <<< "$K $T" &
  one TryProgram "" <<< "$T" &
  # what else a unit's runtime does not have (compiler/M12.AOT/Common/Runtime, docs/RuntimeArchitecture.md)
  one StaticKernel "a [ThreadStatic] field: the kernel runtime" "$CORE" <<< "$K public static class P { [System.ThreadStatic] static int t; public static int Main() { return t; } }" &
  one InitKernel "a module initializer: the kernel runtime" "$CORE" <<< "$K public static class P { static int n; [System.Runtime.CompilerServices.ModuleInitializer] public static void I() { n = 3; } public static int Main() { return n; } }" &
  N='public static class P { public static int F(int n) { return new int[n].Length; } public static int Main() { return F(2); } }'
  TARGET="--target magnos-efi" one NewLoader "P.F: an object, an array or a boxed value on the heap: the loader runtime" "$CORE" <<< "$L $N" &
  TARGET="--target magnos-efi" one PlainLoader "" "$CORE" <<< "$L public static class P { public static int Main() { return 3; } }" &
  TARGET="--target magnos-efi" one KindLoader "target 'magnos-efi' takes units of the kind Loader; this one is Program" <<< "$N" &
  one NoRoutine "the runtime routine m12_rt_nothing does not exist in the program runtime" "$CORE" <<< "$M [Native(X64, \"m12_rt_nothing\")] $E void F(); public static int Main() { F(); return 0; } }" &
  # ... and what it does not have further down: the routine itself is generated, what it calls is not there
  TARGET="--target magnos-efi" one TextLoader "P.F: the runtime routine m12_rt_i4_tostring -> m12_rt_fmt_signed -> m12_rt_fmt_dec -> m12_rt_str_new -> " "$CORE" \
    <<< "$L public static class P { public static int F(int n) { return n.ToString() == null ? 1 : 0; } public static int Main() { return F(2); } }" &
  # another routine of the same generator that needs no heap
  TARGET="--target magnos-efi" one HashLoader "" "$CORE" <<< "$L public static class P { public static int F(long n) { return n.GetHashCode(); } public static int Main() { return F(2); } }" &
  one TextKernel "" "$CORE" <<< "$K public static class P { public static int F(int n) { return n.ToString() == null ? 1 : 0; } public static int Main() { return F(2); } }" &
  # who allocates without newobj / newarr: the unit's GC data must come with it (m12_gcl_none, the static roots)
  G='public static class P { static object o;'
  GCDATA=1 one GcText "" "$CORE" <<< "$K $G public static int F(int n) { return n.ToString() == null ? 1 : 0; } public static int Main() { return F(2); } }" &
  GCDATA=1 one GcBox "" "$CORE" <<< "$K $G public static void F(int n) { o = n; } public static int Main() { F(2); return o == null ? 1 : 0; } }" &
  GCDATA=1 one GcDelegate "" "$CORE" <<< "$K $G [M12.Compiler.Core.Native(M12.Compiler.Core.TargetArchitecture.X64, \"m12_rt_dlg_multi_new\")] static extern object N(int n); public static int Main() { return N(2) == null ? 1 : 0; } }" &
  GCDATA=0 one GcNone "" "$CORE" <<< "$K $G public static int Main() { return o == null ? 1 : 0; } }" &
  # a routine only a type's table names: the slot of an interface the type has another instantiation of
  H='public class A : System.IComparable<int> { public int CompareTo(int o) { return 1; } } public class B : System.IComparable<string> { int System.IComparable<string>.CompareTo(string o) { return 2; } } public static class P {'
  TARGET="--target magnos-efi" one SlotLoader "m12_vtable_A -> m12_rt_slot_missing -> m12_rt_throw_notsup -> " "$CORE" <<< "$L $H static object F() { return typeof(A); } public static int Main() { return F() == null ? 1 : 0; } }" &
  TARGET="--target magnos-efi" one SlotUnused "" "$CORE" <<< "$L $H public static int Main() { return 0; } }" &
  one SlotKernel "" "$CORE" <<< "$K $H static object F() { return typeof(A); } public static int Main() { return F() == null ? 1 : 0; } }" &
  # the platform's own calling convention: only a target that has one, integers and pointers only
  EFIT="--target magnos-efi"; J='public static unsafe class P {'; UC='[System.Runtime.InteropServices.UnmanagedCallersOnly(EntryPoint = "entry")]'
  TARGET="$EFIT" one UnmanagedOk "" "$CORE" <<< "$L $J static ulong F(void* f) { ((delegate* unmanaged<int, void>)f)(1); return ((delegate* unmanaged<byte*, long, int, ulong, long, long, ulong>)f)(null, 2, 3, 4, 5, 6); } $UC public static ulong Go(ulong a) { return F((void*)a); } public static int Main() { return 0; } }" &
  one UnmanagedMagnos "P.Main: a call through a \`delegate* unmanaged\`: the target 'magnos' has no calling convention for unmanaged code" <<< "$J public static int Main() { return (int)((delegate* unmanaged<long>)null)(); } }" &
  one EntryMagnos "P.Go: [UnmanagedCallersOnly]: the target 'magnos' has no calling convention for unmanaged code" <<< "$J $UC public static long Go() { return 1; } public static int Main() { return 0; } }" &
  TARGET="$EFIT" one UnmanagedCdecl "a function pointer with the calling convention CDecl" "$CORE" <<< "$L $J public static int Main() { return (int)((delegate* unmanaged[Cdecl]<long>)null)(); } }" &
  TARGET="$EFIT" one UnmanagedFloat "a struct, a float or a double as argument or result" "$CORE" <<< "$L $J public static int Main() { return (int)((delegate* unmanaged<double, long>)null)(1.0); } }" &
  TARGET="$EFIT" one UnmanagedStruct "a struct, a float or a double as argument or result" "$CORE" <<< "$L public struct T { public long A, B, C; } $J public static int Main() { T t = default; return (int)((delegate* unmanaged<T, long>)null)(t); } }" &
  TARGET="$EFIT" one UnmanagedNarrow "a result narrower than 64 bits" "$CORE" <<< "$L $J public static int Main() { return ((delegate* unmanaged<int>)null)(); } }" &
  TARGET="$EFIT" one EntryFloat "[UnmanagedCallersOnly]: a struct, a float or a double" "$CORE" <<< "$L $J $UC public static long Go(float f) { return 1; } public static int Main() { return 0; } }" &
  TARGET="$EFIT" one EntryFive "[UnmanagedCallersOnly]: 5 arguments, at most 4" "$CORE" <<< "$L $J $UC public static long Go(int a, int b, int c, int d, int e) { return 1; } public static int Main() { return 0; } }" &
  TARGET="$EFIT" one EntryNoName "[UnmanagedCallersOnly] needs EntryPoint" "$CORE" <<< "$L $J [System.Runtime.InteropServices.UnmanagedCallersOnly] public static long Go() { return 1; } public static int Main() { return 0; } }" &
  TARGET="$EFIT" one EntryNarrow "[UnmanagedCallersOnly]: an argument narrower than 64 bits" "$CORE" <<< "$L $J $UC public static long Go(long a, int b) { return b; } public static int Main() { return 0; } }" &
  # a generic elsewhere in the unit: the attribute must come through the rewritten image
  TARGET="$EFIT" one EntryGeneric "[UnmanagedCallersOnly]: 5 arguments, at most 4" "$CORE" <<< "$L struct G<T> { public T V; } $J $UC public static long Go(int a, int b, int c, int d, int e) { return new G<int>().V; } public static int Main() { return 0; } }" &
  # the loader has no exceptions: what could throw is refused
  TARGET="$EFIT" one ThrowLoader "an exception, or an operation that can throw one" "$CORE" <<< "$L $J static int F(int* p) { if (p == null) throw null; return *p; } public static int Main() { return F(null); } }" &
  TARGET="$EFIT" one DivideLoader "an exception, or an operation that can throw one" "$CORE" <<< "$L $J static int F(int a, int b) { return a / b; } public static int Main() { return F(6, 2); } }" &
  TARGET="$EFIT" one CheckedLoader "an exception, or an operation that can throw one" "$CORE" <<< "$L $J static int F(long a) { return checked((int)a); } public static int Main() { return F(6); } }" &
  outdir &
  one Overlap "a field over an object reference" <<'C' &
using System.Runtime.InteropServices;
[StructLayout(LayoutKind.Explicit)] public struct U { [FieldOffset(0)] public object O; [FieldOffset(0)] public long L; }
public static class P { public static int Main() { U u = default; u.L = 1; return (int)u.L; } }
C
  wait
  one Arglist "Unsupported opcode" <<'C' &
public static class P { static int F(__arglist) { var a = __arglist; return 1; } public static int Main() { return F(__arglist(1, 2)); } }
C
  one TypedRef "Unsupported opcode" <<'C' &
public static class P { public static int Main() { int i = 1; System.TypedReference r = __makeref(i); return __refvalue(r, int); } }
C
  one Rank5 "which Magnos does not implement" <<'C' &
public static class P { public static int Main() { var a = new int[1, 1, 1, 1, 1]; return a[0, 0, 0, 0, 0]; } }
C
  wait
  # libraries (4.2): the unit is compiled against version 2, beside it lies what `after.sh` puts there
  mkdir -p "$D/v1" "$D/v2" "$D/other" "$D/NoLib" "$D/OldLib" "$D/WrongLib"
  echo '[assembly: System.Reflection.AssemblyVersion("1.0.0.0")] public static class L { public static int Three() { return 3; } }' > "$D/v1/L.cs"
  sed 's/1\.0\.0\.0/2.0.0.0/' "$D/v1/L.cs" > "$D/v2/L.cs"; cp "$D/v2/L.cs" "$D/other/L.cs"
  csc -t:library "-out:$(cygpath -w "$D/v1/L.dll")" "$(cygpath -w "$D/v1/L.cs")" & csc -t:library "-out:$(cygpath -w "$D/v2/L.dll")" "$(cygpath -w "$D/v2/L.cs")" &
  csc -t:library "-out:$(cygpath -w "$D/other/X.dll")" "$(cygpath -w "$D/other/L.cs")" & wait
  : > "$D/NoLib/after.sh"; echo 'cp "$D/v1/L.dll" "$d/L.dll"' > "$D/OldLib/after.sh"; echo 'cp "$D/other/X.dll" "$d/L.dll"' > "$D/WrongLib/after.sh"
  mkdir -p "$D/WithLib"; echo 'cp "$D/v2/L.dll" "$d/L.dll"' > "$D/WithLib/after.sh"
  R="-r:$(cygpath -w "$D/v2/L.dll")"; U='public static class P { public static int Main() { return L.Three(); } }'
  one WithLib "" "$R" <<< "$U" &
  one NoLib "which is neither given with -r nor beside the unit" "$R" <<< "$U" &
  one OldLib "but the file is 1.0.0.0" "$R" <<< "$U" &
  one WrongLib "holds the assembly X, not L" "$R" <<< "$U" &
  wait
  # compiler/M12.AOT/Common names no CPU: it asks CpuBackends (Arch/CpuBackends.cs)
  x="$(grep -rnE '\bX64|X64Abi|AOT\.X64' compiler/M12.AOT/Common --include=*.cs | grep -vE '^[^:]+:[0-9]+: *(//|\*)' | grep -vE '//.*X64')"
  if [ -d compiler/M12.AOT/Common ] && [ -z "$x" ]; then echo "ok   Common names no CPU"; else echo "FAIL Common names a CPU: $(head -1 <<< "$x")"; fi
} | tee "$D/all.txt"
if grep -q '^FAIL' "$D/all.txt" || [ "$(grep -c '^ok' "$D/all.txt")" != 64 ]; then echo "check-aot-rejects: FAILED"; exit 1; fi
echo "check-aot-rejects: ok (64 checks)"
