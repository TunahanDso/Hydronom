# 0024 — State authority / Durum doğrulaması

2026-12-16 · M01.04 · Base / Temel `88a221e4efee6341766af76c07021afa54eafa76`

## Türkçe

StateAuthorityManager ham sayıları, güven aralığını, kimliği, iç ve dış referans çerçevesini ve UTC zamanını denetler. Normalizasyon geçersiz değerleri gizleyebiliyordu. İlk edinimde başlangıç kaydının zamanı ölçümü engellemez. Sonrasında zaman kesin artar. Gelecek zamanlar reddedilir. Replay ve simülasyon kaynakları hem uygun modu hem açık izni gerektirir. StateUpdateValidator ham eksik alanları görür.

VehicleStateStore ve StateUpdatePipeline değerlendirme ve yazmayı depo kilidi altında birleştirir. Ayrı kilitler aynı duruma dayanan iki kabul üretebiliyordu. Doğrudan Apply API'si kaldırıldı. Dış çağrılar Submit kullanmalı. PipelineSmokeTest bozuk girişleri, kaynak sınırlarını ve iki kanaldan 64 eşzamanlı denemeyi sınar.

CI bekleniyor. Ana karar döngüsü ve önceden normalize edilmiş sensör verileri kapsam dışında. Donanım testi yok. Sonraki denetim kontrol ve telemetri kökeni. Geri dönüş için bu değişikliği geri al.

## English

StateAuthorityManager checks raw finite values, overflow, confidence, identity, frame consistency and UTC timestamps. Initial acquisition ignores the placeholder clock. Subsequent samples must advance strictly and cannot be future dated. Replay and simulation sources require mode and allowlist permission. StateUpdateValidator now sees raw missing fields.

VehicleStateStore serializes evaluation and commit across StateUpdatePipeline instances. Separate locks allowed two decisions on one previous state. External callers must migrate from Apply to Submit. PipelineSmokeTest covers malformed data, source restrictions and 64 submissions across two pipelines.

CI pending. Run `dotnet build Hydronom.sln -c Release -warnaserror` and `pwsh -File scripts/run-smoke-suite.ps1`. Upstream normalization, the main control loop and hardware remain outside coverage. Audit control and telemetry provenance next. Revert this change for rollback.
