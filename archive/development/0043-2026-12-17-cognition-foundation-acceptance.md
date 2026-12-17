# 0043 — Cognitive autonomy foundation acceptance / Bilişsel otonomi temeli kabulü

Date / Tarih: 2026-12-17 · M01.04 / C01 · accepted.

- Implementation / Uygulama: [0042](0042-2026-12-17-cognition-foundation.md).
- PR: [#23](https://github.com/TunahanDso/Hydronom/pull/23).
- Tested commit / Test edilen commit: `112a93adbb637b6d3d29bce62fc980a4ce6392f6`.
- Tested tree / Test edilen ağaç: `bc12b1c480b7756f84d3b6f763e09d9f350ffc13`.
- Merge commit / Birleştirme commit'i: `983d5443efc2ba0a233b0864454648927389ec6b`.
- Merge tree verified identical / Birleştirme ağacı birebir aynı: `bc12b1c480b7756f84d3b6f763e09d9f350ffc13`.
- [Foundation and Studio CI](https://github.com/TunahanDso/Hydronom/actions/runs/49945339274) — success.
- [HydRust contracts CI](https://github.com/TunahanDso/Hydronom/actions/runs/49945339243) — success.

| Verification / Doğrulama | Result / Sonuç |
|---|---|
| Linux .NET build | 0 warnings / 0 errors |
| Windows .NET build | 0 warnings / 0 errors |
| Linux standalone smoke inventory | 32/32 |
| Windows standalone smoke inventory | 32/32 |
| Actual Sim Runtime, AI language provider disabled, Linux and Windows | PASS / PASS |
| Studio web | PASS |
| HydRust Rust and .NET contracts | PASS / PASS |

## Türkçe

Gerçek Sim Runtime süreci LLM kapalıyken her iki işletim sisteminde eşlenmiş hareket tahmini değerlendirdi. CI heartbeat görüntüsünde Linux 32, Windows 29 işlenmiş ölçüm; her iki durumda 2 eşlenmiş değerlendirme, 0 queue drop/reject ve worker failure yok. Bu gözlemler sınırlı CI senaryosuna aittir; her yük koşuluna ilişkin garanti değildir. Her iki tahminin hata çıktısının sıfır olduğu simülasyon örneği, öğrenilmiş model üstünlüğü kanıtı değildir.

Ayrı analitik smoke vakası sabit ivme altında 0.5 s ufukta sabit hız referansında 0.25 m hata ve regresyon tahmininde tolerans içinde sıfır hata bekler; test her iki işletim sisteminde geçti. Zaman/epoch ayrımı, bounded enterpolasyon, stale/duplicate reddi, external pose dışlama, non-authoritative injection ve operatör onayı sınırı da test edildi.

C01 kabul edildi; gerçek fiziksel araç, HIL, neural artifact doğrulaması, kalibre uncertainty, deterministik WCET, öğrenilmiş kontrol/residual veya RL yetkisi kabul edilmiş değildir. Model identity sözleşmesi hash alanı biçimini denetler; artifact doğrulaması sonraki C03 kapısıdır. Sıradaki M01 işi sensor lifecycle/configuration ve external component telemetry projeksiyonudur. C02–C10, [mimari kapılar](../../docs/architecture/COGNITION.md) doğrultusunda M02/M05/M06/M09'a bağlanır.

## English

With its language-model provider disabled, the actual simulation Runtime produced paired motion forecast evaluations on both operating systems. CI heartbeat samples show 32 processed observations on Linux and 29 on Windows, two paired evaluations each, no reported queue drop or rejection, and no worker failure. These observations are limited to the CI scenario. The zero-error simulation snapshot for both predictors is not evidence of learned-model superiority.

A separate analytical constant-acceleration smoke case expects a 0.25 m constant-velocity reference error over a 0.5 s horizon and a regression forecast error within tolerance of zero. Both platforms passed. Epoch/time isolation, bounded interpolation, stale/duplicate rejection, external-pose exclusion, non-authoritative injection and operator approval boundaries were exercised.

C01 accepted. No physical vehicle, HIL, trained neural artifact verification, calibrated uncertainty, deterministic WCET, learned residual/control or RL authority is accepted here. Model identity checks digest field shape, not artifact authenticity; C03 owns artifact verification. Resume M01 sensor lifecycle/configuration and external component telemetry projection. C02–C10 remain gated by the [architecture](../../docs/architecture/COGNITION.md) and M02/M05/M06/M09.
