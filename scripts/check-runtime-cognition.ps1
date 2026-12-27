$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'src/Hydronom.Runtime/bin/Release/net8.0'
if (-not (Test-Path (Join-Path $output 'Hydronom.Runtime.dll'))) { throw 'Build Runtime in Release first.' }
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("hydronom-cognition-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
$process = $null
try {
    Copy-Item -Path (Join-Path $output '*') -Destination $work -Recurse -Force
    # A dedicated loopback port, no sensor transport, no scenario or physical hardware.
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
    $listener.Stop()
    $config = @{
        Simulation = @{ Mode = 'Sim'; AllowExternalPoseOverride = $false }
        SensorSource = @{ Type = 'None'; PreferExternal = $false }
        VehicleProfile = @{ Enabled = $false }
        ScenarioRuntime = @{ Enabled = $false }
        MotorController = @{ Type = 'Mock' }
        AI = @{ Provider = 'disabled' }
        Control = @{ CommandServer = @{ Host = '127.0.0.1'; Port = $port } }
        Runtime = @{ TickMs = 25; UseSyntheticStateWhenNoExternal = $true; Cognition = @{ Enabled = $true }; TelemetrySummary = @{ Enabled = $false } }
    }
    $config | ConvertTo-Json -Depth 10 | Set-Content (Join-Path $work 'Configs/zz-cognition-ci.json') -Encoding utf8
    $stdout = Join-Path $work 'stdout.log'
    $stderr = Join-Path $work 'stderr.log'
    $process = Start-Process -FilePath $dotnet -ArgumentList 'Hydronom.Runtime.dll' -WorkingDirectory $work -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru -NoNewWindow
    # Touch Handle so Windows PowerShell 5.1 populates ExitCode reliably if the process exits early.
    $null = $process.Handle
    $matched = $false
    for ($i = 0; $i -lt 40; $i++) {
        if ($process.HasExited) { throw "Runtime exited before cognition evaluation (exit=$($process.ExitCode)): $(Get-Content -Raw $stderr)" }
        $lines = @(Get-Content $stdout -ErrorAction SilentlyContinue)
        $line = $lines | Where-Object { $_ -match '^\[COGNITION\] session=.*paired=[1-9][0-9]* .*failed=False' } | Select-Object -Last 1
        if ($line) { Write-Host $line; $matched = $true; break }
        Start-Sleep -Milliseconds 250
    }
    if (-not $matched) {
        Get-Content $stdout -Tail 30 | Write-Host
        Get-Content $stderr -Tail 30 | Write-Host
        throw 'Real simulation loop did not produce a matched cognition evaluation.'
    }
    Write-Host 'PASS: real simulation Runtime produced matched shadow motion evaluation with language model disabled.'
}
finally {
    if ($null -ne $process) {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force; $process.WaitForExit() }
        $process.Dispose()
    }
    Remove-Item -Recurse -Force $work
}
