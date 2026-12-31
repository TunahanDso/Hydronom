<#
.SYNOPSIS
    Short pilot that validates the measurement system. Does not start 15 min–24 h runs.
#>
param(
    [int]$Seconds = 45,
    [int]$Seed = 1,
    [string]$OutDir = ""
)
$ErrorActionPreference = 'Stop'
$lab = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMdd_HHmmss')
    $OutDir = Join-Path $lab "artifacts\pilot_$stamp"
}
& (Join-Path $PSScriptRoot 'Build-FleetAcceptance.ps1')
$dll = Join-Path $lab 'Hydronom.FleetAcceptance\bin\Release\net8.0\Hydronom.FleetAcceptance.dll'
dotnet $dll endurance --duration pilot --seconds $Seconds --seed $Seed --out $OutDir --mission-stop-at 25
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet $dll accept --out (Join-Path $OutDir 'accept-short') --skip-full
exit $LASTEXITCODE
