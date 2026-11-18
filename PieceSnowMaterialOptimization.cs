using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using UnityEngine;
using UnityEngine.Rendering;

namespace BlastedSwimmingTarredBugFix;

/// <summary>Skip only an unchanged WearNTear snow write owned by MaterialMan.</summary>
internal static class PieceSnowMaterialOptimization
{
    private static readonly MethodInfo Target = AccessTools.DeclaredMethod(typeof(WearNTear), "UpdateSnowVisual");
    private static readonly MethodInfo SetDefinition = typeof(MaterialMan).GetMethods().Single(m => m.Name == "SetValue" && m.IsGenericMethodDefinition);
    private static readonly MethodInfo SetFloat = SetDefinition.MakeGenericMethod(typeof(float));
    private static readonly MethodInfo Rewrite = AccessTools.DeclaredMethod(typeof(PieceSnowMaterialOptimization), nameof(Transpile));
    private static readonly MethodInfo Wrapper = AccessTools.DeclaredMethod(typeof(PieceSnowMaterialOptimization), nameof(SetSnowValue));
    private static readonly PatchInfo TargetState = PatchManager.ToPatchInfo(Target);
    private static readonly Type Container = typeof(MaterialMan).GetNestedType("PropertyContainer", BindingFlags.NonPublic)!;
    private static readonly Type PropertyBase = typeof(MaterialMan).GetNestedType("ShaderPropertyBase", BindingFlags.NonPublic)!;
    private static readonly Type FloatProperty = typeof(MaterialMan).GetNestedType("ShaderProperty`1", BindingFlags.NonPublic)!.MakeGenericType(typeof(float));
    private static readonly FieldInfo Blocks = AccessTools.DeclaredField(typeof(MaterialMan), "m_blocks");
    private static readonly FieldInfo Properties = AccessTools.DeclaredField(Container, "m_shaderProperties");
    private static readonly FieldInfo Dirty = AccessTools.DeclaredField(Container, "MarkDirty");
    private static readonly FieldInfo Value = AccessTools.DeclaredField(FloatProperty, "_value");
    private static readonly FieldInfo Snow = AccessTools.DeclaredField(typeof(WearNTear), "s_snowLevel");
    private static readonly MethodInfo Queue = AccessTools.DeclaredMethod(typeof(MaterialMan), "QueuePropertyUpdate");
    private static readonly MethodInfo ContainerSet = AccessTools.DeclaredMethod(Container, "SetValue");
    private static readonly MethodBase[] Dependencies =
    {
        Target, SetFloat, SetDefinition, AccessTools.DeclaredMethod(typeof(MaterialMan), "RegisterRenderers"),
        ContainerSet.MakeGenericMethod(typeof(float)), ContainerSet, AccessTools.DeclaredMethod(FloatProperty, "Set"), Queue
    };
    // Relevant normalized bodies, not assembly versions, tokens, MVIDs or whole DLL hashes.
    private static readonly string[] Expected =
    {
        "330D13A504EB4C50DBCD9AC475DE7C56A3BE97F4C321CE0A09988D0A57D383C2",
        "6AE22B5AB907D48715D48EE6F9B264031EBF5C7E33C71AA6D3FD23AD82950995", "",
        "F7A972E0B5BE91CEC2E702E350A8334F1D01CB7EFD26DE423A659940DE3CB83B",
        "88A95353624BCEEC6943E6A66F578BCD8E433CCB91C1897007A71E6C405FD7B5", "",
        "A262B63D39A1403E3511DFE80878BB0866D5FCE0E85CADEE4488E96C7F86B9F4",
        "E645CFE3930CDB9E4B9E9C67A804044C89E19CB9788DC48BD0419EFD920EA107"
    };
    private static PatchInfo[] _states = Array.Empty<PatchInfo>();
    private static Patch? _ownPatch;
    private static Func<MaterialMan, int, int, float, Delegate, bool>? _sameValue;
    private static ConditionalWeakTable<MaterialMan, Delegate> _queueDelegates = new();
    private static readonly ConditionalWeakTable<MaterialMan, Delegate>.CreateValueCallback CreateQueueDelegate =
        manager => Delegate.CreateDelegate(Dirty.FieldType, manager, Queue);
    private static bool _enabled, _installed, _warned, _rewriteApplied;
    private static int _snowId;

    internal static void Install(Harmony harmony)
    {
        if (_installed || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;
        try
        {
            ValidateContract();
            _sameValue = CreateReader();
            _snowId = (int)Snow.GetValue(null);
            _states = Dependencies.Select(PatchManager.ToPatchInfo).ToArray();
            _rewriteApplied = false;
            harmony.Patch(Target, transpiler: new HarmonyMethod(Rewrite) { priority = Priority.Last });
            Require(_rewriteApplied, "Building snow call was not replaced.");
            _ownPatch = _states[0].transpilers.Single(p => p.owner == harmony.Id && p.PatchMethod == Rewrite);
            _enabled = _installed = true;
            _warned = false;
            LiquidStuckFixPlugin.Log.LogInfo("Installed unchanged building snow material write optimization.");
        }
        catch (Exception error)
        {
            Stop();
            try { harmony.Unpatch(Target, Rewrite); }
            catch (Exception cleanup) { LiquidStuckFixPlugin.Log.LogError("Could not roll back building snow optimization: " + cleanup.Message); }
            LiquidStuckFixPlugin.Log.LogWarning("Skipped building snow material optimization: " + error.Message);
        }
    }

    // The plugin removes this module's dedicated Harmony patches after Stop.
    internal static void Stop()
    {
        _enabled = _installed = _warned = _rewriteApplied = false;
        _sameValue = null;
        _states = Array.Empty<PatchInfo>();
        _ownPatch = null;
        _queueDelegates = new ConditionalWeakTable<MaterialMan, Delegate>();
    }

    internal static void SetSnowValue(MaterialMan manager, GameObject go, int nameId, float value, bool updateRenderers)
    {
        if (_enabled && !updateRenderers && nameId == _snowId && !float.IsNaN(value) && manager && go)
        {
            try
            {
                if (ContractUnpatched() && _sameValue!(manager, go.GetInstanceID(), nameId, value,
                        _queueDelegates.GetValue(manager, CreateQueueDelegate))) return;
            }
            catch (Exception error)
            {
                _enabled = false;
                LiquidStuckFixPlugin.Log.LogWarning("Building snow lookup disabled; using original writes: " + error.Message);
            }
        }
        // Includes null, missing, changed/type-mismatched values, refresh, foreign
        // hooks and unknown dirty subscribers. Original errors/side effects remain.
        manager!.SetValue(go, nameId, value, updateRenderers);
    }

    private static bool ContractUnpatched()
    {
        // HarmonyX keeps these live records while replacing their arrays. No
        // registry search, reflection or GetInvocationList allocation per write.
        for (int i = 0; i < _states.Length; i++)
        {
            PatchInfo info = _states[i];
            bool foreign = info.prefixes.Length != 0 || info.postfixes.Length != 0 || info.finalizers.Length != 0 || info.ilmanipulators.Length != 0;
            foreach (Patch patch in info.transpilers)
                if (i != 0 || !ReferenceEquals(patch, _ownPatch)) foreign = true;
            if (!foreign) continue;
            if (!_warned)
            {
                _warned = true;
                LiquidStuckFixPlugin.Log.LogInfo("Building snow material writes use the original path while related Harmony hooks are present.");
            }
            return false;
        }
        return true;
    }

    internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> codes = instructions.ToList();
        if (HasForeignBodyWriter() || Expected.Length == 0 || Fingerprint(Target, codes) != Expected[0] || codes.Count(c => c.Calls(SetFloat)) != 1)
        {
            // A later foreign transpiler may rebuild this method. Do not prevent
            // that registration or modify an unrecognized body.
            foreach (CodeInstruction code in codes) yield return code;
            yield break;
        }
        _rewriteApplied = true;
        foreach (CodeInstruction source in codes)
        {
            var code = new CodeInstruction(source);
            if (code.Calls(SetFloat)) { code.opcode = OpCodes.Call; code.operand = Wrapper; }
            yield return code;
        }
    }

    private static bool HasForeignBodyWriter()
    {
        // Let both earlier and later foreign matchers see the original SetValue
        // call. The runtime guard alone cannot preserve a later IL matcher's input.
        if (TargetState.ilmanipulators.Length != 0) return true;
        foreach (Patch patch in TargetState.transpilers)
            if (patch.PatchMethod != Rewrite) return true;
        return false;
    }

    internal static void ValidateContract()
    {
        Require(Container.IsNestedPrivate && PropertyBase.IsNestedPrivate && FloatProperty.IsNestedPrivate &&
            Blocks.IsPrivate && !Blocks.IsStatic && Blocks.FieldType == typeof(Dictionary<,>).MakeGenericType(typeof(int), Container) &&
            Properties.IsPrivate && !Properties.IsStatic && Properties.FieldType == typeof(Dictionary<,>).MakeGenericType(typeof(int), PropertyBase) &&
            Value.IsPrivate && !Value.IsStatic && Value.FieldType == typeof(float) &&
            Dirty.FieldType == typeof(Action<>).MakeGenericType(Container) && !Dirty.IsStatic &&
            Snow.IsStatic && Snow.IsInitOnly && Snow.FieldType == typeof(int) && Queue.IsPrivate &&
            Queue.GetParameters().Single().ParameterType == Container, "MaterialMan private state contract changed.");
        Require(Expected.Length == Dependencies.Length, "Incomplete building snow method contract.");
        for (int i = 0; i < Dependencies.Length; i++)
        {
            // Closed float methods above/below have the same definition bodies;
            // the open definitions are retained only for Harmony hook detection.
            if (Dependencies[i].ContainsGenericParameters) continue;
            Require(Fingerprint(Dependencies[i], PatchProcessor.GetOriginalInstructions(Dependencies[i])) == Expected[i],
                "Building snow dependency changed: " + Dependencies[i]);
        }
    }

    private static string Fingerprint(MethodBase method, IEnumerable<CodeInstruction> codes) =>
        TtlInstanceLookupContract.Fingerprint(method, codes);

    private static Func<MaterialMan, int, int, float, Delegate, bool> CreateReader()
    {
        // Original nested types stay private. One verified, skip-visibility accessor
        // reads live dictionaries and the exact float field; no retained snow state.
        var method = new DynamicMethod("Blasted_CurrentSnowValue", typeof(bool),
            new[] { typeof(MaterialMan), typeof(int), typeof(int), typeof(float), typeof(Delegate) }, typeof(PieceSnowMaterialOptimization), true);
        ILGenerator il = method.GetILGenerator();
        LocalBuilder container = il.DeclareLocal(Container), property = il.DeclareLocal(PropertyBase), typed = il.DeclareLocal(FloatProperty);
        Label miss = il.DefineLabel();
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, Blocks); il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Ldloca, container);
        il.Emit(OpCodes.Callvirt, Blocks.FieldType.GetMethod("TryGetValue")!); il.Emit(OpCodes.Brfalse, miss);
        il.Emit(OpCodes.Ldloc, container); il.Emit(OpCodes.Brfalse, miss);
        il.Emit(OpCodes.Ldloc, container); il.Emit(OpCodes.Ldfld, Properties); il.Emit(OpCodes.Ldarg_2); il.Emit(OpCodes.Ldloca, property);
        il.Emit(OpCodes.Callvirt, Properties.FieldType.GetMethod("TryGetValue")!); il.Emit(OpCodes.Brfalse, miss);
        il.Emit(OpCodes.Ldloc, property); il.Emit(OpCodes.Isinst, FloatProperty); il.Emit(OpCodes.Stloc, typed);
        il.Emit(OpCodes.Ldloc, typed); il.Emit(OpCodes.Brfalse, miss);
        il.Emit(OpCodes.Ldloc, typed); il.Emit(OpCodes.Ldfld, Value); il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Call, AccessTools.DeclaredMethod(typeof(PieceSnowMaterialOptimization), nameof(SameBits))); il.Emit(OpCodes.Brfalse, miss);
        // Equality checks the entire invocation list, including duplicate callbacks.
        il.Emit(OpCodes.Ldarg_S, (byte)4); il.Emit(OpCodes.Ldloc, container); il.Emit(OpCodes.Ldfld, Dirty);
        il.Emit(OpCodes.Callvirt, typeof(Delegate).GetMethod(nameof(Equals), new[] { typeof(object) })!); il.Emit(OpCodes.Ret);
        il.MarkLabel(miss); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Ret);
        return (Func<MaterialMan, int, int, float, Delegate, bool>)method.CreateDelegate(typeof(Func<MaterialMan, int, int, float, Delegate, bool>));
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct FloatBits { [FieldOffset(0)] public float Float; [FieldOffset(0)] public int Bits; }
    private static bool SameBits(float left, float right) => !float.IsNaN(left) && !float.IsNaN(right) &&
        new FloatBits { Float = left }.Bits == new FloatBits { Float = right }.Bits;
    private static void Require(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
}
