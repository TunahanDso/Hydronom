# 0039 — Sensor provenance acceptance / Sensör kökeni kabulü

Date / Tarih: 2026-12-17 · M01.04 · [PR #21](https://github.com/TunahanDso/Hydronom/pull/21)

| Evidence / Kanıt | Value / Değer |
| --- | --- |
| CI-tested head / Test edilen aday | `f1f0ae6563af6484a311090f417dc76c0d5f6691` |
| CI-tested tree / Test edilen ağaç | `b003498f03d0d688b24e566f3556b15c03c5dee9` |
| Main merge / Main birleşimi | `56b74bc450a2cf2b2da0ab0202049e812e190136` |
| Verified merged tree / Doğrulanan birleşik ağaç | `b003498f03d0d688b24e566f3556b15c03c5dee9` |
| [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49928899018) | success |
| [Linux](https://github.com/TunahanDso/Hydronom/actions/runs/49928899018/job/153886881117) | 0 warnings, 0 errors; 32/32 smoke |
| [Windows](https://github.com/TunahanDso/Hydronom/actions/runs/49928899018/job/153886881171) | 0 warnings, 0 errors; 32/32 smoke |
| [HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/runs/49928899088) | Rust and .NET success |
| Web | success |

## Türkçe

[0038](0038-2026-12-17-simulation-sensor-provenance.md) kapsamında sim ölçüm kökeni, ham truth doğrulaması, UTC zaman sırası ve tek dünya revizyonu LiDAR regresyonları Linux ve Windows'ta geçti. Her iki logda `SMOKE_SUMMARY passed=32 failed=0 standalone=32` ve iki yeni PASS satırı doğrulandı. Merge öncesi main tabanı kontrol edildi; birleşim ağacı test edilen ağaçla birebir eşleşti.

Kabul yalnızca repository CI'sına ve sim tanısal hattına ilişkindir. Fiziksel araç/HIL, cross-sensor zaman eşlemesi, component-level freshness, güvenlik sertifikasyonu ve performans henüz doğrulanmadı. 0038'in sınırları geçerlidir. Sıradaki iş: sensör örnek kohortları, bileşen zaman otoritesi, sensör yaşam döngüsü ve yapılandırma doğrulaması.

## English

The simulated observation provenance, raw truth validation, ordered UTC timing and single-world-revision LiDAR regressions described in [0038](0038-2026-12-17-simulation-sensor-provenance.md) passed on Linux and Windows. Both job logs confirm `SMOKE_SUMMARY passed=32 failed=0 standalone=32` and both new regression PASS lines. The main base was checked before merging and the merged tree exactly equals the CI-tested tree.

Acceptance is limited to repository CI and diagnostic simulation sensing. Physical vehicle/HIL, cross-sensor time alignment, component-level freshness, safety certification and performance remain unverified. The boundaries documented in 0038 remain in force. Next: sample cohorts, component time authority, sensor lifecycle and configuration validation.
