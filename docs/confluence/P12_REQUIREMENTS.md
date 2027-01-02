# P12 gereksinimleri: Birleşen Nehirler

Görev: kurgusal bir dağ havzasında taşkın ve heyelan sonrası arama, doğrulama ve ikmal. Dört araç: DEMİRAĞ (hava), MAVERA (su üstü), DERUN (su altı), ARAZİ (kara). Her şey simülasyondur.

## Öncelik

- **P0** görevin var olması için şart, **P1** ayırt edici kabiliyet, **P2** genişletme.

| Kod | Gereksinim | Öncelik | Doğrulama |
|---|---|---|---|
| R-W1 | 12×12 km havza tek tohumdan üretilir; aynı tohum bit düzeyinde aynı dünyayı verir | P0 | Birim testi, özet karşılaştırması |
| R-W2 | Bir ana nehir, en az altı büyük kol, birleşimler, boğaz, ada, sığlık, kayalık, köprü, yol, köy, orman, ova | P0 | Üretilen dünyanın sayımı |
| R-W3 | Kara aracı su, dik yamaç, bina ve orman içinden geçemez; tekne su çekimine yetmeyen yere giremez | P0 | Fizik ve yol bulma testi |
| R-W4 | Araçlar yalnız *görev öncesi haritayı* bilir. Heyelan, yıkık köprü, yeni kaya haritada yoktur | P0 | Sızıntı testi |
| R-E1 | Yağmur, sis, rüzgâr, akıntı, su seviyesi, zemin nemi, bulanıklık, ışık zamana bağlıdır ve her biri adı yazılı bir modeli etkiler | P0 | Etki tablosu ve birim testi |
| R-E2 | Olaylar tohumludur; harita, sensör gürültüsü, haberleşme ve olaylar ayrı rastgele akışlar kullanır | P0 | Fazladan mesajın olayları değiştirmediğini gösteren test |
| R-V1 | Dört araç dört ayrı Runtime ve HydRust sürecinde çalışır | P0 | Süreç kimlikleri |
| R-V2 | ARAZİ eğimi, tutunmayı ve yuvarlanma direncini gövde denkleminde görür | P0 | Fizik laboratuvarı |
| R-C1 | Yardım çağrısının durumları: Requested, Received, Evaluating, Offered, Negotiating, Accepted, Assigned, EnRoute, Assisting, Completed, Rejected, Cancelled, Expired, Failed, Reassigned | P0 | Durum geçiş testi, kayıt |
| R-C2 | Her araç bir çağrıyı kendi yetenek, süre, enerji, dönüş rezervi ve iş önceliğiyle değerlendirir; reddedebilir ve nedenini söyler | P0 | Birim testi, kayıt |
| R-C3 | Bir iş aynı anda tek sahiplidir; yetki sürelidir; bayat yetki reddedilir; kopma sonrası uzlaşma güvenlidir | P0 | Bölünme testi |
| R-C4 | İş birliği zinciri senaryoda yazılı değildir; senaryo yalnız dünyayı ve olayları tanımlar | P0 | Senaryo dosyasında görev ataması bulunmaması |
| R-N1 | Haberleşme uzaklık, arazi engeli, kayıp, gecikme, bant genişliği, kuyruk ve öncelikle modellenir | P0 | Kanal testi |
| R-N2 | Dağ arkasındaki araca röle ile ulaşılır | P1 | Kayıtta iki sıçramalı teslim |
| R-L1 | Demirağ, hareket eden güverteye bağıl ölçümle iner; temas, tutma ve kalkış fiziksel kuvvetlerle olur | P1 | En az 60 bağımsız deney |
| R-L2 | Enerji aktarımı kapalı bir defterle izlenir; kayıp, güç, kapasite ve verenin rezervi uygulanır | P1 | Defter testi: toplam hata %0,5'in altında |
| R-P1 | Ortak gözlem aynı kaynağı iki kez saymaz; çelişkiyi ve belirsizliği taşır | P0 | Mevcut testler ve yenileri |
| R-P2 | Simülatör gerçeği karara sızmaz | P0 | Otomatik test |
| R-S1 | Studio görevi, yardım çağrılarını, kararları, enerjiyi, haberleşmeyi kayıttan gösterir ve tekrar oynatır | P0 | Studio testleri, görüntü |
| R-S2 | 3B görünüm araziyi, nehri, akan suyu, yağmuru, sisi, köprüyü gösterir | P1 | Görüntü |
| R-X1 | En az bir tam görev gerçek zamanlı, müdahalesiz koşar | P0 | Kayıt, performans tablosu |
| R-X2 | Eşleştirilmiş tohumlu A–D grupları ve ayrı E grubu | P1 | Kampanya kaydı |
| R-D1 | Teslimat klasörü, çevrimdışı rapor, bildirim (manifest) | P0 | Özet doğrulaması |

## Kapsam dışı

Fiziksel donanım, port tarama, motor komutu, sosyal medya paylaşımı, web sitesi değişikliği, main'e birleştirme.
