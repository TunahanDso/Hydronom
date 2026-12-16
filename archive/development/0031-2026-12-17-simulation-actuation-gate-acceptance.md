# 0031 — Simulation actuation gate acceptance / Simülasyon aktüasyon kapısı kabulü

2026-12-17 · [PR #17](https://github.com/TunahanDso/Hydronom/pull/17) · [0030](0030-2026-12-17-simulation-actuation-gate.md)

- Tested / Test `dae46fff59a580c9515082aaef5650c5c73604db`
- Main merge / Birleşim `6daeaffe55194703cb3ea241fe9d4f138f20f258`
- Identical Git tree / Aynı Git ağacı `9150b839aa31e63080ee1fca8b20710dc0c3b92e`
- [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49909050812) · [HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/runs/49909050901)

## Türkçe

Windows ve Ubuntu Release çözüm derlemeleri 0 hata/0 uyarı. Her iki platformda 32/32 bağımsız smoke, gerçek süreç mod-reddi ve canlı Gateway/Studio sözleşme kontrolleri başarılı. Web ve HydRust Rust/C# başarılı. LifecycleSmokeTest gerçek loopback TCP CommandServer ve host actuator modeliyle şunları doğruladı: geçerli otomatik çıkış; EStop'ta düşük slew-rate'e rağmen sıfır wrench; eski epoch, stale/future intent/output, geçersiz wrench/dt, manuel lease yokluğu ve stale state reddi; açık EStop temizleme olmadan rearm reddi; rearm sonrası yeni epoch.

M01.04 açık. Sim-only, auto uzaktan heartbeat zorunlu değil. Bu bir gerçek zaman/hardware failsafe kabulü değildir. Görev ve scenario komutlarının atomik otoritesi, listener authorization, upstream analysis/intent doğrulaması, allocation konfigürasyonu ve fiziksel HIL ayrı kabul bekliyor. Yerel test yapılmadı, kanıt CI. Geri dönüş PR #17 birleşimini geri alır.

## English

Windows and Ubuntu Release solution builds reported zero errors and warnings; each passed 32/32 standalone smoke tests, real process mode rejection, and live Gateway/Studio contracts. Web and HydRust Rust/C# passed. LifecycleSmokeTest verified valid automatic output, immediate neutral under EStop despite restrictive slew, stale epoch/time and malformed wrench/dt rejection, manual lease denial, stale state rejection, and actual loopback CommandServer EStop clear/rearm semantics.

M01.04 remains open. Sim-only, auto remote heartbeat not required. No hard-real-time or physical hardware failsafe claim. Task/scenario command authority, listener authorization, upstream analysis/intent validity, allocation configuration and physical HIL remain unverified. No local execution; CI is the evidence. Revert the PR #17 merge for rollback.
