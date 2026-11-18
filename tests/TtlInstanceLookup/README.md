# TTL lookup fixture

2026-11-07 config cleanup: automatic installation/Stop/reinstallation replaces the
retired config assertions. The final merged DLL passes 185 checks for each original
client/server input, with normal x64 Mono cleanup and exit 0. Build: zero warnings/errors.
See `config-cleanup-client.txt` and `config-cleanup-server.txt`.
Tested DLL SHA-256: `89AA81D1A784B4356D65B4C9F5D6D5797FB5C32955A9DB9081E5B8AFFF37BE03`.

This project builds only a net48 test executable; it neither builds nor deploys the production project. The two linked production sources support compile checks, but all behavior checks load the supplied **final merged mod DLL** by reflection.

```powershell
dotnet build tests/TtlInstanceLookup/TtlInstanceLookup.csproj -c Debug
& ../OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1 `
  -Executable tests/TtlInstanceLookup/bin/Debug/net48/TtlInstanceLookup.exe `
  -ManagedArguments @(
    'C:/Users/blizz/RiderProjects/BlastedSwimmingTarredBugFix/bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll',
    '<preserved original Managed directory>',
    'C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core')
```

Original managed directories:

- Client build 26249040: `C:/Users/blizz/.codex/references/valheim/snapshots/client-b26249040-windows-x64-20261029T094619Z-depot-restored/original/valheim_Data/Managed`
- Dedicated-server build 26266951: `C:/Users/blizz/.codex/references/valheim/snapshots/dedicated-server-b26266951-windows-x64-20261029T094713Z-depot-restored/original/valheim_server_Data/Managed`

The fixture checks relevant IL edits rejected, irrelevant NOP accepted, callsite-only rewrite with preserved labels/regions, automatic installation/Stop/reinstallation, original TTL increment/order/first-empty-break, existing/late foreign hook fallback, scene/registry replacement and mutation, witness UID/movement/distant/dead state, nested scope/query, reader exception propagation, bounded capacity and cleared scope references. There is no GetZDO/key-match filter: fixture views deliberately lack associated ZDOs.

No Unity player is present. A test-only `mono_add_internal_call` supplies the Unity object's static native offset initializer and a temporary Harmony prefix suppresses native destruction. Empty occupancy uses the original query body. Live positive scans use an injected managed reader, not native transforms, and have a matching reference predicate. These substitutions do not change original game DLL files or their access levels and are not production compatibility exemptions. Native missing-call warnings from JITted but bypassed engine paths may appear; `PASS` and the host's **normal runtime cleanup exit=0** are the managed test result.

Timing compares the same managed reader and typed registry field accessor on both sides, using 5 medians of 300 iterations and warmed reusable capacity. Query counts include 0/1/2/3/4/16; 64/2,048 instance shapes cover early positives, late positives and a final negative. It measures scan/index/guard cost, not Unity native getter cost or game performance. Raw runs and their final merged DLL hash are recorded under `results`.

Recorded 2026-11-07: final merged DLL SHA-256 `37B37E850CFC3CE8675DA3F69D6FCD12201DFCF57E99ED020E76FA26B8604C01`; client and server each PASS 185 assertions and normal cleanup exit 0. See [the implementation note](../../docs/ttl-instance-lookup.md) for selected medians and limits. No live game/server session was run.
