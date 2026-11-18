using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BlastedSwimmingTarredBugFix;

internal static class CraftingTabSound
{
    internal const string StandaloneGuid = "sighsorry.CraftingTabSoundFix";
    private static readonly List<KeyValuePair<MethodBase, MethodInfo>> Installed = new();
    private static Harmony? _harmony;
    internal static bool Active;
    [ThreadStatic] internal static Click? Current;

    // These references live only until Button.Press returns, including exceptions.
    internal sealed class Click
    {
        internal readonly Button Button;
        internal InventoryGui? Tab;
        internal ButtonSfx? Sound;
        private List<KeyValuePair<GameObject, GameObject>>? _created;
        internal Click(Button button) => Button = button;

        internal void Record(EffectList.EffectData[] entries, int variant, GameObject[] created)
        {
            int count = 0;
            foreach (var entry in entries)
            {
                if (entry == null) return;
                if (Selected(entry, variant)) count++;
            }
            // A foreign replacement of Create may not preserve the native mapping.
            // Do not suppress anything if the expected result shape is missing.
            if (count != created.Length) return;
            int index = 0;
            foreach (var entry in entries)
            {
                if (!Selected(entry, variant)) continue;
                var clone = created[index++];
                if (ReferenceEquals(entry.m_prefab, null) || ReferenceEquals(clone, null)) continue;
                (_created ??= new()).Add(new(entry.m_prefab, clone));
            }
        }

        private static bool Selected(EffectList.EffectData entry, int variant) =>
            entry.m_enabled && (variant < 0 || entry.m_variant < 0 || entry.m_variant == variant);

        internal GameObject? Find(GameObject prefab, ButtonSfx source)
        {
            if (!ReferenceEquals(Sound, source) || ReferenceEquals(source, null) || _created == null) return null;
            foreach (var pair in _created)
                if (ReferenceEquals(pair.Key, prefab)) return pair.Value;
            return null;
        }
    }

    internal readonly struct PressState
    {
        internal readonly Click? Previous;
        internal readonly bool Entered;
        internal PressState(Click? previous) { Previous = previous; Entered = true; }
    }
    internal readonly struct TabState
    {
        internal readonly Click? Click;
        internal readonly InventoryGui? Previous;
        internal TabState(Click? click) { Click = click; Previous = click?.Tab; }
    }
    internal readonly struct SoundState
    {
        internal readonly Click? Click;
        internal readonly ButtonSfx? Previous;
        internal SoundState(Click? click) { Click = click; Previous = click?.Sound; }
    }

    // Run from the plugin's Start. Chainloader already knows all loaded plugins,
    // including a standalone fix whose own Start has not installed its hooks yet.
    internal static bool TryInstall(Harmony harmony)
    {
        if (Active) return true;
        try
        {
            if (Application.isBatchMode ||
                SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null ||
                (ZNet.instance != null && ZNet.instance.IsDedicated())) return false;
            MethodInfo[] targets = Targets();
            if (Chainloader.PluginInfos.ContainsKey(StandaloneGuid) ||
                targets.Any(target => Harmony.GetPatchInfo(target)?.Owners.Contains(StandaloneGuid) == true))
            {
                LiquidStuckFixPlugin.Log.LogInfo("Crafting tab sound fix is provided by the standalone plugin; Blasted yields this module.");
                return false;
            }
            _harmony = harmony;
            Install(harmony, targets);
            Active = true;
            LiquidStuckFixPlugin.Log.LogInfo("Installed crafting tab sound fix (client only).");
            return true;
        }
        catch (Exception error)
        {
            Stop();
            LiquidStuckFixPlugin.Log.LogWarning("Crafting tab sound fix could not verify/install its hooks; original sounds retained. " + error);
            return false;
        }
    }

    internal static void Stop()
    {
        Active = false;
        Current = null;
        if (_harmony != null)
        {
            // Do not unpatch another feature even if a caller reuses its owner ID.
            for (int i = Installed.Count - 1; i >= 0; --i)
            {
                var patch = Installed[i];
                try { _harmony.Unpatch(patch.Key, patch.Value); }
                catch (Exception error)
                {
                    LiquidStuckFixPlugin.Log.LogWarning("Crafting tab sound hook cleanup failed: " + error.Message);
                }
            }
        }
        Installed.Clear();
        _harmony = null;
    }

    internal static MethodInfo Require(Type type, string name, params Type[] parameters)
    {
        var method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.DeclaredOnly, null, parameters, null);
        if (method == null || method.ReturnType != typeof(void)) throw new MissingMethodException(type.FullName, name);
        return method;
    }

    private static MethodInfo[] Targets()
    {
        var buttonField = typeof(ButtonSfx).GetField("m_button", BindingFlags.Instance | BindingFlags.NonPublic);
        if (buttonField?.FieldType != typeof(Button)) throw new MissingFieldException("ButtonSfx", "m_button");
        return new[] {
            Require(typeof(Button), "Press"),
            Require(typeof(InventoryGui), "OnTabCraftPressed"),
            Require(typeof(InventoryGui), "OnTabUpgradePressed"),
            Require(typeof(ButtonSfx), "OnClick"),
            Require(typeof(InventoryGui), "SetActiveGroup", typeof(int), typeof(bool)),
            Require(typeof(ButtonSfx), "PlaySfx", typeof(GameObject), typeof(GameObject))
        };
    }

    private static void Install(Harmony harmony, MethodInfo[] targets)
    {
        Hook(harmony, targets[0], nameof(PressEnter), nameof(PressExit));
        Hook(harmony, targets[1], nameof(TabEnter), nameof(TabExit));
        Hook(harmony, targets[2], nameof(TabEnter), nameof(TabExit));
        Hook(harmony, targets[3], nameof(SoundEnter), nameof(SoundExit));
        Rewrite(harmony, targets[4], nameof(CraftingTabSoundRewrites.Group));
        Rewrite(harmony, targets[5], nameof(CraftingTabSoundRewrites.ButtonSound));
    }

    private static void Hook(Harmony harmony, MethodInfo target, string prefix, string finalizer)
    {
        Installed.Add(new(target, AccessTools.Method(typeof(CraftingTabSound), prefix)));
        Installed.Add(new(target, AccessTools.Method(typeof(CraftingTabSound), finalizer)));
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(CraftingTabSound), prefix) { priority = Priority.First },
            finalizer: new HarmonyMethod(typeof(CraftingTabSound), finalizer) { priority = Priority.Last });
    }

    private static void Rewrite(Harmony harmony, MethodInfo target, string transpiler)
    {
        MethodInfo method = AccessTools.Method(typeof(CraftingTabSoundRewrites), transpiler);
        Installed.Add(new(target, method));
        harmony.Patch(target, transpiler: new HarmonyMethod(method));
    }

    internal static void PressEnter(Button __instance, out PressState __state)
    {
        __state = new PressState(Current);
        Current = Active ? new Click(__instance) : null;
    }
    internal static Exception? PressExit(Exception? __exception, PressState __state)
    {
        // Another prefix can stop a nested Press before our prefix ever runs.
        if (__state.Entered) Current = __state.Previous;
        return __exception;
    }
    internal static void TabEnter(InventoryGui __instance, out TabState __state)
    {
        __state = new TabState(Current);
        if (Current != null) Current.Tab = __instance;
    }
    internal static Exception? TabExit(Exception? __exception, TabState __state)
    {
        if (__state.Click != null) __state.Click.Tab = __state.Previous;
        return __exception;
    }
    internal static void SoundEnter(ButtonSfx __instance, Button ___m_button, out SoundState __state)
    {
        __state = new SoundState(Current);
        if (Current != null) Current.Sound = ReferenceEquals(Current.Button, ___m_button) ? __instance : null;
    }
    internal static Exception? SoundExit(Exception? __exception, SoundState __state)
    {
        if (__state.Click != null) __state.Click.Sound = __state.Previous;
        return __exception;
    }

    internal static GameObject[] CreateGroupEffects(EffectList effects, Vector3 position, Quaternion rotation,
        Transform parent, float scale, int variant, ZDOID exclusivePlayer, InventoryGui gui)
    {
        var created = effects.Create(position, rotation, parent, scale, variant, exclusivePlayer);
        var click = Current;
        if (Active && click != null && ReferenceEquals(click.Tab, gui) &&
            ReferenceEquals(effects, gui.m_setActiveGroupEffects) && effects.m_effectPrefabs != null && created != null)
            click.Record(effects.m_effectPrefabs, variant, created);
        return created!; // Preserve a foreign Create patch's null result unchanged.
    }

    internal static GameObject CreateButtonEffect(GameObject prefab, ButtonSfx source)
    {
        var existing = Active ? Current?.Find(prefab, source) : null;
        // Return the already-created effect; PlaySfx still runs its original timer
        // checks and resets. Never defer sound based on a predicted future callback.
        return existing ? existing : Object.Instantiate(prefab);
    }
}
