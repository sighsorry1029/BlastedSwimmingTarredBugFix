using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace BlastedSwimmingTarredBugFix;

internal static class LoopingSoundRegistration
{
    internal static void Prepare(MethodInfo target)
    {
        FieldInfo? list = AccessTools.DeclaredField(typeof(AudioMan), "m_loopingSfx");
        MethodInfo? add = AccessTools.DeclaredMethod(typeof(List<ZSFX>), "Add", new[] { typeof(ZSFX) });
        MethodInfo? subscribe = AccessTools.DeclaredMethod(typeof(ZSFX), "add_OnDestroyingSfx", new[] { typeof(Action<ZSFX>) });
        if (list?.FieldType != typeof(List<ZSFX>) || add == null || subscribe == null ||
            target.ReturnType != typeof(void) || target.GetParameters().Length != 1 ||
            target.GetParameters()[0].ParameterType != typeof(ZSFX))
            throw new MissingMemberException("Looping sound registration contract is unavailable.");
        List<CodeInstruction> body = PatchProcessor.GetOriginalInstructions(target);
        if (!body.Any(c => c.LoadsField(list)) || body.Count(c => c.Calls(add)) != 1 || body.Count(c => c.Calls(subscribe)) != 1)
            throw new InvalidOperationException("Looping sound registration no longer has the expected list/event registration.");
    }

    internal static bool Prefix(ZSFX sfx, List<ZSFX> ___m_loopingSfx, bool __runOriginal)
    {
        if (!__runOriginal) return false;
        if (!RuntimeOptimizations.Running || ReferenceEquals(sfx, null) || ___m_loopingSfx == null) return true;
        // No hash regrouping, playback control or new registration table. The game owns removal.
        return !AlreadyRegistered(___m_loopingSfx, sfx);
    }

    internal static bool AlreadyRegistered(List<ZSFX> sounds, ZSFX sfx)
    {
        for (int i = 0; i < sounds.Count; ++i)
            if (ReferenceEquals(sounds[i], sfx)) return true;
        return false;
    }
}
