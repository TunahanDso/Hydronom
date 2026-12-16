# 0022 — Runtime execution-mode boundary / Runtime çalışma modu sınırı

2026-12-16 · Base / Temel: `dfe30abd7a04b12ee9fb157a0a4e9dc652039a02` · M01.04, M01.05, M01.07 (partial / kısmi)

## Türkçe

**Bulgu:** Program.Bootstrap Real, Hybrid ve bilinmeyen modları kabul ederken SyntheticPhysics dış pose yoksa moddan bağımsız yapay state üretebiliyordu. Program.cs içindeki Domain.VehicleState doğrudan external pose/physics ile güncelleniyor; Program.RuntimeTelemetry aynı state'ten Sim sensörleri ve ayrı fusion/state deposu üretiyor. Bu depo ana karar döngüsünün tek otoritesi değil; önceki CSharpPrimary etiketi fiziksel kabul kanıtı değildir.

**Karar:** Ana executable yalnız açıkça seçilmiş Sim modunda çalışır. Real, Hybrid, Replay, bilinmeyen ve eksik modlar kaynak oluşturmadan reddedilir; bağımsız replay araçları korunur. Fiziksel adaptör yokken yapay çalışma veya sessiz fallback yerine açık hata. Configs/simulation.json tek mod sahibi; çelişkili appsettings bölümü ve okunmayan Runtime:SimMode kaldırıldı. Dosya yükleme sırası ordinal; dış pose açık opt-in; synthetic integration sim koşuluna bağlı. Sim sensörlerinden çıkan diagnostic state Simulation authority mode kullanır; doğrudan PhysicsTruth yetkisi kapalı.

**Dosyalar:** Program.Bootstrap.cs, Program.SyntheticPhysics.cs, Program.RuntimeTelemetry.cs, appsettings.json, Configs/runtime.json, Configs/simulation.json, scripts/check-runtime-mode.ps1, foundation.yml, README ve arşiv.

**Test:** Yerel SDK yok; build/işlem testi yerelde çalıştırılmadı. Windows/Linux Release -warnaserror ve `pwsh -File scripts/check-runtime-mode.ps1`, smoke suite, Gateway, HydRust CI kabulü bekliyor. Test gerçek build executable'ını izole config kopyasıyla çalıştırıp altı ret durumunda çıkış kodu 1, guard mesajı ve erken ret bekler. Varsayılan Sim ve dış pose opt-in denetlenir. Başarılı Sim açılışı, gerçek süreç sinyali ve donanım testi bu kapsamda değil.

**Kalan:** Ana state doğrudan yazım, TCP obstacle ve pose kaynakları, sim truth, diagnostic state, gerçek/sim/replay saat ve frame sözleşmeleri denetlenecek. Opt-in TCP fiziksel kaynak kabulü değildir. StateAuthorityManager'da ham aday sanitization, kimlik ve zaman kontrolleri sonraki iş. Hiçbir M01 maddesi kapatılmadı. Geri dönüş bu commit'i revert etmektir; eski davranış fiziksel kabul sağlamaz.

## English

**Finding:** The executable accepted Real/Hybrid/unknown modes without an accepted physical adapter; synthetic integration could run outside simulation. The main Domain.VehicleState is directly updated by external pose and physics, while a separate diagnostic estimator derives simulated sensor samples and maintains its own state store. Its former CSharpPrimary label is not physical acceptance evidence.

**Decision:** Explicit Sim is the only supported main executable mode; reject Real, Hybrid, Replay, misspelled and missing selections before resource creation. Preserve independent replay tools. Use one simulation configuration owner, remove the obsolete Runtime:SimMode and contradictory appsettings section, deterministically order config files, opt into external pose, and gate integration by simulation mode. Diagnostic simulated-sensor estimates use Simulation authority mode without direct PhysicsTruth authority.

**Validation:** Local SDK unavailable; no local build or execution claimed. CI must pass Windows/Linux Release -warnaserror, the real executable mode rejection check (scripts/check-runtime-mode.ps1; six rejected cases and default config), smoke inventory, Gateway and HydRust. The test uses isolated copied output and requires exit code 1 and explicit guard diagnostics. Successful Sim startup, process signal behavior and hardware are not covered.

**Next/risk/rollback:** Main-loop and diagnostic state authority, TCP pose/obstacle provenance, simulation truth, frame/time contracts and raw candidate validation remain open. Opt-in TCP data is not accepted physical observations. No M01 item is closed. Revert this commit for rollback; previous permissive modes are not physical acceptance.
