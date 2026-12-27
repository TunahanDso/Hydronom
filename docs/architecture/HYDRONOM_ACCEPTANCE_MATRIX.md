# HYDRONOM — Sistem Kabul Matrisi (Acceptance Matrix)

**Sürüm:** 1.0 (2026-12-27)  
**Taban Commit:** `24835a108ca2f7b8c9a3bfa65079bed29a0b972d` (`origin/main`)  
**Kapsam:** Hydronom yazılım ekosisteminin tüm ana yetenekleri (A–M) ve 8 zorunlu uçtan uca otonomi kabul kapısı.

> **Zorunlu Ayrım Kuralı:** Bu matristeki tüm testler **yazılım / SIL / simülasyon / entegrasyon** doğrulamasıdır. Hiçbir satırın "Doğrulandı" olması fiziksel araç, HIL, gömülü firmware (HydRust) veya saha hazır olma kanıtı **değildir**. Fiziksel ve HIL kabulü ayrı donanım güvenlik kapısına tabidir ve bu programın kapsamı dışındadır.

---

## 1. Durum Kodları

- **Doğrulandı (Mevcut):** Gerçek kod ve otomatik test ile mevcut depoda kanıtlanmış.
- **Kısmi:** Alt bileşenler mevcut/testli ancak uçtan uca bağlantı, doğrulama veya kenar durumları eksik.
- **Eksik:** Henüz uygulanmamış veya otomatik testi yok.

---

## 2. Zorunlu 8 Uçtan Uca Otonomi Kabul Kapısı (Phase 3)

| Kapı ID | Zorunlu Kabul Senaryosu | Mevcut Durum | Hedef Test Projesi / Yöntemi | Sayısal / Deterministik Kabul Ölçütü | İlgili Görevler |
|---|---|---|---|---|---|
| **ACC-E2E-01** | **Başarılı Görev Yürütme** (Sensör → Füzyon → Dünya → Görev → Analiz → Planlama → Karar → Kontrol → Limiter → ActuationGate → ActuatorManager → Fizik → Telemetri → Görev Sonucu) | **Eksik** *(mevcut `ScenarioSmokeTest` yalnız `ScenarioKinematicExecutor` koşar)* | `Hydronom.Autonomy.AcceptanceTests` (`RuntimeAutonomyHost` + süreç E2E) | Gerçek 6-DoF fizik + `ActuatorManager` + `PlatformControlModule` ile tüm hedefler tamamlanır (`dist < tolerance`); füzyon `VehicleStateStore` geçerli kabul edilmiş durum üretir; `RuntimeTelemetrySummary` `IsSimulated=true` ve geçerli 8 bileşen kanıtı taşır. | `HYD-F04-01`, `HYD-F04-02`, `HYD-F04-03`, `HYD-F04-05` |
| **ACC-E2E-02** | **Geçersiz Sensör Verisi Reddi** | **Kısmi** *(birim/smoke düzeyinde var, kapalı döngü E2E yok)* | `SensorSmokeTest`, `FusionSmokeTest`, `Hydronom.Autonomy.AcceptanceTests` | NaN/Inf, gelecek zaman damgası, yanlış `VehicleId`/`FrameId`, bozuk `LaserScan` aralığı, yinelenen `SampleId`, kohort dışı skew ve kanıtsız truth etiketi %100 reddedilir; son geçerli durum bozulmaz. | `HYD-F01-01`, `HYD-F04-03` |
| **ACC-E2E-03** | **Bayat Telemetri Yönetimi** | **Kısmi** *(Gateway `RuntimeTelemetrySummary` hâlâ zaman damgası uyduruyor)* | `LifecycleSmokeTest`, `RuntimeSummaryIngressSmokeTest`, `Hydronom.Autonomy.AcceptanceTests` | 500 ms üzerinde yaşlanan dış çerçeve veya kontrol durumu algı ve aktüasyon kapısını anında nötrler; süresi dolan tutulan füzyon bileşeni `Unavailable` olur; Gateway eksik/gelecek/bayat özeti uydurmaz ve tazeliği doğru işaretler. | `HYD-F01-02`, `HYD-F04-03` |
| **ACC-E2E-04** | **Güvenlik Kısıtı Zorlaması** | **Kısmi** *(component testi var, tam görev döngüsü E2E yok)* | `LifecycleSmokeTest`, `Hydronom.Autonomy.AcceptanceTests` | `ESTOP`, `DISARM`, manuel lease aşımı, `dt > 0.25s`, sonlu olmayan wrench anında limiter geçmişini sıfırlar ve iticileri nötrler (`F=0, T=0`); `ESTOP` temizlenmeden `ARM` reddedilir; `SafetyLimiter` hız/mutlak limitleri aşılmaz. | `HYD-F04-03`, `HYD-F07-03` |
| **ACC-E2E-05** | **Görev İptali ve Revizyon Yönetimi** | **Kısmi** *(birim/yarış testi `LifecycleSmokeTest`'te var, tam E2E yok)* | `LifecycleSmokeTest`, `Hydronom.Autonomy.AcceptanceTests` | Görev ortasında `STOP` veya hedef değişikliği `RuntimeTaskAuthority.Revision`'ı artırır; eski revizyona ait kuvvet 1 tick bile taşınmadan nötrlenir; yeni hedef yalnız taze algı+planla sürülür. | `HYD-F04-04` |
| **ACC-E2E-06** | **Aktüatör Doyumu ve İtici Limitleri** | **Eksik** *(`ActuatorManager` profil limitlerini almıyor, doyum kabul testi yok)* | `Hydronom.Autonomy.AcceptanceTests` | Profil itici limitlerini (`18/-12`, `14/-10`, `10/-8 N`) aşan komutlarda her itici `[-1,1]` / `[0,1]` aralığında kalır; `HadSaturation=true`, `ForceErrorBody`/`TorqueErrorBody > 0`, `CanReverse=false` kırpması (`ReverseClampCount > 0`) ve arızalı itici dışı yeniden tahsis doğrulanır. | `HYD-F04-01`, `HYD-F04-04` |
| **ACC-E2E-07** | **Runtime Kapanış ve Kurtarma** | **Kısmi** *(boşta kapanış testi var, aktif görev + yeniden başlatma kurtarma testi yok)* | `LifecycleSmokeTest`, `Hydronom.Autonomy.AcceptanceTests` | Aktif görev ve TCP oturumları sırasında kapanışta tüm iticiler nötrlenir (`SHUTDOWN`), sensörler kapanır (`IsOpen=false`), TCP portları serbest kalır; ardından aynı konfigürasyonla yeniden başlatılan Runtime temiz biçimde göreve devam eder. | `HYD-F01-01`, `HYD-F04-04`, `HYD-F04-05` |
| **ACC-E2E-08** | **Deterministik Simülasyon Replay** | **Eksik** *(wall-clock `DateTime.UtcNow` ve tohumsuz `Random` nedeniyle deterministik değil)* | `Hydronom.Autonomy.AcceptanceTests`, `Hydronom.Data.Tests` | `DeterministicSimulationClock` + sabit `RandomSeed` ile iki özdeş koşuda adım bazında konum/hız/yönelim, sensör okuması, füzyon kestirimi ve aktüatör komutları `< 1e-12` toleransla özdeştir; `HydronomRunArchive` replay sapması `0.0` çıkar. | `HYD-F01-01`, `HYD-F03-01`, `HYD-F04-04`, `HYD-F13-02` |

---

## 3. Ekosistem Geneli Kabul Matrisi (A–M)

| Alan | Yetenek ID | Yetenek Açıklaması | Mevcut Durum | Test Türü | Test Kaynağı (Mevcut / Hedef) | Kabul Ölçütü | İlgili Görev |
|---|---|---|---|---|---|---|---|
| **A. Core** | `ACC-CORE-01` | Katman bağımlılık sınırları (`Core` yaprak, `Contracts` bağımsız) | **Doğrulandı (Windows + Linux CI)** | Mimari Regresyon | `Hydronom.Architecture.Tests` | İhlal sayısı = 0; `check-repository.ps1` geçer | `HYD-F02-02` |
| **A. Core** | `ACC-CORE-02` | Deterministik saat ve SI çerçeve dönüşüm ağacı | **Doğrulandı (Windows + Linux CI)** | Birim | `Hydronom.Core.Tests` | Ters dönüşüm hatası `< 1e-12`; `BodyToWorld` `< 1e-9`; bilinmeyen/döngüsel çerçeve reddi; deterministik saat tekrarlanabilir | `HYD-F03-01`, `HYD-F03-02` |
| **A. Core** | `ACC-CORE-03` | `VehicleProfile` katı şema doğrulaması (tüm profiller) | **Doğrulandı (Yerel Windows · Faz 03 Kapandı)** | Birim + Smoke | `VehicleProfile.SmokeTest`, `VehicleProfileBindingSmokeTest`, `Hydronom.Core.Tests` | 3 yerleşik profil + platform-bağımsız UGV/UAV 100% kabul; boş/bozuk JSON, negatif kütle, sıfır yön/atalet, yinelenen ID, NaN/Inf, geçersiz konvansiyon ve başlangıç hatası reddi | `HYD-F03-04` |
| **B. Runtime** | `ACC-RT-01` | Sim-only başlangıç modu reddi (Real/Hybrid/Replay/eksik reddi) | Doğrulandı | Süreç Testi | `scripts/check-runtime-mode.ps1` | 6 ret koşulunda sıfır olmayan çıkış kodu, kaynak sızıntısı yok | Mevcut (`0023`), `HYD-F01-03` |
| **B. Runtime** | `ACC-RT-02` | Sensör yaşam döngüsü rollback ve seçenek doğrulaması | **Doğrulandı (Yerel Windows · `0044`)** | Birim + Smoke | `SensorSmokeTest`, `TelemetryPipelineSmokeTest` | Kısmi açılışta rollback; çalışırken ekleme/duplike ID/geçersiz ayar reddi; `RandomSeed` determinizmi | `HYD-F01-01` |
| **B. Runtime** | `ACC-RT-03` | Kapalı döngü SIL kestirim modu (`SimulationClosedLoopEstimated`) | Eksik | Uçtan Uca SIL | `Hydronom.Autonomy.AcceptanceTests` | Gürültülü sensörle görev tamamlama; GPS kaybında güvenli gerileme, truth sızıntısı 0 | `HYD-F05-01` |
| **B. Runtime** | `ACC-RT-04` | EKF kovaryans kestirimi ve dinamik engel planlama | Eksik | Birim + E2E | `Hydronom.Core.Tests`, `Hydronom.Autonomy.AcceptanceTests` | EKF RMSE < ham GPS; Mahalanobis outlier reddi; dinamik engelde çarpışma yok | `HYD-F05-02`, `HYD-F05-03` |
| **C. AI** | `ACC-AI-01` | C01 gölge hareket karşılaştırması (LLM kapalı) | Doğrulandı | Süreç + Smoke | `check-runtime-cognition.ps1`, `LifecycleSmokeTest` | Gerçek Runtime'da eşlenmiş değerlendirme, 0 drop, analitik sabit ivmede regresyon kazancı | Mevcut (`0043`) |
| **C. AI** | `ACC-AI-02` | C02 içerik adresli model/veri defteri (SHA-256) | Eksik | Birim + Güvenlik | `Hydronom.AI.Tests` | 1 byte bozulmuş artifact reddi; tekrarlanabilir lineage ve sürüm geri alma | `HYD-F11-01` |
| **C. AI** | `ACC-AI-03` | C03 sensör anomali tespiti ve C05 çevrimdışı kalibrasyon | Eksik | Birim + Sim | `Hydronom.AI.Tests` | Donma/5σ sıçrama `< 5` örnekte tespit; kalibrasyon hatası `< 5%`, canlı fizik değiştirilmez | `HYD-F11-02`, `HYD-F11-03` |
| **C. AI** | `ACC-AI-04` | C07 güvenlik-filtreli politika + C08 SLM taslak/onay + C09 izolasyon | Kısmi *(temel metin kapısı var)* | Güvenlik + E2E | `Hydronom.AI.Tests`, `GroundStationSmokeTest` | Doğrudan aktüatör yetkisi 0; revizyon değişince onay iptal; zaman aşımı kontrolü bloklamaz | `HYD-F11-04`, `HYD-F11-05` |
| **D. Simulation** | `ACC-SIM-01` | 6-DoF rijit cisim + deniz hidrodinamik analitik doğrulaması | Eksik | Fizik Doğrulama | `Hydronom.Simulation.Tests` | Analitik hız/konum/kaldırma/akıntı çözümleriyle `< 2%` hata; 10.000 adımda NaN=0 | `HYD-F06-01`, `HYD-F06-02` |
| **D. Simulation** | `ACC-SIM-02` | Çok alanlı platform fiziği (UGV Demirağ + UAV) | Eksik | Fizik Doğrulama | `Hydronom.Simulation.Tests` | UGV zemin teması/sürtünme, UAV hover dengesi ($T=mg$), profil doğrulaması yeşil | `HYD-F06-03` |
| **D. Simulation** | `ACC-SIM-03` | Aktüatör gecikmesi, enerji modeli, sensör hata enjeksiyonu, 3D çarpışma ve Monte Carlo | Eksik | Hata Enj. + Sim | `Hydronom.Simulation.Tests` | Sabit tohumla %100 tekrarlanabilir arıza/Monte Carlo raporu; kasıtlı çarpışma kesin algılanır | `HYD-F06-04`, `HYD-F06-05` |
| **E. Studio** | `ACC-STU-01` | Studio salt-okunur yerel Gateway sözleşmesi (`RuntimeStatusV1`) | Doğrulandı | Canlı HTTP | `Hydronom.Studio.ContractSmokeTest` | 14/14 geçerli/hatalı sözleşme ve sınır koşulu | Mevcut (`0005`) |
| **E. Studio** | `ACC-STU-02` | Modüler Avalonia kabuk, profil/senaryo editörleri, CAD içe aktarma, grafik/replay | Eksik | Headless UI + Ent. | `Hydronom.Studio.Tests` | Veri yokluğunda sıfır uydurma; profil/senaryo gidiş-dönüş (round-trip) kayıpsız; 100k noktada sınırlı bellek | `HYD-F08-01`..`HYD-F08-05` |
| **F. Visualization** | `ACC-VIZ-01` | Rust + wgpu `VizSceneDeltaV1` C#↔Rust sözleşme & C-ABI güvenliği | Eksik | Sözleşme + FFI | `cargo test`, `Hydronom.Visualization.ContractTests` | ABI sürüm kontrolü; bozuk delta panic üretmez (`catch_unwind`); bellek sızıntısı 0 | `HYD-F09-01`, `HYD-F09-02` |
| **F. Visualization** | `ACC-VIZ-02` | PBR/su/arazi render, çoklu araç/sensör katmanları, başsız video worker ve otonomi izolasyonu | Eksik | Render + Perf | `cargo test`, `Hydronom.Visualization.ContractTests`, `Hydronom.Performance.Tests` | Offscreen referans kare geçerli; 10 araçta 60 Hz kare bütçesi; render çökmesi/gecikmesi Runtime'ı 0 ms etkiler | `HYD-F09-03`..`HYD-F09-05` |
| **G. Ops** | `ACC-OPS-01` | Simülasyon provenance ve 8 bileşenli kanıtın Gateway projeksiyonu | **Doğrulandı (Yerel Windows · `0044`)** | Entegrasyon | `RuntimeSummaryIngressSmokeTest`, `TelemetryPipelineSmokeTest` | Simüle sensörlerde `IsSimulated=true`; kayıpsız 8 bileşen + `Observation`/`PreviousObservation` + `oldestComponentAgeMs`; bozuk/gelecek/çelişkili özet reddi | `HYD-F01-02` |
| **G. Ops** | `ACC-OPS-02` | Studio Ops + Web Ops ortak sözleşme, boş şema kapanışı ve parite | Eksik | Ent. + Web Test | `Hydronom.Autonomy.AcceptanceTests`, Web `npm test` + `npm run build` | 0 boş şema dosyası; üretimde mock kapalı; iki istemci aynı durum/alarm/ACK'yi görür | `HYD-F10-01`..`HYD-F10-04` |
| **H. Fleet** | `ACC-FLT-01` | Çoklu araç kaydı, heterojen tahsis, V2V çarpışma kaçınma ve bağlantı kaybı gerilemesi | Kısmi *(yalnız tekil smoke var)* | Çoklu Araç E2E | `Hydronom.GroundStation.SmokeTest`, `Hydronom.Fleet.Tests` | 3 heterojen araçta doğru tahsis; kesişen rotada min ayırma korunur; ağ bölünmesinde yerel emniyet üstün | `HYD-F12-01`..`HYD-F12-03` |
| **I. Data** | `ACC-DAT-01` | `HydronomRunArchive v1` bütünlüğü, deterministik replay ve dijital ikiz sapma | Eksik | Birim + Ent. | `Hydronom.Data.Tests` | SHA-256 manifest tahrifat reddi; `Seek < 10 ms`; özdeş replay sapması `< 1e-12` | `HYD-F13-01`..`HYD-F13-03` |
| **J. Comms** | `ACC-COM-01` | Sınırlı TCP taşıma, CRC/HMAC/anti-replay ve sürümlü TLS/yeniden bağlanma | Kısmi *(Core testli, canlı köprü imzasız)* | Entegrasyon | `Core.*Communication*SmokeTest`, `LifecycleSmokeTest`, `Hydronom.Security.Tests` | Bozuk CRC/HMAC, replay sequence, sürüm uyuşmazlığı reddi; kopma sonrası otomatik yeniden bağlanma | `HYD-F07-03`, `HYD-F07-04` |
| **K. Security** | `ACC-SEC-01` | Gateway AuthN/RBAC, imzalı komut/ACK, denetim kaydı ve gizli bilgi sınırı | Eksik | Güvenlik Testi | `Hydronom.Security.Tests` | `Observer` komutları `403`; süresi geçmiş/imzasız komut reddi; tüm kararlar audit kaydında; repo'da sabit gizli anahtar = 0 | `HYD-F07-01`..`HYD-F07-03` |
| **L. Testing** | `ACC-TST-01` | Çapraz platform (PS 5.1, PS 7, Linux) smoke + xUnit + CI sıfır uyarı | **Doğrulandı (Windows + Linux CI · Run `52152262693`)** | CI / Betik | `check-repository.ps1`, `run-smoke-suite.ps1`, `dotnet test`, `foundation.yml` | 46 proje `-warnaserror` 0 uyarı; 32/32 standalone + xUnit + Web yeşil | `HYD-F02-01`..`HYD-F02-03` |
| **L. Testing** | `ACC-TST-02` | Soak kararlılık, tick jitter ve bileşik arıza kampanyası | Eksik | Perf + Hata Enj. | `Hydronom.Performance.Tests`, `Hydronom.Autonomy.AcceptanceTests` | 100k tick bellek sızıntısı 0; bileşik arızada kontrolsüz itki/çökme 0 | `HYD-F15-01`, `HYD-F15-02` |
| **M. Dev Platform** | `ACC-DEV-01` | JSON Schema, eklenti SDK, `hydronom-cli` ve SemVer paketleme | Eksik | Ent. + Paket | `Hydronom.Sdk.Tests`, `dotnet pack` | Harici araç eklentisi çekirdek değişmeden çalışır; emniyet atlatma girişimi reddedilir; paketler 0 uyarı | `HYD-F14-01`..`HYD-F14-03` |

---

## 4. Kapsam Dışı (Ayrı Donanım Kabul Kapısı Gerektirenler)

Aşağıdaki maddeler bu yazılım yol haritasının kabul matrisinde **kasıtlı olarak kapsam dışıdır** ve bu matrisin %100 yeşil olması aşağıdaki maddelerin geçtiği anlamına **gelmez**:
- Fiziksel araç saha hazırlığı ve güvenlik sertifikasyonu,
- Hydrocard PCB / elektronik bileşen / güç dağıtım doğrulaması,
- HydRust gömülü firmware, SPE/FreeRTOS BSP, IVC, gerçek zamanlı WCET ve fiziksel PWM/ESC/sensör I/O kabulü,
- HydroOS donanım katmanı ve donanım-in-the-loop (HIL) test tezgâhı kabulü.
