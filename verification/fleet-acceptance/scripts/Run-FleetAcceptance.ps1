<#
.SYNOPSIS
    Runs the 20 live Blue Horizon acceptance cases and writes HTML/CSV reports.
.PARAMETER SkipFull
    Skip the full joint mission (case 15).
#>
param(
    [string]$OutDir = "",
    [switch]$SkipFull
)
$ErrorActionPreference = 'Stop'
$lab = Split-Path -Parent $PSScriptRoot
$repo = Resolve-Path (Join-Path $lab '..\..')
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMdd_HHmmss')
    $OutDir = Join-Path $lab "artifacts\accept_$stamp"
}
& (Join-Path $PSScriptRoot 'Build-FleetAcceptance.ps1')
$dll = Join-Path $lab 'Hydronom.FleetAcceptance\bin\Release\net8.0\Hydronom.FleetAcceptance.dll'
$args = @($dll, 'accept', '--out', $OutDir)
if ($SkipFull) { $args += '--skip-full' }
dotnet @args
exit $LASTEXITCODE
