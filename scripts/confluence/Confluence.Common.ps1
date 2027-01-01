# Shared by the Confluence tools. ASCII only, because Windows PowerShell 5.1 reads files without a byte order mark in the local code page.
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$Utf8 = New-Object System.Text.UTF8Encoding $false

function Get-DeliveryFolder { [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')) }

function Get-ConfluenceFile([string]$Name) {
    # The delivery keeps the program in 01_STUDIO, the package has the tools in its own folder, a checkout has the built projects.
    $places = switch ($Name) {
        'studio' { '..\01_STUDIO\Hydronom.Studio.exe', '..\Hydronom.Studio.exe', '..\..\src\Hydronom.Studio\bin\Release\net8.0\Hydronom.Studio.exe' }
        'fleet' { '..\01_STUDIO\fleet\Hydronom.FleetSim.exe', '..\fleet\Hydronom.FleetSim.exe', '..\..\src\Hydronom.FleetSim\bin\Release\net8.0\Hydronom.FleetSim.exe' }
    }
    foreach ($place in $places) { $file = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot $place)); if (Test-Path -LiteralPath $file) { return $file } }
    throw "The program '$Name' was not found near $PSScriptRoot."
}

function ConvertTo-Argument([string[]]$Values) {
    # Start-Process of Windows PowerShell joins arguments without quotes. A backslash before a closing quote would escape it.
    ($Values | ForEach-Object { if ($_ -match '[\s"]' -or $_ -eq '') { '"' + ($_ -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"' } else { $_ } }) -join ' '
}

function Read-Json([string]$File) { [IO.File]::ReadAllText($File, $Utf8) | ConvertFrom-Json }
