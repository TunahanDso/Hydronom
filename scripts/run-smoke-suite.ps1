# Cross-platform software smoke acceptance (Windows PowerShell 5.1, PowerShell 7+, Linux).
# Run from repository root after Release build.
# The explicit inventory makes new test projects fail CI until classified.
[CmdletBinding()]
param(
    [ValidateRange(10, 600)][int]$TimeoutSeconds = 120,
    [string]$Configuration = 'Release',
    [string]$Filter = '',
    [string]$LogDirectory = '',
    [string]$ReportJsonPath = ''
)
$ErrorActionPreference = 'Stop'

function Get-RelativeRepoPath {
    param(
        [Parameter(Mandatory)][string]$BasePath,
        [Parameter(Mandatory)][string]$FullPath
    )
    $normalizedBase = $BasePath.TrimEnd('\', '/')
    $prefix = $normalizedBase + [IO.Path]::DirectorySeparatorChar
    if ($FullPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        return $FullPath.Substring($prefix.Length).Replace('\', '/')
    }
    $baseUri = New-Object System.Uri($prefix)
    $fullUri = New-Object System.Uri($FullPath)
    return [Uri]::UnescapeDataString($baseUri.MakeRelativeUri($fullUri).ToString()).Replace('\', '/')
}

function Stop-ProcessTreeSafe {
    param([Parameter(Mandatory)][System.Diagnostics.Process]$Process)
    if ($Process.HasExited) { return }
    try {
        if ($PSVersionTable.PSVersion.Major -ge 7) {
            $Process.Kill($true)
        } elseif ($env:OS -eq 'Windows_NT') {
            & taskkill /PID $($Process.Id) /T /F 2>$null | Out-Null
            if (-not $Process.HasExited) { $Process.Kill() }
        } else {
            $Process.Kill()
        }
    } catch {
        try { if (-not $Process.HasExited) { $Process.Kill() } } catch {}
    }
    try { $Process.WaitForExit(5000) | Out-Null } catch {}
}

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

Push-Location $repo
try {
    $parsedInventory = Get-Content (Join-Path $PSScriptRoot 'smoke-inventory.json') -Raw | ConvertFrom-Json
    $inventory = @($parsedInventory | ForEach-Object { $_ })
    $actual = @(Get-ChildItem tests -Recurse -Filter '*.csproj' -File |
        ForEach-Object { Get-RelativeRepoPath -BasePath $repo -FullPath $_.FullName } |
        Sort-Object)
    $declared = @($inventory | ForEach-Object { $_.project } | Sort-Object)
    if ($actual.Count -ne $declared.Count -or @(Compare-Object $actual $declared).Count -ne 0) {
        throw 'Smoke inventory differs from tracked test project layout.'
    }
    if (@($inventory | Where-Object { $_.mode -notin @('standalone', 'gateway', 'hardware', 'replay', 'xunit') -or
        [string]::IsNullOrWhiteSpace($_.reason) }).Count -ne 0) {
        throw 'Invalid smoke inventory entry.'
    }

    $keepLogs = -not [string]::IsNullOrWhiteSpace($LogDirectory)
    $logDir = if ($keepLogs) {
        if (-not (Test-Path $LogDirectory)) { New-Item -ItemType Directory -Path $LogDirectory -Force | Out-Null }
        (Resolve-Path $LogDirectory).Path
    } else {
        $tmp = Join-Path ([IO.Path]::GetTempPath()) ("hydronom-smoke-" + [Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $tmp | Out-Null
        $tmp
    }

    $failures = [System.Collections.Generic.List[string]]::new()
    $records = [System.Collections.Generic.List[object]]::new()
    $passed = 0
    $standaloneExecuted = 0

    try {
        foreach ($entry in $inventory) {
            $name = [IO.Path]::GetFileNameWithoutExtension($entry.project)
            if (-not [string]::IsNullOrWhiteSpace($Filter) -and ($name -notlike $Filter)) {
                continue
            }

            if ($entry.mode -ne 'standalone') {
                Write-Host "DEFERRED [$($entry.mode)] $($entry.project): $($entry.reason)"
                $records.Add([pscustomobject]@{
                    name = $name
                    project = $entry.project
                    mode = $entry.mode
                    status = "DEFERRED[$($entry.mode)]"
                    exitCode = $null
                    durationSeconds = 0.0
                    stdoutBytes = 0
                    stderrBytes = 0
                    stdoutFile = $null
                    stderrFile = $null
                })
                continue
            }

            $standaloneExecuted++
            $stdoutFile = Join-Path $logDir "$name.stdout.log"
            $stderrFile = Join-Path $logDir "$name.stderr.log"

            Write-Host "::group::$name"
            $psi = New-Object System.Diagnostics.ProcessStartInfo
            $psi.FileName = $dotnet
            $psi.Arguments = "run --no-build -c $Configuration --project `"$($entry.project)`""
            $psi.WorkingDirectory = $repo
            $psi.UseShellExecute = $false
            $psi.CreateNoWindow = $true
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $psi.StandardOutputEncoding = $utf8NoBom
            $psi.StandardErrorEncoding = $utf8NoBom

            $process = $null
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $stdoutText = ''
            $stderrText = ''
            $exitCode = $null
            $status = 'FAIL'

            try {
                $process = New-Object System.Diagnostics.Process
                $process.StartInfo = $psi
                if (-not $process.Start()) {
                    throw "Failed to start dotnet process for $name."
                }

                $stdoutTask = $process.StandardOutput.ReadToEndAsync()
                $stderrTask = $process.StandardError.ReadToEndAsync()

                if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
                    Stop-ProcessTreeSafe -Process $process
                    $status = 'TIMEOUT'
                    $failures.Add("$name (timeout after ${TimeoutSeconds}s)")
                } else {
                    # Parameterless WaitForExit ensures ExitCode and redirected streams are fully flushed on PS 5.1 & PS 7.
                    $process.WaitForExit()
                    $exitCode = $process.ExitCode
                    if ($null -eq $exitCode) {
                        $status = 'FAIL(null exit)'
                        $failures.Add("$name (null exit code)")
                    } elseif ($exitCode -ne 0) {
                        $status = "FAIL(exit $exitCode)"
                        $failures.Add("$name (exit $exitCode)")
                    } else {
                        $status = 'PASS'
                        $passed++
                    }
                }

                $stdoutText = $stdoutTask.GetAwaiter().GetResult()
                $stderrText = $stderrTask.GetAwaiter().GetResult()
            } catch {
                $status = "FAIL($($_.Exception.Message))"
                $failures.Add("$name ($($_.Exception.Message))")
            } finally {
                $sw.Stop()
                if ($null -ne $process) {
                    Stop-ProcessTreeSafe -Process $process
                    $process.Dispose()
                }
                [IO.File]::WriteAllText($stdoutFile, $stdoutText, $utf8NoBom)
                [IO.File]::WriteAllText($stderrFile, $stderrText, $utf8NoBom)

                if (-not [string]::IsNullOrEmpty($stdoutText)) { Write-Host $stdoutText }
                if (-not [string]::IsNullOrEmpty($stderrText)) { Write-Host $stderrText }

                $durationSec = [math]::Round($sw.Elapsed.TotalSeconds, 3)
                if ($status -eq 'PASS') {
                    Write-Host "SMOKE_PASS $name exit=$exitCode duration=${durationSec}s"
                } else {
                    Write-Host "SMOKE_FAIL $name status=$status exit=$exitCode duration=${durationSec}s"
                }
                Write-Host '::endgroup::'

                $records.Add([pscustomobject]@{
                    name = $name
                    project = $entry.project
                    mode = $entry.mode
                    status = $status
                    exitCode = $exitCode
                    durationSeconds = $durationSec
                    stdoutBytes = $utf8NoBom.GetByteCount($stdoutText)
                    stderrBytes = $utf8NoBom.GetByteCount($stderrText)
                    stdoutFile = if ($keepLogs) { $stdoutFile } else { $null }
                    stderrFile = if ($keepLogs) { $stderrFile } else { $null }
                })
            }
        }

        if (-not [string]::IsNullOrWhiteSpace($ReportJsonPath)) {
            $reportParent = Split-Path -Parent $ReportJsonPath
            if (-not [string]::IsNullOrWhiteSpace($reportParent) -and -not (Test-Path $reportParent)) {
                New-Item -ItemType Directory -Path $reportParent -Force | Out-Null
            }
            $reportObj = [pscustomobject]@{
                timestampUtc = (Get-Date).ToUniversalTime().ToString('o')
                powershellVersion = $PSVersionTable.PSVersion.ToString()
                configuration = $Configuration
                filter = $Filter
                passed = $passed
                failed = $failures.Count
                standalone = $standaloneExecuted
                results = $records
            }
            [IO.File]::WriteAllText($ReportJsonPath, ($reportObj | ConvertTo-Json -Depth 6), $utf8NoBom)
        }

        $records | Select-Object name, status, exitCode, durationSeconds | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
        Write-Host "SMOKE_SUMMARY passed=$passed failed=$($failures.Count) standalone=$standaloneExecuted"
        foreach ($failure in $failures) { Write-Host "SMOKE_FAIL $failure" }
        if ($failures.Count -ne 0) {
            throw "$($failures.Count) standalone smoke projects failed."
        }
    } finally {
        if (-not $keepLogs -and (Test-Path $logDir)) {
            Remove-Item $logDir -Recurse -Force
        }
    }
} finally {
    Pop-Location
}
