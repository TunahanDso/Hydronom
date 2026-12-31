# Blue Horizon: ön denetim ve boşluk listesi

Denetim `development/operation-blue-horizon` dalının başlangıcında (`3fcba404`) gerçek çağrı zincirleri izlenerek yapıldı. Bir sınıfın veya testin var olması üretim entegrasyonu sayılmadı.

Sınıflar: **1** tam üretim entegrasyonu · **2** kısmi · **3** yalnız sınıf/altyapı · **4** yalnız test · **5** yok · **6** doğrulanmamış.

## Üretim çağrı zincirleri

| Bileşen | Önce | Bulgu | Yapılan | Şimdi |
|---|---|---|---|---|
| `FleetCoordinationEngine` (Core) | 3 | Üretimden çağıran yok | Görev yaşam döngüsü `CooperativeOperation` içinde yazıldı; eski sınıf değişmedi | 3 |
| `FleetCoordinator`, `MissionAllocator` (GroundStation) | 3 | Yalnız smoke test; yetenek listesi virgülle birleşince Türkçe kültürde sayı bozuluyordu | Virgül hatası düzeltildi; tahsis `CooperativeOperation` üzerinden | 2 |
| `VehicleFleetAgent` (Runtime) | 4 | Yalnız smoke test | `FleetVehicleAgent` + `--fleet-node` kipi yazıldı | 1 (yeni ajan) |
| `AdvancedTaskManager`, `AdvancedDecision` | 1 | Tek araç üretim zinciri | Araç başına ayrı süreçte aynı zincir | 1 |
| `RuntimeTaskAuthority` | 1 | Tek araç | Hareketli engelden kaçış ve görev değişimi eklendi | 1 |
| `MissionObservabilityGate` | 1 | — | DVL ile su altında gözlemlenebilirlik | 1 |
| `SafetyLimiter`, `PlatformControlModule` | 1 | Kaçış hareketi durma kurallarınca frenleniyordu | Düzeltildi | 1 |
| Active Digital Twin | 2 | Akıntı bilgisi ikize gerçeklikten sızıyordu; ileri bakış birkaç saniye | Kestirilen sürüklenme; uzun ufukta karşılaşma öngörüsü | 1 |
| `PredictiveDecisionIntegrator` | 2 | Yalnız SIL rotası | Filo düğümünde OFF/SHADOW/PREDICTIVE | 1 (SIL) |
| `RuntimeTelemetryPipeline` | 1 | Gateway'e tek araç | Filo durumu ayrı, araç kimlikli kanal | 1 |
| `DynamicsSystemIdentifier` | 4 | Üretimden çağıran yok | Filo düğümünde Passive/Active; koşu sonunda aday model | 2 |
| `SensorFaultInjector` | 1 | `FaultInjectingSensorBackend` üzerinden | Filo dünyasında gecikme, önyargı, kesinti olayları | 1 |
| `DynamicMarineEnvironment` (akıntı, dalga) | 4 | Simulation ve testler | `SharedMarineWorld` kullanıyor | 1 (SIL) |
| `DynamicAtmosphereField` | 4 | Simulation ve testler | `SharedMarineWorld` kullanıyor | 1 (SIL) |
| `ScenarioEventEngine` | 4 | Zamana bağlı | Fazlara ve görevlere bağlı olaylar `SharedMarineWorld` içinde; eski motor değişmedi | 4 |
| `EkfStateEstimator` | 3 | Runtime kullanmıyor | Değişmedi | 3 |
| `ConfirmSensorClearedRegion` (dünya modeli) | 3 | Üretimden çağıran yok | Filo düğümü boş görülen yeri haritadan siliyor | 1 |
| Gateway durum deposu | 2 | Tek araç | `/api/v1/fleet`, araç kimlikli depo, WebSocket `fleet.state` | 1 |
| Web Ops | 2 | Tek araç ekranı | **Değişmedi: filo sayfası yok** | 2 |
| Studio | 2 | Tek araç | Çok araçlı operasyon ekranı, canlı koşu, kayıt, film | 1 |
| Rust/wgpu çizici | 2 | Tek araç sahnesi | Çok araçlı deniz sahnesi, bölünmüş ekran | 1 |
| HydRust | 1 | Aktüatör sağlığı HydRust'a gitmiyordu; boru okuma iş parçacığı havuzuna bağlıydı | İkisi de düzeltildi; araç başına bir `hydrust-host` | 1 |
| HydroLink | 1 | — | Aktüatör sağlığı alanı, geriye uyumlu | 1 |
| Intelligence Lab | 6 | Araştırma alanı, başka ajanın | Dokunulmadı; kayıtlar koşu alanlarıyla dışa veriliyor | 6 |

## Yol haritası kartları

| Kart | Önce | Şimdi | Kapanmayan kabul koşulu |
|---|---|---|---|
| HYD-F12-01 | 5 | 2 | Üç Runtime tek Gateway'den izleniyor. UGV ve Web Ops filo ekranı yok |
| HYD-F12-02 | 5 | 2 | Niyet paylaşımı ve karşılıklı kaçınma var. Lider–takipçi formasyonu yok |
| HYD-F12-03 | 5 | 2 | Bağlantı kaybı, eski revizyon reddi, yeniden katılma var. Koordinatör kaybı (split-brain) denenmedi |
| HYD-T01 | 5 | 2 | Yetenek, enerji ve bölgeyle tahsis var; Web Ops görünürlüğü yok |
| HYD-T02 | 5 | 2 | Kaynak, saat, belirsizlik taşınıyor; tekrar yayın güveni artırmıyor. Çerçeve kopması denenmedi |
| HYD-T03 | 5 | 2 | Eski sahip görevi geri alamıyor. Koordinatör kaybı denenmedi |
| HYD-T04 | 5 | 2 | Üç araç ailesi; kara ve yelkenli yok |
| HYD-T05 | 5 | 5 | Başlanmadı |
| HYD-ADT-01…03 | 2 | 2 | Kartların bütün kabul deneyleri tekrarlanmadı |
| HYD-ADT-04…08 | 5 | 5 | Bu işin kapsamında değil |
| HYD-Z02 | 2 | 2 | 100 kez yüzey oluşturma ve cihaz kaybı deneyi yapılmadı |

## Uçuşlarda bulunan ve düzeltilen kusurlar

Bunlar kod okumakla değil, tam görev uçurmakla ortaya çıktı.

1. Sürüklenen araç kendi sahte engeline dönüşüyordu: başka aracın yankısı "tekne" sanılıyordu.
2. Hareketli engelden kaçış, durma kurallarınca frenleniyordu ve araç yolun ortasında kalıyordu.
3. Bir bakıştaki çok sayıda dönüş bağımsız kanıt sayılıyordu; güven haksız yere artıyordu.
4. İnen hava aracının zemin sürtünmesi yoktu ve pistte kayıyordu.
5. Yavaş bilgisayarda HydRust borusu gecikiyor, sistem bunu bekçi köpeği arızası sanıyordu.
6. Operasyon kaçırılan veya yanlış adlandırılan bölgeyi başarı sayıyordu (bkz. [bağımsız değerlendirme](INDEPENDENT_EVALUATION.md)).
7. Batarya arızasında kaybolan enerji motor tüketimi sanılıyordu. PREDICTIVE dönüşü 12 yerine yaklaşık 59 Wh hesaplayıp görevi erken bırakıyordu. Oran artık yalnız yüklerin sayacından öğreniliyor.
8. Araç iskeleye 0,35 m/s ile sürünürken "vardım" diyordu ve ardından gelen bekleme emri onu yeniden hızlandırıyordu. Artık dört saniyede 0,8 m'den az yer değiştirmesi gerekiyor ve yerindeyken yeni emir almıyor. Kabul ölçütü değişmedi.
9. Motorlar durduktan sonra ekranda son itki değerleri kalıyordu.
10. Benzetilen pusula hatasızdı. Filo araçlarının pusulasında artık koşu boyunca sabit bir sapma (standart sapma 0,7°) ve gürültü (0,15°) var; araç sapmayı bilmiyor.
11. İstasyon, haritaya göre kıyıda duran bir işarete deniz aracı gönderiyordu; araç da su derinliğini bilmiyordu ve karaya değdi. İstasyon artık karadaki işareti eliyor. Araçlar aynı kusurlu derinlik haritasını taşıyor: su yoksa görevi reddediyor, sığ kıyıya denizden bakıyor ve oraya kaçınma yapmıyor.

7–10 ikinci 75 koşuluk kampanyada, 11 ondan sonraki deneme uçuşlarında bulundu. O kampanyanın kayıtları eski kodla olduğu gibi duruyor; son kampanya düzeltilmiş kodla yeniden uçuruldu.

## Açık kalanlar

- Zayıf işaretleri hava kamerası tek geçişte bazen hiç görmüyor. Operasyon bunu bilemez ve "tamamlandı" der; bağımsız değerlendirme `MissedDetections` ile reddeder.
- İstasyon her araca tek görev verir. Akustik bağ bozukken Derun yaklaşık 20 dakika emir bekler (nominalde 8) ve incelemeler yetişmez; son kampanyada bu koşulun 15 koşusundan hiçbiri tamamlanmadı.
- Batarya arızasından sonra Derun son incelemeyi enerjisi yetmediği için reddeder. Davranış doğrudur, ama görev tam sayılmaz (0/15).
- Uçuş sırasında öğrenilen hareket modelleri ayrılmış veride profilden iyi çıkmadı; hiçbiri kabul edilmedi.
- Kıyı yalnız derinlik haritasında durur; yol planlayıcı için ayrı bir engel değildir.
- Profillerdeki eklenmiş kütle değerlerini SIL fiziği kullanmıyor.
- Derun'un dalış hızı profildeki hedefin üzerinde; nedeni incelenmedi.
- İkizin yavaşlama önerisi yalnız en yakın karşılaşmaya bakıyor.
- Sensörler geometrik modeldir. Görüntü işleme veya eğitilmiş algılama değildir.
- Her şey yazılım ve SIL ortamındadır. Fiziksel donanım bağlanmadı ve denenmedi.
