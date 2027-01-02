<#
  Builds a stand-alone Studio for Windows x64: Studio, Runtime, hydrust-host, fleet simulator with the Blue Horizon operation, renderer, video worker, vehicle packages, sample projects and licences.
  The result needs no .NET, no Rust and no source checkout. FFmpeg is not included; Studio asks for it before an MP4 export.
#>
param([string]$Output = (Join-Path $PSScriptRoot '..\publish\HydronomStudio-win-x64'), [switch]$Zip)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw "$Output already exists. Remove it or choose another -Output." }

function Invoke-Tool([string]$Name, [string[]]$Arguments, [string]$Folder = $repo) {
    Push-Location -LiteralPath $Folder
    try { & $Name @Arguments | Out-Host; if ($LASTEXITCODE -ne 0) { throw "$Name $($Arguments[0]) failed ($LASTEXITCODE)" } }
    finally { Pop-Location }
}

# Both workspaces link the C runtime statically. Panic messages name source files: the home folder of the builder must not stand in a package.
$flags = $env:CARGO_ENCODED_RUSTFLAGS
try {
    $env:CARGO_ENCODED_RUSTFLAGS = '-C', 'target-feature=+crt-static', "--remap-path-prefix=$HOME=home" -join [char]0x1f
    Invoke-Tool cargo @('build', '--locked', '--release') (Join-Path $repo 'visualization')
    Invoke-Tool cargo @('build', '--locked', '--release', '-p', 'hydrust-host') (Join-Path $repo 'hydrust')
} finally { $env:CARGO_ENCODED_RUSTFLAGS = $flags }
$publish = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:DebugType=none', '-p:DebugSymbols=false', '-p:SatelliteResourceLanguages=en', '--nologo', '-v', 'quiet')
Invoke-Tool dotnet (@('publish', 'src/Hydronom.Studio', '-o', $Output) + $publish)
Invoke-Tool dotnet (@('publish', 'src/Hydronom.Runtime', '-o', (Join-Path $Output 'sil')) + $publish)
Invoke-Tool dotnet (@('publish', 'src/Hydronom.FleetSim', '-o', (Join-Path $Output 'fleet')) + $publish)
foreach ($file in 'hydronom_viz_ffi.dll', 'hydronom-viz-worker.exe') { Copy-Item -LiteralPath (Join-Path $repo "visualization\target\release\$file") $Output }
Copy-Item -LiteralPath (Join-Path $repo 'hydrust\target\release\hydrust-host.exe') (Join-Path $Output 'sil')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'blue-horizon') (Join-Path $Output 'Tools') -Recurse

# ---- Licences of everything that is redistributed ----------------------------------------------------------------
$licences = (New-Item -ItemType Directory (Join-Path $Output 'Licenses')).FullName
$rows = New-Object System.Collections.Generic.List[string]
$verified = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot 'licences\index.json') | ConvertFrom-Json
# Upper case without a culture: a Turkish Windows does not match I with i.
function Add-Notice([string]$Name, [string]$Version, [string]$Licence, [string]$Folder) {
    if (-not $Licence) { $Licence = 'see the files of the package' }
    $source = ''
    $texts = @(Get-ChildItem -LiteralPath $Folder -File | Where-Object { $_.Name.ToUpperInvariant() -cmatch '^(LICEN[SC]E|COPYING|NOTICE|THIRD-PARTY|COPYRIGHT)' })
    if (-not $texts) {
        $known = $verified."$Name-$Version"
        if (-not $known) { throw "$Name $Version ships no licence text. Check its source and add the text to scripts\licences." }
        $texts = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot "licences\$($known.folder)") -File)
        $source = " (text from $($known.source))"
    }
    $rows.Add(('{0} {1}: {2}{3}' -f $Name, $Version, $Licence, $source))
    $target = New-Item -ItemType Directory -Force (Join-Path $licences "$Name-$Version")
    $texts | Copy-Item -Destination $target.FullName
}
$packages = @{}
foreach ($project in 'Hydronom.Studio', 'Hydronom.Runtime', 'Hydronom.FleetSim') {
    $assets = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $repo "src\$project\obj\project.assets.json") | ConvertFrom-Json
    $cache = @($assets.packageFolders.PSObject.Properties.Name)
    foreach ($entry in $assets.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'package' -and $_.Name -cnotmatch '^runtime\.(?!win)(?!native)|NativeAssets\.(Linux|macOS|WebAssembly)' }) {
        $packages[$entry.Name] = $cache | ForEach-Object { Join-Path $_ $entry.Value.path } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }
    $pack = 'microsoft.netcore.app.runtime.win-x64'
    $version = (Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $Output 'Hydronom.Studio.runtimeconfig.json') | ConvertFrom-Json).runtimeOptions.includedFrameworks[0].version
    $packages["$pack/$version"] = $cache | ForEach-Object { Join-Path $_ "$pack\$version" } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
foreach ($key in $packages.Keys | Sort-Object) {
    if (-not $packages[$key]) { throw "The files of $key are missing" }
    $nuspec = [xml](Get-Content -Raw -Encoding UTF8 -LiteralPath (Get-ChildItem -LiteralPath $packages[$key] -Filter *.nuspec | Select-Object -First 1).FullName)
    $node = $nuspec.package.metadata.license
    $licence = if ($node) { if ($node.type -eq 'expression') { $node.'#text' } } elseif ($nuspec.package.metadata.licenseUrl) { $nuspec.package.metadata.licenseUrl }
    Add-Notice ($key -split '/')[0] ($key -split '/')[1] $licence $packages[$key]
}
$console = [Console]::OutputEncoding
Push-Location -LiteralPath (Join-Path $repo 'visualization')
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false; $cargo = (& cargo metadata --format-version 1 --locked --filter-platform x86_64-pc-windows-msvc) -join "`n"; if ($LASTEXITCODE -ne 0) { throw 'cargo metadata failed' } } finally { [Console]::OutputEncoding = $console; Pop-Location }
# The JSON is larger than ConvertFrom-Json of Windows PowerShell accepts.
Add-Type -AssemblyName System.Web.Extensions
$json = New-Object System.Web.Script.Serialization.JavaScriptSerializer -Property @{ MaxJsonLength = [int]::MaxValue; RecursionLimit = 1000 }
$crates = $json.DeserializeObject($cargo)['packages'] | Where-Object { $_['source'] } | Sort-Object { $_['name'] }
foreach ($crate in $crates) { Add-Notice $crate['name'] $crate['version'] $crate['license'] (Split-Path $crate['manifest_path']) }

$commit = (& git -C $repo rev-parse HEAD); $changed = [bool](& git -C $repo status --porcelain)
$notice = @('Hydronom Studio contains the following third-party software. The licence texts of each are in the folder of its name.', '') + $rows
$utf8 = New-Object System.Text.UTF8Encoding $false
[IO.File]::WriteAllLines((Join-Path $licences 'THIRD-PARTY.txt'), [string[]]$notice, $utf8)
[IO.File]::WriteAllText((Join-Path $Output 'README.txt'), @"
Hydronom Studio for Windows x64
Source: commit $commit$(if ($changed) { ' with local changes' })

Start Hydronom.Studio.exe. Nothing has to be installed. A graphics driver with Vulkan or Direct3D 12 is needed for the 3D view.
Projects, recordings, vehicles and videos are kept in Documents\Hydronom Studio, never in this folder.
Operation Blue Horizon (three vehicles) is on the start page, or start Hydronom.Studio.exe --blue-horizon. Its films need no other program.
Every run is a local simulation. This package does not connect to a vehicle.
MP4 export of a single vehicle needs ffmpeg.exe, which is not part of this package. Choose it in the Video panel. PNG export works without it.
Third-party licences: Licenses\THIRD-PARTY.txt. The Hydronom repository does not state a licence of its own.

Hydronom.Studio.exe dosyasini calistirin. Kurulum gerekmez. Dosyalariniz Belgeler\Hydronom Studio klasorunde tutulur.
Uc aracli Operation Blue Horizon baslangic sayfasindadir; filmleri baska program gerektirmez.
Tek arac MP4 icin ffmpeg.exe gerekir ve bu pakette yoktur; Video panelinden secin. PNG kareler onsuz da calisir.
"@, $utf8)

# ---- Check -------------------------------------------------------------------------------------------------------
$required = 'Hydronom.Studio.exe', 'coreclr.dll', 'hydronom_viz_ffi.dll', 'hydronom-viz-worker.exe', 'sil\Hydronom.Runtime.exe', 'sil\hydrust-host.exe', 'sil\coreclr.dll', 'sil\appsettings.json', 'fleet\Hydronom.FleetSim.exe', 'fleet\Scenarios\operation_blue_horizon_v1.json', 'fleet\Profiles', 'Tools\Start-BlueHorizon.ps1', 'Licenses\THIRD-PARTY.txt'
foreach ($file in $required) { if (-not (Test-Path -LiteralPath (Join-Path $Output $file))) { throw "The package has no $file" } }
$profiles = @(Get-ChildItem -LiteralPath (Join-Path $Output 'sil\Vehicles\Profiles') -Directory)
$samples = @(Get-ChildItem -LiteralPath (Join-Path $Output 'Samples') -Filter *.hydronom.json)
if ($profiles.Count -ne @(Get-ChildItem -LiteralPath (Join-Path $repo 'src\Hydronom.Runtime\Vehicles\Profiles') -Directory).Count -or -not $samples) { throw 'Vehicle packages or sample projects are missing' }
foreach ($file in 'hydronom_viz_ffi.dll', 'hydronom-viz-worker.exe', 'sil\hydrust-host.exe') {
    if ([Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes((Join-Path $Output $file))).ToUpperInvariant() -cmatch 'VCRUNTIME140\.DLL') { throw "$file needs the Visual C++ runtime" }
}
$sums = Get-ChildItem -LiteralPath $Output -Recurse -File | Sort-Object FullName | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.FullName.Substring($Output.Length + 1).Replace('\', '/') }
[IO.File]::WriteAllLines((Join-Path $Output 'SHA256SUMS'), [string[]]$sums, $utf8)
Write-Host ('{0}: {1} files, {2:N0} MB, {3} vehicle packages, {4} samples, {5} third-party components' -f $Output, $sums.Count, ((Get-ChildItem -LiteralPath $Output -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), $profiles.Count, $samples.Count, $rows.Count)
if ($Zip) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($Output, "$Output.zip", 'Optimal', $true)
    Write-Host "$Output.zip: $([math]::Round((Get-Item -LiteralPath "$Output.zip").Length / 1MB)) MB"
}
