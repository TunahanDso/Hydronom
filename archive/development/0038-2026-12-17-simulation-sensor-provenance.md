# 0038 — Simulation sensor observation authority / Simülasyon sensör ölçüm otoritesi

Date / Tarih: 2026-12-17 · M01.04 · Implementation / Uygulama (CI acceptance recorded separately / CI kabulü ayrı kaydedilir)

## Türkçe

- Fizik truth sağlayıcısı geçersiz, gelecekteki, tekrarlanan ve geriye giden zamanlı ham durumları kabul etmez. Ret, son geçerli kaydı değiştirmez.
- Fizik sağlayıcısına bağlı sim GPS/IMU/depth, sağlayıcı kaybında veya 2 saniyeden eski durumda prosedürel veriye dönmez. Başarısız okuma geçersiz ve boş payload taşır. Sağlayıcısız bağımsız prosedürel smoke-test modu ayrı kaynak etiketiyle korunur.
- Ölçümler truth'un kaynak zamanını, araç/çerçeve/trace kimliğini korur; capture, receive, publish UTC sırası doğrulanır. Füzyon geçersiz, eski, gelecekte yayımlanan veya başka araç/çerçeveye ait provenance içeren girdiyi reddeder.
- LiDAR fizik konumu ve tek, değişmez dünya revizyonunu kullanır; dünya yakalama ve güncelleme zamanları fizik örnek zamanından ayrıdır. Eksik dünya boş/temiz tarama anlamına gelmez. Her beam için yeniden dünya kopyalama yoktur. Noktalar map, bearing sensör frame'indedir. Geçersiz range temiz alan olarak düzeltilmez. Daire içinde başlangıç yakın alan temasıdır. Beam üst sınırı 4096.
- Regresyonlar eksik/eski truth, tekrar okuma, gelecekteki/gerileyen/yinelenen/NaN truth, çapraz araç, eksik dünya, bozuk beam ve donmuş dünya revizyonunu kapsar.

**Sınır:** Simülasyon tanısal sensör hattıdır; kontrol otoritesi değişmez. Truth ve world arasında fiziksel eşzamanlılık garantisi kurulmadı; iki kaynak ayrı kaydedilir. Sensörler arası cohort/time alignment, bileşen yaşları, ayar doğrulaması, hardware/HIL, gerçek zamanlı performans ve güvenlik sertifikasyonu kapsam dışıdır. 2 saniye truth üst yaşı konservatif tanısal sınırdır; runtime'ın daha dar örnek yaş filtresi ayrıca uygulanır.

## English

- Reject malformed, future, duplicate and regressing raw physics truth without replacing the accepted observation.
- Truth-fed simulated GPS/IMU/depth fail with an invalid empty payload on unavailable or expired truth rather than falling back to procedural measurements. Explicit provider-free standalone procedural mode remains source-labelled.
- Preserve source time, vehicle/frame/trace provenance and ordered UTC capture/receive/publish timestamps. Estimators reject invalid, stale, future-published and context-mismatched evidence.
- LiDAR uses the captured physics pose and one immutable world revision; record world capture/update separately from pose sample time. Missing world is not clear space. Construct candidate geometry once per scan. Map points and sensor-relative bearings are explicitly distinguished. Corrupt ranges are not repaired into clear beams. Occupied-circle origins hit at zero distance. Cap beam count at 4096.
- Regression coverage: truth outage/age, repeated reads, future/regressing/duplicate/nonfinite truth, wrong vehicle, missing world, corrupt beams, frozen revision.

**Boundary:** Diagnostic simulation sensing only; no control authority change. Truth/world capture is not atomic across sources; distinct timing evidence is retained. Cross-sensor cohort/time alignment, per-component age, configuration validation, hardware/HIL, real-time benchmarks and safety certification remain outstanding. The two-second truth-age ceiling is conservative; a narrower runtime sample-age filter may also apply.
