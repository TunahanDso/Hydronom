<#
  Checks an evidence folder: every file against EVIDENCE_MANIFEST.json, and every recorded campaign against a new run of the independent evaluator.
  Ends with exit code 1 when anything differs.
#>
param([string]$Folder = $PSScriptRoot, [switch]$SkipEvaluation)
. (Join-Path $PSScriptRoot 'BlueHorizon.Common.ps1')
$Folder = (Resolve-Path -LiteralPath $Folder).ProviderPath.TrimEnd('\')
$problems = New-Object System.Collections.Generic.List[string]
# The manifest can be larger than ConvertFrom-Json of Windows PowerShell accepts.
Add-Type -AssemblyName System.Web.Extensions
$json = New-Object System.Web.Script.Serialization.JavaScriptSerializer -Property @{ MaxJsonLength = [int]::MaxValue }
$manifest = $json.DeserializeObject([IO.File]::ReadAllText((Join-Path $Folder 'EVIDENCE_MANIFEST.json'), $Utf8))
$known = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
$sha = [Security.Cryptography.SHA256]::Create()
foreach ($entry in $manifest['files']) {
    $file = Join-Path $Folder $entry['path'].Replace('/', '\')
    [void]$known.Add($file)
    if (-not (Test-Path -LiteralPath $file)) { $problems.Add("missing: $($entry['path'])"); continue }
    $stream = [IO.File]::OpenRead($file)
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() } finally { $stream.Dispose() }
    if ($hash -cne $entry['sha256']) { $problems.Add("changed: $($entry['path'])") }
}
foreach ($file in Get-ChildItem -LiteralPath $Folder -Recurse -File -Force) { if ($file.Name -cne 'EVIDENCE_MANIFEST.json' -and -not $known.Contains($file.FullName)) { $problems.Add("not listed: $($file.FullName.Substring($Folder.Length + 1))") } }
Write-Host "$($manifest['files'].Count) files checked"

if (-not $SkipEvaluation) {
    $fleet = Get-BlueHorizonFile 'fleet'
    foreach ($old in Get-ChildItem -LiteralPath (Join-Path $Folder '05_Telemetry') -Recurse -Filter evaluation.csv) {
        $new = [IO.Path]::GetTempFileName()
        try {
            & $fleet evaluate $old.DirectoryName --out $new | Out-Null
            if ($LASTEXITCODE -ne 0) { $problems.Add("cannot be evaluated: $($old.DirectoryName)"); continue }
            $difference = @(Compare-Object ([IO.File]::ReadAllLines($old.FullName)) ([IO.File]::ReadAllLines($new)))
            if ($difference) { $problems.Add("another evaluation: $($old.FullName.Substring($Folder.Length + 1)), $($difference.Count) lines") }
            else { Write-Host "$($old.FullName.Substring($Folder.Length + 1)): the evaluator gives the same result again" }
        }
        finally { Remove-Item -LiteralPath $new }
    }
}
if ($problems.Count) { $problems | Select-Object -First 50 | ForEach-Object { Write-Host "PROBLEM $_" }; Write-Host "$($problems.Count) problems"; exit 1 }
Write-Host 'The evidence is complete and unchanged.'
