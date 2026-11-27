using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

// Correct the scope of the game's existing duplicate cleanup. No periodic scan,
// terrain-data merge, ownership transfer from another peer, or Save hook.
internal static class TerrainCompilerCleanup
{
    private sealed class LoadReceipt
    {
        internal ZDO? Zdo;
        internal ZDOID Uid;
        internal bool Valid;
    }

    private struct Entry
    {
        internal TerrainComp Comp;
        internal ZNetView View;
        internal ZDO Zdo;
        internal Heightmap Heightmap;
        internal ZDOID Uid;
        internal uint Revision;
        internal long Owner;
        internal Vector3 Position;
        internal Vector2s Zone;
        internal int Operations, Group;
        internal bool Valid;
    }

    private struct Group
    {
        internal int Winner, Count;
        internal bool Blocked, SnowTerrain;
    }

    private static readonly List<(MethodBase Target, MethodInfo Hook)> Installed = new();
    private static readonly List<TerrainComp> Snapshot = new();
    private static readonly List<Entry> Entries = new();
    private static readonly List<Group> Groups = new();
    private static readonly Dictionary<Vector2s, int> GroupByZone = new();
    private static readonly HashSet<ZDOID> SeenIds = new();
    private static readonly HashSet<TerrainComp> Registered = new();
    private static readonly HashSet<Heightmap> Rebuilds = new();
    private static ConditionalWeakTable<TerrainComp, LoadReceipt> _loads = new();
    private static HashSet<TerrainComp> _duplicates = null!;
    private static List<TerrainComp> _registry = null!;
    private static AccessTools.FieldRef<TerrainComp, bool> _initialized = null!;
    private static AccessTools.FieldRef<TerrainComp, int> _operations = null!;
    private static AccessTools.FieldRef<TerrainComp, uint> _lastRevision = null!;
    private static AccessTools.FieldRef<TerrainComp, ZNetView> _view = null!;
    private static AccessTools.FieldRef<TerrainComp, Heightmap> _heightmap = null!;
    private static int _terrainVersion;
    private static AccessTools.FieldRef<TerrainComp, double> _snowTime = null!;
    private static AccessTools.FieldRef<TerrainComp, bool[]> _snowSettled = null!, _modifiedPaint = null!;
    private static AccessTools.FieldRef<TerrainComp, Color[]> _paintMask = null!;
    private static AccessTools.FieldRef<TerrainComp, int> _pitch = null!;
    private static AccessTools.FieldRef<ZNetScene, Dictionary<ZDO, ZNetView>> _sceneInstances = null!;
    private static bool _enabled, _busy, _warned;
    private static int _generation;

    internal static void Install(Harmony harmony)
    {
        if (_enabled || Installed.Count != 0) return;
        try
        {
            PrepareAccessors();
            ValidateContract();
            // Load receipts must exist before cleanup can consume an object.
            Patch(harmony, Required(typeof(TerrainComp), "Load"), nameof(LoadPrefix), true);
            Patch(harmony, Required(typeof(TerrainComp), "Load"), nameof(LoadPostfix), false);
            Patch(harmony, Required(typeof(ZNetScene), "Shutdown"), nameof(SceneShutdownPrefix), true);
            Patch(harmony, Required(typeof(TerrainComp), "TryCleanInvalidTCs"), nameof(Prefix), true);
            _enabled = true;
            _warned = false;
            LiquidStuckFixPlugin.Log.LogInfo("Installed per-zone terrain compiler duplicate cleanup.");
        }
        catch (Exception ex)
        {
            _enabled = false;
            SceneShutdownPrefix();
            for (int i = Installed.Count - 1; i >= 0; i--)
            {
                try { harmony.Unpatch(Installed[i].Target, Installed[i].Hook); }
                catch (Exception cleanup) { LiquidStuckFixPlugin.Log.LogWarning("Terrain cleanup rollback: " + cleanup.Message); }
            }
            Installed.Clear();
            LiquidStuckFixPlugin.Log.LogWarning("Terrain compiler cleanup skipped: " + ex.Message);
        }
    }

    internal static void Stop()
    {
        _enabled = false;
        SceneShutdownPrefix();
        // The plugin removes this module's dedicated Harmony patches after Stop.
        Installed.Clear();
    }

    internal static void SceneShutdownPrefix()
    {
        _generation++;
        _loads = new ConditionalWeakTable<TerrainComp, LoadReceipt>();
        _warned = false;
        if (!_busy) ClearScratch();
    }

    internal static void PrepareAccessors()
    {
        _duplicates = (HashSet<TerrainComp>)Field(typeof(TerrainComp), "s_duplicateInstances", typeof(HashSet<TerrainComp>), true).GetValue(null);
        _registry = (List<TerrainComp>)Field(typeof(TerrainComp), "s_instances", typeof(List<TerrainComp>), true).GetValue(null);
        _initialized = AccessTools.FieldRefAccess<TerrainComp, bool>("m_initialized");
        _operations = AccessTools.FieldRefAccess<TerrainComp, int>("m_operations");
        _lastRevision = AccessTools.FieldRefAccess<TerrainComp, uint>("m_lastDataRevision");
        _view = AccessTools.FieldRefAccess<TerrainComp, ZNetView>("m_nview");
        _heightmap = AccessTools.FieldRefAccess<TerrainComp, Heightmap>("m_hmap");
        _sceneInstances = AccessTools.FieldRefAccess<ZNetScene, Dictionary<ZDO, ZNetView>>("m_instances");
        FieldInfo? version = AccessTools.DeclaredField(typeof(TerrainComp), "terrainCompVersion");
        _terrainVersion = version?.IsLiteral == true && version.GetRawConstantValue() is int value ? value : 0;
        if (_terrainVersion == 2)
        {
            try
            {
                _snowTime = AccessTools.FieldRefAccess<TerrainComp, double>("m_lastSnowTimerIncrement");
                _snowSettled = AccessTools.FieldRefAccess<TerrainComp, bool[]>("m_snowSettled");
                _modifiedPaint = AccessTools.FieldRefAccess<TerrainComp, bool[]>("m_modifiedPaint");
                _paintMask = AccessTools.FieldRefAccess<TerrainComp, Color[]>("m_paintMask");
                _pitch = AccessTools.FieldRefAccess<TerrainComp, int>("m_pitch");
            }
            catch (ArgumentException) { _terrainVersion = 0; }
        }
        if (_terrainVersion != 1 && _terrainVersion != 2)
            LiquidStuckFixPlugin.Log.LogWarning("Unknown terrain snow contract; duplicate terrain groups will be retained.");
    }

    internal static void LoadPrefix(TerrainComp __instance)
    {
        if (_enabled && _loads.TryGetValue(__instance, out LoadReceipt? receipt)) receipt.Valid = false;
    }

    internal static void LoadPostfix(TerrainComp __instance, bool __result, bool __runOriginal)
    {
        if (!_enabled || !__runOriginal || !_initialized(__instance)) return;
        ZNetView view = _view(__instance);
        ZDO? zdo = view ? view.GetZDO() : null;
        if (zdo == null || zdo.m_uid.IsNone() || _lastRevision(__instance) != zdo.DataRevision) return;
        // Load returns false for a new tile without saved data, as well as for
        // malformed input. Only the former is a usable fresh compiler.
        if (!__result && (_operations(__instance) != 0 || zdo.GetByteArray(ZDOVars.s_TCData) != null)) return;
        LoadReceipt receipt = _loads.GetOrCreateValue(__instance);
        receipt.Zdo = zdo;
        receipt.Uid = zdo.m_uid;
        receipt.Valid = true;
    }

    internal static bool Prefix(TerrainComp __instance, bool __runOriginal)
    {
        if (!__runOriginal) return false;
        if (!_enabled) return true;
        if (_busy || _duplicates.Count == 0 || !_duplicates.Contains(__instance)) return false;
        ZNetScene scene = ZNetScene.instance;
        ZDOMan manager = ZDOMan.instance;
        if (!scene || manager == null) return false;
        int generation = _generation;
        _busy = true;
        try
        {
            ClearScratch();
            Snapshot.AddRange(_duplicates);
            foreach (TerrainComp comp in Snapshot)
                if (!comp) _duplicates.Remove(comp!);
            // One O(M) registry validation pass, not List.Contains for each of
            // the N candidates. Selection below remains O(N).
            Registered.UnionWith(_registry);
            HashSet<TerrainComp>.Enumerator pendingVersion = _duplicates.GetEnumerator();
            List<TerrainComp>.Enumerator registryVersion = _registry.GetEnumerator();
            Dictionary<ZDO, ZNetView> instances = _sceneInstances(scene);
            foreach (TerrainComp comp in Snapshot)
            {
                if (!comp)
                {
                    continue;
                }
                Vector3 position = comp.transform.position;
                if (!Finite(position)) throw new InvalidOperationException("Non-finite terrain compiler position.");
                Vector2s zone = ZoneSystem.GetZone(position);
                if (!GroupByZone.TryGetValue(zone, out int groupIndex))
                {
                    groupIndex = Groups.Count;
                    GroupByZone.Add(zone, groupIndex);
                    Groups.Add(new Group { Winner = -1 });
                }
                Entry entry = Capture(comp, position, zone, groupIndex, manager, instances);
                int index = Entries.Count;
                Entries.Add(entry);
                Group group = Groups[groupIndex];
                group.Count++;
                if (!entry.Valid || !SeenIds.Add(entry.Uid))
                    group.Blocked = true;
                else if (group.Winner < 0 || Prefer(entry, Entries[group.Winner]))
                    group.Winner = index;
                Groups[groupIndex] = group;
            }

            for (int i = 0; i < Groups.Count; i++)
            {
                Group group = Groups[i];
                if (group.Blocked || group.Count < 2 || _terrainVersion == 1) continue;
                group.Blocked = _terrainVersion != 2;
                if (!group.Blocked) group.SnowTerrain = MayHaveSnow(Entries[group.Winner]);
                Groups[i] = group;
            }

            // Complete validation before the first mutation, then revalidate the
            // survivor and candidate at each deletion boundary.
            for (int i = 0; i < Entries.Count; i++)
            {
                Entry entry = Entries[i];
                Group group = Groups[entry.Group];
                if (group.Blocked || group.Winner < 0) continue;
                Entry keeper = Entries[group.Winner];
                if (!ReferenceEquals(entry.Heightmap, keeper.Heightmap) ||
                    !Current(entry, manager, instances, checkOwner: true) ||
                    (group.Count > 1 && _terrainVersion == 2 &&
                     ((i != group.Winner && !SameLiveSnow(keeper.Comp, entry.Comp, group.SnowTerrain)) ||
                      !MatchesSavedSnow(entry, group.SnowTerrain))))
                {
                    group.Blocked = true;
                    Groups[entry.Group] = group;
                }
            }

            RequireStable(ref pendingVersion, ref registryVersion);
            bool interrupted = false;
            for (int i = 0; i < Entries.Count; i++)
            {
                if (!SameSession(scene, manager, generation)) break;
                Entry spare = Entries[i];
                Group group = Groups[spare.Group];
                if (group.Blocked || group.Count < 2 || group.Winner == i) continue;
                Entry keeper = Entries[group.Winner];
                if (spare.Uid == keeper.Uid || !Current(keeper, manager, instances, true) ||
                    !Current(spare, manager, instances, true) || !SameLiveSnow(keeper.Comp, spare.Comp, group.SnowTerrain))
                {
                    group.Blocked = true;
                    Groups[spare.Group] = group;
                    continue;
                }
                if (!spare.View.HasOwner())
                {
                    spare.View.ClaimOwnership();
                    // Claim only an unowned candidate, never steal from a peer.
                    if (!Current(keeper, manager, instances, true) || !Current(spare, manager, instances, false) ||
                        !spare.View.IsOwner() || !SameLiveSnow(keeper.Comp, spare.Comp, group.SnowTerrain))
                    {
                        group.Blocked = true;
                        Groups[spare.Group] = group;
                        continue;
                    }
                }
                RequireStable(ref pendingVersion, ref registryVersion);
                if (!SameSession(scene, manager, generation)) break;
                // Even a callback that throws after detaching the view may have
                // changed which compiler feeds this tile. Queue a delayed refresh
                // before that boundary; a refused deletion only causes one safe
                // extra refresh, never an immediate regeneration.
                Rebuilds.Add(keeper.Heightmap);
                scene.Destroy(spare.Comp.gameObject);
                if (!SameSession(scene, manager, generation)) break;
                // A foreign prefix can refuse destruction. Do not pretend the
                // pending candidate or registry was successfully cleaned then.
                bool completed = ReferenceEquals(_view(spare.Comp), spare.View) && spare.View.GetZDO() == null &&
                    (!instances.TryGetValue(spare.Zdo, out ZNetView? registered) || !ReferenceEquals(registered, spare.View));
                // Public enumerators detect changes made by synchronous callbacks
                // before our own list/set removals invalidate their versions.
                interrupted = !Stable(ref pendingVersion, ref registryVersion);
                if (completed)
                {
                    _registry.Remove(spare.Comp);
                    _duplicates.Remove(spare.Comp);
                    Registered.Remove(spare.Comp);
                }
                if (interrupted) break;
                if (!completed)
                {
                    group.Blocked = true;
                    Groups[spare.Group] = group;
                    continue;
                }
                pendingVersion = _duplicates.GetEnumerator();
                registryVersion = _registry.GetEnumerator();
            }

            // Only completed groups leave the pending set. New or changed
            // candidates survive for a later natural game cleanup call.
            for (int i = 0; !interrupted && i < Entries.Count; i++)
            {
                Entry entry = Entries[i];
                Group group = Groups[entry.Group];
                if (group.Blocked || group.Winner != i || !SameSession(scene, manager, generation)) continue;
                bool current = Current(entry, manager, instances, true);
                RequireStable(ref pendingVersion, ref registryVersion);
                if (current)
                {
                    _duplicates.Remove(entry.Comp);
                    pendingVersion = _duplicates.GetEnumerator();
                }
            }
        }
        catch (Exception ex)
        {
            // Never resume the global original after any partial deletion.
            Warn("Terrain compiler cleanup deferred: " + ex.Message);
        }
        finally
        {
            if (SameSession(scene, manager, generation))
            {
                foreach (Heightmap heightmap in Rebuilds)
                {
                    try { if (heightmap) RequestRebuild(heightmap); }
                    catch (Exception ex) { Warn("Terrain cleanup rebuild deferred: " + ex.Message); }
                }
            }
            ClearScratch();
            _busy = false;
        }
        return false;
    }

    private static Entry Capture(TerrainComp comp, Vector3 position, Vector2s zone, int group,
        ZDOMan manager, Dictionary<ZDO, ZNetView> instances)
    {
        Entry entry = new() { Comp = comp, Position = position, Zone = zone, Group = group };
        if (!_initialized(comp)) return entry;
        ZNetView view = _view(comp);
        Heightmap heightmap = _heightmap(comp);
        if (!view || !heightmap) return entry;
        ZDO zdo = view.GetZDO();
        if (zdo == null || zdo.m_uid.IsNone()) return entry;
        entry.View = view; entry.Zdo = zdo; entry.Heightmap = heightmap;
        entry.Uid = zdo.m_uid; entry.Revision = zdo.DataRevision; entry.Owner = zdo.GetOwner();
        entry.Operations = _operations(comp);
        entry.Valid = Current(entry, manager, instances, true);
        return entry;
    }

    private static bool Current(Entry entry, ZDOMan manager, Dictionary<ZDO, ZNetView> instances, bool checkOwner)
    {
        if (!entry.Comp || !entry.View || !entry.Heightmap || entry.Zdo == null ||
            !Registered.Contains(entry.Comp) ||
            !_initialized(entry.Comp) || !ReferenceEquals(_view(entry.Comp), entry.View) ||
            !ReferenceEquals(_heightmap(entry.Comp), entry.Heightmap) ||
            entry.Heightmap.m_doLateUpdate < 0 || entry.Heightmap.m_doLateUpdate > 2 ||
            !ReferenceEquals(entry.View.GetZDO(), entry.Zdo) || entry.Zdo.m_uid != entry.Uid ||
            !ReferenceEquals(manager.GetZDO(entry.Uid), entry.Zdo) ||
            !instances.TryGetValue(entry.Zdo, out ZNetView? registered) || !ReferenceEquals(registered, entry.View) ||
            entry.Revision != entry.Zdo.DataRevision || _lastRevision(entry.Comp) != entry.Revision ||
            _operations(entry.Comp) != entry.Operations || entry.Operations < 0 ||
            (checkOwner && entry.Zdo.GetOwner() != entry.Owner) ||
            !_loads.TryGetValue(entry.Comp, out LoadReceipt? receipt) || !receipt.Valid ||
            !ReferenceEquals(receipt.Zdo, entry.Zdo) || receipt.Uid != entry.Uid)
            return false;
        Vector3 position = entry.Comp.transform.position;
        Vector3 hmapPosition = entry.Heightmap.transform.position;
        return position.Equals(entry.Position) && entry.Zdo.GetPosition().Equals(position) &&
               position.x == hmapPosition.x && position.z == hmapPosition.z &&
               ZoneSystem.GetZone(position).Equals(entry.Zone) && _duplicates.Contains(entry.Comp);
    }

    private static bool MayHaveSnow(Entry keeper)
    {
        // Outside snowy terrain, a different green channel can just be cultivation.
        // If a heightmap has no usable biome data, compare the paint conservatively.
        try
        {
            return WorldGenerator.instance == null || WorldGenerator.IsDeepnorth(keeper.Position.x, keeper.Position.z)
                || keeper.Heightmap.HaveBiome(Heightmap.Biome.DeepNorth);
        }
        catch (Exception) { return true; }
    }

    private readonly struct SnowState
    {
        internal readonly double Time;
        internal readonly int Pitch;
        internal readonly bool[] Modified, Settled;
        internal readonly Color[] Paint;

        internal SnowState(TerrainComp comp)
        {
            Time = _snowTime(comp);
            Pitch = _pitch(comp);
            Modified = _modifiedPaint(comp);
            Settled = _snowSettled(comp);
            Paint = _paintMask(comp);
        }

        internal bool Valid => !double.IsNaN(Time) && !double.IsInfinity(Time) && Pitch > 0 &&
            Modified != null && (long)Pitch * Pitch == Modified.Length && Settled?.Length == Modified.Length &&
            Paint?.Length == Modified.Length;

        internal bool MatchesCell(int index, bool modified, float green) =>
            Modified[index] == modified && (!modified ||
                (!float.IsInfinity(green) && Paint[index].g == green));
    }

    private static bool SameLiveSnow(TerrainComp keeper, TerrainComp spare, bool snowTerrain)
    {
        if (_terrainVersion == 1) return true;
        SnowState a = new(keeper), b = new(spare);
        if (!a.Valid || !b.Valid || a.Time != b.Time || a.Pitch != b.Pitch) return false;
        if (!snowTerrain && a.Time == 0) return true;
        for (int i = 0; i < a.Modified.Length; i++)
        {
            if (!b.MatchesCell(i, a.Modified[i], a.Paint[i].g) ||
                (a.Modified[i] && a.Settled[i] != b.Settled[i])) return false;
        }
        return true;
    }

    // A snow tick can change the live clock before yielding or skip a paint-only
    // save. Prove each live projection agrees with its own durable record once
    // before mutation. Current then protects that revision across callbacks.
    private static bool MatchesSavedSnow(Entry entry, bool snowTerrain)
    {
        SnowState live = new(entry.Comp);
        if (!live.Valid) return false;
        bool comparePaint = snowTerrain || live.Time != 0;
        byte[]? data = entry.Zdo.GetByteArray(ZDOVars.s_TCData);
        if (data == null)
            return live.Time == 0 && (!comparePaint || Array.IndexOf(live.Modified, true) < 0);

        try
        {
            using var source = new MemoryStream(data, writable: false);
            using var gzip = new GZipStream(source, CompressionMode.Decompress);
            using var reader = new BinaryReader(new BufferedStream(gzip));
            int version = reader.ReadInt32();
            if ((version != 1 && version != 2) || reader.ReadInt32() != entry.Operations) return false;
            // The last operation position (3 floats) and radius occupy 16 bytes.
            reader.ReadInt64();
            reader.ReadInt64();
            int heights = reader.ReadInt32();
            if (heights != live.Modified.Length) return false;
            for (int i = 0; i < heights; i++)
                if (reader.ReadBoolean()) reader.ReadInt64(); // level and smooth deltas

            int paints = reader.ReadInt32();
            int width = live.Pitch - 1;
            bool legacyEdges = paints != live.Modified.Length;
            if (legacyEdges && (width < 2 || paints != (long)width * width)) return false;
            for (int i = 0; i < paints; i++)
            {
                bool modified = reader.ReadBoolean();
                float green = 0f;
                if (modified)
                {
                    reader.ReadSingle();
                    green = reader.ReadSingle();
                    reader.ReadInt64(); // blue and alpha
                }
                if (!comparePaint) continue;
                if (!legacyEdges)
                {
                    if (!live.MatchesCell(i, modified, green)) return false;
                    continue;
                }
                // Load expands old width² masks by repeating the last row and column.
                int x = i % width, y = i / width, cell = y * live.Pitch + x;
                if (!live.MatchesCell(cell, modified, green) ||
                    (x == width - 1 && !live.MatchesCell(cell + 1, modified, green)) ||
                    (y == width - 1 && !live.MatchesCell(cell + live.Pitch, modified, green)) ||
                    (i == paints - 1 && !live.MatchesCell(cell + live.Pitch + 1, modified, green))) return false;
            }
            double savedTime = version == 2 ? reader.ReadDouble() : 0d;
            return savedTime == live.Time && reader.BaseStream.ReadByte() == -1;
        }
        catch (IOException) { return false; }
        catch (InvalidDataException) { return false; }
    }

    private static bool Prefer(Entry candidate, Entry current) =>
        Prefer(candidate.Operations, candidate.Uid.UserID, candidate.Uid.ID,
            current.Operations, current.Uid.UserID, current.Uid.ID);

    internal static bool Prefer(int operations, long userId, uint id, int currentOperations, long currentUserId, uint currentId)
    {
        if (operations != currentOperations) return operations > currentOperations;
        // ZDOID.CompareTo uses a process-local UserKey, not the stable user ID.
        return userId < currentUserId || (userId == currentUserId && id < currentId);
    }

    internal static void RequestRebuild(Heightmap heightmap)
    {
        int pending = heightmap.m_doLateUpdate;
        if (pending < 0 || pending > 2) throw new InvalidOperationException("Unknown Heightmap rebuild scheduling mode.");
        // 1 and 2 select different game update paths; neither is a countdown.
        // Poke upgrades any paint-only request to Full without immediate work.
        heightmap.Poke(pending == 0 ? 1 : pending, paintOnly: false);
    }

    private static bool SameSession(ZNetScene scene, ZDOMan manager, int generation) =>
        _enabled && generation == _generation && scene && ReferenceEquals(scene, ZNetScene.instance) &&
        ReferenceEquals(manager, ZDOMan.instance);

    private static bool Finite(Vector3 point) =>
        !float.IsNaN(point.x) && !float.IsInfinity(point.x) && !float.IsNaN(point.y) &&
        !float.IsInfinity(point.y) && !float.IsNaN(point.z) && !float.IsInfinity(point.z);

    private static bool Stable(ref HashSet<TerrainComp>.Enumerator pending, ref List<TerrainComp>.Enumerator registry)
    {
        try { pending.MoveNext(); registry.MoveNext(); return true; }
        catch (InvalidOperationException) { return false; }
    }

    private static void RequireStable(ref HashSet<TerrainComp>.Enumerator pending, ref List<TerrainComp>.Enumerator registry)
    {
        if (!Stable(ref pending, ref registry))
            throw new InvalidOperationException("Terrain candidates changed during cleanup; remaining work is preserved.");
    }

    private static void ClearScratch()
    {
        Snapshot.Clear(); Entries.Clear(); Groups.Clear(); GroupByZone.Clear(); SeenIds.Clear(); Registered.Clear(); Rebuilds.Clear();
    }

    private static void Warn(string message)
    {
        if (_warned) return;
        _warned = true;
        LiquidStuckFixPlugin.Log.LogWarning(message);
    }

    internal static void ValidateContract()
    {
        MethodInfo target = Required(typeof(TerrainComp), "TryCleanInvalidTCs");
        MethodInfo load = Required(typeof(TerrainComp), "Load");
        MethodInfo poke = Required(typeof(Heightmap), "Poke", typeof(int), typeof(bool));
        if (target.ReturnType != typeof(void) || load.ReturnType != typeof(bool))
            throw new InvalidOperationException("Terrain cleanup/load signature changed.");
        List<CodeInstruction> body = PatchProcessor.GetOriginalInstructions(target);
        FieldInfo duplicate = Field(typeof(TerrainComp), "s_duplicateInstances", typeof(HashSet<TerrainComp>), true);
        MethodInfo destroy = Required(typeof(ZNetScene), "Destroy", typeof(GameObject));
        MethodInfo clear = Required(typeof(HashSet<TerrainComp>), "Clear");
        int duplicateReads = 0, destroys = 0, clears = 0, sorts = 0;
        foreach (CodeInstruction code in body)
        {
            if (code.LoadsField(duplicate)) duplicateReads++;
            if (code.Calls(destroy)) destroys++;
            if (code.Calls(clear)) clears++;
            if (code.operand is MethodInfo method && method.DeclaringType == typeof(System.Linq.Enumerable))
            {
                if (method.Name == "GroupBy") throw new InvalidOperationException("Terrain cleanup already groups its candidates.");
                if (method.Name == "OrderBy") sorts++;
            }
        }
        if (duplicateReads != 4 || destroys != 1 || clears != 1 || sorts != 1)
            throw new InvalidOperationException("Original global terrain duplicate cleanup shape changed.");
        // Existing normalized helper excludes metadata tokens, MVIDs and branch
        // offsets; only these directly used rebuild methods are constrained.
        if (SnowRebuildOptimization.Fingerprint(PatchProcessor.GetOriginalInstructions(poke)) != SnowRebuildOptimization.PokeContract ||
            SnowRebuildOptimization.Fingerprint(PatchProcessor.GetOriginalInstructions(
                Required(typeof(Heightmap), "TrySetPaintOnlyRequest", typeof(bool)))) != SnowRebuildOptimization.RequestContract)
            throw new InvalidOperationException("Heightmap rebuild request contract changed.");
    }

    private static MethodInfo Required(Type type, string name, params Type[] arguments) =>
        AccessTools.DeclaredMethod(type, name, arguments) ?? throw new MissingMethodException(type.FullName, name);

    private static FieldInfo Field(Type type, string name, Type expected, bool isStatic)
    {
        FieldInfo field = AccessTools.DeclaredField(type, name) ?? throw new MissingFieldException(type.FullName, name);
        if (field.FieldType != expected || field.IsStatic != isStatic) throw new InvalidOperationException("Field contract changed: " + name);
        return field;
    }

    private static void Patch(Harmony harmony, MethodInfo target, string name, bool prefix)
    {
        MethodInfo method = AccessTools.DeclaredMethod(typeof(TerrainCompilerCleanup), name)
            ?? throw new MissingMethodException(typeof(TerrainCompilerCleanup).FullName, name);
        Installed.Add((target, method));
        HarmonyMethod patch = new(method) { priority = prefix && name == nameof(LoadPrefix) ? Priority.First : Priority.Last };
        if (prefix) harmony.Patch(target, prefix: patch);
        else harmony.Patch(target, postfix: patch);
    }
}
