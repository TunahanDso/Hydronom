# Gerçek donanıma hazırlık

**Sonuç: dört araçtan hiçbiri sahaya hazır değildir.** Bütün kanıtlar benzetimdendir (SIL). Bu çalışmada port taranmadı, motor komutu verilmedi, gömülü yazılım yüklenmedi.

Etiketler: `SIMULATION_VERIFIED` benzetimde kampanyayla sınandı · `IMPLEMENTED` kod ve birim testi var, araçta denenmedi · `NOT_VERIFIED` kanıt yok · `BLOCKED` başka bir işin bitmesi gerekir.

## Dört araç için ortak durum

| Konu | Elimizdeki kanıt | Bulunmayan kanıt | Durum |
|---|---|---|---|
| Görev, karar, güdüm | Kampanya kayıtları; karar başına ölçümden itkiye iz | Araç üstü bilgisayarda çalışma | `SIMULATION_VERIFIED` |
| Konum ve ataletsel ölçüm | NMEA 0183, UBX, BNO085, WitMotion çözücüleri ve testleri | Gerçek alıcıdan akan veriyle bu görev | `IMPLEMENTED` |
| Derinlik, basınç, kısa menzil, akım | MS5837, BMP280, TFmini-S, INA226 çözücüleri | Aynı | `IMPLEMENTED` |
| Lidar, sonar, DVL, kamera sürücüsü | Yok; FleetSim geometrik model üretir | Sürücü, zaman damgası, kalibrasyon | `NOT_VERIFIED` |
| Görüntüden insan tanıma | Yok; algı, menzil ve örtülmeye bağlı bir olasılık modelidir | Veri kümesi, model, yanlış alarm oranı | `NOT_VERIFIED` |
| Motor ve ESC sürücüsü | Yok; HydRust yalnız sanal çıkış yazar | Sürücü, itki eğrisi, yön denetimi | `BLOCKED` |
| Gözetim zamanlayıcısı | HydRust'ta kalp atışı ve bayat hedef denetimi, hata kilidi; testleri geçer | Ayrı bir mikrodenetleyicide, sistem donmuşken | `IMPLEMENTED` |
| Acil durdurma | Yazılımda kilitlenen hata ve yalnız yerinde kaldırma kuralı | Gücü kesen fiziksel düğme ve röle | `NOT_VERIFIED` |
| Elle devralma | Kumanda yetkisi sözleşmesi ve testleri | Telsiz kumandadan gecikmesi ölçülmüş devir | `IMPLEMENTED` |
| Haberleşme | Benzetilmiş telsiz ve akustik kanal | Gerçek telsizle menzil, kayıp ve gecikme | `SIMULATION_VERIFIED` |
| Mesaj güvenliği | Kumanda hattında imza; filo mesajları imzasız (L-7) | Filo mesajlarında kimlik doğrulama | `NOT_VERIFIED` |
| Batarya ölçümü | Benzetilmiş ölçüm, INA226 çözücüsü | Akım sıfırlama, kapasite ve soğuk hava eğrisi | `IMPLEMENTED` |
| Telemetri bütünlüğü | Kayıt ve SHA-256 manifesti | Güç kesilince yarım kalan kayıt | `SIMULATION_VERIFIED` |
| Zamanlama | 50 ms adımın hesap süresi dizüstü bilgisayarda ölçüldü ([kampanya sonuçları](P12_PROGRESS.md)) | Araç bilgisayarında, ısınmışken, en kötü durum | `PARTIALLY_VERIFIED` |

Ölçülen süreler i7-11800H içindir ve araç bilgisayarına taşınamaz.

## Demirağ, sabit kanatlı dikey kalkış

| Konu | Gerekli olan |
|---|---|
| Yazılım | Keşif, güverteye iniş ve şarj benzetimde çalışıyor. Aerodinamik katsayılar ölçülmüş değil |
| Eksik sensör | Hava hızı ölçer, güvertedeki işareti gören kamera, yere yakın menzil ölçer |
| Kalibrasyon | İtki ve tork eğrileri, ağırlık merkezi, kamera ile gövde arasındaki açı |
| Zamanlama | İç denetim döngüsü bu yazılımda 20 Hz'dir; gerçek bir hava aracının yönelim döngüsü çok daha hızlı, ayrı bir uçuş denetleyicisinde çalışmalıdır |
| Güvenlik sınırı | Rezerv 58,52 Wh; iniş konisi ve vazgeçme kuralları benzetimde sınandı |
| İlk güvenli adım | Pervanesiz masa deneyi, sonra bağlı askı deneyi |
| En büyük açık | Uçuş denetleyicisi ve sertifikalı uçuş sonlandırma yok. Hareketli güverteye iniş, gerçek temas, kaldırma etkisi ve dalga spektrumu ölçülmeden denenmemelidir |

## Mavera, su üstü aracı

| Konu | Gerekli olan |
|---|---|
| Yazılım | Akıntıda seyir, engelden kaçınma, tek iticiyle hareket benzetimde çalışıyor |
| Eksik sensör | Lidar ve derinlik ölçer sürücüsü; güverte temas ve kilit algılayıcısı |
| Kalibrasyon | Gövde direnci, itki eğrisi, durma yolu, pusula sapması |
| Zamanlama | 20 Hz denetim bu boyda bir tekne için makuldür; araçta ölçülmedi |
| Güvenlik sınırı | Rezerv 480 Wh; akıntıda durma yolu kuralı |
| İlk güvenli adım | Bağlı halde havuzda itki ölçümü, sonra kıyıdan kumandalı alçak hızlı seyir |
| En büyük açık | Güvertedeki 400 W şarj bağlantısı yalnız modeldir: konnektör, su yalıtımı ve kaçak akım koruması tasarlanmadı |

## Derun, su altı aracı

| Konu | Gerekli olan |
|---|---|
| Yazılım | DVL ve IMU ile dalış, akustik hat, uydu kaybı sonrası toparlanma benzetimde çalışıyor |
| Eksik sensör | DVL, sonar, akustik modem ve sızıntı algılayıcısının sürücüsü |
| Kalibrasyon | Yüzerlik ve balast, MS5837 sıfırı, DVL hizası, pusula |
| Zamanlama | Akustik hatta saniyeler süren gecikme beklenir; karar araçta kalmalıdır, öyle de tasarlandı |
| Güvenlik sınırı | Enerji azalınca yüzeye dönüş; çamurlu suda görüş sınırı |
| İlk güvenli adım | Havuzda ipli dalış, yüzerlik dengesi |
| En büyük açık | Haberleşme yokken kendiliğinden yüzeye çıkaran bağımsız ağırlık bırakma düzeneği yok |

## Arazi, kara aracı

| Konu | Gerekli olan |
|---|---|
| Yazılım | Eğim, çamur, köprü ve taşkın kararları benzetimde çalışıyor; algılayıcısı kör kalınca duruyor |
| Eksik sensör | Lidar sürücüsü, tekerlek hız ölçeri, eğim ve su algılayıcısı |
| Kalibrasyon | Zemin tutunması, tekerlek kayması, yüklü ve yüksüz durma yolu |
| Zamanlama | En çok 2 m/s'de 20 Hz yeterli görünüyor; araçta ölçülmedi |
| Güvenlik sınırı | Rezerv 72 Wh; lidar yoksa durma; geçilemeyen eğim |
| İlk güvenli adım | Tekerlekler havada masa deneyi, sonra kapalı alanda yürüme hızı |
| En büyük açık | Köprünün taşıyıp taşımadığını ölçen hiçbir şey yok; yıkık köprü ancak görülünce anlaşılıyor |

## Geçiş sırası

1. **Yazılımdan donanımlı döngüye (HIL).** HydRust'ı gerçek mikrodenetleyicide, çıkışları boşta çalıştır. Ölçüt: iletişim kesilince çıkışın nötre dönme süresi.
2. **Masa deneyi.** Pervanesiz, akımı sınırlı kaynakla. Ölçüt: yön, sıra ve acil durdurma.
3. **Model ölçümü.** İtki, direnç ve durma yolu. Benzetim bu değerlerle yeniden doğrulanır.
4. **Algı.** Gerçek kayıtlardan yanlış alarm ve kaçırma oranı. Ölçülmeden insan arama iddiası yapılamaz.
5. **Kontrollü ortam.** Havuz, kapalı alan, bağlı askı. Elle devralan bir kişi her zaman hazır.
6. **Tek araç, sonra iki araç.** Güverteye iniş en sondadır.

Bir adım, önceki adımın ölçümleri kayda geçmeden başlamamalıdır.
