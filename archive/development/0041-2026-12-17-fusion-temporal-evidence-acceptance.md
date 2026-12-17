# 0041 — Fusion temporal evidence acceptance / Füzyon zaman kanıtı kabulü

Date / Tarih: 2026-12-17 · M01.04 · [PR #22](https://github.com/TunahanDso/Hydronom/pull/22)

| Evidence / Kanıt | Value / Değer |
| --- | --- |
| CI-tested head / Test edilen aday | `6794e8c693e731596771a62c0b4e9307f84887b7` |
| CI-tested tree / Test edilen ağaç | `ae7c5ccc2813b55988068ebda6f927505b095605` |
| Main merge / Main birleşimi | `917bd07ddb009e6a1c35e9c9c3dd0821ae053c9c` |
| Verified merged tree / Doğrulanan birleşik ağaç | `ae7c5ccc2813b55988068ebda6f927505b095605` |
| [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49942252571) | success |
| [Linux](https://github.com/TunahanDso/Hydronom/actions/runs/49942252571/job/153933007015) | 0 warnings, 0 errors; 32/32 smoke |
| [Windows](https://github.com/TunahanDso/Hydronom/actions/runs/49942252571/job/153933007024) | 0 warnings, 0 errors; 32/32 smoke |
| [HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/runs/49942252489) | Rust and .NET success |
| Web | success |

## Türkçe

[0040](0040-2026-12-17-fusion-temporal-evidence.md) kapsamındaki füzyon kohortu, kaynak sınıfı ayrımı, bileşen süre aşımı, dikey hızın gerçek capture zamanları, gerileyen tarihçe ve en eski bileşenin authority yaş kontrolü iki platformda başarıyla doğrulandı. Tanısal store ve state telemetry özgün ölçüm zaman/kimliğini taşıyor. Her iki CI logunda `SMOKE_SUMMARY passed=32 failed=0 standalone=32`, sıfır derleme uyarısı/hatası ve yeni PASS satırları doğrulandı. Main tabanı merge öncesinde kontrol edildi; birleştirilen ağaç test edilen ağaçla birebir eşleşti.

Kabul yalnızca repository CI ve tanısal füzyon hattıyla sınırlıdır. 0040'taki varsayılan 250 ms skew, opsiyonel eski candidate uyumluluğu, unavailable sayısal placeholder'lar ve fiziksel/HIL sınırları geçerlidir. Sıradaki iş: sensör yaşam döngüsü, yapılandırma doğrulaması ve dış telemetry bileşen projeksiyonu.

## English

Both platforms passed the cohort, source-domain isolation, component expiry, vertical derivative capture-time, monotonic history and oldest-component authority regressions in [0040](0040-2026-12-17-fusion-temporal-evidence.md). The diagnostic store and state telemetry retained measurement identity/time. Both CI logs confirmed `SMOKE_SUMMARY passed=32 failed=0 standalone=32`, zero compiler warnings/errors and the new regression PASS lines. The main base was checked before merging and the merged tree exactly matched the CI-tested tree.

Acceptance is limited to repository CI and diagnostic fusion. The 250 ms default skew, optional legacy candidate compatibility, unavailable numeric placeholders and physical/HIL limitations in 0040 remain applicable. Next: sensor lifecycle, configuration validation and external component telemetry projection.
