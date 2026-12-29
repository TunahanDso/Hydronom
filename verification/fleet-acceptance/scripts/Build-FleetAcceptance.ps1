<#
.SYNOPSIS
    Builds the production FleetSim/Runtime/hydrust-host binaries and the standalone ORION lab.
#>
$ErrorActionPreference = 'Stop'
$lab = Split-Path -Parent $PSScriptRoot
$repo = Resolve-Path (Join-Path $lab '..\..')
Push-Location $repo
try {
    dotnet build src/Hydronom.Runtime/Hydronom.Runtime.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Runtime build failed' }
    dotnet build src/Hydronom.FleetSim/Hydronom.FleetSim.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'FleetSim build failed' }
    cargo build --manifest-path hydrust/Cargo.toml -p hydrust-host --release --locked
    if ($LASTEXITCODE -ne 0) { throw 'hydrust-host build failed' }
    dotnet build (Join-Path $lab 'Hydronom.FleetAcceptance.sln') -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Fleet acceptance build failed' }
    Write-Host 'ORION fleet acceptance build: PASS'
}
finally { Pop-Location }
