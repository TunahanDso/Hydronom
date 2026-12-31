# Karar zinciri: hangi katman gerçekten çalışıyor?

Bu belge P12 filo görevindeki zinciri araç araç gösterir. "Sınıf var" yeterli sayılmadı. Kanıt iki yerden gelir: kaynak kod ve uçuş kaydındaki iz (`Trace`).

Durumlar: **etkin** (her adımda çalışır), **uyarlayıcı** (gerçek katmanın yerine geçen, filoya özel ince kod), **deneysel** (çalışır, yararı kanıtlanmadı), **yok**.

## Zincir

| Katman | Nerede | Demirağ | Mavera | Derun | Arazi |
|---|---|---|---|---|---|
| Sensör: konum, hız, yön | Runtime sensör hattı (`gps0`, `imu0`, DVL) | etkin | etkin | etkin (GNSS yalnız yüzeyde) | etkin |
| Sensör: çevre | FleetSim geometrik modelleri | kamera, güverte işareti | lidar, kamera, derinlik ölçer, alıcı-verici | sonar, kamera | lidar, kamera |
| Algı | `PersonTracker`, yankı izleyici (araç ajanı) | uyarlayıcı | uyarlayıcı | uyarlayıcı | uyarlayıcı |
| Durum kestirimi | `StateEstimatorRunner` / `CapabilityDrivenStateEstimator` | etkin | etkin | etkin (dalışta DVL+IMU) | etkin |
| Dünya modeli | `WayMap`, engel kaydı, `PersonTracker`, `PatrolCover` | etkin | etkin | etkin | etkin |
| Görev yönetimi | `FleetVehicleAgent` + Runtime görev yöneticisi | etkin | etkin | etkin | etkin |
| Ortak karar | `SupportDesk` (çağrı, teklif, atama, ret) | etkin | etkin | etkin | etkin |
| Seyir ve güdüm | Runtime planlayıcı ve niyet katmanı | etkin | etkin | etkin | etkin |
| Güvenlik | Ajan muhafızları (5 Hz) + `SafetyLimiter` | etkin | etkin | etkin | etkin |
| Kontrol | `PlatformControlModule` | etkin | etkin | etkin | etkin |
| Yürütme | HydRust, araç başına ayrı süreç | etkin | etkin | etkin | etkin |
| Fizik | `VehiclePlant` | etkin | etkin | etkin | etkin |
| Dijital ikiz | `ActiveDigitalTwin` | deneysel | deneysel | deneysel | deneysel |
| Çevrimiçi öğrenme | `DynamicsSystemIdentifier` | deneysel | deneysel | deneysel | deneysel |
| P13 fiziksel sensör modelleri | `Hydronom.Simulation` kitaplığı | yok | yok | yok | yok |
| Görüntü işleme | — | yok | yok | yok | yok |

Çevre sensörleri geometrik modeldir: menzil, açı, gürültü ve görünürlük hesaplanır, **piksel işlenmez**. "Kamera bir kişiyi gördü" cümlesi burada gerçek bilgisayarlı görü anlamına gelmez.

## Kayıttaki kanıt

İki tam görev (`bin7`, D grubu). İz kaydı saniyede bir alınır. Sütunlar, izin kaç tanesinde o halkanın dolu olduğunu gösterir.

| Koşu | Araç | İz | Ölçüm | Kestirim | Güdüm gerekçesi | HydRust tahsisi başarılı | Tahsis hatası | Fiziksel hareket |
|---|---|---|---|---|---|---|---|---|
| normal, tohum 1 | Demirağ | 3753 | 3753 | 3753 | 3753 | 3753 | 0 | 3752 |
| | Mavera | 3747 | 3747 | 3747 | 3747 | 3747 | 0 | 3746 |
| | Derun | 3749 | 3749 | 3749 | 3749 | 3749 | 0 | 3748 |
| | Arazi | 3744 | 3744 | 3744 | 3744 | 3733 | 0 | 3743 |
| taşkın, tohum 1 | Demirağ | 4071 | 4071 | 4071 | 4071 | 4071 | 0 | 4070 |
| | Mavera | 4060 | 4060 | 4060 | 4060 | 4060 | 0 | 4059 |
| | Derun | 4060 | 4060 | 4060 | 4060 | 4060 | 0 | 4059 |
| | Arazi | 4062 | 4062 | 4062 | 4062 | 4051 | 0 | 4061 |

- Hareket sütununda bir eksik doğaldır: ilk izin karşılaştıracağı bir önceki iz yoktur.
- Arazi'de 11 izde tahsis sonucu yazılmamış. Hata kaydı da yok. Bu satırlar "başarılı" sayılmadı.
- g5, g6 ve g7 koşularındaki 72 araç kaydının tamamında: karar katmanının simülasyon gerçeğini okuması 0, fiziksel çıkış 0, C# tarafında tahsis 0.

## Gerçek kararı atlayan kısayol var mı?

Kaynakta arandı: `Hydronom.Runtime`, `Hydronom.Core` ve `Hydronom.GroundStation` içinde araç kimliği, araç adı, kişi, çağrı, köprü ya da ada kimliği **geçmiyor**. Araç davranışı profilden türetilen yeteneklere bağlı (`aerial-survey`, `surface-verification`, `ground-verification`, `underwater-inspection`, `cargo`, `acoustic-relay`). Kurtarma davranışı FleetSim'de değil, araç sürecinin kendisindedir; işler de geneldir: ara, teslim et, keşfet, izle, röle ol, derinlik ölç, şarj et, dön.

FleetSim yalnız şunları yapar: dünyayı ve sensör yankılarını üretir, mesajları kanaldan geçirir, aracın kendi donanımına verdiği emirleri (kelepçe, şarj, ikmal kapağı) fizik izin verdiği ölçüde uygular.

### Bulunan sınırlar

Bunlar kısayol değil, fakat sonuçları gerçek hayattakinden iyi gösterebilecek kolaylıklardır.

| No | Kolaylık | Etkisi |
|---|---|---|
| L-1 | Başlangıç haritası gerçek zeminden türetilir; hatası düzgün değişen en çok ±0,25 m'dir | Kıyı ve sığlık bilgisi gerçek bir haritadan iyidir |
| L-2 | İstasyon nehrin ortalama akıntısını haritadan bilir (`MeanFlow`) | Sürüklenen kişinin yeri daha iyi kestirilir |
| L-3 | Su seviyesi, yağmur, rüzgâr ve toprak nemi istasyona gürültüsüz gelir, yalnız yuvarlanır | Bülten gerçek ölçüm ağından iyidir |
| L-4 | Başlangıçta yıkık olan köprü haritada yıkık işaretlidir | Görev tanımının parçasıdır; sonradan yıkılan köprüyü kimse bilmez |
| L-5 | Gövde fiziği araç sürecinin içinde çalışır | Karar katmanının oradan okumadığı sayaçla ve testle denetlenir |
| L-6 | Planlamada alan başına sabit güç kullanılır (hava 350 W, su üstü 160 W, kara 90 W, su altı 60 W) | Yalnız araç kendi tüketimini ölçene kadar geçerlidir |
| L-7 | Filo mesajları imzasızdır | Kötü niyetli mesaj denenmedi |

## Araçlar neden "genel yetenek" ile çalışıyor?

Aynı ajan kodu dört araçta da koşar. Fark, profilin verdiği yetenektir: kanat, tekerlek, yükseklik kontrolü, sensörler, bağlar, yük. Yeni bir araç için yeni bir kurtarma kodu yazmak gerekmez; profil yeterlidir. Bu, dört profil dışında **denenmedi**.
