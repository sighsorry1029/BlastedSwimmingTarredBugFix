using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using UnityEngine;

// Run once in an empty built-in-pipeline Unity Editor process with original Valheim client assemblies.
// The test drives real group lifecycle, MaterialMan and damage methods without a networked world.

public static class BatchManagerFixture
{
    private const BindingFlags Members = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static int checks;
    private static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception(why);
        checks++;
        Debug.Log("BATCH_MANAGER_OK " + why);
    }
    private static void Field(object instance, string name, object value) => instance.GetType().GetField(name, Members).SetValue(instance, value);
    private static object Field(object instance, string name) => instance.GetType().GetField(name, Members).GetValue(instance);
    private static object Call(object instance, string name, params object[] args) => instance.GetType().GetMethod(name, Members).Invoke(instance, args);
    private static object CellFor(IDictionary membership, object piece) => Field(membership[piece], "Item1");
    private static string core, managed;
    private static uint nextZdoId;

    private static void RegisterView(Component scene, object zdo, Component view)
    {
        var idType = zdo.GetType().GetField("m_uid", Members).FieldType;
        Field(zdo, "m_uid", Activator.CreateInstance(idType, new object[] { 1L, ++nextZdoId }));
        Call(scene, "AddInstance", zdo, view);
    }

    private static void BeforeOtherMaterialWrite() { }

    private static void CheckNativeProperties(Component materialManager, MeshRenderer[] sources, object cell,
        Action rebuild, Action<bool> wait)
    {
        int snow = Shader.PropertyToID("_SnowLevel"), uv = Shader.PropertyToID("_UVOffset");
        var sourceValue = new[] { 0.33333334f, 0.40000004f };
        var offsets = new[] { new Vector4(.125f, -.625f, 1, 0), new Vector4(.25f, .5f, 0, 1) };
        var write = materialManager.GetType().GetMethods().Single(m => m.Name == "SetValue" && m.IsGenericMethodDefinition);
        var setSnow = write.MakeGenericMethod(typeof(float));
        var setOffset = write.MakeGenericMethod(typeof(Vector4));
        for (int i = 0; i < sources.Length; i++)
        {
            var go = sources[i].gameObject;
            setSnow.Invoke(materialManager, new object[] { go, snow, sourceValue[i % 2], false });
            setOffset.Invoke(materialManager, new object[] { go, uv, offsets[i % 2], false });
        }
        Call(materialManager, "Update");
        Check(sources.All(r => !r.forceRenderingOff), "a new native snow input releases the previous dry proxy immediately");
        rebuild();
        wait(true);
        var group = ((IList)Field(cell, "Groups")).Cast<object>().Single();
        var batches = ((IList)Field(group, "_batches")).Cast<object>().ToArray();
        var seen = new HashSet<float>();
        var block = new MaterialPropertyBlock();
        foreach (var batch in batches)
        {
            ((Renderer)Field(batch, "Item4")).GetPropertyBlock(block);
            int key = Array.IndexOf(sourceValue, block.GetFloat(snow));
            Check(key >= 0 && block.HasFloat(snow) && block.GetVector(uv).Equals(offsets[key]),
                "the proxy receives the original full precision snow and UV values");
            seen.Add(sourceValue[key]);
        }
        Check(batches.Length == 2 && seen.Count == 2, "distinct visual property values receive separate proxy meshes");
        // A later hook may inject an extra key into the shared buffer. Our observer must
        // relinquish these sources even when their two known values still compare equal.
        var harmonyAssembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "0Harmony");
        var foreign = Activator.CreateInstance(harmonyAssembly.GetType("HarmonyLib.Harmony"), "fixture.other.material.writer");
        var update = materialManager.GetType().GetNestedType("PropertyContainer", Members).GetMethod("UpdateBlock", Members);
        var hook = Activator.CreateInstance(harmonyAssembly.GetType("HarmonyLib.HarmonyMethod"),
            new object[] { typeof(BatchManagerFixture).GetMethod(nameof(BeforeOtherMaterialWrite), Members) });
        var patch = foreign.GetType().GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 6);
        try
        {
            patch.Invoke(foreign, new object[] { update, hook, null, null, null, null });
            wait(false);
            rebuild();
            Check(sources.All(r => !r.forceRenderingOff), "a late foreign material hook keeps overrides on original renderers");
        }
        finally { Call(foreign, "UnpatchSelf"); }
        rebuild();
        wait(true);
        sources[0].GetPropertyBlock(block);
        block.SetFloat("_ExternalModValue", 2f);
        sources[0].SetPropertyBlock(block);
        wait(false);
        rebuild();
        Check(sources.All(r => !r.forceRenderingOff), "an external block retaining the same snow and UV plus another key stays native");
        foreach (var r in sources)
        {
            Call(materialManager, "ResetValue", r.gameObject, snow);
            Call(materialManager, "ResetValue", r.gameObject, uv);
        }
        Call(materialManager, "Update");
        rebuild();
        wait(true);
    }

    private static Assembly Resolve(object _, ResolveEventArgs args)
    {
        string filename = new AssemblyName(args.Name).Name + ".dll";
        foreach (var folder in new[] { core, managed }) if (File.Exists(Path.Combine(folder, filename))) return Assembly.LoadFrom(Path.Combine(folder, filename));
        return null;
    }

    private static bool BoolValue(object entry) => (bool)entry.GetType().GetProperty("BoxedValue").GetValue(entry);
    private static void SetBool(object entry, bool value) => entry.GetType().GetProperty("BoxedValue").SetValue(entry, value);
    private static bool Effective(Component driver, string property) => (bool)driver.GetType().GetProperty(property, Members).GetValue(driver);

    private static object CheckSettings(Component driver, Assembly bep, Assembly game, string directory)
    {
        var registry = (IDictionary)game.GetType("Terminal", true).GetField("commands", Members).GetValue(null);
        var configType = bep.GetType("BepInEx.Configuration.ConfigFile", true);
        string path = Path.Combine(directory, "render.cfg");
        var config = Activator.CreateInstance(configType, new object[] { path, true });
        Call(driver, "Configure", config);
        object Entry(string key) => configType.GetProperty("Item", new[] { typeof(string), typeof(string) })
            .GetValue(config, new object[] { "Client rendering", key });
        var merge = Entry("Building render mode");
        var benchmark = Entry("Building render benchmark");
        Check(((Array)Call(config, "GetConfigEntries")).Length == 2 && BoolValue(merge) && !BoolValue(benchmark)
            && Effective(driver, "WantsMerge"), "fresh configuration enables building merging and leaves the benchmark off");
        Check(!registry.Keys.Cast<string>().Any(k => k.StartsWith("blasted_", StringComparison.OrdinalIgnoreCase)),
            "configuring building rendering leaves the console command registry free of Blasted commands");

        SetBool(merge, false);
        config = Activator.CreateInstance(configType, new object[] { path, true });
        Call(driver, "Configure", config);
        merge = Entry("Building render mode");
        benchmark = Entry("Building render benchmark");
        Check(!BoolValue(merge) && !Effective(driver, "WantsMerge"), "a saved choice to disable merging survives a reload");

        SetBool(benchmark, true);
        Call(driver, "LateUpdate");
        Check(BoolValue(benchmark) && !Effective(driver, "IsBenchmarking") && !Effective(driver, "WantsMerge"),
            "checking benchmark before joining a world leaves a pending request");
        SetBool(benchmark, false);
        Call(driver, "LateUpdate");
        Check(!BoolValue(benchmark) && !Effective(driver, "IsBenchmarking"), "a pending request can be unchecked in the menu");

        SetBool(merge, true);
        Check(Effective(driver, "WantsMerge"), "the local merge checkbox enables rendering");
        SetBool(benchmark, true);
        CheckBenchmarkWindows(driver, merge, benchmark);
        var serialized = File.ReadAllText(path);
        Check(serialized.IndexOf("Building render mode = true", StringComparison.OrdinalIgnoreCase) >= 0 &&
            serialized.IndexOf("Building render benchmark = false", StringComparison.OrdinalIgnoreCase) >= 0,
            "benchmark teardown persists the saved rendering selection and the unchecked benchmark");
        return merge;
    }

    private static void CheckBenchmarkWindows(Component driver, object mergeSetting, object benchmarkSetting)
    {
        var mod = driver.GetType().Assembly;
        var benchType = mod.GetType("BlastedSwimmingTarredBugFix.BuildingBatchBenchmark", true);
        var bench = Activator.CreateInstance(benchType, Members, null, new object[] { null, null }, null);
        Field(driver, "_benchmark", bench);
        var record = benchType.GetMethod("RecordFrame", Members);
        bool Wants(string setting) => (bool)benchType.GetProperty(setting, Members).GetValue(bench);
        object[] sample = { .01d, .5d, 0, .2d, 0, 0, .1d };
        bool Record(double seconds)
        {
            sample[0] = seconds;
            return (bool)record.Invoke(bench, sample);
        }
        try
        {
            Check(!Wants("WantsMerge") && !Effective(driver, "WantsMerge") && BoolValue(mergeSetting), "benchmark surveys original geometry without rewriting the checked merge setting");
            Call(bench, "BeginTiming");
            foreach (var phase in new[] { 0, 1, 2 })
            {
                Call(bench, "ResetWindow");
                Check(!Record(.01) && !Record(2.1), "phase starts with a discarded interval and unsampled warmup");
                if (phase == 0)
                {
                    for (int i = 0; i < 298; i++) Record(.25);
                    Call(bench, "ResetWindow");
                    Check(!Record(.01) && !Record(2.1), "interrupted partial window warms up again");
                }
                for (int section = 0; section < 3; section++)
                {
                    Check(Wants("WantsMerge") == (phase == 1) && Effective(driver, "WantsMerge") == (phase == 1),
                        "off / on+color / off policy applies through window " + (phase * 3 + section + 1));
                    if (section > 0) Check(!Record(.2), "window drops the preceding log-write interval");
                    bool finished = false;
                    for (int i = 0; i < 300; i++)
                    {
                        double seconds = phase == 1 ? .005 : .01;
                        if (phase == 0 && section == 2 && i >= 290) seconds = .1;
                        finished = Record(seconds);
                        if (finished && i < 299) throw new Exception("benchmark completed before the end of a window");
                    }
                    Check(finished == (phase == 2 && section == 2), "only the ninth 300-frame window completes the benchmark");
                }
            }
            var summary = (string[])Field(bench, "_summaries");
            Check(summary[0].Contains("frames=900 frameMs(avg/p95/p99)=11.00/10.00/100.00"),
                "Off1 computes P99 from 900 original intervals and excludes the interrupted window");
            Check(summary[1].Contains("frames=900 frameMs(avg/p95/p99)=5.00/5.00/5.00") &&
                summary[1].Contains("coverage=no-audited-sources"),
                "On reports empty coverage explicitly and keeps its samples separate");
            Check(summary[2].Contains("frames=900 frameMs(avg/p95/p99)=10.00/10.00/10.00"),
                "Off2 begins with a fresh set of 900 samples");
        }
        finally { Call(driver, "EndBenchmark", new object[] { null }); }
        Check(!BoolValue(benchmarkSetting) && !Effective(driver, "IsBenchmarking") && Effective(driver, "WantsMerge"),
            "completion unchecks the benchmark and returns to the saved merge setting");

        void Arm()
        {
            SetBool(benchmarkSetting, true);
            var interrupted = Activator.CreateInstance(benchType, Members, null, new object[] { null, null }, null);
            Field(driver, "_benchmark", interrupted);
        }
        Arm();
        SetBool(mergeSetting, false);
        SetBool(benchmarkSetting, false);
        Call(driver, "LateUpdate");
        Check(!Effective(driver, "IsBenchmarking") && !BoolValue(mergeSetting) && !Effective(driver, "WantsMerge"),
            "unchecking a running benchmark respects a merge preference changed during the run");
        SetBool(mergeSetting, true);
        Arm();
        Call(driver, "LateUpdate");
        Check(!BoolValue(benchmarkSetting) && !Effective(driver, "IsBenchmarking") && Effective(driver, "WantsMerge"),
            "losing the local world cancels the benchmark without rearming it");
        Arm();
        Call(driver, "OnDisable");
        Check(!BoolValue(benchmarkSetting) && !Effective(driver, "IsBenchmarking") && Effective(driver, "WantsMerge"),
            "disabling the renderer clears the benchmark request and restores the configured mode");
    }

    public static void Run() => Run(false);
    public static void RunVisual() => Run(true);

    // A native, mixed LOD owned by a synthetic WearNTear. A single snow renderer participates
    // in both levels, while WET is a particle system and has no mesh for the proxy to bake.
    internal static LODGroup CreateMixedLod(Component piece, MeshRenderer high, MeshRenderer low,
        Func<Transform, string, Vector3, int, MeshRenderer> addPanel, float near, float far)
    {
        var worn = (GameObject)Field(piece, "m_worn");
        var broken = (GameObject)Field(piece, "m_broken");
        var layer = high.gameObject.layer;
        var snow = addPanel(piece.transform, "winter layer", Vector3.up * .2f, layer);
        Field(piece, "m_snow", snow);
        snow.gameObject.SetActive(false);
        var wet = new GameObject("rain emitter");
        wet.SetActive(false);
        wet.transform.SetParent(piece.transform, false);
        wet.layer = layer;
        wet.AddComponent<ParticleSystem>();
        Field(piece, "m_wet", wet);
        Field(piece, "m_healthPercentage", 1f);
        Field(piece, "m_autoCreateFragments", true);
        Field(piece, "m_fragmentRoots", new[] { (GameObject)Field(piece, "m_new"), worn, broken });
        var lod = piece.gameObject.AddComponent<LODGroup>();
        lod.SetLODs(new[] {
            new LOD(near, new Renderer[] { wet.GetComponent<ParticleSystemRenderer>(), high,
                addPanel(worn.transform, "worn detailed", Vector3.zero, layer),
                addPanel(broken.transform, "broken detailed", Vector3.zero, layer), snow }),
            new LOD(far, new Renderer[] { low,
                addPanel(worn.transform, "worn distant", Vector3.zero, layer),
                addPanel(broken.transform, "broken distant", Vector3.zero, layer), snow })
        });
        lod.size = 2f;
        lod.localReferencePoint = Vector3.zero;
        return lod;
    }

    private static void CheckMixedLods(Component driver, Component materialManager,
        Func<string, Vector3, Component> addPiece, Func<Transform, string, Vector3, int, MeshRenderer> addPanel, Action flush)
    {
        var pieces = new List<Component>();
        var bodies = new List<MeshRenderer>();
        var natives = new List<Renderer>();
        var unsupported = new List<MeshRenderer>();
        var readableHigh = new List<MeshRenderer>();
        var unreadableLow = new List<MeshRenderer>();
        var initiallyWet = new List<Component>();
        var initiallyWetBodies = new List<MeshRenderer>();
        var lods = new List<LODGroup>();
        string[] cases = { "eligible", "unknown", "shared body", "missing low", "unreadable low", "active wet", "external", "object-space noise", "ambiguous models" };
        for (int c = 0; c < cases.Length; c++)
        {
            for (int i = 0; i < 8; i++)
            {
                var piece = addPiece("fixture_unlisted_mixed_floor", new Vector3(2048 + 32 * c + i * .7f, 2, 2));
                var intact = ((GameObject)Field(piece, "m_new")).transform;
                var high = addPanel(intact, "high panel", Vector3.zero, 0);
                var low = addPanel(intact, "low panel", Vector3.zero, 0);
                var lod = CreateMixedLod(piece, high, low, addPanel, .18f, .06f);
                var levels = lod.GetLODs();
                if (cases[c] == "unknown" || cases[c] == "external")
                {
                    var other = addPanel(cases[c] == "external" ? piece.transform.parent : piece.transform, "unrecognized", Vector3.up, 0);
                    other.gameObject.SetActive(false);
                    levels[0].renderers = levels[0].renderers.Concat(new[] { other }).ToArray();
                }
                else if (cases[c] == "shared body") levels[1].renderers = levels[1].renderers.Concat(new[] { high }).ToArray();
                else if (cases[c] == "missing low")
                {
                    levels[1].renderers = levels[1].renderers.Where(r => r != low).ToArray();
                    low.enabled = false;
                }
                else if (cases[c] == "unreadable low")
                {
                    var filter = low.GetComponent<MeshFilter>();
                    filter.sharedMesh = UnityEngine.Object.Instantiate(filter.sharedMesh);
                    filter.sharedMesh.UploadMeshData(true);
                    readableHigh.Add(high);
                    unreadableLow.Add(low);
                }
                else if (cases[c] == "object-space noise")
                {
                    var wood = new Material(high.sharedMaterial);
                    wood.SetFloat("_ValueNoise", .5f);
                    wood.SetFloat("_ValueNoiseVertex", 0f);
                    high.sharedMaterial = low.sharedMaterial = wood;
                }
                else if (cases[c] == "ambiguous models")
                {
                    ((GameObject)Field(piece, "m_worn")).SetActive(true);
                }
                else if (cases[c] == "active wet")
                {
                    ((GameObject)Field(piece, "m_wet")).SetActive(true);
                    initiallyWet.Add(piece);
                    initiallyWetBodies.Add(high);
                    initiallyWetBodies.Add(low);
                }
                lod.SetLODs(levels);
                if (c == 0)
                {
                    pieces.Add(piece);
                    lods.Add(lod);
                    bodies.Add(high);
                    bodies.Add(low);
                    natives.AddRange(levels.SelectMany(level => level.renderers).Where(r => r != high && r != low));
                }
                else if (cases[c] != "unreadable low" && cases[c] != "active wet") { unsupported.Add(high); unsupported.Add(low); }
                Call(piece, "Start");
            }
        }
        bool Restored() => bodies.All(r => !r.forceRenderingOff);
        var originalLayout = lods.Select(l => l.GetLODs()).ToArray();
        var camera = new GameObject("near-stage camera").AddComponent<Camera>();
        camera.enabled = false;
        camera.fieldOfView = 60f;
        var target = new RenderTexture(64, 64, 16);
        float previousBias = QualitySettings.lodBias;
        int previousMaxLod = QualitySettings.maximumLODLevel;
        void View(IList<MeshRenderer> sources, float distance = 2f)
        {
            var center = (sources[0].transform.position + sources[sources.Count - 1].transform.position) * .5f;
            camera.transform.position = center - Vector3.forward * distance;
            camera.Render();
        }
        try
        {
            QualitySettings.lodBias = 1f;
            QualitySettings.maximumLODLevel = 0;
            camera.targetTexture = target;
            flush();
            View(bodies);
            Check(bodies.All(r => r.forceRenderingOff), "eight mixed LOD pieces merge in the near band");
            Check(lods.Select((lod, i) => lod.enabled && lod.GetLODs().Select((level, j) =>
                level.renderers.SequenceEqual(originalLayout[i][j].renderers)).All(equal => equal)).All(equal => equal) &&
                natives.All(r => !r.forceRenderingOff), "native LOD membership, inactive damage, rain particles and snow stay under vanilla control");
            foreach (var source in unsupported)
            {
                camera.transform.position = source.transform.position - Vector3.forward * 2;
                camera.Render();
                Check(!source.forceRenderingOff, "unknown members, shared geometry, missing LODs, ambiguous models and object-space noise remain native");
            }
            foreach (float distance in new[] { 2f, 25f, 2f })
            {
                View(readableHigh, distance);
                Check(readableHigh.All(r => r.forceRenderingOff == (distance == 2f)) &&
                    unreadableLow.All(r => !r.forceRenderingOff), "near ownership follows the camera; unreadable far geometry stays native");
            }
            camera.orthographic = true;
            camera.Render();
            Check(readableHigh.All(r => !r.forceRenderingOff), "orthographic camera restores native LOD ownership");
            camera.orthographic = false;
            var owners = (IDictionary)Field(driver, "_mergedOwners");
            var tail = readableHigh[readableHigh.Count - 1];
            var position = tail.transform.localPosition;
            tail.transform.localPosition += Vector3.up * .1f;
            View(readableHigh);
            Check(readableHigh.All(r => !r.forceRenderingOff),
                "the first near camera leaves the whole group native after an offscreen source moves");
            tail.transform.localPosition = position;
            View(readableHigh);
            Check(readableHigh.All(r => !r.forceRenderingOff), "a second camera cannot reacquire a rejected group");
            void NativeAudit()
            {
                // Editor batchmode runs these calls without advancing Unity's clock.
                foreach (var cellToCheck in ((IDictionary)Field(driver, "_cells")).Values)
                    Field(cellToCheck, "NextNativeAudit", -1f);
                Call(driver, "Frame");
            }
            NativeAudit();
            Check(!owners.Contains(tail), "the next source audit releases the rejected group");
            flush();
            View(readableHigh);
            Check(readableHigh.All(r => r.forceRenderingOff), "a fresh batch can acquire the restored sources");
            View(readableHigh, 25f);
            tail.transform.localPosition += Vector3.up * .1f;
            for (int i = 0; i < 64 && owners.Contains(tail); i++) NativeAudit();
            Check(!owners.Contains(tail) && readableHigh.All(r => !r.forceRenderingOff),
                "the background sweep finds an offscreen edit even without another camera transition");
            tail.transform.localPosition = position;
            flush();
            View(initiallyWetBodies);
            Check(initiallyWetBodies.All(r => r.forceRenderingOff) && initiallyWet.All(p =>
                !((GameObject)Field(p, "m_wet")).GetComponent<ParticleSystemRenderer>().forceRenderingOff),
                "pieces initially exposed to rain merge the body and keep native particles");
            View(bodies);
            var changed = pieces[0];
            var cell = CellFor((IDictionary)Field(driver, "_membership"), changed);
            changed.gameObject.SetActive(false);
            for (int i = 0; i < 40 && !Restored(); i++) Call(driver, "Frame");
            Check(Restored(), "deactivating a tracked world root releases the old group");
            // Drive the delayed rebuild while this registered root is still asleep.
            flush();
            changed.gameObject.SetActive(true);
            Field(cell, "NextRecoveryCheck", -1f);
            for (int i = 0; i < 40 && !bodies[0].forceRenderingOff; i++)
            {
                Call(driver, "Frame");
                View(bodies);
            }
            Check(bodies.All(r => r.forceRenderingOff), "reactivating the same root recovers without a second Start or other cell changes");
            var wetEffect = (GameObject)Field(changed, "m_wet");
            var snow = (MeshRenderer)Field(changed, "m_snow");
            Call(changed, "Highlight");
            Call(materialManager, "Update");
            Check(Restored() && bodies[0].HasPropertyBlock(), "hammer highlight immediately restores the mixed body");
            Call(changed, "ResetHighlight");
            Call(materialManager, "Update");
            flush();
            View(bodies);
            Check(bodies.All(r => r.forceRenderingOff), "mixed body rejoins after hammer override clears");

            var worn = pieces.SelectMany(p => ((GameObject)Field(p, "m_worn")).GetComponentsInChildren<MeshRenderer>(true)).ToArray();
            var broken = pieces.SelectMany(p => ((GameObject)Field(p, "m_broken")).GetComponentsInChildren<MeshRenderer>(true)).ToArray();
            // A mod can switch the live body before the game's callback begins.
            ((GameObject)Field(changed, "m_new")).SetActive(false);
            ((GameObject)Field(changed, "m_worn")).SetActive(true);
            Call(changed, "SetHealthVisual", .5f, false);
            Check(Restored(), "a preselected worn model releases the group built for the intact model");
            foreach (var piece in pieces) Call(piece, "SetHealthVisual", .5f, false);
            Check(Restored() && worn.All(r => r.gameObject.activeInHierarchy && !r.forceRenderingOff), "damage restores old geometry immediately");
            flush();
            View(worn);
            Check(worn.All(r => r.forceRenderingOff) && broken.All(r => !r.forceRenderingOff), "only the worn geometry merges");
            Call(changed, "SetHealthVisual", .6f, false);
            Check(worn.All(r => r.forceRenderingOff), "changes within a health stage retain the group");
            foreach (var piece in pieces) Call(piece, "SetHealthVisual", .1f, false);
            Check(worn.All(r => !r.forceRenderingOff), "worn to broken releases the worn group even when intact stays inactive");
            flush();
            View(broken);
            Check(broken.All(r => r.forceRenderingOff), "the broken visual merges after rebuilding");
            View(broken, 25f);
            Check(broken.All(r => !r.forceRenderingOff), "damaged geometry uses per-piece LODs away from the near band");
            foreach (var piece in pieces) Call(piece, "SetHealthVisual", 1f, false);
            flush();
            View(bodies);
            Check(bodies.All(r => r.forceRenderingOff), "repair returns the intact body");
            Field(changed, "m_snowBuildup", .8f);
            Call(changed, "UpdateSnowVisual");
            Call(materialManager, "Update");
            Check(snow.gameObject.activeInHierarchy && !snow.forceRenderingOff, "snow overlay remains visible under the native LOD");
            Field(changed, "m_snowBuildup", 0f);
            Call(changed, "UpdateSnowVisual");
            flush();
            Check(!snow.gameObject.activeInHierarchy && bodies[0].HasPropertyBlock(), "thaw retains the game's remaining snow input");
            Call(materialManager, "ResetValue", changed.gameObject, Shader.PropertyToID("_SnowLevel"));
            Call(materialManager, "Update");
            flush();
            View(bodies);
            wetEffect.SetActive(true);
            // An invalid view makes the native UpdateWear return after the visual was toggled.
            var view = Field(changed, "m_nview");
            var savedZdo = Field(view, "m_zdo");
            Field(view, "m_zdo", null);
            try { Call(changed, "UpdateWear", 0f); }
            finally { Field(view, "m_zdo", savedZdo); }
            Check(bodies.All(r => r.forceRenderingOff) && wetEffect.activeInHierarchy &&
                !wetEffect.GetComponent<ParticleSystemRenderer>().forceRenderingOff, "rain does not release a validated static body");
            wetEffect.SetActive(false);
            lods[0].SetLODs(lods[0].GetLODs().Select((level, i) =>
                i == 0 ? new LOD(level.screenRelativeTransitionHeight, level.renderers.Concat(new[] { bodies[1] }).ToArray()) : level).ToArray());
            for (int i = 0; i < 40 && !Restored(); i++) Call(driver, "Frame");
            Check(Restored(), "live membership edit invalidates mixed ownership");
            Check(lods.All(lod => lod.enabled) && natives.All(r => !r.forceRenderingOff), "native-only members retain original visibility");
            View(initiallyWetBodies);
            Call(initiallyWet[0], "OnDestroy");
            Check(initiallyWetBodies.All(r => !r.forceRenderingOff) && !((IDictionary)Field(driver, "_membership")).Contains(initiallyWet[0]),
                "removal of a wet mixed piece releases its batch before destruction");
        }
        finally
        {
            QualitySettings.lodBias = previousBias;
            QualitySettings.maximumLODLevel = previousMaxLod;
            camera.targetTexture = null;
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(camera.gameObject);
        }
    }

    // Scene prefab and placed copies are distinct. Create the same hierarchy independently so an
    // authored empty slot can be distinguished from a reference that went missing on a live piece.
    private static void CheckEmptySlots(Component driver, Component scene, Func<string, int> hash,
        Func<string, Vector3, Component> addPiece, Func<Transform, string, Vector3, int, MeshRenderer> addPanel, Action flush)
    {
        var registry = (IDictionary)Field(scene, "m_namedPrefabs");
        Field(driver, "_scene", scene);
        var accepted = new List<MeshRenderer>();
        var refused = new List<MeshRenderer>();
        var acceptedLods = new List<LODGroup>();
        var detachedLater = new List<MeshRenderer>();
        var editedLods = new List<LODGroup>();
        string[] cases = { "authored", "unregistered", "runtime hole", "destroyed", "empty level", "external", "different slot",
            "detached before build", "detached after build" };
        for (int c = 0; c < cases.Length; c++)
        {
            string name = "fixture_null_slot_" + c;
            for (int i = -1; i < 8; i++)
            {
                bool prefab = i == -1;
                var piece = addPiece(name, new Vector3(3072 + 32 * c + i * .6f, 2, 2));
                var model = (GameObject)Field(piece, "m_new");
                var high = addPanel(model.transform, "high", Vector3.zero, 0);
                var low = addPanel(model.transform, "low", Vector3.zero, 0);
                var owner = model.AddComponent<LODGroup>();
                Renderer other = null;
                bool detached = cases[c].StartsWith("detached", StringComparison.Ordinal);
                bool expectedReference = cases[c] == "runtime hole" || cases[c] == "destroyed" || detached;
                if (expectedReference && (prefab || cases[c] == "destroyed" || detached))
                    other = addPanel(model.transform, "extra", Vector3.zero, 0);
                if (cases[c] == "external" && !prefab)
                    other = addPanel(piece.transform.parent, "foreign", Vector3.zero, 0);
                var far = cases[c] == "empty level" ? new Renderer[] { null } :
                    cases[c] == "different slot" && !prefab ? new Renderer[] { null, low } :
                    new Renderer[] { low, cases[c] == "detached before build" && !prefab ? null : other };
                if (cases[c] == "empty level") low.enabled = false;
                owner.SetLODs(new[] { new LOD(.18f, new Renderer[] { high }), new LOD(.06f, far) });
                owner.size = 2;
                owner.localReferencePoint = Vector3.zero;
                if (prefab)
                {
                    if (cases[c] != "unregistered") registry[hash(name)] = piece.gameObject;
                    continue;
                }
                if (cases[c] == "destroyed") UnityEngine.Object.DestroyImmediate(other);
                if (cases[c] == "authored")
                {
                    accepted.AddRange(new[] { high, low });
                    acceptedLods.Add(owner);
                }
                else if (cases[c] == "detached after build")
                {
                    editedLods.Add(owner);
                    detachedLater.AddRange(new[] { high, low, (MeshRenderer)other });
                }
                else
                {
                    refused.AddRange(new[] { high, low });
                    if (cases[c] == "detached before build") refused.Add((MeshRenderer)other);
                }
                Call(piece, "Start");
            }
        }
        flush();
        Check(accepted.All(r => r.forceRenderingOff) && acceptedLods.All(l =>
            l.enabled && l.GetLODs()[1].renderers.Length == 2 && !l.GetLODs()[1].renderers[1]),
            "canonical empty renderer slots allow both intact levels and preserve the native arrays");
        Check(refused.All(r => !r.forceRenderingOff),
            "unknown, absent, foreign or detached members cannot merge as LODs or fall through as independent geometry");

        Check(detachedLater.All(r => r.forceRenderingOff), "both original low members join their declared stage before a live edit");
        foreach (var lod in editedLods)
        {
            var levels = lod.GetLODs();
            levels[1].renderers[1] = null;
            lod.SetLODs(levels);
        }
        for (int i = 0; i < 40 && detachedLater[0].forceRenderingOff; i++) Call(driver, "Frame");
        Check(detachedLater.All(r => r && !r.forceRenderingOff), "audit releases the original batch after SetLODs removes living members");
        flush();
        Check(detachedLater.All(r => r && !r.forceRenderingOff),
            "eight living renderers removed from native LOD slots stay out of the non-LOD path on rebuild");

        // A formerly valid member vanishes after admission. A later rebuild must not admit the new hole.
        UnityEngine.Object.DestroyImmediate(accepted[1]);
        for (int i = 0; i < 40 && accepted[0].forceRenderingOff; i++) Call(driver, "Frame");
        Check(!accepted[0].forceRenderingOff, "losing a real member restores the active batch");
        flush();
        Check(accepted.Where(r => r).All(r => !r.forceRenderingOff), "the newly missing source remains ineligible on rebuild");
    }


    private static void CheckLogPole(Component driver, Component scene, Func<string, int> hash,
        Func<string, Vector3, Component> addPiece, Func<Transform, string, Vector3, int, MeshRenderer> addPanel, Action flush)
    {
        const string name = "wood_pole_log_4";
        var registry = (IDictionary)Field(scene, "m_namedPrefabs");
        var canonical = addPiece(name, Vector3.zero);
        var body = (GameObject)Field(canonical, "m_new");
        body.name = "New";
        var damage = (GameObject)Field(canonical, "m_worn");
        damage.name = "WornBroken";
        UnityEngine.Object.DestroyImmediate((GameObject)Field(canonical, "m_broken"));
        Field(canonical, "m_broken", damage);
        var high = addPanel(body.transform, "log (1)", Vector3.zero, 0);
        var low = addPanel(body.transform, "low (1)", Vector3.zero, 0);
        var shared = new Material(high.sharedMaterial) { name = "logwall" };
        shared.SetFloat("_ValueNoise", .5f);
        high.sharedMaterial = low.sharedMaterial = shared;
        var bodyHigh = UnityEngine.Object.Instantiate(high.GetComponent<MeshFilter>().sharedMesh);
        bodyHigh.name = "VerticalLog";
        var bodyLow = UnityEngine.Object.Instantiate(bodyHigh);
        bodyLow.name = "VerticalLog_lod";
        high.GetComponent<MeshFilter>().sharedMesh = bodyHigh;
        low.GetComponent<MeshFilter>().sharedMesh = bodyLow;
        var wornHigh = addPanel(damage.transform, "log (1)", Vector3.zero, 0);
        var wornLow = addPanel(damage.transform, "low (1)", Vector3.zero, 0);
        wornHigh.GetComponent<MeshFilter>().sharedMesh = bodyHigh;
        wornLow.GetComponent<MeshFilter>().sharedMesh = bodyLow;
        var worn = new Material(shared) { name = "logwall_broken" };
        worn.SetFloat("_ValueNoise", 1f);
        wornHigh.sharedMaterial = wornLow.sharedMaterial = worn;
        var snow = addPanel(canonical.transform, "pole_top_snow", Vector3.zero, 0);
        Field(canonical, "m_snow", snow);
        snow.gameObject.SetActive(false);
        var canonicalLod = canonical.gameObject.AddComponent<LODGroup>();
        canonicalLod.SetLODs(new[] { new LOD(.0964f, new Renderer[] { high, low, wornHigh, wornLow, snow }) });
        canonicalLod.size = 4.436194f;
        registry[hash(name)] = canonical.gameObject;
        var impostor = UnityEngine.Object.Instantiate(canonical.gameObject);
        impostor.name = "wood_pole_log";
        registry[hash(impostor.name)] = impostor;
        var accepted = new List<MeshRenderer>();
        var refused = new List<MeshRenderer>();
        var native = new List<Renderer>();
        var replacement = new Material(shared) { name = shared.name };
        Component acceptedPiece = null;
        string[] cases = { "real", "peer prefab", "unregistered", "other material", "other mesh", "active snow", "extra stage" };
        for (int c = 0; c < cases.Length; c++)
        {
            string id = cases[c] == "peer prefab" ? impostor.name : cases[c] == "unregistered" ? "fixture_unregistered_pole" : name;
            for (int i = 0; i < 8; i++)
            {
                var g = UnityEngine.Object.Instantiate(canonical.gameObject, new Vector3(4096 + 32 * c + i * .7f, 2, 2), Quaternion.identity);
                // Keep the display name the same even for a different registry ID.
                var wear = g.GetComponent(canonical.GetType());
                var piece = g.GetComponent(Field(canonical, "m_piece").GetType());
                var view = g.GetComponent(Field(canonical, "m_nview").GetType());
                Field(piece, "m_creator", 123L);
                var zdo = Activator.CreateInstance(Field(Field(canonical, "m_nview"), "m_zdo").GetType(), true);
                Field(zdo, "m_prefab", hash(id));
                Field(view, "m_zdo", zdo);
                RegisterView(scene, zdo, view);
                Field(wear, "m_nview", view);
                Field(wear, "m_piece", piece);
                Field(wear, "m_healthPercentage", 1f);
                var levels = g.GetComponent<LODGroup>().GetLODs();
                var sources = levels[0].renderers.Take(2).Cast<MeshRenderer>().ToArray();
                if (cases[c] == "other material") sources[1].sharedMaterial = replacement;
                if (cases[c] == "other mesh") sources[1].GetComponent<MeshFilter>().sharedMesh = bodyHigh;
                if (cases[c] == "extra stage")
                {
                    levels[0].screenRelativeTransitionHeight = .2f;
                    g.GetComponent<LODGroup>().SetLODs(new[] { levels[0], new LOD(.1f, new[] { levels[0].renderers[1] }) });
                }
                if (c == 0) acceptedPiece = wear;
                (c == 0 ? accepted : refused).AddRange(sources);
                native.AddRange(levels[0].renderers.Skip(2));
                Call(wear, "Start");
                if (cases[c] == "active snow") ((Renderer)Field(wear, "m_snow")).gameObject.SetActive(true);
            }
        }
        flush();
        Check(accepted.All(r => r.forceRenderingOff), "registered intact long poles own both body meshes at one LOD");
        var cell = CellFor((IDictionary)Field(driver, "_membership"), acceptedPiece);
        var proxies = ((IEnumerable)Field(cell, "Groups")).Cast<object>()
            .SelectMany(group => ((GameObject)Field(group, "_proxy")).GetComponentsInChildren<MeshRenderer>()).ToArray();
        Check(proxies.Length == 2 && proxies.All(r => r.sharedMaterial == shared),
            "two original pole mesh identities produce two batches sharing the canonical logwall material");
        Check(refused.All(r => !r.forceRenderingOff) && native.All(r => !r.forceRenderingOff),
            "foreign, unregistered, modified or snowy long poles keep all native renderers");
        var acceptedSnow = ((Renderer)Field(acceptedPiece, "m_snow")).gameObject;
        var acceptedView = Field(acceptedPiece, "m_nview");
        var acceptedZdo = Field(acceptedView, "m_zdo");
        acceptedSnow.SetActive(true);
        Field(acceptedView, "m_zdo", null);
        try { Call(acceptedPiece, "UpdateWear", 10f); }
        finally { Field(acceptedView, "m_zdo", acceptedZdo); }
        Check(accepted.All(r => !r.forceRenderingOff), "a weather callback immediately releases a dry-only pole group");
        acceptedSnow.SetActive(false);
        flush();
        Check(accepted.All(r => r.forceRenderingOff), "the dry-only group can register again after the snow clears");
        shared.enableInstancing = true;
        flush();
        Check(accepted.All(r => !r.forceRenderingOff), "a small group of clean native-instanced long poles stays on its original meshes");
        shared.enableInstancing = false;
        flush();
        Check(accepted.All(r => r.forceRenderingOff), "the same long poles can merge when their original material uses no instancing");
        shared.SetFloat("_ValueNoise", 1f);
        for (int i = 0; i < 50 && accepted[0].forceRenderingOff; i++) Call(driver, "Frame");
        Check(accepted.All(r => !r.forceRenderingOff), "mutating the canonical material noise outside the verified range releases the pole group");
        flush();
        Check(accepted.All(r => !r.forceRenderingOff), "a mutated canonical material stays native on rebuild");
    }

    private static void CheckCornerTimbers(Component driver, Component scene, Func<string, int> hash,
        Func<string, Vector3, Component> addPiece, Func<Transform, string, Vector3, int, MeshRenderer> addPanel, Action flush)
    {
        const string id = "wood_roof_icorner_67";
        var pieces = new List<Component>();
        var timbers = new List<MeshRenderer>();
        var native = new List<MeshRenderer>();
        var thatchLods = new List<LODGroup>();
        var registry = (IDictionary)Field(scene, "m_namedPrefabs");
        var origin = new Vector3(16384, 2, 12);
        var wood = new Material(Shader.Find("Custom/Piece")) { name = "woodwall", enableInstancing = true };
        var thatch = new Material(wood) { renderQueue = 3000 };
        Mesh cube = null;
        void Make(Component wear, bool placed)
        {
            var body = ((GameObject)Field(wear, "m_new")).transform;
            var beams = new GameObject("high").transform;
            beams.SetParent(body, false);
            for (int i = 0; i < 8; i++)
            {
                var beam = addPanel(beams, i < 6 ? "plank" + i : "crossbeam" + i, Vector3.right * (i * .1f), 0);
                var filter = beam.GetComponent<MeshFilter>();
                if (!cube) { cube = UnityEngine.Object.Instantiate(filter.sharedMesh); cube.name = "Cube_Cube_Material"; }
                filter.sharedMesh = cube;
                beam.sharedMaterial = wood;
                if (placed) timbers.Add(beam);
            }
            var near = addPanel(body, "default", Vector3.zero, 0);
            var far = addPanel(body, "lod1", Vector3.zero, 0);
            near.sharedMaterial = far.sharedMaterial = thatch;
            var lod = body.gameObject.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(.1032f, new Renderer[] { near }), new LOD(.0338f, new Renderer[] { far }) });
            lod.size = 4.9293f;
            var snow = addPanel(wear.transform, "snow", Vector3.up, 0);
            Field(wear, "m_snow", snow);
            snow.gameObject.SetActive(false);
            var fragments = new GameObject("destruction");
            fragments.transform.SetParent(wear.transform, false);
            fragments.SetActive(false);
            Field(wear, "m_autoCreateFragments", true);
            Field(wear, "m_fragmentRoots", new[] { fragments });
            if (placed) { thatchLods.Add(lod); native.AddRange(new[] { near, far, snow }); }
        }
        var template = addPiece(id, origin - Vector3.right * 64);
        Make(template, false);
        registry[hash(id)] = template.gameObject;
        var camera = new GameObject("Corner primary camera").AddComponent<Camera>();
        var inset = new GameObject("Corner secondary camera").AddComponent<Camera>();
        camera.enabled = inset.enabled = false;
        camera.transform.position = origin - Vector3.forward * 3;
        inset.transform.position = origin + Vector3.right * 24 - Vector3.forward * 3;
        void Views(bool nearMerged, bool withFar = false)
        {
            if (withFar)
            {
                camera.transform.position = origin - Vector3.forward * 20;
                Call(driver, "BeforeCameraCull", camera);
                Check(timbers.All(r => r.forceRenderingOff), "wide mixed corner controls still merge in their far view");
                Call(driver, "AfterCameraRender", camera);
                camera.transform.position = origin - Vector3.forward * 3;
            }
            Call(driver, "BeforeCameraCull", camera);
            Check(timbers.All(r => r.forceRenderingOff == nearMerged), "corner primary close view ownership " + nearMerged);
            Call(driver, "BeforeCameraCull", inset);
            Check(timbers.All(r => r.forceRenderingOff == nearMerged), "corner secondary close view ownership " + nearMerged);
            Call(driver, "AfterCameraRender", inset);
            Check(timbers.All(r => r.forceRenderingOff == nearMerged), "corner outer view ownership resumes " + nearMerged);
            Call(driver, "AfterCameraRender", camera);
        }

        Call(driver, "StartSession");
        try
        {
            // More than 512 independent struts in a single wide, detailed batch.
            for (int i = 0; i < 65; i++)
            {
                var wear = addPiece(id, origin + Vector3.right * (i * .4f));
                Make(wear, true);
                pieces.Add(wear);
                Call(wear, "Start");
            }
            Check(timbers.All(r => !r.forceRenderingOff), "corner sources start visible before ownership transfer");
            flush();
            camera.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
            Call(driver, "BeforeCameraCull", camera);
            Check(timbers.All(r => !r.forceRenderingOff), "an unseen corner group keeps its original renderers");
            Call(driver, "AfterCameraRender", camera);
            camera.transform.rotation = Quaternion.identity;
            Views(true);
            var wear0 = pieces[0];
            var cell = CellFor((IDictionary)Field(driver, "_membership"), wear0);
            var group = ((IList)Field(cell, "Groups")).Cast<object>().Single();
            var meshes = ((GameObject)Field(group, "_proxy")).GetComponentsInChildren<MeshRenderer>();
            Check(meshes.Length == 2 && meshes.All(r => r.bounds.size.x < 18f),
                "one ownership group gives Unity two compact timber meshes to cull");
            var damaged = (GameObject)Field(wear0, "m_worn");
            Call(wear0, "SetHealthVisual", .5f, false);
            Check(damaged.activeSelf && timbers.All(r => !r.forceRenderingOff), "corner damage releases original wood before worn rendering");
            Call(wear0, "SetHealthVisual", 1f, false);
            flush();
            Views(true);
            var fragment = ((GameObject[])Field(wear0, "m_fragmentRoots"))[0];
            Call(wear0, "RPC_CreateFragments", 0L);
            Check(fragment.activeSelf && timbers.All(r => !r.forceRenderingOff), "the native corner fragment root activates with original wood released");
            flush();
            Views(true);

            // A weather callback can arrive between two camera renders, with no change of health stage.
            var snow = (Renderer)Field(wear0, "m_snow");
            var view = Field(wear0, "m_nview");
            var zdo = Field(view, "m_zdo");
            snow.gameObject.SetActive(true);
            Field(view, "m_zdo", null);
            try { Call(wear0, "UpdateWear", 10f); }
            finally { Field(view, "m_zdo", zdo); }
            Check(snow.gameObject.activeSelf && !snow.forceRenderingOff && timbers.All(r => !r.forceRenderingOff),
                "snow on one corner releases the dry group immediately and preserves the original snow overlay");
            flush();
            Views(false, true);
            Check(float.IsPositiveInfinity((float)Field(cell, "Due")), "snowy corner control settled with no rebuild queued");
            snow.gameObject.SetActive(false);
            // Advance just the once-per-second observation. Only Frame may schedule this rebuild.
            Field(cell, "NextRecoveryCheck", -1f);
            for (int i = 0; i < 150 && !timbers[0].forceRenderingOff; i++) Call(driver, "Frame");
            Views(true);

            // A single noncanonical but still mergeable mesh must keep the entire mixed group on its normal near policy.
            var filter = timbers[0].GetComponent<MeshFilter>();
            filter.sharedMesh = UnityEngine.Object.Instantiate(cube);
            flush();
            Views(false, true);
            filter.sharedMesh = cube;
            flush();
            Views(true);
            var block = new MaterialPropertyBlock();
            block.SetFloat("_ExternalFixtureProperty", .5f);
            timbers[0].SetPropertyBlock(block, 0);
            for (int i = 0; i < 4 && timbers[0].forceRenderingOff; i++) Call(driver, "Frame");
            Check(timbers.All(r => !r.forceRenderingOff) && timbers[0].HasPropertyBlock(),
                "indexed property change releases merged corner timbers and preserves the foreign block");
            flush();
            Views(false);
            timbers[0].SetPropertyBlock(null, 0);
            flush();
            Views(true);
            Check(native.All(r => !r.forceRenderingOff) && thatchLods.Select((lod, i) => lod.enabled &&
                lod.GetLODs()[0].renderers.Single() == native[i * 3] && lod.GetLODs()[1].renderers.Single() == native[i * 3 + 1]).All(x => x),
                "thatch LOD ownership, native slots and all snow renderer flags survive rebuilding the corner timbers");
        }
        finally
        {
            Call(driver, "StopSession");
            UnityEngine.Object.DestroyImmediate(camera.gameObject);
            UnityEngine.Object.DestroyImmediate(inset.gameObject);
        }
        Check(timbers.All(r => !r.forceRenderingOff) && native.All(r => !r.forceRenderingOff) &&
            ((IDictionary)Field(driver, "_mergedOwners")).Count == 0, "turning off corner merging restores every original and releases ownership");
    }

    private static List<MeshRenderer> CheckVertexBudget(Component driver,
        Func<string, Vector3, Component> addPiece, Func<Transform, string, Vector3, int, MeshRenderer> addPanel, Action flush)
    {
        // Six panels fit the 65,535-vertex ceiling and seven exceed it.
        const int vertices = 10002;
        var points = new Vector3[vertices];
        for (int i = 0; i < vertices; i += 3)
        {
            var origin = new Vector3((i / 3 % 64) * .01f, (i / 3 / 64) * .01f, 0);
            points[i] = origin;
            points[i + 1] = origin + Vector3.right * .01f;
            points[i + 2] = origin + Vector3.up * .01f;
        }
        var mesh = new Mesh { vertices = points, triangles = Enumerable.Range(0, vertices).ToArray() };
        var dense = new List<MeshRenderer>();
        var sparse = new List<MeshRenderer>();
        Component firstPiece = null;
        for (int i = 0; i < 18; i++)
        {
            bool firstCell = i < 12;
            int slot = firstCell ? i : i - 12;
            var piece = addPiece("fixture_budget_panel", new Vector3((firstCell ? 8192 : 8224) + slot * .5f, 0, 0));
            if (i == 0) firstPiece = piece;
            var panel = addPanel(((GameObject)Field(piece, "m_new")).transform, "panel", Vector3.zero, 0);
            panel.GetComponent<MeshFilter>().sharedMesh = mesh;
            (firstCell ? dense : sparse).Add(panel);
            Call(piece, "Start");
        }
        flush();
        var cell = CellFor((IDictionary)Field(driver, "_membership"), firstPiece);
        var groups = ((IEnumerable)Field(cell, "Groups")).Cast<object>()
            .Select(g => ((GameObject)Field(g, "_proxy")).GetComponentsInChildren<MeshFilter>()).ToArray();
        Check(dense.All(r => r.forceRenderingOff) && groups.Length == 2 &&
            groups.All(filters => filters.Length == 1 && filters[0].sharedMesh.vertexCount == 6 * vertices),
            "twelve compatible panels merge into two six-panel meshes under the vertex budget");
        Check(sparse.All(r => !r.forceRenderingOff), "six compatible panels alone retain native geometry");
        // Individually oversized units cannot satisfy the cell's minimum density.
        var oversized = UnityEngine.Object.Instantiate(mesh);
        oversized.subMeshCount = 7;
        for (int i = 0; i < oversized.subMeshCount; i++) oversized.SetTriangles(new[] { 0, 1, 2 }, i);
        for (int i = 0; i < 2; i++)
        {
            var piece = addPiece("fixture_budget_panel", new Vector3(8228 + i, 0, 0));
            var panel = addPanel(((GameObject)Field(piece, "m_new")).transform, "oversized", Vector3.zero, 0);
            panel.GetComponent<MeshFilter>().sharedMesh = oversized;
            panel.sharedMaterials = Enumerable.Repeat(panel.sharedMaterial, oversized.subMeshCount).ToArray();
            sparse.Add(panel);
            Call(piece, "Start");
        }
        flush();
        Check(sparse.All(r => !r.forceRenderingOff), "two over-budget units cannot admit a six-panel cohort");

        var panelMesh = new Mesh { vertices = points.Take(1800).ToArray(), triangles = Enumerable.Range(0, 1800).ToArray() };
        var wide = new List<MeshRenderer>();
        for (int i = 0; i < 8; i++)
        {
            var piece = addPiece("fixture_spread_panels", new Vector3(12288 + i * 3, 0, 0));
            var panel = addPanel(((GameObject)Field(piece, "m_new")).transform, "panel", Vector3.zero, 0);
            panel.GetComponent<MeshFilter>().sharedMesh = panelMesh;
            wide.Add(panel);
            Call(piece, "Start");
        }
        flush();
        var camera = new GameObject("Wide batch view").AddComponent<Camera>();
        var inset = new GameObject("Nested close view").AddComponent<Camera>();
        camera.enabled = inset.enabled = false;
        try
        {
            void Cull(float distance, bool merged, bool nested = false)
            {
                camera.transform.position = wide[0].transform.position - Vector3.forward * distance;
                Call(driver, "BeforeCameraCull", camera);
                Check(wide.All(r => r.forceRenderingOff == merged), "wide batch ownership at " + distance);
                if (nested)
                {
                    inset.transform.position = wide[0].transform.position;
                    Call(driver, "BeforeCameraCull", inset);
                    Check(wide.All(r => !r.forceRenderingOff), "nested close camera uses originals");
                    Call(driver, "AfterCameraRender", inset);
                    Check(wide.All(r => r.forceRenderingOff == merged), "outer camera resumes its own hysteresis state");
                }
                Call(driver, "AfterCameraRender", camera);
            }
            Cull(12f, true);
            Cull(9f, true, true);
            Cull(7f, false);
            Cull(9f, false);
            Cull(5f, false);
            Cull(6f, false);
            Cull(11f, true); // Leave the cached native range without waiting for another frame.
            Cull(7f, false);
            Field(driver, "_wakeFrame", Time.frameCount);
            Field(driver, "_wakeBudget", -1);
            camera.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
            Cull(12f, false); // Outside the view, the original renderers remain available for shadows.
            camera.transform.rotation = Quaternion.identity;
            Cull(12f, true);
            Cull(7f, false);
            Field(driver, "_wakeBudget", 0);
            Cull(12f, false);
            Field(driver, "_wakeFrame", -1);
            Cull(12f, true);
            Cull(7f, false);
            // A shared mesh can be edited in place between cameras in the same Unity frame.
            // The reactivation must inspect its current slot count before hiding any source.
            panelMesh.subMeshCount = 2;
            Cull(12f, false);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(camera.gameObject);
            UnityEngine.Object.DestroyImmediate(inset.gameObject);
        }
        return dense;
    }

    private static void Run(bool render)
    {
        core = Environment.GetEnvironmentVariable("BEPINEX_CORE");
        managed = Environment.GetEnvironmentVariable("VALHEIM_MANAGED");
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        var bep = Assembly.LoadFrom(Path.Combine(core, "BepInEx.dll"));
        string sandbox = Path.Combine(Path.GetTempPath(), "blasted-manager-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        bep.GetType("BepInEx.Paths", true).GetMethod("SetExecutablePath", Members).Invoke(null, new object[] { Path.Combine(sandbox, "valheim.exe"), Path.Combine(sandbox, "BepInEx"), managed, new[] { core, managed } });
        var threading = bep.GetType("BepInEx.ThreadingHelper", true);
        var helper = FormatterServices.GetUninitializedObject(threading);
        threading.GetField("_invokeLock", Members).SetValue(helper, new object());
        threading.GetProperty("Instance", Members).SetValue(null, helper);
        Assembly.LoadFrom(Path.Combine(core, "0Harmony.dll"));
        var utils = Assembly.LoadFrom(Path.Combine(managed, "assembly_utils.dll"));
        var game = Assembly.LoadFrom(Path.Combine(managed, "assembly_valheim.dll"));
        var mod = Assembly.LoadFrom(Environment.GetEnvironmentVariable("BLASTED_DLL"));
        Type M(string s) => mod.GetType("BlastedSwimmingTarredBugFix." + s, true);
        Type G(string s) => game.GetType(s, true);
        M("LiquidStuckFixPlugin").GetProperty("Log", Members).SetValue(null, bep.GetType("BepInEx.Logging.Logger").GetMethod("CreateLogSource", Members).Invoke(null, new object[] { "ManagerTest" }));
        // Manager and original components are manually driven in Edit Mode.
        var root = new GameObject("Native manager test");
        var scene = root.AddComponent(G("ZNetScene"));
        var driver = root.AddComponent(M("BuildingBatchRenderer"));
        var cellAt = driver.GetType().GetMethod("CellAt", Members);
        Vector3Int Cell(Vector3 position) => (Vector3Int)cellAt.Invoke(null, new object[] { position });
        Check(Cell(new Vector3(31.99f, -0.01f, 32f)) == new Vector3Int(0, -1, 1) &&
            Cell(new Vector3(-32.01f, 32f, -32f)) == new Vector3Int(-2, 1, -1), "32m cells floor each world axis across zero");
        var materialManager = root.AddComponent(G("MaterialMan"));
        G("MaterialMan").GetField("s_instance", Members).SetValue(null, materialManager);
        Field(materialManager, "m_propertyBlock", new MaterialPropertyBlock());
        var material = new Material(Shader.Find("Custom/Piece") ?? throw new Exception("Load RoofCoverage.shader in Assets before running the manager fixture.")) { enableInstancing = false };
        var template = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var mesh = UnityEngine.Object.Instantiate(template.GetComponent<MeshFilter>().sharedMesh);
        mesh.name = "A shared fixture mesh";
        template.SetActive(false);
        int Hash(string name) => (int)utils.GetType("StringExtensionMethods", true).GetMethod("GetStableHashCode", Members).Invoke(null, new object[] { name });
        var pieces = new List<Component>();
        var panels = new List<MeshRenderer[]>();
        var intactRoots = new List<GameObject>();
        GameObject Child(string name, Transform parent) { var obj = new GameObject(name); obj.transform.SetParent(parent, false); return obj; }
        Component AddPiece(string name, Vector3 position)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root.transform);
            go.transform.position = position;
            var piece = go.AddComponent(G("Piece"));
            var wear = go.AddComponent(G("WearNTear"));
            var view = go.AddComponent(G("ZNetView"));
            Field(piece, "m_creator", 123L);
            var zdo = Activator.CreateInstance(G("ZDO"), true);
            Field(zdo, "m_prefab", Hash(name));
            Field(view, "m_zdo", zdo);
            RegisterView(scene, zdo, view);
            Field(wear, "m_nview", view);
            Field(wear, "m_piece", piece);
            Field(wear, "m_staticPosition", true);
            Field(wear, "m_autoCreateFragments", false);
            var intact = Child("new", go.transform);
            Field(wear, "m_new", intact);
            var worn = Child("worn", go.transform);
            worn.SetActive(false);
            Field(wear, "m_worn", worn);
            var broken = Child("broken", go.transform);
            broken.SetActive(false);
            Field(wear, "m_broken", broken);
            return wear;
        }
        MeshRenderer AddPanel(Transform parent, string name, Vector3 position, int layer)
        {
            var panel = Child(name, parent);
            panel.layer = layer;
            panel.transform.localPosition = position;
            panel.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = panel.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            return renderer;
        }
        void Flush()
        {
            var pending = (ICollection)Field(driver, "_pending");
            for (int i = 0; i < 100 && pending.Count > 0; i++) Call(driver, "Frame");
            var pendingCells = (IDictionary)Field(driver, "_cells");
            foreach (DictionaryEntry entry in pendingCells) Field(entry.Value, "Due", -1f);
            bool queued;
            int frames = 0;
            do
            {
                Call(driver, "Frame");
                queued = false;
                foreach (DictionaryEntry entry in pendingCells)
                    queued |= !float.IsPositiveInfinity((float)Field(entry.Value, "Due"));
            } while (queued && ++frames < 150);
            Check(!queued, "queued groups settle within fixture budget");
        }
        var mergeSetting = render ? null : CheckSettings(driver, bep, game, sandbox);
        Field(driver, "_scene", scene);
        var fragments = M("BuildingFragmentVisibility");
        Check((bool)fragments.GetMethod("CanPreview", Members).Invoke(null, null),
            "unpatched game fragment visibility is recognized for the off-mode survey");
        Call(driver, "StartSession");
        Check((bool)Field(driver, "_active"), "session installs real WearNTear hooks");
        Check((bool)fragments.GetProperty("Available", Members).GetValue(null),
            "the live fragment hook recognizes the original visibleOnly branch");
        if (render)
        {
            RoofCoverage.CheckMergedLods(AddPiece, AddPanel, component => ((GameObject)Field(component, "m_new")).transform,
                component => Call(component, "Start"), Flush, () => Call(driver, "Frame"), () => Call(driver, "StopSession"));
            return;
        }
        for (int i = 0; i < 40; i++)
        {
            var wear = AddPiece("unknown_fixture_structure", new Vector3(i * 32f, 0, 0));
            var intact = (GameObject)Field(wear, "m_new");
            var high = Child("geometry_root", intact.transform);
            var roofPanels = new List<MeshRenderer>();
            for (int slot = 0; slot < 8; slot++)
                roofPanels.Add(AddPanel(high.transform, "geometry_" + slot, Vector3.right * (slot * .1f), 0));
            pieces.Add(wear);
            panels.Add(roofPanels.ToArray());
            intactRoots.Add(intact);
            Call(wear, "Start");
        }
        for (int i = 0; i < 100 && ((IDictionary)Field(driver, "_membership")).Count < pieces.Count; i++) Call(driver, "Frame");
        Check(((IDictionary)Field(driver, "_membership")).Count == pieces.Count, "original Start queues and tracks all placed roof pieces");
        // Advance only the cell rebuild/recovery deadlines to avoid waiting on the Editor clock.
        var cells = (IDictionary)Field(driver, "_cells");
        var membership = (IDictionary)Field(driver, "_membership");
        void ExpireRebuild(int piece) { Field(CellFor(membership, pieces[piece]), "Due", -1f); Call(driver, "Frame"); }
        void WaitFor(int piece, bool hidden)
        {
            for (int i = 0; i < 20 && panels[piece].Any(r => r.forceRenderingOff != hidden); i++) Call(driver, "Frame");
            Check(panels[piece].All(r => r.forceRenderingOff == hidden), piece + " regains expected visibility, hidden=" + hidden);
        }
        foreach (DictionaryEntry e in cells) Field(e.Value, "Due", -1f);
        for (int i = 0; i < 150 && !panels.All(cohort => cohort.All(r => r.forceRenderingOff)); i++) Call(driver, "Frame");
        Check(panels.All(cohort => cohort.All(r => r.forceRenderingOff)), "production manager created persistent groups for forty separate cells");
        Call(driver, "Frame");
        Check((int)Field(driver, "_nativeBatches") == 40, "forty native groups remain active without repeated submissions");

        int firstSweep = (int)Field(driver, "_checkedSlots");
        Call(driver, "Frame");
        int secondSweep = (int)Field(driver, "_checkedSlots");
        Check(Math.Max(firstSweep, secondSweep) == 256 && Math.Min(firstSweep, secondSweep) == 64,
            "a two-frame rotation checks 256 + 64 sources exactly once over stable groups");
        var external = new MaterialPropertyBlock();
        external.SetFloat("_ProbeValue", 99);
        panels[39][7].SetPropertyBlock(external);
        int maxChecked = 0, frames = 0;
        for (; frames < 200 && panels[39][7].forceRenderingOff; frames++)
        {
            Call(driver, "Frame");
            maxChecked = Math.Max(maxChecked, (int)Field(driver, "_checkedSlots"));
        }
        Check(!panels[39][7].forceRenderingOff && panels[39][7].HasPropertyBlock(), "rotating audit notices an externally overridden tail source");
        Check(panels.Take(39).All(a => a.All(r => r.forceRenderingOff)), "audit failure releases only the affected cell");
        Check(maxChecked > 0 && maxChecked <= 256 && frames <= 3, "source validations are bounded: max=" + maxChecked + " of 320 over " + frames + " frames");
        var highlighted = pieces[0];
        Call(highlighted, "Highlight");
        Call(materialManager, "Update");
        Check(panels[0].All(r => !r.forceRenderingOff), "vanilla MaterialMan applying hammer highlight immediately restores its cell");
        Check(panels[1].All(r => r.forceRenderingOff), "highlight leaves adjacent cell owned");
        Check(panels[0][0].HasPropertyBlock(), "original MaterialMan still applies vanilla highlight to the original panels");
        Call(highlighted, "ResetHighlight");
        Call(materialManager, "Update");
        var block = new MaterialPropertyBlock();
        panels[0][0].GetPropertyBlock(block);
        Check(block.isEmpty, "vanilla ResetHighlight removes all highlight overrides");
        Debug.Log("BATCH_MANAGER_HIGHLIGHT_EMPTY has=" + panels[0][0].HasPropertyBlock());
        ExpireRebuild(0);
        WaitFor(0, true);
        Check(panels[0][0].HasPropertyBlock(), "regrouping retains vanilla's empty renderer-wide block");
        panels[0][7].SetPropertyBlock(external, 0);
        for (int i = 0; i < 4 && panels[0][7].forceRenderingOff; i++) Call(driver, "Frame");
        Check(!panels[0][7].forceRenderingOff, "indexed-only shader override invalidates merged sources");
        ExpireRebuild(0);
        Check(panels[0].All(r => !r.forceRenderingOff), "an indexed override is also excluded during regrouping");
        panels[0][7].GetPropertyBlock(block, 0);
        Check(!block.isEmpty, "external per-material override remains untouched");
        panels[0][7].SetPropertyBlock(null, 0);
        Field(CellFor(membership, pieces[0]), "NextRecoveryCheck", -1f);
        WaitFor(0, true);

        CheckNativeProperties(materialManager, panels[0], CellFor(membership, pieces[0]), () => ExpireRebuild(0), hidden => WaitFor(0, hidden));

        Call(pieces[1], "SetHealthVisual", 1f, false);
        Check(panels[1].All(r => r.forceRenderingOff), "unchanged health visual preserves persistent batch");
        Call(pieces[1], "SetHealthVisual", .5f, false);
        Check(panels[1].All(r => !r.forceRenderingOff) && !intactRoots[1].activeSelf, "vanilla damage changes visibility immediately");
        Check(panels[2].All(r => r.forceRenderingOff), "damage leaves other cells owned");
        Call(pieces[1], "SetHealthVisual", 1f, false);
        Check(intactRoots[1].activeSelf, "vanilla repair restores intact root");
        ExpireRebuild(1);
        WaitFor(1, true);
        var fragmentRoot = new GameObject("empty test fragment root");
        fragmentRoot.transform.SetParent(pieces[2].transform, false);
        fragmentRoot.SetActive(false);
        Field(pieces[2], "m_fragmentRoots", new[] { fragmentRoot });
        Call(pieces[2], "RPC_CreateFragments", 0L);
        Check(fragmentRoot.activeSelf && panels[2].All(r => !r.forceRenderingOff) && panels[3].All(r => r.forceRenderingOff), "fragment entry restores just that cell and runs vanilla fragment handling");

        // Drive the real OnDestroy before Unity removes the renderers, so their visibility is observable.
        Call(pieces[3], "OnDestroy");
        Check(!membership.Contains(pieces[3]) && panels[3].All(r => !r.forceRenderingOff)
            && panels[4].All(r => r.forceRenderingOff), "destroyed roof leaves the manager and restores only its own cell");

        // Two materials and two mesh layouts share a cell. The model with vertex colors
        // must retain the color stream even though it shares the first material.
        var extra = new List<Component>();
        var cohorts = new List<MeshRenderer[]>();
        var secondMaterial = new Material(material);
        var coloredMesh = UnityEngine.Object.Instantiate(mesh);
        coloredMesh.colors32 = Enumerable.Repeat(new Color32(32, 128, 192, 255), coloredMesh.vertexCount).ToArray();
        for (int i = 0; i < 3; i++)
        {
            var wear = AddPiece("fixture_two_materials", new Vector3(1800 + i * .5f, 0, 0));
            if (i == 1) Field(Field(wear, "m_piece"), "m_creator", 0L);
            if (i == 2)
            {
                UnityEngine.Object.DestroyImmediate((Component)Field(wear, "m_piece"));
                Field(wear, "m_piece", null);
            }
            var intact = ((GameObject)Field(wear, "m_new")).transform;
            var sources = Enumerable.Range(0, 8).Select(slot => AddPanel(intact, "panel " + slot, Vector3.right * slot * .1f, 0)).ToArray();
            if (i == 1) foreach (var source in sources) source.sharedMaterial = secondMaterial;
            if (i == 2) foreach (var source in sources) source.GetComponent<MeshFilter>().sharedMesh = coloredMesh;
            extra.Add(wear);
            cohorts.Add(sources);
            Call(wear, "Start");
        }
        var names = (IDictionary)Field(scene, "m_namedPrefabs");
        names[Hash("fixture_two_materials")] = extra[0].gameObject;
        var unsafePiece = AddPiece("fixture_unsafe", new Vector3(1900, 0, 0));
        unsafePiece.gameObject.AddComponent<Rigidbody>().isKinematic = true;
        names[Hash("fixture_unsafe")] = unsafePiece.gameObject;
        var sample = Activator.CreateInstance(M("BuildingBatchSurvey").GetNestedType("Sample", Members), true);
        foreach (var wear in extra) Call(sample, "Visit", wear, scene);
        Call(sample, "Visit", unsafePiece, scene);
        var ghost = AddPiece("fixture_generation_ghost", new Vector3(1900, 0, 8));
        var ghostView = Field(ghost, "m_nview");
        ((IDictionary)Field(scene, "m_instances")).Remove(Field(ghostView, "m_zdo"));
        Check((bool)Call(ghostView, "IsValid"), "an unregistered world-generation ghost can still have a valid ZDO");
        Call(sample, "Visit", ghost, scene);
        Call(ghost, "Start");
        var nested = AddPiece("fixture_nested_network_structure", new Vector3(1900, 0, 16));
        nested.transform.SetParent(ghost.transform, true);
        names[Hash("fixture_nested_network_structure")] = nested.gameObject;
        Call(sample, "Visit", nested, scene);
        Call(nested, "Start");
        var report = ((IEnumerable<string>)Call(sample, "Results")).ToArray();
        Check(report.Any(line => line.Contains("fixture_two_materials: eligible=3/3") && line.Contains("24/0/0")),
            "survey counts both creator values and structures without a Piece");
        Check(report.Any(line => line.Contains("fixture_unsafe: eligible=0/1") && line.Contains("moving")),
            "survey explains ineligibility for the moving structure");
        Flush();
        Check(!membership.Contains(ghost) && report.All(line => !line.Contains("fixture_generation_ghost")),
            "both the manager and the survey reject a valid ZDO without the scene instance");
        Check(!membership.Contains(nested) && report.Any(line => line.Contains("nested network object")),
            "a registered child is not merged across an ancestor network view");
        var sharedCell = CellFor(membership, extra[0]);
        Check(extra.All(wear => ReferenceEquals(CellFor(membership, wear), sharedCell)) && cohorts.All(group => group.All(r => r.forceRenderingOff)),
            "world structures merge in the same cell with a creator, a zero creator, or no Piece");
        var generated = ((IEnumerable)Field(sharedCell, "Groups")).Cast<object>()
            .SelectMany(group => ((GameObject)Field(group, "_proxy")).GetComponentsInChildren<MeshRenderer>())
            .Where(renderer => renderer.sharedMaterial == material).ToArray();
        Check(generated.Length == 2 && generated.Count(renderer => renderer.GetComponent<MeshFilter>().sharedMesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color)) == 1,
            "one color stream survives on a separate generated mesh for the same material");
        Call(extra[0], "Highlight");
        Call(materialManager, "Update");
        Check(cohorts[0].All(r => !r.forceRenderingOff) && cohorts[1].All(r => r.forceRenderingOff),
            "immediate material update restores precisely the affected cohort within the cell");
        CheckEspHover(bep, game, mod, materialManager, AddPiece, AddPanel, Flush);
        CheckMixedLods(driver, materialManager, AddPiece, AddPanel, Flush);
        CheckEmptySlots(driver, scene, Hash, AddPiece, AddPanel, Flush);
        CheckLogPole(driver, scene, Hash, AddPiece, AddPanel, Flush);
        var splitPanels = CheckVertexBudget(driver, AddPiece, AddPanel, Flush);
        Call(driver, "StopSession");
        Check((int)Field(driver, "_dryOnlyGroups") == 0, "shutdown clears the last dry-only weather observation");
        Check(splitPanels.All(r => !r.forceRenderingOff), "stopping restores both budget-split groups");
        Check(panels.Concat(cohorts).All(a => a.All(r => !r.forceRenderingOff)), "shutdown restores every hidden original");
        CheckColorVariation(driver, scene, mergeSetting, material, AddPiece, AddPanel, Flush);
        Field(driver, "_scene", scene);
        CheckInterruptedRebuild(driver, AddPiece, AddPanel);
        CheckCornerTimbers(driver, scene, Hash, AddPiece, AddPanel, Flush);
        Field(driver, "_scene", scene);
        Call(driver, "StartSession");
        try { CheckMaterialModifier(driver, scene, mod, Hash, AddPiece, AddPanel, Flush); }
        finally { Call(driver, "StopSession"); }
        Debug.Log("BATCH_MANAGER_PASS " + checks);
    }

    private static void CheckMaterialModifier(Component driver, Component scene, Assembly mod, Func<string, int> hash,
        Func<string, Vector3, Component> addPiece, Func<Transform, string, Vector3, int, MeshRenderer> addPanel, Action flush)
    {
        var api = mod.GetType("BlastedSwimmingTarredBugFix.BuildingRenderCompatibility", true);
        IDisposable Register() => (IDisposable)api.GetMethod("RegisterMaterialModifier").Invoke(null, new object[] { typeof(FixtureMaterialModifier) });
        void Before(Component owner) => api.GetMethod("BeforeMaterialsChange").Invoke(null, new object[] { owner });
        MeshRenderer[] Panels(Component piece) => Enumerable.Range(0, 8).Select(i =>
            addPanel(((GameObject)Field(piece, "m_new")).transform, "panel " + i, Vector3.right * i * .1f, 0)).ToArray();

        const string name = "fixture_material_modifier";
        var wear = addPiece(name, new Vector3(22400, 0, 0));
        var modifier = wear.gameObject.AddComponent<FixtureMaterialModifier>();
        ((IDictionary)Field(scene, "m_namedPrefabs"))[hash(name)] = wear.gameObject;
        var sources = Panels(wear);
        var control = addPiece("fixture_material_control", wear.transform.position + Vector3.right * 64);
        var unaffected = Panels(control);
        var nativeMaterial = sources[0].sharedMaterial;
        var replacement = new Material(nativeMaterial);
        var parent = new GameObject("scenery owner");
        parent.transform.SetParent(wear.transform.parent, false);
        wear.transform.SetParent(parent.transform, true);
        var parentModifier = parent.AddComponent<FixtureMaterialModifier>();
        var world = (IList)wear.GetType().GetMethod("GetAllInstances", Members).Invoke(null, null);
        world.Add(wear);
        try
        {
            var selection = Activator.CreateInstance(mod.GetType("BlastedSwimmingTarredBugFix.BuildingRenderSelection", true), true);
            bool Eligible() => (bool)Call(selection, "CanTrack", wear, scene);
            Check(!Eligible(), "the cached prefab and an unregistered modifier stay native");
            Call(driver, "Track", wear, Time.unscaledTime);
            Call(driver, "Track", control, Time.unscaledTime);
            flush();
            Check(sources.All(r => !r.forceRenderingOff) && unaffected.All(r => r.forceRenderingOff), "only the unrelated cell merges initially");
            using (var registration = Register())
            {
                var duplicate = Register();
                duplicate.Dispose();
                duplicate.Dispose();
                Check(Eligible(), "an existing selector sees a late registration and ignores repeat disposal");
                var child = sources[0].gameObject.AddComponent<FixtureMaterialModifier>();
                Check((string)Call(selection, "ComponentBlocker", wear) == "component FixtureMaterialModifier", "a registered type on a child still blocks collection");
                UnityEngine.Object.DestroyImmediate(child);
                var unknown = wear.gameObject.AddComponent<DerivedFixtureMaterialModifier>();
                Check((string)Call(selection, "ComponentBlocker", wear) == "component DerivedFixtureMaterialModifier", "a derived component cannot inherit its parent's registration");
                UnityEngine.Object.DestroyImmediate(unknown);
                flush();
                Check(sources.All(r => r.forceRenderingOff), "registration rediscovers a previously rejected world piece");
                Before(control);
                Check(sources.All(r => r.forceRenderingOff) && unaffected.All(r => r.forceRenderingOff), "an unregistered notifier cannot release another group");
                Before(modifier);
                Check(sources.All(r => !r.forceRenderingOff) && unaffected.All(r => r.forceRenderingOff), "a material change releases its own group synchronously");
                foreach (var renderer in sources) renderer.sharedMaterial = replacement;
                var cell = CellFor((IDictionary)Field(driver, "_membership"), wear);
                Field(cell, "Due", -1f);
                Call(driver, "AdvanceBuild", cell, 0L);
                Check(Field(cell, "Rebuild") != null, "a replacement-material rebuild is pending");
                Before(parentModifier);
                Check(Field(cell, "Rebuild") == null, "a scenery owner cancels a pending build below it before another change");
                flush();
                var proxyMaterials = ((IEnumerable)Field(cell, "Groups")).Cast<object>().SelectMany(group =>
                    ((GameObject)Field(group, "_proxy")).GetComponentsInChildren<MeshRenderer>()).Select(r => r.sharedMaterial);
                Check(sources.All(r => r.forceRenderingOff) && proxyMaterials.Contains(replacement), "the rebuilt proxy uses the live replacement material");
                Before(parentModifier);
                Check(sources.All(r => !r.forceRenderingOff), "a scenery parent releases an active child group before restoring its material");
                foreach (var renderer in sources) renderer.sharedMaterial = nativeMaterial;
                flush();
                Check(sources.All(r => r.forceRenderingOff), "restored material slots can merge again");
            }
            Check(!Eligible() && sources.All(r => !r.forceRenderingOff), "final disposal invalidates cached eligibility and immediately restores originals");
            flush();
            Check(sources.All(r => !r.forceRenderingOff) && unaffected.All(r => r.forceRenderingOff), "only the disconnected type stays native after rebuilding");

            // Simulate a failing world lookup partway through plugin registration / shutdown.
            var instances = Field(scene, "m_instances");
            Field(scene, "m_instances", null);
            bool failed = false;
            try { Register(); }
            catch (TargetInvocationException ex) when (ex.InnerException is NullReferenceException) { failed = true; }
            finally { Field(scene, "m_instances", instances); }
            Check(failed && !Eligible() && unaffected.All(r => r.forceRenderingOff), "a failed registration never admits its type or disturbs unrelated merged groups");
            var last = Register();
            flush();
            Check(sources.All(r => r.forceRenderingOff), "the provider can register again after a failed attempt");
            Field(scene, "m_instances", null);
            failed = false;
            try { last.Dispose(); }
            catch (NullReferenceException) { failed = true; }
            finally { Field(scene, "m_instances", instances); }
            Check(failed && !Eligible() && !(bool)Field(driver, "_active") && sources.Concat(unaffected).All(r => !r.forceRenderingOff),
                "incomplete revocation restores the rendering session before the provider can release its materials");
        }
        finally
        {
            world.Remove(wear);
            UnityEngine.Object.DestroyImmediate(replacement);
        }
    }

    private static void CheckEspHover(Assembly bep, Assembly game, Assembly mod, Component materialManager,
        Func<string, Vector3, Component> addPiece, Func<Transform, string, Vector3, int, MeshRenderer> addPanel, Action flush)
    {
        var selection = Activator.CreateInstance(mod.GetType("BlastedSwimmingTarredBugFix.BuildingRenderSelection", true), true);
        string Blocker(Component wear) => (string)Call(selection, "ComponentBlocker", wear);
        var wear = addPiece("fixture_esp_hover", new Vector3(16384, 0, 0));
        Check(Blocker(wear) == null, "ordinary static piece is eligible without ESP");
        var sign = wear.gameObject.AddComponent(game.GetType("Sign", true));
        Check(Blocker(wear) == "component Sign", "an unrelated vanilla Hoverable remains excluded");
        UnityEngine.Object.DestroyImmediate(sign);

        string path = Environment.GetEnvironmentVariable("BLASTED_ESP_DLL");
        if (string.IsNullOrEmpty(path)) return;
        var esp = Assembly.LoadFrom(path);
        var hoverType = esp.GetType("ESP.CustomHoverText", true);
        var hover = (MonoBehaviour)wear.gameObject.AddComponent(hoverType);
        var registry = (IDictionary)bep.GetType("BepInEx.Bootstrap.Chainloader", true).GetProperty("PluginInfos", Members).GetValue(null);
        Check(!registry.Contains("esp") && Blocker(wear) == "component CustomHoverText",
            "loading the ESP assembly alone does not authorize its root component");
        var host = new GameObject("Inactive fixture plugin instances");
        host.SetActive(false);
        object PluginInfo(Type type)
        {
            var plugin = host.AddComponent(type);
            return type.GetProperty("Info", Members).GetValue(plugin);
        }
        try
        {
            registry["esp"] = PluginInfo(mod.GetType("BlastedSwimmingTarredBugFix.LiquidStuckFixPlugin", true));
            Check(Blocker(wear) == "component CustomHoverText", "the exact type name from a different assembly than the registered plugin stays native");
            registry.Remove("esp");
            registry["esp"] = PluginInfo(esp.GetType("ESP.ESP", true));
            Check(Blocker(wear) == null, "the same selector admits the verified ESP root after plugin registration");

            var body = ((GameObject)Field(wear, "m_new")).transform;
            var childHover = body.gameObject.AddComponent(hoverType);
            Check(Blocker(wear) == "component CustomHoverText", "a child copy of the real ESP hover component stays native");
            UnityEngine.Object.DestroyImmediate(childHover);
            var sibling = wear.gameObject.AddComponent(game.GetType("Sign", true));
            Check(Blocker(wear) == "component Sign", "a verified ESP root cannot exempt another interactive component");
            UnityEngine.Object.DestroyImmediate(sibling);

            var collider = wear.gameObject.AddComponent<BoxCollider>();
            var panels = Enumerable.Range(0, 8).Select(i => addPanel(body, "panel " + i, Vector3.right * i * .1f, 0)).ToArray();
            Call(wear, "Start");
            flush();
            Check(panels.All(panel => panel.forceRenderingOff) && hover.isActiveAndEnabled && collider.enabled &&
                collider.GetComponent(hoverType) == hover && (float)Call(hover, "GetHoverOffset") == 0f,
                "merging leaves the original collider and ESP hover instance available for interaction");
            Call(wear, "Highlight");
            Call(materialManager, "Update");
            Check(panels.All(panel => !panel.forceRenderingOff) && panels[0].HasPropertyBlock() && hover.isActiveAndEnabled,
                "vanilla hammer highlighting restores native ESP-tagged renderers and leaves hover enabled");
        }
        finally
        {
            registry.Remove("esp");
            UnityEngine.Object.DestroyImmediate(host);
        }
    }

    private static void CheckInterruptedRebuild(Component driver, Func<string, Vector3, Component> addPiece,
        Func<Transform, string, Vector3, int, MeshRenderer> addPanel)
    {
        var pieces = new List<Component>();
        var panels = new List<MeshRenderer>();
        Call(driver, "StartSession");
        try
        {
            for (int i = 0; i < 12; i++)
            {
                var piece = addPiece("fixture_pending_panel", new Vector3(12000 + i * .5f, 2, 0));
                pieces.Add(piece);
                var body = ((GameObject)Field(piece, "m_new")).transform;
                panels.Add(addPanel(body, "panel", Vector3.zero, 0));
                Call(driver, "Track", piece, Time.unscaledTime);
            }
            var membership = (IDictionary)Field(driver, "_membership");
            var cell = CellFor(membership, pieces[0]);
            void Step() => Call(driver, "AdvanceBuild", cell, 0L);
            void PrepareProxy()
            {
                // Only count meshes built during this attempt. Unity destruction is deferred.
                var existing = new HashSet<int>(Resources.FindObjectsOfTypeAll<MeshFilter>().Select(f => f.GetInstanceID()));
                Field(cell, "Due", -1f);
                for (int i = 0; i < 500; i++)
                {
                    Step();
                    if (Resources.FindObjectsOfTypeAll<MeshFilter>().Any(f => f.name == "Blasted building mesh" &&
                        f.sharedMesh && !f.gameObject.activeInHierarchy && !existing.Contains(f.GetInstanceID())))
                    {
                        Check(Field(cell, "Rebuild") != null && panels.All(r => !r.forceRenderingOff),
                            "pending combined geometry leaves all source renderers visible");
                        return;
                    }
                }
                throw new Exception("Expected a prepared, inactive building mesh before ownership transfer");
            }
            void CompletePending()
            {
                for (int i = 0; i < 500 && Field(cell, "Rebuild") != null; i++) Step();
                Check(Field(cell, "Rebuild") == null, "incremental cell completes");
            }

            PrepareProxy();
            var block = new MaterialPropertyBlock();
            block.SetFloat("_ExternalFixtureProperty", .5f);
            foreach (var panel in panels) panel.SetPropertyBlock(block);
            CompletePending();
            Check(panels.All(r => !r.forceRenderingOff && r.HasPropertyBlock()),
                "a direct material change after mesh creation cannot activate stale geometry");
            foreach (var panel in panels) panel.SetPropertyBlock(null);

            PrepareProxy();
            Call(pieces[0], "OnDestroy");
            Check(!membership.Contains(pieces[0]) && panels.All(r => !r.forceRenderingOff),
                "destruction while preparing a group keeps the native renderers visible");
            Field(cell, "Due", -1f);
            Step();
            CompletePending();
            Check(!panels[0].forceRenderingOff && panels.Skip(1).All(r => r.forceRenderingOff),
                "the next rebuild takes ownership of surviving sources only");

            PrepareProxy();
            Call(driver, "StopSession");
            Check(Field(cell, "Rebuild") == null && panels.All(r => !r.forceRenderingOff) &&
                ((IDictionary)Field(driver, "_mergedOwners")).Count == 0,
                "stopping mid-build releases pending work and restores all native renderers");
        }
        finally { Call(driver, "StopSession"); }
    }

    private static void CheckColorVariation(Component driver, Component scene, object setting, Material original, Func<string, Vector3, Component> addPiece,
        Func<Transform, string, Vector3, int, MeshRenderer> addPanel, Action flush)
    {
        var accepted = new Material(original);
        accepted.SetFloat("_ValueNoise", .3f);
        accepted.SetFloat("_ValueNoiseVertex", 1f);
        var tinted = new Material(accepted);
        tinted.SetFloat("_ValueNoiseVertex", 0f);
        var transparent = new Material(accepted) { renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent };
        var pieces = new List<Component>();
        var near = new List<MeshRenderer>();
        var far = new List<MeshRenderer>();
        var partialNear = new List<MeshRenderer>();
        var partialFar = new List<MeshRenderer>();
        var rejected = new List<MeshRenderer>();
        foreach (var mat in new[] { accepted, tinted, transparent, accepted })
        {
            for (int i = 0; i < 8; i++)
            {
                var piece = addPiece("fixture_color_body", new Vector3(9600 + pieces.Count / 8 * 32 + i * .6f, 1, 3));
                pieces.Add(piece);
                var body = ((GameObject)Field(piece, "m_new")).transform;
                var high = addPanel(body, "high", Vector3.zero, 0);
                var low = addPanel(body, "low", Vector3.zero, 0);
                high.sharedMaterial = low.sharedMaterial = mat;
                bool partial = pieces.Count > 24;
                if (partial) low.sharedMaterial = transparent;
                var lod = body.gameObject.AddComponent<LODGroup>();
                lod.SetLODs(new[] { new LOD(.18f, new Renderer[] { high }), new LOD(.06f, new Renderer[] { low }) });
                lod.size = 2;
                lod.localReferencePoint = Vector3.zero;
                if (partial) { partialNear.Add(high); partialFar.Add(low); }
                else if (mat == accepted) { near.Add(high); far.Add(low); }
                else rejected.Add(high);
            }
        }
        var camera = new GameObject("Color range test").AddComponent<Camera>();
        camera.enabled = false;
        camera.targetTexture = new RenderTexture(64, 64, 16);
        var oldBias = QualitySettings.lodBias;
        var oldLevel = QualitySettings.maximumLODLevel;
        var playerRoot = new GameObject("Fixture local player");
        playerRoot.SetActive(false);
        var playerType = scene.GetType().Assembly.GetType("Player", true);
        var localPlayer = playerType.GetField("m_localPlayer", Members);
        var sceneInstance = scene.GetType().GetField("s_instance", Members);
        var previousPlayer = localPlayer.GetValue(null);
        var previousScene = sceneInstance.GetValue(null);
        var worldPieces = (IList)pieces[0].GetType().GetMethod("GetAllInstances", Members).Invoke(null, null);
        try
        {
            localPlayer.SetValue(null, playerRoot.AddComponent(playerType));
            sceneInstance.SetValue(null, scene);
            foreach (var piece in pieces) worldPieces.Add(piece);
            QualitySettings.lodBias = 1;
            QualitySettings.maximumLODLevel = 0;
            SetBool(setting, true);
            Call(driver, "LateUpdate");
            flush();
            foreach (var distance in new[] { 2f, 10f, 18f, 28f, 60f, 2f })
            {
                camera.transform.position = (near[0].transform.position + near[7].transform.position) * .5f - Vector3.forward * distance;
                camera.Render();
                bool merged = distance == 2f || distance == 18f;
                Check(near.Concat(far).All(r => r.forceRenderingOff == merged),
                    "color LOD owns both original stages only inside their common near or far band at " + distance);
            }
            foreach (var source in rejected)
            {
                camera.transform.position = source.transform.position - Vector3.forward * 2f;
                camera.Render();
                Check(!source.forceRenderingOff, "transparent and per-object tint materials stay native with color variation enabled");
            }
            foreach (float distance in new[] { 2f, 18f })
            {
                camera.transform.position = (partialNear[0].transform.position + partialNear[7].transform.position) * .5f - Vector3.forward * distance;
                camera.Render();
                Check(partialNear.All(r => r.forceRenderingOff == (distance == 2f)) && partialFar.All(r => !r.forceRenderingOff),
                    "an unsupported low material keeps the original far stage and retains eligible near batching");
            }
            camera.transform.position = (near[0].transform.position + near[7].transform.position) * .5f - Vector3.forward * 2f;
            camera.Render();
            Check(near.All(r => r.forceRenderingOff), "returning to the noisy floor resumes near rendering");
            foreach (bool enabled in new[] { false, true })
            {
                SetBool(setting, enabled);
                Call(driver, "LateUpdate");
                if (enabled) flush();
                camera.Render();
                Check((bool)Field(driver, "_active") == enabled && near.All(r => r.forceRenderingOff == enabled),
                    "the mesh checkbox starts or stops the session and its opaque vertex-noise geometry together");
            }
        }
        finally
        {
            SetBool(setting, false);
            Call(driver, "LateUpdate");
            foreach (var piece in pieces) worldPieces.Remove(piece);
            localPlayer.SetValue(null, previousPlayer);
            sceneInstance.SetValue(null, previousScene);
            UnityEngine.Object.DestroyImmediate(playerRoot);
            QualitySettings.lodBias = oldBias;
            QualitySettings.maximumLODLevel = oldLevel;
            var target = camera.targetTexture;
            camera.targetTexture = null;
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(camera.gameObject);
        }
        Check(near.Concat(far).All(r => !r.forceRenderingOff), "ending the color session restores both levels");
    }
}

public class FixtureMaterialModifier : MonoBehaviour { }
public sealed class DerivedFixtureMaterialModifier : FixtureMaterialModifier { }
