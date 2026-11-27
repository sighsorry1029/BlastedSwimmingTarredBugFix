# Exact unchanged snow rebuild checks

## Valheim 1.0.30

The client (26870846) and dedicated server (26870897) clear a cell's
`m_snowSettled` flag between the modified-paint and color writes. The test checks
that the original clear survives the transpiler. Clearing a previously settled
cell must request a rebuild even when its color is unchanged. An unavailable,
wrong-sized or replaced settled array also keeps the vanilla request. Restoring
the redirected Poke instruction in the test must reproduce the full original
`DoOperation` fingerprint, including the new weak-paint grass-reset condition.

The same merged Debug DLL passed 110 checks per 1.0.30 role and 104 per 1.0.21
role in the isolated x64 Mono host. The fixture exercises the original private
field accessor, Harmony installation, proof decisions and original write
instructions. Gameplay and multiplayer snow recovery require a running world.

A separate Unity Editor (6000.0.61f1) comparison executed original 1.0.30
client `DoOperation` and `PaintCleared` on a synthetic Deep North tile, with
and without the merged mod. The unchanged interior case issued one vanilla
Poke and zero patched Pokes. A settled-to-unsettled transition and an actual
paint change each issued one Poke in both runs. Paint masks matched, and the
grass reset occurred only above the 0.1 strength threshold in both runs.
The boundary brush still rebuilt both affected tiles. Across six cases the
original owner Save advanced the ZDO revision once and produced identical
decompressed terrain payloads with and without the mod.

The build now defaults to the original 1.0.30 client. To run the harness below
on 1.0.30, pass the corresponding Managed directory under the snapshots root:

- `client-b26870846-windows-x64-20261125T102540Z/original/valheim_Data/Managed`
- `dedicated-server-b26870897-windows-x64-20261125T102540Z-depot-restored/original/valheim_server_Data/Managed`

## Valheim 1.0.21 baseline

2026-11-07 config cleanup: automatic-install idempotence replaces the retired
default-config assertion; the existing Stop/fallback checks remain. Each original
client/server input passes 101 checks (91 linked-source plus 10 final merged-DLL),
normal x64 Mono cleanup and exit 0. Build: zero warnings/errors. See
`config-cleanup-client.txt` and `config-cleanup-server.txt`.
Tested DLL SHA-256: `89AA81D1A784B4356D65B4C9F5D6D5797FB5C32955A9DB9081E5B8AFFF37BE03`.
The initial test incorrectly assumed same-process reinstall support after Stop;
those assertion failures are retained in `config-cleanup-*.initial-reinstall.txt`.
The corrected test follows the pre-existing startup/teardown contract without
changing production lifecycle behavior.

This harness links the production `SnowRebuildOptimization.cs` and loads untouched Valheim 1.0.21 assemblies through the x64 Unity Mono host. It does not publicize game DLLs or start a Unity world.

2026-11-07: **91 linked-source assertions, plus 10 final merged-DLL assertions (101 total), passed for each preserved client b26249040 and dedicated server b26266951 input**, with normal Mono cleanup and native exit 0. Test build: 0 warnings/errors. Final merged DLL SHA-256: `2D9BA5F8EC74778450C6BE116B56658B6004BC206CFBC8497B9377A90D95D9FF`.

```powershell
dotnet build tests/SnowRebuild/SnowRebuild.Tests.csproj -c Debug
& 'C:/Users/blizz/RiderProjects/OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1' -Executable 'C:/Users/blizz/RiderProjects/BlastedSwimmingTarredBugFix/tests/SnowRebuild/bin/Debug/net48/SnowRebuild.Tests.exe' -ManagedArguments @('C:/Users/blizz/.codex/references/valheim/snapshots/client-b26249040-windows-x64-20261029T094619Z-depot-restored/original/valheim_Data/Managed', 'C:/Users/blizz/RiderProjects/BlastedSwimmingTarredBugFix/bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll')
```

Repeat with `dedicated-server-b26266951-windows-x64-20261029T094713Z-depot-restored/original/valheim_server_Data/Managed`.

## Boundaries checked

- The original `DoOperation`, `InternalDoOperation`, `PaintCleared`, generated `getMask`, `Heightmap.Poke` and `TrySetPaintOnlyRequest` bodies match normalized IL behavior contracts. Assembly version/MVID, metadata tokens, branch offsets and generated enclosing method ordinals are not execution allowlists. Unknown exception regions are rejected. The two original snapshot inputs produce the same contracts.
- The operation transpiler replaces only the final main-tile Poke. Save, operation metadata, grass reset, and all original paint arithmetic remain. The PaintCleared transpiler retains all three original mask calls and all neighbor propagation calls, observes only the main loop input, and preserves both original main-array writes through equivalent stores.
- Missing/extra writes and changed mask/Save call contracts are rejected without modifying input instruction lists.
- Exact finite float bits are compared, including signed zero. Tiny actual changes, NaN/infinity, first modified-flag transition, differing texture input versus authoritative array, boundaries, non-Deep-North paint, mixed terrain operations, mismatched requests and pending rebuilds retain the original Poke.
- Actual private original field accessors read/write uninitialized managed wrappers. Per-operation frames are reused; nested calls invalidate their caller's proof and finalization preserves the original exception.
- Harmony really installs the prefix, transpilers and finalizer on the original methods. An original uninitialized `DoOperation` executes its early return, checking actual `__2` modifier binding and scope cleanup.
- Late foreign patches on each of seven relevant methods (including Save and the skipped Poke/request chain) cancel an already started proof and prevent a new one. HarmonyX 2.9.0's public cached PatchInfo retains identity across actual patch/removal while its arrays update, so the guard needs no reflection search, per-call patch dictionary lookup, IL scan or Patches-wrapper allocation.
- The final merged DLL's six contracts, original private accessors, production hook-registration helper, actual scope hooks/original early return, and main store transpiler are checked separately from linked source.

The successful runtime checks do **not** execute native texture reads, the complete PaintCleared loop, a real saved world or multiplayer snow updates. The unchanged masks/results are driven through production helpers for precise boundary tests. No in-game performance improvement or saved-byte equivalence of a complete Unity operation is claimed from this isolated harness.

Patching the original request helper causes the standalone host to report its missing `UnityEngine.Time.get_frameCount` internal call while preparing the method. That native path is not invoked; all assertions and normal runtime cleanup complete with exit 0. The host also lacks BepInEx Chainloader state needed for the real Plugin/ServerSync static startup. The merged-DLL check therefore uses its unchanged production patch-registration helper directly; it does not claim complete plugin startup. Linked-source automatic/idempotent installation and Stop checks use a minimal logger host, and game DLLs are unchanged in both cases. Stop disables the module while retaining its installation ledger; same-process hot reinstallation after teardown is not supported.

The optimization intentionally does not remove paint arithmetic or the original Save/hash scan. It also retains neighbor rebuilds and ResetGrass, and disables its proof when relevant foreign Harmony hooks are present. Only validated unchanged interior operations with no pending rebuild can omit the main Poke.
