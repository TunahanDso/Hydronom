<#
.SYNOPSIS
    Runs the HYD-AC-20 V2.2 5-family x 3-arm x 3-ADT-mode real multi-process campaign.
    Default is Seeds=10 (450 real Runtime+HydRust multi-process cells). Use Seeds=1 for pilot verification.
#>
param(
    [ValidateRange(1, 50)]
    [int]$Seeds = 10,
    [string]$OutputDir = ""
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        $stamp = (Get-Date).ToUniversalTime().ToString("yyyyMMdd_HHmmss")
        $OutputDir = Join-Path $repoRoot "artifacts\ac20_campaign_${Seeds}seeds_${stamp}"
    }
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

    Write-Host "[AC-20] Building Release -warnaserror and HydRust host..."
    dotnet build Hydronom.sln -c Release -warnaserror -m:1 -nodeReuse:false -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed" }
    cargo build --release --locked --manifest-path hydrust/Cargo.toml --bin hydrust-host
    if ($LASTEXITCODE -ne 0) { throw "cargo build hydrust-host failed" }

    $env:HYDRONOM_AC20_SEEDS = "$Seeds"
    $env:HYDRONOM_AC20_OUTPUT = $OutputDir
    Write-Host "[AC-20] Launching $($Seeds * 45)-cell real multi-process campaign (Output=$OutputDir)..."
    dotnet test tests/Hydronom.Autonomy.AcceptanceTests/Hydronom.Autonomy.AcceptanceTests.csproj `
        -c Release --no-build -m:1 --logger "console;verbosity=detailed" `
        --filter "FullyQualifiedName~HydAc20_FiveFamilies_45Cell"
    if ($LASTEXITCODE -ne 0) { throw "HYD-AC-20 campaign failed with exit code $LASTEXITCODE" }
    Write-Host "[AC-20] Campaign completed cleanly. Artifacts written to: $OutputDir"
}
finally {
    Remove-Item Env:HYDRONOM_AC20_SEEDS -ErrorAction SilentlyContinue
    Remove-Item Env:HYDRONOM_AC20_OUTPUT -ErrorAction SilentlyContinue
    Pop-Location
}
