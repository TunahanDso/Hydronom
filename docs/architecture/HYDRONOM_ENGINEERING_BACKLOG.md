# HYDRONOM — Mühendislik İş Listesi (Engineering Backlog)

**Sürüm:** 1.0 (2026-12-27)  
**Taban Commit:** `24835a108ca2f7b8c9a3bfa65079bed29a0b972d` (`origin/main`)  
**Kapsam:** Yalnızca Hydronom yazılım ekosistemi (F01–F15). Donanım kartı, PCB, HydRust firmware, HydroOS ve fiziksel üretim kapsam dışıdır.

> Her görev tekil kod (`HYD-Fxx-yy`) ve 12 zorunlu mühendislik alanıyla tanımlanmıştır; doğrudan uygulanabilir ve testle doğrulanabilir ölçektedir.

---

## Faz 01 — Kod Tabanının Sabitlenmesi, Sensör Yaşam Döngüsü ve Harici Provenance Kapatma *(Durum: ✅ Tamamlandı — `development` · Kayıt [0044](../../archive/development/0044-2026-12-27-f01-sensor-provenance-config-acceptance.md))*

### `HYD-F01-01` — Korunan Sensör Yaşam Döngüsü ve Konfigürasyon Doğrulama Değişikliklerinin Test ve Regresyon Kabulü *(✅ Tamamlandı — `1e2f4ede`)*
- **Başlık:** Sensör yaşam döngüsü kilidi, atomik başlangıç rollback'i ve seçenek doğrulamasının doğrulanması
- **Amaç:** Önceki oturumda değiştirilen 12 sensör/runtime dosyasını Release (`-warnaserror`) derlemesiyle doğrulamak; atomik rollback, çalışırken `AddBackend` reddi, yinelenen `SensorId` reddi, geçersiz seçenek reddi ve `RandomSeed` determinizmi için otomatik regresyon testleri eklemek.
- **Etkilenen Modüller:** `src/Hydronom.Runtime/Sensors/Runtime/CSharpSensorRuntime.cs`, `SensorRuntimeOptions.cs`, `SimImu/Gps/Depth/Lidar*Options.cs`, `SimImu/Gps/Depth/Lidar*.cs`, `RuntimeTelemetryPipeline.cs`, `Program.RuntimeTelemetry.cs`, `tests/Hydronom.Runtime.SensorSmokeTest/Program.cs`, `tests/Hydronom.Runtime.TelemetryPipelineSmokeTest/Program.cs`.
- **Ön Koşullar:** Senkronize `Hydronom/` çalışma kopyası ve mevcut 12 dosya değişikliğinin korunmuş olması.
- **Somut Değişiklikler:**
  1. `SensorSmokeTest` içine 5 yeni regresyon ekle: (a) 2. backend `OpenAsync` fırlattığında 1. backend'in kapandığını ve `IsRunning == false` kaldığını kanıtla; (b) `IsRunning == true` iken `AddBackend` çağrısının `InvalidOperationException` attığını kanıtla; (c) aynı `SensorId` ile 2. backend kaydının `ArgumentException` attığını kanıtla; (d) negatif/NaN `RateHz`, `RangeMax <= RangeMin`, `BeamCount > 4096`, `OriginLat = 95`, `StaleSampleMs = 0` için `ArgumentOutOfRangeException` kanıtla; (e) aynı `RandomSeed` ile iki `SimGpsSensor` + `SimImuSensor` okumasının aynı gürültü dizisini ürettiğini kanıtla.
  2. `TelemetryPipelineSmokeTest` içine iptal edilmiş token ile `StartAsync` çağrısının `OperationCanceledException` fırlattığını ve `maxSampleAgeMs <= 0` reddi regresyonlarını ekle.
- **Teknik Kabul Kriterleri:** 0 derleme uyarısı, 0 hata (`-warnaserror`); eklenen tüm negatif/pozitif vakalar 100% geçer; hiçbir mevcut doğrulama zayıflatılmaz.
- **Çalıştırılacak Testler:** `dotnet build Hydronom.sln -c Release -warnaserror -m:1 -nodeReuse:false`; `Hydronom.Runtime.SensorSmokeTest`; `Hydronom.Runtime.TelemetryPipelineSmokeTest`; `Hydronom.Runtime.TelemetryHostSmokeTest`; `Hydronom.Runtime.CdseDegradedSmokeTest`; `Hydronom.Runtime.DiagnosticsSmokeTest`.
- **Tahmini Karmaşıklık:** S
- **Öncelik:** P0
- **Bağımlılıklar:** Yok (İlk uygulanacak görev)
- **Tamamlanma Tanımı:** Tüm hedeflenen testler ExitCode=0 ile geçer, çıktı logları kayıt altına alınır.

### `HYD-F01-02` — Harici Bileşen Kanıtı ve Simülasyon Provenance Projeksiyonunun Düzeltilmesi (`Runtime → TCP → Gateway`) *(✅ Tamamlandı — `c27b8130`)*
- **Başlık:** `IsSimulated=false` sabit kodlama kusurunun kapatılması ve 8 bileşenli füzyon kanıtının Gateway'e taşınması
- **Amaç:** Simüle sensörlerin Gateway tarafından fiziksel (`IsSimulated=false`) gösterilmesi kusurunu gidermek; `FusionTemporalEvidence` (domain, 8 bileşen modu, en eski bileşen zamanı) ve sensör yeteneklerini `RuntimeTelemetrySummary` → `TcpRuntimeTelemetryPublisher` → `RuntimeToGatewayMapper` hattında kayıpsız ve doğrulamalı taşımak.
- **Etkilenen Modüller:** `src/Hydronom.Runtime/Telemetry/TelemetryBridge.cs`, `src/Hydronom.Runtime/Telemetry/TcpRuntimeTelemetryPublisher.cs`, `src/HydronomOps.Gateway/Services/Mapping/RuntimeToGatewayMapper.RuntimeSummary.cs`, `src/HydronomOps.Gateway/Infrastructure/TcpIngress/RuntimeFrameParserParts/RuntimeFrameParser.RuntimeSummary.cs`, `tests/Hydronom.Runtime.TelemetryPipelineSmokeTest/Program.cs`, `tests/HydronomOps.Gateway.RuntimeSummaryIngressSmokeTest/Program.cs`.
- **Ön Koşullar:** `HYD-F01-01`.
- **Somut Değişiklikler:**
  1. `TelemetryBridge.cs` içinde `RuntimeTelemetryComponentModes` kaydını ve `RuntimeTelemetrySummary` üzerine geriye uyumlu `init` alanlarını (`AnySensorSimulated`, `AllSensorsSimulated`, `AnySensorReplay`, `FusionInputDomain`, `StateTimestampUtc`, `OldestComponentObservationUtc`, `ComponentModes`) ekle; `Sanitized()` içinde koru ve `TelemetryBridge.Project(...)` içinde `SensorHealth.Sensors` + `StateTelemetry.TemporalEvidence`'tan doldur.
  2. `TcpRuntimeTelemetryPublisher.cs` NDJSON payload'ına yetenek alanlarını, simülasyon/replay bayraklarını, `fusionInputDomain`, `stateTimestampUtc`, `oldestComponentObservationUtc` ve `componentModes` alanlarını ekle.
  3. `RuntimeToGatewayMapper.RuntimeSummary.cs` içinde `timestampUtc` zorunlu ve `<= _clock.UtcNow` doğrulaması ekle; `IsSimulated` değerini sabit `false` yerine gelen provenance/domain'den hesapla; çelişkili (`Physical` + `anySensorSimulated=true`), geleceğe dönük veya bozuk bileşen modlu özetleri `JsonException` ile reddet; `Fields` ve `Metrics` içine 8 bileşen modunu ve `runtime.oldestComponentAgeMs`'i yaz.
  4. `RuntimeSummaryIngressSmokeTest` ve `TelemetryPipelineSmokeTest`'e simüle provenance, 8 bileşen modu, eski/gelecek/çelişkili özet reddi ve geriye uyumlu eski özet (`Unclassified`) testlerini ekle.
- **Teknik Kabul Kriterleri:** Simüle `RuntimeTelemetrySummary` → Gateway sonucunda `SensorStateDto.IsSimulated == true`, `Fields["runtime.fusionInputDomain"] == "SimulationTruth"` ve 8 bileşen modu mevcut; bozuk/gelecek/çelişkili özetler `TotalMessagesReceived` sayacını artırmadan reddedilir.
- **Çalıştırılacak Testler:** `Hydronom.Runtime.TelemetryPipelineSmokeTest`, `Hydronom.Runtime.TelemetryHostSmokeTest`, `HydronomOps.Gateway.RuntimeSummaryIngressSmokeTest`, `HydronomOps.Gateway.RuntimeOpsSmokeTest`, `Hydronom.Studio.ContractSmokeTest` (canlı Gateway ile).
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F01-01`
- **Tamamlanma Tanımı:** İlgili 5 smoke testi yeşil, `git diff` temiz ve `check-repository.ps1` geçer.

### `HYD-F01-03` — Yapılandırma Çakışmalarının Giderilmesi ve Tekil Config Öncelik Sırası *(✅ Tamamlandı — `6c1eee6f`)*
- **Başlık:** `appsettings.json` ile `Configs/*.json` çelişkilerinin çözülmesi
- **Amaç:** `appsettings.json` (`SensorSource:Type=None`, `VehicleId=hydronom-mini-rov`), `Configs/sensors.json` (`Type=TcpJson`) ve `Configs/runtime.json` (`EnableLidar=false`, `VehicleId=hydronom-main`) arasındaki gizli geçersiz kılma çakışmalarını temizlemek ve deterministik konfigürasyon yükleme + başlangıç doğrulaması kurmak.
- **Etkilenen Modüller:** `src/Hydronom.Runtime/appsettings.json`, `src/Hydronom.Runtime/Configs/*.json`, `src/Hydronom.Runtime/ProgramParts/Program.Bootstrap.cs`, `scripts/check-runtime-mode.ps1`.
- **Ön Koşullar:** `HYD-F01-01`.
- **Somut Değişiklikler:**
  1. `appsettings.json` ve `Configs/*.json` arasındaki yinelenen çelişkili anahtarları temizle; tek yetkili varsayılan kaynağı belirle.
  2. `ReadPhysicsOptions` ve `ReadRuntimeOptions` için sonlu/pozitif doğrulama ekle (NaN/negatif kütle, atalet, tickMs başlangıçta reddedilir).
  3. Konfigürasyon yükleme sırasını ve etkin kaynağı başlangıç özetinde açıkça logla.
- **Teknik Kabul Kriterleri:** Aynı anahtarın birden fazla varsayılan dosyada çelişmemesi; geçersiz sayısal config ile Runtime sürecinin başlangıçta sıfır olmayan kodla çıkması.
- **Çalıştırılacak Testler:** `scripts/check-runtime-mode.ps1`, `scripts/check-runtime-cognition.ps1`, `Hydronom.Runtime.VehicleProfileBindingSmokeTest`.
- **Tahmini Karmaşıklık:** S
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F01-01`
- **Tamamlanma Tanımı:** Çakışmasız varsayılan config, süreç ret testleri yeşil.

### `HYD-F01-04` — Değişikliklerin Arşiv Raporu ile Güvenli Dalda Sabitlenmesi *(✅ Tamamlandı — `0044`)*
- **Başlık:** F01 kabul kanıtı, iki dilli geliştirme kaydı (`0044`) ve temiz commit
- **Amaç:** Depodaki `archive/development/` geleneğine uygun olarak F01 değişikliklerini tam derleme + test kanıtıyla yeni bir geliştirme dalında sabitlemek.
- **Etkilenen Modüller:** `archive/development/0044-*.md`, `archive/development/INDEX.md`, `README.md`.
- **Ön Koşullar:** `HYD-F01-01`, `HYD-F01-02`, `HYD-F01-03`.
- **Somut Değişiklikler:** İki dilli (TR/EN) `0044` kaydı yaz, `INDEX.md` ve `README.md` M01.04 durumunu yalnız doğrulanmış kanıtlarla güncelle.
- **Teknik Kabul Kriterleri:** `check-repository.ps1` geçer; tüm standalone smoke + canlı Gateway + Rust testleri yeşil.
- **Çalıştırılacak Testler:** Tam F01 doğrulama paketi + `cargo test --manifest-path hydrust/Cargo.toml --locked`.
- **Tahmini Karmaşıklık:** S
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F01-01`, `HYD-F01-02`, `HYD-F01-03`
- **Tamamlanma Tanımı:** Temiz `git status`, belgeli kabul kanıtı.

---

## Faz 02 — Derleme ve Test Altyapısının Güvenilir Hâle Getirilmesi

### `HYD-F02-01` — Windows PowerShell 5.1 / PowerShell 7 / Linux Uyumlu Test ve Politika Betikleri *(✅ Tamamlandı)*
- **Başlık:** `scripts/run-smoke-suite.ps1` ve `scripts/check-repository.ps1` çapraz PowerShell uyumluluğu
- **Amaç:** Depo içindeki `run-smoke-suite.ps1` ve diğer betiklerin hem `pwsh` 7 (Linux/Windows CI) hem Windows PowerShell 5.1 (yerel geliştirme) üzerinde ExitCode, göreceli yol ve alt süreç sonlandırma hatası olmadan çalışmasını sağlamak.
- **Etkilenen Modüller:** `scripts/run-smoke-suite.ps1`, `scripts/check-repository.ps1`, `scripts/check-runtime-mode.ps1`, `scripts/check-runtime-cognition.ps1`.
- **Ön Koşullar:** `HYD-F01-04`.
- **Somut Değişiklikler:**
  1. `run-smoke-suite.ps1` içinde `Start-Process -PassThru` yerine `System.Diagnostics.ProcessStartInfo` + `ReadToEndAsync` + `WaitForExit()` kullan; timeout'ta PS 7'de `Kill($true)`, PS 5.1'de `taskkill /PID ... /T /F` kullan; `GetRelativePath` yerine tüm .NET sürümlerinde çalışan URI/substring göreceli yol yardımcısı ekle; `-Filter` parametresi ekle.
  2. `check-repository.ps1`, `check-runtime-mode.ps1` ve `check-runtime-cognition.ps1`'i PS 5.1'de test edip uyumluluk sorunlarını gider.
- **Teknik Kabul Kriterleri:** `powershell -File scripts/run-smoke-suite.ps1` Windows PS 5.1'de `passed=32 failed=0 standalone=32` döndürür; `pwsh` CI iş akışı bozulmaz.
- **Çalıştırılacak Testler:** `scripts/check-repository.ps1`, `scripts/run-smoke-suite.ps1`, `scripts/check-runtime-mode.ps1`, `scripts/check-runtime-cognition.ps1`.
- **Tahmini Karmaşıklık:** S
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F01-04`
- **Tamamlanma Tanımı:** Tüm betikler Windows PS 5.1'de sıfır yalancı başarısızlıkla geçer.

### `HYD-F02-02` — xUnit Test Çatısının ve Mimari Bağımlılık Regresyon Testlerinin Kurulması *(✅ Tamamlandı — Yerel Windows doğrulandı, Linux CI beklemede)*
- **Başlık:** `tests/Hydronom.Architecture.Tests` ve `tests/Hydronom.Core.Tests` (xUnit) kurulumu
- **Amaç:** Standart `dotnet test` ile çalışabilen xUnit test projesi altyapısını kurmak ve katman bağımlılık kurallarını (`Core` yaprak bağımlılığı, `Contracts` UI/Gateway bağımsızlığı, AI'ın doğrudan aktüatör bağımlılığı olmaması) otomatik zorlamak (`M01.09`).
- **Etkilenen Modüller:** `Hydronom.sln`, `tests/Hydronom.Architecture.Tests/` (yeni), `scripts/smoke-inventory.json` (veya xUnit ayrım politikası), `.github/workflows/foundation.yml`.
- **Ön Koşullar:** `HYD-F02-01`.
- **Somut Değişiklikler:**
  1. `tests/Hydronom.Architecture.Tests` xUnit projesini ekle, `Hydronom.sln`'ye kaydet ve `scripts/run-smoke-suite.ps1` envanter kuralını `xunit` modu destekleyecek şekilde genişlet.
  2. Assembly referans testleri yaz: `Hydronom.Core` sıfır Hydronom bağımlılığı; `Hydronom.Contracts` sıfır UI/Gateway/Runtime bağımlılığı; `Hydronom.AI` `Hydronom.Runtime` bağımlılığı yasak; `Hydronom.Studio.Client` `HydronomOps.Gateway` proje bağımlılığı yasak.
  3. `.github/workflows/foundation.yml` içine `dotnet test -c Release --no-build` adımını ekle.
- **Teknik Kabul Kriterleri:** `dotnet test Hydronom.sln -c Release` yeşil; `check-repository.ps1` yeşil; yapay ihlalde mimari test kesin başarısız olur.
- **Çalıştırılacak Testler:** `dotnet build Hydronom.sln -c Release -warnaserror`, `dotnet test Hydronom.sln -c Release`, `scripts/check-repository.ps1`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F02-01`
- **Tamamlanma Tanımı:** xUnit testleri çözüm + envanter + CI akışına tam entegre.

### `HYD-F02-03` — CI ve Yerel Geliştirme İçin Tek Komut Doğrulama Çıktısı & UTF-8 Kodlama Temizliği
- **Başlık:** Kritik Runtime/Core loglarında mojibake temizliği ve tek komut yerel doğrulama betiği (`scripts/verify-local.ps1`)
- **Amaç:** Bozuk UTF-8 dizelerini (`Program.cs` satır 90, 154, `Program.Bootstrap.cs` vb.) temizlemek ve geliştirici/ajanların tek komutla `check-repository + build + test + smoke` koşturmasını sağlamak.
- **Etkilenen Modüller:** `scripts/verify-local.ps1` (yeni), `src/Hydronom.Runtime/Program.cs`, `src/Hydronom.Runtime/ProgramParts/Program.Bootstrap.cs`, `Program.RuntimeTelemetry.cs`.
- **Ön Koşullar:** `HYD-F02-02`.
- **Somut Değişiklikler:** Bozuk kodlamalı stringleri temiz UTF-8'e çevir; `scripts/verify-local.ps1` ile hedefli/tam doğrulama seçenekleri sun.
- **Teknik Kabul Kriterleri:** Tüm log çıktıları temiz UTF-8; `verify-local.ps1` PS 5.1 ve 7'de yeşil.
- **Çalıştırılacak Testler:** `scripts/verify-local.ps1`.
- **Tahmini Karmaşıklık:** S
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F02-02`
- **Tamamlanma Tanımı:** Yerel tek komut doğrulaması yeşil.

---

## Faz 03 — `Hydronom.Core` Sözleşmeleri, Saat, Çerçeve ve Profil Şeması

### `HYD-F03-01` — Deterministik Saat ve Zaman Kaynağı Soyutlaması (`ITimeSource` / `ISimulationClock`) *(✅ Tamamlandı)*
- **Başlık:** Wall-clock bağımlılığını kaldıran zaman ve deterministik simülasyon saati sözleşmesi
- **Amaç:** `DateTime.UtcNow` ve `Stopwatch.GetTimestamp()` doğrudan çağrılarını soyutlayarak deterministik replay, sabit adımlı simülasyon ve Windows saat çözünürlüğü çakışmalarının (`CommitSynthetic` aynı timestamp riski) önünü kapatmak (`M02.01`, `M06.01`).
- **Etkilenen Modüller:** `src/Hydronom.Core/Time/` (yeni: `ITimeSource.cs`, `SystemTimeSource.cs`, `DeterministicSimulationClock.cs`), `src/Hydronom.Runtime/StateRuntime/SimulationControlState.cs`, `tests/Hydronom.Core.Tests/`.
- **Ön Koşullar:** `HYD-F02-02`.
- **Somut Değişiklikler:**
  1. `ITimeSource` (`DateTime UtcNow`, `long MonotonicTicks`, `long MonotonicFrequency`, `TimeDomainKind Domain`) ve deterministik `DeterministicSimulationClock` (sabit `Step(TimeSpan dt)`, monotonik tick + UTC üretimi) uygula.
  2. `SimulationControlState` ve `SimSensorClock`'u `ITimeSource` enjeksiyonunu destekleyecek şekilde genişlet (geriye uyumlu varsayılan `SystemTimeSource`).
  3. Monotonik UTC koruyucu: `SystemTimeSource` ardışık okumada Windows zamanlayıcı çözünürlüğü nedeniyle aynı UTC dönse bile `CommitSynthetic` için monotonik artışı güvence altına alan veya açık hata raporlayan testi ekle.
- **Teknik Kabul Kriterleri:** Deterministik saatte 1000 adımlık koşu milisaniye/tick bazında birebir tekrarlanır; geriye giden adım reddedilir.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Core.Tests`, `Hydronom.Runtime.LifecycleSmokeTest`, `Hydronom.Runtime.OpsVehicleProfileTelemetrySmokeTest`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F02-02`
- **Tamamlanma Tanımı:** Birim testleri yeşil, `SystemTimeSource` + `DeterministicSimulationClock` üretimde kullanıma hazır.

### `HYD-F03-02` — Koordinat Çerçeveleri ve SI Dönüşüm Ağacı (`IFrameTransformProvider`) *(✅ Tamamlandı)*
- **Başlık:** `map`, `odom`, `base_link` ve sensör/aktüatör çerçeve dönüşümleri
- **Amaç:** `VehicleProfile` sensör ve itici montaj poz/rotasyonları ile `map ↔ base_link ↔ sensor_link` dönüşümlerini SI birimlerinde tanımlı ve testli bir çekirdek servisine taşımak (`M02.02`).
- **Etkilenen Modüller:** `src/Hydronom.Core/Coordinates/` (yeni: `FrameId.cs`, `RigidTransform3D.cs`, `IFrameTransformProvider.cs`, `StaticFrameTree.cs`), `tests/Hydronom.Core.Tests/`.
- **Ön Koşullar:** `HYD-F02-02`.
- **Somut Değişiklikler:** Sağ-el koordinat kuralını (`X` ileri, `Y` sağ/sol açık tanım — mevcut `Orientation.BodyToWorld` ile birebir hizalı!), dönüşüm bileşimi, tersleme, bilinmeyen/döngüsel çerçeve reddi ve `VehicleProfile.Sensors` montajından `StaticFrameTree` inşasını uygula.
- **Teknik Kabul Kriterleri:** `BodyToWorld` ile birebir sayısal uyum (`< 1e-9`); ters dönüşüm kimlik hatası `< 1e-12`; bilinmeyen veya döngüsel çerçeve `InvalidOperationException` ile reddedilir.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Core.Tests`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F02-02`
- **Tamamlanma Tanımı:** Çerçeve ağacı testleri yeşil, birim ve eksen kuralları belgelenmiş.

### `HYD-F03-03` — `Hydronom.Contracts` Sürümlü Telemetri ve Komut Sözleşmeleri (v1) *(✅ Tamamlandı)*
- **Başlık:** Studio Ops, Web Ops ve Gateway için paylaşılan sürümlü veri sözleşmelerinin tanımlanması
- **Amaç:** Şu an yalnızca `RuntimeStatusV1` barındıran `Hydronom.Contracts` projesini araç hareketi, sensör/füzyon bileşen kanıtı, aktüatör tahsisi, görev/dünya özeti, alarm/olay ve komut/ACK yaşam döngüsü için sürümlü (`SchemaVersion`, `Domain`, `VehicleId`, `ObservedUtc`, `IsValid()`) sözleşmelerle genişletmek (`M02.01`, `M02.03`, Phase 4 gereği).
- **Etkilenen Modüller:** `src/Hydronom.Contracts/` (`RuntimeStatusV1.cs` korunur; yeni `TelemetryEnvelopeV1.cs`, `VehicleMotionV1.cs`, `SensorFusionSummaryV1.cs`, `ActuatorStatusV1.cs`, `MissionWorldSummaryV1.cs`, `OperatorCommandV1.cs`, `CommandAckV1.cs`, `DomainProvenanceV1.cs`), `tests/Hydronom.Core.Tests/`.
- **Ön Koşullar:** `HYD-F01-02`, `HYD-F02-02`.
- **Somut Değişiklikler:**
  1. Tüm sözleşmeleri immutable C# `record` + `IsValid()` doğrulama metotlarıyla tanımla (`RuntimeStatusV1` geriye dönük kırılmaz).
  2. `DomainProvenanceV1` (`SimulationTruth`, `SimulationEstimated`, `Replay`, `Physical` — asla karıştırılmaz) alanını zorunlu kıl.
  3. C# + JSON altın vektör (golden vector) serileştirme/red testlerini yaz (bozuk/gelecek zaman damgası, NaN/Inf, bilinmeyen domain, eksik vehicleId reddi).
- **Teknik Kabul Kriterleri:** `Hydronom.Contracts` sıfır UI/Gateway/Runtime bağımlılığını korur; tüm geçerli/geçersiz altın vektör testleri yeşil.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Core.Tests`, `Hydronom.Studio.ContractSmokeTest`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F01-02`, `HYD-F02-02`
- **Tamamlanma Tanımı:** Sözleşmeler tanımlı, belgeli ve altın vektör testli.

### `HYD-F03-04` — `VehicleProfile` Katı Şema Doğrulayıcısı ve Eksik Profil Temizliği *(✅ Tamamlandı — Faz 03 Kapatıldı)*
- **Başlık:** Araç profili paketlerinin katı şema doğrulaması ve `hydronom_mini_rov_2026/control.json` düzeltmesi
- **Amaç:** `hydronom_mini_rov_2026/control.json` dosyasının 0 byte (boş) olması gibi profil kusurlarını gidermek; kütle, atalet, itici limitleri, sensör tanımları ve emniyet limitleri için katı doğrulama eklemek (`M02.04`).
- **Etkilenen Modüller:** `src/Hydronom.Core/Vehicles/Validation/`, `src/Hydronom.Runtime/Vehicles/Loading/VehicleProfilePackageLoader.cs`, `src/Hydronom.Runtime/Vehicles/Profiles/hydronom_mini_rov_2026/control.json`, `tests/Hydronom.VehicleProfile.SmokeTest/`.
- **Ön Koşullar:** `HYD-F02-02`.
- **Somut Değişiklikler:**
  1. `hydronom_mini_rov_2026/control.json` dosyasını geçerli mini ROV kontrol parametreleriyle doldur.
  2. `VehicleProfileValidator` ile pozitif kütle/atalet, geçerli birim vektör yönü, pozitif `MaxForwardThrustN`, `CanReverse` tutarlılığı, yinelenen thruster/sensor ID reddi ve boş JSON dosya reddi ekle.
  3. 3 mevcut profil (`hydronom_surface_mk1`, `hydronom_uuv_main_2026`, `hydronom_mini_rov_2026`) + negatif bozuk profil testlerini koş.
- **Teknik Kabul Kriterleri:** Tüm geçerli profiller doğrulamadan geçer; boş JSON, sıfır yön vektörü, negatif kütle veya yinelenen kanal içeren profiller kesin reddedilir.
- **Çalıştırılacak Testler:** `Hydronom.VehicleProfile.SmokeTest`, `Hydronom.Runtime.VehicleProfileBindingSmokeTest`, `dotnet test tests/Hydronom.Core.Tests`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F02-02`
- **Tamamlanma Tanımı:** Profil paketleri eksiksiz ve şema doğrulamalı.

---

## Faz 04 — `Hydronom.Runtime` Uçtan Uca Otonomi Bütünleşmesi ve 8 Kabul Testi

### `HYD-F04-01` — `VehicleProfile` Fizik, İtici Limitleri ve Sensör Setinin Gerçek Runtime'a Bağlanması *(TAMAMLANDI — `development/f01-f02-core`)*
- **Başlık:** İtici başına `MaxForwardThrustN`/`MaxReverseThrustN`, profil fiziği ve profil sensörlerinin bağlanması
- **Amaç:** Doğrulanan iki kritik kopukluğu gidermek: (1) `ActuatorManager`'ın tüm iticiler için tek sabit `MaxThrustN=22.0 N` kullanması yerine profildeki itici başına ileri/geri itki sınırlarını kullanması; (2) `ReadPhysicsOptions` ve `Program.RuntimeTelemetry.cs`'nin aktif `VehicleProfile` fizik ve sensör (ör. UUV derinlik sensörü) bilgilerini tüketmesi.
- **Etkilenen Modüller:** `src/Hydronom.Runtime/Actuators/ActuatorModels.cs`, `ActuatorManager.cs`, `ActuatorManager.Allocation.cs`, `src/Hydronom.Runtime/ProgramParts/Program.Thrusters.cs`, `Program.Bootstrap.cs`, `Program.RuntimeTelemetry.cs`, `Program.cs`.
- **Ön Koşullar:** `HYD-F03-04`.
- **Somut Değişiklikler:**
  1. `ThrusterDesc` ve `Thruster` modeline opsiyonel `MaxForwardThrustN` ve `MaxReverseThrustN` (varsayılan `ActuatorManager.MaxThrustN`) ekle; `BuildThrusterMatrixFromGeometry`, `ComputeAchievedWrench_NoLock`, `RecomputeAuthorityProfile_NoLockRequired` ve saturation hesabını itici başına asimetrik limitlerle çalışacak şekilde güncelle.
  2. `Program.Thrusters.cs` içinde `VehicleProfile.Actuation` iticilerinin gerçek `MaxForwardThrustN`/`MaxReverseThrustN` değerlerini `ThrusterDesc`'ye geçir.
  3. `Program.Bootstrap.cs` içinde `activeVehicleContext.HasProfile` ise kütle, atalet ve hidrodinamik sürüklenme değerlerini profilden çöz (açık config override seçeneğini koruyarak).
  4. `Program.RuntimeTelemetry.cs` içinde aktif profilde `DepthSensor` varsa ve config açıkça kapatmadıysa `EnableDepth=true` bağla; `SensorSource:Type=None` iken de isteğe bağlı bellek/diagnostik sensör+füzyon çalıştırılabilmesini destekle.
- **Teknik Kabul Kriterleri:** `hydronom_uuv_main_2026` yüklendiğinde surge iticileri 18 N / -12 N, heave 14 N / -10 N, sway 10 N / -8 N sınırlar; `PhysicsOptions.MassKg == 13.5`; UUV profilinde derinlik sensörü otomatik aktiftir.
- **Çalıştırılacak Testler:** `Hydronom.Runtime.VehicleProfileBindingSmokeTest`, `Hydronom.Runtime.LifecycleSmokeTest`, yeni xUnit itici/fizik bağlama testleri.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F03-04`
- **Tamamlanma Tanımı:** Profil parametreleri tek kaynaktan Runtime'a uçtan uca bağlanmış ve testle kanıtlanmış.

### `HYD-F04-02` — Test Edilebilir `RuntimeAutonomyHost` Ayrıştırması (`Program.cs` Kompozisyonu)
- **Başlık:** `Program.cs` ana döngüsünün programatik olarak adım adım yürütülebilen `RuntimeAutonomyHost` sınıfına çıkarılması
- **Amaç:** `Program.cs` (1086 satır) içindeki gerçek otonomi döngüsünü kopyalamadan, hem gerçek `Hydronom.Runtime.exe` giriş noktası hem de uçtan uca kabul testleri (deterministik saat ve gerçek TCP/CommandServer ile) tarafından doğrudan çalıştırılabilir temiz bir `RuntimeAutonomyHost` sınıfına sarmalamak.
- **Etkilenen Modüller:** `src/Hydronom.Runtime/Hosting/RuntimeAutonomyHost.cs` (yeni), `src/Hydronom.Runtime/Program.cs`, `src/Hydronom.Runtime/ProgramParts/`.
- **Ön Koşullar:** `HYD-F03-01`, `HYD-F04-01`.
- **Somut Değişiklikler:**
  1. `RuntimeAutonomyHost` oluştur: `InitializeAsync()`, `StepOnceAsync(CancellationToken)` (tek gerçek döngü tick'i: ExternalPose → Perception → Scheduler [Analysis/Planning/Decision/Control/ActuatorCommand] → ActuationGate → Physics → Scenario → TelemetryPipeline → Cognition), `RunLoopAsync(CancellationToken)` ve `DisposeAsync()`.
  2. Enjekte edilebilir `ITimeSource` desteği ekle (üretimde `SystemTimeSource`, deterministik replay/testlerde `DeterministicSimulationClock`).
  3. `Program.cs`'yi ince giriş noktası yaparak `RuntimeAutonomyHost`'u çağırmasını sağla — sıfır davranış sapması.
- **Teknik Kabul Kriterleri:** `check-runtime-mode.ps1` ve `check-runtime-cognition.ps1` gerçek süreç kontrolleri geçer; `StepOnceAsync` ile gerçek döngü birebir çalışır.
- **Çalıştırılacak Testler:** `scripts/check-runtime-mode.ps1`, `scripts/check-runtime-cognition.ps1`, `Hydronom.Runtime.LifecycleSmokeTest`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F03-01`, `HYD-F04-01`
- **Tamamlanma Tanımı:** `Program.cs` ve kabul testleri aynı `RuntimeAutonomyHost` motorunu çalıştırır.

### `HYD-F04-03` — Uçtan Uca Kabul Test Paketi — Bölüm 1 (Senaryolar 1–4)
- **Başlık:** Gerçek Runtime üzerinden görev yürütme, geçersiz sensör reddi, bayat telemetri ve güvenlik zorlaması testleri
- **Amaç:** Phase 3'ün ilk 4 zorunlu kabul senaryosunu `RuntimeAutonomyHost` + `HydronomOps.Gateway` gerçek hattında otomatik doğrulamak.
- **Etkilenen Modüller:** `tests/Hydronom.Autonomy.AcceptanceTests/` (yeni xUnit projesi), `Hydronom.sln`, `scripts/smoke-inventory.json`.
- **Ön Koşullar:** `HYD-F04-02`, `HYD-F01-02`.
- **Somut Değişiklikler:**
  1. **Test 1 — Başarılı Görev Yürütme:** `hydronom_uuv_main_2026` veya `hydronom_surface_mk1` profiliyle çok hedefli bir görevi `CommandServer` üzerinden `ARM` edip gerçek `Analysis → Planning → Decision → Control → SafetyLimiter → SimulationActuationGate → ActuatorManager → IntegrateMarine → ScenarioController → RuntimeTelemetryPipeline` döngüsünde tamamlat; nihai konum hatası `< tolerance`, tüm görev hedefleri tamamlandı, füzyon `VehicleStateStore` kabul edilmiş güncellemeler içerir, `RuntimeTelemetrySummary` `IsSimulated=true` ve geçerli 8 bileşen kanıtı üretir.
  2. **Test 2 — Geçersiz Sensör Verisi Reddi:** NaN/Inf, gelecek zaman damgası, yanlış `VehicleId`/`FrameId`, bozuk `LaserScan` aralığı ve kohort dışı skew enjekte et; `CSharpSensorRuntime` / `CapabilityDrivenStateEstimator` / `StateAuthorityManager` tarafından reddedildiğini ve önceki geçerli durumun bozulmadığını doğrula.
  3. **Test 3 — Bayat Telemetri Yönetimi:** Dış TCP çerçevesi veya kontrol durumu `MaxControlAgeMs` (500 ms) ötesine yaşlandığında algı ve aktüasyon kapısının anında nötrlediğini; tutulan füzyon bileşeninin `MaxSampleAgeMs` sonrası `Unavailable` olduğunu ve Gateway'in bayat/gelecek telemetriyi doğru işaretlediğini/reddettiğini doğrula.
  4. **Test 4 — Güvenlik Kısıtı Zorlaması:** `ESTOP`, `DISARM`, manuel lease zaman aşımı, `SafetyLimiter` eksen hız/mutlak limitleri, geçersiz `dt > 0.25s` ve sonlu olmayan wrench'in nötrleme/kırpma zorladığını doğrula.
- **Teknik Kabul Kriterleri:** 4/4 senaryo gerçek Runtime bileşenleriyle (sıfır sahte başarı, sıfır bypass) deterministik olarak geçer.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F04-02`, `HYD-F01-02`
- **Tamamlanma Tanımı:** 4 senaryo CI'da yeşil ve ayrıntılı doğrulama raporu üretir.

### `HYD-F04-04` — Uçtan Uca Kabul Test Paketi — Bölüm 2 (Senaryolar 5–8)
- **Başlık:** Görev iptali/revizyon, aktüatör doyumu, kapanış/kurtarma ve deterministik simülasyon replay testleri
- **Amaç:** Phase 3'ün kalan 4 zorunlu kabul senaryosunu `RuntimeAutonomyHost` üzerinde otomatik doğrulamak.
- **Etkilenen Modüller:** `tests/Hydronom.Autonomy.AcceptanceTests/`.
- **Ön Koşullar:** `HYD-F04-03`.
- **Somut Değişiklikler:**
  1. **Test 5 — Görev İptali ve Revizyon Yönetimi:** Görev ortasında `STOP` ve yeni `GoToPoint` gönder; `RuntimeTaskAuthority.Revision` artışını, önceki göreve ait kuvvetin anında nötrlendiğini ve yeni hedefe temiz geçişi doğrula.
  2. **Test 6 — Aktüatör Doyumu:** Profil itici limitlerini aşan kuvvet/tork isteğinde `ActuatorAllocationReport.HadSaturation == true`, `SaturationRatio` artışı, `ForceErrorBody`/`TorqueErrorBody` sıfırdan büyük, `CanReverse == false` kırpması (`ReverseClampCount > 0`) ve arızalı itici çıkarıldığında kalan iticilerle yeniden tahsisi doğrula.
  3. **Test 7 — Runtime Kapanış ve Kurtarma:** Aktif itki ve açık TCP/CommandServer bağlantıları varken `RuntimeLifetime` ile düzgün kapanış yap (`ActuatorManager` nötrlenir, soketler kapanır, sensörler `IsOpen == false` olur); ardından aynı portlarda yeni `RuntimeAutonomyHost` başlatılıp göreve sıfırdan devam edebildiğini doğrula.
  4. **Test 8 — Deterministik Simülasyon Replay:** `DeterministicSimulationClock` + sabit `RandomSeed` ile aynı başlangıç durumu ve görevi iki kez koş; adım bazında pozisyon/hız/yönelim, füzyon kestirimi ve itici komutlarının bit/tolerans (`< 1e-12`) düzeyinde özdeş olduğunu doğrula.
- **Teknik Kabul Kriterleri:** 8/8 kabul senaryosu yeşil; henüz desteklenmeyen (ör. fiziksel I/O) alanlar açıkça ayrılmış.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F04-03`
- **Tamamlanma Tanımı:** Tüm 8 uçtan uca kabul kapısı yeşil.

### `HYD-F04-05` — Gerçek `Hydronom.Runtime` Süreç İçi Canlı Görev Duman Testi (Process-Level E2E)
- **Başlık:** Gerçek derlenmiş `Hydronom.Runtime.dll` süreci + gerçek TCP `CommandServer` + gerçek `HydronomOps.Gateway` uçtan uca görev testi
- **Amaç:** Bellek içi barındırmanın ötesinde, ayrı süreç olarak ayağa kalkan gerçek `Hydronom.Runtime.dll` ve `HydronomOps.Gateway.dll` arasında TCP üzerinden `ARM → GoToPoint → telemetri gözlemi → varış → STOP → temiz kapanış` zincirini doğrulamak.
- **Etkilenen Modüller:** `tests/Hydronom.Autonomy.AcceptanceTests/ProcessEndToEndTests.cs`.
- **Ön Koşullar:** `HYD-F04-04`.
- **Somut Değişiklikler:** Ephemeral loopback portlarla gerçek Runtime + Gateway süreçlerini başlat, `RuntimeStatusV1` üzerinden araç bağlantısını ve `IsSimulated=true` durumunu doğrula, TCP CommandServer ile görevi tamamlattır ve SIGTERM/Cancel ile temiz kapanışı doğrula.
- **Teknik Kabul Kriterleri:** Süreçler sızıntısız kapanır, çıkış kodu 0, Gateway üzerinden pozisyon ilerlemesi ve görev tamamlama kanıtlanır.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F04-04`
- **Tamamlanma Tanımı:** Gerçek süreçler arası E2E testi CI'da kararlı geçer.

---

## Faz 05 — Kapalı Döngü Füzyon, Planlama, Karar ve Çok Platformlu Kontrol

### `HYD-F05-01` — Açık Kaynak Seçimli `SimulationClosedLoopEstimated` Modu
- **Başlık:** Kestirilen durumun (`VehicleStateStore`) kontrollü SIL modunda kontrol döngüsünü beslemesi
- **Amaç:** Fizik gerçeği (`SimulationTruth`) ile kestirilen durumu (`EstimatedState`) birbirine karıştırmadan, açıkça yapılandırılan `SimulationClosedLoopEstimated` SIL modunda algı/planlama/karar/kontrolün CDSE/EKF kestiriminden çalışmasını ve gerçek hata (`||x_est - x_truth||`) ölçümünü sağlamak (`M05.04`, `M05.07`).
- **Etkilenen Modüller:** `src/Hydronom.Runtime/Hosting/RuntimeAutonomyHost.cs`, `src/Hydronom.Runtime/StateRuntime/SimulationControlState.cs`, `src/Hydronom.Runtime/ProgramParts/Program.RuntimeTelemetry.cs`, `tests/Hydronom.Autonomy.AcceptanceTests/`.
- **Ön Koşullar:** `HYD-F04-04`.
- **Somut Değişiklikler:** `ControlStateSourcePolicy` (`SimulationTruthControl` | `SimulationClosedLoopEstimated`) ekle; kestirim başarısız/düşük güvenli veya `HorizontalPosition == Unavailable` olduğunda aktüasyon kapısının güvenli tutma/durdurma (`ESTIMATION_DEGRADED_HOLD`) davranışına geçtiğini doğrula.
- **Teknik Kabul Kriterleri:** Gürültülü GPS+IMU+Depth altında kapalı döngü görev tamamlanır; GPS kesildiğinde kontrol güvenli gerilemeye geçer ve fiziksel truth gizlice kontrolü devralmaz.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Autonomy.AcceptanceTests`, `Hydronom.Runtime.CdseDegradedSmokeTest`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F04-04`
- **Tamamlanma Tanımı:** Kapalı döngü SIL modu ve sensör kaybı güvenli gerileme testleri yeşil.

### `HYD-F05-02` — Klasik EKF Durum Kestiricisi ve Kovaryans Belirsizlik Çıktısı
- **Başlık:** CDSE yanında kovaryans üreten deterministik EKF kestiricisi ve hata metrikleri (`M05.04`, `C03`)
- **Amaç:** Sabit gürültülü sensörler altında konum/hız/yönelim belirsizliğini (kovaryans matrisi) hesaplayan, CDSE ile aynı `IStateEstimator` sözleşmesine uyan klasik bir EKF kestiricisi eklemek.
- **Etkilenen Modüller:** `src/Hydronom.Core/Fusion/Estimation/EkfStateEstimator.cs` (yeni), `src/Hydronom.Core/Fusion/Models/StateCovariance.cs` (yeni), `tests/Hydronom.Core.Tests/`.
- **Ön Koşullar:** `HYD-F03-01`, `HYD-F05-01`.
- **Somut Değişiklikler:** 6-DoF durum tahmini + GPS/IMU/Depth ölçüm güncellemesi + Mahalanobis aykırı değer reddi + NEES/RMSE doğrulama testi.
- **Teknik Kabul Kriterleri:** Bilinen doğrusal/dönüşlü yörüngede EKF RMSE'si ham GPS gürültüsünden düşük; aykırı GPS sıçraması Mahalanobis kapısı tarafından reddedilir; kovaryans pozitif yarı-belirli kalır.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Core.Tests`, `Hydronom.Core.FusionSmokeTest`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F03-01`, `HYD-F05-01`
- **Tamamlanma Tanımı:** EKF + kovaryans + aykırı değer testleri yeşil.

### `HYD-F05-03` — Algı-Beslemeli Engel Haritası ve 3D/Dinamik Planlama Entegrasyonu
- **Başlık:** Sim LiDAR / harici engel gözlemlerinin `RuntimePlanningHost` yerel yol planlayıcısına bağlanması
- **Amaç:** Şu an yalnızca `RuntimeWorldModel` statik engellerini kullanan planlayıcıya, taze sensör (LiDAR `ObstacleHints` / harici engel akışı) gözlemlerini zaman damgası ve belirsizlikle beslemek; UUV için derinlik (`Z`) profilini planlamaya katmak (`M05.06`, `M06.04`).
- **Etkilenen Modüller:** `src/Hydronom.Core/Planning/`, `src/Hydronom.Runtime/Planning/RuntimePlanningHost.cs`, `src/Hydronom.Runtime/World/Runtime/RuntimeWorldModel.cs`.
- **Ön Koşullar:** `HYD-F04-04`.
- **Somut Değişiklikler:** Statik dünya nesneleriyle dinamik sensör engel katmanını (`ObservationSource` + `ExpiresUtc`) ayır; planlayıcının dinamik engelde güvenli sapma ürettiğini, bayat engel kaybolduğunda güvenli yeniden planladığını test et.
- **Teknik Kabul Kriterleri:** Önüne bilinmeyen engel konulan araç çarpışma yaşamadan (`clearance > safetyMargin`) hedefe ulaşır; karar kayıtları neden kodlarını taşır.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Autonomy.AcceptanceTests`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F04-04`
- **Tamamlanma Tanımı:** Dinamik engel kaçınma ve 3D derinlik takip kabul testleri yeşil.

### `HYD-F05-04` — Çok Platformlu Kontrol Stratejileri (USV, UUV, UGV)
- **Başlık:** `PlatformControlModule` içinde platform sınıfına özel kontrol yasalarının ayrıştırılması
- **Amaç:** `VehicleCapabilityProfile` ve `PlatformKind`'a göre USV (dümen/diferansiyel), UUV (6-DoF derinlik+sway+yaw) ve UGV (Demirağ — diferansiyel/Ackermann hız+direksiyon) kontrol yasalarını temiz strateji arayüzüyle ayırmak (`M06.05`).
- **Etkilenen Modüller:** `src/Hydronom.Core/Modules/Control/` (`IPlatformControlStrategy.cs`, `MarineSurfaceControlStrategy.cs`, `UnderwaterControlStrategy.cs`, `GroundControlStrategy.cs`), `PlatformControlModule.cs`.
- **Ön Koşullar:** `HYD-F04-01`, `HYD-F06-03` (UGV testi için).
- **Somut Değişiklikler:** Strateji seçimi, anti-windup PID/feedforward ayrımı ve her platform için basamak yanıtı / aşım / kararlılık testleri.
- **Teknik Kabul Kriterleri:** Her 3 platform profili kendi dinamik modeli üzerinde hedef izleme ve kararlılık sınırlarını sağlar.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Core.Tests`, `dotnet test tests/Hydronom.Autonomy.AcceptanceTests`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F04-01`, `HYD-F06-03`
- **Tamamlanma Tanımı:** 3 araç sınıfında kontrol stratejisi testleri yeşil.

---

## Faz 06 — `Hydronom.Simulation` — Çok Alanlı, Deterministik Fizik ve Ortam Motoru

### `HYD-F06-01` — Bağımsız `Hydronom.Simulation` Projesi ve Deterministik 6-DoF Rijit Cisim Çekirdeği
- **Başlık:** `src/Hydronom.Simulation` projesi, `IDynamicsModel` ve RK4 rijit cisim integratörü
- **Amaç:** Runtime içine gömülü sentetik fizik kodunu bağımsız, deterministik, 3×3 atalet tensörlü ve RK4 integratörlü `Hydronom.Simulation` kütüphanesine çıkarmak (`M06.01`, `M06.02`).
- **Etkilenen Modüller:** `src/Hydronom.Simulation/Hydronom.Simulation.csproj` (yeni), `Hydronom.sln`, `src/Hydronom.Runtime/Hydronom.Runtime.csproj`, `tests/Hydronom.Simulation.Tests/` (yeni xUnit).
- **Ön Koşullar:** `HYD-F03-01`, `HYD-F03-02`, `HYD-F03-04`.
- **Somut Değişiklikler:** `IDynamicsModel`, `RigidBody6DofIntegrator` (RK4 + yarı-örtük Euler seçimi, Coriolis/merkezcil terimler, enerji ve sonluluk denetimi) ve `SimulationEngine` (sabit `dt`, `DeterministicSimulationClock`) uygula.
- **Teknik Kabul Kriterleri:** Analitik testlerde (sabit kuvvet altında $x(t)=\frac{1}{2}at^2$, serbest dönme, doğrusal sönümleme $v(t)=v_0 e^{-(c/m)t}$) bağıl hata `< 1e-4`; 10.000 adımda sayısal kararsızlık/NaN sıfır.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Simulation.Tests -c Release`, `scripts/check-repository.ps1`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F03-01`, `HYD-F03-02`, `HYD-F03-04`
- **Tamamlanma Tanımı:** Bağımsız `Hydronom.Simulation` derlenir, analitik fizik testleri yeşil.

### `HYD-F06-02` — Hidrodinamik, Kaldırma Kuvveti, Ek Kütle ve Deniz/Su Altı Ortam Modeli
- **Başlık:** USV/UUV için kaldırma/doğrultucu moment, ek kütle, akıntı, rüzgâr ve dalga kuvvetleri
- **Amaç:** `VehicleProfile.Physical` (`buoyancy`, `hydrodynamics`, `addedMass`) verilerini tam kullanan gerçekçi deniz/su altı kuvvet modeli kurmak.
- **Etkilenen Modüller:** `src/Hydronom.Simulation/Dynamics/MarineHydrodynamicsModel.cs`, `src/Hydronom.Simulation/Environment/OceanEnvironmentField.cs`, `tests/Hydronom.Simulation.Tests/`.
- **Ön Koşullar:** `HYD-F06-01`.
- **Somut Değişiklikler:** Arşimet kaldırma kuvveti + CoB–CoM doğrultucu momenti, eksenel ek kütle, doğrusal/kuadratik sürüklenme, 3D su akıntısı vektör alanı, yüzey rüzgârı ve spektral/sinüzoidal dalga bozucusu ekle.
- **Teknik Kabul Kriterleri:** Nötr kaldırmalı UUV derinlik dengesinde sürüklenmez; pozitif kaldırmalı UUV beklenen terminal yükselme hızına yakınsar; bilinen sabit akıntıda sürüklenme hızı analitik beklentiyle `< 2%` uyumludur.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Simulation.Tests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F06-01`
- **Tamamlanma Tanımı:** Hidrodinamik ve ortam kuvveti doğrulama testleri yeşil.

### `HYD-F06-03` — Kara Aracı (UGV — Demirağ) ve Hava Aracı (UAV) Dinamik Modelleri + Referans Profiller
- **Başlık:** Çok alanlı platform kanıtı: UGV ve UAV dinamik modelleri + referans araç profilleri
- **Amaç:** Hydronom'un yalnızca deniz araçlarıyla sınırlı olmadığını kod ve testle kanıtlamak: UGV (diferansiyel/Ackermann, zemin sürtünmesi, eğim/temas) ve UAV (multirotor itki/tork, aerodinamik sürüklenme) dinamik modellerini + referans `VehicleProfile` paketlerini oluşturmak.
- **Etkilenen Modüller:** `src/Hydronom.Simulation/Dynamics/GroundVehicleDynamicsModel.cs`, `AerialMultirotorDynamicsModel.cs`, `src/Hydronom.Simulation/Environment/TerrainHeightField.cs`, `src/Hydronom.Runtime/Vehicles/Profiles/hydronom_ugv_demirag_ref/` (yeni), `hydronom_uav_quad_ref/` (yeni).
- **Ön Koşullar:** `HYD-F06-01`, `HYD-F03-04`.
- **Somut Değişiklikler:** İki dinamik model + zemin yükseklik/eğim teması + iki şema-doğrulanmış profil + analitik hareket/frenleme/hover doğrulama testleri.
- **Teknik Kabul Kriterleri:** UGV eğimli zeminde sürtünme ve dönüş yarıçapı kısıtlarına uyar, zemine batmaz; UAV hover itkisinde $T=mg$ ile irtifa korur; her iki profil `VehicleProfileValidator`'dan geçer.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Simulation.Tests -c Release`, `Hydronom.VehicleProfile.SmokeTest`.
- **Tahmini Karmaşıklık:** XL
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F06-01`, `HYD-F03-04`
- **Tamamlanma Tanımı:** USV + UUV + UGV + UAV 4 alan dinamik testleri yeşil.

### `HYD-F06-04` — Aktüatör Dinamiği, Batarya/Enerji ve Sensör Hata Enjeksiyon Modelleri
- **Başlık:** İtici gecikmesi/arızası, güç tüketimi ve sensör sapma/gecikme/kayıp/donma enjeksiyonu
- **Amaç:** Gerçek dünya bozucularını (ESC 1. derece gecikme, itici sıkışma/kaybı, batarya gerilim düşümü, sensör bias/random-walk/latency/dropout/stuck/outlier, su altı GPS kesintisi) deterministik olarak simüle etmek.
- **Etkilenen Modüller:** `src/Hydronom.Simulation/Actuators/ActuatorDynamicsModel.cs`, `BatteryEnergyModel.cs`, `src/Hydronom.Simulation/Sensors/SensorFaultInjector.cs`, `tests/Hydronom.Simulation.Tests/`.
- **Ön Koşullar:** `HYD-F06-01`, `HYD-F01-01`.
- **Somut Değişiklikler:** Tohumlu (seeded) hata profilleri, zamanlanmış arıza enjeksiyon çizelgesi ve batarya/enerji tüketim integrasyonu ekle.
- **Teknik Kabul Kriterleri:** Aynı tohumla hata dizisi %100 tekrarlanabilir; enjekte edilen dropout/stuck/outlier füzyon ve güvenlik testlerinde beklenen sapma/reddi tetikler.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Simulation.Tests -c Release`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F06-01`, `HYD-F01-01`
- **Tamamlanma Tanımı:** Arıza enjeksiyonu ve enerji modeli birim/entegrasyon testleri yeşil.

### `HYD-F06-05` — Çarpışma Fiziği, Monte Carlo Deney Koşucusu ve Parametre Kalibrasyon Çerçevesi
- **Başlık:** 3D çarpışma/temas tespiti ve çoklu tohumlu Monte Carlo deney motoru
- **Amaç:** Görsel hareket yerine fiziksel çarpışma/temas ve istatistiksel başarım (100+ tohumlu rüzgâr/akıntı/sensör gürültüsü taraması) ölçmek.
- **Etkilenen Modüller:** `src/Hydronom.Simulation/Collision/CollisionDetector3D.cs`, `src/Hydronom.Simulation/Experiments/MonteCarloRunner.cs`, `ParameterCalibrationEvaluator.cs`.
- **Ön Koşullar:** `HYD-F06-02`, `HYD-F06-04`, `HYD-F04-02`.
- **Somut Değişiklikler:** Küre/kapsül/OBB çarpışma tespiti, paralel deterministik Monte Carlo koşucusu (JSON/Markdown özet raporu: başarı oranı, min engel açıklığı, RMS yol hatası, enerji tüketimi).
- **Teknik Kabul Kriterleri:** 10 tohumluk örnek Monte Carlo koşusu deterministik özet üretir; kasıtlı çarpışma senaryosu kesin temas olayı kaydeder.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Simulation.Tests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F06-02`, `HYD-F06-04`, `HYD-F04-02`
- **Tamamlanma Tanımı:** Çarpışma ve Monte Carlo koşucusu testleri yeşil.

---

## Faz 07 — İletişim Sürümleme, Güvenli Komut Köprüsü ve Siber Güvenlik

### `HYD-F07-01` — Tehdit Modeli ve Siber Güvenlik / Otonomi Emniyeti Sınır Belgesi
- **Başlık:** `docs/security/THREAT_MODEL.md` ve güvenlik politika sözleşmesi (`M04.01`)
- **Amaç:** Yerel loopback, LAN ve uzak operasyon tehdit yüzeylerini, güven sınırlarını, anahtar yaşam döngüsünü ve siber güvenlik ile otonomi emniyeti arasındaki kesin ayrımı tanımlamak.
- **Etkilenen Modüller:** `docs/security/THREAT_MODEL.md` (yeni), `src/Hydronom.Core/Security/` (yeni politika sözleşmeleri).
- **Ön Koşullar:** `HYD-F03-03`.
- **Somut Değişiklikler:** STRIDE tabanlı tehdit modeli, yetki matrisi (`Observer`, `Operator`, `SafetyOfficer`, `Admin`), anahtar rotasyonu ve ağ kısıt politikasını yaz.
- **Teknik Kabul Kriterleri:** Her Gateway ve Runtime uç noktası tehdit matrisinde bir yetki seviyesine ve koruma mekanizmasına eşlenmiştir.
- **Çalıştırılacak Testler:** Belge ve şema inceleme kontrolü.
- **Tahmini Karmaşıklık:** S
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F03-03`
- **Tamamlanma Tanımı:** Tehdit modeli onaylı ve F07 uygulama görevlerine girdi hazır.

### `HYD-F07-02` — `HydronomOps.Gateway` Kimlik Doğrulama, RBAC ve Denetim Günlüğü
- **Başlık:** Gateway HTTP/WebSocket erişim kontrolü, token/oturum doğrulaması ve değiştirilemez denetim kaydı (`M04.02`)
- **Amaç:** Gateway'i açık/anonim loopback durumundan çıkarıp rol tabanlı yetkilendirme, geçersiz/süresi dolmuş kimlik reddi, CORS/origin kısıtı ve her komut denemesi için kalıcı denetim günlüğüyle güvenceye almak.
- **Etkilenen Modüller:** `src/HydronomOps.Gateway/Security/` (yeni: `GatewayAuthOptions.cs`, `TokenAuthenticationHandler.cs`, `OperatorRolePolicy.cs`, `AuditLogService.cs`), `src/HydronomOps.Gateway/Program.cs`, `src/Hydronom.Studio.Client/`.
- **Ön Koşullar:** `HYD-F07-01`.
- **Somut Değişiklikler:**
  1. `Observer` (salt okunur), `Operator` (görev/mod), `SafetyOfficer` (`EStop`/Clear/Disarm), `Admin` rollerini uygula; anahtarlar yalnızca ortam değişkeni veya dış gizli depodan okunur (repo'da sabit gizli anahtar yasak).
  2. Yerel geliştirme için açık opt-in loopback salt-okunur modu ile uzak/komut modunun zorunlu auth + TLS gereksinimini ayır.
  3. Her komut isteği (kabul/ret, operatör ID, rol, komut özeti, UTC zaman, sonuç) yapısal denetim günlüğüne yazılır.
- **Teknik Kabul Kriterleri:** Yetkisiz veya `Observer` rolündeki istemci komut uç noktasından `401`/`403` alır; süresi dolmuş token reddedilir; tüm kabul/ret kararları denetim kaydına düşer.
- **Çalıştırılacak Testler:** `tests/Hydronom.Security.Tests/` (yeni xUnit), `Hydronom.Studio.ContractSmokeTest`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F07-01`
- **Tamamlanma Tanımı:** AuthN/AuthZ/Audit entegrasyon testleri yeşil.

### `HYD-F07-03` — `Gateway ↔ Runtime` İmzalı Komut / ACK Köprüsü (`Core.Communication` Entegrasyonu)
- **Başlık:** `SecureCommandReceiver` + HMAC + anti-replay + TTL + ACK köprüsünün canlı `CommandServer` ve Gateway'e bağlanması (`M04.03`, `M04.04`)
- **Amaç:** `Hydronom.Core.Communication` ve `Core.Commanding` içinde zaten test edilmiş olan HMAC-SHA256, sequence anti-replay ve `CommandAuthority` katmanını canlı `Gateway → Runtime CommandServer` komut yoluna bağlamak; komut yaşam döngüsü (`Queued`, `Accepted`, `Rejected`, `Expired`, `Executed`, `Cancelled`) ACK'lerini döndürmek.
- **Etkilenen Modüller:** `src/Hydronom.Runtime/CommandServer.cs`, `src/HydronomOps.Gateway/Services/Commands/RuntimeCommandBridgeService.cs` (yeni), `src/HydronomOps.Gateway/Endpoints/CommandEndpoints.cs` (yeni), `src/Hydronom.Contracts/`.
- **Ön Koşullar:** `HYD-F03-03`, `HYD-F07-02`, `HYD-F04-02`.
- **Somut Değişiklikler:**
  1. `CommandServer`'a sürümlü, HMAC imzalı, TTL ve monotonik sequence doğrulamalı `OperatorCommandV1` kabul katmanı ekle (imzasız/bozuk/tekrarlanan/süresi dolmuş/yanlış `VehicleId` komutlar `CommandAckV1(Rejected)` döner).
  2. Gateway üzerinden `POST /api/v1/vehicles/{vehicleId}/commands` uç noktasını (RBAC korumalı) `CommandServer`'a bağla ve ACK sonucunu hem HTTP hem WebSocket olay olarak yayınla.
  3. Bağlantı kalitesi (RTT, paket kaybı, son heartbeat yaşı) metriklerini ve kopmada otomatik güvenli yeniden bağlanmayı uygula.
- **Teknik Kabul Kriterleri:** Geçerli imzalı `ARM`/`GoToPoint`/`STOP`/`ESTOP` komutları ACK ile yürütülür; bozuk HMAC, tekrar gönderilen sequence, süresi geçmiş TTL ve yanlış `VehicleId` reddedilir; ağ kopması manuel lease'i güvenli nötre düşürür.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Security.Tests`, `Hydronom.Core.RuntimeCommandBridgeAckSmokeTest`, `Hydronom.Core.SecureCommandReceiverSmokeTest`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P0
- **Bağımlılıklar:** `HYD-F03-03`, `HYD-F07-02`, `HYD-F04-02`
- **Tamamlanma Tanımı:** Canlı Gateway → Runtime güvenli komut/ACK zinciri uçtan uca doğrulanmış.

### `HYD-F07-04` — Sürümlü Telemetri Akışı, TLS Taşıması ve İletişim Kalitesi Gözlemlenebilirliği
- **Başlık:** `Runtime ↔ Gateway` TCP kanalında sürümlü zarf, isteğe bağlı TLS ve bağlantı kalitesi ölçümü
- **Amaç:** `TcpJsonServer` ↔ `RuntimeTcpClientService` bağlantısını `TelemetryEnvelopeV1` sürümleme, opsiyonel TLS 1.3 (uzak dağıtım için zorunlu), gecikme/kayıp metrikleri ve kopma-kurtarma regresyonlarıyla olgunlaştırmak.
- **Etkilenen Modüller:** `src/Hydronom.Runtime/TcpJsonServer.cs`, `src/HydronomOps.Gateway/Infrastructure/TcpIngress/RuntimeTcpClientService.cs`, `RuntimeFrameParser.cs`.
- **Ön Koşullar:** `HYD-F03-03`, `HYD-F07-03`.
- **Somut Değişiklikler:** Sürüm uyumsuzluğu reddi, TLS sertifika yapılandırması (loopback düz TCP + uzak zorunlu TLS), bağlantı kalitesi (`LinkQualityMetrics`) yayını ve kopma/yeniden bağlanma entegrasyon testi.
- **Teknik Kabul Kriterleri:** Sürüm uyumsuz veya bozuk çerçeveler düşürülür; TCP kesilip geri geldiğinde Gateway otomatik yeniden bağlanır ve tazelik göstergesi doğru geçiş yapar.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Security.Tests`, `Hydronom.Runtime.LifecycleSmokeTest`, `Hydronom.Core.TcpTransportSmokeTest`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F03-03`, `HYD-F07-03`
- **Tamamlanma Tanımı:** Sürümlü/TLS destekli taşıma ve kopma-kurtarma testleri yeşil.

---

## Faz 08 — `Hydronom.Studio` (.NET/Avalonia) — Bütünleşik Mühendislik Ortamı

### `HYD-F08-01` — Studio MVVM Mimarisi, Çalışma Alanı (Workspace) ve Proje Yönetimi
- **Başlık:** `Hydronom.Studio` modüler çalışma alanı kabuğu, navigasyon ve proje yönetimi (`M07.01`, `M07.02`)
- **Amaç:** Tek ekranlı `MainWindow` prototipini; çalışma alanı yönetimi, çoklu sekme/panel düzeni, klavye kısayolları, tema, hata/bağlantı durum çubuğu ve başsız Avalonia UI test altyapısına sahip ölçeklenebilir bir mühendislik uygulamasına dönüştürmek.
- **Etkilenen Modüller:** `src/Hydronom.Studio/` (`ViewModels/`, `Views/`, `Services/WorkspaceService.cs`), `tests/Hydronom.Studio.Tests/` (yeni xUnit + `Avalonia.Headless`).
- **Ön Koşullar:** `HYD-F07-02`, `HYD-F03-03`.
- **Somut Değişiklikler:**
  1. MVVM altyapısı, çalışma alanı yükleme/kaydetme (`hydronom.workspace.json`), modül sekme kabuğu (`Overview/Ops`, `Vehicle Studio`, `Scenario & Mission`, `Simulation & Replay`, `Telemetry & Debug`, `3D Viewport`, `Settings`).
  2. `Avalonia.Headless` ile pencere yükleme, boyutlandırma, bağlantı kopması/hata gösterimi ve veri yokluğu UI testlerini ekle.
- **Teknik Kabul Kriterleri:** Windows ve Linux'ta 0 uyarı ile derlenir; başsız UI testleri gerçek ViewModel ve sözleşmelerle geçer; Gateway verisi olmadan hiçbir değer uydurulmaz.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Studio.Tests -c Release`, `Hydronom.Studio.ContractSmokeTest`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F07-02`, `HYD-F03-03`
- **Tamamlanma Tanımı:** Studio modüler kabuk ve headless UI testleri yeşil.

### `HYD-F08-02` — Araç Profili, Fizik, Sensör ve Aktüatör Görsel Editörü + Fark Görünümü
- **Başlık:** `VehicleProfile` görsel düzenleyici, şema doğrulama ve değişiklik farkı (`M07.05`)
- **Amaç:** USV, UUV, UGV, UAV profillerinin fiziksel parametrelerini (kütle, CoM, CoB, atalet, sürüklenme), sensör montajlarını, itici konum/yön/limitlerini ve emniyet zarflarını Studio içinde canlı şema doğrulaması ve diff önizlemesiyle düzenlemek.
- **Etkilenen Modüller:** `src/Hydronom.Studio/Views/VehicleEditor/`, `ViewModels/VehicleEditorViewModel.cs`, `src/Hydronom.Core/Vehicles/Validation/`.
- **Ön Koşullar:** `HYD-F08-01`, `HYD-F03-04`.
- **Somut Değişiklikler:** Profil yükleme, şema hatası vurgulama, itici/sensör ekleme-düzenleme, değişiklik farkı (diff) önizleme ve atomik kaydetme.
- **Teknik Kabul Kriterleri:** Geçersiz parametreler (negatif kütle, sıfır itki yönü) kaydedilemez; kaydedilen profil `VehicleProfilePackageLoader` ve `VehicleProfileValidator` ile kayıpsız geri okunur.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Studio.Tests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F08-01`, `HYD-F03-04`
- **Tamamlanma Tanımı:** Profil editörü gidiş-dönüş (load→edit→validate→save→reload) testleri yeşil.

### `HYD-F08-03` — CAD / 3D Model İçe Aktarma ve Koordinat / Kütle Merkezi Düzenleyici
- **Başlık:** `.glb`/`.gltf`/`.obj`/`.stl` araç modeli içe aktarma, eksen hizalama ve CoM/montaj düzenleme
- **Amaç:** Araçların 3D geometrilerini Studio projelerine içe aktarmak, ölçek/eksen yönelimini (`Hydronom` SI çerçevesine) doğrulamak ve kütle merkezi/sensör/itici konumlarını görsel olarak hizalamak.
- **Etkilenen Modüller:** `src/Hydronom.Studio/Services/AssetImportService.cs`, `ViewModels/ModelAlignmentViewModel.cs`, `src/Hydronom.Core/Vehicles/Models/VisualAssetDescriptor.cs`.
- **Ön Koşullar:** `HYD-F08-02`, `HYD-F03-02`.
- **Somut Değişiklikler:** Mesh başlık/sınır kutusu doğrulaması, proje varlık manifestine içerik hash'i (SHA-256) ile kayıt, eksen dönüşüm önizlemesi ve profil JSON'una bağlama.
- **Teknik Kabul Kriterleri:** Geçerli `.glb`/`.stl`/`.obj` dosyaları boyut ve çerçeve dönüşümüyle içe aktarılır; bozuk/aşırı büyük dosyalar bellek taşması olmadan reddedilir.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Studio.Tests -c Release`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P2
- **Bağımlılıklar:** `HYD-F08-02`, `HYD-F03-02`
- **Tamamlanma Tanımı:** Varlık içe aktarma ve koordinat hizalama testleri yeşil.

### `HYD-F08-04` — Senaryo, Görev, Rota ve Otonomi Algoritması Yapılandırma Editörü
- **Başlık:** Etkileşimli 2D taktik senaryo/rota editörü ve algoritma parametre paneli
- **Amaç:** Engel, kapı, yasak bölge, hedef kuralı, waypoint dizisi, ortam koşulları ve analiz/planlama/karar/limiter parametrelerini görsel olarak düzenleyip doğrudan simülasyon koşusu başlatmak.
- **Etkilenen Modüller:** `src/Hydronom.Studio/Views/ScenarioEditor/`, `ViewModels/ScenarioEditorViewModel.cs`, `src/Hydronom.Runtime/Scenarios/`.
- **Ön Koşullar:** `HYD-F08-01`, `HYD-F06-02`.
- **Somut Değişiklikler:** 2D harita tuvali üzerinde nesne/waypoint düzenleme, JSON senaryo doğrulama, algoritma profili seçimi ve başsız simülasyon koşusu tetikleme.
- **Teknik Kabul Kriterleri:** Editörde oluşturulan senaryo `ScenarioLoader` + `RuntimeAutonomyHost` tarafından hatasız yüklenip yürütülür.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Studio.Tests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F08-01`, `HYD-F06-02`
- **Tamamlanma Tanımı:** Senaryo oluşturma→kaydetme→Runtime yürütme entegrasyon testi yeşil.

### `HYD-F08-05` — Telemetri Grafikleri, Zaman Çizelgesi Replay, Hata Ayıklama ve Raporlama
- **Başlık:** Sınırlı bellekli zaman serisi grafikleri, replay zaman çizelgesi ve sonuç raporlayıcısı (`M07.03`, `M07.04`)
- **Amaç:** Canlı veya `HydronomRunArchive` kayıtlı telemetriyi, 8 bileşenli füzyon kanıtını, limiter/allocator raporlarını, olay/hata kayıtlarını zaman çizelgesi üzerinde incelemek ve rapor dışa aktarmak.
- **Etkilenen Modüller:** `src/Hydronom.Studio/Views/Telemetry/`, `Views/Replay/`, `ViewModels/ReplayTimelineViewModel.cs`, `src/Hydronom.Data/`.
- **Ön Koşullar:** `HYD-F08-01`, `HYD-F13-01`.
- **Somut Değişiklikler:** Sabit kapasiteli halka tamponlu (ring-buffer) grafikler, scrub/play/pause/step replay kontrolleri, dijital ikiz gerçek-vs-sim hata grafiği, CSV/JSON/Markdown rapor üretimi.
- **Teknik Kabul Kriterleri:** 100.000 noktalı kayıtta bellek kullanımı sabit üst sınır içinde kalır; replay imleci hareket ettirildiğinde tüm paneller aynı UTC zamanına senkronlanır.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Studio.Tests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F08-01`, `HYD-F13-01`
- **Tamamlanma Tanımı:** Zaman serisi, replay senkronizasyonu ve dışa aktarma testleri yeşil.

---

## Faz 09 — `Hydronom.Visualization` — Rust + wgpu 3D Görselleştirme Motoru

### `HYD-F09-01` — Rust Görselleştirme Workspace ve Sürümlü Sahne Sözleşmesi (`hydronom-viz-core` + `VizSceneDeltaV1`)
- **Başlık:** `visualization/` Rust workspace, `wgpu` cihaz başlatma ve sürümlü sahne sözleşmesi
- **Amaç:** Gömülü `hydrust/` no_std çekirdeğini kirletmeden ayrı `visualization/` Rust çalışma alanında `hydronom-viz-core` (`wgpu`) çekirdeğini ve .NET ↔ Rust ortak `VizSceneDeltaV1` sahne/kamera/animasyon sözleşmesini kurmak.
- **Etkilenen Modüller:** `visualization/Cargo.toml`, `visualization/crates/hydronom-viz-core/` (yeni), `src/Hydronom.Contracts/Visualization/VizSceneDeltaV1.cs` (yeni), `tests/Hydronom.Visualization.ContractTests/` (yeni).
- **Ön Koşullar:** `HYD-F03-03`, `HYD-F08-01`.
- **Somut Değişiklikler:**
  1. Sahne grafiği düğümleri (araç, eklem/pervane, engel, rota/waypoint, sensör konisi/LiDAR nokta bulutu, çevre parametreleri), kamera kipi (serbest, takip, yörünge, sinematik) ve sürümlü ikili/JSON delta çözücüsünü Rust'ta yaz.
  2. Başsız (`wgpu` yazılım/GPU adaptörüyle offscreen doku) birim ve altın-vektör sözleşme testleri ekle.
- **Teknik Kabul Kriterleri:** `cargo test --manifest-path visualization/Cargo.toml --locked` ve C#↔Rust ortak sözleşme testi yeşil; bozuk sahne deltası panic üretmeden yapısal hata döner.
- **Çalıştırılacak Testler:** `cargo test --manifest-path visualization/Cargo.toml --locked`, `dotnet test tests/Hydronom.Visualization.ContractTests`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F03-03`, `HYD-F08-01`
- **Tamamlanma Tanımı:** Rust çekirdek + ortak C#/Rust sözleşme testleri yeşil.

### `HYD-F09-02` — Güvenli Native C-ABI Köprüsü (`hydronom-viz-ffi`) ve Avalonia `NativeControlHost` Entegrasyonu
- **Başlık:** Studio içine gömülü sıfır-kopya `wgpu` 3D viewport ve çökme izolasyonu
- **Amaç:** `hydronom-viz-ffi` (`cdylib`) üzerinden Avalonia `NativeControlHost` pencere koluna (`HWND` / `X11` / `Wayland`) canlı 3D sahne bağlamak; her FFI çağrısında `panic::catch_unwind`, yaşam süresi kolu doğrulaması ve GPU/sürücü hatasında Studio'nun 2D/Ops ekranlarını düşürmeden güvenli geri dönüş sağlamak.
- **Etkilenen Modüller:** `visualization/crates/hydronom-viz-ffi/` (yeni), `src/Hydronom.Studio/Visualization/NativeVizBridge.cs`, `VizViewportHost.cs`, `tests/Hydronom.Visualization.ContractTests/`.
- **Ön Koşullar:** `HYD-F09-01`, `HYD-F08-01`.
- **Somut Değişiklikler:** C-ABI fonksiyon seti (`viz_create`, `viz_resize`, `viz_apply_delta`, `viz_render_frame`, `viz_get_stats`, `viz_destroy`), sürüm tokalaşması (`viz_abi_version`), P/Invoke sarmalayıcı, Avalonia `NativeControlHost` bileşeni ve FFI yaşam döngüsü/hata testi.
- **Teknik Kabul Kriterleri:** ABI sürüm uyuşmazlığı reddedilir; geçersiz delta veya pencere yeniden boyutlandırmada bellek sızıntısı ve süreç çökmesi olmaz; otonomi döngüsüne 0 bağımlılık vardır.
- **Çalıştırılacak Testler:** `cargo test`, `dotnet test tests/Hydronom.Visualization.ContractTests`, `dotnet test tests/Hydronom.Studio.Tests`.
- **Tahmini Karmaşıklık:** XL
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F09-01`, `HYD-F08-01`
- **Tamamlanma Tanımı:** C-ABI sözleşme, bellek temizliği ve Studio viewport barındırma testleri yeşil.

### `HYD-F09-03` — PBR Materyaller, Işıklandırma, Su Yüzeyi/Su Altı ve Arazi/Atmosfer Render Boru Hattı
- **Başlık:** Çok alanlı çevre görselleştirmesi (deniz, su altı, kara, gökyüzü) ve glTF mesh yükleyici
- **Amaç:** glTF/GLB araç ve engel mesh'lerini PBR materyal, yönlü güneş/gölge haritası, atmosfer/gökyüzü, dalgalı su yüzeyi, su altı derinlik sisi/sönümlemesi ve kara araçları için yükseklik haritası arazisiyle render etmek.
- **Etkilenen Modüller:** `visualization/crates/hydronom-viz-core/src/render/` (PBR, shadow, water, underwater, terrain, sky, gltf_loader).
- **Ön Koşullar:** `HYD-F09-01`, `HYD-F08-03`.
- **Somut Değişiklikler:** PBR + gölge boru hattı, su yüzeyi ve su altı hacimsel sis shader'ları (WGSL), arazi mesh üretici, GPU doku/tampon bütçe yöneticisi.
- **Teknik Kabul Kriterleri:** WGSL shader derleme testleri geçer; başsız offscreen render testi referans sahneden geçerli (sıfır olmayan, bozulmamış) RGBA kare üretir; VRAM üst sınırı aşılmaz.
- **Çalıştırılacak Testler:** `cargo test --manifest-path visualization/Cargo.toml --locked`.
- **Tahmini Karmaşıklık:** XL
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F09-01`, `HYD-F08-03`
- **Tamamlanma Tanımı:** Tüm WGSL boru hatları derlenir ve offscreen kare doğrulaması geçer.

### `HYD-F09-04` — Çoklu Araç Animasyonları, Sensör Görüş Alanları, Rota ve Taktik Katmanlar
- **Başlık:** Pervane/dümen animasyonu, LiDAR/kamera/sonar FOV ve rota/görev görselleştirmesi
- **Amaç:** Canlı veya replay telemetrisinden çoklu araç pozları, aktüatör hızına bağlı pervane/dümen hareketi, sensör FOV konileri, LiDAR ışın/nokta bulutu, planlanan/izlenen rota ve yasak bölgeleri 3D sahnede gerçek zamanlı göstermek.
- **Etkilenen Modüller:** `visualization/crates/hydronom-viz-core/src/scene/`, `src/Hydronom.Studio/Visualization/SceneProjectionAdapter.cs`.
- **Ön Koşullar:** `HYD-F09-02`, `HYD-F09-03`.
- **Somut Değişiklikler:** Instanced mesh + dinamik çizgi/nokta bulutu katmanları, `SceneProjectionAdapter` (Gateway/Data verisinden `VizSceneDeltaV1` üretimi).
- **Teknik Kabul Kriterleri:** 10 eşzamanlı araç + 181 ışınlı LiDAR + rota katmanı ile 60 Hz kare bütçesi (profilleme sayaçlarıyla ölçülü) korunur; otonomi döngüsü bloklanmaz.
- **Çalıştırılacak Testler:** `cargo test`, `dotnet test tests/Hydronom.Visualization.ContractTests`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F09-02`, `HYD-F09-03`
- **Tamamlanma Tanımı:** Çoklu araç ve sensör/rota projeksiyon testleri yeşil.

### `HYD-F09-05` — İzole Başsız Render Worker (`hydronom-viz-worker`), Sinematik Kamera ve Video/Görüntü Çıktısı
- **Başlık:** Çevrimdışı yüksek kaliteli kare dizisi/video üretimi ve GPU performans profilleme
- **Amaç:** `HydronomRunArchive` kaydından sinematik kamera anahtar kareleriyle Studio'yu dondurmadan ayrı süreçte deterministik PNG/MP4 video çıktısı ve kare süresi/VRAM profili üretmek.
- **Etkilenen Modüller:** `visualization/crates/hydronom-viz-worker/` (yeni), `src/Hydronom.Studio/Services/VideoExportService.cs`.
- **Ön Koşullar:** `HYD-F09-03`, `HYD-F09-04`, `HYD-F13-01`.
- **Somut Değişiklikler:** Kamera spline anahtar kareleri, offscreen render döngüsü, kare dizisi + harici/sistem FFmpeg veya yerleşik kapsayıcı entegrasyonu, iptal edilebilir worker yaşam döngüsü ve GPU zamanlama raporu.
- **Teknik Kabul Kriterleri:** Örnek 2 saniyelik replay kaydından beklenen kare sayısında deterministik görüntü çıktısı üretilir; worker iptal edildiğinde 2 sn içinde temiz sonlanır.
- **Çalıştırılacak Testler:** `cargo test`, `dotnet test tests/Hydronom.Studio.Tests`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P2
- **Bağımlılıklar:** `HYD-F09-03`, `HYD-F09-04`, `HYD-F13-01`
- **Tamamlanma Tanımı:** Çevrimdışı render worker ve iptal testleri yeşil.

---

## Faz 10 — `Hydronom.Ops` — Studio Ops ve Web Ops Ortak Operasyon Bütünleşmesi

### `HYD-F10-01` — Ortak Operasyon İstemci Çekirdeği (`Hydronom.Ops.Client`) ve Gateway API v2 Bütünleştirmesi
- **Başlık:** Studio Ops'un Web Ops ile aynı Gateway HTTP/WS sözleşmesini kullanan paylaşılan istemci katmanı
- **Amaç:** `Hydronom.Studio.Client`'ı canlı WebSocket telemetri akışı, tazelik/kopma izleme, çoklu araç seçimi, alarm/olay akışı ve RBAC'li komut/ACK çağrılarını destekleyen ortak `Hydronom.Ops.Client` katmanına yükseltmek (iş mantığı kopyalamasını önlemek).
- **Etkilenen Modüller:** `src/Hydronom.Studio.Client/` (veya `Hydronom.Ops.Client`), `src/HydronomOps.Gateway/Endpoints/`, `tests/Hydronom.Studio.ContractSmokeTest/`.
- **Ön Koşullar:** `HYD-F03-03`, `HYD-F07-02`, `HYD-F07-03`.
- **Somut Değişiklikler:** WebSocket otomatik yeniden bağlantı, üstel geri çekilme, `Hydronom.Contracts` doğrulamalı durum akışı ve `SendCommandAsync(OperatorCommandV1)` istemci metotları.
- **Teknik Kabul Kriterleri:** Canlı Gateway ile bağlanma, akış alma, kopmada bayat/bağlantı kesik durumuna geçiş, yeniden bağlanma ve yetkilendirilmiş komut ACK doğrulaması geçer.
- **Çalıştırılacak Testler:** `Hydronom.Studio.ContractSmokeTest`, `dotnet test tests/Hydronom.Security.Tests`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F03-03`, `HYD-F07-02`, `HYD-F07-03`
- **Tamamlanma Tanımı:** Paylaşılan Ops istemcisi canlı Gateway testlerinden geçer.

### `HYD-F10-02` — Bütünleşik **Studio Ops** Ekranlarının Uygulanması (`Hydronom.Studio`)
- **Başlık:** Studio içinde tam işlevli canlı operasyon, harita, alarm ve yetkilendirilmiş komut ekranları (`M07.07`)
- **Amaç:** Ayrı bir Ops uygulaması açmadan Studio içinde canlı çoklu araç izleme, 2D/3D taktik harita, sensör/füzyon bileşen sağlığı, alarm/olay günlüğü ve çift onaylı görev başlatma/durdurma/EStop ekranlarını sağlamak.
- **Etkilenen Modüller:** `src/Hydronom.Studio/Views/Ops/`, `ViewModels/Ops/`.
- **Ön Koşullar:** `HYD-F08-01`, `HYD-F10-01`.
- **Somut Değişiklikler:** Filo özet kartları, canlı 2D harita + isteğe bağlı 3D viewport bağlantısı, simülasyon vs fiziksel alan rozetinin yüksek görünürlükle gösterimi, rol bazlı komut etkinleştirme (`Observer`'da kapalı, `Operator`/`SafetyOfficer`'da açık), EStop anlık erişimi.
- **Teknik Kabul Kriterleri:** Simülasyon telemetrisi açıkça `SIM` etiketiyle görünür; `Observer` rolünde komutlar devre dışı; bağlantı koptuğunda bayat veri açıkça uyarılır ve komutlar engellenir.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Studio.Tests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F08-01`, `HYD-F10-01`
- **Tamamlanma Tanımı:** Studio Ops ekranları gerçek Gateway akışı ve headless UI testleriyle doğrulanmış.

### `HYD-F10-03` — Web Ops (`hydronom-web`) Sözleşme Hizalama, Boş Şema Temizliği ve Mock Akış İzolasyonu
- **Başlık:** `hydronom-web` telemetri şemalarının Gateway `Hydronom.Contracts` ile hizalanması ve mock verinin üretimden yalıtılması
- **Amaç:** `hydronom-ops/apps/hydronom-web/src/entities/telemetry/` altındaki 4 boş (0 byte) dosyayı gerçek sürümlü şemalarla (Zod/TypeScript) doldurmak; `dispatchGatewayMessage.ts`'yi tekilleştirilmiş şema doğrulamasına bağlamak; `startMockGatewayStream.ts`'yi yalnızca açık geliştirme bayrağına kilitlemek ve RBAC token + komut/ACK akışını eklemek.
- **Etkilenen Modüller:** `hydronom-ops/apps/hydronom-web/src/entities/telemetry/*`, `src/app/gateway/dispatchGatewayMessage.ts`, `src/app/gateway/startMockGatewayStream.ts`, `src/pages/mission-control/MissionControlPage.tsx`, `src/pages/sensors/SensorsPage.tsx`.
- **Ön Koşullar:** `HYD-F03-03`, `HYD-F07-02`, `HYD-F07-03`.
- **Somut Değişiklikler:**
  1. 4 boş dosyayı (`telemetry.types.ts`, `telemetry.schemas.ts`, `gateway-events.ts`, `normalize-gateway-payload.ts`) `Hydronom.Contracts` JSON sözleşmesine birebir uyumlu doldur.
  2. Üretim build'inde (`import.meta.env.PROD`) mock akışı devre dışı bırak; simülasyon provenance (`isSimulated`, `fusionInputDomain`, 8 bileşen modu) ve bağlantı kesintisi uyarılarını tüm ilgili sayfalarda göster.
  3. Vitest/TypeScript şema ve golden-vector sözleşme testleri ekle.
- **Teknik Kabul Kriterleri:** `npm run build` ve yeni `npm test` yeşil; 0 byte kaynak dosya kalmaz; C# Gateway'den üretilen örnek JSON'lar Web Ops doğrulayıcısından kayıpsız geçer.
- **Çalıştırılacak Testler:** `npm ci`, `npm test`, `npm run build` (`hydronom-ops/apps/hydronom-web`).
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F03-03`, `HYD-F07-02`, `HYD-F07-03`
- **Tamamlanma Tanımı:** Web Ops ve Studio Ops aynı Gateway sözleşmesini paylaşıyor ve doğruluyor.

### `HYD-F10-04` — Studio Ops ↔ Web Ops Eşdeğerlik ve Eşzamanlı Çoklu İstemci Kabul Testi
- **Başlık:** Studio Ops istemcisi ve Web Ops'un aynı canlı Gateway üzerinde tutarlı durum/komut davranışı
- **Amaç:** İki farklı istemcinin aynı anda bağlıyken aynı araç durumunu, aynı alarmı, aynı yetki reddini ve aynı görev geçmişini gördüğünü otomatik doğrulamak.
- **Etkilenen Modüller:** `tests/Hydronom.Autonomy.AcceptanceTests/OpsParityTests.cs`.
- **Ön Koşullar:** `HYD-F10-02`, `HYD-F10-03`.
- **Somut Değişiklikler:** İki eşzamanlı istemci oturumu (`Observer` + `Operator`) ile Gateway senaryosu: komut gönderimi, ACK yayını, bağlantı kopması ve yeniden senkronizasyon doğrulaması.
- **Teknik Kabul Kriterleri:** Her iki istemci aynı revizyon, aynı provenance ve aynı denetim olayını gözlemler; iş mantığı ayrışması yoktur.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Autonomy.AcceptanceTests`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F10-02`, `HYD-F10-03`
- **Tamamlanma Tanımı:** Çoklu istemci parite testi yeşil.

---

## Faz 11 — `Hydronom.AI` — Model/Deney Defteri, Uzmanlar ve Güvenlik Sınırları

### `HYD-F11-01` — İçerik Adresli Model/Veri Kümesi Defteri ve SHA-256 Doğrulama (`C02`)
- **Başlık:** Değişmez artifact doğrulaması, deney defteri ve sürüm geri alma mekanizması
- **Amaç:** `COGNITION.md`'deki `C02` kapısını gerçekleştirmek: gerçek dosya baytları üzerinden SHA-256 doğrulama, veri kümesi soy kütüğü (lineage), eğitim/değerlendirme ayrımı (held-out split) ve onaylı sürüm terfi/geri alma.
- **Etkilenen Modüller:** `src/Hydronom.Core/Cognition/Registry/` (yeni), `src/Hydronom.AI/Registry/ArtifactVerifier.cs` (yeni), `tests/Hydronom.AI.Tests/` (yeni xUnit).
- **Ön Koşullar:** `HYD-F13-01`.
- **Somut Değişiklikler:** Manifest şeması, gerçek dosya SHA-256 doğrulayıcı (değiştirilmiş tek byte yüklemeyi reddeder), model sürüm geri alma ve kendi kendini onaylama yasağı.
- **Teknik Kabul Kriterleri:** Bozuk/değiştirilmiş artifact kesin reddedilir; geçerli kayıt deterministik olarak yeniden üretilebilir.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.AI.Tests -c Release`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F13-01`
- **Tamamlanma Tanımı:** `C02` kabul kapısı yeşil.

### `HYD-F11-02` — İstatistiksel Sensör Anomali Tespiti ve Belirsizlik Kalibrasyonu (`C03`)
- **Başlık:** Sensör sapması, donması ve fizik-kestirim çelişkisi için açıklanabilir anomali dedektörü
- **Amaç:** EKF/CDSE yenilik (innovation) artıkları ve fiziksel tutarlılık kullanarak sensör donması, ani sıçrama ve sapmaları zamanında işaretleyip `World`/`StateAuthority`'ye tipli uyarı sunmak.
- **Etkilenen Modüller:** `src/Hydronom.AI/Anomaly/SensorAnomalyDetector.cs` (yeni), `src/Hydronom.Runtime/Cognition/`, `tests/Hydronom.AI.Tests/`.
- **Ön Koşullar:** `HYD-F05-02`, `HYD-F06-04`.
- **Somut Değişiklikler:** Kayan pencere yenilik testi + donma/sıfır-varyans dedektörü + açıklanabilir `DecisionAuditRecord` çıktısı.
- **Teknik Kabul Kriterleri:** Enjekte edilen sensör donması ve 5σ sıçrama `< 5` örnekle yakalanır; temiz sensör verisinde yanlış pozitif oranı `< 1%`.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.AI.Tests -c Release`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F05-02`, `HYD-F06-04`
- **Tamamlanma Tanımı:** Anomali tespiti ve belirsizlik kalibrasyon testleri yeşil.

### `HYD-F11-03` — Çevrimdışı Fizik Parametre Tanımlama ve Sınırlı Artık Değerlendirme (`C05`–`C06` Temeli)
- **Başlık:** Kayıtlı SIL/deney verisinden sürüklenme/kütle parametre tanımlama ve A/B karşılaştırma hattı
- **Amaç:** Canlı fiziği asla doğrudan değiştirmeden, `HydronomRunArchive` verisinden çevrimdışı sistem tanımlama (sürüklenme/itki katsayısı kalibrasyonu) yaparak aday profil yaması üretmek ve held-out senaryoda A/B hata karşılaştırması sunmak.
- **Etkilenen Modüller:** `src/Hydronom.AI/Identification/` (yeni), `src/Hydronom.Simulation/Experiments/ParameterCalibrationEvaluator.cs`, `tests/Hydronom.AI.Tests/`.
- **Ön Koşullar:** `HYD-F11-01`, `HYD-F06-02`, `HYD-F13-02`.
- **Somut Değişiklikler:** Fiziksel sınır kısıtlı (pozitif kütle/sürüklenme) çevrimdışı parametre kestirici, held-out doğrulama ve sürümlü profil aday çıktısı.
- **Teknik Kabul Kriterleri:** Bozuk başlangıç sürüklenme parametreli simülasyon kaydından gerçek katsayı `< 5%` hata ile geri kazanılır; aday canlı fiziği otomatik ezmez.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.AI.Tests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P2
- **Bağımlılıklar:** `HYD-F11-01`, `HYD-F06-02`, `HYD-F13-02`
- **Tamamlanma Tanımı:** Çevrimdışı kalibrasyon A/B testleri yeşil.

### `HYD-F11-04` — Güvenlik-Filtreli Görev Optimizasyonu ve Kısıtlı RL SIL Hattı (`C07`)
- **Başlık:** Enerji/risk kısıtlı görev sıralama optimizasyonu ve güvenlik-filtreli politika değerlendirme arayüzü
- **Amaç:** Çok hedefli görevlerde enerji/risk/süre maliyetini optimize eden klasik + öğrenilmiş politika arayüzünü (`IMissionPolicyAdvisor`) kurmak; her politika önerisinin `SafetyLimiter` ve deterministik uygulanabilirlik kapısından geçmesini zorunlu kılmak.
- **Etkilenen Modüller:** `src/Hydronom.AI/Optimization/` (yeni), `src/Hydronom.Core/Cognition/Policy/`, `tests/Hydronom.AI.Tests/`.
- **Ön Koşullar:** `HYD-F11-01`, `HYD-F06-05`, `HYD-F05-03`.
- **Somut Değişiklikler:** Kısıtlı görev sıralayıcı (referans klasik çözücü), güvenlik aksiyon filtresi, held-out SIL senaryolarında referans-vs-aday karşılaştırma koşucusu; doğrudan aktüatör yetkisi kesinlikle kapalı.
- **Teknik Kabul Kriterleri:** Yasak bölge ihlali veya enerji bütçesi aşımı öneren her aday %100 reddedilir/filtrelenir; kabul edilen öneriler deterministik olarak ölçülür.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.AI.Tests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P2
- **Bağımlılıklar:** `HYD-F11-01`, `HYD-F06-05`, `HYD-F05-03`
- **Tamamlanma Tanımı:** Güvenlik filtresi ve SIL politika karşılaştırma testleri yeşil.

### `HYD-F11-05` — Şema ve Kısıt Doğrulamalı SLM Görev Taslağı + İzole Çıkarım İşçisi (`C08`–`C09`)
- **Başlık:** Tipli SLM görev taslağı (hash-bağlı operatör onayı) ve zaman aşımı/karantina korumalı çıkarım işçisi
- **Amaç:** Mevcut `AiSafetyGate` ve `AiPlanValidator`'ı gerçek geometri/yetenek/enerji ön kontrolüne ve sürüm-bağlı operatör onay özetine yükseltmek; çıkarım zaman aşımında izole karantina uygulamak.
- **Etkilenen Modüller:** `src/Hydronom.AI/Safety/AiSafetyGate.cs`, `src/Hydronom.AI/Planning/Validation/AiPlanValidator.cs`, `src/Hydronom.Runtime/Cognition/RuntimeCognitionHost.cs`, `tests/Hydronom.AI.Tests/`.
- **Ön Koşullar:** `HYD-F11-01`, `HYD-F07-02`.
- **Somut Değişiklikler:** Tipli görev taslağı JSON şeması, dünya/görev revizyonu değiştiğinde taslak onayının otomatik iptali, adversarial/bozuk LLM yanıtı reddi, zaman aşımı karantinası ve açıklanabilir karar izi.
- **Teknik Kabul Kriterleri:** Bozuk/saldırgan LLM çıktısı ve revizyonu eskimiş onay %100 reddedilir; çıkarım zaman aşımı kontrol döngüsü tick süresini etkilemez.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.AI.Tests -c Release`, `Hydronom.AI.GroundStationSmokeTest`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F11-01`, `HYD-F07-02`
- **Tamamlanma Tanımı:** `C08`/`C09` güvenlik ve izolasyon testleri yeşil.

---

## Faz 12 — `Hydronom.Fleet` — Çoklu Araç Koordinasyonu ve Filo Yönetimi

### `HYD-F12-01` — Canlı Çoklu Araç Kaydı, Gateway Filo Durumu ve Heterojen Görev Tahsisi
- **Başlık:** `Hydronom.GroundStation` filo kayıt ve uyumluluk motorunun canlı çoklu Runtime/Gateway'e bağlanması (`M09.01`)
- **Amaç:** Mevcut `GroundStation` filo/tahsis kodunu canlı çoklu araç telemetri akışına bağlamak; USV + UUV + Mini ROV / UGV profillerini yeteneklerine göre görevlere atamak ve Gateway/Studio/Web Ops'ta çoklu araç görünürlüğü sağlamak.
- **Etkilenen Modüller:** `src/Hydronom.GroundStation/`, `src/HydronomOps.Gateway/Services/State/GatewayStateStore.cs` (çoklu araç haritası), `src/Hydronom.Runtime/Fleet/VehicleFleetAgent.cs`, `tests/Hydronom.Fleet.Tests/` (yeni xUnit).
- **Ön Koşullar:** `HYD-F05-01`, `HYD-F07-03`.
- **Somut Değişiklikler:** `GatewayStateStore`'u tek araçtan `VehicleId` bazlı çoklu araç koleksiyonuna genişlet (mevcut tek araç endpoint'leriyle geriye uyumlu); `GroundStation` canlı filo kaydı + görev dağıtıcısı entegrasyonu.
- **Teknik Kabul Kriterleri:** 3 eşzamanlı simülasyon aracı (`USV`, `UUV`, `UGV`) aynı Gateway üzerinden izlenir; su altı görevi yalnızca uyumlu UUV'ye atanır, yüzey aracı reddedilir.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Fleet.Tests -c Release`, `Hydronom.GroundStation.SmokeTest`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P2
- **Bağımlılıklar:** `HYD-F05-01`, `HYD-F07-03`
- **Tamamlanma Tanımı:** Çoklu araç kaydı ve heterojen görev tahsisi canlı entegrasyon testleri yeşil.

### `HYD-F12-02` — Araçlar Arası (V2V) Durum Paylaşımı, Lider-Takipçi ve Çarpışmadan Kaçınma
- **Başlık:** Koordineli çoklu araç hareketi ve dağıtık çarpışma önleme (`M09.02`)
- **Amaç:** Birden fazla aracın konum/hız niyetlerini paylaşıp öncelik/koridor kurallarıyla birbirinden güvenli mesafeyi korumasını ve lider-takipçi formasyonunda hareket etmesini sağlamak.
- **Etkilenen Modüller:** `src/Hydronom.Core/Fleet/`, `src/Hydronom.Runtime/Fleet/VehicleFleetAgent.cs`, `src/Hydronom.GroundStation/Coordination/`, `tests/Hydronom.Fleet.Tests/`.
- **Ön Koşullar:** `HYD-F12-01`, `HYD-F05-03`.
- **Somut Değişiklikler:** V2V durum zarfı, eşler arası güvenlik yarıçapı (mutually-aware avoidance), lider-takipçi görev koordinatörü.
- **Teknik Kabul Kriterleri:** Kesişen rotalı 3 araç senaryosunda hiçbir çift arası mesafe tanımlı minimum ayırma yarıçapının altına düşmez; tüm araçlar görevini tamamlar.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Fleet.Tests -c Release`.
- **Tahmini Karmaşıklık:** XL
- **Öncelik:** P2
- **Bağımlılıklar:** `HYD-F12-01`, `HYD-F05-03`
- **Tamamlanma Tanımı:** Kesişen rota çarpışmadan kaçınma ve lider-takipçi kabul testleri yeşil.

### `HYD-F12-03` — Filo Bağlantı Kaybı, Çelişki Çözümü ve Yerel Otonom Gerileme
- **Başlık:** Yer istasyonu/V2V bağlantısı koptuğunda araçların yerel emniyet ve görev kurtarma davranışı
- **Amaç:** Filo koordinatörü veya V2V bağlantısı kesildiğinde her aracın yerel `Runtime` politikasına (güvenli duruş, yüzeye çıkış veya eve dönüş) otonom geçmesini ve bağlantı geri geldiğinde görev revizyonu çakışmalarını güvenli çözmesini doğrulamak.
- **Etkilenen Modüller:** `src/Hydronom.Runtime/Fleet/`, `src/Hydronom.GroundStation/LinkHealth/`, `tests/Hydronom.Fleet.Tests/`.
- **Ön Koşullar:** `HYD-F12-02`, `HYD-F07-04`.
- **Somut Değişiklikler:** Bağlantı kaybı politikası, revizyon bazlı çelişki çözümü (eski yer istasyonu komutu yeni yerel acil durumu ezemez), ağ bölünmesi (split-brain) testi.
- **Teknik Kabul Kriterleri:** Ağ bölünmesinde hiçbir araç kontrolsüz hareket etmez; yerel emniyet katmanı her koşulda uzaktan komutun üstündedir.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Fleet.Tests -c Release`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P2
- **Bağımlılıklar:** `HYD-F12-02`, `HYD-F07-04`
- **Tamamlanma Tanımı:** Ağ bölünmesi ve kurtarma testleri yeşil.

---

## Faz 13 — `Hydronom.Data` ve Dijital İkiz Altyapısı

### `HYD-F13-01` — `Hydronom.Data` Projesi ve Değişmez Kayıt Arşivi (`HydronomRunArchive v1`)
- **Başlık:** Zaman serisi, olay, komut/ACK ve konfigürasyon anlık görüntüsü kayıtçısı/okuyucusu
- **Amaç:** Her simülasyon veya operasyon koşusunu; git/sürüm bilgisi, araç profili hash'i, senaryo hash'i, simülasyon tohumu, telemetri zaman serisi, olaylar ve karar kayıtlarıyla tek bir değişmez ve indekslenmiş arşiv formatında saklamak.
- **Etkilenen Modüller:** `src/Hydronom.Data/Hydronom.Data.csproj` (yeni), `Hydronom.sln`, `src/Hydronom.Runtime/`, `src/HydronomOps.Gateway/`, `tests/Hydronom.Data.Tests/` (yeni xUnit).
- **Ön Koşullar:** `HYD-F03-01`, `HYD-F03-03`.
- **Somut Değişiklikler:** Manifest (SHA-256 doğrulamalı), zaman indeksli stream yazıcı/okuyucu, bozuk kayıt tespiti, CSV/JSON/NDJSON dışa aktarıcı.
- **Teknik Kabul Kriterleri:** Yazılan 10.000 çerçevelik kayıt kayıpsız geri okunur; rasgele zaman erişimi (`Seek(utc)`) `< 10 ms`; değiştirilmiş arşiv manifest doğrulamasında reddedilir.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Data.Tests -c Release`, `scripts/check-repository.ps1`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F03-01`, `HYD-F03-03`
- **Tamamlanma Tanımı:** Kayıt/okuma/bütünlük/dışa aktarma testleri yeşil.

### `HYD-F13-02` — Dosya Tabanlı Deterministik Replay Motoru ve Dijital İkiz Karşılaştırıcısı
- **Başlık:** Kayıt tekrar oynatma ve referans-vs-simülasyon sapma (residual) analizi (`M06.06`)
- **Amaç:** `HydronomRunArchive` kaydını tekrar oynatarak aynı girdiler altında yeni algoritma veya kalibre edilmiş dijital ikiz modelinin eski koşuya göre konum, hız, yönelim, itki ve enerji farklarını ölçmek.
- **Etkilenen Modüller:** `src/Hydronom.Data/Replay/RunArchiveReplayer.cs`, `src/Hydronom.Data/DigitalTwin/TwinComparisonService.cs`, `tests/Hydronom.Data.Tests/`.
- **Ön Koşullar:** `HYD-F13-01`, `HYD-F06-01`.
- **Somut Değişiklikler:** Zaman hizalı karşılaştırma (RMSE, max sapma, faz gecikmesi, enerji farkı), regresyon eşik denetleyicisi.
- **Teknik Kabul Kriterleri:** Aynı model+tohum replay'inde sapma `0.0` (`< 1e-12`); kasıtlı parametre bozulmasında sapma raporu doğru ekseni ve büyüklüğü bildirir.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Data.Tests -c Release`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F13-01`, `HYD-F06-01`
- **Tamamlanma Tanımı:** Replay ve dijital ikiz karşılaştırma testleri yeşil.

### `HYD-F13-03` — Araç Konfigürasyon Geçmişi ve Deney Veri Kümesi Yönetimi
- **Başlık:** Parametre sürümleme, profil değişiklik izi ve deney veri kümesi paketleme
- **Amaç:** Birden çok koşuyu (ör. Monte Carlo veya parametre taraması) tek deney veri kümesi olarak gruplamak, profil/parametre geçmişini karşılaştırmak ve `C02` model eğitimi/değerlendirmesi için temiz veri kesitleri (train/val/test) üretmek.
- **Etkilenen Modüller:** `src/Hydronom.Data/Datasets/`, `src/Hydronom.Data/Versioning/`, `tests/Hydronom.Data.Tests/`.
- **Ön Koşullar:** `HYD-F13-01`.
- **Somut Değişiklikler:** Deney grubu manifesti, profil diff izleyici, tekrarlanabilir deterministik veri bölme aracı.
- **Teknik Kabul Kriterleri:** Aynı girdi koşularından üretilen veri kümesi özeti (SHA-256) tekrarlanabilir; sızdırmasız (leak-free) koşu bazlı split doğrulanır.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Data.Tests -c Release`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P2
- **Bağımlılıklar:** `HYD-F13-01`
- **Tamamlanma Tanımı:** Konfigürasyon sürümleme ve veri kümesi bölme testleri yeşil.

---

## Faz 14 — Hydronom Developer Platform — SDK, Eklentiler, CLI ve Paketleme

### `HYD-F14-01` — Araç Profili JSON Schema ve Genişletilebilirlik SDK Arayüzleri
- **Başlık:** Harici araç, sensör, aktüatör, dinamik ve algoritma eklentileri için sürümlü SDK sözleşmeleri
- **Amaç:** Üçüncü taraf veya yeni araç geliştiricilerinin çekirdeği değiştirmeden yeni araç profili, sensör adaptörü, dinamik model veya planlama stratejisi ekleyebileceği, güvenlik sınırlarını aşamayan eklenti yükleme ve şema doğrulama SDK'sını oluşturmak.
- **Etkilenen Modüller:** `src/Hydronom.Sdk/` (yeni), `schemas/vehicle-profile.v1.schema.json` (yeni), `schemas/scenario.v1.schema.json` (yeni), `tests/Hydronom.Sdk.Tests/` (yeni).
- **Ön Koşullar:** `HYD-F03-03`, `HYD-F03-04`, `HYD-F06-01`.
- **Somut Değişiklikler:** JSON Schema dosyaları, `IHydronomPlugin` + sürüm uyumluluk kontrolü, emniyet katmanını devre dışı bırakmaya çalışan eklenti reddi, örnek 1 yeni araç eklenti projesi.
- **Teknik Kabul Kriterleri:** Örnek harici eklenti çekirdek kaynak kodu değiştirilmeden yüklenip simülasyon görevi tamamlar; uyumsuz API sürümlü eklenti reddedilir.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Sdk.Tests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P2
- **Bağımlılıklar:** `HYD-F03-03`, `HYD-F03-04`, `HYD-F06-01`
- **Tamamlanma Tanımı:** SDK şema, eklenti yükleme ve sürüm reddi testleri yeşil.

### `HYD-F14-02` — Birleşik Geliştirici CLI Aracı (`hydronom-cli`)
- **Başlık:** Profil/senaryo doğrulama, başsız simülasyon/Monte Carlo, replay ve kabul koşusu CLI'ı
- **Amaç:** Dağınık betikler yerine geliştiricilerin ve CI'ın tek araçla (`hydronom validate`, `hydronom sim run`, `hydronom replay diff`, `hydronom archive export`) çalışmasını sağlamak.
- **Etkilenen Modüller:** `src/Hydronom.Cli/` (yeni), `Hydronom.sln`, `tests/Hydronom.Sdk.Tests/`.
- **Ön Koşullar:** `HYD-F14-01`, `HYD-F13-02`, `HYD-F06-05`.
- **Somut Değişiklikler:** Komut ayrıştırıcı, makine okunabilir JSON + insan okunabilir tablo çıktıları, deterministik çıkış kodları.
- **Teknik Kabul Kriterleri:** Tüm CLI alt komutları geçerli ve geçersiz girdilerde doğru çıkış kodu ve yapısal rapor döndürür.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Sdk.Tests -c Release`.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P2
- **Bağımlılıklar:** `HYD-F14-01`, `HYD-F13-02`, `HYD-F06-05`
- **Tamamlanma Tanımı:** CLI entegrasyon testleri yeşil.

### `HYD-F14-03` — API Belgeleri, Örnek Projeler ve SemVer Paketleme
- **Başlık:** Dahili NuGet paketleme, geliştirici hızlı başlangıç kılavuzu ve API belgeleri (`M07.08`, `M09.06`)
- **Amaç:** `Hydronom.Contracts`, `Hydronom.Core`, `Hydronom.Simulation`, `Hydronom.Sdk` paketlerinin sürümlü derlenebilirliğini, örnek projeleri ve Studio Windows/Linux dağıtım paketlerini doğrulamak.
- **Etkilenen Modüller:** `docs/developer/` (yeni), `examples/` (yeni), `.csproj` paket meta verileri, `.github/workflows/`.
- **Ön Koşullar:** `HYD-F14-02`, `HYD-F08-01`, `HYD-F09-02`.
- **Somut Değişiklikler:** `dotnet pack -c Release`, Studio self-contained paketleme (Windows/Linux + native Rust `hydronom-viz-ffi` ikilisi dahil) ve geliştirici örnekleri.
- **Teknik Kabul Kriterleri:** Tüm paketler 0 uyarıyla paketlenir; örnek projeler paketlenmiş bağımlılıklarla derlenip geçer.
- **Çalıştırılacak Testler:** `dotnet pack -c Release`, örnek proje derleme ve testleri.
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P2
- **Bağımlılıklar:** `HYD-F14-02`, `HYD-F08-01`, `HYD-F09-02`
- **Tamamlanma Tanımı:** Paketleme ve örnek doğrulamaları yeşil.

---

## Faz 15 — Sistem Çapında Doğrulama, Performans, Soak ve Sürüm Hazırlığı

### `HYD-F15-01` — Uzun Süreli Kararlılık (Soak), Bellek/GC ve Tick Jitter Performans Paketi
- **Başlık:** Uzun süreli otonomi + Gateway + Studio + Rust viewport yük ve kararlılık ölçümü (`M09.05`)
- **Amaç:** 100.000+ deterministik simülasyon tick'i ve çok dakikalık canlı akış altında bellek sızıntısı, kuyruk taşması, tick overrun oranı ve 3D render kare süresi p50/p95/p99 ölçümlerini doğrulamak.
- **Etkilenen Modüller:** `tests/Hydronom.Performance.Tests/` (yeni), `docs/architecture/HYDRONOM_ACCEPTANCE_MATRIX.md`.
- **Ön Koşullar:** `HYD-F09-04`, `HYD-F10-04`, `HYD-F11-05`, `HYD-F12-03`.
- **Somut Değişiklikler:** Otomatik soak koşusu, GC/allocated-bytes bütçesi, kuyruk drop=0 (normal yükte) ve overload'da sınırlı drop doğrulaması, p95/p99 gecikme raporu.
- **Teknik Kabul Kriterleri:** Bellek artışı sabit platoda kalır (sızıntı yok); 3D render yükü altında Runtime kontrol döngüsü p99 jitter eşiği aşılmaz.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Performance.Tests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F09-04`, `HYD-F10-04`, `HYD-F11-05`, `HYD-F12-03`
- **Tamamlanma Tanımı:** Ölçümlü performans ve soak raporu arşivlenmiş.

### `HYD-F15-02` — Sistem Çapında Hata Enjeksiyonu ve Siber/Emniyet Dayanıklılık Kampanyası
- **Başlık:** Birleşik sensör/aktüatör/ağ/kimlik/AI hata enjeksiyonu kabul koşusu
- **Amaç:** Eşzamanlı arızalar altında (ör. GPS kaybı + itici arızası + Gateway kopması + yetkisiz komut + bozuk LLM çıktısı + 3D render hatası) sistemin tüm güvenlik ve bütünlük garantilerini koruduğunu kanıtlamak.
- **Etkilenen Modüller:** `tests/Hydronom.Autonomy.AcceptanceTests/CombinedFaultCampaignTests.cs`.
- **Ön Koşullar:** `HYD-F15-01`.
- **Somut Değişiklikler:** Çoklu bileşik hata senaryoları matrisi ve otomatik olay/denetim doğrulaması.
- **Teknik Kabul Kriterleri:** Hiçbir bileşik arıza senaryosunda kontrolsüz itki, yetkisiz komut kabulü, sahte fiziksel provenance veya süreç çökmesi oluşmaz.
- **Çalıştırılacak Testler:** `dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release`.
- **Tahmini Karmaşıklık:** L
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F15-01`
- **Tamamlanma Tanımı:** Bileşik arıza kampanyası 100% yeşil.

### `HYD-F15-03` — Yazılım Sürüm Kabul Raporu ve Açık Kısıtlar Beyanı
- **Başlık:** Tam ekosistem kabul matrisi kapanışı, tedarik zinciri denetimi ve sürüm notları
- **Amaç:** Tüm yazılım kabul kapılarının (`HYDRONOM_ACCEPTANCE_MATRIX.md`) kanıtlı CI çıktılarını toplamak, `dotnet`/`cargo`/`npm` bağımlılık güvenlik denetimini çalıştırmak ve fiziksel araç / HIL kabulünün ayrı olduğunu açıkça beyan eden yazılım sürüm paketini yayınlamak.
- **Etkilenen Modüller:** `archive/development/`, `README.md`, `docs/architecture/HYDRONOM_ACCEPTANCE_MATRIX.md`, `.github/workflows/`.
- **Ön Koşullar:** `HYD-F15-02`, `HYD-F14-03`.
- **Somut Değişiklikler:** Tam CI koşusu, bağımlılık denetimi (`dotnet list package --vulnerable`, `cargo audit`, `npm audit`), imzalı yazılım sürüm notu ve açık fiziksel sınır beyanı.
- **Teknik Kabul Kriterleri:** Kritik/yüksek bilinen bağımlılık açığı 0; tüm yazılım kabul kapıları kanıtlı CI koşu bağlantılarıyla yeşil; fiziksel hazır olma iddiası yok.
- **Çalıştırılacak Testler:** Tam CI matrisi (Windows + Linux .NET, Rust, Web, Acceptance, Performance).
- **Tahmini Karmaşıklık:** M
- **Öncelik:** P1
- **Bağımlılıklar:** `HYD-F15-02`, `HYD-F14-03`
- **Tamamlanma Tanımı:** Yazılım sürüm paketi ve kabul arşivi tamamlanmış.
