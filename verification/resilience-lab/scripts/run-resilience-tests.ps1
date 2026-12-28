param(
    [string]$Filter = ""
)

$ErrorActionPreference = "Stop"
$LabRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$TestProj = Join-Path $LabRoot "Hydronom.ResilienceLab.Tests\Hydronom.ResilienceLab.Tests.csproj"
$argsList = @("test", $TestProj, "-c", "Release", "--nologo", "--verbosity", "normal")
if (-not [string]::IsNullOrWhiteSpace($Filter)) {
    $argsList += @("--filter", $Filter)
}
dotnet @argsList
exit $LASTEXITCODE
