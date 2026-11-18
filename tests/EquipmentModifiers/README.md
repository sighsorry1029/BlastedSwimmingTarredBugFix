# Equipment modifier checks

2026-11-10: original Valheim 1.0.21 client b26249040 and dedicated server b26266951
each pass **196 assertions** with the final merged Blasted DLL. Both x64 Unity Mono
processes completed normal cleanup and returned 0. Test builds: zero warnings/errors.
[Recorded output](results-20261110.txt).

Final tested module SHA-256:
`DF3107637B35A5F76D40BFC24B0438A4F925F4B36374FD399340D7EE7ECCE6BC`.

## Coverage

- Actual original private declarations and eight-site IL transformation; all other
  instructions remain unchanged and the input instruction list is not modified.
- Changed unbox type, changed slot order, incomplete read sites and branch into a
  changed stack boundary are rejected. An unrelated leading no-op is accepted.
- Actual `Player.UpdateModifiers` Harmony installation and execution in original
  managed game assemblies. Null slots, finite/NaN/infinity/signed-zero inputs,
  replaced/reordered/in-place-mutated FieldInfo arrays, null field arrays/entries,
  short arrays and null SharedData preserve result bits, exception types and partial
  writes compared with the original reflection path.
- Foreign prefixes/postfixes remain active. An incompatible earlier transpiler
  rejects installation and rolls back only this module's hook.
- Custom FieldInfo.GetValue, static/unrelated fields and invalid targets retain
  reflection fallback. Live values are not cached; Stop/reinstall is checked.
- Warmed typed accessor allocation comparison: 10,000 reads, reflection 240,000 B,
  optimized 0 B on this standalone runtime.

The test uses original game assemblies, not publicized or access-modified copies.
Engine object-offset and Animator hash services are substituted because this is
not a Unity player process. A minimal BepInEx ThreadingHelper allows the existing
merged ServerSync static initializer to schedule work; it does not run a server.
No game startup, gameplay, frame-time benchmark or general compatibility claim is
made by these checks.

## Reproduce

Run from the Blasted project directory. `linked` selects the production file linked
into the test executable; replace it with the full final mod DLL path to test that
merged binary.

```powershell
$clientManaged = 'C:/Users/blizz/.codex/references/valheim/snapshots/client-b26249040-windows-x64-20261029T094619Z-depot-restored/original/valheim_Data/Managed'
$serverManaged = 'C:/Users/blizz/.codex/references/valheim/snapshots/dedicated-server-b26266951-windows-x64-20261029T094713Z-depot-restored/original/valheim_server_Data/Managed'
$bepCore = 'C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core'
$monoRunner = 'C:/Users/blizz/RiderProjects/OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1'
$module = 'C:/Users/blizz/RiderProjects/BlastedSwimmingTarredBugFix/bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll'
dotnet build tests/EquipmentModifiers/EquipmentModifiers.Tests.csproj -c Debug -v quiet
& $monoRunner -Executable 'tests/EquipmentModifiers/bin/Debug/net48/EquipmentModifiers.Tests.exe' -ManagedArguments @($module, $clientManaged, $bepCore)
dotnet build tests/EquipmentModifiers/EquipmentModifiers.Tests.csproj -c Debug -v quiet "-p:GameManaged=$serverManaged" -o tests/EquipmentModifiers/bin/Server
& $monoRunner -Executable 'tests/EquipmentModifiers/bin/Server/EquipmentModifiers.Tests.exe' -ManagedArguments @($module, $serverManaged, $bepCore)
```
