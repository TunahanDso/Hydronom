# 05 — ATLAS Gömülü Sistem ve Güvenilirlik Denetimi

> **Yayın notu (koordinatör):** Bu dosya denetçinin özgün raporudur; içerik değiştirilmedi. Yalnız herkese açık depo için güvenlik ayrıntıları ve yerel çalışma yolları çıkarıldı. İncelenen commit SHA'ları korunmuştur.
>
> **Herkese açık depo için çıkarılanlar:** ATLAS-004, ATLAS-007, ATLAS-008, ATLAS-009, ATLAS-016, ATLAS-020 güvenlik bulguları ve bunları anlatan paragraflar bu dosyadan çıkarılmıştır. Kimlik ve önem korunur; ayrıntı koordinatörden özel olarak alınabilir.

**Denetçi:** ATLAS  
**Depo:** TunahanDso/Hydronom  
**Kapsam:** BRIEF BÖLÜM 11 A–E; ortak kurallar §§3, 6, 14, 15, 20, 21, 22  
**Kip:** Salt okunur. Commit, push, PR, issue ve yorum yok. Savunmacı inceleme.  
**Çapraz denetim:** Yapılmadı.  
**Tarih:** 29 Aralık 2026

Dal düzeltmeleri `main` üzerinde uygulanmış gibi yazılmaz. `Fixed In Branch` satırlarında Branch/Commit yine `main` pin’idir; düzelten dal Evidence ve Dependencies içinde adlandırılır.

---

## 0. İncelenen SHA’lar

| Ref | SHA | Not |
|---|---|---|
| `main` | `44c663533402305c7f611c56434aad2d34491bf5` | Birincil inceleme |
| `development/system-integrity-p07` | `b34d100593a2a4426144cb5c77c9fac0241d3734` | Ayrı değerlendirildi |
| PR #29 `development/resilience-verification` | `e3185e854666b4ac58313c655629cdb38a835d6f` | Taban `development/system-resilience` @ `a78919f0c86c060f002935e19383f25b34c594fb` |
| PR #35 `development/resilience-recovery-semantics` | `ba187efc9f6ec05c9e7a2fe53c7cd3a93f640768` | Taban `main` @ `44c663533402305c7f611c56434aad2d34491bf5` |

Uzak pin’ler bu denetimde değişmedi.

---

## 1. Çalıştırılan ve çalıştırılamayan testler

### Çalıştırılanlar (`main` pin)

| Komut | Sonuç |
|---|---|
| `cargo +stable test --manifest-path hydrust/Cargo.toml --locked --workspace` (`rustc 1.101.0`) | 36 geçti, 0 kaldı. `hydrust-host` birim testi yok. |
| `cargo +stable build -p hydrust-host --release --locked` | Başarılı. `size`: text 426845, data 15224, bss 2456 bayt. |
| `cargo +stable check -p hydrust-core --target armv7r-none-eabi --locked` | Başarılı. Bu hedef Cortex-R’dir; STM32 Cortex-M değildir. |
| `cargo +stable build -p hydrust-core --release --locked --target thumbv7em-none-eabihf` | Başarılı. rlib içindeki nesnelerin `.text` toplamı 45170 bayt. Bağlı firmware imajı değildir. |
| `cargo +stable check -p hydrust-core --target thumbv7em-none-eabihf --locked` | Başarılı. |
| `dotnet test tests/Hydronom.Runtime.Tests -c Release --filter FullyQualifiedName~HydRust` | 3/3 geçti |
| `dotnet test tests/Hydronom.Core.Tests -c Release --filter FullyQualifiedName~HydroLink` | 22/22 geçti |
| `dotnet run --project tests/Hydronom.HydRust.ContractSmokeTest -c Release` | HR/1 sözleşme smoke geçti |
| `cargo +1.83.0 check -p hydrust-core --locked` | Derlenmedi: `no_std` kapsamında `f64::abs` yok (ATLAS-014) |
| hydrust-host 1000 adım + 1,2 s boşta stdout gözlemi | Bölüm 2 |
| RuntimeAutonomyHost + hydrust-host, 200 tick, Disarm/EStop | Bölüm 2 |

### Koşulmayanlar

- 8 saatlik soak koşulmadı.
- 3 saatlik SIL soak yeniden koşulmadı; CI artifact okundu.
- `ProfileA_RuntimeOnly_MaveraWithHydRustHost` bu SDK’da `Hydronom.Studio.Client` derlemesi CS1003 verdiği için koşulmadı. `main` Foundation CI yeşildir; bu yerel derleme hatası ürün kusuru sayılmadı.
- Tam çözüm xUnit, Resilience Lab süiti, Studio UI, canlı Gateway sözleşmesi ve fiziksel HIL koşulmadı.
- Donanıma bağlanılmadı.

PR #35 Offline lab CI (run `52413823338`) yeniden koşulmadı; günlükte `Negative04b_LiveIsolatedRuntimeWorker_ExecutesDistinctRuntimeAssembliesAcrossHistoricalAndCurrentMain` geçti ve süit 95/95.

---

## 2. Ölçülen değerler

Ölçüm ortamı: Linux x86_64, `hydrust-host` Release, .NET 8.0.428. Hedef kart ölçümü değildir.

### 2.1 hydrust-host

1000 BodyWrench, istenen kira alanı 500 ms:

- El sıkışma kabul, durum Active, 2 kanal.
- ACK içindeki adım süresi: p50 **1,835 µs**, p95 **1,880 µs**, p99 **2,030 µs**, max **8,759 µs**.
- 1000 adım duvar süresi **38,2 ms** (stdio gidiş-dönüş dahil).
- 1500 ms boşta, stdin açık: süreç çalışıyor, `FaultLatched=false`, RSS 2 220 032 bayt (önce = sonra).

Kira kanıtı kaynak kod üzerinedir:

- `hydrust-host/src/main.rs` 326–329: `lease_fresh` oturum eşleşmesi, `NeutralStop` olmaması ve `veto.accept_target` sonucudur. `mt.lease_ms` okunmaz.
- Aynı dosya 248–262: döngü `stdin.read` üzerinde bloklanır; bağımsız tick yoktur. Nötrleme EOF’ta `guard.shutdown` iledir (250–253).
- Boşta gözlem: `--local-arm` ile başlatılan host 1,2 s boyunca stdout’a **0 bayt** yazdı ve çalışır kaldı. Host, kira dolduktan sonra uygulanan itkiyi kendiliğinden yayınlamaz. `LatestFrameSink` iç durumu süreç dışından okunamaz. Bu yüzden boşta çıkış durumu (son karenin nötrlenip nötrlenmediği) **gözlemlenemedi**.

### 2.2 Runtime + hydrust-host, Mavera, 200 tick, TickMs=50, EstimatedOnly

- İkinci koşu tick süresi: p50 **0,871 ms**, p95 **1,736 ms**, p99 **9,286 ms**, max **11,448 ms**. İlk koşu p50 1,343 / p99 9,018 / max 13,232 ms. İki kısa koşu birbirinin yerine geçmez.
- Tahsis: 30 072 672 bayt / 200 tick ≈ **150 363 bayt/tick**.
- RSS: 75 354 112 → 103 763 968 bayt. 200 tick sızıntı hükmü için yetersizdir.
- HydRust komut sayısı bu pencerede 110.
- AUTO’da kuvvet ≈ **3,975 N**; `DisarmDirect` sonrası tick `DISARMED`, kuvvet **0**, tork **0**. hydrust-host süreci ayakta kaldı.
- EStop sonrası kuvvet **0**, tork **0**.

### 2.3 Üç saatlik CI artifact

Run `52263954071`, SHA `fac73fec070c98ff0f34cb47efb3d7fbca40d584` (`main` pin’i değil):

- `ticks=216001`, `wallSeconds=10800,114`, p50 0,766 ms, p99 2,541 ms, max 187,059 ms, `overruns=1`, `QueueDropCount=0`, `WorkerFaultCount=0`, `growth=3961968`, `allocatedBytes=245336431752`.

`allocatedBytes` yorumu: `RuntimeShadow_PacedMeasurement` bu değeri `GC.GetTotalAllocatedBytes() - allocatedBefore` olarak yazar (`ReleaseR7AndAdt08ClosedLoopTests.cs` 370–402). Bu, koşu boyunca **kümülatif** yönetilen tahsistir; anlık heap değildir. 245 336 431 752 / 216 001 ≈ **1 135 812 bayt/tick ≈ 1,08 MiB/tick**. `metrics.csv` tahsis sütunu taşımaz; tick başına heap `heap_bytes` olarak örneklenir. Test süreci Runtime ile aynı süreçtedir; `startNetworkServers: false` olsa da test koşucusunun tahsisi toplama dahildir. Bu sayı 8 saatlik heap eğimi değildir. `SIL_MEASUREMENTS.md` aynı toplamı ≈1,13 MiB/tick diye yuvarlar.

---

## 3. Hold-last-wrench ve eksik host kirası

Soru: yetki kaybından sonra son wrench’i tutma ile host kirasının işletilmemesi, sıfır olmayan plant wrench bırakır mı?

**Mevcut loopback SIL’de hayır.** Bir sonraki Runtime tick’inde plant sıfırlanır.

1. Plant kuvveti host `LatestFrameSink`’ten değil, `SimulationActuationGate` sonucundan gelir (`Program.cs` 1132–1143).
2. EStop veya silahsız durumda `Tick` `Neutral` döner (`SimulationActuationGate.cs` 79–80). HydRust yolunda `Neutral` C# önbelleğini sıfırlar (`SimulationActuationGate.cs` 271–274).
3. Ölçüm: AUTO’da ≈3,975 N iken Disarm sonrası kuvvet 0; EStop sonrası 0. Host süreci ayakta kaldı.
4. Host `mt.lease_ms` kullanmaz ve bağımsız tick çalıştırmaz. Boşta çıkış durumu yayınlanmadığı için sink’in son itkisi gözlemlenemedi. SIL plant’i bu sink’ten sürmez.

Kalan boşluk HIL içindir: sink fiziksel sürücü olursa bağımsız kira ve watchdog gerekir. Bu, ATLAS-001 içindeki HIL engelinin parçasıdır. ATLAS-003 bu boşluğu **P2** olarak tutar: mevcut SIL’de yetki kaybı plant’i sıfırlar; P1 olan madde donanım geçişinin kendisidir (ATLAS-001). Aynı boşluğu iki kez P1 yazmak şişirme olur.

Yelkenlide `ApplySailEnvironment` nötrde rüzgâr ve pasif sürüklenmeyi korur; dümen yetkisi AUTO ve taze HydRust ACK ister (`Program.SilReserve.cs` 190–196). Bu, motor wrench tutması değildir.

---

## 4. Sekiz saatlik soak sayıları

Brifteki değerler: 576001 tick, 779 HydRust komutu, ~124 KB/tick, ~1,13 MiB/saat heap, ~3,08 MiB/saat RSS, 1,025 ms P99, 274,6 ms max, 5× >50 ms, 0 worker fault, 0 queue drop.

Aranan yerler: çalışma ağacı, `git log -S 576001 --all`, GitHub code search, issue/PR araması, Actions artifact listesi, `SIL_MEASUREMENTS.md`, `HYDRONOM_TASKS_V2.json`.

**Hüküm:** Bu sayılar depoda, geçmişte, incelenen PR’larda ve CI artifact’lerinde yoktur. Durum UNVERIFIED. Yakın ama farklı kayıtlar: 3 saatlik kümülatif tahsis ≈1,08–1,13 MiB/tick; render p95 3,0837 ms; HTML içindeki 274,64 koordinatı. 8 saat aktif görev varsayılmaz.

---

## 5. Teslim 1 — HydRust üretim hazırlığı

`hydrust-core`: `#![no_std]`, `forbid(unsafe_code)`. Çekirdekte veto, çıkış koruması, tahsis, kira gözetimi, HMAC zarf, sanal cihaz ve bütçe monitörü vardır; birim testleri geçer.

`hydrust-host` bunların bir kısmını bağlar: allocator, `FinalOutputGuard` (`VirtualSimulation` sabit), `SessionVetoMachine`, HR/2 framer. Bağlamadıkları: `MultiSourceSupervisor`, `MotionTargetLifecycleGuard`, `ResourceBudgetMonitor`, `evaluate_handshake`, `auth_session`, saat eşlemesi, yerel izleyici, sanal cihaz.

- Yerel sanal arm yoksa handshake sonrası nötr (Runtime.Tests geçti).
- Çökme ve zaman aşımında C# fail-closed; C# allocator’a düşülmez (Runtime.Tests geçti).
- El sıkışma yalnız `vehicle_id` + profil özeti (`main.rs` 274–276).
- Fiziksel sürücü ve adaptör crate yoktur.
- README hâlâ allocator olmadığını yazar (ATLAS-018).

Hazırlık: HydRust SIL **R4**. MCU satırı ayrıdır: **R1**. Host testi gömülü doğrulama değildir. `armv7r-none-eabi` kontrolü STM32 Cortex-M hedefi değildir.

`thumbv7em-none-eabihf` ölçümü (x86_64 host üzerinde çapraz derleme, bağlı imaj değil):

| Yapı | Boyut |
|---|---|
| rlib `.text` toplamı | 45 170 bayt |
| `ConstrainedAllocator` | 640 bayt |
| `FinalOutputGuard` | 480 bayt |
| `MotionTargetLifecycleGuard<16>` | 696 bayt |
| `AllocationReport` | 224 bayt |
| `SessionVetoMachine` | 128 bayt |
| `MultiSourceSupervisor` | 120 bayt |
| `BoundedActuationFrame` | 96 bayt |
| `MotionTarget` | 88 bayt |

Bu yapılar STM32H743 sınıfı 1 MB SRAM’e sığacak kadar küçüktür. Flash için 45 KB `.text` 2 MB tavanın altındadır. Bağlayıcı, başlangıç kodu, sürücü ve yığın eklenmeden firmware boyutu iddia edilmez. Çift duyarlıklı allocator WCET’i ölçülmedi.

---

## 6. Teslim 2 — Gerçek zamanlı çalışma

### İş parçacıkları ve async

- Ana döngü `RunLoopAsync` tek akışta `StepOnceAsync` çağırır (`Program.cs` 1307–1331). Duvar saatinde kaçan periyotlar atlanır; yakalama yoktur.
- Zamanlayıcı tek iş parçacıklıdır (`RuntimeModuleScheduler.cs` 8–17). SIL saatinde deterministik mantıksal zaman kullanılır (`Program.cs` 499–501).
- Telemetri ve komut sunucuları accept döngüsü + istemci başına async handler kullanır (`TcpJsonServer.cs` 109–150, `CommandServer.cs` 192–215, `TcpClientSessions.cs` 30–35).
- hydrust-host ayrı OS sürecidir. C# tarafı `ReadAsync(...).Wait(remainingMs)` ile senkron bekler (`HydRustHostProcessExecutor.cs` 451–456). Bu, actuator tick’ini stdio gecikmesine bağlar.
- İkiz kuyruğu dolunca klasik döngü bloklanmaz; öğe düşülür (`LiveDigitalTwinRuntime.cs` 163–182).

### Kuyruklar ve sınırlar

| Yapı | Sınır | Kaynak |
|---|---|---|
| Telemetri eşleri | `MaxPeers=16`, çerçeve 1 MiB, bekleyen 64 çerçeve / 4 MiB, yazma 2000 ms | `TcpJsonTransportLimits.cs` 6–10; `TcpEgressPeer.cs` 31–53 |
| HR/2 stdio | çerçeve tavanı `HydroLinkHandshakeV2.MaxFrameBytes`; alım listesi `_rxFrames` istek-yanıt süresince büyür | `HydRustHostProcessExecutor.cs` 54, 435–463 |
| İkiz kuyruğu | varsayılan derinlik 16, tavan 1024; denetim izi 512 | `LiveDigitalTwinRuntime.cs` 15–24, 177–182, 374–376 |
| Durum geçmişi | varsayılan 32 | `VehicleStateStore.cs` 57–66, 145–147 |
| Gateway denetim günlüğü | bellek tavanı 10 000 | `AuditLogService.cs` 71–77 |
| CommandServer istemcileri | `MaxPeers` denetimi yok | `CommandServer.cs` 192–215 |

### GC baskısı ve sızıntı adayları

- Her tick JSON telemetri, dünya anlık görüntüsü ve tahsis üretir. Yerel 200 tick ≈150 KB/tick; 3 saatlik kümülatif ortalama ≈1,08 MiB/tick (test süreci dahil).
- `HydRustHostProcessExecutor._stderrLog` satır ekler ve budanmaz (`HydRustHostProcessExecutor.cs` 57, 193–198). Host seyrek loglar; uzun koşuda yine de sınırsız büyüyebilir.
- CommandServer `_clients` kopunca silinir (`CommandServer.cs` 214); kabul tavanı olmadığı için eşzamanlı bağlantı sınırsızdır.
- Soak testindeki `times` ve `lateness` listeleri tick sayısı kadar büyür (`ReleaseR7AndAdt08ClosedLoopTests.cs` 368–380). Bu test sürecinedir, üretim döngüsüne değil.

C# `ActuatorManager` watchdog’u yalnız HydRust kapalıyken plant yolundadır (`SimulationActuationGate.cs` 205–209). HydRust açıkken due olmayan tick son ACK wrench’ini tutar; yetki düşünce `Neutral` keser.

Gerçek zamanlı performans hazırlığı `main` için **R4**: bütünleşik yazılım zamanlaması kısa ölçümle görüldü. R5 için gereken tekrarlı uzun SIL, `main` pin’inde yoktur. 3 saatlik artifact başka SHA’dadır.

---

## 7. Teslim 3 — Donanım kaynak bütçeleri

Kart özellikleri kamu kaynağıdır. Aşağıdaki CPU/RAM/tick/bağlantı satırları **önerilen hedeflerdir**, ölçüm değildir. Hydronom’un o karttaki tüketimi ölçülmedi.

| Sınıf | Kamu spec | Önerilen hedef |
|---|---|---|
| Raspberry Pi 5 | 4× Cortex-A76 2,4 GHz, 1–16 GB ([ürün](https://www.raspberrypi.com/products/raspberry-pi-5/)) | Runtime süreci ≤ 1 çekirdek eşdeğeri sürekli; RSS hedefi ≤ 512 MB; tick deadline 20 ms (p99 ≤ 10 ms, max ≤ 20 ms); HydroLink yerel ≤ 1 ms gidiş-dönüş, kayıp sonrası 100 ms içinde nötr. |
| Jetson Orin Nano 8 GB | 6× A78AE, 8 GB LPDDR5, 7–25 W ([NVIDIA](https://www.nvidia.com/en-us/autonomous-machines/embedded-systems/jetson-orin/nano-super-developer-kit/)) | Runtime ≤ 2 çekirdek; RSS ≤ 768 MB; tick 20 ms; kamera/algı ayrı bütçe. SPE eşdeğeri bu kart için depoda yok. |
| Intel N100 / N200 | 4 çekirdek, 6 W, max 16 GB ([N100](https://www.intel.com/content/www/us/en/products/sku/231803/intel-processor-n100-6m-cache-up-to-3-40-ghz/specifications.html), [N200](https://www.intel.com/content/www/us/en/products/sku/231804/intel-processor-n200-6m-cache-up-to-3-70-ghz/specifications.html)) | Runtime RSS ≤ 512 MB; tick 20 ms; disk günlük için ≥ 8 GB boş. |
| STM32H743 sınıfı | Cortex-M7 480 MHz, DP FPU, ≤ 2 MB flash, ≤ 1 MB SRAM ([ST](https://www.st.com/en/microcontrollers-microprocessors/stm32h743-753.html)) | HydRust çekirdek + adaptör flash ≤ 256 KB; SRAM ≤ 128 KB; kontrol tick 1–5 ms; bağlantı kaybında ≤ 50 ms nötr. `hydrust-host` bu hedefe taşınmaz. |
| HYDROCARD | Şema yok | Kart bütçesi, işlemci sınıfı kilitlenmeden yazılmaz. Öneri: aşağıdaki mimari. |

Linux Runtime + MCU HydRust ayrımının sınırları:

- Runtime .NET 8, JSON, dünya modeli ve isteğe bağlı ikiz taşır; MCU’ya sığmaz.
- `hydrust-host` std, heap ve stdio kullanır; MCU firmware’i değildir.
- Çekirdek `no_std` ve küçük durum yapıları MCU’ya adaydır; sürücü, saat, watchdog donanımı ve I/O sahipliği yoktur.
- Bugünkü canlı bağ stdio’dur. MCU ayrımında taşıma, saat alanı ve kira MCU tarafında yeniden kurulmalıdır.
- C# kapısı bugün plant wrench’inin sahibidir. MCU çıkışı açılırsa sahiplik HydRust’a geçmeli; aksi halde iki yazar oluşur.

---

## 8. Teslim 4 — Uzun süreli operasyon testi

8 saat koşulmadı. Kabul ölçütleri sayısal olmalıdır:

1. Tek süreç, kesintisiz **28 800 s**, **20 Hz**, hedef tick **576 000 ± 20**. GPU ve Studio kapalı.
2. Aktif görev: araç silahlı ve görevli tick oranı **≥ %95**. Boşta tick 8 saat kabulü değildir.
3. Tick iş süresi: p99 **≤ 10 ms**, max **≤ 100 ms**, 50 ms üzeri tick **≤ 5** (ısınma tick’i 0 hariç ayrıca raporlanır).
4. `QueueDropCount = 0`, `WorkerFaultCount = 0`, orphan süreç **0**.
5. Isınma sonrası heap eğimi **≤ 2 MiB/saat**, RSS eğimi **≤ 4 MiB/saat**; son saat platosu ayrıca gösterilir.
6. HydRust adım p99 **≤ 100 µs** host profilinde; bu değer hedef WCET diye yazılmaz.
7. Ayrı arıza koşusu: host öldürme, 2 s stdin kesilmesi, Disarm, EStop. Her birinde sonraki tick plant kuvveti **0 N** ve tork **0 N·m**.
8. Aileler ayrı koşulur: Mavera, Derun, Demirağ, ARAZİ, Yelkin. Bir ailenin sonucu diğerine taşınmaz. Yelkin’de motor kuvveti 0 N kalmalı; dümen yetkisi ayrıca raporlanır.
9. Başarısız koşu saklanır. Dört kez 2 saat, 8 saat yerine geçmez.

Mevcut 3 saatlik artifact bu tasarımın kısmi öncülüdür.

---

## 9. Teslim 5 — Hydrocard mimarisi

**Önerilen mimari.** Linux sınıfı bir uygulama işlemcisi (Pi 5, Orin Nano veya N100) Runtime’ı çalıştırır: algı, kestirim, görev, karar, güvenlik sınırlayıcı. Ayrı bir Cortex-M7 sınıfı güvenlik MCU’su HydRust çekirdeğini, yerel watchdog’u, kira zamanlayıcısını ve aktüatör sürücülerini çalıştırır. Aradaki bağ sürümlü HydroLink’tir; kimlik, sıra ve kira MCU’da doğrulanır. EStop hem MCU girişinde hem Runtime’da ayrı hat olarak durur; yazılım veto’su donanım hattının yerine geçmez. Anahtarlar kart güvenli öğesinde veya ortam değişkeninde tutulur; kaynakta durmaz. Telemetri yalnız kimlikli Gateway üzerinden çıkar.

**Alternatif.** Tek Linux SBC üzerinde Runtime ve kullanıcı uzayı HydRust süreci; aktüatör MCU’su yalnız PWM/CAN köprüsü olur. Daha hızlı prototip sağlar. Bağımsız güvenlik gözetimi zayıflar; SBC kilitlenirse köprü MCU’sunun kendi zaman aşımı yoksa son PWM kalabilir. Bu yüzden köprü MCU’sunda bile yerel nötrleme zorunludur.

Hydrocard şeması yoktur. Sürücü yazmadan önce işlemci çifti, I/O sahipliği ve EStop hattı bu iki seçenekten birine kilitlenmelidir.

---

## 10. Teslim 6 — Raspberry Pi ve Mini PC fizibilitesi

Pi 5 (4 GB ve üzeri) ve N100/N200, mevcut .NET 8 Runtime + ayrı `hydrust-host` için **önerilen hedef** olarak bellek açısından uygundur. Gerekçe kamu RAM tavanlarıdır. Bu denetimdeki kısa Runtime RSS yaklaşık 100 MB mertebesindedir; kart RSS’i ölçülmedi. 20 ms tick, termal davranış ve depolama kart üzerinde ölçülmedi.

Yazılım engelleri durur: fiziksel I/O yok, varsayılan Runtime HydRust’u açmaz, Gateway komutu Runtime’a gitmez, 8 saatlik kanıt yok. Pi veya Mini PC üzerinde sürecin açılması HIL değildir.

Jetson Orin Nano Runtime adayıdır. Referans SPE yolu AGX Orin belgesindedir (`hydrust/docs/reference-d315.md`); kabul kapıları yapılmamıştır.

---

## 11. Teslim 7 — Hata yönetimi ve güvenilirlik matrisi

| Olay | main davranışı | Kanıt | Boşluk |
|---|---|---|---|
| hydrust-host çökmesi | C# fail-closed, sıfır wrench, C# fallback yok | Kaynak + Runtime.Tests | Host kendi watchdog’u yok |
| Host ACK zaman aşımı | C# süreci öldürür, fault latch | Kaynak | Stall testi bu denetimde ayrıca koşulmadı |
| LocalVirtualArm=false | Nötr | Runtime.Tests | Varsayılan config false; Studio true |
| Disarm / EStop | Sonraki tick plant 0 | Ölçüm | Host’a NeutralStop gitmez; SIL plant yine 0 |
| Kira dolması | Çekirdek guard var; host `lease_ms` kullanmaz | Kaynak; boşta çıkış gözlemlenemedi | HIL’de açık |
| Bozuk CRC | Framer reddeder | Core/HydroLink testleri | Canlı yolda sıra denetimi yok |
| Gateway komutu | 202 Accepted, iletim yok | Kaynak | P07 dalında kısmi; varsayılan köprü kapalı |
| CommandServer (ATLAS-007) | bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir. | — | — |
| Telemetri TCP (ATLAS-008) | bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir. | — | — |
| Resilience izolasyon | main CI Negative04b kırmızı | CI log | PR #35 CI 95/95; main’de yok |
| 8 saat bellek | Kanıt yok | Arama | Soak açık |

---

## 12. Teslim 8 — HIL öncesi kapatılacaklar

1. HydRust adaptörü, fiziksel alan, MCU’da bağımsız watchdog/kira/nötrleme (ATLAS-001, ATLAS-003).
2. ATLAS-004 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.
3. Gateway→Runtime iletiminin varsayılan kurulumda gerçekten açılması (ATLAS-002; P07 dalında kısmi).
4. ATLAS-007, ATLAS-016 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.
5. ATLAS-008 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.
6. ATLAS-009 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.
7. Yazar kaydının IntegratedSil ile hizası (ATLAS-005).
8. Beş aile için 8 saat aktif görev soak (ATLAS-010).
9. Resilience izolasyonunun `main` CI’da yeşil olması (ATLAS-011).
10. Hydrocard işlemci çifti, I/O ve EStop hattının kilitlenmesi.

---

## 13. HydroLink canlı yol

Canlı Runtime↔hydrust-host yolu HR/2 binary stdio’dur. TCP HydroLink taşıması bu hatta kullanılmaz.

| Konu | Canlı yol davranışı |
|---|---|
| Zaman damgası | MotionTarget yükünde kira süresi vardır; mutlak zaman damgası yoktur. Host `Instant` ile adım süresini ACK’ye yazar (`main.rs` 378–382). Saat eşlemesi (`clock_sync`) bağlanmamıştır. C# tarafı ACK gecikmesini okuma zaman aşımı ile sınırlar (`ReadTimeoutMs`, varsayılan 1500 ms). |
| ACK/NACK | El sıkışma 16 baytlık durum kodu döner: 0 kabul, 1 kimlik/özet uyuşmazlığı, 2 fault, 9 geçersiz yük (`main.rs` 270–306). Hareket hedefi 136 bayt ACK döner; ayrı NACK çerçevesi yoktur. Nötrleme `ack[9]` ile bildirilir. C# beklenen tür dışında kalan çerçeveyi atar (`HydRustHostProcessExecutor.cs` 439–440). |
| Bağlantı yaşam döngüsü | Süreç spawn, el sıkışma, komut döngüsü, stdin kapanınca EOF ve çıkış 0. Kopunca C# fault latch eder. Otomatik yeniden el sıkışma üretim host’unda yoktur. Yeniden bağlanma yeni süreç ve yeni oturum ister. |
| Gecikme | Bu ölçümde 1000 adım 38,2 ms duvar süresi; host adım p99 2,030 µs. Uçtan uca gecikme stdio ve C# beklemesini içerir. Ağ gecikmesi bu hatta yoktur. |
| Kayıp paket | stdio bayt akışıdır; çerçeve kaybı süreç ölümü veya zaman aşımı olarak görünür. C# zaman aşımında host’u öldürür ve sıfır wrench döner. CRC hatası framer’da yeniden senkron arar; canlı C# yolu kötü CRC sayacını tutar (`BadCrcRejections`) ama sıra boşluğunu reddetmez. Resilience Lab bağ vekili paket bozulması ve kesinti senaryoları çalıştırır; bu, üretim host’unun sıra denetimi yaptığı anlamına gelmez. |
| Araç kimliği | 16 bayta kesilir (`ToWireVehicleId`). Mevcut profil kimliklerinin 16 karakter önekleri şu an çakışmaz. |

Sözleşme katmanı ile canlı yol arasındaki fark ATLAS-004 kapsamındadır; bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir. 22 HydroLink birim testi geçti.

---

## 14. Runtime ve HydRust bağlantısı

Varsayılan host HydRust’u açmaz; C# `ActuatorManager` tahsis eder. Studio, SIL ve Resilience Lab açar. Yazar kaydı her durumda `ReferenceSil` + `CSharpReferenceSimAdapter` alır (`Program.cs` 263, `Program.Modules.cs` 134–138). HydRust açıkken kapı `ActuatorManager.Apply` çağırmaz.

Beş aile: Mavera, Derun, Demirağ ve ARAZİ motorlu kanallarla bağlanır. Yelkin `LogicalThrusters` boş kaldığı için main’de 0 N dümen/yelken kanalı yedeğine düşer (ATLAS-023). Mini ROV ve Surface MK1 profilleri depoda vardır; bu denetimde ayrı uzun koşu yapılmadı.

---

## 15. Savunmacı bütünlük ve dallar

### main

- Gateway komut ucu kimlik ve RBAC uygular; köprü yoksa 202 ve `Accepted=true` döner.
- ATLAS-007 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir. (ATLAS-024 istemci tavanı bulgusu ayrıca yayımlanmıştır.)
- ATLAS-008 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.
- ATLAS-009 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.
- ATLAS-020 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.
- `RuntimeTcpOptions.Port` sınıf varsayılanı 5060’tır; `appsettings.json` 5055 verir. Varsayılan kurulumda sınıf varsayılanı ezilir.

### P07 @ `b34d100593a2a4426144cb5c77c9fac0241d3734`

P07 dalı, Gateway köprü kaydının yanında ATLAS-007, ATLAS-008 ve ATLAS-009 ile ilgili değişiklikler içerir; bu değişikliklerin ayrıntısı herkese açık daldan çıkarılmıştır; ayrıntı koordinatörden özel olarak alınabilir. `hydrust/` değişmedi. Köprü ve Runtime komut sunucusu varsayılanları kapalıdır. Foundation CI kırmızıdır (ATLAS-016 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.). Bu yüzden dal düzeltmeleri doğrulanmış sayılmaz.

### PR #29 @ `e3185e854666b4ac58313c655629cdb38a835d6f`

Yalnız `verification/resilience-lab/`. Taban `main` değildir. Üretim HydRust yolu değişmez.

### PR #35 @ `ba187efc9f6ec05c9e7a2fe53c7cd3a93f640768`

Yalnız Resilience Lab. `IsolatedRuntimeHostWorker` farkı: geçici dizin adı kısaltması kaldırıldı, CLI kopyası `runtimeconfig.json` ve `deps.json` ister, sahne dizini atomik taşınır. CI günlüğünde Negative04b geçti, 95/95. Bu, `main` kusurunun dalda giderildiğini gösterir; `main` hâlâ kırmızıdır. Yerelde süit yeniden koşulmadı. PR #35’in Foundation CI çalışması (run `52413823329`) kırmızıdır; aynı dalın push Foundation çalışması (run `52413795486`) yeşildir.

---

## 16. Önem kalibrasyonu

P0 yoktur. Bağlam loopback SIL ve kapalı fiziksel I/O’dur.

- **P1:** ATLAS-001 (HIL/MCU geçişini keser), ATLAS-002 (operatör komut yolu kopuk).
- **P2:** ATLAS-003. Gerekçe: SIL plant yetki kaybında sıfırlanır; eksik host kirası HIL’de ATLAS-001 ile birlikte kapanmalıdır. Mevcut üründe tek başına ana kabiliyeti durdurmaz.
- **P3:** ATLAS-006. Varsayılan ReferenceSil, ADR’de tanımlı ayrı bir kiptir; Studio SIL HydRust’u açar. Ana kabiliyet kaybı değildir.
- **P3:** ATLAS-014. CI `stable` ile geçer; ilan edilen 1.75 ve bu ortamdaki 1.83 kırılır. Ürün davranışı değil, derleme taşınabilirliğidir.
- **P3:** ATLAS-009 — bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir.
- **P3:** ATLAS-022. Varsayılan `appsettings.json` portu 5055’tir; 5060 yalnız yapılandırma düşünce devreye girer.

---

## 17. Korunması gereken kararlar

- `hydrust-core` `no_std` ve `unsafe` yasağı.
- El sıkışma tek başına tahrik vermez; yerel arm gerekir; uzak taraf veto silemez.
- Çıkış koruması tek yazar, NaN/limitte nötr, sanal geri okuma fiziksel diye etiketlenemez.
- C# HydRust yürütücüsü sessiz C# fallback yapmaz; zaman aşımında host’u öldürür.
- Seri aktüatör çıkışı reddedilir; motor yalnız Mock.
- CommandServer loopback kilidi.
- Telemetri eş kuyruğu çerçeve ve bayt tavanlıdır.
- İkiz kuyruğu dolunca klasik döngü bloklanmaz.
- HydroLink V2 ortak yerleşim ve golden vector.
- Studio SIL ayrı süreç ve EstimatedOnly.
- 8 saat betiklerinin otomatik başlatılmadığının yazılması.

---

## 18. BÖLÜM 20 — ATLAS soruları

1. **Bugün ne yapabiliyor?** Loopback SIL: Runtime döngüsü, isteğe bağlı hydrust-host sanal tahsis, Studio SIL. Fiziksel araç yok.
2. **Yalnız kod seviyesinde ne var?** Çekirdekteki kira gözetimi, HMAC oturum, saat eşlemesi ve hareket hedefi yaşam döngüsü kodda vardır; canlı host bunları çağırmaz. MCU adaptörü ve Hydrocard kodda yoktur; bunlar kod seviyesinde mevcut özellik değildir.
3. **Runtime’a bağlı olanlar?** Studio/SIL HydRust yolu bağlıdır. Varsayılan `dotnet run` C# tahsis kullanır. Gateway komutu Runtime’a bağlı değildir.
12. **Uzun süreli aktif görev?** `main` pin’inde 8 saatlik kanıt yoktur. 3 saatlik artifact başka SHA’dadır ve kümülatif tahsis ≈1,08 MiB/tick gösterir. Bu denetim 200 tick ve Disarm/EStop sıfırlamasını ölçtü. Uzun aktif görev kabulü açıktır.
13. **On veya daha fazla araç?** Tek Runtime ve tek hydrust-host görüldü. Telemetri eş tavanı 16’dır. On araçlık filo ölçeği ölçülmedi; CommandServer istemci tavanı yoktur.
14. **Pi veya Jetson?** Önerilen hedef olarak Runtime adayıdır. Kart üzerinde tick, RSS ve termal ölçülmedi. HydRust MCU olarak çalışmaz.
15. **HydRust MCU’ya yakınlık?** Çekirdek `thumbv7em-none-eabihf` için derlendi; `.text` 45 170 bayt, ana durum yapıları yüzlerce bayt. Adaptör, bağlı imaj, WCET ve HIL yoktur. MCU hazırlığı R1.
16. **Hydrocard öncesi kararlar?** Uygulama işlemcisi + güvenlik MCU’su önerilir; alternatif tek SBC + köprü MCU’sudur. I/O sahipliği, HydroLink taşıması, anahtar yeri ve donanım EStop kilitlenmelidir.
17. **Fiziksel test öncesi 10 eksik:** Bölüm 12.
18. **Donanımsız bitecekler:** host kira/watchdog, HydroLink kimlik/sıra/zaman, Gateway iletimi, ATLAS-007 (herkese açık daldan çıkarılmış güvenlik bulgusu) ve istemci tavanı, yazar kaydı, beş aile 8 saat soak, Resilience izolasyonunun main’e alınması.
19. **Yalnız gerçek ölçümle doğrulanacaklar:** MCU WCET, PWM/CAN zamanlaması, kart RSS ve termal, donanım EStop, gerçek bağlantı kaybında nötrleme süresi.
20. **Yol haritasında unutulanlar:** canlı host’un çekirdek gözetimini bağlamaması; `main` üzerinde uzun soak’un hâlâ açık olması; CommandServer istemci tavanı; stdio hattında zaman damgası ve sıra denetimi.
25. **90 gün sırası:** (1) host’a bağımsız kira ve watchdog, (2) Gateway iletimini fail-closed açmak ve P07 testlerini yeşile çekmek, (3) ATLAS-007 (herkese açık daldan çıkarılmış güvenlik bulgusu), (4) beş aile için kısa soak sonra 8 saat, (5) Hydrocard işlemci çifti kararı, (6) ancak ondan sonra MCU adaptörü ve HIL.

Diğer BÖLÜM 20 soruları bu denetimin alanı dışındadır.

---

## 19. Hazırlık

Rapor tablosu `ATLAS_readiness.csv` ile aynıdır. Her alt sistem için tek seviye vardır.

| Alt sistem | Seviye |
|---|---|
| Aktüatör yönetimi | R4 |
| HydRust | R4 |
| HydRust MCU | R1 |
| HydroLink | R3 |
| Gateway | R3 |
| Arıza yönetimi | R4 |
| Gerçek zamanlı performans | R4 |
| Donanım hazırlığı | R1 |

HydRust MCU, BÖLÜM 21 listesindeki HydRust satırının MCU ayrımıdır; SIL host ile aynı seviyede gösterilmez. Gerçek zamanlı performans R5 değildir: tekrarlı uzun SIL `main` pin’inde yoktur.

---

## 20. Devam özeti

Tamamlananlar: BÖLÜM 11 A–E kapsamı ve sekiz ATLAS teslimi; `main`, P07, PR #29 ve PR #35 ayrı SHA’larla incelendi. 24 bulgu, 8 hazırlık satırı ve 20 kabul testi `findings/ATLAS*.csv` dosyalarındadır.

Açık kalanlar: tam çözüm testleri, P07’nin yerelde derlenmesi, beş aile için ayrı kısa HydRust ölçümü, kart üstü ölçüm. Çapraz denetim yapılmadı.
