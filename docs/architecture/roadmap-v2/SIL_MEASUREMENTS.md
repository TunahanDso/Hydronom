# SIL ölçüm kaydı · 28 Aralık 2026

Bu kayıt yazılım kabulünü kapatmaz. Linux x64, .NET 8 Release, Mesa llvmpipe GL yazılım adaptörü. Fiziksel araç, MCU veya ayrı ekran kartı denenmedi.

## Tekrar çalıştırma

Depo kökünde .NET 8, Rust ve FFmpeg/libx264 kullanın. Her koşu için yeni bir klasör seçin. Aşağıda 180 saniyelik komut var. Süre verilmezse sekiz saat seçilir. Sekiz saatlik deney burada yapılmadı.

~~~bash
dotnet build Hydronom.sln -c Release -warnaserror
cargo build --locked --release --manifest-path visualization/Cargo.toml
cargo build --locked --release --manifest-path visualization/Cargo.toml -p hydronom-viz-ffi --example measure
export EGL_PLATFORM=surfaceless
export HYDRONOM_SOAK_OUTPUT=$(mktemp -d)
export HYDRONOM_SOAK_SECONDS=180
dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release --no-build --filter RuntimeShadow_PacedMeasurement &
pid=$!
visualization/target/release/examples/measure "$HYDRONOM_SOAK_OUTPUT" 220
render_exit=$?
wait "$pid"
runtime_exit=$?
cat "$HYDRONOM_SOAK_OUTPUT/summary.json"
test "$render_exit" = 0 && test "$runtime_exit" = 0
~~~

100 bin tick için ayrı dizinde aynı dotnet test komutuna HYDRONOM_SOAK_THROUGHPUT=1 verin. Bu durumda gerçek zamanlı bekleme yoktur. metrics.csv işlem süresini, zamanlama sapmasını, yönetilen belleği, RSS ve GC sayaçlarını içerir. Özet, başarısız eşik denetiminde de yazılır. Çıkış kodunu ayrıca kontrol edin. İlk beş saniyenin 101 durum örneği scene.ndjson içine yazılır. Yalnız poz ve yön kaydedilir. Pervane hızı ölçülmez.

## Deneyler

Mavera, Shadow, 50 ms adım. İşlem süresi StepOnceAsync çağrısı çevresinde Stopwatch ile ölçüldü. RSS örnekleri saniyede bir, yönetilen bellek farkı başlangıç ve bitiş tam GC sonrasında alınır. Ayrılan baytlar ölçüm aracını da içerir. 400 tick kısa regresyon olarak kalır.

| Koşu | Tick | Süre s | p50 ms | p95 ms | p99 ms | En kötü ms | >50 ms | GC sonrası fark MiB | En yüksek RSS MiB | Kayıp |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Serbest | 100000 | 159.79 | 0.80 | 4.63 | 8.65 | 253.60 | 54 | 2.22 | 141.29 | 0 |
| Render + derleme + serbest koşu | 3601 | 180.02 | 1.50 | 13.89 | 52.30 | 304.82 | 41 | 0.78 | 116.72 | 0 |
| Render, derleme yok | 3601 | 180.05 | 1.53 | 10.17 | 28.71 | 276.71 | 19 | 0.80 | 116.86 | 0 |

İkinci satırdaki p99 bütçesi aşıldı. Son satırdaki düşük sonuç bu başarısızlığı kaldırmaz. İş başlangıcının planlanan saate gecikmesi p99 sırasıyla 56,91 ve 13,99 ms. Üç koşuda da worker hatası sıfır. Serbest koşuda toplam 113,48 GB tahsis ve yaklaşık 15 bin nesil 2 GC görüldü. Sızıntı olmadığı sonucuna varılamaz.

İlk iki eşzamanlı render ölçümü Linux üzerinde C ABI çağıran geçici yük aracıyla alındı. 800×450 çözünürlükte kaydı döngüye alarak sırasıyla 3397 ve 3432 kare çizdi. Kare başına p50/p95/p99 değerleri 4,62/18,58/50,24 ve 3,96/10,75/32,98 ms. Son deneyin son bölümünde ayrıca depodaki Rust ölçüm örneği debug modunda 1051 kare işledi. Ayrı bağlam oluşturma dahil p50/p95/p99 7,24/19,26/65,44 ms. Ölçüm koşulları farklı olduğu için doğrudan kıyaslanamaz.

Ön denemelerde hatalı profil seçimi ve testin Runtime saatini iki kez ilerletmesi ortaya çıktı. İlk 300 saniyede yanlış UUV ile p99 75,04 ms, profil düzeltmesinden sonra çift saat ilerlemesiyle 38,66 ms görüldü. Bu iki sonuç kabul tablosuna dahil edilmedi. Son ölçümler tek saat ilerlemesiyle yapıldı.

## Karar etkisi ve veri sınırları

Mavera, Derun, ARAZİ, Demirağ ve Yelkin için aynı HeadingHold görevi ve 40 adım. Sabit enerji varsayımı 10,03 Wh iken kapalı ve Shadow karşılaştırılır. 200 Wh ve 10,03 Wh ile ayrı Predictive koşuları yapılır. Eşikler nominaldir. Karar kaydında enerji yetersizliği, kontrol modülünün tükettiği hedef ve sonrasında poz veya yön farkı aranır. Sabit enerji deney girdisidir. Batarya sensörü veya eğitilmiş AI çıktısı değildir.

SIL modeli Demirağ için ölçülmemiş ±0,015 m rotor tepkisi katsayısı kullanır. Yelkin modelinde motor kanalı oluşturulmaz. Deneyde kuzey yönlü rüzgâr bileşeni −3 m/s ve sabit 40° trim kullanılır. Gerçek araç kalibrasyonu, tüm ailelerin tam dinamiği, ağ üzerinden HydRust ve Gateway ile ortak deney, canlı AI ve kapsamlı arıza enjeksiyonu açık kalır.

## Görüntü kanıtı

Mavera pozlarından üretilen 5 saniyelik video 30 fps ve 960×540. Worker kodlama sonrasında ayrı FFmpeg sürecinde tüm kareleri çözer ve boyutu kontrol eder. Ek PyAV doğrulaması 150 farklı RGB kare buldu. FFmpeg bulunmadığı denemede işçi kod 1 ile kapandı. Geçici Avalonia Headless denemesi 41. karede 2,000 saniyelik Mavera görünümünü açtı. Bu sonuçlar gerçek kart performansı, çevresel gerçekçilik veya tam CAD model kabulü sağlamaz.

### Bağımsız H.264 çözümü ve Studio süreci

Yukarıdaki Release derlemelerinden sonra Linux üzerinde `bash scripts/check-sil-video.sh` çalıştırın. GStreamer araçları, good ve bad eklentileri ile openh264dec gerekir. StudioRoute_DrivesIsolatedRuntime testi Studio istemcisinden ayrı Mavera Runtime sürecine rota gönderir. İlk 101 örnek işçiye verilir. GStreamer qtdemux → h264parse → openh264dec ile ölçülen 150 adet I420 kare toplam 116.640.000 bayttır. Betik ilk ve son kareyi karşılaştırır. Ayrı yerel kontrolde 150 farklı kare bulundu. FFmpeg erişimi kaldırıldığında MP4 üretilmedi ve PPM korundu.

Geçici Avalonia Headless oturumunda yerel rota başlatıldı. Duraklatılmış 26. kareden Step ile 27. kareye geçildi. Kaydedilen geçmiş tekrar açıldı ve 4. kare gösterildi. Betik pencere etkileşimlerini kapsamaz.

### Süreli koşu ve eşikler

Release derlemelerinden sonra `bash scripts/measure-sil.sh yeni-dizin 10800` üç saat çalışır. Süreyi kaldırırsanız sekiz saat ölçülür. SIL render acceptance iş akışında manuel tetikleme veya push başlığında `[sil-soak]` üç saatlik deneyi seçer. Ham örnekler ve özetler 14 gün saklanır. Başarısız koşuda oluşan dosyalar da yüklenir. Tekrarlanan 101 görüntü, eşzamanlı grafik yüküdür. Tüm yolculuğun video kaydı değildir.

Önceki ölçümlere ek olarak zamanlanmış koşularda adımın planlanan başlangıcına göre gecikmesinin p99 değeri de bir tick süresinin (50 ms) altında olmalıdır. İşlem süresi ve başlangıç gecikmesi ayrı ölçülür. Hızlandırılmış koşu başlangıç gecikmesi hakkında kanıt vermez. Üç saatlik bir ölçüm de tek başına farklı araçlar, görevler ve bellek platosu için kabul sağlamaz.

Betik kontrolünde iki ölçüm kısmen örtüştü. Birinci koşu sırasında derleme de vardı. Önceki derlemeyle 60 saniyede 1.201 tick için işlem p99 54,85 ms ve başlangıç gecikmesi p99 42,03 ms ölçüldü. Yeni eşikle 61 saniyede 1.221 tick için bu değerler sırasıyla 56,24 ve 79,95 ms oldu. İki süreç de sıfır kuyruk kaybıyla çalıştı. İki betik de hata kodu 1 döndürdü ve render ile Runtime ölçümlerini korudu. Bu gözlemler yük altında ihlali gösterir. Gecikmenin hangi bileşenden kaynaklandığını izole etmez.

### GitHub Actions 3 saatlik dayanıklılık koşusu (`52263954071`, 28 Aralık 2026)

- **Koşu ve artifact:** Run `52263954071` (`conclusion=success`, `completedAt=2026-12-28T12:16:35Z`), artifact `sil-endurance-fac73fec070c98ff0f34cb47efb3d7fbca40d584` (`6.451.933` bayt; `summary.json`, `metrics.csv`, `render.csv`, `render.txt`, `scene.ndjson`).
- **Donanım / adaptör ayrımı:** Ubuntu CI üzerinde yazılım CPU Vulkan adaptörü `llvmpipe (LLVM 20.1.2, 256 bits)` (`Mesa 25.2.8-0ubuntu0.24.04.5`, `device_type=Cpu`). Bu ölçüm fiziksel GPU performansı veya V2.2 kapsamındaki 8 saatlik dayanıklılık kabulü yerine geçmez.
- **Runtime (Mavera USV, 20 Hz, 50 ms adım):**
  - Gerçek çalışma süresi: `10.800,114 s` (`3 saat 00 dk 00,11 s`), toplam tick: `216.001`.
  - İşlem gecikmesi: ortalama `0,9099 ms`, p50 `0,7656 ms`, p95 `1,4977 ms`, p99 `2,5411 ms`, maks `187,059 ms` (yalnız tick 0 JIT soğuk başlangıç; `tick >= 10` kararlı durum maks `6,891 ms`), >50 ms overrun: `1` (yalnız tick 0).
  - Zamanlama sapması: ortalama `0,4304 ms`, `lateP99 = 1,8532 ms`, `QueueDropCount = 0`, `WorkerFaultCount = 0`.
  - Yönetilen bellek (heap): başlangıç `6,04 MiB`, 1. saat `10,52 MiB`, 2. saat `8,36 MiB`, bitiş `8,35 MiB`, min `6,04 MiB`, maks `28,22 MiB`, eğim `+0,773 MiB/saat` (`summary.json` tam-GC sonrası fark: `3.961.968` bayt ≈ `3,78 MiB`).
  - RSS: başlangıç `106,40 MiB`, 1. saat `126,66 MiB`, 2. saat `128,16 MiB`, bitiş `129,08 MiB`, maks `129,20 MiB`, toplam eğim `+7,561 MiB/saat`, 1.–3. saat kararlı eğim `+1,211 MiB/saat`.
  - GC davranışı: `allocatedBytes = 245.336.431.752` (~228,5 GiB ≈ `1,13 MiB/tick`), `gen0 = +56.892`, `gen1 = +53.987`, `gen2 = +53.986` (yüksek Gen2 sıklığı 8 saatlik koşu öncesi tahsis optimizasyonu gerektirir).
  - CPU kullanımı: `metrics.csv` işlem CPU yüzdesini doğrudan kaydetmez (ölçülmedi).
- **Renderer (`wgpu`, `llvmpipe` yazılım adaptörü):**
  - Kare sayısı: `215.486` (`10.794,996 s` üzerinde ortalama `19,962 FPS`; ilk kare shader derlemesi `2.845,844 ms` ~57 tick başlangıç farkı oluşturur).
  - Render süresi: ortalama `2,7597 ms`, p50 `2,7180 ms`, p95 `3,0837 ms`, p99 `3,6609 ms`, maks `2.845,844 ms` (yalnız kare 0; `frame >= 1` kararlı maks `7,5007 ms`), >50 ms kare: `1` (yalnız kare 0).
  - Renderer hata sayısı: `0`, temiz kapanış (`exit 0`).

### HYD-AC-20 gerçek çok süreçli 45 hücreli öğrenme pilotu (1 seed, gizli fizik modeli)

Simülatörün gizli gerçek parametreleri (`MassScale=1.40`, `InertiaScale=1.45`, `LinearDragScale=1.60`, `AngularDragScale=1.50`) Hydronom'un bildiği nominal araç profilinden ayrıştırılarak 5 araç ailesi × 3 öğrenme kolu (`Fixed`, `Passive`, `Active`) × 3 ADT modu (`Disabled`, `Shadow`, `PredictiveAdvisory`) = 45 ayrı `Hydronom.Runtime` + `hydrust-host` süreç çifti üzerinde koşturuldu (`DecisionTruthReadCount=0`, `CSharpAllocatorCallCount=0`, `PhysicalOutputCount=0`). Öğrenilen modeller eğitimde hiç kullanılmamış bağımsız görevlerde açık döngü ile sınandı:

| Aile | Seçilen Active Deney | Fixed Held-Out Pos / Yaw / Unc | Passive Held-Out Pos / Yaw / Unc | Active Held-Out Pos / Yaw / Unc | Active Öğrenme Maliyeti | Geçen Hücre |
|---|---|---:|---:|---:|---:|---:|
| Mavera USV | `exp_surge_drag_step` | `0,1652 m` / `4,32°` / `1,000` | `0,0343 m` / `0,00°` / `0,250` | `0,0237 m` / `0,00°` / `0,162` | `0,05131 Wh` | `9/9` |
| Derun UUV | `exp_uuv_depth_heave_step` | `0,2689 m` / `1,14°` / `1,000` | `0,0792 m` / `0,00°` / `0,286` | `0,0792 m` / `0,00°` / `0,286` | `0,02393 Wh` | `9/9` |
| ARAZİ UGV | `exp_ugv_skid_slip_check` | `0,1368 m` / `8,77°` / `1,000` | `0,0439 m` / `0,00°` / `0,358` | `0,0375 m` / `0,00°` / `0,287` | `0,06280 Wh` | `9/9` |
| Demirağ VTOL | `exp_yaw_heading_step` | `0,4504 m` / `0,00°` / `1,000` | `0,0606 m` / `0,00°` / `0,630` | `0,0606 m` / `0,00°` / `0,630` | `0,00092 Wh` | `9/9` |
| Yelkin Yelkenli | `exp_yaw_heading_step` | `0,1377 m` / `0,06°` / `1,000` | `0,1377 m` / `0,06°` / `1,000` | `0,1377 m` / `0,06°` / `1,000` | `0,00000 Wh` | `9/9` |

Mavera tek-seed ayrıntısı (gerçek gizli değerler `mass=23,10 kg`, `Izz=3,26 kg·m²`, `dragX=9,92`): Fixed (`16,50 / 2,25 / 6,20`, velRMSE `0,1542 m/s`) → Passive (`23,25 / 3,26 / 9,79`, velRMSE `0,0375 m/s`) → Active (`23,05 / 3,26 / 10,14`, velRMSE `0,0105 m/s`). Motorsuz Yelkin'de itici bulunmadığı için motor dinamiği bilinmeyen (`unc=1,000`) olarak korunur. 10-seed 450 koşuluk tam kampanya ve 8 saatlik Mavera koşusu bu pilot doğrulamasından sonra planlanacaktır.
