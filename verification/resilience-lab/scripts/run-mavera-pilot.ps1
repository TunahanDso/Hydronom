param(
    [string]$OutDir = "",
    [switch]$NoResume
)

$ErrorActionPreference = "Stop"
$LabRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$CliDll = Join-Path $LabRoot "Hydronom.ResilienceLab\bin\Release\net8.0\hydronom-resilience.dll"
if (-not (Test-Path $CliDll)) {
    dotnet build (Join-Path $LabRoot "Hydronom.ResilienceLab.sln") -c Release --nologo
}

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $env:TEMP ("hydronom_mavera_pilot_" + (Get-Date -Format "yyyyMMdd_HHmmss"))
}

$campaignPath = Join-Path $LabRoot "scenarios\campaigns\mavera_pilot_21.json"
$cmdArgs = @($CliDll, "campaign", $campaignPath, "--out", $OutDir)
if ($NoResume) { $cmdArgs += "--no-resume" } else { $cmdArgs += "--resume" }

Write-Host "Running Mavera 21-run Pilot -> $OutDir"
dotnet @cmdArgs
exit $LASTEXITCODE
