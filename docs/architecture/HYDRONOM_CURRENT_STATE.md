# HYDRONOM — Mevcut Durum ve Doğrulanmış Depo Denetimi

**Denetim Tarihi:** 2026-12-27  
**Yetkili Uzak Depo:** `https://github.com/TunahanDso/Hydronom`  
**Seçilen Çalışma Dizini:** `c:\Users\TunahanDELİSALİHOĞLU\Downloads\Hydronom-main\Hydronom`  
**Senkronize HEAD / `origin/main`:** `24835a108ca2f7b8c9a3bfa65079bed29a0b972d` (`docs: align artifact integrity gate with C02 roadmap`, dal: `main`, uzakla fark: `0 ahead / 0 behind`)  
**Korunan Orijinal Klasör:** `c:\Users\TunahanDELİSALİHOĞLU\Downloads\Hydronom-main\Hydronom-main` (Git reposu olmayan, `68d06b32` civarı ZIP arşivi; el değmeden korundu).

> **Dürüstlük Kuralı:** Bu rapordaki tüm bulgular gerçek kaynak dosyalarının, yapılandırmaların ve çalıştırılan komutların çıktılarından doğrulanmıştır. Derleme başarısı çalışma kanıtı sayılmamıştır; kaynak kodda bulunmayan hiçbir özellik varmış gibi gösterilmemiştir.

---

## 1. Yerel Çalışma Kopyasında Korunan Önceki Oturum Değişiklikleri

Planlama aşamasına geçilmeden önceki ilk teknik adımda sensör yaşam döngüsü ve konfigürasyon doğrulaması için 12 dosyada değişiklik yapılmış ve kullanıcı talimatı gereği **korunmuştur** (henüz derleme/test kabulü çalıştırılmamış ve commit edilmemiştir; F01 fazında ilk olarak gözden geçirilip doğrulanacaktır):

- `src/Hydronom.Runtime/Sensors/Runtime/SensorRuntimeOptions.cs` (`CloneValidated()` eklendi)
- `src/Hydronom.Runtime/Sensors/Runtime/CSharpSensorRuntime.cs` (yaşam döngüsü kilidi, atomik `StartAsync` rollback, çalışırken `AddBackend` ve yinelenen `SensorId` reddi)
- `src/Hydronom.Runtime/Sensors/Backends/Sim/SimImuSensorOptions.cs` & `SimImuSensor.cs` (`CloneValidated()`, opsiyonel `RandomSeed`)
- `src/Hydronom.Runtime/Sensors/Backends/Sim/SimGpsSensorOptions.cs` & `SimGpsSensor.cs` (`CloneValidated()`, opsiyonel `RandomSeed`)
- `src/Hydronom.Runtime/Sensors/Backends/Sim/SimDepthSensorOptions.cs` & `SimDepthSensor.cs` (`CloneValidated()`, opsiyonel `RandomSeed`)
- `src/Hydronom.Runtime/Sensors/Backends/Sim/SimLidarBackendOptions.cs` & `SimLidarBackend.cs` (`CloneValidated()`, opsiyonel `RandomSeed`)
- `src/Hydronom.Runtime/Telemetry/RuntimeTelemetryPipeline.cs` (`maxSampleAgeMs`/kimlik doğrulaması, iptal destekli `StartAsync`, `try/finally` `StopAsync`)
- `src/Hydronom.Runtime/ProgramParts/Program.RuntimeTelemetry.cs` (geçersiz telemetri ayarlarının sessiz onarım yerine açık reddi)

---

## 2. Smoke Test 32/32 Başarısızlık Raporunun Kanıtlı Sınıflandırması

Önceki çalışmada `SMOKE_SUMMARY passed=0 failed=32 standalone=32` raporunun kök nedeni **tamamen doğrulanmıştır**:

| Ölçüt | Doğrulanmış Kanıt |
|---|---|
| **Sınıflandırma** | **Test Çalıştırıcısı / Ortam Hatası (Windows PowerShell 5.1)** — Hydronom uygulama kodu kusuru DEĞİLDİR. |
| **Kök Neden** | Geçici PS 5.1 betiğinde (`run-smoke-ps51.ps1`) `Start-Process -PassThru` kullanıldı. Windows PowerShell 5.1 (.NET Framework 4.x) ortamında `Process.Handle` önceden okunmadığında `$p.ExitCode` değeri `$null` kalır. `$null -ne 0` koşulu `true` döndüğü için tüm 32 test `FAIL(exit )` (boş çıkış kodu) olarak işaretlendi. |
| **Log Kanıtı (`task-88.log`)** | 32 bağımsız smoke testinin tamamı stdout üzerinde `PASSED` / `OK` çıktısı vermiştir (ör. `Hydronom.Runtime.PipelineSmokeTest`, `Hydronom.Core.FusionSmokeTest`, `Hydronom.Runtime.LifecycleSmokeTest`, `HydronomOps.Gateway.RuntimeSummaryIngressSmokeTest` vb.). |
| **Temsili Test Doğrudan Çalıştırma** | `dotnet run --no-build -c Release --project tests/Hydronom.Runtime.PipelineSmokeTest/Hydronom.Runtime.PipelineSmokeTest.csproj` → **stdout:** tüm doğrulamalar `PASS`, **stderr:** boş, **exit code:** `0`. |
| **Düzeltilmiş Çalıştırıcı Doğrulaması** | `run-smoke-ps51.ps1`, `System.Diagnostics.ProcessStartInfo` + asenkron stdout/stderr okuma + parametresiz `WaitForExit()` kullanacak şekilde düzeltildi; yalnızca `Hydronom.Runtime.PipelineSmokeTest` yeniden çalıştırıldı → `PASS`, `ExitCode = 0`, `1.08s`, `SMOKE_SUMMARY passed=1 failed=0 standalone=1`. |
| **Ek Ortam Bulguları** | (1) Bu makinede PowerShell 7 (`pwsh`) kurulu değil; yalnızca Windows PowerShell `5.1.26100.10280` var. Depodaki CI betikleri (`scripts/run-smoke-suite.ps1` içindeki `[IO.Path]::GetRelativePath` ve `$process.Kill($true)`) PS 7 gerektirir. (2) Release derlemesi (`44 proje`, `-warnaserror`) sandbox ortamında paralel MSBuild düğümleriyle `MSB5021` verirken `-nodeReuse:false -m:1` ile **0 Uyarı, 0 Hata** ile başarılı oldu. |

---

## 3. Gerçek Yürütme Zinciri — Doğrulanmış Entegrasyon Matrisi

Aşağıdaki tablo `Program.cs` ve çağrılan modüllerin gerçek kaynak kodundan çıkarılmıştır:

| Aşama | Gerçek Uygulama | Durum | Doğrulanmış Kanıt ve Eksikler |
|---|---|---|---|
| **1. Sensör Üretimi** | `CSharpSensorRuntime`, `SimImuSensor`, `SimGpsSensor`, `SimDepthSensor`, `SimLidarBackend`, `PhysicsTruthProvider` | **Kısmen Bağlı** | Yalnızca `Program.RuntimeTelemetry.cs` (tanısal hat) içinde ve sadece `SensorSource:Type=TcpJson` iken örneklendirilir. Araç profilindeki `sensors.json` (ör. UUV derinlik sensörü) dikkate alınmaz; `EnableDepth` varsayılan `false`. |
| **2. Sensör Füzyonu & Durum Otoritesi** | `CapabilityDrivenStateEstimator` (CDSE), `GpsImuStateEstimator`, `StateAuthorityManager`, `VehicleStateStore`, `FusionRuntimeHost` | **Kısmen Bağlı** | Tutarsız kohort, geçersiz/bayat veri, kaynak izolasyonu ve 8 bileşenli `FusionTemporalEvidence` (`0040`) çalışır; ancak **yalnızca tanısal telemetri hattında** yaşar. Kontrol döngüsü füzyon çıktısını tüketmez. |
| **3. Kontrol Durumu & Algı Çerçevesi** | `SimulationControlState`, `Program.FrameBuilder.cs`, `RuntimePerceptionSnapshot` | **Tam Bağlı (Yalnız Sim Truth)** | Tek yazarlı `SimulationControlState` fizik gerçeğini (veya açıkça izinli `ExternalPose`'u) tutar. `BuildRuntimeFrame` dünya engelleri + varsa TCP çerçevesini `PerceptionEvidence` ile bağlar. Windows düşük zamanlayıcı çözünürlüğünde hızlı tick'lerde `CommitSynthetic(..., DateTime.UtcNow)` aynı zaman damgası üretme riski taşır. |
| **4. Dünya Modeli & Planlama** | `RuntimeWorldModel`, `RuntimePlanningHost`, `RuntimePlanningCache`, `RuntimeScenarioGeometryAuthority` | **Tam Bağlı (Tek Yazarlı Sim)** | Atomik revizyonlu dünya snapshot'ı ve plan kanıtı çalışır. Planlayıcı harici engel akışını doğrudan tüketmez (algı hattı ayrı taşır); planar 2D ağırlıklıdır. |
| **5. Görev & Senaryo Otoritesi** | `RuntimeTaskAuthority`, `AdvancedTaskManager`, `RuntimeScenarioController`, `RuntimeScenarioExecutionHost` | **Tam Bağlı (Sim)** | Revizyonlu görev sahipliği, yarış/iptal koruması ve senaryo hedef ilerlemesi bağlıdır. Ancak tam kapalı döngülü canlı Runtime görev tamamlama testi **yoktur** (`ScenarioSmokeTest` yalnızca `ScenarioKinematicExecutor` kullanır). |
| **6. Analiz & Gelişmiş Karar** | `AdvancedAnalysis`, `AdvancedDecision` (`DecideIntent`) | **Tam Bağlı (Sim)** | Zamanlanmış slotlarda (`10 Hz`) çalışır, `PerceptionValidation` ve geometri koruyucusuyla doğrulanır. |
| **7. Rehberlik & Kontrol** | `PlatformControlModule` (`50 Hz`) | **Tam Bağlı (Sim)** | `VehicleCapabilityProfile` bağlanır, `ControlIntent` → `DecisionCommand` (6-DoF wrench) üretir. |
| **8. Güvenlik Sınırlayıcı & Aktüasyon Kapısı** | `SafetyLimiter`, `SimulationActuationGate`, `CommandServer` | **Tam Bağlı (Sim Host)** | Epoch/Arm/EStop/manual lease, görev/dünya revizyonu, 500 ms tazelik ve doğrudan nötrleme çalışır (`0030`). Ancak `CommandServer` kimlik doğrulaması ve kriptografik imza **yoktur** (`Core.Communication` güvenlik katmanı bağlı değil). |
| **9. Aktüatör Yönetimi & Tahsis** | `ActuatorManager` (`Allocation`, `Capability`, `Diagnostics`), `Program.Thrusters.cs` | **Kısmen Bağlı (Kusurlu Profil Bağı)** | 6-DoF ridge LS tahsisi, slew, watchdog ve `CanReverse` çalışır. **Doğrulanmış Kusur:** `Program.Thrusters.cs` araç profilindeki `MaxForwardThrustN` / `MaxReverseThrustN` değerlerini aktarmaz; `ActuatorManager` tüm iticiler için tek sabit `MaxThrustN = 22.0 N` kullanır (`hydronom_uuv_main_2026` profilleri 18/12/14/10/8 N olmasına rağmen). |
| **10. Fizik Entegrasyonu** | `VehicleState.IntegrateMarine`, `Program.SyntheticPhysics.cs`, `Program.EnvironmentAwarePhysics.cs` | **Kısmen Bağlı (Kusurlu Profil Bağı)** | 6-DoF deniz integrasyonu ve yüzey/taban sınırı çalışır. **Doğrulanmış Kusur:** `Program.Bootstrap.cs:ReadPhysicsOptions` aktif `VehicleProfile.Physical` (kütle `13.5 kg`, atalet, hidrodinamik sürüklenme) yerine `Configs/physics.json` (`25.0 kg`) okur. Kara/hava dinamiği ve temas fiziği yoktur. |
| **11. Harici Telemetri & Gateway Projeksiyonu** | `TelemetryBridge`, `TcpRuntimeTelemetryPublisher`, `RuntimeToGatewayMapper`, `GatewayStateStore`, `RuntimeStatusV1` | **Kısmen Bağlı (Kritik Provenance Kusuru)** | **Doğrulanmış Kusurlar:** (1) `RuntimeToGatewayMapper.RuntimeSummary.cs:197` içinde `IsSimulated = false` sabit kodludur — simüle sensörler fizikselmiş gibi raporlanır! (2) `TelemetryBridge` ve `TcpRuntimeTelemetryPublisher` yetenekleri, simülasyon bayraklarını, `FusionInputDomain`, `StateTimestampUtc`, `OldestComponentObservationUtc` ve 8 bileşenli kanıt modlarını düşürür. (3) `RuntimeToGatewayMapper.RuntimeSummary.cs:138,221` eksik/gelecek zaman damgasını reddetmez, `_clock.UtcNow` uydurur. |
| **12. Bilişsel Gölge (AI)** | `RuntimeCognitionHost`, `MotionComparisonEngine`, `AiGateway`, `AiSafetyGate` | **Temel Bağlı (C01)** | Sabit hız vs sınırlı pencere regresyonu gerçek Sim Runtime sürecinde doğrulanmış (`0043`). `C02` (model/veri defteri, SHA-256 doğrulama) ve `C03–C10` henüz uygulanmamıştır. |
| **13. Studio & Web Ops** | `Hydronom.Studio`, `Hydronom.Studio.Client`, `hydronom-ops/apps/hydronom-web` | **Kısmen / Minimal** | Studio yalnızca salt-okunur tek ekran `RuntimeStatusV1` izler; düzenleyici, Ops komutları ve 3D motor yoktur. Web Ops zengin sayfalara sahip ama `entities/telemetry/` altında 4 boş (0 byte) dosya ve `startMockGatewayStream.ts` barındırır; ortak sözleşme paketi yok. |
| **14. Rust + wgpu 3D Görselleştirme** | Yok (`hydrust/` yalnızca `hydrust-core` no_std HR/1 içerir) | **Uygulanmamış** | Henüz görselleştirme sandığı, sahne sözleşmesi veya Studio FFI/IPC köprüsü yoktur. |

---

## 4. Alt Sistem Bazında Ayrıntılı Durum Raporu (A–M)

### A. `Hydronom.Core`
- **Mevcut Uygulama:** `Cognition`, `Communication`, `Configs`, `Control`, `Domain`, `Fleet`, `Fusion`, `Interfaces`, `MathTools`, `Modules`, `Physics`, `Planning`, `Scenarios`, `Sensors`, `Simulation`, `State`, `Telemetry`, `Vehicles`, `World`.
- **Çalışanlar:** 6-DoF alan tipleri, `AdvancedAnalysis`, `AdvancedTaskManager`, `AdvancedDecision`, `PlatformControlModule`, `SafetyLimiter`, CDSE & `GpsImuStateEstimator` (kohort + 8 bileşenli kanıt), `StateAuthorityManager`, `VehicleProfile` modelleri, ikili/CRC/HMAC/delta iletişim primitifleri, HR/1 codec, C01 bilişsel kanıt tipleri.
- **Kısmen Entegre / Eksikler:** Deterministik saat soyutlaması yok; koordinat çerçeve dönüşüm sağlayıcısı yok (`Program.RuntimeTelemetry.cs:102` yalnızca `"map"` kabul eder); konfigürasyon şema sürümleme ve standart hata kodları dağınık.
- **Teknik Borç & Riskler:** Türkçe/UTF-8 karakter bozulmaları (mojibake) birçok yorum/log satırında mevcut; `Configs/` ile `Vehicles/Profiles/` arasında çift yapılandırma kaynağı var (`appsettings.json` vs `Configs/*.json` çakışmaları — ör. `appsettings.json:73` `hydronom-mini-rov` derken `VehicleProfile` `hydronom_uuv_main_2026` seçer).
- **Test Kapsamı:** 12+ Core smoke projesi (`Fusion`, `Communication`, `CommandAuthority`, `SecureCommand`, `CompactTelemetry`, `TelemetryDelta`, `TcpTransport`, `HydRust.Contract` vb.) mevcut; birim test (xUnit) çatısı yok.
- **Bağımlılıklar:** Sıfır dahili proje bağımlılığı (çekirdek yaprak).

### B. `Hydronom.Runtime`
- **Mevcut Uygulama:** `Program.cs` (1086 satır) + 25 `ProgramParts`, `Actuators`, `Control`, `Cognition`, `FusionRuntime`, `Lifecycle`, `Networking`, `Planning`, `Scenarios`, `Sensors`, `Simulation`, `StateRuntime`, `Tasks`, `Telemetry`, `Vehicles`, `World`, `CommandServer`, `TcpJsonServer`.
- **Çalışanlar:** Sim-only başlangıç kapısı (`0022`), `RuntimeLifetime` ve sınırlı TCP taşıma (`0016`/`0018`), `SimulationControlState` (`0028`), `SimulationActuationGate` (`0030`), `PerceptionEvidence` (`0032`), `RuntimeTaskAuthority` (`0034`), `RuntimeWorldModel` (`0036`), truth-fed sim sensörler (`0038`), shadow cognition (`0042`).
- **Kısmen Entegre / Eksikler:** Kestirim-tabanlı kapalı döngü modu yok; araç profili fizik/itici/sensör bağlaması yarım; uçtan uca canlı görev yürütme kabul testi yok; `Program.cs` monolitik kompozisyon (programatik test edilebilir bir `RuntimeHost` / `AutonomyLoop` sınıfına ayrılmamış).
- **Riskler:** `DateTime.UtcNow` ile `CommitSynthetic` Windows'ta hızlı tick'te çakışabilir; `ActuatorManager` profil itici limitlerini göz ardı eder; `CommandServer` yalnızca loopback kısıtlı ama kimlik doğrulamasız; `appsettings.json` ile `Configs/runtime.json` ve `Configs/sensors.json` arasında çelişkili varsayılanlar (`SensorSource:Type=None` vs `TcpJson`, `EnableLidar=false` vs yorumda `true`).
- **Test Kapsamı:** 14 Runtime smoke projesi + 2 süreç betiği (`check-runtime-mode.ps1`, `check-runtime-cognition.ps1`); ancak tam görev yürütme, aktüatör doyumu, kapanış/kurtarma ve deterministik replay testleri eksik.
- **Bağımlılıklar:** `Hydronom.Core`, `Hydronom.AI`.

### C. `Hydronom.AI`
- **Mevcut Uygulama:** `MotionComparisonEngine` & `MotionForecastModels` (C01), `LlamaJsonClient`, `LocalLlamaClient`, `AiOrchestrator`, `AiRuntimeOrchestrator`, `AiPlanValidator`, `AiSafetyGate`, `AiAuthorityPolicy`, `MissionPlanningPromptBuilder`.
- **Çalışanlar:** Gerçek Sim Runtime'da LLM kapalıyken eşlenmiş sabit-hız vs sınırlı OLS regresyon karşılaştırması; metinsel danışmanlık güvenlik kapısı (doğrudan komut yetkisi yok, operatör onayı zorunlu).
- **Eksikler:** `C02` (SHA-256 içerik doğrulamalı model/veri defteri ve çevrimdışı replay), klasik belirsizlik/kovaryans taban çizgisi (`C03`), anomali tespiti, JEPA/PINN/Neural ODE/RL (`C04`–`C07`), tipli nöro-sembolik görev doğrulama (`C08`), izole çıkarım işçisi (`C09`).
- **Riskler:** `ModelIdentity` şu an yalnızca hash biçimini kontrol eder, gerçek dosya baytlarını doğrulamaz (`0043`'te açıkça not edilmiş).
- **Test Kapsamı:** `Hydronom.AI.GroundStationSmokeTest` + `LifecycleSmokeTest` C01 vakaları + `check-runtime-cognition.ps1`.
- **Bağımlılıklar:** `Hydronom.Core`.

### D. `Hydronom.Simulation` (Mevcut: Dağınık — Ayrı Proje Yok)
- **Mevcut Uygulama:** `Hydronom.Core/Modules/PhysicsIntegrator.cs`, `VehicleState.IntegrateMarine`, `Runtime/Simulation/Physics/*`, `Runtime/Simulation/Raycasting/*`, `Runtime/Simulation/World/*`, `Runtime/ProgramParts/Program.SyntheticPhysics.cs` & `Program.EnvironmentAwarePhysics.cs`, `Runtime/Scenarios/Execution/ScenarioKinematicExecutor.cs`.
- **Çalışanlar:** 6-DoF doğrusal/kuadratik sürüklenmeli deniz integrasyonu, yüzey/taban sınırı, 2D ışın izlemeli LiDAR, senaryo kinematik yürütücüsü.
- **Eksikler:** Bağımsız `Hydronom.Simulation` motoru, deterministik sabit adımlı saat, 3×3 atalet + kaldırma/doğrultucu moment + ek kütle (added mass) + rüzgâr/akıntı/dalga kuvvetleri, kara aracı (UGV) ve hava aracı (UAV) modelleri, itici zaman sabiti/arıza/batarya modeli, sensör sapma/gecikme/kayıp/hata enjeksiyonu, 3D çarpışma fiziği, Monte Carlo koşucusu ve analitik fizik doğrulama testleri.
- **Riskler:** `ScenarioSmokeTest` fizik motorunu değil kinematik `ScenarioKinematicExecutor`'ı test eder; `VehicleProfile.Physical` verileri (`hydronom_uuv_main_2026/physical.json`) gerçek fizik integratörüne bağlanmamıştır.

### E. `Hydronom.Studio` & `Hydronom.Studio.Client`
- **Mevcut Uygulama:** Avalonia UI tek pencere (`MainWindow.axaml`, 54 satır; `MainWindow.axaml.cs`, 106 satır), `GatewayStatusClient` (loopback HTTP `GET /api/v1/runtime/status`, 64 KB sınır, 3 sn zaman aşımı, `RuntimeStatusV1.IsValid()` doğrulaması).
- **Çalışanlar:** Salt okunur yerel Gateway durumu, tazelik, bağlantı ve hata gösterimi; `Hydronom.Studio.ContractSmokeTest` ile canlı HTTP sözleşme testi (14 koşul).
- **Eksikler:** Masaüstü grafik oturum kabulü (Windows/Linux), çalışma alanı/proje yönetimi, araç/profil/fizik/sensör/aktüatör/senaryo/görev editörleri, CAD içe aktarma, zaman serisi grafikleri, replay zaman çizelgesi, bütünleşik **Studio Ops** ekranları ve yetkilendirilmiş komut arayüzü, Rust+wgpu 3D viewport barındırması.
- **Bağımlılıklar:** `Hydronom.Studio` → `Hydronom.Studio.Client` → `Hydronom.Contracts`.

### F. `Hydronom.Visualization` (Rust + wgpu)
- **Mevcut Uygulama:** **Yok.** (`hydrust/` yalnızca gömülü `hydrust-core` no_std HR/1 sandığını içerir.)
- **Eksikler:** `hydronom-viz-core`, `hydronom-viz-ffi`, `hydronom-viz-worker`, `VizSceneDeltaV1` sözleşmesi, Avalonia `NativeControlHost` köprüsü, PBR/su/arazi/sensör/rota sahne grafiği, çevrimdışı video çıktısı.

### G. `Hydronom.Ops` (`HydronomOps.Gateway` + `hydronom-ops/apps/hydronom-web` + `Hydronom.Contracts`)
- **Mevcut Uygulama:**
  - `Hydronom.Contracts`: yalnızca tek tip (`RuntimeStatusV1`, 29 satır).
  - `HydronomOps.Gateway`: ASP.NET Core 8, TCP ingress (`RuntimeTcpClientService`, `RuntimeFrameParser`), `GatewayStateStore`, REST endpoint'leri (`/api/v1/runtime/status`, snapshot, ops telemetry/diagnostics) ve WebSocket yayını (`GatewayBroadcastService`).
  - `hydronom-web`: React/TypeScript/Vite + Three.js (`Tactical3DPage`, `MissionMapCanvas`, `MissionControlPage`, `SensorsPage`, `ActuationPage`, `SettingsPage`, `DiagnosticsPage`, `FleetPage`, `MissionPage`).
- **Kısmen Entegre / Eksikler & Kusurlar:**
  - `RuntimeToGatewayMapper.RuntimeSummary.cs:197`: `IsSimulated = false` sabit kodlu (kritik provenance kusuru).
  - `RuntimeToGatewayMapper.RuntimeSummary.cs:138,221`: eksik/gelecek zaman damgasında sessiz `_clock.UtcNow` üretimi.
  - Gateway üzerinde **kimlik doğrulama / yetkilendirme (AuthN/AuthZ) ve komut gönderim köprüsü yok** (yalnızca pasif gözlem).
  - `hydronom-web/src/entities/telemetry/` altındaki 4 dosya (`normalize-gateway-payload.ts`, `gateway-events.ts`, `telemetry.schemas.ts`, `telemetry.types.ts`) **0 byte (boş)**!
  - `hydronom-web` içinde `startMockGatewayStream.ts` (491 satır) bulunuyor; Studio Ops ile Web Ops arasında ortak sözleşme/istemci yok.
- **Test Kapsamı:** `RuntimeOpsSmokeTest`, `RuntimeSummaryIngressSmokeTest`, `Studio.ContractSmokeTest`, Web `npm run build`.

### H. `Hydronom.Fleet` (`Hydronom.GroundStation` + `Hydronom.Runtime/Fleet`)
- **Mevcut Uygulama:** `Hydronom.GroundStation` içinde 15 alt klasör (`FleetRegistry`, `Coordination`, `MissionCompatibility`, `Routing`, `Commanding`, `Ack`, `LinkHealth`, `Security`, `TransportExecution`, `Transports`, `WorldModel`, `AI` vb.) ve `Runtime/Fleet/VehicleFleetAgent.cs`.
- **Çalışanlar:** `Hydronom.GroundStation.SmokeTest` içindeki tekil kayıt/uyumluluk/tahsis akışları.
- **Eksikler:** Canlı çoklu Runtime süreci koordinasyonu, Gateway/Studio/Web Ops ile filo durumu paylaşımı, araçlar arası çarpışmadan kaçınma, bağlantı kaybında filo gerileme testleri.

### I. `Hydronom.Data` & Dijital İkiz
- **Mevcut Uygulama:** `ConsoleFeedbackRecorder` (yalnızca konsol kaydı), `ScenarioTelemetryReplayPublisher` (bellek içi zaman çizelgesini TCP'ye yayınlar), `Runtime/Scenarios/Samples` JSON örnekleri.
- **Eksikler:** Kalıcı zaman serisi / olay / karar kayıt arşivi (`Hydronom.Data`), deney manifesti ve hash izlenebilirliği, kayıt dosyası tabanlı deterministik replay, dijital ikiz gerçek-vs-sim sapma analizi.

### J. `Hydronom.Communications`
- **Mevcut Uygulama:** `Core.Communication` (CRC, HMAC, anti-replay, öncelikli kuyruk, delta/kompakt telemetri, InMemory/TCP transport), `Runtime` (`TcpJsonServer`, `BoundedNdjsonReader`, `TcpEgressPeer`, `CommandServer`), `Gateway` (`RuntimeTcpClientService`, WebSocket).
- **Eksikler:** `Core.Communication` güvenlik/kuyruk katmanı aktif `Runtime ↔ Gateway` ve `CommandServer` hatlarına bağlı değil; mesaj zarflarında sürümleme (`schemaVersion`) yalnız `RuntimeStatusV1`'de var; bağlantı kalitesi/gecikme telemetrisi ve otomatik yeniden bağlantı politikası standartlaştırılmamış.

### K. `Hydronom.Security`
- **Mevcut Uygulama:** `Core.Communication.Security` (HMAC doğrulama, anti-replay), `Core.Commanding` (`CommandAuthority`, `SecureCommandReceiver` — yalnız smoke testlerde), `CommandServer` loopback kısıtı, `Studio.Client` loopback + 64 KB + redirect-off koruması, `AiSafetyGate`.
- **Eksikler:** Canlı Gateway AuthN/AuthZ (RBAC), canlı `Gateway ↔ Runtime` TLS + imzalı komut köprüsü, gizli anahtar yönetimi, kalıcı denetim kaydı (audit trail), tehdit modeli ve otomatik güvenlik regresyon testleri.

### L. `Hydronom.Testing`
- **Mevcut Uygulama:** 35 smoke konsol projesi (`scripts/smoke-inventory.json`: 32 standalone, 1 gateway, 1 replay, 1 hardware), `scripts/check-repository.ps1`, `scripts/check-runtime-mode.ps1`, `scripts/check-runtime-cognition.ps1`, GitHub Actions (`foundation.yml`, `hydrust-contracts.yml`).
- **Eksikler:** PowerShell 5.1 + 7 uyumlu yerel çalıştırıcı, xUnit test projeleri, 8 senaryolu uçtan uca otonomi kabul paketi, fizik analitik doğrulama testleri, hata enjeksiyonu ve soak/performans testleri.

### M. `Hydronom Developer Platform`
- **Mevcut Uygulama:** `VehicleProfilePackageLoader`, `VehicleProfileRegistry`, `SensorBackendRegistry`, `ToolRegistry`, `Hydronom.ControlApp` (CLI kontrol aracı).
- **Eksikler:** JSON Schema tabanlı profil/senaryo doğrulayıcı, sürümlü eklenti/adaptör SDK paketleri, birleşik `hydronom-cli`, API dokümantasyonu ve geliştirici şablonları.
