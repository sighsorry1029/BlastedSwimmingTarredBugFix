# Building mesh merge coverage

Use a disposable Unity 6000.0.61f1 project with the built-in render pipeline and graphics enabled. Copy `RoofCoverage.cs` and `BatchManagerFixture.cs` into its `Assets/Editor` directory and `RoofCoverage.shader` into `Assets`. The test shader uses the name `Custom/Piece` for the manager's material eligibility check. Build the mod in Debug and set the environment variables `BLASTED_DLL` to the final merged assembly, `VALHEIM_MANAGED` to the original Valheim client Managed directory for the build under test and `BEPINEX_CORE` to the installed BepInEx core directory. Run the two entry points in separate editor processes.

```powershell
& $unityEditor -batchmode -quit -projectPath $testProject -executeMethod RoofCoverage.Run -logFile $coverageLog | Out-Null
& $unityEditor -batchmode -quit -projectPath $testProject -executeMethod BatchManagerFixture.Run -logFile $managerLog | Out-Null
```

`RoofCoverage` sends synthetic placed pieces with arbitrary names through the actual manager. It compares vanilla and merged pixels at three distances for geometry outside any LOD, single-level groups, full two-level groups and intact bodies in mixed two-level groups. Colored submeshes exercise repeated materials and reversed slot order between levels. The test shader isolates geometry, material assignment and distance transitions.

`BatchManagerFixture` drives real Valheim components and Harmony hooks with synthetic world structures. It checks the two local rendering settings, the prefab survey, bounded source checks, property overrides, health changes, fragments, removal and restoration on shutdown. Mixed-model cases cover wet particles, shared snow overlays, damage and repair, ambiguous model roots, object-space noise and near-camera ownership. The fixture advances rebuild deadlines explicitly.

The manager fixture also compares empty LOD slots with the registered source prefab and checks fallback when live membership changes. The rendering fixtures exercise property blocks and material replacements on secondary slots, including restoration of the complete renderer.

The material modifier fixture registers an external component after its prefab has been rejected. It replaces and restores materials while a group is active, cancels a pending rebuild from a scenery parent and verifies the material on the rebuilt proxy. It also tests unrelated cells, duplicate handles, child and derived components, and failed registration or revocation during a world lookup.

The merge checkbox test compares opaque vertex-noise bodies inside the common near and far LOD bands, across their transitions and past the culling distance. An unsupported low material keeps its original far renderer. The wide-batch test moves a camera through both proximity thresholds and renders a nested view while the outer camera is between them.

The benchmark checks toggle the setting before entering a world and feed timed frame intervals to the production sampler. They exercise the Off → On → Off sequence, interrupted warmup and three complete 300-frame windows per phase. The fixture checks the saved merge preference and benchmark checkbox after completion, cancellation, world loss and renderer shutdown.

To include ESP compatibility in the manager fixture, set `BLASTED_ESP_DLL` to an installed ESP plugin DLL before starting Unity. The fixture uses an inactive plugin instance as the BepInEx registry entry. It checks the root hover component before and after registration, a mismatched plugin assembly, a child copy and another interactive component on the same root. It drives a real merge and hammer highlight and checks the original collider, hover component and renderers. The ordinary static piece and unrelated hover controls also run when the variable is unset.

The property tests apply two distinct fractional snow levels and UV offsets through the original MaterialMan. They inspect both proxy blocks, then exercise a direct external write and a Harmony hook added after batching started. The density test uses 12 renderers at 10,002 vertices apiece to check the 65,535-vertex split, a sparse six-renderer control, and restoration of both chunks.

The interrupted rebuild test advances a cell one work step at a time until it has created an inactive combined mesh. It changes a source property block, destroys a member and stops the session in separate rebuilds. It checks source visibility before activation, surviving membership after destruction and cleanup on shutdown.

For an unreadable second LOD, the manager fixture renders the eight-piece group at 2 m, 25 m, then 2 m again. It checks which near renderers are hidden by the proxy, verifies that every far renderer retains its original flags, and repeats with an orthographic camera. The [world mesh merge handoff](../../docs/building-mesh-merge-handoff.md) records the original asset survey, HarnessPrefabs administrator access comparison, GPU images and real 1.0.31 game runs.

The long core wood pole case checks that both intact meshes share one LOD and form separate batches. It also exercises a different prefab using the same material, an unregistered pole, replacement meshes and materials, snow, and a change to the material noise while a batch is active.

The inner roof corner case places 65 intact roofs across 26 metres. It checks first visibility, timber mesh bounds, the original thatch LOD, and restoration after damage, snow, fragments, an external material override and shutdown. It also checks that the existing recovery timer resumes timber batching after snow clears.

In Valheim, check `[Client rendering] Building render benchmark` at a fixed camera position in a completed building and keep the game focused. Compare the three summaries in `BepInEx/LogOutput.log`. Enable `Building render mode` to approach the building from a distance and check hammer highlighting, damage and repair, shadows, nearby lights, reflection probes, removal and reloading the area.

For movement P95, use the focused game camera rendering automatically to the screen. Verify exactly one automatic main-camera render per sampled frame and record whether any frames lost focus. Use the same saved base, resolution, field of view and 600 camera positions in each direction. Compare each On traversal to the preceding and following Off traversals in the same process. Keep sample buffers in memory and write them after timing. Label hidden-window, manual `Camera.Render()` and GPU-timestamp runs separately. The hidden-window path spent several milliseconds in Unity's `PostLateUpdate.BatchModeUpdate` on slow frames in the mixed base. The automatically presented path spent less than a microsecond there on average across its slowest frames.
