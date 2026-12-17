# 0040 — Fusion cohorts and component time authority / Füzyon kohortları ve bileşen zaman otoritesi

Date / Tarih: 2026-12-17 · M01.04 · Implementation / Uygulama (CI acceptance separate / CI kabulü ayrı)

## Türkçe

- GPS/IMU ve CDSE ortak deterministik örnek seçimi kullanır. Ham payload, tür, kimlik, örnek yaşı, confidence ve provenance doğrulanır; aynı sample ID tekrarları reddedilir. Tanısal ret sayısı kullanılmayan tüm girdileri kapsar.
- Fizik kaynaklı örnek varsa en yeni truth kare/trace kohortu seçilir. Farklı truth trace veya zamandaki örnekler ve prosedürel/physical/replay/external kaynaklar aynı kohorta girmez. Truth etiketi provenance olmadan kabul edilmez. Truth dışı aynı kaynak sınıfında varsayılan 250 ms azami capture farkı uygulanır (`Runtime:TelemetrySummary:MaxInterSampleSkewMs`, MaxSampleAgeMs ile daha dar sınır geçerli); bu bir saat senkronizasyon algoritması değildir.
- X/Y, Z, yaw, roll, pitch, yatay/dikey hız ve açısal hız ayrı measured/derived/held/unavailable kanıtı taşır. Tutulan verinin özgün sample ID ve capture zamanı değişmez; max örnek yaşı geçince unavailable olur. GPS kursundan yaw türetilmiş, eksik hız/attitude sıfırı unavailable olarak etiketlidir.
- Dikey hız yalnızca aynı sensörden iki farklı geçerli Z capture'ının gerçek zaman farkıyla türetilir. Kaynak değişimi, araç/frame değişimi ve geriye giden tarihçe taşınmaz. FusedState → candidate → authority → diagnostic store → state telemetry sözleşmesinde kanıt korunur. Authority varsa kanıtın geçerliliğini ve en eski bileşen yaşını denetler.
- Simülasyon kontrol otoritesi değişmedi. Degraded diagnostic candidate policy davranışı korundu; unavailable alanların sayısal sıfırı ölçüm/dead-reckoning değildir. Mevcut eski candidate üreticileriyle uyumluluk için evidence opsiyoneldir; iki aktif estimator her zaman üretir. Dış Gateway/Studio component alanları, fiziksel saat senkronizasyonu, gerçek EKF/UKF ve HIL kapsam dışıdır.

## English

- Shared deterministic cohort selection validates raw kind/payload, identity, age, confidence and provenance, rejects duplicate sample identities and counts all unused inputs.
- Prefer the newest physics truth frame/trace cohort when available. Different truth timestamps or trace IDs, procedural simulation, physical, replay and external domains cannot mix. A physics-truth source label requires provenance. Non-truth observations within one domain have a configurable 250 ms default capture skew limit (further bounded by maximum sample age); this is not clock synchronization.
- Eight component groups distinguish measured, derived, held and unavailable values. Held evidence retains original sample identity/capture time and expires at maximum sample age. GPS-course yaw is derived; missing velocity/attitude placeholders are unavailable.
- Vertical derivative requires two actual captures from the same sensor and uses their own elapsed time. History does not cross vehicle/frame/domain and cannot regress. Typed evidence is preserved across fused state, candidate, authority, diagnostic store and state telemetry. Authority validates present evidence and oldest component age.
- Simulation control ownership remains unchanged. Existing degraded diagnostic policy behavior remains; unavailable numerical zeros are not measurements or dead reckoning. Evidence is optional for legacy non-fusion candidate producers, always present for the two active estimators. External Gateway/Studio component projection, physical clock synchronization, EKF/UKF and HIL remain outstanding.
