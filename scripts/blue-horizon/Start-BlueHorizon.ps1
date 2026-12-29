<#
  Opens Hydronom Studio at the joint operation. Studio starts the processes of the three vehicles itself and ends them with the run.
  -Replay opens a recorded run in place of a new one.
#>
param([string]$Replay, [ValidateSet('', 'tr', 'en')][string]$Language = '')
. (Join-Path $PSScriptRoot 'BlueHorizon.Common.ps1')
$program = Get-BlueHorizonFile 'studio'
$running = Get-StudioProcess $program | Select-Object -First 1
if ($running) { Write-Host "Studio is already open (process $($running.Id))."; return }
$arguments = @('--blue-horizon')
if ($Replay) {
    $folder = (Resolve-Path -LiteralPath $Replay).ProviderPath
    if (-not (Test-Path -LiteralPath (Join-Path $folder 'frames.jsonl'))) { throw "$folder holds no recorded run" }
    $arguments = @('--replay', $folder)
}
if ($Language) { $arguments += '--language', $Language }
$process = Start-Process -FilePath $program -ArgumentList (ConvertTo-Argument $arguments) -WorkingDirectory (Split-Path $program) -PassThru
Write-Host "Studio started (process $($process.Id)). Press Start in the window to begin the operation."
