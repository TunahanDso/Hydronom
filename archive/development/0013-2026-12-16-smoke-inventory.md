# 0013 — Warning cleanup and smoke acceptance inventory / Uyarı temizliği ve smoke kabul envanteri

2026-12-16

## English
The accepted prior full build reported four warnings. The ControlApp's advertised hold modifier did not exist in its command serialization: instead of silently sending a plain GoToPoint, reject unsupported modifiers, nonfinite and malformed coordinates. Unused private Gateway clone helpers had no callers in the surviving parser partials and were archived (both null assignment warnings removed). AI GroundStation smoke now uses its previously unused context for a mission-plan assertion, runs the fixture without network traffic and explicitly requires a Gateway snapshot in opt-in local mode. This does not validate a real LLM in CI.

The 34-project smoke inventory is checked against the tests tree. 31 standalone programs run with bounded per-process time and nonzero exit failure on both Windows and Linux; Studio runs against the real localhost Gateway separately. Physical serial RF and interactive TCP replay remain explicit separate prerequisites. Full Release builds treat warnings as errors. No external hardware is assumed. CI pending; individual failures will be recorded, never waived.

## Türkçe
Önceki kabul edilen tam derlemede dört uyarı vardı. ControlApp'in hold seçeneği komut sözleşmesinde yoktu: sessizce normal GoToPoint göndermek yerine desteklenmeyen değiştiriciler, sonsuz/NaN ve hatalı koordinatlar reddedilir. Sağ kalan parser partial dosyalarında çağrılmayan özel Gateway klon yardımcıları arşivlendi (iki null atama uyarısı da kaldırıldı). AI GroundStation smoke, kullanılmayan bağlamı görev planı sınamasında kullanır; test verisi modunda ağ erişimi yapmaz, isteğe bağlı yerel modda canlı Gateway snapshot gerektirir. CI gerçek bir LLM'i doğrulamıyor.

34 projelik envanter tests ağacıyla karşılaştırılır. 31 bağımsız program Windows ve Linux'ta süre sınırı ve çıkış kodu ile çalışır; Studio gerçek yerel Gateway ile ayrı çalışır. Fiziksel seri RF ve etkileşimli TCP replay ayrı ön koşullardır. Tam Release derlemesinde uyarılar hata sayılır. Donanım varmış gibi davranılmaz. CI bekleniyor; başarısızlıklar ayrı kaydedilecek, üstü örtülmeyecek.
