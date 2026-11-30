using BlastedSwimmingTarredBugFix;
using UnityEngine;

int assertions = 0;
void Check(bool condition, string message)
{
    ++assertions;
    if (!condition) throw new Exception(message);
}
void Reset()
{
    ZNetScene.instance = new(); ZDOMan.instance = new(); ZNet.instance = new();
    Player.m_localPlayer = new(); ZoneSystem.instance = new();
    Time.frameCount = 1; Time.realtimeSinceStartup = 0;
    LiquidStuckFixPlugin.Log.Warnings.Clear();
    SceneObjectLifecycle.ResetState(); ZNetSceneRemoveObjectsPatch.ResetState();
}
(ZDO zdo, ZNetView view) Add(int id, bool persistent = true, bool owned = true)
{
    ZDO zdo = new() { m_uid = new(id), Persistent = persistent, Owned = owned };
    ZNetView view = new(zdo);
    ZDOMan.instance.Objects.Add(zdo.m_uid, zdo);
    ZNetScene.instance.Instances.Add(zdo, view);
    return (zdo, view);
}
bool Sweep(params ZDO[] keep) => ZNetSceneRemoveObjectsPatch.Prefix(ZNetScene.instance,
    keep.ToList(), new(), ZNetScene.instance.Instances, true);
SceneObjectLifecycle.DestroyState Capture(ZDO zdo, ZNetView view, bool ghost = false)
{
    SceneObjectLifecycle.BeforeViewDestroyed(view, zdo, ghost, true, out var state);
    return state;
}
SceneObjectLifecycle.InitializeAccessors();

Reset();
var (persistent, persistentView) = Add(1);
var state = Capture(persistent, persistentView);
persistentView.Alive = false;
SceneObjectLifecycle.AfterViewDestroyed(true, state);
Check(ZNetScene.instance.Instances.Count == 0 && !persistent.Created, "Dead persistent view must become recreatable");
Check(persistentView.GetZDO() == null && ZDOMan.instance.DestroyQueue.Count == 0, "Persistent ZDO must survive early cleanup");

Reset();
var (temporary, temporaryView) = Add(2, persistent: false);
SceneObjectLifecycle.AfterViewDestroyed(true, Capture(temporary, temporaryView));
Check(temporary.Created && ZDOMan.instance.DestroyQueue.SequenceEqual(new[] { temporary.m_uid }), "Pending owned destruction must retain Created");
Check(temporaryView.GetZDO() == null && ZNetScene.instance.Instances.Count == 0, "Pending view must detach without ResetZDO");

Reset();
var (remote, remoteView) = Add(3, persistent: false, owned: false);
SceneObjectLifecycle.AfterViewDestroyed(true, Capture(remote, remoteView));
Check(!remote.Created && ZDOMan.instance.DestroyQueue.Count == 0, "Remote owned ZDO must not be destroyed locally");

Reset();
var (ghost, ghostView) = Add(4);
SceneObjectLifecycle.AfterViewDestroyed(true, Capture(ghost, ghostView, ghost: true));
Check(ghost.Created && ZNetScene.instance.Instances.Count == 1, "Ghost must be untouched");

Reset();
var (replaced, oldView) = Add(5);
state = Capture(replaced, oldView);
var replacementView = new ZNetView(replaced);
ZNetScene.instance.Instances[replaced] = replacementView;
SceneObjectLifecycle.AfterViewDestroyed(true, state);
Check(replaced.Created && ReferenceEquals(ZNetScene.instance.Instances[replaced], replacementView), "Replacement registration must survive");

Reset();
var (oldZdo, changedView) = Add(6, false);
state = Capture(oldZdo, changedView);
changedView.ReplaceZdo(new ZDO { m_uid = new(99) });
SceneObjectLifecycle.AfterViewDestroyed(true, state);
Check(oldZdo.Created && ZDOMan.instance.DestroyQueue.Count == 0, "Changed attachment must invalidate early capture");

Reset();
var (pooled, pooledView) = Add(7, false);
state = Capture(pooled, pooledView);
ZDOMan.instance.Objects.Remove(pooled.m_uid);
pooled.m_uid = new(77);
ZDOMan.instance.Objects.Add(pooled.m_uid, pooled);
SceneObjectLifecycle.AfterViewDestroyed(true, state);
Check(pooled.Created && ZDOMan.instance.DestroyQueue.Count == 0, "Reused ZDO must not consume old capture");
Sweep();
Check(pooled.Created && ZDOMan.instance.DestroyQueue.Count == 0, "Broken mutable-key bucket must not delete the reused ZDO");

Reset();
var (sessionZdo, sessionView) = Add(8, false);
state = Capture(sessionZdo, sessionView);
ZDOMan.instance = new();
SceneObjectLifecycle.AfterViewDestroyed(true, state);
Check(sessionView.GetZDO() != null, "Manager replacement must invalidate early capture");

Reset();
var (unload, unloadView) = Add(9);
Check(!Sweep(), "Replacement must suppress vanilla on success");
Check(!unload.Created && !unloadView.gameObject && unloadView.GetZDO() == null, "Normal unload must clear and destroy view");

Reset();
var (keep, keepView) = Add(10);
Sweep(keep); Time.frameCount += 256; Sweep();
Check(!keep.Created && !keepView.gameObject, "Old byte earmark wrap must not preserve an out-of-area object");

Reset();
var (staleKey, staleView) = Add(11);
var (liveKey, liveView) = Add(12);
ZNetScene.instance.Instances[staleKey] = liveView;
Sweep(staleKey, liveKey);
Check(!staleKey.Created && liveKey.Created && liveView.gameObject && ReferenceEquals(liveView.GetZDO(), liveKey), "Mismatched view must survive cleanup of its stale key");

Reset();
for (int i = 0; i < 600; ++i) Add(1000 + i);
Sweep(); Check(ZNetScene.instance.Instances.Count == 0, "One pass must process all candidates beyond the former 250 cap");
for (int i = 0; i < 600; ++i) Add(2000 + i);
Sweep(); Check(ZNetScene.instance.Instances.Count == 0, "A second call in the same frame must have no retained quota");

Reset();
for (int i = 0; i < 600; ++i) Add(3000 + i);
Player.m_localPlayer = null; ZNet.instance.Dedicated = true;
Sweep(); Check(ZNetScene.instance.Instances.Count == 0, "Dedicated server without a player must also process the full pass");
ZNet.instance.Dedicated = false;
for (int i = 0; i < 600; ++i) Add(4000 + i);
Sweep(); Check(ZNetScene.instance.Instances.Count == 0, "Client loading keeps the full-pass behavior");

Reset();
var (failed, failedView) = Add(300, false);
var (afterFailed, _) = Add(301);
ZDOMan.instance.ThrowOnDestroy = failed.m_uid;
Check(!Sweep(), "Partial cleanup failure must never repeat vanilla");
Check(ReferenceEquals(failedView.GetZDO(), failed) && failed.Created && ZNetScene.instance.Instances.ContainsKey(failed), "Enqueue failure must preserve retry state");
Check(!afterFailed.Created, "One failed entry must not stop other entries");
ZDOMan.instance.ThrowOnDestroy = null;
++Time.frameCount; Sweep();
Check(ZDOMan.instance.DestroyQueue.Count == 1 && failed.Created, "Failed enqueue must succeed once on retry");

Reset();
var (destroyFailed, destroyFailedView) = Add(302);
destroyFailedView.gameObject.ThrowOnDestroy = true;
Sweep();
Check(ReferenceEquals(destroyFailedView.GetZDO(), destroyFailed) && ZNetScene.instance.Instances.ContainsKey(destroyFailed), "Destroy failure must preserve registration and attachment");
destroyFailedView.gameObject.ThrowOnDestroy = false;
++Time.frameCount; Sweep();
Check(!destroyFailed.Created && !destroyFailedView.gameObject, "Destroy retry must finish cleanup");

Reset();
var (filtered, filteredView) = Add(400);
var (otherLayer, otherLayerView) = Add(401);
filteredView.Alive = false; otherLayerView.Alive = false;
SceneObjectLifecycle.AfterAreaReady(ZNetScene.instance, default, false, true, new() { filtered }, ZNetScene.instance.Instances);
Check(!filtered.Created && otherLayer.Created, "Recovery must use only the supplied filtered list");
SceneObjectLifecycle.AfterAreaReady(ZNetScene.instance, default, false, true, new() { otherLayer }, ZNetScene.instance.Instances);
Check(otherLayer.Created, "Recovery must be throttled");
Time.realtimeSinceStartup = 2;
ZoneSystem.instance.Loaded = false;
SceneObjectLifecycle.AfterAreaReady(ZNetScene.instance, default, false, true, new() { otherLayer }, ZNetScene.instance.Instances);
Check(otherLayer.Created, "Unloaded zone must not inspect stale temporary list");
ZoneSystem.instance.Loaded = true;
SceneObjectLifecycle.AfterAreaReady(ZNetScene.instance, default, false, false, new() { otherLayer }, ZNetScene.instance.Instances);
Check(otherLayer.Created, "Skipped original must not inspect stale temporary list");
SceneObjectLifecycle.AfterAreaReady(ZNetScene.instance, default, false, true, new() { otherLayer }, ZNetScene.instance.Instances);
Check(!otherLayer.Created, "Later valid recovery must remove dead mapping");

Reset();
var (pendingMissing, pendingView) = Add(500, false);
ZNetScene.instance.Instances.Remove(pendingMissing);
SceneObjectLifecycle.AfterAreaReady(ZNetScene.instance, default, false, true, new() { pendingMissing }, ZNetScene.instance.Instances);
Check(pendingMissing.Created && ZDOMan.instance.DestroyQueue.Count == 0, "Missing mapping must not reset pending destruction");
bool respectSkipped = ZNetSceneRemoveObjectsPatch.Prefix(ZNetScene.instance, new(), new(), ZNetScene.instance.Instances, false);
Check(respectSkipped && pendingMissing.Created, "A prior prefix that skipped original must retain ownership");

Reset();
var (worldEntry, worldView) = Add(600);
worldView.Alive = false;
SceneObjectLifecycle.AfterAreaReady(ZNetScene.instance, default, false, true, new() { worldEntry }, ZNetScene.instance.Instances);
Sweep();
SceneObjectLifecycle.AfterSceneDestroyed(new ZNetScene());
var sceneField = typeof(ZNetSceneRemoveObjectsPatch).GetField("_scene", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
Check(ReferenceEquals(sceneField.GetValue(null), ZNetScene.instance), "Destruction of an unrelated scene must not clear current tracking");
SceneObjectLifecycle.AfterSceneDestroyed(ZNetScene.instance);
var recoveryField = typeof(SceneObjectLifecycle).GetField("_recoveryScene", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
Check(sceneField.GetValue(null) == null && recoveryField.GetValue(null) == null, "World teardown must release scene references");

Reset();
var (settled, settledView) = Add(600);
uint clean = ZNetSceneRemoveObjectsPatch.CleanPasses;
Sweep(settled, settled); // A duplicated query entry still names one live registration.
Check(ZNetSceneRemoveObjectsPatch.CleanPasses == unchecked(clean + 1), "Complete registration may certify an idle pass");
clean = ZNetSceneRemoveObjectsPatch.CleanPasses;
Sweep(settled, new ZDO { m_uid = new(601) });
Check(ZNetSceneRemoveObjectsPatch.CleanPasses == clean, "A queried ZDO awaiting registration must keep the sweep awake");
settledView.Alive = false;
Sweep(settled);
Check(ZNetSceneRemoveObjectsPatch.CleanPasses == clean, "Repairing a dead view must not certify the same pass");

Console.WriteLine($"PASS: {assertions} scene lifecycle assertions (linked production code with state fixtures; not Unity runtime).");
