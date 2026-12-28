# HYD-RL-22 — Continuous Verification & Standalone CI Integration Guide

Per Hydronom V2.2 System Resilience Lab scope rules, central `.github/workflows/*.yml` files are NOT modified by this module. Instead, this guide provides self-contained PowerShell commands and a ready-to-adopt GitHub Actions workflow template for future CI integration.

## Windows PowerShell Continuous Verification Commands

```powershell
$cli = ".\verification\resilience-lab\Hydronom.ResilienceLab\bin\Release\net8.0\hydronom-resilience.dll"

# 1. Validate scenario inventory
dotnet $cli validate .\verification\resilience-lab\scenarios

# 2. Cross-version comparison (main vs candidate worktree)
dotnet $cli compare-versions .\verification\resilience-lab\scenarios\yelkin\yelkin_reduced_and_oscillating_wind.json `
  --baseline-repo C:\path\to\Hydronom-Main `
  --candidate-repo C:\path\to\Hydronom-Autonomy-Integration `
  --seed 1337 --out .\out_ver_cmp

# 3. Reproduce & minimize a failing/blocked scenario
dotnet $cli reproduce .\verification\resilience-lab\scenarios\mavera\mavera_bug01_gps_only_loss_nan_crash.json --out .\out_repro
dotnet $cli minimize .\verification\resilience-lab\scenarios\mavera\mavera_bug01_gps_only_loss_nan_crash.json --out .\out_min

# 4. Bit-exact determinism check (3 repetitions)
dotnet $cli determinism .\verification\resilience-lab\scenarios\mavera\mavera_pilot_06_cross_current.json --runs 3 --seed 1337

# 5. Resource & performance monitoring (short run)
dotnet $cli monitor .\verification\resilience-lab\scenarios\mavera\mavera_pilot_06_cross_current.json --seed 1337 --out .\out_mon

# 6. Studio Engineering Inspector failure timeline extraction
dotnet $cli timeline .\verification\resilience-lab\scenarios\mavera\mavera_pilot_05_link_interruption.json --out .\timeline.json

# 7. Machine-readable fault coverage matrix (never hides unsupported scenarios)
dotnet $cli coverage .\verification\resilience-lab\scenarios --results .\verification\resilience-lab\docs\pilot-results --out .\out_cov

# 8. Stage A (42-run Mavera) & Stage B (5-family) regression campaign
dotnet $cli regression --baseline-repo C:\path\to\Hydronom-Main --candidate-repo C:\path\to\Hydronom-Autonomy-Integration --stage all --out .\out_reg

# 9. Ready-to-run endurance soak commands (manual launch only)
.\verification\resilience-lab\scripts\run-soak-3h.ps1 -OutDir .\soak_3h
.\verification\resilience-lab\scripts\run-soak-8h.ps1 -OutDir .\soak_8h
```

## Example Future GitHub Actions Workflow Template (Reference Only)

```yaml
name: Resilience Lab Continuous Verification
on:
  workflow_dispatch:
  schedule:
    - cron: '0 3 * * 1'
jobs:
  resilience-verification:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: '8.0.x'
      - uses: dtolnay/rust-toolchain@stable
      - name: Build Production Runtime, HydRust Host, and Resilience Lab
        shell: pwsh
        run: .\verification\resilience-lab\scripts\build-prerequisites.ps1
      - name: Run Resilience Lab xUnit Suite
        shell: pwsh
        run: .\verification\resilience-lab\scripts\run-resilience-tests.ps1
      - name: Generate Fault Coverage Matrix
        shell: pwsh
        run: |
          $cli = ".\verification\resilience-lab\Hydronom.ResilienceLab\bin\Release\net8.0\hydronom-resilience.dll"
          dotnet $cli coverage .\verification\resilience-lab\scenarios --out .\resilience-coverage
      - uses: actions/upload-artifact@v4
        with:
          name: resilience-coverage
          path: resilience-coverage/
```
