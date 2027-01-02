<#
  Flies one operation without a window and prints the result of the referee. Takes 3 to 6 minutes.
  Run-Confluence.ps1 -Weather storm -Seed 24 -Group D
  Groups: A independent, B sharing, C cooperation, D cooperation and energy on the deck.
  The record goes to Documents\Hydronom Studio\Confluence unless -Output names a folder. -Open shows it in Studio at the end.
#>
param([ValidateSet('normal', 'storm', 'torrent')][string]$Weather = 'normal', [ValidateRange(1, 99999)][int]$Seed = 24, [ValidateSet('A', 'B', 'C', 'D')][string]$Group = 'D', [string]$Output, [switch]$Open)
. (Join-Path $PSScriptRoot 'Confluence.Common.ps1')
$fleet = Get-ConfluenceFile 'fleet'
if (-not $Output) { $Output = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Hydronom Studio\Confluence' }
$Output = [IO.Path]::GetFullPath($Output)
& $fleet campaign confluence --seeds $Seed --variants $Weather --groups $Group --out $Output --parallel 1
if ($LASTEXITCODE -ne 0) { throw "The operation did not finish ($LASTEXITCODE)" }
$run = Join-Path $Output "$Group-$Weather-s$Seed"
$result = Read-Json (Join-Path $run 'evaluation.json')
Write-Host ''
Write-Host "$Group-$Weather-s$Seed`: $($result.Result), $($result.Served) of $($result.Persons) people reached"
Write-Host "Record: $run"
if ($Open) { & (Join-Path $PSScriptRoot 'Start-Confluence.ps1') -Replay $run }
