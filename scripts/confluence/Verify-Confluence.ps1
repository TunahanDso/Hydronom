<#
  Compares every file of the delivery with 17_MANIFEST\SHA256SUMS. Ends with exit code 1 when a file is missing or changed.
#>
param([string]$Folder)
. (Join-Path $PSScriptRoot 'Confluence.Common.ps1')
$Folder = if ($Folder) { (Resolve-Path -LiteralPath $Folder).ProviderPath } else { Get-DeliveryFolder }
$bad = 0; $count = 0
foreach ($line in [IO.File]::ReadAllLines((Join-Path $Folder '17_MANIFEST\SHA256SUMS'), $Utf8)) {
    if ($line.Length -lt 67) { continue }
    $count++; $path = $line.Substring(66); $file = Join-Path $Folder $path.Replace('/', '\')
    if (-not [IO.File]::Exists($file)) { Write-Host "missing: $path"; $bad++; continue }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() -cne $line.Substring(0, 64)) { Write-Host "changed: $path"; $bad++ }
}
Write-Host "$count files checked, $bad problems"
if ($bad) { exit 1 }
