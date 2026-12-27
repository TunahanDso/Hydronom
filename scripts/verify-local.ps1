<#
.SYNOPSIS
    Single-command local & CI verification runner for Hydronom (HYD-F02-03).
    Compatible with Windows PowerShell 5.1, PowerShell 7 (pwsh), and Linux.
.EXAMPLE
    ./scripts/verify-local.ps1 -Mode Quick
    ./scripts/verify-local.ps1 -Mode Full
    ./scripts/verify-local.ps1 -Mode Quick -Filter "Hydronom.Runtime.LifecycleSmokeTest"
#>
[CmdletBinding()]
param(
    [ValidateSet('Quick', 'Full')]
    [string]$Mode = 'Quick',
    [string]$Filter = '',
    [switch]$SkipBuild,
    [switch]$IncludeRust
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$results = New-Object System.Collections.Generic.List[object]

function Invoke-Step {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][scriptblock]$Action
    )
    Write-Host "==> [$Name]" -ForegroundColor Cyan
    $stepSw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        & $Action
        if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
            throw "Step '$Name' failed with exit code $LASTEXITCODE."
        }
        $stepSw.Stop()
        $results.Add([pscustomobject]@{ Step = $Name; Status = 'PASS'; DurationSec = [Math]::Round($stepSw.Elapsed.TotalSeconds, 2) })
        Write-Host "    PASS ($($stepSw.Elapsed.TotalSeconds.ToString('F2'))s)" -ForegroundColor Green
    }
    catch {
        $stepSw.Stop()
        $results.Add([pscustomobject]@{ Step = $Name; Status = 'FAIL'; DurationSec = [Math]::Round($stepSw.Elapsed.TotalSeconds, 2) })
        Write-Host "    FAIL ($($stepSw.Elapsed.TotalSeconds.ToString('F2'))s): $($_.Exception.Message)" -ForegroundColor Red
        throw
    }
}

Push-Location $root
try {
    Invoke-Step -Name 'Repository Policy Guard' -Action {
        & (Join-Path $PSScriptRoot 'check-repository.ps1')
    }

    if (-not $SkipBuild) {
        Invoke-Step -Name 'Release Build (-warnaserror)' -Action {
            dotnet build Hydronom.sln -c Release -warnaserror --no-restore -m:1 -nodeReuse:false -p:UseSharedCompilation=false
        }
    }

    Invoke-Step -Name 'xUnit Architecture, Core, and Runtime Suites' -Action {
        dotnet test Hydronom.sln -c Release --no-build --verbosity minimal
    }

    Invoke-Step -Name 'Runtime Mode Rejection (Real Process)' -Action {
        & (Join-Path $PSScriptRoot 'check-runtime-mode.ps1')
    }

    Invoke-Step -Name 'Runtime Cognition Integration (Real Process)' -Action {
        & (Join-Path $PSScriptRoot 'check-runtime-cognition.ps1')
    }

    if ($Mode -eq 'Full') {
        Invoke-Step -Name 'Full Standalone Smoke Suite' -Action {
            if ([string]::IsNullOrWhiteSpace($Filter)) {
                & (Join-Path $PSScriptRoot 'run-smoke-suite.ps1')
            } else {
                & (Join-Path $PSScriptRoot 'run-smoke-suite.ps1') -Filter $Filter
            }
        }
    } elseif (-not [string]::IsNullOrWhiteSpace($Filter)) {
        Invoke-Step -Name "Filtered Smoke Suite ($Filter)" -Action {
            & (Join-Path $PSScriptRoot 'run-smoke-suite.ps1') -Filter $Filter
        }
    }

    if ($IncludeRust) {
        Invoke-Step -Name 'HydRust Cargo Tests' -Action {
            cargo test --manifest-path (Join-Path $root 'hydrust/Cargo.toml') --locked
        }
    }

    $sw.Stop()
    Write-Host ''
    $results | Format-Table -AutoSize
    Write-Host "VERIFY_LOCAL_PASS mode=$Mode steps=$($results.Count) duration=$($sw.Elapsed.TotalSeconds.ToString('F2'))s" -ForegroundColor Green
}
finally {
    Pop-Location
}
