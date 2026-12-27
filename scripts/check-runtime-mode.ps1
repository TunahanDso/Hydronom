$ErrorActionPreference = 'Stop'

function Invoke-RuntimeRejected {
    param(
        [Parameter(Mandatory)][string]$CaseName,
        [Parameter(Mandatory)][string]$ExpectedErrorPattern
    )
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $dotnet
    $psi.Arguments = 'Hydronom.Runtime.dll'
    $psi.WorkingDirectory = $work
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $psi
    try {
        [void]$process.Start()
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(15000)) {
            try { $process.Kill() } catch {}
            throw "Runtime did not fail closed for '$CaseName'."
        }
        $process.WaitForExit()
        $stdoutText = $stdoutTask.GetAwaiter().GetResult()
        $stderrText = $stderrTask.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 1 -or $stderrText -notmatch $ExpectedErrorPattern) {
            throw "Expected guard failure ($ExpectedErrorPattern) for '$CaseName'; exit=$($process.ExitCode), stderr=$stderrText"
        }
        if ($stdoutText -match 'Hydronom runtime started|\[SRC\]|\[CFG\]') {
            throw "Runtime reached service/bootstrap work for rejected case '$CaseName'."
        }
    }
    finally {
        if (-not $process.HasExited) {
            try { $process.Kill(); $process.WaitForExit() } catch {}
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

    # Single-owner config integrity: appsettings.json must not duplicate top-level sections owned by Configs/*.json.
    $settings = Get-Content -Raw (Join-Path $work 'appsettings.json') | ConvertFrom-Json
    if ($null -ne $settings.Simulation) { throw 'Simulation mode must have one configuration owner.' }
    $settingsKeys = @($settings.PSObject.Properties.Name)
    foreach ($cfgFile in (Get-ChildItem (Join-Path $work 'Configs') -Filter '*.json' -File | Where-Object { $_.Name -notlike 'zz-*' -and $_.Name -notin @('actuators.discovered.json', 'thrusters.geometry.json') })) {
        $cfgObj = Get-Content -Raw $cfgFile.FullName | ConvertFrom-Json
        foreach ($key in $cfgObj.PSObject.Properties.Name) {
            if ($settingsKeys -contains $key) {
                throw "Duplicate configuration section '$key' in appsettings.json and Configs/$($cfgFile.Name)."
            }
        }
    }

    # Verify default runtime/profile/scenario vehicleId and LiDAR consistency.
    $runtimeCfg = Get-Content -Raw (Join-Path $work 'Configs/runtime.json') | ConvertFrom-Json
    if ($runtimeCfg.Runtime.TelemetrySummary.VehicleId -ne $settings.VehicleProfile.VehicleId) {
        throw "Default TelemetrySummary:VehicleId must match VehicleProfile:VehicleId."
    }
    if ($runtimeCfg.Runtime.TelemetrySummary.EnableLidar -ne $true) {
        throw "Default TelemetrySummary:EnableLidar must be enabled consistently."
    }

    # Mode rejection checks
    $originalSim = Get-Content -Raw $configFile
    foreach ($mode in @('Real', 'Hybrid', 'Replay', 'Smi', '')) {
        $config.Simulation.Mode = $mode
        $config | ConvertTo-Json -Depth 100 | Set-Content $configFile -Encoding utf8
        Invoke-RuntimeRejected -CaseName "mode=$mode" -ExpectedErrorPattern 'Unsupported Simulation:Mode'
    }
    $config.Simulation.PSObject.Properties.Remove('Mode')
    $config | ConvertTo-Json -Depth 100 | Set-Content $configFile -Encoding utf8
    Invoke-RuntimeRejected -CaseName 'mode=(missing)' -ExpectedErrorPattern 'Unsupported Simulation:Mode'
    $originalSim | Set-Content $configFile -Encoding utf8

    # Startup validation of invalid physics, runtime, sensor source and conflicting vehicle identity (HYD-F01-03)
    $overrideFile = Join-Path $work 'Configs/zz-invalid-check.json'
    $invalidCases = @(
        @{ Name = 'negative MassKg'; Pattern = 'Physics:MassKg'; Body = @{ Physics = @{ MassKg = -5.0 } } },
        @{ Name = 'zero Inertia.Iz'; Pattern = 'Physics:Inertia:Iz'; Body = @{ Physics = @{ Inertia = @{ Iz = 0.0 } } } },
        @{ Name = 'negative Drag'; Pattern = 'Physics:Drag:Linear:X'; Body = @{ Physics = @{ Drag = @{ Linear = @{ X = -1.0 } } } } },
        @{ Name = 'zero TickMs'; Pattern = 'Runtime:TickMs'; Body = @{ Runtime = @{ TickMs = 0 } } },
        @{ Name = 'bad SensorSource'; Pattern = 'Unsupported SensorSource:Type'; Body = @{ SensorSource = @{ Type = 'SerialMagic' } } },
        @{ Name = 'conflicting VehicleId'; Pattern = 'Conflicting VehicleId'; Body = @{ VehicleProfile = @{ Enabled = $true; VehicleId = 'veh-a' }; ScenarioRuntime = @{ Enabled = $true; VehicleId = 'veh-b' } } }
    )
    foreach ($case in $invalidCases) {
        $case.Body | ConvertTo-Json -Depth 10 | Set-Content $overrideFile -Encoding utf8
        Invoke-RuntimeRejected -CaseName $case.Name -ExpectedErrorPattern $case.Pattern
    }
    Remove-Item $overrideFile -Force

    Write-Host 'PASS: Runtime rejects unsupported modes, duplicate config owners, invalid physics/runtime options and conflicting identities before startup.'
}
finally {
    Remove-Item -Recurse -Force $work
}
