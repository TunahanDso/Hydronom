# 0035 — Runtime task authority acceptance / Runtime görev otoritesi kabulü

2026-12-17 · [PR #19](https://github.com/TunahanDso/Hydronom/pull/19) · [0034](0034-2026-12-17-runtime-task-authority.md)

- Tested / Test `c69fd5b0f4b971d980340a8f78f34758b1d24195`
- Main merge / Birleşim `94b7dfb29bbae6ea1437fc208180314f4db6531d`
- Identical Git tree / Aynı Git ağacı `dde3790d417797ba340faa8da42c7a800d77f8ad`
- [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49922216691) · [HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/runs/49922217677)

## Türkçe

Windows ve Ubuntu tam Release çözüm derlemesi 0 hata/0 uyarı; iki işletim sisteminde `SMOKE_SUMMARY passed=32 failed=0 standalone=32`. Gerçek süreç mode-rejection ve canlı Gateway/Studio sözleşmesi, Ops web build ve HydRust Rust/C# kontratları başarılı. LifecycleSmokeTest, task kopyalama/waypoint revizyonu, aynı komutun tekrar atanması, eski algı/plan/output reddi, son gate'in eski task revision'ı nötrlemesi ve TCP üzerinden eksik koordinat/EStop reddini doğruladı. ScenarioSmokeTest, gecikmeli loader sırasında STOP ve ardından direct task atandığında eski senaryonun yeniden başlamaması durumunu doğruladı. PR birleşim ağacı CI ağacıyla birebir aynı.

**Sınır:** M01.04 devam ediyor. Yalnız Sim host kabul edildi. Core bağımsız mission-orchestration concurrency, senaryo judge/abort/recovery ve planner geometry freshness, sensor-specific coverage, ağ kimlik doğrulaması, kapsamlı task policy doğrulaması, HIL ve gerçek zaman henüz kabul edilmedi. Görev revizyonu fiziksel çıkış yetkisi değildir. Yerel test yapılmadı. Geri dönüş: PR #19 birleşimini geri al. Sıradaki: planner/dünya snapshot sahipliği ve upstream sensör kapsamı.

## English

Windows and Ubuntu full Release solution builds reported zero warnings/errors; each recorded `SMOKE_SUMMARY passed=32 failed=0 standalone=32`. Real process mode rejection, live Gateway/Studio contracts, Ops web and HydRust Rust/C# contracts passed. LifecycleSmokeTest verified detached task data, waypoint revision transitions, explicit identical replacement, stale perception/plan/output rejection, final gate neutralization on task mismatch and real TCP rejection of incomplete coordinates and EStop-blocked replacement. ScenarioSmokeTest verified that STOP during a delayed load prevents the old scenario from restarting or overwriting a direct replacement task. The merged Git tree exactly matches the tested tree.

**Limit:** M01.04 remains open; simulation host only. Independent concurrent Core mission orchestration, scenario judge/abort/recovery semantics, planning geometry freshness, sensor coverage, network authentication, comprehensive task policy validation, HIL and real-time behavior remain unaccepted. A task revision is not physical actuator permission. CI, not local tests. Rollback: revert PR #19 merge. Next: planner/world snapshot ownership and upstream sensor coverage.
