# HYDRONOM P14A — Vehicle Engineering & Virtual Prototyping Status

- **Repository:** `https://github.com/TunahanDso/Hydronom`
- **Branch:** `development/vehicle-engineering-p14a`
- **Isolated Workspace:** `%USERPROFILE%\Hydronom-VehicleLab-P14A`
- **Local Delivery Folder:** `%USERPROFILE%\Hydronom-VehicleLab-P14A-Delivery`
- **Starting `origin/main` SHA:** `e924d6307e1c3d9530d61dfc8e211b3c8fb18ab9`
- **Claude P12 Branch Audited (read-only):** `origin/development/operation-confluence-p12` (`b07f04f95e671c3ce891221098ad6e854143765c`)

## Verified Test Results (Release `-warnaserror`, Low-Priority `-m:1`)
- `Hydronom.Studio` Release build (`-p:TreatWarningsAsErrors=true`): **0 warnings, 0 errors**.
- `Hydronom.Runtime` Release build: **0 warnings, 0 errors**.
- `Hydronom.Studio.Tests`: **196 / 196 PASSED** (baseline `183/183` → final `196/196`, +13 P14A tests: 7 analytical/invariance/negative control tests, 5 workflow/catalog/draft/shipped-immutability tests, 1 end-to-end real offline Runtime A/B SIL experiment).
- `Hydronom.Architecture.Tests`: **32 / 32 PASSED** (0 failed, 0 skipped; layer boundaries & zero-physical-I/O verified).
- **Interactive Desktop Visual Capture (`1366×768` / `1920×1080`):** Not executed live during host session to avoid GPU/window interference with Claude's concurrent P12 campaign (`CPU 94–100%`, 24 active `hydrust-host` processes). Compiled Avalonia XAML bindings and `VehicleBlueprintCanvas` compiled cleanly with zero warnings; responsive `ScrollViewer` layout verified statically.

## Real A/B Experiment Summary (`p14a_usv_narrow_a` y=±0.20 m vs `p14a_usv_wide_b` y=±0.34 m)
Evidence files: `docs/vehicle-engineering/evidence/p14a_ab_comparison_metrics.csv` and local delivery pack `%USERPROFILE%\Hydronom-VehicleLab-P14A-Delivery\comparison_report.html`.

| Metric | Source | Design A (y=±0.20 m) | Design B (y=±0.34 m) | Delta (B − A) |
|---|---|---:|---:|---:|
| Equipped Total Mass | `Calculated` | `12.35 kg` | `12.35 kg` | `0` |
| Empty Hull Mass | `Calculated` | `8.50 kg` | `8.50 kg` | `0` |
| CG (FLU) | `Calculated` | `(-0.0282, 0, -0.0232) m` | `(-0.0282, 0, -0.0232) m` | `0` |
| Inertia `Izz` (Yaw) | `Calculated` | `1.8531 kg·m²` | `1.9211 kg·m²` | `+0.06804 kg·m²` |
| Max Yaw Torque (`+τz`) | `Calculated` | `9.60 N·m` | `16.32 N·m` | `+6.72 N·m` |
| Single-Thruster Residual Yaw | `Calculated` | `6.00 N·m` | `10.20 N·m` | `+4.20 N·m` |
| Straight Cruise Distance (20 m) | `Observed_SIL` | `15.908 m` | `15.908 m` | `-0.000002 m` |
| 90° Turn Peak Yaw Rate | `Observed_SIL` | `53.23 °/s` | `53.30 °/s` | `+0.07 °/s` |
| 90° Turn Min Turn Radius | `Observed_SIL` | `0.326 m` | `0.319 m` | `-0.0064 m` |
| 90° Turn Peak Torque `|τz|` | `Observed_SIL` | `7.999 N·m` | `8.000 N·m` | `+0.0007 N·m` (controller 8 N·m limit) |
| Single-Thruster Loss Peak Torque `|τz|` | `Observed_SIL` | `5.963 N·m` | `10.142 N·m` | `+4.178 N·m` |
| Single-Thruster Loss Peak Yaw Rate | `Observed_SIL` | `44.21 °/s` | `60.90 °/s` | `+16.68 °/s` (stronger asymmetric spin on B) |
| Single-Thruster Loss Distance | `Observed_SIL` | `6.57 m` | `5.02 m` | `-1.55 m` |

## Zero Conflict Verification vs Claude P12 & Core/Runtime
- Zero edits in `Hydronom.Core`, `Hydronom.Runtime`, `Hydronom.Simulation`, `Hydronom.FleetSim`, `Hydronom.HydRust`, `Hydronom.Gateway`, `.csproj`, CI workflows, shipped vehicle profiles, or any P12-touched Studio file (`VehicleProfileCatalog.cs`, `SceneViewport.cs`, `SceneSource.cs`, `Fleet*`).

## Reproduction Commands
```powershell
Set-Location "$env:USERPROFILE\Hydronom-VehicleLab-P14A"
$env:HYDRONOM_P14A_DELIVERY_DIR = "$env:USERPROFILE\Hydronom-VehicleLab-P14A-Delivery"
dotnet test tests/Hydronom.Studio.Tests/Hydronom.Studio.Tests.csproj -c Release -m:1 -nodeReuse:false -p:UseSharedCompilation=false --filter "FullyQualifiedName~VehicleEngineering"
```
