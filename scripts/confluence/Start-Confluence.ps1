<#
  Opens Hydronom Studio at the operations. Choose "Birlesen Nehirler" and a seed, or give a recorded run.
  Start-Confluence.ps1                          opens Studio
  Start-Confluence.ps1 -Replay <run folder>     opens a record
  Everything is a local simulation. Nothing connects to a vehicle.
#>
param([string]$Replay, [ValidateSet('', 'tr', 'en')][string]$Language = '')
. (Join-Path $PSScriptRoot 'Confluence.Common.ps1')
$program = Get-ConfluenceFile 'studio'
$arguments = @('--blue-horizon')
if ($Replay) {
    $folder = (Resolve-Path -LiteralPath $Replay).ProviderPath
    if (-not ((Test-Path -LiteralPath (Join-Path $folder 'frames.jsonl')) -or (Test-Path -LiteralPath (Join-Path $folder 'frames.jsonl.gz')))) { throw "$folder holds no recorded run" }
    $arguments = @('--replay', $folder)
}
if ($Language) { $arguments += '--language', $Language }
$process = Start-Process -FilePath $program -ArgumentList (ConvertTo-Argument $arguments) -WorkingDirectory (Split-Path $program) -PassThru
Write-Host "Studio started (process $($process.Id))."
