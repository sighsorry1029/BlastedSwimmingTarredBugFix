# Crafting tab sound fixture

The executable links only the two production module sources and does not build,
deploy or package Blasted. Compile references and runtime inputs are the preserved
original Valheim 1.0.21 client build 26249040, without publicizing.

```powershell
dotnet build tests/CraftingTabSound/CraftingTabSound.Tests.csproj -c Debug -p:DeployToGame=false
& ./tests/CraftingTabSound/Run-OriginalMono.ps1 -Plugin ./bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll
```

The optional `-Plugin` argument adds four checks against the supplied final merged
DLL; omitting it runs the 56 linked-source assertions. The script uses the common
`OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1` x64 host with Unity
6000.0.46f1 Editor Mono. It does not use the old x86 process.

Coverage includes exact click scope and prefab matching, native timer resets,
hover/select and direct calls, missing or unexpected effect results, disabled
fallback, nested/skipped/throwing callback cleanup, startup headless/batch skip,
standalone registration before Start and patch ownership after Start, mid-install
failure rollback, foreign hooks preserved and other methods sharing the same
Harmony owner left installed. The final DLL smoke verifies successful installation,
six original targets, complete removal and standalone yield.

The host supplies only required Unity native initializers and fake frame/graphics
queries. Native effect creation is substituted. A temporary BepInEx path and
uninitialized managed ThreadingHelper queue allow the final plugin's ServerSync
type initializer to run without the Unity player. These are fixture-only changes;
the original DLL files and their access restrictions remain unchanged.

Recorded 2026-11-07: build 0 warnings/errors, **60 assertions passed**, native host
normal cleanup **exit 0**. This does not establish actual game audio, input,
controller or VNEI behavior.
