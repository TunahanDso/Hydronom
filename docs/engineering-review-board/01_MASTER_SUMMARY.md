# 01 — Hydronom Engineering Review Board: Nihai Ana Özet

> **Durum: NİHAİ.** Yedi bağımsız denetim raporu (HYDRA, NEPTUNE, ARGUS, ATHENA, ATLAS, ORION, PROMETHEUS) ve sekiz çapraz denetimin tamamı tamamlandı ve konsolide edildi. Tüm denetimler salt okunur yürütüldü.

> **Herkese açık depo:** TunahanDso/Hydronom herkese açıktır. Güvenlik bulguları ATLAS-004, ATLAS-007, ATLAS-008, ATLAS-009, ATLAS-016, ATLAS-020 bu paketten çıkarılmıştır; kimlik ve önem korunur, ayrıntı koordinatörden özel olarak alınabilir.

Hazırlayan: Koordinatör (Grok Bot). Ana inceleme tabanı: `main` @ `44c663533402305c7f611c56434aad2d34491bf5`. Geliştirme dalları ve PR'lar kendi commit SHA'larıyla raporlanır; bir dalda düzeltilmiş sorun `main` üzerinde düzelmiş sayılmaz.

## 1. Denetçi Durumu ve Bulgu Sayıları

| Denetçi | Toplam | P0 | P1 | P2 | P3 | P4 | Durum |
|---|---:|---:|---:|---:|---:|---:|---|
| HYDRA | 16 | 2 | 7 | 6 | 1 | 0 | Tamamlandı |
| NEPTUNE | 25 | 0 | 8 | 13 | 4 | 0 | Tamamlandı |
| ARGUS | 25 | 1 | 11 | 11 | 2 | 0 | Tamamlandı |
| ATHENA | 26 | 0 | 9 | 11 | 5 | 1 | Tamamlandı |
| ATLAS | 24 | 0 | 2 | 13 | 9 | 0 | Tamamlandı |
| ORION | 28 | 1 | 8 | 17 | 2 | 0 | Tamamlandı |
| PROMETHEUS | 10 | 0 | 0 | 5 | 3 | 2 | Tamamlandı |
| Çapraz denetimler (8 adet) | 39 | 0 | 11 | 21 | 7 | 0 | Tamamlandı |
| **Toplam (ham)** | **193** | **4** | **56** | **97** | **33** | **3** | |

**Tekilleştirme özeti:** Toplam **193** bulgu satırı vardır (154 bağımsız denetim + 39 çapraz denetim). `DuplicateOf` bağlantısı ile **12** tekrar eşleştirilmiştir; tekil bulgu sayısı **181**'dir (tekil dağılım: **3 P0**, **50 P1**, **92 P2**, **33 P3**, **3 P4**). Tüm satırlar `09_MASTER_FINDINGS.csv` (özel pakette `08_MASTER_FINDINGS.csv`) dosyasında izlenebilirlik için korunur.

## 2. En Kritik 10 Bulgu

- **ORION-002 (P0, Open)** — Blue Horizon MissionCompleted bağımsız saha doğruluğuna bağlı değil. `development/operation-blue-horizon` @ `439a5b51`
- **ARGUS-001 (P0, Fixed In Branch)** — EstimatedOnly kipinde algı planlama ve görev varışı fizik gerçeğini kullanıyor. `main` @ `44c66353`
- **HYDRA-002 (P0, Partially Fixed)** — Görev yöneticisi varışı hız şartı olmadan tamamlıyor. `main` @ `44c66353`
- **NEPTUNE-001 (P1, Open)** — Canlı SIL bitkisi aile 6-DoF modellerini çalıştırmıyor. `main` @ `44c66353`
- **NEPTUNE-006 (P1, Open)** — Dijital ikiz rollout canlı bitkiden farklı kuvvet kullanıyor. `main` @ `44c66353`
- **NA-001 (P1, Fixed In Branch)** — main kestirimdeki açısal hızı derece/s olarak ikizin ve canlı yelken adımının radyan/s alanına yazıyor. `main` @ `44c66353`
- **ATHENA-001 (P1, Open)** — AC20 450 hücrelik kampanyada doğrulanmış görev tamamlanması yok. `main` @ `44c66353`
- **ORION-024 (P1, Open)** — PR #36 ile PR #37 Program.SilReserve.cs üzerinde metin çakışıyor. `development/simulation-engine-p04` @ `bb94d40c`
- **ATLAS-002 (P1, Fixed In Branch)** — Gateway komutu 202 Accepted döner; Runtime iletimi kayıtlı değil. `main` @ `44c66353`
- **ATLAS-001 (P1, Open)** — HydRust HIL/MCU hazır değil; canlı host çekirdek gözetimini bağlamıyor. `main` @ `44c66353`

Ek olarak HYDRA+NEPTUNE çapraz denetimi araç ailesi tahsis/kontrol kusurlarını ortaya çıkarmıştır: Mini ROV yaw ters/sıfır (`HN-002`, P1), Surface MK1 dururken dönememe + 85° üstü surge kesilmesi (`HN-003`, P1), Quadrotor yatay `Fx` üretememe (`HN-004`, P1). Ayrıca `HYDRA-004` (P1, Open) gereği `MissionObservabilityGate` hem `main` hem PR #37'de varsayılan kapalıdır.

- **Güvenlik bulguları (ATLAS-004, ATLAS-007, ATLAS-008, ATLAS-009, ATLAS-016, ATLAS-020):** Herkese açık dalda ayrıntıları çıkarılmıştır; fiziksel test/HIL öncesi zorunlu kapılar arasındadır ve ayrıntıları koordinatörden özel olarak alınabilir.

## 3. İyi Çalışan ve Korunması Gereken Mimari Kararlar (Bölüm 22)

- **Tek otoriter karar hattı niyeti ve modüler Runtime yapısı:** `Program.cs` / partial dosya ayrımı, `AdvancedDecision`, `AdvancedTaskManager`, `SafetyLimiter` ve `PlatformControlModule` ayrımı okunabilir ve genişletilebilir.
- **Fail-closed C# ↔ HydRust sanal aktüatör köprüsü:** HydRust çökmesi, zaman aşımı veya Disarm durumunda fizik bitkisine sıfır komut verilmesi (`ATLAS` arıza yönetimi R4) güçlü bir temeldir; korunmalı ve zaman aşımı bütçesi kısaltılarak geliştirilmelidir (`TH-003`).
- **Kütüphane 6-DoF RK4 motoru ve determinizm:** `SimulationEngine` RK4 analitik testleri ve aynı tohumda determinizm `NEPTUNE` tarafından doğrulandı (`R3`). Canlı `IntegrateMarine` yerine bu kütüphane çekirdeğine geçiş mimariyi sadeleştirir.
- **Studio ve Replay altyapısı:** Avalonia Studio + ayrı Runtime süreci + kayıt/işaret/replay yolu + 150 geçen `Studio.Tests` (`ORION` R4) gerçek bir geliştirici aracıdır; çoklu araç görünümü eklenerek korunmalıdır.
- **PR #37 (`7e52a5b8` / `97fb922d`) yönü doğru:** `AutonomyState` ile `EstimatedOnly` sızıntısının kapatılması (`ARGUS-001`/`HYDRA-001`), engelli global planlama (`HYDRA-003`, duvar açıklığı 0,228 m → 1,064 m), açısal hız birim düzeltmesi (`NA-001`/`HN-005`) ve Demirağ hover yerleşmesi (`0,070 m` kalıcı hata) doğru yönde adımlardır; ancak PR #36 ile `Program.SilReserve.cs` çakışması (`ORION-024`) ve Windows CI kırığı çözülmeden birleştirilmemelidir.
- **Blue Horizon ortak dünya süreç ayrımı:** Üç ayrı `Runtime` + `hydrust-host` sürecinin tek ortak dünyada çalıştırılması (`ORION` R4) iyi bir mimari deneydir; bağımsız saha doğruluğu kapısı (`ORION-002`) eklendiğinde gerçek bir filo doğrulama platformuna dönüşür.
- **Öğrenme enerjisi muhasebesi ayrımı:** `Intelligence Lab` tarafında keşif/kimliklendirme enerjisinin görev enerjisinden ayrılması (`ATHENA`, `PROMETHEUS`) bilimsel olarak doğru ve yayın değeri taşıyan bir tasarımdır.

## 4. Çelişkili Hazırlık Seviyeleri ve Önem Derecelerinin Uzlaştırılması

| Konu | Denetçi / Çapraz Değerlendirmeleri | Nihai Kurul Kararı | Gerekçe |
|---|---|---|---|
| **Gateway hazırlığı** | ORION: R4 vs ATLAS: R3 | **R3 (`main`)** | ORION+ATLAS çapraz denetimi mutabakatı: telemetri/WS/RBAC mevcut ancak komut Runtime'a iletilmiyor (`ATLAS-002`/`ORION-001`) ve tek araç yuvası var (`ORION-005`). |
| **Filo koordinasyonu** | ORION: `main` R3, Blue Horizon R4 vs PROMETHEUS: R2 (`PA-001`) | **`main` R3; Blue Horizon R4** | `main` üzerinde Core birim testleri var (R3), ancak ürün host'ları filo döngüsünü çalıştırmıyor (`ORION-003`). Blue Horizon üç gerçek süreçle çalışıyor (R4); ancak filo öğrenmesi/öngörülü ikiz R4 değil (`XO-001`). |
| **Dijital ikiz** | ATHENA: R4, PROMETHEUS: R4 vs NEPTUNE+ATHENA & `PA-002` | **R3 (`main`)** | Runtime bağlantısı mevcut (R4 niyeti), ancak canlı bitkiden farklı kuvvet yasası (`NEPTUNE-006`/`ATHENA-009`), açısal hız derece/s → rad/s birim hatası (`NA-001`, Derun 2 s'de 19,07° vs 0,61°), kestirim yokken fizik durumunun kestirim diye alınması (`XA-001`) nedeniyle fiziksel tutarlılık R3'te kalır. |
| **Gerçek zamanlı performans** | ATLAS: R4 vs ATLAS+HYDRA (`TH-001`, `TH-003`) | **R3 (`main`)** | 80 tiklik kısa SIL ölçümü bütçe içinde (p99 2,2–3,6 ms), ancak yapılandırılan 100 Hz aktüatör / 50 Hz kontrol hızları tikten hızlı çalışamıyor (`TH-001`), HydRust okuma zaman aşımı 1500–2000 ms (`TH-003`) ve `main` pin'inde uzun soak yok. |
| **Aktüatör yönetimi** | ATLAS: R4 (köprü) vs NEPTUNE: R2 (canlı dinamik) & HYDRA+NEPTUNE (`HN-002..004`) | **R3 (`main`)** | Fail-closed HydRust köprüsü entegre (R4), ancak canlı tahsiste gecikme/eğri/batarya düşüşü yok (`NEPTUNE`) ve Mini ROV/MK1/Quadrotor tahsis-kontrol uyumsuzlukları (`HN-002..004`) var. |
| **Sensör simülasyonu** | ARGUS: R4 vs NEPTUNE: R3 (gerçek/gürültü ayrımı) | **R4 (`main`, şerhli)** | Dört sim backend Runtime telemetrisine bağlı (ARGUS uzman değerlendirmesi R4); ancak gürültü modeli bağımsız doğrulanmadı ve varsayılan kipte karar gerçek durumu okuyabiliyor (`ARGUS-010`). |
| **Devreye alma zinciri önemi** | ARGUS-009: P1 vs PROMETHEUS-001: P2 (`PA-003`) | **P1 (`ARGUS-009`)** | Self-Discovery'nin Runtime'dan Gateway'e ürün akışı olmaması donanım geçişini ve ana ürün iddiasını doğrudan engeller; `PROMETHEUS-001` `DuplicateOf: ARGUS-009` olarak işaretlendi. |
| **ORION-021 vs ATLAS-022** | ORION-021: P2 vs ATLAS-022: P3 | **P3 (`ATLAS-022`)** | ORION+ATLAS çapraz denetimi aynı kaynak satırı için P3 kalibrasyonunu önerdi; `ORION-021` `DuplicateOf: ATLAS-022`. |
| **ATHENA-025 (Blue Horizon öğrenme)** | ATHENA-025 (P2) vs `XO-001..010` | **XO bulguları esas alınır** | ORION+ATHENA çapraz denetimi `cf6aa1f7` ucunu inceleyerek `ATHENA-025`'in sığ kaldığını ve `XO-001` (P1) başta olmak üzere `XO` bulgularıyla ikame edilmesini belirledi. |
| **HYDRA-005 / ORION-014 / ARGUS-002** | P1 / P1 / P0→P1 | **Tekil kök: `ARGUS-002` (P1, Fixed In Branch)** | Aynı `Program.SilSession.cs` varış kontrolü yolu; `HYDRA-005` hız şartı eksikliğini ayrıca not eder (kök varış hızı hatası `HYDRA-002` P0 olarak ayrı korunur). |
| **HN-005 vs NA-001** | İkisi de P1 (`Program.SilReserve.cs:189`) | **Tekil kök: `NA-001` (P1, Fixed In Branch)** | `NA-001` hem ikiz (`:371`) hem canlı yelken (`:189`) derece/s → rad/s hatasını kapsar; `HN-005` `DuplicateOf: NA-001`. |

## 5. Alt Sistem Hazırlık Seviyeleri Tablosu (Bölüm 21 — Tüm 25 Alt Sistem)

Ölçek Hydronom'a özeldir (resmî TRL değildir): R0 Fikir, R1 Mimari tanım, R2 Prototip, R3 Bileşen testi, R4 Entegre yazılım, R5 Tekrarlı SIL, R6 Uzun/zorlayıcı SIL, R7 HIL, R8 Kontrollü fiziksel, R9 Gerçek operasyon. Gerekçesiz yüzde üretilmemiştir.

| # | Alt Sistem | `main` (`44c66353`) | Aktif Dal Durumu | Gerekçe ve Temel Kanıt / Bulgu |
|---|---|---|---|---|
| 1 | **Otonomi** | **R4** | PR #37: **R4** | Üretim host zinciri çalışır; Mavera nokta görevi yerleşir. Ancak `main` `EstimatedOnly` gerçek durumu sızdırır (`ARGUS-001`/`HYDRA-001`, PR #37'de kapalı); gözlenebilirlik kapısı her iki dalda varsayılan kapalı (`HYDRA-004`). |
| 2 | **Navigasyon** | **R3** | PR #37: **R4** | `main` global planlayıcısı engeli görmez (`HYDRA-003`, duvar açıklığı 0,228 m, çıkmaz iptal etmez). PR #37'de duvar 1,064 m ve çıkmaz `TARGET_UNREACHABLE`; ancak hareketli engel izi senaryo gerçeğinden gelir (`AH-001`). |
| 3 | **Kontrol** | **R3** | PR #37: **R4** (kısmi) | `main`'de yalnız Mavera yerleşti; ARAZİ ve Demirağ yerleşmedi, Derun derinliğe inmedi (`HYDRA-013`). PR #37'de Demirağ hover yerleşti (0,070 m), ancak ARAZİ yine yerleşmedi ve Mini ROV/MK1/Quadrotor tahsis-kontrol sorunları açık (`HN-001..006`). |
| 4 | **Görev yönetimi** | **R3** | PR #37 / Blue Horizon: **R4** (şerhli) | `main`'de hız şartı olmadan varış (`HYDRA-002` P0: Demirağ 4,316 m/s, ARAZİ 0,872 m/s). Blue Horizon ortak görev akışı çalışır ancak `MissionCompleted` bağımsız saha doğruluğuna bağlı değil (`ORION-002` P0). |
| 5 | **Fizik motoru** | **R3** | PR #36: **R3**; PR #38: **R3** (Runtime bağı **R1**) | Canlı Runtime `IntegrateMarine` kullanır (`NEPTUNE-001`); 6-DoF/deniz/kara/yelken kütüphaneleri R3, hava/VTOL R2. Derun canlıda yüzdürmesiz (`NEPTUNE-002`), düzlem kelepçesi var (`NEPTUNE-005`). |
| 6 | **Sensör simülasyonu** | **R4** | — | Dört sim backend Runtime telemetrisine bağlı (ARGUS R4). Gürültü modeli ve gerçek/kestirim ayrımı bağımsız doğrulanmadı (NEPTUNE R3 şerhi). |
| 7 | **Sensör füzyonu** | **R3** | — | CDSE canlı ancak son ölçümü kopyalar, GPS yokken XY=0 yer tutucusu üretir (`ARGUS-003`, `XA-002`). EKF kütüphanede ve irtifa kusuru var (`ARGUS-004`). |
| 8 | **Otomatik keşif** | **R2** | — | `PassiveDeviceDiscovery` sınıf ve testi var; üretim host'u tarama yapmıyor, canlı devreye alma oturumu yok (`ARGUS-009`, `PROMETHEUS-001`). |
| 9 | **Kalibrasyon** | **R2** | — | Pasif kalibrasyon analiz sınıfı var; canlı sensör örneklerine uygulanmıyor (`ARGUS`, `PROMETHEUS`). |
| 10 | **Aktüatör yönetimi** | **R3** | — | Fail-closed HydRust köprüsü entegre (ATLAS R4), ancak canlı tahsiste aktüatör gecikmesi/batarya düşüşü yok (NEPTUNE R2) ve araç ailesi tahsis kusurları mevcut (`HN-002..004`). |
| 11 | **HydRust** | **R4** (sanal host) | MCU: **R1** | Sanal `hydrust-host` Runtime SIL'e bağlı (`ATLAS` R4). `thumbv7em` MCU çekirdeği yalnız derlenir; adaptör, WCET, HIL yok (`ATLAS-001`, MCU R1). |
| 12 | **HydroLink** | **R3** | P07: testler kırmızı | HR/2 sözleşmesi ve 22 Core testi geçer; canlı yolda protokol/güvenlik eksikleri var (`ATLAS-004`). |
| 13 | **Gateway** | **R3** | P07: köprü ekli, varsayılan kapalı, CI kırmızı | Telemetri, WS, RBAC host'ta; ancak `main`'de komut Runtime'a iletilmeden `Accepted=true` döner (`ATLAS-002`/`ORION-001`) ve tek araç yuvası vardır (`ORION-005`). |
| 14 | **Studio** | **R4** | PR #31: **R4** | Avalonia arayüzü, ayrı Runtime süreci, replay, editör ve wgpu yolu entegre; `Studio.Tests` 150/150 geçti. Çoklu araç izlemede tek araç çizer (`ORION-006`). |
| 15 | **Web Ops** | **R2** | — | Gözlem prototipi; filo ekranı yer tutucu, komut/görev geçmişi yok, eksik tazelik yaşını 0 ms gösterir (`ORION-012`). |
| 16 | **Filo koordinasyonu** | **R3** | Blue Horizon (`cf6aa1f7`): **R4** | `main` Core filo motoru birim testinde (R3), ürün host'ları çalıştırmaz (`ORION-003`). Blue Horizon üç süreçli ortak görev yürütür (R4), ancak tek tohum ve `ORION-002` P0 açık; filo öğrenmesi R2 (`XO-001`). |
| 17 | **Dijital ikiz** | **R3** | PR #37: **R3–R4** | Runtime Shadow/Predictive yolu bağlı, ancak canlı bitkiden farklı kuvvet yasası (`NEPTUNE-006`/`ATHENA-009`), açısal hız birim hatası (`NA-001`, PR #37'de düzeltilmiş) ve kestirim yokken fizik sızıntısı (`XA-001`) var. |
| 18 | **Yapay zekâ** | **R2** | — | Kural tabanlı karar üretimde; LLM danışmanı isteğe bağlı ve hareket yazmaz. Eğitilmiş ML, RL, JEPA, PINN, Neural ODE ürün yolunda yok (`ATHENA`, `PROMETHEUS`). |
| 19 | **Öğrenme** | **R3** | P05 (PR #39): **R3**; Blue Horizon: **R2** | C# SysID ve AC20 testleri var; ancak 0/450 doğrulanmış görev tamamlanması (`ATHENA-001`), 180 kıyasın tamamı sonuçsuz (`ATHENA-003`), öğrenilen model sonraki göreve otomatik bağlanmıyor. |
| 20 | **Enerji yönetimi** | **R3** | — | SIL enerji sayacı, öğrenme maliyeti ayrımı ve Predictive rezerv Hold yolu var; ancak tahminci aile fiziği eksik ve `EvaluateSilReserve` sim akıntısı/SIL sayacı kullanır (`AH-002`, `XO-006`). |
| 21 | **Arıza yönetimi** | **R4** | — | C# HydRust çökme ve zaman aşımında fail-closed; Disarm=0 doğrulandı (`ATLAS`). Host watchdog eksik. |
| 22 | **Veri arşivi** | **R3** | — | Studio arşiv yolu ve `Hydronom.Data` mevcut; ancak Runtime doğrudan `Hydronom.Data` arşivine yazmaz ve yayımlanan SIL arşivi lab kimliklendirme sözleşmesini karşılamaz (`XA-003`). |
| 23 | **Replay** | **R4** | — | Studio kayıt, işaret ve arşiv yolu çalışır (`ORION`); canlı replay bellekte yürür. |
| 24 | **Gerçek zamanlı performans** | **R3** | Blue Horizon: **R4** (tek koşu) | Kısa SIL adım süresi bütçe içinde (p99 2,2–3,6 ms), ancak 100 Hz aktüatör / 50 Hz kontrol hızları tikle sınırlı (`TH-001`), HydRust okuma zaman aşımı 1500–2000 ms (`TH-003`) ve `main` üzerinde uzun soak yok. |
| 25 | **Donanım hazırlığı** | **R1** | — | Kart, HIL, PWM/CAN ve aktif sensör sürücüsü yok (`ATLAS-001`, `ARGUS-008`, `PROMETHEUS`). |

## 6. Nihai Sistem Değerlendirmesi (Bölüm 20 — 25 Sorunun Kanıtlı Yanıtları)

1. **Hydronom bugün gerçekten ne yapabiliyor?**
   `main` (`44c66353`) üzerinde tek araçlı Runtime SIL, Avalonia Studio (ayrı Runtime süreci + replay + 150 birim testi), Gateway telemetri/WS gözlemi, fail-closed sanal `hydrust-host` bağlantısı ve kural tabanlı Mavera nokta görevi çalışıyor (`HYDRA`, `ATLAS`, `ORION`). Blue Horizon dalında (`439a5b51`..`cf6aa1f7`) üç ayrı Runtime + HydRust süreci ortak dünyada bir görevi uçtan uca koşabiliyor, ancak başarı kapısı bağımsız değil (`ORION-002`).
2. **Hangi özellikler yalnızca kod seviyesinde mevcut?**
   Kütüphane 6-DoF `SimulationEngine`, `MarineHydrodynamicsModel`, `GroundVehicleDynamicsModel`, `ActuatorDynamicsModel`, `BatteryEnergyModel` (`NEPTUNE-001`), EKF sensör füzyonu (`ARGUS-004`), `PassiveDeviceDiscovery` ve pasif kalibrasyon (`ARGUS-009`), PR #38 `ScenarioEventEngine` Runtime bağı (`NEPTUNE`), çevrimdışı Intelligence Learning / Lab kimliklendirme sınıfları (`ATHENA`), `main` üzerindeki Core filo motoru (`ORION-003`) ve `thumbv7em` MCU çekirdeği (`ATLAS-001`).
3. **Hangi özellikler gerçek Runtime'a bağlı?**
   `VehicleState.IntegrateMarine` canlı fizik adımı (ve yelken/kara/hava sadeleştirilmiş adımları), dört sim sensör backend'i, CDSE son-ölçüm füzyonu, `AdvancedDecision` / `AdvancedTaskManager` / `SafetyLimiter` / `PlatformControlModule`, `ActuatorManager`, fail-closed `hydrust-host` köprüsü (ancak `--sil-route` bunu dışlar, `TH-002`), Shadow/Predictive dijital ikiz yolu (`Program.SilReserve.cs`) ve Gateway TCP telemetri yayını.
4. **Hangi araçlar hangi görevleri tamamlayabiliyor?**
   - **Mavera:** Düz nokta, U dönüş ve sabit akıntı SIL görevlerini yerleşerek tamamlıyor (`HYDRA`); engelli parkur yalnız PR #37'de güvenli açıklıkla (1,064 m) geçiliyor (`HYDRA-003`).
   - **Derun:** Yatay GPS'siz görev `main`'de yalnız gerçek durum sızıntısıyla tamamlandı (`HYDRA-001`/`ARGUS-001`), PR #37 `EstimatedOnly`'de tamamlanmadı. Derinlik görevi (-2 m) her iki dalda erken bitiyor (`HYDRA-013`).
   - **Demirağ:** `main`'de 4,316 m/s ile sahte tamamlandı (`HYDRA-002`); PR #37'de hover yerleşti (0,070 m hata).
   - **ARAZİ:** `main`'de 0,872 m/s ile tamamlandı; PR #37'de 0,436 m/s ile yine durmadı (`HYDRA-002`).
   - **Yelkin:** Sıfır rüzgârda itki 0; ancak `main`'de açısal hız birim hatası dümen tepkisini bozuyor (`NA-001`/`HN-005`, PR #37'de düzeltilmiş) ve yatma düzlem kelepçesiyle siliniyor (`NEPTUNE`).
   - **Mini ROV / Surface MK1 / Quadrotor:** Kontrol-tahsis sondaları ciddi fiziksel uyumsuzluklar gösterdi (`HN-002`, `HN-003`, `HN-004`); tam Runtime görevleri doğrulanmadı.
5. **Simülasyon fiziksel açıdan ne kadar güvenilir?**
   Yazılım döngüsü doğrulaması için yeterli, ancak fiziksel öngörü için güvenilir değil (`R3`). Canlı bitki aile modellerini çalıştırmıyor (`NEPTUNE-001`), Derun'da yüzdürme/yerçekimi yok (`NEPTUNE-002`), yüzey/kara araçları düzleme kelepçeli (`NEPTUNE-005`), canlı aktüatör gecikmesi ve batarya düşüşü yok ve hiçbir profil katsayısı fiziksel ölçüme dayanmıyor (`NEPTUNE-019`).
6. **Dijital ikiz ne kadar doğru tahmin yapıyor?**
   `main` üzerinde güvenilir değil (`R3`). İkiz, canlı bitkiden farklı kuvvet yasası (sabit sezgisel kuvvet, yerçekimi/lastik/yelken yok) kullanıyor (`NEPTUNE-006`/`ATHENA-009`), açısal hızı derece/s yerine rad/s sanıyor (`NA-001`: Derun 2 s sonra canlı yaw 0,61° iken ikiz 19,07°), kestirim yokken fizik durumunu kestirim diye alıyor (`XA-001`). Aynı kuvvet ve doğru birimle 2 s sapma düzlem deniz araçlarında birkaç cm, Mini ROV'da 0,67 m, hava araçlarında ~2 m oldu (`NEPTUNE+ATHENA`).
7. **Öğrenme mekanizmaları gerçekten fayda sağlıyor mu?**
   Bugün için **hayır / kanıtlanmamış**. AC20 kampanyasında 450 geçerli kayıtta doğrulanmış görev tamamlanması 0/450 (`ATHENA-001`), 180 istatistiksel karşılaştırmanın tamamı Holm düzeltmesi sonrası sonuçsuz (`ATHENA-003`), Active kolun ek enerjisi öğrenme maliyetinden geliyor (`ATHENA-002`). Filo düzeyinde de Blue Horizon `cf6aa1f7` ucunda öğrenmenin veya öngörülü ikizin ortak görevi iyileştirdiğini gösteren kayıtlı ablasyon yok (`XO-001`).
8. **Hydronom yeni bir aracı ne ölçüde otomatik tanıyabilir?**
   Yalnız kod/birim testi düzeyinde (`R2`). `PassiveDeviceDiscovery` sanal uç gözlemi yapıyor; üretim host'u veri yolu/port taramıyor ve Runtime'dan Gateway devreye alma ekranına uzanan canlı bir zincir yok (`ARGUS-009`, `PROMETHEUS-001`).
9. **Sensörlerini ne ölçüde otomatik kalibre edebilir?**
   Yalnız analiz sınıfı düzeyinde (`R2`). Pasif kalibrasyon çıktısı canlı sensör örneklerine geri uygulanmıyor (`ARGUS`, `PROMETHEUS`).
10. **Kendi dinamik özelliklerini öğrenebilir mi?**
    Çevrimdışı/test ortamında tek eksenli kütle/sönüm (`m, d, q`) kestirimi var (`R3`), ancak yayımlanan SIL arşivi lab sözleşmesini karşılamıyor (`XA-003`), Derun kayıtlarında yatay kestirim sıfır (`XA-002`), yelken kimliklendirmesi sim rüzgârını gözlem sanıyor (`XA-007`) ve öğrenilmiş model Runtime'a varsayılan kapalı bir yapılandırmayla giriyor (`PROMETHEUS`, `ATHENA`). Kendi kendine çalışan çevrimiçi kimliklendirme yok.
11. **Üç araç ortak görev gerçekleştirebilir mi?**
    `main` üzerinde **hayır** (`ORION-003`, `ORION-005`). `development/operation-blue-horizon` dalında (`439a5b51`..`cf6aa1f7`) üç ayrı Runtime + HydRust süreci tek tohumda ortak görevi uçtan uca yürüttü (adım p95 6,155 ms, `ORION` R4); ancak `MissionCompleted` bağımsız saha doğruluğuna bağlı değil (`ORION-002` P0, `XO-002`) ve tekrarlı kampanya yok.
12. **Sistem uzun süreli aktif görevlerde çalışabilir mi?**
    `main` pin'inde (`44c66353`) doğrulanmadı. 3 saatlik soak CI kaydı eski bir SHA'ya (`fac73fec`) aittir (`ATLAS`). Mevcut ölçüm 80 tiklik kısa pencerelerle sınırlıdır; bellek sızıntısı, duvar saati kayması ve uzun kuyruk gecikmesi ölçülmedi (`ATLAS+HYDRA`).
13. **Mevcut mimari 10 veya daha fazla araca ölçeklenebilir mi?**
    **Bugün hayır** (`ORION+ATLAS`). `main` tek araçlıdır (sabit 5055/5060 portları, Gateway'de tek araç yuvası — `OA-001`, `ORION-005`). Aynı profilin iki örneği aynı HydRust tel kimliğini alır (`OA-002`). Blue Horizon filo adımı her tikte en yavaş aracı senkron bekler (`OA-003`, 60 s zaman aşımı). 3 Runtime ≈ 236 MB, 3 hydrust-host ≈ 6,7 MB RSS ölçüldü; 10 araç için ~0,8 GB yalnız tahmindir, ölçülmedi.
14. **Raspberry Pi veya Jetson üzerinde hangi bileşenler çalıştırılabilir?**
    Kuramsal olarak Linux üzerinde `Hydronom.Runtime` (.NET 8) ve `hydrust-host` (Rust) Pi 5 / Jetson Orin Nano / Intel N100 üzerinde çalıştırılabilir; `Hydronom.Studio` ise operatör istasyonunda kalmalıdır (`ATLAS`). Ancak hiçbir ARM/SBC kartında CPU, RSS, tick jitter veya termal ölçüm yapılmamıştır — önerilen hedeftir, doğrulanmış veri değildir.
15. **HydRust gerçek mikrodenetleyici aşamasına ne kadar yakın?**
    **Uzak (`R1`)** (`ATLAS-001`). `thumbv7em` çekirdek derlemesi geçiyor ancak donanım PWM/CAN/UART adaptörü, bağlı firmware imajı, host watchdog, WCET ölçümü ve HIL testi yok. Ayrıca C# tarafındaki okuma zaman aşımı 1500–2000 ms (`TH-003`).
16. **Hydrocard geliştirmesine başlamadan önce hangi mimari kararlar kesinleşmeli?**
    (1) Alt seviye otopilot sınırı: HydRust yalnızca yerel güvenlik/aktüatör köprüsü mü olacak, yoksa tam tutum/hız kontrolü mü yapacak? (`PROMETHEUS`, `ATLAS`). (2) HydroLink tel protokolü (kimlik, sıra, ACK, zaman damgası, watchdog). (3) Gerçek zamanlı tik ve kontrol/aktüatör frekans bütçesi (`TH-001`, `TH-003`, Demirağ VTOL hız gereksinimi). (4) Araç profili → fiziksel aktüatör eşleme sözleşmesi (`HN-002..004`) ve çoklu araç örnek kimliği (`OA-002`). (5) Seçilen sensör/aktüatör veri yolu (CAN / UART / MAVLink / ROS 2 köprüsü).
17. **Fiziksel testlerden önce giderilmesi gereken en önemli 10 eksik nedir?**
    1. Bağımsız varış hızı ve durma şartı (`HYDRA-002` P0) ve Derun derinlik varış eşiği (`HYDRA-013`).
    2. Karar/plan/görev durumunun fizik gerçeğinden tamamen yalıtılması (`ARGUS-001`/`HYDRA-001` PR #37 birleştirmesi + `AH-001..003`) ve `MissionObservabilityGate` varsayılan açık yapılması (`HYDRA-004`).
    3. Canlı fizik bitkisi ile kütüphane 6-DoF ve dijital ikiz kuvvet/birim tekilleştirmesi (`NEPTUNE-001`, `NEPTUNE-002`, `NEPTUNE-006`, `NA-001`).
    4. Sensör füzyonunda XY=0 yer tutucusunun kaldırılması ve geçerli kestirim/EKF bağlantısı (`ARGUS-003`, `ARGUS-004`, `XA-001`, `XA-002`).
    5. Araç aileleri kontrol/tahsis düzeltmeleri (`HN-001..006`) ve profil yetkisiyle uyumlu kuvvet/moment tavanları.
    6. PR #36 / PR #37 `Program.SilReserve.cs` çakışmasının (`ORION-024`) ve kırmızı CI'ların (Windows CI, P07 Foundation CI) kapatılması.
    7. Gerçek zamanlı tik-frekans ayrımı (`TH-001`), `--sil-route` dışındaki tam HydRust döngüsünde ölçüm (`TH-002`) ve HydRust zaman aşımı + host watchdog (`TH-003`, `ATLAS`).
    8. Blue Horizon `MissionCompleted` bağımsız saha doğruluğu kapısı (`ORION-002` P0) ve çoklu araç port/kimlik modeli (`OA-001..003`, `ORION-005`).
    9. Tek araç (Mavera) için tekrarlı, çok tohumlu SIL görev tabanı ve en az 3 saatlik `main` soak testi (`PA-004`, `ATLAS`).
    10. **Ağ/komut güvenlik kapıları:** Herkese açık daldan çıkarılan ATLAS güvenlik bulguları (ATLAS-004, 007, 008, 009, 016, 020) ile Gateway komut iletimi (ATLAS-002 / ORION-001) kapatılmadan ve P07 CI yeşile dönmeden dış ağa veya donanıma çıkılmamalıdır.
18. **Hangi işler fiziksel donanım olmadan tamamlanabilir?**
    Tüm P0/P1 yazılım düzeltmeleri (`ORION-002`, `HYDRA-002`, `HYDRA-004`, `HYDRA-013`, PR #36/#37 birleştirme ve CI onarımı), canlı fizik–ikiz tekilleştirmesi (`NEPTUNE-001/006`, `NA-001`), CDSE/EKF kestirim düzeltmesi (`ARGUS-003/004`), araç tahsis düzeltmeleri (`HN-001..006`), Gateway komut köprüsü ve güvenlik kapıları, çoklu araç port/yuva/örnek kimliği (`OA-001..003`), Mavera tekrarlı SIL görev tabanı, 3+ saatlik soak testi ve dürüst bir SysID ablasyon deneyi.
19. **Hangi işler ancak gerçek ölçümle doğrulanabilir?**
    Hidrodinamik/aerodinamik/lastik katsayıları (`NEPTUNE-019`), gerçek aktüatör gecikmesi/ölü bölgesi/batarya gerilim düşüşü, gerçek sensör gürültüsü/sapması ve su altı/GPS'siz navigasyon hatası, ARM/SBC (Pi 5 / Orin Nano) üzerindeki gerçek zamanlı tick jitter ve termal davranış, `thumbv7em` MCU WCET ve PWM/CAN elektriksel güvenlik/HIL doğrulaması.
20. **Mevcut yol haritamızda unutulan kritik mühendislik alanları var mı?**
    Evet: (1) Depo lisansı ve açık kaynak bağımlılık lisans uyumu (`PROMETHEUS` — 90 günlük ilk adım), (2) Çapraz PR entegrasyon kapısı ve tek kaynaklı SIL arşiv sözleşmesi (`ORION-024`, `XA-003`), (3) Kontrol zamanlama bütçesi ve özellikle VTOL (Demirağ) frekans gereksinimi (`ATLAS+HYDRA`), (4) Fiziksel deney protokolü ve saklı (held-out) doğrulama disiplini (`ATHENA`, `XO-005`), (5) Donanım güvenlik / acil durdurma (E-stop) ve host watchdog mimarisi (`ATLAS`).
21. **Hangi geliştirmeler gereksiz veya aşırı karmaşık?**
    Mevcut aşamada JEPA / V-JEPA dünya modelleri, PINN / Neural ODE, pekiştirmeli öğrenme (RL) ile görev kontrolü, dağıtık dijital ikiz, filo düzeyinde öğrenme (`XO-001`) ve beş araç ailesinin aynı anda fiziksel doğrulanması erken ve aşırı karmaşıktır (`PROMETHEUS`, `ATHENA`). Ayrıca alt seviye otopilotu, sensör sürücü yığınını ve fizik motorunu sıfırdan yazmak ekip ölçeği için verimsizdir.
22. **Hangi alanlarda mevcut açık kaynak çözümlerden faydalanmalıyız?**
    Alt seviye otopilot ve HIL için **ArduPilot / PX4** (MAVLink), sensör sürücü ve ara katman için isteğe bağlı **ROS 2** köprüsü (hareket yetkisi üretmeden), bağımsız fizik karşılaştırması için **Stonefish / VRX** (deniz), **JSBSim** (hava) ve **Project Chrono** (kara) — ancak `PA-006` gereği dış karşılaştırma canlı bitki tekilleştirildikten sonra yapılmalıdır.
23. **Hangi teknolojik özellikler Hydronom'u uluslararası ölçekte farklılaştırabilir?**
    (1) Kanıt etiketli (`E0`–`E6`), geri alınabilir, çok aileli bir **otomatik devreye alma ve doğrulama protokolü** (Self-Discovery → kalibrasyon → SysID → güvenlik kapısı), (2) **Öğrenme enerjisi muhasebesini** görev faydası ve geri ödeme (break-even) hesabına dahil eden çevrimiçi/yarı-çevrimiçi kimliklendirme, (3) Tek bir fail-closed aktüatör güvenlik katmanı (HydRust) altında farklı araç ailelerinin ortak görev yönetimi.
24. **Bir üniversite araştırma projesi olarak özgün katkımız ne olabilir?**
    "Kendi modelini kuran robot" fikri tek başına literatürde yeni değildir (`PROMETHEUS`, 45 kaynak). Özgün ve yayınlanabilir akademik katkı: (a) tek araçta (Mavera) kanıt etiketli, güvenli ve geri alınabilir devreye alma protokolü (6. ay teknik rapor), (b) keşif/öğrenme enerji maliyetini dürüstçe düşerek ölçülen görev faydası ve break-even deneyi (12. ay), (c) gerçek havuz/göl ölçümüyle simülasyon-gerçeklik boşluğunun kapatılması (24. ay).
25. **Önümüzdeki 90 gün boyunca hangi işleri hangi sırayla gerçekleştirmeliyiz?**
    1. **Gün 1–14 (Hafta 1–2): Lisans, P0 kapıları ve CI onarımı.** Depo lisansını netleştir; `ORION-002` (Blue Horizon bağımsız saha doğruluğu) ve `HYDRA-002` (varış hızı/durma şartı) + `HYDRA-013` kapat; PR #36 ve PR #37 `Program.SilReserve.cs` çakışmasını (`ORION-024`) çözüp `ARGUS-001`/`HYDRA-001`/`NA-001` düzeltmelerini tek bir yeşil CI ile `main`'e al; `MissionObservabilityGate` varsayılan açık (`HYDRA-004`).
    2. **Gün 15–30 (Hafta 3–4): Güvenlik, Gateway ve zamanlama kapıları.** Gateway komut köprüsü (`ATLAS-002`/`ORION-001`) ve tüm ATLAS güvenlik bulgularını kapatıp P07 CI'yı yeşile döndür; `TH-001` (tik–frekans ayrımı) ve `TH-003` (HydRust zaman aşımı + host watchdog) düzelt.
    3. **Gün 31–60 (Hafta 5–8): Fizik–ikiz tekilleştirmesi, kestirim ve tahsis.** Canlı bitkiyi kütüphane 6-DoF çekirdeğine bağla (`NEPTUNE-001/002/006`); CDSE XY=0 yer tutucusunu kaldır (`ARGUS-003/004`, `XA-001/002`); araç tahsis/kontrol kusurlarını (`HN-001..006`) ve artık gerçeklik sızıntılarını (`AH-001..003`) kapat.
    4. **Gün 61–90 (Hafta 9–12): Mavera görev tabanı, devreye alma zinciri ve ilk dürüst SysID deneyi.** Mavera için çok tohumlu tekrarlı SIL görev tabanı + 3 saatlik `main` soak testi (`PA-004`); SIL arşivini lab sözleşmesiyle uyumlu yap (`XA-003`); devreye alma kaydını Runtime'dan Gateway'e bağla (`ARGUS-009`); tek bir Mavera kimliklendirme deneyini ön kayıtlı eşikle çalıştır.

## 7. Sekiz Çapraz Denetimin Özeti

| Çapraz Denetim | Temel Soru | Hüküm | Öne Çıkan Yeni Bulgular |
|---|---|---|---|
| **HYDRA + NEPTUNE** | Kontrol kararları fiziksel olarak uygulanabilir mi? | **Kısmen** | `HN-001..006` (Mini ROV yaw ters, MK1 dururken dönememe, Quadrotor yatay Fx yok, yaw güven çarpanı) |
| **NEPTUNE + ATHENA** | Dijital ikiz ile simülasyon aynı fizik varsayımlarını kullanıyor mu? | **Hayır** | `NA-001` (P1, açısal hız derece/s → rad/s birim hatası); `NEPTUNE-006` = `ATHENA-009` |
| **ARGUS + ATHENA** | Öğrenme gözlemleri geçerli ve zaman tutarlı mı? | **Hayır** | `XA-001..007` (ikiz fizik sızıntısı, Derun XY=0, arşiv uyumsuzluğu, yelken rüzgâr sızıntısı) |
| **ARGUS + HYDRA** | Karar yalnız gözlenebilir duruma mı dayanıyor? | **Hayır (`main`); Kısmen (PR #37)** | `AH-001..003` (PR #37 hareketli engel/rüzgâr ve rezerv sim akıntısı sızıntıları) |
| **ATLAS + HYDRA** | Kontrol komutları zamanlama bütçesinde uygulanabiliyor mu? | **Kısmen** | `TH-001..003` (tik frekans tavanı, `--sil-route` HydRust dışlaması, 1500–2000 ms zaman aşımı) |
| **ORION + ATLAS** | Çoklu araç iletişim ve kaynak açısından ölçeklenebilir mi? | **Hayır (bugün)** | `OA-001..003` (port/Gateway tek yuva, profil örnek kimliği çakışması, en yavaş araç adım kilidi) |
| **ORION + ATHENA** | Filo öğrenmesi/tahmini ortak görevi artırıyor mu? | **Kanıt yok** | `XO-001..010` (ablasyon yok, `ORION-002` `cf6aa1f7`'de açık, tohum sızıntısı riski, güç hesabı) |
| **PROMETHEUS + TÜMÜ** | Literatürde daha basit/güvenilir alternatifler var mı? | **Evet (alt katmanlarda)** | `PA-001..006` (hazırlık/önem uzlaştırmaları, Mavera kapı sırası, fizik tekilleştirme önkoşulu) |

Ayrıntılı çapraz denetim metinleri herkese açık pakette `10_CROSS_REVIEWS.md`, özel pakette `cross/*.md` kaynakları ve ilgili bölümler içinde yer alır.
