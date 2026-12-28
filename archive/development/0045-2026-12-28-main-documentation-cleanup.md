# 0045 · Main documentation cleanup / Ana dizin belge düzeni

**28 Aralık 2026 · Base commit** `8adafd9a8a10e3afe27ad10157d63d14174ea101`

## Türkçe

- **Gerekçe.** Kök README 17 Aralık kabul durumunu aktarıyordu ve proje dışı beş blog yazısı ana dizinde bulunuyordu.
- **Değişiklik.** README güncel V2.1 mimarisi, Studio SIL çalıştırma adımları, kanıt sınırları ve 168 görevlik planla hizalandı. Kullanıcı tarafından çalıştırılabilir özellikler ve açık kabul kapıları ayrı gösterildi. Kök mimari belgesi ve Studio README tutarlılık için güncellendi.
- **Temizlik.** Kök dizindeki iki foton teorisi yazısı, Koltuk Sevdası, TUNIX Football Digital Twin ve LoadFlux blog yazıları aktif ağaçtan kaldırıldı. Filo mimarisi tasarım notu teknik dokümantasyona taşındı. Önceki eksik görsel kaynağı açıkça işaretlendi.
- **Tarihsel koruma.** Önceki README'nin M00–M09 kontrol listesi [ayrı bir kabul belgesinde](../../docs/architecture/MILESTONE_ACCEPTANCE_M00_M09.md) korunur. 81 farklı alt görev kimliği aynı kaldı. Önceki dosyaların tamamı temel commit üzerinden erişilebilir.
- **Doğrulama.** Kök dizinde yalnız README, ARCHITECTURE, CONTRIBUTING ve SECURITY Markdown belgeleri kaldı. Yerel bağlantı ve başlık kontrolü geçti. Git diff boşluk kontrolü geçti. Kaynak kodu veya kabul testi değiştirilmedi. Bu belge güncellemesi yeni yazılım kabulü sağlamaz.
- **Geri dönüş.** Bu dokümantasyon commit'i normal Git revert ile geri alınabilir. Commit geçmişi yeniden yazılmadı.
- **Sonraki adım.** [R3–R7 açılmış kabul kartlarını](../../docs/architecture/roadmap-v2/R3_R7_AUDIT.md) üretim kanıtıyla ilerletmek.

## English

The root documentation was aligned with the V2.1 software acceptance baseline, current main branch and repeatable Studio SIL workflow. Five unrelated blog posts were removed from the active tree. The fleet design note was relocated to architecture documentation. The 81 historical M00–M09 subtask identifiers and acceptance criteria remain available in their own document. Local link, heading and whitespace checks passed. No production code, test or software acceptance status was changed. Git history preserves the removed files and the previous README for ordinary recovery.
