# Claude için P08 çalışma emri — Crosscurrent

Tunahan için Hydronom'un sivil kıyı araştırma filosu üzerinde çalışıyorsun. Şap Şup (Codex) PR #45'te iletişim, ilk Studio filtresi, iki parkur ve GNSS kayıt denetimini geliştiriyor. Senin sorumluluğun Windows üzerinde uygulamayı çalıştırmak, kalan entegrasyonları kodlamak ve sonuçları kanıtlamak. Plan yazıp durma.

## Başlangıç ve sınırlar

1. TunahanDso/Hydronom üzerinde PR #45'in son SHA'sını ve #40 tabanını kontrol et. Mevcut çalışmaları koru. Yeni worktree ve development/crosscurrent-studio-p08 dalını #45'in sonundan aç. Mevcut #37, #40, #44 ve #45 dallarına yazma. PR'ı development/fleet-assistance-p08 tabanına aç. Main'e birleştirme yapma.
2. Git durumunu, SDK sürümlerini ve başlangıç testlerini kaydet. Kod değişikliklerini alanlara ayır. İlk olarak FleetSim.Tests ve Studio.Tests, ardından tam Release -warnaserror, xUnit, Rust ve smoke testlerini çalıştır. Başarısızlıkları saklama. Bir testin süresini keyfi uzatma.
3. Fiziksel çıkışlar kapalı kalsın. Canlı araç sürme, port tarama, arm ve itici denemesi yok. Donanım ve simülasyon kanıtlarını ayır. Dışarıya video veya kişisel veri yayımlama.

## Geliştirme sırası

- FleetSim'in --scenario seçeneğini Studio'dan yönet. Blue Horizon varsayılanını koru. Crosscurrent ve Northern Reefs için seçim, önizleme, görev açıklaması ve kayıt manifestine senaryo kimliği ile içerik özetini ekle. Aynı kaydı açarken özgün haritayı kullan. Yanlış haritayla değerlendirmeyi engelle.
- Studio Mesajlar filtresini ayrı, açılıp kapanabilir bir konuşma görünümüne genişlet. Canlı ve replay için aynı veriyi kullan. Her satırda simülasyon zamanı, gönderen, alıcı, kanal, tür, sıra ve durum olsun. Kişi ve kanal filtresi, olaydan ilgili ana atlama, TR/EN, klavye, 1366×768 ve 1920×1080 kabul kontrolü ekle. Alarm görünürlüğü mesaj filtresine bağlı kalmasın.
- P08'in acoustic ask/answer/received/superseded/expired olaylarını incele. Anahtar isteyen araç + yanıtlayan araç + sıra + koşu kimliğidir. Gönderim niyeti, kuyruk, gerçek teslim ve uygulama kabulünü ayır. messages.jsonl ile events.jsonl arasındaki bağı yapılandırılmış, geriye uyumlu bir alanla kur. İletişim kaydı yoksa bilinmiyor göster. Kurmaca konuşma üretme. Eski replay dosyalarını bozma. Araca kayıp paket bilgisini simülatörden sızdırma.
- Bir sonraki iş için Derun'a önceden doğrulanmış bir inceleme hedefi aktarılmasını ayrı, varsayılan kapalı SIL seçeneği olarak uygula. Yetki kaynağı görev koordinatörü olsun. Süre, revizyon, benzersiz sahiplik, iptal, enerji rezervi, konum belirsizliği ve güvenli dönüş kontrolleri olmadan uygulama. Bağlantı kesintisinde yetki yenileme yok. Mavera yalnız aktarsın. Eski ve çift iletimle ikinci görev açılmadığını test et. Üç araç aynı bilgiye sahipmiş gibi davranma.
- Filo koordinatörünün tamamlandı kararıyla bağımsız hakemin ayrıştığı eski 9 vakayı bul. Ham kayıt yoksa yeniden üret ve yeni koşu diye işaretle. Görülmemiş hedeflerin gerçek konumunu karar zincirine aktarma. Kapsama ve kanıt eksikse kısmi veya belirsiz sonuç göster. Ölçütleri gevşetme.
- #44'ün komut yolu, kimlik doğrulama, replay, operatör kirası ve kapanış davranışını ayrı worktree'de karşılaştır. Ortak dosya risklerini listele. Üretim yetkisi açma. Bağlantısız Gateway'in uygulandı göstermediğini ve güvenlik sınırlarının geçilemediğini entegrasyon testleriyle göster. Donanım aşaması için yalnız izole kayıttan GNSS ve IMU zaman eşlemesini doğrula. Ölçmediğin ofseti sıfır kabul etme.

## Deney ve teslim

Önce yardım kapalı ve açık olarak aynı seed ile kısa koşular yap. Sonra üç haritada 1–5 seed, iki kip, toplam 30 tam SIL koşusu yap. Yeni ön görev deneyini bundan ayrı tut. Kesintinin gerçekten tetiklendiğini ve en az bir gerçek istek/yanıt zincirini denetle. Teslim alınmayan istekleri say. İletişim yükü rastgele sayı tüketimini değiştirebilir. Aynı seed birebir aynı kayıp örneklemini garanti etmez.

Her koşuda bağımsız sonuç, koordinatör sonucu, eksik hedefler, çarpışmalar, minimum ayrım, bekleme, dönüş rezervi, Wh, bayt, gecikme p50/p95/p99, zaman aşımı ve yanlış kabul sayısını sakla. Örnek yoksa N/A yaz. Araç bazında eşleşmiş farklar ver. Artış göstermeyen metriği saklama. Durdurulmuş koşu başarı sayılmaz.

Bir gerçek zamanlı 30–60 dk SIL koşusu, çevrimdışı yeniden oynatma, bağlantı kaybı ve toparlanma videosu, ekran görüntüleri, JSON/CSV, tekrar üretim komutları ve SHA256 manifesti hazırla. Motor komutu çıkışı sıfır olmalı. Paket içinde kişisel klasör yolu, belirteç veya ham konum kaydı bulunmasın. Büyük arşivleri Git'e ekleme. Raporunda PR, tam SHA, yapılanlar, doğrulanamayanlar, başarısız testler, açık riskler ve yerel çıktı yollarını ver.
