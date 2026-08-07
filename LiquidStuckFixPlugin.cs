using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using ServerSync;

namespace BlastedSwimmingTarredBugFix;

[BepInPlugin(ModGuid, ModName, ModVersion)]
[BepInDependency(MyPitsDontLeakGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(ScenicGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(MagicPluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
public sealed class LiquidStuckFixPlugin : BaseUnityPlugin
{
    public const string ModGuid = "sighsorry.blastedswimmingtarredbugfix";
    public const string ModName = "BlastedSwimmingTarredBugFix";
    public const string ModVersion = "1.2.0";

    internal const string MyPitsDontLeakGuid = "Azumatt.MyPitsDontLeak";
    internal const string ScenicGuid = "redseiko.valheim.scenic";
    internal const string MagicPluginGuid = "blacks7ar.MagicPlugin";

    private const string LiquidHarmonyId = ModGuid + ".LiquidState";
    private const string LiquidVolumeHarmonyId = ModGuid + ".LiquidVolumeLifetime";
    private const string SceneCleanupHarmonyId = ModGuid + ".SceneCleanup";
    private const string CharacterLifecycleHarmonyId = ModGuid + ".CharacterLifecycle";
    private const string MagicPluginHarmonyId = ModGuid + ".MagicPlugin";

    private static readonly ConfigSync SyncedConfig = new(ModGuid)
    {
        DisplayName = ModName,
        CurrentVersion = ModVersion,
        MinimumRequiredVersion = ModVersion,
        ModRequired = true
    };

    private Harmony? _liquidHarmony;
    private Harmony? _liquidVolumeHarmony;
    private Harmony? _sceneCleanupHarmony;
    private Harmony? _characterLifecycleHarmony;
    private Harmony? _magicPluginHarmony;

    internal static ManualLogSource Log { get; private set; } = null!;
    internal static ManualLogSource ModLogger => Log;
    internal static ConfigEntry<bool> LockConfiguration { get; private set; } = null!;
    internal static ConfigEntry<bool> LiquidEnabled { get; private set; } = null!;
    internal static ConfigEntry<float> BoundsPadding { get; private set; } = null!;
    internal static ConfigEntry<bool> DebugLogging { get; private set; } = null!;

    private void Awake()
    {
        Log = Logger;
        BindConfiguration();
        InstallLiquidAndSceneModules();
        InstallCompatibilityModules();

        Log.LogInfo($"{ModName} {ModVersion} loaded");
    }

    private void Update()
    {
        if (_characterLifecycleHarmony != null)
        {
            CreatureRemovalTracker.Update();
        }
    }

    private void OnDestroy()
    {
        StopMagicPluginModule();
        StopCharacterLifecycleModule();
        StopSceneCleanupModule();
        StopLiquidVolumeModule();
        StopLiquidStateModule();
    }

    private void BindConfiguration()
    {
        LockConfiguration = Config.Bind(
            "Synchronization",
            "LockConfiguration",
            true,
            "Lock the synchronized liquid settings to the server's values.");
        _ = SyncedConfig.AddLockingConfigEntry(LockConfiguration);

        LiquidEnabled = BindSynced(
            "Liquid",
            "Enabled",
            true,
            "Enable stale water and tar state protection.");
        BoundsPadding = BindSynced(
            "Liquid",
            "BoundsPadding",
            0.75f,
            "Meters added to liquid source and target bounds while validating stale water or tar state.");

        DebugLogging = Config.Bind(
            "Diagnostics",
            "DebugLogging",
            false,
            "Log rejected liquid updates, stale purges, and compatibility diagnostics. [Not Synced with Server]");
    }

    private ConfigEntry<T> BindSynced<T>(string section, string key, T defaultValue, string description)
    {
        ConfigEntry<T> entry = Config.Bind(
            section,
            key,
            defaultValue,
            description + " [Synced with Server]");
        SyncedConfigEntry<T> syncedEntry = SyncedConfig.AddConfigEntry(entry);
        syncedEntry.SynchronizedConfig = true;
        return entry;
    }

    private void InstallLiquidAndSceneModules()
    {
        RuntimePatchCompatibility.Initialize();

        _liquidHarmony = new Harmony(LiquidHarmonyId);
        _ = LiquidStateModule.TryInstall(_liquidHarmony);

        _liquidVolumeHarmony = new Harmony(LiquidVolumeHarmonyId);
        LiquidVolumeLifetimeInstaller.TryInstall(_liquidVolumeHarmony);

        _sceneCleanupHarmony = new Harmony(SceneCleanupHarmonyId);
        SceneCleanupInstaller.TryInstall(_sceneCleanupHarmony);
    }

    private void InstallCompatibilityModules()
    {
        _characterLifecycleHarmony = new Harmony(CharacterLifecycleHarmonyId);
        try
        {
            CharacterLifecycleCompatibility.TryInstall(_characterLifecycleHarmony);
        }
        catch (Exception ex)
        {
            Log.LogError($"Character lifecycle compatibility initialization failed safely: {ex}");
        }

        _magicPluginHarmony = new Harmony(MagicPluginHarmonyId);
        try
        {
            MagicPluginCompatibility.TryInstall(_magicPluginHarmony);
        }
        catch (Exception ex)
        {
            Log.LogError($"MagicPlugin compatibility initialization failed safely: {ex}");
        }
    }

    private void StopMagicPluginModule()
    {
        if (_magicPluginHarmony == null)
        {
            return;
        }

        bool replacementPatchesRemoved = TryUnpatch(_magicPluginHarmony, "MagicPlugin");
        if (!replacementPatchesRemoved)
        {
            Log.LogError(
                "Skipped restoring the original MagicPlugin patches because BlastedSwimmingTarredBugFix replacement removal failed.");
            return;
        }

        try
        {
            MagicPluginCompatibility.RestoreExternalPatchesAndReset();
            _magicPluginHarmony = null;
        }
        catch (Exception ex)
        {
            Log.LogError($"MagicPlugin compatibility state could not be restored: {ex}");
        }
    }

    private void StopCharacterLifecycleModule()
    {
        CreatureRemovalTracker.Clear();
        if (_characterLifecycleHarmony == null)
        {
            return;
        }

        if (TryUnpatch(_characterLifecycleHarmony, "Character lifecycle"))
        {
            CharacterLifecycleCompatibility.ResetInstallationState();
            _characterLifecycleHarmony = null;
        }
    }

    private void StopSceneCleanupModule()
    {
        if (_sceneCleanupHarmony == null)
        {
            return;
        }

        if (TryUnpatch(_sceneCleanupHarmony, "scene cleanup"))
        {
            SceneCleanupInstaller.ResetInstallationState();
            _sceneCleanupHarmony = null;
        }
    }

    private void StopLiquidVolumeModule()
    {
        if (_liquidVolumeHarmony == null)
        {
            return;
        }

        if (TryUnpatch(_liquidVolumeHarmony, "LiquidVolume lifetime"))
        {
            LiquidVolumeLifetimeInstaller.ResetInstallationState();
            _liquidVolumeHarmony = null;
        }
    }

    private void StopLiquidStateModule()
    {
        if (_liquidHarmony == null)
        {
            return;
        }

        try
        {
            if (LiquidStateModule.Uninstall(_liquidHarmony))
            {
                _liquidHarmony = null;
            }
        }
        catch (Exception ex)
        {
            Log.LogError($"Liquid state patches could not be fully removed: {ex}");
        }
    }

    internal static bool TryUnpatch(Harmony harmony, string capability)
    {
        Exception? unpatchException = null;
        try
        {
            harmony.UnpatchSelf();
        }
        catch (Exception ex)
        {
            unpatchException = ex;
        }

        try
        {
            foreach (var original in harmony.GetPatchedMethods())
            {
                string unpatchDetail = unpatchException == null
                    ? string.Empty
                    : $" UnpatchSelf also reported: {unpatchException}";
                string declaringType = original.DeclaringType?.FullName ?? "<unknown type>";
                Log.LogError(
                    $"{capability} patches could not be fully removed; BlastedSwimmingTarredBugFix still owns a patch on " +
                    $"{declaringType}.{original.Name}.{unpatchDetail}");
                return false;
            }
        }
        catch (Exception verificationException)
        {
            Log.LogError(
                $"Could not verify that {capability} patches were fully removed: {verificationException}" +
                (unpatchException == null ? string.Empty : $" UnpatchSelf also reported: {unpatchException}"));
            return false;
        }

        if (unpatchException != null)
        {
            Log.LogWarning(
                $"{capability} patch removal reported an error, but verification found no remaining owned patches: " +
                unpatchException.Message);
        }

        return true;
    }
}
