# 0044 — F01 Sensor lifecycle, external provenance/temporal evidence and single-owner config acceptance / F01 sensör yaşam döngüsü, harici provenance/zamansal kanıt ve tek-sahip yapılandırma kabulü

- **Date / Tarih:** 2026-12-27
- **Base / Temel Commit:** `24835a108ca2f7b8c9a3bfa65079bed29a0b972d` (`origin/main`)
- **Branch / Dal:** `development`
- **Commits:** `1a2d15ef` (docs), `1e2f4ede` (`HYD-F01-01`), `c27b8130` (`HYD-F01-02`), `6c1eee6f` (`HYD-F01-03`), plus this acceptance record (`HYD-F01-04`)
- **Scope / Kapsam:** `M01.04`, `M01.07` · `HYD-F01-01`, `HYD-F01-02`, `HYD-F01-03`, `HYD-F01-04`

---

## Türkçe

### Neden
1. `CSharpSensorRuntime` kısmi başlatma hatalarında önceden açılan backend'leri kapatmıyor, çalışırken `AddBackend` ve yinelenen `SensorId` eklenmesine izin veriyor ve simülasyon sensör seçenekleri geçersiz sayısal değerleri sessizce onarıyor veya kabul ediyordu (`HYD-F01-01`).
2. `RuntimeToGatewayMapper.RuntimeSummary.cs:197` içinde `IsSimulated = false` sabit kodluydu (simüle sensörler fizikselmiş gibi raporlanıyordu), eksik/gelecek zaman damgaları sessizce `_clock.UtcNow` ile değiştiriliyordu ve `TelemetryBridge` / `TcpRuntimeTelemetryPublisher` yetenek alanları ile 8 bileşenli `FusionTemporalEvidence` bilgisini dış hatta düşürüyordu (`HYD-F01-02`).
3. `appsettings.json` ile `Configs/*.json` arasında çakışan üst düzey bölümler (`SensorSource`, `Runtime`, `Planning`, `Analysis`, `Control`, `Actuator`), üç farklı varsayılan `VehicleId` (`hydronom-mini-rov`, `hydronom-main`, `hydronom-uuv-main`) ve `ReadPhysicsOptions` / `ReadRuntimeOptions` içinde sessiz fallback bulunuyordu (`HYD-F01-03`).

### Değerlendirilen Alternatifler
- Yalnızca 8 bileşenin `Mode` metinlerini taşımak reddedildi; gözlem kimlikleri (`SampleId`, `SensorId`, `SourceId`, `DataKind`, `CaptureUtc`, `TruthTraceId`) ve türetilmiş bileşenlerin `PreviousObservation` alanı kaybolacağı için tam kayıpsız `RuntimeTelemetryTemporalEvidence` / `FusionTemporalEvidenceDto` (`SchemaVersion = 2`) seçildi.
- Eski v1 `RuntimeTelemetrySummary` mesajlarını tamamen reddetmek yerine `SchemaVersion = 1` uyumluluğu korunarak provenance yokluğu açıkça `Provenance = "Unclassified"` olarak işaretlendi; yeni v2 özetlerde provenance ve 8 bileşen kanıtı katı doğrulamaya bağlandı.

### Değişen Dosyalar
- `HYD-F01-01` (`1e2f4ede`): `SensorRuntimeOptions.cs`, `CSharpSensorRuntime.cs`, `SimImu/Gps/Depth/Lidar*Options.cs`, `SimImu/Gps/Depth/Lidar*.cs`, `RuntimeTelemetryPipeline.cs`, `Program.RuntimeTelemetry.cs`, `tests/Hydronom.Runtime.SensorSmokeTest/Program.cs`.
- `HYD-F01-02` (`c27b8130`): `TelemetryBridge.cs`, `TcpRuntimeTelemetryPublisher.cs`, `SensorStateDto.cs`, `GatewayRuntimeTelemetrySummaryDto.cs`, `GatewayStateStore.cs`, `RuntimeToGatewayMapper.RuntimeSummary.cs`, `GatewayRuntimeOpsProjectionService.cs`, `tests/Hydronom.Runtime.TelemetryPipelineSmokeTest/Program.cs`, `tests/HydronomOps.Gateway.RuntimeSummaryIngressSmokeTest/Program.cs`.
- `HYD-F01-03` (`6c1eee6f`): `src/Hydronom.Runtime/appsettings.json`, `src/Hydronom.Runtime/Configs/runtime.json`, `Program.Config.cs`, `Program.Bootstrap.cs`, `scripts/check-runtime-mode.ps1`.
- `HYD-F01-04`: `archive/development/0044-2026-12-27-f01-sensor-provenance-config-acceptance.md`, `archive/development/INDEX.md`, `docs/architecture/HYDRONOM_*.md`.

### Mimari Etkiler
- Sensör yaşam döngüsü ve seçenek sınırları fail-closed hâle geldi; simülasyon sensörleri opsiyonel `RandomSeed` ile deterministik tekrarlanabilirliğe hazırlandı.
- Simülasyon / replay / fiziksel ayrımı `Runtime → TCP NDJSON → Gateway → Ops` projeksiyonuna kadar uçtan uca korunur; hiçbir simüle sensör `IsSimulated = false` raporlanmaz.
- Yapılandırma öncelik sırası tek-sahip bölümlerle netleştirildi (`appsettings.json < Configs/*.json (ordinal) < Configs/zz-*.json overrides`) ve başlangıçta çelişki/geçersiz fizik-runtime ayarları reddedilir.

### Kesin Test Komutları ve Sonuçları (Windows Yerel Doğrulama)
- `.\scripts\check-repository.ps1` → **PASS** (964 aktif yol, 44 proje üyeliği).
- Release `-warnaserror` derlemeleri (`Hydronom.Runtime`, `HydronomOps.Gateway`, `Hydronom.Studio.Client` ve 11 hedef test projesi) → **0 Uyarı, 0 Hata**.
- `Hydronom.Runtime.SensorSmokeTest` → **PASS** (Exit 0; rollback, running/duplicate reddi, 21 geçersiz seçenek reddi, 4 sensörde `RandomSeed` determinizmi).
- `Hydronom.Runtime.TelemetryPipelineSmokeTest` → **PASS** (Exit 0; pipeline argüman/iptal reddi, v2 provenance, 8 bileşen + `Derived` `PreviousObservation` TCP payload paritesi).
- `Hydronom.Runtime.TelemetryHostSmokeTest` → **PASS** (Exit 0).
- `Hydronom.Runtime.CdseDegradedSmokeTest` → **PASS** (Exit 0).
- `Hydronom.Runtime.DiagnosticsSmokeTest` → **PASS** (Exit 0).
- `Hydronom.Runtime.OpsVehicleProfileTelemetrySmokeTest` → **PASS** (Exit 0).
- `Hydronom.Runtime.VehicleProfileBindingSmokeTest` → **PASS** (Exit 0).
- `Hydronom.Runtime.LifecycleSmokeTest` → **PASS** (Exit 0).
- `HydronomOps.Gateway.RuntimeSummaryIngressSmokeTest` → **PASS** (Exit 0; legacy v1 `Unclassified`, v2 `Simulated` + 8 bileşen `Held`/`Derived`, `Replay`, 12 negatif red vakası).
- `HydronomOps.Gateway.RuntimeOpsSmokeTest` → **PASS** (Exit 0).
- `Hydronom.Studio.ContractSmokeTest` (canlı yerel `HydronomOps.Gateway.dll` loopback HTTP ile) → **PASS** (Exit 0).
- `.\scripts\check-runtime-mode.ps1` (gerçek `Hydronom.Runtime.dll` süreci) → **PASS** (6 mode reddi, tek-sahip config bütünlüğü, 6 geçersiz physics/runtime/sensor/vehicleId reddi).
- `.\scripts\check-runtime-cognition.ps1` (gerçek `Hydronom.Runtime.dll` süreci, LLM kapalı) → **PASS** (`processed=30, paired=2, dropped=0, failed=False`).
- `cargo test --manifest-path hydrust/Cargo.toml --locked` → **PASS** (9/9 test).

### Çalıştırılmayan Kontroller ve Sınırlar
- Linux CI koşusu ve tam 32/32 `scripts/run-smoke-suite.ps1` koşusu henüz çalıştırılmadı (`run-smoke-suite.ps1` Windows PS 5.1 uyumsuzluğu bir sonraki görev olan `HYD-F02-01`'de giderilecektir).
- Fiziksel donanım, HIL, seri RF donanımı, Gateway AuthN/AuthZ ve Web Ops UI tüketimi kapsam dışıdır; bu kabul fiziksel araç hazır olma beyanı değildir.

### Risk ve Geri Dönüş
- Eski v1 `RuntimeTelemetrySummary` üreticileri `timestampUtc` ve `vehicleId` göndermek zorundadır; eksik veya gelecek zaman damgalı bozuk özetler artık sessizce onarılmaz, reddedilir.
- Geri dönüş: `development` dalındaki ilgili F01 commit'leri (`1e2f4ede`, `c27b8130`, `6c1eee6f`) sırayla revert edilebilir; `main` dalına dokunulmamıştır.

### Kabul Edilen ve Sonraki Görev
- **Kabul edilen (yerel Windows yazılım kapsamı):** `HYD-F01-01`, `HYD-F01-02`, `HYD-F01-03`, `HYD-F01-04`.
- **Sonraki görev:** `HYD-F02-01` — `scripts/run-smoke-suite.ps1` ve depo betiklerinin Windows PowerShell 5.1 / PowerShell 7 / Linux uyumlu hâle getirilmesi.

---

## English

### Summary & Verification
Phase F01 (`HYD-F01-01` through `HYD-F01-04`) hardened sensor lifecycle ownership and option validation, eliminated hardcoded `IsSimulated = false` and silent timestamp fabrication in `RuntimeToGatewayMapper.RuntimeSummary.cs`, added lossless Schema v2 `FusionTemporalEvidence` + sensor provenance projection across `TelemetryBridge → TcpRuntimeTelemetryPublisher → Gateway`, and removed duplicate configuration sections between `appsettings.json` and `Configs/*.json` with strict startup validation in `ReadRuntimeOptions` and `ReadPhysicsOptions`.

All targeted Release `-warnaserror` builds (0 warnings, 0 errors), 11 targeted .NET smoke/contract executables (including live local Gateway HTTP check), real-process `check-runtime-mode.ps1` and `check-runtime-cognition.ps1`, `check-repository.ps1`, and 9/9 `hydrust` Cargo tests passed locally on Windows. Linux CI, full 32/32 cross-shell smoke runner (`HYD-F02-01`), Gateway authentication, physical hardware, and HIL remain outside this checkpoint; no physical vehicle readiness is claimed.
