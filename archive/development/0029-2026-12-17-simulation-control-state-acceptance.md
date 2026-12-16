# 0029 — Simulation control state acceptance / Simülasyon kontrol durumu kabulü

2026-12-17 · [PR #16](https://github.com/TunahanDso/Hydronom/pull/16) · [0028](0028-2026-12-17-simulation-control-state.md)

- Tested / Test `690ccb3d95074a204f94b6d2607ab747dfffd61a`
- Main merge / Birleşim `2a65f24c0b91a6619c8c3da1cd62b3a7d54b83ee`
- Identical Git tree / Aynı Git ağacı `d9f7c4d60c0743cea6083e4feb8c35d0c207285c`
- [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49906638882) · [HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/runs/49906638762)
- Initial failed build / İlk başarısız derleme: [Foundation](https://github.com/TunahanDso/Hydronom/actions/runs/49906361946) · [HydRust](https://github.com/TunahanDso/Hydronom/actions/runs/49906361986). A scenario world-object partial class still referenced the removed default identity; fixed to use the common identity constant and reran both workflows.

## Türkçe

Windows ve Ubuntu Release derlemeleri 0 hata, 0 uyarı; her iki sistemde 32/32 bağımsız smoke testi (yeni durum sahibi regresyonu dahil), mod ret testi ve canlı Gateway/Studio sözleşme kontrolleri başarılı. Web ve HydRust (Rust ve C#) başarılı. Başlangıç durumundan hareket üretilmemesi, yalnız sentetik fizik adımının tanısal gerçek veriye dönüşmesi, kaynak/örnek zamanı/revizyonun korunması, geçersiz ve tekrar eden dış adayların reddi, eski örneğin simülasyon yeniden başladıktan sonra yetki kazanamaması ve araç kimliği önceliği regresyonla korundu.

M01.04 ve M01.07 açık. Simülasyon kontrol durumu ve tanısal kestirim ayrı anlamlara ve sahiplere sahiptir. Revizyon süreç içidir; kaynak geçişinde Gateway'in örnek zamanı sıralaması nedeniyle hareket geçici olarak reddedilebilir. Dış poz etkin olduğunda tanı verisi ilerletilmiyor. Fiziksel kontrol, donanım/HIL, kaynaklar arası zaman senkronizasyonu ve uçtan uca canlı dış poz geçişi doğrulanmadı. Yerel test çalıştırılmadı; kanıt CI'dan. Geri dönüş: PR #16 birleşimini geri al.

Sonraki görev: scheduler–limiter–actuator girişlerinin yetki, geçerlilik ve zaman sınırları.

## English

Both Windows and Ubuntu Release builds returned zero errors and warnings. Each passed 32/32 standalone smoke tests, including new state ownership regression, mode rejection and live Gateway/Studio contract checks. Web and HydRust Rust/C# passed. The regression covers omission of initial movement, simulation truth isolation, committed source/sample time/revision, rejected external candidates, cached-pose replay prevention after physics resumes, and vehicle identity precedence.

M01.04 and M01.07 remain open. Simulation control state and diagnostic estimation have separate owners and semantics. Revisions are process-local; Gateway sample-time ordering can temporarily reject movement across source transitions. Diagnostics do not advance while external pose is active. Physical control, hardware/HIL, cross-source clock synchronization and end-to-end external-pose transitions are not verified. Tests ran in CI, not locally. Roll back by reverting the PR #16 merge.

Next: scheduler–limiter–actuator authority, input validity and timing boundaries.
