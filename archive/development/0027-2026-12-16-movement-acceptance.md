# 0027 — Movement acceptance / Hareket kaynağı kabulü

2026-12-16 · [PR #15](https://github.com/TunahanDso/Hydronom/pull/15) · [0026](0026-2026-12-16-movement-provenance.md)

- Tested / Test `ef71329c855ca334b927fe5efa418993752a4c71`
- Main `9964511c53200e698c4a545572255b5180bc4c71`
- Identical Git tree / Aynı Git ağacı `3229cf04fc6fff6e804ffdb37249d9d9bd82e721`
- [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49900576214) · [HydRust](https://github.com/TunahanDso/Hydronom/actions/runs/49900576202)

## Türkçe

Windows ve Ubuntu Release derlemelerinde sıfır hata ve uyarı. Her iki sistemde 32/32 bağımsız test, Runtime mod reddi ve canlı Gateway sözleşmesi geçti. Web ve HydRust başarılı. Üretici ve Gateway ayrı test edildi. Gateway kaynağı korudu, aynı veya eski zamanlı örnekler son hareketi yenilemedi ve eksik mesajlar geçerli sayılmadı.

M01.04 açık. Saatlerin uyumu gerekir. Dış pose ile fizik arasındaki geçişin uçtan uca TCP testi, kontrol ve tanı amaçlı füzyonun ortak durum yetkisi ve donanım doğrulaması kapsam dışında. Geri dönüş PR #15 birleşimini geri alır.

## English

Windows and Ubuntu Release builds reported zero warnings and errors. Each passed 32/32 standalone tests, mode rejection and live Gateway checks. Web and HydRust passed. Separate producer and ingress tests verified source labels, rejection of malformed observations and protection against repeated or older movement updates.

M01.04 remains open. Aligned clocks are required. End-to-end TCP transitions between external pose and physics, shared authority across control and diagnostics, and hardware remain unverified. Revert the PR #15 merge for rollback.
