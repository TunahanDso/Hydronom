# 10 — Çapraz denetimler

> **ARA / TASLAK:** HYDRA son raporu henüz yok.

> **Durum: ARA.** Bağımsız denetimlerin tümü teslim edilmedi (HYDRA taslak aşamasında). Bekleyen çapraz denetimler: HYDRA+NEPTUNE, ARGUS+HYDRA, ATLAS+HYDRA, PROMETHEUS+tümü. Bu dosya o çapraz denetimler geldikçe güncellenecektir.

> **Herkese açık depo:** TunahanDso/Hydronom herkese açıktır. Güvenlik bulguları ATLAS-004, ATLAS-007, ATLAS-008, ATLAS-009, ATLAS-016, ATLAS-020 bu paketten çıkarılmıştır; kimlik ve önem korunur, ayrıntı koordinatörden özel olarak alınabilir.


## Durum

| Çapraz denetim | Durum |
|---|---|
| ARGUS + ATHENA | Tamamlandı |
| NEPTUNE + ATHENA | Tamamlandı |
| ORION + ATLAS | Tamamlandı |
| ORION + ATHENA | Tamamlandı |
| HYDRA+NEPTUNE | Bekliyor |
| ARGUS+HYDRA | Bekliyor |
| ATLAS+HYDRA | Bekliyor |
| PROMETHEUS+all | Bekliyor |

## Konsolidasyon notları

- NEPTUNE-006 ile ATHENA-009 birleştirilmeli (NEPTUNE+ATHENA). Master listede ATHENA-009, NEPTUNE-006'nın tekrarı olarak işaretlendi.
- NEPTUNE+ATHENA, iki raporun da kaçırdığı açısal hız birim hatasını ayrı P1 olarak önerdi. Master listede NA-001 kimliğiyle yer alır.
- ARGUS-001 / HYDRA-001, ARGUS-002 / ORION-014 / HYDRA-005, ATLAS-002 / ORION-001 aynı kusurları anlatır; `DuplicateOf` ile bağlandı.
- ORION+ATLAS: ORION'un "1 host testi" ifadesi yanlıştır; `hydrust-host` birim testi yoktur. Gateway port varsayılanında ATLAS-022 P3 kalibrasyonu önerildi (ORION-021 tekrarı). Filo sorusu için Gateway hazırlığı ATLAS'ın R3 değerlendirmesine yakındır.
- ORION+ATHENA: ATHENA-025, XO bulgularıyla aşılmıştır.
- Blue Horizon dalı inceleme sırasında `cf6aa1f7`'ye ilerledi; her çapraz denetim kendi SHA'sını yazar.


---

## ARGUS + ATHENA çapraz denetim — öğrenme gözlemleri

**Soru (BRIEF BÖLÜM 16):** Öğrenme modellerinin kullandığı gözlemler geçerli, yeterli ve zaman açısından tutarlı mı?

**Kapsam:** Salt okunur. Kaynak kod `main` @ `44c663533402305c7f611c56434aad2d34491bf5` üzerinde yeniden okundu. Geliştirici belgeleri ve önceki rapor cümleleri tek başına kanıt sayılmadı. Çelişkiler kaynak kod ve kampanya kayıtlarıyla çözüldü.

**Doğrudan hüküm:** Gözlemler bu üç ölçütte birlikte yeterli değildir.

- **Geçerlilik: kısmi.** Kampanya sistem kimliklendirmesi ve Predictive ikiz, kampanya yapılandırması `EstimatedOnly` iken kabul edilmiş kestirimi okur. Canlı ikiz oturumu, kabul edilmiş kestirim yokken fizik durumu değerlerini `SimulationEstimated` etiketiyle alır. Derun kayıtlarında yatay kestirim bütün örneklerde `0,0`dır. Yelkin rüzgârı anemometre örneği değildir.
- **Yeterlilik: yetersiz.** Intelligence Lab sözleşmesi gövde `surge_mps`, `yaw_rad_s`, `achievedFx` ve kimlik alanları ister. Yayımlanmış SIL telemetrisi ve ham tick arşivi bu sözleşmeyi karşılamaz. Derun profilinde GPS yoktur; yatay hız gözlenemez.
- **Zaman tutarlılığı: kısmi.** SIL saati deterministiktir ve ham tick aralığı 0,05 s’dir. Dışa aktarılan telemetri örnekleri 0,5 s aralıklıdır. Canlı ikiz zaman damgası sensör yakalama zamanı değildir. Eksik hız, held-out hız hatasında `0` yazılır.

---

### 1. İncelenen SHA’lar

| Kaynak | SHA | Not |
|---|---|---|
| `main` | `44c663533402305c7f611c56434aad2d34491bf5` | GitHub ve yerel checkout aynı. `main` ilerlememiş. |
| ARGUS raporunun PR #37 SHA’sı | `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` | ARGUS bu SHA’yı incelemiş. |
| PR #37 güncel uç | `97fb922dcc78747843091080139427230ba0ac6e` | Bu çapraz denetim sırasında dal ilerlemiş. Gözlem yolu hükmü `main` koduna dayanır; yeni uç yeniden taranmadı. |
| ARGUS Blue Horizon | `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` ve `d1f5899fb7fe09bdae695431194de557df9b1adf` | ARGUS yeni uçta ARGUS yollarında fark olmadığını yazmış. Güncel dal ucu `d1f5899f`. |
| v2 135 üreticisi | `bc49c9b650a93cb827d64d924f0e8324c1e7307c` | Kayıtlar bu SHA ile üretilmiş; `main` HEAD değil. |
| PR #30 | `9f10f5d7c37bab5c0055ddc9716bd2df0de039fe` | Lab kimliklendirme kodu `main` içeriğiyle aynı sözleşme. |

Bu çapraz denetimde yeni test koşulmadı. Sayılar mevcut `telemetry_runs_v1.json` ve `raw_ticks_all_runs.jsonl.gz` üzerinden sayıldı.

---

### 2. Gözlem yolu

Ortak ön zincir, kampanya SIL koşusunda:

```
Fizik durumu (_state)
  → sim IMU/GPS/depth
  → CapabilityDrivenStateEstimator
  → VehicleStateStore
  → SilSession estX/estVx/... (kestirim yoksa null)
```

Kampanya üreticisi `DecisionStateMode=EstimatedOnly` yazar. Varsayılan host bu anahtarı yazmaz; o durumda karar okuması fizik gerçeğine izin verir. Öğrenme tüketicileri aynı ön zinciri kullanmaz.

---

### 3. Tüketici tablosu

| Tüketici | Gerçek girdi | Geçerlilik | Yeterlilik | Zaman | Kanıt |
|---|---|---|---|---|---|
| Kampanya sistem kimliklendirmesi | SIL stdout: `estX/Y/Z`, `estVx/Vy/Vz`, `estYawDeg`, `estYawRateDeg`, `achievedFx/Fy/Fz/Tz`, `simTimeSec`. Eksik kestirim `NaN` olur. | Kampanya `EstimatedOnly` açar. Tanımlayıcı `NaN` konumu atlar. Yorum “sıfır fizik gerçeği” der; girdi kestirimdir, ham sensör değildir. | `achievedFx` ham arşivde 72322/72322 dolu. Derun’da GPS yok; surge kimliği `HasGps` ile kapanır. Yatay hız gözlemi yok. | `DtSeconds` örnekte sabit `0.05` yazılır; kimlik `simTimeSec` farkını kullanır. `dt` ≤ 1e-4 veya > 0,5 s atlanır. | `AutonomousCommissioningAc15To20AcceptanceTests.cs` 478, 564–604; `DynamicsSystemIdentifier.cs` 186–196; Derun `sensors.json` GPS satırı yok |
| Predictive dijital ikiz | `EvaluateSilReserve(intent, decisionState, …)`. Kapı: EstimatedOnly, kabul edilmiş kestirim, truth read = 0. | Kapı geçerse `decisionState` kestirimdir. Kapı geçmezse niyet değişmez. Belirsizlik kestirimden gelmez; varsayılan `0.15` m. | Rollout gövde kuvveti ve sürükleme kullanır. Yelken, hover ve kayma bu çatalda yok. Akıntı `Simulation:Current*` yapılandırmasından gelir. | Yaş `NowUtc() - store.Current.TimestampUtc`. SIL’de `NowUtc` deterministik saattir. | `Program.cs` 739–744, 837; `DualStateSourceBoundary.cs` 244–283; `Program.SilReserve.cs` 275–284, 314–317, 323–325, 393 |
| Canlı ikiz oturumu | Kabul sayısı > 0 ise store pozu; değilse `_state` konum/hız/yön. | `SimulationTruth` alanı reddedilir. Host, kestirim yokken fizik değerini `SimulationEstimated` diye etiketler. Red kapısı bu yedek yolu görmez. | Sabit belirsizlik `0.15` m ve `0.05` m/s. Ölçülmüş kuvvet yalnız başarılı HydRust sonucunda vardır. | `SampleTimestampUtc = NowUtc()`. `SimulationTimeSeconds = (tick+1)*dt`. Tazelik 2 s. Sensör yakalama zamanı taşınmaz. | `Program.cs` 1229–1262; `LiveDigitalTwinRuntime.cs` 233–238, 282–287 |
| Uyarlamalı kontrol | Canlı gözlem okumaz. `ActiveDigitalTwin:LearnedModel:*` kütle, atalet, sürükleme. | Model, önceki kimliklendirmeden gelir. Kimlik ve hash uyuşmazsa süreç durur. Varsayılan kapalı. | Aileye özgü kayma, yelken kuvveti ve hover bu uyarlamada yok. | Gözlem zamanı yok; parametre koşu başında çözülür. | `Program.SilReserve.cs` 46–47, 96–157; `Program.cs` 898 |
| Intelligence Lab dışa aktarım | `telemetry_runs_v1.json` örnekleri ve ham tick gzip. | Telemetri `estimatedState` yalnız `x,y,z,yawDeg`. Ham tick `estX` ile `posX` ilk 2000 satırda eşit değil; kestirim truth kopyası değil. | Lab `prepare()` gövde hızı ve `achievedFx` ister. Telemetri örneğinde `achievedFx` yok. Ham tick’te `achievedFx` var, `surge_mps` ve `estVx` yok. | Ham tick 0,05 s. Telemetri örneği 0,5 s. Lab `dt` ile örnek aralığının eşleşmesini ister. | `observations.py` 22–36; telemetri sayımı; `RawTickArchiveRowV1` alanları; ham arşiv anahtarları |
| Çevrimdışı lab uydurması | Sözleşme sağlanırsa `estimatedState.surge_mps` ve `achievedFx`. | `scalar()` eksik veya sonlu olmayan değeri reddeder; sıfır doldurmaz. | Mevcut SIL arşivi sözleşmeyi karşılamaz. Sentetik test bu boşluğu kapatmaz. | Kuvvet `k` aralığı `[k, k+1)` için tanımlı. C# kimlik penceresi kuvveti örnek `j` üzerinden toplar. İki tüketici aynı hizayı paylaşmaz. | `observations.py` 8–11, 22–36, 54–56; `DynamicsSystemIdentifier.cs` 227–236 |

Held-out RMSE kestirime göredir, fizik konumuna göre değil (`DynamicsSystemIdentifier.cs` 720–721). Yatay gözlem yoksa yatay konum hatası `0` yazılır. Sonlu olmayan hız, hız hatasında `0` kabul edilir (`DynamicsSystemIdentifier.cs` 725–727). Bu, eksik gözlemi geçerli sıfır hız gibi kullanır.

---

### 4. Ölçülen kayıtlar (v2 Stage B, 135 koşu)

| Ölçüm | Sonuç |
|---|---|
| Telemetri koşusu | 135 |
| Telemetri örnek aralığı | Mavera, Derun, Yelkin ilk koşularda 0,5 s |
| Ham tick aralığı | Mavera Fixed Disabled, 846 tick, adım 0,05 s |
| Ham `achievedFx` boş | 0 / 72322 |
| Telemetri `estimatedState` anahtarları | `x`, `y`, `z`, `yawDeg` |
| Telemetri `surge_mps` | ilk 5 koşunun 413 örneğinde yok |
| Derun `estimatedState.x` ve `y` | 861 / 861 örnekte `0` |
| Diğer dört ailede `x=y=0` | 0 |
| Ham tick `estX,estY` = `posX,posY` | ilk 2000 satırda 0 |

Derun’da yatay kestirimin sürekli sıfır olması, ARGUS-003 yer tutucu XY kabulü ile aynı yöndedir. Bu sayım kampanyayı yeniden koşmaz; yayımlanmış kaydı okur.

---

### 5. Örtüşmeler ve uyuşmalar

- İki denetim de canlı kestiricinin CDSE olduğunu, EKF’nin Runtime’da örneklenmediğini ve Intelligence Lab’in Runtime’a model yazmadığını söyler.
- İki denetim de öğrenmenin görev faydasını tahmin hatası düşüşünden ayırır. Bu çapraz denetim o hükmü değiştirmez; gözlem yolunun fayda sorusundan önce geldiğini ekler.
- ARGUS-006 ile ATHENA yelken boşluğu aynı yöne bakar: Yelkin rüzgârı sensör örneği değildir. v2 telemetri `observation.windNorthMps` taşır; Yelkin ilk örnekte değer `-5.5`. Bu, simülasyon rüzgârıdır.
- ARGUS-010 ile ATHENA-011 uyuşur: varsayılan host `EstimatedOnly` değildir. Kampanya üreticisi bu anahtarı ayrıca yazar. Kampanya kaydı, varsayılan host gözlemi değildir.
- ARGUS-019 ile ATHENA-008 uyuşur: kimliklendirme çevrimdışıdır; Runtime parametreyi kendiliğinden yüklemez.
- ATHENA-016 ile bu çapraz denetimin arşiv sayımı uyuşur: gövde hızı yok, lab uydurması kapalı.
- İki denetim de simülasyon kabulünü saha ölçümü saymaz.

---

### 6. Çelişkiler ve kodun çözümü

#### 6.1 Lab kütleyi kestirir / SIL uydurması kapalı

ARGUS-019 ve ARGUS BÖLÜM 20 madde 10: lab, `achievedFx` verildiğinde mutlak kütle ve sürükleme kestirebilir. ATHENA-016: SIL arşivinde gövde hızı yok, uydurma kapalı.

**Kod çözümü:** İkisi farklı katmanı anlatır. `observations.py` 22–36 `estimatedState.surge_mps` ve `achievedFx` ister; eksik değerde `ValueError` üretir. v2 telemetri örneğinde bu alanlar yok. Ham tick `achievedFx` taşır, gövde hızı taşımaz. ARGUS cümlesi sözleşme sağlanırsa doğrudur. ATHENA cümlesi yayımlanmış SIL kaydı için doğrudur. ARGUS-019 `CurrentBehavior` alanına “yayımlanmış SIL arşivi bu girdiyi vermez” eklenmelidir. ATHENA-016 ayakta kalır.

#### 6.2 `truth_reads=0` gözlem geçerliliği midir?

ATHENA v2 135 için `truth_reads=0` yazdı. ARGUS-022: `DecisionTruthReadCount` planlama ve görev güncellemesinin `_state` okumasını saymaz.

**Kod çözümü:** Sayaç kararı ölçer. Kampanya kimliklendirmesi `estX` / `estVx` okur (`AutonomousCommissioningAc15To20AcceptanceTests.cs` 564–573), `posX` okumaz. `truth_reads=0` karar yolunun EstimatedOnly olduğunu destekler; planlama ve görev varışının kestirim kullandığını kanıtlamaz. ATHENA bu sayacı gözlem geçerliliği kanıtı gibi kullanmamalıdır. Sayısal kayıt doğrudur.

#### 6.3 Canlı ikiz kestirim okur

ATHENA: kabul edilmiş kestirim varsa ikiz onu kullanır, yoksa `_state`.

**Kod çözümü:** Okuma sırası doğrudur (`Program.cs` 1229–1238). Eksik olan etiket ve kapıdır. Kestirim yokken değerler `_state` fizik durumudur; `SourceDomain` yine `SimulationEstimated` yazılır (`Program.cs` 1240–1242). `LiveDigitalTwinSession` yalnız `SimulationTruth` alanını reddeder (`LiveDigitalTwinRuntime.cs` 233–238). ATHENA nedensellik raporu bu yedek yolu “kestirim yoksa `_state`” diye yazmış, alan etiketinin fizik değerini kestirim gibi geçirdiğini yazmamıştır. Bu, ATHENA’nın kendi bulgusunun düzeltilmesidir. Yeni kayıt: XA-001.

#### 6.4 Held-out RMSE tahmin doğruluğu

ATHENA, AC20 ve v2 held-out konum RMSE düşüşünü model tahmini olarak raporladı. ARGUS, CDSE’nin ölçüm kopyası olduğunu ve GPS’siz XY’nin 0 kabul edildiğini yazdı.

**Kod çözümü:** RMSE, tahmin ile `EstX/EstY` arasındadır (`DynamicsSystemIdentifier.cs` 720–721). Fizik `posX` ile değildir. Derun’da yatay gözlem bayrağı `profile.Sensors.HasGps` olur (`AutonomousCommissioningAc15To20AcceptanceTests.cs` 730); Derun profilinde GPS yoktur. Yatay hata o ailede RMSE’ye girmez. ATHENA RMSE sayılarını kayıt olarak doğru saymıştır; bunları sensörden bağımsız fizik tahmini diye okumak yanlıştır. ATHENA raporundaki “held-out RMSE” cümleleri “kestirime göre held-out hata” diye düzeltilmelidir.

#### 6.5 Hazırlık seviyesi R2 / R3

ARGUS sistem kimliklendirmeyi R2, ATHENA öğrenmeyi R3 yazdı.

**Kod çözümü:** Doğrudan çelişki değildir. ARGUS lab kimliklendirmesini, ATHENA kampanya kayıtları ve kapılı Runtime kullanımını ayrı ölçeklemiştir. Çapraz hüküm: gözlem sözleşmesi kapanmadan iki seviye de yükseltilmemelidir.

#### 6.6 Blue Horizon ve PR #37 uçları

ARGUS, Blue Horizon için `1aed6b47` ve `d1f5899f` yazdı. ATHENA Blue Horizon için `1aed6b47` yazdı. Güncel uç `d1f5899f`. PR #37 ARGUS incelemesinde `7e52a5b8`, şimdi `97fb922d`.

**Kod çözümü:** `main` değişmedi. Dal uçlarının ilerlemesi `main` gözlem yolunu değiştirmez. Dal düzeltmesi `main` bulgusunu kapatmaz. Bu çapraz denetim yeni PR #37 ucunu satır satır yeniden okumadı.

---

### 7. Yeni bulgular

#### XA-001 — Canlı ikiz, kestirim yokken fizik durumunu kestirim diye alır

- **Şiddet:** P1
- **Kanıt:** E1
- **SHA:** `44c663533402305c7f611c56434aad2d34491bf5`
- **Dosya:** `src/Hydronom.Runtime/Program.cs` 1229–1242; `src/Hydronom.Runtime/DigitalTwin/LiveDigitalTwinRuntime.cs` 233–238
- **Davranış:** `AcceptedUpdateCount > 0` değilse konum, hız ve yön `_state` değeridir. Alan `SimulationEstimated` kalır. Oturum `SimulationTruth` reddeder; host bu alanı göndermez.
- **Beklenen:** Kestirim yoksa ikiz örneği reddedilmeli veya alan fizik kaynağı olarak işaretlenmelidir.
- **Etki:** İkiz artığı ve gölge iz, fizik durumunu kestirim sanabilir.

#### XA-002 — Derun v2 kayıtlarında yatay kestirim bütün örneklerde sıfır

- **Şiddet:** P1
- **Kanıt:** E5
- **SHA:** kayıt üreticisi `bc49c9b650a93cb827d64d924f0e8324c1e7307c`; kod `main` `44c66353`
- **Dosya:** `docs/architecture/roadmap-v2/evidence/autonomy_pkg03_v2_stage_b_135/telemetry_runs_v1.json`; `FusionEstimateBuilder.cs` 38–39; Derun `sensors.json`
- **Davranış:** 27 Derun koşusunda 861 / 861 telemetri örneğinde `estimatedState.x = 0` ve `y = 0`. Profilde GPS yok. CDSE, GPS yok ve tutulan önceki yoksa XY’ye 0 yazar.
- **Beklenen:** Gözlenemeyen yatay konum kabul edilmiş kestirim olmamalı; kimliklendirme ve RMSE bu sıfırı hareket sanmamalı.
- **Etki:** Derun öğrenme ve ikiz yatay gözlemi geçerli konum değildir. Held-out yatay hata GPS yok diye kapatılsa bile kayıt sıfır yer tutucuyu taşır.

#### XA-003 — Yayımlanmış SIL arşivi lab kimliklendirme sözleşmesini karşılamaz

- **Şiddet:** P1
- **Kanıt:** E5
- **Dosya:** `research/intelligence-lab/hydronom_intelligence/observations.py` 22–36; v2 `telemetry_runs_v1.json`; `raw_ticks_all_runs.jsonl.gz`
- **Davranış:** Lab gövde hızı, uygulanan kuvvet, `dt`, çerçeve ve kimlik ister. Telemetri örneği 0,5 s’de bir `x,y,z,yawDeg` taşır; `achievedFx` ve `surge_mps` yok. Ham tick 0,05 s, `achievedFx` dolu, gövde hızı yok.
- **Beklenen:** Arşiv, sözleşmedeki alanları ve örnek aralığını taşımalı. Taşımıyorsa uydurma yapılmamalı.
- **Etki:** Package 04 öğrenicisi yayımlanmış SIL kaydından bağımsız parametre üretemez. ARGUS’un “achievedFx verilirse” koşulu bu arşivde sağlanmaz.

#### XA-004 — Held-out hız hatası eksik hızı sıfır yazar

- **Şiddet:** P2
- **Kanıt:** E1
- **Dosya:** `src/Hydronom.AI/SystemId/DynamicsSystemIdentifier.cs` 609–611, 725–727
- **Davranış:** `EstVxWorld` sonlu değilse hız `0.0` alınır. Konum `NaN` ise örnek elenir; hız için aynı eleme yok.
- **Beklenen:** Eksik hız örneği hız RMSE paydasına girmemeli.
- **Etki:** Eksik gözlem, sıfır hız hatası gibi görünebilir.

#### XA-005 — Kampanya kimlik örneği `DtSeconds` değerini sabit 0,05 yazar

- **Şiddet:** P2
- **Kanıt:** E1
- **Dosya:** `tests/Hydronom.Autonomy.AcceptanceTests/AutonomousCommissioningAc15To20AcceptanceTests.cs` 602–604
- **Davranış:** Her örnek `DtSeconds = 0.05` ile kurulur. Tanımlayıcı asıl adımı `simTimeSec` farkından alır ve 0,5 s üstünü atar.
- **Beklenen:** Örnekteki `DtSeconds` ölçülen adıma eşit olmalı; kullanılmayan sabit alan yanıltmamalı.
- **Etki:** SIL tick 0,05 s olduğu sürece kimlik adımı bozulmaz. Alan, kayıt tüketicisine yanlış örnekleme bildirebilir.

#### XA-006 — Canlı ikiz zamanı sensör yakalama zamanı değildir

- **Şiddet:** P2
- **Kanıt:** E1
- **Dosya:** `src/Hydronom.Runtime/Program.cs` 1250–1251; `LiveDigitalTwinRuntime.cs` 282–287
- **Davranış:** İkiz örneği `SampleTimestampUtc = NowUtc()` ve `SimulationTimeSeconds = (tick+1)*dt` taşır. Store’daki kestirim zamanı bu girişe kopyalanmaz. Predictive yol ayrı olarak `store.Current.TimestampUtc` yaşını kullanır.
- **Beklenen:** İkiz girişi, kullanılan kestirimin zamanını taşımalı.
- **Etki:** İki ikiz yolu aynı gözlemin yaşını farklı saatlerden ölçer. SIL deterministik saatte sapma küçük kalabilir; sözleşme yine de yakalama zamanını taşımaz.

#### XA-007 — Yelkin kimliklendirmesi simülasyon rüzgârını gözlem gibi kullanır

- **Şiddet:** P1
- **Kanıt:** E2
- **Dosya:** `AutonomousCommissioningAc15To20AcceptanceTests.cs` 590–604; `Program.SilSession.cs` 468; Yelkin `sensors.json` anemometre; ARGUS-006
- **Davranış:** Kampanya `windNorthMps` alanını host `LastWindNorthMps` değerinden okur. Bu değer simülasyon rüzgârıdır. Anemometre örneği üretilmez. v2 Yelkin telemetrisinde `observation.windNorthMps` vardır.
- **Beklenen:** Yelken kimliği ölçülmüş rüzgâr olmadan ölçek yayımlamamalı.
- **Etki:** Yelkin öğrenilen yelken ölçeği, ölçülmüş rüzgâr kanıtı değildir.

---

### 8. ARGUS ve ATHENA düzeltmeleri

| Bulgu | Düzeltme |
|---|---|
| ARGUS-019 | `CurrentBehavior` alanına ek: yayımlanmış v2 telemetri ve ham tick, `surge_mps` / `yaw_rad_s` vermez; lab bu arşivden uydurma yapamaz. Şiddet P2 kalabilir; yeterlilik boşluğu XA-003 ile P1 izlenir. |
| ARGUS BÖLÜM 20 madde 10 | “achievedFx verildiğinde” koşulu korunmalı. Cümle, mevcut kampanya arşivinin bu koşulu sağladığını söylememeli. |
| ARGUS-003 | Derun v2 kaydında 861/861 yatay kestirim sıfırdır. Bu, yer tutucu kabulünün kampanya kaydına geçtiğini gösterir. |
| ARGUS-022 | ATHENA’nın `truth_reads=0` sayısı doğrudur. Bu sayı planlama truth okumasını ve ikiz yedek yolunu kapsamaz. |
| ATHENA nedensellik raporu | Canlı ikiz yedek yolu `_state` okur ve bunu `SimulationEstimated` diye etiketler. “Kestirim yoksa `_state`” cümlesi bu etiket hatasıyla tamamlanmalı. |
| ATHENA held-out RMSE | “Konum RMSE” kestirime göredir. Derun yatay hatası GPS yok diye RMSE dışında kalır. Fizik truth hatası değildir. |
| ATHENA-016 | Ayakta. Telemetri örneğinin 0,5 s, ham tick’in 0,05 s olduğu eklenmeli. |
| ATHENA-010 | Sabit `0.15` / `0.05` duruyor. CDSE kovaryans yayımlamadığı için bağlanacak kestirim belirsizliği de yok. |
| ATHENA-011 | Kampanya yapılandırması EstimatedOnly yazar. Varsayılan host için bulgu ayakta. Kampanya gözlemi varsayılan host gözlemi değildir. |

ATHENA’nın 450 / 0 / 33 / %122,47 / 180 sayıları bu çapraz denetimde yeniden hesaplanmadı; gözlem yolu o sayıları değiştirmez.

---

### 9. Öncelikli işler

1. **XA-001.** Canlı ikiz, kabul edilmiş kestirim yokken örnek almasın. Fizik yedeği `SimulationTruth` olarak reddedilsin.
2. **XA-002 / ARGUS-003.** Gözlenemeyen XY kabul edilmiş duruma yazılmasın. Derun yatay öğrenme ve RMSE, geçerli yatay gözlem olmadan yayımlanmasın.
3. **XA-003 / ATHENA-016.** Ham tick’e kestirim gövde hızı, zaman, `achievedFx/Tz` ve ayrık eğitim/değerlendirme kimliği eklensin. Lab uydurması bu sözleşme dolmadan açılmasın.
4. **XA-007 / ARGUS-006.** Yelkin kimliği ölçülmüş rüzgâr olmadan ölçek üretmesin.
5. **XA-004.** Held-out hız hatası eksik hızı sıfır yazmasın.
6. **XA-006.** İkiz girişi kullanılan kestirimin zaman damgasını taşısın.
7. **ARGUS-001 / ARGUS-010.** Planlama ve görev varışı kestirime bağlansın; varsayılan host EstimatedOnly olsun. Kampanya kaydı bu düzeltmenin yerine geçmez.
8. Gözlem sözleşmesi kapandıktan sonra öğrenme faydası kampanyası yeniden koşulsun. Bugünkü RMSE düşüşü, gözlem geçerliliği kanıtı değildir.

---

### 10. Sınırlar

- Kampanyalar bu çapraz denetimde yeniden koşulmadı.
- PR #37 ucu `97fb922d` satır satır yeniden okunmadı.
- Blue Horizon `d1f5899f` DVL yolu bu sorunun `main` hükmünü değiştirmez; `main` UUV profilinde GPS yoktur.
- Donanım ölçümü yoktur. Kanıt düzeyi en fazla yayımlanmış SIL kaydı ve kaynak koddur.


---

## NEPTUNE + ATHENA çapraz denetim — ikiz ve simülasyon aynı fiziği mi kullanıyor?

**Soru (Brief Bölüm 16):** Dijital ikiz ile simülasyon aynı fiziksel varsayımları kullanıyor mu?  
**Yetki:** Salt okunur. Önceki NEPTUNE artefaktları değiştirilmedi. Commit, push, PR yok.  
**Tarih:** 29 Aralık 2026

### Doğrudan yanıt

Hayır. `main` üzerinde canlı bitki ile dijital ikiz rollout aynı fiziksel varsayımları kullanmaz.

Canlı hareket `IntegrateMarine` artı aileye göre yerçekimi, lastik, yelken ve düzlem kelepçesidir. İkiz ise `PredictiveRolloutEngine` içinde RK4, ek kütle, profil sürüklemesi ve ufuk boyunca sabit gövde kuvvetidir. Yerçekimi, yüzdürme, yelken kuvveti, lastik ve düzlem kelepçesi ikizde yoktur. Ayrıca `main` ikizi, kestirimdeki açısal hızı derece/saniye olarak radyan/saniye alanına yazar. Aynı başlangıç ve aynı kuvvetle 2 saniyelik sonda, sekiz profilin hiçbirinde yörüngenin çakışmadığını gösterdi.

`development/autonomy-core-p04` @ `7e52a5b8` ve Blue Horizon @ `1aed6b47` ikize denetleyici adımı, birim dönüşümü ve hava aracı için ağırlık ekler. Bu, `main` sorununu kapatmaz. Yelken hâlâ çatalda yoktur. `development/simulation-engine-p04` @ `bb94d40c` ikiz motorunu değiştirmez; açısal hız birim hatası o dalda da durur.

### İncelenen SHA’lar

| Rol | SHA | Bu çapraz denetimde |
|---|---|---|
| `main` | `44c663533402305c7f611c56434aad2d34491bf5` | Birincil kaynak ve sonda |
| `development/simulation-engine-p04` | `bb94d40caeb6d7ea8325bbf64940d77176e6023b` | İkiz dosyası `main` ile aynı; `SilReserve` birim hatası duruyor |
| `development/autonomy-core-p04` | `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` | ATHENA’nın andığı pin. Uzak uç bu turda `97fb922dcc78747843091080139427230ba0ac6e` olmuş; pin dışı uç okunmadı |
| Blue Horizon, ATHENA | `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` | İkiz ve `LearnedModels` okundu. Uzak uç `d1f5899fb7fe09bdae695431194de557df9b1adf` olmuş; okunmadı |
| Blue Horizon, NEPTUNE | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | `1aed6b47` ile ikiz motor farkı yok; fark filo/`LearnedModels` tarafında |

Karşılaştırılan belgeler: ATHENA raporu ve `ATHENA.csv`; NEPTUNE’un son raporu ve `NEPTUNE.csv`. İki rapor da kendi sözüyle kanıt sayılmadı.

### Araç bazında canlı bitki ve ikiz (`main`)

Ortak ikiz ayarı: `PredictiveRolloutBudget` varsayılan ufku 4 s (`PredictiveRolloutEngine.cs:38`), sonda 2 s; ikiz adımı 0,05 s; RK4; kuvvet ufuk boyunca sabit. Canlı adım `TickMs=20` için 0,02 s, `IntegrateMarine`.

| Araç | Canlı bitki | İkiz rollout | Aynı mı |
|---|---|---|---|
| Mavera | `IntegrateMarine`, profil sürüklemesi, düzlem kelepçe, hız tavanı 2,8 m/s, ek kütle yok | RK4, ek kütle 2,0/5,5/6,0 kg, aynı sürükleme sayıları, kelepçe yok, tavan yok | Hayır |
| Surface MK1 | Aynı düzlem yol, sürükleme açık | RK4 + ek kütle, kelepçe yok | Hayır |
| Derun | `IntegrateMarine`, sidecar sürükleme, hidrostatik yok, Z kelepçesi | RK4 + ek kütle, hidrostatik yok, Z serbest | Kısmen: ikisi de yüzdürmez; integratör, ek kütle ve birim farklı |
| Mini ROV | Derun ile aynı yapı | RK4 + ek kütle | Hayır |
| ARAZİ | Sürükleme kapalı, lastik yanal kuvvet, düzlem kelepçe | Profil sürüklemesi `enabled=false` olsa da uygulanır; lastik yok | Hayır |
| Quad | Sürükleme kapalı, `AerialFlightPhysics` yerçekimi ve doğrusal hava sürüklemesi, zemin kelepçesi | Yerçekimi yok; kapalı sürükleme yine uygulanır | Hayır |
| Demirağ | Quad ile aynı canlı yol; kanat modeli yok | Yerçekimi ve kanat yok; profil sürüklemesi uygulanır | Hayır |
| Yelkin | `SailboatDynamicsModel`, sonra sürükleme sıfır, düzlem kelepçe. Açısal hız derece/s olarak modele girer | Yelken modeli yok; itici olmadığı için `EvaluateSilReserve` surge=0 verir | Hayır |

Diğer ortak farklar, sekiz profil için:

- **Kütle ve atalet.** İkisi de profil kütlesini kullanır. Gizli bitki ölçeği yalnız canlı `_physics` değerini çarpar (`Program.Bootstrap.cs:242-263`). İkiz nominal profili veya öğrenilmiş modeli kullanır; gizli kütle ölçeğini okumaz. Bu ayrım tasarım gereğidir (`Program.SilReserve.cs:328-329`): gizli bitki, öğrenmenin keşfetmesi gereken farktır.
- **Sürükleme bayrağı.** Canlı çözücü `EnableHydrodynamicDrag` kapalıysa sürüklemeyi sıfırlar. İkiz `profile.Physical.Hydrodynamics.LinearDrag` değerini bayrağa bakmadan alır (`PredictiveRolloutEngine.cs:276-278`).
- **Açısal sürükleme.** Canlı hem doğrusal hem karesel kullanır. İkiz yalnız doğrusal açısal sürükleme kullanır (`PredictiveRolloutEngine.cs:357-359`).
- **Akıntı.** İkiz bağıl hızla sürükler (`PredictiveRolloutEngine.cs:348-354`). Canlı, doğrusal sürükleme × akıntı ekler; karesel bağıl terim yoktur.
- **Kuvvetin kaynağı ve ufukta tutulması.** `main` ikizi kuvveti aktüatör tahsisinden almaz; istenen hızdan `min(20, v·10)` ve yön hatasından `clamp(hata/10, ±4)` gibi sezgisel değerler üretir (`Program.SilReserve.cs:348-365`). `ConstantForceBodyN` ve `ConstantTorqueBodyNm` her adımda tekrarlanır. Canlı kontrol her tikte yeni kuvvet üretir.
- **Aktüatör.** İkisi de anlık kuvvet varsayar. `ActuatorDynamicsModel` canlıda da ikizde de yoktur.
- **Enerji.** İkiz `25 W + |F| * 3,5 W/N + |τ| * 5 W/(N·m)` kullanır (`PredictiveRolloutEngine.cs:367-368`, `Program.SilReserve.cs:365`). Canlı bitki bu gücü hareket denklemine koymaz.
- **Çerçeve.** İkisi de aynı `Orientation` matematiğini kullanır. İkiz itici konumlarını kullanmaz, kuvveti doğrudan gövde ekseninde uygular; bu yüzden profil Y işareti farkı ikize taşınmaz.
- **Hız tavanı.** Canlı `MaxSimulationSpeedMps` uygular. İkiz `SimulationEngine` doğrudan kurulduğu için tavan koymaz.

### Ölçülen sapma

Sonda `main` derlemelerine karşı, depo dışında koşuldu. Canlı taraf Runtime sürecini değil, `Program.SyntheticPhysics` ve `ApplyEnvironmentalDisturbance` ile aynı sırayı yeniden kuran bir kopyadır: yelken, lastik, hava yerçekimi, düzlem kelepçe, `IntegrateMarine`. Bu yüzden sayı, tam Runtime tikinin ölçümü değildir.

Girdi: ufuk 2 s, canlı `dt=0,02`, ikiz `dt=0,05`, gövde kuvveti `(8, 0, 0) N`, moment `(0, 0, 0,4) N·m`, akıntı 0, rüzgâr 0, başlangıç hızı 0. Su altı `z=-1`, hava `z=2`, diğerleri `z=0`.

| Araç | Canlı x (m) | İkiz x (m), üretim birimi | Konum farkı (m) | Not |
|---|---:|---:|---:|---|
| Mavera | 0,671 | 0,626 | 0,044 | Başlangıç dönüşü 0 olduğu için birim hatası bu koşuda görünmedi |
| Surface MK1 | 0,846 | 0,797 | 0,050 | |
| Derun | 0,655 | 0,622 | 0,034 | |
| Mini ROV | 0,843 | 1,464 | 0,674 | |
| ARAZİ | 0,424 | 0,414 | 0,016 | İkiz kapalı sürüklemeyi yine uyguladı |
| Quad | 0,987 | 1,957 | 2,374 | Canlı z=0’a düştü; ikiz z=2’de kaldı |
| Demirağ | 1,635 | 1,801 | 2,007 | Aynı düşey ayrım |
| Yelkin | 0,000 | 0,293 | 0,293 | Eşit koşul değil: canlı kopya 8 N'yi uygulamadı. Üretimde ikiz surge=0 verir |

Başlangıç yaw hızı 20 derece/s, kuvvet 0, Derun, 2 s:

| Yol | yaw (derece) |
|---|---:|
| Canlı `IntegrateMarine` | 0,612 |
| İkiz, `main` gibi dereceyi radyan alanına yazınca | 19,069 |
| İkiz, `FromVehicleState` ile derece→radyan | 0,334 |

Aynı birim hatası canlı yelken adımında da var. Yelken sönümü, `wz=20` derece/s: üretim birimiyle `Tz=-200,0 N·m`; doğru radyanla `Tz=-3,49 N·m`. Kaynak: `main` `Program.SilReserve.cs:189` derece/s değerini `RigidBody6DofState` kurucusuna verir; `SailboatDynamicsModel.cs:240` bu alanı radyan/s sanır.

İkiz adımını 0,02 s yapmak konum farkını kapatmadı. Sapmanın ana nedeni adım boyu değildir.

### Uzlaşmalar

- NEPTUNE-006 ile ATHENA-009 aynı boşluğu söyler: ikiz, canlı bitkinin aile kuvvetlerini taşımaz. Kaynak ikisini de doğrular.
- ATHENA-007 doğrudur: kararı değiştirebilen yol `EvaluateSilReserve`’dir. `LiveDigitalTwinSession` ayrı bir yankıdır. NEPTUNE raporu bu ayrımı işlememişti; çelişki değil, kapsam farkı.
- ATHENA-011 doğrudur: `Runtime:DecisionStateMode` yoksa politika `ReferenceSilTruthAllowed` olur (`Program.cs:255-258`). `--sil-route` `EstimatedOnly` yazar (`Program.SilRoute.cs:51`).
- ATHENA-006’nın kod kapısı doğrudur: rezerv varsayılanı 10 Wh (`Program.SilReserve.cs:373-376`). Bu çapraz denetim AC20 CSV’sini yeniden saymadı; 33 sıfır mesafe sayısı ATHENA’nın kampanya ölçümüdür, burada tekrarlanmadı.
- ATHENA-010 doğrudur: `Program.cs:1261-1262` sabit 0,15 m ve 0,05 m/s yazar. Bu, fizik varsayımı farkından ayrı bir belirsizlik sorunudur.
- ATHENA-013 doğrudur: SysID üretim hareket döngüsünde yoktur. İkiz tahmini fizik rollout’tur.
- ATHENA-022’nin dal tarifi, pinli `7e52a5b8` için doğrudur: `Act` vardır (`PredictiveRolloutEngine.cs:122`, döngü `:372`). `main` hâlâ sabit kuvvet kullanır.
- ATHENA-025 doğrudur: Blue Horizon `main` değildir. `1aed6b47` ikizi `main`’den farklıdır ve `LearnedModels.cs` öğrenilmiş oranları yapılandırmaya yazar.

### Çelişkiler ve kaynakla çözüm

1. **“P04 ikizi düzeltti” ifadesi hangi dal?** ATHENA-009 “P04 dalında Act geri çağrısı eklenmiş” der ve SHA vermez. ATHENA-022 bunu `development/autonomy-core-p04` @ `7e52a5b8` diye bağlar. Kaynak: `Act` bu SHA’da vardır. `development/simulation-engine-p04` @ `bb94d40c` içinde `PredictiveRolloutEngine.cs` `main` ile aynıdır; `SilReserve.cs:400` hâlâ derece/s değerini dönüştürmeden geçirir. Çözüm: ikiz düzeltmesi PR #37 dalındadır, PR #36 dalında değildir.

2. **NEPTUNE Blue Horizon SHA’sı ile ATHENA SHA’sı.** NEPTUNE `439a5b51` denetledi. ATHENA `1aed6b47` kullandı. `git diff` bu iki SHA arasında `PredictiveRolloutEngine.cs` ve `Program.SilReserve.cs` değiştirmez. İkiz fiziği için iki rapor aynı kodu görmüştür. `LearnedModels.cs` yalnız `1aed6b47` tarafında yenidir. Çelişki, ikiz denkleminde değil, denetlenen uçtadır.

3. **İkiz sürüklemesi canlı ile aynı mı?** NEPTUNE-006 ikizin profil sürüklemesini kullandığını söyler. Canlı çözücü kapalı bayrakta sürüklemeyi sıfırlar. ARAZİ, quad ve Demirağ için ikiz, canlının kapattığı katsayıyı açar. ATHENA-009 bunu ayrıca yazmaz. Kaynak NEPTUNE’un bu ayrıntısını doğrular; ATHENA’nın “aynı varsayım yok” hükmü yine doğrudur, gerekçe eksik kalmıştır.

4. **Yelken.** ATHENA-009 itkisiz yelkenlide surge=0 der. `main` `Program.SilReserve.cs:353-356` bunu doğrular. Canlı Yelkin rüzgârla kuvvet üretir. Sonda rüzgâr 0 iken canlı yerinde kaldı. Üretim ikizi surge=0 verdiği için bu özel durumda yerinde kalabilir; rüzgâr varken canlı hareket eder, ikiz etmez. Bu çapraz denetim rüzgârlı ikiz koşusu yapmadı.

5. **Açısal hız birimi.** Ne NEPTUNE-006 ne ATHENA-009 bu hatayı yazmış. Kaynak ve sonda çelişkiyi değil, iki raporun da kaçırdığı ortak boşluğu gösterir. `main` ve simülasyon P04 etkilenir. Otonomi P04 ve Blue Horizon `FromVehicleState` kullanır (`7e52a5b8` `SilReserve.cs:456`, `1aed6b47` `:497`).

6. **ATHENA-022 “sabit moment dönüşü bitirmez”.** `main` için doğru. Otonomi P04 `PredictedControl` ile momenti duruma göre yeniler. Bu dalda sayısal 90 koşu bu çapraz denetimde koşulmadı; ATHENA da koşmadığını yazmış. Sayısal iddia hâlâ doğrulanmamış.

### Birleştirilmesi gereken bulgular

- **NEPTUNE-006 + ATHENA-009:** tek kayıt: ikiz ile canlı bitki aynı kuvvet yasasını kullanmaz. NEPTUNE integratör, ek kütle ve bayrak farkını; ATHENA yelken, hover ve lastik eksikliğini taşır.
- **NEPTUNE-011** bu birleşik kaydın ek kütle maddesi olarak kalabilir; ayrı P2 yeter.
- **ATHENA-022** `main` birleşik kaydını kapatmaz; dal durumu olarak ayrı durmalı.
- **ATHENA-007, 010, 011, 013** fizik varsayımı farkı değildir. Birleşik fizik kaydına katılmamalı.
- **ATHENA-006** karar sonucudur; fizik sapmasının tek nedeni değildir. Enerji modeli farkı ayrıca durur.

### Rapor düzeltmeleri

NEPTUNE raporuna eklenecek düzeltme, önceki dosyaya yazılmadı:

- NEPTUNE-006, `main` ikizinin açısal hızı derece/s olarak radyan/s alanına yazdığını söylemiyordu. Bu eksik, sapmayı özellikle dönen araçta büyütür.
- NEPTUNE, ikizin `EnableHydrodynamicDrag=false` bayrağını yok saydığını teslim 3 madde 8’de yazmıştı; NEPTUNE-006 metni bunu kısa geçmişti.

ATHENA raporuna eklenecek düzeltme:

- ATHENA-009’daki “P04” ifadesi `7e52a5b8` diye sabitlenmeli. Simülasyon P04 bu düzeltmeyi içermez.
- ATHENA-009, ikizin kapalı sürükleme bayrağını yok saydığını ve `main` açısal hız birimini yazmıyor.
- ATHENA-022, otonomi P04’te `PredictedControl` yelken için `null` döner (`7e52a5b8` `Program.SilReserve.cs:318`; `HasAnyActiveThruster` yoksa). Yelken çatalı bu dalda da yoktur. Hava aracında ağırlık eklenir (`SilReserve.cs:323-331`); bu, `main` için geçerli değildir.

### Önerilen düzeltmeler

1. **Birim (S).** `main` ikiz ve yelken girişinde `RigidBody6DofState.FromVehicleState` kullan. Doğrulama: 20 derece/s başlangıçta üretim ikizinin 2 s sonundaki yaw değeri, `FromVehicleState` ile kurulan referansla aynı olmalı. Bugün Derun’da 19,07° ve 0,33°.
2. **Tek kuvvet yasası (M).** İkiz, canlı bitkinin o tikteki kuvvetlerini kullansın: yerçekimi, lastik, yelken, bağıl akıntı, kapalı sürükleme bayrağı. Doğrulama: aynı kuvvet ve doğru birimle 2 s konum farkı, düzlem araçta birkaç cm mertebesine insin. Alternatif: ikizi yalnız enerji sezgiseli diye etiketle, yörünge tahmini diye sunma.
3. **Sabit kuvveti kaldır (M).** Ufuk boyunca denetleyiciyi yeniden çağır. Otonomi P04 bunu kara/deniz/hava için kısmen yapıyor; yelken hâlâ dışarıda. Doğrulama: sabit moment, dönüş bitince momenti sıfırlasın.
4. **Gizli bitki (XS).** Gizli ölçek ikize verilmemeli; bu, öğrenme deneyinin kasıtlı farkıdır. Telemetride ikizin nominal mi öğrenilmiş mi olduğu görünsün ve fizik eşdeğerliği testleri gizli ölçek 1,0 iken koşulsun.
5. **Dal birleştirme (S).** İkiz düzeltmesi alınacaksa kaynak `7e52a5b8` veya onu içeren uç olsun; `bb94d40c` bu işi yapmaz.

### Doğrulanmayanlar

- Tam Runtime süreci ile aynı senaryonun yeniden koşulması. Sonda canlı yolu yeniden kurdu.
- Rüzgârlı Yelkin’de ikiz surge=0 ile canlı yelken kuvvetinin sayısal farkı.
- Otonomi P04 ve Blue Horizon üzerinde aynı 2 s sondanın yeniden derlenmesi. Bu dallar kaynak olarak okundu, çalıştırılmadı.
- AC20 33 sıfır mesafe sayımının tekrarı.
- Uzak uçlar `97fb922d` ve `d1f5899f`.
- Gizli bitki ölçeği açıkken ikiz sapması.

### Kaynak bağları

- İkiz döngü: [PredictiveRolloutEngine.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Simulation/DigitalTwin/PredictiveRolloutEngine.cs#L347-L368)
- İkiz sürükleme seçimi: [PredictiveRolloutEngine.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Simulation/DigitalTwin/PredictiveRolloutEngine.cs#L276-L278)
- `main` birim hatası: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L371)
- Yelken surge=0: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L353-L356)
- Yelken durum kurulumu: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L189)
- Derece→radyan dönüşümü: [RigidBody6DofState.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Simulation/Core/RigidBody6DofState.cs#L87-L93)
- Karar kipi: [Program.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Runtime/Program.cs#L255-L258)
- Gizli bitki: [Program.Bootstrap.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Runtime/ProgramParts/Program.Bootstrap.cs#L242-L263)
- Otonomi P04 `Act`: [PredictiveRolloutEngine.cs](https://github.com/TunahanDso/Hydronom/blob/7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454/src/Hydronom.Simulation/DigitalTwin/PredictiveRolloutEngine.cs#L118-L122)
- Simülasyon P04 birim hatası duruyor: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/bb94d40caeb6d7ea8325bbf64940d77176e6023b/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L400)
- Blue Horizon birim dönüşümü: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L497)

### Yeniden üretim

Sonda kaynakları bu turda `/tmp/cross-audit` altındaydı; kalıcı değildir. Aynı sayılar için: sekiz profili `VehicleProfileJsonLoader` ile yükle; canlı kopyayı yukarıdaki sırayla 100 × 0,02 s ilerlet; ikizi `EvaluateRollouts` ile 40 × 0,05 s koştur; bir kez `AngularVelocity` değerini dönüştürmeden, bir kez `FromVehicleState` ile ver. Derun birim deneyi kuvvet 0, başlangıç `wz=20` derece/s, 2 s.

Bu dosya depo içine yazılmadı. Önceki NEPTUNE artefaktları değiştirilmedi.


---

## ORION + ATLAS çapraz denetim — çoklu araç iletişimi ve kaynakları

**Soru (BRIEF BÖLÜM 16):** Çoklu araç çalışması iletişim ve kaynak yönetimi açısından ölçeklenebilir mi?

**Kapsam:** Salt okunur. Kaynak `main` @ `44c663533402305c7f611c56434aad2d34491bf5` ve ORION’un andığı pin’ler üzerinde yeniden okundu. Rapor cümleleri tek başına kanıt sayılmadı.

**Doğrudan hüküm:** Bugün hayır. `main` ürün yolu tek araçlıdır. Blue Horizon dalı üç aracı SIL’de çalıştırır, ancak 10+ araç için ölçeklenebilirlik ne tasarımda ne ölçümde gösterilmiştir.

- **`main` ürün yolu tek araçlıdır.** Bir Runtime süreci varsayılan olarak telemetriyi `5055`, komutu `5060` üzerinde dinler. Gateway tek TCP istemcisiyle tek Runtime’a bağlanır ve durumu tek yuvada tutar. İkinci Runtime aynı varsayılan portu tutamaz. Bu denetimde `127.0.0.1:5055` üzerinde ikinci bağlama `SocketException` verdi.
- **Blue Horizon pini üç aracı ayrı süreçlerle koşturur.** Her araç bir Runtime ve bir `hydrust-host` sürecidir; ağ portu açılmaz, bağ stdio’dur. Bu, üç araçlık bir SIL düzenidir. Senaryo üç araçlıdır. On araç ölçülmedi. Adım, en yavaş aracın yanıtını bekler.
- **Kaynak maliyeti araç sayısıyla süreç sayısı olarak büyür.** Üç `hydrust-host` bu ölçümde birlikte yaklaşık 6,7 MB RSS tuttu. Üç Runtime süreci, ağ sunucuları kapalıyken, 40’ar tick sonunda toplam yaklaşık 236 MB RSS tuttu. Bu kısa koşu 10 araç kapasitesi göstermez. ORION’un pin ölçümü üç Runtime + üç HydRust için `RuntimeMb` 484,4 ve adım max yaklaşık 182 ms’dir; bu çapraz denetim o koşuyu yinelemedi.

---

### 1. İncelenen SHA’lar

| Ref | SHA | Not |
|---|---|---|
| `main` | `44c663533402305c7f611c56434aad2d34491bf5` | Yerel HEAD aynı. İlerlememiş. |
| Blue Horizon pin | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | ORION pin’i. Bu raporun filo kod kanıtı bu SHA’dadır. |
| Blue Horizon, ORION’un andığı uç | `d1f5899fb7fe09bdae695431194de557df9b1adf` | Pin’in torunu. ORION bu uçta `Classify` kapısının aynı kaldığını yazmış. |
| Blue Horizon güncel uç | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | Bu çapraz denetim sırasında dal ilerlemiş. `d1f5899f` hâlâ atadır. Güncel uçta senaryo yine 3 araç, filo düğümü yine `startNetworkServers: false`. Tam görev bu uçta koşulmadı. |
| P07 | `b34d100593a2a4426144cb5c77c9fac0241d3734` | ORION-001 / ATLAS-002 dalı. Köprü sınıfı `MultiVehicleRuntimeCommandBridge`. |

ATLAS’ın kendi denetimi P07, PR #29 ve PR #35’i ayrıca görmüştü. Bu çapraz denetim Blue Horizon’u iletişim ve kaynak sorusu için ekledi.

---

### 2. Uyuşmalar

- Gateway komut ucu `main`’de köprü yokken HTTP 202 ve `Accepted=true` döner; Runtime’a iletim yoktur. ORION-001 ve ATLAS-002 aynı kaynaktır: `GatewayCommandEndpointExtensions.cs` 117–154, `Program.cs` 85–122 köprü kaydı yok.
- P07 `b34d1005` köprüyü kaydeder; varsayılan `Enabled=false` iken kabul kapanır ve komut yine gitmez. Foundation CI kırmızıdır. İki taraf da bunu `main` düzeltmesi saymaz.
- `main` ürün host’u çoklu araç döngüsü çalıştırmaz. ORION-003: `VehicleFleetAgent` mesaj üretir, göndermez (`VehicleFleetAgent.cs` 16–18); Runtime içinde `new VehicleFleetAgent` ve `--fleet-node` yoktur. ATLAS bunu filo kabulü diye yazmamıştı; kaynak ORION’u doğrular.
- Gateway durumu tek araçtır. ORION-005: `GatewayStateStore.cs` 18–22, varsayılan kimlik `hydronom-main`. ATLAS Gateway’i tek telemetri akışı olarak görmüştü.
- Canlı HydroLink yolu Runtime ile kendi `hydrust-host` çocuğu arasındaki stdio’dur; araçlar arası taşıma değildir. ATLAS-004. Blue Horizon araçlar arası iletişimi ayrı `FleetChannel` ile yapar; bu yol `main`’de yoktur.
- 10+ araç ölçeği ölçülmemiştir. ORION Bölüm 8 ve ATLAS BÖLÜM 20 soru 13 aynı yöndedir.
- HydRust host testi gömülü doğrulama değildir. İki taraf da adaptör olmadığını söyler (ATLAS-001).

---

### 3. Çelişkiler ve kodun çözümü

#### 3.1 `hydrust-host` birim testi

ORION, `cargo test` özetinde “hydrust_core birim testleri ve 1 host testi” yazdı. ATLAS, `hydrust-host` için 0 birim testi yazdı.

**Kod çözümü:** ATLAS doğrudur. `cargo test --workspace -- --list` çıktısında `hydrust-host` için `0 tests` vardır. Host crate’inde `#[test]` yoktur. ORION’un “1 host testi” cümlesi yanlıştır. Çekirdek testlerinin geçmesi host gözetimini kanıtlamaz.

#### 3.2 Gateway port varsayılanının önemi

ORION-021 sınıf varsayılanı `5060`’ı P2 sayar. ATLAS-022 aynı satırı P3 sayar.

**Kod çözümü:** `RuntimeTcpOptions.cs` 18 varsayılanı `5060`’tır. `appsettings.json` 4 portu `5055` yapar. Varsayılan dağıtımda sınıf varsayılanı ezilir. Kusur gerçektir; varsayılan yolda ulaşılmaz. ATLAS-022 P3 kalibrasyonu bu yola daha uygundur. ORION-021’in P2’si, yapılandırma düşünce gözlemin komut portuna gitmesini ürün yolu gibi okur. Çoklu araç sorusunda asıl bağ, tek istemci ve tek porttur; 5060/5055 ayrımı ikinci sıradadır.

#### 3.3 Gateway hazırlık seviyesi

ORION Gateway’i R4, ATLAS R3 yazar.

**Kod çözümü:** İki gözlem de doğrudur; seviye ölçütü farklıdır. Telemetri, WebSocket, RBAC ve denetim host’ta çalışır. Komut Runtime’a gitmez ve durum tek araçtır (`GatewayStateStore.cs` 18–22, `RuntimeTcpClientService.cs` 43–72, `RuntimeIngressHostedService.cs` 99–100). Çoklu araç izleme için Gateway R4 sayılamaz. Bu çapraz denetim ORION’un R4’ünü filo sorusu için düşürür; ATLAS R3 bu soruya daha yakındır.

#### 3.4 ATLAS’ın 16 bayt kimlik cümlesi

ATLAS-013, mevcut profil kimliklerinin 16 karakter öneklerinin çakışmadığını yazdı. Bu, aile başına tek araç için doğrudur.

**Kod çözümü:** Sekiz `main` profilinin önekleri ayrıdır. Ölçümde HydRust günlüğü bunu gösterdi: `mavera-usv-2026` 15 karakter, kesilmedi; `hydronom-uuv-main` `hydronom-uuv-mai` oldu; `hydronom-vtol-demirag-01` `hydronom-vtol-de` oldu. Kesme `ToWireVehicleId` içindedir (`HydRustHostProcessExecutor.cs` 91–103) ve tel kimliği `activeTwin.VehicleId`’den gelir (`Program.cs` 420). `ActiveVehicleContext.VehicleId` profil kimliğidir (`ActiveVehicleContext.cs` 33–34). `VehicleDigitalTwinView` aynı profil kimliğini taşır (`VehicleProfileViews.cs` 243–245). Aynı profilin ikinci kopyası aynı 16 baytı üretir. ATLAS-013 tekil aile listesi için ayakta kalır; çoklu araç için eksiktir. Yeni kayıt: OA-002.

#### 3.5 Üç araç ölçümü ile ürün yolu

ORION, Blue Horizon pininde üç Runtime ve üç HydRust gördü. ATLAS, `main` ölçümünde tek Runtime ve tek host gördü.

**Kod çözümü:** İkisi farklı SHA ve farklı host anlatır. `main`’de FleetSim yoktur. Pin’de filo düğümü ağı kapatır (`Program.FleetNode.cs` 35) ve yönetici süreçleri stdio ile sürer (`VehicleProcess.cs` 8–9, 34–35). ATLAS’ın tek araç ölçümü `main` için doğrudur; Blue Horizon’un üç süreç düzenini yalanlamaz. ORION’un üç araç sonucu `main` ürün kabulü değildir (ORION-007).

#### 3.6 ATLAS iddialarının durumu

Bu karşılaştırmada ATLAS’ın kaynakla çelişen bir `main` iddiası çıkmadı. Eksik kalan yer ATLAS-013’ün çoklu kopya durumunu yazmamasıdır. ORION’un host testi sayısı yanlıştır.

---

### 4. Ölçeklenebilirlik

#### 4.1 Süreç yerleşimi

| Yol | Yerleşim | Kanıt |
|---|---|---|
| `main` Runtime | Tek süreç, tek araç, tek profil | `Program.cs`; filo düğümü yok |
| `main` + HydRust | Runtime’ın çocuğu olan bir `hydrust-host` | `Program.cs` 392–432 |
| Blue Horizon pin | Yönetici + araç başına bir Runtime + bir `hydrust-host` | `FleetRun.cs` 86; `VehicleProcess.cs`; pin özeti ORION’da 6 PID |
| Gateway | Tek Runtime TCP istemcisi | `RuntimeIngressHostedService.cs` 99–100; `RuntimeTcpClientService` tek bağlantı |

`main` üzerinde üç aracı yan yana açmak, her Runtime’a ayrı port vermeyi gerektirir. Varsayılan `sensors.json` 5055 ve `control.json` 5060 sabittir. Bu denetim iki Runtime sürecini varsayılan portla yarıştırmadı; aynı porta ikinci dinleyicinin bağlanamadığını ölçtü.

#### 4.2 Kimlik

Blue Horizon kimlikleri kısadır ve ayrıdır: `bh-mavera`, `bh-derun`, `bh-demirag`. `ExecutorId` `hx-` önekiyle 16 karaktere sığar (`Program.FleetNode.cs` 79). `main` aile kimliklerinin bir kısmı 16 karakteri aşar ve HydRust telinde kesilir. Aynı profilin iki örneği, profil kimliği değişmediği sürece aynı tel kimliğini alır. Host el sıkışmasının denetimleri ATLAS-004 kapsamındadır: bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir. İki kopya birbirinin yerine geçebilir.

#### 4.3 Telemetri yayılımı ve eş sınırı

Tek Runtime telemetri sunucusu en çok 16 eş kabul eder (`TcpJsonTransportLimits.cs` 6; `TcpJsonServer.cs` 135–139). Eş başına bekleyen kuyruk 64 çerçeve ve 4 MiB’dir (`TcpEgressPeer.cs` 31–53). Bu sınır bir aracın izleyicileri içindir. Gateway bu eşlerden biridir ve tek araca bağlanır. On Runtime, on ayrı telemetri portu ve Gateway’de on durum yuvası ister. İkisi de `main`’de yoktur.

CommandServer istemci tavanı yoktur (ATLAS-024, `CommandServer.cs` 192–215). Bu, tek süreçte yerel bağlantı sınırıdır; filo ölçeği sağlamaz.

#### 4.4 Komut yolu

`main` Gateway komutu Runtime’a gitmez (ORION-001, ATLAS-002). P07 köprüsü `VehicleId` ile uç seçebilir (`GatewayCommandBridgeOptions.cs` içindeki `MultiVehicleRuntimeCommandBridge`, `ResolveRoute`). Varsayılan kapalıdır ve CI kırmızıdır. Çok araçlı komut yönlendirmesi `main`’de yoktur; P07’de kod vardır, varsayılan kurulumda çalışmaz.

#### 4.5 Blue Horizon kuyrukları ve adım kilidi

Pin `FleetChannel` gönderici kuyruğunu 40 çerçevede tutar; dolunca düşük öncelikli çerçeveyi düşürür (`FleetChannel.cs` 21, 53–59). Bu sınır vardır.

Yönetici her adımda bütün araçlara adım yollar ve `Task.WhenAll` ile yanıt bekler (`FleetRun.cs` 160–165). Yanıt zaman aşımı 60 saniyedir (`VehicleProcess.ReadAsync`). Bir Runtime takılırsa o adım bütün filoyu bekletir. Araç sayısı artınca adım süresi en yavaş sürece bağlanır. ORION tam koşuda adım max yaklaşık 182 ms ölçtü; 50 ms bütçesi tek adımda aşılmıştı. On araçta bu kuyruk ve kilit ölçülmedi.

Filo düğümü `DOTNET_gcServer=0` ve `DOTNET_gcConcurrent=0` yazar (`VehicleProcess.cs` 37–38). Yorum, üç Runtime’ın aynı makineyi paylaştığını söyler. Bu, üç araç için bilinçli bir sınırdır; on araç bütçesi değildir.

#### 4.6 Kaynak büyümesi

Ölçümler bu makinede, kısa ve ayrıdır. ORION sayılarının yerine geçmez.

| Ölçüm | Sonuç |
|---|---|
| 3 `hydrust-host`, her biri 200 adım, paralel | Duvar 85,8 ms. RSS 2 244 608, 2 260 992, 2 211 840 bayt. Toplam 6 717 440 bayt. |
| 3 Runtime süreci, ağ kapalı, HydRust açık, 40 tick, paralel | Duvar 1360 ms. Runtime RSS 78 643 200, 77 758 464, 79 831 040 bayt. Toplam 236 232 704 bayt. HydRust çocuk RSS’i bu toplama dahil değildir. |
| Mavera ve Demirağ HydRust komutu | 40 tick’te 20’şer komut |
| Derun HydRust komutu | 0. Görev `PROFILE_CAPABILITY_MISSING:HorizontalPosition` ile bloklandı. Süreç ve host yine de ayağa kalktı. |
| Tick süresi | Mavera p50 1,053 ms, max 290 ms; Derun p50 0,654 ms, max 424 ms; Demirağ p50 1,238 ms, max 442 ms. İlk tick’ler soğuk başlangıçtır. 40 tick kararlı filo p99’u değildir. |
| Port | `5055` ikinci bağlama `SocketException` |

Tahmin, ölçüm değildir: üç Runtime’ın kısa RSS toplamı yaklaşık 236 MB ise, aynı süreç modelinde on Runtime kaba olarak 0,8 GB Runtime RSS’si ve on `hydrust-host` üretir. HydRust süreçleri küçük kalır. Asıl maliyet Runtime, ikiz ve yönetici adım kilididir. Bu tahmin kart üzerinde doğrulanmadı.

ORION pin ölçümü, yinelenmeden aktarılır: tam koşu `CpuPercent` 52,3, `RuntimeMb` 484,4, adım p95 6,155 ms, p99 20,657 ms, max 181,616 ms, gerçek zaman çarpanı 16,43. Üç araç bu koşuda sığmış görünür. Tek tohumdur. On araç sonucu değildir.

`main` 3 saatlik soak tek araçtır ve başka SHA’dadır (ATLAS-010). Filo bellek eğimi yoktur.

#### 4.7 Üç araç ve on araç

| Soru | `main` | Blue Horizon pin |
|---|---|---|
| 3 araç ayrı süreç | Ürün host’u başlatmaz | Evet, senaryo üç araç; ORION koşusu 6 PID |
| 3 araç ortak Gateway izleme | Hayır, tek yuva | FleetSim Gateway’e bağlı değil |
| 3 araç ayrı HydRust kimliği | Aynı profil kopyasında tel kimliği çakışır | `bh-*` kimlikleri ayrı |
| 10+ araç | Ölçülmedi; port, Gateway ve kimlik modeli yetmez | Ölçülmedi; senaryo 3 araç; kod araç listesini dolaşır, kabul yoktur |

---

### 5. Yeni bulgular

#### OA-001 — `main`’de çoklu Runtime için port ve Gateway yuvası modeli yok

Önem: P2. Varsayılan portun iki süreççe paylaşılamaması tek başına kusur değildir ve portlar yapılandırmadan değiştirilebilir. Asıl eksik, araç başına port ataması ve Gateway’de çoklu araç yuvasının bulunmamasıdır. Bu, ORION-003 ve ORION-005’in iletişim tarafıdır.

`Program.cs` 310 ve 345 varsayılan portları 5055 ve 5060 okur. Sunucular `_startNetworkServers` açıkken başlar (`Program.cs` 317–318, 383–384). Gateway tek porta bağlanır. İkinci bağlama bu ölçümde `SocketException` verdi.

Kabul: iki Runtime ayrı portlarda ayağa kalkmalı; ikinci süreç birincinin portunu isteyince başlamamalı veya açıkça reddedilmeli; Gateway iki kimliği ayrı tutmalı.

#### OA-002 — Aynı profilin iki örneği aynı HydRust tel kimliğini alır

Önem: P2. ATLAS-013 tekil aile önekleri için doğrudur; kopya araç için yetmez.

Tel kimliği profil `VehicleId` değerinden kesilir (`Program.cs` 420; `HydRustHostProcessExecutor.cs` 91–103; `VehicleProfileViews.cs` 245). Ölçümde UUV kimliği `hydronom-uuv-mai` oldu.

Kabul: aynı profilden iki süreç farklı tel kimliği almalı; 16 bayt çakışması el sıkışmada reddedilmeli.

#### OA-003 — Filo adımı en yavaş aracı bekler

Önem: P2, Blue Horizon pin `439a5b51`.

`FleetRun.cs` 160–165 bütün yanıtları bekler. Bir aracın 60 saniyelik zaman aşımı o adımı durdurur. Kilit adım deterministik SIL için makul bir tercihtir; sorun, gerçek zamanlı filo işletimine taşınırsa ve uzun zaman aşımında ortaya çıkar. On araçta bu kilit ölçülmedi.

Kabul: bir Runtime yanıt vermezse diğer araçların adımı ve nötrlemesi ayrı süre bütçesinde kalmalı; filo adım max değeri araç sayısıyla birlikte raporlanmalı.

---

### 6. Öneriler ve kabul ölçütleri

1. `main` ürününe filo eklenmeden önce araç başına port, kimlik ve Gateway yuvası tanımlanmalı. Kabul: 3 Runtime, 3 ayrı telemetri portu, Gateway `/snapshot` içinde 3 ayrı `VehicleId`, ikinci sürecin varsayılan 5055’i çalması engellenmiş.
2. HydRust tel kimliği örnek kimliği olmalı; 16 bayt kesme kalkmalı veya çakışma reddedilmeli. Kabul: aynı profilden iki host farklı `--vehicle-id` ile el sıkışır; aynı 16 bayta düşen iki kimlikten ikincisi reddedilir.
3. Blue Horizon, ürün kabulünden önce 10 araçlık kısa kilit adım koşusu yapmalı. Kabul: 10 Runtime + 10 `hydrust-host`, 600 s, adım p99 ≤ 50 ms, max ≤ 200 ms, kuyruk düşümü raporlu, bir aracın süreci öldürülünce arıza 1 s içinde saptanır ve tanımlı filo davranışı (diğerlerini sürdürme veya güvenli duruş) uygulanır. Bu koşu bu denetimde yapılmadı.
4. Gateway çoklu araç durumu olmadan Web filo sayfası bağlanmamalı (ORION-004, ORION-005). Kabul: iki kimlik varken sayfa iki satır gösterir; tek yuva üzerine yazma olmaz.
5. P07 çoklu komut köprüsü, CI yeşil olmadan ve varsayılan kapalıyken filo komut yolu sayılmamalı. Kabul: köprü açıkken iki `VehicleId` doğru Runtime’a gider; kapalıyken `Accepted=true` dönmez.

---

### 7. Sınırlar

- Blue Horizon tam görevi bu çapraz denetimde yeniden koşulmadı. Üç araç kaynak sayıları ORION ölçümüdür.
- Güncel uç `cf6aa1f7` üzerinde yalnız senaryo araç sayısı ve ağ bayrağı okundu.
- Üç Runtime ölçümü 40 tick ve soğuk başlangıçtır; ağ sunucuları kapalıydı. Kararlı çok araç p99’u değildir.
- Derun bu kısa görevde yatay konum yeteneği olmadığı için HydRust komutu üretmedi. Bu, üç host’un ayağa kalktığını gösterir; üç aracın tahsis yükünü göstermez.
- On araç, uzun soak ve kart üstü ölçüm yapılmadı.
- Gateway canlı POST bu turda ölçülmedi; kod yolu yeniden okundu.
- Çapraz denetim yalnız ORION ve ATLAS çıktıları ile kaynak kod arasındadır. Diğer botların raporları bu hükme katılmadı.


---

## ORION + ATHENA çapraz denetimi — filo öğrenmesi ve tahmini ortak görevi iyileştiriyor mu?

**Soru (BRIEF Bölüm 16):** Filo düzeyindeki öğrenme ve tahmin mekanizmaları ortak görev başarısını gerçekten iyileştiriyor mu?

**Yetki:** Salt okunur. Depoda kod, commit, dal, PR, issue veya yorum değişikliği yapılmadı.

**Tarih:** 29 Aralık 2026

Geliştirici belgeleri ve önceki denetim metinleri bağımsız kanıt sayılmadı. Mekanizmalar ilgili SHA’daki kaynak koddan okundu. Depoda filo öğrenmesi veya ikiz kipini ortak görev başarısıyla karşılaştıran kayıtlı bir kampanya bulunamadı; bu yüzden yeniden hesaplanacak ham filo sonuç tablosu yok. Tek araçlı AC20 ve 135 koşuluk SIL kampanyaları bu sorunun kanıtı değildir ve ayrı tutuldu.

### 1. İncelenen SHA’lar

| Rol | Dal | SHA | Not |
|---|---|---|---|
| Ürün tabanı | `main` | `44c663533402305c7f611c56434aad2d34491bf5` | GitHub `origin/main` bu denetimde aynı. `Hydronom.FleetSim` yok. |
| ORION pini | `development/operation-blue-horizon` | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | ORION’un tam görev koşusu bu SHA. `LearnedModels.cs` yok. Kimlikleme yazılmıyor. |
| ATHENA’nın baktığı ara uç | aynı dal | `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` | ATHENA-025 bu SHA. `LearnedModels.cs` var. Tutulan test, hareket örnekleri yerine tüm örneklerin ilk yüzde 70’i. |
| ORION’un güncel ucu | aynı dal | `d1f5899fb7fe09bdae695431194de557df9b1adf` | ORION raporunun uç SHA’sı. Tutulan test hareket örneklerine bağlanmış. Foundation [run 52537721935](https://github.com/TunahanDso/Hydronom/actions/runs/52537721935) kırmızı; SIL render başarılı. |
| Bu denetimin ucu | aynı dal | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | ORION raporundan sonra ilerledi. İkiz karşılaşma tahmini, kaçınmanın yeni emirde sürmesi ve `backS` ile ayrılış bu SHA’da. SIL render [run 52540585788](https://github.com/TunahanDso/Hydronom/actions/runs/52540585788) başarılı. Foundation [run 52540585705](https://github.com/TunahanDso/Hydronom/actions/runs/52540585705) bu metin yazılırken sürüyordu. |

`main` ilerlemedi. Blue Horizon, ORION’un gördüğü `d1f5899f` ucundan `cf6aa1f7` ucuna ilerledi. Pin bulguları pin SHA’da kalır. Uç farkları kendi SHA’larıyla yazıldı.

### 2. Doğrudan hüküm

**Hayır. Bugünkü kayıtlar, filo düzeyindeki öğrenme veya tahminin ortak görev başarısını iyileştirdiğini göstermiyor.**

Gerekçe, üç ayrı cümlede durur.

1. `main` üzerinde üç araçlı filo süreci yoktur. Ortak görev başarısı `main` ürününde ölçülemez.
2. Blue Horizon pininde ORION’un tohum 1, `Shadow`, `Fixed` koşusu tek görev kaydıdır. Öğrenme kipi ve ikiz kipi o denetimde koşulmadı. Bu denetimde de depoda öğrenmeli veya öngörülü bir filo sonuç dosyası yoktur. Karşılaştırılacak eşlenmiş tohum, etki büyüklüğü ve güven aralığı yoktur.
3. Kod, bazı mekanizmaların kararı değiştirebileceğini gösterir. Kararı değiştirebilmek, ortak görevi iyileştirmek değildir. Tutulan konum hatasının düşmesi de ortak görev başarısı değildir.

Pin `439a5b51` için daha dar bir kod sonucu vardır: varsayılan `Shadow` + `Fixed` koşusunda `--learning` yalnız 0,8 W öğrenme yükü ekler; kimlikleme örneği toplanmaz ve `learning-*.json` yazılmaz. Ölçülen hız ve güç, karara yalnız `--twin PredictiveAdvisory` iken girer. ORION’un pin koşusu bu yüzden öğrenme faydası deneyi değildir.

`d1f5899f` ve `cf6aa1f7` üzerinde `--learning Active`, ikiz `Shadow` olsa bile ölçülen hız ve gücü görev kabulüne, dönüşe ve iz tahminine bağlar. `--models` ile önceki koşunun kabul edilmiş dinamik modeli ikiz yuvarlamasına girer. Adaptif kontrol kazancı filo düğümünde varsayılan olarak kapalıdır. Bu bağların ortak görevi değiştirdiği canlı bir ablasyonla ölçülmedi.

### 3. Mekanizma tablosu

SHA sütunu, satırın okunduğu ağaçtır. “Kararı değiştirir” kod yoludur; ölçülmüş görev farkı değildir.

| Mekanizma | Gerçekte ne hesaplar | Filo yolunda çağrılır mı | Girdi | Kararı değiştirir mi | Kayıtlı deney | SHA ve satır |
|---|---|---|---|---|---|---|
| `main` filo öğrenmesi | Yok. `FleetSim`, `--fleet-node` ve `LearnedModels` `main` ağacında yok. | Hayır | — | Hayır | Yok | `main` `44c66353` |
| Çevrimiçi hız ve güç | Son enerji hesabı farkından güç, kestirim hızından hız. 120 s bellekli üstel ortalama. | Evet, her kipte `LearnRates` | Hız: kestirim. Güç: `SilEnergyMeter` kuvvet/tork toplamı ve sabit yükler. Batarya sensörü değil. | Pin: yalnız `TwinActs`. `d1f5899f` ve uç: `TwinActs` veya `LearningMode == Active`. | Yok | Pin `FleetVehicleAgent.cs` 146–153, 341, 840. Uç 163–171, 117, 360, 970. `VehicleEnergyModel.cs` 24–36. `Program.SilRoute.cs` 398–415. |
| Görev kabulü `Judge` | Gidiş + dönüş enerjisi ve süre. Rezervin altına düşerse ret. | Evet | Kestirim konumu; enerji hesabı; `RatesAct` ise ölçülen hız/güç. | Evet, ret filo görevini başka araca bırakabilir. İstasyon `cruise`/`watts` okumaz. | Yok | Uç `FleetVehicleAgent.cs` 345–362. `CooperativeOperation.cs` içinde `cruise`/`watts` yok. |
| Dönüş koruması `Guard` | Eve dönüş tahmini rezervi yerse görevi bırakıp döner. | Evet | Aynı enerji modeli. | Evet, yerel `ENERGY_RETURN`. | Yok | Uç 967–978. Pin 837–847, ölçülen değer yalnız `TwinActs`. |
| İz ve kalp atışı | İz, ölçülen veya nominal hızla ileri sarılır. Kalp atışı `cruise`, `watts`, uçta `backS` taşır. | Evet | Kestirim pozu ve hız. | İz, kaçınma ve ayrılış süresine girer. İstasyon tahsisi mesafeye bakar. | Yok | Uç 269–292. İstasyon `Assign` 451–458. |
| Ayrılış `MustLeave` | `backS` yoksa ayrılmaz. Varsa şimdi + 1,25×dönüş + 90 s, bitiş sınırını aşıyorsa geri çağırır. | Yalnız `cf6aa1f7` | Aracın kendi `backS` tahmini. Eksik anahtar 0 yazılmaz; önceki değer kalır. | Evet, istasyon geri çağrısı ve eve dönüş. | Yok | Uç `CooperativeOperation.cs` 180, 342, 545, 568. Kalp atışı `FleetVehicleAgent.cs` 273. Pin ve `d1f5899f` kalp atışında `backS` yok. |
| Dinamik kimlikleme | Görev bitince kestirim + HydRust itkisinden model uydurur. Kabul: tutulan pencerede konum RMSE profil modelinden küçük. | Pin: hayır. `1aed6b47` ve sonrası: `Passive`/`Active`. | Kestirim pozu, hız vektörü, HydRust itki. Yorum: simülasyon gerçeği girmez. | Aynı koşuyu değiştirmez. Sonraki koşu `--models` ile yükler. | Kayıt dosyası depoda yok. | Uç `Program.FleetNode.cs` 51, 240, 279–348. `1aed6b47` bölmesi tüm örneklerin yüzde 70’i, satır 304. |
| `LearnedModels.AddTo` | `Accepted` kaydın kütle, eylemsizlik ve sürüklemesini `ActiveDigitalTwin:LearnedModel:*` yapar. | `1aed6b47`, `d1f5899f`, `cf6aa1f7`. `--learning Active` şart. | Önceki koşu klasörü. Tohum, senaryo ve özet denetimi yok. | Model, ikiz yuvarlamasına girer. | Yok | `LearnedModels.cs` 9–28. `Program.cs` 51–54. Kimlik uyuşmazlığı `Program.SilReserve.cs` 158–164. Özet yoksa hesaplanan özet kabul edilir, 197. |
| Araç ikizi `EvaluateSilReserve` | Kestirimden aday yuvarlar. `Shadow` referansı bırakır. `PredictiveAdvisory` hızı 0,55 ile çarpabilir veya `HoldPosition` yazabilir. | Evet, filo düğümü `RuntimeAutonomyHost` kullanır. | Kabul edilmiş kestirim. `DecisionTruthReadCount != 0` ise atlanır. Enerji, canlı hesap `RemainingWh`. | Yalnız öngörülü kip niyeti değiştirir. | Filo ablasyonu yok. | Uç `Program.cs` 854. `Program.SilReserve.cs` 397–403, 515–551. Filo ayarı eco cruise açık, 79. Adaptif kazanç varsayılanı kapalı, 60. |
| Beş saniyelik ikiz hatası | Önceki tahmin ile sonraki kestirim arasındaki mesafe. | `Shadow` ve `PredictiveAdvisory` | Kestirim. Özet `MeanTwinErrorM` budur. | Hayır. Rapor alanıdır. | ORION pin koşusunda tahmin hatası kampanyası yok. | Uç `Program.FleetNode.cs` 257–274. `FleetRun.cs` 314, 468. |
| Karşılaşma tahmini `Foresee` | Kalan rotayı ölçülen hızla 60 s ileri sarar; yavaşlayınca açıklık artıyorsa tempo önerir. | Yalnız `cf6aa1f7`. `TwinComputes` iken hesaplar. | Kestirim, eş izleri, ölçülen hız. | Hız sınırı yalnız `TwinActs` iken. Birim test bunu doğrular; canlı görev değil. | Yok | Uç `FleetVehicleAgent.cs` 809–856. Test `CooperationTests.cs` 388–402. |
| Kaçınma `Evade` | 25 s ufukta yakın geçişi kestirim ve eş izinden görür, yana kaçar. | Evet, üç SHA’da. Uçta yeni emir kaçınmayı bitirmez. | Kestirim ve duyulan iz. İkiz kipi şart değil. | Evet, hareket. Öğrenme kolu değil. | ORION pininde çarpışma 0, tek tohum. | Uç 707–795. |
| Başarı sınıfı | Çarpışma gerçek gövdeden. Bitmiş operasyonda istasyon hükmü. `Sites.Correct` sınıfa girmez. | Evet | Hakem tablosu özette durur. | `MissionCompleted` bağımsız doğruluk değildir. | ORION pin tohum 1: 10/10 doğru, kapı yine tabloyu okumaz. | Pin `FleetRun.cs` 410–416. Uç 435–441, özet 476. |

### 4. Örtüşmeler ve uyuşmalar

- ORION ve ATHENA, öğrenme faydasının ölçülmediğinde birleşir. ORION Bölüm 11 madde 7: FleetSim `--learning` vardır, denetim `Fixed` koştu, fayda ölçülmedi. ATHENA, Blue Horizon için fayda ölçülmediğini yazar. Bu çapraz okuma aynı boşluğu kaynakta doğrular.
- ORION-002 durur. Pin `Classify` 410–416, `d1f5899f` 431–437, uç `cf6aa1f7` 435–441 `Sites.Correct` okumaz. Özet satırı “istasyon kaçırdığını bilemez; bu sonuç yanında durur ve onu değiştirmez” der (`FleetRun.cs` 476). Ortak başarı, öğrenme ablasyonunda da bu kapıya bağlanırsa yanlış iyimser olur.
- ORION’un pin koşusunda `DecisionTruthReadCount = 0` ile filo kimlikleme örneklerinin kestirimden alınması aynı yöndedir. `Observe` kabul edilmiş durum deposunu ve HydRust itkisini yazar (`Program.FleetNode.cs` 279–292).
- ATHENA’nın tek araç hükmü burada da geçerlidir: tahmin hatasının düşmesi görev başarısı değildir. Filo kimliklemesi kabulü tam olarak tutulan konum RMSE’sine bağlar (`Learn`, uç 333–335).
- ORION, pin hazırlığını R4’te tutar çünkü tekrarlı kampanya yoktur. Öğrenme sorusu için bu sınır daha da dardır: tek tohum, tek kip.
- İyi ayrım korunmalı: filo düğümü `EstimatedOnly` ve dış poz yazımını kapatır (`Program.FleetNode.cs` 70–72). Gözlem kimliği paylaşımda korunur. Çarpışma skoru gerçek gövdeden gelir.

### 5. Çelişkiler ve kaynağın çözümü

**ATHENA-025 sığ kaldı.** Bulgu, `1aed6b47` üzerinde dosya adına bakıp “öğrenilmiş oranlar ortak göreve bağlanabilir, fayda ölçülmedi” der. Kaynak daha kesin konuşur.

- Pin `439a5b51` ATHENA’nın baktığı SHA değildir. Pinde `LearnedModels.cs` yoktur. `Program.FleetNode.cs` kimlikleme yazmaz. `--learning Passive` veya `Active` yalnız `_learning += 0.8 W` ekler (pin 225). Ölçülen oran karara yalnız öngörülü ikizde girer.
- `1aed6b47` kimliklemeyi ekler. Tutulan bölme tüm örneklerin ilk yüzde 70’idir (o SHA, `Program.FleetNode.cs` 304). Araç işini erken bitirip beklerse test penceresi duruş olabilir.
- `d1f5899f` bölmeyi hareket örneklerine çeker (aynı dosya, uçta 306–308). ATHENA-025 bu düzeltmeyi görmedi; SHA’sı eskidir.
- `cf6aa1f7` karşılaşma temposunu ve `backS` ayrılışını ekler. ATHENA-025 ve ORION uç notu bu SHA’yı kapsamaz.

ATHENA-025 “fayda ölçülmedi” cümlesinde haklıdır. “Dosyalara dokunuyor” cümlesi mekanizma kanıtı değildir. Bulgu, aşağıdaki XO kayıtlarıyla değiştirilmelidir. Durum `Unverified` kalmamalı; kod okuması E1’dir, fayda iddiası ise kanıtsızdır.

**ORION “öğrenme kipi var, fayda ölçülmedi” ile pin kodu.** Çelişki yoktur. ORION pin SHA’da koştu. O SHA’da öğrenme kipinin karar etkisi, kimlikleme olmadığı için, öngörülü ikiz kapalıyken karar yoluna girmez. ORION metni bunu ayırmaz. Düzeltme: pin `--learning` karar ablasyonu değildir; yük muhasebesidir.

**ORION “ikiz kip Shadow, tahmin hatası kampanyası yapılmadı”.** Kodla uyumludur. Varsayılan ikiz `Shadow`’dur (`Program.cs` 45). `Shadow` yuvarlar, niyeti değiştirmez (`Program.SilReserve.cs` 515–535). Beş saniyelik hata kestirim ile tahmin arasındadır. Bu hata ortak görev başarısı değildir.

**Karar gerçeği okuması sıfır ile enerji öğrenmesi.** Çelişki kısmi ve kaynak çözer. Konum kararı kestirimdendir. `LearnRates` hızı kestirim hız vektöründen alır (`FleetBody.Velocity`, `Program.FleetNode.cs` 148). Güç ise `SilEnergyMeter` ile adım kuvvet ve torkundan kurulur (`Program.SilRoute.cs` 408–410; çağrı `Program.FleetNode.cs` 235). `RemainingWh` bu hesaptan ve sabit yüklerden düşer (uç 153). `DecisionTruthReadCount = 0` bu enerji hesabını kapsamaz. Enerji reddi ve dönüş, sensör bataryası yerine bu hesaba dayanır.

**İstasyon tahsisi öğrenilmiş hızı kullanır mı?** Kalp atışı `cruise` ve `watts` yazar. `CooperativeOperation` bu iki alanı okumaz. Tahsis yetenek ve mesafedir (`Assign` 451–458). Öğrenilmiş oran, aracın kendi reddine, dönüşüne, izine ve uçta ayrılış süresine girer. “Filo öğrenmesi istasyon skorunu iyileştirir” cümlesi kaynakta yoktur.

**Birim test ortak görev kanıtı mıdır?** `Twin_sees_a_meeting_far_ahead_and_only_the_predictive_mode_slows_down` sahte gövde üzerinde, öngörülü kipin hızı kestiğini ve gölge kipin kesmediğini gösterir. Üç süreçli görev, saha doğruluğu ve tohum tekrarı bu testte yoktur. Yeşil birim test fayda kanıtı değildir.

### 6. İstatistik

Depoda Blue Horizon için `summary.json`, öğrenme kaydı veya kip karşılaştırması yoktur. Kampanya klasöründeki JSON dosyaları olay listesidir; `nominal.json` boş dizidir. Koşulmuş sonuç değildir.

Bu yüzden:

- örneklem yok;
- eşlenmiş tohum yok;
- etki büyüklüğü ve güven aralığı yok;
- başarısız koşu paydası yok;
- öğrenme kaydının aynı tohumda yeniden kullanılıp kullanılmadığı kayıtla denetlenemiyor.

ORION’un pin tohum 1 tam koşusu (3255 s, `MissionCompleted`, 10/10 `Correct`) tek E4 gözlemidir. Öğrenme veya öngörülü ikiz kolu yoktur. ATHENA’nın AC20 450 hücresi ve v2 135 koşusu tek araç kampanyasıdır; filo sorusuna taşınmaz. AC20’de Active kolun fazla enerjisi öğrenme yüküdür; filo Active kolu ayrıca 0,8 W ekler. Bu iki muhasebe karıştırılmamalıdır.

Tutulan RMSE kabulü, aynı koşunun sonraki hareket pencereleridir. Bağımsız tohum değildir. Model bir sonraki koşuya taşınırsa, değerlendirme tohumu eğitim tohumundan ayrılmalıdır. `LearnedModels` bunu zorunlu kılmaz.

### 7. Yeni bulgular

| ID | Önem | Kanıt | SHA | Bulgu |
|---|---|---|---|---|
| XO-001 | P1 | E1 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | Filo öğrenmesi ve ikiz kipi için ortak görev başarısını karşılaştıran kayıtlı deney yok. Fayda iddiası kurulamaz. |
| XO-002 | P1 | E1 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | `Classify` hâlâ `Sites.Correct` okumaz. Öğrenme ablasyonu `MissionCompleted` ile puanlanırsa başarı şişer. ORION-002 uçta durur. Pin karşılığı `439a5b51` `FleetRun.cs` 410–416. |
| XO-003 | P2 | E1 | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | Pin öğrenme kipi kimlikleme yapmaz. `Passive`/`Active` 0,8 W ekler. Karar etkisi, ölçülen oranlar için, yalnız öngörülü ikizdedir. |
| XO-004 | P2 | E1 | `d1f5899fb7fe09bdae695431194de557df9b1adf` | Model kabulü aynı koşunun tutulan hareket RMSE’sidir. Kabul edilen model o koşunun kararını değiştirmez. Sonraki koşuya `--models` ile girer. RMSE düşüşü görev başarısı değildir. `1aed6b47` aynı kabulü duruş örnekleriyle böler. |
| XO-005 | P2 | E1 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | `LearnedModels` yalnız `Accepted` bakar. Tohum, senaryo, koşu kimliği ve beklenen özet zorunlu değildir. Eğitim tohumu değerlendirme tohumuna sızabilir. |
| XO-006 | P2 | E1 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | Hız öğrenmesi kestirimdendir. Güç ve kalan enerji, kuvvet toplamı ve sabit yük hesabıdır. Karar gerçeği sayacı bu hesabı kapsamaz. |
| XO-007 | P2 | E1 | `d1f5899fb7fe09bdae695431194de557df9b1adf` | `Active`, ikiz `Shadow` iken bile ölçülen hız ve gücü `Judge`, `Guard`, iz ve kalp atışına bağlar. Dinamik model ise ayrı `--models` yoludur. İki etki tek kol adında birleşir. Uç `cf6aa1f7` aynı `LearnedRatesAct` kuralını korur. |
| XO-008 | P2 | E1 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | Öngörülü ikiz niyeti `eco_cruise` veya `HoldPosition` yapabilir. `Foresee` yalnız bu kipte hızı keser. Gölge hesaplar, kesmez. Canlı filo görevinde bu müdahalenin saha doğruluğuna etkisi ölçülmedi. |
| XO-009 | P3 | E1 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | İstasyon `backS` ile ayrılışı aracın kendi tahminine bağlar. Pin ve `d1f5899f` bu alanı taşımaz. Tahmin ölçülen hızı kullanıyorsa ayrılış anı öğrenme koluna bağlıdır. Görev süresi etkisi ölçülmedi. |
| XO-010 | P3 | E3 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | Filo birim testleri öğrenme ablasyonu içermez. Bu denetimde canlı olmayan 38 test geçti. İki canlı süreç testi, `hydrust-host` bu izole ağaçta derli olmadığı için koşulmadı. |

### 8. ORION ve ATHENA için düzeltmeler

**ATHENA-025.** Metin envanter notu olarak kalsın, mekanizma hükmü olarak kullanılmasın. Yerine: pin öğrenme bayrağı kimlikleme yapmaz; `1aed6b47` kimliklemeyi ekler ve tutulan bölmesi tüm örneklerdedir; `d1f5899f` bölmeyi harekete çeker; `cf6aa1f7` karşılaşma temposu ve `backS` ekler. Hiçbir SHA’da ortak görev faydası ölçülmedi. Önem P3 envanter olarak kalabilir; fayda sorusu XO-001’e bağlanmalıdır. Kanıt düzeyi E1 yapılmalıdır. SHA, iddianın ait olduğu ağaç olarak ayrı yazılmalıdır.

**ATHENA devam notu.** “Blue Horizon `1aed6b47` değişmiş olabilir” gerçekleşti. Güncel uç `cf6aa1f7`’dir.

**ORION Bölüm 11 madde 7.** “Fayda ölçülmedi” kalsın. Ek: pin SHA’da `--learning` kimlikleme üretmez. Fayda deneyi, kimliklemenin bulunduğu uçta, ayrı kollarla yapılmalıdır.

**ORION-002 ve ORION-A13.** Uç `d1f5899f` için yazılan hüküm `cf6aa1f7` üzerinde de geçerlidir. `Classify` 435–441.

**ORION hazırlık R4.** Filo koordinasyonu için gerekçe durur. Öğrenme ve öngörülü ikiz için R4 verilmemelidir; tekrarlı, eşlenmiş, bağımsız saha tablolu kampanya yoktur.

**ORION Blue Horizon Bölüm 6.** “Başka tohum, öğrenme kipi ve ikiz kipi koşulmadı” doğrudur ve bu çapraz denetimde de kapanmadı.

### 9. Önerilen filo ablasyon deneyi

Amaç: öğrenme ve tahminin ortak görev başarısını değiştirip değiştirmediğini, tahmin hatasından ayrı ölçmek.

Ön kayıt:

- SHA: deney anındaki uç, tam özetiyle.
- Senaryo: `operation_blue_horizon_v1` ve ayrıca `campaign/energy-actuator` ile `campaign/hard-environment`. Koşullar ayrı tabloda kalır.
- Tohumlar: en az 10, önceden yazılı. Eğitim tohumları değerlendirme tohumlarından ayrı.
- Birincil uç: bağımsız saha tablosu. Bütün mevcut sahalar `Correct`, hayalet aday yok, çarpışma yok, süre 1800–3600 s. `MissionCompleted` yalnız yan sütun.
- İkincil: süre, filo Wh, öğrenme Wh, ikiz Wh, ret sayısı, `ENERGY_RETURN`, çarpışma, en küçük araç aralığı. `MeanTwinErrorM` ve tutulan RMSE ayrı tabloda; birincil uç değildir.
- Başarısız ve zaman aşımı koşuları paydada kalır.

Kollar, aynı tohumda eşlenir:

| Kol | İkiz | Öğrenme | Model |
|---|---|---|---|
| A | Shadow | Fixed | yok |
| B | Shadow | Passive | yok |
| C | Shadow | Active | yok |
| D | PredictiveAdvisory | Fixed | yok |
| E | PredictiveAdvisory | Active | yok |
| F | PredictiveAdvisory | Active | önceki ayrı tohumda kabul edilmiş model |

B ile A, kimlikleme yükünü ayırır. C ile B, ölçülen hız ve gücün karar etkisini ayırır. D ile A, öngörülü ikizin etkisini ayırır. F ile E, taşınan dinamik modelin etkisini ayırır. F kolunda model, o tohumun kendi kaydından yüklenmez.

İstatistik: tohum başına eşlenmiş fark. Birincil uç ikili ise McNemar; süre ve enerji için iki yönlü Wilcoxon. Aile değil, önceden yazılmış kol çiftleri üzerinde Holm. n = 10 için tek tohum farkı başarı sayılmaz. Güven aralığı farkla birlikte yazılır.

Kabul cümlesi önceden yazılır: bir kol, birincil uçta A’dan önceden seçilmiş eşikte iyi değilse “ortak görevi iyileştirir” denmez. RMSE düşüşü bu cümleyi değiştirmez.

Bu deney bu denetimde koşulmadı.

### 10. Öncelikli işler

1. Başarı kapısını bağımsız saha tablosuna bağlamak. Öğrenme karşılaştırması bundan önce `MissionCompleted` ile yapılmamalıdır.
2. Yukarıdaki ablasyonu, kimliklemenin bulunduğu uçta, ayrı eğitim ve değerlendirme tohumlarıyla koşmak.
3. `LearnedModels` yüklemesine tohum, senaryo, koşu kimliği ve model özeti zorunluluğu koymak. Değerlendirme koşusu kendi eğitim kaydını yüklememelidir.
4. `Active` kolunu ikiye ayırmak: ölçülen hız/güç kararı ve taşınan dinamik model. Rapor ikisini ayrı yazmalıdır.
5. Enerji kararının girdisini açık yazmak: hesap mı, batarya ölçümü mü. Karar gerçeği sayacı enerji hesabını kapsıyorsa bu ayrıca gösterilmelidir.
6. Pin kabulünü sonraki SHA’lara taşımadan kapatmamak. `cf6aa1f7` Foundation sonucu bu metinde henüz yoktur.

### 11. Sınırlar

- Tam filo görevi bu denetimde yeniden koşulmadı. ORION’un pin ölçümleri kendi raporunun E4 kaydıdır; ham `summary.json` depoda olmadığı için burada yeniden hesaplanmadı.
- Canlı `LiveFleetTests` koşulmadı. Koşulanlar, `cf6aa1f7` ağacının izole kopyasında, canlı süreç testleri dışındaki 38 FleetSim testidir; 38 geçti.
- Foundation sonucu `cf6aa1f7` için bu metin yazılırken açıktı. `d1f5899f` Foundation kırmızısı ORION kaydıdır ve bu denetimde günlük yeniden okunmadı.
- Fizik katsayılarının doğruluğu bu sorunun dışındadır.
- `main` tek araç ikiz bulguları ATHENA raporunda durur; filo faydasına çevrilmedi.
- Uç `cf6aa1f7` Foundation’ı bitmeden dalın birleşmeye hazır olduğu söylenemez.

### 12. Kısa kapanış

Filo yolu, kestirimle karar veren üç süreçli bir ortak görev kurar. Öğrenme ve tahmin bu yolda bazı kararları değiştirebilecek kadar bağlanmıştır. Ortak görevi iyileştirdiklerini gösteren eşlenmiş, bağımsız ve tekrarlı bir kayıt yoktur. Tahmin hatası bu boşluğun yerine geçmez.
