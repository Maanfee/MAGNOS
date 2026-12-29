namespace M12.AOT.Intrinsics.Providers;

// The intrinsics of the compiler's own runtime, the same for every target:
// routines this compiler generates itself - the object model's m12_rt_*
// (Arch/X64/Runtime) behind M12.CoreLib's corlib classes, and the
// collector library's m12_gc_* (lib/M12.GC/X64/gc_core.asm).
// Moved here unchanged from the entry point's intrinsics table.
public static class CoreRuntimeIntrinsics
{
    public static void Register(IntrinsicRegistry r)
    {
        // a new string of a length, its characters to be written by
        // M12.CoreLib/CorlibString.cs (StringRuntimeGenerator's
        // runtime; kernel and user units)
        r.Add("CorlibString", "Allocate", "m12_rt_str_new", 1, false);
        r.Add("CorlibString", "SlotString", "m12_rt_slot_load", 1, false);
        r.Add("CorlibString", "SlotObject", "m12_rt_slot_load", 1, false);
        // System.Math's cores (M12.CoreLib/CorlibMath.cs): StringRuntimeGenerator's m12_rt_f_*
        r.Add("CorlibMath", "SqrtCore", "m12_rt_f_sqrt", 1, false);
        r.Add("CorlibMath", "LnCore", "m12_rt_f_ln", 1, false);
        r.Add("CorlibMath", "Log10Core", "m12_rt_f_log10", 1, false);
        r.Add("CorlibMath", "ExpCore", "m12_rt_f_exp", 1, false);
        r.Add("CorlibMath", "PowCore", "m12_rt_f_pow", 2, false);
        // multicast delegates (M12.CoreLib/CorlibDelegate.cs): DelegateRuntimeGenerator's m12_rt_dlg_*
        r.Add("CorlibDelegate", "DlgTarget", "m12_rt_dlg_target", 1, false);
        r.Add("CorlibDelegate", "DlgList", "m12_rt_dlg_target", 1, false);
        r.Add("CorlibDelegate", "DlgFunction", "m12_rt_dlg_function", 1, false);
        r.Add("CorlibDelegate", "DlgType", "m12_rt_slot_load", 1, false);
        r.Add("CorlibDelegate", "DlgMulticast", "m12_rt_dlg_multi_new", 2, false);
        // reflection (M12.CoreLib/Reflection/CorlibReflection.cs, 2.7): identity
        // casts between a reference and its address, raw objects, isinst by descriptor
        r.Add("ReflectionRuntime", "TypeAddr", "m12_rt_type_from_handle", 1, false);
        r.Add("ReflectionRuntime", "AsType", "m12_rt_type_from_handle", 1, false);
        r.Add("ReflectionRuntime", "ObjAddr", "m12_rt_type_from_handle", 1, false);
        r.Add("ReflectionRuntime", "AsObject", "m12_rt_type_from_handle", 1, false);
        r.Add("ReflectionRuntime", "AsString", "m12_rt_type_from_handle", 1, false);
        r.Add("ReflectionRuntime", "NewRaw", "m12_rt_new_raw", 3, false);
        r.Add("ReflectionRuntime", "IsInst", "m12_rt_isinst", 2, false);
        r.Add("ReflectionRuntime", "Index", "m12_rt_refl_index", 1, false);
        // M12.CoreLib.Bcl.RawObject: the same words for the base class
        // library, which must not bring the reflection tables in
        r.Add("RawObject", "AddressOf", "m12_rt_type_from_handle", 1, false);
        r.Add("RawObject", "DescriptorOf", "m12_rt_type_from_handle", 1, false);
        r.Add("RawObject", "TypeAt", "m12_rt_type_from_handle", 1, false);
        r.Add("RawObject", "ObjectAt", "m12_rt_type_from_handle", 1, false);
        r.Add("RawObject", "IdentityHash", "m12_rt_obj_hash", 1, false);
        r.Add("RawObject", "ArrayAt", "m12_rt_type_from_handle", 1, false);
        r.Add("RawObject", "ArrayTypes", "m12_rt_arrtypes", 1, false);
        r.Add("RawObject", "NewRaw", "m12_rt_new_raw", 3, false);
        r.Add("RawObject", "IsInstance", "m12_rt_isinst", 2, false);
        // M12.Runtime.Gc (the kernel's and the programs') — Mark & Sweep GC control, see
        // lib/M12.GC (Gc.cs, X64/gc_core.asm, gc_roots.asm).
        r.Add("Gc", "Init", "m12_gc_init", 0, true);
        r.Add("Gc", "RegisterStaticRoots", "m12_gc_register_static_roots", 0, true);
        r.Add("Gc", "RegisterRoot", "m12_gc_register_root", 1, false);
        r.Add("Gc", "UnregisterRoot", "m12_gc_unregister_root", 1, true);
        r.Add("Gc", "Collect", "m12_gc_collect", 0, true);
        r.Add("Gc", "StackInfo", "m12_gc_stack_info", 1, false);
        r.Add("Gc", "Verify", "m12_gc_verify", 0, false);
        r.Add("Gc", "LargestFree", "m12_gc_largest_free", 0, false);
        r.Add("Gc", "FreeBytes", "m12_gc_free_bytes", 0, false);
        // Incremental GC sweep: the two primitives the periodic path
        // (Scheduler.OnTimerTick) uses instead of the blocking Gc.Collect() above -
        // see m12_gc_sweep_start/_step's doc comments in
        // gc_core.asm for why sweeping is split like this.
        r.Add("Gc", "StartCycle", "m12_gc_start_cycle", 0, true);
        r.Add("Gc", "SweepStep", "m12_gc_sweep_step", 0, false);
        // Debug/observability only - see m12_gc_root_count's doc comment in
        // gc_core.asm.
        r.Add("Gc", "RootCount", "m12_gc_root_count", 0, false);
        r.Add("Gc", "HeapUsed", "m12_gc_heap_used", 0, false);
    }
}
