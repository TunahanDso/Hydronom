<#
.SYNOPSIS
    Launches a SINGLE UNINTERRUPTED 8-hour (28,800s = 576,000 ticks @ 20 Hz) Runtime-Only soak
    (Hydronom Runtime + HydRust Host, ZERO GPU renderer, ZERO Studio/Avalonia) on local Windows or self-hosted runner.
    NOTE: GitHub-hosted runners cap single jobs at 6 hours (sil-render.yml timeout-minutes: 215 is 3h CI smoke only).
    Chunked/restarted runs are NOT equivalent to this uninterrupted single-process acceptance run.
.EXAMPLE
    .\scripts\run-8h-runtime-soak.ps1
.EXAMPLE
    .\scripts\run-8h-runtime-soak.ps1 -DurationSeconds 28800 -OutputDir artifacts\soak_8h_mavera
#>
param(
    [ValidateRange(60, 604800)]
    [int]$DurationSeconds = 28800,
    [string]$OutputDir = ""
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        $stamp = (Get-Date).ToUniversalTime().ToString("yyyyMMdd_HHmmss")
        $OutputDir = Join-Path $repoRoot "artifacts\runtime_only_soak_${DurationSeconds}s_${stamp}"
    }
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

    Write-Host "[8H-SOAK] Building Hydronom.Autonomy.AcceptanceTests (Release -warnaserror) and hydrust-host..."
    dotnet build tests/Hydronom.Autonomy.AcceptanceTests/Hydronom.Autonomy.AcceptanceTests.csproj -c Release -warnaserror -m:1 -nodeReuse:false -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed" }
    cargo build --release --locked --manifest-path hydrust/Cargo.toml --bin hydrust-host
    if ($LASTEXITCODE -ne 0) { throw "cargo build hydrust-host failed" }

    $env:HYDRONOM_RUNTIME_ONLY_SOAK_OUTPUT = $OutputDir
    $env:HYDRONOM_SOAK_SECONDS = "$DurationSeconds"
    $env:HYDRONOM_SOAK_USE_HYDRUST = "1"
    Write-Host "[8H-SOAK] Starting SINGLE UNINTERRUPTED Runtime-Only soak ($DurationSeconds s = $($DurationSeconds * 20) ticks @ 20 Hz, NO renderer/Studio)..."
    Write-Host "[8H-SOAK] Artifacts directory: $OutputDir"
    dotnet test tests/Hydronom.Autonomy.AcceptanceTests/Hydronom.Autonomy.AcceptanceTests.csproj `
        -c Release --no-build -m:1 --logger "console;verbosity=normal" `
        --filter "FullyQualifiedName~RuntimeOnly_UninterruptedSoakMeasurement"
    if ($LASTEXITCODE -ne 0) { throw "Runtime-Only uninterrupted soak failed with exit code $LASTEXITCODE" }
    Write-Host "[8H-SOAK] Completed cleanly. Summary:"
    Get-Content (Join-Path $OutputDir "runtime_only_summary.json")
}
finally {
    Remove-Item Env:HYDRONOM_RUNTIME_ONLY_SOAK_OUTPUT -ErrorAction SilentlyContinue
    Remove-Item Env:HYDRONOM_SOAK_SECONDS -ErrorAction SilentlyContinue
    Remove-Item Env:HYDRONOM_SOAK_USE_HYDRUST -ErrorAction SilentlyContinue
    Pop-Location
}
