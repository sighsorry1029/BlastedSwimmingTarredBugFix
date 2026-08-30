using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BlastedSwimmingTarredBugFix
{
    internal static class LiquidStateModule
    {
        private static readonly Type[] PatchTypes =
        {
            typeof(CharacterSetLiquidLevelPatch),
            typeof(FloatingSetLiquidLevelPatch),
            typeof(WaterVolumeUpdateFloatersPatch),
            typeof(LiquidSurfaceUpdateFloatersPatch),
            typeof(CharacterIncrementPatch),
            typeof(CharacterDecrementPatch),
            typeof(FloatingIncrementPatch),
            typeof(FloatingDecrementPatch),
            typeof(CharacterUpdateWaterPatch),
            typeof(PlayerTeleportToPatch)
        };

        private static bool _installed;

        internal static bool TryInstall(Harmony harmony)
        {
            if (_installed)
            {
                return true;
            }

            try
            {
                foreach (Type patchType in PatchTypes)
                {
                    harmony.CreateClassProcessor(patchType).Patch();
                }

                _installed = true;
                return true;
            }
            catch (Exception ex)
            {
                bool rollbackComplete = LiquidStuckFixPlugin.TryUnpatch(
                    harmony,
                    "Liquid state compatibility rollback");

                if (rollbackComplete)
                {
                    LiquidStuckFixPlugin.Log.LogWarning(
                        $"Liquid state compatibility could not be installed and was rolled back: {ex.Message}");
                }
                else
                {
                    LiquidStuckFixPlugin.Log.LogError(
                        $"Liquid state compatibility installation failed and rollback was incomplete: {ex}");
                }

                _installed = !rollbackComplete;
                return false;
            }
        }

        internal static bool Uninstall(Harmony harmony)
        {
            if (!_installed)
            {
                return true;
            }

            bool removed = LiquidStuckFixPlugin.TryUnpatch(harmony, "Liquid state");
            if (removed)
            {
                _installed = false;
            }

            return removed;
        }
    }

    internal static class LiquidGuard
    {
        private const float NoLiquidLevel = -10000f;
        private const float NoLiquidThreshold = -9999f;
        private const float ActualOverlapPadding = 0.35f;
        private const float PlayerRecoveryProbeInterval = 0.5f;
        private const string WaterVolumeLayerName = "WaterVolume";
        private static readonly Collider[] ProbeBuffer = new Collider[256];
        private static readonly List<Collider> SourceColliderBuffer = new List<Collider>(64);
        private static readonly List<Collider> TargetColliderBuffer = new List<Collider>(64);

        private static readonly FieldInfo? CharacterWaterLevel = AccessTools.Field(typeof(Character), "m_waterLevel");
        private static readonly FieldInfo? CharacterTarLevel = AccessTools.Field(typeof(Character), "m_tarLevel");
        private static readonly FieldInfo? CharacterLiquidLevel = AccessTools.Field(typeof(Character), "m_liquidLevel");
        private static readonly FieldInfo? CharacterCachedLiquidDepth = AccessTools.Field(typeof(Character), "m_cashedInLiquidDepth");
        private static readonly FieldInfo? CharacterSwimTimer = AccessTools.Field(typeof(Character), "m_swimTimer");
        private static readonly FieldInfo? CharacterLiquids = AccessTools.Field(typeof(Character), "m_liquids");

        private static readonly FieldInfo? FloatingWaterLevel = AccessTools.Field(typeof(Floating), "m_waterLevel");
        private static readonly FieldInfo? FloatingTarLevel = AccessTools.Field(typeof(Floating), "m_tarLevel");
        private static readonly FieldInfo? FloatingLiquids = AccessTools.Field(typeof(Floating), "m_liquids");

        private static readonly FieldInfo? WaterVolumeInWater = AccessTools.Field(typeof(WaterVolume), "m_inWater");
        private static readonly FieldInfo? LiquidSurfaceInWater = AccessTools.Field(typeof(LiquidSurface), "m_inWater");
        private static readonly MethodInfo? LiquidSurfaceGetLiquidType = AccessTools.Method(typeof(LiquidSurface), "GetLiquidType");

        private static int _waterVolumeMask;
        private static float _nextPlayerRecoveryProbeTime;

        internal static bool ShouldRejectLiquidLevel(Component target, float level, LiquidType type, Component liquidObj, out bool shouldClearTarget)
        {
            shouldClearTarget = false;

            if (!LiquidStuckFixPlugin.LiquidEnabled.Value)
            {
                return false;
            }

            if (level <= NoLiquidThreshold)
            {
                return false; // Always allow vanilla reset calls.
            }

            if (IsUnityNull(target) || IsUnityNull(liquidObj))
            {
                return false; // Unknown/modded callers are left alone by default.
            }

            Component? liquidSource = TryGetLiquidSourceComponent(liquidObj);
            if (IsUnityNull(liquidSource))
            {
                return false;
            }

            if (target is Character character)
            {
                try
                {
                    if (character.IsTeleporting())
                    {
                        return true;
                    }
                }
                catch
                {
                    // Some derived/modded Character types may not like this call during teardown.
                }
            }

            if (!SourceStillTouchesTarget(liquidSource!, target, type))
            {
                shouldClearTarget = !HasActualLiquidOverlap(target, type);
                return true;
            }

            return false;
        }

        internal static void RecoverLocalPlayerLiquidState(Character character)
        {
            if (!LiquidStuckFixPlugin.LiquidEnabled.Value || IsUnityNull(character) || !(character is Player player))
            {
                return;
            }

            if (IsUnityNull(Player.m_localPlayer) || player != Player.m_localPlayer || player.IsTeleporting())
            {
                return;
            }

            float current = GetFloat(CharacterLiquidLevel, player, NoLiquidLevel);
            if (current <= NoLiquidThreshold)
            {
                return;
            }

            float now = Time.realtimeSinceStartup;
            if (now < _nextPlayerRecoveryProbeTime)
            {
                return;
            }

            _nextPlayerRecoveryProbeTime = now + PlayerRecoveryProbeInterval;
            if (HasActualLiquidOverlap(player, LiquidType.All))
            {
                return;
            }

            ClearCharacter(player, LiquidType.All);
        }

        internal static void PurgeStaleEntries(Component source, LiquidType sourceType)
        {
            if (!LiquidStuckFixPlugin.LiquidEnabled.Value || IsUnityNull(source))
            {
                return;
            }

            IList? list = GetInWaterList(source);
            if (list == null || list.Count == 0)
            {
                return;
            }

            for (int i = list.Count - 1; i >= 0; --i)
            {
                object? item = list[i];
                bool stale = IsUnityNull(item);

                if (!stale)
                {
                    Component? targetComponent = item as Component;
                    if (!IsUnityNull(targetComponent))
                    {
                        stale = !SourceStillTouchesTarget(source, targetComponent!, sourceType);
                    }
                    else if (item is IWaterInteractable interactable)
                    {
                        Transform? transform = TryGetInteractableTransform(interactable);
                        stale = IsUnityNull(transform) || !SourceBoundsContainPoint(source, transform!.position);
                    }
                    else
                    {
                        stale = true;
                    }
                }

                if (!stale)
                {
                    continue;
                }

                try
                {
                    list.RemoveAt(i);
                    if (!IsUnityNull(item))
                    {
                        DecrementInteractable(item!, sourceType);
                        bool hasActualOverlap = item is Component targetComponent &&
                                                !IsUnityNull(targetComponent) &&
                                                HasActualLiquidOverlap(targetComponent, sourceType);
                        if (!hasActualOverlap)
                        {
                            ClearTargetLiquid(item!, sourceType);
                        }
                    }
                }
                catch (Exception ex)
                {
                    string sourceName = IsUnityNull(source) ? "<null>" : source.name;
                    LiquidStuckFixPlugin.Log.LogWarning($"Failed to purge stale liquid entry from {sourceName}: {ex.Message}");
                }
            }
        }

        internal static bool SafeIncrement(object target, LiquidType type, ref int result)
        {
            if (!LiquidStuckFixPlugin.LiquidEnabled.Value)
            {
                return true;
            }

            int[]? counters = GetLiquidCounters(target);
            int index = (int)type;
            if (counters == null || index < 0 || index >= counters.Length)
            {
                return true;
            }

            int current = Math.Max(0, counters[index]);
            counters[index] = current == int.MaxValue ? int.MaxValue : current + 1;
            result = counters[index];
            return false;
        }

        internal static bool SafeDecrement(object target, LiquidType type, ref int result)
        {
            if (!LiquidStuckFixPlugin.LiquidEnabled.Value)
            {
                return true;
            }

            int[]? counters = GetLiquidCounters(target);
            int index = (int)type;
            if (counters == null || index < 0 || index >= counters.Length)
            {
                return true;
            }

            int current = counters[index];
            counters[index] = current <= 0 ? 0 : current - 1;
            result = counters[index];
            return false;
        }

        internal static void ClearTargetLiquid(object target, LiquidType type)
        {
            if (target is Character character && !IsUnityNull(character))
            {
                ClearCharacter(character, type);
            }
            else if (target is Floating floating && !IsUnityNull(floating))
            {
                ClearFloating(floating, type);
            }
            else if (target is IWaterInteractable interactable)
            {
                try
                {
                    interactable.SetLiquidLevel(NoLiquidLevel, type, null);
                }
                catch
                {
                    // Best effort only.
                }
            }
        }

        private static void ClearCharacter(Character character, LiquidType type)
        {
            if (type == LiquidType.All || type == LiquidType.Water)
            {
                SetFloat(CharacterWaterLevel, character, NoLiquidLevel);
            }

            if (type == LiquidType.All || type == LiquidType.Tar)
            {
                SetFloat(CharacterTarLevel, character, NoLiquidLevel);
            }

            float water = GetFloat(CharacterWaterLevel, character, NoLiquidLevel);
            float tar = GetFloat(CharacterTarLevel, character, NoLiquidLevel);
            float liquid = Mathf.Max(water, tar);
            SetFloat(CharacterLiquidLevel, character, liquid);
            SetFloat(CharacterCachedLiquidDepth, character, 0f);

            if (liquid <= NoLiquidThreshold)
            {
                float oldTimer = GetFloat(CharacterSwimTimer, character, 999f);
                SetFloat(CharacterSwimTimer, character, Mathf.Max(oldTimer, 1f));
            }

            ZeroLiquidCounters(character, type);
        }

        private static void ClearFloating(Floating floating, LiquidType type)
        {
            if (type == LiquidType.All || type == LiquidType.Water)
            {
                SetFloat(FloatingWaterLevel, floating, NoLiquidLevel);
            }

            if (type == LiquidType.All || type == LiquidType.Tar)
            {
                SetFloat(FloatingTarLevel, floating, NoLiquidLevel);
            }

            ZeroLiquidCounters(floating, type);
        }

        private static bool SourceStillTouchesTarget(Component source, Component target, LiquidType requestedType)
        {
            LiquidType? sourceType = TryGetSourceLiquidType(source);
            if (sourceType.HasValue && !LiquidTypeMatches(requestedType, sourceType.Value))
            {
                return false;
            }

            if (!TryGetSourceBounds(source, out Bounds sourceBounds))
            {
                return true; // Cannot validate safely, so do not break unknown source setups.
            }

            Bounds paddedSource = sourceBounds;
            float padding = GetBoundsPadding();
            paddedSource.Expand(padding * 2f);

            Transform targetTransform = target.transform;
            if (paddedSource.Contains(targetTransform.position))
            {
                return true;
            }

            GetColliders(target, TargetColliderBuffer);
            foreach (Collider collider in TargetColliderBuffer)
            {
                if (IsUnityNull(collider) || !collider.enabled)
                {
                    continue;
                }

                Bounds targetBounds = collider.bounds;
                targetBounds.Expand(padding * 2f);
                if (paddedSource.Intersects(targetBounds))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasActualLiquidOverlap(Component target, LiquidType requestedType)
        {
            if (IsUnityNull(target))
            {
                return false;
            }

            int mask = GetWaterVolumeMask();
            if (mask == 0)
            {
                return true; // Avoid false clears if the layer cannot be found.
            }

            if (!TryGetTargetBounds(target, out Bounds targetBounds))
            {
                Vector3 pos = target.transform.position;
                int hits = Physics.OverlapSphereNonAlloc(pos, 1.0f + ActualOverlapPadding, ProbeBuffer, mask, QueryTriggerInteraction.Collide);
                return AnyHitMatchesCurrentLiquid(hits, requestedType, null);
            }

            float padding = ActualOverlapPadding;
            targetBounds.Expand(padding * 2f);
            int count = Physics.OverlapBoxNonAlloc(targetBounds.center, targetBounds.extents, ProbeBuffer, Quaternion.identity, mask, QueryTriggerInteraction.Collide);
            return AnyHitMatchesCurrentLiquid(count, requestedType, targetBounds);
        }

        private static bool AnyHitMatchesCurrentLiquid(int count, LiquidType requestedType, Bounds? targetBounds)
        {
            if (count >= ProbeBuffer.Length)
            {
                return true; // A full NonAlloc buffer cannot prove that no matching liquid collider exists.
            }

            int safeCount = Math.Min(count, ProbeBuffer.Length);
            for (int i = 0; i < safeCount; ++i)
            {
                Collider hit = ProbeBuffer[i];
                if (IsUnityNull(hit))
                {
                    continue;
                }

                Component? source = TryGetLiquidSourceComponent(hit);
                if (IsUnityNull(source))
                {
                    continue;
                }

                LiquidType? sourceType = TryGetSourceLiquidType(source!);
                if (sourceType.HasValue && !LiquidTypeMatches(requestedType, sourceType.Value))
                {
                    continue;
                }

                if (!targetBounds.HasValue)
                {
                    return true;
                }

                if (!TryGetSourceBounds(source!, out Bounds sourceBounds))
                {
                    return true;
                }

                float padding = ActualOverlapPadding;
                sourceBounds.Expand(padding * 2f);
                if (sourceBounds.Intersects(targetBounds.Value))
                {
                    return true;
                }
            }

            return false;
        }

        private static int GetWaterVolumeMask()
        {
            if (_waterVolumeMask == 0)
            {
                _waterVolumeMask = LayerMask.GetMask(WaterVolumeLayerName);
            }

            return _waterVolumeMask;
        }

        private static float GetBoundsPadding()
        {
            return Math.Max(0f, LiquidStuckFixPlugin.BoundsPadding.Value);
        }

        private static IList? GetInWaterList(Component source)
        {
            if (source is WaterVolume)
            {
                return WaterVolumeInWater?.GetValue(source) as IList;
            }

            if (source is LiquidSurface)
            {
                return LiquidSurfaceInWater?.GetValue(source) as IList;
            }

            return null;
        }

        private static bool SourceBoundsContainPoint(Component source, Vector3 point)
        {
            if (!TryGetSourceBounds(source, out Bounds bounds))
            {
                return true;
            }

            bounds.Expand(GetBoundsPadding() * 2f);
            return bounds.Contains(point);
        }

        private static bool TryGetSourceBounds(Component source, out Bounds bounds)
        {
            return TryGetColliderBounds(source, preferTriggerColliders: true, SourceColliderBuffer, out bounds);
        }

        private static bool TryGetTargetBounds(Component target, out Bounds bounds)
        {
            return TryGetColliderBounds(target, preferTriggerColliders: false, TargetColliderBuffer, out bounds);
        }

        private static bool TryGetColliderBounds(Component component, bool preferTriggerColliders, List<Collider> buffer, out Bounds bounds)
        {
            bounds = default;

            if (IsUnityNull(component))
            {
                return false;
            }

            GetColliders(component, buffer);

            if (preferTriggerColliders && TryBuildBounds(buffer, triggerOnly: true, out bounds))
            {
                return true;
            }

            return TryBuildBounds(buffer, triggerOnly: false, out bounds);
        }

        private static void GetColliders(Component component, List<Collider> buffer)
        {
            buffer.Clear();
            component.GetComponentsInChildren(true, buffer);
        }

        private static bool TryBuildBounds(List<Collider> colliders, bool triggerOnly, out Bounds bounds)
        {
            bounds = default;
            bool found = false;

            foreach (Collider collider in colliders)
            {
                if (IsUnityNull(collider) || !collider.enabled || (triggerOnly && !collider.isTrigger))
                {
                    continue;
                }

                if (!found)
                {
                    bounds = collider.bounds;
                    found = true;
                }
                else
                {
                    bounds.Encapsulate(collider.bounds);
                }
            }

            return found;
        }

        private static Component? TryGetLiquidSourceComponent(Component source)
        {
            if (IsUnityNull(source))
            {
                return null;
            }

            if (source is WaterVolume || source is LiquidSurface)
            {
                return source;
            }

            WaterVolume? waterVolume = source.GetComponent<WaterVolume>() ?? source.GetComponentInParent<WaterVolume>() ?? source.GetComponentInChildren<WaterVolume>();
            if (!IsUnityNull(waterVolume))
            {
                return waterVolume;
            }

            LiquidSurface? liquidSurface = source.GetComponent<LiquidSurface>() ?? source.GetComponentInParent<LiquidSurface>() ?? source.GetComponentInChildren<LiquidSurface>();
            if (!IsUnityNull(liquidSurface))
            {
                return liquidSurface;
            }

            return null;
        }

        internal static LiquidType? TryGetSourceLiquidType(Component source)
        {
            Component? liquidSource = TryGetLiquidSourceComponent(source);
            if (IsUnityNull(liquidSource))
            {
                return null;
            }

            if (liquidSource is WaterVolume)
            {
                return LiquidType.Water;
            }

            if (!(liquidSource is LiquidSurface))
            {
                return null;
            }

            try
            {
                if (LiquidSurfaceGetLiquidType != null)
                {
                    return (LiquidType)LiquidSurfaceGetLiquidType.Invoke(liquidSource, Array.Empty<object>());
                }
            }
            catch
            {
                // Fall back below.
            }

            return null;
        }

        private static bool LiquidTypeMatches(LiquidType requested, LiquidType source)
        {
            return requested == LiquidType.All || source == LiquidType.All || requested == source;
        }

        private static Transform? TryGetInteractableTransform(IWaterInteractable interactable)
        {
            try
            {
                return interactable.GetTransform();
            }
            catch
            {
                // Ignore and treat as stale.
            }

            return null;
        }

        private static void DecrementInteractable(object item, LiquidType type)
        {
            if (item is not IWaterInteractable interactable)
            {
                return;
            }

            try
            {
                interactable.Decrement(type);
            }
            catch
            {
                // Best effort only.
            }
        }

        private static int[]? GetLiquidCounters(object target)
        {
            try
            {
                if (target is Character character && !IsUnityNull(character))
                {
                    return CharacterLiquids?.GetValue(character) as int[];
                }

                if (target is Floating floating && !IsUnityNull(floating))
                {
                    return FloatingLiquids?.GetValue(floating) as int[];
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        private static void ZeroLiquidCounters(object target, LiquidType type)
        {
            int[]? counters = GetLiquidCounters(target);
            if (counters == null)
            {
                return;
            }

            int waterIndex = (int)LiquidType.Water;
            if ((type == LiquidType.All || type == LiquidType.Water) &&
                waterIndex >= 0 &&
                waterIndex < counters.Length)
            {
                counters[waterIndex] = 0;
            }

            int tarIndex = (int)LiquidType.Tar;
            if ((type == LiquidType.All || type == LiquidType.Tar) &&
                tarIndex >= 0 &&
                tarIndex < counters.Length)
            {
                counters[tarIndex] = 0;
            }
        }

        private static float GetFloat(FieldInfo? field, object instance, float fallback)
        {
            try
            {
                object? value = field?.GetValue(instance);
                return value is float f ? f : fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private static void SetFloat(FieldInfo? field, object instance, float value)
        {
            try
            {
                field?.SetValue(instance, value);
            }
            catch
            {
                // Best effort only.
            }
        }

        private static bool IsUnityNull(object? obj)
        {
            if (obj == null)
            {
                return true;
            }

            return obj is Object unityObject && unityObject == null;
        }
    }

    [HarmonyPatch(typeof(Character), "SetLiquidLevel")]
    internal static class CharacterSetLiquidLevelPatch
    {
        private static bool Prefix(Character __instance, float level, LiquidType type, Component liquidObj)
        {
            try
            {
                if (LiquidGuard.ShouldRejectLiquidLevel(__instance, level, type, liquidObj, out bool shouldClearTarget))
                {
                    if (shouldClearTarget)
                    {
                        LiquidGuard.ClearTargetLiquid(__instance, type);
                    }

                    return false;
                }
            }
            catch (Exception ex)
            {
                LiquidStuckFixPlugin.Log.LogWarning($"Character.SetLiquidLevel guard failed: {ex.Message}");
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(Floating), "SetLiquidLevel")]
    internal static class FloatingSetLiquidLevelPatch
    {
        private static bool Prefix(Floating __instance, float level, LiquidType type, Component liquidObj)
        {
            try
            {
                if (LiquidGuard.ShouldRejectLiquidLevel(__instance, level, type, liquidObj, out bool shouldClearTarget))
                {
                    if (shouldClearTarget)
                    {
                        LiquidGuard.ClearTargetLiquid(__instance, type);
                    }

                    return false;
                }
            }
            catch (Exception ex)
            {
                LiquidStuckFixPlugin.Log.LogWarning($"Floating.SetLiquidLevel guard failed: {ex.Message}");
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(WaterVolume), "UpdateFloaters")]
    internal static class WaterVolumeUpdateFloatersPatch
    {
        private static void Prefix(WaterVolume __instance)
        {
            try
            {
                LiquidGuard.PurgeStaleEntries(__instance, LiquidType.Water);
            }
            catch (Exception ex)
            {
                LiquidStuckFixPlugin.Log.LogWarning($"WaterVolume.UpdateFloaters purge failed: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(LiquidSurface), "UpdateFloaters")]
    internal static class LiquidSurfaceUpdateFloatersPatch
    {
        private static void Prefix(LiquidSurface __instance)
        {
            try
            {
                LiquidType? type = LiquidGuard.TryGetSourceLiquidType(__instance);
                if (type.HasValue)
                {
                    LiquidGuard.PurgeStaleEntries(__instance, type.Value);
                }
            }
            catch (Exception ex)
            {
                LiquidStuckFixPlugin.Log.LogWarning($"LiquidSurface.UpdateFloaters purge failed: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(Character), "Increment")]
    internal static class CharacterIncrementPatch
    {
        private static bool Prefix(Character __instance, LiquidType type, ref int __result)
        {
            return LiquidGuard.SafeIncrement(__instance, type, ref __result);
        }
    }

    [HarmonyPatch(typeof(Character), "Decrement")]
    internal static class CharacterDecrementPatch
    {
        private static bool Prefix(Character __instance, LiquidType type, ref int __result)
        {
            return LiquidGuard.SafeDecrement(__instance, type, ref __result);
        }
    }

    [HarmonyPatch(typeof(Floating), "Increment")]
    internal static class FloatingIncrementPatch
    {
        private static bool Prefix(Floating __instance, LiquidType type, ref int __result)
        {
            return LiquidGuard.SafeIncrement(__instance, type, ref __result);
        }
    }

    [HarmonyPatch(typeof(Floating), "Decrement")]
    internal static class FloatingDecrementPatch
    {
        private static bool Prefix(Floating __instance, LiquidType type, ref int __result)
        {
            return LiquidGuard.SafeDecrement(__instance, type, ref __result);
        }
    }

    [HarmonyPatch(typeof(Character), "UpdateWater")]
    internal static class CharacterUpdateWaterPatch
    {
        private static void Postfix(Character __instance)
        {
            try
            {
                LiquidGuard.RecoverLocalPlayerLiquidState(__instance);
            }
            catch (Exception ex)
            {
                LiquidStuckFixPlugin.Log.LogWarning($"Character.UpdateWater recovery failed: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(Player), "TeleportTo")]
    internal static class PlayerTeleportToPatch
    {
        private static void Postfix(Player __instance, bool __result)
        {
            if (!LiquidStuckFixPlugin.LiquidEnabled.Value || !__result)
            {
                return;
            }

            try
            {
                LiquidGuard.ClearTargetLiquid(__instance, LiquidType.All);
            }
            catch (Exception ex)
            {
                LiquidStuckFixPlugin.Log.LogWarning($"Player.TeleportTo liquid reset failed: {ex.Message}");
            }
        }
    }
}
