# Runtime optimization checks

This is an isolated managed test executable. It links `RuntimeOptimizations.cs` and reads **unmodified** Valheim 1.0.21 game assemblies. It does not start Valheim, install patches into a running game, or create a release package.

The idle one-shot sound suspension implementation and `IdleOneShotSounds` setting
have been removed. `ZSFX` uses its original update schedule; looping-sound
registration protection remains. Completed material fades retain independent
scene-shutdown cleanup.

2026-11-07 removal validation: Debug builds completed with zero warnings/errors.
The revised harness passed **514 assertions** against original 1.0.21 client
assemblies and the final merged DLL, with normal x64 Mono cleanup and exit 0.
It verifies that the retired type is absent and a completed fade resumes updating
after the independent scene-shutdown hook clears its cached application state.
Output and installed DLL SHA-256 matched:
`9697D9E4AEC4074AE8F12B6031700ADB7B6EBA1AFF1E82525D1B86ACA6C49AC9`.
See `idle-sound-removal-results.txt`. No Unity gameplay was run.
The remaining hashes and assertion totals below describe earlier runs, including
the former preparation-only idle-sound check.

## Inputs

2026-11-07 terrain/server integration regression: the unchanged suite passed **513
assertions for each original 1.0.21 client and dedicated-server input**, using the
final merged DLL SHA-256 `2D9BA5F8EC74778450C6BE116B56658B6004BC206CFBC8497B9377A90D95D9FF`.
Both x64 Unity Mono runs completed normal runtime cleanup and NativeHostExit=0.
This preserves the prior optimization checks; the new modules have separate
ResourceCleanup, HeightmapRebuild and SnowRebuild harnesses. Full plugin startup
and actual Unity gameplay were not run.

- Client snapshot: `C:/Users/blizz/.codex/references/valheim/snapshots/client-b26249040-windows-x64-20261029T094619Z-depot-restored/original/valheim_Data/Managed` (client build 26249040).
- Harmony: the installed BepInEx `0Harmony.dll`, HarmonyX 2.9.0, from `C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core`.
- Standalone host: the shared **x64** embedding runner at `C:/Users/blizz/RiderProjects/OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1`, using the unmodified Unity 6000.0.46f1 Mono runtime by default. The earlier Unity `bin/mono.exe` is x86 and is no longer the default test host.
- Final merged module checked: `../../bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll`, relative to this test directory. The executable derives that path from its build output directory.

`GameManaged` and `BepCore` can be supplied as MSBuild properties to select different original inputs explicitly. These inputs were not publicized.

## Reproduction

From the Blasted project directory, run in PowerShell:

```powershell
dotnet build tests/RuntimeOptimizations/RuntimeOptimizations.Tests.csproj -c Debug -v quiet
& 'C:/Users/blizz/RiderProjects/OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1' -Executable 'tests/RuntimeOptimizations/bin/Debug/net472/RuntimeOptimizations.Tests.exe'
Write-Output "TestExitCode=$LASTEXITCODE"
```

Optional executable arguments select one group: `distance`, `hotbar`, `contacts`, `fades`, `scene`, `merged`, or `followup`. `empty` is a diagnostic control that executes no assertions.

Pass a group through the runner as `-ManagedArguments @('followup')`, for example.

## Resolved host result — 2026-11-06

The unchanged full harness completed **513 assertions and exited normally with code 0** on the x64 host, using the original client assemblies and the same final merged mod DLL. The previous shutdown failure is resolved for this test configuration; no assertion was removed, reordered or bypassed to obtain this result.

The separate mod-free probe reproduced the x86 failure from Harmony/MonoMod initialization without loading either mod or any game DLL. Installed MonoMod's `SetMonoCorlibInternal` uses an outdated native structure offset on this newer x86 runtime, corrupting an adjacent pointer. The matching upstream correction is [MonoMod PR #330](https://github.com/MonoMod/MonoMod/pull/330). The x64 layout does not have that offset mismatch. See the [local diagnosis and control results](../../../OverallPerformance/refer/mono-shutdown-diagnosis.md), including normal cleanup and preservation of nonzero managed exits.

Only the standalone test host was changed. Game assemblies, installed Harmony/MonoMod DLLs and the mod DLL were not patched or publicized for this resolution. The successful x64 run establishes normal termination of this isolated harness, not execution inside a Valheim game process.

## Historical x86 follow-up result — 2026-11-06

The final Debug module and test project compiled with zero warnings/errors. The full harness completed **513 assertions** against the original client inputs and the final merged DLL, then the earlier x86 standalone Mono host exited with `-1073741819` (`0xC0000005`). That run remains a completed managed assertion body, **not a clean process-level or in-game test pass**. It is retained here as the failing baseline for the x64 resolution above.

The added `followup` group completes 75 assertions: original GetSlot/SetSlot IL transforms three keys each without changing other operations, input IL stays unchanged, changed shapes/branches are rejected, bounded/culture-fallback hashes match, and looping-sound reference identity, prior-prefix skip, removal/re-registration and module-stop fallback are preserved. Five additional merged-DLL checks exercise those actual final cooking/audio helpers and both support transpilers. The support behavior/IL checks are recorded separately in [SupportLookup](../SupportLookup/README.md).

The original string-key integer write forwards `false` to the three-argument integer-key `ZDO.Set`; the replacement preserves that value. The source keeps original cheated flags, sender/player IDs and GetSlot defaults. These are IL/data checks, not a running cooking station or audio playback test.

## Historical x86 result — 2026-11-05

The isolated test project compiled with **zero warnings and zero errors**. Its managed test body completed and printed:

```text
PASS: 433 assertions against original Valheim metadata/IL and pure managed paths. Unity gameplay was not run.
TestExitCode=-1073741819
```

**That run was not a clean process-level test pass.** After printing the completed assertion result, the x86 standalone Mono host terminated with access violation `0xC0000005`. The same host behavior occurred for the individual groups, including the read-only scene metadata group, and with Unity 2022.3.50f1 and Unity 6000.0.61f1 standalone Mono hosts. The empty control exited normally. No assertion failure or managed exception preceded the final access violation. The host shutdown failure was not bypassed or converted to success.

The first run completed 417 assertions before the final merged-DLL checks were added; the final run completed 433. Running the executable directly under desktop .NET Framework instead rejects the game's default interface methods. A .NET 8 test variant failed inside HarmonyX 2.9.0 `AccessTools` initialization. Neither alternative is reported as a successful game-runtime test.

## What the historical completed assertions establish

- The actual original IL accepts all intended distance, two hotbar-format, and three collision-contact transformations; changed allocation/arithmetic, missing hotbar sites, unsupported contact indices, and an escaping contact array are rejected.
- Distance maximum comparisons match the original `Mathf.Max(float[])` for finite values, infinities, NaNs, and signed zero. The original instruction objects remain unchanged.
- Hotbar names match original formatting across three cultures and ordinary/out-of-range slots.
- Contact transformations eliminate the contact-array getter without sharing contact buffers. Zero-contact indexing retains `IndexOutOfRangeException`.
- Fade completion uses the actual private `m_finished` field. An elapsed timer alone does not count as completion, and `Reset()` resumes the unfinished state.
- The original scene/view fields and signatures exist, with private access checked for `ZNetScene.m_instances`, `m_tempCurrentObjects`, `ZNetView.m_zdo`, `m_ghost`, `ZNetScene.RemoveObjects`, and the scene/view `OnDestroy` methods. `IsAreaReady(Vector3)` has the expected boolean result.
- The then-current merged DLL's optimization nested types initialized; its actual transpiler methods accepted the original IL and removed the intended allocations. Its fade and former idle-sound preparation routines initialized against original private fields. The idle-sound assertion checked only that `Prepare` left removal disabled before complete installation; it did not execute sleep, wake, watchdog or native playback behavior.
- The final merged DLL's `SceneObjectLifecycle.InitializeAccessors` creates working field references. Those accessors write the original private `ZNetScene.m_instances` and `ZNetView.m_zdo` fields on uninitialized managed fixtures, and reflection observes the written references.

These checks do **not** establish successful Harmony detour installation inside Unity, native collision/audio behavior, game/host/server lifecycle behavior or FPS improvement. Native `AudioSource` playback, Unity destroyed-object behavior, and the full material-rendering lifecycle still require in-game validation. The removed one-second sound watchdog did not guarantee recovery of every direct `AudioSource.Play()` call: a short playback could begin and end between polls. It is no longer part of Blasted.
