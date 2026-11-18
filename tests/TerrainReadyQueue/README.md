# Retired HeightmapBuilder ready queue checks

2026-11-09: the configurable ready-queue expansion and its test executable sources
were removed from Blasted. This directory retains the original verification record;
the commands and results below refer to the former 2026-11-07 implementation and
must not be run against the current plugin. Current removal/configuration coverage
is in [Configuration checks](../Configuration/README.md).

Run from the Blasted project directory:

```powershell
dotnet build BlastedSwimmingTarredBugFix.sln -c Debug -p:DeployToGame=true
dotnet build tests/TerrainReadyQueue/TerrainReadyQueue.Original.csproj -c Debug
& 'C:/Users/blizz/RiderProjects/OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1' -Executable 'C:/Users/blizz/RiderProjects/BlastedSwimmingTarredBugFix/tests/TerrainReadyQueue/bin/Debug/net48/TerrainReadyQueue.Original.exe' -ManagedArguments @('C:/Users/blizz/RiderProjects/BlastedSwimmingTarredBugFix/bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll', '<original Managed directory>', 'C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core')
```

Run each preserved client b26249040/server b26266951 Managed path listed in
[the implementation notes](../../docs/terrain-ready-queue.md) in a fresh process.
The harness loads the final merged production module; it does not link a copy of
its source or publicize the game. Real original workers run with a managed Build
shim, preserving original constructor, request/ready lists, FIFO eviction, locks,
sleep, consume/removal and Dispose/Join behavior. Exact modified-IL rejection and
late-worker/foreign-hook/Stop boundaries are checked too. The setup supplies only
the managed ThreadingHelper queue needed by the existing ServerSync initializer,
without running its queued game-start hooks.

2026-11-07: 540 checks passed for each original client/server input. Both completed
normal x64 Unity Mono runtime cleanup with `NativeHostExit=0`. Build and test project
compiled with zero warnings/errors. This does not execute native terrain generation,
rendering or a live multiplayer world, and does not measure a performance gain.

Tested final merged DLL and copied Steam plugin SHA-256:
`D13CE5DAFF9AA2A1AD35F412F738157E059598831D1DA273DA4E84B4E24528C1`.
The Debug deployment hashes match. No Release ZIP, version bump or publication was
performed for this implementation.

The same final DLL also passed the existing original-client Heightmap checks (31)
and Snow checks (101), both with normal Mono cleanup and exit 0. Snow retains its
documented standalone `UnityEngine.Time.get_frameCount` preparation warning; its
native Unity path is not executed by that harness.
