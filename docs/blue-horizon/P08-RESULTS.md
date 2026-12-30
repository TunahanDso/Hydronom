# P08 sonuçları: dürüst "tamamlandı", yardımlaşma, konuşmalar ve Kırık Boğaz

Dal `development/crosscurrent-studio-p08`, taban `development/fleet-assistance-p08` (PR 45, `7bfc45c1`). Yalnız SIL. Motor çıkışı, port taraması ve gerçek araç yok.

## Denetimin bulduğu sorunlar

| Bulgu | Neden | Düzeltme |
|---|---|---|
| Yanlış "tamamlandı" bildirimi | Koordinatör eksik hedefi sonuca katmıyordu | Görev yalnız her hedefin sonucu bilindiğinde tamamdır; aksi halde kısmen (`4b4e2ff9`) |
| Demirağ −16,9 m/s ile yere değdi, çarpışma sayılmadı | Konum bileşeni kaybolunca kestirim sıfıra atlıyor, durum yetkilisi bütün kestirimi, yani yüksekliği de reddediyordu | Durum yetkilisi ölçülmeyen bileşende son bilinen değeri korur, kanıt `Unavailable` kalır (`8fc652d2`, `3b286ae3`). Düşüş artık çarpışmadır (`9388d22c`) |
| İniş zaman aşımları | Anlık tırmanış hızına bakılıyordu | Bir saniyelik ortalama (`8fc652d2`) |
| Runtime ölünce araç donuyordu | Benzetim hızı sıfırlıyordu | Araç, denetimsiz bir cisim olarak hareketini sürdürür (`9388d22c`) |
| `messages.jsonl` 75 koşuda boştu | Kayıt varsayılan olarak kapalıydı | Her ileti her aşamasıyla kaydedilir (`6bb2c465`, `664519e1`) |
| HydRust sayacı denemeleri sayıyordu | Tek sayaç | Başarılı ve başarısız ayrı (`664519e1`) |

## Yeni davranışlar

- **Tehlike uyarısı.** Haritada olmayan engeli gören araç ötekilere söyler; onlar da rotalarına katar.
- **Konum yardımı.** Konumu bozulan dalgıç akustikle Mavera'dan yardım ister. Mavera boşsa gider, değilse nedenini söyler.
- **Önceden yetki (varsayılan kapalı, `--authorize-next`).** Koordinatör dalgıca sıradaki incelemeyi süre, revizyon ve konum sınırıyla ayırır. Bağlantı yokken yetki yenilenmez, Mavera yalnız aktarır.
- **Haritadaki kayayla konum düzeltme.** Dalgıç sonarla gördüğü, haritada tek eşi olan kayadan konumunu düzeltir.
- **Eve dönüş hesabı.** Araç dönüş yolunu haritadaki kayaların çevresinden hesaplar. Görev emri herkesin ne zaman evde olması gerektiğini söyler; yetişemeyecek araç `NOT_HOME_IN_TIME` ile reddeder.
- Bunların hiçbiri araç adına bakmaz; hepsi yetenek, bağlantı ve ortamdan türer.

## Studio

- Senaryo seçimi, harita önizlemesi ve başlangıç konumları.
- Katlanabilir konuşma paneli (Ctrl+M): kim, kime, hangi kanaldan, ne dedi, ulaştı mı. Kişi ve kanal süzgeci var. Olay listesi süzülmez, alarm kaybolmaz.
- 1366×768'de görevler ve olaylar görünür kalır. Film çekimi konuşma panelini gösterebilir.

## Yeni harita: Kırık Boğaz

`operation_broken_strait_v1`: dört sektör, 1200 m × 1200 m, 63 engel, sonradan beliren bir hedefle 12 hedef, art arda akustik ve radyo kesintileri.

## Karşılaştırma: yardımlaşma açık ve kapalı

3 harita × 5 tohum × 2 kip = 30 tam görev, `664519e1`, ikiz Shadow, önceden yetki kapalı. Sonuç bağımsız değerlendiricinindir (sürüm 2). Parantez içi en düşük ve en yüksek değerdir.

| | Boğaz kapalı | Boğaz açık | Crosscurrent kapalı | Crosscurrent açık | Kuzey Resifleri kapalı | Kuzey Resifleri açık |
|---|---|---|---|---|---|---|
| Tamamlanan görev | 0/5 | 0/5 | 5/5 | 5/5 | 5/5 | 5/5 |
| Doğru hedef | 11/12 | 11/12 | 10/10 | 10/10 | 10/10 | 10/10 |
| Çarpışma, sert iniş, yanlış "tamamlandı" | 0 | 0 | 0 | 0 | 0 | 0 |
| Süre, s | 3131 (3028–3368) | 3238 (2994–3373) | 3108 (2903–3270) | 2976 (2839–3110) | 3016 (2524–3205) | 3114 (3063–3172) |
| Araçlar arası en az mesafe, m | 25,0 (6,4–39,1) | 18,5 (4,5–31,9) | 6,5 (4,9–8,0) | 6,6 (4,5–10,0) | 5,6 (4,5–7,8) | 6,4 (4,7–8,7) |
| Derun görev dışı süre, s | 653 | 470 | 468 | 323 | 424 | 458 |
| Derun rezerv üstü enerji, Wh | 10,7 (**−1,7**–15,2) | 6,3 (**−1,3**–13,5) | 11,1 | 12,0 | 13,0 | 10,4 |
| Konum yardımı istendi / gidildi | – | 4,0 / 0,2 | – | 3,8 / 1,2 | – | 5,0 / 0,8 |
| Akustik soru / süresinde yanıt | – | 35,6 / 15,8 | – | 25,8 / 18,4 | – | 27,6 / 19,2 |
| Dikkate alınan tehlike uyarısı | – | 12,0 | – | 9,2 | – | 8,6 |
| Akustik gecikme p50 / p95 / p99, ms | 999 / 1572 / 2084 | 1003 / 1542 / 2044 | 979 / 1322 / 1839 | 973 / 1363 / 1850 | 973 / 1320 / 1850 | 980 / 1365 / 1872 |
| Kesinti (hepsi tetiklendi) | 4 | 4 | 4 | 4 | 4 | 4 |

**Yardımlaşma hiçbir görevin sonucunu değiştirmedi.** Doğru hedef sayısı on beş çiftin on beşinde aynı. Eşleştirilmiş farkların ortancası: süre −18 s (8 kısa, 7 uzun), Derun'un görev dışı süresi −35 s (11 kısa, 4 uzun),
Derun'un harcadığı enerji +0,1 Wh, Mavera'nınki +0,8 Wh. Haberleşme enerjisi Mavera'da on beş çiftin on beşinde arttı. Beş tohum küçük farklar için azdır; bir fayda kanıtlanmış sayılmaz.
Aynı tohum aynı kayıp paketleri vermez: araçlar başka zamanda konuşunca radyo başka sayı çeker.

### Bu koşuların gösterdiği hata

Boğaz'da eksik kalan hedef on görevin onunda da N1'dir: sonradan belirir ve haritanın öbür ucundadır (`assist_on`, tohum 1: Derun'un son durağından 357 m). Üç görevde Derun bu işe yetişemeyecekken çıktı ve rezervinin altında döndü.
Dönüş hesabı sırtların içinden geçen düz çizgiyi kullanıyordu. `e8d16558` bunu düzeltir. Eşik değiştirilmedi, harita kolaylaştırılmadı.

### Boğaz, düzeltilmiş kodla yeniden

Aynı 5 tohum × 2 kip, `434d360f`:

| | Önce, kapalı | Önce, açık | Sonra, kapalı | Sonra, açık |
|---|---|---|---|---|
| Tamamlanan görev | 0/5 | 0/5 | 0/5 | **1/5** (tohum 2, 12/12) |
| Doğru hedef, öteki görevler | 11/12 | 11/12 | 11/12 | 11/12 |
| Derun rezerv üstü en düşük enerji, Wh | −1,7 | −1,3 | +12,7 | +13,0 |
| Rezervi aşan görev | 1 | 2 | 0 | 0 |
| Süre ortalaması, s | 3131 | 3238 | 3038 | 2922 |
| Çarpışma, yanlış "tamamlandı" | 0 | 0 | 0 | 0 |
| Yakın geçiş, toplam | 1 | 2 | 1 | 3 |

Bu on görevde yardımlaşan filo beş çiftin beşinde daha kısa sürede döndü (ortanca −86 s) ve Mavera daha az enerji harcadı. Beş çift az olduğundan ve ilk otuz görevde böyle bir fark görülmediğinden
bu bir eğilimdir, kanıt değildir. Yakın geçiş sayısı azalmadı.

### Ayrı deney: önceden yetki

Boğaz, yardımlaşma açık, tohum 1–5, `434d360f`. Tek fark `--authorize-next`:

| | Yetki kapalı | Yetki açık |
|---|---|---|
| Tamamlanan görev | 1/5 | 1/5 (aynı tohum) |
| Derun görev dışı süre, s | 578 (430–746) | 330 (265–381) |
| Süre, s | 2922 (2787–3099) | 2659 (2495–2795) |
| Derun rezerv üstü enerji, Wh | 15,5 | 19,5 |
| Yakın geçiş, toplam | 3 | **7** (hepsi tohum 4) |
| Ayrılan / dalgıcın bağlantısız başladığı iş | – | 41 / 37 |

Dalgıç daha az bekledi ve bir işi iki kez yapan olmadı, ama tamamlanan görev sayısı değişmedi. Eksik hedef yine N1'dir: Derun onu en sona bırakır ve o anda haritanın öbür ucundadır.
Tohum 4'teki yakın geçişler incelenmedi. Seçenek kapalı kalır.

## Testler

| Paket | Sonuç |
|---|---|
| Core 192 · Runtime 101 · Simulation 74 · FleetSim 126 + canlı 3 · Studio 180 · Architecture 32 · Data 7 · Security 5 | geçti |
| Autonomy.AcceptanceTests | 108 geçti, 3 atlandı (iki uzun ölçüm ve ikiz deneyi, yalnız çıktı yolu verilince çalışır) |
| Rust: HydRust ve `visualization` | geçti |
| Duman programları | 34 programdan 33'ü geçti; `SerialRfSmokeTest` gerçek seri port ister, port verilmediği için sınama yapılmadı |
| `Studio.ContractSmokeTest` | Gateway ister, **çalıştırılmadı** |

`Hydronom.Core.FusionSmokeTest` bu dalda bir ara kalmıştı: ölçülmeyen konumun kestirimde değer gibi durmaması gerekiyordu. Test değiştirilmedi, kod düzeltildi (`3b286ae3`).

## Yeniden üretme

```sh
dotnet build -c Release
powershell -File scripts/blue-horizon/Run-BlueHorizonCampaign.ps1 -Output runs/on  -Scenario operation_broken_strait_v1 -Groups own -Twins Shadow
powershell -File scripts/blue-horizon/Run-BlueHorizonCampaign.ps1 -Output runs/off -Scenario operation_broken_strait_v1 -Groups own -Twins Shadow -NoAssistance
dotnet src/Hydronom.FleetSim/bin/Release/net8.0/Hydronom.FleetSim.dll compare runs --out comparison
```

## Açık kalanlar

- Boğaz haritası tamamlanabilir, ama düzeltilmiş kodla on görevin yalnız birinde tamamlandı. Ötekilerde sonradan beliren hedefe süre yetmiyor; bugünkü "en yakını önce" sırası yerine bütün turu hesaba katan bir sıralama gerekir.
- `StateAuthorityManager` 50 m'den uzun sıçramayı uzun bir konum kaybından sonra da reddeder. Çok uzun kayıptan sonra dönüş bu yüzden gecikebilir.
- Filo iletileri imzasızdır; gerçek bağlantı için HydroLink'te ayrı iş gerekir. Komut yolu: [P08-ATLAS-COMPARISON.md](P08-ATLAS-COMPARISON.md).
- Donanım: gerçek GNSS/IMU kaydı olmadığından zaman hizalaması sınanmadı. Ölçülmemiş kayma sıfır sayılmadı.
- `campaign-3` yayımlanan sayıları yanlıştır; doğrusu [BLUE_HORIZON_PROGRESS.md](BLUE_HORIZON_PROGRESS.md) başındadır.

## 75 görevin tekrarı

`operation_blue_horizon_v1`, 5 koşul grubu × 5 tohum × 3 ikiz kipi. Eski kod `82554f89` (kampanya 3), yeni kod `434d360f` (kampanya 4). İki kampanyayı da aynı bağımsız hakem (sürüm 2) aynı ölçütlerle değerlendirdi.
Haritanın içeriği aynıdır; manifestlerdeki SHA-256 yalnız satır sonları (LF / CRLF) yüzünden farklıdır.

| | Kampanya 3 | Kampanya 4 |
|---|---|---|
| Tamamlanan | 30/75 | **46/75** |
| Kısmi | 28 | 25 |
| Çarpışma | 15 | **4** |
| Süre aşımı | 2 | 0 |
| Yanlış "tamamlandı" | 18 | **4** |
| Doğru hedef | 684/750 | 711/750 |
| Enerji rezervi altında dönen araç | 6 (Derun) | 6 (Derun 4, Mavera 2) |

| Grup, tamamlanan / 15 | Kampanya 3 | Kampanya 4 |
|---|---|---|
| Nominal | 15 | 15 |
| Zor çevre | 15 | **13** |
| Zayıf haberleşme | 0 | 6 |
| Sensör arızası | 0 | 12 |
| Enerji ve itici arızası | 0 | **0** |

İkiz kapalı 16/25, gölge 15/25, öngörülü 15/25: ikizin görev sonucuna katkısı bu görevlerde de **gösterilmedi**.

### Kalan hatalar

1. **Üç çarpışma, tek olay** (`energy-actuator-s4`, üç kipte aynı). Mavera'nın iskele iticisi 60 s arızalanır. 38 s sonra devriye botu yaklaşır. Karar doğrudur: araç güneybatıya kaçmak ister.
   Ama kalan itici çoğu zaman yalnız yaklaşık ±2 N verir, pruva hedefe dönmez ve tekne rüzgârla ters yöne, botun rotasına sürüklenir. "Yerinde dön" isteği tek iticiyle karşılanamaz ve itki dağıtımı isteği neredeyse sıfıra indirir.
   Kaçış hızını ölçülen hıza bağlayan bir düzeltme denendi. Basit geometrilerde aynı tarafa kaçtı, yani nedeni gidermiyordu; **geri çekildi**. Tek iticiyle dümenleme kipi gerekir (Hydronom güdümü ve HydRust itki dağıtımı birlikte).
2. **Bir çarpışma, iniş** (`comms-degraded-s1`, ikiz kapalı). Demirağ pedin merkezinden 5,1 m uzakta, yana 1,1 m/s kayarken yere değer ve su kenarında durur. İniş `TIMEOUT_SettleLanding` ile reddedilir, ikinci iniş başarılıdır.
   Hakem teması karelerden bulur. Canlı dünya motoru onu **kaydetmez**, çünkü yalnız ilk temas anındaki yere bakar.
3. **İki yanlış "tamamlandı"** (`hard-environment-s5`, kapalı ve gölge). Sonradan beliren N1, puslu havadaki ikinci taramada görülmez. Operasyon, görüşü kötü bir taramayı da tam tarama sayar.
   Bu iki görev eski kodla tamamlanmıştı; bir gerilemedir.
4. **İki yanlış "tamamlandı"** (`sensor-faults-s5`, kapalı ve gölge). Derun, A2'deki çapayı görmez ve "altta bir şey yok" der (log olasılık −4,5).
5. **Enerji ve itici arızası** grubunda hiçbir görev tamamlanmaz; her birinde en az bir hedef açık kalır. Operasyon bunu doğru bildirir.
