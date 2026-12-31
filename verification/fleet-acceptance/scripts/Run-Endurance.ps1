<#
.SYNOPSIS
    Runs one endurance experiment. Supported durations: 15min, 30min, 1h, 3h, 8h, 24h.
    This script does not start itself; the operator chooses the duration.
.EXAMPLE
    .\verification\fleet-acceptance\scripts\Run-Endurance.ps1 -Duration 15min
.EXAMPLE
    .\verification\fleet-acceptance\scripts\Run-Endurance.ps1 -Duration 8h -Seed 1
#>
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('15min', '30min', '1h', '3h', '8h', '24h')]
    [string]$Duration,
    [int]$Seed = 1,
    [string]$OutDir = "",
    [double]$MissionStopAt = 90
)
$ErrorActionPreference = 'Stop'
$lab = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMdd_HHmmss')
    $OutDir = Join-Path $lab "artifacts\endurance_${Duration}_$stamp"
}
& (Join-Path $PSScriptRoot 'Build-FleetAcceptance.ps1')
$dll = Join-Path $lab 'Hydronom.FleetAcceptance\bin\Release\net8.0\Hydronom.FleetAcceptance.dll'
Write-Host "Starting endurance $Duration (seed $Seed). Long runs are operator-started only."
dotnet $dll endurance --duration $Duration --seed $Seed --out $OutDir --mission-stop-at $MissionStopAt
exit $LASTEXITCODE
