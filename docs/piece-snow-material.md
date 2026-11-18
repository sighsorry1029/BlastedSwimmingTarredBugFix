# Building snow material writes

2026-11-10. `PieceSnowMaterialOptimization` automatically reduces repeated building snow material updates on rendering clients and listen hosts. It installs no hook with Unity's Null graphics device (dedicated/headless server). There is no new setting.

## Scope

Only the float `MaterialMan.SetValue` call in `WearNTear.UpdateSnowVisual` is replaced. The helper skips the call when all of these conditions hold:

- The request is for the original `_SnowLevel` ID, with `updateRenderers == false`.
- The live manager's current container contains that float property with exactly the same bits. NaN never qualifies; positive and negative zero remain distinct.
- The container's complete `MarkDirty` delegate equals that manager's single original `QueuePropertyUpdate` callback.
- The relevant original method contracts and current Harmony patch state are recognized.

This avoids redundant dirty registration and, when no other property made the container dirty, the later property-block rewrite and renderer update. Vanilla already deduplicates a container within the dirty queue. Buildings with no snow, or snow buildup at or below 0.25, do not reach this call. WearNTearUpdater distributes buildings across frames in an approximately one-second cycle; this is not a claim that every building is updated every frame.

The snow accumulation calculation, 0.25 threshold, damage/repair model activation, other material properties, ZDOs and saves remain original code. Existing pending work is never removed. New or missing properties, changed values, wrong property types, forced renderer refreshes and unknown dirty subscribers call the original writer. In particular, type mismatch retains the original error rather than masking it.

## State and compatibility

The helper reads the current `m_blocks → m_shaderProperties → ShaderProperty<float>._value` through a startup-generated, explicitly skip-visibility accessor. The game DLLs and nested types remain private. There is no per-call reflection, delegate construction or invocation-list allocation, and no retained snow values or instance-ID cache.

A `ConditionalWeakTable` stores only the expected queue delegate for each manager. This distinguishes the complete invocation list, including extra callbacks before or after the original callback and duplicate callbacks, without retaining old managers indefinitely. `Stop` disables the helper and releases the table/accessor; the plugin removes this module's own Harmony hook.

The original write, registration, property assignment and queue methods are checked using normalized relevant IL via the existing `TtlInstanceLookupContract.Fingerprint` utility. Tokens, assembly versions, whole DLL hashes and MVIDs are not runtime allow-list conditions. Both the float specialization and open definitions are monitored for Harmony hooks. No Harmony registry lookup or IL scan occurs in the repeating write path. Ordinary native renderer calls are left alone.

Foreign transpilers or IL manipulators on `UpdateSnowVisual` receive the unchanged original call, including when added after this module and ordered before or after it. Other relevant hooks cause the wrapper to call the original writer. Unrecognized input is returned untouched; installation failure removes only this module's patch. An unexpected private-state lookup exception disables this optimization and retries through the original writer; original writer exceptions remain visible. Removing a late compatible hook allows the existing helper to resume. A failed initial installation or disabled reader requires normal plugin restart/reinstallation; running DLL replacement is unsupported.

This supports the MaterialMan ownership contract, not arbitrary direct writers to the same renderer property block. External code can change a renderer without changing MaterialMan's stored value. This small optimization does not globally intercept Renderer or read every actual property block to discover that situation. No same-renderer vanilla conflict was established by the reference review. Such component combinations still need visual testing.

## Verification

Original Valheim 1.0.21 Windows x64 inputs, without publicizing:

| Role | Steam build | assembly_valheim SHA-256 |
| --- | --- | --- |
| Client | 26249040 | `9F959C0396EC4240D47FCBE5D0D062C428CC627244506DB5EA567F9D77B2B769` |
| Dedicated | 26266951 | `648F3F8ED7B44C3D3CD612ACD782743D9E03AF7E60B7FE72D5827523E95505FD` |

The [isolated harness](../tests/PieceSnowMaterial/Program.cs) runs against those original assemblies using `OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1` and Unity's x64 Mono runtime. Original game references are not copied into the test output, so each process resolves the explicitly supplied role's original files.

Both the linked harness and the final merged Debug DLL pass 74 checks per role, with native host exit 0: original private metadata and IL contracts; one-call-only rewriting and unchanged model branches; changed key/threshold/activation/refresh/call rejection; dedicated no-install; first/same/changed/NaN/signed-zero writes; other-ID and pending queue preservation; original Update queue consumption; reset, unregister/re-register, manager replacement; additional/duplicate dirty subscribers; startup and late hooks; first/last-priority external call matchers; reader error isolation; Stop/reinstall and failed-install rollback. The warmed identical-value path allocates **0 bytes over 10,000 calls** in this managed harness. These are functional/allocation checks, not FPS measurements.

Engine object-offset, shader hashing and graphics-device queries are fixture internal calls. Initial renderer registration/refresh and UpdateBlock's native renderer endpoint are isolated test boundaries; the original property writer, dirty callbacks, queue and manager Update loop execute. The test does not run Unity graphics, real object creation, gameplay or dedicated networking.

Still required in a real game: snow appearing/melting around 0.25, damage at 25%/75%, repair, model activation, zone unload/reload, reconnect, highlight/flash and supported buildings using MaterialFader/ShieldGenerator. Native renderer state and frame-time improvements are not claimed verified.

Reproduce by building `tests/PieceSnowMaterial/PieceSnowMaterial.Tests.csproj -c Debug`, then pass the harness three arguments: `linked` (or the final merged Blasted DLL), the selected original `Managed` directory, and the installed BepInEx `core` directory. `dump` prints the relevant normalized method fingerprints without installing the optimization.
