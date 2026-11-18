using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BlastedSwimmingTarredBugFix;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

internal static class Fixture
{
    private const string ModuleId = "blasted.tests.crafting-sound";
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static int _checks, _frame = 10, _spawns;
    private static int _batch, _graphics = 2;
    private static bool _throw;
    private static GameObject[] _effects = Array.Empty<GameObject>();
    private static readonly Exception Error = new InvalidOperationException("fixture failure");
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IntCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int HashCall(IntPtr text);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void RotationCall(out Quaternion result);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EulerCall(ref Quaternion value, out Vector3 result);
    private static readonly IntCall Offset = OffsetStub, Frame = FrameStub;
    private static readonly IntCall Batch = () => _batch, Graphics = () => _graphics;
    private static readonly HashCall Hash = HashStub;
    private static readonly RotationCall Rotation = RotationStub;
    private static readonly EulerCall Euler = EulerStub;
    private static int OffsetStub() => 0;
    private static int FrameStub() => _frame;
    private static int HashStub(IntPtr text) => 0;
    private static void RotationStub(out Quaternion result) => result = default;
    private static void EulerStub(ref Quaternion value, out Vector3 result) => result = default;
    [DllImport("mono-2.0-sgen.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_add_internal_call(string name, IntPtr method);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Run(string[] args)
    {
        string sandbox = Path.Combine(Path.GetTempPath(), "BlastedCraftingTabSound", Guid.NewGuid().ToString("N"));
        typeof(BepInEx.Paths).GetMethod("SetExecutablePath", All)!.Invoke(null, new object[] {
            Path.Combine(sandbox, "valheim.exe"), Path.Combine(sandbox, "BepInEx"), args[0], new[] { args[0], args[1] }
        });
        mono_add_internal_call("UnityEngine.Object::GetOffsetOfInstanceIDInCPlusPlusObject", Marshal.GetFunctionPointerForDelegate(Offset));
        mono_add_internal_call("UnityEngine.Animator::StringToHash_Injected", Marshal.GetFunctionPointerForDelegate(Hash));
        mono_add_internal_call("UnityEngine.Time::get_frameCount", Marshal.GetFunctionPointerForDelegate(Frame));
        mono_add_internal_call("UnityEngine.Application::get_isBatchMode", Marshal.GetFunctionPointerForDelegate(Batch));
        mono_add_internal_call("UnityEngine.SystemInfo::GetGraphicsDeviceType", Marshal.GetFunctionPointerForDelegate(Graphics));
        // EffectList's managed wrapper is JIT-compiled even though FakeEffects
        // skips its engine body; these services are never exercised by the test.
        mono_add_internal_call("UnityEngine.Random::get_rotation_Injected", Marshal.GetFunctionPointerForDelegate(Rotation));
        mono_add_internal_call("UnityEngine.Quaternion::Internal_ToEulerRad_Injected", Marshal.GetFunctionPointerForDelegate(Euler));
        Check(typeof(ButtonSfx).GetField("m_button", All)!.IsPrivate, "original private button field");
        Check(CraftingTabSound.Require(typeof(Button), "Press").IsPrivate, "original private Press");
        Check(CraftingTabSound.Require(typeof(ButtonSfx), "PlaySfx", typeof(GameObject), typeof(GameObject)).IsPrivate, "original private PlaySfx");
        Check(typeof(CraftingTabSound).Assembly.GetReferencedAssemblies().All(a => a.Name != "InventorySlots" && a.Name != "VNEI" && a.Name != "PathOfValheiman"), "no external UI mod dependencies");
        RewriteChecks();
        IsolationChecks();
        var harmony = new Harmony(ModuleId);
        var fixture = new Harmony("sighsorry.CraftingTabSoundFix.Tests");
        try
        {
            Check(CraftingTabSound.TryInstall(harmony), "client module installs");
            var installed = harmony.GetPatchedMethods().ToArray();
            Check(installed.Length == 6, "six original Harmony targets compile under x64 Mono");
            fixture.Patch(AccessTools.Method(typeof(EffectList), "Create"), prefix: new HarmonyMethod(typeof(Fixture), nameof(FakeEffects)));
            fixture.Patch(AccessTools.Method(typeof(CraftingTabSound), nameof(CraftingTabSound.CreateButtonEffect)), transpiler: new HarmonyMethod(typeof(Fixture), nameof(ReplaceSpawn)));
            CraftingTabSound.Active = true;
            RuntimeChecks();
            CraftingTabSound.Stop();
            foreach (var method in installed) Check(Harmony.GetPatchInfo(method)?.Owners.Contains(ModuleId) != true, "own hook removed: " + method.Name);
        }
        finally { CraftingTabSound.Stop(); harmony.UnpatchSelf(); fixture.UnpatchSelf(); }
        string? plugin = args.FirstOrDefault(path => File.Exists(path) && path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        if (plugin != null) ProductionSmoke(plugin);
        System.Console.WriteLine($"PASS: {_checks} checks. Original DLLs / x64 Mono; engine creation and frame clock substituted, not in-game audio/input validation.");
    }

    private static void IsolationChecks()
    {
        var harmony = new Harmony(ModuleId);
        var standalone = new Harmony(CraftingTabSound.StandaloneGuid);
        var foreign = new Harmony(ModuleId + ".foreign");
        var press = CraftingTabSound.Require(typeof(Button), "Press");
        var group = CraftingTabSound.Require(typeof(InventoryGui), "SetActiveGroup", typeof(int), typeof(bool));
        try
        {
            _batch = 1;
            Check(!CraftingTabSound.TryInstall(harmony) && !harmony.GetPatchedMethods().Any(), "batch mode installs no UI hooks");
            _batch = 0; _graphics = (int)UnityEngine.Rendering.GraphicsDeviceType.Null;
            Check(!CraftingTabSound.TryInstall(harmony) && !harmony.GetPatchedMethods().Any(), "headless mode installs no UI hooks");
            _graphics = 2;
            // Registration precedes Start, so both standalone/module Start orders yield.
            Chainloader.PluginInfos.Add(CraftingTabSound.StandaloneGuid, null!);
            Check(!CraftingTabSound.TryInstall(harmony) && !harmony.GetPatchedMethods().Any(), "registered standalone wins before its patches start");
            Chainloader.PluginInfos.Remove(CraftingTabSound.StandaloneGuid);
            standalone.Patch(press, prefix: new HarmonyMethod(typeof(Fixture), nameof(NoOp)));
            Check(!CraftingTabSound.TryInstall(harmony), "standalone patch owner wins without registration");
            CraftingTabSound.Stop();
            Check(Harmony.GetPatchInfo(press).Owners.Contains(CraftingTabSound.StandaloneGuid), "yield and Stop retain standalone hook");
            standalone.UnpatchSelf();
            // Force rejection after earlier hooks have already been installed.
            foreign.Patch(group, transpiler: new HarmonyMethod(typeof(Fixture), nameof(ForeignGroupRewrite)) { priority = Priority.First });
            Check(!CraftingTabSound.TryInstall(harmony), "foreign group effect replacement rejects incomplete installation");
            Check(!CraftingTabSound.Active && !harmony.GetPatchedMethods().Any(), "failed installation removes all module hooks");
            Check(Harmony.GetPatchInfo(group).Owners.Contains(foreign.Id), "rollback preserves foreign group replacement");
            foreign.UnpatchSelf();
            // The module removes its methods, not an entire potentially shared owner.
            harmony.Patch(press, prefix: new HarmonyMethod(typeof(Fixture), nameof(NoOp)));
            Check(CraftingTabSound.TryInstall(harmony), "clean install after rollback");
            CraftingTabSound.PressEnter(Fake<Button>(), out _);
            CraftingTabSound.Stop();
            Check(!CraftingTabSound.Active && CraftingTabSound.Current == null, "Stop clears active click references");
            Check(Harmony.GetPatchInfo(press).Prefixes.Any(p => p.PatchMethod == typeof(Fixture).GetMethod(nameof(NoOp), All)), "Stop preserves another feature sharing the owner ID");
            Check(!Harmony.GetPatchInfo(press).Prefixes.Any(p => p.PatchMethod.DeclaringType == typeof(CraftingTabSound)), "Stop removes only module methods");
        }
        finally
        {
            _batch = 0; _graphics = 2;
            Chainloader.PluginInfos.Remove(CraftingTabSound.StandaloneGuid);
            CraftingTabSound.Stop(); harmony.UnpatchSelf(); standalone.UnpatchSelf(); foreign.UnpatchSelf();
        }
    }

    private static void ProductionSmoke(string path)
    {
        // ServerSync schedules managed initialization through BepInEx's helper.
        // No Unity player runs here; provide its managed queue without Awake.
        Type helperType = typeof(BepInEx.Paths).Assembly.GetType("BepInEx.ThreadingHelper", true)!;
        object helper = FormatterServices.GetUninitializedObject(helperType);
        helperType.GetField("_invokeLock", All)!.SetValue(helper, new object());
        helperType.GetProperty("Instance", All)!.SetValue(null, helper);
        Assembly assembly = Assembly.LoadFrom(path);
        Type module = assembly.GetType("BlastedSwimmingTarredBugFix.CraftingTabSound", true)!;
        Type plugin = assembly.GetType("BlastedSwimmingTarredBugFix.LiquidStuckFixPlugin", true)!;
        plugin.GetField("<Log>k__BackingField", All)!.SetValue(null, new BepInEx.Logging.ManualLogSource("CraftingTabSound.ProductionSmoke"));
        MethodInfo install = module.GetMethod("TryInstall", All)!;
        MethodInfo stop = module.GetMethod("Stop", All)!;
        var harmony = new Harmony(ModuleId + ".production");
        try
        {
            Check((bool)install.Invoke(null, new object[] { harmony })!, "final merged DLL installs on original Mono");
            var methods = harmony.GetPatchedMethods().ToArray();
            Check(methods.Length == 6, "final DLL installs the six original targets");
            stop.Invoke(null, null);
            Check(methods.All(m => Harmony.GetPatchInfo(m)?.Owners.Contains(harmony.Id) != true), "final DLL Stop removes all module hooks");
            Chainloader.PluginInfos.Add(CraftingTabSound.StandaloneGuid, null!);
            Check(!(bool)install.Invoke(null, new object[] { harmony })! && !harmony.GetPatchedMethods().Any(), "final DLL yields to registered standalone");
        }
        finally
        {
            Chainloader.PluginInfos.Remove(CraftingTabSound.StandaloneGuid);
            stop.Invoke(null, null); harmony.UnpatchSelf();
            helperType.GetProperty("Instance", All)!.SetValue(null, null);
        }
    }

    private static void NoOp() { }

    private static IEnumerable<CodeInstruction> ForeignGroupRewrite(IEnumerable<CodeInstruction> input)
    {
        foreach (var original in input)
        {
            var instruction = new CodeInstruction(original);
            if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(EffectList) && method.Name == "Create")
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = typeof(Fixture).GetMethod(nameof(ForeignGroupEffect), All);
            }
            yield return instruction;
        }
    }

    private static GameObject[] ForeignGroupEffect(EffectList effects, Vector3 position, Quaternion rotation,
        Transform parent, float scale, int variant, ZDOID exclusivePlayer) => _effects;

    private static void RuntimeChecks()
    {
        var button = Fake<Button>(); var other = Fake<Button>(); var gui = Fake<InventoryGui>();
        var sound = Fake<GameObject>(); var vibration = Fake<GameObject>();
        var sfx = Fake<ButtonSfx>();
        typeof(ButtonSfx).GetField("m_button", All)!.SetValue(sfx, button);
        sfx.m_sfxPrefab = sound; sfx.m_sfxPrefabVibrationOnly = vibration;
        gui.m_setActiveGroupEffects = new EffectList { m_effectPrefabs = new[] {
            new EffectList.EffectData { m_prefab = sound }, new EffectList.EffectData { m_prefab = vibration } } };
        _effects = new[] { Fake<GameObject>(), Fake<GameObject>() };
        var onClick = CraftingTabSound.Require(typeof(ButtonSfx), "OnClick");
        var play = CraftingTabSound.Require(typeof(ButtonSfx), "PlaySfx", typeof(GameObject), typeof(GameObject));
        CraftingTabSound.PressEnter(button, out var outer);
        CraftingTabSound.TabEnter(gui, out var tab);
        var created = CraftingTabSound.CreateGroupEffects(gui.m_setActiveGroupEffects, default, default, null!, 1, -1, default, gui);
        CraftingTabSound.TabExit(null, tab);
        Check(ReferenceEquals(created, _effects), "group result preserved");
        Check(CraftingTabSound.Current!.Tab == null, "tab scope restored before later sound callback");
        onClick.Invoke(sfx, null);
        Check(_spawns == 0, "native group followed by click creates no duplicate sound or vibration");
        Check(CraftingTabSound.Current.Sound == null, "OnClick finalizer restores scope");
        CraftingTabSound.PressExit(null, outer);
        onClick.Invoke(sfx, null);
        Check(_spawns == 0, "both original timers reset even when effects are reused");
        _frame += 3;
        onClick.Invoke(sfx, null);
        Check(_spawns == 2, "outside button dispatch both original effects retained");

        _frame += 3;
        CraftingTabSound.PressEnter(button, out outer);
        onClick.Invoke(sfx, null);
        Check(_spawns == 4, "no preceding group creation keeps click effects");
        CraftingTabSound.Current!.Record(gui.m_setActiveGroupEffects.m_effectPrefabs, -1, _effects);
        _frame += 3;
        play.Invoke(sfx, new object[] { sound, vibration });
        Check(_spawns == 6, "hover/select PlaySfx outside OnClick scope unaffected");
        _frame += 3;
        typeof(ButtonSfx).GetField("m_button", All)!.SetValue(sfx, other);
        onClick.Invoke(sfx, null);
        Check(_spawns == 8, "other button nested in dispatch unaffected");
        typeof(ButtonSfx).GetField("m_button", All)!.SetValue(sfx, button);
        _frame += 3;
        sfx.m_sfxPrefab = Fake<GameObject>();
        onClick.Invoke(sfx, null);
        Check(_spawns == 9, "different sound retained while identical vibration reused");
        _frame += 3; _throw = true;
        try { onClick.Invoke(sfx, null); throw new Exception("missing exception"); }
        catch (TargetInvocationException e) { Check(ReferenceEquals(e.InnerException, Error), "original effect exception propagated"); }
        finally { _throw = false; }
        Check(CraftingTabSound.Current!.Sound == null, "sound scope restored after actual patched callback throws");
        var parent = CraftingTabSound.Current;
        CraftingTabSound.PressExit(Error, default);
        Check(ReferenceEquals(CraftingTabSound.Current, parent), "skipped prefix finalizer cannot erase enclosing click context");
        CraftingTabSound.PressEnter(other, out var nested);
        Check(!ReferenceEquals(CraftingTabSound.Current, parent), "nested click gets separate effect history");
        Check(ReferenceEquals(CraftingTabSound.PressExit(Error, nested), Error) && ReferenceEquals(CraftingTabSound.Current, parent), "nested click finalizer retains parent and exception");
        CraftingTabSound.PressExit(null, outer);
        Check(CraftingTabSound.Current == null, "no click references survive dispatch");

        _frame += 3;
        sfx.m_sfxPrefab = sound;
        CraftingTabSound.PressEnter(button, out outer);
        CraftingTabSound.CreateGroupEffects(gui.m_setActiveGroupEffects, default, default, null!, 1, -1, default, gui);
        int before = _spawns;
        onClick.Invoke(sfx, null);
        Check(_spawns == before + 2, "group creation outside native tab callback does not qualify");
        CraftingTabSound.PressExit(null, outer);
        _frame += 3;
        CraftingTabSound.Active = false;
        CraftingTabSound.PressEnter(button, out outer);
        Check(CraftingTabSound.Current == null, "inactive plugin opens no click context");
        onClick.Invoke(sfx, null);
        Check(_spawns == before + 4, "inactive plugin retains both effects");
        CraftingTabSound.PressExit(null, outer);
        CraftingTabSound.Active = true;

        var c = new CraftingTabSound.Click(button) { Sound = sfx };
        c.Record(new[] { new EffectList.EffectData { m_prefab = sound, m_enabled = false },
            new EffectList.EffectData { m_prefab = vibration, m_variant = 2 } }, 1, Array.Empty<GameObject>());
        Check(c.Find(sound, sfx) == null && c.Find(vibration, sfx) == null, "disabled and nonmatching variant effects not claimed");
        c.Record(gui.m_setActiveGroupEffects.m_effectPrefabs, -1, new[] { _effects[0] });
        Check(c.Find(sound, sfx) == null, "unexpected return count fails open");
        c.Record(gui.m_setActiveGroupEffects.m_effectPrefabs, -1, new[] { null!, _effects[1] });
        Check(c.Find(sound, sfx) == null && ReferenceEquals(c.Find(vibration, sfx), _effects[1]), "missing result cannot suppress sound");
    }

    private static void RewriteChecks()
    {
        var group = CraftingTabSound.Require(typeof(InventoryGui), "SetActiveGroup", typeof(int), typeof(bool));
        var sound = CraftingTabSound.Require(typeof(ButtonSfx), "PlaySfx", typeof(GameObject), typeof(GameObject));
        foreach (var m in new[] { group, sound })
        {
            var input = PatchProcessor.GetOriginalInstructions(m);
            var rewrite = m == group ? (Func<IEnumerable<CodeInstruction>, IEnumerable<CodeInstruction>>)CraftingTabSoundRewrites.Group : CraftingTabSoundRewrites.ButtonSound;
            var result = rewrite(input).ToList();
            Check(result.Count(i => i.operand is MethodInfo method && method.DeclaringType == typeof(CraftingTabSound)) == (m == group ? 1 : 2), "exact replacement sites: " + m.Name);
            Check(input.All(i => i.operand is not MethodInfo method || method.DeclaringType != typeof(CraftingTabSound)), "source IL not mutated: " + m.Name);
            Check(result.Count(i => i.operand is MethodInfo method && method.Name == "Reset") == input.Count(i => i.operand is MethodInfo method && method.Name == "Reset"), "timer calls preserved: " + m.Name);
            Rejects(() => rewrite(new[] { new CodeInstruction(OpCodes.Ret) }).ToList(), "missing sites rejected");
            var boundary = input.Select(i => new CodeInstruction(i)).ToList();
            boundary.First(i => i.operand is MethodInfo method && method.Name == (m == group ? "Create" : "Instantiate"))
                .blocks.Add(new ExceptionBlock(ExceptionBlockType.EndExceptionBlock));
            Rejects(() => rewrite(boundary).ToList(), "foreign exception boundary rejected");
        }
    }

    private static bool FakeEffects(ref GameObject[] __result) { __result = _effects; return false; }
    private static IEnumerable<CodeInstruction> ReplaceSpawn(IEnumerable<CodeInstruction> input)
    {
        foreach (var i in input)
        {
            if (i.operand is MethodInfo m && m.DeclaringType == typeof(UnityEngine.Object) && m.Name == "Instantiate")
                i.operand = typeof(Fixture).GetMethod(nameof(Spawn), All);
            yield return i;
        }
    }
    private static GameObject Spawn(GameObject prefab) { if (_throw) throw Error; _spawns++; return Fake<GameObject>(); }
    private static T Fake<T>() where T : UnityEngine.Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        typeof(UnityEngine.Object).GetField("m_CachedPtr", All)!.SetValue(value, new IntPtr(1));
        return value;
    }
    private static void Rejects(Action action, string name)
    {
        try { action(); } catch (InvalidOperationException) { Check(true, name); return; }
        throw new Exception("Not rejected: " + name);
    }
    private static void Check(bool pass, string message)
    {
        if (!pass) throw new Exception("FAIL: " + message);
        _checks++; System.Console.WriteLine("PASS: " + message);
    }
}
