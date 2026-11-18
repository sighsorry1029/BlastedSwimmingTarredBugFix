using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BepInEx;
using BepInEx.Configuration;

internal static class Program
{
    private const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    [DllImport("mono-2.0-sgen.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_add_internal_call(string name, IntPtr callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int OffsetCall();
    private static readonly OffsetCall Offset = () => 0;

    private static int Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("final mod DLL, original Managed directory, BepInEx core required");
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (string dir in new[] { args[1], args[2], AppDomain.CurrentDomain.BaseDirectory })
            {
                string path = Path.Combine(dir, name);
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        string sandbox = Path.Combine(Path.GetTempPath(), "BlastedConfigChecks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        typeof(Paths).GetMethod("SetExecutablePath", F)!.Invoke(null,
            new object[] { Path.Combine(sandbox, "valheim.exe"), Path.Combine(sandbox, "BepInEx"), args[1], new[] { args[1], args[2] } });
        Type helperType = typeof(Paths).Assembly.GetType("BepInEx.ThreadingHelper", true)!;
        object helper = FormatterServices.GetUninitializedObject(helperType);
        helperType.GetField("_invokeLock", F)!.SetValue(helper, new object());
        helperType.GetProperty("Instance", F)!.SetValue(null, helper);
        mono_add_internal_call("UnityEngine.Object::GetOffsetOfInstanceIDInCPlusPlusObject", Marshal.GetFunctionPointerForDelegate(Offset));
        try
        {
            // Delay loading the Unity-derived plugin type until dependency resolution exists.
            return (int)typeof(Program).Assembly.GetType("Checks", true)!.GetMethod("Run", F)!
                .Invoke(null, new object[] { args[0], sandbox })!;
        }
        catch (Exception e) { System.Console.Error.WriteLine(e); return 1; }
        finally { helperType.GetProperty("Instance", F)!.SetValue(null, null); }
    }
}

internal static class Checks
{
    private const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static int assertions;
    private static void Check(bool condition, string message)
    { assertions++; if (!condition) throw new Exception(message); }
    private static object? Get(object instance, string field) => instance.GetType().GetField(field, F)!.GetValue(instance);
    private static void Set(object instance, string field, object? value) => instance.GetType().GetField(field, F)!.SetValue(instance, value);
    private static object? Call(object instance, string method, params object?[] args) => instance.GetType().GetMethod(method, F)!.Invoke(instance, args);

    internal static int Run(string dll, string sandbox)
    {
        Assembly mod = Assembly.LoadFrom(dll);
        Type pluginType = mod.GetType("BlastedSwimmingTarredBugFix.LiquidStuckFixPlugin", true)!;
        object plugin = FormatterServices.GetUninitializedObject(pluginType);
        object sync = pluginType.GetField("SyncedConfig", F)!.GetValue(null)!;
        Type syncType = sync.GetType();
        Check(syncType.Assembly == mod, "checks use the embedded final ServerSync, not a test copy");
        Check((bool)syncType.GetProperty("IsLocked", F)!.GetValue(sync)!, "server locking is enabled before any config binding");
        Check(Get(sync, "lockedConfig") == null, "fixed lock does not require a hidden config entry");
        Check(pluginType.GetProperty("LockConfiguration", F) == null && pluginType.GetProperty("BoundsPadding", F) == null,
            "removed options have no plugin config properties");
        Check(mod.GetType("BlastedSwimmingTarredBugFix.TerrainReadyQueue") == null, "retired queue implementation is absent");
        foreach (string name in new[] { "TerrainCompilerCleanup", "SnowRebuildOptimization", "HeightmapRebuildLookup" })
            Check(mod.GetType("BlastedSwimmingTarredBugFix." + name) != null, name + " remains available");
        Type liquid = mod.GetType("BlastedSwimmingTarredBugFix.LiquidGuard", true)!;
        Check(liquid.GetField("BoundsPadding", F)!.GetRawConstantValue()!.Equals(0.75f), "bounds padding preserves 0.75m behavior");
        Check(liquid.GetField("ActualOverlapPadding", F)!.GetRawConstantValue()!.Equals(0.35f), "actual overlap policy remains separate");

        ConfigFile fresh = Bind(plugin, pluginType, Path.Combine(sandbox, "fresh.cfg"));
        Check(fresh.Count == 1, "fresh config exposes exactly one option");
        Check(fresh.Keys.Single().Equals(new ConfigDefinition("Liquid", "Enabled")), "only Liquid.Enabled is exposed");
        Check(fresh[new ConfigDefinition("Liquid", "Enabled")].BoxedValue.Equals(true), "fresh Enabled default is true");
        fresh.Save();
        string serialized = File.ReadAllText(fresh.ConfigFilePath);
        Check(!serialized.Contains("TerrainReadyQueueCapacity") && !serialized.Contains("LockConfiguration") && !serialized.Contains("BoundsPadding"),
            "fresh config has no removed or hidden keys");

        // Reset only the test instance's registrations so a second config can exercise legacy values.
        object allConfigs = Get(sync, "allConfigs")!;
        allConfigs.GetType().GetMethod("Clear")!.Invoke(allConfigs, null);
        string legacyPath = Path.Combine(sandbox, "legacy.cfg");
        File.WriteAllText(legacyPath, "[Synchronization]\nLockConfiguration = false\n\n[Liquid]\nEnabled = false\nBoundsPadding = 100\n\n[Runtime optimizations]\nTerrainReadyQueueCapacity = 128\n");
        ConfigFile legacy = Bind(plugin, pluginType, legacyPath);
        Check(legacy.Count == 1, "legacy cfg does not rebind removed entries");
        Check(!legacy.ContainsKey(new ConfigDefinition("Liquid", "BoundsPadding")) &&
              !legacy.ContainsKey(new ConfigDefinition("Synchronization", "LockConfiguration")) &&
              !legacy.ContainsKey(new ConfigDefinition("Runtime optimizations", "TerrainReadyQueueCapacity")), "stale knobs remain unbound");
        ConfigEntryBase enabled = legacy[new ConfigDefinition("Liquid", "Enabled")];
        Check(enabled.BoxedValue.Equals(false), "existing Enabled=false is preserved");
        Check((bool)syncType.GetProperty("IsLocked", F)!.GetValue(sync)!, "legacy LockConfiguration=false cannot unlock settings");
        object entry = ((IEnumerable)allConfigs).Cast<object>().Single();
        Check((bool)Get(entry, "SynchronizedConfig")!, "remaining option is synchronized");
        Check(ReferenceEquals(entry.GetType().GetProperty("BaseConfig", F)!.GetValue(entry), enabled), "sync points to actual retained config entry");

        FieldInfo exempt = syncType.GetField("lockExempt", F)!;
        FieldInfo processing = syncType.GetField("ProcessingServerUpdate", F)!;
        MethodInfo writable = syncType.GetMethod("isWritableConfig", F)!;
        bool CanWrite() => (bool)writable.Invoke(null, new[] { entry })!;
        bool ReadOnly()
        {
            Call(sync, "serverLockedSettingChanged");
            object tag = enabled.Description.Tags.Single(t => t.GetType().FullName == "ServerSync.ConfigurationManagerAttributes");
            return (bool)tag.GetType().GetField("ReadOnly", F)!.GetValue(tag)!;
        }
        processing.SetValue(null, true);
        try
        {
            Check(CanWrite() && !ReadOnly(), "standalone/source-of-truth can edit Enabled while locking is fixed");
            Set(sync, "isSourceOfTruth", false);
            Set(entry, "LocalBaseValue", false);
            enabled.BoxedValue = true; // Model receipt of a server value, using actual ServerSync permission code below.
            exempt.SetValue(null, false);
            Check(!CanWrite() && ReadOnly(), "ordinary connected client sees synchronized Enabled as read-only");
            Check((bool)syncType.GetProperty("IsLocked", F)!.GetValue(sync)!, "ordinary client is locked without locking config");
            exempt.SetValue(null, true);
            Check(CanWrite() && !ReadOnly(), "server-authorized administrator retains edit permission");
            Check(!(bool)syncType.GetProperty("IsLocked", F)!.GetValue(sync)!, "existing administrator exemption is preserved");
            exempt.SetValue(null, false);
            Check(!CanWrite() && ReadOnly(), "removing administrator exemption restores locking");
            Set(sync, "isSourceOfTruth", true);
            Check(CanWrite() && !ReadOnly(), "server/source-of-truth remains editable");
            Set(sync, "isSourceOfTruth", false);
            Call(sync, "resetConfigsFromServer");
            Set(sync, "isSourceOfTruth", true);
            Check(enabled.BoxedValue.Equals(false), "disconnect reset restores previous local Enabled=false");
            Check(Get(entry, "LocalBaseValue") == null && CanWrite() && !ReadOnly(), "disconnect removes remote baseline and restores local editing");
            Check(Get(sync, "lockedConfig") == null, "permission flow never creates a hidden locking entry");
        }
        finally
        {
            exempt.SetValue(null, false);
            Set(sync, "isSourceOfTruth", true);
            processing.SetValue(null, false);
        }
        System.Console.WriteLine($"PASS: {assertions} final merged configuration checks. Real BepInEx config binding and embedded ServerSync permission/reset methods; no game or network session.");
        return 0;
    }

    private static ConfigFile Bind(object plugin, Type pluginType, string path)
    {
        var config = new ConfigFile(path, false);
        typeof(BaseUnityPlugin).GetField("<Config>k__BackingField", F)!.SetValue(plugin, config);
        pluginType.GetMethod("BindConfiguration", F)!.Invoke(plugin, null);
        return config;
    }
}
