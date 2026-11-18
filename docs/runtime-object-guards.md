# Runtime object lifetime guards

Implemented 2026-11-10 after reviewing FiresFixes 0.1.97 and the preserved Valheim 1.0.21 originals. The implementation is local to `RuntimeObjectGuards.cs`; it does not require FiresFixes and adds no configuration options.

- **EffectArea:** removes null and destroyed Unity Character wrappers from the area's existing list before its normal update. Live entries retain order. The collider enter/exit count is deliberately unchanged: it is not a character count. No world/character registry scan is added.
- **Settings:** forced destruction removes the exact `GraphicsSettings.UpdateUI` delegate for each graphics tab belonging to that window from the public `GraphicsSettingsManager.GraphicsSettingsChanged` event. Other targets and other methods on the same target remain subscribed. Repeated cleanup after a normal close is harmless. It does not call `Terminate()` again or clear event subscribers.
- **Sign:** a late text update is skipped while its cached `m_nview` is destroyed, absent, or has an invalid ZDO. Valid signs retain the complete original text/author/permission logic; no repeated `GetComponent` is added.
- **MessageHud:** inserts a local-player check only at the terminal unlock-summary block. Earlier completed-message cleanup and queued unlock processing remain original. The summary count stays pending while the player is absent/destroyed and is reset by the original code only after the original summary call when the player returns.

Each feature is installed independently after checking its relevant fields/calls. The summary transpiler requires its terminal message/reset flow and does not accept partial rewrites. A failure disables and removes only that feature's hooks. Each feature activates only after its own install succeeds; incomplete installation is inert even if rollback fails. `Stop()` disables all helpers and removes only this module's exact patches. There are no timers or instance caches to drain.

Private fields use Harmony injection; the one private `UpdateUI` method is resolved once and used to construct the exact delegate for event removal. No game DLL is publicized. These are lifecycle fixes; the additional EffectArea list pass is not presented as an average-FPS optimization.

## Validation

The [original-DLL harness](../tests/RuntimeObjectGuards/README.md) passed **36 assertions per run** for the original Windows x64 client b26249040 and dedicated b26266951. Both linked source and final merged Debug DLL were checked under the x64 Unity Mono host with normal cleanup and exit 0.

Final merged DLL checked: SHA-256 `DF3107637B35A5F76D40BFC24B0438A4F925F4B36374FD399340D7EE7ECCE6BC`.

Checks cover installation against original private metadata, stale/live wrapper handling, stable list order/collider count, exact event removal, sign validity, pending summary/count recovery, unchanged earlier UI instructions, changed-contract rejection, per-feature rollback with another mod's hook preserved, and Stop/reinstall.

This is isolated managed execution. The harness supplies only initialization services for Unity object offsets and animator hashes. It does not run Unity rendering, native destruction, a real Settings window, physics, a live world, or server gameplay. An unresolved `Object.Destroy_Injected` warning appears while Harmony compiles the original UI method; the fixture does not execute that native branch. The warning is a harness boundary, not a successful validation of native destruction. Actual disconnect/respawn/scene teardown must still be exercised in the game.
