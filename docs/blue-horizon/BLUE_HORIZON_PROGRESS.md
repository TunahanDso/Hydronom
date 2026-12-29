# Operation Blue Horizon: ilerleme

Bu dosya, işe kaldığı yerden devam edecek kişi içindir. Dal: `development/operation-blue-horizon`.

## Tamamlanan paketler

| Paket | Ne var | Commit |
|---|---|---|
| CA-01 ortak dünya, CA-04 haberleşme | `src/Hydronom.Simulation/Fleet` | `0fab2c3a` |
| CA-02 üç Runtime + üç HydRust | `src/Hydronom.FleetSim`, `--fleet-node` kipi | `5b321906`, `439a5b51` |
| CA-03 koordinasyon | `CooperativeOperation`, `MissionAllocator` | `ecfa30bb` |
| CA-05…CA-08 sensör, kaçınma, enerji | `FleetVehicleAgent`, `Program.FleetNode` | `1aed6b47`, `cf6aa1f7`, `f6a4bd1a` |
| CA-09 ikiz, CA-10 öğrenme | OFF/SHADOW/PREDICTIVE, Fixed/Passive/Active | `cf6aa1f7`, `d1f5899f` |
| P0 bağımsız değerlendirme | `src/Hydronom.FleetSim/Evaluation` | `813b32ee` |
| CA-11 Studio | operasyon ekranı, canlı koşu, film | `a211c272`, `b8767e7c` |
| Paket ve PowerShell araçları | `scripts/package-studio.ps1`, `scripts/blue-horizon` | `cbeea9b9` |
| Gateway | `/api/v1/fleet`, `fleet.state` | `f0996018` |

## Kampanyalar

Tam kampanya 75 koşudur: 5 koşul grubu × 5 tohum × 3 ikiz kipi. Hiçbir kayıt silinmedi.

| Kampanya | Kod | Durum |
|---|---|---|
| `campaign` | P0 öncesi | 30 koşuda durduruldu, bağımsız değerlendirici ile yeniden puanlandı: 2 tamamlandı, 23 kısmen, 5 çarpışmalı |
| `campaign-2` | `f6a4bd1a` | Bitti: 42 tamamlandı, 33 kısmen; çarpışma yok; 11 yanlış "tamamlandı" bildirimi yakalandı |
| `campaign-3` | son kod | Sürüyor |

`campaign-2` kusurları [boşluk listesinde](GAP_AUDIT.md) 7–10. maddelerdir.

## Yeniden başlatma

```powershell
dotnet build src\Hydronom.FleetSim -c Release
```

```powershell
powershell -ExecutionPolicy Bypass -File scripts\blue-horizon\Start-BlueHorizon.ps1
```

```powershell
powershell -ExecutionPolicy Bypass -File scripts\blue-horizon\Run-BlueHorizonCampaign.ps1
```

## Kalan işler

Açık teknik konular [boşluk listesindedir](GAP_AUDIT.md). Teslim işleri: son kampanya, öğrenme deneyleri, görüntü ve videolar, raporlar, paket, regresyonlar ve PR.
