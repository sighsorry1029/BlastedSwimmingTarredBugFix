using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using ServerSync;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BlastedSwimmingTarredBugFix
{
    [BepInPlugin(ModGuid, ModName, ModVersion)]
    public sealed class LiquidStuckFixPlugin : BaseUnityPlugin
    {
        public const string ModGuid = "sighsorry.blastedswimmingtarredbugfix";
        public const string ModName = "BlastedSwimmingTarredBugFix";
        public const string ModVersion = "1.0.0";

        internal static ManualLogSource Log = null!;
        internal static ConfigEntry<bool> ServerConfigLocked = null!;
        internal static ConfigEntry<bool> ValidateSetLiquidLevel = null!;
        internal static ConfigEntry<bool> PurgeStaleSourceLists = null!;
        internal static ConfigEntry<bool> EmergencyClearPlayers = null!;
        internal static ConfigEntry<bool> EmergencyClearFloatingObjects = null!;
        internal static ConfigEntry<bool> ClampLiquidCounters = null!;
        internal static ConfigEntry<bool> ResetOnTeleportStart = null!;
        internal static ConfigEntry<float> BoundsPadding = null!;
        internal static ConfigEntry<float> EmergencyProbePadding = null!;
        internal static ConfigEntry<bool> DebugLogging = null!;
        internal static ConfigEntry<float> RejectedSetLiquidLevelLogInterval = null!;
        private static readonly ConfigSync ConfigSync = new ConfigSync(ModGuid)
        {
            DisplayName = ModName,
            CurrentVersion = ModVersion,
            MinimumRequiredVersion = ModVersion,
            ModRequired = true
        };

        private Harmony? _harmony;

        private void Awake()
        {
            Log = Logger;

            ServerConfigLocked = Config.Bind("General", "LockConfiguration", true,
                "If true, synced configuration is locked and can only be changed by the server.");
            _ = ConfigSync.AddLockingConfigEntry(ServerConfigLocked);

            ValidateSetLiquidLevel = ConfigEntry("General", "ValidateSetLiquidLevelSource", true,
                "Reject positive water/tar level updates from a liquid source whose trigger bounds no longer touch the target.");
            PurgeStaleSourceLists = ConfigEntry("General", "PurgeStaleSourceLists", true,
                "Before WaterVolume/LiquidSurface updates floaters, remove stale IWaterInteractable entries that are no longer inside that source.");
            EmergencyClearPlayers = ConfigEntry("General", "EmergencyClearPlayers", true,
                "If a player still has water/tar level but no nearby current liquid trigger, clear the stuck state.");
            EmergencyClearFloatingObjects = ConfigEntry("General", "EmergencyClearFloatingObjects", true,
                "Apply the same emergency clear to Floating objects such as carts/items.");
            ClampLiquidCounters = ConfigEntry("General", "ClampLiquidCounters", true,
                "Clamp Character/Floating liquid reference counters so missed trigger exits cannot leave negative or stale counts.");
            ResetOnTeleportStart = ConfigEntry("General", "ResetOnTeleportStart", true,
                "Clear player water/tar state when Player.TeleportTo starts. Current liquid triggers will restore it if the destination is actually in liquid.");
            BoundsPadding = ConfigEntry("Tuning", "SourceBoundsPadding", 0.75f,
                "Meters added to source and target bounds during source validation. Raise slightly if legitimate shallow water is rejected.");
            EmergencyProbePadding = ConfigEntry("Tuning", "EmergencyProbePadding", 0.35f,
                "Extra meters used when scanning around the target collider for any current liquid trigger.");
            DebugLogging = ConfigEntry("Debug", "DebugLogging", false,
                "Log rejected liquid updates and purged stale entries. Keep disabled during normal play.", synchronizedSetting: false);
            RejectedSetLiquidLevelLogInterval = ConfigEntry("Debug", "RejectedSetLiquidLevelLogInterval", 1f,
                "Seconds between repeated rejected SetLiquidLevel logs for the same target/source/liquid/reason while DebugLogging is enabled.", synchronizedSetting: false);

            _harmony = new Harmony(ModGuid);
            _harmony.PatchAll();
            Log.LogInfo($"{ModName} {ModVersion} loaded");
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }

        private ConfigEntry<T> ConfigEntry<T>(string group, string name, T value, string description, bool synchronizedSetting = true)
        {
            string syncText = synchronizedSetting ? " [Synced with Server]" : " [Not Synced with Server]";
            ConfigEntry<T> configEntry = Config.Bind(group, name, value, description + syncText);
            SyncedConfigEntry<T> syncedConfigEntry = ConfigSync.AddConfigEntry(configEntry);
            syncedConfigEntry.SynchronizedConfig = synchronizedSetting;
            return configEntry;
        }
    }

    internal static class LiquidGuard
    {
        private const float NoLiquidLevel = -10000f;
        private const float NoLiquidThreshold = -9999f;
        private const string WaterVolumeLayerName = "WaterVolume";
        private static readonly Collider[] ProbeBuffer = new Collider[256];
        private static readonly List<Collider> SourceColliderBuffer = new List<Collider>(64);
        private static readonly List<Collider> TargetColliderBuffer = new List<Collider>(64);
        private static readonly Dictionary<RejectLogKey, float> LastRejectLogTimes = new Dictionary<RejectLogKey, float>();

        private static readonly FieldInfo CharacterWaterLevel = AccessTools.Field(typeof(Character), "m_waterLevel");
        private static readonly FieldInfo CharacterTarLevel = AccessTools.Field(typeof(Character), "m_tarLevel");
        private static readonly FieldInfo CharacterLiquidLevel = AccessTools.Field(typeof(Character), "m_liquidLevel");
        private static readonly FieldInfo CharacterCachedLiquidDepth = AccessTools.Field(typeof(Character), "m_cashedInLiquidDepth");
        private static readonly FieldInfo CharacterSwimTimer = AccessTools.Field(typeof(Character), "m_swimTimer");
        private static readonly FieldInfo CharacterLiquids = AccessTools.Field(typeof(Character), "m_liquids");

        private static readonly FieldInfo FloatingWaterLevel = AccessTools.Field(typeof(Floating), "m_waterLevel");
        private static readonly FieldInfo FloatingTarLevel = AccessTools.Field(typeof(Floating), "m_tarLevel");
        private static readonly FieldInfo FloatingLiquids = AccessTools.Field(typeof(Floating), "m_liquids");

        private static readonly FieldInfo WaterVolumeInWater = AccessTools.Field(typeof(WaterVolume), "m_inWater");
        private static readonly FieldInfo LiquidSurfaceInWater = AccessTools.Field(typeof(LiquidSurface), "m_inWater");

        private static int _waterVolumeMask;

        private enum RejectReason
        {
            TargetTeleporting = 1,
            SourceNoLongerOverlapsTarget = 2
        }

        private readonly struct RejectLogKey : IEquatable<RejectLogKey>
        {
            private readonly int _targetId;
            private readonly int _sourceId;
            private readonly int _liquidType;
            private readonly int _reason;

            public RejectLogKey(Component target, Component source, LiquidType liquidType, RejectReason reason)
            {
                _targetId = IsUnityNull(target) ? 0 : target.GetInstanceID();
                _sourceId = IsUnityNull(source) ? 0 : source.GetInstanceID();
                _liquidType = (int)liquidType;
                _reason = (int)reason;
            }

            public bool Equals(RejectLogKey other)
            {
                return _targetId == other._targetId
                    && _sourceId == other._sourceId
                    && _liquidType == other._liquidType
                    && _reason == other._reason;
            }

            public override bool Equals(object? obj)
            {
                return obj is RejectLogKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = _targetId;
                    hash = (hash * 397) ^ _sourceId;
                    hash = (hash * 397) ^ _liquidType;
                    hash = (hash * 397) ^ _reason;
                    return hash;
                }
            }
        }

        internal static bool ShouldRejectLiquidLevel(Component target, float level, LiquidType type, Component liquidObj, out bool shouldClearTarget)
        {
            shouldClearTarget = false;

            if (!LiquidStuckFixPlugin.ValidateSetLiquidLevel.Value)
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

            if (!IsRecognizedLiquidSource(liquidObj))
            {
                return false;
            }

            if (target is Character character)
            {
                try
                {
                    if (character.IsTeleporting())
                    {
                        LogRejectedLiquidLevel(target, level, type, liquidObj, RejectReason.TargetTeleporting);
                        return true;
                    }
                }
                catch
                {
                    // Some derived/modded Character types may not like this call during teardown.
                }
            }

            if (!SourceStillTouchesTarget(liquidObj, target, type))
            {
                shouldClearTarget = true;
                LogRejectedLiquidLevel(target, level, type, liquidObj, RejectReason.SourceNoLongerOverlapsTarget);
                return true;
            }

            return false;
        }

        internal static void PurgeStaleEntries(Component source, LiquidType sourceType)
        {
            if (!LiquidStuckFixPlugin.PurgeStaleSourceLists.Value || IsUnityNull(source))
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
                    else
                    {
                        Transform? t = TryGetTransform(item!);
                        stale = t == null || !SourceBoundsContainPoint(source, t.position);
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
                        TryInvokeDecrement(item!, sourceType);
                        if (!TargetHasActualLiquidOverlap(item!, sourceType))
                        {
                            ClearTargetLiquid(item!, sourceType, resetCounter: true, forceStopSwimming: true);
                        }
                    }

                    DebugLog($"Purged stale {sourceType} entry from {SafeName(source)} -> {SafeName(item)}");
                }
                catch (Exception ex)
                {
                    LiquidStuckFixPlugin.Log.LogWarning($"Failed to purge stale liquid entry from {SafeName(source)}: {ex.Message}");
                }
            }
        }

        internal static bool SafeIncrement(object target, LiquidType type, ref int result)
        {
            if (!LiquidStuckFixPlugin.ClampLiquidCounters.Value)
            {
                return true;
            }

            int[]? counters = GetLiquidCounters(target);
            int index = (int)type;
            if (counters == null || index < 0 || index >= counters.Length)
            {
                result = 0;
                return false;
            }

            counters[index] = Math.Max(0, counters[index]) + 1;
            result = counters[index];
            return false;
        }

        internal static bool SafeDecrement(object target, LiquidType type, ref int result)
        {
            if (!LiquidStuckFixPlugin.ClampLiquidCounters.Value)
            {
                return true;
            }

            int[]? counters = GetLiquidCounters(target);
            int index = (int)type;
            if (counters == null || index < 0 || index >= counters.Length)
            {
                result = 0;
                return false;
            }

            counters[index] = Math.Max(0, counters[index] - 1);
            result = counters[index];
            return false;
        }

        internal static void ClearIfNoActualLiquidNearby(Character character)
        {
            if (!LiquidStuckFixPlugin.EmergencyClearPlayers.Value || IsUnityNull(character))
            {
                return;
            }

            float current = GetFloat(CharacterLiquidLevel, character, NoLiquidLevel);
            if (current <= NoLiquidThreshold)
            {
                return;
            }

            // Keep the emergency scan focused on players by default. Source validation still protects all Characters.
            if (!(character is Player))
            {
                return;
            }

            if (!HasActualLiquidOverlap(character, LiquidType.All))
            {
                ClearCharacter(character, LiquidType.All, resetCounter: true, forceStopSwimming: true);
                DebugLog($"Emergency-cleared player liquid state: {SafeName(character)}");
            }
        }

        internal static void ClearFloatingIfNoActualLiquidNearby(Floating floating)
        {
            if (!LiquidStuckFixPlugin.EmergencyClearFloatingObjects.Value || IsUnityNull(floating))
            {
                return;
            }

            float water = GetFloat(FloatingWaterLevel, floating, NoLiquidLevel);
            float tar = GetFloat(FloatingTarLevel, floating, NoLiquidLevel);
            if (water <= NoLiquidThreshold && tar <= NoLiquidThreshold)
            {
                return;
            }

            if (!HasActualLiquidOverlap(floating, LiquidType.All))
            {
                ClearFloating(floating, LiquidType.All, resetCounter: true);
                DebugLog($"Emergency-cleared floating object liquid state: {SafeName(floating)}");
            }
        }

        internal static void ClearTargetLiquid(object target, LiquidType type, bool resetCounter, bool forceStopSwimming)
        {
            if (target is Character character && !IsUnityNull(character))
            {
                ClearCharacter(character, type, resetCounter, forceStopSwimming);
            }
            else if (target is Floating floating && !IsUnityNull(floating))
            {
                ClearFloating(floating, type, resetCounter);
            }
            else
            {
                TryInvokeSetLiquidLevel(target, NoLiquidLevel, type, null);
            }
        }

        private static void ClearCharacter(Character character, LiquidType type, bool resetCounter, bool forceStopSwimming)
        {
            ForEachLiquidIndex(type, index =>
            {
                if (index == (int)LiquidType.Water)
                {
                    SetFloat(CharacterWaterLevel, character, NoLiquidLevel);
                }
                else if (index == (int)LiquidType.Tar)
                {
                    SetFloat(CharacterTarLevel, character, NoLiquidLevel);
                }
            });

            float water = GetFloat(CharacterWaterLevel, character, NoLiquidLevel);
            float tar = GetFloat(CharacterTarLevel, character, NoLiquidLevel);
            SetFloat(CharacterLiquidLevel, character, Mathf.Max(water, tar));
            SetFloat(CharacterCachedLiquidDepth, character, 0f);

            if (forceStopSwimming)
            {
                float oldTimer = GetFloat(CharacterSwimTimer, character, 999f);
                SetFloat(CharacterSwimTimer, character, Mathf.Max(oldTimer, 1f));
            }

            if (resetCounter)
            {
                ZeroLiquidCounters(character, type);
            }
        }

        private static void ClearFloating(Floating floating, LiquidType type, bool resetCounter)
        {
            ForEachLiquidIndex(type, index =>
            {
                if (index == (int)LiquidType.Water)
                {
                    SetFloat(FloatingWaterLevel, floating, NoLiquidLevel);
                }
                else if (index == (int)LiquidType.Tar)
                {
                    SetFloat(FloatingTarLevel, floating, NoLiquidLevel);
                }
            });

            if (resetCounter)
            {
                ZeroLiquidCounters(floating, type);
            }
        }

        private static bool SourceStillTouchesTarget(Component source, Component target, LiquidType requestedType)
        {
            LiquidType? sourceType = TryGetSourceLiquidType(source);
            if (sourceType.HasValue && !LiquidTypeMatches(requestedType, sourceType.Value))
            {
                return false;
            }

            if (!TryGetExpandedSourceBounds(source, out Bounds sourceBounds))
            {
                return true; // Cannot validate safely, so do not break unknown source setups.
            }

            Bounds paddedSource = sourceBounds;
            float padding = Math.Max(0f, LiquidStuckFixPlugin.BoundsPadding.Value);
            paddedSource.Expand(padding * 2f);

            Transform targetTransform = target.transform;
            if (paddedSource.Contains(targetTransform.position))
            {
                return true;
            }

            GetColliders(target, includeChildren: true, TargetColliderBuffer);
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

        private static bool TargetHasActualLiquidOverlap(object target, LiquidType requestedType)
        {
            if (target is Component component && !IsUnityNull(component))
            {
                return HasActualLiquidOverlap(component, requestedType);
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

            if (!TryGetExpandedTargetBounds(target, out Bounds targetBounds))
            {
                Vector3 pos = target.transform.position;
                int hits = Physics.OverlapSphereNonAlloc(pos, 1.0f + Math.Max(0f, LiquidStuckFixPlugin.EmergencyProbePadding.Value), ProbeBuffer, mask, QueryTriggerInteraction.Collide);
                return AnyHitMatchesCurrentLiquid(hits, requestedType, null);
            }

            float padding = Math.Max(0f, LiquidStuckFixPlugin.EmergencyProbePadding.Value);
            targetBounds.Expand(padding * 2f);
            int count = Physics.OverlapBoxNonAlloc(targetBounds.center, targetBounds.extents, ProbeBuffer, Quaternion.identity, mask, QueryTriggerInteraction.Collide);
            return AnyHitMatchesCurrentLiquid(count, requestedType, targetBounds);
        }

        private static bool AnyHitMatchesCurrentLiquid(int count, LiquidType requestedType, Bounds? targetBounds)
        {
            int safeCount = Math.Min(count, ProbeBuffer.Length);
            for (int i = 0; i < safeCount; ++i)
            {
                Collider hit = ProbeBuffer[i];
                if (IsUnityNull(hit))
                {
                    continue;
                }

                Component? source = TryGetLiquidSourceFromCollider(hit);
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

                if (!TryGetExpandedSourceBounds(source!, out Bounds sourceBounds))
                {
                    return true;
                }

                float padding = Math.Max(0f, LiquidStuckFixPlugin.BoundsPadding.Value);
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
            if (!TryGetExpandedSourceBounds(source, out Bounds bounds))
            {
                return true;
            }

            bounds.Expand(Math.Max(0f, LiquidStuckFixPlugin.BoundsPadding.Value) * 2f);
            return bounds.Contains(point);
        }

        private static bool TryGetExpandedSourceBounds(Component source, out Bounds bounds)
        {
            return TryGetColliderBounds(source, includeChildren: true, preferTriggerColliders: true, SourceColliderBuffer, out bounds);
        }

        private static bool TryGetExpandedTargetBounds(Component target, out Bounds bounds)
        {
            return TryGetColliderBounds(target, includeChildren: true, preferTriggerColliders: false, TargetColliderBuffer, out bounds);
        }

        private static bool TryGetColliderBounds(Component component, bool includeChildren, bool preferTriggerColliders, List<Collider> buffer, out Bounds bounds)
        {
            bounds = default;

            if (IsUnityNull(component))
            {
                return false;
            }

            GetColliders(component, includeChildren, buffer);

            if (preferTriggerColliders && TryBuildBounds(buffer, triggerOnly: true, out bounds))
            {
                return true;
            }

            return TryBuildBounds(buffer, triggerOnly: false, out bounds);
        }

        private static void GetColliders(Component component, bool includeChildren, List<Collider> buffer)
        {
            buffer.Clear();
            if (includeChildren)
            {
                component.GetComponentsInChildren(true, buffer);
            }
            else
            {
                component.GetComponents(buffer);
            }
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

        private static Component? TryGetLiquidSourceFromCollider(Collider collider)
        {
            if (IsUnityNull(collider))
            {
                return null;
            }

            WaterVolume? waterVolume = collider.GetComponent<WaterVolume>() ?? collider.GetComponentInParent<WaterVolume>() ?? collider.GetComponentInChildren<WaterVolume>();
            if (!IsUnityNull(waterVolume))
            {
                return waterVolume;
            }

            LiquidSurface? liquidSurface = collider.GetComponent<LiquidSurface>() ?? collider.GetComponentInParent<LiquidSurface>() ?? collider.GetComponentInChildren<LiquidSurface>();
            if (!IsUnityNull(liquidSurface))
            {
                return liquidSurface;
            }

            return null;
        }

        private static bool IsRecognizedLiquidSource(Component source)
        {
            return !IsUnityNull(TryGetLiquidSourceComponent(source));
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

        private static LiquidType? TryGetSourceLiquidType(Component source)
        {
            Component? liquidSource = TryGetLiquidSourceComponent(source);
            if (IsUnityNull(liquidSource))
            {
                return null;
            }

            try
            {
                MethodInfo? method = AccessTools.Method(liquidSource!.GetType(), "GetLiquidType");
                if (method != null && method.ReturnType == typeof(LiquidType))
                {
                    return (LiquidType)method.Invoke(liquidSource, Array.Empty<object>());
                }
            }
            catch
            {
                // Fall back below.
            }

            if (liquidSource is WaterVolume)
            {
                return LiquidType.Water;
            }

            return null;
        }

        private static bool LiquidTypeMatches(LiquidType requested, LiquidType source)
        {
            return requested == LiquidType.All || source == LiquidType.All || requested == source;
        }

        private static Transform? TryGetTransform(object item)
        {
            if (IsUnityNull(item))
            {
                return null;
            }

            if (item is Component component && !IsUnityNull(component))
            {
                return component.transform;
            }

            try
            {
                MethodInfo? method = AccessTools.Method(item.GetType(), "GetTransform");
                if (method != null && typeof(Transform).IsAssignableFrom(method.ReturnType))
                {
                    return method.Invoke(item, Array.Empty<object>()) as Transform;
                }
            }
            catch
            {
                // Ignore and treat as stale.
            }

            return null;
        }

        private static void TryInvokeDecrement(object item, LiquidType type)
        {
            try
            {
                MethodInfo? method = AccessTools.Method(item.GetType(), "Decrement", new[] { typeof(LiquidType) });
                method?.Invoke(item, new object[] { type });
            }
            catch
            {
                // Best effort only.
            }
        }

        private static void TryInvokeSetLiquidLevel(object item, float level, LiquidType type, Component? source)
        {
            try
            {
                MethodInfo? method = AccessTools.Method(item.GetType(), "SetLiquidLevel", new[] { typeof(float), typeof(LiquidType), typeof(Component) });
                method?.Invoke(item, new object?[] { level, type, source });
            }
            catch
            {
                // Best effort only.
            }
        }

        private static int[]? GetLiquidCounters(object target)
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

        private static void ZeroLiquidCounters(object target, LiquidType type)
        {
            int[]? counters = GetLiquidCounters(target);
            if (counters == null)
            {
                return;
            }

            ForEachLiquidIndex(type, index =>
            {
                if (index >= 0 && index < counters.Length)
                {
                    counters[index] = 0;
                }
            });
        }

        private static void ForEachLiquidIndex(LiquidType type, Action<int> action)
        {
            if (type == LiquidType.All)
            {
                action((int)LiquidType.Water);
                action((int)LiquidType.Tar);
                return;
            }

            int index = (int)type;
            if (index == (int)LiquidType.Water || index == (int)LiquidType.Tar)
            {
                action(index);
            }
        }

        private static float GetFloat(FieldInfo field, object instance, float fallback)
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

        private static void SetFloat(FieldInfo field, object instance, float value)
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

        private static string SafeName(object? obj)
        {
            if (IsUnityNull(obj))
            {
                return "<null>";
            }

            if (obj is Object unityObject)
            {
                return unityObject.name;
            }

            return obj!.GetType().Name;
        }

        private static string SafeTypeName(object? obj)
        {
            return IsUnityNull(obj) ? "<null>" : obj!.GetType().Name;
        }

        private static string SafePosition(Component? component)
        {
            if (IsUnityNull(component))
            {
                return "<null>";
            }

            try
            {
                Vector3 p = component!.transform.position;
                return $"({p.x:0.##}, {p.y:0.##}, {p.z:0.##})";
            }
            catch
            {
                return "<unknown>";
            }
        }

        private static string RejectReasonText(RejectReason reason)
        {
            return reason switch
            {
                RejectReason.TargetTeleporting => "target is teleporting",
                RejectReason.SourceNoLongerOverlapsTarget => "source no longer overlaps target",
                _ => reason.ToString()
            };
        }

        private static bool ShouldLogRejectedLiquidLevel(Component target, LiquidType type, Component liquidObj, RejectReason reason)
        {
            if (!LiquidStuckFixPlugin.DebugLogging.Value)
            {
                return false;
            }

            float interval = Math.Max(0f, LiquidStuckFixPlugin.RejectedSetLiquidLevelLogInterval.Value);
            if (interval <= 0f)
            {
                return true;
            }

            if (LastRejectLogTimes.Count > 2048)
            {
                LastRejectLogTimes.Clear();
            }

            RejectLogKey key = new RejectLogKey(target, liquidObj, type, reason);
            float now = Time.realtimeSinceStartup;
            if (LastRejectLogTimes.TryGetValue(key, out float last) && now - last < interval)
            {
                return false;
            }

            LastRejectLogTimes[key] = now;
            return true;
        }

        private static void LogRejectedLiquidLevel(Component target, float level, LiquidType type, Component liquidObj, RejectReason reason)
        {
            if (!ShouldLogRejectedLiquidLevel(target, type, liquidObj, reason))
            {
                return;
            }

            Component? liquidSource = TryGetLiquidSourceComponent(liquidObj);
            DebugLog(
                $"Rejected SetLiquidLevel: target={SafeName(target)} targetType={SafeTypeName(target)} targetPos={SafePosition(target)} " +
                $"source={SafeName(liquidObj)} sourceType={SafeTypeName(liquidObj)} sourcePos={SafePosition(liquidObj)} " +
                $"recognizedSource={SafeName(liquidSource)} recognizedSourceType={SafeTypeName(liquidSource)} " +
                $"liquid={type} level={level:0.###} reason={RejectReasonText(reason)}");
        }

        private static void DebugLog(string message)
        {
            if (LiquidStuckFixPlugin.DebugLogging.Value)
            {
                LiquidStuckFixPlugin.Log.LogInfo(message);
            }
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
                        LiquidGuard.ClearTargetLiquid(__instance, type, resetCounter: true, forceStopSwimming: true);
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
                        LiquidGuard.ClearTargetLiquid(__instance, type, resetCounter: true, forceStopSwimming: false);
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
                // Tar LiquidSurface reports Tar through GetLiquidType. If this call fails, Tar is the only vanilla LiquidSurface case we want to fix.
                LiquidType type = LiquidType.Tar;
                MethodInfo? method = AccessTools.Method(typeof(LiquidSurface), "GetLiquidType");
                if (method != null && method.ReturnType == typeof(LiquidType))
                {
                    type = (LiquidType)method.Invoke(__instance, Array.Empty<object>());
                }

                LiquidGuard.PurgeStaleEntries(__instance, type);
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
                LiquidGuard.ClearIfNoActualLiquidNearby(__instance);
            }
            catch (Exception ex)
            {
                LiquidStuckFixPlugin.Log.LogWarning($"Character.UpdateWater emergency clear failed: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(Floating), "CustomFixedUpdate")]
    internal static class FloatingCustomFixedUpdatePatch
    {
        private static void Postfix(Floating __instance)
        {
            try
            {
                LiquidGuard.ClearFloatingIfNoActualLiquidNearby(__instance);
            }
            catch (Exception ex)
            {
                LiquidStuckFixPlugin.Log.LogWarning($"Floating.CustomFixedUpdate emergency clear failed: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(Player), "TeleportTo")]
    internal static class PlayerTeleportToPatch
    {
        private static void Prefix(Player __instance)
        {
            if (!LiquidStuckFixPlugin.ResetOnTeleportStart.Value)
            {
                return;
            }

            try
            {
                LiquidGuard.ClearTargetLiquid(__instance, LiquidType.All, resetCounter: true, forceStopSwimming: true);
            }
            catch (Exception ex)
            {
                LiquidStuckFixPlugin.Log.LogWarning($"Player.TeleportTo liquid reset failed: {ex.Message}");
            }
        }
    }
}
