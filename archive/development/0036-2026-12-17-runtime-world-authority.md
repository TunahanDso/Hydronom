# 0036 — World and planning authority / Dünya ve planlama otoritesi

2026-12-17 · M01.04 · CI acceptance pending / CI kabulü bekleniyor.

## Türkçe
- RuntimeWorldModel artık atomik, içerik tabanlı revizyon yayınlar. Input ve snapshot okuyucuları mutable tags üzerinden store'u veya eski snapshot'ı değiştiremez. Aynı içerik tekrar yayınlanınca revizyon ve güncelleme zamanı yenilenmez. Eksik ID, tekrarlanan ID, sonlu olmayan geometri ve negatif boyut içeren batch bütünüyle reddedilir.
- Scenario controller/binder tam model değişimini tek ReplaceAll ile yapar; eski dünyada kalmış nesneler silinir. Senaryo yüklemesinin görev/dünya yayını tamamlanmadan kontrol yetkisi oluşmaz; başarısız yayın görev otoritesini temizler.
- Algı, planlama ve geometri aynı yakalanmış dünya revizyonunu kullanır. Planın state sample zamanı, kaynak türü, monoton capture zamanı, task/world revizyonu kontrol edilir. Eksik/geçersiz/eski plan artık otomatik hareket yetkisi üretmez. Geometri kararın gerçekten seçtiği plan ile hesaplanır.
- AutomaticControlCandidate dünya revizyonunu taşır; son gate eski dünya kuvvetini nötrler. Sim fizik commit'i command > scenario > task > world kilit sırası içinde gate ile aynı işlemde yürür. Manuel kontrolün kendi lease/state koşulları korunur.
- Senaryo ilerleme geometrisi fizik sonrası güncel state ve scenario world ile hesaplanır. Testler: detached tags, atomik replacement ve invalid batch reddi, no-op revizyon, capture izolasyonu, planner/geometry tutarlılığı, expiry ve host gate world geçişi.
- Sınır: tek senaryo-yazarlı sim dünya modeli (çok kaynaklı world fusion değil), planar geometrik yaklaşım, fiziksel I/O/HIL yok. Plan external obstacle stream'i doğrudan kullanmaz; algı zinciri bu gözlemleri ayrı taşır. Geometri kapatma seçeneği mevcut davranışını korur; yapılandırma ve gerçek algoritma performansı ayrıca denetlenecek.

## English
- RuntimeWorldModel publishes atomic, content-based revisions and owns detached tag collections. Identical publications retain both revision and content update time. Missing/duplicate IDs, nonfinite geometry and negative dimensions reject the entire batch.
- Scenario controller/binder replace the complete model atomically, removing absent objects. Scenario task and world publication are serialized with host authorization; failed startup publication clears task authority.
- Perception, planning and geometry use the same captured world revision. Plans are checked against original pose sample time, source, monotonic capture time and task/world revisions. Missing, invalid or expired plans cannot authorize automatic movement. Geometry uses the selected decision plan.
- AutomaticControlCandidate carries world revision; final gate neutralizes obsolete output. Simulation physics commit joins command > scenario > task > world authority transaction. Manual lease/state conditions remain separate.
- Scenario advancement checks post-physics state and current scenario world. Regressions cover detached tags, atomic/invalid batch replacement, unchanged revision, snapshot isolation, planner/geometry consistency, expiry and world transition neutralization.
- Limit: single-scenario-writer simulation world, not multisource fusion; planar geometry, no physical I/O/HIL. Planning does not directly consume external obstacle stream; perception carries it separately. Existing geometry-disable configuration remains; configuration and algorithm performance require separate acceptance.
