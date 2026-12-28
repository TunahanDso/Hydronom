<#
.SYNOPSIS
    Runs all three separated Hydronom benchmark profiles (A: Runtime Only, B: Studio Only, C: Integrated)
    plus the isolated Zero-Visualization-Library proof and archives JSON results.
#>
param(
    [string]$OutputDir = ""
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        $stamp = (Get-Date).ToUniversalTime().ToString("yyyyMMdd_HHmmss")
        $OutputDir = Join-Path $repoRoot "artifacts\benchmarks_${stamp}"
    }
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

    dotnet build src/Hydronom.Runtime/Hydronom.Runtime.csproj -c Release -warnaserror -m:1 -nodeReuse:false -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw "Runtime build failed" }
    dotnet build tests/Hydronom.Autonomy.AcceptanceTests/Hydronom.Autonomy.AcceptanceTests.csproj -c Release -warnaserror -m:1 -nodeReuse:false -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw "AcceptanceTests build failed" }
    cargo build --release --locked --manifest-path hydrust/Cargo.toml --bin hydrust-host
    if ($LASTEXITCODE -ne 0) { throw "hydrust-host build failed" }

    $env:HYDRONOM_BENCHMARK_OUTPUT = $OutputDir
    dotnet test tests/Hydronom.Autonomy.AcceptanceTests/Hydronom.Autonomy.AcceptanceTests.csproj `
        -c Release --no-build -m:1 --logger "console;verbosity=detailed" `
        --filter "FullyQualifiedName~RuntimePerformanceProfileTests"
    if ($LASTEXITCODE -ne 0) { throw "Benchmark suite failed with exit code $LASTEXITCODE" }
    Write-Host "[BENCHMARKS] All 3 profiles + Zero-Viz proof passed. JSON artifacts written to: $OutputDir"
}
finally {
    Remove-Item Env:HYDRONOM_BENCHMARK_OUTPUT -ErrorAction SilentlyContinue
    Pop-Location
}
