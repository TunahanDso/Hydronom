<#
  Closes the Studio of this folder. Its window closes the vehicle processes first. Other Studio installations are not touched.
  -Force ends the program and its vehicle processes when the window does not answer; the record of a running operation then stays unfinished.
#>
param([int]$WaitSeconds = 30, [switch]$Force)
. (Join-Path $PSScriptRoot 'BlueHorizon.Common.ps1')
$processes = @(Get-StudioProcess (Get-BlueHorizonFile 'studio'))
if (-not $processes) { Write-Host 'Studio of this folder is not running.'; return }
foreach ($process in $processes) {
    [void]$process.CloseMainWindow()
    if ($process.WaitForExit($WaitSeconds * 1000)) { Write-Host "Studio $($process.Id) closed."; continue }
    if (-not $Force) { throw "Studio $($process.Id) did not close in $WaitSeconds s. Look for a question in its window, or use -Force." }
    & (Join-Path $env:SystemRoot 'System32\taskkill.exe') /PID $process.Id /T /F | Out-Null
    Write-Host "Studio $($process.Id) and its vehicle processes were ended by force."
}
