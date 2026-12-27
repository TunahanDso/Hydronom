# HYDRONOM — Yazılım Ekosistemi Mimarisi

**Durum:** Mimari tasarım ve mevcut kod tabanı hizalama belgesi (2026-12-27 · F01 kabul kaydı [0044](../../archive/development/0044-2026-12-27-f01-sensor-provenance-config-acceptance.md) ile güncel)  
**Taban Commit:** `24835a108ca2f7b8c9a3bfa65079bed29a0b972d` (`origin/main`)  
**Kapsam:** Yalnızca Hydronom yazılım ekosistemi (C#/.NET otonomi & Studio, Rust + wgpu 3D görselleştirme, Web Ops, Gateway, İletişim, Güvenlik, Veri/Dijital İkiz, Filo, Test ve Geliştirici Platformu).  
**Kapsam Dışı:** Hydrocard elektronik kart tasarımı, PCB/komponent seçimi, HydRust gömülü firmware geliştirme, HydroOS donanım katmanı, fiziksel araç üretimi ve mekanik imalat.

> **Temel Kural:** Bu belgede **mevcut doğrulanmış kod**, **planlanan hedef mimari** ve **araştırma kapısı gerektiren yetenekler** her bölümde açıkça ayrılır. Bir klasörün, arayüzün veya tasarım diyagramının varlığı, o yeteneğin tamamlandığı anlamına gelmez.

---

## 1. Platform Bağımsız Otonomi Vizyonu

Hydronom tek bir tekne veya su altı aracına özgü kontrol yazılımı değildir; farklı fiziksel alanlarda çalışan otonom sistemler için ortak bir yazılım çekirdeği, simülasyon, görselleştirme, operasyon ve doğrulama ekosistemidir:

| Alan | Hedef Araç Sınıfı | Örnek Mühendislik Platformları | Ortak Çekirdekten Paylaşılanlar | Araç Profiline / Adaptöre Ayrılanlar |
|---|---|---|---|---|
| Su üstü | USV (İnsansız Su Üstü Aracı) | Mavera / `hydronom_surface_mk1` | Görev, planlama, karar, güvenlik, telemetri, operasyon, filo | 3/6-DoF hidrodinamik, dümen/diferansiyel itki, yüzey dalga/rüzgâr modeli |
| Su altı | UUV / AUV / Mini ROV | Derun / `hydronom_uuv_main_2026`, `hydronom_mini_rov_2026` | Aynı görev/karar/kontrol/güvenlik/dünya/operasyon çekirdeği | 6-DoF kaldırma kuvveti, derinlik/DVL/sonar sensörleri, 6+ itici tahsisi, tether |
| Kara | UGV (İnsansız Kara Aracı) | Demirağ (hedef) | Aynı görev/dünya/karar/güvenlik/filo/operasyon çekirdeği | Ackermann / diferansiyel sürüş dinamiği, tekerlek-zemin sürtünmesi, eğim/temas |
| Hava | UAV (Sivil Gözlem / Araştırma) | Gelecek hedef | Aynı görev/dünya/karar/telemetri/güvenlik sözleşmeleri | Aerodinamik / multirotor itki modeli, irtifa/rüzgâr kesmesi, enerji zarfı |
| Endüstriyel | Mobil robotik & otomasyon | Gelecek hedef | Aynı görev/sözleşme/güvenlik/veri/dijital ikiz altyapısı | Kinematik zincir, iş alanı emniyet bölgeleri, saha veriyolu adaptörleri |

**Değişmez Mimari İlkeler:**

1. **Çekirdek C#/.NET'te kalır:** Otonomi, görev yürütme, füzyon, dünya modeli, karar, kontrol, simülasyon orkestrasyonu ve operasyon servisleri .NET 8+ / C# üzerinde geliştirilir.
2. **Studio .NET/Avalonia'da kalır:** Masaüstü mühendislik ortamı C#/.NET + Avalonia UI olarak korunur; tam işlevli **Studio Ops** ekranlarını doğrudan içinde barındırır.
3. **3D Görselleştirme Motoru Rust + wgpu'dur:** Yüksek performanslı 3D render, çevre/su/arazi görselleştirmesi ve çevrimdışı video üretimi Rust + wgpu ile yazılır; Studio'nun tamamı Rust'a taşınmaz ve görselleştirme motoru otonomi çekirdeğini asla bloklayamaz.
4. **Otorite ve Veri Ayrımı Kesindir:** Simülasyon gerçeği (`PhysicsTruth`), ham sensör gözlemleri (`SensorSample`), kestirilen durum (`FusedState` / `VehicleOperationalState`), dünya gözlemleri (`RuntimeWorldSnapshot`), görev revizyonu (`RuntimeTaskSnapshot`), kontrol niyeti (`ControlIntent`), güvenlik sınırlamalı komut (`SafetyLimitReport`) ve fiziksel aktüasyon otoritesi birbirine karıştırılamaz.
5. **UI, Gateway ve LLM Aktüatör Otoritesi Değildir:** Ne Studio, ne Web Ops, ne Gateway ne de herhangi bir LLM/SLM doğrudan motor/aktüatör komutu üretebilir veya yerel güvenlik sınırlayıcısını aşabilir.
6. **Simülasyon Başarısı Fiziksel Hazırlık Değildir:** SIL/simülasyon testlerinin geçmesi fiziksel araç, HIL veya saha kabulü yerine geçmez.

---

## 2. Ekosistem Genel Mimarisi ve Sınır Diyagramı

```mermaid
flowchart TB
    subgraph Clients["İstemci Katmanı (Sunum ve Operasyon)"]
        Studio["Hydronom.Studio (.NET / Avalonia)<br/>Mühendislik IDE + Bütünleşik Studio Ops"]
        Viz["Hydronom.Visualization (Rust + wgpu)<br/>3D Render / Sahne Grafiği / Video Çıktısı"]
        WebOps["Web Ops (React / TypeScript)<br/>Tarayıcı Tabanlı Bağımsız Operasyon"]
    end

    subgraph OpsCore["Ortak Operasyon, Güvenlik ve Veri Altyapısı"]
        Contracts["Hydronom.Contracts<br/>Sürümlü Telemetri & Komut Sözleşmeleri"]
        Gateway["HydronomOps.Gateway<br/>HTTP/WS API, AuthN/AuthZ, Denetim Kaydı"]
        Fleet["Hydronom.GroundStation / Fleet<br/>Filo Kaydı, Görev Dağıtımı, Koordinasyon"]
        Data["Hydronom.Data & Digital Twin<br/>Zaman Serisi, Kayıt/Replay, Deney Defteri"]
    end

    subgraph Autonomy["Gerçek Zamanlı Otonomi Çekirdeği (.NET / C#)"]
        Core["Hydronom.Core<br/>Domain, SI, Çerçeveler, Füzyon, Karar, Kontrol, SafetyLimiter"]
        Runtime["Hydronom.Runtime<br/>Tek Yazarlı Durum/Görev/Dünya, Scheduler, ActuationGate, Allocator"]
        Sim["Hydronom.Simulation (Hedef: Ayrıştırılmış Motor)<br/>6-DoF / Kara / Hava Dinamiği, Çevre, Sensör Hata Modelleri, Deterministik Saat"]
        AI["Hydronom.AI<br/>Sınırlı Shadow Uzmanlar, Model/Veri Defteri, SLM Danışmanlık (Otoritesiz)"]
    end

    subgraph HardwareBoundary["Donanım / Dış Taşıma Sınırı (Kapsam Dışı Firmware)"]
        HR1["HR/1 Sürümlü Protokol Sınırı<br/>(Fiziksel I/O ayrı donanım kabulü bekler)"]
    end

    Studio <-->|"Sürümlü Native ABI / İzole Render Sözleşmesi (v1)"| Viz
    Studio <-->|"Hydronom.Ops.Client (HTTP/WS + Auth)"| Gateway
    WebOps <-->|"Aynı Gateway API + Aynı Contracts Şeması"| Gateway
    Gateway --- Contracts
    Gateway <-->|"Sürümlü TCP/TLS + İmzalı Komut/Telemetri"| Runtime
    Fleet <-->|"Filo & Komut Fabric"| Gateway
    Fleet <-->|"Araçlar Arası / Röle"| Runtime
    Gateway --> Data
    Runtime --> Data
    Runtime --- Core
    Runtime <-->|"Simülasyon Gerçeği & Gözlem Sınırı"| Sim
    Runtime -->|"Kapasite-1 Non-Blocking Shadow Mailbox"| AI
    AI -. "Yalnızca Tipli Öneri / Hipotez (Domain Sahibi Doğrular)" .-> Runtime
    Runtime -. "Hedef Fiziksel Köprü (Bu Plan Kapsam Dışı)" .-> HR1
```

---

## 3. Alt Sistem Bazında Sorumluluk, Sözleşme ve Bağımlılık Mimarisi (A–M)

### A. `Hydronom.Core` — Ortak Alan, Sözleşmeler ve Algoritmik Çekirdek
- **Sorumluluk:** Platform bağımsız tüm alan modelleri (`VehicleState`, `Vec3`, `Orientation`, `DecisionCommand`, `TaskDefinition`), koordinat çerçeveleri (`map`, `odom`, `base_link`, `sensor_link`), SI birimleri, zaman/saat sözleşmeleri, iletişim paket/codec/güvenlik primitifleri, sensör ve füzyon veri sözleşmeleri, temel otonomi algoritmaları (`AdvancedAnalysis`, `AdvancedTaskManager`, `AdvancedDecision`, `PlatformControlModule`, `SafetyLimiter`), araç profili şeması ve bilişsel kanıt modelleri (`Core/Cognition`).
- **Eksik / Olgunlaştırılacak Sınırlar:**
  - Açık deterministik saat soyutlaması (`ISimulationClock` / `ITimeSource`) ve çerçeve dönüşüm ağacı (`IFrameTransformProvider` — `map ↔ odom ↔ base_link ↔ sensor_link`).
  - SI birim ve fiziksel büyüklük doğrulama politikalarının (NaN/Inf, açı/hız/kütle zarfı) tek tip merkezileştirilmesi.
  - Sürümlü olay ve hata hiyerarşisi (`DomainError`, `OperationalFault`, durum makinesi geçiş sözleşmeleri).
  - `Hydronom.Core`'un `Hydronom.Runtime`, UI, Gateway veya donanım kütüphanelerine **sıfır bağımlılık** kuralının otomatik mimari testlerle korunması.

### B. `Hydronom.Runtime` — Gerçek Zamanlı Otonomi Yürütme Motoru
- **Kaynak Koddan Doğrulanmış Mevcut Gerçek Yürütme Zinciri (`src/Hydronom.Runtime/Program.cs`):**
  > **Kritik Tespit:** Mevcut kodda `Sensörler → Füzyon → Kontrol` tek kapalı döngü DEĞİLDİR; kasıtlı olarak ayrılmış **iki paralel hat** vardır (`0028`, `0038`, `0040` kararları gereği):

  1. **Aktif Simülasyon Kontrol Hattı (`Program.cs:813–912`):**
     - `SimulationControlState` (tek yazar: sentetik fizik adımı veya açıkça izin verilmiş `ExternalPose`) → `BuildRuntimeFrame(...)` (`RuntimeWorldModel` engelleri + varsa taze TCP `FusedFrame` birleşimi → `RuntimePerceptionSnapshot` + `PerceptionEvidence`)
     - `RuntimeScheduler` zamanlanmış slotları:
       1. `AdvancedAnalysis` (10 Hz) → `RuntimeAnalysisCache`
       2. `RuntimePlanningHost` (5–10 Hz) → `RuntimePlanningCache` (lokal/global rota + lookahead)
       3. `AdvancedDecisionIntent` (10 Hz) → `RuntimeTaskAuthority.TryUpdate` + `RuntimeScenarioGeometryAuthority` + `AdvancedDecision.DecideIntent` → `RuntimeControlIntentCache`
       4. `PlatformControl` (50 Hz) → `PlatformControlModule.Update` → `AutomaticControlCandidate`
       5. `ActuatorCommand` (100 Hz) → `SimulationActuationGate.Tick` (CommandServer epoch/arm/EStop/lease + task/world revizyonu + tazelik) → `SafetyLimiter.LimitAdvanced` → `ActuatorManager.Apply` (6-DoF ridge LS itici tahsisi + slew + ters itki sınırı)
     - Fizik adımı (Command > Scenario > Task > World kilit hiyerarşisinde): `IntegrateSyntheticStateIfNeeded` (`VehicleState.IntegrateMarine` + ortam yüzey/taban sınırı) → `SimulationControlState.CommitSynthetic`
     - Senaryo ilerleme: `RuntimeScenarioController.Tick` (fizik sonrası durum + geometri koruyucusu)
     - Bilişsel gölge işçisi: `RuntimeCognitionHost.TryOffer` (non-blocking, kapasite-1, yalnızca gözlem)

  2. **Tanısal Sensör & Füzyon Hattı (`Program.RuntimeTelemetry.cs`, `RuntimeTelemetryPipeline.cs`):**
     - `SimulationControlSnapshot` → `PhysicsTruthProvider.Publish` → `CSharpSensorRuntime` (`SimImuSensor`, `SimGpsSensor`, `SimDepthSensor`, `SimLidarBackend`) → `CapabilityDrivenStateEstimator` (CDSE, tutarlı kohort + 8 bileşenli `FusionTemporalEvidence`) → `StateAuthorityManager` → `VehicleStateStore` → `RuntimeTelemetryHost` → `TcpRuntimeTelemetryPublisher` (`RuntimeTelemetrySummary`).
     - **Sınır:** Şu an yalnızca `SensorSource:Type=TcpJson` iken örneklendirilir ve her 10 tick'te bir çalışır; kestirilen durum kontrol döngüsünü beslemez (kapalı döngüde kestirim-tabanlı kontrol için açık mod geçişi ve hata/belirsizlik politikası henüz uygulanmamıştır).

- **Hedef Üretim Mimarisi (`Hydronom.Runtime`):**
  - Açık **durum kaynak politikası**:
    - `SimulationTruthControl` (mevcut doğrulama modu: fizik gerçeği kontrol döngüsünde, sensör+füzyon tanısal karşılaştırmada),
    - `SimulationClosedLoopEstimated` (SIL doğrulama modu: sensör modelleri + CDSE/EKF kestirimi kontrol döngüsüne girer; fizik gerçeği ayrı `SimulationTruth` kanalında saklanır ve kestirim hatası ölçülür — ikisi asla birbirinin üzerine yazmaz!).
  - Tüm araç profili parametrelerinin (kütle, atalet, hidrodinamik, itici başına `MaxForwardThrustN` / `MaxReverseThrustN`, sensör listesi, emniyet zarfı) tek kaynaktan `Runtime`'a bağlanması.
  - Deterministik adım zamanlaması (wall-clock `DateTime.UtcNow` bağımlılığı yerine enjekte edilebilir saat + gerçek zamanlı modda monotonik süre koruması).
  - Temiz yaşam döngüsü, kritik görev gözetimi, güvenli durdurma ve kurtarma (`RuntimeLifetime` + `ActuatorManager.Neutralize`).

### C. `Hydronom.AI` — Çok Uzmanlı, Fizik ve Kanıt Kısıtlı Bilişsel Otonomi
- **Mimari Sınır (`docs/architecture/COGNITION.md` ile tam uyumlu):** AI ≠ LLM. Her uzman tipli hipotez, parametre adayı veya görev taslağı üretir; nihai yetki alan sahibindedir (`World`, `Task`, `Twin`, `SafetyLimiter`, `ActuationGate`).
- **Uzman Katmanları:**
  1. **Klasik & Kural Tabanlı Uzmanlar:** Deterministik risk analizi, COLREG/trafik kuralları, kısıt çözücüler, klasik kestirim taban çizgileri (EKF/UKF/faktör grafı) — tüm öğrenilmiş modeller için zorunlu referans.
  2. **Model Tabanlı Planlama & Optimizasyon:** Kısıtlı yörünge optimizasyonu, enerji-duyarlı rota/görev planlama, belirsizlik altında karar (risk zarflı MPC / maliyet haritası).
  3. **Algılama, Sınıflandırma & Anomali Tespiti:** Sensör sapması/donması/çelişkisi için istatistiksel ve öğrenilmiş anomali dedektörleri; gelecek aşamada JEPA benzeri zamansal örtük algı hipotezleri (`C04`).
  4. **Fizik-Bilgili Kalibrasyon ve Artık Dinamikler (`C05`–`C06`):** Çevrimdışı/sürümlü PINN parametre tanımlama (canlı fiziği asla doğrudan ezmez) ve sınırlı artık modeller (Neural ODE / CfC — yalnızca doğrulanmış A/B kazancı + WCET + OOD geri çekilmesi ile).
  5. **Kısıtlı Pekiştirmeli Öğrenme (`C07`):** Yalnızca çevrimdışı/SIL eğitimi, sert güvenlik filtresi arkasında yüksek seviyeli strateji önerisi; sahada kontrolsüz keşif yasak.
  6. **SLM / LLM Operatör Danışmanlığı (`C08`):** Doğal dilden tipli görev taslağı oluşturma, olay/telemetri özetleme, açıklanabilirlik; `AiSafetyGate` + `AiPlanValidator` + açık operatör onayı zorunlu, doğrudan aktüatör/görev yürütme yetkisi **sıfır**.
  7. **Model & Deney Yönetişimi (`C02`, `C09`):** İçerik adresli (SHA-256 doğrulamalı) model/veri kümesi defteri, açıklanabilir karar izi (decision audit record), izole çıkarım işçisi (zaman aşımı, bellek/CPU/VRAM sınırı, geri alma).

### D. `Hydronom.Simulation` — Çok Alanlı, Deterministik Fizik ve Ortam Motoru
- **Mevcut Durum vs Hedef Ayrıştırma:** Bugün simülasyon kodu `Hydronom.Core` (`PhysicsIntegrator`, `VehicleState.IntegrateMarine`) ve `Hydronom.Runtime` (`Program.SyntheticPhysics.cs`, `Program.EnvironmentAwarePhysics.cs`, `SimImu/Gps/Depth/Lidar`, `SimWorldRaycaster2D`, `ScenarioKinematicExecutor`) içine dağılmıştır.
- **Hedef Modül Sınırı (`src/Hydronom.Simulation` — bağımsız .NET sınıf kütüphanesi):**
  - **Deterministik Çekirdek:** Sabit adımlı (`fixed-dt`) simülasyon saati, tohumlu (seeded) PRNG kayıt defteri, tekrar üretilebilir durum serileştirme (`SimulationSnapshot`).
  - **Çok Alanlı Dinamik Motoru (`IDynamicsModel`):**
    - `RigidBody6DofCore`: kütle, kütle merkezi (CoM), 3×3 atalet tensörü, Coriolis/merkezcil terimler, RK4 / yarı-örtük Euler integratörü.
    - `MarineHydrodynamicsModel` (USV/UUV): kaldırma kuvveti, CoB–CoM doğrultucu momenti, ek kütle (added mass), doğrusal/kuadratik sürüklenme, dalga/akıntı/rüzgâr bozucuları.
    - `GroundVehicleDynamicsModel` (UGV — Demirağ): diferansiyel / Ackermann kinematiği, tekerlek kayma/sürtünme, zemin yüksekliği ve temas kısıtları.
    - `AerialDynamicsModel` (UAV): rotor itki/tork modeli, aerodinamik sürüklenme, rüzgâr kesmesi.
  - **Aktüatör & Güç Modelleri:** İtici başına asimetrik ileri/geri limitler, birinci/ikinci derece zaman sabiti, ölü bölge, arıza/sıkışma (jam) enjeksiyonu, batarya/güç tüketim modeli.
  - **Sensör Hata & Gürültü Modelleri:** Sapma (bias), rastgele yürüyüş (random walk), gecikme (latency), paket kaybı (dropout), donma (stuck), aykırı değer (outlier/teleport), çoklu yol ve su altı GPS kesintisi.
  - **Çarpışma & Engel Fiziği:** 2D/3D engel geometrisi, darbe/temas tespiti, görsel hareketten bağımsız fiziksel geçerlilik kontrolleri (enerji/momentum/hız/ivme zarfları).
  - **Deney Altyapısı:** Çoklu çalıştırmalı Monte Carlo koşucusu, parametre taraması, senaryo üreteci ve gerçek kayıtlarla model kalibrasyon karşılaştırması.

### E. `Hydronom.Studio` — .NET / Avalonia Masaüstü Mühendislik ve Operasyon Ortamı
- **Teknoloji Kararı:** C#/.NET 8+ ve Avalonia UI (Windows & Linux) olarak kalır; MVVM mimarisi (`CommunityToolkit.Mvvm` veya yalın komuta/gözlem katmanı) ile modüler çalışma alanı (workspace/dock) düzenine taşınır.
- **Çalışma Alanları (Modüller):**
  1. **Workspace & Proje Yöneticisi:** Araç profilleri, senaryolar, deney kayıtları ve konfigürasyon farkları.
  2. **Araç & Profil Stüdyosu:** `VehicleProfile` görsel editörü (fiziksel boyutlar, kütle, CoM/CoB, atalet, sensör montaj poz/açıları, itici yerleşimi/yönü/limitleri, emniyet zarfı), şema doğrulama ve CAD/3D mesh (`.glb`/`.gltf`/`.obj`/`.stl`) içe aktarma.
  3. **Senaryo & Görev Editörü:** 2D/3D harita üzerinde engel, kapı, yasak bölge, rota/waypoint, hedef kuralı ve ortam koşulları (akıntı, rüzgâr, taban) düzenleme.
  4. **Simülasyon & Deney Merkezi:** Tekil koşu, parametre taraması, Monte Carlo, deterministik replay zaman çizelgesi (scrub/play/step), dijital ikiz fark görünümü, çoklu araç simülasyonu, rapor (Markdown/JSON/CSV) ve video/görüntü dışa aktarma.
  5. **Telemetri & Hata Ayıklama:** Canlı/kayıtlı zaman serisi grafikleri, füzyon bileşen kanıtı (`Measured`/`Derived`/`Held`/`Unavailable`), karar/planlama/limiter/allocator teşhis inceleyici, log ve olay akışı.
  6. **Bütünleşik Studio Ops:** Ayrı uygulama açmadan canlı araç/filo izleme, sağlık/tazelik panosu, alarm yönetimi, yetkilendirilmiş görev başlatma/durdurma/EStop komutları — **Web Ops ile birebir aynı ortak operasyon çekirdeği (`Hydronom.Contracts` + `Hydronom.Ops.Client` + `Gateway`) üzerinden**.

### F. `Hydronom.Visualization` — Rust + wgpu 3D Görselleştirme Motoru
- **Sorumluluk:** Yalnızca 3D render, sahne grafiği, PBR materyaller, ışıklandırma/gölgelendirme, su yüzeyi & su altı (hacimsel sis, kostikler, derinlik sönümlemesi), arazi/gökyüzü/atmosfer, araç eklem/pervane animasyonları, sensör FOV/LiDAR ışın görselleştirmesi, rota/görev katmanları, çoklu araç sahneleri, kamera/sinematik sekanslar, GPU kaynak/VRAM yönetimi, performans profilleme ve yüksek kaliteli çevrimdışı video/kare çıktısı.
- **Studio (.NET/Avalonia) ↔ Rust/wgpu Entegrasyon Mimarisi — Seçenek Değerlendirmesi ve Karar:**

| Seçenek | Artıları | Eksileri / Riskleri | Değerlendirme |
|---|---|---|---|
| **1. Saf In-Process Native FFI (`cdylib` + C-ABI)** | En düşük gecikme, doğrudan Avalonia `NativeControlHost` pencere tanıtıcısına (`HWND` / `X11` / `Wayland`) sıfır-kopya `wgpu::Surface` sunumu, 60+ FPS | Native GPU sürücü çökmesi veya Rust panic (yakalanmazsa) Studio sürecini düşürebilir; çevrimdışı ağır video kodlama UI sürecinin belleğini paylaşır | Canlı viewport için en yüksek performans; ancak tek başına çökme/ağır render izolasyonu zayıf |
| **2. Saf Out-of-Process IPC (Ayrı Süreç + Paylaşılan Bellek / Kare Akışı)** | Tam süreç ve bellek izolasyonu; GPU sürücü çökmesi Studio'yu düşürmez | Platformlar arası sıfır-kopya GPU yüzey paylaşımı (DXGI/DMA-BUF) karmaşık; CPU readback yüksek çözünürlükte (4K/60Hz) bant genişliği maliyeti üretir | Çevrimdışı video/headless render ve izole yeniden başlatma için ideal |
| **3. Seçilen Nihai Mimari: Sürümlü Tek Sahne Sözleşmesi (`hydronom_viz_v1`) Üzerinde İki Çalıştırma Kipi** | **Canlı Viewport:** İnce C-ABI native kütüphane (`hydronom-viz-ffi`, tüm sınırda `catch_unwind`, `NativeControlHost` pencere yüzeyi, tek yönlü sürümlü sahne delta tamponu). **Headless / Çevrimdışı Video & Güvenli Geri Dönüş:** Aynı `hydronom-viz-core` sandığını kullanan ayrı CLI/worker süreci (`hydronom-viz-worker`, IPC + frame/video dosya çıktısı). | İki küçük taşıma sarmalayıcısı (FFI + CLI/IPC) gerekir; ancak çekirdek render mantığı %100 ortaktır | **SEÇİLEN MİMARİ** |

- **Teknik Gerekçeler:**
  1. `hydronom-viz-core` (saf Rust + `wgpu`) tek sahne grafiği ve sürümlü ikili/FlatBuffers-veya-Protobuf-benzeri sabit şemalı `VizSceneDeltaV1` komut akışını tüketir.
  2. **Canlı Studio Viewport:** Avalonia `NativeControlHost` üzerinden platform pencere kolu (`HWND` Windows, `Xlib`/`Wayland` Linux) `wgpu` yüzeyine verilir; C# tarafı asla GPU kaynaklarına dokunmaz, yalnızca `hydronom_viz_v1` C-ABI üzerinden sahne güncellemelerini ve kamera girdilerini gönderir; her FFI girişinde `panic::catch_unwind` + hata kodu zorunludur; sürücü hatasında Studio 2D/telemetri ekranları çalışmaya devam eder.
  3. **Çevrimdışı Video & Başsız (Headless) Render:** Aynı Rust çekirdeği ayrı `hydronom-viz-worker` sürecinde offscreen `wgpu` dokusuyla deterministik zaman çizelgesinden kare/video üretir; Studio donmaz.
  4. **Otonomi İzolasyonu:** `Hydronom.Visualization`, `Hydronom.Runtime` sürecine **asla** bağlanmaz; yalnızca Gateway/Data/Studio üzerinden gelen salt-okunur sahne projeksiyonlarını tüketir. Render gecikmesi veya çökmesi otonomi döngüsünü 0 ms etkiler.

### G. `Hydronom.Ops` — Ortak Operasyon Çekirdeği (Studio Ops + Web Ops)
- **Tek İş Mantığı İlkesi:** Operasyon durum makinesi, telemetri normalizasyonu, tazelik/sağlık hesaplaması, alarm kuralları, komut ön doğrulaması, yetkilendirme ve denetim kayıtları **tek yerde (`HydronomOps.Gateway` + `Hydronom.Contracts`)** yaşar.
- **İki İstemci:**
  - **Studio Ops:** `Hydronom.Studio.Client` (genişletilerek `Hydronom.Ops.Client`) üzerinden Gateway HTTP + WebSocket v1/v2 API'sine bağlanır.
  - **Web Ops (`hydronom-ops/apps/hydronom-web`):** Aynı Gateway HTTP + WebSocket v1/v2 sözleşmesini tüketir; bugün `src/entities/telemetry/` altında boş duran 4 şema dosyası (`telemetry.types.ts`, `telemetry.schemas.ts`, `gateway-events.ts`, `normalize-gateway-payload.ts`) sürümlü Gateway sözleşmesinden üretilen/doğrulanan şemalarla doldurulur; `startMockGatewayStream.ts` kesinlikle üretim varsayılanından izole edilir.

### H. `Hydronom.Fleet` — Çoklu Araç Koordinasyonu ve Filo Yönetimi
- **Mevcut Temel:** `Hydronom.GroundStation` içinde `FleetRegistry`, `Coordination`, `MissionCompatibility`, `Routing`, `Commanding`, `Ack`, `LinkHealth`, `Security`, `WorldModel` sınıfları ve `Hydronom.Runtime/Fleet/VehicleFleetAgent.cs` mevcuttur; ancak canlı Runtime ve Gateway akışına uçtan uca bağlı değildir.
- **Hedef Mimari:**
  - **Hibrit Merkezi + Dağıtık Model:** Yer istasyonu (`GroundStation` / `FleetCoordinator`) çoklu araç keşfi, yetenek-görev eşleştirme, görev dağıtımı ve liderlik/rol ataması yapar; ancak **her araç bağlantı koptuğunda kendi yerel `Runtime` emniyet ve görev kurtarma (RTH/hold/surface) politikasıyla otonom kalır**.
  - Araçlar arası (V2V) durum/engel paylaşımı ve dağıtık çarpışmadan kaçınma (ör. hız engeli / öncelik tabanlı koridor ayırma) aynı `Hydronom.Core.Communication` zarfları üzerinden çalışır.
  - Heterojen filo desteği (ör. ana UUV + mini ROV veya USV röle + UUV) ortak `VehicleProfile` yetenek sözleşmesi üzerinden yürür.

### I. `Hydronom.Data` — Veri Altyapısı, Kayıt/Replay ve Dijital İkiz
- **Hedef Modül (`src/Hydronom.Data`):**
  - Sürümlü kayıt kapsayıcısı (ör. NDJSON+indeks veya SQLite/Parquet tabanlı `HydronomRunArchive v1`): telemetri zaman serisi, olaylar, komut/ACK izleri, karar kayıtları, araç profili anlık görüntüsü ve konfigürasyon hash'i.
  - **Deney Tekrarlanabilirliği:** Her koşu; git commit SHA, araç profili özeti (SHA-256), senaryo özeti, simülasyon tohumu (seed) ve model/algoritma sürümüyle damgalanır (`C02` ile birleşik).
  - **Dijital İkiz Eşleştirmesi:** Gerçek/kayıtlı araç telemetrisi ile aynı girdi altındaki simülasyon çıktısını zaman hizalı karşılaştırıp konum/hız/yönelim/enerji artıklarını hesaplar.

### J. `Hydronom.Communications` — Sürümlü Haberleşme Altyapısı
- **Mevcut Protokollerin Korunması ve Olgunlaştırılması (Gerekçesiz Değişim Yok):**
  1. **Core İkili/JSON Paket Katmanı (`Hydronom.Core.Communication`):** Zaten CRC, HMAC-SHA256, anti-replay sequence, öncelikli kuyruk, adaptif bant genişliği ve delta/kompakt telemetri primitiflerine sahip. **Eksik:** Aktif `Runtime ↔ Gateway` ve `CommandServer` hatları bu güvenli katmanı henüz kullanmıyor; düz imzasız NDJSON kullanıyor.
  2. **Runtime ↔ Gateway TCP NDJSON (`TcpJsonServer` / `RuntimeTcpClientService`):** Sınırlı çerçeve/bayt/bağlantı korumaları mevcut (`0018`). **Hedef:** Sürümlü zarf (`schemaVersion`, `messageId`, `vehicleId`, `sentUtc`), isteğe bağlı TLS + HMAC/oturum doğrulaması ve açık komut/ACK köprüsü.
  3. **Gateway ↔ Studio / Web Ops (HTTP + WebSocket):** REST anlık durum/komut + WebSocket canlı akış korunur; `Hydronom.Contracts` üzerinden sürüm kontrollü v1/v2 sözleşmelerle tekilleştirilir.
  4. **HR/1 Codec (`Hydronom.Core` ↔ `hydrust`):** Mevcut sözleşme korunur (donanım/firmware geliştirmesi bu plan kapsamı dışındadır).

### K. `Hydronom.Security` — Siber Güvenlik ve Otonomi Emniyeti Ayrımı
- **Kesin Kavram Ayrımı:**
  - **Otonomi Emniyeti (Safety):** Fiziksel zararı önleme (`SafetyLimiter`, `SimulationActuationGate`, çarpışma koruması, watchdog, EStop, tazelik/geçersiz veri reddi). Siber güvenlik katmanı devre dışı kalsa bile yerel emniyet sınırları bozulmamalıdır.
  - **Siber Güvenlik (Security):** Yetkisiz erişim, sahtecilik, manipülasyon ve tekrar saldırılarını önleme.
- **Zorunlu Güvenlik Katmanları:**
  - Tehdit modeli (yerel loopback vs LAN/WAN uzak operasyon).
  - Gateway için kimlik doğrulama ve rol tabanlı yetkilendirme (RBAC: `Observer`, `Operator`, `SafetyOfficer`, `Admin`) — mevcut "kimlik doğrulamasız loopback" sınırı uzak erişim açılmadan önce kapatılır.
  - Komut kanalı (`Gateway → Runtime CommandServer`) için kriptografik bütünlük (HMAC/oturum anahtarı), tek kullanımlık nonce/sequence ile anti-replay, komut yaşam süresi (TTL) ve değiştirilemez denetim günlüğü (audit log).
  - Gizli bilgi yönetimi (anahtarlar repo veya appsettings içinde düz metin tutulmaz; ortam değişkeni / OS anahtarlığı), güvenli yapılandırma şema doğrulaması ve tedarik zinciri (`dotnet`/`cargo`/`npm` lockfile + SBOM/audit).

### L. `Hydronom.Testing` — Çok Katmanlı Doğrulama Piramidi
- **Mevcut Durum:** 35 adet standalone konsol smoke projesi (`tests/*SmokeTest`) + 2 PowerShell süreç betiği (`check-runtime-mode.ps1`, `check-runtime-cognition.ps1`) + Rust/Cargo ve Web build kontrolleri. Standart bir xUnit/NUnit test çerçevesi, uçtan uca canlı görev kabul testi, fizik doğrulama testi ve soak/hata-enjeksiyon paketi henüz yok.
- **Hedef Test Piramidi:**
  1. **Sözleşme & Birim Testleri (xUnit):** Core, Simulation, AI, Contracts, Security, Data için hızlı (<10s), deterministik testler.
  2. **Entegrasyon Testleri:** Gateway HTTP/WS, Runtime TCP/CommandServer, AuthN/AuthZ, Studio.Client, Rust FFI ABI sözleşmesi.
  3. **Uçtan Uca Otonomi Kabul Paketi (8 Zorunlu Senaryo):** Gerçek Runtime döngüsü üzerinden görev tamamlama, geçersiz sensör reddi, bayat telemetri, güvenlik/limiter zorlaması, görev iptal/revizyon, aktüatör doyumu, kapanış/kurtarma, deterministik replay.
  4. **Fizik & Regresyon Doğrulaması:** Analitik çözümlerle (serbest sürüklenme, terminal hız, dönme momenti, kaldırma dengesi) sayısal karşılaştırma ve koruma toleransları.
  5. **Hata Enjeksiyonu, Performans & Soak:** Paket kaybı, gecikme, sensör donması, uzun süreli bellek/GC/tick jitter ölçümü.
  6. **Platformlar Arası Çalıştırıcı:** Windows PowerShell 5.1, PowerShell 7 (`pwsh`) ve Linux CI'da tutarlı çalışan test çalıştırma betikleri.

### M. `Hydronom Developer Platform` — SDK, Eklentiler ve CLI
- **Araç Profili SDK'sı & Şema Doğrulayıcı:** JSON Schema + C# doğrulama motoru (`hydronom validate-profile`), yeni araç (USV/UUV/UGV/UAV) oluşturma şablonları.
- **Adaptör & Eklenti Arayüzleri:** Sürümlü `ISensorBackendFactory`, `IActuatorModel`, `IDynamicsModel`, `IPlanningStrategy`, `IDecisionAdvisor` arayüzleri; çekirdek emniyet katmanını atlayamayan kontrollü kayıt mekanizması.
- **Geliştirici CLI (`hydronom-cli`):** Profil/senaryo doğrulama, başsız simülasyon/Monte Carlo çalıştırma, kayıt inceleme/dışa aktarma, kabul matrisi koşusu.
- **Paketleme & Sürümleme:** SemVer uyumlu dahili NuGet paketleri (`Hydronom.Contracts`, `Hydronom.Core`, `Hydronom.Simulation.Sdk`), API belgeleri ve örnek projeler.

---

## 4. Veri Sahipliği ve Sözleşme Matrisi

| Veri / Durum Alanı | Tekil Yetkili Sahip (Owner) | İzin Verilen Tüketiciler | Taşıma Sözleşmesi | Değiştirilemezlik / Sınır Kuralı |
|---|---|---|---|---|
| Simülasyon Fizik Gerçeği | `Hydronom.Simulation` / `SimulationControlState` | Sensör simülatörleri, değerlendirici, dijital ikiz, cognition (gölge) | `PhysicsTruthState` (`map`, UTC, tekil `TraceId`) | Sensör kestirimi veya UI bu gerçeği geri yazamaz |
| Ham Sensör Gözlemleri | `CSharpSensorRuntime` / Sensör Adaptörleri | Füzyon, anomali tespiti, kayıtçı | `SensorSample` (capture/receive/publish UTC, provenance, quality) | Bozuk/bayat örnek temiz alana dönüştürülmez, reddedilir |
| Kestirilen Araç Durumu | `StateAuthorityManager` + `VehicleStateStore` | Tanısal telemetri, (hedef SIL modda) kontrol, dijital ikiz | `VehicleOperationalState` + `FusionTemporalEvidence` (8 bileşen) | Tutulan bileşen orijinal capture zamanını korur, yenilenmez |
| Dünya & Engel Modeli | `RuntimeWorldModel` | Algı, planlama, geometri koruyucusu, sim LiDAR, ops yayını | `RuntimeWorldSnapshot` (atomik içerik revizyonu) | Kısmi/bozuk batch tümüyle reddedilir |
| Görev & Senaryo Durumu | `RuntimeTaskAuthority` + `RuntimeScenarioController` | Planlama, karar, kontrol, ops yayını | `RuntimeTaskSnapshot` (revizyonlu kopya) | Eski revizyona ait kuvvet yeni göreve taşınamaz |
| Kontrol Yetkisi (Arm/EStop/Mode) | `CommandServer` (hedef: AuthZ + SecureCommandReceiver) | `AdvancedDecision`, `PlatformControl`, `SimulationActuationGate` | `ControlAuthoritySnapshot` (monotonik `Epoch`) | EStop açıkça temizlenmeden Arm edilemez |
| Son Aktüasyon Çıkışı | `SimulationActuationGate` → `SafetyLimiter` → `ActuatorManager` | Fizik integratörü, ops aktüatör telemetrisi | `SimulationActuationResult` + `ActuatorAllocationReport` | Yetki kaybında limiter ve iticiler doğrudan nötrlenir |
| Operasyonel Gözlem & API | `HydronomOps.Gateway` (`GatewayStateStore`) | Studio Ops, Web Ops, dış izleme | `Hydronom.Contracts` (`v1`/`v2` HTTP + WS) | Simüle veri asla fiziksel (`IsSimulated=false`) gösterilmez |
| 3D Sahne Durumu | `Hydronom.Studio` → `Hydronom.Visualization` | Yalnızca wgpu render boru hattı | `VizSceneDeltaV1` (C-ABI / izole worker) | Salt-okunur projeksiyon; otonomiye geri besleme yolu yok |
| AI Hipotez / Öneri | `Hydronom.AI` (izole gölge/danışmanlık) | Operatör (SLM) veya ilgili Domain Sahibi (tipli aday) | `MotionForecast`, `AiPlanProposal` + `ModelIdentity` | Doğrudan görev/aktüatör otoritesi **asla** verilmez |
| Deney & Kayıt Arşivi | `Hydronom.Data` | Replay, Studio analiz, dijital ikiz, CI regresyon | `HydronomRunArchive v1` (hash + manifest + zaman serisi) | Yazıldıktan sonra değişmez (immutable) |
