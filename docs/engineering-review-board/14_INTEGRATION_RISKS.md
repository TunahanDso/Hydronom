# 14 — PR Entegrasyon Riskleri ve Operation Blue Horizon

> **Durum: NİHAİ.** ORION'un özgün PR ve Blue Horizon raporları ile ORION+ATLAS ve ORION+ATHENA (`cf6aa1f7`) çapraz denetim özetleri birleştirilmiştir.

> **Herkese açık depo:** TunahanDso/Hydronom herkese açıktır. Güvenlik bulguları ATLAS-004, ATLAS-007, ATLAS-008, ATLAS-009, ATLAS-016, ATLAS-020 bu paketten çıkarılmıştır; kimlik ve önem korunur, ayrıntı koordinatörden özel olarak alınabilir.

## Çapraz Denetim Güncellemesi (`cf6aa1f7` ve Ölçekleme)

- **ORION+ATHENA (`cf6aa1f7`):** `ORION-002` (P0) güncel Blue Horizon ucunda hâlâ açıktır (`FleetRun.Classify` `Sites.Correct` okumaz). Filo öğrenmesi veya öngörülü ikizin ortak görevi iyileştirdiğine dair kayıtlı ablasyon yoktur (`XO-001`, P1). `LearnedModels` yüklemesi tohum/senaryo/özet zorunlu kılmaz (`XO-005`, P2).
- **ORION+ATLAS (10+ araç ölçekleme):** `main` tek araçlıdır (sabit 5055/5060 portları, Gateway tek yuva — `OA-001`), aynı profilin iki kopyası aynı HydRust tel kimliğini alır (`OA-002`), Blue Horizon filo adımı en yavaş aracı senkron bekler (`OA-003`, 60 s zaman aşımı).

---

## ORION — Açık PR ve entegrasyon riskleri

Salt okunur inceleme. Birleştirme, yorum, dal itme yapılmadı. Çakışmalar `git merge-tree --write-tree` ile hesaplandı; sonuç depoya yazılmadı.
Ana taban: `main` @ `44c663533402305c7f611c56434aad2d34491bf5`. Bu SHA inceleme sırasında değişmedi.
Çapraz doğrulama yapılmadı. ATLAS-002 ve ARGUS-002 iddiaları yalnız ilgili SHA üzerinde yeniden okundu.

### 1. İncelenen SHA’lar

| Nesne | Snapshot SHA | Güncel SHA | Kayma |
|---|---|---|---|
| main | 44c663533402305c7f611c56434aad2d34491bf5 | aynı | yok |
| PR #39 baş | 937188a8841b11be74faf2e54079f44f4dc54056 | aynı | yok |
| PR #38 baş | ba5f3f65a4e2b669a4fbbd0239f3ca01e28236b0 | aynı | yok |
| PR #37 baş | 7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454 | 97fb922dcc78747843091080139427230ba0ac6e | evet |
| PR #36 baş | bb94d40caeb6d7ea8325bbf64940d77176e6023b | aynı | yok |
| PR #35 baş | ba187efc9f6ec05c9e7a2fe53c7cd3a93f640768 | aynı | yok |
| PR #31 baş | b495278a44e22a3ae33dd83c891444f5c1ceb243 | aynı | yok |
| PR #31 taban studio-viz | 96a8187b228a7e922a84a2e51419ab75e24be246 | aynı | yok |
| PR #30 baş | 9f10f5d7c37bab5c0055ddc9716bd2df0de039fe | aynı | yok |
| PR #29 baş | e3185e854666b4ac58313c655629cdb38a835d6f | aynı | yok |
| PR #25 baş | 95f4b76ecfb4211fcf75eabf9423dcd91e32d429 | aynı | yok |
| intelligence-lab | 874418921c0aecd5ef7512282a20e8c844541e40 | aynı | yok |
| system-resilience | a78919f0c86c060f002935e19383f25b34c594fb | aynı | yok |
| Blue Horizon pin | 439a5b5152a110cc6767ee3f1caf8e8c30c697ab | uç d1f5899fb7fe09bdae695431194de557df9b1adf | evet |
| autonomy-integration | 9b0e57db9d7653e96489bd9ff6fd4b9e1b5599a0 | aynı | yok |
| system-integrity-p07 | b34d100593a2a4426144cb5c77c9fac0241d3734 | aynı | yok |
| integration/hydronom-p03-p04-20261229 | 2807fe76f8ecd0d5442d935e3def5a540c98964b | aynı | yok |

PR #37 kayması tek commit: `97fb922d` “hydrust-host: read the pipe on its own thread…”. Değişen dosya `src/Hydronom.Runtime/Execution/HydRustHostProcessExecutor.cs` (+29/−8). SilSession varış kuralı bu commit’te değişmedi.

Blue Horizon ucu `d1f5899f`. Pin’den sonraki commitler: `3676b915` testler, `e0731c1a` aktüatör sağlığı, `1aed6b47` kaçınma ve kampanya, `eae4863e` HydRust boru iş parçacığı, `d1f5899f` öğrenme ayrımı.

### 2. Yığın, taban ve main’e göre konum

| PR | Taban | Yığın | main birleşme tabanı | main’e göre ileri / geri | main ile metin birleşimi |
|---|---|---|---|---|---|
| #39 | main | tek | 44c66353 | 3 / 0 | temiz |
| #36 | main | P04 kökü | 44c66353 | 9 / 0 | temiz |
| #38 | simulation-engine-p04 | #36 üstü | 44c66353 | 13 / 0 | kendi tabanıyla temiz; main ile de temiz |
| #37 | main | tek, taslak | 44c66353 | pin 9 / 0; uç 10 / 0 | pin ve uç main ile temiz |
| #35 | main | tek | 44c66353 | 2 / 0 | temiz |
| #31 | studio-viz | studio-viz üstü | b495278a (baş, main’in atası) | 0 / 39 | main ile temiz; studio-viz ile temiz |
| #25 | intelligence-lab | lab üstü, taslak | 95f4b76e (baş, main’in atası) | 0 / 70 | kendi tabanıyla temiz; main ile temiz |
| #30 | intelligence-models | #25 üstü, taslak | 9f10f5d7 (baş, main’in atası) | 0 / 65 | kendi tabanıyla temiz; main ile temiz |
| #29 | system-resilience | resilience üstü | ed19617e | 2 / 73 | kendi tabanıyla temiz; main ile temiz |

“İleri 0” şu anlama gelir: PR başı zaten `main` geçmişindedir. Açık PR, içeriğin `main`’de olmadığı anlamına gelmez. #31, #25 ve #30 için Studio veya Intelligence içeriği `main`’e daha önce girmiştir. Açık kalmaları, taban dallarının `main`’in gerisinde durmasıdır.

`development/studio-viz` ve `development/autonomy-integration` `main`’in atasıdır. `integration/hydronom-p03-p04-20261229` `main`’in bir commit gerisindedir; `main` bu dalın üstüne #34 birleşimini eklemiştir.

### 3. PR’lar arası metin çakışması

Temiz birleşen çiftler: #36+#39, #37+#39, #35+#36, #35+#37, #35+#39, #31+#37, Blue Horizon ucu+#36, Blue Horizon ucu+#37, P07+main, Blue Horizon+main.

Çakışan çiftler:

| Çift | Dosya | Etki |
|---|---|---|
| #36 bb94d40c + #37 97fb922d | `src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs` | P04 ile otonomi paketi art arda alınamaz |
| #38 ba5f3f65 + #37 97fb922d | aynı SilReserve dosyası | #38, #36’nın üstünde olduğu için aynı çakışmayı taşır |
| #29 e3185e85 + #35 ba187efc | Resilience `DEVELOPMENT_STATUS.md`, `AcceptanceCorrectionRegressionTests.cs`, `fault_coverage_matrix.csv`, `fault_coverage_matrix.json` | iki laboratuvar PR’ı birlikte alınamaz |
| P07 b34d1005 + #37 97fb922d | `src/Hydronom.Runtime/CommandServer.cs` | bütünlük dalı ile otonomi paketi çakışır |
| P07 b34d1005 + Blue Horizon d1f5899f | `CommandServer.cs` | filo dalı ile bütünlük dalı çakışır |

#36 ile #37 ayrıca şu dosyalara birlikte dokunur, metin birleşimi bunlarda otomatik geçti: `AerialFlightPhysics.cs`, `RuntimeAutonomyHost.cs`, `Program.cs`, `Program.SilReserve.cs`. Otomatik geçiş, davranışın birlikte doğru kaldığını göstermez.

### 4. PR bazında risk

#### #31 Studio package 03 — derin bakış

Baş `b495278a`, taban `studio-viz` `96a8187b`. Baş kaymadı. PR 18 commit, tabana göre 110 dosya, +8993/−375.

Studio ve Studio.Client ağaçları `main` ile aynıdır. PR başı `main`’in atasıdır. `main`’e bu PR’ı birleştirmek Studio dosyalarını değiştirmez.

Asıl risk Core’dadır. `studio-viz` ve PR başında `AdvancedTaskManager.Helpers.cs` son nokta ayrımı yoktur. `main` 44c66353 aynı dosyada 132–133 satırlarında son noktayı hız şişirmesinden çıkarır. PR dalında çalışmak eski kuralı kullanır. ORION-013 yalnız bu PR ve tabanı içindir; `main` düzeltmesi durur.

PR, tabanına göre Studio dışında sözleşme, `Program.SilRoute.cs`, lisans betikleri ve kabul testleri değiştirir. `Program.SilSession.cs` bu PR’da hâlâ bitki konumuyla varış ölçer; bu, `main` ile aynı eski yoldur. PR #37 bu yolu düzeltir. #31 ile #37 metin olarak temiz birleşir; birleşik davranış bu denetimde koşulmadı.

CI: baş SHA’da Foundation ubuntu ve windows success, web success, replay success, rust success. Taslak değil.

Kapı: #31’i `main`’e yeniden birleştirmek gerekmez. studio-viz’e almak istenirse Core varış kuralının `main` düzeltmesini geri almadığı ayrıca bakılmalıdır. studio-viz `main`’in atası olduğu için studio-viz’e alınan PR, `main`’deki sonraki Core düzeltmesini içermez.

#### #36 Simulation P04

Baş kaymadı. main’den 9 commit ileride, 39 dosya. main ile temiz. #37 ile SilReserve çakışır. CI: Foundation, HydRust, intelligence, resilience, web, replay bu başta success görünüyor. #38’in tabanıdır.

#### #38 Environment P06

Baş kaymadı. Tabanı #36. Kendi tabanıyla temiz. main’den 13 commit ileride. #37 ile SilReserve çakışır. Foundation windows bir koşuda HydF05_04 üç araç sınıfı izleme testinde düşmüş; ubuntu success. #36 birleşmeden #38 main’e alınmamalı.

#### #37 Core autonomy P04

Taslak. Snapshot başı 7e52a5b8; güncel uç 97fb922d. İkisi de main ile temiz. Pin CI: ubuntu success; windows bir koşuda failure, sonraki koşuda success. Uç CI: ubuntu success, windows bu yazımda hâlâ in_progress. SilSession varışını `CompletedTaskCount` ile ölçer (ORION-014, Fixed In Branch). #36 ve P07 ile çakışır.

#### #35 Resilience recovery semantics

Baş kaymadı. main’den 2 commit. main ile temiz. #29 ile dört laboratuvar dosyasında çakışır. Foundation windows bir koşuda HydF05_04 testinde düşmüş; sonraki windows koşusu success. Resilience işi bu başta success.

#### #39 Intelligence P05

Baş kaymadı. main’den 3 commit, yalnız `research/intelligence-lab`. main ile temiz. Diğer açık PR’larla dosya kesişimi yok. Foundation success. Offline lab: intelligence success, resilience failure (`Negative04b_LiveIsolatedRuntimeWorker_ExecutesDistinctRuntimeAssembliesAcrossCommits`). Bu kırmızı, main’deki bilinen Resilience kırmızısıyla aynı adlı testtir; #39 bu testi değiştirmiyor.

#### #29 Resilience package 02

Baş kaymadı. Tabanı system-resilience, main’in atası. main ile temiz. #35 ile çakışır. Foundation ubuntu ve windows success.

#### #30 Intelligence learning

Taslak. Baş kaymadı. Tabanı intelligence-models. Baş main’in atası. Foundation ubuntu ve windows failure: `scripts/check-repository.ps1` izlenen yol reddi, “Repository foundation policy violated.” İçerik main’de zaten var; PR tabanı eski.

#### #25 Intelligence models

Taslak. Baş kaymadı. Tabanı intelligence-lab. Baş main’in atası. Foundation ubuntu ve windows failure. #30’un tabanıdır.

### 5. PR’sız dallar

**development/operation-blue-horizon** uç `d1f5899f`. main’den 35 commit ileride, main ile metin birleşimi temiz. Açık PR yok. Foundation ubuntu ve windows kırmızı: `Hydronom.FleetSim.Tests` smoke envanterinde yok (ORION-025). SIL render success. ORION-002 ve ORION-009 uçta duruyor. Ayrıntı `14_BLUE_HORIZON_REVIEW.md`.

**development/autonomy-integration** `9b0e57db`. main’in atası, 69 commit geride. Yeni ürün farkı taşımaz.

**development/system-integrity-p07** `b34d1005`, kaymadı. main’den 7 commit ileride, main ile temiz. Açık PR yok. Gateway köprüsü kayıtlı, varsayılan kapalı, yanlış `Accepted=true` kalkmış (ORION-001 Fixed In Branch). Foundation kırmızı. #37 ve Blue Horizon ile `CommandServer.cs` çakışır.

**integration/hydronom-p03-p04-20261229** `2807fe76`. main’in doğrudan atası. main ile temiz. Ayrı birleşim adayı değil; `main` bir commit ileridedir.

### 6. Önerilen sıra ve kapılar

1. `main` olduğu gibi kalsın. #31, #25, #30 içerik olarak `main`’de; bunları `main`’e yeniden almak boş veya eski taban işidir. Kapatma bu denetimin yetkisinde değil.
2. #37 taslak olmaktan çıkmadan önce uç CI’nin windows işi bitsin. SilSession düzeltmesi `main`’e ancak bundan sonra adaydır.
3. #36, #37’den ayrı tutulsun. İkisi birden alınacaksa SilReserve çakışması çözülüp kabul testleri yeniden koşulsun. #38, #36’dan sonra.
4. #35, #29’dan önce veya sonra alınabilir; ikisi birlikte alınacaksa laboratuvar dosya çakışması çözülsün. #35 windows HydF05_04 kırılması birleşmeden önce yeniden bakılsın.
5. #39 laboratuvar PR’ı ürün Runtime’ına dokunmaz. Resilience CI kırmızısı main’den geliyorsa #39’un kendi kapısı intelligence işidir.
6. P07, Foundation yeşil olmadan ve #37 / Blue Horizon ile CommandServer çakışması çözülmeden alınmasın. Varsayılan kapalı köprü, komut iletimini açmış sayılmaz.
7. Blue Horizon, envanter kaydı ve Foundation yeşili olmadan alınmasın. `MissionCompleted` kapısı bağımsız saha tablosuna bağlanmadan kabul edilmesin.

### 7. Testler

Bu turda yeni ürün koşusu yapılmadı. Kullanılan kanıt: `git merge-tree`, `git merge-base`, GitHub check-run ve başarısız iş günlükleri. Önceki main testleri ve Blue Horizon tohum 1 koşusu pin SHA’ya aittir; uçta yeniden koşulmadı.

Çalıştırılmayanlar: PR dallarının yerel derlemesi, çakışma çözümünden sonra test, P07 canlı komut POST’u, Blue Horizon ucunda tam görev.

### 8. Korunacak kararlar

PR’ların çoğu kendi tabanıyla ve main ile metin olarak temiz. #39 ürün Runtime’ına dokunmuyor. P07, köprü kapalıyken kabulü reddediyor. #37, SilSession varışını görev tamamlanma sayısına bağlıyor.

### 9. Bölüm 20

Üç araç ortak görev `main`’de yok; Blue Horizon dalında pin koşusu var, uç yeniden koşulmadı. Birleştirme sırası çözülmeden filo dalı `main` ürünü olmaz. 90 gün sırasının ilk maddeleri: #37 CI, #36/#37 çakışması, P07 CI, Blue Horizon envanter ve başarı kapısı.

### 10. Devam

Açık PR başları #37 dışında snapshot ile aynı. #37 ucu 97fb922d. Blue Horizon ucu d1f5899f. P07 kaymadı. Bir sonraki iş, seçilen sırada çakışma çözümü ve kırmızı CI’nin yeniden okunmasıdır. Bu rapor birleştirme yapmaz.

---

## Operation Blue Horizon — bağımsız inceleme

İncelenen pin: `development/operation-blue-horizon` @ `439a5b5152a110cc6767ee3f1caf8e8c30c697ab`.
Karşılaştırma tabanı: `main` @ `44c663533402305c7f611c56434aad2d34491bf5`.
Güncel uç `d1f5899fb7fe09bdae695431194de557df9b1adf`. Pin bu ucun atasıdır. Ara kayıt `1aed6b47` artık uç değildir. Pin bulguları pin SHA’da kalır. Uç farkı Bölüm 11’dedir.

`main` ile pin arasındaki birleşme tabanı `main`’in kendisidir. Pin, P04/P06 ve otonomi düzeltmelerini de taşır. Bu rapor yalnız filo, ortak dünya ve Blue Horizon davranışını `main` ile ayırır. Fizik paketi iddiaları NEPTUNE kapsamındadır.

Çapraz doğrulama yapılmadı.

### 1. `main` ile fark

`main` üzerinde `Hydronom.FleetSim`, `SharedMarineWorld`, `FleetChannel`, `CooperativeOperation`, `--fleet-node` ve `operation_blue_horizon_v1.json` yoktur. `main` Runtime `Program.Shutdown.cs` yalnız `--sil-route` ve `--sil-session` ayırır.

Pin üzerinde:

- süreç: `src/Hydronom.FleetSim/Program.cs`, `FleetRun.cs`, `VehicleProcess.cs`
- senaryo: `src/Hydronom.FleetSim/Scenarios/operation_blue_horizon_v1.json`
- dünya: `src/Hydronom.Simulation/Fleet/SharedMarineWorld.cs`, `FleetChannel.cs`, `FleetScenario.cs`
- istasyon: `src/Hydronom.GroundStation/Operations/CooperativeOperation.cs`
- araç: `src/Hydronom.Runtime/Fleet/FleetVehicleAgent.cs`, `ProgramParts/Program.FleetNode.cs`
- giriş: `Program.Shutdown.cs` 9 `--fleet-node`

Nominal süre senaryoda 2700 s, üst sınır 3600 s (`operation_blue_horizon_v1.json` 5–6). Kabul aralığı 30–60 dakika ile uyumludur.

### 2. Bölüm 12.C soruları

#### Bir aracın gözlemi diğer aracın davranışını gerçekten değiştiriyor mu?

Evet, pin kodunda ve tohum 1 koşusunda.

Zincir:

1. Dünya, araç gerçeğinden göreli hava kamerası dönüşü üretir (`SharedMarineWorld.Aerial` 298–315). Dönüşte saha kimliği ve dünya konumu yoktur; menzil, kerteriz ve skor vardır (`FleetReturnV1`).
2. Araç dönüşü kendi kestirim pozuyla haritaya taşır ve `SharedObservation` olarak yayınlar (`FleetVehicleAgent.Observe` 731–738, `Share` 741–748).
3. İstasyon gözlemi `ObservationStore`’a alır (`CooperativeOperation.Receive` 150). Hava izi eşikleri aşınca aday ve `verify:` görevi doğar (`FollowMarks` 377–394).
4. Doğrulama `confirmed` ise `inspect:` görevi, doğrulama görevine bağımlı olarak eklenir (`Conclude` 290–300).
5. Bağımlılık bitmeden inceleme `Waiting` kalır (`Tick` 337–342).

Tohum 1 tam koşusunun olay sırası:

- 125,05 s: aday M1, Demirağ, (162, −108). Senaryo B2 (162, −108).
- 126,05 s: faz `SurfaceVerification`.
- 353 s: Mavera `verify:M1` CONFIRMED.
- 357,05 s: faz `UnderwaterInspection`.
- 518,4 s: Derun `inspect:M1` CONFIRMED, tür `drum`. B2 gerçek türü `drum`.

90 s kesitte Demirağ (92, −122) izi bulmuş, Mavera bunu Demirağ’dan öğrenmiş, istasyon henüz aday açmamıştı. Aday eşiği tek bakışta açılmıyor (`FollowMarks` 382).

`main`’de bu zincir yoktur.

#### Görev koordinatları önceden gizlice verilmiş mi?

Aday koordinatları araç yapılandırmasına yazılmıyor. Koşu klasöründeki `node-bh-demirag.json` başlangıç, ev, bağlantı ve haritalı katıları içerir; `Sites` ve saha türü yoktur. `FleetRun` yapılandırmayı `Charted` katılardan kurar (`FleetRun.cs` 98–101). Düğüm dosyasında `pipe-joint` araması boş döndü.

Önceden verilenler:

- tarama bölgeleri A/B/C (`operation_blue_horizon_v1.json` 49–55) istasyon planına girer (`FleetRun.cs` 106);
- yüzey sahnesi, su altı sahnesi, kurtarma noktası, pad ve rıhtım;
- haritalı resif, şamandıra, mendirek.

Bunlar arama alanı ve üs bilgisidir. Saha listesi dünya ve sensör modelinde kalır. Senaryo notu da bunu söyler (satır 230); not tek başına kanıt değildir, yapılandırma dosyası kanıttır.

İstasyon, inceleme yokken Derun’u açık doğrulama hedeflerinin yanına veya `UnderwaterStage`’e çeker (`Position` 491–495). Bu, aday doğduktan sonraki hedeftir; senaryodaki gizli saha listesi değildir.

İzleyici sahnesi saha gerçeğini taşır (`FleetRun.Scene` 143). Bu, araç kararına girmez. Studio bu sahneyi okumaz.

Sonar dönüşü yakın mesafede `ObjectKind` etiketini gürültüyle verebilir (`BottomObjects` 328–329). Araç bu etiketi inceleme sonucunda tür olarak kullanır (`FleetVehicleAgent.Observe` 735, `Finish` 619). Bu, önceden koordinat vermek değildir; geometrik sensör modelinin sınıf çıktısıdır. Görüntü işleme yoktur.

#### Zaman gelince otomatik tamamlanma var mı?

Görev, süre doldu diye `MissionCompleted` olmaz.

- `MaxSeconds - 480` anında `Recall("TIME_LIMIT")` (`FleetRun.cs` 106, `CooperativeOperation.Tick` 335).
- `MaxSeconds` dolmuş ve operasyon bitmemişse `Classify` `TimedOut` döner (`FleetRun.cs` 414).
- `--stop-at` `Stopped` üretir; 90 s ve 600 s koşuları bunu gösterdi.

Tohum 1 tam koşusunda `TIME_LIMIT` geri çağrısı 3120,05 s’de geldi. Bu an `3600 - 480` ile aynıdır. O sırada faz zaten `Recovery` idi (2403,05 s). Mavera dönüşü 3254,8 s’de bitti, operasyon 3255,05 s’de `MissionCompleted` yazdı. Geri çağrı, bitmiş işi başarıya çevirmedi; kalan dönüşü istedi. Bu tek koşuda geri çağrı ile başarı çakışmadı. Geri çağrının yarım işi nasıl kapattığı ayrıca denenmedi: UNVERIFIED.

#### Araçlar gerçek hareket üretiyor mu?

Evet. Her düğüm `RuntimeAutonomyHost.StepOnceAsync` çalıştırır (`Program.FleetNode.cs` 217–220). Dış poz yazımı reddedilir (`ExternalApplied` ise süreç hata verir, 219; ayar `AllowExternalPoseOverride=false`, 68). HydRust host açıktır (79–81).

Tohum 1 tam koşu mesafeleri: Mavera 3078,6 m, Derun 1902 m, Demirağ 6118,7 m. Son konumlar rıhtım, kurtarma ve pad yakınıdır. Üç araçta `PhysicalOutputCount=0`, `CSharpAllocationCount=0`, HydRust komut sayıları yukarıdaki gibidir.

90 s kesitte bile mesafeler 140,3 / 60,4 / 455,5 m idi; araçlar yerinde duran işaret değildir.

#### İletişim kesildiğinde görevler tutarlı kalıyor mu?

Tasarım ve tek koşu kısmen evet; kesme matrisi yok.

Kod:

- radyo sessizliği 20 s, su altı 90 s (`CooperativeOperation` 80, `WatchSessions` 354–373);
- sahip kaybolunca görev serbest kalır, `Handovers` artar;
- dönüş görevi kayıpta serbest bırakılmaz diye dinleme zamanı yenilenir (368–369);
- su altı araç 150 s sessizlikte yüzeye çıkar (`FleetVehicleAgent.Guard` 850–861);
- yeniden bağlanınca eski revizyon iptal edilir (`Reconcile` 181–198).

Senaryo `radio-outage` olayını `progress:0.4` ile 40 s RF kesintisi olarak tanımlar (satır 200).

Tohum 1 ölçümü: 444,05 s’de Demirağ ve Mavera 21 s duyulmadı; `survey:A` ve `verify:M3` devredildi; 468,45 s’de ikisi yeniden bağlandı; görevler revizyon 2 ile aynı araçlara döndü. `DuplicateOwnershipCount=0`. Derun bu pencerede kayıp listesine düşmedi.

Bu, senaryodaki kesintinin görevi dağıtmadığını gösterir. Ayrı bir “iletişim yokken tutarlılık” deneyi, akustik kesme ve süreç öldürme pinde çalıştırılmadı. Pin ağacında FleetSim testi yoktur. Uç `d1f5899f` testleri `3676b915` ile eklemiştir; bu, pin boşluğunu Fixed In Branch yapar. Uçta tam görev yeniden koşulmadı.

#### Üç ayrı simülasyon tek sahnede mi, yoksa gerçekten ortak dünya mı?

Ortak dünya vardır. Üç ayrı fiziğin üst üste çizimi değildir.

- Tek `SharedMarineWorld` (`FleetRun.cs` 31, 79).
- Dünya her adımda üç aracın bildirdiği gerçek pozu alır (`StepAsync` 156) ve her araca kendi çevresini verir (`Surroundings`).
- Tek `FleetChannel`; konum yerleşimi gerçek poz iledir (`Exchange` 192). Menzil hesabı dünya tarafındadır.
- Tek `CooperativeOperation`.
- Üç `VehicleProcess`, her biri `--fleet-node` (`VehicleProcess.cs` 34–35).

90 s koşusunda altı ayrı PID görüldü. Tam koşuda üç Runtime ve üç HydRust PID’si özette durur.

Sahne bir tanedir (`scene.json`, `frames.jsonl`). Görüntüleyici ürünü yoktur; ortak dünya yine de tek süreç yöneticisindedir.

#### Görev başarısı bağımsız ölçülüyor mu?

Kısmen. Bağımsız tablo üretilir, başarı sınıfı ona bağlanmaz.

`Classify` (`FleetRun.cs` 409–415):

1. gerçek gövde çarpışması veya karaya oturma varsa `Collision`;
2. operasyon bittiyse istasyonun `Outcome` değeri;
3. süre dolduysa `TimedOut`.

`Outcome = MissionCompleted` koşulu: en az bir aday vardır, bütün adaylar `FalsePositive` / `Inspected` / `NothingBelow` durumundadır ve bütün taramalar `Completed`tır (`CooperativeOperation.cs` 553–555). Aday durumu araç hükmünden gelir (`Conclude` 292, 304).

`summary.json` her saha için gerçek türü, aday durumunu ve `Correct` yazar (`FleetRun.cs` 421–429). Bu tablo `ResultClass` seçimine girmez.

Tohum 1 tam koşusunda `ResultClass=MissionCompleted` ve 10/10 `Correct`, hayalet aday yok. Bağımsız tablo bu koşuda istasyon hükmünü doğruladı. Kapı yine de tabloyu okumaz. Yanlış hükümle `MissionCompleted` üretilmesi kod yolunda açıktır; bu koşuda o yol tetiklenmedi.

Süreç çıkış kodu `MissionCompleted` dışındaki sınıflarda da 0’dır (`Program.cs` 73).

### 3. Beklenen görev zinciri

| Adım | Pin kodu | Tohum 1 tam koşu |
|---|---|---|
| 1. Demirağ hava taraması | `survey:*`, `aerial-survey`, lawnmower `PlanSurvey` 443–462 | `survey:B/C/A` ve ikinci geçiş `ALL_LEGS_DONE` |
| 2. Aday algısı | hava dönüşü + `FollowMarks` | 10 aday; konumlar saha gerçeklerine yakın |
| 3. Filoya aktarım | `SharedObservation` yayını | Mavera, Demirağ izini öğrendi (90 s olay kaydı) |
| 4. Mavera bölgeye gider | `verify` / `surface-verification` | doğrulama görevleri Mavera’da |
| 5. Mavera doğrular | `PlanVerify` + `Finish` | 8 onay, 2 ret (`M2`, `M5`); retler gerçek yanlış pozitiflerle uyumlu |
| 6. Derun yönlendirilir | `inspect` bağımlı görev | incelemeler Derun’da |
| 7. Derun kaydeder | `inspect` hükmü ve `kind` | 8 inceleme; türler saha `ObjectKind` ile aynı; `M4` `NothingBelow` |
| 8. Dönüş | `return` / `recover` | Demirağ indi, Derun yüzeye çıktı, Mavera rıhtıma döndü |

Süre 3255 s, 30–60 dakika aralığındadır. Nominal 2700 s’nin üstündedir.

### 4. Ortak simülasyon kontrol listesi (Bölüm 12.B)

| Soru | Pin cevabı | Kanıt |
|---|---|---|
| Tek ortak fizik dünyası | Evet | `SharedMarineWorld` |
| Üç bağımsız Runtime | Evet | üç `VehicleProcess` |
| Üç bağımsız HydRust host | Evet | ayrı `SessionId` / `ExecutorId` (`Program.FleetNode.cs` 79–81); PID özette |
| Ortak zaman | Evet | 50 ms kilit adım (`FleetRun.StepS` 27); düğüm saati `DeterministicSimulationClock` 50 ms (`Program.FleetNode.cs` 33) |
| Bağımsız sensör | Evet | dönüşler araç kimliği ve kendi tohum adıyla (`Dice`) |
| Bağımsız kestirim | Evet | `DecisionStateMode=EstimatedOnly`; tam koşuda üç araçta gerçek okuma 0 |
| Haberleşme gecikmesi | Evet | tam koşu RF ortalama 115,3 ms, akustik 1051 ms |
| Bilgi paylaşım sınırı | Evet | ortam, menzil, ıslaklık, kuyruk; gözlem kimliği korunur |
| Physics Truth yalıtımı | Karar için evet; dünya ve kanal gerçek pozu kullanır | rapor sözleşmesi `FleetNodeReportV1` 41–42; karar sayacı 0 ölçüldü |

Dünya, sensör geometrisini aracın gerçek pozundan hesaplar. Bu, sensör modelinin doğru yeridir. Karar kestirimden yürür. İzleyici gerçeği görür.

### 5. Filo yönetimi (Bölüm 12.A) pin üzerinde

- Kayıt: kalp atışı → `Hear` → `FleetRegistry` ve `FleetCoordinationEngine` (`CooperativeOperation.cs` 154–176).
- Kimlik: `bh-mavera`, `bh-derun`, `bh-demirag`.
- Tahsis: yetenek, mesafe, öncelik (`Assign` 443–477).
- Bağımlılık: `DependsOn`.
- Devralma: sahip kaybı ve yeniden teklif; tohum 1’de 2 yeniden atama.
- Öncelik: tarama 8, doğrulama 6, inceleme 5, dönüş 9.
- Enerji: araç kendi rezervine göre reddeder (`Judge` 340–342) ve gerekirse kendi döner (`Guard` 842–848). Ortak enerji planı yoktur. Batarya kapasiteleri senaryoda varsayım diye yazılır (214–218).
- Çarpışma önleme: kestirim izi, `FleetSeparation.Check`, `Evade`. Tam koşuda çarpışma 0, en küçük araç aralığı 4,58 m. Bu tek koşudur.

`IngestSharedWorldTrack` ve `SimulateMutuallyAwareAvoidance` pin üretim yolunda çağrılmaz. R6 testi hâlâ yalnız bu kütüphane yolunu dener.

### 6. Bu denetimde yapılan koşular

Hepsi pin `439a5b51`, tohum 1, Shadow, Fixed, olaylar açık.

| Koşu | Sonuç | Duvar |
|---|---|---|
| 90 s kesme | `Stopped` | 14,3 s |
| 600 s kesme | `Stopped`, faz `UnderwaterInspection` | 34,1 s |
| tam | `MissionCompleted`, 3255,05 s | 198,1 s |

Tam koşu performansı: adım ortalama 3,005 ms, p95 6,155 ms, p99 20,657 ms, max 181,616 ms, gerçek zaman çarpanı 16,43, CPU %52,3, Runtime 484,4 MB.

Konum hatası ortalaması: Mavera 0,599 m, Derun 0,535 m, Demirağ 0,510 m. Bunlar kestirim ile gerçek arasındaki özet ortalamadır; ayrı bir navigasyon kabul kampanyası değildir.

Başka tohum, öğrenme kipi ve ikiz kipi koşulmadı.

### 7. Sahte başarı ve sınırlar

- Başarı sınıfı bağımsız `Correct` alanına bağlı değil (ORION-002).
- Tarama, tespit olmadan bitebilir (ORION-011). Tohum 1’de taramalar sırasında adaylar da oluştu.
- Eksik kalp atışı alanı 0 yazılabilir (ORION-010).
- Pin’de uçtan uca FleetSim testi yok (ORION-008). Uç `d1f5899f` testi ekler; Foundation envanter kapısı kırmızıdır.
- Batarya ve modem değerleri senaryo varsayımıdır.
- Tek tohum, E4. E5 değildir.
- `main`’e alınmamış dal, ürün kabulü değildir.

### 8. Korunacak tasarım

Ortak dünya, üç ayrı otonomi süreci, mesajla doğan görev, kestirimle karar, gerçek gövdeyle çarpışma skoru, kayıp çerçevenin alıcıya bildirilmemesi, ve özet içinde bağımsız saha tablosu. Eksik olan, bu tablonun başarı kapısına bağlanması ve sonucun `main` ürün yüzeyine taşınmasıdır.

### 9. Bölüm 20 — Blue Horizon’a değen cevaplar

Üç araç ortak görev: `main`’de hayır; pin’de tohum 1’de evet. Uzun aktif görev: bu koşu 54 dakika sürdü; daha uzun filo koşusu yok. On araç: ölçülmedi. Fiziksel test öncesi: başarı kapısı, tekrarlı tohum, iletişim kesme deneyi, ürün görüntüleyicisi.

### 10. Devam

Blue Horizon açık PR değildir. Pin bulguları uç SHA’ya taşınmadan kapatılmamalıdır. İkinci tohum, uçta tam görev ve kesme deneyi yapılmadı.

### 11. Uç farkı — `d1f5899fb7fe09bdae695431194de557df9b1adf`

Pin `439a5b51` ile uç arasında FleetSim testleri, aktüatör sağlığı, kaçınma, kampanya senaryoları, HydRust boru okuması ve öğrenme ayrımı eklendi. Tam görev uçta yeniden koşulmadı.

| Bulgu | Uçta durum | Kanıt |
|---|---|---|
| ORION-002 MissionCompleted bağımsız değil | Duruyor | `FleetRun.Classify` 430–437 `Sites.Correct` okumaz. `CooperativeOperation` 554–556 hükmü aday durumundan üretir. `Correct` yalnız özet satırı 449 |
| ORION-009 çıkış kodu | Duruyor | `Program.cs` 81 yalnız `RuntimeFailure` için 1 döner |
| ORION-008 pin’de test yok | Fixed In Branch, commit `3676b91568c328c44b45a884eb6b46ef5d487c5c` | Uçta `tests/Hydronom.FleetSim.Tests` var. Foundation yine kırmızı: envanter testi `SmokeInventory_MustClassifyEveryTestProjectWithValidMode` |
| ORION-010 sıfır konum | Duruyor | `CooperativeOperation.cs` 175 ve 179 |
| ORION-011 tarama bacak bitişi | Duruyor | `FleetVehicleAgent.cs` 585 `ALL_LEGS_DONE` |
| ORION-007 ürün görüntüleyici | Duruyor | Studio, Web ve visualization uçta FleetSim tüketicisi göstermedi |

Foundation CI uçta ubuntu ve windows failure. SIL render success. Dal `main` ile metin olarak temiz birleşir; P07 ile `CommandServer.cs` çakışır. Ayrıntı `15_PR_INTEGRATION_RISKS.md`.
