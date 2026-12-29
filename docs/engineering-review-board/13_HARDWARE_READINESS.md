# 13 — Donanım hazırlığı

> **ARA / TASLAK:** HYDRA son raporu henüz yok.

> **Durum: ARA.** Bağımsız denetimlerin tümü teslim edilmedi (HYDRA taslak aşamasında). Bekleyen çapraz denetimler: HYDRA+NEPTUNE, ARGUS+HYDRA, ATLAS+HYDRA, PROMETHEUS+tümü. Bu dosya o çapraz denetimler geldikçe güncellenecektir.

> **Herkese açık depo:** TunahanDso/Hydronom herkese açıktır. Güvenlik bulguları ATLAS-004, ATLAS-007, ATLAS-008, ATLAS-009, ATLAS-016, ATLAS-020 bu paketten çıkarılmıştır; kimlik ve önem korunur, ayrıntı koordinatörden özel olarak alınabilir.

## Hüküm

Donanım hazırlığı `main` @ `44c66353` üzerinde **R1**'dir (ATLAS, PROMETHEUS). HydRust MCU hazırlığı R1; aktif ağaçta gerçek sensör sürücüsü yoktur (ARGUS-008; ARGUS sensör donanım hazırlığı R1). Hiçbir denetim donanıma bağlanmadı; kart üzerinde tick, RSS ve termal ölçülmedi. Pi 5, Orin Nano ve N100 uygunluğu önerilen hedeftir, ölçüm değildir.

Güvenlik bulguları ATLAS-004, ATLAS-007, ATLAS-008, ATLAS-009, ATLAS-016, ATLAS-020 HIL öncesi kapatılacaklar arasındadır; ayrıntıları herkese açık daldan çıkarılmıştır ve koordinatörden özel olarak alınabilir.

## Hazırlık seviyeleri (denetçi CSV'leri)

| Denetçi | Alt sistem | Seviye | Dal | Commit | Gerekçe |
|---|---|---|---|---|---|
| HYDRA | Otonomi | R4 | main | `44c66353` | Üretim host u analiz, görev, karar, kontrol ve aktüasyonu aynı StepOnceAsync zincirinde çalıştırır. Mavera ve MK1 nokta görevleri sil-route üzerinde bitti. EstimatedOnly yolunda görev ve plan hâlâ gerçeği kullanır. |
| HYDRA | Navigasyon | R3 | main | `44c66353` | Yerel koridor planlayıcı üretimde. Global plan düz yoldur. Bir engel koşusu bitti fakat gövde açıklığı 0.228 m. Hareketli engel haritası plana bağlı değil. |
| HYDRA | Kontrol | R3 | main | `44c66353` | PlatformControlModule PD ve hız ileri beslemesi, SafetyLimiter slew ve deadband üretimde. Üretim kontrolcüsünün aşım ve yerleşme bütçesi bu turda ölçülmedi. HydF05_04 ayrı PI döngüsüdür. |
| HYDRA | Görev yönetimi | R3 | main | `44c66353` | RuntimeTaskAuthority üretimde. Varış hız şartı yok. ARAZİ ve Demirağ görevleri hareketliyken tamamlandı. Derun yatay nokta sil-route üzerinde kapı ile kesildi. |
| HYDRA | Otonomi | R4 | development/autonomy-core-p04 | `7e52a5b8` | PR #37 AutonomyState ile EstimatedOnly tüketicilerini kestirime bağlar. Yerel kabul paketi geçti. Windows CI kırmızı. Tekrarlı kampanya bu turda yeniden ölçülmedi. |
| HYDRA | Navigasyon | R4 | development/autonomy-core-p04 | `7e52a5b8` | ObstacleAwareGlobalPlanner üretim varsayılanı. Aynı Mavera engel koşusunda gövde açıklığı 1.064 m. Hareketli engel tahmini kodda var; bu turda hareketli engel koşusu yapılmadı. |
| HYDRA | Kontrol | R4 | development/autonomy-core-p04 | `7e52a5b8` | TurnModel ve yaw yetkisi koda eklenmiş. Demirağ kalkışında tamamlanma hızı 0.487 m/s ve sonra z 5.061 de 0.019 m/s ölçüldü. Üretim kontrol bütçesi hâlâ HydF05_04 ile aynı şey değildir. |
| HYDRA | Görev yönetimi | R4 | development/autonomy-core-p04 | `7e52a5b8` | ArrivalRule hız şartı ekler. ARAZİ tamamlanma hızı 0.436 m/s, main de 0.872 m/s. Derun derinlik görevi hâlâ hedefe inmeden ve 0.508 m/s ile tamamlandı. |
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
| ATLAS | HydroLink | R3 | main | `44c66353` | HR/2 sözleşme ve 22 Core testi geçti. Canlı yol değerlendirmesi ATLAS-004 kapsamındadır; bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir. |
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

## ATLAS — donanım kaynak bütçeleri

### 7. Teslim 3 — Donanım kaynak bütçeleri

Kart özellikleri kamu kaynağıdır. Aşağıdaki CPU/RAM/tick/bağlantı satırları **önerilen hedeflerdir**, ölçüm değildir. Hydronom’un o karttaki tüketimi ölçülmedi.

| Sınıf | Kamu spec | Önerilen hedef |
|---|---|---|
| Raspberry Pi 5 | 4× Cortex-A76 2,4 GHz, 1–16 GB ([ürün](https://www.raspberrypi.com/products/raspberry-pi-5/)) | Runtime süreci ≤ 1 çekirdek eşdeğeri sürekli; RSS hedefi ≤ 512 MB; tick deadline 20 ms (p99 ≤ 10 ms, max ≤ 20 ms); HydroLink yerel ≤ 1 ms gidiş-dönüş, kayıp sonrası 100 ms içinde nötr. |
| Jetson Orin Nano 8 GB | 6× A78AE, 8 GB LPDDR5, 7–25 W ([NVIDIA](https://www.nvidia.com/en-us/autonomous-machines/embedded-systems/jetson-orin/nano-super-developer-kit/)) | Runtime ≤ 2 çekirdek; RSS ≤ 768 MB; tick 20 ms; kamera/algı ayrı bütçe. SPE eşdeğeri bu kart için depoda yok. |
| Intel N100 / N200 | 4 çekirdek, 6 W, max 16 GB ([N100](https://www.intel.com/content/www/us/en/products/sku/231803/intel-processor-n100-6m-cache-up-to-3-40-ghz/specifications.html), [N200](https://www.intel.com/content/www/us/en/products/sku/231804/intel-processor-n200-6m-cache-up-to-3-70-ghz/specifications.html)) | Runtime RSS ≤ 512 MB; tick 20 ms; disk günlük için ≥ 8 GB boş. |
| STM32H743 sınıfı | Cortex-M7 480 MHz, DP FPU, ≤ 2 MB flash, ≤ 1 MB SRAM ([ST](https://www.st.com/en/microcontrollers-microprocessors/stm32h743-753.html)) | HydRust çekirdek + adaptör flash ≤ 256 KB; SRAM ≤ 128 KB; kontrol tick 1–5 ms; bağlantı kaybında ≤ 50 ms nötr. `hydrust-host` bu hedefe taşınmaz. |
| HYDROCARD | Şema yok | Kart bütçesi, işlemci sınıfı kilitlenmeden yazılmaz. Öneri: aşağıdaki mimari. |

Linux Runtime + MCU HydRust ayrımının sınırları:

- Runtime .NET 8, JSON, dünya modeli ve isteğe bağlı ikiz taşır; MCU’ya sığmaz.
- `hydrust-host` std, heap ve stdio kullanır; MCU firmware’i değildir.
- Çekirdek `no_std` ve küçük durum yapıları MCU’ya adaydır; sürücü, saat, watchdog donanımı ve I/O sahipliği yoktur.
- Bugünkü canlı bağ stdio’dur. MCU ayrımında taşıma, saat alanı ve kira MCU tarafında yeniden kurulmalıdır.
- C# kapısı bugün plant wrench’inin sahibidir. MCU çıkışı açılırsa sahiplik HydRust’a geçmeli; aksi halde iki yazar oluşur.

---

## ATLAS — Hydrocard mimarisi ve Pi / Mini PC fizibilitesi

### 9. Teslim 5 — Hydrocard mimarisi

**Önerilen mimari.** Linux sınıfı bir uygulama işlemcisi (Pi 5, Orin Nano veya N100) Runtime’ı çalıştırır: algı, kestirim, görev, karar, güvenlik sınırlayıcı. Ayrı bir Cortex-M7 sınıfı güvenlik MCU’su HydRust çekirdeğini, yerel watchdog’u, kira zamanlayıcısını ve aktüatör sürücülerini çalıştırır. Aradaki bağ sürümlü HydroLink’tir; kimlik, sıra ve kira MCU’da doğrulanır. EStop hem MCU girişinde hem Runtime’da ayrı hat olarak durur; yazılım veto’su donanım hattının yerine geçmez. Anahtarlar kart güvenli öğesinde veya ortam değişkeninde tutulur; kaynakta durmaz. Telemetri yalnız kimlikli Gateway üzerinden çıkar.

**Alternatif.** Tek Linux SBC üzerinde Runtime ve kullanıcı uzayı HydRust süreci; aktüatör MCU’su yalnız PWM/CAN köprüsü olur. Daha hızlı prototip sağlar. Bağımsız güvenlik gözetimi zayıflar; SBC kilitlenirse köprü MCU’sunun kendi zaman aşımı yoksa son PWM kalabilir. Bu yüzden köprü MCU’sunda bile yerel nötrleme zorunludur.

Hydrocard şeması yoktur. Sürücü yazmadan önce işlemci çifti, I/O sahipliği ve EStop hattı bu iki seçenekten birine kilitlenmelidir.

---

### 10. Teslim 6 — Raspberry Pi ve Mini PC fizibilitesi

Pi 5 (4 GB ve üzeri) ve N100/N200, mevcut .NET 8 Runtime + ayrı `hydrust-host` için **önerilen hedef** olarak bellek açısından uygundur. Gerekçe kamu RAM tavanlarıdır. Bu denetimdeki kısa Runtime RSS yaklaşık 100 MB mertebesindedir; kart RSS’i ölçülmedi. 20 ms tick, termal davranış ve depolama kart üzerinde ölçülmedi.

Yazılım engelleri durur: fiziksel I/O yok, varsayılan Runtime HydRust’u açmaz, Gateway komutu Runtime’a gitmez, 8 saatlik kanıt yok. Pi veya Mini PC üzerinde sürecin açılması HIL değildir.

Jetson Orin Nano Runtime adayıdır. Referans SPE yolu AGX Orin belgesindedir (`hydrust/docs/reference-d315.md`); kabul kapıları yapılmamıştır.

---

## ATLAS — HIL öncesi kapatılacaklar

### 12. Teslim 8 — HIL öncesi kapatılacaklar

1. HydRust adaptörü, fiziksel alan, MCU’da bağımsız watchdog/kira/nötrleme (ATLAS-001, ATLAS-003).
2. ATLAS-004 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.
3. Gateway→Runtime iletiminin varsayılan kurulumda gerçekten açılması (ATLAS-002; P07 dalında kısmi).
4. ATLAS-007, ATLAS-016 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.
5. ATLAS-008 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.
6. ATLAS-009 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.
7. Yazar kaydının IntegratedSil ile hizası (ATLAS-005).
8. Beş aile için 8 saat aktif görev soak (ATLAS-010).
9. Resilience izolasyonunun `main` CI’da yeşil olması (ATLAS-011).
10. Hydrocard işlemci çifti, I/O ve EStop hattının kilitlenmesi.

---

## ARGUS — eksik donanım soyutlama katmanları

### 9. Teslim 7 — Eksik donanım soyutlama katmanları

Eksik olanlar:

- Aktif `ISensorBackend` donanım uygulamaları (USB, UART, I2C, SPI, CAN).
- HydRust tarafında bus okuyan sürücü; envanter sınıflandırıcısı örnek bekler, örnek üretmez.
- Kamera, DVL (main), rüzgâr, pitot, batarya, sızıntı, enkoder örnekleyicileri.
- Tür başına birden fazla montaj.
- Keşif sonucunu profil taslağına bağlayan host adımı. `HydAc06_And_Ac07` testi vardır; Runtime başlangıcı bu servisi çağırmaz.
- Kalibrasyon sonucunu `SensorSample` üzerine yazan uygulayıcı.
- Montaj pozunu (`positionM`, `rotationDeg`) ölçüme uygulayan çerçeve dönüşümü.
- Cihaz kimliği, montaj pozu ve kalibrasyon sürümünü birlikte tutan kayıt.

Korunması gereken sınır: Runtime şu an yalnız `Simulation:Mode=Sim` kabul eder. Donanım sürücüsü eklenmeden bu kapı açılmamalıdır.

---
