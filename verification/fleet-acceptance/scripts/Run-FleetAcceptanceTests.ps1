<#
.SYNOPSIS
    Runs only the ORION fleet-acceptance tests, not the Hydronom solution regression.
#>
$ErrorActionPreference = 'Stop'
$lab = Split-Path -Parent $PSScriptRoot
& (Join-Path $PSScriptRoot 'Build-FleetAcceptance.ps1')
dotnet test (Join-Path $lab 'Hydronom.FleetAcceptance.Tests\Hydronom.FleetAcceptance.Tests.csproj') -c Release --nologo
exit $LASTEXITCODE
