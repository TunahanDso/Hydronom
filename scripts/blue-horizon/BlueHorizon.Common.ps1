# Shared by the Blue Horizon tools. ASCII only, because Windows PowerShell 5.1 reads files without a byte order mark in the local code page.
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$Invariant = [Globalization.CultureInfo]::InvariantCulture
$Utf8 = New-Object System.Text.UTF8Encoding $false

function Get-BlueHorizonFile([string]$Name) {
    # The delivery folder keeps the program in 01_Application; in the package the tools are in its Tools folder; a checkout has the built projects.
    $places = switch ($Name) {
        'studio' { '01_Application\Hydronom.Studio.exe', '..\Hydronom.Studio.exe', '..\..\src\Hydronom.Studio\bin\Release\net8.0\Hydronom.Studio.exe' }
        'fleet' { '01_Application\fleet\Hydronom.FleetSim.exe', '..\fleet\Hydronom.FleetSim.exe', '..\..\src\Hydronom.FleetSim\bin\Release\net8.0\Hydronom.FleetSim.exe' }
    }
    foreach ($place in $places) {
        $file = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot $place))
        if (Test-Path -LiteralPath $file) { return $file }
    }
    throw "The program '$Name' was not found near $PSScriptRoot. Build the Release configuration or use the delivery folder."
}

function ConvertTo-Argument([string[]]$Values) {
    # Start-Process of Windows PowerShell joins arguments without quotes. A backslash before a closing quote would escape it.
    ($Values | ForEach-Object { if ($_ -match '[\s"]' -or $_ -eq '') { '"' + ($_ -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"' } else { $_ } }) -join ' '
}

function Read-Json([string]$File) { [IO.File]::ReadAllText($File, $Utf8) | ConvertFrom-Json }

function Get-StudioProcess([string]$Program) {
    Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($Program)) -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and [string]::Equals($_.Path, $Program, [StringComparison]::OrdinalIgnoreCase) }
}
