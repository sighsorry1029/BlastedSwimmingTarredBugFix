# Scoped TTL instance lookup

`TtlInstanceLookup` shares repeated occupancy checks within one synchronous original `ZoneSystem.UpdateTTL(float)` call. It now installs automatically when its contract checks pass; there is no configuration option. An old `[Runtime optimizations] TtlInstanceLookup` entry left in a cfg file is no longer bound or read and does not control the module. It does not change TTL values, expiry order, the first-empty-zone removal, `RemoveObjects`, or scene-removal scheduling.

The first three occupancy queries execute the original `HaveInstanceInSector` unchanged. Starting with the fourth query, the module lazily enumerates the same private `m_instances` dictionary. It stops as soon as the requested sector is occupied and remembers one witness for each encountered sector. Later queries can revalidate an encountered witness, or continue the same enumeration. An empty result is returned only after the entire registry has been checked. A normal empty result ends the original TTL loop immediately, so this is chiefly a repeated *occupied* sector optimization; it does not defer an unload.

The predicate remains a live, non-distant view at its **current transform position**. A view's ZDO position is not substituted. The original does not require `view.GetZDO() == dictionary key`, so the optimization does not add that filter. No object is deleted or repaired when an inconsistency is discovered. The first three queries do not initialize a registry scan or build an index. Scope finalization clears witness references, including exceptional exits. Dictionary capacity may remain allocated, capped at 2,048 distinct sectors; it contains no persistent object/sector registrations between calls.

## Contract and fallback

Installation checks normalized IL for the original TTL/query and relevant managed read helpers, plus field signatures and original access levels. It ignores assembly identity, MVID, tokens and branch byte offsets. Known client and dedicated-server 1.0.21 originals are covered. This is a conservative structural contract, not proof that arbitrary different code is equivalent. Native Unity getters remain original calls; their Harmony state is monitored. Private instance-registry/version access uses cached explicit Harmony field accessors; no publicized game DLL is used.

Related existing Harmony hooks prevent this optimization from installing. Later hooks on the TTL/query/read dependencies invalidate sharing at the next shared query. Its own dedicated Harmony owner is the only owner removed on rollback/teardown. Unknown code or a changed dictionary, scene, cached witness identity/UID, liveness, distant flag or sector causes the current query to run the original method. Scope reentrancy and nested queries also fall back. Exceptions from the view reader are preserved; only dictionary-enumerator invalidation is caught. Registry mutation and fallback never synthesize an empty answer.

The finite scan depends on the checked **callback-free synchronous original loop**, on the installation thread, between occupancy queries. Unity frame movement cannot interleave with that loop. Witnesses are rechecked, but this is not a universal movement tracker: direct unsynchronized field/transform writes from another thread or untracked native detours are not supported. Structural and Harmony checks do not detect arbitrary external native instrumentation or runtime DLL replacement. There is no persistent static/moving object index.

## Validation and cost

See [the fixture](../tests/TtlInstanceLookup/README.md). The final merged DLL is loaded against preserved original client and server assemblies in the x64 Mono host. Validation separates:

- Actual original metadata/private access, contract, Harmony install/rewrite, and original TTL body with empty/unexpired/first-negative cases. The fixture supplies the Unity object offset initializer and suppresses native destruction because no Unity player exists in that host.
- Positive occupancy, movement/death/reentrancy/registry mutation and timing through a reflected managed reader adapter. The production runtime reader is not modified or allowlisted. The same reader and cached registry accessor are used for the baseline and shared scans.

The first implementation began sharing on query two. Managed measurements showed that two queries cannot amortize building the index, especially when the second query is empty. Admission was narrowed to the fourth query. Queries zero through three keep original scanning behavior, plus small scope/call overhead. Four or more queries can still cost more if the first indexed query is the final query. The intended benefit is avoiding repeated scans through many occupied sectors; it is not a claim of improvement in every scene or of measured game FPS/server frame time.

Actual Unity gameplay, native transform/destruction behavior, dense-base server frame time and multi-mod sessions were not run in this isolated test. These remain distinct from build/managed validation.

### 2026-11-07 recorded run

Final merged mod SHA-256: `37B37E850CFC3CE8675DA3F69D6FCD12201DFCF57E99ED020E76FA26B8604C01`.
Both original client and dedicated-server runs passed **185 assertions** and exited after normal Mono runtime cleanup with code 0. Test-project Debug compilation had zero warnings/errors. Full logs are in [client](../tests/TtlInstanceLookup/results/client-20261107.txt) and [server](../tests/TtlInstanceLookup/results/server-20261107.txt).

Representative client managed-fixture medians, microseconds per scoped query sequence:

| Registry/query shape | Queries | Original / shared reads | Original / shared µs |
| --- | ---: | ---: | ---: |
| 64 instances, no queries | 0 | 0 / 0 | 0.001 / 0.013 |
| 64 instances, early occupied | 1 | 32 / 32 | 0.634 / 0.653 |
| 64 instances, early occupied | 3 | 93 / 93 | 1.846 / 1.885 |
| 64 instances, early occupied | 4 | 122 / 122 | 2.374 / 3.836 |
| 64 instances, early occupied | 16 | 392 / 134 | 7.731 / 6.646 |
| 2,048 instances, late occupied | 3 | 6,141 / 6,141 | 134.014 / 132.855 |
| 2,048 instances, late occupied | 4 | 8,186 / 8,186 | 191.880 / 239.790 |
| 2,048 instances, late occupied | 16 | 32,648 / 8,198 | 686.201 / 219.520 |
| 2,048 instances, final empty | 4 | 2,141 / 2,141 | 66.036 / 102.264 |

The server's 16 late-occupied query sequence was 756.519 / 228.261 µs with the same 32,648 / 8,198 reads. Timings are process-local microbenchmarks with observable scheduler noise; equal-read small-query rows are not evidence of faster original-predicate execution. Read counts are the deterministic result. A fourth and final query pays the index cost without amortization; the admission policy intentionally favors many occupied-zone queries while preserving the first three original scans.
