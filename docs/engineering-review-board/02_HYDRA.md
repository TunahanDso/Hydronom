# HYDRA otonomi ve kontrol denetimi

> **TASLAK — HYDRA denetimi sürüyor.** Bu metin HYDRA'nın henüz teslim etmediği taslak rapordur; ek ölçüm ve bölümler ekleniyor. Bulgular ve numaralar son sürümde değişebilir.
>
> **Yayın notu (koordinatör):** Bu dosya denetçinin özgün raporudur; içerik değiştirilmedi. Yalnız herkese açık depo için güvenlik ayrıntıları ve yerel çalışma yolları çıkarıldı. İncelenen commit SHA'ları korunmuştur.

Denetçi: HYDRA. Depo: `TunahanDso/Hydronom`. Bu rapor salt okunur incelemedir. Depo kaynakları değiştirilmedi, commit, push veya PR açılmadı. Çapraz denetim yapılmadı.

## İncelenen SHA’lar

| Rol | Ref | SHA | Not |
|---|---|---|---|
| Birincil | `main` | `44c663533402305c7f611c56434aad2d34491bf5` | Fetch sonrası `origin/main` ile aynı |
| PR #37 | `development/autonomy-core-p04` | `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` | Taslak. Base `main` @ `44c66353` |
| Entegrasyon | `development/autonomy-integration` | `9b0e57db9d7653e96489bd9ff6fd4b9e1b5599a0` | `main` atası. `main` üzerindeki açık bulguları düzeltmez |
| Blue Horizon, atanan | `development/operation-blue-horizon` | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | Bu SHA PR #37 commit `7e52a5b8` içerir ve `AutonomyState` taşır |
| Blue Horizon, uzak uç | aynı dal | `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` | Atama anındaki SHA’dan ileride. Bu uç ayrıca satır satır denetlenmedi |
| P07 | `development/system-integrity-p07` | `b34d100593a2a4426144cb5c77c9fac0241d3734` | `Program.cs` içinde plan ve görev hâlâ `_state` kullanır (satır 594 ve 711) |

## Temel araştırma sorusu

Hydronom bugün bazı araçlarda simülasyon içinde nokta veya derinlik görevi yürütebiliyor. Farklı araçlarda bağımsız, kararlı ve tutarlı karar verdiği henüz gösterilmiş değildir.

Bu turda `main` `--sil-route` ölçümü, seed 1337:

- Mavera ve Surface MK1 düz nokta görevini tamamladı. Son hız yaklaşık 0.28 m/s.
- ARAZİ düz nokta görevini tamamladı, fakat tamamlanma hızı 0.872 m/s.
- Demirağ kalkışı tamamlandı sayıldı, hız 4.316 m/s; sonra yükseklik 6.169 m’ye çıktı ve araç 0 m’ye indi.
- Derun ve Mini ROV derinlik adımı hedefe inmeden tamamlandı.
- Derun yatay nokta görevi gözlenebilirlik kapısında durdu; bu, `--sil-route` kapıyı açtığı için oldu.
- Yelkin 80 saniyede nokta görevini bitirmedi.
- Quadrotor kalkışı hareket etmeden gözlenebilirlik engelinde kaldı.

PR #37 aynı ölçümde ARAZİ tamamlanma hızını 0.436 m/s’ye, Demirağ’ı 0.487 m/s’ye indirdi ve sonra 5.061 m’de 0.019 m/s ile bıraktı. Derun derinlik görevi PR #37’de de hedefe inmeden bitti. Bu yüzden PR #37 bazı main hatalarını kapatır; görev tamamlanmasını bütün ailelerde doğru yapmaz.

Gerçek araç, HIL ve saha kanıtı yoktur. Kanıt düzeyi en fazla bu turdaki SIL süreç ölçümüdür (E4). Fiziksel deney (E6) yoktur.

## Gerçek otonomi çağrı zinciri

`main` @ `44c66353`:

1. `Program.RunRuntimeAsync` → `RuntimeAutonomyHost.RunLoopAsync` → `StepOnceAsync`.
2. `--sil-route` ve `--sil-session` aynı host’u kullanır (`Program.Shutdown.cs` 8–9).
3. Analiz: `AdvancedAnalysis.Analyze`.
4. Plan: `RuntimePlanningHost.Tick(_state)` → `DirectGlobalPlanner` → `CorridorLocalPlanner` → `SimpleTrajectoryGenerator`.
5. Görev: `RuntimeTaskAuthority.TryUpdate(..., _state)`.
6. Karar durumu: `DecisionStateMode=EstimatedOnly` ise kestirim, değilse simülasyon gerçeği.
7. `MissionObservabilityGate.Evaluate`. Kesme yalnız `Runtime:EnforceMissionObservability=true` ise.
8. `AdvancedDecision.DecideIntent`. Ardından host niyeti kaçış, sapma, `HoldPosition` veya plan referansı ile değiştirebilir.
9. `PlatformControlModule.Update` → `DecisionChainGuard` → `SimulationActuationGate` → `SafetyLimiter` → HydRust veya `ActuatorManager`.
10. Fizik `IntegrateSyntheticStateIfNeeded`. Senaryo yine `_state` ile ilerler.

`NavCore` adlı sembol yoktur. `SingleDecisionChainCoordinator` ve `PerceptionAware3DPlanner` üretim host’unda kurulmaz.

PR #37 @ `7e52a5b8` aynı host’u kullanır. `AutonomyState`, `EstimatedOnly` iken kestirimi, aksi halde `_state` döner. Plan, görev, geometri ve senaryo bu durumu kullanır. Global planlayıcı varsayılanı `ObstacleAwareGlobalPlanner` olur.

## Araç bazlı kontrol

Kontrolcü `PlatformControlModule` içindedir. Yaw ve hız PD benzeridir; hızda doğrusal ve ikinci derece ileri besleme vardır. Derinlik/irtifa PD’dir. İrtifa integralı yalnız hover trim varken ve koşullu anti-windup ile çalışır. Yatay hız döngüsünde integral ve anti-windup yoktur. `SafetyLimiter` deadband, eksen slew ve isteğe bağlı mutlak sınır uygular. Üretim varsayılanında mutlak sınır kapalıdır; tavan kontrolcüdedir. `MaxTzNm` 8 N·m’dir.

| Araç | Profil | Bu turdaki SIL gözlemi | Kontrol notu |
|---|---|---|---|
| Mavera | `hydronom_usv_mavera_2026` | Nokta görevi bitti. Engel koşusunda gövde açıklığı 0.228 m | Diferansiyel itki, 32 N. Yaw tavanı 8 N·m profil yetkisinin altında kalabilir; yaw basamağı ölçülmedi |
| Surface MK1 | `hydronom_surface_mk1` | Nokta görevi bitti, son hız 0.287 m/s | Mavera ile aynı yüzey kontrol yolu |
| Derun | `hydronom_uuv_main_2026` | Derinlik görevi z −1.349’da bitti, hedef −2. Yatay nokta kapıda durdu | GPS yok. Derinlik PD. Yatay nokta `--sil-route` üzerinde doğru şekilde kesildi |
| Mini ROV | `hydronom_mini_rov_2026` | Derinlik görevi z −1.334’te bitti | GPS yok. Derinlik adımı erken tamamlandı |
| ARAZİ | `hydronom_ugv_arazi_ref` | Nokta görevi bitti, tamamlanma hızı 0.872 m/s | Tekerlek diferansiyeli. Kayma kontrolü bu koşuda ölçülmedi |
| Demirağ | `hydronom_vtol_demirag_2026` | Kalkış erken tamamlandı ve aştı | İrtifa döngüsü hedefi geçti. PR #37 aynı görevde yerleşti |
| Quadrotor | `hydronom_uav_quad_ref` | Kalkış 800 adım hareket etmedi | Rotorlar yalnız dikey. Kapı kesti; ret nedeni bu koşuda kaydedilmedi |
| Yelkin | `hydronom_sailboat_yelkin_2026` | 80 s’de nokta görevi bitmedi | Yardımcı motor yok. Rüzgâr 5 m/s. PR #37 aynı görevi bitirdi |

Studio README’deki 28 Aralık aile tablosu geliştirici kaydıdır. Bu turdaki sayılar o tablodan alınmadı.

## En önemli karar ve navigasyon hataları

1. **HYDRA-002 / HYDRA-013 (P0 ve P1).** Görev varışı hız bakmadan tamamlanır. ARAZİ ve Demirağ ölçümü bunu üretim SIL yolunda gösterdi. Derinlik görevleri hedefe inmeden bitti.
2. **HYDRA-001 (P0).** `EstimatedOnly` görev, plan, geometri ve senaryoyu gerçeğe bağlı bırakır. PR #37 kodda kapatır; bu turda kestirim/gerçek ayrımı ayrıca koşulmadı.
3. **HYDRA-005 (P0).** `main` `--sil-session` ara noktayı gerçek konum ve yarıçapla, hız bakmadan ilerletir.
4. **HYDRA-003 (P1).** Global plan engeli görmez. Ölçülen Mavera açıklığı 0.228 m, yapılandırılmış pay 1.0 m.
5. **HYDRA-011 (P1).** Yelkin `main` nokta görevi 80 saniyede bitmedi.
6. **HYDRA-004 (P1).** Gözlenebilirlik kapısı varsayılan host’ta kesmez. PR #37’de de varsayılan kapalıdır.
7. **HYDRA-006 (P1).** Karar sonrası niyet üzerine yazılır; `main` kaçışı `_state` kullanır.
8. **HYDRA-007 (P1).** Hareketli engel haritası `main` planına bağlı değildir.

Önem sırası ölçülen yanlış tamamlanma ve durum kaynağıdır. Yaw tavanı ve test kalitesi daha düşük önceliktedir.

## Zorlu parkur matrisi

| Parkur | Araç | Main sonucu | PR #37 sonucu | Durum |
|---|---|---|---|---|
| Düz nokta | Mavera | Tamam, son hız 0.282 m/s | Tamam, son hız 0.350 m/s | Ölçüldü |
| Düz nokta | MK1 | Tamam, son hız 0.287 m/s | Bu turda tekrarlanmadı | Kısmi |
| Düz nokta | ARAZİ | Tamam, son hız 0.872 m/s | Tamam, son hız 0.436 m/s | Ölçüldü |
| Tek engel, yarıçap 1.2 m | Mavera | Tamam, açıklık 0.228 m | Tamam, açıklık 1.064 m | Ölçüldü |
| 60 m duvar | aileler | Koşulmadı | Koşulmadı | Geliştirici belgesi ayrı |
| Derinlik −2 m | Derun | Erken tamam | Erken tamam | Ölçüldü |
| Derinlik −2 m | Mini ROV | Erken tamam | Koşulmadı | Kısmi |
| Yatay nokta, GPS yok | Derun | Kapı kesti | Kapı kesti | Ölçüldü |
| Kalkış 5 m | Demirağ | Erken tamam, aşım | Tamam ve yerleşme | Ölçüldü |
| Kalkış 5 m | Quadrotor | Kapı kesti, hareket yok | Koşulmadı | Kısmi |
| Nokta, rüzgâr 5 m/s | Yelkin | 80 s’de bitmedi | Tamam, son hız 0.863 m/s | Ölçüldü |
| Hareketli engel | herhangi | Koşulmadı | Koşulmadı | Açık |
| Dar geçit, çıkmaz, U dönüş | herhangi | Koşulmadı | Koşulmadı | Açık |
| Ters hareket | herhangi | Koşulmadı | Koşulmadı | Açık |
| Akıntı altında rota | herhangi | Koşulmadı | Koşulmadı | Açık |

## Kontrol kararlılığı

Üretim kontrolcüsü için aşım, yerleşme süresi, kalıcı durum hatası ve bozucu reddi bu turda basamak deneyiyle ölçülmedi. Ölçülenler görev sonundaki hız ve konumdur.

- Mavera ve MK1 düz noktada son hız 0.35 m/s altına indi. Bu, yerleşme bütçesinin tamamı değildir.
- ARAZİ `main` tamamlanmada 0.872 m/s ile hâlâ hızlıydı.
- Demirağ `main` kalkışında 4.316 m/s ile tamamlandı ve 5 m hedefini aştı. PR #37 aynı görevde sonra 0.019 m/s’ye indi.
- `HydF05_04` aşım oranı 0.25, yerleşme 4.5 s ve kalıcı hata 0.08 m/s bütçesi taşır; fakat test kendi PI döngüsünü kullanır. Bu bütçe `PlatformControlModule` için kanıt değildir.
- Örnekleme: `Configs/runtime.json` kontrol 50 Hz, aktüatör 100 Hz, karar 10 Hz. `--sil-route` tik’i 50 ms’dir.
- Gecikme: kontrol niyeti `MaxControlAgeMs` ile tazelik ister. Bu sınırın sayısal değeri bu turda ayrıca okunmadı; tazelik kontrolü `Program.cs` 888–895’te vardır.
- Doyum: kontrolcü eksen tavanı ve tahsis `SaturationRatio` üretir. Aile koşularında doyum oranı ayrıca toplanmadı.
- Underactuated: yüzey araçlarında yan kuvvet yetkisi yoksa `Fy` sıfırlanır. Yelkin’de motor itkisi yoktur.

Kararlılık hükmü: düz SIL nokta görevleri bazı araçlarda bitti. Üretim kontrolcüsünün kararlılığı, bozucu altında ve bütün ailelerde ölçülmüş değildir.

## Öncelikli öneriler

1. **Varış kuralını hız ve yerleşme ile kapat.** Problem: görev hareketliyken tamamlanır. Neden: yanlış görev başarısı. Uygulama: PR #37 `ArrivalRule` dalını derinlik görevini de kapsayacak şekilde doğrula; `main` `--sil-session` hakemini görev otoritesine bağla. Doğrulama: HYDRA-A02, A03, A06. Alternatif: ayrı hakem. Efor: S.
2. **EstimatedOnly tüketicilerini tek duruma bağla.** Problem: HYDRA-001. Neden: kestirim SIL’i gerçeğe dayanır. Uygulama: PR #37 `AutonomyState` değişikliğini birleştirmeden önce kestirim/gerçek ayrım testini çalıştır. Doğrulama: kestirim dışarıdayken gerçek hedefe giriş görevi bitirmemeli. Alternatif: yolu ReferenceSil diye etiketle. Efor: M.
3. **Global planı engel farkındalıklı yap.** Problem: 0.228 m açıklık. Neden: 1.0 m pay ihlali. Uygulama: PR #37 `ObstacleAwareGlobalPlanner` için aynı duvar kabulünü CI’ye koy. Doğrulama: HYDRA-A04. Alternatif: yerel planlayıcı açıklığı tek başına garanti etsin. Efor: M.
4. **Gözlenebilirlik kapısını varsayılan aç.** Problem: HYDRA-004. Neden: GPS’siz araç nokta görevi alabilir. Uygulama: varsayılanı true yap veya görev kabulünü kapıya bağla. Doğrulama: HYDRA-A11. Alternatif: kapalıysa telemetride zorunlu uyarı. Efor: S.
5. **Yelkin kabulünü ayır.** Problem: `main` nokta görevi bitmedi. Neden: aile iddiası bu koşuyla uyuşmuyor. Uygulama: PR #37 yelken yolunu aynı seed ile tekrarla; tamamlanma hız kuralını yelkenli için ayrıca yaz. Doğrulama: HYDRA-A07. Alternatif: Yelkin’i nokta görevi kapsamından çıkar. Efor: M.
6. **Üretim kontrol bütçesini gerçek kontrolcüyle ölç.** Problem: HYDRA-008. Neden: geçen test üretim döngüsünü ölçmez. Uygulama: `RuntimeAutonomyHost` üzerinde basamak hız ve yaw. Doğrulama: aşım, yerleşme, kalıcı hata. Alternatif: mevcut testi HydRust deneyi olarak yeniden adlandır. Efor: M.
7. **Hareketli engel ve dönüş yarıçapını kabul et.** Problem: HYDRA-007 ve HYDRA-016. Neden: parkur maddeleri ölçülmedi. Uygulama: mevcut PR #37 tahminini ve `NO_TURNING_ROOM` yolunu süreç testine bağla. Doğrulama: HYDRA-A12 ve A13. Alternatif: bu parkurları kapsam dışı ilan et. Efor: M.

## Claude çalışmasının bağımsız denetimi

Claude’un alanı otonomi çekirdeği, runtime entegrasyonu, navigasyon ve görev yönetimidir. `main` üzerinde bu zincir gerçekten üretim host’unda çalışır. Sınıfın varlığı tek başına başarı sayılmadı.

PR #37 iddiaları ve bu turun kontrolü:

- “Kararlar simülatör gerçeğini okumaz.” Kodda `AutonomyState` bunu `EstimatedOnly` için yapar. Bu tur kestirim ile gerçeği ayıran bir koşu yapmadı. Düzeltme dalda vardır; doğrulanmış kapanış değildir.
- “Tek varış kuralı.” `ArrivalRule` görev yöneticisine bağlıdır. ARAZİ ve Demirağ ölçümü `main`’e göre iyileşti. Derun derinlik koşusu hâlâ erken bitti. İddia kısmen ölçüldü.
- “Tek planlayıcı yol bulur veya neden söyler.” Varsayılan `ObstacleAwareGlobalPlanner` oldu. Mavera engel açıklığı 0.228 m’den 1.064 m’ye çıktı. Bu tek senaryodur.
- Kampanya belgesi 66 koşu, 57 tamam, 9 ret, çarpışma yok der. Bu tur o 66 koşuyu yeniden üretmedi. PR #37 kabul paketi yerelde geçti; kampanya testinin iç assertion’ları paketin parçası olarak koştu, CSV yeniden hesaplanmadı.
- Windows Foundation kırmızısı `HYDRUST_HOST_READ_TIMEOUT`’tur. Yerel Linux’ta aynı paket geçti. Windows’ta yeniden üretilmedi.
- PR #37 yeni bir gerileme olarak Derun derinlik erken tamamlanmasını kapatmadı. Yelkin tamamlanması 0.863 m/s ile oldu; yelkenli için hız sınırı bilinçli olarak kapalı olabilir. Bu kural `ArrivalRule` yorumunda yazılıdır, bu koşuda ayrıca doğrulanmadı.
- Varsayılan `EnforceMissionObservability=false` PR #37’de durur.

`development/autonomy-integration` @ `9b0e57db` bu düzeltmeleri taşımaz.

Blue Horizon @ `439a5b51` PR #37’yi içerir ve `AutonomyState` kullanır. Filo, ortak dünya ve sensör bozucu ekleri bu denetimin otonomi çekirdeği dışındadır; filo kabulü yapılmadı. Uzak uç `1aed6b47` ayrıca incelenmedi.

P07 @ `b34d1005` komut yolu ile ilgili değişiklikler ekler (ayrıntı herkese açık daldan çıkarılmıştır). Plan `Tick(_state)` ve görev `TryUpdate(..., _state)` durur. HYDRA-001 P07’de açıktır.

## Ölçülebilir kabul kriterleri

- Son nokta görevi, kabul yarıçapı içinde ve hız sınırı altında tamamlanmalı. ARAZİ ve Demirağ için sınır 0.50 m/s.
- Derinlik görevi hedef derinlikte, dikey hız sınırı altında tamamlanmalı.
- Engel senaryosunda gövde açıklığı en az `Planning:SafetyMarginMeters` (1.0 m) olmalı.
- GPS’siz yatay nokta görevi hareket üretmemeli; varsayılan host’ta da.
- `EstimatedOnly` koşusunda `DecisionTruthReadCount` artmamalı; görev ve plan kestirim konumunu kullanmalı.
- Yelkin nokta görevi ya tamamlanmalı ya da adlandırılmış ret vermeli.
- Üretim kontrolcüsü basamak yanıtında aşım, yerleşme ve kalıcı hata ayrıca raporlanmalı. `HydF05_04` bu raporun yerine geçmez.
- Windows ve Ubuntu’da aynı kabul paketi geçmeli.

Ayrıntı: denetçi teslim dosyası (bu yayın paketine alınmadı): `HYDRA_acceptance.csv`.

## Çalıştırılan ve çalıştırılmayan testler

Kurulum, depo dışında:

- .NET SDK 8.0.428 kuruldu. Tam çözüm derlemesi `StudioAppViewModel.Vehicles.cs` satır 121’de CS1003 ile düştü. Bu dosya koleksiyon yayılımı kullanır; SDK 8.0.428 bunu derlemedi.
- Testler SDK 9.0.321 ile, hedef `net8.0` kalarak derlendi. CI `8.0.x` kullanır; CI’nin hangi 8.0 yamasıyla geçtiği bu turda yeniden kurulmadı.
- Rust 1.83.0 `hydrust-core` içinde `f64::abs` bulamadı (`no_std`). `hydrust-host` Rust 1.84.0 ile derlendi.

Bu turda çalıştırılanlar:

| Ağaç | Komut | Sonuç |
|---|---|---|
| main | `dotnet test` Core.Tests | 113 geçti |
| main | Runtime.Tests | 50 geçti |
| main | Architecture.Tests | 26 geçti |
| main | Autonomy.AcceptanceTests | 77 geçti, 2 atlandı (`RuntimeShadow_PacedMeasurement`, `RuntimeOnly_UninterruptedSoakMeasurement`) |
| PR #37 | Core.Tests | 191 geçti |
| PR #37 | Runtime.Tests | 67 geçti |
| PR #37 | Autonomy.AcceptanceTests | 102 geçti, 3 atlandı (aynı iki soak ve `TwinCausality_FixedPassiveActive_AgainstNoTwin`) |
| main ve PR #37 | `--sil-route` aile ölçümleri | yukarıdaki tablo |

Çalıştırılmayanlar:

- Tam `Hydronom.sln` testi, Studio ve wgpu.
- Windows üzerinde herhangi bir test.
- 3 saatlik soak ve 8 saatlik soak.
- PR #37 sekiz araç kampanyasının CSV yeniden hesabı.
- Hareketli engel, dar geçit, çıkmaz, U dönüş, ters hareket, akıntı.
- Varsayılan host gözlenebilirlik ölçümü: geçici probe `System.Text.Json` 9.0 yükleyemediği için başlamadı.
- Blue Horizon filo senaryosu ve P07 güvenlik paketi.
- Resilience Lab.

CI, bu turda yeniden okunan önceki kayıttır, yerel koşu değildir:

- `main` Foundation, HydRust, SIL render: success. Offline lab: failure, `Negative04b`.
- PR #37 Windows Foundation: failure, `HydF05_04`, `HYDRUST_HOST_READ_TIMEOUT`. Ubuntu ve push Foundation: success.

Geliştirici kaydı, bağımsız kanıt değildir: PR #37 gövdesi, `docs/autonomy/EIGHT_VEHICLE_CAMPAIGN.md`, Studio README aile tablosu.

İlk tam çözüm derlemesi ve Rust 1.83 denemesi başarısız oldu. Sonraki hedefli derlemeler ve testler yukarıdaki gibi tamamlandı.

## Korunması gereken kararlar

- Canlı süreç ile SIL aynı `RuntimeAutonomyHost.StepOnceAsync` yolunu kullanır.
- Aktüasyon `SimulationActuationGate` üzerinden tek yazıcıdır. HydRust açıkken C# tahsisine düşülmez.
- `EstimatedOnly` karar okuması kestirim yoksa gerçeğe düşmez.
- `--sil-route` gözlenebilirlik kapısını açar; Derun yatay nokta görevi bu yolda hareket etmedi.
- Görev revizyonu değişince eski gözlem yeni görevi güncellemez.
- Mock dışı motor ve seri aktüatör çıkışı başlangıçta reddedilir.
- PR #37 `AutonomyState` ve `ArrivalRule` yönü doğrudur; birleşmeden önce derinlik kabulü ve Windows CI kapanmalıdır.

## Bölüm 20 — otonomi, navigasyon, kontrol, görev

1. Bugün ne yapabiliyor? Simülasyonda bazı araçlar nokta veya derinlik görevi yürütür. Ailelerin hepsi aynı görevi bitirmez.
2. Yalnız kodda olanlar: `PerceptionAware3DPlanner`, `SingleDecisionChainCoordinator`, `NavCore` yok.
3. Runtime’a bağlı olanlar: analiz, plan, görev, karar, kontrol, limiter, aktüasyon kapısı.
4. Bu turda `main` sil-route: Mavera, MK1, ARAZİ nokta görevini bitirdi; Demirağ ve derinlik görevleri erken bitti; Yelkin bitmedi; Derun yatay nokta ve quadrotor kesildi.
12. Uzun süreli aktif görev: soak testleri atlandı; bu turda ölçülmedi.
17. Fiziksel testten önce: varış kuralı, EstimatedOnly durum kaynağı, engel açıklığı, gözlenebilirlik varsayılanı, üretim kontrol bütçesi, Windows HydRust zaman aşımı.
18. Donanımsız yapılabilecekler: yukarıdaki SIL kabul maddeleri.
19. Gerçek ölçüm isteyenler: profil kütle, sürükleme, itki ve rüzgâr katsayıları. Profillerdeki değerler bu turda ölçüm kaynağı olarak doğrulanmadı.
20. Yol haritasında eksik görülenler: hareketli engel kabulü, dönüş yarıçapı kabulü, üretim kontrolcü basamak testi.
21. Gereksiz karmaşıklık: karar sonrası ikinci niyet katmanı ve test-only koordinatör.
25. 90 gün sırası: varış ve durum kaynağı, engel açıklığı, gözlenebilirlik varsayılanı, Yelkin ve derinlik kabulü, üretim kontrol ölçümü, sonra zorlu parkur.

Diğer Bölüm 20 soruları fizik, öğrenme, donanım ve filo içindir; bu rapor onları cevaplamaz.

## Hazırlık

`main`: Otonomi R4, Navigasyon R3, Kontrol R3, Görev yönetimi R3.

PR #37: Otonomi R4, Navigasyon R4, Kontrol R4, Görev yönetimi R4.

Gerekçe denetçi teslim dosyası (bu yayın paketine alınmadı): `HYDRA_readiness.csv` içindedir. Yüzde verilmedi.

## Devam özeti

Açık iş: HYDRA-004 varsayılan host ölçümü; HYDRA-013 PR #37 üzerinde açık; hareketli engel ve U dönüş koşuları; Windows `HYDRUST_HOST_READ_TIMEOUT` tekrarı; Blue Horizon uç `1aed6b47`; üretim kontrolcü basamak ölçümü. Çapraz denetim yapılmadı.

Bulgu dosyası: denetçi teslim dosyası (bu yayın paketine alınmadı): `HYDRA.csv`. 16 bulgu: 3 P0, 6 P1, 6 P2, 1 P3.
