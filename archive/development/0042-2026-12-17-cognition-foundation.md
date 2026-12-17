# 0042 — Cognitive autonomy foundation / Bilişsel otonomi temeli

Date / Tarih: 2026-12-17 · M01.04 foundation checkpoint, C01 · implementation; CI acceptance separate.

## Türkçe

Külliyat ve Irmak'ın teknik incelemesindeki çok uzmanlı mimari, mevcut K01–K11 kararlarının devamı olarak [COGNITION.md](../../docs/architecture/COGNITION.md)'de somut C01–C10 kabul kapılarına bağlandı. SLM operatör arayüzü; JEPA, PINN, Neural ODE/LNN/CfC ve RL farklı araştırma sorumluluklarıdır. .NET/Rust sınırımız korundu; ONNX Runtime ve TorchSharp yalnız doğrulama koşullu adaylar.

Gerçek ilk enjeksiyon: simulation truth'tan oturum/araç/frame/state/task/world revizyonu ve gerçek capture zamanı korunarak iki model çalışır. Sabit hız ve bounded velocity regression aynı hedef zamanda değerlendirilir. Sonraki fizik örnekleri yalnız değerlendirme referansıdır; tam veya enterpole referans ayrı işaretli. Bilinmeyen uncertainty uydurulmaz. Üretim fake LLM istemcisi test fixture'ına taşındı; SLM gateway ortak text advisory denetiminden geçer ve insan onayı/uygulanabilirlik sınırı açıklanır.

Runtime kontrol döngüsü çıkarım beklemez; tek worker + tek kuyruk elemanı, kapasite kayıpları sayılır, epoch değişiminde fit silinir. `Runtime:Cognition:Enabled=false` ile kapatılabilir. Yalnız Sim; fiziksel aktüatör, model terfisi, gerçek öğrenilmiş neural artifact, canlı RL eğitimi ve HIL yok. Bounded regression deneyindeki ölçülebilir hata, neural model veya gerçek araç başarısı değildir. Asıl M01 sensor lifecycle/configuration ve external telemetry kanıtı bir sonraki iş olarak korunur.

## English

The supplied compendium and Irmak's technical paper are concretized in [COGNITION.md](../../docs/architecture/COGNITION.md) as C01–C10 gates extending K01–K11. SLM is operator advisory; JEPA, PINN, Neural ODE/LNN/CfC and RL have separate research responsibilities. C#/.NET and Rust boundaries remain; ONNX Runtime and TorchSharp are conditional candidates, not imported.

The first working injection binds real simulation truth to session/vehicle/frame/state/task/world revision and original sample time. Constant velocity and bounded data-fitted velocity regression are evaluated at the same horizon using later truth only as a labelled exact/interpolated reference. Unknown uncertainty is not fabricated. The fake LLM provider is test-only; the language-model gateway shares textual advisory validation and never confers execution permission.

Control never awaits inference. Single worker and one queued item, counted drops, epoch-reset fit. Opt-out: `Runtime:Cognition:Enabled=false`. Simulation shadow only; no physical output, promotion, trained neural artifact, live RL or HIL. Benchmark results do not imply neural-model or physical-vehicle performance. Resume M01 sensor lifecycle/configuration and external evidence projection next.
