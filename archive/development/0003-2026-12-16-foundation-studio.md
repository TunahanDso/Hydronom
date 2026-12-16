# 0003 · Structural cleanup and Studio foundation / Yapısal temizlik ve Studio temeli

Date / Tarih: 2026-12-16 (Europe/Istanbul)
Baseline / Başlangıç: `de89daeaa245dfbf26ec644eda2dec1bfb90d110`
Status / Durum: Implementation; CI and merge acceptance pending / Uygulandı; CI ve ana dal kabulü bekleniyor.

## English — engineering record

### Motivation and findings
A directory tree is not evidence of an implemented capability. Of 353 C# candidates no larger than 1,800 bytes, 165 contained only whitespace/comments (every candidate read successfully). They had no executable declarations. The native C sensor bridge had incompatible C/C# fused-state layouts: the native struct included size/version/sequence, speed and reserved data missing from the C# P/Invoke structure. Native writes could overrun the managed output buffer; its result was discarded. The unused PCA bridge also selected real hardware by probing addresses and could silently fall back to simulation. Maintaining multiple physical device owners is unacceptable.

### Change ledger
- Remove 165 comment-only files from the active source tree. [Manifest](0003-retired-scaffolds.txt) gives every original path and blob SHA. All are recoverable from baseline Git history, not claimed as implemented features.
- Retire HydroScan, HydroScanCommand, the old experimental 3D viewer and its root npm manifests, C source/header, native C# bridges, and the unused direct PCA bridge to archive/legacy. Remove tracked native generated binaries and root dependency/IDE/publish output; historical Git objects retain them.
- Remove active native init/tick/dispose and Python process teardown; requested native/Python legacy startup is rejected. Remove unused I2C package dependencies; keep generic serial transport. Actuator disposal precedes frame-source teardown. Remove unreachable verbose capability log branch while retaining the effective compact behavior.
- Clean root ignore rules; remove four zero-byte accidental Gateway files and nested ControlApp IDE state. Add tracked path and comment-only guard on Windows/Linux.
- Define a small, versioned, required-field status contract in Hydronom.Contracts. Gateway emits it at GET /api/v1/runtime/status from a thread-safe state snapshot, with no caching. The public contract contains observation timestamps, transport state, message count, last reported vehicle and authoritative runtime sensor summary (never debug/twin). Unobserved data is null.
- Establish Hydronom.Studio.Client independent of Avalonia and Gateway implementation. It accepts loopback HTTP(S) origins only, rejects redirects in the actual desktop client, checks HTTP and required schema, limits the payload to 64 KiB, enforces cancellation and a three-second total request deadline. No control writes.
- Studio uses Avalonia on .NET 8; Windows and Linux build targets. The desktop UI monitors real Gateway observations, supports start/stop, clears failed observations, and distinguishes disconnected, receiving, stale, and waiting states. The explicit UI observation freshness threshold is 5 seconds. It is not a real-time safety limit.
- Add solution projects and contract tests, including actual local Gateway HTTP on Windows/Linux CI. Keep existing web Ops and GroundStation until proven replacement; do not fork control authority.

### Boundaries and alternatives
HydRust owns future sensor buses, actuator I/O, limits/watchdogs and target timing. C# Runtime owns high-level fusion, world, mission, decisions, control, and simulation. Gateway exposes operational observations. Studio owns presentation, not physical I/O. The HR/1 codec is a tested foundation, not an operational hardware transport. Do not introduce empty directories, mock claims of hardware readiness, or new C/Python/Pico adapters. Instead of migrating the entire old UI or introducing a hardware-specific GUI, establish the smallest independently testable read-only contract. Existing generic protocol and Gateway compatibility fields remain pending a deliberate migration.

### Verification and acceptance
Source inventory and layout inspection completed. Run:
- pwsh ./scripts/check-repository.ps1
- dotnet build src/Hydronom.Runtime -c Release
- dotnet build src/Hydronom.GroundStation -c Release
- dotnet build src/Hydronom.Studio -c Release
- dotnet run --project tests/Hydronom.Studio.ContractSmokeTest
- Existing HydRust host, ARMv7-R and C# codec checks.

This environment does not contain a .NET/Rust toolchain; CI results must be recorded separately. Do not merge a failing revision. No actual desktop compositor, reference board, GPIO, RTOS, actuator or HIL run is claimed.

### Risks, recovery and next increment
The old physical drivers are intentionally no longer supported. Actual HydRust I/O and verified Jetson SPE BSP remain open. Gateway authentication is not yet implemented: Studio uses loopback, remote access requires a secured tunnel or future authenticated protocol. Existing Runtime behavior outside this scope, including synthetic inputs, needs a separate audit. Restore archived files from baseline history or revert the coherent commit if a regression is found. Next: full active project graph and configuration audit; explicit simulation/physical separation; authenticated host/embedded acquisition path; then real Studio telemetry pages sourced from verified contracts.

## Türkçe — mühendislik kaydı

### Neden ve bulgular
Klasör ağacı tek başına bir yeteneğin uygulanmış olduğunu göstermez. 1.800 bayt ve altındaki 353 C# adayı tek tek okundu; 165 dosya yalnızca yorum veya boşluk içeriyordu. Derlenen bir tanım taşımıyorlardı. Eski C sensör köprüsünde C ile C# P/Invoke durum yapısı uyuşmuyordu: C tarafındaki boyut, sürüm/sıra, hız ve ayrılmış alanların bir kısmı C# tarafında yoktu. Native yazma yönetilen tamponun dışına çıkabilirdi; ayrıca sonuç kullanılmıyordu. Kullanılmayan PCA köprüsü adres tarayarak donanım bulabiliyor ve sessizce simülasyona düşebiliyordu. Birden fazla fiziksel donanım otoritesi kabul edilemez.

### Değişiklik defteri
- 165 yorum dosyasını aktif kaynaktan çıkar; [manifestte](0003-retired-scaffolds.txt) her dosyanın yolu ve Git blob kimliği mevcut. Başlangıç commit'inden geri alınabilirler, işlev sayılmazlar.
- HydroScan, HydroScanCommand, eski deneysel 3D görüntüleyici ve kök npm manifestlerini, C kaynak/header'ı, C# native ve doğrudan PCA köprülerini archive/legacy'ye taşı. Native derleme çıktıları, bağımlılık, IDE ve publish çıktılarını takipten çıkar; geçmiş Git nesnelerinde korunurlar.
- Native başlatma/tick/kapatma ve Python süreç kapatma kodunu kaldır. Eski native/Python başlangıcı açıkça istenirse hata ver. Kullanılmayan I2C bağımlılıklarını kaldır, genel seri taşıma katmanını koru. Aktüatör kaynakları sensör girişinin kapatılmasından önce serbest bırakılır. Ulaşılamayan ayrıntılı log dalını kaldır, mevcut kısa log davranışını koru.
- .gitignore'u temizle, dört boş Gateway dosyasını ve ControlApp IDE çıktısını kaldır. Windows/Linux CI için depo kalite denetimi ekle.
- Hydronom.Contracts içinde küçük, sürümlü, zorunlu alanlı durum sözleşmesi oluştur. Gateway GET /api/v1/runtime/status üzerinden thread-safe anlık kopyayı önbelleksiz verir. Bağlantı, mesaj sayısı, gözlem zamanı, son araç ve yalnızca ana Runtime sensör özeti kullanılır. Debug/twin özetleri ana sağlık değildir. Gözlenmeyen bilgi null olur.
- Studio.Client, Avalonia ve Gateway uygulamasından bağımsızdır. Yalnızca yerel HTTP(S), masaüstü istemcisinde yönlendirme kapalı, HTTP/durum şeması kontrolü, 64 KiB sınırı, iptal ve üç saniyelik toplam istek zaman aşımı. Komut yazmaz.
- Studio .NET 8/Avalonia ile Windows ve Linux masaüstü için başlatılır. Gerçek Gateway verisi; başlat/durdur; hatada eski ekran değerlerini temizle; bağlı, kopuk, bayat ve veri bekleyen durumları ayır. Beş saniyelik tazelik eşiği sadece arayüz gözlemi içindir, fiziksel güvenlik limiti değildir.
- Çözüm projeleri, sözleşme testleri ve Windows/Linux CI içinde gerçek yerel HTTP testi ekle. Web Ops ve GroundStation, doğrulanmış ikame gelene kadar kalır; kontrol otoritesi çoğaltılmaz.

### Mimari karar ve alternatifler
HydRust gelecekte sensör veriyolu, fiziksel aktüatör I/O, limit/watchdog ve hedef zamanlama katmanının sahibidir. C# Runtime üst düzey füzyon, dünya modeli, görev, karar, kontrol ve simülasyondan sorumludur. Gateway operasyon gözlemini sağlar. Studio sunum/izleme katmanıdır; fiziksel çıkış sürmez. HR/1 test edilmiş temeldir, operasyonel donanım taşıması değildir. Yeni C/Python/Pico bağdaştırıcısı veya boş modül eklenmez. Eski ekranı tümüyle taşımak yerine bağımsız test edilebilen en küçük gerçek sözleşme kuruldu. Eski genel protokoller ve Gateway uyumluluk alanları kontrollü göçten önce tutuluyor.

### Doğrulama ve kabul
Kaynak envanteri ve yapısal inceleme yapıldı. Yukarıdaki komutlar, mevcut Rust host/ARMv7-R ve C# codec kontrolleri ile birlikte çalıştırılmalı. Çalışma ortamında .NET/Rust araç zinciri yok; CI sonuçları ayrı kayda girecek. Başarısız sürüm main'e alınmaz. Gerçek masaüstü görüntüsü, referans kart, GPIO, RTOS, motor ve HIL test edilmiş değildir.

### Risk, geri dönüş ve sonraki iş
Eski fiziksel sürücüler artık desteklenmiyor. HydRust fiziksel I/O ve Jetson SPE BSP doğrulaması açık. Gateway kimlik doğrulaması henüz yok; Studio yerel adresle sınırlı, uzaktan kullanım güvenli tünel veya ilerideki doğrulanmış kimlik doğrulama tasarımıyla mümkün. Mevcut Runtime sentetik veri davranışı dahil kapsam dışı kod ayrıca denetlenecek. Gerekirse başlangıç Git geçmişinden arşivi geri al veya tutarlı commit'i revert et. Sonraki sıra: tam proje grafiği/konfigürasyon denetimi, fiziksel/sim ayrımı, kimliği doğrulanmış embedded taşıma ve veri edinimi, gerçek sözleşmelerle Studio telemetri sayfaları.
