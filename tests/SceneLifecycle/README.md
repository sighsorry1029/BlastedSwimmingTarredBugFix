# Scene lifecycle checks

This net48 executable links the production `SceneObjectLifecycle.cs` and
`SceneObjectCleanup.cs` with managed game-state fixtures. It does not execute
Unity native destruction or a running Valheim world.

2026-11-07: after removal of `SceneRemovalsPerFrame` and the frame quota,
**34 assertions passed** with normal x64 Unity Mono cleanup and exit 0.
The tests cover 600 candidates in one pass, another 600 in the same frame,
dedicated/client-loading paths, UID/view replacement and pooled identity,
persistent and temporary ownership, enqueue/destruction failures and retry,
area-readiness recovery, earlier prefix ownership and world teardown.

```powershell
dotnet build tests/SceneLifecycle/SceneLifecycle.csproj -c Debug
& C:/Users/blizz/RiderProjects/OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1 -Executable tests/SceneLifecycle/bin/Debug/net48/SceneLifecycle.exe
```

The accompanying production Debug build deployed successfully. Output and installed
DLL SHA-256: `2D634DCD2CEDB220FE9DF417EC9DFE3ABCEAE4B28A7B63A2BD80901F7DFB5665`.
The existing original-client runtime/merged-DLL suite also passed 513 assertions.
No live gameplay or performance claim follows from these fixtures.
