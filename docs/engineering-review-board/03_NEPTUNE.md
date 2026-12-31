# NEPTUNE — Fizik ve Simülasyon Denetimi

> **Yayın notu (koordinatör):** Bu dosya denetçinin özgün raporudur; içerik değiştirilmedi. Yalnız herkese açık depo için güvenlik ayrıntıları ve yerel çalışma yolları çıkarıldı. İncelenen commit SHA'ları korunmuştur.

**Denetçi:** NEPTUNE (fizik ve simülasyon)  
**Depo:** `TunahanDso/Hydronom`  
**Tarih:** 29 Aralık 2026  
**Kapsam:** Brief Bölüm 8 (A–G), ortak kurallar (Bölüm 1–6, 14, 15, 17 gün 1–5, 20, 21, 22)  
**Yetki:** Salt okunur. Depo kaynağı değiştirilmedi, commit/push/PR yok.  
**Çapraz denetim (Bölüm 16):** yapılmadı.

Temel soru: Simülasyonda görülen hareket, gerçek aracın beklenen davranışına hangi koşullarda karşılık gelir?

Kısa yanıt: Canlı Runtime bitkisi, ailelere özgü 6-DoF kütüphane modellerini çalıştırmaz. Hareket, `VehicleState.IntegrateMarine` ile kütle, diyagonal atalet ve gövde eksenli doğrusal/karesel sürüklemeden üretilir. Derun için yerçekimi ve yüzdürme canlı adıma girmez; net eksik kuvvet yaklaşık 1,56 N’dur ve profil yaklaşık nötr diye işaretlidir. Bu yüzden SIL, kontrol ve görev mantığını sınamak için kullanılabilir; açık deniz, derinlik dengesi, lastik–zemin, VTOL geçişi ve yelken yatması için fiziksel doğruluk iddiası taşımaz. Hiçbir profil katsayısı depoda ölçüm veri setine bağlı değildir.

---

## 0. Kimlik, incelenen SHA’lar ve yöntem

| Rol | Değer |
|---|---|
| Atanan bölüm | Bölüm 8 NEPTUNE |
| Birincil commit | `main` @ `44c663533402305c7f611c56434aad2d34491bf5` |
| Yerel HEAD denetim sonunda | aynı SHA, `main...origin/main`, çalışma ağacı temiz |

Uzak doğrulama (`git fetch` + GitHub dal listesi, 29 Aralık 2026):

| Dal / PR | Denetlenen SHA | Uzak uç | Not |
|---|---|---|---|
| `main` | `44c663533402305c7f611c56434aad2d34491bf5` | aynı | Birincil |
| PR #36 `development/simulation-engine-p04` | `bb94d40caeb6d7ea8325bbf64940d77176e6023b` | aynı | Ayrı bölüm |
| PR #38 `development/environment-engine-p06` | `ba5f3f65a4e2b669a4fbbd0239f3ca01e28236b0` | aynı | Tabanı P04; ayrı bölüm |
| `development/operation-blue-horizon` | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | **ilerlemiş:** `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` | Denetim pinli SHA’da tutuldu. Pin ile yeni uç arasında fizik yollarında yalnız `FleetScenario.cs` (2 satır) ve `TaskDefinition.cs` değişmiş; yeni uç ayrıca incelenmedi. |
| `development/system-integrity-p07` | `b34d100593a2a4426144cb5c77c9fac0241d3734` | aynı | Fizik/Simulation dosyası değişmemiş |

İnceleme `git worktree` ile depo dışında yapıldı: `/tmp/neptune-audit/{p04,p06,obh-pinned,obh-moved,p07}`. Sonda koşumları `/tmp/neptune-probes` altındadır. Önceki analiz dosyası yalnız ipucu olarak okundu; aşağıdaki her satır numarası bu denetimde kaynak koddan doğrulandı.

`docs/architecture/roadmap-v2/PHYSICS_AUDIT_P04.md` bağımsız kanıt sayılmadı. Belge ARAZİ kütlesini 45 kg yazar; pinli P04 `physical.json` 38,0 kg’dır.

---

## 1. Gerçek üretim çağrı zinciri (`main`)

Canlı SIL bitkisi (Studio / `dotnet` Runtime, `Simulation:Mode=Sim`, dış pose yok):

```
ControlIntent → karar → PlatformControl → SafetyLimiter
  → SimulationActuationGate → ActuatorManager (anlık itki, MockMotorController 10 ms bekler)
  → Program.cs ~1132 ApplyControlGate
       → ApplySailEnvironment          (yalnız Yelkin: SailboatDynamicsModel)
       → ApplyEnvironmentalDisturbance (ARAZİ lastik, hava yerçekimi+doğrusal sürükleme, akıntı)
       → IntegrateSyntheticStateIfNeeded   Program.SyntheticPhysics.cs
            → yüzey/kara için Fz=0, τx=τy=0
            → VehicleState.IntegrateMarine  VehicleState.cs:298
                 → RK2 orta nokta sürükleme + IntegrateAdvanced yarı-örtük Euler
            → ApplyEnvironmentAwareSyntheticPhysicsPostStep
                 yüzey/kara: Z yüzeye kilit, roll=pitch=0
                 hava: Z tabanın altına inmesin
                 su altı: yüzey/taban kelepçesi
```

`Hydronom.Simulation.Engine.SimulationEngine` ve aile `IDynamicsModel` sınıfları bu zincirde yoktur. `WorldPhysicsEngine` yorumunda “runtime davranışına bağlanmaz” yazar (`WorldPhysicsEngine.cs:8-9`); `CreateWorldPhysicsEngine` tanımlıdır, fizik adımından çağrılmaz.

Dijital ikiz tahmini ayrıdır: `PredictiveRolloutEngine` `SimulationEngine` kurar, yerçekimi/yüzdürme/aile modeli olmadan gövde sürüklemesi ve ek kütle ile RK4 ilerletir (`PredictiveRolloutEngine.cs:329-365`, `473-482`). İkiz ile canlı bitki aynı denklem değildir.

Profil kütlesi, `VehicleProfile:PhysicsSource` `Config` değilse `VehicleProfilePhysicsResolver` üzerinden gelir (`Program.Bootstrap.cs:221-235`). UUV için `hydrodynamics.json` / `buoyancy.json`, `physical.json` içindeki aynı alanların üzerine yazılır (`VehicleProfileJsonLoader.cs:86-98`).

Zaman: `Configs/runtime.json` `TickMs=20`. Duvar saatinde `_currentDtSeconds` ölçülür ve `NormalizeLoopDt` 1 saniyeye kadar kabul eder (`Program.Timing.cs:119-129`). Fizik bu `dt` ile çağrılır (`Program.cs:1138-1140`).

---

## 2. NEPTUNE teslim 1 — Araç bazlı fizik doğruluk matrisi

Ölçek: **Yok** = canlı bitkide yok. **Kısmi** = basitleştirilmiş veya kelepçeli. **Kütüphane** = `Hydronom.Simulation` içinde var, canlı Runtime adımında yok. **Canlı** = üretim zincirinde çalışıyor.

| Alan | Mavera USV | Surface MK1 | Derun UUV | Mini ROV | ARAZİ | Quad | Demirağ VTOL | Yelkin |
|---|---|---|---|---|---|---|---|---|
| Canlı bitki | IntegrateMarine + düzlem kelepçe | aynı | IntegrateMarine + yüzey/taban kelepçe | aynı | IntegrateMarine + düzlem + lastik yanal | IntegrateMarine + AerialFlightPhysics | aynı; kanat modeli yok | SailboatDynamicsModel sonra düzlem kelepçe |
| Newton-Euler canlı | 6-DoF denklem, sonra 3-DoF’e indirgenir | aynı | 6-DoF, hidrostatik yok | aynı | 6-DoF denklem, Z/roll/pitch silinir | yerçekimi kontrol kuvvetine eklenir | kanat/geçiş yok | polar kuvvet, yatma silinir |
| Kütüphane 6-DoF | MarineHydrodynamicsModel | aynı | aynı | aynı | GroundVehicleDynamicsModel | AerialMultirotorDynamicsModel | VtolAerialDynamicsModel | SailboatDynamicsModel (kısmen canlı) |
| Yüzdürme / GM | Kütüphane; canlıda kelepçe | aynı | Kütüphane; canlıda yok. Etkin hacim 0,0137 m³, net ≈ +1,56 N; etiket yaklaşık nötr | aynı yapı | yok | yok | yok | hacim 0,041 m³, kütle 42 kg, neredeyse nötr; canlıda yatma yok |
| Akıntı | Doğrusal sürükleme × akıntı; karesel yok | aynı | aynı | aynı | uygulanır ama zemin ortamı | akıntı anahtarı rüzgâr yerine geçer | aynı | Yelken rüzgârı ayrı; gövde akıntısı main’de yok |
| Dalga | Canlı yok; kütüphane Airy | aynı | aynı | aynı | yok | yok | yok | yok |
| Aktüatör dinamiği | Anlık itki | aynı | aynı | aynı | tekerlek kuvveti | anlık | anlık; tepki momenti profil etiketinde, canlı tahsiste doğrulanmadı | dümen açısı yaw komutundan |
| Parametre kaynağı | kütle `Cad`, sürükleme `Assumption` | representative | representative, ölçüm bekliyor | representative | representative | representative | `wind_tunnel_bench_v1` etiketi, veri seti yok | analitik polar |
| Çerçeve (main) | FLU, iskele +Y | sol −Y, etiket y-sağ | sol −Y, etiket y-sağ | sol −Y, etiket y-sağ | FLU | FLU | FLU | FLU |

Sekiz profil depoda vardır. “Aile testi geçti” fiziksel doğrulama değildir: mevcut simülasyon testleri kendi yazdıkları kuvvetlerle analitik veya nitel sonuç bekler.

---

## 3. NEPTUNE teslim 2 — Eksik fiziksel etkiler

Canlı bitkide eksik olanlar (kütüphanede kısmen bulunanlar ayrıca işaretlendi):

**Ortak.** Ek kütle canlı integratörde yok. `IntegrateMarine` ek kütle parametresi almaz. İkiz rollout ek kütleyi açar; canlı bitki açmaz. Tam 6×6 ek kütle, çapraz atalet ve Coriolis–merkezkaç akışkan terimleri canlıda yok. Enerji ve momentum korunumu canlı yolda ölçülmez; hız tavanı (`MaxSimulationSpeedMps`) enerjiyi keser.

**Deniz.** Canlı Derun/Mini ROV: yerçekimi, Arşimet, batmış hacim, yüzdürme merkezi, hidrostatik doğrultma yok. `simulation.json` içinde `enableGravity`/`enableBuoyancy` true olsa da `IntegrateMarine` bu bayrakları okumaz. Akıntıda bağıl hız karesel sürüklemeye girmez. Dalga, pervane–gövde etkileşimi, yüzeye çıkış geçişi yok. Yüzey araçları Z, roll ve pitch’i her adımda siler.

**Yelken.** Canlı model görünür rüzgâr, no-go ve polar hız oranı kullanır. Gerçek Cl/Cd yelken aerodinamiği, omurga taşıması için ayrı bir açı modeli, yatma dinamiği ve polar diyagramın ölçülmüş tablo olarak kullanımı yoktur. Main’de dümen ve omurga yer hızına göredir; suya göre hız P04’te eklenmiştir. Canlı düzlem kelepçesi hesaplanan denge yatmasını siler.

**Hava.** Canlı yol yerçekimi ve doğrusal gövde sürüklemesi ekler. Rüzgâra göre hava hızı, karesel sürükleme, rotor tepki momenti, yer etkisi, atmosfer yoğunluğu ve türbülans canlı adımda yoktur. Demirağ `VtolAerialDynamicsModel` canlı zincirde çağrılmaz. Main kütüphane modelinde kanat kaldırması dünya +Z’dedir ve gövde sürüklemesi dünya hızına uygulanır.

**Kara.** Canlı yol yanal hızı 55 N/(m/s) ile, en fazla 120 N ile söndürür. Kayma oranı, normal kuvvet, sürtünme konisi, yuvarlanma direnci, eğim, süspansiyon ve zemin türü canlıda yoktur. Bunlar `GroundVehicleDynamicsModel` içindedir ve Runtime adımına bağlı değildir. `enableHydrodynamicDrag=false` olduğu için profil sürüklemesi de kapalıdır.

**Aktüatör.** Canlı `ActuatorManager` komutu anlık kuvvete çevirir. `ActuatorDynamicsModel` (0,08 s birinci mertebe, asimetrik doyum, gerilim ölçeği) ve `BatteryEnergyModel` Runtime kaynaklarında geçmez. `MockMotorController` yalnız 10 ms bekler. RPM–itki eğrisi, ters yön verimi ölçümü ve servo gecikmesi canlıda yoktur.

**P06.** Dinamik akıntı, spektrum, ISA, arazi yamaları ve senaryo motoru kütüphanededir. `Hydronom.Runtime` içinde `ScenarioEventEngine` geçmez.

---

## 4. NEPTUNE teslim 3 — Matematiksel ve boyutsal hatalar

1. **Zaman adımı kırpması (koşullu).** `IntegrateMarine` alt adımı `subDt = dt / subSteps` olarak `IntegrateAdvanced`’e verir. Kırpma yalnız `subDt > 0.05` iken olur (`VehicleState.cs:198`). İlk sondadaki 1,333 ve 0,667 m/s sayıları profil değildir: `F=18 N`, `m=13,5 kg`, sürükleme sıfır, `T=1 s`. Tam zamanlı hız `18/13,5=1,333 m/s`. Sürükleme sıfırken alt adım yoktur; `dt=0,10` her çağrıda 0,05 s’ye iner, 10 çağrı 0,5 s eder, hız 0,667 m/s kalır. Sekiz profilin çözülmüş canlı sürüklemesiyle yeniden koşuldu (Ek A). Derun, Mavera, Surface MK1 ve Mini ROV `dt=0,06 / 0,10 / 0,20 / 1,0` için alt adım açtı ve `subDt ≤ 0,05` kaldı; 0,01 s referansına göre hız farkı kırpma değildir. ARAZİ, quad, Demirağ ve Yelkin canlı yolda sürükleme sıfırdır (Yelkin’de `ApplySailEnvironment` sürüklemeyi sıfırlar). Bu dört profilde `subSteps=1` ve istenen `dt` 0,05 s’yi aşınca fizik zamanı kısalır. Nominal `TickMs=20` bu koşulu açmaz.

2. **Kütle tabanı 1 kg (doğrulandı, mevcut profillerde tetiklenmez).** `invMass = 1/max(mass, 1)` (`VehicleState.cs:201`). Sonda: 0,5 kg, 1 N, 0,02 s → `v=0.020` (doğrusu 0.040). Sekiz profilin kütlesi 2,4 kg veya üzerindedir.

3. **Gövde çerçevesi.** Matematik sağ-ellidir: `X × Y = Z`, yaw +90° ileri ekseni +Y’ye taşır. `ForwardWorld=+X`, `RightWorld=+Y`, `UpWorld=+Z` (`Orientation.cs:165-174`). `+X` ileri, `+Y` sağ, `+Z` yukarı üçlüsü sol-ellidir; sağ-el ve Z yukarı ise `+Y` iskeledir. Derun `physical.json` etiketi `body_x_forward_y_right_z_up` bu sol-el bildirimi taşır. `RightWorld` üretim kodunda çağrılmaz; yalnız tanım ve `CoordinateAndOrientationTests` içindedir. P04 `Orientation.RightWorld` satırını değiştirmemiştir. Mavera iskele `y=+0.26`, ARAZİ sol `y=+0.325`. Main Derun sol itici `y=-0.18` ve 18 N için `Tz=+3,24 N·m`. Tahsis aynı konumdan `r × F` hesaplar (`ActuatorManager.Allocation.cs:128-129`, `217-219`). Sonda: Derun profiliyle `+Tz=2 N·m` isteği `Tz=2,00` üretti; 1 s sonra yaw `+19,1°` oldu. Tek araç kapalı çevriminde yaw işareti kendi geometrisiyle tutarlıdır. Etki, aileler arasında `+Y` anlamının değişmesi ve etiketin matematikle çelişmesidir. P04 Derun/MK1/Mini ROV konumunu `+Y` sola çevirmiş, `RightWorld` adını bırakmıştır.

4. **Hidrostatik canlıda yok.** UUV etkin hacim `buoyancy.json` 0,0137 m³, ρ=997, m=13,5 kg. Net kuvvet +1,558 N, ivme yaklaşık 0,116 m/s². Profil `isApproximatelyNeutrallyBuoyant=true` ve `neutralBuoyancyErrorKg=0.15` der. Canlı adım bu kuvveti uygulamaz. CoB−CoM = 0,05 m doğrultma momenti de yoktur. Sonda: Derun, canlı sürükleme, başlangıç roll 12° ve pitch −8°, sıfır moment, 5 s, `dt=0,02`. Sonuç roll 12,000°, pitch −8,000°, açısal hız 0. Açılar kendiliğinden büyümez; bozucu moment de geri getirilmez. Yüzey/taban kelepçesi durur. Bu, Bölüm 15 P0 için gereken geçersiz görev başarısı veya operasyonu kesen sonuç değildir; P1’dir. `physical.json` hacmi 0,01355 m³ yazar; yükleyici sidecar dosyayı kullanır.

5. **Akıntı kuvveti.** Canlı ek `F += D_linear * U_akıntı` (`Program.SilReserve.cs:252-256`). Araç duruyorken bu, bağıl hız yasasıyla aynı sayıyı verir (sonda 3,2 N). Karesel terim `D_quad |v-U|(v-U)` eklenmez. Hava aracında profil sürüklemesi kapalıysa yedek katsayı 1,5 / 2,0 N·s/m kullanılır; bu katsayının ölçümü yoktur.

6. **VTOL kütüphane sürüklemesi (main).** Aynı 8 m/s hava hızında doğu ve kuzey uçuşunda kuvvet büyüklüğü 76,81 N ve 75,92 N çıktı. P04 gövde hızına çevirince fark 0 oldu.

7. **Yüzey kelepçesi.** `Program.SyntheticPhysics.cs:55-60` yüzey ve kara için dikey kuvveti ve roll/pitch momentini sıfırlar; ardından konum Z’ye, yönelim yalnız yaw’a çekilir (`Program.EnvironmentAwarePhysics.cs:147-155`). Bu, hidrostatik denge çözümü değildir.

8. **İkiz yedek sürükleme.** Hidrodinamik yoksa rollout `linear=(4,8,8)`, `quadratic=(2,4,4)` kullanır (`PredictiveRolloutEngine.cs:276-277`). VTOL profilinde hidrodinamik `enabled=false` olsa da katsayı vektörü durur; rollout `Enabled` bayrağını bu satırda denetlemez. Canlı VTOL ise `AerialFlightPhysics` taban sürüklemesini kullanır.

9. **NaN temizliği.** `VehicleState.Sanitized` sonlu olmayan bileşeni 0 yapar (`VehicleState.cs:91-100`). `IntegrateMarine` geçersiz `dt` için durumu değiştirmeden döner (`VehicleState.cs:310-311`). Runtime sarmalayıcı geçersiz girdide fırlatır (`Program.SyntheticPhysics.cs:50-51`); doğrudan `IntegrateMarine` çağrısı sessiz kalabilir.

`WorldPhysicsEngine` sürüklemeyi gövde çerçevesinde bırakıp toplama katmaz; bu sınıf canlı olmadığı için üretim sonucunu şu an değiştirmez.

---

## 5. NEPTUNE teslim 4 — Sayısal kararlılık

| Yol | Yöntem | Gözlenen |
|---|---|---|
| Canlı `IntegrateMarine` | Sürüklemede RK2 orta nokta, durumda yarı-örtük Euler; sertlikte uyarlanır alt adım, tavan 64 | Sıfır sürüklemede hız analitik ile uyumlu. `F=18 N`, `m=13,5 kg`, `T=1 s`, `dt=0,02`: konum 0,680 m, analitik 0,667 m, ilerleme 0,0133 m. Yarı-örtük Euler hızı önce günceller; konum analitiğin önündedir. `dt` yarıya inince ilerleme de yarıya iner (0,00667 ve 0,00333 m). Doğrusal sönüm 2 s’de bağıl hata `2.8e-5`. Karesel uç hız 1,000 m/s. |
| Canlı adım, `subDt>0.05` | Alt adım yoksa `IntegrateAdvanced` 0,05 s’ye kırpar | Derun canlı sürüklemesiyle `dt≤1,0` kırpılmadı. Sürüklemesi kapalı dört profilde kırpıldı. |
| `SimulationEngine` RK4 | Sabit adım, quaternion normalize | Serbest düşüş 1 s, `dt=0.01`: hata `3.6e-15`. Aynı girdi iki koşuda bit düzeyinde aynı. |
| Hız tavanı | Profil `MaxSimulationSpeedMps` | Dinamik denge yerine doyum. Derun tavanı 1,2 m/s. |
| Determinizm | Kütüphane saati sabit adım | Canlı Runtime duvar saati kullanır; aynı senaryo duvar gecikmesinde aynı yörüngeyi vermez. |
| P04 | Aynı `MaxTimeStep=0.05` duruyor | Sıfır sürükleme sondası hâlâ kırpar. Derun P04 sürüklemesi main sidecar ile aynı mertebede; profil taraması P04’te yeniden koşulmadı. |

Uzun koşu: Derun, 8 N surge, canlı sürükleme, `dt=0,02`, 60 s. Durum sonlu kaldı; `vx=0,481 m/s`. Bu koşuda hız tavanı 50 m/s verildi, profil tavanı 1,2 m/s uygulanmadı. Torksuz dönüş, sürükleme sıfır, `I=(1,2; 1,5; 1,8)`, 20 s: dönme kinetik enerjisi bağıl `+7,9e-3` değişti. Canlı integratör enerjiyi korumaz. RK4 birim testleri geçti; bu, canlı bitkinin RK4 olduğu anlamına gelmez.

Değişken zaman adımı: kütüphane motoru sabit adımdır. Canlı yol ölçülen `dt` kullanır. Kırpma, alt adım 0,05 s’yi aşınca oluşur.

---

## 6. NEPTUNE teslim 5 — Analitik referans testleri

Aşağıdakiler kabul ölçütü olarak önerilir. “Bu denetimde” sütunu gerçekten koşulanı gösterir.

| Test | Analitik | Bu denetimde |
|---|---|---|
| Sabit kuvvet, sıfır sürükleme | `v=Ft/m`, `x=Ft²/2m` | `F=18 N`, `m=13,5 kg`, `T=1 s`, `dt=0,02`: hız tam, konum 0,0133 m ileride. `dt` yarılanınca ilerleme yarılandı. |
| Doğrusal sönüm | `v=v0 exp(-ct/m)` | Koşuldu, bağıl hata `2.8e-5`. |
| Karesel uç hız | `v=sqrt(F/c2)` | Koşuldu, 1,000 = 1,000. |
| Profil bazlı `dt` | İstenen `dt` kadar ilerleme | Sekiz profil, `dt=0,06/0,10/0,20/1,0`. Derun `dt=0,10` zaman kaybetmedi. Sürüklemesi kapalı dört profil kaybetti. |
| RK4 serbest düşüş | `z=-½gt²` | Koşuldu, hata `3.6e-15`. |
| Derun hidrostatik | `F=(ρV−m)g`, sürükleme dahil | Net +1,56 N hesaplandı; canlı bitki uygulamıyor. Kabul, dikey sürükleme varken uç hızın bu kuvvete oturmasıdır. |
| Derun roll/pitch | Doğrultma yoksa açı kalır | 5 s sonra 12° / −8° duruyor. |
| Sol itici yaw işareti | Tahsis `+Tz` isteyince yaw artar | Main Derun `+Tz=2` → 1 s’de yaw `+19,1°`. Sol tam itki `Tz=+3,24`. |
| VTOL hover | `Fz_net=0` when `T=mg` | Kütüphane modelinde sonda 0. Canlı hover ayrı `AerialFlightPhysics` ile; kapalı çevrim uçuş bu denetimde koşulmadı. |
| VTOL yaw dönmesi | Aynı hava hızında aynı sürükleme | Main farkı 0,89 N; P04 farkı 0. |
| Airy dispersiyon | `ω²=gk` derin su | P06 sondası `ω²/g = k` (20 m dalga). |
| ISA deniz seviyesi | ρ=1,225, T=288,15 K | P06 sondası uydu; 1000 m’de ρ=1,1116. |
| Sıfır rüzgârda yelken | itki 0 | Sonda 0. |
| İki RK4 koşusu | bit eşitliği | Sağlandı. |

Önerilen ek kabul (henüz depoda yok): `v=U` iken toplam sürükleme ~0; Derun itkisizken dikey sürükleme ile +1,56 N dengesi; ARAZİ 10° eğimde `tanθ<μ` iken durma; Yelkin yatmasının kelepçeyle silinmemesi; aktüatör 0,08 s basamak yanıtı.

---

## 6b. Profil parametreleri (`main`)

Geçerlilik aralığı hiçbir profilde yazılı değildir. `maxSimulationSpeedMps` simülasyon tavanıdır. Canlı sürükleme, `enableHydrodynamicDrag` kapalıysa sıfırdır; tablodaki sürükleme profil dosyasındaki değerdir. İtki, etkin iticilerin `maxForwardThrustN` toplamıdır. Ek kütle canlı integratörde kullanılmaz.

| Profil | Kütle kg | Atalet kg·m² | Canlı sürükleme | Dosya sürükleme lin/quad X | Ek kütle surge/sway/heave | Hacim m³ / ρ | İtki toplamı N | Bildirilen kaynak |
|---|---:|---|---|---|---|---|---:|---|
| Mavera | 16,5 | 1,05 / 1,85 / 2,25 | açık | 6,2 / 11,8 | 2,0 / 5,5 / 6,0 | 0,0170 / 1025 | 64 | kütle `Cad`, sürükleme `Assumption` |
| Surface MK1 | 12,0 | 0,75 / 1,35 / 1,60 | açık | 5,0 / 10,0 | 1,5 / 4,0 / 0 | 0,0125 / 997 | 44 | `representative` |
| Derun | 13,5 | 0,203 / 0,146 / 0,146 | açık | 8,0 / 18,0 (sidecar; physical X 4,8) | 2,0 / 3,0 / 3,5 | 0,0137 / 997 (sidecar) | 84 | kütle ölçüm bekliyor |
| Mini ROV | 2,4 | 0,035 / 0,045 / 0,055 | açık | 3,0 / 7,0 | 0,4 / 0,5 / 0,6 | 0,00242 / 997 | 18 | `representative` |
| ARAZİ | 38,0 | 2,40 / 3,80 / 4,20 | kapalı | dosyada 0,8 / 0,45, canlıda 0 | 0 | yok | 380 | kaynak etiketi yok |
| Quad | 3,2 | 0,048 / 0,048 / 0,088 | kapalı | dosyada 0,18 / 0,14, canlı hidrodinamik 0 | 0 | yok | 72 | kaynak etiketi yok |
| Demirağ | 8,5 | 0,42 / 0,56 / 0,88 | kapalı | dosyada 0,22 / 0,08, canlı hidrodinamik 0 | 0 | yok | 194 | `wind_tunnel_bench_v1`, veri yok |
| Yelkin | 42,0 | 9,5 / 16,0 / 18,0 | profil açık; canlı yelken adımı sürüklemeyi sıfırlar | 8,0 / 14,0 | 6 / 28 / 18 | 0,041 / 1025 | 0 (dümen/yelken) | polar analitik tahmin |

---

## 7. NEPTUNE teslim 6 — Fiziksel doğrulama için gerekli veriler

Donanım bağlanmadan yazılım düzeltilebilir. Aşağıdakiler ancak ölçümle kapanır:

| Araç | Ölçüm | Ne için |
|---|---|---|
| Derun / Mini ROV | Kütle, hacim, GM, eksenel çekme ile sürükleme, bollard itki | Yüzdürme, sürükleme, itki tavanı |
| Mavera / MK1 | Su hattı, dönüş yarıçapı, akıntıda sürüklenme | Düzlem modelin geçerlilik hızı |
| ARAZİ | Tartı, yuvarlanma, yanal ivme, eğimde tutunma | 55 N/(m/s) ve 120 N tavanının yerine |
| Quad / Demirağ | Hover akımı, itki–PWM, kütle, kanat alanı; geçiş için hava hızı–irtifa | TWR ve stall; `wind_tunnel_bench_v1` için ham veri |
| Yelkin | Rüzgâr, tekne hızı, yaw, mümkünse yatma | Polar tablo |
| Hepsi | Batarya iç direnci, itki gecikmesi | Aktüatör ve enerji modeli |

Geçerlilik aralığı bugün profilde yazılı değildir. Derun `maxSimulationSpeedMps=1.2` bir simülasyon tavanıdır, ölçülmüş zarf değildir.

---

## 8. NEPTUNE teslim 7 — Hesaplama maliyeti ve doğruluk

Üniversite SIL’i için doğru denge, her araca tam CFD değil, **tek canlı bitki** ve ölçülmüş az sayıda katsayıdır.

| Seçenek | Maliyet | Ne kazandırır |
|---|---|---|
| Bugünkü IntegrateMarine | Çok düşük; 20 ms tik içinde | Görev ve kontrol duman testi |
| Canlı adıma hidrostatik + bağıl akıntı + tek çerçeve | Düşük; aynı integratör | Derun derinliği ve akıntı yönü fiziksel olur |
| Kütüphane RK4 + aile modeli canlı bitki yapmak | Orta; RK4 dört kuvvet hesabı | Dalga, arazi, VTOL kütüphanesi ancak o zaman canlı olur |
| P06 alanlarını her tikte örneklemek | Düşük–orta; alan saf fonksiyon | Ortam senaryosu; kuvvet modeli bağlanmadan tek başına yetmez |
| Ek kütle 6×6, pervane etkileşimi | Orta–yüksek, veri ister | İlk tekne denemesinden önce şart değil |

İkiz rollout 4 s ufuk ve 50 ms adım kullanır; canlı bitkiden farklı denklemle “tahmin hatası” üretmek model hatasını fizik hatasıyla karıştırır. Önce iki yolun aynı kuvvetleri kullanması gerekir.

---

## 9. NEPTUNE teslim 8 — Öncelikli fizik yol haritası

Sıra, üniversite ekibinin bir sonraki SIL ve ilk havuz denemesine göredir.

Her madde problem, gerekçe, uygulama, doğrulama, alternatif ve eforu ilgili bulgu kimliğinde taşır.

1. **Çerçeve (S, NEPTUNE-004).** Problem: üç profil `+Y` işaretini diğerlerinden farklı kullanır; `RightWorld` adı sağ-el Z-yukarı ile çelişir. Neden: aileler aynı yorumu paylaşmaz. Uygulama: konumları ve etiketi tek sözleşmeye çek; `RightWorld` ya düzeltilir ya kaldırılır. Doğrulama: `+Tz` isteği yaw’ı artırır ve sol/iskele `Y` işareti tek olur. Alternatif: kontrolde profil başına Y işareti. P04 konumu düzeltmiş, `RightWorld` duruyor.
2. **Zaman adımı (S, NEPTUNE-003).** Problem: sürüklemesi kapalı profilde `dt>0,05` ve tek alt adım zamanı keser. Neden: döngü gecikince yörünge yavaşlar. Uygulama: kırpmayı alt adıma indir, toplam `dt` korunsun. Doğrulama: ARAZİ `dt=0,10` referans 0,01 s ile aynı hız. Alternatif: `dt>0,05` ise adımı reddet. Derun bu koşulda kırpılmaz.
3. **Derun hidrostatiği (M, NEPTUNE-002).** Problem: +1,56 N ve doğrultma momenti canlıda yok. Neden: derinlik ve roll gerçek araca taşınmaz. Uygulama: `mg`, `ρVg` ve CoB momenti; bayrak okunsun. Doğrulama: sürükleme açıkken itkisiz uç hız `F/D` mertebesinde. Alternatif: Derun’u nötr ve hidrostatiği kapalı diye kapsamlamak. P0 değildir.
4. **Bağıl akıntı (S, NEPTUNE-007).** Problem: karesel bağıl sürükleme yok. Neden: `v=U` iken toplam sürükleme sıfır olmalıdır. Uygulama: sürüklemeyi `v−U` ile hesapla. Doğrulama: `v=U`, itki 0 iken ivme ~0. Alternatif: yalnız doğrusal düşük hız zarfı.
5. **İkiz = bitki (M, NEPTUNE-006).** Problem: rollout canlı kuvveti kullanmaz. Neden: tahmin hatası model farkına karışır. Uygulama: rollout canlı kuvveti çağırsın. Doğrulama: aynı kuvvette 2 s konum farkı. Alternatif: dikey araçta Predictive kapalı.
6. **Kelepçe (M, NEPTUNE-005).** Problem: yüzey ve kara her adımda düzleme çekilir. Neden: dalga, eğim, yatma yok. Uygulama: asgari batma ve normal kuvvet. Doğrulama: roll kilidi kalkınca açı kalır. Alternatif: kapsamı 3-DoF ilan etmek.
7. **Aktüatör gecikmesi (S, NEPTUNE-008).** Problem: itki anlık. Neden: kontrol gecikmesiz bitkide ayarlanır. Uygulama: birinci mertebe süzgeç. Doğrulama: %63 süresi. Alternatif: gecikmeyi 0 diye kabul metnine yazmak.
8. **Demirağ iddiası (XS, NEPTUNE-009).** Problem: veri setsiz `ValidatedEnvelope`. Neden: geçiş yanlışlıkla doğrulanmış sayılır. Uygulama: veri yoksa ResearchOnly. Doğrulama: yeterlilik false. Alternatif: ham veri eklemek.
9. **P06 bağlama (M, NEPTUNE-022).** Problem: ortam motoru Runtime’da yok. Neden: senaryo canlı kuvveti değiştirmez. Uygulama: tikte akıntı ve rüzgârı bağla. Doğrulama: rampa canlı kuvvete yansır. Alternatif: P06’yı çevrimdışı laboratuvar saymak.
10. **Ölçüm (L, NEPTUNE-019).** Problem: katsayılar ölçülmemiş. Neden: SIL sayısı havuza taşınmaz. Uygulama: kütle, hacim, bollard. Doğrulama: veri dosyası profile bağlanır. Alternatif: katsayıyı assumed bırakıp belirsizlikle koşmak.

---

## 10. Bölüm 8 A–G değerlendirmesi

**A. Temel fizik.** Kütüphane RK4/yarı-örtük Euler, diyagonal atalet, quaternion, SI birim ve sağ-el çapraz çarpım kullanır. Canlı yol diyagonal atalet ve jiroskopik terim kullanır; kütle merkezi kuvvet kolu canlı `IntegrateMarine` içinde yoktur, moment `ActuatorManager` tahsisinden gelir. Koordinat etiketi profiller arasında çelişir. Enerji korunumu canlıda yoktur.

**B. Deniz.** Kütüphane modeli yüzdürme, CoB momenti, bağıl akıntı, dalga yörünge hızı ve isteğe bağlı rüzgâr alanı içerir. Canlı yol sürükleme + kelepçedir. Ek kütle profilde yazılıdır, canlı integratörde kullanılmaz.

**C. Yelken.** Canlıda polar + görünür rüzgâr vardır; sıfır rüzgârda itki sıfırdır (sonda). Lift/drag ayrımı, ölçülmüş polar ve yatma dinamiği yoktur.

**D. Hava.** Canlı yolda `AerialFlightPhysics` gövde kuvvetine dünya `-Z` yönünde `m g` ekler. İtki yokken araç aşağı ivmelenir; hover ancak itki ağırlığı karşılayınca oluşur. VTOL geçişi, stall ve kanat canlıda yoktur. Kütüphane VTOL modeli main’de çerçeve hatası taşır; P04 bunu düzeltmiştir (sonda).

**E. Kara.** Canlı yanal sönüm pasiftir (kuvvet hıza karşı). Kayma oranı ve normal kuvvet yoktur. Kütüphane modeli eğim ve sürtünme konisi içerir; P04 eğimde küçük itki süreksizliğini düzeltmeyi hedefler. Canlı ARAZİ hâlâ düzlem kelepçededir.

**F. Aktüatör.** Profil başına `MaxForwardThrustN` canlı tahsise girer. Gecikme, eğri, gerilim ve batarya kütüphanede durur, canlıda yoktur.

**G. Sayısal.** Kütüphane RK4 analitik testleri bu denetimde geçti. Canlı kırpma, alt adım 0,05 s’yi aşınca olur; Derun’un canlı sürüklemesi `dt=1,0` s’ye kadar bunu engelledi. Kütüphane deterministiktir; canlı duvar saati değildir.

---

## 11. P04 — `development/simulation-engine-p04` @ `bb94d40c` (PR #36)

`main`’e alınmamıştır. Düzeltmeler yalnız bu dalda geçerlidir.

**Canlı zincire girenler.** Zamanlanmış sensör arızası Runtime’a bağlanmış (`Program.SilSensorFaults.cs`). Fizik telemetrisi `CapturePhysicsTelemetrySnapshot` ile okunur. Telemetri yüzdürmeyi `Estimated` diye işaretler; yorum, bunun o adımda uygulanmış kuvvet olduğu iddiasını sınırlar (`Program.SilSensorFaults.cs:107-121`). Canlı integrasyon hâlâ `IntegrateMarine`’dir (`Program.SyntheticPhysics.cs` P04).

**Kütüphanede düzeltilen / eklenenler (bu denetimde kod ve sonda).**

- VTOL gövde sürüklemesi gövde hızına alınmış; sonda doğu/kuzey kuvvet farkı 0.
- UUV/MK1/Mini ROV sol iticiler +Y; sonda Derun `Tz=-3.24`.
- `physical.json` ile `hydrodynamics.json` UUV sürüklemesi eşitlenmiş (P04 `physical.json` linear X=8).
- Deniz modeline hidrostatik basınç ve isteğe bağlı sıkışabilirlik eklenmiş.
- Yelken modeline akıntıya göre hız ve isteğe bağlı yatma momenti eklenmiş; canlı düzlem kelepçesi yatmayı yine siler.
- Kara modelinde eğim tutması genişletilmiş; canlı ARAZİ hâlâ `GroundVehicleDynamicsModel` çağırmaz.
- ARAZİ yuvarlanma direnci yalnız `Simulation:GroundRollingResistanceCoeff` verilirse uygulanır; varsayılan 0 (`Program.SilReserve.cs` P04:237-238).

**P04’te duran main hataları.** `MaxTimeStep=0.05` kırpması, sürüklemesi kapalı profillerde durur. Kütle tabanı 1 kg (sonda). Canlı hidrostatik yok. `ActuatorDynamicsModel` canlıya bağlı değil. `Orientation.RightWorld` değişmedi. `wind_tunnel_bench_v1` etiketi duruyor; P04 denetçi belgesi bunu doğrulanmamış sayar, profil etiketi ise geçiş verisi var der ve sonda `ValidatedEnvelope` üretir. UUV `physical.json` ile sidecar P04’te eşitlenmiştir.

**P04 testleri (bu ortamda koşuldu).** Simulation 66/66 geçti. Core fizik/yönelim filtresi 18/18 geçti. `PhysicsTelemetryBuilderTests` 4/4 geçti. `EightProfileProductionPhysicsIntegrationTests` gerçek süreç istediği için koşulmadı.

P04 belgesindeki 45 kg ARAZİ satırı kodla uyuşmaz; belge kanıt değildir.

---

## 12. P06 — `development/environment-engine-p06` @ `ba5f3f65` (PR #38)

Taban P04’tür, `main` değildir. Runtime’a bağlanmamıştır: P06 ağacında `Hydronom.Runtime` altında `ScenarioEventEngine` yoktur. Paket belgesi de `Program.cs` dosyasına dokunulmadığını yazar; bu, kod aramasıyla uyumludur.

Kütüphanede doğrulananlar: Airy `ω²=gk` (sonda), ISA deniz seviyesi (sonda), sakin suda ivme 0 (sonda). Dalga atalet kuvveti `includeWaveInertialForce` varsayılanı `false` (`MarineHydrodynamicsModel.cs` P06:68). Sonda, bayrak kapalıyken açık hale göre |ΔF|≈19,7 N. FromDigitalTwin bu bayrağı açmaz.

P06 testleri: Simulation 72/72 geçti. Bunlar kütüphane testidir; canlı Runtime ortamının değiştiğini göstermez.

Geçerlilik bayrakları (kırılan dalga, 11 km üstü) iyi bir sınırdır. Spektrum, türbülans ve zemin sürtünmesi ölçülmüş veri değildir; P06 belgesi de bunu söyler, belge yine bağımsız ölçüm değildir.

---

## 13. Blue Horizon ve P07 — kısa fizik bakışı

**Blue Horizon pin `439a5b51`.** Filo, üç Runtime sürecini 50 ms kilit adımla yürütür (`FleetRun.StepS=0.05`). Bu adım kırpma sınırının tam üstündedir; 0,05 kırpılmaz. Ortak dünya akıntıyı `DynamicCurrentEastOverride` ile, rüzgâr/dalga kuvvetini `ExternalForceWorldN` ile Runtime’a verir (`Program.FleetNode.cs:200-202`, `Program.SilReserve.cs:330-331`). Araç hareketi yine her Runtime’ın kendi `IntegrateMarine` bitkisindedir. Ortak dünya tek fizik motoru değildir; kuvvet ve akım enjekte eder. Uzak dal `1aed6b47` pin’den ileridir; fizik dosyası farkı yukarıda yazıldı, yeni uç denetlenmedi.

**P07 pin `b34d1005`.** `Hydronom.Simulation`, `VehicleState`, `AerialFlightPhysics` ve `Program.SyntheticPhysics` `main` ile aynıdır. P07 aktüatör profil bütünlüğü testleri itki tavanını sıkılaştırır; yeni bir dinamik model getirmez. Fizik hazırlığı `main` ile aynıdır.

---

## 14. Çalıştırılan ve çalıştırılamayan testler

Araç: .NET SDK 8.0.428, `/tmp/dotnet`. Depo test projeleri Release.

| Koşu | SHA | Sonuç |
|---|---|---|
| `tests/Hydronom.Simulation.Tests` | main `44c66353` | 48 geçti, 0 kaldı |
| `Hydronom.Core.Tests` filtresi `VehiclePhysicsVerificationTests\|CoordinateAndOrientationTests` | main | 18 geçti, 0 kaldı |
| `Hydronom.Simulation.Tests` | P04 `bb94d40c` | 66 geçti, 0 kaldı |
| Core fizik/yönelim filtresi | P04 | 18 geçti, 0 kaldı |
| `PhysicsTelemetryBuilderTests` | P04 | 4 geçti, 0 kaldı |
| `Hydronom.Simulation.Tests` | P06 `ba5f3f65` | 72 geçti, 0 kaldı |
| İlk sonda `main` | main | Bölüm 6’daki ilk sayılar; dt sonucu profil sürüklemesi olmadan alınmıştı |
| Revizyon sondası | main | Ek A: sekiz profil dt, yakınsama, roll, 60 s, yaw tahsisi |
| İlk sonda P04 | P04 | çerçeve, dt, kütle, VTOL |
| İlk sonda P06 | P06 | Airy, ISA, FK bayrağı |

Koşulmayanlar: tam `Hydronom.sln` CI, Runtime uçtan uca görev, `EightProfileProductionPhysicsIntegrationTests`, Studio, HydRust süreç testi, 8 saat soak, Blue Horizon canlı filo koşusu, P07 güvenlik paketi, donanım. Bunlar koşulmuş gibi yazılmadı.

Geçen birim testleri, canlı bitkinin aile fiziğini uyguladığını kanıtlamaz. Birçok test kütüphane modelini doğrudan kurar.

---

## 15. Korunması gereken kararlar

- Simülasyon kütüphanesi Runtime’dan ayrıdır; görselleştirme fiziğe yazmaz.
- Profil yoksa fizik parametresi sessiz uydurulmaz; çözücü geçersiz kütle ve ataleti reddeder (`VehicleProfilePhysicsResolver.cs:76-88`).
- `IntegrateMarine` sert sürüklemede alt adım kullanır ve tavan aşılırsa fırlatır.
- Yelken modeli sıfır gerçek rüzgârda itki üretmez.
- Kütüphane RK4 analitik testleri ve sabit tohum tekrarı vardır.
- P04 telemetrisi bazı kuvvetleri `Estimated` / `NotApplicable` diye ayırır; bu ayrım korunmalıdır.
- P06 geçerlilik dışı rejimleri bayraklar; sessiz “geçerli deniz” üretmez.
- VTOL yeterlilik kapısı, veri yokken geçişi reddetmek üzere yazılmıştır; etiket veri yerine geçmemelidir.
- Hız ve kuvvet için sonluluk denetimi vardır.

---

## 16. Bölüm 20 — fizik ve simülasyona düşen sorular

**5. Simülasyon fiziksel olarak ne kadar güvenilir?** Görev mantığını kapalı çevrim yürütmeye yetecek kadar tutarlı bir oyuncak bitkidir. Derun derinliği, Mavera dalgası, ARAZİ eğimi, Demirağ geçişi ve Yelkin yatması için güvenilir değildir. Kanıt: canlı zincir `IntegrateMarine`. `dt` kırpması Derun’da nominal sürükleme ile görülmedi; sürüklemesi kapalı profillerde `dt>0,05` için görüldü.

**6. Dijital ikiz ne kadar doğru tahmin yapıyor?** Bu denetim tahmin kampanyası koşmadı. Kod, ikizin canlı bitkiden farklı kuvvet kullandığını gösterir: rollout RK4, ek kütle ve sürükleme; canlı RK2/Euler, hidrostatik yok, yüzeyde düzlem. Doğruluk sayısı üretilmedi. ATHENA’nın işi olan görev faydası burada iddia edilmez.

**10. Kendi dinamik özelliklerini öğrenebilir mi?** Gizli bitki ölçekleri (`Simulation:HiddenPlant:*`) vardır; bunlar simülatör katsayısını çarpar. Kütle, sürükleme ve itki yönü için tanımlı bir canlı tanımlama döngüsü bu denetimde üretim bitkisine bağlı görülmedi. Öğrenme iddiası ATHENA kapsamındadır. Fizik tarafı: ölçülmemiş katsayılarla öğrenilen model, aynı oyuncak bitkiye uyabilir; gerçek araca uyduğu gösterilmemiştir.

**17. Fiziksel testlerden önce en önemli 10 eksik.** (1) Derun hidrostatiği, (2) yüzey/kara kelepçesi, (3) bağıl akıntı, (4) ikiz–bitki eşitliği, (5) aktüatör gecikmesi, (6) sürüklemesi kapalı profillerde `dt` kırpması, (7) çerçeve etiketi, (8) Demirağ veri etiketi, (9) P06’nın canlıya bağlanması, (10) kütle/hacim/bollard ölçümü.

**18. Donanımsız bitebilecek işler.** Çerçeve, dt, hidrostatik denklem, bağıl hız, ikiz eşitliği, telemetri dürüstlüğü, P06 bağlama, analitik kabul testleri, veri yokken yeterlilik etiketinin düşürülmesi.

**19. Ancak ölçümle doğrulanacak işler.** Sürükleme ve ek kütle katsayıları, GM, lastik sertliği, itki eğrisi ve gecikme, yelken polar, VTOL stall ve geçiş, batarya iç direnci.

**20. Yol haritasında unutulan fizik alanları.** Canlı bitki ile kütüphane bitkisinin ayrılması kabul kapısı değildir. Profil `enableGravity` bayrağı canlıda okunmaz. Gövde çerçevesi aileler arası kilitli değildir. Duvar saati dt ile fizik adımı aynı büyüklük değildir.

**21. Gereksiz veya aşırı karmaşık.** Sekiz aile için ayrıntılı kütüphane modeli, canlı yol onu çalıştırmıyorken bakım yüküdür. Önce canlı bitkiyi tekilleştirmek, yeni spektrum eklemekten önce gelir. `WorldPhysicsEngine` iskeleti, bağlanana kadar ikinci bir fizik yüzeyi oluşturur.

**22. Açık kaynak.** İlk tekne ve tank deneyi için katsayı uydurmak yerine, küçük araçlarda çekme ve bollard ölçümü yeter. İleride deniz için Fossen tipi 6-DoF veya MOOS/VRX benzeri ortam, hava için JSBSim/PX4 SITL sınıfı modeller referans olabilir. Bu denetim o projelerin güncel kodunu indirmedi; öneri, Hydronom’un kendi canlı bitkisini önce analitik testle kilitlemesidir.

**25. 90 gün.** Gün sırası değil, iş sırası: (1) Derun hidrostatik + bağıl akıntı + analitik kabul, (2) ikizi canlı bitkiye eşitle, (3) Mavera ve ARAZİ için kelepçe yerine asgari temas/hidrostatik, (4) sürüklemesi kapalı profillerde `dt` kırpması, (5) çerçeve etiketini tek sözleşmeye çek, (6) aktüatör gecikmesini görünür kıl, (7) P04/P06’yı bu kapılardan sonra birleştir, (8) havuzda kütle, hacim, bollard. Demirağ geçişini veri gelene kadar araştırma kipinde tut.

Diğer Bölüm 20 soruları (otonomi, öğrenme faydası, filo, gömülü) bu denetimin konusu değildir.

---

## 17. Hazırlık (özet)

Ayrıntı `NEPTUNE_readiness.csv` içindedir. Canlı fizik bitkisi **R3**: bileşen testleri ve SIL hareketi vardır, tekrarlı fiziksel SIL zarfı yoktur. Kütüphane 6-DoF **R3**. P06 ortam kütüphanesi **R3**; P06 Runtime bağı **R1** olarak CSV’de ayrı satırdır. Aktüatör dinamiği kütüphanesi **R3**, canlı aktüatör **R2**. P07 fizik kaynağını değiştirmediği için ayrı hazırlık satırı yoktur. Hiçbir fizik alt sistemi R6–R9 değildir. Yüzde verilmedi.

---

## 18. Devam / devir

Sonraki denetçi şunları yeniden koşmadan kabul etmesin:

- Pinli SHA’lar Bölüm 0’dadır. Blue Horizon uzak ucu `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` oldu; fizik için tam yeniden okuma yapılmadı.
- P04 ve P06 `main`’de yoktur. Fixed In Branch: NEPTUNE-010, NEPTUNE-012. Partially Fixed: NEPTUNE-004 (`RightWorld` P04’te duruyor). NEPTUNE-021 kaldırıldı; çerçeve düzeltmesi NEPTUNE-004 içindedir.
- Birleşmeden sonra da bakılacaklar: sürüklemesi kapalı profillerde dt kırpması, canlı hidrostatik, ikiz–bitki farkı, P06 Runtime bağı.
- Sonda girdileri ve çıktıları Ek A’dadır. `/tmp` koşumları bu turdan sonra kalıcı sayılmamalıdır.
- Çapraz denetim yapılmadı. HYDRA kontrolünün bu bitkide uygulanabilir olduğu, ATHENA ikiz hatasının fizik hatasından ayrıldığı ayrıca bakılmalıdır.

## Ek A — Sonda girdileri ve çıktıları

`/tmp` kalıcı değildir. Aşağıdaki tarif aynı sayıları yeniden üretmek içindir. Hepsi `main` `44c66353` üzerindedir; P04/P06 satırları ayrıca belirtilir.

**A1. İlk sabit kuvvet.** `IntegrateMarine`, sürükleme 0, `F=18 N`, `m=13,5 kg`, `I=(1,1,1)`, `T=1 s`. `dt=0,02`: `v=1,333333`, `x=0,680000`. Analitik `x=0,666667`. İlerleme `0,013333 = 0,5*(F/m)*dt`.

**A2. İlk sıfır sürükleme kırpması.** Aynı `F` ve `m`, `dt=0,10`, 10 adım. Çıktı `v=0,666667`. Bu profil koşusu değildir.

**A3. Revizyon dt taraması.** Her profil `VehicleProfileJsonLoader` + `VehicleProfilePhysicsResolver` ile çözüldü. Yelkin için sürükleme ayrıca sıfırlandı. Başlangıç: `vx=0,3 m/s`, `wz=20 deg/s`, `Fx=10 N`, `Tz=0,4 N·m`. Bir `IntegrateMarine(dt)` ile aynı aralığın 0,01 s dilimleri karşılaştırıldı. Zaman kaybı: tek adım hızı, dilimli hızdan belirgin küçük ve `subDt>0,05`.

| Profil | dt 0,06 | 0,10 | 0,20 | 1,0 | Zaman kaybı |
|---|---|---|---|---|---|
| Mavera | subDt 0,020 | 0,025 | 0,029 | 0,029 | yok |
| Surface MK1 | 0,020 | 0,020 | 0,022 | 0,024 | yok |
| Derun | 0,0017 | 0,0017 | 0,0031 | 0,0156 | yok; dt=0,10 `vx` 0,341276 = referans |
| Mini ROV | 0,0025 | 0,0025 | 0,0031 | 0,0156 | yok; dt=1,0 farkı 4e-4, kırpma değil |
| ARAZİ | subDt=dt | dt | dt | dt | var; dt=0,10 `vx` 0,313158, referans 0,326316 |
| Quad | subDt=dt | dt | dt | dt | var; dt=0,10 `vx` 0,456250, referans 0,612500 |
| Demirağ | subDt=dt | dt | dt | dt | var; dt=0,10 `vx` 0,358824, referans 0,417647 |
| Yelkin, sürükleme 0 | subDt=dt | dt | dt | dt | var; dt=0,10 `vx` 0,311905, referans 0,323810 |

**A4. Yakınsama.** A1 girdileri, `dt=0,02 / 0,01 / 0,005`. Konum ilerlemesi 0,013333 / 0,006667 / 0,003333 m.

**A5. Roll.** Derun çözülmüş parametre, roll 12°, pitch −8°, kuvvet ve moment 0, 5 s, `dt=0,02`. Çıktı roll 12,000, pitch −8,000.

**A6. Uzun koşu.** Derun, `Fx=8 N`, 60 s, `dt=0,02`, hız tavanı 50. Çıktı sonlu, `vx=0,480506 m/s`.

**A7. Enerji.** Sürükleme 0, `m=10`, `I=(1,2; 1,5; 1,8)`, `ω=(30,−10,40) deg/s`, 20 s. KE bağıl değişim `+7,865e-3`.

**A8. Yaw tahsisi.** Main Derun profili, `ActuatorManager`, istek `Tz=2`. Çıktı `Tz=2,00`. 50 adım × 0,02 s sonra yaw `+19,109°`. Sol itici `y=−0,18`, tam ileri `Tz=+3,240`.

**A9. P04.** Aynı Derun sol itici `y=+0,18`, `Tz=−3,240`. VTOL 8 m/s doğu/kuzey kuvvet farkı 0. `dt=0,10` sıfır sürükleme hâlâ kırpılır. `RightWorld` değişmedi.

**A10. P06.** Dalga `A=0,5 m`, `λ=20 m`: `η=0,5`, `ω²/g=k`. ISA `z=0`: `ρ=1,225`, `T=288,15 K`. FK bayrağı kapalı/açık `|ΔF|≈19,70 N`.

Bu rapor depo içine yazılmadı. Commit, push ve PR işlemi yapılmadı.
