# Retired dedicated resource cleanup checks

2026-11-07: the user requested removal of the dedicated-server cleanup deferral
feature and its `DedicatedResourceCleanup` / `ResourceCleanupMaxDelayMinutes`
settings. The production policy, Harmony hooks, memory polling and related test
source/project files have been removed. Blasted now leaves vanilla resource-cleanup
timing unchanged. This directory retains historical validation notes only; it is
not a runnable test project for the current DLL.

The removed implementation postponed only the hourly asset-unload request while
players were connected, subject to a finite deadline and memory checks. It did not
delay manual/load/shutdown cleanup or rewrite game DLLs.

## Historical results before removal

- Linked-source managed fixture: **58 assertions**, build 0 warnings/errors,
  normal x64 Unity Mono cleanup and native exit 0.
- Original Valheim 1.0.21 client b26249040 and dedicated server b26266951:
  **23 assertions per target**, normal x64 Unity Mono cleanup and native exit 0.
- The former original-DLL harness checked metadata/IL, the selected periodic call,
  pure policy/memory decisions and observer behavior. It did not invoke native
  asset unload or start a live game/server.
- Tested historical merged DLL SHA-256:
  `2D9BA5F8EC74778450C6BE116B56658B6004BC206CFBC8497B9377A90D95D9FF`.

These results do not describe the current DLL or establish native unload duration,
memory recovery, live connection behavior or server frame-time improvement.
