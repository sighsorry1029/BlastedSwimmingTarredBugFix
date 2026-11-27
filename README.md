# BlastedSwimmingTarredBugFix

![](https://i.ibb.co/V0SWV6Cv/blasted.gif) <br>
Fixes stuck swimming and tarred states, with additional fixes and optimizations for vanilla Valheim. <br>

## Features

- **Water and tar:** Fixes stuck swimming or tarred states, including after teleports and missed trigger exits.
- **Object cleanup:** Handles invalid scene objects, incomplete creature cleanup and stale references in effect areas.
- **Terrain:** Keeps the most-modified terrain compiler in each zone when duplicates agree on snow state. Conflicting records stay in place. Skips unchanged snow rebuilds.
- **Runtime optimizations:** Reduces repeated allocations and lookups in equipment modifiers, collision handling, hotbars, cooking, building support and terrain initialization.
- **Effects and audio:** Skips completed fades and redundant building snow material updates, and prevents duplicate looping-sound registration.
- **Building mesh merging:** Combine compatible renderers on nearby buildings and ruins. An optional benchmark compares frame times in your own base.
- **Crafting:** Prevents duplicate sound and vibration effects from Craft / Upgrade tab clicks.
- **Bug repellent:** Lets remote creature AI recognize each player's active repellent.
- **Player list:** Adds Korean font support for names in the F2 panel.
- **UI cleanup:** Releases graphics settings handlers when a window is destroyed and guards sign and unlock-message updates during teardown or respawn.

### Building mesh merging

In the client’s `BepInEx/config/sighsorry.blastedswimmingtarredbugfix.cfg`, both checkboxes under `[Client rendering]` default to `false`.

- **Building render mode** enables mesh merging and allows nearby wood and stone pieces to vary slightly in color. Clear the checkbox to restore the original rendering.
- **Building render benchmark** runs one Off → On → Off comparison. Aim at the completed base, enable the checkbox, close the settings and keep the camera still with the game focused. If enabled before joining a world, the comparison starts when the local player is ready. Clear the checkbox to cancel. When the run ends, the benchmark resets to `false` and your current **Building render mode** takes effect, including any change you made during the run.

MeshMerge considers static `WearNTear` instances registered in the loaded world, including ruins and pieces placed through HarnessPrefabs. The same visual checks apply to every creator ID. Compatible renderers are grouped within 16 × 8 × 16 m cells. The game keeps control of colliders, support, destruction and drops.

MeshMerge follows the active intact, worn or broken model. Compatible pieces can keep drawing their bodies together in rain and snow. Rain particles and snow caps keep their original renderers. The arched Grausten roof can merge near the camera in all three health states. Mixed and damaged LODs use the original per-piece distance transitions outside the near range. Lighting and reflections can differ near probe boundaries.

When the game applies snow levels and UV offsets, pieces with matching values can share a mesh. Changing values, hammer highlights, unknown overrides and per-material overrides return affected geometry to its original renderers. The client can pick stable values up again during a later rebuild. A scan with merging off can therefore report an existing property block as an exclusion.

Compatible opaque materials can share a mesh even when their grain or shading depends on each piece's position. For example, rotated wooden floors can look different up close. These LOD models use their original renderers near the first distance transition and beyond.

The original iron ingot stack (`bar_iron_stack`) supports opaque Standard rendering. The stone fence (`stone_fence`) supports its original rock material at close range. Moving structures, preview ghosts and cross-fading LODs keep native rendering. Known competing building renderers take precedence when installed.

On supported game builds, pieces that choose destruction fragments from visible geometry can also merge. The client tracks which original meshes Unity would see, including individual beams and ruin floors. Valheim uses that visibility when it creates debris. Item drops and network ownership follow the game's normal destruction path.

The 4 m core wood pole (`wood_pole_log_4`) draws two body meshes at the same detail level. MeshMerge batches each mesh separately while the intact pole uses its original `logwall` material. Visible snow, damage or hammer highlighting restores the original renderers. The grain shading can vary slightly across merged poles.

The benchmark first surveys loaded structures with merging off. It lists eligible near-stage renderers and exclusions by prefab in `BepInEx/LogOutput.log` under `blasted_batchbench survey`. A cell needs at least eight compatible near-stage renderer slots in the same group. Dense groups split into smaller meshes to stay within 65,535 source vertices per chunk, counting each submesh across all stages. A chunk is used only when it reduces the number of near-stage draws. The survey counts candidates before these limits.

The center of the HUD announces when timing starts, finishes or is cancelled. Each phase measures 900 settled frames. At a steady 100 FPS that is 9 seconds per phase, plus time for the survey, warmup and mesh rebuilding. Search the same log for the three `blasted_batchbench summary` lines to compare average, p95 and p99 frame times, the source slots drawn by merged groups and, when Unity supplies the counter, average and median scene draw calls. In the On phase, `coverage=merged` confirms that merged geometry drew at that viewpoint. For `coverage=no-audited-sources`, check the survey for exclusions. `coverage=native-at-sampled-view` means the original renderers drew at that viewpoint.

## Compatibility

Building mesh merging works with ESP 1.41's structure tooltips. You can keep your ESP tooltip settings and use the hammer to inspect individual pieces.

MagicPlugin fixes are maintained in InteropFixes.

## Credits

- [MyPitsDontLeak](https://github.com/AzumattDev/MyPitsDontLeak) by AzumattDev (MIT-0)
- [Scenic](https://github.com/redseiko/ComfyMods/tree/main/Scenic) by ComfyMods (GPL-3.0)

[Source code](https://github.com/sighsorry1029/BlastedSwimmingTarredBugFix)
