# Original-DLL lifetime checks

This net48 harness links the production `RuntimeObjectGuards.cs` and can instead load the final merged mod DLL. It resolves the preserved original client/server game assemblies without changing their access restrictions. It uses the x64 Unity Mono host with its normal runtime cleanup.

2026-11-10: **36 assertions passed in each of four runs** (client/server × linked/final merged), all exit 0. Final merged SHA-256: `DF3107637B35A5F76D40BFC24B0438A4F925F4B36374FD399340D7EE7ECCE6BC`.

Coverage: all four actual Harmony targets install; private field injection and delegate access; destroyed wrapper versus live object; stable list order and unchanged collider count; exact target/method event unsubscription; valid/invalid/absent sign view; missing-player summary defer and recovery; preservation of earlier UI body and count reset; malformed/foreign summary contract rejection; affected-feature rollback; foreign hooks preserved; Stop/reinstall.

```powershell
dotnet build tests/RuntimeObjectGuards/RuntimeObjectGuards.csproj -c Debug
$clientManaged = 'C:/Users/blizz/.codex/references/valheim/snapshots/client-b26249040-windows-x64-20261029T094619Z-depot-restored/original/valheim_Data/Managed'
$bepCore = 'C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core'
$finalDll = 'C:/Users/blizz/RiderProjects/BlastedSwimmingTarredBugFix/bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll'
& C:/Users/blizz/RiderProjects/OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1 -Executable tests/RuntimeObjectGuards/bin/Debug/net48/RuntimeObjectGuards.exe -ManagedArguments @($clientManaged, $bepCore, $finalDll)
```

Omit `$finalDll` for linked-source execution. For the server run use `C:/Users/blizz/.codex/references/valheim/snapshots/dedicated-server-b26266951-windows-x64-20261029T094713Z-depot-restored/original/valheim_server_Data/Managed` as the first argument. The assembly resolver uses the supplied role-specific originals.

Logs are `client-linked-results.txt`, `server-linked-results.txt`, `client-merged-results.txt`, and `server-merged-results.txt`.

No Unity player is loaded. The harness supplies object-offset and animator-hash initialization services and synthetic Unity object handles. The original summary body is invoked with native UI branches unexercised, and the player message sink is intercepted to assert its count/text. The `Object.Destroy_Injected` lookup warning during Harmony compilation is expected in this engine-less harness; it is not executed or suppressed as a successful operation. Real window destruction, rendering, trigger exits, disconnect and respawn remain game validation tasks.
