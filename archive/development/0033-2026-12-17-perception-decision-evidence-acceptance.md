# 0033 — Perception-to-decision acceptance / Algıdan karara kabul

2026-12-17 · [PR #18](https://github.com/TunahanDso/Hydronom/pull/18) · [0032](0032-2026-12-17-perception-decision-evidence.md)

- Tested / Test `76d22f34dd726521c6a22e4c04528e45d741efa2`
- Main merge / Birleşim `0f02d0056108894e90b320c6a723626ab61d90b4`
- Identical Git tree / Aynı Git ağacı `cf0b6f5966b43e51dbb91624dc9ac262b172f9d6`
- [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49919921669) · [HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/runs/49919921679)

## Türkçe

Windows ve Ubuntu Release tam çözüm derlemeleri 0 hata/0 uyarı. İki platformda 32/32 bağımsız smoke, gerçek süreç mod-reddi ve canlı Gateway/Studio sözleşme kontrolleri başarılı. Web ve HydRust Rust/C# başarılı. LifecycleSmokeTest: ham planar TCP frame doğrulaması, eksik koleksiyon/koordinat/negatif yarıçap reddi, gerçek TCP kaynağında duplicate/older örneklerin engellenmesi, tazelik kaybı ve toparlanma, gerçek Runtime builder'da dış gözlem kaybında world-only fallback reddi, kaynak türü ve timestamp uyumu, geçersiz insight/intent ve eski kanıtın yeni karar ile yenilenememesi geçti. Birleştirilen kod Git tree'si test edilen kod ile aynıdır.

M01.04 açık. Sim-only planar yol; dış göndericiler açık engel gözlemi, örnek zamanı ve pozisyon/heading sağlamalıdır. İlk kabul edilmiş dış gözlemden sonra otomatik model-only fallback yapılmaz; yeni geçerli dış gözlem yeniden yetki sağlayabilir. Manuel kontrol kendi state/lease sınırında kalır. Sensor-specific coverage, 3B fusion, frame dönüşümleri, görev/command otoritesi, fiziksel HIL ve algoritmik performans doğrulanmadı; yerel test yapılmadı. Geri dönüş PR #18 birleşimini geri alır. Sonraki iş görev/command otoritesi.

## English

Both Windows and Ubuntu Release solution builds reported zero warnings and errors; each passed 32/32 standalone smoke tests, real process mode rejection and live Gateway/Studio contracts. Web and HydRust Rust/C# passed. LifecycleSmokeTest covered raw planar frame rejection, missing observations/coordinates/negative radius, real TCP ordering, expiry and recovery, actual Runtime builder's no-silent-fallback boundary, source/sample matching, invalid insights/intents and prevention of renewing old evidence through new computation. Merge tree is identical to tested tree.

M01.04 remains open. Sim-only planar path; external producers must supply explicit obstacle observations, sample time and pose/heading. After the first accepted external observation, automatic world-only fallback is not allowed; a new valid sample can restore perception. Manual remains under its own state/lease gate. Sensor coverage, 3D fusion, frame transforms, task/command authority, hardware/HIL and algorithmic performance remain unverified; tests ran in CI, not locally. Revert PR #18 merge for rollback. Next: task/command authority.
