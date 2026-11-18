# Heightmap queued-rebuild lookup checks

2026-11-07 config cleanup: automatic installation/Stop/reinstallation replaces the
retired config-only assertion. The managed fixture passes 89 checks, and the final
merged DLL passes 31 checks for each original client/server input. All builds have
zero warnings/errors and all hosts complete normal cleanup with exit 0. See
`config-cleanup-fixture.txt`, `config-cleanup-client.txt` and `config-cleanup-server.txt`.
Tested DLL SHA-256: `89AA81D1A784B4356D65B4C9F5D6D5797FB5C32955A9DB9081E5B8AFFF37BE03`.

This tests the narrow live single-pass `HaveQueuedRebuild(point,radius)` optimization.
It does not add a persistent Heightmap index, replace point/biome results or replace
physics raycasts. The production entry retains the original body as a fallback.

## Managed fixture

```powershell
dotnet build tests/HeightmapRebuild/HeightmapRebuild.Tests.csproj -c Debug
& 'C:/Users/blizz/RiderProjects/OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1' -Executable 'C:/Users/blizz/RiderProjects/BlastedSwimmingTarredBugFix/tests/HeightmapRebuild/bin/Debug/net48/HeightmapRebuild.Tests.exe'
```

2026-11-07: **89 assertions passed**, normal x64 Unity Mono cleanup, NativeHostExit=0.
The test project built with zero warnings/errors. It links the production source and
uses managed Heightmap/Vector3 fixtures; it does not create Unity terrain.

Checks cover empty/current/mutable membership, position/size changes, shared boundaries,
radius/negative coordinates/NaN input parity, distant remove/re-add, list reordering,
original pending-state meaning (only state 2), early return, scratch-reference cleanup,
changed IL/exception-region rejection, actual fixture detours, earlier original-skip
prefixes, automatic installation/Stop/reinstallation, and late related Harmony patch registration/removal.

The HarmonyX 2.9 public `PatchManager.ToPatchInfo` method creates/returns a stable live
PatchInfo record; patch/unpatch updates its public arrays. Installation caches these
records for the five relevant query methods. Tests check their identities before and
after actual patch/unpatch and verify immediate fallback and restoration. Empty records
do not install detours. Hot queries read the live arrays and do not call GetPatchInfo,
deserialize patch state, lock Harmony dictionaries, or scan IL. Private Harmony internals
are not used. Replacing the Harmony DLL in a running process is not supported.

The original readonly private `s_tempHmaps` reference is read once using validated
metadata. The fast path still clears it, so a prior original/fallback query cannot
retain old terrain objects indefinitely. No per-query private reflection is performed.

The allocation counter recorded **0 bytes across 10,000 warmed helper queries**, including
the compatibility gate and scratch Clear. This is a fixture observation, not a claim
that the original method allocated a fresh list: the original list is reused too.

The harness also prints synthetic timings with 0/1/16/64/256 tiles, sparse/all-overlap
radii, and none/first/middle queued tiles. In one run, sparse/no-queued 20,000-query
durations were 2.110→1.667 ms at 16 tiles, 6.123→5.663 ms at 64, and 21.797→21.227 ms
at 256. All-overlap/early-return cases saved more. These timings include the hot gate
but use managed bounds instead of Unity Transform getters and are not game performance
measurements. There is no timing threshold assertion or claimed FPS improvement.

## Original game / final merged DLL

```powershell
dotnet build tests/HeightmapRebuild/Original/HeightmapRebuild.Original.csproj -c Debug
& 'C:/Users/blizz/RiderProjects/OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1' -Executable 'C:/Users/blizz/RiderProjects/BlastedSwimmingTarredBugFix/tests/HeightmapRebuild/Original/bin/Debug/net48/HeightmapRebuild.Original.exe' -ManagedArguments @('<absolute final mod DLL>', '<original Managed directory>', 'C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core')
```

Use each preserved original Valheim 1.0.21 Managed directory:

- Client b26249040: `C:/Users/blizz/.codex/references/valheim/snapshots/client-b26249040-windows-x64-20261029T094619Z-depot-restored/original/valheim_Data/Managed`.
- Server b26266951: `C:/Users/blizz/.codex/references/valheim/snapshots/dedicated-server-b26266951-windows-x64-20261029T094713Z-depot-restored/original/valheim_server_Data/Managed`.

The harness validates original helper/query IL and deliberately changed-contract
rejection, installs the final merged production transpiler into the actual original
method, executes empty queries, and supplies a managed uninitialized Heightmap through
a late foreign range hook to verify the fallback preserves that altered result.
An observation-only prefix on the production helper proves that the patched original
actually entered the compatibility gate. Private scratch access, retained fallback cleanup, prefix skips,
Stop and unpatch are checked. Original game DLLs are not publicized or rewritten.
Nonempty native Transform/terrain behavior is represented by the separate fixture,
not executed in the standalone host.

2026-11-07: **31 checks passed for each original client/server target**, normal x64
Unity Mono cleanup and NativeHostExit=0. Test build: zero warnings/errors. Tested final
merged DLL SHA-256:

`2D9BA5F8EC74778450C6BE116B56658B6004BC206CFBC8497B9377A90D95D9FF`

The original harness supplies module startup state directly and installs the real
production transpiler rather than invoking the whole plugin entry point. The linked
fixture separately executes automatic module Install, Stop and reinstallation. Initially trying to assign
the plugin logger triggered its existing merged ServerSync initializer, which calls
`ThreadingHelper.Instance.StartSyncInvoke`; the standalone host has no live BepInEx
ThreadingHelper instance. That failed host-initialization attempt is not counted as a
passing run. The successful isolated test does not claim full plugin/ServerSync startup,
and neither the product DLL nor original game access restrictions were changed to run it.
