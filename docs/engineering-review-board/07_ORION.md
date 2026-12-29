# ORION — Filo ve ürün entegrasyonu denetimi

> **Yayın notu (koordinatör):** Bu dosya denetçinin özgün raporudur; içerik değiştirilmedi. Yalnız herkese açık depo için güvenlik ayrıntıları ve yerel çalışma yolları çıkarıldı. İncelenen commit SHA'ları korunmuştur. ORION'un Blue Horizon ve PR entegrasyon riskleri raporları 14_INTEGRATION_RISKS.md içindedir.

Denetçi: ORION (Hydronom Engineering Review Board).
Kapsam: BRIEF Bölüm 12 (filo yönetimi, ortak simülasyon, Operation Blue Horizon, Hydronom Studio, Web Ops ve Gateway) ve sekiz ORION teslimi.
Yetki: salt okunur. Depoda kod, commit, dal, PR, issue veya ayar değişikliği yapılmadı.
Çapraz doğrulama: yapılmadı. Diğer botların raporlarına erişilmedi; HYDRA, NEPTUNE, ARGUS, ATHENA, ATLAS veya PROMETHEUS sonuçlarıyla çapraz denetim iddia edilmez.
Önceki analiz (`prior_analysis_44c66353.md`) yalnız başlangıç ipucu olarak okundu; aşağıdaki satır numaraları ve ölçümler bu denetimde yeniden doğrulandı.

## 1. Kimlik, incelenen SHA’lar ve dal kayması

| Rol | Dal / PR | İncelenen SHA | Not |
|---|---|---|---|
| Ana inceleme | `main` | `44c663533402305c7f611c56434aad2d34491bf5` | Yerel HEAD ve `origin/main` bu SHA’da doğrulandı |
| Blue Horizon (pin) | `development/operation-blue-horizon` | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | Snapshot pini. Bu raporun Blue Horizon bulguları bu SHA’ya aittir |
| Blue Horizon güncel uç | aynı dal | `d1f5899fb7fe09bdae695431194de557df9b1adf` | Pin’den sonra ilerledi. Ara uç `1aed6b47` artık uç değil. Uçta FleetSim testleri var; `Classify` ve çıkış kodu pin ile aynı kapıyı koruyor |
| PR #37 snapshot başı | `development/autonomy-core-p04` | `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` | SilSession varış düzeltmesi bu SHA’da doğrulandı |
| PR #37 güncel uç | aynı dal | `97fb922dcc78747843091080139427230ba0ac6e` | Snapshot’tan sonra bir HydRust boru commit’i. SilSession kuralı aynı |
| P07 | `development/system-integrity-p07` | `b34d100593a2a4426144cb5c77c9fac0241d3734` | Dal kaymadı. Gateway köprüsü kayıtlı, varsayılan kapalı |
| Studio PR #31 başı | `development/studio-integration` | `b495278a44e22a3ae33dd83c891444f5c1ceb243` | PR #31, taban `development/studio-viz` |
| Studio PR #31 tabanı | `development/studio-viz` | `96a8187b228a7e922a84a2e51419ab75e24be246` | `main`’in atası |

`main` üzerindeki `src/Hydronom.Studio` ve `src/Hydronom.Studio.Client` ağaçları PR #31 başı ile bayt düzeyinde aynıdır (`diff -rq` boş). PR #31 GitHub’da hâlâ açıktır; Studio yüzeyi `main`’e #34 ile girmiştir. PR #31’in Core tarafı `main`’den geridedir: son nokta varış yarıçapı düzeltmesi `main`’de vardır, PR #31 başında yoktur.

Açık PR listesi snapshot ile uyumludur: #25, #29, #30, #31, #35, #36, #37, #38, #39. Blue Horizon için açık PR yoktur.

## 2. Çalıştırılan ve çalıştırılamayan testler

Ortam: .NET SDK 8.0.428 Studio.Client’i derleyemedi (`StudioAppViewModel.Vehicles.cs` satır 121, CS1003). Aynı kaynak .NET SDK 9.0.321 ile `net8.0` hedefine derlendi. GitHub `foundation (ubuntu-latest)` bu `main` SHA’sında başarılıdır; yerel 8.0.428 sonucu ürün hatası olarak yazılmadı. HydRust, depodaki 1.83 araç zincirinde `f64::abs` (`no_std`) yüzünden derlenmedi; `rustup` stable 1.101.0 ile derlendi ve test edildi. Bu, ortam farkıdır.

### Çalıştırılanlar

| Koşu | SHA | Sonuç |
|---|---|---|
| `Hydronom.sln` Release `-warnaserror` (SDK 9) | `main` `44c66353` | Başarılı, 0 uyarı |
| Core.Tests | `main` | 113 geçti |
| Core.Tests filtre `Fleet` | `main` | 3 geçti |
| Architecture.Tests | `main` | 26 geçti |
| Studio.Tests | `main` | 150 geçti |
| Runtime.Tests | `main` | 50 geçti |
| Simulation.Tests | `main` | 48 geçti |
| Security.Tests | `main` | 5 geçti |
| Autonomy.AcceptanceTests | `main` | 77 geçti, 2 atlandı (`RuntimeShadow_PacedMeasurement`, `RuntimeOnly_UninterruptedSoakMeasurement`) |
| GroundStation.SmokeTest | `main` | Çıkış 0; canlı kısım tek araç |
| Gateway RuntimeOps smoke | `main` | Çıkış 0 |
| Web `npm test` | `main` | 2 geçti |
| `cargo test` hydrust (stable) | `main` | Geçti (özet: hydrust_core birim testleri ve 1 host testi) |
| `Hydronom.sln` Release | BH pin `439a5b51` | Başarılı |
| Core.Tests filtre `Fleet` | BH pin | 3 geçti |
| FleetSim `run --seed 1 --stop-at 90` | BH pin | `Stopped`, 90 s, 6 ayrı süreç, `DecisionTruthReadCount=0` |
| FleetSim `run --seed 1 --stop-at 600` | BH pin | `Stopped`, 600 s; aday, doğrulama ve ilk inceleme gözlendi |
| FleetSim `run --seed 1` (erken kesme yok) | BH pin | `MissionCompleted`, 3255,05 s, duvar 198,1 s |

Tam koşu pin SHA’da yapıldı: `MissionCompleted`, 3255,05 saniye, duvar süresi 198,1 saniye, üç araçta karar gerçeği okuması 0, saha tablosu 10/10 doğru, çarpışma 0. Ölçümler Bölüm 8 ve `14_BLUE_HORIZON_REVIEW.md` içindedir. Bunlar tek tohum, tek koşudur; E5 kampanyası değildir. Uç `d1f5899f` üzerinde tam görev yinelenmedi.

### Çalıştırılamayanlar

| Ne | Neden |
|---|---|
| Studio Avalonia masaüstü, wgpu canlı pencere | Bu ortamda etkileşimli masaüstü doğrulaması yapılmadı. Studio.Tests geçti; canlı UI UNVERIFIED |
| wgpu GPU testleri | `cargo test` visualization: 16 geçti, 5 başarısız, hepsi `AdapterUnavailable`. Yazılım adaptörü kurulmadı |
| Gateway `POST /api/v1/commands` canlı süreç | İmzalı operatör jetonu bu denetimde üretilmedi. Köprünün DI’da olmadığı koddan doğrulandı; canlı 202 yanıtı bu koşuda ölçülmedi |
| Blue Horizon 45 dakikalık kampanya, çok tohum, iletişim kesme matrisi | Tek tam koşu ve iki kesik koşu yapıldı. Tekrarlı kampanya yok |
| 8 saatlik Runtime soak | ORION kapsamı dışında ve CI varsayılanı değil; çalıştırılmadı |
| Windows Studio paketi | Linux ortamı |
| PR #31 dalında ayrı Studio.Tests | `main` Studio ağacı PR #31 başı ile aynı; `main` Studio.Tests 150 geçti. PR dalı ayrıca koşulmadı |
| Blue Horizon ucu `d1f5899f` canlı görev | Uçta tam görev yeniden koşulmadı. Kod ve CI günlüğü okundu |

## 3. Uçtan uca ürün entegrasyon haritası

### 3.1 `main` @ `44c66353`

```
Studio (Avalonia)
  ├─ süreç: Runtime --sil-route          tek araç, EstimatedOnly SIL
  ├─ süreç: Runtime --sil-session        + hydrust-host, toplu koşu
  └─ HTTP GET Gateway durum + /snapshot  yalnız gözlem; komut UI yok

Web Ops ── WS /ws + GET /snapshot ──► Gateway :5186
Gateway ── TCP NDJSON ──────────────► Runtime telemetri :5055
Gateway POST /api/v1/commands ──────► 202 Accepted; IRuntimeCommandBridge kayıtlı değil
                                      Runtime’a iletim yok

Runtime (tek araç)
  ├─ Core karar / görev / limiter
  ├─ Mock motor + isteğe bağlı hydrust-host
  └─ CommandServer :5060 (ağ sunucuları açıkken)

GroundStation: sınıf kütüphanesi, süreç host’u yok
FleetCoordinationEngine: yalnız Core.Tests
VehicleFleetAgent: Runtime içinde, Program tarafından örneklenmiyor
Hydronom.FleetSim: main’de yok
```

Kanıt:

- Runtime filo ajanını başlatmıyor: `src/Hydronom.Runtime` içinde `new VehicleFleetAgent` yok; `Program.Shutdown.cs` `main`’de `--fleet-node` içermiyor.
- `VehicleFleetAgent` yorumu mesaj ürettiğini, göndermediğini yazıyor (`src/Hydronom.Runtime/Fleet/VehicleFleetAgent.cs` 16–18).
- GroundStation `OutputType` Exe değil (`src/Hydronom.GroundStation/Hydronom.GroundStation.csproj` 8–12).
- `FleetCoordinationEngine` üretim çağrısı yok; yalnız `tests/Hydronom.Core.Tests/Fleet/FleetCoordinationR6Tests.cs`.
- Gateway `ConfigureServices` köprü kaydetmiyor (`src/HydronomOps.Gateway/Program.cs` 85–122).
- `GatewayStateStore` tek `_current` ve sabit `hydronom-main` (`GatewayStateStore.cs` 18–22).
- Studio sahnesi tek araç (`SimulationRun.cs` 209); Gateway izleme `Vehicles[0]` (`OperationsView.axaml.cs` 81, `StudioAppViewModel.cs` 571).
- Web filo sayfası yer tutucu (`FleetPage.tsx` 1–18); filo deposu tek sabit araç (`fleet.store.ts` 19–30).
- `SimulationEngine` tek gövde (`SimulationEngine.cs` 26–38).

### 3.2 Blue Horizon pini @ `439a5b51`

```
Hydronom.FleetSim
  ├─ SharedMarineWorld          tek fizik dünyası, tek saat, tek tohum
  ├─ FleetChannel               RF / akustik, gecikme, kayıp, kuyruk
  ├─ CooperativeOperation       yalnız mesaj; GroundStation süreç içi
  └─ 3 × Runtime --fleet-node   her biri kendi hydrust-host
        FleetVehicleAgent → RuntimeAutonomyHost.StepOnceAsync
```

Bu yol `main` ürün host’larına (Studio, Gateway, Web Ops) bağlı değildir. Kullanıcı Blue Horizon’u Studio’dan başlatamaz. `serve` kipi JSON satırları üretir; Studio, visualization ve Web Ops içinde FleetSim tüketicisi yoktur.

## 4. Çoklu araç koordinasyon değerlendirmesi

### 4.1 `main`

| Yetenek | Sınıf | Üretim host’u | Kanıt |
|---|---|---|---|
| Çoklu araç kaydı | INFRASTRUCTURE_ONLY | Hayır | `FleetRegistry`, `FleetCoordinationEngine.RegisterOrUpdateVehicle`; Runtime döngüsü çağırmıyor |
| Araç kimliği | PARTIALLY_IMPLEMENTED | Tek araç | Runtime tek `VehicleId`; Gateway `hydronom-main` |
| Ortak görev | TEST_ONLY | Hayır | R6 testi beş alan ataması yapıyor; süreç yok |
| Görev tahsisi | INFRASTRUCTURE_ONLY | Hayır | `AssignTaskByCapability` ve `MissionAllocator` kütüphane |
| Görev bağımlılığı | MISSING | — | Filo düzeyinde `DependsOn` yok |
| Görev devralma | TEST_ONLY | Hayır | `ResolvePartitionConflict` testte |
| Araçlar arası iletişim | INFRASTRUCTURE_ONLY | Hayır | `IngestSharedWorldTrack` bellek içi; V2V taşıma yok |
| Ortak dünya modeli | INFRASTRUCTURE_ONLY | Hayır | `GroundWorldModel` ince depo; çok Runtime beslemesi yok |
| Bağlantı kaybı / yeniden bağlantı | INFRASTRUCTURE_ONLY | Gateway tek akış | `ExpireDeadSessions` testte |
| Görev önceliği | PARTIALLY_IMPLEMENTED | Hayır | `MissionRequest.Priority` var; `MissionAllocator.cs` içinde `Priority` geçmiyor |
| Enerji koordinasyonu | INFRASTRUCTURE_ONLY | Hayır | Tahsis skorunda batarya; filo enerji planı yok |
| Araçlar arası çarpışma önleme | TEST_ONLY | Hayır | `SimulateMutuallyAwareAvoidance` çevrimdışı kinematik (`FleetCoordinationEngine.cs` 190–197); fizik dünyası değil |

İki ayrı filo yığını vardır ve birbirine bağlı değildir: Core `FleetCoordinationEngine` ve GroundStation `MissionAllocator` / `FleetCoordinator`. İkisi de Runtime veya Gateway host’unda çalışmaz.

`main` hazırlık: filo koordinasyonu **R3** (bileşen testi). Ortak simülasyon **R1**.

### 4.2 Blue Horizon pini

Koordinasyon bu dalda süreç yoluna bağlanmıştır. Ayrıntı `14_BLUE_HORIZON_REVIEW.md`.

| Yetenek | Sınıf | Kanıt özeti |
|---|---|---|
| Kayıt, kimlik, ortak görev, tahsis, bağımlılık, devralma | FULL_PRODUCTION_INTEGRATION (dal içi FleetSim) | `CooperativeOperation` Tick/Assign/WatchSessions; 600 s koşuda `lost` / `handover` / `reconnected` |
| Araçlar arası iletişim | FULL_PRODUCTION_INTEGRATION | `FleetChannel`; tam koşuda kayıp payı 0,0337 |
| Ortak dünya | PARTIALLY_IMPLEMENTED | Gözlem `ObservationStore`; `GroundWorldModel` Blue Horizon yolunda kullanılmıyor |
| Enerji | PARTIALLY_IMPLEMENTED | Araç `Judge` / `Guard`; ortak filo enerji planlayıcısı yok |
| Çarpışma önleme | PARTIALLY_IMPLEMENTED | `FleetSeparation` + `Evade` kestirim izleriyle; dünya `CheckContacts` yalnız skor |
| 10+ araç ölçeği | UNVERIFIED | Senaryo üç araç; kilit adımlı üç Runtime ölçüldü, on araç ölçülmedi |

Dal hazırlığı: filo koordinasyonu **R4**. Tek tam SIL koşusu vardır; tekrarlı kampanya olmadığı için R5 verilmedi.

## 5. Blue Horizon bağımsız kabul matrisi (özet)

Tam matris `ORION_acceptance.csv` ve `14_BLUE_HORIZON_REVIEW.md`.

`main`: Operation Blue Horizon **yok**. Kabul kalemleri `MISSING`.

Pin `439a5b51`, tohum 1, tam koşu (bu denetimde ölçüldü):

| Kalem | Sonuç |
|---|---|
| Üç araç, üç Runtime, üç HydRust | Geçti: 6 ayrı PID; HydRust komutları Mavera 64944, Derun 64905, Demirağ 26856 |
| Gerçek hareket | Geçti: mesafe 3078,6 / 1902 / 6118,7 m |
| Karar gerçeği okuması | Geçti: üç araçta `DecisionTruthReadCount=0` |
| Gözlem diğer aracın davranışını değiştiriyor | Geçti: M1 adayı 125,05 s; Mavera doğrulaması 353 s; Derun incelemesi 518,4 s |
| Aday koordinatı araca önceden verilmiyor | Geçti: düğüm yapılandırmasında `Sites` yok; bölgeler ve sahneleme noktaları veriliyor |
| Süre 30–60 dk | Geçti: 3255 s = 54,25 dk |
| Bağımsız saha doğruluğu | Bu koşuda 10/10 `Correct`; `ResultClass` bu alanı kullanmıyor |
| Çarpışma | Geçti: 0 |
| Studio/Web sahnesi | Kaldı: görüntüleyici yok |
| Tekrarlı kampanya | Çalıştırılmadı |

`MissionCompleted` bu koşuda bağımsız tabloyla uyumludur. Uyum, kapının bağımsız olduğu anlamına gelmez (ORION-002).

## 6. Studio eksik özellikler listesi

`main` Studio yüzeyi PR #31 ile aynıdır. PR #31 tabanı `96a8187b` üzerinde entegre HydRust SIL, oturum yöneticisi, replay işaretleri, karşılaştırma, mühendislik denetçisi, dünya seçim araçları ve gölge/culling yoktur.

| Özellik | `main` / PR #31 | Sınıf | Eksik olan |
|---|---|---|---|
| Avalonia arayüz | Var | FULL_PRODUCTION_INTEGRATION | Canlı masaüstü bu denetimde açılmadı |
| Rust + wgpu | Var | FULL_PRODUCTION_INTEGRATION | GPU testleri bu makinede adaptör yok diye düştü |
| Gerçek Runtime | `--sil-route` ve `--sil-session` | FULL_PRODUCTION_INTEGRATION | Entegre kip toplu; duraklatma/adım yok (`IntegratedSilSession.cs` 79–81) |
| Çoklu araç görüntüleme | Şema N araç; SIL ve Gateway tek araç | PARTIALLY_IMPLEMENTED | `SimulationRun.cs` 209, `Vehicles[0]` |
| Replay | Var | FULL_PRODUCTION_INTEGRATION | Canlı replay hâlâ bellekte (`DEVELOPMENT_STATUS.md` 14) |
| Video dışa aktarma | Var | FULL_PRODUCTION_INTEGRATION | FFmpeg kullanıcıda |
| Grafikler | Var | FULL_PRODUCTION_INTEGRATION | Eksik değer `—` (`StudioAppRows.cs` 111–112) |
| Araç tasarım | Kısmi | PARTIALLY_IMPLEMENTED | Üçüncü taraf GLB ve eylemsizlik çarpımları yok |
| Dünya editörü | Var | FULL_PRODUCTION_INTEGRATION | — |
| Görev editörü | Rota düzenleme | PARTIALLY_IMPLEMENTED | Ayrı görev IDE’si yok |
| Dijital ikiz ekranı | Var | PARTIALLY_IMPLEMENTED | Tahmin katmanı `PENDING_RUNTIME_DATA` (`TwinWorkspaceViewModel.cs` 153) |
| Çoklu kamera | 1–9 ve ikinci görünüm | FULL_PRODUCTION_INTEGRATION | `SimulationView.axaml.cs` 43–46 |
| Performans | `RENDERING.md` ölçümü bir bağdaştırıcı | PARTIALLY_IMPLEMENTED | Koşu sırasında 72/144 yenileme (belge; bu denetimde yeniden ölçülmedi) |
| Filo / Blue Horizon | Yok | MISSING | Studio’da FleetSim yok |
| Gateway komutu | Bilinçli olarak yok | MISSING (kapsam dışı beyan) | `OperationsView.axaml.cs` 10 |

Aile görevleri: `main` README hâlâ ARAZİ’nin ikinci noktada daire çizdiğini ve Demirağ’ın 884 m tırmandığını yazıyor (`src/Hydronom.Studio/README.md` 53–54). `main` Core son noktada hızla şişen yarıçapı kapatmış (`AdvancedTaskManager.Helpers.cs` 130–133). README ölçümü bu SHA’da yeniden koşulmadı: tablo UNVERIFIED / belge eski olabilir.

PR #31 başında aynı README cümlesi duruyor ve Core son noktayı hâlâ hızla şişiriyor (`studio-int` `AdvancedTaskManager.Helpers.cs` 117–136, `isFinalPoint` yok). `DEVELOPMENT_STATUS.md` 41 VTOL sonucunu geçersiz sayıyor. Bu, PR #31 için açık; `main` Core’da düzeltilmiş. Studio README `main`’de düzeltilmemiş.

## 6.1 PR birleştirme özeti

Ayrıntı `15_PR_INTEGRATION_RISKS.md`. Kısa sonuç:

- #31 başı `main`’in atasıdır. Studio `main`’de zaten vardır. PR dalındaki Core son nokta kuralı eskidir; `main` düzeltmesi durur (ORION-013).
- #36 ile #37 `Program.SilReserve.cs` üzerinde çakışır. #38 aynı çakışmayı taşır (ORION-024).
- #29 ile #35 Resilience dosyalarında çakışır (ORION-027).
- P07 ile #37 ve Blue Horizon `CommandServer.cs` üzerinde çakışır (ORION-028).
- Blue Horizon ucu `d1f5899f` Foundation’da kırmızıdır: FleetSim test projesi smoke envanterinde yoktur (ORION-025).
- P07 Foundation kırmızıdır; varsayılan komut kabulü kapanmıştır (ORION-026).
- #25, #30 ve autonomy-integration `main`’in atasıdır. Açık PR, içeriğin `main` dışında olduğu anlamına gelmez.

## 7. Sahte başarı ve kopuk entegrasyon denetimi

1. **Gateway komut kabulü (P1, `main`; P07’de Fixed In Branch).** `main`’de köprü yokken uç `Accepted=true`, HTTP 202 döner (`GatewayCommandEndpointExtensions.cs` 134–154). `ActuationAuthorityGranted=false` hareket yetkisi vermez; `Accepted=true` yine yanlış başarıdır. Web Ops ve Studio bu ucu çağırmaz. P07 `b34d1005` köprüyü kaydeder; `RuntimeCommandBridge:Enabled` varsayılanı false’tur ve varsayılan yanıt `Accepted=false` olur. Foundation CI bu dalda kırmızıdır. ATLAS-002 ile örtüşür.

2. **Blue Horizon `MissionCompleted` (P0, pin ve uç).** Pin’de `Outcome` araç hükümlerinden üretilir (`CooperativeOperation.cs` 553–555). `Classify` saha doğruluğuna bakmaz (`FleetRun.cs` 409–415). Uç `d1f5899f` aynı kapıyı korur: `Classify` 430–437, `Outcome` 554–556. Tohum 1 koşusunda 10/10 doğru çıktı; kapı yine bağımsız değildir.

3. **FleetSim çıkış kodu (P2).** Pin `Program.cs` 73, uç `Program.cs` 81: yalnız `RuntimeFailure` çıkış 1 verir.

4. **Tarama başarısı bacak bitişidir (P2).** Pin `FleetVehicleAgent.cs` 576; uç satır 585 `ALL_LEGS_DONE`.

5. **Eksik kalp atışı alanı 0 olur (P2).** Pin `CooperativeOperation.cs` 178; uç satır 179.

6. **Web Ops tazelik 0 ms (P2).** `dispatchGatewayMessage.ts` 1044; `DiagnosticsSummaryCard.tsx` 57.

7. **WebSocket kapanınca durum `idle`, yoklama sürer (P2).** `useGatewayConnection.ts` 115–119.

8. **`--sil-session` varışı bitki konumudur (P1, `main`; PR #37’de Fixed In Branch).** `main` `Program.SilSession.cs` 556–565 `step.State` kullanır. PR #37 pin `7e52a5b8` satır 576–586 varışı `CompletedTaskCount` ile ölçer; gerçek yalnız `refereeArrivalErrorM` içindir. ARGUS-002 ile örtüşür.

9. **R6 testleri yeşil, ürün yolu boş (P2, `main`).** Yardımcılar üretim filo yolunda çağrılmaz.

10. **Belge sapması (P2).** `main` Studio README aile tablosu, Core varış düzeltmesinden sonra yeniden ölçülmeden duruyor.

İyi ayrım: Studio eksik sayıyı sıfır göstermez. FleetSim ayrıntısında `DecisionTruthReads` raporlanır. Tam koşuda bu sayaç üç araçta 0 ölçüldü.

## 8. Ortak görev performans değerlendirmesi

Ölçüm yalnız BH pininde, bu makinede, tohum 1.

| Koşu | Simülasyon | Duvar | Gerçek zaman çarpanı | Adım ort. / p95 / p99 / max |
|---|---|---|---|---|
| `--stop-at 90` | 90 s | 14,3 s | 6,31 | 5,654 / 15,762 / 30,245 / 183,927 ms |
| `--stop-at 600` | 600 s | 34,1 s | 17,57 | 2,64 / 5,3 / 13,704 / 185,058 ms |
| tam görev | 3255,05 s | 198,1 s | 16,43 | 3,005 / 6,155 / 20,657 / 181,616 ms |

Tam koşu iletişimi: RF ortalama 115,3 ms, p95 207 ms, max 420,5 ms (22074 örnek); akustik ortalama 1051 ms, p95 1549 ms, max 2863,7 ms (1647 örnek). Kayıp 828, teslim 23721.

Kaynak: tam koşu `CpuPercent` 52,3, `RuntimeMb` 484,4. Üç Runtime + üç HydRust + yönetici aynı makinede. 50 ms adım bütçesine göre ortalama ve p95 sığar; max ~182 ms tek adımda bütçeyi aşar. Bu aşımın görev sonucuna etkisi bu koşuda ayrıştırılmadı.

`main` üzerinde ortak görev performansı ölçülemez: ortak dünya süreci yoktur.

10 araç ölçeği ölçülmedi. Üç süreç kilit adımı ve ~0,5 GB Runtime çalışma kümesi, on aracın aynı mimaride sığacağını göstermez.

## 9. Kullanıcının uygulayabileceği test senaryoları

Aşağıdakiler depo kökünden, derleme sonrası uygulanır. Blue Horizon komutları pin SHA içindir; `main`’de `Hydronom.FleetSim` yoktur.

1. **Tek araç Studio SIL.** `dotnet run --project src/Hydronom.Studio -c Release`. Mavera örnek görevini F5 ile başlat. Beklenen: Runtime ayrı süreç, grafik Runtime örneğinden, görev sonucu Studio’nun kendi fiziğinden değil.
2. **Entegre HydRust SIL.** `hydrust-host` derli olsun. Studio’da HydRust kipini seç. Beklenen: iki süreç; eksik alan `—` veya `PENDING_RUNTIME_DATA`; duraklatma yok.
3. **Gateway gözlemi.** Gateway’i `http://127.0.0.1:5186` ile aç, Studio Operations → Monitor. Beklenen: durum ve `/snapshot`; komut düğmesi yok.
4. **Gateway komut kabulü (savunmacı).** Kimlikli `POST /api/v1/commands`. Beklenen bugünkü kod: köprü yoksa 202 ve `Accepted=true`, araç hareket etmez. `ActuationAuthorityGranted` false kalmalı. Bu denetim canlı POST ölçmedi.
5. **Web Ops tazelik.** Gateway kapalıyken veya tazelik alanı yokken teşhis kartı. Beklenen doğru davranış: yaş yoksa “bilinmiyor”. Bugünkü kod 0 ms gösterebilir.
6. **Web filo.** `/fleet` aç. Beklenen ürün: araç listesi. Bugün yer tutucu metin.
7. **Blue Horizon kısa koşu.** Pin ağacında Runtime, FleetSim ve `hydrust-host` derle. `Hydronom.FleetSim run --seed 1 --stop-at 90`. Beklenen: `summary.json` içinde 3 araç, 6 PID, `DecisionTruthReadCount=0`, `TerminalStatus=Stopped`.
8. **Blue Horizon tam koşu.** Aynı komut `--stop-at` olmadan. Kabul: süre 1800–3600 s; `Sites[].Correct` ayrıca okunmalı; `MissionCompleted` tek başına yeterli sayılmamalı.
9. **Koordinat sızıntısı.** Koşu klasöründeki `node-*.json` içinde `Sites`, `pipe-joint`, saha kimliği aranır. Beklenen: yok. Harita `Chart` yalnız `Charted=true` katıları içerir.
10. **R6 testinin sınırı.** `dotnet test tests/Hydronom.Core.Tests --filter Fleet`. Yeşil sonuç üç süreçli görevi kanıtlamaz.

## 10. Korunması gereken iyi kararlar

- Studio fiziği UI’ya gömmez; Runtime ayrı süreçtir.
- FleetSim istasyonu ve araçları dünya gerçeği yerine mesaj ve göreli sensör dönüşüyle besler; düğüm yapılandırmasına saha listesi yazılmaz.
- Filo düğümü `EstimatedOnly` ve `AllowExternalPoseOverride=false` kullanır (`Program.FleetNode.cs` 68–70).
- Gözlem kimliği, kaynak ve yakalama zamanı aktarımda değişmez (`SharedObservation.cs` 5–8); aynı bakış iki kez sayılmaz.
- Kanal kaybı alıcıya bildirilmez; gecikme, menzil ve ıslaklık ayrıdır.
- Çarpışma skoru gerçek gövdelerden, güdüm kestirim izlerinden ayrılır.
- Studio eksik değeri sıfır değil `—` gösterir.
- Gateway ACK aktüasyon yetkisi vermez; anahtar kaynakta yoktur.
- HydRust host sanal çıkışta kalır; filo düğümü fiziksel çıkış sayacını raporlar.

## 11. Bölüm 20 — ORION’un cevaplayabildiği sorular

1. **Bugün ne yapabiliyor?** `main`: tek araç SIL, Studio görselleştirme/replay/video, Gateway telemetri gözlemi, Web Ops tek araç izleme. Üç araçlı ortak görev `main` ürününde yok. Blue Horizon pininde üç süreçli ortak SIL bir tohumda tamamlandı.
2. **Yalnız kod seviyesinde?** `main` filo motoru, GroundStation tahsisi, Gateway komut köprüsü, Web filo deposu.
3. **Runtime’a bağlı olanlar?** `main` tek araç otonomi ve Studio SIL. Filo ajanı `main` Runtime host’una bağlı değil. Pin’de `--fleet-node` bağlı.
4. **Hangi araç hangi görev?** Studio README `main` tablosu bu denetimde yeniden ölçülmedi. Blue Horizon pininde Mavera, Derun ve Demirağ tohum 1 ortak görevinde kendi rollerini yürüttü.
5. **Simülasyon fiziği?** ORION fizik doğruluğu iddia etmez. Ortak dünyada gövde teması ve hareket ölçüldü; katsayı geçerliliği NEPTUNE kapsamıdır.
6. **Dijital ikiz tahmini?** Tam koşuda ikiz kip `Shadow`. Tahmin hatası kampanyası yapılmadı. UNVERIFIED.
7. **Öğrenme faydası?** FleetSim `--learning` seçeneği var; bu denetim Fixed kipinde koştu. Fayda ölçülmedi.
8–10. **Otomatik tanıma, kalibrasyon, dinamik öğrenme?** ORION kapsamı dışında; bu raporda doğrulanmadı.
11. **Üç araç ortak görev?** `main`: hayır. Pin: tohum 1’de evet, tek koşu. Tekrar ve diğer tohumlar UNVERIFIED.
12. **Uzun süreli aktif görev?** Tek Blue Horizon koşusu 3255 s aktif görev yürüttü. 8 saatlik filo koşusu yapılmadı.
13. **10+ araç?** UNVERIFIED. Ölçülen ölçek 3.
14. **Raspberry Pi / Jetson?** Bu denetimde ölçülmedi. Tam koşu bu x86 makinede 16,4× gerçek zamanlıydı; gömülü hedefe taşınamaz.
15–16. **HydRust MCU / Hydrocard?** ATLAS kapsamı. ORION yalnız filo düğümünün ayrı `hydrust-host` süreci kullandığını doğruladı.
17. **Fiziksel test öncesi ORION eksikleri:** Gateway komutunun Runtime’a gitmesi veya kabul dilinin değişmesi; Blue Horizon başarı kapısının bağımsız saha tablosuna bağlanması; `main` ürününe filo sürecinin girmesi; Studio/Web’de çoklu araç; Web tazelik sıfırının kalkması; tekrarlı Blue Horizon kampanyası.
18. **Donanımsız bitebilecekler:** yukarıdaki yazılım kapıları, görüntüleyici, testler, belge.
19. **Yalnız gerçek ölçüm:** radyo/akustik menzil varsayımları, batarya kapasitesi (senaryo “assumption” diyor), gömülü performans.
20. **Yol haritasında unutulan ORION alanı:** `main` ile Blue Horizon dalının ürün birleşimi; başarı ölçütünün bağımsız hakeme bağlanması; operatör yüzeyinde filo.
21. **Gereksiz karmaşıklık:** `main`’de iki filo yığını; R6 çevrimdışı kaçınma simülatörü üretim yolunda yok.
22. **Açık kaynak:** çoklu araç görüntüleme ve saha günlüğü için mevcut Studio/wgpu yeter; ayrı bir filo yer istasyonu ürünü yok. ROS 2 karşılaştırması PROMETHEUS kapsamıdır, burada yapılmadı.
23–24. **Farklılaşma / özgün katkı:** gözlemle doğan üç araçlı sivil zincir, pin üzerinde tek koşuda çalıştı. Özgünlük iddiası için tekrarlı bağımsız kampanya gerekir; bu faz onu sağlamaz.
25. **90 gün ORION sırası:** (1) Gateway kabul dilini iletimle eşle, (2) `MissionCompleted` kapısına `Sites.Correct` ve süre penceresini bağla, (3) Blue Horizon’u `main` kabulüne almadan önce pin testlerini ve çok tohumu çalıştır, (4) Studio veya ayrı görüntüleyici, (5) Web filo ve tazelik, (6) ancak sonra 10 araç deneyi.

## 12. Hazırlık (Bölüm 21, ORION alt sistemleri)

| Alt sistem | Seviye | SHA | Gerekçe |
|---|---|---|---|
| Studio | R4 | `main` `44c66353` | Entegre SIL, replay, editör; Studio.Tests 150. Tekrarlı aile kampanyası bu denetimde yok |
| Web Ops | R2 | `main` | Gözlem prototipi; filo yer tutucu; komut yok |
| Gateway | R4 gözlem / komut iletimi yok | `main` | Telemetri ve RBAC var; komut Runtime’a gitmiyor |
| Filo koordinasyonu | R3 `main` / R4 pin | ayrı | `main` birim testi; pin süreç içi ortak görev |
| Replay | R4 | `main` | Studio replay testleri; Data kütüphanesi Runtime’a yazmıyor |
| Gerçek zamanlı performans | R4 pin ortak görev | `439a5b51` | Tek tam koşu p95 6,2 ms; uzun soak yok |

Yüzde verilmedi.

## 13. Bölüm 12 teslim durumu

| Teslim | Bu faz |
|---|---|
| 1. Entegrasyon haritası | Bölüm 3 |
| 2. Çoklu araç koordinasyonu | Bölüm 4 |
| 3. Blue Horizon kabul matrisi | Bölüm 5, CSV, rapor 14 |
| 4. Studio eksikleri | Bölüm 6 |
| 5. Kullanıcı senaryoları | Bölüm 9 |
| 6. Sahte başarı denetimi | Bölüm 7 |
| 7. Ortak görev performansı | Bölüm 8 |
| 8. PR birleştirme risk listesi | Bölüm 6.1 ve `15_PR_INTEGRATION_RISKS.md` |

## 14. Devam özeti

- `main` `44c66353`: filo ürün yolu yok. Gateway `Accepted=true` duruyor. P07 `b34d1005` varsayılanında bu kabul kapanmış; dal CI kırmızı ve `main`’e alınmamış.
- Blue Horizon pini `439a5b51` ve uç `d1f5899f`: `MissionCompleted` bağımsız saha kapısına bağlı değil; çıkış kodu yalnız RuntimeFailure için 1.
- Pin’de FleetSim testi yok. Uç testi eklemiş; Foundation envanter kapısı kırmızı.
- PR #37 `7e52a5b8` ve uç `97fb922d`: SilSession varışı görev tamamlanma sayısına bağlı. `main` hâlâ bitki konumunu kullanır.
- PR #31 Core kuralı yalnız PR dalı içindir.
- Çapraz doğrulama yapılmadı. Tohum 1 dışında Blue Horizon sonucu ve uçta tam görev UNVERIFIED.

Bulgu kayıtları: `findings/ORION.csv`, `findings/ORION_readiness.csv`, `findings/ORION_acceptance.csv`. Ayrıntılı PR listesi: `15_PR_INTEGRATION_RISKS.md`. Blue Horizon: `14_BLUE_HORIZON_REVIEW.md`.
