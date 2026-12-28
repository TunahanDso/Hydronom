param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
Write-Host "=== Building Hydronom.Runtime ($Configuration) ==="
dotnet build (Join-Path $RepoRoot "src\Hydronom.Runtime\Hydronom.Runtime.csproj") -c $Configuration --nologo

Write-Host "=== Building hydrust-host (release) ==="
cargo build --manifest-path (Join-Path $RepoRoot "hydrust\Cargo.toml") -p hydrust-host --release --locked

Write-Host "=== Building Hydronom.ResilienceLab.sln ($Configuration) ==="
dotnet build (Join-Path $RepoRoot "verification\resilience-lab\Hydronom.ResilienceLab.sln") -c $Configuration --nologo
Write-Host "All prerequisites built successfully."
