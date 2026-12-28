# Hydronom V2.2 · Otonom devreye alma

28 Aralık 2026 · Tasarım ve geliştirme planı · HYD-AC-01–24

Mavera'ya yeni bir motor takıldığında kullanıcı hangi bileşenin değiştiğini, eski kalibrasyonun hangi kısmının hâlâ geçerli olduğunu ve teknenin dönüş tahmininin iyileşip iyileşmediğini görebilmeli. Hydronom önce eski seyir kayıtlarına bakar. Yetersiz bilgi varsa hangi deneyi neden istediğini açıklar. Sonuç yeterli olunca durur.

## Kapsam ve sürüm

V2.1'in 168 kartı ve kabul geçmişi korunur. 20 yeni yazılım kartı ve 4 dış kabul kartı ile 192 görev ve 461 doğrudan bağımlılık vardır. AC-20 bu paketin yazılım kararıdır. AC-24 yalnız ilgili araç için dış karardır. Eski F15-03 ve X05 kararları geriye dönük değişmez. Bu belgede hiçbir yeni kart kapatılmamıştır. JSON içindeki checkpoint tarihsel R2 kaydıdır. order bir topolojik sıralamadır. AC-01 bugün paralel başlayabilir.

## Yetki ve veri akışı

```mermaid
flowchart TD
 UI[Studio / CLI / Web Ops] --> G[Gateway ve yetki denetimi]
 G --> R[Runtime deney oturumu]
 R --> P[Pasif kayıt analizi ve tanımlanabilirlik]
 P --> T[Aktif dijital ikizde aday deneyler]
 T --> Q{Ek gözlem gerekli ve izinli mi?}
 Q -->|Evet| L[HydroLink deney isteği]
 L --> H[HydRust yerel kabul veya veto]
 H --> V[SIL sanal cihaz veya ayrı kabul edilmiş hedef]
 V --> M[Zamanlı ölçüm ve uygulama kanıtı]
 M --> P
 Q -->|Hayır| D[Saklı veriyle doğrula veya eksik bilgiyi bildir]
 D --> S[Gölge model ve sürüm kararı]
 S --> UI
```

Kurulum servisi kartın yükleyicisiyle yalnız desteklenen bakım yolundan konuşur. Boş MCU'da HydroLink çalıştığı varsayılmaz. Kart seçimi marka bağımsızdır. İlk referans düzenek önerisi mevcut PC ve bir STM32H7 geliştirme kartıdır. Kesin kart, revizyon ve yükleme arayüzü X01 ile seçilir. Özel PCB şartı yoktur.

Hydronom görev hedefini ve deney amacını üretir. HydRust sürücüyü, yerel kontrolü, kanal eşlemesini, fiziksel çıkışı ve son veto yetkisini tutar. HydroLink iki tarafın sürümlü veri sözleşmesidir. AI aday sıralar. Model, firmware veya aktüatör yetkisini tek başına değiştiremez. Kurulum servisi Core ve AI'a donanım bağımlılığı taşımaz.

## Kullanıcının izleyeceği yol

1. Studio'da araç seçilir. Keşif ekranı tanınan, çakışan ve açıklama bekleyen cihazları gösterir. Pasif tarama yazma izni yaratmaz.
2. Hedef destekleniyorsa sürüm farkı, mevcut firmware, yedekleme ve kurtarma seçeneği gösterilir. Önceden yetkilendirilmiş yönetilen cihazda politika uygunsa otomatik kurulum yapılabilir. Bilinmeyen kartta kullanıcıya eksik tanım gösterilir.
3. Envanter ve önceki araç profili karşılaştırılır. Kullanıcı yalnız doğrulanamayan montaj, kimlik veya referans bilgilerini tamamlar. Hangi görevlerin hazır olduğu ayrı görünür.
4. Pasif ölçümden sonra deney planı beklenen bilgi, süre, enerji, durma koşulu ve tahmini güven aralığıyla sunulur. İzin kapsamı içinde tek tek deneyler otomatik seçilir. Kapsam dışı istekte oturum bekler.
5. Son ekran ilk model, öğrenilmiş model ve saklı ölçümü üst üste gösterir. Kullanıcı gerekçeli ret, yeniden ölçüm, gölgeye alma veya önceki sürüme dönüş seçebilir.

## Durum makinesi ve sözleşmeler

Keşif → eşleme → kurulum planı → doğrulanmış bağlantı → pasif ölçüm → deney önerisi → yetkili deney → değerlendirme → gölge → sürüm kararı. Güncel firmware varsa kurulum atlanır. Her geçiş makinece okunabilir neden üretir. İptal, zaman aşımı, yetki kaybı ve veto oturumu sonlandırır. Yeniden başlatmada kayıt okunur, eski hareket otomatik sürdürülmez.

Aşağıdaki adlar öneridir. Uygulamada önce mevcut HR/2, VehicleProfile, RunArchive ve ADT tipleriyle alan bazında karşılaştır. Eşdeğer sözleşmeyi çoğaltma.

| Kayıt | Asgari içerik | Üreten |
|---|---|---|
| DeviceManifest | boardId, revision, firmwareDigest, bootMode, capabilities, limits, supportLevel | Hedef adaptörü |
| ComponentEvidence | componentId, bus, frameId, SI birimi, observedAt, source, uncertainty, validRange | HydRust ve ölçüm adaptörü |
| ExperimentPlan | sessionId, vehicleId, profileHash, modelHash, objective, prerequisites, budgets, expiry, stopReasons | Runtime |
| ExperimentResult | correlationId, acceptedAt, appliedAt, measurementRefs, timeDomain, vetoReason, actualCost | HydRust ve Data |
| ParameterEstimate | parametre, değer veya aralık, birim, yöntem, veri özeti, gözlenebilirlik, geçerli koşul | Kestirim |
| ModelDecision | baseHash, candidateHash, validationRuns, metricDiff, authority, decision, rollbackHash | Model kayıt servisi |

Kaynak etiketleri beyan, cihaz bildirimi, ölçüm, kestirim ve bilinmeyen olarak ayrılır. Bilinmeyen değer null ve neden taşır. Simülasyon gerçeği yalnız değerlendiricide kalır. UTC, monotonik süre ve simülasyon saati karıştırılmaz. Yeniden gönderilen aynı işlem aynı sonucu döndürür. Aynı kimlikle farklı içerik reddedilir. Arşivde gizli anahtar tutulmaz.

## Aile başına öğrenme kapsamı

| Aile | İlk deney sorusu | Karıştırıcı etki ve gerekli referans | Saklı doğrulama |
|---|---|---|---|
| Mavera USV | Sağ ve sol itki aynı dönüş etkisini yapıyor mu? | Akıntı, rüzgâr, gövde yönü ve hız referansı | Farklı yükte dönüş hızı ve yanal hata |
| Derun UUV | Derinlik tepkisi ve düşey gecikme ne kadar? | Yüzdürme, basınç ofseti, su yoğunluğu | Farklı derinlikte düşey hız ve aşım |
| ARAZİ UGV | Teker ölçümü ile gövde hareketi uyuşuyor mu? | Kayma, etkin yarıçap, bağımsız konum | Farklı zeminde izleme ve enerji |
| Demirağ VTOL | Mevcut rejim modeli ölçümleri açıklıyor mu? | Rejimler ayrı değerlendirilir, ilk kabul yalnız SIL | Saklı rejim içi koşu, rejim dışı ret |
| Yelkin | Rüzgâr açısı ve hız tahmini tutarlı mı? | Görünür ve gerçek rüzgâr, akıntı, ölçüm ekseni | Saklı rüzgâr diliminde hız ve rota sapması |

## Deney ve kabul protokolü

- İlk çalışan kesit Mavera SIL. Gerçek profil yükleyici, Runtime, ayrı HydRust host, HydroLink, sanal cihaz, ölçüm, Data ve tekrar oynatma zincirini kullan. Testten doğrudan kestirici çağrısı birim kanıtı olarak kalır.
- Eşit bütçeli üç kol kullan. Sabit model öğrenmez. Pasif model aynı normal görev kayıtlarından öğrenir. Aktif model ek deney seçer, bu maliyet toplam süre ve enerjiye eklenir. Her kol aynı saklı görevde puanlanır.
- Öğrenme kolu ile ADT çalışma modunu ayrı kaydet. Beş aile × üç öğrenme kolu × OFF/Shadow/Predictive = 45 hücre. Başlangıç hedefi hücre başına 10 eşlenmiş tohum, toplam 450 koşu. Desteksiz hücreye gerekçe yaz. Yeterli örnek sayısını pilot varyansı ile yeniden değerlendir.
- Planlama öncesi araç profilinde hata eşiği, asgari iyileşme, gecikme bütçesi, enerji, izinli aralık, azami deney sayısı ve durma koşulları sabitlenir. Eksik eşikle sonuç yalnız keşif verisidir. Sonuç görüldükten sonra eşik değiştirilirse yeni doğrulama kümesi gerekir.
- Ölçümler konum ve hız RMSE, sarılmış açı hatası, model belirsizlik aralığı kapsaması, takip hatası, enerji, gecikme p50/p95/p99, bellek eğimi ve kayıp ölçüm oranını içerir. Birimleri ayrı raporla. Aynı koşudan komşu örnekler eğitim ve test arasında bölünmez.
- Nedensellik sınavında tek bir gizli fizik parametresini değiştir. Durum kestirimi → yeni deney seçimi → ölçüm → model farkı → saklı tahmin zincirini göster. İkinci tekrarda öğrenmeyi dondur. Gözlenen iyileşmenin yalnız değişen kontrolcü veya tohumdan gelmediğini kontrol et.
- Shadow karşılaştırmasında aynı giriş ve aynı deney planıyla OFF komutlarını eşleştir. Predictive için beklenen karar farkını önceden tanımla. Aktif öğrenmenin kendi deney komutlarını ADT karar etkisi olarak sayma.
- İlk dayanıklılık hedefi Mavera ile 8 saat gerçek zamanlı kesintisiz SIL. Dakikalık kaynak ölçümleri, uzun kuyruk gecikmesi, bağlantı yenileme ve iptal sonrası kaynak salımı kaydedilir. Hızlandırılmış koşular ayrıca etiketlenir. Diğer ailelere sonuç aktarılmaz.
- Her koşu için commit, OS, mimari, profil ve model özeti, tohum, veri bölümü, saat alanı, iki sürecin sürümü, komut satırı, çıkış kodları ve çıktı özetleri saklanır. Kabul raporu başarılı, başarısız, engelli ve atlanan sayıları ayrı verir.

## Paralel geliştirme ve Gemini başlangıç talimatı

Önce AC-01 ve ardından AC-02 ile AC-05'i paralel ele al. Geçmiş R2 sayımını bugünkü tamamlanma raporu olarak kullanma. Eski kart numaralarını değiştirme. JSON requires alanlarını izleyerek kartların gerçek üretim girişlerini doğrula. Donanım olmadan sanal yükleyici, Rust host ve SIL üzerinden ilerle. AC-21–24 için ayrı fiziksel çalışma kararı gerekir.

İlk PR'da kalıcı oturum kaydı, kimlik değişimi ve kesinti sonrası yeniden açma davranışını gerçek Runtime ve Data üzerinden göster. Başarılı ve başarısız örnek için tekrar çalıştırılabilir komut, arşiv ve test ekle. Sonraki PR'larda yalnız doğrulanan davranışın durumunu güncelle. UI maketi, statik JSON veya tek başına sınıf eklenmesi kabul sağlamaz.

## Uygulama kartları

### HYD-AC-01 · Kurulum oturumu ve kanıt modeli

Runtime / Data · AC-SIL · P0 · planned

- **Öncüller** — HYD-F03-04, HYD-F13-01
- **Amaç** — Aynı araca yeniden bağlandığında yarım kalan işi tanı.
- **Uygulama** — Araç, kart, profil, yazılım özeti ve oturum kimliğini bağla. Her geçişi önceki durum, neden, zaman alanı ve isteğiyle kaydet.
- **Kabul** — Yeniden başlatma çift işlem üretmez. Kimlik değişince eski yetki taşınmaz.
- **Sınama** — Her geçişte süreci kes, ikinci araçla devamı dene.
- **Kanıt** — Oturum günlüğü ve geçiş tablosu
- **Açtığı kartlar** — HYD-AC-02, HYD-AC-05

### HYD-AC-02 · Hedef ve donanım kataloğu

HydRust / SDK · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-01, HYD-H09
- **Amaç** — Uyumlu hedefi tekrarlanabilir biçimde seç.
- **Uygulama** — Kart revizyonu, MCU, bellek haritası, yükleyici, pin işlevleri, saat, sürücü, kaynak bütçesi ve destek seviyesini sürümlü manifestte tanımla.
- **Kabul** — Aynı MCU kullanan farklı kartlar ayrı çözülür. Belirsiz hedefe yazma planı çıkmaz.
- **Sınama** — İki benzer revizyon, eksik bellek ve çakışan pin örnekleri.
- **Kanıt** — Uyumluluk matrisi ve şema
- **Açtığı kartlar** — HYD-AC-03, HYD-AC-06

### HYD-AC-03 · Pasif keşif ve kimlik eşleme

Provisioning / CLI · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-02, HYD-L02
- **Amaç** — Bağlı kartları kullanıcıya listele.
- **Uygulama** — Ana bilgisayarda izin verilen USB, seri ve ağ uçlarını listele. Yükleyici ile çalışan HydRust kimliklerini ayır. Port adını kalıcı anahtar yapma.
- **Kabul** — Bilinmeyen uçta otomatik yazma yok. Aynı kart iki yoldan görünürse tek kayıt veya açık çakışma üret.
- **Sınama** — Port değişimi, izin reddi, çift bağlantı ve seri numarasız ikiz kart.
- **Kanıt** — Envanter JSON ve taşıma izi
- **Açtığı kartlar** — HYD-AC-04

### HYD-AC-04 · Firmware seçim ve kurtarma planı

Provisioning / HydRust · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-03, HYD-L07, HYD-F07-01
- **Amaç** — Desteklenen karta doğru HydRust sürümünü hazırla.
- **Uygulama** — Güvenilen paket imzası, kart revizyonu, sürüm, HydroLink uyumu, yapılandırma yedeği ve kurtarma yeteneğini karşılaştır. Yazma planı ile yürütmeyi ayır.
- **Kabul** — Aynı sürümde işlem yok. Yetkisiz sürüm düşürme, uyumsuz imaj ve kurtarma yolu olmayan gözetimsiz işlem reddedilir.
- **Sınama** — Sanal yükleyicide bozuk paket, kesinti, geri dönüş ve yeniden bağlanma.
- **Kanıt** — Paket özeti, karar raporu ve kurtarma izi
- **Açtığı kartlar** — HYD-AC-19, HYD-AC-21

### HYD-AC-05 · HydroLink yetenek bildirimi

HydroLink / Rust ve .NET · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-01, HYD-L08
- **Amaç** — Kartın desteklediği ve o anda hazır olan işlevleri ayır.
- **Uygulama** — Mevcut HR/2 el sıkışmasını sürümlü uzantıyla kullan. Bileşen kimliği, birim, eksen, ölçüm hızı, sağlık, kaynak ve izinleri sınırlandırılmış sayfalarda taşı.
- **Kabul** — İki dil aynı vektörleri çözer. Eski eş bilinmeyen işlevi kullanamaz. Eksik sayfa hazır sayılmaz.
- **Sınama** — Kayıp, tekrar, ters sıra, büyük yük ve eski eş.
- **Kanıt** — Çift yönlü altın vektörler
- **Açtığı kartlar** — HYD-AC-06, HYD-AC-09

### HYD-AC-06 · Sensör ve aktüatör envanteri

HydRust / cihaz adaptörleri · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-02, HYD-AC-05, HYD-H04
- **Amaç** — Fiziksel bağlantı ile bildirilen kabiliyeti ayır.
- **Uygulama** — HydRust kart manifestinin izin verdiği tanılama işlemlerini uygular. Kimlikli cihaz, beyan edilen kanal, gözlenen etki ve bilinmeyen durumlarını ayrı tutar.
- **Kabul** — PWM kanalı motor varlığına kanıt sayılmaz. Veri yokluğu cihaz yokluğu olarak yazılmaz.
- **Sınama** — Aynı adres, eksik yanıt, cihaz değişimi ve sessiz çıkış.
- **Kanıt** — Kaynak ve güven bilgili bileşen listesi
- **Açtığı kartlar** — HYD-AC-07, HYD-AC-21

### HYD-AC-07 · Profil taslağı ve görev uygunluğu

Core / VehicleProfile · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-06, HYD-P08, HYD-F14-01
- **Amaç** — Envanterden incelemeye açık araç taslağı çıkar.
- **Uygulama** — Bileşenleri koordinat ağacı ve görev ihtiyaçlarıyla eşleştir. Bildirilen montajı, ölçülmüş dönüşümü ve tahmini ayrı kaydet. Eksik bilgi için en küçük kullanıcı sorusunu üret.
- **Kabul** — Bilinmeyen yön veya kol uzunluğuna sıfır atanmaz. Eksik yetenek yalnız ilgili işlevi engeller.
- **Sınama** — Ters eksen, iki IMU, desteklenmeyen hedef ve profil dönüş testi.
- **Kanıt** — Profil farkı ve görev uygunluk raporu
- **Açtığı kartlar** — HYD-AC-08, HYD-AC-12

### HYD-AC-08 · Pasif kalibrasyon

Füzyon / Data · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-07, HYD-P01, HYD-P02, HYD-L05
- **Amaç** — Hareket istemeden ölçüm kalitesini belirle.
- **Uygulama** — Saat kayması, örnek aralığı, veri kaybı, hareketsiz pencere, ofset ve gürültü ölç. Gözlenemeyen yön veya ölçek için referans iste.
- **Kabul** — Kalibrasyon cihaz kimliği ve geçerlilik koşuluyla saklanır. Hareketli pencere statik sayılmaz.
- **Sınama** — Bilinen sapma, titreşim, saat sıçraması ve referanssız yönelim.
- **Kanıt** — Ham kayıt ve kalibrasyon belirsizliği
- **Açtığı kartlar** — HYD-AC-10, HYD-AC-11, HYD-AC-22

### HYD-AC-09 · Deney yetkisi ve iptal

Runtime / HydRust · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-05, HYD-H03, HYD-H07, HYD-F07-03
- **Amaç** — Deneyi görev yürütmesinden ayır.
- **Uygulama** — Tek araç ve süreye bağlı deney izni, geçerli ölçüm koşulları, kaynak bütçesi, operatör iptali ve bağımsız HydRust vetosunu uygula. Yeniden bağlantıda otomatik hareketi kapat.
- **Kabul** — İzin dışı tüm hedefler reddedilir. İptalden sonra aynı oturum çıkış üretemez.
- **Sınama** — Kopma, yeniden başlama, bayat hedef, operatör devralma ve eşzamanlı görev.
- **Kanıt** — Zaman sıralı ret ve iptal kayıtları
- **Açtığı kartlar** — HYD-AC-10, HYD-AC-12

### HYD-AC-10 · Kanal etkisi ve gecikme

HydRust / Simulation · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-08, HYD-AC-09, HYD-F06-04
- **Amaç** — Hangi kanalın hangi hareketi etkilediğini ölç.
- **Uygulama** — Sanal cihazda HydRust yerel tanılama oturumuyla uygulanan etkileri, ölçülen ivme ve dönüşle eşleştir. Hydronom'a yalnız deney niyeti ve sonuç sözleşmesi aç.
- **Kabul** — Yön, gecikme ve etkinlik güven aralığıyla döner. Ayırt edilemeyen kanallar eşdeğer grup kalır.
- **Sınama** — Ters bağlantı, zayıf yanıt, ölü bölge, ortak etki ve dış bozucu.
- **Kanıt** — Etki matrisi ve açıklanamayan bileşenler
- **Açtığı kartlar** — HYD-AC-14

### HYD-AC-11 · Tanımlanabilirlik analizi

AI / System identification · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-08, HYD-P07, HYD-F11-03
- **Amaç** — Deneyden hangi bilgilerin çıkarılabildiğini belirle.
- **Uygulama** — Parametre duyarlılıklarını, ölçeklenmiş matrisin rankını ve koşulunu değerlendir. Kütle ve itki gibi eş ölçekli belirsizliklerde oran veya bağımsız ölçüm iste.
- **Kabul** — Tekil problemde benzersiz tahmin yayınlanmaz. Sonuç veri aralığıyla sınırlıdır.
- **Sınama** — Aynı hareketi veren iki parametre seti ve bağımsız referanslı karşı deney.
- **Kanıt** — Parametre bazlı öğrenilebilirlik tablosu
- **Açtığı kartlar** — HYD-AC-13

### HYD-AC-12 · Aday deney kütüphanesi

Simulation / aile adaptörleri · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-07, HYD-AC-09, HYD-F06-03, HYD-F06-02
- **Amaç** — Araç ailesinin yapabileceği deneyleri seç.
- **Uygulama** — Her deney için amaç, gereken kabiliyet, beklenen gözlem, geçerli ortam, bitiş ve iptal koşullarını tanımla. Önce kayıtlı veriyi kullan.
- **Kabul** — Beş ailede en az bir geçerli ve bir uygunsuz deney ayrılır. Desteklenmeyen model açıkça işaretlenir.
- **Sınama** — Yelkensiz profil, konumsuz UUV, uçuş rejimi dışı VTOL.
- **Kanıt** — Aile ve deney matrisi
- **Açtığı kartlar** — HYD-AC-13

### HYD-AC-13 · Bilgi kazancına göre deney seçimi

AI / Active Digital Twin · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-11, HYD-AC-12, HYD-ADT-03
- **Amaç** — En faydalı sonraki gözlemi seç.
- **Uygulama** — Adayları ikizde belirsizlik örnekleriyle çalıştır. Beklenen bilgi artışını süre, enerji ve belirsizlik maliyetiyle karşılaştır. Eşit puanı kararlı kimlikle çöz.
- **Kabul** — Geçerli aday yoksa durur. Bilgi kazanımı doyunca veya bütçe tükenince yeni deney istemez.
- **Sınama** — Sabit sıralı plan ile eş bütçeli karşılaştırma ve sıfır bilgi örneği.
- **Kanıt** — Aday sıralaması, eleme gerekçesi ve durma sebebi
- **Açtığı kartlar** — HYD-AC-14

### HYD-AC-14 · Üretim Runtime deney döngüsü

Runtime / HydroLink · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-10, HYD-AC-13, HYD-H08, HYD-S03
- **Amaç** — SIL içinde gözle, seç, uygula, yeniden öğren döngüsünü tamamla.
- **Uygulama** — Üretim Runtime ile ayrı HydRust host sürecini bağla. Seçilen deney, hedef, kabul, uygulama ve ölçümü aynı korelasyonla arşivle. Simülasyon gerçeğini değerlendiricide tut.
- **Kabul** — Ölçüm değiştiğinde sonraki deney değişir. Yalnız ACK alınması hareket kanıtı sayılmaz.
- **Sınama** — Gerçekte uygulanmamış kabul, kayıp ölçüm, sabit tohumla tekrar ve gizli gerçeklik testi.
- **Kanıt** — İki süreç izi ve yeniden hesaplanabilir deney arşivi
- **Açtığı kartlar** — HYD-AC-15

### HYD-AC-15 · Model kestirimi ve bağımsız doğrulama

AI / Data · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-14, HYD-ADT-02, HYD-F13-02
- **Amaç** — Öğrenilen fizik modelini yeni koşullarda sınayabil.
- **Uygulama** — Koşu bazında eğitim ve saklı doğrulama ayır. Fiziksel sınırları uygula. Başlangıç, pasif ve aktif modeli aynı saklı koşulda karşılaştır.
- **Kabul** — Önceden belirlenmiş hata ve belirsizlik ölçütlerini geçmeyen aday yayımlanmaz.
- **Sınama** — Görülmemiş yük, akıntı, gürültü ve veri sızıntısı kontrolleri.
- **Kanıt** — Model kartı ve karşılaştırma tablosu
- **Açtığı kartlar** — HYD-AC-16

### HYD-AC-16 · İkiz terfisi ve geri alma

Active Digital Twin / Runtime · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-15, HYD-ADT-04, HYD-ADT-06, HYD-F13-03
- **Amaç** — Öğrenilen modeli izlenebilir sürüme dönüştür.
- **Uygulama** — Adayı gölgede çalıştır. Profil farkını oluştur. Yetkili onayla atomik sürüm geçişi yap. Önceki modele dönüldüğünde durumu yeniden eşle.
- **Kabul** — Shadow komut izi değişmez. Uyumsuz araç veya eski profil için geçiş engellenir.
- **Sınama** — Kesinti, reddedilen aday ve geri dönüşten sonraki ilk ölçüm.
- **Kanıt** — Önceki ve yeni model özetleri, geri alma izi
- **Açtığı kartlar** — HYD-AC-17, HYD-AC-18, HYD-AC-19

### HYD-AC-17 · Ömür boyu değişim takibi

Diagnostics / AI · AC-SIL · P1 · planned

- **Öncüller** — HYD-AC-16, HYD-F11-02
- **Amaç** — Yük, aşınma, arıza ve ortam değişimlerini ayır.
- **Uygulama** — Kalıntıları koşula göre izle. Kalıcı değişimde etkilenen model bölümünü işaretle ve yeniden ölçüm öner. Arızayı normal dinamik olarak öğrenmeyi engelle.
- **Kabul** — Geçici bozucu profil sürümünü değiştirmez. Nedeni belirsiz sapma belirsiz kalır.
- **Sınama** — Geçici akıntı, sensör kayması, yük değişimi ve itki kaybı.
- **Kanıt** — Yanlış alarm, tespit süresi ve yeniden kalibrasyon kaydı
- **Açtığı kartlar** — HYD-AC-20

### HYD-AC-18 · Kontrol ayarı adayları

HydRust / AI / SIL · AC-SIL · P1 · planned

- **Öncüller** — HYD-AC-16, HYD-H05, HYD-H06, HYD-ADT-08
- **Amaç** — Öğrenilen tepkinin kontrol kalitesine katkısını ölç.
- **Uygulama** — HydRust desteklediği ayar şemasını bildirir. Adayları SIL ortamında aynı görev, yük ve bozucularla karşılaştır. Yerel sınırları ve fiziksel uygulama iznini ayrı tut.
- **Kabul** — Aday yalnız izinli aralıkta ve profil ölçütlerini geçtiğinde önerilir. Fiziksel otomatik yazma yok.
- **Sınama** — Aşım, yerleşme süresi, takip hatası, enerji ve doygunluk karşılaştırması.
- **Kanıt** — Ayar farkı ve reddedilen adaylar
- **Açtığı kartlar** — HYD-AC-20

### HYD-AC-19 · Studio, Web Ops ve CLI

Studio / Ops / SDK · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-04, HYD-AC-16, HYD-F08-02, HYD-F10-03, HYD-F14-02, HYD-ADT-07
- **Amaç** — Tek iş akışını üç istemciden izle.
- **Uygulama** — Studio'da keşif, profil farkı, deney zaman çizgisi, belirsizlik ve geri alma ekranlarını bağla. Web Ops yetkili izleme ve iptal sunar. CLI aynı servis üzerinden JSON üretir.
- **Kabul** — Aynı oturumda sonuçlar eşleşir. Salt okunur rol değişiklik yapamaz. Bağlantı kaybı görünür.
- **Sınama** — İki istemci yarışı, iptal, rol reddi ve arşivden yeniden açma.
- **Kanıt** — Çalışan ekran kaydı ve CLI çıktısı
- **Açtığı kartlar** — HYD-AC-20

### HYD-AC-20 · Beş aile yazılım kabulü

Acceptance / CI · AC-SIL · P0 · planned

- **Öncüller** — HYD-AC-17, HYD-AC-18, HYD-AC-19, HYD-F06-05
- **Amaç** — Yeni sürümün kapsamını tekrarlanabilir deneylerle kanıtla.
- **Uygulama** — Beş profilde sabit, pasif ve aktif kolları gerçek süreçlerle çalıştır. OFF, Shadow ve Predictive etkisini ayrı eksen olarak raporla.
- **Kabul** — Her aile ayrı karara sahip. Başarısız, atlanan veya geçersiz koşu toplamdan silinmez. Fiziksel kabul üretilmez.
- **Sınama** — Aşağıdaki deney matrisi, bağımsız tekrar ve uzun süreli koşu.
- **Kanıt** — CI indeks dosyası, ham arşivler ve aile kararları
- **Açtığı kartlar** — HYD-AC-23

### HYD-AC-21 · Gerçek kart kurulumu

HydRust hedef ekibi · HIL · P0 · external_pending

- **Öncüller** — HYD-AC-04, HYD-AC-06, HYD-X01
- **Amaç** — İlk desteklenen kartta kurulum yolunu doğrula.
- **Uygulama** — Karta özel yükleyici ve firmware adaptörünü izinli laboratuvar hedefinde doğrula. Yükleme sonrası kimlik, sürüm ve çıkışsız başlangıcı oku.
- **Kabul** — Yanlış hedefte yazma yapılmaz. Kurtarma ve yeniden bağlanma kanıtlanır.
- **Sınama** — Gerçek kart kimliği ve kontrollü kurtarma senaryosu.
- **Kanıt** — Kart revizyonuna bağlı yükleme raporu
- **Açtığı kartlar** — HYD-AC-22

### HYD-AC-22 · Gerçek sensör kabulü

HydRust / Ölçüm · HIL · P0 · external_pending

- **Öncüller** — HYD-AC-21, HYD-AC-08, HYD-X02
- **Amaç** — Sahadaki ölçümü envanterle eşleştir.
- **Uygulama** — Bağımsız referans ile pasif ölçüm, zaman ve eksenleri karşılaştır. Profil farklarını incele.
- **Kabul** — Çıkışsız oturumda gerçek cihaz kimliği ve ölçüm belirsizliği doğrulanır.
- **Sınama** — Bağlantı kaybı, değiştirilen sensör, referans ölçümü.
- **Kanıt** — Kart ve sensör bazlı kalibrasyon dosyası
- **Açtığı kartlar** — HYD-AC-23

### HYD-AC-23 · Kontrollü donanım deneyi

HIL ekibi · HIL · P0 · external_pending

- **Öncüller** — HYD-AC-22, HYD-AC-20, HYD-X03, HYD-X04
- **Amaç** — Deney döngüsünü gerçek hedef ve kontrollü test düzeneğiyle doğrula.
- **Uygulama** — Önce temsilî yükte oturum, veto, iptal ve tepkiyi kaydet. Düzeneğin temsil etmediği fizik için sonuç çıkarma.
- **Kabul** — Bağımsız ölçümle yerel davranış ve gecikme bütçesi doğrulanır.
- **Sınama** — Bağlantı kesintisi, çelişkili ölçüm ve operatör müdahalesi.
- **Kanıt** — HIL zaman izi ve sınır raporu
- **Açtığı kartlar** — HYD-AC-24

### HYD-AC-24 · Araç bazında devreye alma

Saha ekibi / araç sahibi · HIL · P0 · external_pending

- **Öncüller** — HYD-AC-23, HYD-X05
- **Amaç** — Öğrenilmiş modelin gerçek araçta geçerli olduğu aralığı belirle.
- **Uygulama** — Onaylı araç ve koşullarda önce gölge tahmini kaydet. Ayrı izinli deneyleri saklı saha verisiyle karşılaştır. Geçerlilik süresi ve yeniden test tetiklerini yaz.
- **Kabul** — Kabul yalnız kayıtlı araç, sürüm, ortam ve çalışma aralığına bağlıdır. Yeni araç kendi kanıtını gerektirir.
- **Sınama** — Bağımsız tekrar, profil geri alma ve destek dışı koşul.
- **Kanıt** — İmzalı araç dosyası ve geçerlilik sınırları
- **Açtığı kartlar** — Araç kararı
