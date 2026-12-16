# 0011 — Telemetry contract regression / Telemetri sözleşmesi regresyonu

Date / Tarih: 2026-12-16

## English

The 0010 candidate (8e197a04) built the complete solution on both Windows and Ubuntu, and HydRust and web builds passed. The Gateway summary smoke failed on both platforms because it expected health summary to fabricate vehicle telemetry. The current parser intentionally keeps movement and health separate; restoring the stale behavior would overwrite real movement with zeros. Removed the unused summary-to-vehicle mapper and the retired TwinImu/TwinGps ingress, including its private state. Replaced the stale assertion with three legitimate messages: summary alone must not create pose; movement creates telemetry; a later summary containing different pose must not overwrite movement, velocity, or yaw rate. Retired twin inputs must not count as Runtime ingress. This is software contract validation, not hardware validation.

Evidence: [Foundation run](https://github.com/TunahanDso/Hydronom/actions/runs/49687594301), [HydRust run](https://github.com/TunahanDso/Hydronom/actions/runs/49687594257). Retest pending.

## Türkçe

0010 adayı (8e197a04) Windows ve Ubuntu'da çözümün tamamını derledi; HydRust ve web de başarılıydı. Gateway özet testi iki platformda da sağlık özetinden araç hareket verisi üretilmesini beklediği için başarısız oldu. Güncel parser hareket ve sağlık yollarını bilinçli ayırıyor; eski davranışı geri getirmek gerçek hareketi sıfırlarla ezebilir. Kullanılmayan özetten araç telemetrisi üreticisi ve emekli TwinImu/TwinGps girişleri ve özel durumları kaldırıldı. Eski beklenen davranış yerine üç geçerli mesaj sınanıyor: yalnızca özet poz üretmemeli; hareket verisi telemetri üretmeli; farklı poz taşıyan sonraki özet hareket, hız ve yaw-rate verisini ezmemeli. Eski ikiz mesajları Runtime giriş sayacını artırmamalı. Bu yazılım sözleşmesi doğrulamasıdır, donanım doğrulaması değildir.

Kanıt: [Foundation](https://github.com/TunahanDso/Hydronom/actions/runs/49687594301), [HydRust](https://github.com/TunahanDso/Hydronom/actions/runs/49687594257). Tekrar test bekleniyor.
