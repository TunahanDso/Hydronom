# 0023 — Runtime mode boundary acceptance / Çalışma modu sınırı kabulü

2026-12-16 · PR [#13](https://github.com/TunahanDso/Hydronom/pull/13)
- Tested commit / Test edilen commit: `eb2808dea7cfb46756734b1aea8418e5f16544c0`
- Main merge / Main birleşimi: `23a803ac733cf0e87633a009a6819380bed591fe`
- Verified identical Git tree / Doğrulanan aynı Git ağacı: `edee7ff7c9ec95eb00827d3f37caa7937b5e5dc3`

## Türkçe

[0022 uygulaması](0022-2026-12-16-runtime-mode-boundary.md) kabul edildi. Foundation ve HydRust pull_request koşuları tamamlandı, sonuç success. Ubuntu ve Windows job loglarında 0 warning, 0 error ve SMOKE_SUMMARY passed=32 failed=0 standalone=32 görüldü. Gerçek executable mod testi iki işletim sisteminde geçti: Real, Hybrid, Replay, yazım hatası, boş ve eksik seçimin reddi; varsayılan açık Sim ve external pose opt-in config kontrolü. Gateway/Studio canlı yerel sözleşmesi, Ops web npm ci/build ve HydRust Rust host + ARMv7-R cross-check, C# HR/1 ve Runtime Release geçti.

**Kanıt:** [Foundation and Studio run 49859485407](https://github.com/TunahanDso/Hydronom/actions/runs/49859485407), [HydRust contracts run 49859485559](https://github.com/TunahanDso/Hydronom/actions/runs/49859485559). PR merge ağacı test edilen ağaçla birebir eşleşiyor.

**Sınır:** Bu kabul yalnız yazılım ve mod ret davranışı içindir. Başarılı Sim açılış süreci, gerçek süreç sinyali, fiziksel sensör/actuator ve HIL kabulü yoktur. M01.04/.05/.07 açık; sonraki çalışma ham state authority aday doğrulaması ve kaynak kökeni. Geri dönüş 0022 kod değişikliklerini revert etmek; önceki permissive modlar fiziksel kabul değildir.

## English

The implementation in [0022](0022-2026-12-16-runtime-mode-boundary.md) passed required PR workflows. Ubuntu and Windows job logs each recorded zero warnings/errors, 32/32 standalone smoke checks, actual executable mode rejection (six cases, explicit Sim and external pose opt-in defaults) and live Gateway/Studio contract checks. Web npm ci/build and HydRust host tests, ARMv7-R cross-check, C# HR/1 and Runtime Release passed. The merged tree is identical to the tested tree.

Evidence: [Foundation](https://github.com/TunahanDso/Hydronom/actions/runs/49859485407) and [HydRust](https://github.com/TunahanDso/Hydronom/actions/runs/49859485559). No complete M01 item, physical I/O, HIL, successful Sim process startup or process signal acceptance is claimed. Next: raw state candidate validation, source provenance and main-loop authority. Rollback by reverting 0022; previous mode permissiveness is not physical acceptance.
