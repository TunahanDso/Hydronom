# HYDRA otonomi ve kontrol denetimi

> **Yayın notu (koordinatör):** Bu dosya denetçinin özgün raporudur; içerik değiştirilmedi. Yalnız herkese açık depo için güvenlik ayrıntıları ve yerel çalışma yolları çıkarıldı. İncelenen commit SHA'ları korunmuştur. HYDRA'nın son raporu yayımlanır.

Denetçi: HYDRA. Depo: `TunahanDso/Hydronom`. Bu rapor salt okunur incelemedir. Depo kaynakları değiştirilmedi, commit, push veya PR açılmadı. Çapraz denetim yapılmadı.

Bulgular: `findings/HYDRA.csv`. Hazırlık: `findings/HYDRA_readiness.csv`. Kabul: `findings/HYDRA_acceptance.csv`. Ölçüm betiği, senaryo tanımları ve ham kayıtlar `findings/HYDRA_evidence.zip` içindedir.

## İncelenen SHA’lar

| Rol | Ref | SHA | Not |
|---|---|---|---|
| Birincil | `main` | `44c663533402305c7f611c56434aad2d34491bf5` | Yerel HEAD bu SHA |
| PR #37 | `development/autonomy-core-p04` | `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` | Taslak. Base `main` @ `44c66353` |
| Entegrasyon | `development/autonomy-integration` | `9b0e57db9d7653e96489bd9ff6fd4b9e1b5599a0` | `main` atası. Açık bulguları düzeltmez |
| Blue Horizon, atanan | `development/operation-blue-horizon` | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | PR #37 commit’ini içerir |
| Blue Horizon, uzak uç | aynı dal | `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` | Satır satır denetlenmedi |
| P07 | `development/system-integrity-p07` | `b34d100593a2a4426144cb5c77c9fac0241d3734` | Plan ve görev hâlâ `_state` kullanır |

## Temel araştırma sorusu

Hydronom bazı araçlarda simülasyon içinde nokta veya yükseklik görevi yürütebiliyor. Farklı araçlarda aynı varış kuralıyla, kestirimle ve engel payıyla tutarlı karar verdiği gösterilmiş değildir.

Ölçümlerde `--sil-route` ve `--sil-session`, seed 1337, üretim `RuntimeAutonomyHost` yolu:

- Mavera düz nokta: `main` 324 adımda, hız 0.282 m/s; sonra 25 s’de hız 0.007 m/s, hata 0.102 m. PR #37 247 adımda, hız 0.350 m/s; sonra hata 0.011 m.
- ARAZİ: `main` 0.872 m/s ile tamamlandı ve 20 s sonunda x=18.62, hız 0.872 m/s. PR #37 0.436 m/s ile tamamlandı ve 20 s sonunda hata 4.01 m, hız hâlâ 0.436 m/s. Varış hızı iyileşti; tamamlandıktan sonra durma yok.
- Demirağ: `main` 4.316 m/s ile tamamlandı, z 6.169 m’ye çıktı, sonra z=0 ve Fz=0. PR #37 0.487 m/s ile tamamlandı, sonra z=5.061 m, hız 0.019 m/s, Fz yaklaşık 85 N.
- Derun derinlik: her iki ağaçta hedef −2 m’ye inmeden tamamlandı. Ayrıntı HYDRA-013.
- Quadrotor: `main` kapı özeti `REJECTED(DepthHold): PROFILE_CAPABILITY_MISSING:Heading`. PR #37 kalkışı tamamladı, z=4.992 m.
- Yelkin: `main` 80 s’de bitmedi, son x=22.239. PR #37 15.05 s’de tamamlandı; görev silinince tekne 80 s’de x=67.45’e gitti.
- Dar geçit, çıkmaz, U dönüş, akıntı ve hareketli engel bu turda koşuldu. Matris aşağıdadır.

Gerçek araç, HIL ve saha kanıtı yoktur. En yüksek kanıt bu turdaki SIL süreç ölçümüdür (E4).

## Gerçek otonomi çağrı zinciri

`main` @ `44c66353`:

1. `Program.RunRuntimeAsync` → `RuntimeAutonomyHost.RunLoopAsync` → `StepOnceAsync`.
2. `--sil-route` ve `--sil-session` aynı host’u kullanır.
3. Analiz: `AdvancedAnalysis.Analyze`.
4. Plan: `RuntimePlanningHost.Tick(_state)` → `DirectGlobalPlanner` → `CorridorLocalPlanner` → `SimpleTrajectoryGenerator`. `Program.cs` satır 548.
5. Görev: `RuntimeTaskAuthority.TryUpdate(..., _state)`. `Program.cs` satır 665.
6. Karar durumu: `Runtime:DecisionStateMode=EstimatedOnly` ise kestirim, değilse `ReferenceSilTruthAllowed`. `Program.cs` 255–258.
7. `MissionObservabilityGate.Evaluate`. Kesme yalnız `Runtime:EnforceMissionObservability=true`. Varsayılan false, satır 390. Kesme 691–695.
8. `AdvancedDecision.DecideIntent`. Host niyeti kaçış, sapma, `HoldPosition` veya plan referansı ile değiştirebilir.
9. `PlatformControlModule.Update` → `DecisionChainGuard` → `SimulationActuationGate` → `SafetyLimiter` → HydRust veya `ActuatorManager`.
10. Tazelik: `SimulationActuationGate.MaxControlAgeMs = 500`. `SimulationActuationGate.cs` satır 28. `Program.cs` 893 niyet yaşını bu sabitle denetler.

`NavCore` adlı sembol yoktur. `SingleDecisionChainCoordinator` ve `PerceptionAware3DPlanner` üretim host’unda kurulmaz.

PR #37 @ `7e52a5b8`: `AutonomyState` (`Program.cs` 207) `EstimatedOnly` iken kestirimi döner. Görev `TryUpdate` satır 644, plan `Tick` satır 989. Global planlayıcı `ObstacleAwareGlobalPlanner`. Gözlenebilirlik varsayılanı hâlâ false, satır 414.

## Bölüm 7 A — karar mimarisi

| Madde | main | PR #37 |
|---|---|---|
| Tek otoriter zincir | Üretim yolu `DecideIntent` sonra host üzerine yazmasıdır. `SingleDecisionChainCoordinator` yalnız testtedir (HYDRA-014). | Aynı host üzerine yazması durur; kaçış `decisionState` kullanır. |
| Çelişen üreticiler | Karar sonrası geometri kaçışı, sapma ve sert blok `HoldPosition` niyeti değiştirir (`Program.cs` 756–837). | Üzerine yazma durur. |
| Eski karar | Niyet yaşı `MaxControlAgeMs` 500 ms. Aşılırsa `CONTROL_INTENT_UNAVAILABLE`. | Aynı sabit. |
| Görev iptali | `RuntimeTaskAuthority` görevi temizler. İptal sonrası eski niyetin uygulanmadığı bu turda ayrı süreçle ölçülmedi. | `TARGET_UNREACHABLE` ile iptal ölçüldü: çıkmazda 11 s civarı `Phase=Aborted`. |
| Görev değişimi | Revizyon değişince eski gözlem yeni görevi güncellemez. | Aynı kilit, durum kaynağı `AutonomyState`. |
| Görev sahipliği | `RuntimeTaskAuthority` tek yazıcıdır. | Aynı. |
| Geçiş koşulları | Ara nokta `FlyThrough` olarak geçer; bu ara nokta için beklenen davranıştır. Son nokta hız bakmadan tamamlanır. | `ArrivalRule` son noktada hız ister. Yelkenli `CanStop=false` ise hız sınırı yoktur (`ArrivalRule.cs` 138, `Program.cs` 262). |
| Salınım | Bu turdaki düz ve engel koşularında niyet salınımı sayılmadı. | Çıkmazda `PLAN_NO_ROUTE` tutması iptale kadar sürdü; salınım görülmedi. |
| Deadlock / livelock | Çıkmazda `main` 80 s `HoldPosition` / `PLAN_HARD_COLLISION_GUARD` kaldı, iptal yok. | Çıkmazda iptal etti ve durdu. |
| Gereksiz HoldPosition | Sert blokta tutma vardır. Derun yatay nokta `--sil-route` üzerinde kapı ile durur; bu gerekli tutmadır. | Aynı kapı `--sil-route` üzerinde açıktır. |
| Erken tamamlanma | ARAZİ, Demirağ, Derun derinlik. HYDRA-002 ve HYDRA-013. | ARAZİ ve Demirağ varış hızı düştü. Derun derinlik açık kaldı. |

## Bölüm 7 B — navigasyon

| Madde | main | PR #37 |
|---|---|---|
| Global planlama | `DirectGlobalPlanner` iki nokta, açıklık sonsuz. | `ObstacleAwareGlobalPlanner` köşe yolu. |
| Yerel planlama | `CorridorLocalPlanner` üretimde. | Aynı yerel katman, global yol engeli dolaşır. |
| Yol takip | `SimpleTrajectoryGenerator` ve kontrolcü bakış noktası. Mavera düz noktada yerleşti. | Aynı takip, daha kısa sürede yerleşti. |
| Yeniden planlama | Duvar koşusunda araç dolandı, 1308 adım. | Aynı duvar 343 adım. |
| Dinamik engeller | `DynamicObstacleMap` plana bağlı değil. | `--sil-session` hız alanı okur. Bu turun koşusunda engel yola girmedi. |
| Dar geçiş | İki daire, merkezler y=±2.4, yarıçap 1.0. Geçit genişliği 2.8 m, Mavera yarıçapı 0.78 m. `main` 90 s’de bitmedi, en küçük gövde açıklığı 0.015 m. | 381 adımda bitti, açıklık 1.241 m. Araç geçitten geçmedi, iki dairenin dışından dolaştı (y en az −5.55 m). 2.8 m geçitte 0.78 m gövdeyle en fazla 0.62 m açıklık mümkündür, bu yüzden 1.0 m payla geçiş zaten olanaksızdır. Dar geçitten geçme kabiliyeti bu koşuyla gösterilmedi. |
| Çıkmaz | Üç daire hedefi kapatır. `main` yerinde kaldı, iptal yok. | `TARGET_UNREACHABLE:NO_ROUTE:d1`, konum başlangıçta kaldı. |
| U dönüş | Hedef (−8, 0). `main` 394 adımda tamam, hız 0.287 m/s. | 237 adımda tamam, hız 0.350 m/s. |
| Ters hareket | Mavera `canReverse` true. U dönüş koşusu geri gitmeyi ayrıca ayırmadı; araç döndü. | Aynı. |
| Dönüş yarıçapı | Planlayıcı kinematik yarıçap kullanmaz. Mavera U dönüşü bu yarıçap olmadan bitti. ARAZİ U dönüşü koşulmadı. | `NO_TURNING_ROOM` kodda vardır; ARAZİ ile ölçülmedi. |
| Gövde geometrisi | Plan daire yarıçapı kullanır. `Planning:VehicleRadiusMeters` varsayılanı 0.75; `runtime.json` 0.75. | Aynı yarıçap alanı. |
| Engel mesafesi | `runtime.json` `Planning:SafetyMarginMeters` 1.0. Duvar açıklığı 0.228 m. | Duvar 1.064 m, iki engelli koşuda dıştan dolaşarak 1.241 m. İkisi de 1.0 m üstünde. |
| Yörünge fizibilitesi | Yörünge iki noktalı kaldığı duvar koşusunda süre 65 s. | Daha kısa yol. Ayrı ivme fizibilite ölçümü yok. |
| Gelecek konum | `main` `--sil-session` engel kaydı hız okumaz (`Program.SilSession.cs` 685). | Hız okunur (`Program.SilSession.cs` 683). `--sil-route` her iki ağaçta hız alanı taşımaz (`SilObstacleV1`). |

## Araç bazlı kontrol

Kontrolcü `PlatformControlModule`. Kazançlar `PlatformControlModule.cs` 21–45: `MaxFxN` 24, `MaxFyN` 12, `MaxFzN` 35, `MaxTzNm` 8, `HeadingKp` 0.028, `HeadingKd` 0.010, `SpeedKp` 0.65, `SpeedKd` 0.12, ileri besleme 4.00 N/(m/s) ve 0.50 N/(m/s)², `DepthKp` 0.85, `DepthKd` 0.22. `ClampCommand` 148–163 bu tavanları uygular. İrtifa integrali `PlatformControlModule.Stabilization.cs` 16–17: `Ki` 12 N/(m·s), tavan 45 N; yalnız hover trim varken ve koşullu (satır 59–85). `HoldDepth` false ise integral sıfırlanır ve Fz 0 kalır (satır 97–100).

`SafetyLimiter` kurucusu deadband 0.03 N / 0.015 N·m (`SafetyLimiter.cs` 53–60). Üretim kurulumu `Program.Modules.cs` 170–171: surge slew 40 N/s, yaw 15 N·m/s. Dikey yetkisi olan profilde Fz slew ayrıca yükseltilir (174–191).

Yerleşme tanımı bu denetimin kuralıdır, depo sabiti değildir: hata ≤ 0.75 m ve hız ≤ 0.35 m/s, 1.0 s boyunca. 0.75 m, `TaskCompletionCriteria` rota yarıçapıdır. 0.35 m/s, `appsettings.json` `ScenarioRuntime:MaxArrivalSpeedMps` değeridir. `--sil-route` senaryo koşucusunu açmaz; bu hız yalnız ölçüm eşiğidir.

| Araç | Aşım | Yerleşme | Kalıcı hata | Doyum | Not |
|---|---|---|---|---|---|
| Mavera main | Tolerans dışına taşma 0 | 16.0 s | 25 s sonunda 0.102 m | max oran 0.351 | Diferansiyel itki, 32 N, y=±0.26 m. Yaw tavanı 8 N·m. Düz hatta y≈0. |
| Mavera PR #37 | 0 | 12.35 s | 0.011 m | 0.373 | Aynı kontrolcü, varış kuralı değişti. |
| ARAZİ main | Tamamlandıktan sonra 7.87 m | yerleşmedi | 8.21 m | 0.060 | Dört tekerlek, 95 N. Tamamlanınca görev silindi, araç 0.872 m/s ile sürdü. |
| ARAZİ PR #37 | 20 s sonunda hata 4.01 m | yerleşmedi | 3.81 m | 0.055 | Varış 0.436 m/s. Durma yine yok. |
| Demirağ main | z max 6.169, aşım 1.169 m | yerleşmedi | 5.0 m (yere indi) | 0.752 | Tamamlanınca `CurrentTask=null`, `DecideIntent` Idle, Fz=0. |
| Demirağ PR #37 | z max 5.077, aşım 0.077 m | 3.65 s | 0.070 m | 0.752 | Tamamlandıktan sonra `HoldPosition`, Fz yaklaşık 85 N. Hover modu ayrı bir durum makinesi olarak ölçülmedi. |
| Derun derinlik main | hedefe inmedi | 1.15 s kuralı −1.64 m’de tuttu; hedef −2 değil | 0.361 m | 0.333 | 6-DoF gövde. Derinlik PD. Görev silinince dalış durdu. |
| Derun derinlik PR #37 | hedefe inmedi | aynı kural −1.70 m’de | 0.302 m | 0.333 | Aynı erken tamamlanma. |

Bozucu: Mavera, kuzey akıntı 0.4 m/s, hedef (12, 0). `main` tamamlandı, varışta y=0.551 m. PR #37 tamamlandı, varışta y=0.701 m. İkisi de |y| ≤ 1.0 m ölçütünde kaldı. Bu, akıntı reddinin tek koşusudur.

Gecikme: kontrol 50 ms tik. Niyet 500 ms’den eskiyse uygulanmaz. Aktüatör gecikmesi bu turda ayrı ölçülmedi.

Anti-windup yatay hızda yoktur. Doyum oranı telemetriden alındı; 1.0’a ulaşan koşu bu tabloda yoktur. En yüksek oran quadrotor PR #37 kalkışında 0.880.

### Araç özelinde

**Mavera.** İki itici, diferansiyel yaw. Düz noktada y sapması milimetre düzeyinde kaldı. Duvar ve iki engelli koşuda `main` payı tutmadı; PR #37 tuttu. U dönüş tamamlandı. Akıntıda y 0.55–0.70 m.

**Derun.** GPS yok. Yatay nokta `--sil-route` üzerinde kapı keser. Derinlik görevi 3B mesafe veya 0.75 m dikey yarıçap ile erken biter. 6-DoF fizik modeli `underwater_6dof_basic_v1`. Bu koşuda x ve y 0 kaldı; yatay sapma görülmedi.

**Demirağ.** VTOL 6-DoF. Kalkış irtifa döngüsü `HoldDepth` ile çalışır. `main` tamamlanınca görev silinir, niyet Idle olur, kaldırma sıfırlanır, araç yere iner. PR #37 tamamlanınca tutmayı sürdürür. İleri uçuşa geçiş bu turda koşulmadı; profil notu geçişin modellenmediğini söyler, o not kanıt değildir. Hover, PR #37 sonunda 0.019 m/s ile görüldü.

**ARAZİ.** Tekerlek tahriki. Kayma katsayısı `SilSession:GroundSlipFactor` ile verilebilir; `--sil-route` bu alanı taşımaz. Kayma bu turda ölçülmedi. Düz noktada tamamlanma hızı yüksek, sonra durmama ölçüldü.

**Yelkin.** Motor itkisi 0. Dümen ve yelken vinci. `main` `ApplySailEnvironment` dümeni yaw isteğinin 5 katı derece yapar (`Program.SilReserve.cs` 198). Yelken rehberliği yoktur. Koşu hedefi geçti, 80 s sonunda x=22.239, niyet hâlâ Navigate, dümen −30°. PR #37 `ApplySailGuidance` ekler. Ölçülen örnek: `SAIL:Direct windAngle=88 leeway=13`. Kontra ve kavança bu rüzgâr ve hedefte gerekmedi; rüzgâra karşı bacak koşulmadı. Tamamlandıktan sonra tekne duramaz; 80 s sonunda x=67.45.

**Quadrotor.** Dört rotor yalnız +Z. `reactionTorquePerNewtonM` etiketi yok, katsayı 0 (`VehicleThrusterProfile.cs` 43–50). `main` `DepthHold` başlığı kontrol edilebilir ister; kapı `PROFILE_CAPABILITY_MISSING:Heading` der. PR #37 `DepthHold` için kontrol edilen ekseni yalnız dikey yapar (`MissionObservabilityGate.cs` 74–76). Kalkış bitti.

## En önemli karar ve navigasyon hataları

1. **HYDRA-002 (P0, kısmen düzelmiş).** `main` varışı hız bakmadan tamamlar. ARAZİ ve Demirağ ölçümü durur. PR #37 varış hızını düşürür; ARAZİ tamamlandıktan sonra yine durmaz. Bu yüzden durum Fixed In Branch değildir.
2. **HYDRA-001 (P0, dalda düzelmiş).** `main` `EstimatedOnly` iken plan ve görev `_state` okur. Derun `--sil-session` yatay nokta (8, 0, −1), `EstimatedOnly` ve kapı kapalı: `main` 7.55 s’de `MissionCompleted` verdi; o anda gerçek x=6.52 m, kestirim x=0 m (`xy=unavailable_placeholder`). `decisionTruthReadCount` bu koşuda da 0’dı, yani bu sayaç plan ve görev okumalarını yakalamıyor. PR #37 aynı koşuda görevi tamamlamadı (`MissionTimeout`, 12 s).
3. **HYDRA-013 (P1, açık).** Derinlik erken biter. Kök neden aşağıda.
4. **HYDRA-004 (P1, açık).** Varsayılan `--sil-session` gözlenebilirlik kapalıyken Derun yatay noktayı tamamladı.
5. **HYDRA-003 (P1, dalda düzelmiş).** `main` duvar açıklığı 0.228 m. PR #37 1.064 m.
6. **HYDRA-011 (P1, kısmen).** `main` yelken rehberliği yok. PR #37 görevi bitirir, sonra tekne uzaklaşır.
7. **HYDRA-005 (P1).** Ara noktanın durmadan geçmesi hata değildir. `main` `--sil-session` son noktayı gerçek konum ve 1.5 m yarıçapla, hız bakmadan ilerletir. Önem P0’dan P1’e indirildi.

## Kök nedenler

**HYDRA-013.** `main` `--sil-route` dikey bacak `TaskDefinition.Route("StudioDepth")` kurar (`Program.SilRoute.cs` 260–264). Bu `FollowRoute` olur; yarıçap 0.75 m (`TaskDefinition.cs` 279–282). Varış `Distance3D` ≤ eşik (`AdvancedTaskManager.cs` 647 ve 665). Hız `ComputeSpeedMps` ile 3B hızdır (`Helpers.cs` 143–154) fakat varış koşuluna girmez. Ölçüm: görev mesafesi 0.672 m, gerçek |z+2|=0.651 m, hız 0.413 m/s.

PR #37 dikey bacak `DiveToDepth` kurar ve yarıçapı `DefaultToleranceM` 0.75 yapar (`Program.SilRoute.cs` 352 ve 365). `DiveToDepth` kendi varsayılanı 0.25 m’dir (`TaskDefinition.cs` 353–356); sil-route bunu 0.75 ile ezer. `ArrivalRule.IsVerticalOnly` dikey hatayı kullanır. Hız, görev yöneticisine verilen durumun hızıdır; `--sil-route` `EstimatedOnly` olduğu için bu kestirim hızıdır. Tamamlanma adımında gerçek vz −0.508 m/s, kestirim vz −0.483 m/s, kestirim |z+2|=0.649 m. Sınır `clamp(0.75/1.5, 0.1, 0.5)=0.50` m/s. Kestirim hızı sınırın altında kaldığı için görev bitti. Görev silinince dalış durdu; 15 s sonunda z −1.698 m.

**HYDRA-012.** Ölçülen kapı özeti `REJECTED(DepthHold): PROFILE_CAPABILITY_MISSING:Heading`. `UNSUPPORTED_CAPABILITY` bu koşuda görülmedi. Neden: rotorlar dikey, tepki torku etiketi yok, yaw yetkisi 0.05 eşiğinin altında kalır.

**HYDRA-011.** `main` yelkenliye motor teknesi gibi niyet verir. Rüzgâr kuzey 5 m/s, hedef doğuda. Tekne hedefe 0.75 m girmeden geçti ve x=22’ye gitti. PR #37 rüzgâr açısına göre başlık yazar ve görevi 15 s’de bitirir.

**Demirağ z=0.** `CompleteCurrentRoutedTask` `CurrentTask=null` yapar (`AdvancedTaskManager.Transitions.cs` 337–341). Görev yokken `DecideIntent` `ControlIntent.Idle` döner. `HoldDepth` false olunca Fz 0. Ölçüm: tamamlanma ve 20 s sonunda Fz=0, z=0.

**MaxControlAgeMs.** 500 ms. `SimulationActuationGate.cs` satır 28.

**CS1003.** Depoda `global.json` ve `LangVersion` yoktur. CI `foundation.yml` `dotnet-version: 8.0.x` kurar. `main` Foundation günlüğü SDK 8.0.428 ile `Hydronom.Studio.Client` derlemesinin geçtiğini yazar. Bu VM’de aynı SDK 8.0.428, `StudioAppViewModel.Vehicles.cs` satır 121’de CS1003 verdi. Satır koleksiyon yayılımı `..` kullanır. Yerel yeniden üretim başarısızdır; CI kaydı aynı SDK numarasıyla başarılıdır. Farkın nedeni bu turda kapanmadı. Testler SDK 9.0.321 ile, hedef `net8.0` kalarak koştu.

## Zorlu parkur matrisi

Geçit ölçütü her satırda yazılıdır. Açıklık payı `runtime.json` `Planning:SafetyMarginMeters` 1.0 m.

| Parkur | Ölçüt | main | PR #37 |
|---|---|---|---|
| İki engel arası geçit, Mavera | Tamamlanmalı ve gövde açıklığı ≥ 1.0 m. 2.8 m aralıkta bu pay geometrik olarak mümkün değil | Kalmadı: 90 s, açıklık 0.015 m | Geçti: 19.05 s, açıklık 1.241 m, engellerin dışından dolaşarak |
| Tek engel, yarıçap 1.2 m | Aynı | Kalmadı: bitti, açıklık 0.228 m | Geçti: açıklık 1.064 m |
| Çıkmaz | Çarpışmadan durmalı ve adlandırılmış ret vermeli | Kalmadı: 80 s yerinde, iptal yok | Geçti: `TARGET_UNREACHABLE:NO_ROUTE:d1` |
| U dönüş, hedef (−8, 0) | Tamamlanmalı, hız ≤ 0.50 m/s | Tamam, hız 0.287 m/s | Tamam, hız 0.350 m/s |
| Akıntı 0.4 m/s kuzey | Tamamlanmalı ve \|y\| ≤ 1.0 m | Geçti, y=0.551 m | Geçti, y=0.701 m |
| Hareketli engel | Çarpışma 0 ve açıklık ≥ 1.0 m, engel yolu kesmeli | Oturum tamam, çarpışma 0, en küçük açıklık 1.588 m. Engel yolu kesmedi. `main` oturumu hız alanını okumaz. | Oturum tamam, açıklık 1.684 m. Engel yolu kesmedi. Kaçınma kanıtlanmadı. |
| Yelkin, rüzgâr 5 m/s | Tamamlanmalı veya adlandırılmış ret | Kalmadı: 80 s, x=22.239 | Görev tamam. Sonra tekne durmadı. |
| `--sil-route` hareketli engel | — | Arayüz hız alanı taşımaz | Aynı, `SilObstacleV1` hız taşımaz |

Ters hareket ayrı bir geri hedef olarak koşulmadı. U dönüş Mavera’nın dönebildiğini gösterir; geri manevra ayrılmadı.

## Kontrol kararlılığı

Üretim yolu `PlatformControlModule` + `SafetyLimiter` + `RuntimeAutonomyHost`. `HydF05_04` bu ölçümün yerine geçmez.

- Mavera her iki ağaçta yerleşti. Aşım yok. Kalıcı hata PR #37’de daha küçük.
- ARAZİ her iki ağaçta yerleşmedi. PR #37 tamamlanma hızını 0.872’den 0.436 m/s’ye indirdi; 20 s sonra araç hâlâ hareketliydi.
- Demirağ `main` aştı ve düştü. PR #37 aşımı 0.077 m, yerleşme 3.65 s, kalıcı hata 0.070 m.
- Derun derinlik her iki ağaçta hedefe yerleşmeden görev bitti; sonra hata 0.30–0.36 m kaldı.
- Kararlılık hükmü: Mavera düz nokta ve PR #37 Demirağ hover bu koşularda yerleşti. ARAZİ durması ve Derun derinlik yerleşmesi gösterilmedi.

## Bölüm 7 E — alternatif algoritmalar

Hesap maliyeti niteldir. Bu turda alternatifler çalıştırılmadı.

| Araç | Mevcut | Alternatif | Maliyet | Beklenen fayda |
|---|---|---|---|---|
| Mavera | Düz veya köşe global yol, PD yaw/hız, diferansiyel tahsis | Pure Pursuit veya Stanley; dar geçitte Hybrid A* | Pure Pursuit düşük. Hybrid A* orta, ızgara gerekir | Rota takibinde bakış hatası. Engel dolaşmada `main` için asıl kazanç global yolun engeli görmesidir; PR #37 bunu zaten gösterdi |
| Derun | Derinlik PD, yatay görev kapıda | Derinlik için küçük MPC | MPC orta, model ister | Erken varış kuralı düzelmeden MPC derinlik hatasını kapatmaz. Önce varış kuralı |
| Demirağ | İrtifa PD + koşullu integral | LQR irtifa/tutum | LQR düşük-orta | Hover için mevcut döngü PR #37’de yerleşti. LQR, görev silinince Fz=0 sorununu çözmez |
| ARAZİ | Diferansiyel tekerlek, PD | Stanley + kayma sınırı | Düşük | Durma ve kayma. Kayma bu turda ölçülmedi; önce durma kuralı |
| Yelkin | `main` yelken rehbersiz; PR #37 rüzgâr açısı başlığı | VMG için kutup diyagramı | Düşük | Rüzgâra karşı ilerleme. Bu tur yalnız yan rüzgâr ölçtü |
| Quadrotor | Dikey rotor, yaw tepki torku profilde yok | Ayrı bir planlayıcı gerekmez | — | Önce yaw katsayısı veya kapı kuralı |

A*, D* Lite, Theta*, RRT*, NMPC, LQG, Velocity Obstacles ve ORCA bu ailelerin ölçülen hatalarını ilk sırada kapatmaz. Hareketli engel kesişen bir koşu olmadan ORCA önerilmez.

## Öncelikli öneriler

1. **Derinlik varışını dikey tolerans ve gerçek dikey hızla kapat.** Problem: HYDRA-013. Neden: görev −2 m’ye inmeden biter. Uygulama: sil-route yarıçapını `DiveToDepth` 0.25 m yap veya ayrı derinlik toleransı kullan; hızı hakem gerçek dikey hızla da denetlesin. Doğrulama: \|z+2\| ≤ 0.25 m ve \|vz\| ≤ 0.50 m/s. Alternatif: görev silinince dalışı sürdürme. Efor: S.
2. **Tamamlanan görevden sonra duramayan aracı tut.** Problem: ARAZİ ve Yelkin görev bitince uzaklaşır. Neden: görev silinince niyet Idle. Uygulama: durabilen araçta tamamlanmadan sonra hız sıfırlanana kadar tut. Doğrulama: ARAZİ 10 s sonra hız ≤ 0.35 m/s. Alternatif: görevi silme, hold bırak. Efor: S.
3. **EstimatedOnly tüketicilerini kestirime bağla.** Problem: HYDRA-001. Neden: `main` `EstimatedOnly` oturumunda kestirim x=0 iken görev gerçek konuma göre tamamlandı. Uygulama: PR #37 `AutonomyState` değişikliğini birleştir. Doğrulama: HYDRA-A15; kestirim hedef dışındayken görev bitmemeli. `decisionTruthReadCount` tek başına yeterli ölçüt değildir. Alternatif: yolu ReferenceSil diye etiketle. Efor: M.
4. **Gözlenebilirlik kapısını varsayılan aç.** Problem: HYDRA-004. Ölçüm: varsayılan oturum GPS’siz yatay noktayı bitirdi; kapı açıkken `SUSTAINED_OBSERVABILITY_BLOCKED`. Uygulama: varsayılanı true yap. Doğrulama: HYDRA-A09. Alternatif: kapalıysa telemetride zorunlu uyarı. Efor: S.
5. **Global planı engel farkındalıklı tut.** Problem: `main` açıklık 0.228 m. Uygulama: PR #37 planlayıcısını aynı duvar ve iki engelli koşu ölçütüyle CI’ye koy. Doğrulama: açıklık ≥ 1.0 m. Efor: M.
6. **Yelkenli tamamlanmasını ayrı yaz.** Problem: PR #37 görevi bitirir, tekne duramaz. Uygulama: tamamlanmayı geçiş olarak raporla; nokta tutma iddiası yazma. Doğrulama: HYDRA-A07. Efor: S.
7. **Kesişen hareketli engel koşusu ekle.** Problem: bu turun engeli yola girmedi. Uygulama: başlangıç y ve hızı yolu kesecek şekilde seç. Doğrulama: çarpışma 0 ve açıklık ≥ 1.0 m. Efor: S.

## Claude çalışmasının bağımsız denetimi

Claude’un alanı otonomi çekirdeği, runtime, navigasyon ve görev yönetimidir. Zincir üretim host’unda çalışır.

PR #37:

- `AutonomyState` kodda vardır. `EstimatedOnly` ve kapı kapalı Derun oturumunda `main` kestirim x=0 iken görevi tamamladı, PR #37 tamamlamadı. Bu, dal düzeltmesini destekler.
- `ArrivalRule` ARAZİ ve Demirağ varış hızını düşürdü. HYDRA-002 tam kapanmadı: ARAZİ sonra durmadı. HYDRA-013 açık kaldı; 0.508 m/s gerçek hız, kestirim 0.483 m/s ile sınırın altında kaldı.
- Engel açıklığı duvarda 1.064 m, iki engelli koşuda dıştan dolaşarak 1.241 m.
- Çıkmazda adlandırılmış iptal ölçüldü.
- Quadrotor kalkışı bu dalda bitti; `main` kapısı başlık yetkisi yüzünden kesti.
- Yelkin görevi bitti; yelkenli duramadığı için hız sınırı kapalıdır (`CanStop`).
- Windows Foundation kırmızısı `HYDRUST_HOST_READ_TIMEOUT`. Bu Linux VM’de yeniden üretilmedi.
- Kampanya belgesi bağımsız kanıt değildir; 66 koşu yeniden üretilmedi.

`development/autonomy-integration` @ `9b0e57db` bu düzeltmeleri taşımaz. Blue Horizon @ `439a5b51` PR #37’yi içerir. P07 @ `b34d1005` plan ve görevi `_state` ile bırakır.

## Ölçülebilir kabul kriterleri

| Kriter | Eşik | Kaynak |
|---|---|---|
| Son nokta yarıçapı | 0.75 m | `TaskCompletionCriteria` FollowRoute, `TaskDefinition.cs` 282 |
| Derinlik sil-route yarıçapı, bugünkü kod | 0.75 m | PR #37 `DefaultToleranceM`; `main` 3B 0.75 m |
| Derinlik kabulü, önerilen | \|z+2\| ≤ 0.25 m | `DiveToDepth` varsayılanı, `TaskDefinition.cs` 356 |
| Varış hızı | ≤ 0.50 m/s | PR #37 `ArrivalRule.MaxSpeedLimitMps` |
| Yerleşme hızı, bu ölçüm | ≤ 0.35 m/s, 1.0 s | `appsettings.json` `MaxArrivalSpeedMps`; 1.0 s denetim kuralı |
| Engel açıklığı | ≥ 1.0 m | `src/Hydronom.Runtime/Configs/runtime.json` satır 41 |
| Oturum yatay varış, main | 1.5 m | `Program.SilSession.cs` 64 |
| Oturum dikey varış | 0.75 m | `Program.SilSession.cs` 65 |
| Demirağ aşımı | z ≤ 5.75 m | hedef 5 m + 0.75 m yarıçap |
| Niyet yaşı | ≤ 500 ms | `MaxControlAgeMs` |

Ayrıntı: `findings/HYDRA_acceptance.csv`.

## Çalıştırılan ve çalıştırılmayan testler

Bu denetimde çalıştırılan test paketleri:

| Ağaç | Komut | Sonuç |
|---|---|---|
| main | Core.Tests | 113 geçti |
| main | Runtime.Tests | 50 geçti |
| main | Architecture.Tests | 26 geçti |
| main | Autonomy.AcceptanceTests | 77 geçti, 2 atlandı |
| PR #37 | Core.Tests | 191 geçti |
| PR #37 | Runtime.Tests | 67 geçti |
| PR #37 | Autonomy.AcceptanceTests | 102 geçti, 3 atlandı |

Ek ölçümler: `--sil-route` kontrol ve parkur koşuları, `--sil-session` gözlenebilirlik ve hareketli engel koşuları. Ham kayıtlar `findings/HYDRA_evidence.zip` içindedir. PR #37 `--sil-session` koşuları `main` ağacındaki profil klasörünü kullandı.

Çalıştırılmayanlar: Windows testi, soak, Studio/wgpu tam çözüm testi, ARAZİ U dönüşü ve kayma, Yelkin rüzgâra karşı bacak, Demirağ ileri uçuş geçişi, kesişen hareketli engel, Blue Horizon filo, P07 paketi, Resilience Lab.

CI kaydı, yerel koşu değildir: `main` Foundation success. PR #37 Windows Foundation failure, `HYDRUST_HOST_READ_TIMEOUT`.

## Korunması gereken kararlar

- Canlı süreç ile SIL aynı `StepOnceAsync` yolunu kullanır.
- Aktüasyon tek yazıcıdır. HydRust açıkken C# tahsisine düşülmez.
- `EstimatedOnly` karar okuması kestirim yoksa gerçeğe düşmez.
- `--sil-route` gözlenebilirlik kapısını açar.
- Görev revizyonu değişince eski gözlem yeni görevi güncellemez.
- PR #37 `AutonomyState`, `ArrivalRule` ve engel farkındalıklı plan yönü doğrudur. Derinlik kabulü ve ARAZİ durması birleşmeden önce kapanmalıdır.

## Bölüm 20

1. Bugün ne yapabiliyor? Simülasyonda Mavera nokta, U dönüş ve akıntılı noktayı bitirir. PR #37 tek engeli ve iki engelli koşuyu 1.0 m payla bitirir. Derun derinlik hedefe inmeden biter.
2. Yalnız kodda olanlar: `PerceptionAware3DPlanner`, `SingleDecisionChainCoordinator`, `NavCore` yok.
3. Runtime’a bağlı olanlar: analiz, plan, görev, karar, kontrol, limiter, aktüasyon kapısı.
4. Tamamlanan görevler yukarıdaki matriste. Ailelerin hepsi aynı görevi bitirmez.
12. Uzun süreli görev: soak atlandı.
14. Raspberry Pi veya Jetson: bu turda o kartlarda koşu yok. Otonomi host’u .NET 8 ve isteğe bağlı `hydrust-host` ister. Kart üzerinde çalıştığı ölçülmedi.
17. Fiziksel testten önce: derinlik varışı, ARAZİ durması, EstimatedOnly, gözlenebilirlik varsayılanı, engel payı, Windows HydRust zaman aşımı.
18. Donanımsız yapılabilecekler: yukarıdaki SIL kabul maddeleri.
19. Gerçek ölçüm isteyenler: kütle, sürükleme, itki, rüzgâr, rotor tepki torku. Quadrotor profilinde tepki torku etiketi yoktur.
20. Yol haritasında eksik: kesişen hareketli engel kabulü, ARAZİ durma kabulü, kayma kabulü.
21. Gereksiz karmaşıklık: karar sonrası ikinci niyet katmanı ve test-only koordinatör.
22. Açık kaynak: engel dolaşma ve çıkmaz için mevcut köşe planlayıcı PR #37’de ölçüldü. Yeni bir dış planlayıcı, ölçülen hataların ilk çözümü değildir. HydRust zaman aşımı için süreç gözlemi gerekir; dış kütüphane bu düşüşü açıklamaz.
23. Farklılaştırabilecek özellik: aynı host’un çok araç ailesinde tek görev ve kapı kuralı. Bugün bu kural aileler arasında aynı sonucu vermiyor. Ayrım iddiası ölçülmüş ürün farkı değildir.
25. 90 gün: derinlik varışı ve ARAZİ durması, EstimatedOnly, gözlenebilirlik varsayılanı, engel kabulü, sonra kesişen hareketli engel ve Yelkin rüzgâr üstü bacak.

Fizik, öğrenme, donanım ve filo soruları bu raporun kapsamı dışındadır.

## Hazırlık

`main`: Otonomi R4, Navigasyon R3, Kontrol R3, Görev yönetimi R3.

PR #37: Otonomi R4, Navigasyon R4, Kontrol R4, Görev yönetimi R4.

Gerekçe `findings/HYDRA_readiness.csv` içindedir. Yüzde verilmedi. Görev yönetimi PR #37’de R4’te kalır; derinlik kabulü ve ARAZİ durması R5’i engeller.

## Devam özeti

Açık iş: HYDRA-013; ARAZİ tamamlandıktan sonra durmama; HYDRA-004 varsayılan kapı; kesişen hareketli engel; payın sığdığı gerçek bir dar geçit koşusu; Windows `HYDRUST_HOST_READ_TIMEOUT`; SDK 8.0.428 yerel CS1003 ile CI başarısının ayrımı; Blue Horizon uç `1aed6b47`. Çapraz denetim yapılmadı.

Bulgu dosyası: `findings/HYDRA.csv`. 16 bulgu: 2 P0, 7 P1, 6 P2, 1 P3.
