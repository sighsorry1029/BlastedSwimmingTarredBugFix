using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using HarmonyLib;
using Unity.Collections;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BlastedSwimmingTarredBugFix
{
    internal static class RuntimePatchCompatibility
    {
        internal static bool MyPitsDontLeakLoaded { get; private set; }
        internal static bool ScenicLoaded { get; private set; }

        internal static void Initialize()
        {
            MyPitsDontLeakLoaded = Chainloader.PluginInfos.ContainsKey(LiquidStuckFixPlugin.MyPitsDontLeakGuid);
            ScenicLoaded = Chainloader.PluginInfos.ContainsKey(LiquidStuckFixPlugin.ScenicGuid);

            if (MyPitsDontLeakLoaded)
            {
                LiquidStuckFixPlugin.Log.LogInfo(
                    "MyPitsDontLeak detected; skipping the integrated LiquidVolume lifetime patches.");
            }

            if (ScenicLoaded)
            {
                LiquidStuckFixPlugin.Log.LogWarning(
                    "Scenic detected; skipping the integrated scene cleanup patch. " +
                    "Remove Scenic to use the hardened built-in implementation.");
            }
        }
    }

    internal static class LiquidVolumeLifetime
    {
        private static readonly Type[] NativeArrayConstructorParameters =
        {
            typeof(int),
            typeof(Allocator),
            typeof(NativeArrayOptions)
        };

        internal static Allocator SelectAllocator()
        {
            return LiquidStuckFixPlugin.Enabled.Value ? Allocator.Persistent : Allocator.TempJob;
        }

        internal static void DisposeRaycastHits(ref NativeArray<RaycastHit> array)
        {
            if (!LiquidStuckFixPlugin.Enabled.Value || array.IsCreated)
            {
                array.Dispose();
            }
        }

        internal static void DisposeRaycastCommands(ref NativeArray<RaycastCommand> array)
        {
            if (!LiquidStuckFixPlugin.Enabled.Value || array.IsCreated)
            {
                array.Dispose();
            }
        }

        internal static IEnumerable<CodeInstruction> ReplaceAllocators(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> codes = new List<CodeInstruction>(instructions);
            ConstructorInfo? hitConstructor = AccessTools.Constructor(
                typeof(NativeArray<RaycastHit>), NativeArrayConstructorParameters);
            ConstructorInfo? commandConstructor = AccessTools.Constructor(
                typeof(NativeArray<RaycastCommand>), NativeArrayConstructorParameters);
            MethodInfo? allocatorSelector = AccessTools.Method(typeof(LiquidVolumeLifetime), nameof(SelectAllocator));

            if (hitConstructor == null || commandConstructor == null || allocatorSelector == null)
            {
                LiquidStuckFixPlugin.Log.LogWarning(
                    "LiquidVolume allocator patch was not applied because required methods were not found.");
                return codes;
            }

            List<int> hitAllocatorIndices = FindAllocatorIndices(codes, hitConstructor);
            List<int> commandAllocatorIndices = FindAllocatorIndices(codes, commandConstructor);

            if (hitAllocatorIndices.Count != 1 || commandAllocatorIndices.Count != 1)
            {
                LiquidStuckFixPlugin.Log.LogWarning(
                    "LiquidVolume allocator patch expected one allocation site for each NativeArray type but found " +
                    $"{hitAllocatorIndices.Count} RaycastHit and {commandAllocatorIndices.Count} RaycastCommand sites; " +
                    "leaving vanilla allocation unchanged.");
                return codes;
            }

            codes[hitAllocatorIndices[0]].opcode = OpCodes.Call;
            codes[hitAllocatorIndices[0]].operand = allocatorSelector;
            codes[commandAllocatorIndices[0]].opcode = OpCodes.Call;
            codes[commandAllocatorIndices[0]].operand = allocatorSelector;

            return codes;
        }

        internal static IEnumerable<CodeInstruction> ReplaceDisposals(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> codes = new List<CodeInstruction>(instructions);
            MethodInfo? hitDispose = AccessTools.Method(
                typeof(NativeArray<RaycastHit>), nameof(NativeArray<RaycastHit>.Dispose), Type.EmptyTypes);
            MethodInfo? commandDispose = AccessTools.Method(
                typeof(NativeArray<RaycastCommand>), nameof(NativeArray<RaycastCommand>.Dispose), Type.EmptyTypes);
            MethodInfo? safeHitDispose = AccessTools.Method(typeof(LiquidVolumeLifetime), nameof(DisposeRaycastHits));
            MethodInfo? safeCommandDispose = AccessTools.Method(
                typeof(LiquidVolumeLifetime), nameof(DisposeRaycastCommands));

            if (hitDispose == null || commandDispose == null || safeHitDispose == null || safeCommandDispose == null)
            {
                LiquidStuckFixPlugin.Log.LogWarning(
                    "LiquidVolume disposal patch was not applied because required methods were not found.");
                return codes;
            }

            List<int> hitIndices = FindCallIndices(codes, hitDispose);
            List<int> commandIndices = FindCallIndices(codes, commandDispose);
            if (hitIndices.Count != 1 || commandIndices.Count != 1)
            {
                LiquidStuckFixPlugin.Log.LogWarning(
                    "LiquidVolume disposal patch expected both NativeArray disposal calls; " +
                    "leaving vanilla disposal unchanged.");
                return codes;
            }

            codes[hitIndices[0]].opcode = OpCodes.Call;
            codes[hitIndices[0]].operand = safeHitDispose;
            codes[commandIndices[0]].opcode = OpCodes.Call;
            codes[commandIndices[0]].operand = safeCommandDispose;
            return codes;
        }

        private static List<int> FindAllocatorIndices(
            List<CodeInstruction> codes,
            ConstructorInfo constructor)
        {
            List<int> allocatorIndices = new List<int>();
            for (int i = 2; i < codes.Count; ++i)
            {
                if (codes[i].opcode != OpCodes.Newobj || !codes[i].OperandIs(constructor))
                {
                    continue;
                }

                int allocatorIndex = i - 2;
                if (codes[allocatorIndex].LoadsConstant(Allocator.TempJob))
                {
                    allocatorIndices.Add(allocatorIndex);
                }
            }

            return allocatorIndices;
        }

        private static List<int> FindCallIndices(List<CodeInstruction> codes, MethodInfo method)
        {
            List<int> indices = new List<int>();
            for (int i = 0; i < codes.Count; ++i)
            {
                if (codes[i].Calls(method))
                {
                    indices.Add(i);
                }
            }

            return indices;
        }
    }

    [HarmonyPatch(typeof(LiquidVolume), "Awake")]
    internal static class LiquidVolumeAwakeLifetimePatch
    {
        private static bool Prepare()
        {
            return !RuntimePatchCompatibility.MyPitsDontLeakLoaded;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            return LiquidVolumeLifetime.ReplaceAllocators(instructions);
        }
    }

    [HarmonyPatch(typeof(LiquidVolume), "OnDestroy")]
    internal static class LiquidVolumeOnDestroyLifetimePatch
    {
        private static bool Prepare()
        {
            return !RuntimePatchCompatibility.MyPitsDontLeakLoaded;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            return LiquidVolumeLifetime.ReplaceDisposals(instructions);
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "RemoveObjects", typeof(List<ZDO>), typeof(List<ZDO>))]
    internal static class ZNetSceneRemoveObjectsPatch
    {
        private static readonly List<ZDO> RemovalBuffer = new List<ZDO>();

        private static bool Prepare()
        {
            if (RuntimePatchCompatibility.ScenicLoaded)
            {
                return false;
            }

            if (AccessTools.Field(typeof(ZNetScene), "m_instances") != null)
            {
                return true;
            }

            LiquidStuckFixPlugin.Log.LogWarning(
                "Integrated scene cleanup was not applied because ZNetScene.m_instances was not found.");
            return false;
        }

        private static bool Prefix(
            List<ZDO> currentNearObjects,
            List<ZDO> currentDistantObjects,
            Dictionary<ZDO, ZNetView> ___m_instances)
        {
            if (!LiquidStuckFixPlugin.Enabled.Value)
            {
                return true;
            }

            bool cleanupStarted = false;
            try
            {
                byte earmark = (byte)(Time.frameCount & 0xFF);
                MarkCurrentObjects(currentNearObjects, earmark);
                MarkCurrentObjects(currentDistantObjects, earmark);

                RemovalBuffer.Clear();
                foreach (KeyValuePair<ZDO, ZNetView> pair in ___m_instances)
                {
                    ZDO zdo = pair.Key;
                    if (zdo == null)
                    {
                        continue;
                    }

                    ZNetView? netView = pair.Value;
                    if (netView == null || !netView || zdo.TempRemoveEarmark != earmark)
                    {
                        RemovalBuffer.Add(zdo);
                    }
                }

                ZDOMan? zdoMan = ZDOMan.instance;
                foreach (ZDO zdo in RemovalBuffer)
                {
                    ___m_instances.TryGetValue(zdo, out ZNetView? netView);
                    cleanupStarted = true;
                    if (netView != null && netView)
                    {
                        ZDO? attachedZdo = netView.GetZDO();
                        if (attachedZdo == null)
                        {
                            Object.Destroy(netView.gameObject);
                        }
                        else if (ReferenceEquals(attachedZdo, zdo))
                        {
                            netView.ResetZDO();
                            Object.Destroy(netView.gameObject);
                        }
                        else if (LiquidStuckFixPlugin.DebugLogging.Value)
                        {
                            LiquidStuckFixPlugin.Log.LogWarning(
                                $"Removed mismatched ZNetScene entry without destroying its active view: " +
                                $"{zdo.m_uid} -> {attachedZdo.m_uid}");
                        }
                    }

                    if (zdoMan != null && !zdo.Persistent && zdo.IsOwner())
                    {
                        zdoMan.DestroyZDO(zdo);
                    }

                    zdo.Created = false;
                    ___m_instances.Remove(zdo);
                }

                return false;
            }
            catch (Exception ex)
            {
                string recovery = cleanupStarted
                    ? "stopping this cleanup pass; remaining entries will be retried"
                    : "falling back to vanilla";
                LiquidStuckFixPlugin.Log.LogWarning(
                    $"Integrated ZNetScene.RemoveObjects cleanup failed; {recovery}: {ex.Message}");
                return !cleanupStarted;
            }
            finally
            {
                RemovalBuffer.Clear();
            }
        }

        private static void MarkCurrentObjects(List<ZDO> objects, byte earmark)
        {
            for (int i = 0; i < objects.Count; ++i)
            {
                ZDO zdo = objects[i];
                if (zdo != null)
                {
                    zdo.TempRemoveEarmark = earmark;
                }
            }
        }
    }
}
