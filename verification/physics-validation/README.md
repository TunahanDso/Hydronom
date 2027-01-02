# NEPTUNE Fizik Doğrulama Laboratuvarı

Bağımsız analitik fizik doğrulama paketi. Üretim fizik motorunu değiştirmez. Referans hesapları `AnalyticReferences` içindedir ve `VehicleState`, `IntegrateMarine`, `SimulationEngine` veya aile modellerini beklenen değer için çağırmaz.

Laboratuvar `main` @ `44c663533402305c7f611c56434aad2d34491bf5` tabanlıdır. P04 ve P06 ayrı salt okunur worktree ile aynı kaynak üzerinden derlenir.

## Ne sınanır

- **LIVE vehicle plant (P12):** `Hydronom.Core.Domain.VehiclePlant`. Runtime'ın sim adımı ve filo koşuları araçları yalnız bu yasayla ilerletir. Deneyler onu Runtime'ın kendi profil okuyucusu ve `VehiclePlantProfile` ile kurar.
- **LIVE family physics:** `GroundTirePhysics`, `AerialFlightPhysics`, `SailboatDynamicsModel`
- **LIVE integrators:** `VehicleState.IntegrateMarine` / `IntegrateAdvanced` (ikizin ve tanılamanın öngörü yolu)
- **Hydronom.Simulation library:** `SimulationEngine` RK4 ve `IDynamicsModel` aile modelleri

İki yol aynı denklem değildir. Sonuçlar ayrı etiketlenir.

## Komutlar

Depo kökünden, .NET 8 SDK ile:

```bash
dotnet build verification/physics-validation/PhysicsValidation.sln -c Release
dotnet run --project verification/physics-validation/src/Hydronom.PhysicsValidation -c Release -- self-check
dotnet run --project verification/physics-validation/src/Hydronom.PhysicsValidation -c Release -- run --root . --seed 20261230
dotnet run --project verification/physics-validation/tests/Hydronom.PhysicsValidation.Tests -c Release -- --root . --seed 20261230
```

`self-check` yalnız laboratuvar referans matematiğini sınar ve geçmelidir.

`tests` bilinen fizik kusurlarını **başarısız** sayar. Çıkış kodu 1, motor kusurlarının durduğunu gösterir; tolerans gevşetilmez.

## Durum

- `results/`, `plots/` ve `docs/` kökteki ilk ölçümü saklar: `44c66353` üzerinde 13 açık kusur.
- `results/p12/` P12 düzeltmesinden sonraki ölçümdür: aynı referanslar ve aynı toleranslarla 13 kusurun 13'ü kapandı, 8 yeni deney ve üretim kodunu çağırmayan 12 bağımsız deney (I01–I12) eklendi. Kusur satırları artık eski yolu değil Runtime'ın gerçekten kullandığı gövdeyi sürer. Kök nedenler ve kalan varsayımlar: `docs/confluence/PHYSICS_CORRECTIONS.md`.
- Referanslarla uyum matematiksel doğrulamadır. Profil katsayıları ve zemin tutunması ölçülmemiş tahminlerdir; fiziksel araç doğrulaması yoktur.

P04 / P06 (salt okunur worktree):

```bash
git worktree add --detach /tmp/neptune-p04 bb94d40caeb6d7ea8325bbf64940d77176e6023b
git worktree add --detach /tmp/neptune-p06 ba5f3f65a4e2b669a4fbbd0239f3ca01e28236b0
dotnet build verification/physics-validation/src/Hydronom.PhysicsValidation -c Release -p:HydronomRoot=/tmp/neptune-p04
dotnet run --project verification/physics-validation/src/Hydronom.PhysicsValidation -c Release --no-build -- run --root /tmp/neptune-p04 --commit bb94d40caeb6d7ea8325bbf64940d77176e6023b --seed 20261230 --out verification/physics-validation/results/p04-run
```

P06 için aynı komutta SHA ve yolu değiştirin. Bu dallar bu laboratuvar dalına birleştirilmez.

## Çıktılar

- `results/experiments.json` ve `results/experiments.md` (tüm zorunlu deney alanları)
- `results/error_table.csv` ve `results/error_table.md`
- `results/convergence.csv`
- `results/family_results.md`
- `results/run_manifest.json`
- `results/test_summary.md`
- `plots/*.svg`
- `docs/REFERENCES.md`
- `docs/FIX_RECOMMENDATIONS.md`
- `docs/FAMILY_RESULTS.md`

Ölçülmeyen değer `unmeasured` yazılır. Beklenen değer 0 ise bağıl hata `n/a`dır. Yuvarlama tabanındaki yakınsama mertebesi `undefined`dır. Profil katsayıları ölçüm değildir. Seed, çerçeve ve quaternion örneklerini sürer.

## Bağımlılık ve lisans

Yeni NuGet paketi yoktur. Laboratuvar depodaki `Hydronom.Core`, `Hydronom.Simulation` ve yansıma için `Hydronom.Runtime` projelerine bağlanır. .NET SDK MIT lisanslıdır.

## CI

`Hydronom.sln` bu klasörü içermez. `scripts/check-repository.ps1` yalnız `src/` ve `tests/` projelerinin köke solution üyeliğini denetler. Mevcut workflow bu laboratuvarı derlemez; üretim CI kırılmaz.
