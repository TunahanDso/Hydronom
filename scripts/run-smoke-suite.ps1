# Cross-platform software smoke acceptance. Run from repository root after Release build.
# The explicit inventory makes new test projects fail CI until classified.
[CmdletBinding()]
param([ValidateRange(10,600)][int]$TimeoutSeconds = 120)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $repo
try {
    $inventory = @(Get-Content (Join-Path $PSScriptRoot 'smoke-inventory.json') -Raw | ConvertFrom-Json)
    $actual = @(Get-ChildItem tests -Recurse -Filter '*.csproj' -File |
        ForEach-Object { [IO.Path]::GetRelativePath($repo, $_.FullName).Replace('\','/') } |
        Sort-Object)
    $declared = @($inventory | ForEach-Object { $_.project } | Sort-Object)
    if ($actual.Count -ne $declared.Count -or @(Compare-Object $actual $declared).Count -ne 0) {
        throw 'Smoke inventory differs from tracked test project layout.'
    }
    if (@($inventory | Where-Object { $_.mode -notin @('standalone','gateway','hardware','replay') -or
        [string]::IsNullOrWhiteSpace($_.reason) }).Count -ne 0) { throw 'Invalid smoke inventory entry.' }
    $logDir = Join-Path ([IO.Path]::GetTempPath()) ("hydronom-smoke-" + [Guid]::NewGuid())
    New-Item -ItemType Directory -Path $logDir | Out-Null
    $failures = [System.Collections.Generic.List[string]]::new()
    $passed = 0
    try {
        foreach ($entry in $inventory) {
            if ($entry.mode -ne 'standalone') {
                Write-Host "DEFERRED [$($entry.mode)] $($entry.project): $($entry.reason)"
                continue
            }
            $name = [IO.Path]::GetFileNameWithoutExtension($entry.project)
            $stdout = Join-Path $logDir "$name.stdout"
            $stderr = Join-Path $logDir "$name.stderr"
            Write-Host "::group::$name"
            $process = $null
            try {
                $process = Start-Process dotnet -ArgumentList @('run','--no-build','-c','Release','--project',$entry.project) -WorkingDirectory $repo -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru -NoNewWindow
                if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
                    $process.Kill($true)
                    $process.WaitForExit()
                    $failures.Add("$name (timeout)")
                } elseif ($process.ExitCode -ne 0) {
                    $failures.Add("$name (exit $($process.ExitCode))")
                } else {
                    $passed++
                    Write-Host "SMOKE_PASS $name"
                }
            } catch {
                $failures.Add("$name ($($_.Exception.Message))")
            } finally {
                if ($null -ne $process) {
                    if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }
                    $process.Dispose()
                }
                if (Test-Path $stdout) { Get-Content $stdout | Write-Host }
                if (Test-Path $stderr) { Get-Content $stderr | Write-Host }
                Write-Host '::endgroup::'
            }
        }
        Write-Host "SMOKE_SUMMARY passed=$passed failed=$($failures.Count) standalone=$(@($inventory | Where-Object mode -eq 'standalone').Count)"
        foreach ($failure in $failures) { Write-Host "SMOKE_FAIL $failure" }
        if ($failures.Count -ne 0) { throw "$($failures.Count) standalone smoke projects failed." }
    } finally {
        Remove-Item $logDir -Recurse -Force
    }
} finally {
    Pop-Location
}
