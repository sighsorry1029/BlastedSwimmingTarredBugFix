# Water input reuse: rejected performance experiment

This candidate is deliberately excluded from the production plugin. It does not install itself, deploy to the game, or create a release package. See `../../docs/water-wave-inputs.md` for the selection decision and measured limits.

From the Blasted project directory:

```powershell
dotnet build tests/WaterInputs/Experimental/WaterInputs.Experimental.csproj -c Debug
dotnet build tests/WaterInputs/WaterInputs.csproj -c Debug
& tests/WaterInputs/Run-OriginalMono.ps1 -Target client
& tests/WaterInputs/Run-OriginalMono.ps1 -Target server
```

The script uses the established x64 Mono runner, preserved **original, non-publicized** Valheim 1.0.21 client build 26249040 / server build 26266951 DLLs, and installed BepInEx core HarmonyX. Both projects use original client DLLs as compile references; the actual selected original managed directory is loaded at runtime. No game reference is copied into the test output.

Expected: 1,157 checks per target, 0 managed bytes over the warmed 100,000-call candidate path, normal Mono cleanup exit 0. Advisory timings are comparisons, not pass thresholds or claimed game speedups. `client-results.txt` and `server-results.txt` contain one full recorded run.

The engine-less fixture substitutes only `Shader.PropertyToID` for WaterVolume static initialization. The unresolved `PropertyToID_Injected` warning during Harmony setup is expected in this isolated environment; actual original CalcWave math and private access execute. No rendering/physics/world or gameplay run is implied. The late Normalize hook assertion explicitly regenerates the caller after installing the hook because Mono may have already inlined the original call.

The local-address-only candidate in `Program.LocalAddresses` is a supplementary timing experiment, not the target of the 1,157 equivalence/contract assertions and not shipped.
