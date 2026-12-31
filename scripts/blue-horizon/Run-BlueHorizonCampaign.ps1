<#
  Flies whole missions without a window and judges them with the independent evaluator.
  Every mission has its own three Runtime and three hydrust-host processes. Finished missions are kept, so a broken campaign goes on where it stopped.
  Every message is recorded with what became of it. -NoMessages leaves them out.
  Example: .\Run-BlueHorizonCampaign.ps1 -Output D:\Campaign -Groups nominal -Seeds 1,2 -Twins Disabled,Shadow
  Another map: -Scenario operation_broken_strait_v1 -Groups own. The group own keeps the events of the map itself.
  Without the vehicles helping each other: -NoAssistance
#>
param(
    [Parameter(Mandatory = $true)][string]$Output,
    [ValidateSet('nominal', 'hard-environment', 'comms-degraded', 'sensor-faults', 'energy-actuator', 'own')][string[]]$Groups = @('nominal', 'hard-environment', 'comms-degraded', 'sensor-faults', 'energy-actuator'),
    [int[]]$Seeds = @(1, 2, 3, 4, 5),
    [ValidateSet('Disabled', 'Shadow', 'PredictiveAdvisory')][string[]]$Twins = @('Disabled', 'Shadow', 'PredictiveAdvisory'),
    [ValidateRange(1, 64)][int]$Parallel = [Math]::Max(1, [int][Math]::Floor([Environment]::ProcessorCount / 4)),
    [double]$RecordHz = 2, [double]$StopAt = 0, [string]$Experiment = 'blue-horizon-campaign',
    [ValidateSet('operation_blue_horizon_v1', 'operation_crosscurrent_v1', 'operation_northern_reefs_v1', 'operation_broken_strait_v1')][string]$Scenario = 'operation_blue_horizon_v1',
    [switch]$AuthorizeNext, [switch]$NoAssistance, [switch]$NoMessages)
. (Join-Path $PSScriptRoot 'BlueHorizon.Common.ps1')
$fleet = Get-BlueHorizonFile 'fleet'
$scenarios = Join-Path (Split-Path $fleet) 'Scenarios\campaign'
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
[void](New-Item -ItemType Directory -Force $Output)
# Two campaigns with different options must not end in one folder: finished missions are kept there.
$choice = '{0} authorize-next={1} assistance={2}' -f $Scenario, [bool]$AuthorizeNext, (-not $NoAssistance)
$note = Join-Path $Output 'campaign-options.txt'
if ((Test-Path -LiteralPath $note) -and (Get-Content -LiteralPath $note -Raw).Trim() -ne $choice) { throw "This folder holds a campaign with other options: $((Get-Content -LiteralPath $note -Raw).Trim())" }
Set-Content -LiteralPath $note $choice -Encoding ASCII
$alone = Join-Path $Output 'no-assistance.json'
if ($NoAssistance) { Set-Content -LiteralPath $alone '{"bh-mavera":{"Fleet:PeerAssistance":"false"},"bh-derun":{"Fleet:PeerAssistance":"false"},"bh-demirag":{"Fleet:PeerAssistance":"false"}}' -Encoding ASCII }
$short = @{ Disabled = 'off'; Shadow = 'shadow'; PredictiveAdvisory = 'predictive' }

$waiting = New-Object System.Collections.Queue
foreach ($seed in $Seeds) { foreach ($group in $Groups) { foreach ($twin in $Twins) {
    $id = '{0}-s{1}-{2}' -f $group, $seed, $short[$twin]
    $folder = Join-Path $Output $id
    if (Test-Path -LiteralPath (Join-Path $folder 'summary.json')) { Write-Host "$id is already there"; continue }
    if (Test-Path -LiteralPath $folder) { $broken = "$folder.unfinished-" + (Get-Date).ToString('yyyyMMddHHmmss', $Invariant); Move-Item -LiteralPath $folder $broken; Write-Host "$id was unfinished; it is kept as $broken" }
    $list = @('run', '--seed', $seed.ToString($Invariant), '--twin', $twin, '--experiment', $Experiment, '--run-id', $id, '--out', $folder, '--record-hz', $RecordHz.ToString($Invariant), '--scenario', (Join-Path (Split-Path $scenarios) "$Scenario.json"))
    if ($group -ne 'own') { $list += '--events', (Join-Path $scenarios "$group.json") }
    if ($NoMessages) { $list += '--no-messages' }
    if ($AuthorizeNext) { $list += '--authorize-next' }
    if ($NoAssistance) { $list += '--settings', $alone }
    if ($StopAt -gt 0) { $list += '--stop-at', $StopAt.ToString($Invariant) }
    $waiting.Enqueue(@{ Id = $id; Folder = $folder; Arguments = (ConvertTo-Argument $list) })
} } }

$total = $waiting.Count; $done = 0; $active = @()
try {
    while ($waiting.Count -or $active) {
        while ($waiting.Count -and $active.Count -lt $Parallel) {
            $job = $waiting.Dequeue()
            $job.Process = Start-Process -FilePath $fleet -ArgumentList $job.Arguments -WindowStyle Hidden -PassThru -RedirectStandardOutput "$($job.Folder).txt" -RedirectStandardError "$($job.Folder).err.txt"
            [void]$job.Process.Handle # Without it Windows PowerShell loses the exit code.
            $active += $job
        }
        Start-Sleep -Milliseconds 500
        $still = @()
        foreach ($job in $active) {
            if (-not $job.Process.HasExited) { $still += $job; continue }
            $done++
            $file = Join-Path $job.Folder 'summary.json'
            $result = if (Test-Path -LiteralPath $file) { (Read-Json $file).TerminalStatus } else { "no summary, exit code $($job.Process.ExitCode)" }
            Write-Host ('[{0}/{1}] {2}: {3}' -f $done, $total, $job.Id, $result)
        }
        $active = $still
    }
}
finally { foreach ($job in $active) { if (-not $job.Process.HasExited) { & (Join-Path $env:SystemRoot 'System32\taskkill.exe') /PID $job.Process.Id /T /F | Out-Null } } }

& $fleet evaluate $Output
if ($LASTEXITCODE -ne 0) { throw 'The evaluation failed' }
Import-Csv -LiteralPath (Join-Path $Output 'evaluation.csv') -Encoding UTF8 | Group-Object TwinMode, Result | Sort-Object Name | Format-Table -AutoSize Count, Name | Out-Host
