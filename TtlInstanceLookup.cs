using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

/// <summary>Shares only repeated occupancy queries inside the original synchronous TTL loop.</summary>
internal static class TtlInstanceLookup
{
    private const int MaxSectors = 2048;
    private static readonly MethodInfo Ttl = AccessTools.DeclaredMethod(typeof(ZoneSystem), "UpdateTTL", new[] { typeof(float) });
    private static readonly MethodInfo Query = AccessTools.DeclaredMethod(typeof(ZNetScene), "HaveInstanceInSector", new[] { typeof(Vector2s) });
    private static readonly MethodInfo Rewrite = AccessTools.DeclaredMethod(typeof(TtlInstanceLookup), nameof(Transpile));
    private static AccessTools.FieldRef<ZNetScene, Dictionary<ZDO, ZNetView>>? _instances;
    private static AccessTools.FieldRef<Dictionary<ZDO, ZNetView>, int>? _version;
    private static PatchInfo[] _states = Array.Empty<PatchInfo>();
    private static Patch[][] _expected = Array.Empty<Patch[]>();
    private static readonly Dictionary<Vector2s, Witness> Seen = new();
    private static Dictionary<ZDO, ZNetView>? _registry;
    private static Dictionary<ZDO, ZNetView>.Enumerator _cursor;
    private static ZNetScene? _scene;
    private static int _depth, _queries, _initialVersion, _thread;
    private static bool _enabled, _valid, _enumerating, _complete, _inQuery;

    // A cached typed adapter also permits a managed fixture to exercise the scan
    // separately from Unity native getters. Runtime always uses the original reads.
    private delegate bool SectorReader(ZNetView view, out Vector2s sector);
    private static SectorReader _readSector = ReadSector;

    private readonly struct Witness
    {
        internal readonly ZDO Key;
        internal readonly ZDOID Uid;
        internal readonly ZNetView View;
        internal Witness(ZDO key, ZNetView view) { Key = key; Uid = key.m_uid; View = view; }
    }

    internal static void Install(Harmony harmony)
    {
        if (_enabled) return;
        try
        {
            MethodBase[] dependencies = TtlInstanceLookupContract.Validate();
            _instances = AccessTools.FieldRefAccess<ZNetScene, Dictionary<ZDO, ZNetView>>("m_instances");
            FieldInfo version = AccessTools.DeclaredField(typeof(Dictionary<ZDO, ZNetView>), "_version") ??
                                AccessTools.DeclaredField(typeof(Dictionary<ZDO, ZNetView>), "version");
            if (version?.FieldType != typeof(int) || version.IsStatic)
                throw new InvalidOperationException("Dictionary mutation version is unavailable.");
            _version = AccessTools.FieldRefAccess<Dictionary<ZDO, ZNetView>, int>(version);
            _states = dependencies.Select(PatchManager.ToPatchInfo).ToArray();
            if (_states.Any(state => All(state).Any()))
                throw new InvalidOperationException("Related TTL/occupancy query hooks are already present.");
            harmony.Patch(Ttl, prefix: new HarmonyMethod(typeof(TtlInstanceLookup), nameof(Begin)),
                transpiler: new HarmonyMethod(Rewrite) { priority = Priority.Last },
                finalizer: new HarmonyMethod(typeof(TtlInstanceLookup), nameof(Finish)));
            _expected = _states.Select(state => All(state).ToArray()).ToArray();
            _thread = Thread.CurrentThread.ManagedThreadId;
            _enabled = true;
            LiquidStuckFixPlugin.Log.LogInfo("Installed scoped TTL occupancy query sharing.");
        }
        catch (Exception ex)
        {
            Stop();
            try { harmony.UnpatchSelf(); }
            catch (Exception cleanup) { LiquidStuckFixPlugin.Log.LogWarning("TTL lookup rollback failed: " + cleanup.Message); }
            LiquidStuckFixPlugin.Log.LogWarning("Skipped TTL lookup sharing: " + ex.Message);
        }
    }

    internal static void Stop()
    {
        _enabled = false;
        Clear();
        _depth = 0;
        _states = Array.Empty<PatchInfo>(); _expected = Array.Empty<Patch[]>();
    }

    private static void Begin(out bool __state)
    {
        __state = _enabled && Thread.CurrentThread.ManagedThreadId == _thread;
        if (!__state) return;
        _depth++;
        if (_depth != 1) { _valid = false; return; }
        Clear(); _valid = true;
    }

    private static Exception? Finish(Exception? __exception, bool __state)
    {
        if (__state)
        {
            if (_depth > 0) _depth--;
            if (_depth == 0) Clear();
        }
        return __exception;
    }

    private static void Clear()
    {
        if (_enumerating) _cursor.Dispose();
        _cursor = default; _registry = null; _scene = null;
        Seen.Clear(); _queries = 0; _enumerating = false; _complete = false; _valid = false;
    }

    internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
    {
        var original = instructions.ToList();
        TtlInstanceLookupContract.ValidateTtl(original);
        var output = original.Select(code => new CodeInstruction(code)).ToList();
        int at = output.FindIndex(code => code.Calls(Query));
        output[at].opcode = System.Reflection.Emit.OpCodes.Call;
        output[at].operand = AccessTools.DeclaredMethod(typeof(TtlInstanceLookup), nameof(SharedQuery));
        return output;
    }

    internal static bool SharedQuery(ZNetScene scene, Vector2s sector) =>
        TryQuery(scene, sector, out bool result) ? result : scene.HaveInstanceInSector(sector);

    internal static bool TryQuery(ZNetScene scene, Vector2s sector, out bool result)
    {
        result = false;
        if (!_enabled || !_valid || _depth != 1 || Thread.CurrentThread.ManagedThreadId != _thread) return false;
        if (_inQuery) { _valid = false; return false; }
        _queries++;
        // A few queries rarely amortize index construction. Keep their vanilla
        // early exits; only a fourth occupancy probe starts a shared scan.
        if (_queries <= 3) return false;
        if (!ContractUnchanged()) { _valid = false; return false; }
        _inQuery = true;
        try
        {
            Dictionary<ZDO, ZNetView> registry = _instances!(scene);
            if (!_enumerating)
            {
                _registry = registry; _scene = scene; _initialVersion = _version!(registry);
                _cursor = registry.GetEnumerator(); _enumerating = true;
            }
            if (!ReferenceEquals(_scene, scene) || !ReferenceEquals(_registry, registry) ||
                _version!(registry) != _initialVersion)
            { _valid = false; return false; }
            if (Seen.TryGetValue(sector, out Witness witness))
            {
                // A witness is evidence, not an alternate registry. Do not "repair"
                // mismatches or require GetZDO()==key, which vanilla never required.
                // Unchanged registry identity/version preserves the captured key/view
                // mapping without adding another ZDO hash lookup to the vanilla query.
                if (witness.Key.m_uid != witness.Uid || !_readSector(witness.View, out Vector2s currentSector) || currentSector != sector)
                { _valid = false; return false; }
                if (!_valid || _version(registry) != _initialVersion) return false;
                result = true; return true;
            }
            if (_complete) return true;
            while (true)
            {
                bool next;
                try { next = _cursor.MoveNext(); }
                catch (InvalidOperationException) { _valid = false; return false; }
                if (!next) break;
                KeyValuePair<ZDO, ZNetView> pair = _cursor.Current;
                bool occupied = _readSector(pair.Value, out Vector2s actual);
                if (!_valid || _version(registry) != _initialVersion) { _valid = false; return false; }
                if (!occupied) continue;
                if (!Seen.ContainsKey(actual))
                {
                    if (Seen.Count == MaxSectors) { _valid = false; return false; }
                    Seen.Add(actual, new Witness(pair.Key, pair.Value));
                }
                if (actual == sector) { result = true; return true; }
            }
            _complete = true;
            return _valid;
        }
        finally { _inQuery = false; }
    }

    private static bool ReadSector(ZNetView view, out Vector2s sector)
    {
        sector = default;
        if (!view || view.m_distant) return false;
        sector = ZoneSystem.GetZone(view.transform.position);
        return true;
    }

    private static IEnumerable<Patch> All(PatchInfo state) => state.prefixes.Concat(state.postfixes)
        .Concat(state.transpilers).Concat(state.finalizers).Concat(state.ilmanipulators);

    private static bool ContractUnchanged()
    {
        for (int i = 0; i < _states.Length; i++)
        {
            PatchInfo state = _states[i]; Patch[] expected = _expected[i];
            if (state.prefixes.Length + state.postfixes.Length + state.transpilers.Length + state.finalizers.Length + state.ilmanipulators.Length != expected.Length ||
                !Matches(state.prefixes, expected) || !Matches(state.postfixes, expected) || !Matches(state.transpilers, expected) ||
                !Matches(state.finalizers, expected) || !Matches(state.ilmanipulators, expected)) return false;
        }
        return true;
    }

    private static bool Matches(Patch[] actual, Patch[] expected)
    {
        foreach (Patch patch in actual)
        {
            bool found = false;
            foreach (Patch own in expected) if (ReferenceEquals(patch, own)) { found = true; break; }
            if (!found) return false;
        }
        return true;
    }
}
