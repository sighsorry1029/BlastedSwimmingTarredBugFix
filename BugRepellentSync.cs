using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

/// <summary>Publishes only the local player's actual pheromone-flee targets for remote AI checks.</summary>
internal static class BugRepellentSync
{
    // One replaceable value prevents abandoned target keys or increment/decrement drift.
    internal const string StateKey = "sighsorry.blastedswimmingtarredbugfix.PheromoneFlee.v1";
    internal static readonly int StateHash = StateKey.GetStableHashCode();
    private const string Format = "1;";
    private const int MaxTargets = 64;
    private const int MaxPayload = 8192;
    private static readonly List<string> Current = new();
    private static readonly List<string> Published = new();
    private static readonly List<TargetEntry> Targets = new();
    private static readonly StringBuilder Builder = new();
    private static readonly Comparison<string> CompareNames = string.CompareOrdinal;
    private static AccessTools.FieldRef<Character, ZNetView> _characterView = null!;
    private static Player? _player;
    private static SEMan? _seman;
    private static ZNetView? _view;
    private static ZDO? _zdo;
    private static ZDOID _uid;
    private static string _payload = string.Empty;
    private static bool _enabled, _reconciling, _warned;

    // The runtime adapter always uses Unity's original component lookup. Keeping
    // it typed lets the original-Mono fixture substitute only that native call.
    private static Func<GameObject, Character?> _targetCharacter = ResolveTarget;

    private sealed class TargetEntry
    {
        internal GameObject Prefab = null!;
        internal Character? Character;
        internal bool Used;
    }

    internal static bool TryInstall(Harmony harmony)
    {
        if (_enabled) return true;
        try
        {
            RequireField(typeof(SEMan), "m_character", typeof(Character));
            RequireField(typeof(SEMan), "m_nview", typeof(ZNetView));
            RequireField(typeof(Character), "m_nview", typeof(ZNetView));
            RequireField(typeof(BaseAI), "m_character", typeof(Character));
            RequireField(typeof(SE_Stats), nameof(SE_Stats.m_pheromoneTarget), typeof(GameObject));
            RequireField(typeof(SE_Stats), nameof(SE_Stats.m_pheromoneFlee), typeof(bool));
            RequireMethod(typeof(SEMan), nameof(SEMan.GetStatusEffects), typeof(List<StatusEffect>));
            _characterView = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");

            MethodInfo finish = AccessTools.DeclaredMethod(typeof(BugRepellentSync), nameof(AfterMutation));
            foreach (MethodInfo method in new[]
            {
                RequireMethod(typeof(SEMan), nameof(SEMan.Update), typeof(void), typeof(ZDO), typeof(float)),
                RequireMethod(typeof(SEMan), nameof(SEMan.AddStatusEffect), typeof(StatusEffect),
                    typeof(StatusEffect), typeof(bool), typeof(int), typeof(float), typeof(short)),
                RequireMethod(typeof(SEMan), nameof(SEMan.AddStatusEffect), typeof(StatusEffect),
                    typeof(int), typeof(bool), typeof(int), typeof(float), typeof(short)),
                RequireMethod(typeof(SEMan), nameof(SEMan.RemoveStatusEffect), typeof(bool), typeof(int), typeof(bool)),
                RequireMethod(typeof(SEMan), nameof(SEMan.RemoveAllStatusEffects), typeof(void), typeof(bool))
            })
                harmony.Patch(method, finalizer: new HarmonyMethod(finish) { priority = Priority.Last });

            harmony.Patch(RequireMethod(typeof(SEMan), nameof(SEMan.OnDestroy), typeof(void)),
                prefix: new HarmonyMethod(typeof(BugRepellentSync), nameof(BeforeEffectsDestroyed)));
            harmony.Patch(RequireMethod(typeof(Player), "OnDestroy", typeof(void)),
                prefix: new HarmonyMethod(typeof(BugRepellentSync), nameof(BeforePlayerDestroyed)));
            harmony.Patch(RequireMethod(typeof(ZNetScene), "OnDestroy", typeof(void)),
                prefix: new HarmonyMethod(typeof(BugRepellentSync), nameof(BeforeSceneDestroyed)));
            harmony.Patch(RequireMethod(typeof(MonsterAI), "PheromoneFleeCheck", typeof(bool), typeof(Character)),
                postfix: new HarmonyMethod(typeof(BugRepellentSync), nameof(AfterFleeCheck)) { priority = Priority.Last });

            _warned = false;
            _enabled = true;
            LiquidStuckFixPlugin.Log.LogInfo("Installed remote bug-repellent state correction (local-player authority, change-only ZDO writes).");
            return true;
        }
        catch (Exception ex)
        {
            Stop();
            try { harmony.UnpatchSelf(); }
            catch (Exception cleanup) { LiquidStuckFixPlugin.Log.LogWarning("Bug repellent rollback failed: " + cleanup.Message); }
            LiquidStuckFixPlugin.Log.LogWarning("Skipped bug repellent correction: " + ex.Message);
            return false;
        }
    }

    internal static void Stop()
    {
        _enabled = false;
        try { ClearPublishedSource(); }
        catch (Exception ex) { WarnOnce(ex); }
        finally { ResetSource(); }
    }

    private static MethodInfo RequireMethod(Type type, string name, Type result, params Type[] arguments)
    {
        MethodInfo method = AccessTools.DeclaredMethod(type, name, arguments);
        if (method == null || method.IsStatic || method.ReturnType != result)
            throw new InvalidOperationException(type.Name + "." + name + " contract is unavailable.");
        return method;
    }

    private static void RequireField(Type type, string name, Type value)
    {
        FieldInfo field = AccessTools.DeclaredField(type, name);
        if (field == null || field.IsStatic || field.FieldType != value)
            throw new InvalidOperationException(type.Name + "." + name + " contract is unavailable.");
    }

    // A finalizer observes the real list after success OR failure, and returns
    // exactly the original exception. No effect is added, stopped or removed here.
    private static Exception? AfterMutation(SEMan __instance, Character ___m_character,
        ZNetView ___m_nview, Exception? __exception)
    {
        if (_enabled && !_reconciling && ReferenceEquals(___m_character, Player.m_localPlayer))
        {
            try { Reconcile(__instance, ___m_character, ___m_nview); }
            catch (Exception ex) { DisableAfterFailure(ex); }
        }
        return __exception;
    }

    private static void BeforeEffectsDestroyed(SEMan __instance)
    {
        if (_enabled && ReferenceEquals(__instance, _seman)) ClearAndForget();
    }

    private static void BeforePlayerDestroyed(Player __instance)
    {
        if (_enabled && ReferenceEquals(__instance, _player)) ClearAndForget();
    }

    private static void BeforeSceneDestroyed()
    {
        if (_enabled) ClearAndForget();
    }

    private static void ClearAndForget()
    {
        try { ClearPublishedSource(); }
        catch (Exception ex) { DisableAfterFailure(ex); }
        finally { ResetSource(); }
    }

    private static void Reconcile(SEMan seman, Character character, ZNetView view)
    {
        // A peer acquiring somebody else's Player ZDO does not acquire their
        // local SEMan. Its empty replica must never erase that player's state.
        if (!(character is Player player) || !ReferenceEquals(player, Player.m_localPlayer) ||
            !player || !view || !view.IsValid() || !view.IsOwner()) return;
        ZDO zdo = view.GetZDO();
        if (zdo == null || zdo.m_uid == ZDOID.None) return;

        _reconciling = true;
        try
        {
            if (!ReferenceEquals(player, _player) || !ReferenceEquals(seman, _seman) ||
                !ReferenceEquals(view, _view) || !ReferenceEquals(zdo, _zdo) || zdo.m_uid != _uid)
            {
                ClearPublishedSource();
                ResetSource();
                _player = player; _seman = seman; _view = view; _zdo = zdo; _uid = zdo.m_uid;
            }

            Current.Clear();
            foreach (TargetEntry entry in Targets) entry.Used = false;
            List<StatusEffect> effects = seman.GetStatusEffects();
            for (int i = 0; i < effects.Count; i++)
            {
                if (!(effects[i] is SE_Stats effect) || !effect.m_pheromoneFlee || !effect.m_pheromoneTarget) continue;
                Character? target = TargetFor(effect.m_pheromoneTarget);
                if (!target) continue;
                string name = target!.m_name;
                if (name == null || Current.Contains(name)) continue;
                if (Current.Count == MaxTargets || name.Length > MaxPayload)
                    throw new InvalidOperationException("Bug repellent target set exceeds the bounded wire format.");
                Current.Add(name);
            }
            for (int i = Targets.Count - 1; i >= 0; i--)
                if (!Targets[i].Used) Targets.RemoveAt(i);

            Current.Sort(CompareNames);
            if (!SameTargets())
            {
                _payload = Encode(Current);
                Published.Clear();
                Published.AddRange(Current);
            }
            // Check stored truth even if our local set did not change: ownership
            // loss/reacquisition or another source may have changed this ZDO.
            if (!string.Equals(zdo.GetString(StateHash), _payload, StringComparison.Ordinal))
                zdo.Set(StateHash, _payload);
        }
        finally { _reconciling = false; }
    }

    private static bool SameTargets()
    {
        if (Current.Count != Published.Count) return false;
        for (int i = 0; i < Current.Count; i++)
            if (!string.Equals(Current[i], Published[i], StringComparison.Ordinal)) return false;
        return true;
    }

    private static Character? ResolveTarget(GameObject prefab) => prefab.GetComponent<Character>();

    private static Character? TargetFor(GameObject prefab)
    {
        foreach (TargetEntry entry in Targets)
        {
            if (!ReferenceEquals(entry.Prefab, prefab)) continue;
            entry.Used = true;
            // Replacing/destroying a cached component resumes the native lookup.
            if (!entry.Character) entry.Character = _targetCharacter(prefab);
            return entry.Character;
        }
        if (Targets.Count >= MaxTargets)
        {
            // Previously active targets may disappear together. Reuse an unused
            // slot instead of treating a full old cache as a full current set.
            int unused = Targets.FindIndex(entry => !entry.Used);
            if (unused < 0) throw new InvalidOperationException("Bug repellent prefab cache exceeds its bound.");
            Targets.RemoveAt(unused);
        }
        var added = new TargetEntry { Prefab = prefab, Character = _targetCharacter(prefab), Used = true };
        Targets.Add(added);
        return added.Character;
    }

    private static string Encode(List<string> names)
    {
        if (names.Count == 0) return string.Empty;
        Builder.Clear();
        Builder.Append(Format);
        foreach (string name in names)
        {
            Builder.Append(name.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(name);
            if (Builder.Length > MaxPayload)
                throw new InvalidOperationException("Bug repellent state exceeds the bounded wire format.");
        }
        return Builder.ToString();
    }

    internal static bool ContainsTarget(string? payload, string? name)
    {
        if (payload == null || name == null || payload.Length < Format.Length || payload.Length > MaxPayload ||
            !payload.StartsWith(Format, StringComparison.Ordinal)) return false;
        bool matched = false;
        int at = Format.Length, count = 0;
        while (at < payload.Length)
        {
            if (++count > MaxTargets) return false;
            int length = 0, digits = 0;
            while (at < payload.Length && payload[at] >= '0' && payload[at] <= '9')
            {
                if (++digits > 4) return false;
                length = length * 10 + payload[at++] - '0';
            }
            if (digits == 0 || at == payload.Length || payload[at++] != ':' || length > payload.Length - at)
                return false;
            if (name.Length == length && string.CompareOrdinal(payload, at, name, 0, length) == 0) matched = true;
            at += length;
        }
        // Validate the entire payload, including any tail after a matching entry.
        return matched;
    }

    private static void AfterFleeCheck(Character target, Character ___m_character, bool __runOriginal, ref bool __result)
    {
        if (!_enabled || !__runOriginal || __result || !(target is Player player) ||
            ReferenceEquals(player, Player.m_localPlayer)) return;
        try
        {
            if (!player || !___m_character) return;
            ZNetView view = _characterView(player);
            if (!view || !view.IsValid()) return;
            ZDO zdo = view.GetZDO();
            if (zdo != null && zdo.m_uid != ZDOID.None)
                __result = ContainsTarget(zdo.GetString(StateHash), ___m_character.m_name);
        }
        catch (Exception ex) { DisableAfterFailure(ex); }
    }

    private static void ClearPublishedSource()
    {
        // ZDO instances are pooled. A captured object reference alone is not an
        // identity check, and view replacement must not clear the replacement.
        if (_player && _view && _zdo != null && _zdo.m_uid == _uid && _uid != ZDOID.None &&
            ReferenceEquals(_characterView(_player!), _view) &&
            ReferenceEquals(_view!.GetZDO(), _zdo) && _view.IsValid() && _view.IsOwner() &&
            _zdo.GetString(StateHash).Length != 0)
            _zdo.Set(StateHash, string.Empty);
    }

    private static void ResetSource()
    {
        _player = null; _seman = null; _view = null; _zdo = null; _uid = ZDOID.None;
        _payload = string.Empty;
        Current.Clear(); Published.Clear(); Targets.Clear(); Builder.Clear();
    }

    private static void DisableAfterFailure(Exception ex)
    {
        _enabled = false;
        try { ClearPublishedSource(); }
        catch { /* Preserve the original game call/exception even if cleanup is unavailable. */ }
        finally { ResetSource(); }
        WarnOnce(ex);
    }

    private static void WarnOnce(Exception ex)
    {
        if (_warned) return;
        _warned = true;
        LiquidStuckFixPlugin.Log.LogWarning("Bug repellent correction stopped for this session: " + ex.Message);
    }
}
