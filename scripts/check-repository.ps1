$ErrorActionPreference = 'Stop'
$paths = @(git ls-files)
if ($LASTEXITCODE -ne 0) { throw 'git ls-files failed' }
$active = @($paths | Where-Object { $_ -notlike 'archive/*' })
$violations = @($active | Where-Object {
    $_ -match '(^|/)(\.vs|\.VSCodeCounter|node_modules|bin|obj|target|publish_runtime)(/|$)' -or
    $_ -match '\.(c|h|cpp|hpp)$' -or
    # Offline Python research only. Keep the production tree and all other paths restricted.
    ($_ -match '\.py$' -and $_ -cnotmatch '^research/intelligence-lab/(hydronom_intelligence|tests)/[a-zA-Z0-9_/]+\.py$' -and
        $_ -cnotmatch '^research/self-modeling/(hydronom_self_modeling|tests)/[a-zA-Z0-9_]+\.py$')
})
# Detect empty or comment-only C# production sources, including XML doc comments.
foreach ($path in ($active | Where-Object { $_ -like 'src/*.cs' })) {
    $contents = Get-Content -LiteralPath $path -Raw
    $remaining = [regex]::Replace([string]$contents, '(?s)/\*.*?\*/|(?m)^\s*//[^\r\n]*', '')
    if ([string]::IsNullOrWhiteSpace($remaining)) { $violations += $path }
}
if ($violations.Count) {
    $violations | ForEach-Object { Write-Host "Rejected tracked path: $_" }
    throw 'Repository foundation policy violated.'
}
Write-Host "Repository foundation policy: PASS ($($active.Count) active tracked paths)."

# The root .NET solution must include every tracked active .NET project.
$expected = @($active | Where-Object { $_ -match '^(src|tests)/.+\.csproj$' } | Sort-Object)
$solution = Get-Content -LiteralPath 'Hydronom.sln' -Raw
$actual = @([regex]::Matches($solution, '(?m)^Project\("[^"]+"\)\s*=\s*"[^"]+",\s*"([^"]+\.csproj)"') |
    ForEach-Object { $_.Groups[1].Value.Replace('\', '/') } | Sort-Object)
$diff = @(Compare-Object -ReferenceObject $expected -DifferenceObject $actual)
if ($diff.Count -gt 0 -or @($actual | Sort-Object -Unique).Count -ne $actual.Count) {
    $diff | Format-Table | Out-Host
    throw 'Hydronom.sln membership does not match tracked src/tests projects.'
}
Write-Host "Solution membership: PASS ($($actual.Count) projects)."
