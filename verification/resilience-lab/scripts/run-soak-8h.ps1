param(
    [string]$OutDir = ""
)

# HYD-RL-18 — Ready-to-run 8-hour overnight endurance soak wrapper (NEVER auto-started).
& (Join-Path $PSScriptRoot "run-soak-3h.ps1") -OutDir $OutDir -Hours 8
