# 0008 · Retire legacy physical and Python paths / Eski fiziksel ve Python yollarını emekliye ayır

Base / Başlangıç: `eed1de229dc4a407099aa22185564b2b39b41ebb` · 2026-12-16.  
Findings / Bulgular: [0007](0007-2026-12-16-module-audit.md). CI pending at initial commit / İlk commit'te CI bekliyor.

## English

- Archive the exact previous C# ActuatorManager.Protocol.cs and Gateway RuntimeFrameParser.PythonFrames.cs blobs. Remove host direct actuator serial transport, TX/RX, COBS/CRC device frames, serial command and status, physical serial config and Runtime System.IO.Ports dependency. Preserve upper-level geometry allocation and diagnostic/watchdog model. Existing generic Core serial RF transport remains separate, not an actuator driver. Old nonempty/enable actuator serial settings are explicitly rejected. No replacement physical transport is claimed.
- Legacy command listener accepts loopback only, without DNS fallback; update tracked defaults. ControlApp has no serial command. Loopback is not authentication.
- Retired Gateway ingress frame routes and PythonConnected fields removed from Gateway, React types, state projection, tests and demo payload. Unknown/retired/control frames no longer mark observed ingress. Current runtime/twin messages remain. This is a deliberate compatibility break for retired producers.
- Remove obsolete sensor/Pico/Python options. Unsupported numeric/mode values reject rather than silently build CSharpPrimary (including unimplemented compare/replay/simulation/hybrid modes). The explicit CSharpPrimary simulation backends continue for test use. Value 20 is reserved, never reused.
- Runtime AI default disabled, real provider required if explicitly selected, invalid/missing provider fails. Unknown motor selection fails instead of falling back to mock. Test-only fake client and explicitly selected Ops demo remain pending separate review.
- Six previously omitted projects enter root solution; repository guard compares tracked src/tests project paths to solution membership. CI builds entire solution on Windows/Linux, runs sensor and Gateway ingress regression, and builds the web application using npm lockfile. Existing hardware-dependent smoke tests are compiled, not automatically executed.
- Regression tests check rejected sensor modes, non-local listener and retired/unknown Gateway messages; existing Gateway and HR/1 checks retained.

### Acceptance / risks

No real devices attached. CI must pass exact revision before main merge. Hardware, graphical compositor, all old runtime smoke executions and full mission/safety validation remain open. The legacy API/CLI and DTO removals intentionally break obsolete consumers; do not silently restore them. Restore from Git history via revert if code regression occurs; keep physical output disabled until separately accepted HydRust adapter. Next M01.04–M01.07.

## Türkçe

- Eski ActuatorManager.Protocol.cs ve RuntimeFrameParser.PythonFrames.cs birebir Git blob'ları arşive taşındı. C# Runtime'ın doğrudan fiziksel seri aktüatör sürücüsü, TX/RX, eski COBS/CRC cihaz çerçeveleri, seri komut/durum ve fiziksel seri konfigürasyonu ile Runtime System.IO.Ports bağımlılığı çıkarıldı. Üst düzey geometri tahsisi ve teşhis/gözetim modeli korunur. Core genel seri RF taşıması ayrı bir host haberleşme yoludur. Eski seri fiziksel istek açıkça reddedilir; HydRust fiziksel taşıması henüz yoktur.
- Eski komut dinleyicisi yalnızca loopback; DNS fallback yok. Takip edilen konfigürasyonlar yerel. ControlApp'ten seri komut kaldırıldı. Loopback kimlik doğrulama değildir.
- Eski Gateway mesaj rotaları ve PythonConnected alanları Gateway, React tipleri, durum projeksiyonu, test ve demo yükünden çıkarıldı. Bilinmeyen/emekli/kontrol mesajları gözlem tazeliği yaratmaz. Mevcut Runtime/twin mesajları korunur. Bu emekli üreticiler için bilinçli uyumsuzluk.
- Eski Pico/Python sensör seçenekleri kaldırıldı; desteklenmeyen sayısal değer ve compare/replay/simulation/hybrid modları sessizce CSharpPrimary'ye düşmeyip reddedilir. CSharpPrimary altında açıkça seçilen sim backend testleri korunur. Eski 20 değeri yeniden kullanılmaz.
- Runtime AI varsayılan kapalı; gerçek sağlayıcı açıkça seçilir, eksik veya geçersiz sağlayıcı hata verir. Bilinmeyen motor türü mock'a düşmez. Test amaçlı fake client ve açıkça seçilen Ops demo ayrı denetime kalır.
- Eksik altı proje ana çözüme eklendi, izlenen csproj üyelik denetimi kuruldu. CI iki işletim sisteminde tam çözümü derler, sensör ve Gateway ingress regresyonunu koşar, npm lockfile ile web'i derler. Donanım bağımlı eski testler derlenir ama otomatik fiziksel olarak çalıştırılmaz.
- Regresyonlar emekli sensör modlarını, dış adresli dinleyiciyi ve eski/bilinmeyen Gateway mesajlarını kontrol eder. Mevcut Gateway ve HR/1 testleri korunur.

### Kabul, risk ve geri dönüş

Gerçek cihaz bağlı değildi. CI başarı kanıtı oluşmadan main'e geçilmez. Fiziksel donanım, grafik oturumu, tüm eski smoke testlerinin yürütülmesi ve görev/güvenlik doğrulaması açık. Emekli API/CLI ve DTO alanları bilinçli uyumsuzluk; sessizce geri eklenmez. Regresyonda Git revert mümkündür; fiziksel çıktı HydRust ayrı kabulüne kadar kapalı kalır. Sonraki iş: M01.04–M01.07.

Additional solution cleanup / Ek çözüm temizliği: the empty Ops .slnx and redundant ControlApp-only solution were archived; root solution is canonical, Ops web builds with npm. / Boş Ops çözümü ve mükerrer ControlApp çözümü arşivlendi; tek .NET çözümü kökte, Ops npm ile derlenir.
