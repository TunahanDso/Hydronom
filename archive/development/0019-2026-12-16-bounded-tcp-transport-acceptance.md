# 0019 — Bounded TCP transport acceptance / Sınırlı TCP taşıması kabulü

2026-12-16 · M01.04

## English

[PR #12](https://github.com/TunahanDso/Hydronom/pull/12) passed both workflows before merging. Tested head `35b1ddd2874840bf9fa9dd85ede6e3c660936927`, main merge `12633a2930e2f990227fdc3c12dd4adaf2e24706`, identical Git tree `dda3283a6bedf6dbfa2883900b28b6c921f79185`. Nine changed paths, including the three transport classes and extended Runtime Lifecycle smoke program. No change to active language policy.

Evidence: [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49818169092) — [Windows job](https://github.com/TunahanDso/Hydronom/actions/runs/49818169092/job/153492998959), [Ubuntu job](https://github.com/TunahanDso/Hydronom/actions/runs/49818169092/job/153493000071). Both show 0 warnings, 0 errors, `SMOKE_SUMMARY passed=32 failed=0 standalone=32` and successful live Gateway/Studio contract tests. The 44-project .NET inventory is unchanged. Web build passed. [HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/runs/49818169310) passed Rust host/example/Armv7-R checks and .NET HR/1 regression.

Both actual loopback logs explicitly report greeting first, four FIFO frames, split UTF-8/coalesced lines and sender exclusion; admission cap; exact wire-byte boundary, oversize/multiline output rejected; oversized ingress isolated, invalid UTF-8 closed; slow non-reading peer exceeded byte budget and was disconnected; healthy reconnection and resource-owning shutdown passed. The two deferred specialist smoke projects remain serial RF hardware and interactive scenario TCP replay.

Accepted scope: bounded TCP JSON listener software, not hard real-time behavior, remote delivery acknowledgements, end-to-end authentication, physical hardware or production network throughput. The 16 peers / 64 frames / 4 MiB / 1 MiB frame / 2 s timeout defaults are configurable in code, not calibrated on Jetson. Independent frame-count-only overflow, write-deadline-only and simultaneous healthy-peer/slow-peer stress measurements remain open; callback/JSON parsing, debug log disk growth, command listener and physical process signals need follow-up. Next: sensor/source provenance and authority across physical, simulated and replay paths. M01.04 and M01.08 stay in progress.

## Türkçe

[PR #12](https://github.com/TunahanDso/Hydronom/pull/12) birleşmeden önce iki iş akışını geçti. Test edilen head `35b1ddd2874840bf9fa9dd85ede6e3c660936927`, main merge `12633a2930e2f990227fdc3c12dd4adaf2e24706`, birebir aynı Git ağacı `dda3283a6bedf6dbfa2883900b28b6c921f79185`. Üç taşıma sınıfı ve genişletilen Runtime Lifecycle smoke programı dahil dokuz değişen yol. Aktif dil politikası değişmedi.

Kanıt: [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49818169092) — [Windows işi](https://github.com/TunahanDso/Hydronom/actions/runs/49818169092/job/153492998959), [Ubuntu işi](https://github.com/TunahanDso/Hydronom/actions/runs/49818169092/job/153493000071). İkisi de 0 uyarı, 0 hata, `SMOKE_SUMMARY passed=32 failed=0 standalone=32` ve gerçek Gateway/Studio sözleşme testlerinde başarı bildiriyor. 44 projelik .NET envanteri değişmedi. Web derlemesi başarılı. [HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/runs/49818169310) Rust host/örnek/Armv7-R kontrolleri ve .NET HR/1 regresyonu başarılı.

İki gerçek loopback logu da greeting önceliğini, dört FIFO çerçevesini, parçalı UTF-8 ve birleşik satırları, gönderene geri yansıtılmamasını, bağlantı sınırını, hassas wire-bayt sınırını, fazla/çok satırlı çıkış reddini, fazla girişin izole edilmesini ve bozuk UTF-8 bağlantısının kapanmasını doğruluyor. Veri okumayan peer bayt bütçesini aşınca kapatıldı; sağlıklı yeniden bağlantı ve sahipli kapanış geçti. İki özel smoke projesi (seri RF donanımı ve etkileşimli senaryo TCP replay) ayrı kabul bekliyor.

Kabul kapsamı: sınırlı TCP JSON dinleyici yazılımı; hard real-time davranış, uzaktan teslim ACK, uçtan uca kimlik doğrulama, fiziksel donanım veya gerçek ağ throughput'u değil. 16 peer / 64 çerçeve / 4 MiB / 1 MiB çerçeve / 2 s timeout varsayılanları kodda ayarlanabilir; Jetson ölçümü değildir. Sadece çerçeve sayısı sınırı taşması, yalnız yazma deadline'ı ve eşzamanlı sağlıklı/yavaş peer stres testi ayrıca bekliyor; callback/JSON ayrıştırma, debug log disk büyümesi, command listener ve gerçek süreç sinyalleri incelenecek. Sonraki iş: fiziksel, simülasyon ve replay yollarında sensör/veri kökeni ile durum yetkisi. M01.04 ve M01.08 devam ediyor.
