$ErrorActionPreference = 'Stop'

function Assert-ModeRejected {
    param([AllowEmptyString()][string]$Mode)
    $stdout = Join-Path $work 'stdout.log'
    $stderr = Join-Path $work 'stderr.log'
    $process = Start-Process -FilePath $dotnet -ArgumentList 'Hydronom.Runtime.dll' -WorkingDirectory $work -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
    try {
        if (-not $process.WaitForExit(15000)) { throw "Runtime did not fail closed for '$Mode'." }
        $errorText = Get-Content -Raw $stderr
        if ($process.ExitCode -ne 1 -or $errorText -notmatch 'Unsupported Simulation:Mode') {
            throw "Expected mode guard failure for '$Mode'; exit=$($process.ExitCode), stderr=$errorText"
        }
        if ((Get-Content -Raw $stdout) -match 'Hydronom runtime started|\[SRC\]|\[CFG\]') {
            throw "Runtime reached service/bootstrap work for rejected mode '$Mode'."
        }
    }
    finally {
        if (-not $process.HasExited) {
            Stop-Process -Id $process.Id -Force
            $process.WaitForExit()
        }
        $process.Dispose()
    }
}

$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'src/Hydronom.Runtime/bin/Release/net8.0'
if (-not (Test-Path (Join-Path $output 'Hydronom.Runtime.dll'))) { throw 'Build Runtime in Release first.' }
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("hydronom-runtime-mode-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    Copy-Item -Path (Join-Path $output '*') -Destination $work -Recurse -Force
    $configFile = Join-Path $work 'Configs/simulation.json'
    $config = Get-Content -Raw $configFile | ConvertFrom-Json
    if ($config.Simulation.Mode -cne 'Sim') { throw 'Default must explicitly select Sim.' }
    if ($config.Simulation.AllowExternalPoseOverride -ne $false) { throw 'External pose must be opt-in.' }
    $settings = Get-Content -Raw (Join-Path $work 'appsettings.json') | ConvertFrom-Json
    if ($null -ne $settings.Simulation) { throw 'Simulation mode must have one configuration owner.' }
    foreach ($mode in @('Real', 'Hybrid', 'Replay', 'Smi', '')) {
        $config.Simulation.Mode = $mode
        $config | ConvertTo-Json -Depth 100 | Set-Content $configFile -Encoding utf8
        Assert-ModeRejected -Mode $mode
    }
    $config.Simulation.PSObject.Properties.Remove('Mode')
    $config | ConvertTo-Json -Depth 100 | Set-Content $configFile -Encoding utf8
    Assert-ModeRejected -Mode '(missing)'
    Write-Host 'PASS: Runtime rejects unsupported and missing execution modes before startup.'
}
finally {
    Remove-Item -Recurse -Force $work
}
