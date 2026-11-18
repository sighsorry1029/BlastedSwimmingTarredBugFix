# Building snow material checks

2026-11-10: linked production source and the final merged Blasted DLL pass **74 checks per original role**, client b26249040 and dedicated b26266951. Both x64 Unity Mono processes exit normally with `NativeHostExit=0`. Final-DLL outputs: [client](client-results.txt), [server](server-results.txt).

The original property writer, dirty callbacks, queue and MaterialMan Update loop execute. Engine object creation, renderer registration/refresh and the native renderer endpoint use explicit fixtures. These checks do not validate actual Unity rendering or FPS. See [implementation, contracts and fixture boundaries](../../docs/piece-snow-material.md).

From the Blasted project directory:

```powershell
dotnet build tests/PieceSnowMaterial/PieceSnowMaterial.Tests.csproj -c Debug
& ../OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1 `
  -Executable tests/PieceSnowMaterial/bin/Debug/net48/PieceSnowMaterial.Tests.exe `
  -ManagedArguments @(
    'C:/Users/blizz/RiderProjects/BlastedSwimmingTarredBugFix/bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll',
    '<original client or dedicated-server Managed directory>',
    'C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core')
```

Use `linked` as the first argument to test linked production source. `dump` prints relevant normalized original method fingerprints. The original game DLLs remain unmodified and are resolved from the selected Managed directory.
