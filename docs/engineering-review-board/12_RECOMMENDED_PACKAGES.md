# 12 — Önerilen Geliştirme Paketleri ve 90 Günlük Sıra

> **Durum: NİHAİ.** Yedi bağımsız denetim ve sekiz çapraz denetimin tamamı birleştirilerek hazırlanmıştır. Her paket Bölüm 22 gereği problem, gerekçe, uygulama, doğrulama, alternatif ve tahmini yük içerir.

> **Herkese açık depo:** TunahanDso/Hydronom herkese açıktır. Güvenlik bulguları ATLAS-004, ATLAS-007, ATLAS-008, ATLAS-009, ATLAS-016, ATLAS-020 bu paketten çıkarılmıştır; kimlik ve önem korunur, ayrıntı koordinatörden özel olarak alınabilir.

## 1. Önceliklendirilmiş Geliştirme Paketleri

### WP-01 — P0 Görev Doğruluğu, PR #36/#37 Birleştirme ve Gözlenebilirlik Kapısı (Gün 1–14)
- **Çözdüğü problem:** Blue Horizon `MissionCompleted` bağımsız saha doğruluğuna bağlı değil (`ORION-002` P0, `XO-002`); görev yöneticisi varışı hız şartı olmadan kabul ediyor (`HYDRA-002` P0); Derun derinlik görevi erken bitiyor (`HYDRA-013` P1); `main` `EstimatedOnly` fizik gerçeğini sızdırıyor (`ARGUS-001`/`HYDRA-001` P0); `MissionObservabilityGate` varsayılan kapalı (`HYDRA-004` P1); PR #36 ve PR #37 `Program.SilReserve.cs` üzerinde çakışıyor (`ORION-024` P1); repo lisansı belirsiz (`PROMETHEUS`).
- **Neden gerekli:** Sahte görev başarısı ve durum sızıntısı kapatılmadan hiçbir SIL sonucu, ablasyon deneyi veya otonomi metriği geçerli sayılamaz.
- **Nasıl uygulanır:** (1) Depoya açık lisans ekle. (2) `FleetRun.Classify` içinde `Sites.Correct` okumasını zorunlu kıl ve `FleetSim` çıkış kodunu görev başarısızlığında sıfır dışı yap (`ORION-009`). (3) Varış kabulüne hız + yerleşme süresi şartı ekle (ARAZİ/Demirağ durmadan bitmemeli) ve Derun derinlik eşliğini düzelt. (4) PR #36 (`bb94d40c`) ile PR #37 (`97fb922d`) arasındaki `Program.SilReserve.cs` çakışmasını `RigidBody6DofState.FromVehicleState` (`NA-001`/`HN-005`) koruyarak çöz, Windows CI'yı onar, `MissionObservabilityGate` varsayılan açık yap.
- **Nasıl doğrulanır:** GPS'siz Derun `EstimatedOnly` koşusu tamamlanmamalı; ARAZİ/Demirağ varışta hız eşiği altında durmalı; yanlış hükümde Blue Horizon `MissionCompleted=false` olmalı; Windows + Linux CI yeşil.
- **Alternatif:** Önce yalnız PR #37'yi (`ORION-024` öncesi) `main`'e alıp PR #36'yı onun üstüne rebase etmek (daha düşük birleştirme riski).
- **Tahmini yük:** L (2 hafta).

### WP-02 — Komut İletimi, Güvenlik Kapıları ve P07 CI Onarımı (Gün 15–30)
- **Çözdüğü problem:** Gateway komut ucu `main`'de iletim olmadan `Accepted=true` dönüyor (`ATLAS-002`/`ORION-001`), P07 Foundation CI kırmızı (`ORION-026`) ve herkese açık daldan çıkarılan 6 güvenlik bulgusu (`ATLAS-004, 007, 008, 009, 016, 020`) açık.
- **Neden gerekli:** Komut güvenliği ve güvenilir iletim sağlanmadan ne dış ağ testi ne de donanım/HIL aşamasına geçilebilir.
- **Nasıl uygulanır:** P07 dalındaki (`b34d1005`) komut köprüsü ve güvenlik düzeltmelerini incele, Foundation CI envanter/test hatalarını düzelt, köprü kapalıyken `Accepted=false` davranışını koru, ayrıntıları koordinatörün özel güvenlik belgesine (`WITHHELD_SECURITY_FINDINGS.md`) göre kapat.
- **Nasıl doğrulanır:** P07 Foundation CI yeşil; köprü kapalı/açık komut kabul testleri; ilgili ATLAS kabul testleri.
- **Alternatif:** İlk 30 günde Gateway komut ucunu üretimden tamamen kapatıp yalnız salt-okunur telemetri bırakmak.
- **Tahmini yük:** M (1–2 hafta).

### WP-03 — Gerçek Zamanlı Tik Bütçesi, HydRust Zaman Aşımı ve Watchdog (Gün 15–30)
- **Çözdüğü problem:** Yapılandırılan 100 Hz aktüatör / 50 Hz kontrol hızları 20 ms / 50 ms döngü tikinden hızlı çalışamıyor (`TH-001`); `--sil-route` HydRust yolunu dışlıyor (`TH-002`); HydRust okuma zaman aşımı 1500–2000 ms ile tik bütçesinin ~75 katı (`TH-003`); `hydrust-host` içinde watchdog yok (`ATLAS`).
- **Neden gerekli:** Gerçek zamanlı kontrol kararlılığı ve özellikle VTOL (Demirağ) uçuş güvenliği doğrulanmamış tik/timeout varsayımlarıyla sahaya taşınamaz.
- **Nasıl uygulanır:** Yapılandırmadaki `ControlHz` / `ActuatorCommandHz` ile `TickMs` tutarlılığını başlangıçta doğrula (veya alt-tik döngüsü ekle); HydRust okuma zaman aşımını kontrol bütçesine çek (ör. ≤100 ms fail-closed); `hydrust-host`'a son geçerli komut yaşını izleyen yerel watchdog ekle; Demirağ için yazılı zamanlama bütçesi tanımla.
- **Nasıl doğrulanır:** HydRust açık tam SIL kontrol koşularında (en az 1000 tik + 3 saat soak) p99 adım süresi < tik bütçesi; yapay gecikmede watchdog komutu sıfırlar.
- **Alternatif:** Kısa vadede `runtime.json` hızlarını gerçek uygulanabilen `TickMs` hızıyla eşitleyip yanıltıcı 100 Hz ayarını kaldırmak (XS).
- **Tahmini yük:** M (1–2 hafta).

### WP-04 — Canlı Fizik, Dijital İkiz ve Kestirim Tekilleştirmesi (Gün 31–60)
- **Çözdüğü problem:** Canlı SIL `IntegrateMarine` çalıştırırken kütüphane 6-DoF modelleri boşta (`NEPTUNE-001`), Derun canlıda yüzdürmesiz (`NEPTUNE-002`), ikiz canlıdan farklı kuvvet yasası kullanıyor (`NEPTUNE-006`/`ATHENA-009`), kestirim yokken ikiz fizik durumunu alıyor (`XA-001`), CDSE GPS yokken XY=0 yer tutucusu üretiyor (`ARGUS-003`, `XA-002`), EKF kütüphanede ve irtifa kusurlu (`ARGUS-004`), PR #37 hareketli engel/rüzgâr ve rezerv akıntısı simülasyon gerçeğini kullanıyor (`AH-001..003`).
- **Neden gerekli:** Fizik ve ikiz tekilleştirilmeden ne dijital ikiz öngörüsü ne de dış fizik motoru karşılaştırması (`PA-006`) bilimsel olarak anlamlıdır.
- **Nasıl uygulanır:** (1) Canlı Runtime fizik adımını aileye göre kütüphane `SimulationEngine` + hidrodinamik/kara/hava/yelken modellerine bağla. (2) İkiz rollout adımını aynı kuvvet yasasına ve geçerli kestirim kapısına bağla (kestirim yoksa rollout reddet). (3) CDSE'de geçersiz ekseni `NaN`/geçersiz işaretle, XY=0 yer tutucusunu kaldır; EKF irtifa hatasını düzelt. (4) `AH-001..003` sızıntılarını sensör gözlemi/tahmin katmanına al.
- **Nasıl doğrulanır:** Aynı kuvvetle canlı bitki–ikiz 2 s sapması düzlem deniz aracında birkaç cm; Derun su altında hidrostatik denge; GPS kesildiğinde XY=0 üretilmemesi; `NEPTUNE` ve `ARGUS` kabul matrisi.
- **Alternatif:** İlk aşamada yalnız **Mavera** için canlı bitki + ikiz + EKF tekilleştirmesini tamamlayıp diğer dört aileyi ikinci faza almak (daha hızlı Mavera görev tabanı).
- **Tahmini yük:** XL (3–4 hafta; yalnız Mavera için M–L).

### WP-05 — Araç Ailesi Kontrol ve Tahsis Düzeltmeleri (Gün 31–60)
- **Çözdüğü problem:** Sabit 24 N / 8 N·m tavanları profil yetkisiyle uyumsuz (`HN-006`, `HYDRA-009`), `yawConfidence` çarpanı dönüş momentini aşırı küçültüyor (`HN-001`), Mini ROV yaw isteği sıfıra yakın ve ters işaretli (`HN-002` P1), Surface MK1 dururken dönemiyor ve >85° hatada surge kesiliyor (`HN-003` P1), Quadrotor yatay `Fx` üretemiyor (`HN-004` P1).
- **Neden gerekli:** Farklı araç ailelerinde kontrol kararlarının fiziksel olarak gerçekleşebilmesi için zorunludur.
- **Nasıl uygulanır:** Kontrol tavanlarını profil itki/moment yetkisiyle ölçekle, `yawConfidence` ölçeklemesini kaldır; Mini ROV itici yerleşim/tahsis matrisini düzelt; MK1 için minimum ileri itkili dönüş veya dümen-itki eşlemesi ekle; Quadrotor için eğim (pitch/roll) tabanlı yatay rehberlik katmanı ekle (veya profili desteklenmeyen görevden çıkar).
- **Nasıl doğrulanır:** Mavera 90° hatada |Tz| ≥ 4 N·m (`HN-001`); Mini ROV yaw yönü doğru ve ≥ %50 yetki (`HN-002`); MK1 180° dönüş tamamlar (`HN-003`); Quadrotor yatay nokta görevi (`HN-004`).
- **Alternatif:** Kısa vadede desteklenen ürün araçlarını Mavera + Derun ile sınırlayıp Mini ROV, MK1 ve Quadrotor profillerini "deneysel / desteklenmiyor" olarak işaretlemek (S).
- **Tahmini yük:** L (2–3 hafta).

### WP-06 — Mavera Görev Tabanı, SIL Arşiv Sözleşmesi, Devreye Alma Zinciri ve İlk SysID Deneyi (Gün 61–90)
- **Çözdüğü problem:** 0/450 doğrulanmış görev tamamlanması (`ATHENA-001`), yayımlanan SIL arşivinin lab sözleşmesini karşılamaması (`XA-003`), Self-Discovery'nin Runtime → Gateway devreye alma ekranına bağlı olmaması (`ARGUS-009`), Mavera araştırma tabanının HYDRA/ARGUS kapılarına bağlı olmaması (`PA-004`).
- **Neden gerekli:** Tek bir araçta (Mavera) tekrarlı, dürüst ve ölçülebilir bir görev tabanı kurulmadan ne öğrenme faydası ne de akademik yayın iddiası doğrulanabilir.
- **Nasıl uygulanır:** (1) WP-01 + WP-04 kapıları açıkken Mavera için çok tohumlu (≥20 tohum) tekrarlı SIL görev tabanı ve 3 saatlik `main` soak koşusu çalıştır. (2) Runtime veri arşivini `Hydronom.Data` + lab kimliklendirme sözleşmesine hizala (`XA-003`, `XA-005`). (3) Pasif keşif/devreye alma kaydını Runtime'dan Gateway'e taşı (`ARGUS-009`). (4) Ön kayıtlı başarı eşiği ve enerji geri ödeme (break-even) hesabıyla tek bir Mavera SysID ablasyonu tasarla ve koş.
- **Nasıl doğrulanır:** Mavera ≥ %90 tekrarlı görev başarısı (gerçek durum yalıtımlı + hız şartlı); 3 saat soak sıfır çökme; arşivden doğrudan fit edilen model saklı (held-out) testte hata düşürür veya olumsuz sonuç dürüstçe raporlanır.
- **Alternatif:** SysID ablasyonunu 90. gün sonrasına bırakıp ilk 90 günde yalnız Mavera tabanı + devreye alma zincirini kapatmak.
- **Tahmini yük:** L (3–4 hafta).

### WP-07 — Çoklu Araç / Filo Ölçekleme ve Blue Horizon Ürünleştirme (90 Gün Sonrası / Faz 2)
- **Çözdüğü problem:** `main` ürün host'ları çoklu araç filo döngüsünü çalıştırmıyor (`ORION-003`), Gateway tek araç yuvasına sahip (`ORION-005`), Studio/Web Ops tek araç çiziyor (`ORION-006`, `ORION-012`), port/kimlik çakışması ve en yavaş araç adım kilidi var (`OA-001..003`), filo öğrenmesi ablasyonu yok (`XO-001`, `XO-005`).
- **Neden gerekli:** 3+ araçlı operasyon ve 10+ araç ölçeklemesi için mimari önkoşuldur.
- **Nasıl uygulanır:** Gateway durum deposunu `vehicleId` anahtarlı sözlüğe geçir; her Runtime/HydRust örneğine benzersiz örnek kimliği ve dinamik/yapılandırılabilir port ata; Blue Horizon adım senkronizasyonunu zaman aşımı kontrollü yarı-asenkron modele taşı; `LearnedModels` yüklemesine tohum/senaryo/özet (hash) doğrulaması ekle (`XO-005`).
- **Nasıl doğrulanır:** 3 ve 10 araçlı tekrarlı SIL koşusu, bağımsız `Sites.Correct` kapısı açık, Gateway ve Web Ops tüm araçları ayrı izler.
- **Alternatif:** Tek araç (Mavera) saha doğrulaması bitene kadar çoklu araç geliştirmesini yalnız `FleetSim` deney dalında tutmak (`PROMETHEUS` önerisi).
- **Tahmini yük:** XL (4–6 hafta).

### WP-08 — Donanım / HIL Hazırlığı ve Hydrocard Mimari Kararları (90 Gün Sonrası / Faz 2–3)
- **Çözdüğü problem:** Donanım hazırlığı R1 (`ATLAS-001`, `ARGUS-008`); alt seviye otopilot sınırı belirsiz (`PROMETHEUS`); SBC/ARM ölçümü ve MCU adaptörü/HIL yok.
- **Neden gerekli:** Fiziksel prototip ve havuz/göl testine geçiş için zorunludur.
- **Nasıl uygulanır:** (1) Mimari karar belgesi: HydRust yerel güvenlik + ArduPilot/PX4 otopilot köprüsü mü, yoksa tam HydRust kontrol mü? (2) Pi 5 / Orin Nano üzerinde `Runtime` + `hydrust-host` 3 saatlik soak ve tick jitter ölçümü. (3) İlk gerçek sensör sürücüsü (IMU/GPS) ve HIL test düzeneği.
- **Nasıl doğrulanır:** SBC üzerinde p99 tick < 20 ms, sıfır termal kısma; HIL'de acil durdurma ve bağlantı kopmasında ≤100 ms içinde PWM=nötr.
- **Alternatif:** İlk fiziksel Mavera testini doğrudan ArduPilot (ArduRover) alt seviye otopilotu + Hydronom yüksek seviye görev/karar katmanı ile yapmak (en hızlı ve en güvenli yol).
- **Tahmini yük:** XL (6–8 hafta).

## 2. Özet 90 Günlük Uygulama Sırası

| Dönem | Paketler | Çıktı ve Kabul Kapısı |
|---|---|---|
| **Hafta 1–2 (Gün 1–14)** | **WP-01** | Lisans dosyası; `ORION-002` + `HYDRA-002` + `HYDRA-013` kapalı; PR #36/#37 çakışması (`ORION-024`) çözülüp `main`'e alınmış; `MissionObservabilityGate` varsayılan açık; Windows + Linux CI yeşil. |
| **Hafta 3–4 (Gün 15–30)** | **WP-02, WP-03** | Gateway komut köprüsü ve tüm ATLAS güvenlik kapıları kapalı; P07 Foundation CI yeşil; `TickMs`–`ControlHz` uyumu ve HydRust zaman aşımı + host watchdog tamamlanmış. |
| **Hafta 5–8 (Gün 31–60)** | **WP-04, WP-05** | Canlı fizik–ikiz tekilleştirilmiş (en az Mavera + Derun); CDSE XY=0 kaldırılmış; `AH-001..003` kapalı; Mini ROV/MK1/Quadrotor tahsis kararları veya düzeltmeleri tamamlanmış. |
| **Hafta 9–12 (Gün 61–90)** | **WP-06** | Mavera çok tohumlu tekrarlı SIL görev tabanı + 3 saat `main` soak; lab uyumlu SIL arşivi (`XA-003`); Runtime → Gateway devreye alma kaydı (`ARGUS-009`); ön kayıtlı ilk Mavera SysID ablasyonu. |

## 3. PROMETHEUS Araştırma Yol Haritası Özeti (6 / 12 / 24 Ay)

> `PA-004` ve `PA-006` çapraz denetim düzeltmeleri işlenmiştir: Mavera görev tabanı WP-01 kapılarına, dış fizik simülatörü karşılaştırması (Stonefish/VRX, JSBSim, Chrono) ise WP-04 canlı bitki tekilleştirmesine bağlanmıştır.

## 12 — Araştırma yol haritası

Bu yol haritası, ayrı bir PROMETHEUS botu bulunmadığı için koordinatör (Grok Bot) tarafından hazırlanmıştır.

İnceleme tabanı: TunahanDso/Hydronom main `44c663533402305c7f611c56434aad2d34491bf5`. Salt okunur inceleme. Test çalıştırılmadı.

Amaç, küçük bir üniversite ekibinin taşıyabileceği sırayı vermektir. Yeni öğrenme mimarisi, mevcut zincir kapanmadan başlamaz.

### İlkeler

1. Tek araç: Mavera. Diğer aileler ayrı kabul ister.
2. Tahmin hatası, görev başarısı değildir.
3. Öğrenme maliyeti toplam maliyete eklenir.
4. Simülasyon karşılaştırması fiziksel doğrulama değildir.
5. Donanım, yazılım zinciri kapandıktan sonra gelir.
6. GPL kod kopyalanmaz; lisans kararı önce verilir.

### 3 ay

| Sıra | İş | Problem | Doğrulama | Yük |
|---|---|---|---|---|
| 1 | Lisans dosyası ve üçüncü taraf listesi | Kullanım hakkı tanımsız | Kökte LICENSE | XS |
| 2 | Devreye alma zincirini Mavera SIL'de bağla | Sınıflar testte, ekran Runtime'dan dolmuyor | Studio kaydı Runtime oturumuyla aynı kimlikte | M |
| 3 | Mavera görev tabanını dondur | Tamamlanmayan görevde öğrenme ölçülemez | Tamamlanma, durma nedeni, enerji | M |
| 4 | Öğrenilmiş modelin yapılandırma ile girişini belgele | Elle verilen parametre, öğrenilmiş model sanılabilir | Varsayılan kapalı; kimlik uyuşmazlığı reddi | XS |
| 5 | JEPA, PINN, Neural ODE ve RL'yi yol haritasında araştırma bekletmesine al | Erken karmaşıklık | Yeni ürün kartı açılmaması | XS |

Bu üç ayda diğer denetimlerin yüksek öncelikli entegrasyon ve güvenlik işleri, araştırma deneyinden önce gelir. Bu yol haritası o işleri yeniden tanımlamaz.

### 6 ay

| Sıra | İş | Problem | Doğrulama | Yük |
|---|---|---|---|---|
| 1 | Mavera gri kutu kimliklendirme | Parametre kestirimi görev faydasına bağlanmadı | Saklı RMSE ve tamamlanma ayrı | M |
| 2 | Tanımlanabilirlik kapısı | Kütle ile itki ölçeği ayrılamayabilir | Belirsiz parametre tek sayı olarak yayımlanmaz | S |
| 3 | Kapalı çevrim yanlılığı | Görev kaydı açık deney değildir | İki rejim kestirim farkı | S |
| 4 | Enerji geri ödeme | Öğrenme ek maliyet getirir | Geri ödeme yoksa fayda yok | S |
| 5 | Pasif kalibrasyonun kayıtlı örneğe uygulanması | Sınıf akışa bağlı değil | Hareketli pencere bias yazmaz | S |
| 6 | Bağımsız fizik karşılaştırması | Kendi simülasyonu kendi doğrusunu üretir | Açık çevrim tepki farkı; saha iddiası yok | M |

### 12 ay

| Sıra | İş | Problem | Doğrulama | Yük |
|---|---|---|---|---|
| 1 | İkinci aile, ayrı protokol | Mavera sonucu aktarılamaz | Ailenin kendi saklı testi | M |
| 2 | Gölge terfi ve geri alma | Yeni model eski koşulu bozabilir | Bozuk aday terfi edilmez; geri alma önceki davranışı getirir | M |
| 3 | Sensör sapması ile dinamik değişimin ayrılması | Aynı artık iki nedenden gelebilir | Etiketli iki arıza ayrı sınıflanır | M |
| 4 | Alt seviye otopilot sınırı kararı | Hydrocard öncesi mimari açık | Yazılı karar: HydRust yerel güvenlik mi, tam otopilot mu | S |
| 5 | İsteğe bağlı ROS 2 telemetri köprüsü | Sürücü ekosistemi dışarıda | Köprü hareket yetkisi üretmez | M |
| 6 | HIL hazırlık listesi | Host testi gömülü doğrulama değildir | Yazılım zinciri kapalı; hedef kart seçili | M |

### 24 ay

| Sıra | İş | Problem | Doğrulama | Yük |
|---|---|---|---|---|
| 1 | Tek araçta kontrollü fiziksel ölçüm | Katsayılar ölçülmedi | Bağımsız ölçümle saklı karşılaştırma | L |
| 2 | Fiziksel değişiklik tespiti | Model zamanla eskir | Bilinen değişiklik yakalanır; yanlış alarm raporlanır | M |
| 3 | Çok araç, tek araç kanıtından sonra | Ortak görev henüz araştırma tabanı değil | Bir aracın gözlemi diğerinin kararını değiştirir | L |
| 4 | Hibrit artık modeli, yalnız parametrik model yetmezse | Erken PINN/Neural ODE | Saklı hata ve hesap maliyeti | M |
| 5 | Yayın | Katkı deneyle gösterilmeli | Önceden yazılmış eşik; başarısız koşular saklı | M |

### Bilerek ertelenenler

- JEPA / V-JEPA dünya modeli
- PINN ve Neural ODE
- Pekiştirmeli öğrenme ile görev kontrolü
- Dağıtık dijital ikiz
- Filo seviyesinde öğrenme
- Beş ailenin aynı anda fiziksel doğrulaması

### 90 günlük sıra

1. Lisans.
2. Diğer denetimlerin işaret ettiği komut, kimlik ve CI boşlukları. Bunlar araştırma önkoşuludur.
3. Mavera görev tabanı.
4. Devreye alma kaydının Runtime'dan Gateway'e bağlanması.
5. Tek bir Mavera kimliklendirme deneyi tasarımı; koşu, taban görev tamamlanınca.

### Yayın adaylarının zamanı

- 6. ay sonunda: Mavera protokolü teknik rapor.
- 12. ay sonunda: maliyet dahil görev faydası, eğer tamamlanan görev varsa.
- 24. ay: fiziksel ölçüm varsa kontrollü doğrulama bildirisi. Yoksa simülasyon sonucu saha sonucu diye yazılmaz.
