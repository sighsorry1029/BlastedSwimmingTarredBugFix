param([ValidateSet('client', 'server')][string]$Target = 'client')
$ErrorActionPreference = 'Stop'
$snapshots = 'C:/Users/blizz/.codex/references/valheim/snapshots'
$managed = if ($Target -eq 'client') {
    Join-Path $snapshots 'client-b26249040-windows-x64-20261029T094619Z-depot-restored/original/valheim_Data/Managed'
} else {
    Join-Path $snapshots 'dedicated-server-b26266951-windows-x64-20261029T094713Z-depot-restored/original/valheim_server_Data/Managed'
}
$harness = Join-Path $PSScriptRoot 'bin/Debug/net48/WaterInputs.exe'
$experiment = Join-Path $PSScriptRoot 'Experimental/bin/Debug/net48/WaterInputs.Experimental.dll'
& 'C:/Users/blizz/RiderProjects/OverallPerformance/tools/MonoShutdownProbe/Invoke-Mono.ps1' -Executable $harness -ManagedArguments @(
    $experiment, $managed, 'C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core'
)
exit $LASTEXITCODE
