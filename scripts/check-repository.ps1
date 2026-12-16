$ErrorActionPreference = 'Stop'
$paths = @(git ls-files)
if ($LASTEXITCODE -ne 0) { throw 'git ls-files failed' }
$active = @($paths | Where-Object { $_ -notlike 'archive/*' })
$violations = @($active | Where-Object {
    $_ -match '(^|/)(\.vs|\.VSCodeCounter|node_modules|bin|obj|target|publish_runtime)(/|$)' -or
    $_ -match '\.(py|c|h|cpp|hpp)$'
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
