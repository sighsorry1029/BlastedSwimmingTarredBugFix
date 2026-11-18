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

            MethodInfo? onDestroy = AccessTools.DeclaredMethod(typeof(LiquidVolume), "OnDestroy", Type.EmptyTypes);
            MethodInfo? onDestroyTranspiler = AccessTools.DeclaredMethod(
                typeof(LiquidVolumeLifetime), nameof(LiquidVolumeLifetime.ReplaceDisposals));

            if (onDestroy == null || onDestroyTranspiler == null)
            {
                LiquidStuckFixPlugin.Log.LogWarning(
                    "LiquidVolume lifetime compatibility skipped: one or more required methods were not found.");
                return;
            }

            try
            {
                // Valheim 1.0.7 and 1.0.12 already allocate both arrays with Allocator.Persistent.
                // OnDestroy still disposes them unconditionally, so retain only that guard.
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

            MethodInfo? onDestroy = AccessTools.DeclaredMethod(typeof(ZNetView), "OnDestroy", Type.EmptyTypes);
            MethodInfo? sceneDestroyed = AccessTools.DeclaredMethod(typeof(ZNetScene), "OnDestroy", Type.EmptyTypes);
            MethodInfo? areaReady = AccessTools.DeclaredMethod(typeof(ZNetScene), "IsAreaReady", new[] { typeof(Vector3) });

            if (removeObjects == null || instances?.FieldType != typeof(Dictionary<ZDO, ZNetView>) || prefix == null ||
                onDestroy == null || sceneDestroyed == null || areaReady == null ||
                AccessTools.Field(typeof(ZNetView), "m_zdo")?.FieldType != typeof(ZDO) ||
                AccessTools.Field(typeof(ZNetView), "m_ghost")?.FieldType != typeof(bool) ||
                AccessTools.Field(typeof(ZNetScene), "m_tempCurrentObjects")?.FieldType != typeof(List<ZDO>))
            {
                LiquidStuckFixPlugin.Log.LogWarning(
                    "Integrated scene cleanup skipped: one or more required ZNetScene members were not found.");
                return;
            }

            try
            {
                SceneObjectLifecycle.InitializeAccessors();
                harmony.Patch(
                    removeObjects,
                    prefix: new HarmonyMethod(prefix));
                harmony.Patch(onDestroy,
                    prefix: new HarmonyMethod(typeof(SceneObjectLifecycle), nameof(SceneObjectLifecycle.BeforeViewDestroyed)),
                    postfix: new HarmonyMethod(typeof(SceneObjectLifecycle), nameof(SceneObjectLifecycle.AfterViewDestroyed)));
                harmony.Patch(areaReady,
                    postfix: new HarmonyMethod(typeof(SceneObjectLifecycle), nameof(SceneObjectLifecycle.AfterAreaReady)));
                harmony.Patch(sceneDestroyed,
                    postfix: new HarmonyMethod(typeof(SceneObjectLifecycle), nameof(SceneObjectLifecycle.AfterSceneDestroyed)));

                _installed = true;
                LiquidStuckFixPlugin.Log.LogInfo("Installed guarded scene cleanup, early view cleanup, and loading recovery.");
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
            SceneObjectLifecycle.ResetState();
        }
    }

    internal static class LiquidVolumeLifetime
    {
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

}
