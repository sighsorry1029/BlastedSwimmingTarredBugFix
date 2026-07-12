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
        public const string ModVersion = "1.0.3";

        internal static ManualLogSource Log = null!;
        internal static ConfigEntry<bool> ServerConfigLocked = null!;
        internal static ConfigEntry<bool> Enabled = null!;
        internal static ConfigEntry<float> BoundsPadding = null!;
        internal static ConfigEntry<bool> DebugLogging = null!;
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

            Enabled = ConfigEntry("General", "Enabled", true,
                "Enable all stale water/tar state protections. Disable to pass vanilla liquid behavior through.");
            BoundsPadding = ConfigEntry("General", "BoundsPadding", 0.75f,
                "Meters added to liquid source and target bounds while validating stale water/tar state. Raise slightly if legitimate shallow liquid is rejected.");
            DebugLogging = ConfigEntry("Debug", "DebugLogging", false,
                "Log rejected liquid updates and purged stale entries. Keep disabled during normal play.", synchronizedSetting: false);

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
        private const float ActualOverlapPadding = 0.35f;
        private const float PlayerRecoveryProbeInterval = 0.5f;
        private const float RejectedLogInterval = 1f;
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
        private static readonly MethodInfo? LiquidSurfaceGetLiquidType = AccessTools.Method(typeof(LiquidSurface), "GetLiquidType");

        private static int _waterVolumeMask;
        private static float _nextPlayerRecoveryProbeTime;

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

            if (!LiquidStuckFixPlugin.Enabled.Value)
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
                shouldClearTarget = !HasActualLiquidOverlap(target, type);
                LogRejectedLiquidLevel(target, level, type, liquidObj, RejectReason.SourceNoLongerOverlapsTarget);
                return true;
            }

            return false;
        }

        internal static void RecoverLocalPlayerLiquidState(Character character)
        {
            if (!LiquidStuckFixPlugin.Enabled.Value || IsUnityNull(character) || !(character is Player player))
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

            ClearCharacter(player, LiquidType.All, resetCounter: true, forceStopSwimming: true);
            DebugLog($"Recovered stale local player liquid state: {SafeName(player)}");
        }

        internal static void PurgeStaleEntries(Component source, LiquidType sourceType)
        {
            if (!LiquidStuckFixPlugin.Enabled.Value || IsUnityNull(source))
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
            if (!LiquidStuckFixPlugin.Enabled.Value)
            {
                return true;
            }

            int[]? counters = GetLiquidCounters(target);
            int index = (int)type;
            if (counters == null || index < 0 || index >= counters.Length)
            {
                return true;
            }

            counters[index] = Math.Max(0, counters[index]) + 1;
            result = counters[index];
            return false;
        }

        internal static bool SafeDecrement(object target, LiquidType type, ref int result)
        {
            if (!LiquidStuckFixPlugin.Enabled.Value)
            {
                return true;
            }

            int[]? counters = GetLiquidCounters(target);
            int index = (int)type;
            if (counters == null || index < 0 || index >= counters.Length)
            {
                return true;
            }

            counters[index] = Math.Max(0, counters[index] - 1);
            result = counters[index];
            return false;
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
            else if (target is IWaterInteractable interactable)
            {
                SetInteractableLiquidLevel(interactable, NoLiquidLevel, type, null);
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
            float padding = GetBoundsPadding();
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
            if (!TryGetExpandedSourceBounds(source, out Bounds bounds))
            {
                return true;
            }

            bounds.Expand(GetBoundsPadding() * 2f);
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

            return LiquidType.Tar;
        }

        internal static LiquidType GetSourceLiquidTypeOrDefault(Component source, LiquidType fallback)
        {
            return TryGetSourceLiquidType(source) ?? fallback;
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

        private static void SetInteractableLiquidLevel(IWaterInteractable interactable, float level, LiquidType type, Component? source)
        {
            try
            {
                interactable.SetLiquidLevel(level, type, source);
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

            if (LastRejectLogTimes.Count > 2048)
            {
                LastRejectLogTimes.Clear();
            }

            RejectLogKey key = new RejectLogKey(target, liquidObj, type, reason);
            float now = Time.realtimeSinceStartup;
            if (LastRejectLogTimes.TryGetValue(key, out float last) && now - last < RejectedLogInterval)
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
                LiquidType type = LiquidGuard.GetSourceLiquidTypeOrDefault(__instance, LiquidType.Tar);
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
        private static void Prefix(Player __instance)
        {
            if (!LiquidStuckFixPlugin.Enabled.Value)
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
