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
