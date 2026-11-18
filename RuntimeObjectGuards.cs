using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Valheim.SettingsGui;

namespace BlastedSwimmingTarredBugFix;

/// <summary>Small lifetime guards. No world scans, new timers, saved values or per-instance caches.</summary>
internal static class RuntimeObjectGuards
{
    private static readonly List<(MethodBase Target, MethodInfo Patch)> Installed = new();
    private static readonly Predicate<Character> RemovedCharacter = character => character == null;
    private static Harmony? _harmony;
    private static MethodInfo? _graphicsUpdate;
    private static bool _running;
    private static bool _effectAreas, _settings, _signs, _unlockSummary;

    internal static void Install(Harmony harmony)
    {
        if (_running) return;
        _harmony = harmony;
        _running = true;
        InstallFeature("EffectArea removed characters", () =>
        {
            MethodInfo target = Method(typeof(EffectArea), "CustomFixedUpdate", typeof(float));
            FieldInfo characters = Field(typeof(EffectArea), "m_collidedWithCharacter", typeof(List<Character>));
            FieldInfo collisions = Field(typeof(EffectArea), "m_collisions", typeof(int));
            List<CodeInstruction> body = PatchProcessor.GetOriginalInstructions(target);
            Require(body.Any(c => c.LoadsField(characters)) && body.Any(c => c.LoadsField(collisions)) &&
                body.Any(c => c.Calls(Method(typeof(Character), "GetSEMan"))),
                "EffectArea no longer uses the expected character collision list.");
            Patch(target, nameof(EffectAreaPrefix));
        }, () => _effectAreas = true);
        InstallFeature("Settings graphics event cleanup", () =>
        {
            MethodInfo target = Method(typeof(Settings), "OnDestroy");
            Field(typeof(Settings), "SettingsTabs", typeof(List<ISettingsTab>));
            _graphicsUpdate = Method(typeof(GraphicsSettings), "UpdateUI");
            Require(_graphicsUpdate.ReturnType == typeof(void) && !_graphicsUpdate.IsStatic,
                "GraphicsSettings.UpdateUI is not an instance Action.");
            EventInfo evt = typeof(GraphicsSettingsManager).GetEvent("GraphicsSettingsChanged")
                ?? throw new MissingMemberException("GraphicsSettingsManager.GraphicsSettingsChanged");
            Require(evt.EventHandlerType == typeof(Action) && evt.GetRemoveMethod() is { IsStatic: true },
                "Graphics settings event removal contract changed.");
            List<CodeInstruction> subscribe = PatchProcessor.GetOriginalInstructions(Method(typeof(GraphicsSettings), "SubscribeEvents"));
            List<CodeInstruction> unsubscribe = PatchProcessor.GetOriginalInstructions(Method(typeof(GraphicsSettings), "UnsubscribeEvents"));
            Require(subscribe.Count(c => c.opcode == OpCodes.Ldftn && Equals(c.operand, _graphicsUpdate)) == 1 &&
                subscribe.Count(c => c.Calls(evt.GetAddMethod())) == 1 &&
                unsubscribe.Count(c => c.opcode == OpCodes.Ldftn && Equals(c.operand, _graphicsUpdate)) == 1 &&
                unsubscribe.Count(c => c.Calls(evt.GetRemoveMethod())) == 1,
                "Graphics settings no longer subscribe the expected exact handler.");
            Patch(target, nameof(SettingsDestroyPrefix));
        }, () => _settings = true);
        InstallFeature("Sign teardown guard", () =>
        {
            MethodInfo target = Method(typeof(Sign), "UpdateText");
            FieldInfo view = Field(typeof(Sign), "m_nview", typeof(ZNetView));
            List<CodeInstruction> body = PatchProcessor.GetOriginalInstructions(target);
            Require(body.Any(c => c.LoadsField(view)) && body.Any(c => c.Calls(Method(typeof(ZNetView), "GetZDO"))),
                "Sign text update no longer reads its cached ZNetView.");
            Patch(target, nameof(SignPrefix));
        }, () => _signs = true);
        InstallFeature("Unlock summary player lifetime", () =>
        {
            Field(typeof(MessageHud), "m_unlockMsgCount", typeof(int));
            Field(typeof(Player), "m_localPlayer", typeof(Player));
            Patch(Method(typeof(MessageHud), "UpdateUnlockMsg", typeof(float)), nameof(UnlockTranspile), transpiler: true);
        }, () => _unlockSummary = true);
    }

    internal static void Stop()
    {
        _running = false;
        _effectAreas = _settings = _signs = _unlockSummary = false;
        RollBack(0);
        _graphicsUpdate = null;
        if (Installed.Count == 0) _harmony = null;
    }

    private static void InstallFeature(string name, Action install, Action activate)
    {
        int first = Installed.Count;
        try
        {
            install();
            activate();
            LiquidStuckFixPlugin.Log.LogInfo("Installed runtime lifetime guard: " + name + ".");
        }
        catch (Exception exception)
        {
            RollBack(first);
            LiquidStuckFixPlugin.Log.LogWarning($"Runtime lifetime guard skipped ({name}): {exception.Message}");
        }
    }

    private static void RollBack(int first)
    {
        for (int i = Installed.Count - 1; i >= first; --i)
        {
            var hook = Installed[i];
            try
            {
                _harmony!.Unpatch(hook.Target, hook.Patch);
                Installed.RemoveAt(i);
            }
            catch (Exception exception)
            {
                LiquidStuckFixPlugin.Log.LogError("Could not remove runtime lifetime guard: " + exception.Message);
            }
        }
    }

    private static void Patch(MethodInfo target, string name, bool transpiler = false)
    {
        MethodInfo patch = Method(typeof(RuntimeObjectGuards), name);
        Installed.Add((target, patch));
        HarmonyMethod hook = new(patch) { priority = Priority.Last };
        if (transpiler) _harmony!.Patch(target, transpiler: hook);
        else _harmony!.Patch(target, prefix: hook);
    }

    private static MethodInfo Method(Type type, string name, params Type[] arguments) =>
        (arguments.Length == 0 ? AccessTools.DeclaredMethod(type, name) : AccessTools.DeclaredMethod(type, name, arguments))
        ?? throw new MissingMethodException(type.FullName, name);

    private static FieldInfo Field(Type type, string name, Type expected)
    {
        FieldInfo field = AccessTools.DeclaredField(type, name) ?? throw new MissingFieldException(type.FullName, name);
        Require(field.FieldType == expected, type.Name + "." + name + " changed type.");
        return field;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void EffectAreaPrefix(List<Character> ___m_collidedWithCharacter, int ___m_collisions, bool __runOriginal)
    {
        if (!_effectAreas || !__runOriginal || ___m_collisions <= 0 || ___m_collidedWithCharacter == null) return;
        // This is the collider enter/exit count, not the number of characters. Never decrement it here.
        ___m_collidedWithCharacter.RemoveAll(RemovedCharacter);
    }

    internal static void SettingsDestroyPrefix(List<ISettingsTab> ___SettingsTabs, bool __runOriginal)
    {
        if (!_settings || !__runOriginal || ___SettingsTabs == null || _graphicsUpdate == null) return;
        foreach (ISettingsTab tab in ___SettingsTabs)
        {
            // Managed identity is intentional: a destroyed tab wrapper can still be rooted by this event.
            if (tab is GraphicsSettings graphics)
            {
                Action handler = (Action)Delegate.CreateDelegate(typeof(Action), graphics, _graphicsUpdate);
                GraphicsSettingsManager.GraphicsSettingsChanged -= handler;
            }
        }
    }

    internal static bool SignPrefix(ZNetView ___m_nview, bool __runOriginal) =>
        __runOriginal && (!_signs || (___m_nview != null && ___m_nview.IsValid()));

    internal static bool CanShowUnlockSummary() => !_unlockSummary || Player.m_localPlayer != null;

    internal static IEnumerable<CodeInstruction> UnlockTranspile(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        List<CodeInstruction> body = instructions.Select(c => new CodeInstruction(c)).ToList();
        FieldInfo localPlayer = Field(typeof(Player), "m_localPlayer", typeof(Player));
        FieldInfo count = Field(typeof(MessageHud), "m_unlockMsgCount", typeof(int));
        int[] loads = Enumerable.Range(0, body.Count).Where(i => body[i].LoadsField(localPlayer)).ToArray();
        int[] resets = Enumerable.Range(0, body.Count).Where(i => body[i].StoresField(count)).ToArray();
        Require(loads.Length == 1 && resets.Length == 1, "Unlock summary field flow changed.");
        int start = loads[0], reset = resets[0];
        int last = body.FindLastIndex(c => c.opcode != OpCodes.Nop);
        Require(last >= 0 && body[last].opcode == OpCodes.Ret && start < reset && reset < last,
            "Unlock summary is no longer the terminal block.");
        MethodInfo message = Method(typeof(Character), "Message", typeof(MessageHud.MessageType), typeof(string), typeof(int), typeof(UnityEngine.Sprite), typeof(bool));
        Require(body.Skip(start).Take(reset - start).Count(c => c.Calls(message)) == 1 &&
            body.Skip(start).Take(reset - start).Any(c => c.opcode == OpCodes.Ldstr && c.operand is string text && text.Contains("$inventory_logs_new")),
            "Unlock summary message contract changed.");
        Require(reset >= 2 && body[reset - 1].opcode == OpCodes.Ldc_I4_0 && body[reset - 2].opcode == OpCodes.Ldarg_0 &&
            body.Skip(reset + 1).All(c => c.opcode == OpCodes.Nop || c.opcode == OpCodes.Ret),
            "Unlock summary count reset contract changed.");
        Require(!body.Skip(start).Any(c => c.blocks.Count > 0), "Unlock summary exception boundary changed.");
        // The original count > 0 branch must already jump past this entire terminal summary.
        int prior = start - 1;
        while (prior >= 0 && body[prior].opcode == OpCodes.Nop) --prior;
        Require(prior >= 0 && body[prior].opcode.FlowControl == FlowControl.Cond_Branch && body[prior].operand is Label end &&
            body[last].labels.Contains(end), "Unlock summary entry is no longer the expected conditional block.");
        Label done = generator.DefineLabel();
        body[last].labels.Add(done);
        CodeInstruction guard = new(OpCodes.Call, Method(typeof(RuntimeObjectGuards), nameof(CanShowUnlockSummary)));
        guard.labels.AddRange(body[start].labels);
        body[start].labels.Clear();
        body.InsertRange(start, new[] { guard, new CodeInstruction(OpCodes.Brfalse, done) });
        return body;
    }
}
