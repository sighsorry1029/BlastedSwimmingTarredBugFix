# Terrain compiler cleanup checks

This isolated net472 executable loads the **final merged Blasted DLL** against
the original Valheim 1.0.30 and 1.0.21 client and dedicated-server assemblies.
Run the following from the project root with the merged Debug plugin. Each
role starts in a fresh x64 Unity Mono process.

```powershell
dotnet build tests/TerrainCompilerCleanup/TerrainCompilerCleanup.Tests.csproj -c Debug
if ($LASTEXITCODE -ne 0) { throw "Terrain cleanup test build failed" }
$snapshots = Join-Path $env:USERPROFILE '.codex/references/valheim/snapshots'
$managedPaths = @(
  'client-b26870846-windows-x64-20261125T102540Z/original/valheim_Data/Managed'
  'dedicated-server-b26870897-windows-x64-20261125T102540Z-depot-restored/original/valheim_server_Data/Managed'
  'client-b26249040-windows-x64-20261029T094619Z-depot-restored/original/valheim_Data/Managed'
  'dedicated-server-b26266951-windows-x64-20261029T094713Z-depot-restored/original/valheim_server_Data/Managed'
)
$plugin = (Resolve-Path 'bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll').Path
$core = 'C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core'
$terrainProbePreviousPath = $env:PATH
try {
  # Native gzip helper must match the x64 Unity Mono used by the common host.
  $env:PATH = 'C:/Program Files/Unity 6000.0.46f1/Editor/Data/MonoBleedingEdge/EmbedRuntime;' + $env:PATH
  foreach ($path in $managedPaths) {
    $managed = (Resolve-Path (Join-Path $snapshots $path)).Path
    & ../OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1 `
      -Executable tests/TerrainCompilerCleanup/bin/Debug/net472/TerrainCompilerCleanup.Tests.exe `
      -ManagedArguments @($plugin, $managed, $core)
    if ($LASTEXITCODE -ne 0) { throw "Terrain cleanup checks failed for $managed" }
  }
} finally { $env:PATH = $terrainProbePreviousPath }
```

The harness installs the module's actual Harmony hooks, uses its cached private
access paths, and loads managed compressed terrain payloads through the original
`TerrainComp.Load`. Original owner `TerrainComp.Save` serialization and revision
updates also run, confirming that a healthy load receipt survives legitimate
local changes without adding a production Save hook. Scenarios cover independent winners in several zones,
deterministic ties, fresh/failed/stale load state, changed registrations and
revisions, ownership boundaries, callback changes to ownership and candidate
registries between deletions, exceptions, pending rebuild modes, and
module/scene teardown.

The 1.0.30 cases use real owner saves and loads for terrain format v2. They
cover conflicting snow state with equal and unequal operation counts,
agreement in live memory when saved records differ, and changes during
ownership claims and destruction callbacks. A second zone with matching snow
remains eligible for cleanup during the same call. The suite also checks the
Deep North boundary, ordinary Meadows paint and legacy terrain records whose
smaller paint masks expand when loaded.

The fixture supplies the identity quaternion conversion used by 1.0.30 ZDO
initialization and fails if the runtime requests any other rotation. Engine
transforms, component-to-object links, the clock, persistent-data
directory lookup, logging, ownership
claim effects, native regeneration and scene destruction are substituted. The
scene-destruction substitute records/removes managed registrations and preserves
remote-owned ZDOs; this is not a Steam/PlayFab ownership or destruction test.
It defers the original `TerrainComp.OnDestroy` until the cleanup call returns,
while separate callbacks exercise unexpected synchronous registry mutations.
`Heightmap.Poke` and its private request-mode selection remain original code, with
only any eventual native regeneration replaced by a counter. The module's policy
is not duplicated in test-side selection code.

The original game DLLs retain their access restrictions; no publicized inputs are
used. The common x64 Unity Mono host must finish normal runtime cleanup with exit
0 for a successful isolated run. Actual world loading, terrain visuals/colliders,
network races and persistence across server saves still require game validation.

On 2026-11-26 the original 1.0.30 client and dedicated-server inputs each
passed 235 checks. The 1.0.21 inputs each passed 140. All four Mono processes
completed cleanup with `NativeHostExit=0`.

2026-11-09 isolated results: test build passed with zero warnings/errors; both
client and dedicated-server original assemblies passed 140 checks and normal
Mono runtime cleanup with `NativeHostExit=0`. Logs are `client-results.txt` and
`server-results.txt`. They retain Unity internal-call diagnostics from resolving
the engine-bound bodies whose execution is substituted; this is not an actual
Unity player run or an assertion that those native operations work in this host.
