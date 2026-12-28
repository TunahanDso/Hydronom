param(
    [string]$OutDir = "",
    [int]$Hours = 3
)

# HYD-RL-18 — Ready-to-run 3-hour endurance soak script (NEVER auto-started by CI/unit tests).
# Executes Mavera resilience scenarios continuously with System.Diagnostics.Process resource sampling.
$ErrorActionPreference = "Stop"
$LabRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$CliDll = Join-Path $LabRoot "Hydronom.ResilienceLab\bin\Release\net8.0\hydronom-resilience.dll"
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $env:TEMP ("hydronom_soak_" + $Hours + "h_" + (Get-Date -Format "yyyyMMdd_HHmmss"))
}
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

$deadline = (Get-Date).AddHours($Hours)
$iter = 0
Write-Host "Starting Hydronom Resilience Lab ${Hours}h soak until $deadline -> $OutDir"
while ((Get-Date) -lt $deadline) {
    $iter++
    $seed = 10000 + $iter
    $iterOut = Join-Path $OutDir ("iter_" + $iter.ToString("D4"))
    Write-Host "=== Soak Iteration $iter (seed=$seed) ==="
    dotnet $CliDll monitor (Join-Path $LabRoot "scenarios\mavera\mavera_pilot_06_cross_current.json") --seed $seed --out $iterOut
}
Write-Host "Soak completed $iter iterations. Results: $OutDir"
