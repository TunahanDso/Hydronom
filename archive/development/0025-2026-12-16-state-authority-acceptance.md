# 0025 — State authority acceptance / Durum doğrulama kabulü

2026-12-16 · [PR #14](https://github.com/TunahanDso/Hydronom/pull/14) · [0024](0024-2026-12-16-state-authority.md)

- Test / Tested commit `bfe72577bf0cb2ba86fcf109bb960c61f9301749`
- Main `938f6db2af1a4d78d49ebab3d1ce202c8a48143e`
- Ortak Git ağacı / Identical Git tree `39984030f6324aa137ec86888792f7bf6d629632`
- [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49899325974) · [HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/runs/49899326028)

## Türkçe

Windows ve Ubuntu Release derlemesi her sistemde sıfır hata ve uyarıyla geçti. Her iki sistemde 32/32 bağımsız smoke testi, Runtime mod reddi ve canlı Gateway sözleşmesi geçti. PipelineSmokeTest aynı zaman damgalı 64 denemede tek kabul ve 63 ret doğruladı. Web ve HydRust başarılı. Doğrudan Apply çağrıları Submit'e taşınmalı. M01.04 açık. Ana karar döngüsü, sensörlerin ön işlemesi ve donanım bu kabulün dışında. Geri dönüş için PR #14 birleşimini geri al.

## English

Windows and Ubuntu Release builds each passed with zero warnings and errors. Both completed 32/32 standalone smoke tests, Runtime mode rejection and live Gateway checks. PipelineSmokeTest confirmed one commit and 63 rejections for 64 submissions at one timestamp. Web and HydRust passed. Migrate direct Apply callers to Submit. M01.04 remains open for main-loop provenance and upstream normalization. Hardware was outside scope. Revert the PR #14 merge for rollback.
