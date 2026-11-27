# Bug repellent fixture

This net48 executable links `BugRepellentSync.cs` for compile/linked checks and
can select the final merged mod DLL by reflection. It does not build the main
project, deploy a DLL, or create a Release ZIP.

```powershell
dotnet build tests/BugRepellent/BugRepellent.csproj -c Debug
& ../OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1 `
  -Executable tests/BugRepellent/bin/Debug/net48/BugRepellent.exe `
  -ManagedArguments @(
    'C:/Users/blizz/RiderProjects/BlastedSwimmingTarredBugFix/bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll',
    '<preserved original Managed directory>',
    'C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core')
```

Use `linked` as the first argument to exercise the source linked into the
fixture. Original Managed directories:

- Client: `C:/Users/blizz/.codex/references/valheim/snapshots/client-b26249040-windows-x64-20261029T094619Z-depot-restored/original/valheim_Data/Managed`
- Server: `C:/Users/blizz/.codex/references/valheim/snapshots/dedicated-server-b26266951-windows-x64-20261029T094713Z-depot-restored/original/valheim_server_Data/Managed`

The original DLLs and access restrictions remain unchanged. Original effect
list mutations, TTL expiry, ZDO strings/revisions and AI predicate control flow
run, while native Unity name/component/start-stop effect operations are
substituted. The player/scene destruction callbacks are invoked directly.
The host supplies object offset and animation hash initialization. For newer
game assemblies it also supplies the identity rotation used by the ZDO
initializer. The fixture fails if the game requests any other rotation.
The production runtime does not receive these substitutes or any compatibility
exception. Missing-call warnings from JITted but bypassed engine bodies do not
constitute game execution; `PASS` and normal host cleanup exit 0 identify the
managed result.

Recorded 2026-11-07: 76 linked checks; 76 final merged checks per original
client/server target, including install/removal. Warmed 0/1/3-target updates
each measured 0 bytes per update and no additional network revisions. Final
DLL SHA-256 `0831950DE7FDD022A25D565569DB1F2863DBB1C413E66ECFE0D79764FEF303CB`.
Raw final outputs are under `results`. Full behavior and validation limits are
in [the implementation note](../../docs/bug-repellent-sync.md).
