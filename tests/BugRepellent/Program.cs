using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Logger = BepInEx.Logging.Logger;

internal static class Program
{
    [DllImport("mono-2.0-sgen.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_add_internal_call(string name, IntPtr callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int OffsetCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int HashCall(IntPtr text);
    private static readonly OffsetCall Offset = () => 0;
    private static readonly HashCall Hash = _ => 0;
    private const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static int Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("linked or final mod DLL, original Managed, BepInEx core");
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (string root in new[] { args[1], args[2], AppDomain.CurrentDomain.BaseDirectory })
            { string path = Path.Combine(root, name); if (File.Exists(path)) return Assembly.LoadFrom(path); }
            return null;
        };
        string sandbox = Path.Combine(Path.GetTempPath(), "BlastedBugRepellent", Guid.NewGuid().ToString("N"));
        typeof(BepInEx.Paths).GetMethod("SetExecutablePath", F)!.Invoke(null, new object[]
        { Path.Combine(sandbox,"valheim.exe"),Path.Combine(sandbox,"BepInEx"),args[1],new[]{args[1],args[2]} });
        Type helperType = typeof(BepInEx.Paths).Assembly.GetType("BepInEx.ThreadingHelper", true)!;
        object helper = FormatterServices.GetUninitializedObject(helperType);
        helperType.GetField("_invokeLock", F)!.SetValue(helper, new object());
        helperType.GetProperty("Instance", F)!.SetValue(null, helper);
        mono_add_internal_call("UnityEngine.Object::GetOffsetOfInstanceIDInCPlusPlusObject", Marshal.GetFunctionPointerForDelegate(Offset));
        mono_add_internal_call("UnityEngine.Animator::StringToHash_Injected", Marshal.GetFunctionPointerForDelegate(Hash));
        ZdoIdentityRotation.Register(mono_add_internal_call);
        try
        {
            int result = (int)typeof(Program).Assembly.GetType("Checks", true)!.GetMethod("Run", F)!.Invoke(null, new object[] { args })!;
            ZdoIdentityRotation.Verify();
            return result;
        }
        finally { helperType.GetProperty("Instance", F)!.SetValue(null, null); }
    }
}

internal static class Checks
{
    private const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static Type Module = null!;
    private static int assertions, sequence, targetReads, stateHash;
    private static bool throwSetup, throwStop, throwUpdate;
    private static readonly Exception Expected = new InvalidOperationException("original fixture failure");
    private static readonly Dictionary<GameObject, Character> NativeTargets = new();
    private static readonly List<IntPtr> NativeTokens = new();
    private static readonly List<Fixture> Fixtures = new();
    private static object? Call(string name, params object[] args) => Module.GetMethod(name, F)!.Invoke(null, args);
    private static void Check(bool ok, string label) { assertions++; if (!ok) throw new Exception(label); }
    private static void Field(object target, string name, object? value) => AccessTools.Field(target.GetType(), name).SetValue(target, value);
    private static T Raw<T>() where T : class => (T)FormatterServices.GetUninitializedObject(typeof(T));
    private static T Alive<T>() where T : UnityEngine.Object
    {
        T value = Raw<T>(); IntPtr token = Marshal.AllocHGlobal(4); Marshal.WriteInt32(token, ++sequence);
        NativeTokens.Add(token); Field(value, "m_CachedPtr", token); return value;
    }
    private sealed class Fixture
    {
        internal Player Player = null!;
        internal ZNetView View = null!;
        internal ZDO Zdo = null!;
        internal SEMan Seman = null!;
        internal List<StatusEffect> Effects => Seman.GetStatusEffects();
    }

    internal static int Run(string[] args)
    {
        Assembly assembly = args[0] == "linked" ? typeof(Checks).Assembly : Assembly.LoadFrom(args[0]);
        Module = assembly.GetType("BlastedSwimmingTarredBugFix.BugRepellentSync", true)!;
        if (args[0] != "linked") assembly.GetType("BlastedSwimmingTarredBugFix.LiquidStuckFixPlugin", true)!
            .GetProperty("Log", F)!.SetValue(null, Logger.CreateLogSource("BugRepellentTests"));
        stateHash = (int)Module.GetField("StateHash", F)!.GetValue(null)!;
        FieldInfo reader = Module.GetField("_targetCharacter", F)!;
        object originalReader = reader.GetValue(null)!;
        reader.SetValue(null, Delegate.CreateDelegate(reader.FieldType, typeof(Checks).GetMethod(nameof(Target), F)!));

        var native = new Harmony("blasted.tests.repellent.native");
        var ours = new Harmony("blasted.tests.repellent.production");
        var foreign = new Harmony("blasted.tests.repellent.foreign");
        MethodInfo flee = AccessTools.DeclaredMethod(typeof(MonsterAI), "PheromoneFleeCheck");
        try
        {
            // All original DLLs retain their access levels. Only Unity VFX/name/
            // component operations are substituted; SEMan and ZDO bodies run.
            native.Patch(AccessTools.DeclaredMethod(typeof(UnityEngine.Object), "GetName"),
                prefix: new HarmonyMethod(typeof(Checks), nameof(Name)));
            native.Patch(AccessTools.DeclaredMethod(typeof(StatusEffect), "TriggerStartEffects"),
                prefix: new HarmonyMethod(typeof(Checks), nameof(StartVisuals)));
            native.Patch(AccessTools.DeclaredMethod(typeof(StatusEffect), nameof(StatusEffect.Stop)),
                prefix: new HarmonyMethod(typeof(Checks), nameof(StopVisuals)));
            native.Patch(AccessTools.DeclaredMethod(typeof(SE_Stats), nameof(SE_Stats.UpdateStatusEffect)),
                prefix: new HarmonyMethod(typeof(Checks), nameof(BeforeEffectUpdate)));
            native.Patch(flee, transpiler: new HarmonyMethod(typeof(Checks), nameof(NativeComponentCall)));
            AccessTools.Field(typeof(ZNet), "m_instance").SetValue(null, Alive<ZNet>());
            AccessTools.Field(typeof(ZNet), "m_isServer").SetValue(null, true);
            AccessTools.Field(typeof(ZDOMan), "s_instance").SetValue(null, Raw<ZDOMan>());

            Check((bool)Call("TryInstall", ours)!, "install full module");
            Check(ours.GetPatchedMethods().Count() == 9, "nine expected installed targets");
            Check((bool)Call("TryInstall", ours)! && ours.GetPatchedMethods().Count() == 9, "idempotent install");
            WireCases(); ListTruth(); OwnershipCases(); TeardownCases(); ExceptionCases(); ReaderCases(foreign, flee); CostCases();

            Call("Stop"); ours.UnpatchSelf();
            Check(!Harmony.GetAllPatchedMethods().Any(m => Harmony.GetPatchInfo(m).Owners.Contains(ours.Id)), "own hooks removed");
            Check(Harmony.GetPatchInfo(flee).Owners.Contains(native.Id), "other hooks retained");
            Fixture after = NewFixture(true); Player.m_localPlayer = after.Player;
            after.Effects.Add(Effect(after.Player, "$enemy_deathsquito", 900));
            after.Seman.Update(after.Zdo, 0f);
            Check(after.Zdo.GetString(stateHash) == "", "removed module leaves vanilla without state");
            System.Console.WriteLine("PASS assertions=" + assertions + " module=" + args[0]);
            return 0;
        }
        finally
        {
            throwSetup = throwStop = throwUpdate = false;
            Call("Stop"); ours.UnpatchSelf(); foreign.UnpatchSelf(); native.UnpatchSelf();
            reader.SetValue(null, originalReader); Player.m_localPlayer = null;
            AccessTools.Field(typeof(ZNet), "m_instance").SetValue(null, null);
            AccessTools.Field(typeof(ZDOMan), "s_instance").SetValue(null, null);
            foreach (IntPtr token in NativeTokens) Marshal.FreeHGlobal(token);
        }
    }

    private static bool Name(ref string __result) { __result = "fixture"; return false; }
    private static bool StartVisuals() { if (throwSetup) throw Expected; return false; }
    private static bool StopVisuals() { if (throwStop) throw Expected; return false; }
    private static void BeforeEffectUpdate() { if (throwUpdate) throw Expected; }
    private static Character? Target(GameObject prefab) { targetReads++; return NativeTargets.TryGetValue(prefab, out Character value) ? value : null; }
    private static IEnumerable<CodeInstruction> NativeComponentCall(IEnumerable<CodeInstruction> codes)
    {
        foreach (CodeInstruction code in codes)
        {
            if (code.operand is MethodInfo method && method.DeclaringType == typeof(GameObject) && method.Name == "GetComponent" &&
                method.IsGenericMethod && method.GetGenericArguments().SequenceEqual(new[] { typeof(Character) }))
            { var changed = new CodeInstruction(code); changed.opcode = OpCodes.Call; changed.operand = typeof(Checks).GetMethod(nameof(Target), F); yield return changed; }
            else yield return code;
        }
    }

    private static Fixture NewFixture(bool owner)
    {
        var f = new Fixture { Player = Alive<Player>(), View = Alive<ZNetView>(), Zdo = Raw<ZDO>(), Seman = Raw<SEMan>() };
        f.Zdo.m_uid = new ZDOID(71, (uint)++sequence);
        Owner(f.Zdo, owner); Field(f.View, "m_zdo", f.Zdo); Field(f.Player, "m_nview", f.View); Field(f.Player, "m_seman", f.Seman);
        Field(f.Seman, "m_character", f.Player); Field(f.Seman, "m_nview", f.View);
        Field(f.Seman, "m_statusEffects", new List<StatusEffect>()); Field(f.Seman, "m_statusEffectsHashSet", new HashSet<int>());
        Field(f.Seman, "m_removeStatusEffects", new List<StatusEffect>()); Field(f.Seman, "m_statusEffectAttributesOld", 0);
        Fixtures.Add(f); return f;
    }
    private static void Owner(ZDO zdo, bool owner)
    {
        FieldInfo flags = AccessTools.Field(typeof(ZDO), "m_dataFlags");
        flags.SetValue(zdo, Enum.ToObject(flags.FieldType, owner ? 0x60 : 0x40));
    }
    private static SE_Stats Effect(Player player, string target, int hash)
    {
        SE_Stats effect = Alive<SE_Stats>(); effect.m_character = player; effect.m_pheromoneFlee = true;
        effect.m_pheromoneTarget = Alive<GameObject>(); Character creature = Alive<Character>(); creature.m_name = target;
        NativeTargets.Add(effect.m_pheromoneTarget, creature); Field(effect, "m_nameHash", hash);
        effect.m_startMessage = effect.m_stopMessage = effect.m_repeatMessage = "";
        return effect;
    }
    private static void Select(Fixture f) { Player.m_localPlayer = f.Player; f.Seman.Update(f.Zdo, 0f); }
    private static string Payload(Fixture f) => f.Zdo.GetString(stateHash);
    private static bool Contains(string payload, string name) => (bool)Call("ContainsTarget", payload, name)!;

    private static void WireCases()
    {
        Check(Contains("1;3:abc", "abc"), "valid exact token");
        Check(Contains("1;0:", ""), "empty name follows vanilla ordinal equality");
        Check(Contains("1;5:a:;bc3:xyz", "a:;bc"), "delimiters in names safe");
        Check(!Contains("1;3:abc", "bc"), "substring does not match");
        foreach (string value in new[] { "", "2;3:abc", "1;3:abcx", "1;3:abc9:x", "1;999999999:abc", "1;:abc", "1;-1:x", "1;3abc", "1;4:abc", "1;" })
            Check(!Contains(value, "abc"), "reject malformed payload " + value);
        Check(!Contains("1;" + string.Concat(Enumerable.Repeat("1:a", 65)), "a"), "bounded count");
        Check(!Contains("1;8192:" + new string('a', 8192), "a"), "bounded total length");
    }

    private static void ListTruth()
    {
        Fixture f = NewFixture(true); Select(f);
        Check(f.Zdo.DataRevision == 0 && Payload(f) == "", "empty source does not add field or revision");
        SE_Stats template = Effect(f.Player, "$enemy_deathsquito", 101);
        StatusEffect active = f.Seman.AddStatusEffect(template);
        Check(active != null && f.Effects.Count == 1 && Contains(Payload(f), "$enemy_deathsquito"), "actual AddStatusEffect publishes");
        uint revision = f.Zdo.DataRevision; string first = Payload(f); int nativeReads = targetReads;
        f.Seman.Update(f.Zdo, 0.1f); f.Seman.Update(f.Zdo, 0.1f);
        Check(f.Zdo.DataRevision == revision && ReferenceEquals(first, Payload(f)), "unchanged list leaves revision/string unchanged");
        Check(targetReads == nativeReads, "unchanged prefab lookup cached");
        f.Seman.AddStatusEffect(template, true);
        Check(f.Zdo.DataRevision == revision && f.Effects.Count == 1, "refresh does not count twice");
        SE_Stats second = Effect(f.Player, "$enemy_deathsquito", 102); f.Seman.AddStatusEffect(second);
        Check(f.Effects.Count == 2 && f.Zdo.DataRevision == revision, "same-target distinct effects deduplicated");
        f.Seman.RemoveStatusEffect(101);
        Check(Contains(Payload(f), "$enemy_deathsquito") && f.Zdo.DataRevision == revision, "one stacked effect removed keeps protection");
        f.Seman.RemoveStatusEffect(102);
        Check(Payload(f) == "" && f.Effects.Count == 0, "last removal clears");
        SE_Stats timed = Effect(f.Player, "$enemy_deathsquito", 103); timed.m_ttl = 1f; f.Seman.AddStatusEffect(timed);
        f.Seman.Update(f.Zdo, 2f);
        Check(Payload(f) == "" && f.Effects.Count == 0, "original expiry clears");
        f.Seman.AddStatusEffect(template); f.Seman.AddStatusEffect(Effect(f.Player, "$enemy_other", 104));
        Check(Contains(Payload(f), "$enemy_other") && Contains(Payload(f), "$enemy_deathsquito"), "multiple targets");
        revision = f.Zdo.DataRevision; f.Effects.Reverse(); f.Seman.Update(f.Zdo, 0f);
        Check(f.Zdo.DataRevision == revision, "list order irrelevant");
        f.Seman.RemoveAllStatusEffects(true);
        Check(Payload(f) == "" && f.Effects.Count == 0, "death's RemoveAll path clears");
        f.Seman.AddStatusEffect(template); ((SE_Stats)f.Effects[0]).m_pheromoneFlee = false; f.Seman.Update(f.Zdo, 0f);
        Check(Payload(f) == "", "actual changed flag reconciled");
        ((SE_Stats)f.Effects[0]).m_pheromoneFlee = true;
        NativeTargets[template.m_pheromoneTarget].m_name = "$enemy_renamed"; f.Seman.Update(f.Zdo, 0f);
        Check(Contains(Payload(f), "$enemy_renamed"), "live cached Character name read");
    }

    private static void OwnershipCases()
    {
        Fixture f = NewFixture(true); Select(f); f.Seman.AddStatusEffect(Effect(f.Player, "$enemy_deathsquito", 201));
        string live = Payload(f); Owner(f.Zdo, false); f.Seman.RemoveAllStatusEffects();
        Check(Payload(f) == live, "lost ownership does not write");
        Owner(f.Zdo, true); f.Seman.Update(f.Zdo, 0f);
        Check(Payload(f) == "", "regained authority corrects expiry during loss");
        f.Seman.AddStatusEffect(Effect(f.Player, "$enemy_deathsquito", 202)); f.Zdo.Set(stateHash, "tampered");
        f.Seman.Update(f.Zdo, 0f); Check(Contains(Payload(f), "$enemy_deathsquito"), "unchanged cached set corrects stored mismatch");
        Fixture remote = NewFixture(true); remote.Zdo.Set(stateHash, live); remote.Seman.Update(remote.Zdo, 0f);
        Check(Payload(remote) == live, "remote replica acquiring ownership never authors empty list");
        remote.Seman.RemoveAllStatusEffects(); Check(Payload(remote) == live, "remote replica remove-all never authors");
        Select(remote); Check(Payload(remote) == "", "becoming actual local source replaces stale state");
        Check(Payload(f) == "", "new local source clears exact old owned publication");
    }

    private static void TeardownCases()
    {
        Fixture f = NewFixture(true); Select(f); f.Seman.AddStatusEffect(Effect(f.Player, "$enemy_deathsquito", 301));
        f.Seman.OnDestroy(); Check(Payload(f) == "" && f.Effects.Count == 0, "original SEMan OnDestroy clears state");
        Check(Module.GetField("_seman", F)!.GetValue(null) == null, "teardown releases source");
        f = NewFixture(true); Select(f); f.Seman.AddStatusEffect(Effect(f.Player, "$enemy_deathsquito", 302));
        string live = Payload(f); Owner(f.Zdo, false); f.Seman.OnDestroy();
        Check(Payload(f) == live, "destroyed source without ownership does not edit remote state");
        f = NewFixture(true); Select(f); f.Seman.AddStatusEffect(Effect(f.Player, "$enemy_deathsquito", 303));
        ZDO recycled = f.Zdo; recycled.m_uid = new ZDOID(72, (uint)++sequence); recycled.Set(stateHash, "replacement");
        Call("BeforeSceneDestroyed"); Check(recycled.GetString(stateHash) == "replacement", "pooled reference new UID not cleared");
        f = NewFixture(true); Select(f); f.Seman.AddStatusEffect(Effect(f.Player, "$enemy_deathsquito", 304));
        ZDO replacement = Raw<ZDO>(); replacement.m_uid = new ZDOID(73, (uint)++sequence); Owner(replacement, true); replacement.Set(stateHash, "replacement");
        Field(f.View, "m_zdo", replacement); Call("BeforePlayerDestroyed", f.Player);
        Check(replacement.GetString(stateHash) == "replacement", "view replacement not cleared");
        f = NewFixture(true); Select(f); f.Seman.AddStatusEffect(Effect(f.Player, "$enemy_deathsquito", 305));
        Call("BeforePlayerDestroyed", f.Player); Check(Payload(f) == "", "Player destroy prefix clears before later game failures");
        f = NewFixture(true); Select(f); f.Seman.AddStatusEffect(Effect(f.Player, "$enemy_deathsquito", 306));
        Call("BeforeSceneDestroyed"); Check(Payload(f) == "", "session clear affects owned exact source");
        Check(((IList)Module.GetField("Targets", F)!.GetValue(null)!).Count == 0, "session target cache cleared");
    }

    private static void Throws(Action action, string label)
    {
        bool same = false;
        try { action(); } catch (Exception error) { same = ReferenceEquals(error, Expected); }
        Check(same, label + " preserves exception identity");
    }
    private static void ExceptionCases()
    {
        Fixture f = NewFixture(true); Select(f); SE_Stats template = Effect(f.Player, "$enemy_deathsquito", 401);
        throwSetup = true; Throws(() => f.Seman.AddStatusEffect(template), "Setup"); throwSetup = false;
        Check(f.Effects.Count == 1 && Contains(Payload(f), "$enemy_deathsquito"), "failed setup's retained actual list reconciled");
        throwStop = true; Throws(() => f.Seman.RemoveStatusEffect(401), "Stop"); throwStop = false;
        Check(f.Effects.Count == 1 && Contains(Payload(f), "$enemy_deathsquito"), "failed removal keeps retained protection");
        f.Zdo.Set(stateHash, "corrupt"); throwUpdate = true; Throws(() => f.Seman.Update(f.Zdo, 0f), "Update"); throwUpdate = false;
        Check(Contains(Payload(f), "$enemy_deathsquito"), "failed Update reconciles actual remaining list");
        f.Seman.RemoveAllStatusEffects(); Check(Payload(f) == "", "successful recovery removes retained state");
        Check((bool)Module.GetField("_enabled", F)!.GetValue(null)!, "original game failures do not disable healthy module");
    }

    private static MonsterAI Ai(string name)
    { MonsterAI ai = Alive<MonsterAI>(); Character character = Alive<Character>(); character.m_name = name; Field(ai, "m_character", character); return ai; }
    private static bool Flee(MonsterAI ai, Character target) => (bool)AccessTools.DeclaredMethod(typeof(MonsterAI), "PheromoneFleeCheck").Invoke(ai, new object[] { target });
    private static bool SkipFlee(ref bool __result) { __result = false; return false; }
    private static void ReaderCases(Harmony foreign, MethodInfo flee)
    {
        Fixture publisher = NewFixture(true); Select(publisher); publisher.Seman.AddStatusEffect(Effect(publisher.Player, "$enemy_deathsquito", 501));
        string published = Payload(publisher); MonsterAI ai = Ai("$enemy_deathsquito");
        Check(Flee(ai, publisher.Player), "original local true preserved");
        publisher.Seman.RemoveAllStatusEffects(); publisher.Zdo.Set(stateHash, published);
        Check(!Flee(ai, publisher.Player), "local false not overridden by stale wire state");
        Fixture remote = NewFixture(false); remote.Zdo.Set(stateHash, published);
        Check(Flee(ai, remote.Player), "remote empty-list target uses published actual state");
        Check(!Flee(Ai("$enemy_other"), remote.Player), "different creature unaffected");
        Check(!Flee(ai, Alive<Character>()), "non-player unaffected");
        Owner(remote.Zdo, true); Check(Flee(ai, remote.Player), "remote replica-owner can read preserved state");
        remote.Seman.Update(remote.Zdo, 0f); Check(Payload(remote) == published, "remote owner reader does not erase payload");
        remote.Zdo.Set(stateHash, published + "broken"); Check(!Flee(ai, remote.Player), "matching malformed tail cannot grant protection");
        remote.Zdo.Set(stateHash, published);
        foreign.Patch(flee, prefix: new HarmonyMethod(typeof(Checks), nameof(SkipFlee)));
        Check(!Flee(ai, remote.Player), "foreign replacement false respected"); foreign.UnpatchSelf();
        remote.Effects.Add(Effect(remote.Player, "$enemy_deathsquito", 502)); remote.Zdo.Set(stateHash, "");
        Check(Flee(ai, remote.Player), "original remote true preserved without wire state");
        Field(remote.View, "m_zdo", null); remote.Effects.Clear(); Check(!Flee(ai, remote.Player), "invalid remote view falls back");
    }

    private static void CostCases()
    {
        MethodInfo? allocated = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", BindingFlags.Public | BindingFlags.Static);
        var readBytes = allocated == null ? null : (Func<long>)allocated.CreateDelegate(typeof(Func<long>));
        foreach (int count in new[] { 0, 1, 3 })
        {
            Fixture f = NewFixture(true); Select(f);
            for (int i = 0; i < count; i++) f.Seman.AddStatusEffect(Effect(f.Player, "$enemy_" + i, 600 + i));
            for (int i = 0; i < 100; i++) f.Seman.Update(f.Zdo, 0f);
            uint revision = f.Zdo.DataRevision; int nativeReads = targetReads; string value = Payload(f);
            long before = readBytes?.Invoke() ?? 0;
            for (int i = 0; i < 1000; i++) f.Seman.Update(f.Zdo, 0f);
            long bytes = (readBytes?.Invoke() ?? 0) - before;
            Check(f.Zdo.DataRevision == revision && ReferenceEquals(value, Payload(f)), "steady state leaves network unchanged count=" + count);
            Check(targetReads == nativeReads, "steady state no component lookup count=" + count);
            System.Console.WriteLine("COST targets=" + count + " bytes_per_update=" + (readBytes == null ? "unavailable" : (bytes / 1000d).ToString("F2")));
        }
    }
}

namespace BlastedSwimmingTarredBugFix
{
    internal static class LiquidStuckFixPlugin
    {
        internal static ManualLogSource Log { get; } = Logger.CreateLogSource("BugRepellentLinkedTests");
    }
}
