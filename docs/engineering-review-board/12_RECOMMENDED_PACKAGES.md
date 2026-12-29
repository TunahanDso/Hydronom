# 12 — Önerilen geliştirme paketleri

> **ARA / TASLAK:** HYDRA son raporu henüz yok.

> **Durum: ARA.** Bağımsız denetimlerin tümü teslim edilmedi (HYDRA taslak aşamasında). Bekleyen çapraz denetimler: HYDRA+NEPTUNE, ARGUS+HYDRA, ATLAS+HYDRA, PROMETHEUS+tümü. Bu dosya o çapraz denetimler geldikçe güncellenecektir.

> **Herkese açık depo:** TunahanDso/Hydronom herkese açıktır. Güvenlik bulguları ATLAS-004, ATLAS-007, ATLAS-008, ATLAS-009, ATLAS-016, ATLAS-020 bu paketten çıkarılmıştır; kimlik ve önem korunur, ayrıntı koordinatörden özel olarak alınabilir.

Bu liste koordinatörün konsolidasyon önerisidir. Şap Şup bulguları bağımsız olarak doğrulayıp geliştirme paketlerine dönüştürecektir. Paketler öncelik sırasıyla verilmiştir; her paket ilgili bulgu kimliklerine bağlıdır. Bir dalda bulunan düzeltme, `main` üzerinde doğrulanmış sayılmaz. Bekleyen çapraz denetimler (HYDRA ile NEPTUNE, ARGUS, ATLAS; PROMETHEUS ile tümü) paket sınırlarını değiştirebilir.

## Paket 1 — Görev başarısı ve durum kaynağı doğruluğu (P0)

- Bulgular: ORION-002 (P0), ARGUS-001 / HYDRA-001 (P0), HYDRA-002 (P0), HYDRA-005 / ARGUS-002 / ORION-014 (P0/P1), HYDRA-013, ARGUS-010 / HYDRA-010, ARGUS-022, XO-002.
- İş: `MissionCompleted` kararını bağımsız saha doğruluğuna bağla; varış kuralına hız ve yerleşme şartı ekle ve derinlik görevlerini kapsa; EstimatedOnly kipinde plan, görev, geometri ve senaryoyu tek kestirim durumuna bağla; varsayılan host karar politikasını gözden geçir.
- Dal durumu: PR #37 (`7e52a5b8`, uç `97fb922d`) EstimatedOnly yalıtımını ve SilSession varışını düzeltiyor; derinlik görevi PR #37'de de erken bitiyor (HYDRA-013).
- Kabul: kestirim hedef dışındayken gerçek hedefe giren koşuda görev tamamlanmamalı; hareketliyken varış bildirilmemeli; Blue Horizon başarısı `Sites.Correct` ile tutarlı olmalı.

## Paket 2 — Fizik bitkisi ve dijital ikiz tutarlılığı (P1)

- Bulgular: NEPTUNE-001, NEPTUNE-002, NEPTUNE-005, NEPTUNE-006 / ATHENA-009, NA-001, NEPTUNE-008, NEPTUNE-020, NEPTUNE-022, ATHENA-006, ATHENA-012, XA-001.
- İş: canlı bitkiyi aile modellerine bağlama kararını ver; hidrostatik, yerçekimi ve düzlem kelepçesi sorunlarını gider; ikizi canlı bitkinin kuvvet yasasına bağla veya yalnız enerji sezgiseli diye etiketle; açısal hız birimini `FromVehicleState` ile düzelt; düşük bataryada HoldPosition sonrası kurtarma tanımla.
- Kabul: aynı kuvvet ve doğru birimle 2 s konum farkı düzlem araçlarda birkaç cm; 20 derece/s başlangıçta ikiz yaw değeri referansla aynı.

## Paket 3 — Algı, füzyon ve öğrenme gözlem sözleşmesi (P1)

- Bulgular: ARGUS-003, ARGUS-004, ARGUS-005, ARGUS-006, ARGUS-007, XA-002, XA-003, XA-004, XA-006, XA-007, ATHENA-016.
- İş: GPS yokken XY=0 yer tutucusunu kabul edilmiş duruma yazma; LiDAR engellerini karara bağla; lab kimliklendirme sözleşmesinin istediği alanları SIL arşivine ekle; eksik hızı held-out hatada sıfır sayma; Yelkin kimliğini ölçülmüş rüzgâra bağla.
- Kabul: gözlenemeyen yatay konum kabul edilmiş kestirim olmamalı; arşiv sözleşmedeki alanları taşımalı.

## Paket 4 — Öğrenme faydasının ölçülmesi (P1)

- Bulgular: ATHENA-001, ATHENA-002, ATHENA-003, ATHENA-004, ATHENA-008 / PROMETHEUS-003, ATHENA-018, XO-001, XO-004, XO-005.
- İş: önce tamamlanan görev tabanı; sonra öğrenme maliyeti dahil, eşlenmiş tohumlu görev faydası deneyi; filo için öğrenme/ikiz ablasyonu.
- Kabul: tamamlanan görevler üzerinde eşlenmiş karşılaştırma; geri ödeme yoksa fayda yok.

## Paket 5 — Gateway, HydRust ve güvenilirlik (P1/P2)

- Bulgular: ATLAS-001, ATLAS-002 / ORION-001, ATLAS-003, ATLAS-011, ATLAS-012, ATLAS-017, ORION-026, ATLAS-010. Güvenlik bulguları ATLAS-004, ATLAS-007, ATLAS-008, ATLAS-009, ATLAS-016, ATLAS-020 bu paketin parçasıdır; ayrıntıları koordinatörden özel olarak alınmalıdır.
- İş: Gateway komutunun Runtime'a gerçekten iletilmesi ve köprü yokken yanlış kabulün kalkması; P07 Foundation CI'nin yeşile dönmesi; hydrust-host'a bağımsız kira ve watchdog; Resilience izolasyonunun `main` CI'da yeşil olması; beş aile için 8 saatlik aktif görev soak.
- Kabul: köprü yokken kabul dönmemeli; P07 CI yeşil; soak kabul ölçütleri ATLAS raporunun 8. bölümünde.

## Paket 6 — Filo ve ürün entegrasyonu (P1/P2)

- Bulgular: ORION-003, ORION-005, ORION-006, ORION-007, ORION-009, ORION-010, ORION-012, ORION-025, OA-001, OA-002, OA-003.
- İş: çoklu Runtime için port ve Gateway yuvası modeli; araç örneği kimliği; filo adım kilidi ve zaman aşımı; FleetSim testlerinin CI envanterine alınması; Blue Horizon'un ürün ve Studio'ya bağlanması.
- Kabul: iki Runtime ayrı portlarda kalkmalı; Gateway iki kimliği ayrı tutmalı; aynı profilden iki süreç farklı tel kimliği almalı.

## Paket 7 — PR birleştirme sırası

- Bulgular: ORION-013, ORION-024, ORION-026, ORION-027, ORION-028.
- İş: `14_INTEGRATION_RISKS.md` içindeki önerilen sıra ve kapılar.

## Paket 8 — Araştırma ve Self-Discovery (PROMETHEUS)

- Bulgular: PROMETHEUS-001 / ARGUS-009, PROMETHEUS-002, PROMETHEUS-003 / ATHENA-008, PROMETHEUS-004 / ARGUS-019, PROMETHEUS-005 (kök lisans yok).
- İş: lisans kararı; devreye alma zincirinin Runtime'dan Gateway'e bağlanması; Mavera görev tabanı; tek kimliklendirme deneyi.

## Araştırma yol haritası (PROMETHEUS)

Aşağıdaki yol haritası PROMETHEUS araştırma incelemesinin parçasıdır ve koordinatör tarafından hazırlanmıştır.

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
