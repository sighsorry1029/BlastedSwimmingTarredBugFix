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
    internal static class LiquidVolumeLifetimeInstaller
    {
        private static bool _installed;

        internal static void TryInstall(Harmony harmony)
        {
            if (_installed)
            {
                return;
            }

            if (Chainloader.PluginInfos.ContainsKey(LiquidStuckFixPlugin.MyPitsDontLeakGuid))
            {
                LiquidStuckFixPlugin.Log.LogInfo(
                    "MyPitsDontLeak detected; skipping the integrated LiquidVolume lifetime patches.");
                return;
            }

            MethodInfo? awake = AccessTools.DeclaredMethod(typeof(LiquidVolume), "Awake", Type.EmptyTypes);
            MethodInfo? onDestroy = AccessTools.DeclaredMethod(typeof(LiquidVolume), "OnDestroy", Type.EmptyTypes);
            MethodInfo? awakeTranspiler = AccessTools.DeclaredMethod(
                typeof(LiquidVolumeLifetime), nameof(LiquidVolumeLifetime.ReplaceAllocators));
            MethodInfo? onDestroyTranspiler = AccessTools.DeclaredMethod(
                typeof(LiquidVolumeLifetime), nameof(LiquidVolumeLifetime.ReplaceDisposals));

            if (awake == null || onDestroy == null || awakeTranspiler == null || onDestroyTranspiler == null)
            {
                LiquidStuckFixPlugin.Log.LogWarning(
                    "LiquidVolume lifetime compatibility skipped: one or more required methods were not found.");
                return;
            }

            try
            {
                harmony.Patch(
                    awake,
                    transpiler: new HarmonyMethod(awakeTranspiler));
                harmony.Patch(
                    onDestroy,
                    transpiler: new HarmonyMethod(onDestroyTranspiler));

                _installed = true;
                LiquidStuckFixPlugin.Log.LogInfo("Installed LiquidVolume lifetime compatibility.");
            }
            catch (Exception ex)
            {
                bool rollbackComplete = LiquidStuckFixPlugin.TryUnpatch(
                    harmony,
                    "LiquidVolume lifetime compatibility");

                if (rollbackComplete)
                {
                    LiquidStuckFixPlugin.Log.LogWarning(
                        $"LiquidVolume lifetime compatibility was rolled back after an installation failure: {ex.Message}");
                }
                else
                {
                    LiquidStuckFixPlugin.Log.LogError(
                        $"LiquidVolume lifetime compatibility installation failed and rollback was incomplete: {ex}");
                }

                _installed = !rollbackComplete;
            }
        }

        internal static void ResetInstallationState()
        {
            _installed = false;
        }
    }

    internal static class SceneCleanupInstaller
    {
        private static bool _installed;

        internal static void TryInstall(Harmony harmony)
        {
            if (_installed)
            {
                return;
            }

            if (Chainloader.PluginInfos.ContainsKey(LiquidStuckFixPlugin.ScenicGuid))
            {
                LiquidStuckFixPlugin.Log.LogWarning(
                    "Scenic detected; skipping the integrated scene cleanup patch. " +
                    "Remove Scenic to use the hardened built-in implementation.");
                return;
            }

            MethodInfo? removeObjects = AccessTools.DeclaredMethod(
                typeof(ZNetScene),
                "RemoveObjects",
                new[] { typeof(List<ZDO>), typeof(List<ZDO>) });
            FieldInfo? instances = AccessTools.Field(typeof(ZNetScene), "m_instances");
            MethodInfo? prefix = AccessTools.DeclaredMethod(
                typeof(ZNetSceneRemoveObjectsPatch), nameof(ZNetSceneRemoveObjectsPatch.Prefix));

            if (removeObjects == null || instances == null || prefix == null)
            {
                LiquidStuckFixPlugin.Log.LogWarning(
                    "Integrated scene cleanup skipped: one or more required ZNetScene members were not found.");
                return;
            }

            try
            {
                harmony.Patch(
                    removeObjects,
                    prefix: new HarmonyMethod(prefix));

                _installed = true;
                LiquidStuckFixPlugin.Log.LogInfo("Installed integrated scene cleanup compatibility.");
            }
            catch (Exception ex)
            {
                bool rollbackComplete = LiquidStuckFixPlugin.TryUnpatch(
                    harmony,
                    "Integrated scene cleanup");

                if (rollbackComplete)
                {
                    LiquidStuckFixPlugin.Log.LogWarning(
                        $"Integrated scene cleanup was rolled back after an installation failure: {ex.Message}");
                }
                else
                {
                    LiquidStuckFixPlugin.Log.LogError(
                        $"Integrated scene cleanup installation failed and rollback was incomplete: {ex}");
                }

                _installed = !rollbackComplete;
            }
        }

        internal static void ResetInstallationState()
        {
            _installed = false;
            ZNetSceneRemoveObjectsPatch.ResetState();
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
            return Allocator.Persistent;
        }

        internal static void DisposeRaycastHits(ref NativeArray<RaycastHit> array)
        {
            if (array.IsCreated)
            {
                array.Dispose();
            }
        }

        internal static void DisposeRaycastCommands(ref NativeArray<RaycastCommand> array)
        {
            if (array.IsCreated)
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
                throw new MissingMethodException(
                    "LiquidVolume allocator patch could not find its required NativeArray members.");
            }

            List<int> hitAllocatorIndices = FindAllocatorIndices(codes, hitConstructor);
            List<int> commandAllocatorIndices = FindAllocatorIndices(codes, commandConstructor);

            if (hitAllocatorIndices.Count != 1 || commandAllocatorIndices.Count != 1)
            {
                throw new InvalidOperationException(
                    "LiquidVolume allocator patch expected one allocation site for each NativeArray type but found " +
                    $"{hitAllocatorIndices.Count} RaycastHit and {commandAllocatorIndices.Count} RaycastCommand sites.");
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
                throw new MissingMethodException(
                    "LiquidVolume disposal patch could not find its required NativeArray members.");
            }

            List<int> hitIndices = FindCallIndices(codes, hitDispose);
            List<int> commandIndices = FindCallIndices(codes, commandDispose);
            if (hitIndices.Count != 1 || commandIndices.Count != 1)
            {
                throw new InvalidOperationException(
                    "LiquidVolume disposal patch expected one disposal call for each NativeArray type but found " +
                    $"{hitIndices.Count} RaycastHit and {commandIndices.Count} RaycastCommand calls.");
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

    internal static class ZNetSceneRemoveObjectsPatch
    {
        private static readonly List<ZDO> RemovalBuffer = new List<ZDO>();

        internal static bool Prefix(
            List<ZDO> currentNearObjects,
            List<ZDO> currentDistantObjects,
            Dictionary<ZDO, ZNetView> ___m_instances)
        {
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

        internal static void ResetState()
        {
            RemovalBuffer.Clear();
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
