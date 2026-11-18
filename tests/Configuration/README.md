# Configuration simplification checks

This isolated executable loads the final merged Blasted DLL, the installed BepInEx
configuration implementation, and the preserved original game assemblies without
publicizing them. It calls the plugin's real `BindConfiguration` against temporary
fresh and legacy cfg files. The actual embedded ServerSync permission, UI read-only,
and disconnect reset methods are exercised with explicit local/remote/admin state.

```powershell
dotnet build tests/Configuration/Configuration.Tests.csproj -c Debug
& ../OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1 `
  -Executable tests/Configuration/bin/Debug/net472/Configuration.Tests.exe `
  -ManagedArguments @(
    'C:/Users/blizz/RiderProjects/BlastedSwimmingTarredBugFix/bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll',
    '<preserved original Managed directory>',
    'C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core')
```

Original Managed directories:

- Client: `C:/Users/blizz/.codex/references/valheim/snapshots/client-b26249040-windows-x64-20261029T094619Z-depot-restored/original/valheim_Data/Managed`
- Server: `C:/Users/blizz/.codex/references/valheim/snapshots/dedicated-server-b26266951-windows-x64-20261029T094713Z-depot-restored/original/valheim_server_Data/Managed`

The plugin object is created without Unity lifecycle callbacks. BepInEx paths use
a temporary directory, and the existing ServerSync static initializer receives a
managed ThreadingHelper queue; queued game-start hooks are not run. A minimal Unity
object-layout internal call is supplied for type initialization. No production code
or game metadata is changed, and no selection/permission policy is copied into the
harness.

The checks cover the single `Liquid.Enabled` binding/default, preserving an existing
false value, ignoring removed cfg entries, permanent locking without a hidden
config entry, ordinary-client read-only state, administrator/source-of-truth edit
permission, and restoration of the local value when server settings are reset.
They also inspect the final DLL for removal of the queue module and preservation of
the separate terrain modules and liquid padding constants.

These checks do not perform BepInEx startup, network packet delivery, real server
authentication/admin-list changes, Unity liquid interaction or terrain generation.
Client/server execution and actual gameplay remain separate validation scopes.

2026-11-09 results: the test executable built with zero warnings/errors. Both
original Managed inputs passed **30 checks** and normal x64 Mono runtime cleanup
with `NativeHostExit=0`. See `client-results.txt` and `server-results.txt`.
The final merged DLL used for these runs has SHA-256
`F2190E8060800A5DC1CCCCA086431F2F2870E98F8FC2D9C64DF2B6812DFC0913`.
