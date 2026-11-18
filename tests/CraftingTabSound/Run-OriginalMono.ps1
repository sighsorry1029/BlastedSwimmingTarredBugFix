param([string]$Plugin = '')
$ErrorActionPreference = 'Stop'
$managed = 'C:/Users/blizz/.codex/references/valheim/snapshots/client-b26249040-windows-x64-20261029T094619Z-depot-restored/original/valheim_Data/Managed'
$core = 'C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core'
$arguments = @($managed, $core)
if ($Plugin) { $arguments += (Resolve-Path -LiteralPath $Plugin).Path }
& 'C:/Users/blizz/RiderProjects/OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1' -Executable (Join-Path $PSScriptRoot 'bin/Debug/net48/CraftingTabSound.Tests.exe') -ManagedArguments $arguments
exit $LASTEXITCODE
