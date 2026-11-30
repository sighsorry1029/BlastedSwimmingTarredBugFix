using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

// A MaterialPropertyBlock cannot enumerate its keys. Only trust a block we observed
// MaterialMan writing from its complete property dictionary. Direct writes revoke that evidence.
internal static class BuildingMaterialOverrides
{
    internal readonly record struct Values
    {
        internal readonly float? Snow;
        internal readonly Vector4? UV;
        internal Values(float? snow, Vector4? uv) => (Snow, UV) = (snow, uv);

        internal void Apply(MaterialPropertyBlock block)
        {
            block.Clear();
            if (Snow.HasValue) block.SetFloat(SnowId, Snow.Value);
            if (UV.HasValue) block.SetVector(UvId, UV.Value);
        }
    }

    private sealed class Entry
    {
        internal Values Values;
        internal float StableAfter;
    }

    private static readonly int SnowId = Shader.PropertyToID("_SnowLevel");
    private static readonly int UvId = Shader.PropertyToID("_UVOffset");
    // IDictionary boxes integer keys on lookup.
    private static readonly object SnowKey = SnowId, UvKey = UvId;
    private static ConditionalWeakTable<Renderer, Entry> _observed = new();
    [ThreadStatic] private static (MaterialPropertyBlock? Block, bool Snow, bool UV) _write;
    private static PatchInfo? _container, _setter, _publicSetter;
    private static string? _owner;

    internal static void Install(Harmony hooks, MethodInfo update)
    {
        var owner = typeof(BuildingMaterialOverrides);
        var props = AccessTools.DeclaredField(update.DeclaringType, "m_shaderProperties");
        var buffer = AccessTools.DeclaredField(update.DeclaringType, "m_propertyBlock");
        var setter = AccessTools.DeclaredMethod(typeof(Renderer), "Internal_SetPropertyBlock", new[] { typeof(MaterialPropertyBlock) });
        var publicSetter = AccessTools.DeclaredMethod(typeof(Renderer), nameof(Renderer.SetPropertyBlock), new[] { typeof(MaterialPropertyBlock) });
        if (props == null || !typeof(IDictionary).IsAssignableFrom(props.FieldType) ||
            buffer?.FieldType != typeof(MaterialPropertyBlock) || setter == null || publicSetter == null) return;
        try
        {
            hooks.Patch(setter, postfix: new HarmonyMethod(owner, nameof(BlockWritten)));
            hooks.Patch(update, prefix: new HarmonyMethod(owner, nameof(BeginWrite)), finalizer: new HarmonyMethod(owner, nameof(EndWrite)));
            _container = PatchManager.ToPatchInfo(update);
            _setter = PatchManager.ToPatchInfo(setter);
            _publicSetter = PatchManager.ToPatchInfo(publicSetter);
            _owner = hooks.Id;
        }
        catch (Exception error)
        {
            Clear();
            LiquidStuckFixPlugin.Log.LogWarning($"Keeping material overrides on original building renderers: {error.Message}");
        }
    }

    // These live arrays include hooks registered after enabling the feature. An additional
    // writer may introduce keys absent from MaterialMan's dictionary.
    private static bool KnownWritePath() =>
        _container is { prefixes.Length: 1, postfixes.Length: 1, finalizers.Length: 1, transpilers.Length: 0, ilmanipulators.Length: 0 } &&
        _setter is { prefixes.Length: 0, postfixes.Length: 1, finalizers.Length: 0, transpilers.Length: 0, ilmanipulators.Length: 0 } &&
        _publicSetter is { prefixes.Length: 0, postfixes.Length: 0, finalizers.Length: 0, transpilers.Length: 0, ilmanipulators.Length: 0 } &&
        _container.prefixes[0].owner == _owner && _container.postfixes[0].owner == _owner &&
        _container.finalizers[0].owner == _owner && _setter.postfixes[0].owner == _owner;

    private static void BeginWrite(IDictionary ___m_shaderProperties, MaterialPropertyBlock ___m_propertyBlock,
        out (MaterialPropertyBlock?, bool, bool) __state)
    {
        __state = _write;
        _write = default;
        int count = ___m_shaderProperties.Count;
        if (count is < 1 or > 2 || !KnownWritePath()) return;
        bool snow = ___m_shaderProperties.Contains(SnowKey), uv = ___m_shaderProperties.Contains(UvKey);
        if ((snow ? 1 : 0) + (uv ? 1 : 0) == count)
            _write = (___m_propertyBlock, snow, uv);
    }

    private static void EndWrite((MaterialPropertyBlock?, bool, bool) __state) => _write = __state;

    private static void BlockWritten(Renderer __instance, MaterialPropertyBlock? __0)
    {
        if (__0 == null || !ReferenceEquals(__0, _write.Block) ||
            (_write.Snow && !__0.HasFloat(SnowId)) || (_write.UV && !__0.HasVector(UvId)))
        {
            _observed.Remove(__instance);
            return;
        }
        var values = new Values(_write.Snow ? __0.GetFloat(SnowId) : null, _write.UV ? __0.GetVector(UvId) : null);
        if (values.Snow is float snow && !(snow >= 0f && snow <= 1f) ||
            values.UV is Vector4 uv && !(float.IsFinite(uv.x) && float.IsFinite(uv.y) && float.IsFinite(uv.z) && float.IsFinite(uv.w)))
        {
            _observed.Remove(__instance);
            return;
        }
        var entry = _observed.GetOrCreateValue(__instance);
        if (entry.Values == values) return;
        // Rapid weather changes render natively until successive writes settle.
        if (entry.Values != default) entry.StableAfter = Time.unscaledTime + 1f;
        entry.Values = values;
    }

    internal static bool TryRead(Renderer renderer, ref MaterialPropertyBlock? scratch, List<Material> materials, out Values values, bool materialsAlreadyRead = false)
    {
        values = default;
        if (!renderer.HasPropertyBlock()) return true;
        scratch ??= new MaterialPropertyBlock();
        renderer.GetPropertyBlock(scratch);
        if (!scratch.isEmpty)
        {
            if (!_observed.TryGetValue(renderer, out var entry) || !KnownWritePath() || Time.unscaledTime < entry.StableAfter) return false;
            values = entry.Values;
            if (values.Snow.HasValue && (!scratch.HasFloat(SnowId) || scratch.GetFloat(SnowId) != values.Snow.Value) ||
                values.UV.HasValue && (!scratch.HasVector(UvId) || !scratch.GetVector(UvId).Equals(values.UV.Value))) return false;
        }
        // Synchronous source selection and validation already read the current material slots.
        if (!materialsAlreadyRead) renderer.GetSharedMaterials(materials);
        if (materials.Count == 0) return false;
        for (int i = 0; i < materials.Count; i++)
        {
            renderer.GetPropertyBlock(scratch, i);
            if (!scratch.isEmpty) return false;
        }
        return true;
    }

    internal static void Clear()
    {
        _observed = new();
        _write = default;
        _container = _setter = _publicSetter = null;
        _owner = null;
    }
}
