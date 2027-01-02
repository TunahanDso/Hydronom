# Mevcut yetenek matrisi (P12 başlangıcı)

Denetlenen sürüm: `e924d6307e1c3d9530d61dfc8e211b3c8fb18ab9` (birleşik main), 31 Aralık 2026.

Bu tablo "sınıf var" ile "kabiliyet çalışıyor" arasındaki farkı gösterir. Bir sınıfın bulunması tek başına entegrasyon sayılmadı.

**Nasıl ölçüldü.** `src/` altındaki 1064 C# ve arayüz dosyasında bildirilen türler çıkarıldı. Her programın giriş dosyalarından başlanıp tür adları izlendi; bir programın hiçbir yolla adını anmadığı dosya "ulaşılmıyor" sayıldı. Ölçü iyimserdir: aynı dosyadaki başka bir tür kullanılıyorsa dosya "ulaşılıyor" görünür. Deney sütunu yalnız depoda veya teslim klasörlerinde kaydı bulunan koşuları sayar.

İşaretler: ✔ var · ◐ kısmen · ✘ yok · — ilgisiz. **Fiziksel donanım doğrulaması hiçbir satırda yoktur**; bu yüzden ayrı sütun açılmadı, tek istisna P10 satırında yazılıdır.

| # | Yetenek | Kaynakta | Derleniyor | Runtime kullanıyor | FleetSim'de çalışıyor | Studio'da görünüyor | Test | Gerçek SIL deneyi | Çakışma / açık | P12'ye katkı |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | Çekirdek karar, güdüm, kontrol (Core) | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | Kara aracı düzlem üzerinde sürülüyordu; eğim yoktu | Temel |
| 2 | Araç gövdesi fiziği | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | Üç ayrı gövde modeli vardı, 13 kusur açıktı. P12-02 ile tek model (`VehiclePlant`) | Temel |
| 3 | Dijital ikiz: Disabled / Shadow / PredictiveAdvisory | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ (150 koşu) | Kampanyada kanıtlanmış üstünlük yok | Kıyas kolu |
| 4 | Çevrimiçi öğrenme: Fixed / Passive / Active | ✔ | ✔ | ✔ | ✔ | ◐ | ✔ | ✔ | Kampanyada kanıtlanmış yarar yok | Enerji oranları |
| 5 | HydRust yürütme zinciri (IPC, tahsis, bekçi) | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | — | Araç başına ayrı süreç |
| 6 | FleetSim ortak saat ve süreç yönetimi | ✔ | ✔ | — | ✔ | ✔ | ✔ | ✔ | Üç araçla denenmişti, sayı sabit değil | Temel |
| 7 | Paylaşılan deniz dünyası | ✔ | ✔ | — | ✔ | ✔ | ✔ | ✔ | Düz su, analitik tümsekler; dağ, yol, köprü, nehir yok | Yerine havza gelir |
| 8 | Yer istasyonu operasyonu (`CooperativeOperation`) | ✔ | ✔ | — | ✔ | ✔ | ✔ | ✔ | Kara görevi, ikmal, yardım çağrısı yok; kıyıdaki aday doğrudan "yanlış" sayılıyor | Genişletilir |
| 9 | Araç ajanı (`FleetVehicleAgent`) | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | Alanlar hava, su üstü, su altı; kara yok | Genişletilir |
| 10 | Konum yardımı (P11, `FleetAidV1`) | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | Tek tür yardım, tek akustik sıçrama | Genel yardım protokolüne örnek |
| 11 | Yürütme pencereleri, maliyet teklifi (P11) | ✔ | ✔ | ✔ | ✔ | ◐ | ✔ | ✔ | Yalnız "Advanced" ayarında | Temel |
| 12 | Bağımsız hakem (`MissionEvaluator`) | ✔ | ✔ | — | ✔ | ✔ | ✔ | ✔ | İnsan, ikmal ve kara ölçütü yok | Genişletilir |
| 13 | Olay motoru (`ScenarioEventEngine`) | ✔ | ✔ | — | ✔ | ✔ | ✔ | ✔ | Yağmur, sis fiziği, su seviyesi, heyelan, köprü yok | Genişletilir |
| 14 | Dinamik atmosfer, okyanus alanları | ✔ | ✔ | ✔ (tek araç SIL) | ◐ | ✘ | ✔ | ◐ | FleetSim kendi rüzgâr ve akıntı alanını kullanıyor | Biçim kaynağı |
| 15 | Arazi yükseklik alanı (`GridTerrainHeightField`) | ✔ | ✔ | ✘ | ✘ | ✘ | ✔ | ✘ | Hiçbir program ulaşmıyor | Yerine havza yüzeyi |
| 16 | P13 fiziksel sensör modelleri (LiDAR, sonar, DVL, IMU, GNSS, tekerlek, kamera) | ✔ | ✔ | ✘ | ✘ | ✘ | ✔ | ✘ (yalnız kütüphane kampanyası) | 3526 satır; hiçbir program ulaşmıyor | Havza `IWorldGeometryQuery` sunar; GNSS ve LiDAR modeli bağlanır |
| 17 | GNSS'siz konum süzgeci (`GnssDeniedErrorStateKalmanEstimator`) | ✔ | ✔ | ◐ (`StateEstimatorRunner` seçeneği) | ✘ | ✘ | ✔ | ✘ | Filo kendi dış konum düzeltmesini kullanıyor | Karşılaştırma dışı bırakıldı |
| 18 | Çok araçlı nesne izleyici (`MultiVehicleObjectTracker`) | ✔ | ✔ | ✘ | ✘ | ✘ | ✔ | ✘ | `ObservationStore` aynı işi filoda zaten yapıyor | Tek otorite: `ObservationStore` |
| 19 | İş birlikli konumlama motoru (kovaryans kesişimi) | ✔ | ✔ | ✘ | ✘ | ✘ | ✔ | ✘ | Filoda `NavigationFix` ile ayrı yol | Zincir kuralı alınır |
| 20 | Coğrafi haberleşme kanalı (`GeographicFleetLinkChannel`) | ✔ | ✔ | ✘ | ✘ | ✘ | ✔ | ✘ | `FleetChannel` düz dairesel gölge biliyor | Görüş hattı hesabı `FleetChannel`e bağlanır |
| 21 | Gerçekçi bağ kanalı ve köprü (P10.2) | ✔ | ✔ | ✘ | ✘ | ✘ | ✔ | ✘ | İki paralel kanal modeli | Kullanılmaz; kayda geçti |
| 22 | Mesaj güvenliği (HMAC, tekrar penceresi) | ✔ | ✔ | ◐ (imzalı komut sunucusu) | ✘ | ✘ | ✔ | ✘ | Filo zarfları imzasız | Risk olarak yazıldı |
| 23 | Donanım boru hattı (P10.2, `--hardware-pipeline`) | ✔ | ✔ | ✔ (ayrı kip) | ✘ | ◐ | ✔ | ✘ | Otonomi döngüsüne bağlı değil. Yalnız okunur PC tezgâh kaydı var, araç üzerinde deney yok | Donanım hazırlık raporu |
| 24 | Gateway | ✔ | ✔ | ✔ | ◐ (`FleetIngress`) | ✔ | ✔ | ✔ | Filo kaydı Studio'ya dosya ve süreç üzerinden de geliyor | Gerçek zamanlı görev |
| 25 | Studio filo görünümü, kayıt ve tekrar | ✔ | ✔ | — | ✔ | ✔ | ✔ | ✔ | Dağ, nehir, kara aracı, ikmal gösterimi yok | Genişletilir |
| 26 | Rust 3B görselleştirme | ✔ | ✔ | — | ✔ | ✔ | ✔ | ✔ | Su düzlemi ve deniz tabanı; arazi dokusu, yağmur, sis yok | Genişletilir |
| 27 | Veri arşivi, tekrar motoru (Hydronom.Data) | ✔ | ✔ | ✘ | ✘ | ✘ | ✔ | ◐ (Resilience Lab) | Hiçbir program ulaşmıyor | Kullanılmaz |
| 28 | Keşif (Discovery) | ✔ | ✔ | — | ✘ | ◐ | ✔ | ✘ | Donanım taraması; bu görevde çalıştırılmaz | Yok |
| 29 | Yer istasyonu yapay zekâ yardımcısı | ✔ | ✔ | ✘ | ✘ | ✘ | ◐ (duman) | ✘ | Karar zincirinde değil | Yok |
| 30 | Yelken aracı (Yelkin) | ✔ | ✔ | ✔ | ✘ | ✔ | ✔ | ✔ | Filoda yer almıyor | Yok |
| 31 | Kara aracı (ARAZİ) | ✔ | ✔ | ✔ (tek araç) | ✘ | ✔ | ✔ | ◐ | Filoda hiç koşmadı; ajan onu su üstü aracı sanırdı | Dördüncü araç |
| 32 | Resilience Lab | ✔ | ✔ | sürer | ✘ | ✘ | ✔ | ✔ | Tek araç | Son denetim |
| 33 | Physics Validation | ✔ | ✔ | sürer | ✘ | ✘ | ✔ | ✔ | 13 açık kusur (P12-02'de kapandı) | Son denetim |
| 34 | Autonomy Benchmark | ✔ | ✔ | sürer | ✘ | ✘ | ✔ | ✔ | Tek araç | Son denetim |
| 35 | Fleet Acceptance | ✔ | ✔ | sürer | sürer | ✘ | ✔ | ✔ | Üç araç | Son denetim |
| 36 | Twin Validation | ✔ | ✔ | motoru çağırır | ✘ | ✘ | ✔ | ◐ | İkiz ile gövde aynı denklemleri paylaşıyor | Son denetim |
| 37 | Intelligence Lab, Self-Modeling (Python) | ✔ | — | ✘ | ✘ | ✘ | ✔ | ◐ | Çevrimdışı araştırma | Yok |

## Ulaşılmayan kod

188 643 satırın 47 623'üne (yaklaşık dörtte biri; Studio görünüm dosyaları hariç) hiçbir program ulaşmıyor. En büyük parçalar: haberleşme boru hattı, ikili kodlayıcılar ve taşıma katmanı (yaklaşık 7 000 satır), P13 algı modelleri (3 526), veri arşivi ve tekrar (yaklaşık 2 200), görev değerlendiriciler (1 806), `Core/Simulation/World` (yaklaşık 2 900). Bunlar silinmedi; başka ekiplerin alanlarıdır. P12 yeni bir paralel katman eklemek yerine çalışan yolu genişletir.

## P12 sonundaki durum

Sürüm: kampanyalar `1eb1b445`, 2 Ocak 2027. Üstteki tablo başlangıç kaydı olarak değiştirilmedi. "SIMULATION_VERIFIED" yalnız benzetimde ölçüldüğünü söyler; hiçbir satır fiziksel araçta denenmedi.

| Yetenek (üstteki satır) | P12 sonunda | Durum | Kanıt | Kalan açık |
|---|---|---|---|---|
| Dört araç, tek görev (6, 8, 9, 31) | Kara aracı filoda; her araç ayrı Runtime ve HydRust süreci | SIMULATION_VERIFIED | 351 havza uçuşu, 64 dakikalık gerçek zamanlı görev | F-70, F-74, F-79, F-80, F-87 |
| Havza: dağ, nehir ağı, yol, köprü, taşkın, heyelan, yağmur, sis (7, 13) | Tohumdan üretiliyor, fiziğe bağlı | SIMULATION_VERIFIED | `statistics/`, P12-03, P12-04 | Gerçek havzada ölçüm yok |
| Gövde fiziği (2, 33) | Tek model, 13 kusur kapandı | PARTIALLY_VERIFIED | 77 fizik sınaması | Katsayılar araçta ölçülmedi; temas kuvveti yok |
| Yardım protokolü: çağrı, teklif, atama, ret, devir (10, 11) | Sekiz tür çağrı (arama, tarama, ulaştırma, yol keşfi, derinlik ölçümü, şarj, röle, dönüş); araç adına bağlı değil | SIMULATION_VERIFIED | C ve D grupları | Ek yararı gösterilemedi |
| Haberleşme rölesi (20, 21) | Arazi gölgeli filo kanalında hava ve su üstü rölesi | SIMULATION_VERIFIED | 52 deneme | Kanal modeldir |
| Güverteye iniş, kilit, şarj, kalkış | Yeni | EXPERIMENTAL | 68 deneme uçuşu, 71 şarj | Donanımı yok; göreve yararı gösterilemedi |
| Yardım malzemesi ve kişi doğrulama (12) | Hakem v3, A-01…A-10 | SIMULATION_VERIFIED | 156 ana görev | Kişi algılama geometrik modeldir |
| Denizde arama görevleri (P09) | Eski ölçütlerle yeniden koşuldu | PARTIALLY_VERIFIED | 10 görevin 7'si tam (P09'da 8) | Gerileme: F-83, F-84 |
| Sensör arızasına dayanma | 9 arıza, 36 uçuş | PARTIALLY_VERIFIED | `sensors/` | F-80: susan sonarla "açık" bildirimi |
| Dijital ikiz, çevrimiçi öğrenme (3, 4) | Değişmedi, ana kampanyada kapalı | EXPERIMENTAL | P09 kampanyaları | Yarar gösterilemedi |
| P13 sensör modelleri, GNSS'siz süzgeç, nesne izleyici (16, 17, 18, 19) | Değişmedi, filo görevine bağlanmadı | NOT_VERIFIED | Yalnız birim sınamaları | Bağlanmalı |
| Filo mesajlarında imza (22) | Değişmedi | NOT_VERIFIED | — | Mesajlar imzasız |
| Gateway (24) | Dört araçlı canlı görevi aldı | SIMULATION_VERIFIED | 15 884 satır, 0 ret | Tek araçlık eski bağlantı yoksa 5 saniyede bir hata yazıyor |
| Studio ve 3B dünya (25, 26) | Havza, dört araç, on bir operasyon sayfası, film kaydı | INTEGRATED | 108 görüntü, 21 klip, 3 film | F-86: bellek ve film akıcılığı |
| Aynı tohum, aynı kayıt | Gerçek zaman ve 34 kat hız birebir aynı çıktı; güverte temasında her zaman değil | PARTIALLY_VERIFIED | `live/compare/speeds.json`, 40 tekrar uçuşu | F-85 donmuş sürümden sonra düzeltildi |
| Fiziksel araçta çalışma (23) | Yapılmadı | BLOCKED | [HARDWARE_READINESS.md](HARDWARE_READINESS.md) | Sürücü, kalibrasyon, acil durdurma |
