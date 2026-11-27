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
public sealed class LiquidStuckFixPlugin : BaseUnityPlugin
{
    public const string ModGuid = "sighsorry.blastedswimmingtarredbugfix";
    public const string ModName = "BlastedSwimmingTarredBugFix";
    public const string ModVersion = "1.2.6";

    internal const string MyPitsDontLeakGuid = "Azumatt.MyPitsDontLeak";
    internal const string ScenicGuid = "redseiko.valheim.scenic";

    private const string LiquidHarmonyId = ModGuid + ".LiquidState";
    private const string LiquidVolumeHarmonyId = ModGuid + ".LiquidVolumeLifetime";
    private const string SceneCleanupHarmonyId = ModGuid + ".SceneCleanup";
    private const string RuntimeHarmonyId = ModGuid + ".RuntimeOptimizations";
    private const string EquipmentModifierHarmonyId = ModGuid + ".EquipmentModifiers";
    private const string RuntimeObjectGuardsHarmonyId = ModGuid + ".RuntimeObjectGuards";
    private const string HeightmapCapacityHarmonyId = ModGuid + ".HeightmapCapacity";
    private const string PieceSnowMaterialHarmonyId = ModGuid + ".PieceSnowMaterial";
    private const string SupportLookupHarmonyId = ModGuid + ".SupportLookup";
    private const string HeightmapRebuildHarmonyId = ModGuid + ".HeightmapRebuild";
    private const string TtlInstanceLookupHarmonyId = ModGuid + ".TtlInstanceLookup";
    private const string SnowRebuildHarmonyId = ModGuid + ".SnowRebuild";
    private const string TerrainCompilerCleanupHarmonyId = ModGuid + ".TerrainCompilerCleanup";
    private const string CharacterLifecycleHarmonyId = ModGuid + ".CharacterLifecycle";
    private const string SessionPlayerListFontHarmonyId = ModGuid + ".SessionPlayerListFont";
    private const string CraftingTabSoundHarmonyId = ModGuid + ".CraftingTabSound";
    private const string BugRepellentHarmonyId = ModGuid + ".BugRepellent";

    private static readonly ConfigSync SyncedConfig = new(ModGuid)
    {
        DisplayName = ModName,
        CurrentVersion = ModVersion,
        MinimumRequiredVersion = ModVersion,
        ModRequired = true,
        // Keep server authority without exposing a separate locking setting.
        // ServerSync still permits its administrator and local-host exceptions.
        IsLocked = true
    };

    private Harmony? _liquidHarmony;
    private Harmony? _liquidVolumeHarmony;
    private Harmony? _sceneCleanupHarmony;
    private Harmony? _runtimeHarmony;
    private Harmony? _equipmentModifierHarmony;
    private Harmony? _runtimeObjectGuardsHarmony;
    private Harmony? _heightmapCapacityHarmony;
    private Harmony? _pieceSnowMaterialHarmony;
    private Harmony? _supportLookupHarmony;
    private Harmony? _heightmapRebuildHarmony;
    private Harmony? _ttlInstanceLookupHarmony;
    private Harmony? _snowRebuildHarmony;
    private Harmony? _terrainCompilerCleanupHarmony;
    private Harmony? _characterLifecycleHarmony;
    private Harmony? _sessionPlayerListFontHarmony;
    private Harmony? _craftingTabSoundHarmony;
    private Harmony? _bugRepellentHarmony;
    private BuildingBatchRenderer? _buildingRenderer;

    internal static ManualLogSource Log { get; private set; } = null!;
    internal static ManualLogSource ModLogger => Log;
    internal static ConfigEntry<bool> LiquidEnabled { get; private set; } = null!;

    private void Awake()
    {
        Log = Logger;
        BindConfiguration();
        InstallLiquidAndSceneModules();
        Harmony runtimeHarmony = new(RuntimeHarmonyId);
        _runtimeHarmony = runtimeHarmony;
        TryInitializeModule("Runtime optimizations", () => RuntimeOptimizations.Install(runtimeHarmony));
        Harmony equipmentHarmony = new(EquipmentModifierHarmonyId);
        _equipmentModifierHarmony = equipmentHarmony;
        TryInitializeModule("Equipment modifier reads", () => EquipmentModifierOptimization.Install(equipmentHarmony));
        Harmony objectGuardsHarmony = new(RuntimeObjectGuardsHarmonyId);
        _runtimeObjectGuardsHarmony = objectGuardsHarmony;
        TryInitializeModule("Runtime object guards", () => RuntimeObjectGuards.Install(objectGuardsHarmony));
        Harmony heightmapCapacityHarmony = new(HeightmapCapacityHarmonyId);
        _heightmapCapacityHarmony = heightmapCapacityHarmony;
        TryInitializeModule("Heightmap initialization capacity", () => HeightmapInitializeCapacity.Install(heightmapCapacityHarmony));
        Harmony pieceSnowMaterialHarmony = new(PieceSnowMaterialHarmonyId);
        _pieceSnowMaterialHarmony = pieceSnowMaterialHarmony;
        TryInitializeModule("Unchanged building snow material", () => PieceSnowMaterialOptimization.Install(pieceSnowMaterialHarmony));
        Harmony supportHarmony = new(SupportLookupHarmonyId);
        _supportLookupHarmony = supportHarmony;
        TryInitializeModule("Support lookup", () => SupportLookupOptimizations.Install(supportHarmony));
        Harmony heightmapHarmony = new(HeightmapRebuildHarmonyId);
        _heightmapRebuildHarmony = heightmapHarmony;
        TryInitializeModule("Heightmap rebuild lookup", () => HeightmapRebuildLookup.Install(heightmapHarmony));
        Harmony ttlLookupHarmony = new(TtlInstanceLookupHarmonyId);
        _ttlInstanceLookupHarmony = ttlLookupHarmony;
        TryInitializeModule("Scoped zone instance lookup", () => TtlInstanceLookup.Install(ttlLookupHarmony));
        Harmony snowHarmony = new(SnowRebuildHarmonyId);
        _snowRebuildHarmony = snowHarmony;
        TryInitializeModule("Unchanged snow rebuild", () => SnowRebuildOptimization.Install(snowHarmony));
        Harmony terrainCompilerHarmony = new(TerrainCompilerCleanupHarmonyId);
        _terrainCompilerCleanupHarmony = terrainCompilerHarmony;
        TryInitializeModule("Terrain compiler duplicate cleanup", () => TerrainCompilerCleanup.Install(terrainCompilerHarmony));
        InstallCompatibilityModules();
        Harmony bugRepellentHarmony = new(BugRepellentHarmonyId);
        _bugRepellentHarmony = bugRepellentHarmony;
        TryInitializeModule("Bug repellent synchronization", () => BugRepellentSync.TryInstall(bugRepellentHarmony));

        Log.LogInfo($"{ModName} {ModVersion} loaded");
    }

    private void Start()
    {
        // All BepInEx plugins have been discovered before checking whether the
        // standalone crafting sound fix already owns this responsibility.
        Harmony craftingTabSoundHarmony = new(CraftingTabSoundHarmonyId);
        _craftingTabSoundHarmony = craftingTabSoundHarmony;
        TryInitializeModule("Crafting tab sound", () => CraftingTabSound.TryInstall(craftingTabSoundHarmony));
        TryInitializeModule("Building render modes", () =>
        {
            if (UnityEngine.Application.isBatchMode || UnityEngine.SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;
            _buildingRenderer = gameObject.AddComponent<BuildingBatchRenderer>();
            _buildingRenderer.Configure(Config);
        });
    }

    private void Update()
    {
        if (CharacterLifecycleCompatibility.IsInstalled)
        {
            CreatureRemovalTracker.Update();
        }
    }

    private void OnEnable() { if (_buildingRenderer) _buildingRenderer!.enabled = true; }

    private void OnDisable()
    {
        if (_buildingRenderer) _buildingRenderer!.enabled = false;
    }

    private void OnDestroy()
    {
        if (_buildingRenderer) UnityEngine.Object.Destroy(_buildingRenderer);
        StopOptionalRuntimeModule(ref _pieceSnowMaterialHarmony, "unchanged building snow material", PieceSnowMaterialOptimization.Stop);
        StopOptionalRuntimeModule(ref _heightmapCapacityHarmony, "Heightmap initialization capacity", HeightmapInitializeCapacity.Stop);
        StopOptionalRuntimeModule(ref _runtimeObjectGuardsHarmony, "runtime object guards", RuntimeObjectGuards.Stop);
        StopOptionalRuntimeModule(ref _equipmentModifierHarmony, "equipment modifier reads", EquipmentModifierOptimization.Stop);
        StopOptionalRuntimeModule(ref _craftingTabSoundHarmony, "crafting tab sound", CraftingTabSound.Stop);
        StopOptionalRuntimeModule(ref _bugRepellentHarmony, "bug repellent synchronization", BugRepellentSync.Stop);
        StopOptionalRuntimeModule(ref _ttlInstanceLookupHarmony, "scoped zone instance lookup", TtlInstanceLookup.Stop);
        StopOptionalRuntimeModule(ref _snowRebuildHarmony, "unchanged snow rebuild", SnowRebuildOptimization.Stop);
        StopOptionalRuntimeModule(ref _terrainCompilerCleanupHarmony, "terrain compiler duplicate cleanup", TerrainCompilerCleanup.Stop);
        StopOptionalRuntimeModule(ref _heightmapRebuildHarmony, "heightmap rebuild lookup", HeightmapRebuildLookup.Stop);
        StopSupportLookupModule();
        StopRuntimeModule();
        StopCharacterLifecycleModule();
        StopSceneCleanupModule();
        StopLiquidVolumeModule();
        StopLiquidStateModule();
        StopSessionPlayerListFontModule();
    }

    private void BindConfiguration()
    {
        LiquidEnabled = BindSynced(
            "Liquid",
            "Enabled",
            true,
            "Enable stale water and tar state protection.");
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
        Harmony liquidHarmony = new(LiquidHarmonyId);
        _liquidHarmony = liquidHarmony;
        TryInitializeModule("Liquid state", () => _ = LiquidStateModule.TryInstall(liquidHarmony));

        Harmony liquidVolumeHarmony = new(LiquidVolumeHarmonyId);
        _liquidVolumeHarmony = liquidVolumeHarmony;
        TryInitializeModule(
            "LiquidVolume lifetime compatibility",
            () => LiquidVolumeLifetimeInstaller.TryInstall(liquidVolumeHarmony));

        Harmony sceneCleanupHarmony = new(SceneCleanupHarmonyId);
        _sceneCleanupHarmony = sceneCleanupHarmony;
        TryInitializeModule(
            "Integrated scene cleanup",
            () => SceneCleanupInstaller.TryInstall(sceneCleanupHarmony));
    }

    private void InstallCompatibilityModules()
    {
        Harmony characterLifecycleHarmony = new(CharacterLifecycleHarmonyId);
        _characterLifecycleHarmony = characterLifecycleHarmony;
        TryInitializeModule(
            "Character lifecycle compatibility",
            () => CharacterLifecycleCompatibility.TryInstall(characterLifecycleHarmony));

        Harmony sessionPlayerListFontHarmony = new(SessionPlayerListFontHarmonyId);
        _sessionPlayerListFontHarmony = sessionPlayerListFontHarmony;
        TryInitializeModule(
            "F2 player-list font compatibility",
            () => SessionPlayerListFontFix.TryInstall(sessionPlayerListFontHarmony));
    }

    private static void TryInitializeModule(string capability, Action install)
    {
        try
        {
            install();
        }
        catch (Exception ex)
        {
            Log.LogError($"{capability} initialization failed safely: {ex}");
        }
    }

    private static void StopOptionalRuntimeModule(ref Harmony? harmony, string capability, Action stop)
    {
        try
        {
            // Disable helpers and release their state before removing their own hooks.
            stop();
        }
        catch (Exception ex)
        {
            Log.LogWarning($"{capability} cleanup failed: {ex}");
        }
        if (harmony != null && TryUnpatch(harmony, capability))
            harmony = null;
    }

    private void StopSessionPlayerListFontModule()
    {
        if (_sessionPlayerListFontHarmony == null)
        {
            SessionPlayerListFontFix.Dispose();
            return;
        }

        if (TryUnpatch(_sessionPlayerListFontHarmony, "F2 player-list font compatibility"))
        {
            SessionPlayerListFontFix.Dispose();
            _sessionPlayerListFontHarmony = null;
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

    private void StopRuntimeModule()
    {
        if (_runtimeHarmony == null)
        {
            return;
        }

        // Stop optimized paths and release cached fade state before removing hooks.
        RuntimeOptimizations.Stop();
        if (TryUnpatch(_runtimeHarmony, "runtime optimizations"))
        {
            _runtimeHarmony = null;
        }
    }

    private void StopSupportLookupModule()
    {
        SupportLookupOptimizations.Stop();
        if (_supportLookupHarmony != null && TryUnpatch(_supportLookupHarmony, "support lookup"))
        {
            SupportLookupOptimizations.ResetInstallationState();
            _supportLookupHarmony = null;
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
