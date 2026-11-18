# Heightmap capacity checks

2026-11-10: **20 checks per target passed**, original Valheim 1.0.21 client b26249040 and dedicated server b26266951, x64 Unity Mono with normal cleanup and `NativeHostExit=0`. Build: zero warnings/errors. Logs: `client-results.txt`, `server-results.txt`.

The harness links the production capacity module and patches the untouched original `Heightmap.Initialize`, retaining its private height-list field and original count/clear/fill loop. A fixture replaces only the subsequent native texture/material creation tail with a return. This tests Harmony's original-field injection and list behavior, not Unity terrain/material creation.

Cases cover widths 0/1/32/64, original versus reserved fill, already initialized data, reusable larger capacity, preservation of existing values by reservation alone, invalid/overflowing dimensions, null lists, a preceding prefix that skips the original, Stop and reinstall. The ordinary 32-wide list ends at capacity 1089 rather than the original growth capacity 2048; contents/count are unchanged. This is an allocation-shape observation, not an FPS benchmark.

```powershell
dotnet build tests/HeightmapCapacity/HeightmapCapacity.csproj -c Debug
& ../OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1 `
  -Executable tests/HeightmapCapacity/bin/Debug/net472/HeightmapCapacity.exe `
  -ManagedArguments @('<preserved original client or server Managed directory>')
```

No game assembly is publicized or rewritten. No game execution or Release package is part of these checks.
