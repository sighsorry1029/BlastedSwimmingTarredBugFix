# Retired completed terrain ready queue expansion

**Removed 2026-11-09:** `TerrainReadyQueueCapacity` and the queue-expansion
implementation have been removed from Blasted. The original `HeightmapBuilder`
worker and its 16-result completed queue remain in use. There is no fixed 32-result
replacement or hidden configuration entry; old cfg values are ignored. Other
terrain fixes, including per-zone compiler duplicate cleanup and unchanged-snow
rebuild checks, remain independent and active. See the
[current configuration notes](configuration-simplification.md).

The remainder records the removed implementation and its earlier validation.
Those checks do not describe a module present in the current DLL.

Implemented 2026-11-07 as a narrow adoption of the retention idea reviewed from
ValheimEnhancedEdition. No external mod binary/code is embedded or required.

## Historical behavior

`[Runtime optimizations] TerrainReadyQueueCapacity = 32` is local and sampled at
startup. Its supported range is 16–128; 16 keeps the original method without an
installed detour. No ServerSync or network protocol changes are involved.

The original `HeightmapBuilder` builds requests on its worker, moves each finished
result to `m_ready`, and removes the oldest entries while `Count > 16`. A matching
request consumes and removes a ready result. This module changes only that capacity
to a guarded helper result. The lists, FIFO policy, lock scope, request matching,
consumption, generation, worker sleep, synchronous request loop, shutdown and
world-generator identity remain in original code. Consumed results are not cached.

The possible benefit is avoiding a repeated build when a result would have been
evicted before its requester collected it. There is no benefit if the original queue
never overflows. Retention trades memory for that opportunity; 32 is a conservative
starting bound, not a measured optimum. Each completed build retains its height list,
color mask, biome sectors and generator reference. Height/mask payload alone is
approximately `20 * (width + 1)^2` bytes. Sixteen extra width-64 builds retain about
1.3 MiB of payload; sixteen width-256 builds about 20.2 MiB, plus object overhead.
This is an entry bound, not a byte budget. Use 16 when memory or workload measurements
favor vanilla behavior. No FPS, latency or memory improvement is claimed from the
isolated tests.

## Historical contract and lifetime

An independent `.TerrainReadyQueue` Harmony owner installs before other optional
runtime modules. Installation rejects an existing or disposed singleton and checks
again after applying the transpiler, covering a worker started during installation.
It does not stop/restart a game worker. The worker sees no enabled state until both
checks succeed. A runtime DLL replacement or plugin hot reload with an existing
worker cannot enable the optimization; restart the process.

The transpiler validates the actual original metadata and the affected lock/eviction
IL region: the pending removal, ready append, oldest `RemoveAt(0)`, `Count > 16`
back-edge, locals, lock enter/exit, finally boundaries and following sleep. There must
be exactly one original capacity and no extra ready-queue writes or external branch
into the protected region. It validates before cloning/mutating instructions, then
replaces that one constant with one helper call, preserving labels and exception
regions. Full DLL hash, MVID, metadata tokens and branch offsets are not runtime
allowlists. Unknown relevant contracts refuse this module only.

Existing Harmony hooks on `BuildThread`, `RequestTerrain` or `IsTerrainReady` prevent
installation. The helper observes cached live HarmonyX 2.9 `PatchInfo` arrays using
volatile reads, and yields capacity 16 while a foreign hook appears on those paths
or this module's own transpiler disappears. Removal of the foreign hook restores the
configured bound if this module remains installed. This is conservative yielding,
not comprehensive support for arbitrary foreign terrain rewrites. Native detours or
replacement of the Harmony assembly at runtime are outside this check.

The configured value and patch records are published in an immutable state through
`Volatile`. Worker calls do not read BepInEx config, reflect metadata, log, allocate,
scan IL, acquire Harmony dictionary locks or call Unity APIs. `Stop` clears that
state **before** removing only this module's hooks. An already executing generated
worker body therefore returns 16 on subsequent helper calls even after unpatching.
Returning to 16 trims at the next original completed-build eviction boundary; Stop
does not mutate the queue or destroy results synchronously.

## Historical validation

Original Valheim 1.0.21 inputs, preserved without publicizing:

- Client b26249040: `C:/Users/blizz/.codex/references/valheim/snapshots/client-b26249040-windows-x64-20261029T094619Z-depot-restored/original/valheim_Data/Managed`.
- Dedicated server b26266951: `C:/Users/blizz/.codex/references/valheim/snapshots/dedicated-server-b26266951-windows-x64-20261029T094713Z-depot-restored/original/valheim_server_Data/Managed`.

The final merged DLL is loaded and its actual Install/transpiler/helper/Stop methods
run against each original assembly in separate x64 Unity Mono processes. The harness
uses the original private constructor, real worker thread, original queue/locks,
request matching, consumption and Dispose/Join. Only native logging and actual terrain
generation are replaced by managed fixture hooks. BepInEx's managed dispatch queue is
supplied for the existing merged ServerSync initializer; queued game-start hooks are
not run. This is not a complete BepInEx/game/ServerSync startup test.

Checks cover defaults/16/128, exact FIFO contents, consume then rebuild, startup-only
config, changed operands/branches/exception region/duplicate limit rejection without
partial mutation, preexisting/late hooks, refusal after worker creation/disposal,
a worker starting during transpilation, Stop with an already-running patched body,
and preservation of other owners during cleanup. See the test README for commands
and recorded results. Native terrain generation, world streaming, actual client or
server sessions, and workload performance remain unmeasured.
