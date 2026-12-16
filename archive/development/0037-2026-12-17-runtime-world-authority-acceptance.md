# 0037 — World and planning authority acceptance / Dünya ve planlama otoritesi kabulü

2026-12-17 · [PR #20](https://github.com/TunahanDso/Hydronom/pull/20) · [0036](0036-2026-12-17-runtime-world-authority.md)

- Tested / Test `6e41494a3c7cce69c29f7f979d07bdd208384a10`
- Main merge / Birleşim `8a03258e06414c4ddee2c6931ba2aea44a21b7fd`
- Identical Git tree / Aynı Git ağacı `9ad1602a1a843507a00c269dab0116723c514a15`
- [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49926072015) · [HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/runs/49926072054)

## Türkçe

Windows ve Ubuntu tam Release çözüm derlemesi 0 hata/0 uyarı; her ikisinde `SMOKE_SUMMARY passed=32 failed=0 standalone=32`. Gerçek süreç çalışma modu reddi, canlı Gateway/Studio, Ops web ve HydRust Rust/C# kontrolleri geçti. Repository guard 948 aktif takip edilen yol ile başarılı. LifecycleSmokeTest atomik batch hazırlama/yayınlama, geçersiz batch reddi, dış mutable tag izolasyonu, aynı içerik tekrarında sabit revizyon, eski capture'ın korunması, plan/geometri ve diagnostiklerin aynı world revision'ı kullanması, stale/mismatch plan ve aktüatör world revision geçişinde nötrleme koşullarını doğruladı. Birleşim Git tree'si CI ağacıyla aynıdır.

**Sınır:** M01.04 açık. Yalnız sim host; fiziksel I/O, HIL, gerçek zaman garantisi, algoritmik parkur performansı, çok kaynaklı dünya füzyonu ve sensör backend kapsamı kabul edilmedi. Geçerli plan yoksa otomatik intent üretmeme kararı bilinçlidir; manuel yol kendi state/lease sınırındadır. Dünya modelinin tam scenario replacement semantiği tek dünya yazarı varsayımıdır. Plan dış obstacle stream'i doğrudan tüketmez. LiDAR backend bir scan boyunca farklı ray'lerde canlı dünyayı tekrar okuyabiliyor: sıradaki iş tek scan capture ve upstream ölçüm kökeni. Yerel test yapılmadı; CI doğrulandı. Geri dönüş PR #20 birleşimini geri alır.

## English

Both Windows and Ubuntu full Release solution builds had zero warnings and errors; each recorded `SMOKE_SUMMARY passed=32 failed=0 standalone=32`. Real process mode rejection, live Gateway/Studio, Ops web and HydRust Rust/C# passed. Repository guard passed with 948 active tracked paths. LifecycleSmokeTest covered atomic batch preparation/publication, invalid batch rejection, detached mutable tags, unchanged content revision, capture retention, shared world revision across planner/geometry/diagnostics, stale/mismatched planning rejection and actuator neutralization across world revisions. Merge tree exactly matches the CI-tested tree.

**Limit:** M01.04 remains open. Simulation host only; physical I/O, HIL, real-time guarantees, scenario performance, multisource world fusion and sensor backend coverage remain unaccepted. No valid plan means no automatic intent; manual remains under its own state/lease conditions. Full scenario replacement assumes a single simulation world writer. Planning does not directly consume external obstacles. The LiDAR backend currently rereads live world per beam; next: single-capture scan and upstream observation provenance. CI, not local tests. Rollback: revert PR #20 merge.
