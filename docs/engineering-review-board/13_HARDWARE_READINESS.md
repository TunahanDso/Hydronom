# 13 — Donanım Hazırlığı

> **Durum: NİHAİ.** Yedi bağımsız denetim ve sekiz çapraz denetimin tamamı işlenmiştir.

> **Herkese açık depo:** TunahanDso/Hydronom herkese açıktır. Güvenlik bulguları ATLAS-004, ATLAS-007, ATLAS-008, ATLAS-009, ATLAS-016, ATLAS-020 bu paketten çıkarılmıştır; kimlik ve önem korunur, ayrıntı koordinatörden özel olarak alınabilir.

## 1. Nihai Hüküm

Donanım hazırlığı `main` @ `44c663533402305c7f611c56434aad2d34491bf5` üzerinde **R1**'dir (`ATLAS`, `PROMETHEUS`). `HydRust` sanal host entegrasyonu **R4** olmakla birlikte `HydRust MCU` hazırlığı **R1**'dir (`ATLAS-001`); aktif kaynak ağacında gerçek sensör sürücüsü yoktur (`ARGUS-008`, sensör donanım hazırlığı **R1**). Hiçbir denetim fiziksel donanıma bağlanmamış; ARM/SBC kart üzerinde tick, RSS, jitter veya termal ölçüm yapılmamıştır.

Güvenlik bulguları `ATLAS-004`, `ATLAS-007`, `ATLAS-008`, `ATLAS-009`, `ATLAS-016`, `ATLAS-020` HIL ve donanım öncesi zorunlu kapatılacaklar arasındadır; ayrıntıları herkese açık daldan çıkarılmıştır ve koordinatörden özel olarak alınabilir.

## 2. Gerçek Zamanlı Zamanlama ve Aktüatör Sınırları (ATLAS+HYDRA & HYDRA+NEPTUNE)

- **Tik–frekans uyumsuzluğu (`TH-001`):** `runtime.json` `TickMs=20`, `ControlHz=50`, `ActuatorCommandHz=100` tanımlar; ancak 20 ms tikte aktüatör etkin hızı 50 Hz'i geçemez. SIL/Studio `TickMs=50` kullandığı için kontrol ve aktüatör etkin hızı 20 Hz'dir.
- **Ölçüm kapsamı (`TH-002`):** HYDRA'nın kontrol parkurları `--sil-route` ile koşulmuş ve HydRust köprüsünü dışarıda bırakmıştır. HydRust açık 80 tiklik kısa SIL penceresinde adım p99 2,2–3,6 ms ölçülmüş, ancak uzun kuyruk ve duvar saati kaçırmaları ölçülmemiştir.
- **HydRust okuma zaman aşımı (`TH-003`):** C# tarafındaki okuma zaman aşımı 1500–2000 ms'dir (20 ms tikin 75 katı) ve adımı senkron bekletir; `hydrust-host` içinde yerel watchdog yoktur.
- **VTOL bütçesi eksik:** Demirağ (VTOL) için depoda sayısal bir kontrol frekansı/zamanlama bütçesi tanımlanmamıştır; 20 Hz'in VTOL kararlılığı için yeterliliği doğrulanmamıştır.
- **Tahsis–kontrol boşlukları (`HN-001..006`):** Sabit 24 N / 8 N·m tavanları, `yawConfidence` çarpanı, Mini ROV ters yaw (`HN-002`), MK1 dururken dönememe (`HN-003`) ve Quadrotor yatay itki eksikliği (`HN-004`) fiziksel test öncesi kapatılmalıdır.

## 3. Hedef Kartlar ve Hydrocard Öncesi Zorunlu Kararlar

- **SBC hedefi (Pi 5 / Jetson Orin Nano / Intel N100):** `Hydronom.Runtime` (.NET 8) ve `hydrust-host` Linux üzerinde taşınabilir hedeflerdir; `Studio` yer istasyonunda kalmalıdır. Kart üzerinde en az 3 saatlik soak ve p99 tick jitter ölçümü yapılana kadar hedef öneri düzeyindedir.
- **Hydrocard öncesi 5 mimari karar:**
  1. **Alt seviye otopilot sınırı:** HydRust yalnız yerel güvenlik/watchdog/aktüatör köprüsü mü olacak (ArduPilot/PX4 ile birlikte), yoksa tam tutum/hız kontrolü mü üstlenecek?
  2. **HydroLink tel protokolü:** Kimlik, sıra numarası, ACK eşlemesi, zaman damgası ve donanım acil durdurma (E-stop) semantiği.
  3. **Zamanlama ve watchdog sözleşmesi:** Maksimum komut yaşı (ör. ≤100 ms) aşıldığında PWM/CAN nötr kilidi.
  4. **Sensör veri yolu ve sürücü stratejisi:** Doğrudan C#/Rust sürücü mü, yoksa hareket yetkisi üretmeyen isteğe bağlı ROS 2 / MAVLink köprüsü mü?
  5. **Çoklu araç örnek kimliği (`OA-002`):** Aynı profilin iki fiziksel aracında benzersiz donanım/tel kimliği.

## 4. Fiziksel Donanım Olmadan Tamamlanabilecekler vs Gerçek Ölçüm Gerektirenler

- **Donanım olmadan tamamlanabilir:** WP-01..WP-06 yazılım düzeltmeleri, fizik–ikiz tekilleştirmesi, EKF/CDSE onarımı, tahsis düzeltmeleri, zamanlama/timeout/watchdog yazılımı, güvenlik kapıları, 3 saatlik `main` soak ve Mavera tekrarlı SIL tabanı.
- **Gerçek ölçüm şart:** Hidrodinamik/aerodinamik/lastik katsayıları (`NEPTUNE-019`), gerçek itici gecikmesi/batarya eğrisi, gerçek sensör gürültüsü/GPS'siz sürüklenme, SBC termal/jitter ölçümü ve MCU WCET + elektriksel HIL E-stop doğrulaması.

## 5. Denetçi Hazırlık Kayıtları (Ham CSV Özeti)

| Denetçi | Alt sistem | Seviye | Dal | Commit | Gerekçe |
|---|---|---|---|---|---|
| HYDRA | Otonomi | R4 | main | `44c66353` | Üretim host zinciri çalışır. Mavera nokta görevi yerleşir. EstimatedOnly Derun oturumunda kestirim x=0 iken görev gerçek konuma göre tamamlandı. |
| HYDRA | Navigasyon | R3 | main | `44c66353` | Duvar açıklığı 0.228 m, iki engelli koşu bitmedi, çıkmaz iptal etmedi. U dönüş ve akıntı bitti. |
| HYDRA | Kontrol | R3 | main | `44c66353` | Mavera yerleşti. ARAZİ ve Demirağ yerleşmedi. Derun derinlik hedefe inmedi. |
| HYDRA | Görev yönetimi | R3 | main | `44c66353` | ARAZİ 0.872 m/s ve Demirağ 4.316 m/s ile tamamlandı. Derun derinlik erken bitti. |
| HYDRA | Otonomi | R4 | development/autonomy-core-p04 | `7e52a5b8` | AutonomyState ile EstimatedOnly Derun oturumu kestirim x=0 iken görevi tamamlamadı. Varsayılan gözlenebilirlik hâlâ kapalı. Windows CI kırmızı. |
| HYDRA | Navigasyon | R4 | development/autonomy-core-p04 | `7e52a5b8` | Duvar 1.064 m, iki engelli koşuda dıştan dolaşarak 1.241 m, çıkmaz TARGET_UNREACHABLE. Hareketli engel yolu kesmedi. |
| HYDRA | Kontrol | R4 | development/autonomy-core-p04 | `7e52a5b8` | Demirağ yerleşti, kalıcı hata 0.070 m. ARAZİ yerleşmedi. Quadrotor kalkışı yerleşti. |
| HYDRA | Görev yönetimi | R4 | development/autonomy-core-p04 | `7e52a5b8` | ARAZİ varış hızı 0.436 m/s. Sonra durmadı. Derun derinlik kestirim hızı 0.483 m/s ile erken bitti. |
| NEPTUNE | Canlı fizik bitkisi (IntegrateMarine) | R3 | main | `44c66353` | Runtime SIL hareket üretir. Hidrostatik yok. dt kırpması yalnız sürüklemesi kapalı profilde ve dt>0,05 iken görüldü. Tekrarlı fiziksel SIL zarfı yok. |
| NEPTUNE | Kütüphane 6-DoF SimulationEngine | R3 | main | `44c66353` | RK4 analitik testleri ve determinizm bu denetimde geçti. Canlı Runtime bu motoru bitki olarak kullanmaz. |
| NEPTUNE | Deniz hidrodinamiği kütüphanesi | R3 | main | `44c66353` | MarineHydrodynamicsModel yüzdürme ve bağıl sürükleme içerir; birim testleri geçer. Canlı adıma bağlı değildir. |
| NEPTUNE | Kara dinamiği kütüphanesi | R3 | main | `44c66353` | GroundVehicleDynamicsModel eğim ve sürtünme içerir; canlı ARAZİ GroundTirePhysics ve düzlem kelepçe kullanır. |
| NEPTUNE | Hava / VTOL kütüphanesi | R2 | main | `44c66353` | Hover kütüphane sondasında dengede. Main VTOL sürüklemesi yönelime bağlı. Canlı uçuş AerialFlightPhysics kullanır; geçiş canlıda yok. Veri seti yok. |
| NEPTUNE | Yelken modeli | R3 | main | `44c66353` | Canlı zincir SailboatDynamicsModel çağırır; sıfır rüzgârda itki 0. Polar ölçülmemiş; yatma kelepçeyle silinir. |
| NEPTUNE | Aktüatör dinamiği kütüphanesi | R3 | main | `44c66353` | ActuatorDynamicsModel ve BatteryEnergyModel birim testleri main Simulation paketinde çalışır. Canlı tahsis bunları çağırmaz. |
| NEPTUNE | Canlı aktüatör tahsisi | R2 | main | `44c66353` | Profil itki tavanı tahsise girer. Gecikme, eğri ve batarya düşüşü canlıda yok. |
| NEPTUNE | Ortam alanı main | R2 | main | `44c66353` | OceanEnvironmentField Airy dalga ve akıntı taşır. Canlı Runtime sabit akıntı anahtarı kullanır. |
| NEPTUNE | P04 fizik paketi | R3 | development/simulation-engine-p04 | `bb94d40c` | Kütüphane düzeltmeleri ve telemetri testleri geçti. Canlı bitki IntegrateMarine olarak kaldı. main'e alınmadı. |
| NEPTUNE | P06 ortam motoru | R3 | development/environment-engine-p06 | `ba5f3f65` | Kütüphane testleri 72/72. Runtime bağı ayrı satırda R1. |
| NEPTUNE | Blue Horizon ortak dünya kuvveti | R2 | development/operation-blue-horizon | `439a5b51` | Ortak dünya akıntı ve dış kuvvet enjekte eder. Araç bitkisi IntegrateMarine. Filo koşusu bu denetimde yapılmadı. |
| NEPTUNE | Sensör simülasyonu (fizik gerçeği ayrımı) | R3 | main | `44c66353` | Sim sensörleri fizik durumundan örnek alır. Bu denetim sensör gürültü modelini ayrıca doğrulamadı; fizik gerçeği ile kestirim ayrımı Runtime'da vardır. |
| NEPTUNE | P06 Runtime ortam bağı | R1 | development/environment-engine-p06 | `ba5f3f65` | ScenarioEventEngine kütüphanede var. Hydronom.Runtime içinde çağrı yok. Mimari niyet belgede, canlı bağ yok. |
| ARGUS | Sensör simülasyonu | R4 | main | `44c66353` | Dört sim backend Runtime telemetrisine bağlı; uzun SIL bu koşuda ölçülmedi. |
| ARGUS | Sensör füzyonu | R3 | main | `44c66353` | CDSE canlı; EKF kütüphanede ve irtifa kusuru var; istatistiksel kestirim canlı değil. |
| ARGUS | Otomatik keşif | R2 | main | `44c66353` | Sınıf ve test var; host taramıyor. |
| ARGUS | Kalibrasyon | R2 | main | `44c66353` | Analiz sınıfı var; örneğe uygulanmıyor. |
| ARGUS | Algılama | R2 | main | `44c66353` | Engel listesi senaryo dünya modelinden kopyalanır; LiDAR karara girmez. R3 için gözlenen izin karara girmesi gerekir. |
| ARGUS | Sistem kimliklendirme | R2 | main | `44c66353` | Lab achievedFx ile m,d,q kestirir; Runtime kullanmaz. |
| ARGUS | Sensör donanım hazırlığı | R1 | main | `44c66353` | Aktif sürücü yok. |
| ATHENA | Dijital ikiz | R4 | main | `44c66353` | Runtime Shadow varsayılanı, Predictive SIL rezerv yolu, HydRust'lu SIL kayıtları ve Shadow=Disabled eşitliği var. Aile fiziği eksik, sabit belirsizlik, uzun süreli zorlayıcı doğrulama ve HIL yok. R5 için tekrarlı kampanya görev faydası göstermiyor. |
| ATHENA | Yapay zekâ | R2 | main | `44c66353` | Kural tabanlı karar üretimde. LLM danışmanı isteğe bağlı ve hareket yazmıyor. Eğitilmiş ML, RL, JEPA, PINN, Neural ODE yok. SysID ve anomali sınıfları üretim döngüsünde değil. Prototip/kütüphane düzeyi. |
| ATHENA | Öğrenme | R3 | main | `44c66353` | C# SysID ve kampanya testleri bileşen/SIL düzeyinde çalışmış kayıtlar bırakmış. Öğrenilen model sonraki göreve otomatik bağlanmıyor. AC20'de 0 görev tamamlanması; v2 135'te tamamlanma var ama enerji faydası yok ve n=3. R4 için üretim terfi zinciri yok; R5 için tekrarlı fayda yok. |
| ATHENA | Enerji yönetimi | R3 | main | `44c66353` | SIL enerji sayacı, öğrenme maliyeti ayrımı ve Predictive rezerv Hold yolu var. Rezerv kararı aile fiziği eksik tahminciye dayanıyor. Break-even gösterilmedi. Batarya dinamiği kütüphanede, bu denetimin odağı öğrenme ile enerji etkileşimi. |
| ATHENA | Dijital ikiz | R4 | development/autonomy-core-p04 | `7e52a5b8` | Dal çatala denetleyici adımı ekliyor. Sayısal iyileşme bu denetimde yeniden ölçülmedi. Yelken hâlâ hash alanında. main'den ileri kod var; hazırlık seviyesi dal için de R4, R5 değil. |
| ATHENA | Öğrenme | R3 | development/intelligence-validation-p05 | `937188a8` | P05 v2 135 kayıtlarını hash ile doğrulayıp eşleşmiş karşılaştırma ve break-even hesabı yapıyor. Yeni öğrenici SIL verisine fit etmiyor. main'de yok. Bileşen testi geçti; üretim entegrasyonu yok. |
| ATHENA | Yapay zekâ | R2 | development/intelligence-learning | `9f10f5d7` | Package 04 OLS/WLS/Ridge/Huber/RLS/EKF çevrimdışı. İçerik main'de de var. Sentetik kıyas; SIL fit yok. Üretim AI seviyesi değişmez. |
| ATHENA | Dijital ikiz | R4 | development/operation-blue-horizon | `1aed6b47` | Dal ikiz/yelken/öğrenilmiş oran dosyalarına dokunuyor. Snapshot SHA eski. Sayısal kabul bu denetimde yok. Seviye iddiası Unverified ağırlıklı; kod varlığı R4 üstüne çıkmayı göstermiyor. |
| ATLAS | Aktüatör yönetimi | R4 | main | `44c66353` | Sanal tahsis ve fail-closed HydRust köprüsü var; fiziksel I/O kapalı. |
| ATLAS | HydRust | R4 | main | `44c66353` | Sanal hydrust-host Runtime SIL’e bağlı. MCU ayrı satırdadır. |
| ATLAS | HydRust MCU | R1 | main | `44c66353` | thumbv7em çekirdek derlemesi geçti; adaptör, bağlı imaj, WCET ve HIL yok. |
| ATLAS | HydroLink | R3 | main | `44c66353` | HR/2 sözleşme ve 22 Core testi geçti; canlı yolda kimlik, sıra ve zaman damgası yok. |
| ATLAS | Gateway | R3 | main | `44c66353` | Telemetri gözlemi var; komut Runtime’a gitmiyor. |
| ATLAS | Arıza yönetimi | R4 | main | `44c66353` | C# HydRust çökme ve zaman aşımı fail-closed. Disarm ölçümü plant 0. Host watchdog yok. |
| ATLAS | Gerçek zamanlı performans | R4 | main | `44c66353` | Kısa tick ölçümü var. 3 saatlik soak başka SHA’da. main pin’inde tekrarlı uzun SIL yok; R5 değil. |
| ATLAS | Donanım hazırlığı | R1 | main | `44c66353` | Kart, HIL, PWM/CAN yok. Pi ve N100 uygunluğu önerilen hedeftir. |
| ORION | Filo koordinasyonu | R3 | main | `44c66353` | Core filo motoru birim testinden geçiyor; Runtime, Gateway ve Web host'ları çoklu araç döngüsünü çalıştırmıyor. |
| ORION | Filo koordinasyonu | R4 | development/operation-blue-horizon | `439a5b51` | Üç Runtime ve üç HydRust ortak dünyada koşuyor. Tek tohum tam görev tamamlandı; tekrarlı kampanya yok, bu yüzden R5 değil. |
| ORION | Studio | R4 | main | `44c66353` | Avalonia, ayrı Runtime süreci, replay, editör ve wgpu yolu entegre. Studio.Tests 150 geçti. Canlı masaüstü bu ortamda açılmadı. Çoklu araç sahnesi yok. |
| ORION | Studio | R4 | development/studio-integration | `b495278a` | PR #31 Studio yüzeyi main ile aynı. Core varış kuralı main'den geri. Canlı UI doğrulanmadı. |
| ORION | Web Ops | R2 | main | `44c66353` | Gözlem prototipi var; filo yer tutucu; komut ve görev geçmişi yok; tazelik eksikse 0 ms. |
| ORION | Gateway | R4 | main | `44c66353` | Telemetri, WS, RBAC ve denetim host'ta. Komut iletimi kayıtlı değil. Tek araç durumu. |
| ORION | Replay | R4 | main | `44c66353` | Studio kayıt, işaret ve arşiv yolu var. Canlı replay bellekte. Runtime Data arşivine yazmıyor. |
| ORION | Gerçek zamanlı performans | R4 | development/operation-blue-horizon | `439a5b51` | Tek tam ortak görevde adım p95 6,155 ms ve çarpan 16,43 ölçüldü. Uzun soak ve 10 araç yok. Max adım ~182 ms. |
| ORION | Görev yönetimi | R4 | development/operation-blue-horizon | `439a5b51` | Ortak görev bağımlılık, tahsis ve devralma ile süreç içinde yürüdü. Başarı kapısı bağımsız değil. |
| ORION | Görev yönetimi | R3 | main | `44c66353` | Tek araç görev yöneticisi Runtime ve Studio SIL'de çalışıyor. Filo görev grafiği ürün host'unda yok. |
| ORION | Filo koordinasyonu | R4 | development/operation-blue-horizon | `d1f5899f` | Uç, pin üzerindeki ortak dünya yolunu korur ve FleetSim testlerini ekler. Foundation CI envanter testi yüzünden kırmızı. Tekrarlı kampanya bu uçta koşulmadı. |
| PROMETHEUS | Otomatik keşif | R2 | main | `44c66353` | Pasif keşif sınıfı ve test var; host taraması ve Runtime'dan Gateway'e canlı oturum doğrulanmadı. |
| PROMETHEUS | Kalibrasyon | R2 | main | `44c66353` | Pasif kalibrasyon sınıfı var; üretim akışına bağlı değil. |
| PROMETHEUS | Öğrenme | R3 | main | `44c66353` | Kimliklendirme ve AC-20 çok süreçli testleri var. Öğrenilmiş model yapılandırma ile girer ve varsayılan kapalıdır. Görev faydası bu rolde yeniden ölçülmedi. |
| PROMETHEUS | Dijital ikiz | R4 | main | `44c66353` | Runtime ikiz yolu ve öğrenilmiş model bağlama noktası var. Self-Discovery'nin kendi ikizini kurması üretimde kapalı değil. |
| PROMETHEUS | Yapay zekâ | R2 | main | `44c66353` | Kimliklendirme sınıfları kütüphane ve test düzeyinde. JEPA, PINN, Neural ODE ürün yolu değil. |
| PROMETHEUS | Donanım hazırlığı | R1 | main | `44c66353` | HydRust sanal host. Gerçek keşif ve adaptör yok. |
| PROMETHEUS | Filo koordinasyonu | R2 | main | `44c66353` | Araştırma açısından görev tahsisi literatürü hazır; çok süreçli ortak görev bu rolde doğrulanmadı. |
| PROMETHEUS | Enerji yönetimi | R3 | main | `44c66353` | Öğrenme maliyeti ayrımı belgelerde var. Geri ödeme bu rolde yeniden hesaplanmadı. |
