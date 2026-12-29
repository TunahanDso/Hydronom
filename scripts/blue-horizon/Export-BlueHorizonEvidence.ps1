<#
  Lists every file of an evidence folder in EVIDENCE_MANIFEST.json with its SHA-256, source commit, run, scenario, time and method.
  -Records copies recorded runs (a run folder or a folder of runs) into 05_Telemetry first. Nothing that exists is replaced.
#>
param([string]$Folder = $PSScriptRoot, [string[]]$Records = @())
. (Join-Path $PSScriptRoot 'BlueHorizon.Common.ps1')
$Folder = (Resolve-Path -LiteralPath $Folder).ProviderPath.TrimEnd('\')
foreach ($name in '03_Screenshots', '04_Videos', '05_Telemetry', '06_Experiments', '07_Performance', '08_Replays', '09_Reports', '10_FailureCases', '11_SourceManifest') { [void](New-Item -ItemType Directory -Force (Join-Path $Folder $name)) }
foreach ($record in $Records) {
    $source = (Resolve-Path -LiteralPath $record).ProviderPath.TrimEnd('\')
    $target = Join-Path (Join-Path $Folder '05_Telemetry') (Split-Path $source -Leaf)
    if (Test-Path -LiteralPath $target) { throw "$target already exists" }
    Copy-Item -LiteralPath $source $target -Recurse
}

function Get-Value($Object, [string]$Name) { if ($null -ne $Object -and $Object.PSObject.Properties[$Name]) { $Object.$Name } }
$methods = [ordered]@{ '01_Application' = 'Release build of the source commit'; '02_Scenarios' = 'Scenario input'; '03_Screenshots' = 'Studio screen drawn from a record'; '04_Videos' = 'Studio film, H.264'
    '05_Telemetry' = 'Record of Hydronom.FleetSim'; '06_Experiments' = 'Calculated from the records'; '07_Performance' = 'Measured during a run'; '08_Replays' = 'Record of Hydronom.FleetSim'; '09_Reports' = 'Report'; '10_FailureCases' = 'Record of Hydronom.FleetSim'; '11_SourceManifest' = 'Source state' }
$runs = @{}; $captures = @{}
function Find-Run([string]$Start) {
    # The run manifest of the nearest folder above the file.
    $seen = @(); $at = $Start; $found = $null
    while ($at.Length -ge $Folder.Length) {
        if ($runs.ContainsKey($at)) { $found = $runs[$at]; break }
        $seen += $at
        $file = Join-Path $at 'manifest.json'
        if (Test-Path -LiteralPath $file) { $m = Read-Json $file; if (Get-Value $m 'RunId') { $found = $m; break } }
        $at = Split-Path $at
    }
    foreach ($s in $seen) { $runs[$s] = $found }
    $found
}
$all = @(Get-ChildItem -LiteralPath $Folder -Recurse -File -Force | Where-Object { $_.Name -cne 'EVIDENCE_MANIFEST.json' } | Sort-Object FullName)
foreach ($index in $all | Where-Object { $_.Name -ceq 'captures.jsonl' }) {
    foreach ($line in [IO.File]::ReadAllLines($index.FullName, $Utf8)) { if ($line) { $c = $line | ConvertFrom-Json; $captures[(Join-Path $index.DirectoryName $c.File)] = $c } }
}
$readme = Join-Path $Folder '01_Application\README.txt'
$program = if ((Test-Path -LiteralPath $readme) -and ([IO.File]::ReadAllText($readme) -cmatch 'commit ([0-9a-f]{40})')) { $Matches[1] }
$sha = [Security.Cryptography.SHA256]::Create()
$count = 0
$entries = foreach ($file in $all) {
    if (++$count % 200 -eq 0) { Write-Progress -Activity 'Evidence manifest' -Status $file.Name -PercentComplete (100 * $count / $all.Count) }
    $relative = $file.FullName.Substring($Folder.Length + 1)
    $area = $relative.Split('\')[0]
    $stream = [IO.File]::OpenRead($file.FullName)
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() } finally { $stream.Dispose() }
    $capture = $captures[$file.FullName]
    $run = if ($capture) { $capture } elseif ($area -cne '01_Application') { Find-Run $file.DirectoryName }
    $commit = if ($capture) { Get-Value $capture 'SourceCommit' } elseif ($run) { Get-Value $run 'GitCommit' } elseif ($area -ceq '01_Application') { $program }
    $method = if ($capture) { $capture.Method } elseif ($methods.Contains($area)) { $methods[$area] } else { 'Tool or index of the delivery' }
    [ordered]@{ path = $relative.Replace('\', '/'); bytes = $file.Length; sha256 = $hash; sourceCommit = $commit; runId = Get-Value $run 'RunId'; scenarioId = Get-Value $run 'ScenarioId'; createdUtc = $file.LastWriteTimeUtc.ToString('o', $Invariant); method = $method }
}
$lines = foreach ($entry in $entries) { '    ' + (New-Object psobject -Property $entry | Select-Object @($entry.Keys) | ConvertTo-Json -Compress) }
$head = '{0}  "schema": "hydronom.blue-horizon.evidence/1",{0}  "createdUtc": "{1}",{0}  "files": [{0}' -f "`n", [DateTime]::UtcNow.ToString('o', $Invariant)
[IO.File]::WriteAllText((Join-Path $Folder 'EVIDENCE_MANIFEST.json'), '{' + $head + ($lines -join ",`n") + "`n  ]`n}`n", $Utf8)
Write-Host ('{0} files, {1:N1} GB' -f $all.Count, (($all | Measure-Object Length -Sum).Sum / 1GB))
