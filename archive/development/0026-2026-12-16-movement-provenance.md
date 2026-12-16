# 0026 — Movement provenance / Hareket kaynağı

2026-12-16 · M01.04 · Base / Temel `743259245d8bf99b52abd8c25bd775e2b4b4d8cc`

## Türkçe

Program.cs ana döngüsünde dış XY ve yön ya da sentetik fizik hareketi günceller. Program.RuntimeTelemetry ayrı bir tanı amaçlı füzyon deposu besler. Sağlık özeti hareketi değiştirmez. Program.OpsTelemetry artık güncelleme yoksa hareket yayımlamaz. Sim modunda poseSource, SyntheticPhysics veya ExternalXYHeading olur. Dış kaynak yalnız yatay konum ve yönü sağlar. timestampUtc örnek zamanıdır, publishedUtc yayın zamanıdır. Tekrar okunan örnek hız hesabını yenilemez. TCP FusedState için pozitif Unix saniyesi t ve FusedFrame için UTC timestampUtc gerekir. Eksik saat yerine sunucu saati koymak eski veriyi yeni gösterebiliyordu.

Gateway hareket eşleyicisi kimlik, zaman ve sonlu sayısal XYZ ve yön bekler. Etiketsiz tam mesaj Unknown kalır. Fields içinde runtime.executionMode ve runtime.poseSource korunur. Aynı aracın eşit veya geri giden zamanı son hareketi yenilemez. Bağlantı sayacı geçerli tekrarları sayabilir. Saatler eşzamanlı olmalıdır. Etiket kimlik doğrulaması sağlamaz.

## English

The main loop reports the last pose writer in Sim. SyntheticPhysics identifies integration and ExternalXYHeading identifies external horizontal position and heading with retained simulated components. No movement is emitted without either update. Source time survives cached reads. Publication time is separate. TCP inputs need positive Unix seconds t for FusedState or UTC timestampUtc for FusedFrame. Missing times previously acquired server time.

Gateway requires vehicle identity, timestamp and finite numeric XYZ and heading. Complete legacy frames remain Unknown. The store ignores non-advancing same-vehicle movement, while valid repeated traffic can still count as ingress. This assumes aligned clocks. Tags are declarations only. Diagnostic fusion remains separate from control. No hardware or full transport authentication claim.

## Verification / Doğrulama

CI pending / CI bekleniyor. `dotnet build Hydronom.sln -c Release -warnaserror` · `pwsh -File scripts/run-smoke-suite.ps1`. OpsVehicleProfileTelemetrySmokeTest checks producer serialization and suppression. RuntimeSummaryIngressSmokeTest checks mapping, invalid frames and repeated observations. Next / Sonraki iş — control and fusion state ownership / kontrol ve füzyon durum sahipliği. Rollback / Geri dönüş — revert this change / değişikliği geri al.
