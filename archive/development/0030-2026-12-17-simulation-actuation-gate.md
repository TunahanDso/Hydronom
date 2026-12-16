# 0030 — Simulation actuation authority gate / Simülasyon aktüasyon yetki kapısı

2026-12-17 · Base / Temel: `7170dd8bd7e54a1ae416a0007e2152af32eb5318` · M01.04 — CI pending / CI bekleniyor

## Türkçe

**Sorun:** İstek sıfırlansa bile normal limiter deadband/rate ve thruster slew eski kuvveti sürdürebiliyordu. Ayrı frekanslardaki decision/control/actuator slot'ları eski çıktıyı yeniden kullanabiliyordu. CommandServer'ın ayrı alanlarından alınan kontrol durumu atomik bir snapshot değildi.

**Karar:** Sim yürütmesinde tek `SimulationActuationGate`, son aktüasyon yetkisini kontrol eder. CommandServer, kilitli yetki snapshot'ı ve süreç içi epoch üretir; aynı kilit üzerinden son host-model komutu uygulanır. Arm, disarm, EStop ve mod geçişleri eski otomatik veriyi geçersiz kılar. EStop ayrıca açıkça temizlenmeden Arm reddedilir. Manuel lease, gerçekten alınan heartbeat ve drive için monotonic Stopwatch ile ölçülür; yeni manuel modu seçmek eski drive'ı geri getirmez. Otomatik karar ve çıktı, ortak yetki epoch ve ayrı monotonic yaşla taşınır (500 ms sınır); yalnızca cache zamanını tazelemek eski intent'i yeniden geçerli kılmaz. Geçerli kontrol durumu, sonlu wrench ve 0–250 ms kontrol dt gereklidir. Actuator slot'u çalışmasa bile loop sonu ve fizik öncesinde yetki kontrol edilir. Sıfır wrench, disarm, EStop, invalid/stale durum ve lease kaybı limiter geçmişini sıfırlayıp host itki/torkunu doğrudan nötrler. Watchdog son apply zamanını aynı state lock altında denetler; fizik modeli son host wrench snapshot'ını okur. Normal aktif komut limiter ve allocation yolundan geçer.

**Değişiklikler:** CommandServer; Program, Program.RuntimeModels ve Program.ControlSelection; Control/SimulationActuationGate; ActuatorManager ve Diagnostics; LifecycleSmokeTest içinde durum/lease/epoch/nötrleme ve gerçek loopback komut geçişi regresyonları. Kullanılmayan eski kontrol seçimi ve çıkış cache'i kaldırıldı. Manuel tazelik veya kontrol çıktı expiry'si bir güvenlik durumu; yumuşak duruş değildir.

**Alternatif:** Sadece sıfır komut göndermek önceki kuvveti bırakabildiği için reddedildi. Sim host gate, fiziksel bağımsız HydRust failsafe ya da tam komut yetkilendirme yerine geçmez.

**Kabul:** Foundation and Studio Windows/Linux Release, 32 bağımsız smoke ve canlı Gateway/Studio; HydRust contracts ve web. Yerel derleme ve HIL yok; gerçek CI sonuçlarını ayrı kayda al. Yeni loopback test gerçek CommandServer'a bağlanır, fiziksel araç içermez.

**Sınırlar:** Bu gate yalnız Sim. 500 ms kontrol/intent yaşı ve 250 ms dt mevcut model için sınırdır, fiziksel gerçek zaman garantisi değildir. Otomatik modda uzaktan heartbeat zorunluluğu uygulanmadı; manuelde zorunlu. Komut listener'ın kullanıcı yetkisi, görev/scenario yarışları, sensör/analysis ve intent sayısal geçerliliği, allocation parametrelerinin doğrulanması, fiziksel HydRust zaman/donanım testi açıktır. Asenkron watchdog ile fizik snapshot'ı tek gerçek zaman işlemi değildir. EStop -> Clear -> Arm yeni açık protokol gereğidir. Geri dönüş: birleşim öncesi dalın reddi; sonrası bu PR merge commit'inin geri alınması. Sonraki adım: upstream karar verisi ve görev/command otoritesi.

## English

**Problem:** A normal zero request could retain thrust through limiter deadband/rate and thruster slew. Multi-rate slots could reuse older control output; separate command server fields did not constitute a coherent authority snapshot.

**Decision:** The Sim-only final actuation gate runs under the command authority lock. Mode and arm changes publish an epoch; EStop requires explicit clear before rearm. Manual heartbeat and drive lease use received monotonic observations, not fabricated startup times; mode selection clears the old drive. Automatic intent and output carry their original epoch and monotonic times (500 ms); refreshing output does not refresh intent. Valid model state, finite wrench and positive dt <=250 ms are required. Revocation is checked every loop and again before physics, independent of actuator cadence. Neutral bypasses limiter/slew and resets limiter history; watchdog and model output snapshot are coordinated through the actuator state lock. Normal authorized commands still pass through limiter and allocation.

**Files:** CommandServer; Program and two ProgramParts; new Control/SimulationActuationGate; ActuatorManager and Diagnostics; LifecycleSmokeTest. Retired unused duplicate selection and output cache. Regression includes the real loopback command server and model-output tests with no physical actuator.

**Acceptance:** Windows/Linux Release, all standalone smoke executables and live Gateway/Studio, web, HydRust contracts. CI pending; no local build or HIL. Record results separately.

**Limitations:** Sim-only, not a physical independent safety mechanism or hard-real-time guarantee. Auto does not require remote heartbeat; manual does. Listener authorization, task/scenario concurrency, upstream sensor/analysis/intent validity, allocation configuration and physical HydRust qualification remain open. Watchdog and the physics snapshot are not one hard-real-time transaction. Clear EStop explicitly before Arm. Roll back by rejecting or reverting this PR. Next: upstream decision and task/command authority.
