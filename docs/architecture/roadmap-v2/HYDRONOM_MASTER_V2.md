> **[V2.2 · 192 görev · 461 bağımlılık](AUTONOMOUS_COMMISSIONING.md)** · 168 temel kart + 20 yazılım ve 4 dış kabul kartı. [Birleşik görev grafiği](HYDRONOM_TASKS_V2.json). Yeni paralel başlangıç **HYD-AC-01**. Aşağıdaki V2.1 sayıları, sıra ve sürüm kararları tarihsel kapsamı gösterir. Yeni paket planlandı.

# HYDRONOM • Ekosistem ana planı

**V2.1 · 28 Aralık 2026 · Tunahan Delisalihoğlu için mühendislik ve ürün planı**

**168 görev • 7 yazılım teslimi • 5 araç ailesi • 5 ayrı donanım kabul adımı**

Bir mühendisin Mavera’yı Studio’da tanımlayıp kendi geometrisini yüklediğini düşün. Kütleyi ve sensör montajlarını doğruluyor, akıntılı bir parkur kuruyor, görüşü azaltıyor ve görevi başlatıyor. Mavera ilk iki kapıyı geçiyor. Üçüncüde konum belirsizliği artınca görevi askıya alıyor. Mühendis zaman çizelgesinden kararı açıyor, hangi ölçümün eskidiğini görüyor, anten yerleşimi ve kestirici sürümü farklı iki deneyi aynı koşullarda karşılaştırıyor. Web Ops’taki diğer operatör de aynı olay numarasını görüyor. Sonuç raporuna ham ölçüm, karar gerekçesi, hareket izi ve 3B video birlikte giriyor. Bu deney yeni bir bilgisayarda tekrar edilebiliyor.

**Tam yazılım ürününün sınavı budur.** Aynı altyapının Derun, ARAZİ, Demirağ ve Yelkin için farklı fizik ve yeteneklerle çalışması, tek araçtan filoya geçmesi, AI önerilerini denetlemesi ve sonuçlarını tekrar üretmesi gerekir. Gerçek cihazın hareketi ayrıca ölçülür. Bir videonun güzel görünmesi, birim testlerinin geçmesi veya paketlerin derlenmesi bu sınavın parçalarıdır.

## 01 • Okuma ve yürütme sözleşmesi

Bu dosya tek başına Gemini’ye verilebilir. İlk okumada 01–05 ile 16–18’i oku. Sonra ilgili teknik bölüm ve görev kartına git. Güncel devam için `HYD-F13-03` ara; B01 tarihsel başlangıçtır. Her yeni oturumda bütün depoyu tekrar özetlemekten kaçın. Bir görev kartı birden çok küçük commit gerektirebilir. Kimliği sabit tut.

|Soru|Başvurulacak bölüm|
|---|---|
|Bugün ne gerçekten var ve neyi koruyoruz?|02|
|Kimin ne yapma hakkı var?|03–04|
|Hangi sırayla ilerliyoruz?|05, 19 ve 20|
|Sensörden harekete gerçek yazılım döngüsü nasıl ispatlanır?|06–09|
|Beş araç hangi deneylerle kabul edilir?|10|
|Studio, 3B, Web Ops ve filo ne sunar?|11–12 ve 14|
|Model eğitimini ve AI kararını nasıl değerlendiriyoruz?|13|
|Nasıl paketler, dağıtır ve geri alırız?|15–17|
|Gemini’ye tam olarak ne göndereyim?|18|
|Görevlerin ayrıntıları ve kanıtları nerede?|20, her kartın kendi kimliği altında|

**Sözlük.** SIL, yazılım bileşenlerinin simülasyonda birlikte denenmesi. HIL, gerçek hedef donanımının ölçümlü test düzeneğine katılması. Truth, simülatörün iç gerçek durumu. Estimate, aracın gözlemlerden çıkardığı durum. Host, masaüstünde çalışabilen yürütücü süreç. Hakem, sonuçları bağımsız hesaplayan gözlemci. ACK, bir işlemin kayıtlı yanıtı. OOD, değerlendirilmiş veri dağılımının dışı. ADR, gerekçeli mimari karar kaydı. Kanıt paketi, bir başkasının iddiayı aynı girdilerle tekrar denemesini sağlayan kayıt.

**Yetki sırası.** Kullanıcının gömülü sınırı ve proje güvenlik kuralları bağlayıcıdır. Depo ana README’si M00–M09 kabul defteridir. `COGNITION.md` bilişsel kapıları tanımlar. Bu plan yürütme sırasını ve ürün kapsamını genişletir. Arşivdeki bir satır yeni yetki vermez. Eski görevlerdeki kontrol, ARM, kuvvet ve nötrleme terimleri yalnız ilgili test kipinde okunur. Uyuşmazlıkta fiziksel çıkışı kapalı tut, farkı dosya ve testle göster, kararı sessizce değiştirme.

## 02 • Başlangıç çizgisi ve teknik borç

Referans [TunahanDso/Hydronom 9f9ab050](https://github.com/TunahanDso/Hydronom/tree/9f9ab0509024538491730c0a27e4d9f078dcccab) · `development/f01-f02-core`. Aşağıdaki durum bu kesite aittir. Yeni HEAD’de değişen dosyaları yeniden doğrula. Kullanıcının makinesinde commit edilmemiş çalışma GitHub’dan görülemez.

|Kanıt veya gözlem|Sonuç|Açılacak iş|
|---|---|---|
|`docs/architecture/HYDRONOM_ENGINEERING_BACKLOG.md` içinde 60 kimlik|İlk konuşmadaki 54 sayısı eski. 11 kartta tamamlanma kaydı var. Bunlar yeniden uygulanmayacak.|11 kaydın kanıtını bağla, eski ve yeni kabulü ayrı tut.|
|[CI 52161668570](https://github.com/TunahanDso/Hydronom/actions/runs/52161668570) Windows, Ubuntu ve web işleri başarılı|O commit için mevcut işlerin geçtiği biliniyor.|Yeni SIL, model, ekran ve HIL testleri ayrı iş olarak açılır.|
|`src/Hydronom.Runtime/ProgramParts/Program.Modules.cs` yaklaşık 104–142|İncelenen kompozisyonda MockMotorController seçiliyor, seri sürücü reddediliyor. Aktüatör adı fiziksel sürüş kanıtı sağlamıyor.|B01 ile tüm alternatif başlangıç yollarını da tara.|
|`Actuators/ActuatorManager.cs` yaklaşık 174–303|NO_THRUSTERS dalında ApplyAsync çağrısı var. Önceki çıkışın tekrarlandığı henüz kanıtlanmadı.|B02 iki ardışık adımla yan etkiyi ölçer.|
|`Program.cs` yaklaşık 727–915, `SimulationControlState` ve telemetri yolu|Simülasyon durumu veya dış poz kontrolü besleyebilir. Füzyonun çalışması, kararın onu tükettiğini tek başına göstermiyor.|S01–S06 ile kaynağı ve nedenselliği ölç.|
|F04-01 profil bağlama çalışması|4 N gibi doğrudan test girişleri bağlama ve tahsis için değerlidir. Görevden başlayan çevrimi ayrıca yürüt.|F04-02–05 ve S04.|
|`hydrust/README.md`, `hydrust/docs/hr1.md`|Taşınabilir çekirdek, kalp atışı ve deneysel çerçeve mevcut. HR/1 içinde hareket hedefi yok.|L01–08 ve H01–09.|
|`Hydronom.Contracts` V1 ve Gateway DTO’ları|Üst sistemde sürüm ve kaynak sözleşmeleri var. Rust ile bayt uyumluluğu ayrıca ispatlanacak.|L08, F07, O02.|
|`archive/development/0043…` ve `COGNITION.md`|C01 için sınırlı gölge deney kaydı var.|C02–C10 için ayrı veri, model, hesaplama ve kabul.|
|Eski F05-04 ve F06-03 metinleri|Demirağ kara aracı olarak anılmış.|Bu planda UGV ARAZİ, VTOL Demirağ. Eski dosya ve kimlikleri otomatik yeniden adlandırma.|

**Sayım.** 60 korunan kimlik + 100 V2.0 kartı + 8 Active Digital Twin kartı = 168. Bunların 163’ü yazılım, 5’i dış kabul. 11 tarihsel kayıt ve 43 R1/R2 CI kabul kaydı (toplam 54); 109 açık yazılım görevi ve 5 dış kabul. İşlerin büyüklükleri farklı olduğundan görev oranı ürün olgunluğu yüzdesine çevrilmez. V2.0 ve V2.1 ek kartlarının bir kısmı ürün tasarım önerisidir. Hepsi mevcut bir kod kusuru iddiası taşımaz.

**İlk oturum.** `git status --short --branch`, `git rev-parse HEAD`, `git branch -vv` ve `git diff --stat` ile çalışma alanını kaydet. İzlenmeyenlerin adlarını incele. `git fetch origin` sonrası uzak dal ile ortak ata ve iki tarafın farkını belirle. Yerel dal `development` olabilir. Uzak dalı adıyla doğrula. Geliştiricinin işini silme, otomatik stash veya rebase yapma. Yeni özelliği eski diff’le karıştırma. Başlangıç testinin bozuk olması halinde mevcut hatayı yeni hatadan ayır.

V2.1 · R2 kapanış kaydı: [6f22d4c9](https://github.com/TunahanDso/Hydronom/commit/6f22d4c98ff847911baa2ccf66449b3468ad68d6), [CI 52237144405](https://github.com/TunahanDso/Hydronom/actions/runs/52237144405) (Windows, Ubuntu, Web başarılı). Kullanıcının kabul raporu 53 proje, 184 xUnit, 34 Rust, 32 smoke bildirir; tümü bağımsız yeniden çalıştırılmadı. R1/R2: 54 kayıtlı kapalı kart; R3 başlangıcı HYD-F13-03. Yazılım kabulü saha kabulü değildir.

## 03 • Ekosistemin hedef haritası

```mermaid
flowchart TD
 A["Studio · .NET ve Avalonia"] --> C["Ops Gateway"]
 B["Web Ops · tarayıcı"] --> C
 C --> D["Runtime · görev ve yetki"]
 D --> E["Core · dünya ve karar"]
 F["AI · öneri ve belirsizlik"] --> E
 E --> G["Doğrulanmış hareket hedefi"]
 G --> H["HydroLink"]
 H --> I["HydRust · yerel takip ve veto"]
 I --> J["SIL · sanal cihaz ve fizik"]
 I --> K["Ayrı kabul · hedef adaptörü"]
 J --> L["Ölçüm ve sağlık"]
 K --> L
 L --> H
 H --> M["Zaman uyumu ve füzyon"]
 M --> E
 D --> N["Kayıt ve deney deposu"]
 N --> O["Rust wgpu · sahne ve video"]
 O --> A
```

Oklar veri akışıdır. Bunlar derleme referansı oluşturma talimatı vermez. Sanal cihaz ve hedef adaptörü birbirini dışlayan seçeneklerdir. Operatör yetkisi Gateway’den, görevin uygulanabilirliği Runtime’dan, yerel yürütme izni HydRust’tan gelir. Her katman isteği sınırlandırabilir. Üst katman alttakinin ret kararını kaldıramaz.

|Modül|Hedef sahibi|Giriş ve çıkış|Geçiş ve sınır testi|
|---|---|---|---|
|Core ve Tasks|Hydronom|Niyet, yetenek, durum → görev, rota, hedef|UI, sürücü, somut taşıma ve render referansını reddet.|
|RuntimeAutonomyHost|Hydronom|Zamanlanmış olay → bir karar kaydı|Program ve test aynı Step yolunu çağırır.|
|Analysis, AdvancedDecision ve planlayıcı|Hydronom|Dünya, belirsizlik, enerji → gerekçeli aday|Bir adayın hangi ölçümden türediği görülebilir.|
|PlatformControlModule|İşlevi böl|Yüksek seviyede izlenecek hız, poz veya koridor. Hızlı takip yerelde.|Fiziksel kipte C# üzerinden kanal veya motor çıktısı üretilemez.|
|SafetyLimiter ve ActuationGate|Politika Hydronom, son veto HydRust|Görev yetkisi ve hareket zarfı → sınırlandırma veya ret|Her veto tek başına çalışır. Simülasyon kapısı gerçek cihaz hakkı üretmez.|
|ActuatorManager ve Program.Thrusters|C# referans simülasyon adaptörü|Deney kuvveti → sanal tahsis ve artık hata|Kaynak gözlemi alındıktan sonra gerçek yürütme yolundan erişilemez.|
|Program.Bootstrap|Hydronom|Seçilen profil ve geçersiz kılımlar → doğrulanmış yapı|Eksik veri sessizce başka araçtan alınmaz.|
|Program.RuntimeTelemetry|Hydronom|Ölçüm ve sağlık → birleştirilmiş görünüm|Eksik zaman, fiziksel kaynak veya güven uydurulmaz.|
|Sim sensörleri, PhysicsIntegrator|Hydronom.Simulation|Sanal uygulama → dinamik durum → gürültülü ölçüm|Truth yalnız sanal sensör ve hakeme açılır.|
|Fiziksel sensör ve ESC, servo, CAN, UART, SPI, I²C, PWM|HydRust hedef bağdaştırıcısı|Cihaz → zamanlı ölçüm ve hata. Yerel karar → fiziksel I/O|BSP ve pin bilgisi hedefe özgüdür. Core’da cihaz açma yok.|
|Hedef izleme, tahsis, yerel watchdog|HydRust çekirdeği|Hedef, ölçüm, yerel limit → izinli uygulama ve geri bildirim|Runtime durunca bağımsız yerel durum makinesi çalışır.|
|HydroLink|Ortak sözleşme|Sınırlı mesaj, kimlik, zaman, doğrulama ve yanıt|Aynı test vektörü Rust ve .NET’te aynı anlamı üretir.|
|Gateway ve GroundStation|Hydronom operasyon|Erişim, araç kaydı, oturum, komut sonucu|İki operatör aynı anda tekil yetki alamaz.|
|Studio, Web, CLI|İstemci|Ortak servisler → proje, deney, izleme|UI kapanınca otonomi döngüsü yaşamaya devam eder.|
|Rust viz|Görselleştirme|Sahne deltasından kare|HydRust’tan bağımsız derlenir. GPU kaybı görevi etkilemez.|

### Üç ayrı profil görünümü

1. **Yetenek görünümü** hareket serbestliklerini, ölçülebilir büyüklükleri, geçerli hedef türlerini, referans çerçevelerini ve enerji bütçesini tanımlar. Planlayıcı bunu okur. Araç adı ile if zinciri kurulmaz.
2. **Dijital ikiz görünümü** geometriyi, kütleyi, ataleti, sürüklenmeyi, itki eğrisini, batarya ve sanal sensör modellerini taşır. Veri kaynağı, ölçüm tarihi, tolerans ve kalibrasyon aralığı saklanır.
3. **Cihaz görünümü** mantıksal kimliği gerçek donanım kanalına, sürücü sürümüne ve yerel sınıra bağlar. HydRust tarafında kalır. Bilinmeyen kanalı sıra numarasından türetme. Profil özeti değiştiğinde önceki oturumun eşlemesini iptal et.

Yeni bir araç ekleme sınavında profil, yetenek, fizik eklentisi, sanal sensör ve gerekirse HydRust adaptörü eklenir. Görev çekirdeğinde marka veya araç adına özel koşul eklenmesi inceleme gerektirir. Donanım bağımsızlığı ile her aracın her görevi yapabilmesi farklı iddialardır. Uygulanamayan görev açıklamalı reddedilmelidir.

## 04 • Yetki, kip ve güven sınırları

|Kip|Durumun kaynağı|Tek yürütücü|Neyi kanıtlar?|
|---|---|---|---|
|Reference SIL|Truth açık ve etiketli|C# referans adaptörü|Eski davranış ve profil regresyonu|
|Estimated SIL|Yalnız kestirim|Sanal karşılaştırma adaptörü|Gözlemden karara nedensellik|
|Integrated SIL|Yalnız kestirim|HydroLink üzerinden HydRust Host ve sanal yük|İki gerçek yazılım sürecinin birlikte çalışması|
|Replay|Kayıtlı olaylar|Çıkış kapalı|Olayı inceleme ve izole yeniden hesaplama|
|Shadow|Kopyalanmış gözlem|Öneriler kayıtla sınırlı|Adayın etkisiz karşılaştırması|
|HIL|Onaylı deney ölçümleri|Ayrı izinli HydRust hedefi|Sadece o düzenek ve sürüm için kanıt|
|Field|Onaylı araçtan ölçüm|Yetkilendirilmiş yerel hedef|Sadece ölçülen koşul ve araç için saha kanıtı|

```mermaid
flowchart TD
 A["Görev taslağı"] --> B["Şema, yetenek, dünya ve enerji"]
 B --> C["Revizyona bağlı operatör onayı"]
 C --> D["Runtime sahipliği ve tazelik"]
 D --> E["Süreli hareket hedefi"]
 E --> F["HydRust yerel uygunluk"]
 F --> G["İzleme ve ölçüm"]
 G --> D
 B --> H["Gerekçeli ret"]
 D --> I["Askıya al veya sonlandır"]
 F --> I
 I --> J["Yeni değerlendirme"]
 J --> B
```

**Değişmez kurallar.** Varsayılan çıkış kapalı. Bir süreçte tek kip ve araç başına tek etkin uygulayıcı. Kipi değiştirmek için mevcut oturumu sonlandır, kuyrukları boşalt, yeni kimlik ve profil özetiyle yeniden değerlendir. Eski ACK yeni hedefi tamamlayamaz. Kullanıcı iptali ve yerel veto sıradan plan kuyruğunda bekletilmez. Yeni bağlantı otomatik hareket izni oluşturmaz. Bir uçuş aracı ile sualtı aracının güvenli durumu ayrı tehlike değerlendirmesi gerektirir. Her yerde sıfır çıkış dayatan bir kural türetme.

**Yanlış eşdeğerlikleri engelle.** Gönderildi, teslim edildi, kabul edildi, uygulandı, ölçüldü ve görev tamamlandı ayrı olaylardır. Örneğin hedef onayı geldiği halde ölçüm gecikebilir. İstemci sonuca “bilinmiyor” yazar, yeni işlem kimliğiyle aynı komutu otomatik göndermez. Durum sorgusu ve olay günlüğü ile uzlaşır. Görev tamamlanması bağımsız hedef koşullarına dayanır.


## 05 • Teslim sırası ve bağımlılık haritası

V2’de R harfi yeni teslim kümelerini ifade eder. Eski plandaki dört R kilometre taşını altı veya yediye kadar devam ettirerek yorumlama. Sürümleri raporlarken `V2/R2` biçimini kullan. F kodları kalıcıdır. Aynı kart birden fazla kapıya kanıt sağlayabilir, bir kez sayılır.

|Teslim|Kart|Operatörün göreceği sonuç|Çıkış engeli|
|---|---:|---|---|
|R1 · Sınırlar|18|Kaynağı, yetkiyi, görev revizyonunu ve tek uygulayıcıyı gösteren denetim|Eski hedef, belirsiz kaynak, gizli sürücü veya açıklanmayan profil|
|R2 · İlk tam çevrim|36|Gateway’den başlayan, kestirimle seyreden, Rust Host’tan dönen, kaydedilen yüzey görevi|Truth sızıntısı, atlanmış görev zinciri veya sekiz deneyden birinin eksikliği|
|R3 · Beş araç|38|Aynı görev API’si, ayrışan yetenekler, çevre modelleri ve arıza deneyleri|Bir ailede sahte dinamik, çözümsüz görev veya eksik kalibrasyon sınırı|
|R4 · Kullanıcı ürünü|30|Studio tasarım ve Ops, bağımsız Web Ops, 3B, video, rapor|İstemcilerde farklı yetki, eski veriyle canlı görünüm veya GPU bağımlı otonomi|
|R5 · AI|21|Model defteri, laboratuvar, gölge karşılaştırması ve gerekçeli aktivasyon|Test verisi sızıntısı, doğrulanmamış model, ölçülmemiş maliyet veya doğrudan yetki|
|R6 · Filo|8|Heterojen araçların koordinasyonu, ayrışma ve yeniden birleşme|Çift sahiplik veya kopmada merkezi sunucuya bağımlı yerel güvenlik|
|R7 · Dağıtılabilir ürün|12|Temiz kurulum, yeni profil, SDK, çevrimdışı çalışma, uzun koşu ve geri alma|Sürüm kanıtı, bağımsız kullanıcı provası veya destek sınırı eksik|
|HIL · Dış kabul|5|Hedef ve araç bazlı ölçüm raporları|Gerçek ölçüm, izin, bağımsız değerlendirme veya uygun düzenek eksik|

```mermaid
flowchart TD
 A["R1 · Sorumluluklar ve testler"] --> B["R2 · Runtime ve kestirim"]
 A --> C["R2 · HydroLink ve HydRust Host"]
 A --> D["R2 · Fizik, kayıt, Gateway"]
 B --> E["S03–S06 · Birleşik kabul"]
 C --> E
 D --> E
 E --> F["R3 · Beş araç"]
 E --> G["R4 · Studio ve Ops"]
 F --> H["R5 · Öğrenme ve karşılaştırma"]
 G --> H
 H --> I["R6 · Ortak görev"]
 I --> J["R7 · Temiz kurulum ve sürüm"]
 C --> K["X01–04 · Hedef ve HIL"]
 J --> L["X05 · Araç başına karar"]
 K --> L
```

Şema teslimlerin birbirine sağladığı ana girdileri gösterir. Kart bağımlılıkları ayrıntılı yürütme kuralıdır. Rakamlar bitiş sırasını tanımlar. Örneğin Studio çalışma alanı, gereken kimlik ve sözleşmeler hazır olunca erkenden yapılabilir. R4 kabulü önceki teslimlerin sonuçlarını da gerektirir.

### İlk dört çalışma paketi

1. **B01** için üretim girişleri ve test girişlerini ayrı çiz. Program başlatma, servis seçimi, kaynak değişimi, kontrol isteği, Apply ve telemetri zincirini dosya ve sembolle kaydet. Alternatif giriş noktalarına, örnek uygulamalara ve config değişikliklerine de bak. Sadece belge üreterek kartı kapatma. Negatif bağımlılık deneyi gereklidir.
2. **B02–04** için üç küçük değişiklik yap. Önce boş çıkışın geri dönmesini test et. Sonra görev kabiliyetiyle ölçüm geçerliliğini ilişkilendir. Son olarak profil üzerindeki kanal, yetenek ve simülasyon verilerini ayrıştır. Her adımda son çalışan referans davranışıyla fark raporu al.
3. **F02-03 ve F07-01** için UTF-8 ve tek komut doğrulaması ile güven sınırı belgesini tamamla. B05’e gelmeden önce bağımlılıkların kanıtını yeniden kontrol et. **B05** yarış koşulunu zorla oluştursun. Plan üretimi ve yayın arasında iptal ekle.
4. **F04-02, L01, F13-01 ve F06-01** için ortak örnek koşunun alanlarını sabitle. Çalıştırıcı, protokol, kayıt ve fizik ayrı geliştirilebilir. Aynı anda iki işin aynı Program.cs bölümünü yeniden yazmasına izin verme. İlk birleşimi büyük bir görsel ürün tamamlanana kadar erteleme.

### Mevcut kabul defteriyle çapraz eşleştirme

|Kapı|V2 kanıtı|Kapıyı tek başına kapatamayacak çıktı|
|---|---|---|
|M00|Korunan başlangıç ve mevcut regresyonlar|Yeni taslak|
|M01|B01–05, F01–02, görev ve bağımlılık envanteri|Yalnız sınıf listesi|
|M02|F03, L01–05, F13, kaynak ve saat kanıtı|Yalnız DTO|
|M03|H01–09, L06–08 ile taşınabilir yürütme|Host derlemesiyle fiziksel hedef iddiası|
|M04|F07, L07, H02–03, H07, O01–02|Yalnız giriş ekranı|
|M05|S01–02, P01–03, F05-02, A02–05|Truth ile çalışan plan|
|M06|F04–06, P04–08, S03–06 ve beş araç|Kinematik rota animasyonu|
|M07|F08–10, U, Z, O ve bağımsız prova|Ekran görüntüsü|
|M08|X01–04, referans ve alternatif hedef ölçümü|SIL veya çapraz derleme|
|M09|R5–7, X05 ve kapsamı belirli C10|Yalnız yazılım sürümü|

## 06 • Otonomi çekirdeği ve nedensellik

Her araç için bir görev niyeti ve bir kabul edilmiş durum geçmişi bulunur. Algılama, planlama, karar, tanılama ve AI farklı hızlarda çalışabilir. Aynı anda herkesin değiştirdiği bir durum nesnesi kullanılmaz. Her üretici sürümlü aday yazar. İlgili sahip doğrular ve yeni görüntüyü yayımlar. Tek adımlı test bunları deterministik sırada sürer. Canlı çalışma bütün işleri en yavaş hizmeti bekleyen bir döngüye hapsetmez.

```mermaid
flowchart TD
 A["Çevre ve sanal araç"] --> B["Sensör modeli ve gecikme"]
 B --> C["Örnek doğrulama ve zaman hizalama"]
 C --> D["Füzyon ve durum otoritesi"]
 D --> E["Algı, izler ve dünya"]
 E --> F["Görev, analiz ve plan"]
 F --> G["Karar, politika ve hedef"]
 G --> H["HydroLink ve HydRust Host"]
 H --> I["Sanal uygulama ve geri bildirim"]
 I --> A
 A --> J["Bağımsız truth hakemi"]
 D --> J
 G --> J
 J --> K["Sonuç, hata ve iz dosyası"]
```

### Bir karar adımının kesin sırası

1. Aktif araç, çalışma kipi, oturum, saat alanı ve adım numarasını dondur. Ölçüm yakalama, ulaşma, değerlendirme ve gönderim zamanını ayrı tut. Bir sonraki adıma ait örneği kullanma.
2. Aynı gözlemin iki kaynaktan kopyalanmasını algıla. Kaynağı, montajı, birimi ve koordinat dönüşümü uyuşmayan gözlemi karantinaya al. Zaman eşleme belirsizliği ölçüm toleransını aşarsa eksik kabul et.
3. Ölçümleri kovaryans, çapraz ilişki, yaş ve geçerlilikle birleştir. Durum kabul yetkilisi her bileşene kaynak ve dayanak zamanı iliştirir. Zamanında gelmiş yeni bir IMU örneği eski konumu tazelemez.
4. Dünya modeli iz kimliğini, hızını, son gözlemi ve belirsizliğini günceller. Bilinmeyen alan ile boş olduğu ölçülmüş alan ayrılır. Harita ve odometri dönüşümünü gözlem zamanında çöz. Ani harita düzeltmesini fiziksel hız sanma.
5. Görev yürütücüsü gereksinim, öncelik, süre, enerji ve sonuç koşullarına bakar. Analiz riskleri çıkarır. Planlayıcı mevcut kısıtlarda aday üretir. Karar bileşeni seçtiği adayı ve reddettiklerinin gerekçesini yazar. Aday kalmadıysa açık sonuç üret.
6. Yönlendirme geçerli eksenler için süreli hedef önerir. SafetyLimiter politika zarfını uygular. Son yayın anında görev, dünya, profil, sahip ve durum sürümlerini tekrar karşılaştır. Değişmişse eski hedefi bırak.
7. Yerel yürütücü kendi saatinde geçerlilik, ölçüm ve veto kontrolü yapar. Hedef uygulanabilirliğini değerlendirir. Yerel izleme ve tahsis sonrasında talep, sınırlanan çıktı ve varsa bağımsız ölçümü ayrıştırır.
8. Sanal dünyayı gerçekleşen sanal etki ile ilerlet. Sonraki gözlemi fiziksel modelden üret. Telemetri, kayıt ve AI kuyruklarına sınırlandırılmış kopyalar bırak. Hakemin doğru cevabından yeni karar üretme.

### Zaman ve geometri

|Alan|Kural|En değerli hata deneyi|
|---|---|---|
|Simülasyon|Adım ve epoch açık, tohumlar sensör başına ayrı|İşletim sistemi saatini farklı tut, karar izi aynı kalsın.|
|Canlı süre|Yerel monotonik sayaç kullan. UTC’yi gözlem ve korelasyon için sakla.|UTC geri gidince kirayı uzatma.|
|Replay|Kaydın alan ve zamanına bağlı sanal saat|Geri sarma yeni oturum açar. AI belleği ve bekleyen hedefler temizlenir.|
|Dönüşüm|map → odom → base_link → sensor_link. Dünya ENU, gövde FLU. NED, FRD ve optik açık dönüşüm gerektirir.|Bir noktaya öteleme uygulanır, hız vektörüne uygulanmaz. Dönüşümün tersi girişe döner.|
|Birim|m, s, rad, kg, N, N·m. Kullanıcı ekranı dönüştürür.|Derece girişi bir kez çevrilir. NaN, sonsuz ve iki kez uygulanmış çevrim yakalanır.|
|Kaynak|Fiziksel, simülasyon gerçeği, simülasyon kestirimi, replay ayrı|Kayıttan okunan fiziksel ölçüm canlı ölçüm olarak yayınlanmaz.|

**Görev yetenek örneği.** Küresel rota yatay konum ve uygun yön bilgisi gerektirir. Göreli derinlik koruma geçerli derinlik ve profile göre düşey hız veya gözlenebilirlik ister. Kameranın görünür olması mutlak konum güveni sağlamaz. Gerekli bileşenler her görev düğümünde yazılıdır. Bir ölçüm kaybı uygun alt görevi sürdürebilirken başka birini durdurabilir. F05-01’deki GPS kaybı deneyi özellikle küresel rota içindir.

### Görev yaşam döngüsü

```mermaid
flowchart TD
 A["Taslak"] --> B["Doğrulandı"]
 B --> C["Onay bekliyor"]
 C --> D["Hazır"]
 D --> E["Çalışıyor"]
 E --> F["Koşullar sağlandı"]
 F --> G["Tamamlandı"]
 E --> H["Askıya alındı"]
 H --> B
 E --> I["İptal veya başarısızlık"]
 H --> I
```

Başarı için konumsal toleransın yanında gerekiyorsa yön, hız, bekleme süresi ve hedef sırası birlikte sağlanır. Bir örnekte eşik içine düşmek yeterli olmayabilir. Zaman aşımı, iptal ve erişilemez hedef ayrı bitişlerdir. Eski revizyondan gelen plan yeni görevde kullanılamaz. Kesintiden sonra kayıt açılır, sürdürme ön koşulları yeniden değerlendirilir.

## 07 • HydroLink ve HydRust geçişi

### Sürüm sınırı

Mevcut HR/1 deneysel çerçevesinde HR işareti, sürüm, tip, little-endian sıra, uzunluk, en çok 256 bayt yük ve CRC bulunur. Tipler heartbeat, durum, sensör örneğidir. `48520101785634120000e8b7` eski kalp atışı uyumluluk örneğidir. CRC kaza kaynaklı bozulmayı saptar. Kimlik doğrulama veya hareket yetkisi sağlamaz. Durum ve örnek yüklerinin anlamı ayrıca tanımlanmalı. Büyük görüntü ve taramalar bu çerçeveye zorlanmamalı.

**L01 kararı öncesi** yeni tip numarası, kablo biçimi veya yetki protokolü icat ederek yayımlama. Aşağıdaki adlar mantıksal taslaklardır. Bunların anlamları kabul edildiğinde iki dil için aynı şemadan örnek ve sınır testleri üret. HTTP veya JSON sözleşmesiyle sınırlı cihaz mesajının birebir aynı olmasını şart koşma. Dönüşüm kaybını raporla.

|Mantıksal aile|Zorunlu anlam|Hatalı durumda|
|---|---|---|
|Tanıtım|Araç, uç, oturum, protokol, profil özeti, yetenek ve sürüm|Uyuşmazlıkta yalnız tanı|
|Gözlem|Örnek kimliği, yakalama sayacı, birim, eksen, kalite, kalibrasyon|Gerekçeli ret ve sayaç|
|Sağlık|Yerel kip, kaynak bütçesi, bağlantı yaşı, kilitli hata, ölçüm durumu|Eksik alan bilinmiyor|
|Hedef|Korelasyon, geçerlilik, değiştirilen hedef, izinli eksenler, referans|Eski veya belirsiz hedef yürütülmez|
|Yanıt|İşlem kimliği, durum, gerekçe, yerel zaman, uygulama kanıtı|Tekrar teslim yan etkiyi yenilemez|
|Saat ilişkisi|Epoch, eşleme, hata üst sınırı, geçerlilik|Kabul edilemez belirsizlikte zamanlı işlem reddi|
|Büyük akış|Çerçeve ve tarama kimliği, bütünlük, eksik parça durumu|Tamamlanmayan tarama geçerli ölçüm sayılmaz|

Örnek aşağıda bir **SIL test girdisi** olarak verilmiştir. Mevcut seri protokolde veya canlı cihazda gönderilebilir komut değildir.

```json
{
  "exampleOnly": true,
  "domain": "SimulationEstimated",
  "vehicleId": "surface-lab-01",
  "session": "trial-008",
  "profileRevision": 4,
  "missionRevision": 7,
  "stateRevision": 321,
  "worldRevision": 56,
  "decisionId": "trial-008/d/87",
  "intent": { "kind": "FollowCorridor", "frame": "map", "routeRef": "route-2" },
  "validity": { "clock": "simulation", "firstTick": 87, "endExclusive": 90 },
  "expect": ["validate", "recordOutcome", "noPhysicalOutput"]
}
```

Adım 89’da teslim edilen uygun hedef değerlendirilebilir. 90’da süre dolmuştur. 88’de görev revizyonunu 8’e yükseltmek hedefi daha erken geçersiz kılar. Aynı kimliğin farklı içerikle gelişi çakışmadır. Bu sınavı .NET üretici, Rust alıcı ve kayıt tekrarında aynı beklenen sonuçlarla çalıştır.

### HydRust ürün katmanları

- **Taşınabilir çekirdek** sınırlı veri yapıları, belirgin durum geçişleri, yerel sayaç ve hata kaydı. Platform API’si çekirdek içine girmez. Her giriş için zaman ve bellek üst sınırı ölçülebilir olmalı.
- **Host** normal bilgisayarda ayrı çalışan süreçtir. Gerçek protokol okuyucusu ve yerel karar mantığını sanal saat ve yük ile bağlar. Elle olumlu ACK döndüren test ikamesi birleşik kabulde yasaktır.
- **Hedef adaptörü** cihaz keşfi, sürücü, zaman damgası, yerel girdi ve sistem kaynaklarından sorumludur. D315-1 ve Jetson AGX Orin, Linux AArch64 ile Cortex-R5/SPE yaklaşımı bir referans seçeneğidir. BSP ve çalışma zamanı desteği X01’de doğrulanır. Alternatif MCU veya RTOS aynı çekirdek testlerinden geçer.
- **Emniyet denetimi** bağlantı kaybı, durmuş sayaç, yerel arıza ve yeniden başlatma için bağımsızdır. Son iyi mesajın yaşıyla son geçerli hedefin yaşı ayrılır. Kalp atışı tek başına hedefin süresini uzatamaz. Yerel kilit, uzaktan gelen sıradan trafikle silinmez.

**Dört kopma deneyini ayır.** Tarayıcı kapanması operatör oturumunu, Gateway kesilmesi üst bağlantıyı, Runtime çökmesi hedef yenilemeyi, HydRust yeniden başlaması yerel oturumun tamamını etkiler. Her biri için başlangıç durumu, algılama zamanı, beklenen yerel politika, son geçerli kayıt ve yeniden yetkilendirme adımı ayrı ölçülür. Birinci deney dördüncünün yerine kullanılamaz.


## 08 • İlk dikey teslim ve sekiz zorunlu deney

### S03 için tekrar edilebilir laboratuvar senaryosu

Önce depoda gerçekten bulunan doğrulanmış yüzey profilini seç. Kullanıma hazır Mavera profili yoksa koşuyu `surface-lab-01` olarak adlandır. Mavera adı M01–04 kabulüyle kazanılır. Geometri, sensörler, yerel izleme kapasitesi ve dönüş yarıçapı için uygunluğu koşudan önce hesapla. Aşağıdaki sayılar başlangıç laboratuvar önerisidir. Ölçülmüş kapasite veya gerçek araç ayarı anlamı taşımaz.

|Parametre|İlk SIL örneği|Kayıt kuralı|
|---|---|---|
|Düzlem ve başlangıç|Yerel ENU, (0,0) m, yön +X|Dünya ve gövde dönüşümü kayıtlı|
|Rota|(8,0), (8,6), (2,6) m|Kapılar sırayla, sonradan eşiği değiştirme|
|Hakem örneği|Yarıçap 0,75 m içinde art arda 1 s, toplam en çok 180 s simülasyon|Profil uygun değilse deney öncesinde ayrı revizyon çıkar|
|Zaman|Fizik için 10 ms, yüksek seviye karar için 100 ms örnek adım|Her alt sistemin gerçek güncelleme zamanını kaydet|
|Sensör|Örnek GPS 5 Hz, IMU 20 Hz. Ekler profile bağlı|Örnekleme, gecikme, kayıp ve gürültü ayrı tohum|
|Tekrar|Ön prova 17, 29 ve 47. Regresyon ve saklı sınama kümeleri ayrı|Başarısız tohumu silme, iyi tohumu seçerek raporlama|
|Bozulma|İkinci hedefe yaklaşırken önceden tanımlanmış GNSS boşluğu|Kısa boşluk ile güven bütçesini aşan uzun boşluğu karşılaştır|

1. Boş çalışma dizini, benzersiz bağlantı noktaları, kapalı fiziksel adaptör ve kayıt manifesti oluştur. Servisler gerçekten hazır sinyali vermeden teste başlama.
2. Gateway, Runtime, HydRust Host ve simülasyonu aç. Süreçlerin sürüm, domain, araç ve oturum anlaşmasını kaydet. Uygulama sınıflarını atlayarak doğrudan kuvvet gönderme.
3. Aynı operatör API’sinden görevi tanımla, doğrula ve simülasyon onayını kaydet. İlk adımda yeterli ölçüm yoksa neden beklediğini raporla.
4. Gözlem → durum → görev → plan → hedef → yerel yanıt → sanal etki → yeni gözlem zincirinde her geçişi kimlik ve zamanla birleştir. En az iki ardışık neden-sonuç çevrimini denetle ve görevi sonuna kadar çalıştır.
5. Karar tarafına truth erişimi isteyince hata veren bir test okuyucusu yerleştir. Hakem kendi kanalından konum hatası, geçiş sırası, süre, ihlal, enerji ve son durumu hesaplasın.
6. Aynı senaryonun gözlemlerinden birinde kabul edilebilir konum farkı oluştur. İlk farklı karara kadar truth aynı tutulur. Kestirim ve plan etkisi beklenen yönde değişmeli. Büyük aykırı değerde ret gözlenmeli.
7. Süre sınırına gelince açık başarısızlık yaz. Başarıyı süreç çıkış kodundan çıkarsama. Süreçleri kapat, açık bağlantı ve geçici dosyaları denetle, kayıtları geri açarak ilk ve son olayı eşleştir.

### ACC-E2E kabul matrisi

Her satır için ayrı test ID, ön koşul, enjekte edilen hata, beklenen olay sırası, gözlenen sonuç ve ham iz adresi gerekir. F04’te referans, F05 ve S02’de kestirim, S04’te bütünleşik yürütme kanıtlarını ayrı sütunlarla tut.

|ID|Deney|Bağımsız geçme koşulu|Yanıltıcı başarı örneği|
|---|---|---|---|
|01|Çok hedefli görev|Hakemin tüm kapıları sırayla doğrulaması, revizyon birliği, ölçüm kaynaklı karar|Kinematik yürütücünün önceden çizilmiş yolu oynatması|
|02|Bozuk ölçüm|Yanlış araç, zaman, NaN ve çerçeve reddedilir. Son iyi örnek yaşı aynen ilerler.|Genel durumu taze gösteren yeni paket|
|03|Bayat veri|Eşikten hemen önce, eşikte ve hemen sonra davranış tanımlıdır. Kontrol ve gösterim eskimesi ayrı test edilir.|Yalnız ekranda sarı renk|
|04|Kısıt ve veto|Kiralama bittiğinde, geçersiz adımda ve yerel ret halinde yeni yetkisiz uygulama sıfır.|Gönderim logunda durdurma yazması|
|05|İptal ve yeni görev|Yayın öncesi/sonrası iptal, eski onay ve geç cevap denenir. Yeni revizyonda eski hedef yeniden uygulanmaz.|Sadece görev adının değişmesi|
|06|Doyum|İleri/geri asimetrisi, arızalı eleman, boş küme ve ulaşılmaz talepte gerçekleşen sanal etki ile rapor uyuşur.|İstenen kuvveti gerçekleşmiş kabul etme|
|07|Kapanma ve kurtarma|Aktif görevde süreç kesilir. Yerel politika ve kayıt kurtarımı ölçülür. Yeni süreç eski yetkiyi devralmaz.|Boştaki süreci kapatma|
|08|Tekrar|Aynı ortamda karar kimlikleri ve sırası yeniden üretilir. Kasıtlı fark ilk yanlış adımda bulunur. Canlı çıkış sıfır.|Kaydedilmiş videonun tekrar oynatılması|

Bir başarısızlıkta kayıt önce veri kaynağına, sonra seçilen durum sürümüne, ardından plan ve yerel yanıta kadar izlenir. Hakem ve ürün aynı başarı fonksiyonunu kullanırsa aynı hata iki tarafta da görünmeyebilir. Hakem için ayrı küçük analitik örnekler ve bilerek bozulan sonuçlar ekle.

## 09 • Fizik, algılama ve dijital ikiz doğruluğu

**Modelin iddiasını sınırla.** Her model için koordinat kökeni, denklemlerin geçerli olduğu hız ve çevre aralığı, bilinmeyen parametreler, veri kökeni ve geçerlilik tarihi saklanır. Geometrik CAD dosyasından malzeme, kütle dağılımı veya sürüklenme otomatik doğru kabul edilmez. Ölçülmemiş parametreleri varsayım olarak işaretle.

### Active Digital Twin · V2.1

Active Digital Twin, Hydronom üzerinde canlı kestirimi nominal fizik ve gözlemlerle senkronize edip ileriye dönük sanal adaylar üretir; C01–C10 modelleri yalnız doğrulanmış, sürümlü ve bütçeli uzantılar olarak bağlanır. Sanal ikizin tahminleri gözlem değildir; izole rollout cihaz veya komut yetkisi edinmez. Gölge kipinde karar etkisi sıfır; Predictive SIL nedensel etkiyi ölçer; yetkili fiziksel öneri yalnız ayrı X kabulünden sonra. Klasik referans fallback'i ve tek yazıcı/yerel veto korunur. Canlı ağırlık veya kalıcı profil mutasyonu onaysız yapılamaz. Çevrim içi durum/çevre kestirimi ile offline model kalibrasyonu ayrıdır. Beş aile için ayrı model geçerliliği ve süre/hafıza bütçesi ölçülür; UI ve GPU kaybı kritik döngüyü engellemez.

```mermaid
flowchart LR
 O["Ölçüm + HydRust geri bildirim"] --> E["Kabul edilmiş Estimate"]
 E --> T["Active Twin · senkron"]
 T --> P["İzole nominal/AI rollout"]
 P --> D["Runtime karar ve güvenlik"]
 D --> L["HydroLink"]
 L --> H["HydRust yerel veto"]
 H --> O
 P --> A["Arşiv + Studio/Web Ops"]
 E --> D
```

8 görev: R3 ADT-01–04, R4 ADT-07, R5 ADT-05–06, R7 ADT-08. ADT-08, F15-03 yazılım sürüm kabulünün ve X04/HIL provası için yazılım öncülüdür. Fiziksel X04/X05 kabulü ADT-08'in öncülü değildir. ADT-07 R4 nominal görünümü teslim eder; AI öneri/ret görünümü R5 entegrasyonundan sonra ADT-08'de doğrulanır.

### Model geliştirme sırası

1. Serbest hareket, sabit kuvvet, sıfır net tork ve tek eksen dönme için analitik referans yaz. Dönüş matrisinin yönünü, quaternion normunu, ağırlık ve kaldırma noktalarının moment kolunu kontrol et.
2. Sayısal integratörü sabit ve yarım adımla karşılaştır. Keskin temas ve doygunluk dışında adım küçüldükçe yakınsamayı ölç. Enerji eklenmeyen sürtünmeli örnekte mekanik enerjinin açıklanamayan büyümesini raporla.
3. İtki gecikmesi, ölü bölge, asimetri, sınırlı değişim hızı, kayıp kanal ve doygunluğu ayrı aç. İstenen, yerel olarak kabul edilen, simüle gerçekleşen ve ölçülmüş nicelikleri ayrı tut.
4. Çevreyi sürümlü alanlarla kur. Rüzgâr, akıntı, dalga, zemin, görünürlük ve manyetik sapma eklenebilir. Her alan kendi birim, uzay ve zaman çözünürlüğünü beyan eder. Harita boşluğu açıkça bilinmeyendir.
5. Sensör yakalama frekansı, miktar çözünürlüğü, sapma, gecikme, titreme, doygunluk, kör bölge, paket kaybı ve ortak arıza kaynaklarını modelle. Bir sensörde değişen rastgelelik başkasının dizisini kaydırmamalı.
6. Enerjiyi güç-zaman integrali ve kapasiteyle izle. İtki, hesaplama, iletişim ve yardımcı yüklerin katkısını ayır. Dönüş ve görev sonu rezervini plan başında ve yeniden planlamada değerlendir.
7. Kalibrasyon koşularını saklı sınama koşularından ayır. Aynı sürüşün komşu karelerini eğitim ve test arasında bölme. Birden çok parametre aynı eğriyi üretiyorsa tanımlanabilirlik sorunu yaz. Ölçüm yoksa sonuç “sentetik tutarlılık” seviyesinde kalır.

### Algıdan göreve

Algı katmanı LiDAR, kamera ve sonar gibi mevcut veya eklenecek kaynakları zaman damgalı gözlem olarak alır. Ham taramanın tamamlanma oranını, kamera iç parametrelerini, görüş konisini ve sensör-gövde dönüşümünün sürümünü sakla. Görüş dışı nesneyi yok saymakla alandan çıktığını doğrulamak farklı olaylardır.

İzleyici ilişkilendirme belirsizliğini, iz kaybını, tekrar yakalamayı ve aynı hedefe iki kimlik verilmesini ölçer. Bir algılama sonucu tek başına metrik konum oluşturmayabilir. Harita katmanında sabit engel, hareketli iz, kısıtlı bölge, gözlenmeyen alan ve tahmin ufku ayrı tutulur. Planlayıcı aracın dış ölçüsünü, dönüş yeteneğini, durum belirsizliğini ve rezervini hesaba katar. Rota bulunamazsa durumu açıkça bildirir.

|Ölçü|Hesap|Deneyde dikkat|
|---|---|---|
|Konum RMSE|Geçerli zaman çiftlerinde hata kareleri ortalamasının karekökü|Eksik örnek oranını birlikte yayımla.|
|Rota sapması|En yakın geçerli rota parçasına yanal mesafe|Kesişen rotada yanlış segmente atlamayı engelle.|
|Açıklık|Araç dış zarfı ile tehlike bölgesi arasındaki en küçük mesafe|Yalnız merkezi ölçme.|
|Görev başarısı|Geçen bağımsız koşu / planlanan geçerli koşu|Çöken koşuları kaybetme. Altyapı engellerini ayrıca say.|
|Enerji|Ortak zaman tabanında güç integrali, Wh|Yarım bırakılan görev düşük tüketimle kazanamaz.|
|Belirsizlik|Öngörülen aralığın gerçek kapsaması ve aralık genişliği|Aşırı geniş aralıkla kazanmayı engelle.|
|Süre|p50, p95, p99 ve en kötü gecikme, kaçan son tarih sayısı|Sadece ortalama raporlamak yasak.|

## 10 • Araç programları ve ortak gösterim

Aşağıdaki görevler sivil simülasyon içindir. Her aile için bir temiz, bir sınır ve bir arıza senaryosu asgari tabandır. Bunlar ölçülmüş gerçek araç performansı beyanı değildir. Profil dosyasındaki araç adı tek başına kabul sağlamaz.

### Mavera · yüzey aracı

- **Kurulum.** Gövde su hattı, kütle merkezi, yüzdürme, pervane veya dümen geometrisi, dönüş kabiliyeti, GPS ve IMU montajı, görüş alanı. Akıntıyı karaya göre hız ile suya göre hızı ayıracak biçimde kur.
- **Temel görev.** Durgun su, çapraz akıntı, sıralı kapılar, slalom, U dönüşü ve son bekleme. Hakem kapı düzlemini doğru yönde ve gövde zarfıyla geçtiğini denetler.
- **Bozulma.** Bir işaretin geçici örtülmesi, hatalı eşleşme, GNSS boşluğu, azaltılmış itki. Önceden bilinen parkur nesneleriyle algılananları ayrı katmanda tut.
- **Teslim.** Her kapının zamanı ve açıklığı, yanlış yön, kaçan işaret, dönüş alanı, enerji, gözlem kaynağı ve geri dönüş kararı. Harita ve 3B kamera aynı olayda durabilmeli.

### Derun · sualtı aracı

- **Kurulum.** Altı serbestlik derecesi, kaldırma ve ağırlık merkezi farkı, ek kütle, suya göre direnç, derinlik ölçüm yönü, yapılandırılmış itici geometrisi. Dünya Z yukarı ile pozitif derinliği arayüz sınırında dönüştür.
- **Temel görev.** Yüzeyden kontrollü derinlik hedefine geçiş, derinlik bandında bekleme ve uygun gözlemle tarama. Yatay konum kaynağı olmayan profilde küresel tarama başlamamalı.
- **Bozulma.** Su altında GPS yokluğu normal koşuldur. Derinlik sapması, gecikmiş sonar, varsa DVL kaybı ve sınırlı iletişimi ayrı çalıştır. Yatay belirsizliği sıfırlama.
- **Teslim.** Derinlik hatası, salınım, gözlenemeyen durum süreleri, kapsama güveni, kalan hareket yeteneği ve yerel karar izi. İletişim kesilince görev türüne göre onaylanmış sanal politikayı göster.

### ARAZİ · kara aracı

- **Kurulum.** Teker geometrisi, dönüş biçimi, yönlendirme sınırı, kütle merkezi, süspansiyon temsil seviyesi, zemin eğimi ve tutunma. Diferansiyel ve Ackermann için ayrı yetenek bildir.
- **Temel görev.** Eğimli koridor, dar dönüş, dur-kalk ve alternatif yol. Planın geometrik olarak sığdığı ancak aracın dönemediği bir karşı örnek hazırla.
- **Bozulma.** Teker odometrisi ilerlerken gövdenin kayması, kısmi engellenme, güncelliğini yitiren harita ve kapanan koridor. Kaymaya rağmen hedef tamamlandı denmemeli.
- **Teslim.** Dönüş yarıçapı, ilerleme, yanal kayma, en az açıklık, duruş bölgesi ve yeniden planlama gerekçesi. Teker sayacından bağımsız hakem şarttır.

### Demirağ · VTOL hava aracı

- **Kurulum.** Gövde ve kaldırma yüzeyleri, itki yönleri, ağırlık merkezi, hava yoğunluğu, rüzgâr, hız zarfı ve model geçerlilik sınırı profilde yazılır. Genel bir quadrotor profili yalnız ilk matematik deneyine yeter.
- **Temel görev.** Sanal dikey kalkış, askı, ileri uçuşa geçiş, gözlem rotası, yeniden dikey kipe geçiş ve tanımlı alanda sanal iniş. Her kipte giriş, çıkış ve başarısızlık ölçütü ayrı.
- **Bozulma.** Geçersiz hava hızı, rüzgâr değişimi ve geçiş modeli dışında kalma. Gerçekçi geçiş katsayısı bulunmuyorsa kapsam “askı modeli” olarak raporlanır ve V03 açık kalır.
- **Teslim.** Kipler arası süreklilik, irtifa ve rota sapması, enerji, uçuş zarfı ihlalleri, geçişin hangi veriye dayandığı ve iniş hakemi. Video görüntüsünden uçuşa uygunluk çıkarılmaz.

### Yelkin · otonom yelkenli

- **Kurulum.** Görünür ve gerçek rüzgâr, tekne hızı, yelken ve dümen etkisi, polar eğri, akıntı, sürüklenme ve yardımcı elektrik yükleri. Motorsuz araç geçerli bir yetenek profilidir.
- **Temel görev.** Rüzgâr üstü hedef, uygun tramola, değişken rüzgâr ve uzun süreli enerji bütçesi. Doğrudan ulaşılamayan hedef doğrultusuyla uygulanabilir seyir seçimini karşılaştır.
- **Bozulma.** Rüzgârsız dönem, yön algısı hatası, ağ kesilmesi ve enerji kazanımının azalması. Hedefe ilerleme imkânsızsa sahte hız veya yedek motor etkisi ekleme.
- **Teslim.** Hedef doğrultusunda net hız, tramola sayısı, enerji açığı, bağlantısız çalışma süreleri ve hava penceresi kararları. Uzun görevde zaman hızlandırmayı gerçek süreli yük testinden ayrı raporla.

### Ortak ürün vitrini

Studio’daki tek çalışma alanında beş aracı katalogdan seç. Aynı sahnede yüzey, sualtı, kıyı ve hava alanları ayrı geometriyle gösterilsin. Bir sivil göl araştırmasında Mavera yüzey ölçümü, Derun uygun bölgede sualtı gözlemi, ARAZİ kıyı taraması, Demirağ sanal üstten haritalama, Yelkin rüzgâr gözlemi alır. Görev bağımlılıklarını otonom çekirdekte sabit araç adlarına bağlama. Bir aracın kullanılamaz olması halinde zorunlu çıktının hangi kısmının artık üretilemediğini raporla. Filo tek bir başarı bayrağına indirgenmez.


## 11 • Studio, tasarım araçları ve Rust 3B motoru

**Karar sabit.** Masaüstü uygulaması .NET ve Avalonia’dır. Proje, düzenleyici, veri bağlama, operasyon ve kullanıcı akışları burada kalır. Sahne, GPU, aydınlatma ve çevrimdışı kare üretimi ayrı Rust + wgpu çalışma alanındadır. Gömülü Rust kütüphanesi ile render kodu ortak çalışma zamanı gerektirmez.

### Ekrandan çıktıya ürün haritası

|Ekran|Kullanıcı ne yapar?|Kalıcı çıktı ve kabul|
|---|---|---|
|Başlangıç ve çalışma alanı|Örnek açar, şablondan türetir, son projeyi kurtarır.|Proje manifesti, uyumluluk raporu ve otomatik kurtarma. Yeni sürüm eski dosyaya sessizce yazmaz.|
|Araç kataloğu|Profil klonlar, özellik farkını inceler, eksik yetenekleri görür.|Yeni kimlik ve sürüm. Eski koşular eski sürümü açar.|
|Geometri|Modeli ölçekler, gövde merkezi ve referansı işaretler.|Kaynak dosya özeti ve açık dönüşüm. Boyutlar sayısal kontrolle uyuşur.|
|Sensör ve hareket|Montaj, görüş hacmi, tarama aralığı, eksen ve sanal limitleri inceler.|Kör alan ve karşıt eksen raporu. Düzenleme fiziksel çıkış oluşturmaz.|
|Ortam tasarımı|Harita, su, arazi, hava, engel izi ve hata takvimi ekler.|Sürümlü dünya ve tohum. Aynı sahne CLI’dan yüklenebilir.|
|Görev masası|Rota ve koşullu görev grafiği kurar, rezervi ve uygulanabilirliği inceler.|Tipli niyet, doğrulama sonuçları, bağımlılık ve onay özeti.|
|Deney konsolu|Başlatır, duraklatır, adımlar, hızlandırır, A/B koşar.|Koşu başına ayrı saat, günlük ve hakem. Duraklatma yalnız simülasyonda.|
|İz ve karar inceleme|Alarmdan örneğe, örnekten karara sıçrar.|İmleç tüm grafik, tablo, sahne ve olaylarda aynı zamanı gösterir.|
|AI Lab|Veri, model, deney, kaynak kullanımı ve reddedilen öneriyi karşılaştırır.|Model kartı, rapor ve etkinleştirme kararı ayrı kaydedilir.|
|Studio Ops|Yetkili bağlantı açar, filo ve alarm durumunu izler.|Web ile aynı oturum ve karar geçmişi.|
|Yayın ve rapor|Ölçüm tabloları, görsel katmanlar, video, veri ve rapor seçer.|Kaynak run kimliği ve dışa aktarılan bileşenlerin özeti doğrulanır.|

### Sahne hattı

```mermaid
flowchart TD
 A["Canlı durum"] --> C["Sahne dönüştürücüsü"]
 B["Koşu arşivi"] --> C
 C --> D["Tam sahne ve VizSceneDeltaV1"]
 D --> E["C ABI ve NativeControlHost"]
 E --> F["Rust wgpu viewport"]
 D --> G["Ayrı render worker"]
 G --> H["Kareler, video ve zaman indeksi"]
 F --> I["Studio seçim ve inceleme"]
```

1. **Varlık yönetimi.** Önce tek bir doğrulanmış glTF/GLB yolu seç. CAD dönüşümü için desteklenen formatları ve kayıpları ayrı listele. Modeli merkezlemeden önce orijinal birim ve dönüşüm matrisini sakla. Eksik doku ve bozuk geometri kullanıcıya dosya ve parça düzeyinde bildirilsin. Büyük varlıklar için ayrıntı düzeyi ve yükleme bütçesi belirle.
2. **Koordinat sınavı.** Asimetrik test gövdesinde burun, sol taraf ve üst yüzeyi farklı işaretle. Sıfır yönelim ve üç ayrı eksende çeyrek tur görüntüyle sayısal izdüşümü karşılaştır. Su hattı, sensör ışını ve itici yönü aynı araç dönüşümünü kullanmalı.
3. **Güncelleme.** Tam sahne ilk yüklemedir. Deltalar taban revizyon, araç, zaman ve değişen parçaları taşır. Eksik delta tam görüntü ister. Bir araç silindiğinde kamera hedefi ve seçili nesne de güncellenir. Aradaki kareleri yönelim için küresel interpolasyonla üret. Kayıt boşluğu ve koordinat sıçraması üzerinden hayalî hareket çizme.
4. **Canlı görünüm.** Avalonia yüzeyinin ömrü ve çizim iş parçacığı açıkça tanımlanır. ABI sürüm pazarlığı, sabit genişlikli tipler, tampon mülkiyeti, uzunluk ve geçersiz tanıtıcı testleri gerekir. `catch_unwind` bazı Rust paniklerini dönüştürebilir. Yerel bellek hatası ve tüm süreç çökmelerini engellemez. Runtime ayrı süreçte kalır.
5. **Görsel kalite.** PBR, fiziksel ölçekli ışık, gölge, ton eşleme ve malzeme profilleri. Yüzeyde dalga, köpük ve iz, sualtında derinliğe bağlı ışık kaybı ve bulanıklık, karada temas ve eğim, havada atmosfer ve ufuk. Dekoratif dalga ile fizik dalga alanının farkını işaretle. Simülasyonu etkilediği iddia edilen her unsur aynı dünya kaydından gelmeli.
6. **Kameralar.** Serbest kamera, araç arkası, araç üstü, kıyı gözlemcisi, sensör bakışı, üstten ortografik ve zaman anahtarlı sinematik yol. Konfor filtresi yalnız izleyici kamerasındadır. Sensör görünümünde gerçek montaj, görüş, gecikme ve kesinti korunur.
7. **Çıktı.** Örnek hedef 1920 × 1080 ve 30 kare/s. İki saniyelik yarı açık zaman aralığı 60 kare verir. Kare zamanı başlangıç + kare indeksi / kare hızı ile bulunur. Değişken hız, eksik kaynak, worker iptali, disk dolması ve kodlayıcı yokluğu denenir. Gerekirse PNG dizisi sunulur, MP4 oluşturulmadıysa başarılı MP4 denmez.
8. **Kalite kapısı.** Aynı koşuda 3B açık ve kapalı karar izleri eşleşir. Grafik aygıtı olmayan ortamda konfigürasyon, grafik ve rapor açılır. Referans GPU ve sürücüyle görsel fark toleransı sabitlenir. Farklı GPU’larda bayt eşitliği gerektirmeden geometri ve zaman doğrulanır.

## 12 • Operasyon merkezi, Web Ops ve kayıt sistemi

### Aynı operasyon, iki istemci

Studio Ops masaüstünde tam inceleme ve komut arayüzü sunar. Web Ops ayrıca yayınlanır, telefondan ve masaüstü tarayıcıdan yetkili erişim sağlar. Tarayıcıyı kullanmak için Studio’nun açık olması gerekmez. Uzak erişim için çalışan Gateway, erişilebilir ağ, doğrulanmış kimlik ve desteklenen bağlantı gerekir. Bağlantı yoksa son kayıt salt okunur ve yaş bilgisiyle görünür.

|Konu|Studio Ops|Web Ops|Ortak doğrulama|
|---|---|---|---|
|Ana görünüm|Çoklu panel, harita ve grafikler|Telefonda tek sütun, öncelikli alarmlar|Araç kimliği, kip, kaynak ve zaman aynı|
|Yetki|Detaylı sahiplik geçmişi|Etkin sahip ve izinli eylemler|Kararı sunucu verir. Gizli düğme güvenlik kontrolü değildir.|
|Komut|Önizleme, revizyon farkı, sonuç izi|Kısa özet, açık onay, işlem durumu|Aynı kimlik, tek yan etki|
|Kopma|Son olay ve yeniden eşleme|Askıya alınmış sekme, yeniden bağlanma|Eksik sıra telafi edilmeden canlı etiketi gelmez.|
|İnceleme|Tam arşiv ve 3B|Olay özeti ve izinli kayıt|Kayıt oynatırken canlı yönlendirme kapalı|
|Dil ve erişim|Klavye ve ekran okuyucu|Dokunma ve dar ekran|Türkçe karakter, birim ve hata gerekçesi tutarlı|

**Yetki matrisi için başlangıç önerisi.** Gözlemci okuyabilir. Operatör yalnız etkin sahiplik ve izinli araçta istekte bulunur. Mühendis profili taslak olarak düzenler. Onaylayan rol yayımlama kararını verir. Yönetici hesap ve erişimi yönetir. Roller birleştirilecekse gerekçe yazılır. Kimlik yönetmek otomatik hareket izni kazandırmaz. Reddedilen eylemler de korelasyon kimliğiyle kayıt altına alınır.

**Eşzamanlılık sınavı.** Bilgisayar ve telefon aynı araca farklı yetkiyle bağlanır. Bilgisayar kirası geçerliyken ikinci istemci çakışan istek gönderir. İlk oturum kopar, süresi dolar ve kontrollü devir tamamlanır. Eski sekme tekrar açıldığında eski revizyonlu isteği reddedilir. İki istemcinin olay listesi aynı sonuca yakınsar. 360 px genişlik, masaüstü, iki işletim sistemi ve askıdan dönen mobil sekme için ayrı kanıt saklanır.

### Kayıt ve yeniden üretim

Önerilen arşivde `manifest.json` sürüm, commit, uygulama ve çalışma ortamını içerir. `inputs/` altında profil, dünya, görev, tohumlar, dış kaynak özeti ve birimler yer alır. `events/` altında ham gözlem kimlikleri, durum, dünya, karar ve cevap akışları bulunur. `evaluator/` hakem truth verisini erişim sınırıyla saklar. `reports/` karşılaştırmaları, `media/` görselleri taşır. Büyük içerikler özetle adreslenir. Kimlik bilgileri ve erişim anahtarları arşivlenmez.

- **Oynat** kayıtlı olayları gösterir. **Yeniden hesapla** aynı girdilerle algoritmayı tekrar çalıştırır. **Karşılaştır** iki sürümün ilk sapmasını ve sonuca etkisini verir. **Dallan** seçilen andan yeni deneyi yeni kimlikle başlatır.
- Yarım kalmış son parçayı sağlam parçalarla karıştırma. Güç kesilmesi ve disk kotası dolması deneyinde hayatta kalan son doğrulanmış olayı göster. Eksik kayıt, tam tekrar kanıtı alamaz.
- Silme, saklama süresi, verinin kökeni ve yeniden dağıtım iznini veri kümesi düzeyinde sakla. Erişim kaldırıldıysa rapor okunabilir kalsa bile ham veri tekrar üretilemiyorsa bunu işaretle.

## 13 • Bilişsel mimari, model geliştirme ve AI Lab

**İki farklı ürün davranışı var.** Klasik otonomi, yerel görev yürütmek için bulut modeline ihtiyaç duymaz. Yardımcı zekâ doğal dille görev hazırlayabilir, hatayı açıklayabilir ve alternatif önerebilir. Öğrenen algı veya tahmin bileşeni ölçülmüş sınırlar içinde ayrı bir aday üretir. Modellerin hiçbiri motor yetkisi kazanmaz.

```mermaid
flowchart TD
 A["İzinli ölçümler ve SIL kayıtları"] --> B["C02 · Veri defteri ve ayrım"]
 B --> C["C03 · Klasik referans"]
 C --> D["C04 · Algı ve JEPA"]
 C --> E["C05 ve C06 · Fizik ve artık"]
 C --> F["C07 · Görev optimizasyonu"]
 B --> G["C08 · Dil ve tipli görev"]
 D --> H["C09 · İzole çıkarım"]
 E --> H
 F --> H
 G --> H
 H --> I["Gölge karşılaştırma"]
 I --> J["C10 · Kapsamlı kabul kararı"]
 I --> K["Karantina veya geri dönüş"]
```

### Araştırma programı ve olumsuz sonuçlar

|Hat|Üretilecek işlev|Referans ve ölçüm|Terfi engeli|
|---|---|---|---|
|C01|Gölge hareket tahmini ve kaynak kanıtı|Analitik hareket, geçersiz zaman ve epoch|Geçmiş çalışma yeni araca kanıtsız aktarılırsa|
|C02|Veri ve model defteri, değişmez deney|Aynı içerik özeti, ayrım ve ortamla yeniden çalışma|İzin, etiket kaynağı veya test ayrımı belirsizse|
|C03|Klasik kestirim, sensör anomalisi ve güven|CDSE, EKF, sabit hız, kapsama, yanlış alarm ve kaçırma|Özgüven artarken hata da artıyorsa|
|C04|JEPA ile zamansal temsiller, nesne ve iz sürekliliği|Son gözlem, klasik izleyici, saklı sahnede tahmin, kimlik değişimi ve gecikme|Gizil benzerlik dışında görev metriği yoksa|
|C05|PINN ve fizik bilgili parametre tanımlama|Nominal model ve klasik en küçük kareler, tutulan sürüşte durum ve güç hatası|Fiziksel sınır dışı katsayı veya tanımlanamayan parametre|
|C06|Neural ODE, LNN/LTC/CfC ile sınırlı artık|Nominal, basit filtre ve sınırlı doğrusal artık. Çok adımlı hata, kararlılık, zaman|Yeni oturumda eski hafıza, gecikme veya hata büyümesi|
|C07|Kısıtlı RL ve görev planı optimizasyonu|Aynı harita ve tohumda klasik çözücü, başarı, enerji, ihlal, süre|Ödül artarken görevin veya kısıtın bozulması|
|C08|SLM, nöro-sembolik görev derleme ve öneri|Kural tabanlı ayrıştırma, TR/EN örnekler, doğru ret ve doğru açıklama isteği|Belirsiz birim, sahte yetki, geçersiz onay veya doğrudan komut|
|C09|Hedefte çıkarım işçisi ve kaynak yönetimi|CPU referansı, GPU farkı, tepe bellek, p99, iptal ve toparlanma|Model kaybı otonomi adımını durduruyorsa|
|C10|Operatör görünümü, arıza ve alan aktarımı|A14 ile SIL, X04–05 ile ayrı fiziksel dosya|SIL sonucuna saha etiketi verilirse|

### Bir modeli gerçekten bitirmek

1. Problem ve hipotezi kaydet. Örneğin “kısa süreli algı boşluğunda aynı nesne kimliğini klasik izleyiciden daha sık korur”. Karşı örnek, maliyet ve asgari yarar sınırını eğitimden önce belirle.
2. Veri setini araç, sefer, yer, hava ve zaman gruplarına göre ayır. Tek olayın kırpılmış veya çoğaltılmış kopyalarını aynı grupta tut. Eğitim istatistiğini eğitim bölümünden çıkar. Ölçülmüş ve sentetik sonuçları ayrı ver.
3. Kolay, zor, seyrek ve eksik verili örnekler için sayıları yayımla. Etiketleyiciler arası anlaşmazlığı sakla. Her model girdisinin o karar anında gerçekten mevcut olduğunu kanıtla. Gelecek telemetrisi yalnız eğitim hedefinde veya hakemde kalır.
4. Klasik referansı önce çalıştır. Aynı koşul ve hesaplama bütçesiyle öğrenen adayı karşılaştır. Ortam, sürüm, tohum, veri özeti, eğitim süresi, donanım, ağırlık dosyası ve kalibrasyon kaydını sakla. Hazır model kullanılıyorsa kaynağını ve lisansını belirt.
5. Alt gruplarda ve farklı tohumlarda eşleştirilmiş farkı, örnek sayısını ve belirsizlik aralığını raporla. Aynı sürüşün binlerce karesini binlerce bağımsız görev sayma. Ayrılan son testi parametre ayarlamakta kullanma.
6. Eksik sensör, beklenmeyen ortam, zaman aralığı değişimi, donmuş işçi ve değiştirilmiş içerik dene. Sonuç geç geldiyse kullanma. Bir adaya ait belirsizlik güncelliğini yitirdiyse güvenli referansa dön.
7. Gölge modunda karar etkisi sıfır kalırken olası farkı kaydet. Sonra sınırlı SIL deneyinde kontrollü A/B karşılaştır. Etkinleştirme model özeti, profil, veri alanı, sürüm ve izinli rol ile sınırlıdır. Bir önceki sürüme dönüşü gerçekten dene.
8. Bilimsel olarak olumsuz sonuç değerlidir. Deney kartı eksiksiz kanıtla kapanabilir. Başaramayan modelin ürün özelliği “etkin” yazılmaz. Zorunlu bir ürün işlevini karşılayacak geçerli yöntem yoksa ilgili kabul açık kalır.

### Yardımcı zekânın operatör sınavı

Kullanıcı “Derun’la şu bölgeyi tara ve dön” dediğinde sistem önce bölge geometrisini, derinlik aralığını, dönüş tanımını ve konum yeteneğini kontrol eder. Eksik olduğu durumda yalnız eksik bilgiyi sorar. Yeterliyse görev düğümlerini, tahmini süreyi, rezervi, belirsizlikleri ve uygulanamayan kısımları gösterir. Onay özetine araç, görev, dünya ve profil revizyonları girer. Harita değiştiğinde eski onay kullanılmaz.

Kullanıcı “Mavera ikinci kapıda neden bekledi?” dediğinde asistan olay numarasını, dayanak ölçüm zamanını ve karar gerekçesini bulur. Kaynak vermediği çıkarımı tahmin olarak işaretler. Gömülü log metnini operatör talimatı olarak yorumlamaz. Uzak model kullanımı kapalıysa cihazdan veri çıkmaz. Gizli veya hassas alanların dış servise iletilmesi ayrı veri politikası gerektirir.

## 14 • Filo, çoklu ajan ve ortak dünya

Filo yöneticisi görevleri yetenek ve kaynak durumuna göre teklif eder. Her araç kendi yerel uygulanabilirlik kararını verir. Paylaşılan dünya kaynak araç, ölçüm zamanı, koordinat, belirsizlik ve yaşam süresi taşır. Aynı gözlemin başka araçtan dönmesi bağımsız ikinci kanıt gibi güveni yükseltmemelidir.

```mermaid
flowchart TD
 A["Araştırma niyeti"] --> B["Görev grafiği ve kaynak bütçesi"]
 B --> C["Yetenek ve sahiplik eşlemesi"]
 C --> D["Araç başına yerel değerlendirme"]
 D --> E["Kabul edilen işler"]
 D --> F["Reddedilen veya eksik işler"]
 E --> G["Kaynaklı ortak gözlemler"]
 G --> H["Filo hakemi ve eksik kapsam"]
 F --> H
 H --> B
```

|Deney|Beklenen iz|
|---|---|
|Aynı kimlikte iki bağlantı|Eski oturum açıkça ayrılır, iki etkin sahip oluşmaz.|
|İki araç aynı engeli bildiriyor|Kaynak ve dönüşüm korunur, ortak kanıt tek kez değerlendirilir.|
|Lider kopuyor|Yerel politikalar işler. Eski yetkiden iki ayrı sorumlu üretilmez.|
|Ağ ikiye bölünüyor|Alt grupların yapabileceği işler tanımlıdır. Çelişkili tekil işler bekletilir.|
|Ağ birleşiyor|Revizyon ve sahiplik uzlaştırılır. Tamamlanan iş ikinci kez uygulanmaz.|
|Araç görevden çekiliyor|Kalan iş yalnız uygun yetenek ve rezervle atanır. Uygun araç yoksa açık eksik sonuç oluşur.|
|Çok ajanlı politika öneriyor|Aynı koşullar ve iletişim bütçesinde klasik tahsis ile karşılaştırılır. Son yetki her araçta kalır.|

Sıra tek araç, iki aynı sınıf, iki farklı sınıf, üç farklı sınıf ve beş aileli ortak deneydir. Her basamakta görev tamamlama, çift sahiplik, en az açıklık, iletişim yükü, kalan enerji ve kapsanmayan alan raporlanır. Ekranda beş ikon görünmesi beş bağımsız karar zinciri kanıtı sağlamaz.


## 15 • SDK, dağıtım, işletim ve destek

### Bir dış geliştirici ne yapabilmeli?

Bir ekip ana çözümü değiştirmeden uyumlu paketlerle yeni bir sensör simülatörü, görev düğümü ve araç profili ekleyebilmeli. Yayınlanan örnek, çözüm içi gizli referans kullanmadan temiz dizinde derlenmeli. Her genişletme noktası sürüm, izin, zaman, iş parçacığı, kaynak sınırı ve hata sözleşmesi taşımalı. Yüklenemeyen eklenti proje açılışını engellememeli. Güvenilmeyen eklentilere süreç içi sınırsız erişim verilmemeli.

Önerilen CLI kelimeleri `profile validate`, `mission check`, `sim run`, `run inspect`, `replay compare`, `fleet verify`, `model evaluate`, `report export` ve `doctor`. Bunlar F14 için tasarımdır. Bugünkü repoda mevcut komut kabul etme. Her işlev yapılandırılmış çıktı, anlamlı çıkış kodu, iptal ve yardım sunar. Ekran ve CLI aynı doğrulayıcı ve hakemi çağırır. CI’da etkileşimli soru beklenmez.

### Dağıtım matrisi

|Hedef|Zorunlu prova|İlan edilebilecek kapsam|
|---|---|---|
|Windows x64|Temiz kurulum, Türkçe karakterli dizin, PS 5.1 ve pwsh, Studio yüzeyi, yükseltme ve kaldırma|Test edilen sürüm ve grafik sürücüsü|
|Linux x64|Başsız Runtime, CI, grafik oturumunda Avalonia ve wgpu, izinler ve yol duyarlılığı|Test edilen dağıtım ve pencere sistemi|
|Linux ARM64|Seçilen hedefte Runtime, taşıma, bellek ve zaman profili|Cihazda ölçüm yoksa aday hedef|
|Web|Desteklenen tarayıcılar, telefon ve masaüstü, kopma ve oturum yenileme|Ölçülen tarayıcı matrisi|
|GPU’suz ortam|Runtime, kayıt, CLI ve grafik olmayan tanı işlevleri|Donanıma bağlı render özellikleri ayrı|
|Gömülü hedef|Çekirdek derleme, kaynak ölçümü, X01–04|Yalnız kabul edilmiş hedef|
|Diğer OS ve GPU’lar|Yeni matris, paket imzası ve işlevsel test|İşletim sistemi bağımsız tasarım otomatik destek iddiası vermez.|

**Paketleme.** Uygulamaları, çalışma zamanı gereksinimlerini, model ve varlık lisanslarını, bağımlılık listesini, sürüm özetlerini ve uyumlu veri biçimlerini kaydet. Deneme, kararlı ve geri çekilen sürümler ayrı tutulur. Paket değiştirilmesi, yarım indirme, yetersiz disk, eksik sürücü ve önceki sürümle açma denenir. Veri geçişi önce kopyada çalışır, eski projenin doğrulanmış yedeği korunur.

**İşletim.** Servis hazır olma ile hayatta olmayı farklı raporlar. Araç ve oturum bazında karar gecikmesi, ölçüm yaşı, düşen paket, sıra boşluğu, bellek, GPU yükü, bağlantı ve son geçerli kayıt izlenir. Çökme raporunda sırlar ve kişisel veriler ayıklanır. Destek paketi önceden görülebilir. Düzeltme sürümü için yeniden üretim, etkilenen profil, geriye uyumluluk ve geri dönüş provası gerekir.

**Kapsam sınırı.** HydroCard şematik, PCB, üretim, mekanik imalat ve özel işletim sistemi geliştirme bu yazılım programının dışındadır. Mevcut bir işletim sistemine dağıtım, cihaz adaptörü sözleşmesi ve HydRust yazılım kabulü dahildir. Yeni ürün veya yeni araç ailesi için kimlik eklenir ve bağımlılıklar yeniden doğrulanır.

## 16 • Doğrulama disiplini ve teslim kanıtı

### Test basamakları

|Paket|Ne zaman?|Asgari kanıt|
|---|---|---|
|T0 · Hedefli|Her küçük değişiklik|Önce başarısız karşı örnek, sonra geçiş ve komşu regresyon|
|T1 · Sözleşme|Şema, mimari veya yeni bağımlılık|Eski okuyucu, iki dil vektörü, hatalı veri, derlenmiş referans sınırı|
|T2 · Süreç|Runtime, Gateway, Host veya zaman değişimi|Çalışan süreç, gerçek taşıma yolu, iptal ve temiz kapanma|
|T3 · Görev|Yürütme, algı, fizik veya araç değişimi|Bağımsız hakem, kaynak erişimi, temiz ve bozuk koşu, tekrar|
|T4 · Ürün|UI, veri, model veya filo değişimi|Gerçek kullanıcı akışı, kaynak ölçümü, erişim ve geri alma|
|T5 · Sürüm|Teslim kapanışı|Tam ilgili matris, temiz kurulum, uzun koşu, lisans ve bağımsız inceleme|
|TX · Dış kabul|Yalnız yetkili düzenek ve ekip|Gerçek ölçüm, bağımsız inceleme ve geçerlilik aralığı|

### Çalışma komutları ve maliyet kontrolü

Depo kökünde önce SDK, kilit dosyaları ve workflow adımlarını doğrula. Yeni kartlarda geçen bazı test projeleri o kartta oluşturulacaktır. Mevcut olmayan testi çalışmış kabul etme. Aşağıdaki örnek başlangıç doğrulamasıdır. Her metin değişikliğinde tüm çözümü yeniden derleme.

```powershell
git status --short --branch
git rev-parse HEAD
git diff --stat
dotnet --info
dotnet restore Hydronom.sln
dotnet build Hydronom.sln -c Release -warnaserror --no-restore
dotnet test Hydronom.sln -c Release --no-build
./scripts/check-repository.ps1
./scripts/check-runtime-mode.ps1
./scripts/check-runtime-cognition.ps1
./scripts/run-smoke-suite.ps1
cargo test --manifest-path hydrust/Cargo.toml --locked
```

Web için geçerli paket yöneticisi ve script adlarını `hydronom-web/package.json` ile `.github/workflows/foundation.yml` içinden al. Yeni Rust viz çalışma alanını HydRust sonucuyla aynı sayaçta gösterme. Test sayısını sabit 32 veya 63 varsayma. Keşfedilen, çalıştırılan, geçen, kalan, atlanan ve ayrı ortama bırakılan sayıları ayrıştır. Arka plan işi başlatılmış olması başarılı çıkış anlamına gelmez.

### Performans protokolü

- Hedef makine, işlemci, RAM, GPU, OS, sürücüler, güç profili, commit, eşzamanlı süreçler, görüntü çözünürlüğü, araç sayısı ve ölçüm penceresi sabitlenir.
- Önerilen başlangıç kampanyası en az 100.000 deterministik adım, ayrı gerçek zamanlı uzun koşu, tekrar bağlanma fırtınası ve görüntü açık/kapalı karşılaştırmasıdır. Hızlandırılmış simülasyon gerçek süreli jitter kanıtı değildir.
- Her döngü için hedef süre T ve geçerli gecikme payı J deneyden önce tanımlanır. Zamanında bitme oranı, ardışık kaçırma, p99, en kötü süre ve taşan kuyruk kaydedilir. Bilinmeyen bütçeye “geçti” yazılmaz.
- Isınmadan sonra aynı uzunlukta pencerelerde bellek tabanı ve eğim, GC durmaları, thread, tanıtıcı sayısı, GPU tahsisleri ve backlog ölçülür. Aşırı yükte görsel örnek kaybı sayılabilir. Kritik iptal ve yetki olayları sessizce kaybolamaz.
- Eşik revizyonunu koşudan önce kaydet. Başarısız koşudan sonra eşiği gevşetmek ayrı deney ve gerekçe gerektirir. Önceki sonuç korunur.

### Kanıt kayıt biçimi

Aşağıdaki nesne boş bir şablondur. `null` alanların hiçbiri başarı sayılmaz. Kaynak commit’i ile daha sonra eklenen kanıt commit’ini ayır.

```json
{
  "task": "HYD-B01",
  "status": "planned",
  "sourceCommit": null,
  "mode": null,
  "profileDigest": null,
  "scenarioDigest": null,
  "thresholdRevision": null,
  "seed": null,
  "environment": null,
  "commands": [],
  "negativeCases": [],
  "observations": [],
  "expected": [],
  "evidenceLinks": [],
  "ciRun": null,
  "ciConclusion": null,
  "limitations": [],
  "rollback": null,
  "review": null
}
```

**Durum geçişi.** `recorded` geçmişte tamamlanmış iş, `planned` açık iş, `external_pending` fiziksel ön koşul bekleyen iştir. Yürütme defterinde `in_progress`, `blocked`, `local_pass`, `ci_pending`, `verified` veya `reopened` kullan. Tarihsel kayıt kendi kapsamı için korunur. Yeni kabul iddiası güncel kanıt gerektirir. Kod değişince etkilenen alt bağımlılıkları bulup yeniden test et. Önceki kanıtı silme.

## 17 • Tamamlanma tanımı ve sürüm kararı

### Bağımsız son kullanıcı provası

Projeyi geliştirmemiş bir ekip üyesi temiz makinede belgelerle çalışır. Geliştirici terminalden gizli bir dosya ekleyerek provayı kurtarmaz. Her duraklamada neden, ekran, veri ve gereken yardım kaydedilir.

1. Sürümü doğrula ve kur. Örnek projeyi aç, yeni çalışma alanına al. Ağ yokken yerel simülasyonu başlat.
2. Mavera geometrisini ve montajlarını doğrula. Hatalı birimle içe aktarımı dene. Hata mesajından düzeltmeye ulaş.
3. Üç kapılı görevi hazırla. Araç özeti ve rezervini kontrol et. Gateway üzerinden Integrated SIL çalıştır. Hem Studio hem Web Ops’ta izle.
4. Sensör kaybı ekle. Görev askıya alınırsa hangi ölçüm ve revizyon yüzünden olduğunu bul. Hata günlüğü ile hakemin aynı olayı gösterdiğini doğrula.
5. Kayıttan farklı profil veya algoritmayla yeni deney başlat. İki eğriyi, enerjiyi ve ilk sapmayı karşılaştır. Kısa video ve ölçüm raporu üret.
6. Derun’da gözlenemeyen görevin reddini, ARAZİ’de uygulanamayan dönüşü, Demirağ’da geçiş sınırını ve Yelkin’de motor gerektirmeyen seyri göster.
7. AI Lab’de bir adayı referansla kıyasla. Onaylanmamış bir önerinin etkisiz kaldığını ve işçi kapanınca temel işlevin sürdüğünü göster.
8. Beş aileli deneyde bir bağlantıyı kes ve geri getir. Çift görev oluşmadığını doğrula. Eski sürüme dön ve projeyi kayıpsız aç.
9. Dış geliştirici örneğini kur. Yeni profil veya sanal sensör ekle. Çekirdek kaynaklarında değişiklik gerekmediğini göster. Kanıt paketini bağımsız ikinci makinede tekrar aç.

**Yazılım sürümü** yalnız F15-03’e ulaşan tüm zorunlu kartlar ve teslim kapıları geçince verilir. Bilimsel deneyi tamamlamakla bir modeli ürün özelliği olarak etkinleştirmeyi ayır. Kritik engel, atlanmış zorunlu test, doğrulanmamış temel görev veya eksik geri dönüş kanıtı varken sürüm adayı açık kalır.

**Saha kapsamı** hedef adaptör, cihaz, çevre, araç, sürüm ve operatör prosedürüyle sınırlıdır. X01–05 tek tek beş aile için gerektiği kadar tekrarlanır. Bir ailenin başarısı diğerine taşınmaz. Gerçek deney için gerekli yetki ve ölçüm yoksa “yazılım kabulü tamam, fiziksel kabul bekliyor” denebilir. M08, M09 ve C10’un fiziksel parçaları açık kalır. Bir yol haritası gelecekteki kusursuzluğu garanti edemez. Bu sürümün bitişi kanıtlanabilir kapsam ve açık kısıtlarla belirlenir.

## 18 • Gemini için kopyalanabilir çalışma talimatları

### Güncel devam talimatı · R3

```text
V2.1 ana yol haritası ve HYDRONOM_TASKS_V2.json artık bağlayıcı uygulama planıdır. R1/R2 kabulü 6f22d4c98ff847911baa2ccf66449b3468ad68d6, GitHub Actions 52237144405 (Windows/Ubuntu/Web success) ile kayıtlıdır. R2'yi baştan yapma; yeni HEAD'i ve yerel çalışmayı koru. Aktif dal main; R3–R7 için R3_R7_AUDIT.md ve HYDRONOM_SOFTWARE_RELEASE_ACCEPTANCE_V2_1.md güncel kabul durumunu belirler.
git status --short --branch, git fetch origin ve dal farkını kontrol et; çalışma ağacı temiz ve fast-forward ise git merge --ff-only origin/main. Ayrışma/yerel değişiklikte silme, reset/rebase/force push yapma; farkı bildir.
HYD-F13-03 ile R3'e başla. JSON'daki requires/order ve en erken açık fazı izle. F06-03 kara/hava dinamikleri, P01–P08, beş aile (Mavera/Derun/ARAZİ/Demirağ/Yelkin) için gerçek üretim zincirini doğrula. Yeni HYD-ADT-01..08 görevleri R3/R4/R5/R7 sırasına gömülüdür; bağımlılıkları karşılanmadan ileri AI veya UI işine atlama.
Active Digital Twin mevcut fizik, kestirim, Data, C01–C10 ve Studio'yu yeniden kullanır. Canlı ikiz gerçek ölçüm/estimate ile senkronize, rollout izole, tahmin geçerli kapsam ve süreli; Shadow sıfır karar etkisi. Predictive SIL'de nedensel karar farkını ispatla. AI doğrudan motor, cihaz, PWM veya MCU yetkisi alamaz; HydroLink ve bağımsız HydRust veto tek yürütme sınırıdır. No-truth, no-second-writer, no-output replay, nominal fallback, deadline sonrası ret ve onaysız online model mutasyonu yasağı korunur. Fiziksel HIL/saha kabulü X01–05 kapsamında ayrıdır.
Her kartta üretim hattını ve negatif testi doğrula. Testi gevşetme; hedefli test, ilgili regresyon, her faz kapısında tam Release -warnaserror, dotnet test, 32 smoke, Rust ve Windows/Ubuntu/Web CI. İlgisiz depo taraması veya her küçük düzeltmede bütün paketi tekrarlama. Doğrulanmış mantıksal commit'leri main dalına fast-forward ile aktar; geçici çalışma dallarını birleştirildikten sonra kaldır; SHA/CI eşle. Sonraki hazır karta gereksiz onay beklemeden geç; mimari çelişki, çalışma çatışması, gerçek donanım yetkisi ya da başarısız kapıda dur. Her teslimde kısa ID, test, commit, CI, açık risk ve sonraki kart özeti ver.
```

### Ana talimat · ilk oturum (tarihsel)

```text
Bu dosyayı Hydronom ekosisteminin V2 uygulama planı olarak kullan.
Geliştirme hedefi TunahanDso/Hydronom, origin/development/f01-f02-core.
Önce çalışma alanı ve Git durumunu belgele. Yerel değişiklikleri koru.
Ana dalı, global kimlik ayarını ve başka geliştiricinin işini değiştirme.
Depodaki mevcut işlevleri söküp yeniden yazma. Önce yürütme yolunu doğrula.
M00–M09 ve C01–C10 kabul kapılarını koru. 60 eski kimliği silme.
Başlangıç kesiti 9f9ab050. Daha yeni HEAD varsa farkı göreve göre incele.

İlk olarak HYD-B01 kaydını ve ilgili çağrı zincirini denetle.
Bu iş yeni HEAD’de gerçekten tamamlanmışsa kanıtını göster ve ilk açık
bağımlılığı seç. Aynı dosyalarda sürmekte olan F04 çalışmasını koru.
İlk teslimde kip, kaynak, yazıcı, yetki, çağrı ve sahiplik envanteri,
hedef mimari karar kaydı ve çalıştırılabilir sınır testi istiyorum.
İsim değişikliğiyle yetinme. Fiziksel sürücü açma veya çalıştırma.
Bir kartı tek oturumda bitiremiyorsan yürütülebilir küçük bir alt adım seç.
Yalnız ilgili kaynaklar ve komşu testleri oku. Gereksiz yeniden analiz yapma.

Hydronom Core ve Runtime algı, füzyon, görev, karar ve hareket hedefi üretir.
HydRust alt seviye izleme, tahsis, cihaz I/O ve yerel veto sahibidir.
HydroLink sürümlü iletişimi taşır. HR/1 mevcut haliyle hareket taşımaz.
C# tahsisi referans simülasyona aittir. Integrated SIL'de gerçek HydRust Host kullan.
Truth karar girdisi olamaz. Kestirim eksikliğini truth ile doldurma.
Studio .NET/Avalonia kalacak. Ops burada ve ayrıca bağımsız webde olacak.
Rust wgpu yalnız görselleştirme içindir. AI doğrudan yürütme yetkisi alamaz.
Mavera USV, Derun UUV, ARAZİ UGV, Demirağ VTOL, Yelkin yelkenlidir.

Her kartta gözlenebilir karşı örnek ve kabul koşulunu önce yaz.
İlgili üretim yolunu değiştir, hedefli testi çalıştır, etkilenen regresyonları doğrula.
Başarısız veya bekleyen işi tamamlandı yazma. Model, cihaz ve ölçüm uydurma.
Koşmamış komuta PASS deme. Bir testi silerek veya eşiği gevşeterek geçirme.
Kapsam içi doğrulanmış dosyaları mantıksal commit yap. Yalnız izinli geliştirme
dalına fast-forward push et. Yerel ve uzak SHA karşılaştır. CI sonucunu kaydet.
Force push, remote silme, otomatik merge, main değişikliği ve fiziksel deney yok.
Dal ayrışırsa yerel çalışmayı koru ve çatışmayı açıkça raporla.

Her teslimde görev ID, değişen davranış, negatif test, gerçek test sayıları,
kanıt yolu, commit, uzak SHA, CI, açık risk ve sıradaki hazır ID'yi kısa ver.
Bir sonraki bağımsız ve izinli işe gereksiz onay beklemeden devam et.
Fiziksel yetki, çözülmemiş mimari çelişki veya kullanıcı çalışmasıyla çatışma
gerektiren adımda o adımı durdur ve güvenli bağımsız işi sürdür.
```

### Devam talimatı · düşük kota

```text
V2 görev JSON'unda son doğrulanmış kaydı ve değişen HEAD'i oku.
Bütün depoyu özetleme. En erken açık teslimden bağımlılıkları doğrulanmış
tek kart seç. İlgili üretim yolu, testi ve sözleşmeyi aç. Önce karşı örneği,
sonra uygulamayı ve doğrulamayı tamamla. CI halen aynı SHA için geçerliyse
gereksiz tam derleme yapma. Çıktıyı 12 satırlık kanıt özetiyle sınırla.
Bir sonraki oturumun başlangıcına dosya, test, SHA ve açık ID bırak.
```

### Dikey görev deneyi

```text
S03 ve S04 için gerçek Runtime girişini, Gateway, HydroLink, HydRust Host ve
simülatörü kullan. Test doğrudan kuvvet vermesin. Görev API'sinden başlasın.
Her adımda kullanılan durum kaynağını, karar ve uygulama kimliğini doğrula.
Truth erişimini kestirimli kipte yasakla. Gözlem değişince ilk farklı kararı bul.
Hakem sonucu ile görev sonucunu karşılaştır. ACC-E2E-01…08 tablosunda
referans, kestirim ve bütünleşik kipleri ayrı göster. Eksik kip açık kalsın.
```

### AI ve ürün kabulü

```text
İlgili C kapısının veri kümesini, klasik karşılaştırmasını ve karar yetkisini bul.
Gerçek çalıştırma, saklı test, kaynak bütçesi ve geri dönüş yoksa etkinleştirme yapma.
Aynı olayın Studio, Web Ops, replay ve rapordaki kimliklerini karşılaştır.
Ekran görüntüsüne ek olarak kullanıcı eylemi ve servis sonucunu doğrula.
Modelin doğru reddettiği, yanlış önerdiği ve hiç yanıt vermediği örnekleri sakla.
SIL sonucuna HIL veya saha etiketi verme.
```

### Bağımsız son inceleme

```text
Yalnız kanıtı değerlendir. Teslim kartından rastgele bir başarı iddiası seç,
yeni bir klasörde tekrar üret ve onu yanlışlayacak bir negatif girdi uygula.
Önceki commit'ten kalan log, sabit PASS, gizli truth, koşmayan test, eski SHA,
farklı profil ya da manuel düzenleme bulursan ilgili kartı yeniden aç.
Yeni iş eklemeden etkilenen alt bağımlılıkları ve gereken en küçük düzeltmeyi yaz.
```


## 19 • Uygulama dizini ve makine sözleşmesi

Aşağıdaki sıra bağımlılıkları sağlayan olası bir yürütmedir. Önceden tamamlanan kartların burada görünmesi bunların tekrar yapılmasını gerektirmez. Öncelik aynı anda hazır işlerde sıralama içindir. P1 veya P2 zorunlu kapsamdan otomatik düşmez. Dış kabul için fiziksel koşullar ayrıca aranır.

`HYDRONOM_TASKS_V2.json` aynı kartları içerir. `requires` zorunlu doğrudan öncüllerdir. `unlocks` doğrudan ardıllardır. `order` döngüsüz örnek sıradır. `owner` teknik sorumluluk alanıdır. `status` bu yayın anındaki kesittir. Güncel iş defterini commit, test ve delille ilerlet. Kayıtlı kartın kapsamı genişliyorsa yeni kanıt iste. Bu plana sonradan gelen bir kartın öncül ve ardıl listelerini birlikte güncelle ve döngü kontrolünü yinele.

|Teslim|Toplam|Kapalı kayıt|Açık ve dış|Son doğrulanacak kartlar|
|---|---:|---:|---:|---|
|R1|18|18|0|`HYD-B05`|
|R2|36|36|0|`HYD-S06`|
|R3|38|0|38|`HYD-ADT-04` ve beş aile|
|R4|30|0|30|`HYD-ADT-07`, `HYD-O04`, `HYD-U05`, `HYD-Z04`, `HYD-O05`|
|R5|21|0|21|`HYD-A14` (`HYD-ADT-05/06`)|
|R6|8|0|8|`HYD-T05`|
|R7|12|0|12|`HYD-ADT-08`, `HYD-F15-03`|
|HIL|5|0|5|`HYD-X05`|

### Sıra nasıl güncellenir?

1. Her ID tekil, tüm öncüller tanımlı, her öncülün sırası bağımlısından küçük olmalı.
2. Doğrudan ve dolaylı tüm yazılım kartları F15-03 kapanışından erişilebilir olmalı. Yazılım hiçbir X kartına bağlı olamaz. X05’in hem yazılım hem dış kabul öncülleri bulunur.
3. Yeni ihlal bulunursa değişikliği durdur, bağımlılık yönünü incele. Döngüyü gizlemek için testi veya gereksinimi silme. Gerekirse ortak sözleşmeyi önce gelen ayrı karta çıkar.
4. En erken açık teslimin hazır kartlarından birini seç. Eşit öncelikte önceki işi açan kök problemleri tercih et. Farklı dosya sahipliğindeki ekipler doğrudan öncüller tamamlanınca paralel çalışabilir.

## 20 • Mühendislik görevlerinin tamamı

Her kartın kabulü 16. bölümdeki kanıt şablonunu gerektirir. İlk 60 kimlik eski F listesinden korunmuştur. Yeni kartların uygulama ayrıntısı kendi teknik bölümündeki sınavlarla birlikte okunur. Mevcut olmayan dosya veya komut adı önerilen geliştirme hedefi olabilir. Dosya yolları depo köküne göredir. Test paketleri yeni iş veya yeniden doğrulama içindir.

### R1 • Sorumluluk ve sınırlar

#### HYD-F01-01 · Korunan Sensör Yaşam Döngüsü ve Konfigürasyon Doğrulama Değişikliklerinin Test ve Regresyon Kabulü

**001 / 168 · R1 · P0 · Geçmiş kayıt · Sensör ve Runtime**

- **Öncüller** — Yok
- **Doğrudan açar** — `HYD-F01-02`, `HYD-F01-03`, `HYD-F01-04`, `HYD-F06-04`
- **Alan** — `src/Hydronom.Runtime/Sensors/Runtime/CSharpSensorRuntime.cs`, `SensorRuntimeOptions.cs`, `SimImu/Gps/Depth/Lidar*Options.cs`, `SimImu/Gps/Depth/Lidar*.cs`, `RuntimeTelemetryPipeline.cs`, `Program.RuntimeTelemetry.cs`, `tests/Hydronom.Runtime.SensorSmokeTest/Program.cs`, `tests/Hydronom.Runtime.TelemetryPipelineSmokeTest/Program.cs`.
- **Amaç** — Önceki oturumda değiştirilen 12 sensör/runtime dosyasını Release (`-warnaserror`) derlemesiyle doğrulamak, atomik rollback, çalışırken `AddBackend` reddi, yinelenen `SensorId` reddi, geçersiz seçenek reddi ve `RandomSeed` determinizmi için otomatik regresyon testleri eklemek.

**Uygulama**

1. `SensorSmokeTest` içine 5 yeni regresyon ekle: (a) 2. backend `OpenAsync` fırlattığında 1. backend'in kapandığını ve `IsRunning == false` kaldığını kanıtla, (b) `IsRunning == true` iken `AddBackend` çağrısının `InvalidOperationException` attığını kanıtla, (c) aynı `SensorId` ile 2. backend kaydının `ArgumentException` attığını kanıtla, (d) negatif/NaN `RateHz`, `RangeMax <= RangeMin`, `BeamCount > 4096`, `OriginLat = 95`, `StaleSampleMs = 0` için `ArgumentOutOfRangeException` kanıtla, (e) aynı `RandomSeed` ile iki `SimGpsSensor` + `SimImuSensor` okumasının aynı gürültü dizisini ürettiğini kanıtla.
2. `TelemetryPipelineSmokeTest` içine iptal edilmiş token ile `StartAsync` çağrısının `OperationCanceledException` fırlattığını ve `maxSampleAgeMs <= 0` reddi regresyonlarını ekle.

**Kabul deneyi** — 0 derleme uyarısı, 0 hata (`-warnaserror`), eklenen tüm negatif/pozitif vakalar 100% geçer, hiçbir mevcut doğrulama zayıflatılmaz.

**Doğrulama** — T0 + T1 + T2. `dotnet build Hydronom.sln -c Release -warnaserror -m:1 -nodeReuse:false`, `Hydronom.Runtime.SensorSmokeTest`, `Hydronom.Runtime.TelemetryPipelineSmokeTest`, `Hydronom.Runtime.TelemetryHostSmokeTest`, `Hydronom.Runtime.CdseDegradedSmokeTest`, `Hydronom.Runtime.DiagnosticsSmokeTest`.

**Kapanış kanıtı** — Tüm hedeflenen testler ExitCode=0 ile geçer, çıktı logları kayıt altına alınır.

#### HYD-F01-02 · Harici Bileşen Kanıtı ve Simülasyon Provenance Projeksiyonunun Düzeltilmesi (`Runtime → TCP → Gateway`)

**002 / 168 · R1 · P0 · Geçmiş kayıt · Sensör ve Runtime**

- **Öncüller** — `HYD-F01-01`
- **Doğrudan açar** — `HYD-F01-04`, `HYD-F03-03`, `HYD-F04-03`
- **Alan** — `src/Hydronom.Runtime/Telemetry/TelemetryBridge.cs`, `src/Hydronom.Runtime/Telemetry/TcpRuntimeTelemetryPublisher.cs`, `src/HydronomOps.Gateway/Services/Mapping/RuntimeToGatewayMapper.RuntimeSummary.cs`, `src/HydronomOps.Gateway/Infrastructure/TcpIngress/RuntimeFrameParserParts/RuntimeFrameParser.RuntimeSummary.cs`, `tests/Hydronom.Runtime.TelemetryPipelineSmokeTest/Program.cs`, `tests/HydronomOps.Gateway.RuntimeSummaryIngressSmokeTest/Program.cs`.
- **Amaç** — Simüle sensörlerin Gateway tarafından fiziksel (`IsSimulated=false`) gösterilmesi kusurunu gidermek, `FusionTemporalEvidence` (domain, 8 bileşen modu, en eski bileşen zamanı) ve sensör yeteneklerini `RuntimeTelemetrySummary` → `TcpRuntimeTelemetryPublisher` → `RuntimeToGatewayMapper` hattında kayıpsız ve doğrulamalı taşımak.

**Uygulama**

1. `TelemetryBridge.cs` içinde `RuntimeTelemetryComponentModes` kaydını ve `RuntimeTelemetrySummary` üzerine geriye uyumlu `init` alanlarını (`AnySensorSimulated`, `AllSensorsSimulated`, `AnySensorReplay`, `FusionInputDomain`, `StateTimestampUtc`, `OldestComponentObservationUtc`, `ComponentModes`) ekle, `Sanitized()` içinde koru ve `TelemetryBridge.Project(...)` içinde `SensorHealth.Sensors` + `StateTelemetry.TemporalEvidence`'tan doldur.
2. `TcpRuntimeTelemetryPublisher.cs` NDJSON payload'ına yetenek alanlarını, simülasyon/replay bayraklarını, `fusionInputDomain`, `stateTimestampUtc`, `oldestComponentObservationUtc` ve `componentModes` alanlarını ekle.
3. `RuntimeToGatewayMapper.RuntimeSummary.cs` içinde `timestampUtc` zorunlu ve `<= _clock.UtcNow` doğrulaması ekle, `IsSimulated` değerini sabit `false` yerine gelen provenance/domain'den hesapla, çelişkili (`Physical` + `anySensorSimulated=true`), geleceğe dönük veya bozuk bileşen modlu özetleri `JsonException` ile reddet, `Fields` ve `Metrics` içine 8 bileşen modunu ve `runtime.oldestComponentAgeMs`'i yaz.
4. `RuntimeSummaryIngressSmokeTest` ve `TelemetryPipelineSmokeTest`'e simüle provenance, 8 bileşen modu, eski/gelecek/çelişkili özet reddi ve geriye uyumlu eski özet (`Unclassified`) testlerini ekle.

**Kabul deneyi** — Simüle `RuntimeTelemetrySummary` → Gateway sonucunda `SensorStateDto.IsSimulated == true`, `Fields["runtime.fusionInputDomain"] == "SimulationTruth"` ve 8 bileşen modu mevcut, bozuk/gelecek/çelişkili özetler `TotalMessagesReceived` sayacını artırmadan reddedilir.

**Doğrulama** — T0 + T1 + T2. `Hydronom.Runtime.TelemetryPipelineSmokeTest`, `Hydronom.Runtime.TelemetryHostSmokeTest`, `HydronomOps.Gateway.RuntimeSummaryIngressSmokeTest`, `HydronomOps.Gateway.RuntimeOpsSmokeTest`, `Hydronom.Studio.ContractSmokeTest` (canlı Gateway ile).

**Kapanış kanıtı** — İlgili 5 smoke testi yeşil, `git diff` temiz ve `check-repository.ps1` geçer.

#### HYD-F01-03 · Yapılandırma Çakışmalarının Giderilmesi ve Tekil Config Öncelik Sırası

**003 / 168 · R1 · P0 · Geçmiş kayıt · Sensör ve Runtime**

- **Öncüller** — `HYD-F01-01`
- **Doğrudan açar** — `HYD-F01-04`
- **Alan** — `src/Hydronom.Runtime/appsettings.json`, `src/Hydronom.Runtime/Configs/*.json`, `src/Hydronom.Runtime/ProgramParts/Program.Bootstrap.cs`, `scripts/check-runtime-mode.ps1`.
- **Amaç** — `appsettings.json` (`SensorSource:Type=None`, `VehicleId=hydronom-mini-rov`), `Configs/sensors.json` (`Type=TcpJson`) ve `Configs/runtime.json` (`EnableLidar=false`, `VehicleId=hydronom-main`) arasındaki gizli geçersiz kılma çakışmalarını temizlemek ve deterministik konfigürasyon yükleme + başlangıç doğrulaması kurmak.

**Uygulama**

1. `appsettings.json` ve `Configs/*.json` arasındaki yinelenen çelişkili anahtarları temizle, tek yetkili varsayılan kaynağı belirle.
2. `ReadPhysicsOptions` ve `ReadRuntimeOptions` için sonlu/pozitif doğrulama ekle (NaN/negatif kütle, atalet, tickMs başlangıçta reddedilir).
3. Konfigürasyon yükleme sırasını ve etkin kaynağı başlangıç özetinde açıkça logla.

**Kabul deneyi** — Aynı anahtarın birden fazla varsayılan dosyada çelişmemesi, geçersiz sayısal config ile Runtime sürecinin başlangıçta sıfır olmayan kodla çıkması.

**Doğrulama** — T0 + T1 + T2. `scripts/check-runtime-mode.ps1`, `scripts/check-runtime-cognition.ps1`, `Hydronom.Runtime.VehicleProfileBindingSmokeTest`.

**Kapanış kanıtı** — Çakışmasız varsayılan config, süreç ret testleri yeşil.

#### HYD-F01-04 · Değişikliklerin Arşiv Raporu ile Güvenli Dalda Sabitlenmesi

**004 / 168 · R1 · P0 · Geçmiş kayıt · Sensör ve Runtime**

- **Öncüller** — `HYD-F01-01`, `HYD-F01-02`, `HYD-F01-03`
- **Doğrudan açar** — `HYD-F02-01`
- **Alan** — `archive/development/0044-*.md`, `archive/development/INDEX.md`, `README.md`.
- **Amaç** — Depodaki `archive/development/` geleneğine uygun olarak F01 değişikliklerini tam derleme + test kanıtıyla yeni bir geliştirme dalında sabitlemek.

**Uygulama**

İki dilli (TR/EN) `0044` kaydı yaz, `INDEX.md` ve `README.md` M01.04 durumunu yalnız doğrulanmış kanıtlarla güncelle.

**Kabul deneyi** — `check-repository.ps1` geçer, tüm standalone smoke + canlı Gateway + Rust testleri yeşil.

**Doğrulama** — T0 + T1 + T2. Tam F01 doğrulama paketi + `cargo test --manifest-path hydrust/Cargo.toml --locked`.

**Kapanış kanıtı** — Temiz `git status`, belgeli kabul kanıtı.

#### HYD-F02-01 · Windows PowerShell 5.1 / PowerShell 7 / Linux Uyumlu Test ve Politika Betikleri

**005 / 168 · R1 · P0 · Geçmiş kayıt · Kalite ve CI**

- **Öncüller** — `HYD-F01-04`
- **Doğrudan açar** — `HYD-F02-02`
- **Alan** — `scripts/run-smoke-suite.ps1`, `scripts/check-repository.ps1`, `scripts/check-runtime-mode.ps1`, `scripts/check-runtime-cognition.ps1`.
- **Amaç** — Depo içindeki `run-smoke-suite.ps1` ve diğer betiklerin hem `pwsh` 7 (Linux/Windows CI) hem Windows PowerShell 5.1 (yerel geliştirme) üzerinde ExitCode, göreceli yol ve alt süreç sonlandırma hatası olmadan çalışmasını sağlamak.

**Uygulama**

1. `run-smoke-suite.ps1` içinde `Start-Process -PassThru` yerine `System.Diagnostics.ProcessStartInfo` + `ReadToEndAsync` + `WaitForExit()` kullan, timeout'ta PS 7'de `Kill($true)`, PS 5.1'de `taskkill /PID ... /T /F` kullan, `GetRelativePath` yerine tüm .NET sürümlerinde çalışan URI/substring göreceli yol yardımcısı ekle, `-Filter` parametresi ekle.
2. `check-repository.ps1`, `check-runtime-mode.ps1` ve `check-runtime-cognition.ps1`'i PS 5.1'de test edip uyumluluk sorunlarını gider.

**Kabul deneyi** — `powershell -File scripts/run-smoke-suite.ps1` Windows PS 5.1'de `passed=32 failed=0 standalone=32` döndürür, `pwsh` CI iş akışı bozulmaz.

**Doğrulama** — T0 + T1 + T2. `scripts/check-repository.ps1`, `scripts/run-smoke-suite.ps1`, `scripts/check-runtime-mode.ps1`, `scripts/check-runtime-cognition.ps1`.

**Kapanış kanıtı** — Tüm betikler Windows PS 5.1'de sıfır yalancı başarısızlıkla geçer.

#### HYD-F02-02 · xUnit Test Çatısının ve Mimari Bağımlılık Regresyon Testlerinin Kurulması

**006 / 168 · R1 · P0 · Geçmiş kayıt · Kalite ve CI**

- **Öncüller** — `HYD-F02-01`
- **Doğrudan açar** — `HYD-F02-03`, `HYD-F03-01`, `HYD-F03-02`, `HYD-F03-03`, `HYD-F03-04`
- **Alan** — `Hydronom.sln`, `tests/Hydronom.Architecture.Tests/` (yeni), `scripts/smoke-inventory.json` (veya xUnit ayrım politikası), `.github/workflows/foundation.yml`.
- **Amaç** — Standart `dotnet test` ile çalışabilen xUnit test projesi altyapısını kurmak ve katman bağımlılık kurallarını (`Core` yaprak bağımlılığı, `Contracts` UI/Gateway bağımsızlığı, AI'ın doğrudan aktüatör bağımlılığı olmaması) otomatik zorlamak (`M01.09`).

**Uygulama**

1. `tests/Hydronom.Architecture.Tests` xUnit projesini ekle, `Hydronom.sln`'ye kaydet ve `scripts/run-smoke-suite.ps1` envanter kuralını `xunit` modu destekleyecek şekilde genişlet.
2. Assembly referans testleri yaz: `Hydronom.Core` sıfır Hydronom bağımlılığı, `Hydronom.Contracts` sıfır UI/Gateway/Runtime bağımlılığı, `Hydronom.AI` `Hydronom.Runtime` bağımlılığı yasak, `Hydronom.Studio.Client` `HydronomOps.Gateway` proje bağımlılığı yasak.
3. `.github/workflows/foundation.yml` içine `dotnet test -c Release --no-build` adımını ekle.

**Kabul deneyi** — `dotnet test Hydronom.sln -c Release` yeşil, `check-repository.ps1` yeşil, yapay ihlalde mimari test kesin başarısız olur.

**Doğrulama** — T0 + T1 + T2. `dotnet build Hydronom.sln -c Release -warnaserror`, `dotnet test Hydronom.sln -c Release`, `scripts/check-repository.ps1`.

**Kapanış kanıtı** — xUnit testleri çözüm + envanter + CI akışına tam entegre.

#### HYD-F02-03 · CI ve Yerel Geliştirme İçin Tek Komut Doğrulama Çıktısı & UTF-8 Kodlama Temizliği

**007 / 168 · R1 · P1 · R1/R2 CI kabul kaydı · Kalite ve CI**

- **Öncüller** — `HYD-F02-02`
- **Doğrudan açar** — `HYD-B05`
- **Alan** — `scripts/verify-local.ps1` (yeni), `src/Hydronom.Runtime/Program.cs`, `src/Hydronom.Runtime/ProgramParts/Program.Bootstrap.cs`, `Program.RuntimeTelemetry.cs`.
- **Amaç** — Bozuk UTF-8 dizelerini (`Program.cs` satır 90, 154, `Program.Bootstrap.cs` vb.) temizlemek ve geliştirici/ajanların tek komutla `check-repository + build + test + smoke` koşturmasını sağlamak.

**Uygulama**

Bozuk kodlamalı stringleri temiz UTF-8'e çevir, `scripts/verify-local.ps1` ile hedefli/tam doğrulama seçenekleri sun.

**Kabul deneyi** — Tüm log çıktıları temiz UTF-8, `verify-local.ps1` PS 5.1 ve 7'de yeşil.

**Doğrulama** — T0 + T1 + T2. `scripts/verify-local.ps1`.

**Kapanış kanıtı** — Yerel tek komut doğrulaması yeşil.

#### HYD-F03-01 · Deterministik Saat ve Zaman Kaynağı Soyutlaması (`ITimeSource` / `ISimulationClock`)

**008 / 168 · R1 · P0 · Geçmiş kayıt · Core ve sözleşmeler**

- **Öncüller** — `HYD-F02-02`
- **Doğrudan açar** — `HYD-B05`, `HYD-F13-01`, `HYD-F06-01`, `HYD-F04-02`, `HYD-F05-02`
- **Alan** — `src/Hydronom.Core/Time/` (yeni: `ITimeSource.cs`, `SystemTimeSource.cs`, `DeterministicSimulationClock.cs`), `src/Hydronom.Runtime/StateRuntime/SimulationControlState.cs`, `tests/Hydronom.Core.Tests/`.
- **Amaç** — `DateTime.UtcNow` ve `Stopwatch.GetTimestamp()` doğrudan çağrılarını soyutlayarak deterministik replay, sabit adımlı simülasyon ve Windows saat çözünürlüğü çakışmalarının (`CommitSynthetic` aynı timestamp riski) önünü kapatmak (`M02.01`, `M06.01`).

**Uygulama**

1. `ITimeSource` (`DateTime UtcNow`, `long MonotonicTicks`, `long MonotonicFrequency`, `TimeDomainKind Domain`) ve deterministik `DeterministicSimulationClock` (sabit `Step(TimeSpan dt)`, monotonik tick + UTC üretimi) uygula.
2. `SimulationControlState` ve `SimSensorClock`'u `ITimeSource` enjeksiyonunu destekleyecek şekilde genişlet (geriye uyumlu varsayılan `SystemTimeSource`).
3. Monotonik UTC koruyucu: `SystemTimeSource` ardışık okumada Windows zamanlayıcı çözünürlüğü nedeniyle aynı UTC dönse bile `CommitSynthetic` için monotonik artışı güvence altına alan veya açık hata raporlayan testi ekle.

**Kabul deneyi** — Deterministik saatte 1000 adımlık koşu milisaniye/tick bazında birebir tekrarlanır, geriye giden adım reddedilir.

**Doğrulama** — T0 + T1 + T2. `dotnet test tests/Hydronom.Core.Tests`, `Hydronom.Runtime.LifecycleSmokeTest`, `Hydronom.Runtime.OpsVehicleProfileTelemetrySmokeTest`.

**Kapanış kanıtı** — Birim testleri yeşil, `SystemTimeSource` + `DeterministicSimulationClock` üretimde kullanıma hazır.

#### HYD-F03-02 · Koordinat Çerçeveleri ve SI Dönüşüm Ağacı (`IFrameTransformProvider`)

**009 / 168 · R1 · P0 · Geçmiş kayıt · Core ve sözleşmeler**

- **Öncüller** — `HYD-F02-02`
- **Doğrudan açar** — `HYD-B05`, `HYD-F06-01`, `HYD-P02`, `HYD-F08-03`
- **Alan** — `src/Hydronom.Core/Coordinates/` (yeni: `FrameId.cs`, `RigidTransform3D.cs`, `IFrameTransformProvider.cs`, `StaticFrameTree.cs`), `tests/Hydronom.Core.Tests/`.
- **Amaç** — `VehicleProfile` sensör ve itici montaj poz/rotasyonları ile `map ↔ base_link ↔ sensor_link` dönüşümlerini SI birimlerinde tanımlı ve testli bir çekirdek servisine taşımak (`M02.02`).

**Uygulama**

Sağ-el koordinat kuralını (`X` ileri, `Y` sağ/sol açık tanım — mevcut `Orientation.BodyToWorld` ile birebir hizalı!), dönüşüm bileşimi, tersleme, bilinmeyen/döngüsel çerçeve reddi ve `VehicleProfile.Sensors` montajından `StaticFrameTree` inşasını uygula.

**Kabul deneyi** — `BodyToWorld` ile birebir sayısal uyum (`< 1e-9`), ters dönüşüm kimlik hatası `< 1e-12`, bilinmeyen veya döngüsel çerçeve `InvalidOperationException` ile reddedilir.

**Doğrulama** — T0 + T1 + T2. `dotnet test tests/Hydronom.Core.Tests`.

**Kapanış kanıtı** — Çerçeve ağacı testleri yeşil, birim ve eksen kuralları belgelenmiş.

#### HYD-F03-03 · `Hydronom.Contracts` Sürümlü Telemetri ve Komut Sözleşmeleri (v1)

**010 / 168 · R1 · P0 · Geçmiş kayıt · Core ve sözleşmeler**

- **Öncüller** — `HYD-F01-02`, `HYD-F02-02`
- **Doğrudan açar** — `HYD-F07-01`, `HYD-B01`, `HYD-F13-01`, `HYD-F07-03`, `HYD-F07-04`, `HYD-F08-01`, `HYD-F09-01`, `HYD-F10-01`, `HYD-F10-03`, `HYD-F14-01`
- **Alan** — `src/Hydronom.Contracts/` (`RuntimeStatusV1.cs` korunur; yeni `TelemetryEnvelopeV1.cs`, `VehicleMotionV1.cs`, `SensorFusionSummaryV1.cs`, `ActuatorStatusV1.cs`, `MissionWorldSummaryV1.cs`, `OperatorCommandV1.cs`, `CommandAckV1.cs`, `DomainProvenanceV1.cs`), `tests/Hydronom.Core.Tests/`.
- **Amaç** — Şu an yalnızca `RuntimeStatusV1` barındıran `Hydronom.Contracts` projesini araç hareketi, sensör/füzyon bileşen kanıtı, aktüatör tahsisi, görev/dünya özeti, alarm/olay ve komut/ACK yaşam döngüsü için sürümlü (`SchemaVersion`, `Domain`, `VehicleId`, `ObservedUtc`, `IsValid()`) sözleşmelerle genişletmek (`M02.01`, `M02.03`, Phase 4 gereği).

**Uygulama**

1. Tüm sözleşmeleri immutable C# `record` + `IsValid()` doğrulama metotlarıyla tanımla (`RuntimeStatusV1` geriye dönük kırılmaz).
2. `DomainProvenanceV1` (`SimulationTruth`, `SimulationEstimated`, `Replay`, `Physical` — asla karıştırılmaz) alanını zorunlu kıl.
3. C# + JSON altın vektör (golden vector) serileştirme/red testlerini yaz (bozuk/gelecek zaman damgası, NaN/Inf, bilinmeyen domain, eksik vehicleId reddi).

**Kabul deneyi** — `Hydronom.Contracts` sıfır UI/Gateway/Runtime bağımlılığını korur, tüm geçerli/geçersiz altın vektör testleri yeşil.

**Doğrulama** — T0 + T1 + T2. `dotnet test tests/Hydronom.Core.Tests`, `Hydronom.Studio.ContractSmokeTest`.

**Kapanış kanıtı** — Sözleşmeler tanımlı, belgeli ve altın vektör testli.

#### HYD-F03-04 · `VehicleProfile` Katı Şema Doğrulayıcısı ve Eksik Profil Temizliği

**011 / 168 · R1 · P0 · Geçmiş kayıt · Core ve sözleşmeler**

- **Öncüller** — `HYD-F02-02`
- **Doğrudan açar** — `HYD-F04-01`, `HYD-F06-01`, `HYD-F06-03`, `HYD-F08-02`, `HYD-F14-01`
- **Alan** — `src/Hydronom.Core/Vehicles/Validation/`, `src/Hydronom.Runtime/Vehicles/Loading/VehicleProfilePackageLoader.cs`, `src/Hydronom.Runtime/Vehicles/Profiles/hydronom_mini_rov_2026/control.json`, `tests/Hydronom.VehicleProfile.SmokeTest/`.
- **Amaç** — `hydronom_mini_rov_2026/control.json` dosyasının 0 byte (boş) olması gibi profil kusurlarını gidermek, kütle, atalet, itici limitleri, sensör tanımları ve emniyet limitleri için katı doğrulama eklemek (`M02.04`).

**Uygulama**

1. `hydronom_mini_rov_2026/control.json` dosyasını geçerli mini ROV kontrol parametreleriyle doldur.
2. `VehicleProfileValidator` ile pozitif kütle/atalet, geçerli birim vektör yönü, pozitif `MaxForwardThrustN`, `CanReverse` tutarlılığı, yinelenen thruster/sensor ID reddi ve boş JSON dosya reddi ekle.
3. 3 mevcut profil (`hydronom_surface_mk1`, `hydronom_uuv_main_2026`, `hydronom_mini_rov_2026`) + negatif bozuk profil testlerini koş.

**Kabul deneyi** — Tüm geçerli profiller doğrulamadan geçer, boş JSON, sıfır yön vektörü, negatif kütle veya yinelenen kanal içeren profiller kesin reddedilir.

**Doğrulama** — T0 + T1 + T2. `Hydronom.VehicleProfile.SmokeTest`, `Hydronom.Runtime.VehicleProfileBindingSmokeTest`, `dotnet test tests/Hydronom.Core.Tests`.

**Kapanış kanıtı** — Profil paketleri eksiksiz ve şema doğrulamalı.

#### HYD-F07-01 · Tehdit Modeli ve Siber Güvenlik / Otonomi Emniyeti Sınır Belgesi

**012 / 168 · R1 · P0 · R1/R2 CI kabul kaydı · Gateway ve güvenlik**

- **Öncüller** — `HYD-F03-03`
- **Doğrudan açar** — `HYD-B05`, `HYD-F07-02`, `HYD-L01`
- **Alan** — `docs/security/THREAT_MODEL.md` (yeni), `src/Hydronom.Core/Security/` (yeni politika sözleşmeleri).
- **Amaç** — Yerel loopback, LAN ve uzak operasyon tehdit yüzeylerini, güven sınırlarını, anahtar yaşam döngüsünü ve siber güvenlik ile otonomi emniyeti arasındaki kesin ayrımı tanımlamak.

**Uygulama**

STRIDE tabanlı tehdit modeli, yetki matrisi (`Observer`, `Operator`, `SafetyOfficer`, `Admin`), anahtar rotasyonu ve ağ kısıt politikasını yaz.

**Kabul deneyi** — Her Gateway ve Runtime uç noktası tehdit matrisinde bir yetki seviyesine ve koruma mekanizmasına eşlenmiştir.

**Doğrulama** — T0 + T1 + T2. Belge ve şema inceleme kontrolü.

**Kapanış kanıtı** — Tehdit modeli onaylı ve F07 uygulama görevlerine girdi hazır.

#### HYD-F04-01 · Profil fiziği, itici limitleri ve sensör setinin Runtime simülasyonuna bağlanması

**013 / 168 · R1 · P0 · Geçmiş kayıt · Runtime entegrasyonu**

- **Öncüller** — `HYD-F03-04`
- **Doğrudan açar** — `HYD-B01`, `HYD-F04-02`, `HYD-F05-04`
- **Alan** — `src/Hydronom.Runtime/Actuators/ActuatorModels.cs`, `ActuatorManager.cs`, `ActuatorManager.Allocation.cs`, `src/Hydronom.Runtime/ProgramParts/Program.Thrusters.cs`, `Program.Bootstrap.cs`, `Program.RuntimeTelemetry.cs`, `Program.cs`.
- **Amaç** — Doğrulanan iki kritik kopukluğu gidermek: (1) `ActuatorManager`'ın tüm iticiler için tek sabit `MaxThrustN=22.0 N` kullanması yerine profildeki itici başına ileri/geri itki sınırlarını kullanması, (2) `ReadPhysicsOptions` ve `Program.RuntimeTelemetry.cs`'nin aktif `VehicleProfile` fizik ve sensör (ör. UUV derinlik sensörü) bilgilerini tüketmesi.

**Uygulama**

1. `ThrusterDesc` ve `Thruster` modeline opsiyonel `MaxForwardThrustN` ve `MaxReverseThrustN` (varsayılan `ActuatorManager.MaxThrustN`) ekle, `BuildThrusterMatrixFromGeometry`, `ComputeAchievedWrench_NoLock`, `RecomputeAuthorityProfile_NoLockRequired` ve saturation hesabını itici başına asimetrik limitlerle çalışacak şekilde güncelle.
2. `Program.Thrusters.cs` içinde `VehicleProfile.Actuation` iticilerinin gerçek `MaxForwardThrustN`/`MaxReverseThrustN` değerlerini `ThrusterDesc`'ye geçir.
3. `Program.Bootstrap.cs` içinde `activeVehicleContext.HasProfile` ise kütle, atalet ve hidrodinamik sürüklenme değerlerini profilden çöz (açık config override seçeneğini koruyarak).
4. `Program.RuntimeTelemetry.cs` içinde aktif profilde `DepthSensor` varsa ve config açıkça kapatmadıysa `EnableDepth=true` bağla, `SensorSource:Type=None` iken de isteğe bağlı bellek/diagnostik sensör+füzyon çalıştırılabilmesini destekle.

**Kabul deneyi** — `hydronom_uuv_main_2026` yüklendiğinde surge iticileri 18 N / -12 N, heave 14 N / -10 N, sway 10 N / -8 N sınırlar, `PhysicsOptions.MassKg == 13.5`, UUV profilinde derinlik sensörü otomatik aktiftir.

**Doğrulama** — T0 + T2 + T3. `Hydronom.Runtime.VehicleProfileBindingSmokeTest`, `Hydronom.Runtime.LifecycleSmokeTest`, yeni xUnit itici/fizik bağlama testleri.

**Kapanış kanıtı** — Profil parametreleri tek kaynaktan Runtime'a uçtan uca bağlanmış ve testle kanıtlanmış.

#### HYD-B01 · Yürütme sınırı kararı

**014 / 168 · R1 · P0 · R1/R2 CI kabul kaydı · Mimari ve kontrol yetkisi**

- **Öncüller** — `HYD-F04-01`, `HYD-F03-03`
- **Doğrudan açar** — `HYD-B02`, `HYD-B03`, `HYD-B04`, `HYD-L01`, `HYD-H01`
- **Alan** — Core, Runtime, Architecture.Tests

**Uygulama**

Program.Modules, PlatformControlModule, ActuationGate ve Apply çağrılarını giriş, çıkış, yazıcı ve kip bazında çıkar. C# deniz tahsisini referans simülasyona ayır.

**Kabul deneyi** — Derlenmiş bağımlılık ve çalışma zamanı çağrı iziyle fiziksel çıkışa erişen Sim yolu sayısı sıfır. İkinci yazıcıyı bilinçli ekleyen negatif örnek yakalanır.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Karar kaydı ve sahiplik testi

#### HYD-B02 · İticisiz durumda eski kuvvet

**015 / 168 · R1 · P0 · R1/R2 CI kabul kaydı · Mimari ve kontrol yetkisi**

- **Öncüller** — `HYD-B01`
- **Doğrudan açar** — `HYD-B05`
- **Alan** — Core, Runtime, Architecture.Tests

**Uygulama**

Önceki başarılı tahsisten sonra boş veya kullanılamaz kümede raporu ve son uygulanmış kuvveti incele. NO_THRUSTERS yolundaki ApplyAsync yan etkisini izole et.

**Kabul deneyi** — Önce dolu sonra kullanılamaz ve baştan boş iki ayrı deneyde yeni uygulama sıfır. Bir önceki komut tekrarlanmaz. Fizik simülatörü yalnız yeni sonucu alır.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Çağrı sayacı ve ardışık kuvvet izi

#### HYD-B03 · Kaynak ve yetenek sınırı

**016 / 168 · R1 · P0 · R1/R2 CI kabul kaydı · Mimari ve kontrol yetkisi**

- **Öncüller** — `HYD-B01`
- **Doğrudan açar** — `HYD-B05`, `HYD-L03`, `HYD-P04`
- **Alan** — Core, Runtime, Architecture.Tests

**Uygulama**

0.45 güven eşiği ile bileşen geçerliliğini ayrı tut. Görev zorunlu eksenlerini profil, gözlem yaşı ve belirsizlikten çöz.

**Kabul deneyi** — IMU ve derinliği geçerli GPS’siz araç derinlik hedefini değerlendirebilir. Küresel hedefi yalnızca toplam güven nedeniyle kabul edemez. Eski yatay ölçüm de ret alır.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Görev × ölçüm geçerlilik matrisi

#### HYD-B04 · Profil görünümleri

**017 / 168 · R1 · P0 · R1/R2 CI kabul kaydı · Mimari ve kontrol yetkisi**

- **Öncüller** — `HYD-B01`
- **Doğrudan açar** — `HYD-B05`, `HYD-L02`, `HYD-H06`, `HYD-U02`
- **Alan** — Core, Runtime, Architecture.Tests

**Uygulama**

Profil sürümü ve özetinden yetenek, simülasyon ve cihaz bağlamalarını ayrı üret. Mantıksal kimliği kanal numarası sanma. Config geçersiz kılımlarının kaynağını kaydet.

**Kabul deneyi** — Aynı kanal, belirsiz kanal etiketi ve yanlış profil sürümü reddedilir. Simülasyon hiçbir pin bilgisine ihtiyaç duymaz. Sessiz sayısal kanal türetme fiziksel yolda yasak.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Üç görünümün şeması ve fark raporu

#### HYD-B05 · Tek karar zinciri

**018 / 168 · R1 · P0 · R1/R2 CI kabul kaydı · Mimari ve kontrol yetkisi**

- **Öncüller** — `HYD-B02`, `HYD-B03`, `HYD-B04`, `HYD-F02-03`, `HYD-F03-01`, `HYD-F03-02`, `HYD-F07-01`
- **Doğrudan açar** — `HYD-F04-02`, `HYD-L04`, `HYD-S01`
- **Alan** — Core, Runtime, Architecture.Tests

**Uygulama**

Görev, plan, dünya, kestirim ve yürütme revizyonlarını aynı adımın değişmez görüntüsüne bağla. Süresi dolan hedefi yeniden kullanma.

**Kabul deneyi** — Planlama ile uygulama arasına iptal ve dünya değişimi yerleştir. Eski hedefin uygulanması sıfır. Ret gerekçesinden hangi revizyonun değiştiği anlaşılır.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Yarış durumu testleri

### R2 • İlk birleşik görev

#### HYD-F13-01 · `Hydronom.Data` Projesi ve Değişmez Kayıt Arşivi (`HydronomRunArchive v1`)

**019 / 168 · R2 · P1 · R1/R2 CI kabul kaydı · Kayıt ve replay**

- **Öncüller** — `HYD-F03-01`, `HYD-F03-03`
- **Doğrudan açar** — `HYD-F13-02`, `HYD-S03`, `HYD-F13-03`, `HYD-F08-05`, `HYD-F09-05`, `HYD-F11-01`
- **Alan** — `src/Hydronom.Data/Hydronom.Data.csproj` (yeni), `Hydronom.sln`, `src/Hydronom.Runtime/`, `src/HydronomOps.Gateway/`, `tests/Hydronom.Data.Tests/` (yeni xUnit).
- **Amaç** — Her simülasyon veya operasyon koşusunu, git/sürüm bilgisi, araç profili hash'i, senaryo hash'i, simülasyon tohumu, telemetri zaman serisi, olaylar ve karar kayıtlarıyla tek bir değişmez ve indekslenmiş arşiv formatında saklamak.

**Uygulama**

Manifest (SHA-256 doğrulamalı), zaman indeksli stream yazıcı/okuyucu, bozuk kayıt tespiti, CSV/JSON/NDJSON dışa aktarıcı.

**Kabul deneyi** — Yazılan 10.000 çerçevelik kayıt kayıpsız geri okunur, rasgele zaman erişimi (`Seek(utc)`) `< 10 ms`, değiştirilmiş arşiv manifest doğrulamasında reddedilir.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.Data.Tests -c Release`, `scripts/check-repository.ps1`.

**Kapanış kanıtı** — Kayıt/okuma/bütünlük/dışa aktarma testleri yeşil.

#### HYD-F06-01 · Bağımsız `Hydronom.Simulation` Projesi ve Deterministik 6-DoF Rijit Cisim Çekirdeği

**020 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Simülasyon**

- **Öncüller** — `HYD-F03-01`, `HYD-F03-02`, `HYD-F03-04`
- **Doğrudan açar** — `HYD-F06-02`, `HYD-F06-04`, `HYD-F13-02`, `HYD-F06-03`, `HYD-P06`, `HYD-F14-01`
- **Alan** — `src/Hydronom.Simulation/Hydronom.Simulation.csproj` (yeni), `Hydronom.sln`, `src/Hydronom.Runtime/Hydronom.Runtime.csproj`, `tests/Hydronom.Simulation.Tests/` (yeni xUnit).
- **Amaç** — Runtime içine gömülü sentetik fizik kodunu bağımsız, deterministik, 3×3 atalet tensörlü ve RK4 integratörlü `Hydronom.Simulation` kütüphanesine çıkarmak (`M06.01`, `M06.02`).

**Uygulama**

`IDynamicsModel`, `RigidBody6DofIntegrator` (RK4 + yarı-örtük Euler seçimi, Coriolis/merkezcil terimler, enerji ve sonluluk denetimi) ve `SimulationEngine` (sabit `dt`, `DeterministicSimulationClock`) uygula.

**Kabul deneyi** — Analitik testlerde (sabit kuvvet altında $x(t)=\frac{1}{2}at^2$, serbest dönme, doğrusal sönümleme $v(t)=v_0 e^{-(c/m)t}$) bağıl hata `< 1e-4`, 10.000 adımda sayısal kararsızlık/NaN sıfır.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Simulation.Tests -c Release`, `scripts/check-repository.ps1`.

**Kapanış kanıtı** — Bağımsız `Hydronom.Simulation` derlenir, analitik fizik testleri yeşil.

#### HYD-F07-02 · `HydronomOps.Gateway` Kimlik Doğrulama, RBAC ve Denetim Günlüğü

**021 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Gateway ve güvenlik**

- **Öncüller** — `HYD-F07-01`
- **Doğrudan açar** — `HYD-F07-03`, `HYD-L07`, `HYD-F08-01`, `HYD-F10-01`, `HYD-F10-03`, `HYD-F11-05`
- **Alan** — `src/HydronomOps.Gateway/Security/` (yeni: `GatewayAuthOptions.cs`, `TokenAuthenticationHandler.cs`, `OperatorRolePolicy.cs`, `AuditLogService.cs`), `src/HydronomOps.Gateway/Program.cs`, `src/Hydronom.Studio.Client/`.
- **Amaç** — Gateway'i açık/anonim loopback durumundan çıkarıp rol tabanlı yetkilendirme, geçersiz/süresi dolmuş kimlik reddi, CORS/origin kısıtı ve her komut denemesi için kalıcı denetim günlüğüyle güvenceye almak.

**Uygulama**

1. `Observer` (salt okunur), `Operator` (görev/mod), `SafetyOfficer` (`EStop`/Clear/Disarm), `Admin` rollerini uygula, anahtarlar yalnızca ortam değişkeni veya dış gizli depodan okunur (repo'da sabit gizli anahtar yasak).
2. Yerel geliştirme için açık opt-in loopback salt-okunur modu ile uzak/komut modunun zorunlu auth + TLS gereksinimini ayır.
3. Her komut isteği (kabul/ret, operatör ID, rol, komut özeti, UTC zaman, sonuç) yapısal denetim günlüğüne yazılır.

**Kabul deneyi** — Yetkisiz veya `Observer` rolündeki istemci komut uç noktasından `401`/`403` alır, süresi dolmuş token reddedilir, tüm kabul/ret kararları denetim kaydına düşer.

**Doğrulama** — T0 + T1 + T2. `tests/Hydronom.Security.Tests/` (yeni xUnit), `Hydronom.Studio.ContractSmokeTest`.

**Kapanış kanıtı** — AuthN/AuthZ/Audit entegrasyon testleri yeşil.

#### HYD-F06-02 · Hidrodinamik, Kaldırma Kuvveti, Ek Kütle ve Deniz/Su Altı Ortam Modeli

**022 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Simülasyon**

- **Öncüller** — `HYD-F06-01`
- **Doğrudan açar** — `HYD-S03`, `HYD-F06-05`, `HYD-M01`, `HYD-D01`, `HYD-Y01`, `HYD-F08-04`, `HYD-F11-03`
- **Alan** — `src/Hydronom.Simulation/Dynamics/MarineHydrodynamicsModel.cs`, `src/Hydronom.Simulation/Environment/OceanEnvironmentField.cs`, `tests/Hydronom.Simulation.Tests/`.
- **Amaç** — `VehicleProfile.Physical` (`buoyancy`, `hydrodynamics`, `addedMass`) verilerini tam kullanan gerçekçi deniz/su altı kuvvet modeli kurmak.

**Uygulama**

Arşimet kaldırma kuvveti + CoB–CoM doğrultucu momenti, eksenel ek kütle, doğrusal/kuadratik sürüklenme, 3D su akıntısı vektör alanı, yüzey rüzgârı ve spektral/sinüzoidal dalga bozucusu ekle.

**Kabul deneyi** — Nötr kaldırmalı UUV derinlik dengesinde sürüklenmez, pozitif kaldırmalı UUV beklenen terminal yükselme hızına yakınsar, bilinen sabit akıntıda sürüklenme hızı analitik beklentiyle `< 2%` uyumludur.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Simulation.Tests -c Release`.

**Kapanış kanıtı** — Hidrodinamik ve ortam kuvveti doğrulama testleri yeşil.

#### HYD-F06-04 · Aktüatör Dinamiği, Batarya/Enerji ve Sensör Hata Enjeksiyon Modelleri

**023 / 168 · R2 · P1 · R1/R2 CI kabul kaydı · Simülasyon**

- **Öncüller** — `HYD-F06-01`, `HYD-F01-01`
- **Doğrudan açar** — `HYD-S04`, `HYD-F06-05`, `HYD-P05`, `HYD-ADT-03`, `HYD-F11-02`
- **Alan** — `src/Hydronom.Simulation/Actuators/ActuatorDynamicsModel.cs`, `BatteryEnergyModel.cs`, `src/Hydronom.Simulation/Sensors/SensorFaultInjector.cs`, `tests/Hydronom.Simulation.Tests/`.
- **Amaç** — Gerçek dünya bozucularını (ESC 1. derece gecikme, itici sıkışma/kaybı, batarya gerilim düşümü, sensör bias/random-walk/latency/dropout/stuck/outlier, su altı GPS kesintisi) deterministik olarak simüle etmek.

**Uygulama**

Tohumlu (seeded) hata profilleri, zamanlanmış arıza enjeksiyon çizelgesi ve batarya/enerji tüketim integrasyonu ekle.

**Kabul deneyi** — Aynı tohumla hata dizisi %100 tekrarlanabilir, enjekte edilen dropout/stuck/outlier füzyon ve güvenlik testlerinde beklenen sapma/reddi tetikler.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Simulation.Tests -c Release`.

**Kapanış kanıtı** — Arıza enjeksiyonu ve enerji modeli birim/entegrasyon testleri yeşil.

#### HYD-F13-02 · Dosya Tabanlı Deterministik Replay Motoru ve Dijital İkiz Karşılaştırıcısı

**024 / 168 · R2 · P1 · R1/R2 CI kabul kaydı · Kayıt ve replay**

- **Öncüller** — `HYD-F13-01`, `HYD-F06-01`
- **Doğrudan açar** — `HYD-S05`, `HYD-ADT-01`, `HYD-F11-03`, `HYD-F14-02`
- **Alan** — `src/Hydronom.Data/Replay/RunArchiveReplayer.cs`, `src/Hydronom.Data/DigitalTwin/TwinComparisonService.cs`, `tests/Hydronom.Data.Tests/`.
- **Amaç** — `HydronomRunArchive` kaydını tekrar oynatarak aynı girdiler altında yeni algoritma veya kalibre edilmiş dijital ikiz modelinin eski koşuya göre konum, hız, yönelim, itki ve enerji farklarını ölçmek.

**Uygulama**

Zaman hizalı karşılaştırma (RMSE, max sapma, faz gecikmesi, enerji farkı), regresyon eşik denetleyicisi.

**Kabul deneyi** — Aynı model+tohum replay'inde sapma `0.0` (`< 1e-12`), kasıtlı parametre bozulmasında sapma raporu doğru ekseni ve büyüklüğü bildirir.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.Data.Tests -c Release`.

**Kapanış kanıtı** — Replay ve dijital ikiz karşılaştırma testleri yeşil.

#### HYD-L01 · HR/1 uyumluluk kararı

**025 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydroLink**

- **Öncüller** — `HYD-B01`, `HYD-F07-01`
- **Doğrudan açar** — `HYD-L02`, `HYD-H01`
- **Alan** — Hydronom.Contracts, HydRust wire, host adaptörü

**Uygulama**

Üç eski tipi, 256 bayt yük sınırını ve eski okuyucuları envanterle. Yeni anlamları eski kimliklere yükleme. Yeni ana sürüm ya da uzantı kararını belgeye bağla.

**Kabul deneyi** — Eski vektörler iki dilde değişmeden geçer. Sürüm uzlaşması başarısızsa yalnız tanı durumu oluşur. Mesajın parçalanması tanımsız kalmaz.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Sürüm matrisi ve bayt bütçesi

#### HYD-L02 · Yetenek ve oturum tanıtımı

**026 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydroLink**

- **Öncüller** — `HYD-L01`, `HYD-B04`
- **Doğrudan açar** — `HYD-L03`, `HYD-L04`, `HYD-H02`
- **Alan** — Hydronom.Contracts, HydRust wire, host adaptörü

**Uygulama**

Araç, yürütücü, oturum, profil özeti, desteklenen kipler, çerçeveler ve sınır sürümünü karşılaştır. Ortak yeteneği hesapla.

**Kabul deneyi** — Yanlış araç, aynı araç eski oturum, değişmiş profil, bilinmeyen zorunlu özellikte hareket isteği reddedilir. Bağlantı tek başına izin vermez.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — İki dilde tanıtım vektörleri

#### HYD-H01 · Taşınabilir çekirdek

**027 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydRust taşınabilir yürütme**

- **Öncüller** — `HYD-B01`, `HYD-L01`
- **Doğrudan açar** — `HYD-H02`, `HYD-H04`
- **Alan** — hydrust/crates/hydrust-core, host ve test adaptörleri

**Uygulama**

Saat, ölçüm, hedef ve sonuç için sınırlı Rust arayüzleri oluştur. İşletim sistemi ve cihaz bağımlılıklarını adaptörlere bırak.

**Kabul deneyi** — Host testleri ve seçilen no_std derleme kontrolü geçer. Çekirdek UI, dinamik ağ istemcisi ve ML modeli olmadan derlenir.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Bellek haritası ve derleme raporu

#### HYD-F04-02 · Test Edilebilir `RuntimeAutonomyHost` Ayrıştırması (`Program.cs` Kompozisyonu)

**028 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Runtime entegrasyonu**

- **Öncüller** — `HYD-F03-01`, `HYD-F04-01`, `HYD-B05`
- **Doğrudan açar** — `HYD-F07-03`, `HYD-S01`, `HYD-F04-03`, `HYD-H08`, `HYD-F06-05`
- **Alan** — `src/Hydronom.Runtime/Hosting/RuntimeAutonomyHost.cs` (yeni), `src/Hydronom.Runtime/Program.cs`, `src/Hydronom.Runtime/ProgramParts/`.
- **Amaç** — Referans SIL kapsamı. `Program.cs` (1086 satır) içindeki gerçek otonomi döngüsünü kopyalamadan, hem gerçek `Hydronom.Runtime.exe` giriş noktası hem de uçtan uca kabul testleri (deterministik saat ve gerçek TCP/CommandServer ile) tarafından doğrudan çalıştırılabilir temiz bir `RuntimeAutonomyHost` sınıfına sarmalamak.

**Uygulama**

1. `RuntimeAutonomyHost` oluştur: `InitializeAsync()`, `StepOnceAsync(CancellationToken)` (tek gerçek döngü tick'i: ExternalPose → Perception → Scheduler [Analysis/Planning/Decision/Control/ActuatorCommand] → ActuationGate → Physics → Scenario → TelemetryPipeline → Cognition), `RunLoopAsync(CancellationToken)` ve `DisposeAsync()`.
2. Enjekte edilebilir `ITimeSource` desteği ekle (üretimde `SystemTimeSource`, deterministik replay/testlerde `DeterministicSimulationClock`).
3. `Program.cs`'yi ince giriş noktası yaparak `RuntimeAutonomyHost`'u çağırmasını sağla — sıfır davranış sapması.

**Kabul deneyi** — `check-runtime-mode.ps1` ve `check-runtime-cognition.ps1` gerçek süreç kontrolleri geçer, `StepOnceAsync` ile gerçek döngü birebir çalışır. Bu kartın geçmesi kestirimli veya HydRust Host kabulü vermez.

**Doğrulama** — T0 + T2 + T3. `scripts/check-runtime-mode.ps1`, `scripts/check-runtime-cognition.ps1`, `Hydronom.Runtime.LifecycleSmokeTest`.

**Kapanış kanıtı** — `Program.cs` ve kabul testleri aynı `RuntimeAutonomyHost` motorunu çalıştırır.

#### HYD-L03 · Ölçüm ve sağlık yükleri

**029 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydroLink**

- **Öncüller** — `HYD-L02`, `HYD-B03`
- **Doğrudan açar** — `HYD-H04`, `HYD-L05`
- **Alan** — Hydronom.Contracts, HydRust wire, host adaptörü

**Uygulama**

Ölçüm kimliği, birim, kaynak, yerel yakalama sayacı, dönüştürülmüş zaman, belirsizlik, kalite ve montaj revizyonu taşı. Büyük taramayı bağlanmış ayrı veri akışına ayır.

**Kabul deneyi** — Yarım tarama geçerli sayılmaz. Aynı ölçüm iki kere füzyona giremez. Sensör çevrimiçi fakat ölçüm bayat durumu gösterilebilir.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — IMU, GNSS, derinlik ve tarama örnekleri

#### HYD-L04 · Hedef ve yanıt yaşam döngüsü

**030 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydroLink**

- **Öncüller** — `HYD-L02`, `HYD-B05`
- **Doğrudan açar** — `HYD-L05`, `HYD-H05`, `HYD-O01`
- **Alan** — Hydronom.Contracts, HydRust wire, host adaptörü

**Uygulama**

Hedefin eksenlerini, anlamını, referansını, işlem kimliğini, kira süresini ve değiştirdiği hedefi bildir. Kabul, uygulanma, kısıt, red ve sona ermeyi ayır.

**Kabul deneyi** — Aynı kimlik ve içerik iki kez işlenmez. Aynı kimlik farklı içerikle reddedilir. ACK kaybında uygulama uydurulmaz. Yetkisiz eksen yok.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Geçiş tablosu ve komut geçmişi

#### HYD-H02 · Oturum ve yerel veto

**031 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydRust taşınabilir yürütme**

- **Öncüller** — `HYD-H01`, `HYD-L02`
- **Doğrudan açar** — `HYD-H03`
- **Alan** — hydrust/crates/hydrust-core, host ve test adaptörleri

**Uygulama**

Başlangıç, gözlem, hazır, etkin, bozulmuş ve kilitli hata durumlarını açık olaylarla yönet. Yerel ret üst katman tarafından kaldırılamasın.

**Kabul deneyi** — Başlangıçta izin kapalı. Kimlik değişiminde eski hedef geçersiz. Yeniden bağlanmak tek başına yeniden etkinleştirmez.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Durum tablosu ve tüm geçiş testleri

#### HYD-F07-03 · `Gateway ↔ Runtime` İmzalı Komut / ACK Köprüsü (`Core.Communication` Entegrasyonu)

**032 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Gateway ve güvenlik**

- **Öncüller** — `HYD-F03-03`, `HYD-F07-02`, `HYD-F04-02`
- **Doğrudan açar** — `HYD-F07-04`, `HYD-S03`, `HYD-F10-01`, `HYD-F10-03`, `HYD-F12-01`
- **Alan** — `src/Hydronom.Runtime/CommandServer.cs`, `src/HydronomOps.Gateway/Services/Commands/RuntimeCommandBridgeService.cs` (yeni), `src/HydronomOps.Gateway/Endpoints/CommandEndpoints.cs` (yeni), `src/Hydronom.Contracts/`.
- **Amaç** — `Hydronom.Core.Communication` ve `Core.Commanding` içinde zaten test edilmiş olan HMAC-SHA256, sequence anti-replay ve `CommandAuthority` katmanını canlı `Gateway → Runtime CommandServer` komut yoluna bağlamak, komut yaşam döngüsü (`Queued`, `Accepted`, `Rejected`, `Expired`, `Executed`, `Cancelled`) ACK'lerini döndürmek.

**Uygulama**

1. `CommandServer`'a sürümlü, HMAC imzalı, TTL ve monotonik sequence doğrulamalı `OperatorCommandV1` kabul katmanı ekle (imzasız/bozuk/tekrarlanan/süresi dolmuş/yanlış `VehicleId` komutlar `CommandAckV1(Rejected)` döner).
2. Gateway üzerinden `POST /api/v1/vehicles/{vehicleId}/commands` uç noktasını (RBAC korumalı) `CommandServer`'a bağla ve ACK sonucunu hem HTTP hem WebSocket olay olarak yayınla.
3. Bağlantı kalitesi (RTT, paket kaybı, son heartbeat yaşı) metriklerini ve kopmada otomatik güvenli yeniden bağlanmayı uygula.

**Kabul deneyi** — Yetki, oturum, sürüm ve süre koşulları sağlanmış simülasyon isteğinde doğru ACK üretilir. Reddedilen istek yan etki oluşturmaz. Gateway yanıtı hareket kanıtına dönüşmez. Bağlantı kesildiğinde kiraya bağlı yetki zamanında geri alınır.

**Doğrulama** — T0 + T1 + T2. `dotnet test tests/Hydronom.Security.Tests`, `Hydronom.Core.RuntimeCommandBridgeAckSmokeTest`, `Hydronom.Core.SecureCommandReceiverSmokeTest`.

**Kapanış kanıtı** — Canlı Gateway → Runtime güvenli komut/ACK zinciri uçtan uca doğrulanmış.

#### HYD-S01 · İki ayrı durum kaynağı

**033 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Kapalı çevrim ve kayıt**

- **Öncüller** — `HYD-F04-02`, `HYD-B05`
- **Doğrudan açar** — `HYD-F04-03`, `HYD-F05-01`, `HYD-S02`, `HYD-P01`
- **Alan** — RuntimeAutonomyHost, Simulation, Gateway, Data

**Uygulama**

Truth deposu ve karar görüntüsünü ayır. Kestirimli kipte karar modülüne yalnız kabul edilmiş kestirim arayüzünü ver. Hakemi salt okunur tut.

**Kabul deneyi** — Testte truth erişimini yasaklayan okuyucu ile görev ilerler. Karar kaydında her adım için kestirim kimliği veya açık ret vardır.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kaynak erişim sayacı

#### HYD-H04 · Sanal cihaz katmanı

**034 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydRust taşınabilir yürütme**

- **Öncüller** — `HYD-H01`, `HYD-L03`
- **Doğrudan açar** — `HYD-H05`
- **Alan** — hydrust/crates/hydrust-core, host ve test adaptörleri

**Uygulama**

Ölçüm zamanını okuma anından ayır. Kanal başına sıra, kalibrasyon ve hataları koru. Host adaptörü simülasyon ölçümlerini alsın.

**Kabul deneyi** — Sensörlerin farklı hızlarında aynı kayıt aynı sıra ve zamanları üretir. Kayıp örnek sahte sıfıra dönüşmez.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Sanal cihaz yeniden oynatma testi

#### HYD-L05 · Saat eşleme ve sıra

**035 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydroLink**

- **Öncüller** — `HYD-L04`, `HYD-L03`
- **Doğrudan açar** — `HYD-L06`, `HYD-H03`
- **Alan** — Hydronom.Contracts, HydRust wire, host adaptörü

**Uygulama**

Bağımsız saatler için kayma ve belirsizlik bütçesi tanımla. Sayaç sarma, yeniden başlatma ve yeniden sıralamada yeni epoch gereksinimini belirle.

**Kabul deneyi** — İki farklı başlangıçtan gelen eş süreli akışta aynı karar çıkar. Süresi belirsiz hedef reddedilir. Saat geri sıçramasında eski yetki uzamaz.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Sanal saat izleri

#### HYD-F07-04 · Sürümlü Telemetri Akışı, TLS Taşıması ve İletişim Kalitesi Gözlemlenebilirliği

**036 / 168 · R2 · P1 · R1/R2 CI kabul kaydı · Gateway ve güvenlik**

- **Öncüller** — `HYD-F03-03`, `HYD-F07-03`
- **Doğrudan açar** — `HYD-S04`, `HYD-F10-03`, `HYD-O03`, `HYD-F12-03`, `HYD-Q02`, `HYD-X01`
- **Alan** — `src/Hydronom.Runtime/TcpJsonServer.cs`, `src/HydronomOps.Gateway/Infrastructure/TcpIngress/RuntimeTcpClientService.cs`, `RuntimeFrameParser.cs`.
- **Amaç** — `TcpJsonServer` ↔ `RuntimeTcpClientService` bağlantısını `TelemetryEnvelopeV1` sürümleme, opsiyonel TLS 1.3 (uzak dağıtım için zorunlu), gecikme/kayıp metrikleri ve kopma-kurtarma regresyonlarıyla olgunlaştırmak.

**Uygulama**

Sürüm uyumsuzluğu reddi, TLS sertifika yapılandırması (loopback düz TCP + uzak zorunlu TLS), bağlantı kalitesi (`LinkQualityMetrics`) yayını ve kopma/yeniden bağlanma entegrasyon testi.

**Kabul deneyi** — Sürüm uyumsuz veya bozuk çerçeveler düşürülür, TCP kesilip geri geldiğinde Gateway otomatik yeniden bağlanır ve tazelik göstergesi doğru geçiş yapar.

**Doğrulama** — T0 + T1 + T2. `dotnet test tests/Hydronom.Security.Tests`, `Hydronom.Runtime.LifecycleSmokeTest`, `Hydronom.Core.TcpTransportSmokeTest`.

**Kapanış kanıtı** — Sürümlü/TLS destekli taşıma ve kopma-kurtarma testleri yeşil.

#### HYD-F04-03 · Uçtan Uca Kabul Test Paketi — Bölüm 1 (Senaryolar 1–4)

**037 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Runtime entegrasyonu**

- **Öncüller** — `HYD-F04-02`, `HYD-F01-02`, `HYD-S01`
- **Doğrudan açar** — `HYD-F04-04`
- **Alan** — `tests/Hydronom.Autonomy.AcceptanceTests/` (yeni xUnit projesi), `Hydronom.sln`, `scripts/smoke-inventory.json`.
- **Amaç** — Referans SIL kapsamı. F04 aşamasının ilk 4 zorunlu kabul senaryosunu `RuntimeAutonomyHost` + `HydronomOps.Gateway` gerçek hattında otomatik doğrulamak.

**Uygulama**

1. **Test 1 — Başarılı Görev Yürütme:** `hydronom_uuv_main_2026` veya `hydronom_surface_mk1` profiliyle çok hedefli bir görevi `CommandServer` üzerinden `ARM` edip gerçek `Analysis → Planning → Decision → Control → SafetyLimiter → SimulationActuationGate → ActuatorManager → IntegrateMarine → ScenarioController → RuntimeTelemetryPipeline` döngüsünde tamamlat, nihai konum hatası `< tolerance`, tüm görev hedefleri tamamlandı, füzyon `VehicleStateStore` kabul edilmiş güncellemeler içerir, `RuntimeTelemetrySummary` `IsSimulated=true` ve geçerli 8 bileşen kanıtı üretir.
2. **Test 2 — Geçersiz Sensör Verisi Reddi:** NaN/Inf, gelecek zaman damgası, yanlış `VehicleId`/`FrameId`, bozuk `LaserScan` aralığı ve kohort dışı skew enjekte et, `CSharpSensorRuntime` / `CapabilityDrivenStateEstimator` / `StateAuthorityManager` tarafından reddedildiğini ve önceki geçerli durumun bozulmadığını doğrula.
3. **Test 3 — Bayat Telemetri Yönetimi:** Dış TCP çerçevesi veya kontrol durumu `MaxControlAgeMs` (500 ms) ötesine yaşlandığında algı ve aktüasyon kapısının anında nötrlediğini, tutulan füzyon bileşeninin `MaxSampleAgeMs` sonrası `Unavailable` olduğunu ve Gateway'in bayat/gelecek telemetriyi doğru işaretlediğini/reddettiğini doğrula.
4. **Test 4 — Güvenlik Kısıtı Zorlaması:** `ESTOP`, `DISARM`, manuel lease zaman aşımı, `SafetyLimiter` eksen hız/mutlak limitleri, geçersiz `dt > 0.25s` ve sonlu olmayan wrench'in nötrleme/kırpma zorladığını doğrula.

**Kabul deneyi** — 4/4 senaryo gerçek Runtime bileşenleriyle (sıfır sahte başarı, sıfır bypass) deterministik olarak geçer. Bu kartın geçmesi kestirimli veya HydRust Host kabulü vermez.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release`.

**Kapanış kanıtı** — 4 senaryo CI'da yeşil ve ayrıntılı doğrulama raporu üretir.

#### HYD-L06 · Sınırlı taşıma

**038 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydroLink**

- **Öncüller** — `HYD-L05`
- **Doğrudan açar** — `HYD-L07`
- **Alan** — Hydronom.Contracts, HydRust wire, host adaptörü

**Uygulama**

Akış ve mesaj taşıyıcılarını ayır. Paket uzunluğu, kuyruk, işlem süresi ve taşmayı sınırla. Sağlık ve iptali büyük telemetriden ayrı tut.

**Kabul deneyi** — Tek baytlık parçalar, bitişik paketler, aşırı boyut, kopma ve dolu kuyrukta bellek bütçesi korunur. Eksik hedef işlenmez.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Okuyucu testleri ve düşüm sayaçları

#### HYD-H03 · Bağlantı gözetimi

**039 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydRust taşınabilir yürütme**

- **Öncüller** — `HYD-H02`, `HYD-L05`
- **Doğrudan açar** — `HYD-H05`, `HYD-H07`
- **Alan** — hydrust/crates/hydrust-core, host ve test adaptörleri

**Uygulama**

Geçerli hedef, heartbeat ve ölçüm tazeliğini ayrı gözet. Profil bazlı bozulma politikasını yalnız sanal çıkışta uygula.

**Kabul deneyi** — Heartbeat varken hedef zaman aşımı ve tersini ayrı enjekte et. Her durumda tanımlı sürede politika tetiklenir. Host çöküşünde eski hedef yenilenmez.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Son geçerli hedef ve tepki süresi

#### HYD-F04-04 · Uçtan Uca Kabul Test Paketi — Bölüm 2 (Senaryolar 5–8)

**040 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Runtime entegrasyonu**

- **Öncüller** — `HYD-F04-03`
- **Doğrudan açar** — `HYD-F04-05`, `HYD-F05-01`, `HYD-F05-03`
- **Alan** — `tests/Hydronom.Autonomy.AcceptanceTests/`.
- **Amaç** — Referans SIL kapsamı. F04 aşamasının kalan 4 zorunlu kabul senaryosunu `RuntimeAutonomyHost` üzerinde otomatik doğrulamak.

**Uygulama**

1. **Test 5 — Görev İptali ve Revizyon Yönetimi:** Görev ortasında `STOP` ve yeni `GoToPoint` gönder, `RuntimeTaskAuthority.Revision` artışını, önceki göreve ait kuvvetin anında nötrlendiğini ve yeni hedefe temiz geçişi doğrula.
2. **Test 6 — Aktüatör Doyumu:** Profil itici limitlerini aşan kuvvet/tork isteğinde `ActuatorAllocationReport.HadSaturation == true`, `SaturationRatio` artışı, `ForceErrorBody`/`TorqueErrorBody` sıfırdan büyük, `CanReverse == false` kırpması (`ReverseClampCount > 0`) ve arızalı itici çıkarıldığında kalan iticilerle yeniden tahsisi doğrula.
3. **Test 7 — Runtime Kapanış ve Kurtarma:** Aktif itki ve açık TCP/CommandServer bağlantıları varken `RuntimeLifetime` ile düzgün kapanış yap (`ActuatorManager` nötrlenir, soketler kapanır, sensörler `IsOpen == false` olur), ardından aynı portlarda yeni `RuntimeAutonomyHost` başlatılıp göreve sıfırdan devam edebildiğini doğrula.
4. **Test 8 — Deterministik Simülasyon Replay:** `DeterministicSimulationClock` + sabit `RandomSeed` ile aynı başlangıç durumu ve görevi iki kez koş, adım bazında pozisyon/hız/yönelim, füzyon kestirimi ve itici komutlarının bit/tolerans (`< 1e-12`) düzeyinde özdeş olduğunu doğrula.

**Kabul deneyi** — 8/8 kabul senaryosu yeşil, henüz desteklenmeyen (ör. fiziksel I/O) alanlar açıkça ayrılmış. Bu kartın geçmesi kestirimli veya HydRust Host kabulü vermez.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release`.

**Kapanış kanıtı** — Tüm 8 uçtan uca kabul kapısı yeşil.

#### HYD-L07 · Güvenilen eş ve oturum

**041 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydroLink**

- **Öncüller** — `HYD-L06`, `HYD-F07-02`
- **Doğrudan açar** — `HYD-L08`
- **Alan** — Hydronom.Contracts, HydRust wire, host adaptörü

**Uygulama**

Mevcut standart güvenli taşıma kütüphanesini hedef uyumuna göre seç. Kimliği kapsamla, anahtar yenileme ve iptali yönet. CRC'yi taşıma hata kontrolü olarak tut.

**Kabul deneyi** — Süresi dolan veya iptal edilen oturum, eski sıra, yanlış eş ve düz metne geri düşme reddedilir. Kayıtlarda gizli veri bulunmaz.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Oturum testleri ve yapılandırma kılavuzu

#### HYD-H05 · Yerel hedef izleme

**042 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydRust taşınabilir yürütme**

- **Öncüller** — `HYD-H03`, `HYD-H04`, `HYD-L04`
- **Doğrudan açar** — `HYD-H06`
- **Alan** — hydrust/crates/hydrust-core, host ve test adaptörleri

**Uygulama**

İlk olarak desteklenen yüzey profili için hız ve dönüş hızı hedefi izle. Ölçüm kaybı, doyum, kip geçişi ve integral birikimini test et.

**Kabul deneyi** — Basamak, tersleme ve doyum sonrası toparlanmada önceden kayıtlı aşım, kalıcı hata ve yerleşme sınırları sağlanır. Eksik geri besleme veto üretir.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kapalı çevrim eğrileri

#### HYD-F04-05 · Gerçek `Hydronom.Runtime` Süreç İçi Canlı Görev Duman Testi (Process-Level E2E)

**043 / 168 · R2 · P1 · R1/R2 CI kabul kaydı · Runtime entegrasyonu**

- **Öncüller** — `HYD-F04-04`
- **Doğrudan açar** — `HYD-S02`, `HYD-P04`
- **Alan** — `tests/Hydronom.Autonomy.AcceptanceTests/ProcessEndToEndTests.cs`.
- **Amaç** — Referans SIL kapsamı. Bellek içi barındırmanın ötesinde, ayrı süreç olarak ayağa kalkan gerçek `Hydronom.Runtime.dll` ve `HydronomOps.Gateway.dll` arasında TCP üzerinden `ARM → GoToPoint → telemetri gözlemi → varış → STOP → temiz kapanış` zincirini doğrulamak.

**Uygulama**

Ephemeral loopback portlarla gerçek Runtime + Gateway süreçlerini başlat, `RuntimeStatusV1` üzerinden araç bağlantısını ve `IsSimulated=true` durumunu doğrula, TCP CommandServer ile görevi tamamlattır ve SIGTERM/Cancel ile temiz kapanışı doğrula.

**Kabul deneyi** — Süreçler sızıntısız kapanır, çıkış kodu 0, Gateway üzerinden pozisyon ilerlemesi ve görev tamamlama kanıtlanır. Bu kartın geçmesi kestirimli veya HydRust Host kabulü vermez.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release`.

**Kapanış kanıtı** — Gerçek süreçler arası E2E testi CI'da kararlı geçer.

#### HYD-F05-01 · Kestirimli kapalı çevrimde durum kaynağı seçimi

**044 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Kestirim ve yönlendirme**

- **Öncüller** — `HYD-F04-04`, `HYD-S01`
- **Doğrudan açar** — `HYD-S02`, `HYD-F05-02`, `HYD-F05-03`, `HYD-F12-01`
- **Alan** — `src/Hydronom.Runtime/Hosting/RuntimeAutonomyHost.cs`, `src/Hydronom.Runtime/StateRuntime/SimulationControlState.cs`, `src/Hydronom.Runtime/ProgramParts/Program.RuntimeTelemetry.cs`, `tests/Hydronom.Autonomy.AcceptanceTests/`.
- **Amaç** — Fizik gerçeği (`SimulationTruth`) ile kestirilen durumu (`EstimatedState`) birbirine karıştırmadan, açıkça yapılandırılan `SimulationClosedLoopEstimated` SIL modunda algı/planlama/karar/kontrolün CDSE/EKF kestiriminden çalışmasını ve gerçek hata (`||x_est - x_truth||`) ölçümünü sağlamak (`M05.04`, `M05.07`).

**Uygulama**

`ControlStateSourcePolicy` (`SimulationTruthControl` | `SimulationClosedLoopEstimated`) ekle, kestirim başarısız/düşük güvenli veya `HorizontalPosition == Unavailable` olduğunda aktüasyon kapısının güvenli tutma/durdurma (`ESTIMATION_DEGRADED_HOLD`) davranışına geçtiğini doğrula. Yatay konum gerekliliği küresel rota örneğine özeldir. Diğer görevlerde B03 geçerlidir.

**Kabul deneyi** — Gürültülü GPS+IMU+Depth altında kapalı döngü görev tamamlanır, GPS kesildiğinde kontrol güvenli gerilemeye geçer ve fiziksel truth gizlice kontrolü devralmaz.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Autonomy.AcceptanceTests`, `Hydronom.Runtime.CdseDegradedSmokeTest`.

**Kapanış kanıtı** — Kapalı döngü SIL modu ve sensör kaybı güvenli gerileme testleri yeşil.

#### HYD-L08 · Dil ve sürüm uyum paketi

**045 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydroLink**

- **Öncüller** — `HYD-L07`
- **Doğrudan açar** — `HYD-H08`, `HYD-X01`
- **Alan** — Hydronom.Contracts, HydRust wire, host adaptörü

**Uygulama**

Rust ve C# kodlayıcılarını sabit ortak ikili vektörler, alan anlamları ve bozuk veri kümesiyle karşılaştır. Bekleneni test edilen kod üretmesin.

**Kabul deneyi** — Her geçerli paket iki yönde aynı alana ve izin verilen bayta döner. Her geçersiz örnek aynı hata sınıfına düşer. Eski istemci matrisi geçer.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — CI vektör raporu

#### HYD-H06 · Kısıtlı tahsis

**046 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydRust taşınabilir yürütme**

- **Öncüller** — `HYD-H05`, `HYD-B04`
- **Doğrudan açar** — `HYD-H07`
- **Alan** — hydrust/crates/hydrust-core, host ve test adaptörleri

**Uygulama**

Kuvvet ve momenti etkin geometriyle dağıt. İleri/geri farklı sınırları, erişilemeyen ekseni ve itici kaybını açık raporla.

**Kabul deneyi** — Tek yönlü, eğik, simetrik ve arızalı dizilerde sınır ihlali sıfır. Elde edilen bileşke bağımsız kuvvet toplamıyla tutarlı. Artık hata saklanmaz.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — C# referans karşılaştırması

#### HYD-S02 · Nedensellik deneyi

**047 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Kapalı çevrim ve kayıt**

- **Öncüller** — `HYD-S01`, `HYD-F04-05`, `HYD-F05-01`
- **Doğrudan açar** — `HYD-S03`
- **Alan** — RuntimeAutonomyHost, Simulation, Gateway, Data

**Uygulama**

Aynı başlangıçtan iki koşu üret. İlk farklı karar anına kadar hareket gerçeğini sabit tutarak tek gözlemi geçerli aralıkta değiştir.

**Kabul deneyi** — Beklenen yönde kestirim ve karar farkı oluşur. Ayrı aykırı ölçümde ret görülür. Hakemden hedefe ulaşıldı sinyali denetleyiciye sızmaz.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — İlk farklı adım karşılaştırması

#### HYD-H07 · Son çıkış koruması

**048 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydRust taşınabilir yürütme**

- **Öncüller** — `HYD-H06`, `HYD-H03`
- **Doğrudan açar** — `HYD-H08`
- **Alan** — hydrust/crates/hydrust-core, host ve test adaptörleri

**Uygulama**

İstek, tahsis, sanal uygulama ve geri okuma aşamalarını ayır. Tek yazıcı, güncellik ve yerel limitleri son aşamada uygula.

**Kabul deneyi** — Eski hedef, kapanış, yeniden başlama ve iptalde önceki çıktı yeniden yayımlanmaz. Sanal uygulama fiziksel geri bildirim diye etiketlenmez.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Çıkış denetim izi

#### HYD-H08 · HydRust Host süreci

**049 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydRust taşınabilir yürütme**

- **Öncüller** — `HYD-H07`, `HYD-L08`, `HYD-F04-02`
- **Doğrudan açar** — `HYD-H09`, `HYD-S03`, `HYD-F05-04`
- **Alan** — hydrust/crates/hydrust-core, host ve test adaptörleri

**Uygulama**

Ayrı Rust sürecini gerçek HydroLink serileştirmesiyle başlat. Durum, yaşam döngüsü, kuyruk ve kapanış kodları görünür olsun.

**Kabul deneyi** — C# yürütücüsü devre dışıyken yalnız Rust sonucu sanal fiziğe girer. Rust kapanınca C# tahsisine gizli geri dönüş olmaz.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Süreçler arası SIL kaydı

#### HYD-H09 · Süre ve kaynak bütçesi

**050 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · HydRust taşınabilir yürütme**

- **Öncüller** — `HYD-H08`
- **Doğrudan açar** — `HYD-S06`, `HYD-X01`
- **Alan** — hydrust/crates/hydrust-core, host ve test adaptörleri

**Uygulama**

Adım başına çalışma süresi, taşma, sıra bekleme ve bellek üst sınırı için profilli stres koşusu ekle.

**Kabul deneyi** — Yavaş tüketici ve zaman bütçesi aşımında sayaç ve yerel tedbir görülür. Host p99 sonucu hedef donanımın en kötü süresi diye sunulmaz.

**Doğrulama** — T0 + T1 + T2. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Ölçüm dağılımları

#### HYD-S03 · Birleşik süreç testi

**051 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Kapalı çevrim ve kayıt**

- **Öncüller** — `HYD-S02`, `HYD-H08`, `HYD-F13-01`, `HYD-F07-03`, `HYD-F06-02`
- **Doğrudan açar** — `HYD-S04`, `HYD-S05`
- **Alan** — RuntimeAutonomyHost, Simulation, Gateway, Data

**Uygulama**

Runtime, Gateway, HydRust Host ve simülatörü izole portlarla çalıştır. Gerçek komut yolundan yüzey görevini başlat. Ham itki enjekte etme.

**Kabul deneyi** — Hedef, ACK, sanal uygulama, fizik, gözlem ve yeni karar aynı izde görülür. Bitişte tüm süreçler temiz kapanır. Görev başarısı bağımsız hakemle uyuşur.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Dört süreç günlüğü ve sonuç

#### HYD-S04 · Sekiz senaryo tekrarı

**052 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Kapalı çevrim ve kayıt**

- **Öncüller** — `HYD-S03`, `HYD-F06-04`, `HYD-F07-04`
- **Doğrudan açar** — `HYD-S06`, `HYD-A14`, `HYD-X03`
- **Alan** — RuntimeAutonomyHost, Simulation, Gateway, Data

**Uygulama**

ACC-E2E-01…08'i kestirim ve Rust yürütmesiyle tekrarla. Eski referans modu raporunu ayrı tut.

**Kabul deneyi** — Her koşunun kendi mod etiketi ve bağımsız beklenen sonucu var. Sekizinin tamamı geçmeden entegrasyon kabulü yok.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Sekiz imzalı kapsam kaydı

#### HYD-S05 · Kayıt ve yeniden hesap

**053 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Kapalı çevrim ve kayıt**

- **Öncüller** — `HYD-S03`, `HYD-F13-02`
- **Doğrudan açar** — `HYD-S06`, `HYD-U04`, `HYD-A01`
- **Alan** — RuntimeAutonomyHost, Simulation, Gateway, Data

**Uygulama**

Kaydedilmiş durumların gösterimi ile girdilerden yeniden hesaplamayı ayrı modlarda çalıştır. Sıralama, tohum ve zaman tabanını dondur.

**Kabul deneyi** — Aynı platformda karar dizisi eşleşir. Kasıtlı farklılıkta ilk sapma adımı ve kaynağı bulunur. Replay hiçbir canlı komut üretmez.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — İz karşılaştırıcı çıktısı

#### HYD-S06 · Bağımsızlık sınavı

**054 / 168 · R2 · P0 · R1/R2 CI kabul kaydı · Kapalı çevrim ve kayıt**

- **Öncüller** — `HYD-S04`, `HYD-S05`, `HYD-H09`
- **Doğrudan açar** — `HYD-P08`, `HYD-ADT-01`, `HYD-Q01`
- **Alan** — RuntimeAutonomyHost, Simulation, Gateway, Data

**Uygulama**

Aynı Runtime ikilisi ve aynı görev sınıfını iki farklı geçerli konfigürasyonla çalıştır. Ortak olmayan hedefi ayrıca dene.

**Kabul deneyi** — Runtime dosya özeti sabit. Desteklenen iki koşu farklı ölçülebilir dinamik üretir. Yetersiz yetenek görevi başlamadan reddeder.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — İkili özetleri ve görev tablosu

### R3 • Fizik ve araç aileleri

#### HYD-F13-03 · Araç Konfigürasyon Geçmişi ve Deney Veri Kümesi Yönetimi

**055 / 168 · R3 · P2 · Planlandı · Kayıt ve replay**

- **Öncüller** — `HYD-F13-01`
- **Doğrudan açar** — `HYD-P07`, `HYD-U01`, `HYD-A01`, `HYD-Q02`
- **Alan** — `src/Hydronom.Data/Datasets/`, `src/Hydronom.Data/Versioning/`, `tests/Hydronom.Data.Tests/`.
- **Amaç** — Birden çok koşuyu (ör. Monte Carlo veya parametre taraması) tek deney veri kümesi olarak gruplamak, profil/parametre geçmişini karşılaştırmak ve `C02` model eğitimi/değerlendirmesi için temiz veri kesitleri (train/val/test) üretmek.

**Uygulama**

Deney grubu manifesti, profil diff izleyici, tekrarlanabilir deterministik veri bölme aracı.

**Kabul deneyi** — Aynı girdi koşularından üretilen veri kümesi özeti (SHA-256) tekrarlanabilir, sızdırmasız (leak-free) koşu bazlı split doğrulanır.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.Data.Tests -c Release`.

**Kapanış kanıtı** — Konfigürasyon sürümleme ve veri kümesi bölme testleri yeşil.

#### HYD-F06-03 · Kara Aracı (UGV — ARAZİ) ve Hava Aracı (UAV) Dinamik Modelleri + Referans Profiller

**056 / 168 · R3 · P1 · Planlandı · Simülasyon**

- **Öncüller** — `HYD-F06-01`, `HYD-F03-04`
- **Doğrudan açar** — `HYD-F05-04`, `HYD-G01`, `HYD-V01`
- **Alan** — `src/Hydronom.Simulation/Dynamics/GroundVehicleDynamicsModel.cs`, `AerialMultirotorDynamicsModel.cs`, `src/Hydronom.Simulation/Environment/TerrainHeightField.cs`, `src/Hydronom.Runtime/Vehicles/Profiles/hydronom_ugv_arazi_ref/` (yeni), `hydronom_uav_quad_ref/` (yeni).
- **Amaç** — Hydronom'un yalnızca deniz araçlarıyla sınırlı olmadığını kod ve testle kanıtlamak: UGV (diferansiyel/Ackermann, zemin sürtünmesi, eğim/temas) ve UAV (multirotor itki/tork, aerodinamik sürüklenme) dinamik modellerini + referans `VehicleProfile` paketlerini oluşturmak.

**Uygulama**

İki dinamik model + zemin yükseklik/eğim teması + iki şema-doğrulanmış profil + analitik hareket/frenleme/hover doğrulama testleri.

**Kabul deneyi** — UGV eğimli zeminde sürtünme ve dönüş yarıçapı kısıtlarına uyar, zemine batmaz, UAV hover itkisinde $T=mg$ ile irtifa korur, her iki profil `VehicleProfileValidator`'dan geçer.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Simulation.Tests -c Release`, `Hydronom.VehicleProfile.SmokeTest`.

**Kapanış kanıtı** — USV + UUV + UGV + UAV 4 alan dinamik testleri yeşil.

#### HYD-F06-05 · Çarpışma Fiziği, Monte Carlo Deney Koşucusu ve Parametre Kalibrasyon Çerçevesi

**057 / 168 · R3 · P1 · Planlandı · Simülasyon**

- **Öncüller** — `HYD-F06-02`, `HYD-F06-04`, `HYD-F04-02`
- **Doğrudan açar** — `HYD-P06`, `HYD-F11-04`, `HYD-F14-02`
- **Alan** — `src/Hydronom.Simulation/Collision/CollisionDetector3D.cs`, `src/Hydronom.Simulation/Experiments/MonteCarloRunner.cs`, `ParameterCalibrationEvaluator.cs`.
- **Amaç** — Görsel hareket yerine fiziksel çarpışma/temas ve istatistiksel başarım (100+ tohumlu rüzgâr/akıntı/sensör gürültüsü taraması) ölçmek.

**Uygulama**

Küre/kapsül/OBB çarpışma tespiti, paralel deterministik Monte Carlo koşucusu (JSON/Markdown özet raporu: başarı oranı, min engel açıklığı, RMS yol hatası, enerji tüketimi).

**Kabul deneyi** — 10 tohumluk örnek Monte Carlo koşusu deterministik özet üretir, kasıtlı çarpışma senaryosu kesin temas olayı kaydeder.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Simulation.Tests -c Release`.

**Kapanış kanıtı** — Çarpışma ve Monte Carlo koşucusu testleri yeşil.

#### HYD-P06 · Sayısal güvenilirlik

**058 / 168 · R3 · P0 · Planlandı · Dünya, görev ve model doğrulama**

- **Öncüller** — `HYD-F06-01`, `HYD-F06-05`
- **Doğrudan açar** — `HYD-P07`, `HYD-ADT-03`
- **Alan** — Core, Simulation, Runtime, senaryo hakemi

**Uygulama**

Sabit adımı yarıya ve dörtte bire indir. Referans çözümler, enerji dengesi, temas ve çerçeve işaretlerini sınayarak geçerlilik aralığını yaz.

**Kabul deneyi** — Adım küçülünce hata beklenen mertebede azalır. Sıfıra yakın referansta mutlak hata kullanılır. Kararsız koşu açıkça durur.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Yakınsama tablosu

#### HYD-P07 · Parametre kimliği

**059 / 168 · R3 · P0 · Planlandı · Dünya, görev ve model doğrulama**

- **Öncüller** — `HYD-P06`, `HYD-F13-03`
- **Doğrudan açar** — `HYD-P08`, `HYD-ADT-01`, `HYD-A06`
- **Alan** — Core, Simulation, Runtime, senaryo hakemi

**Uygulama**

CAD, deney, üretici, varsayım ve kestirim kaynaklarını alan düzeyinde ayır. Aralık, ölçüm koşulu, revizyon ve sahip ekle.

**Kabul deneyi** — Sonuçtan kullanılan parametre kaynağına gidilir. Kalibrasyon verisi kabul kümesine karışmaz. Varsayımsal katsayı saha doğrulaması sayılmaz.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Parametre defteri

#### HYD-P04 · Görev grafiği

**060 / 168 · R3 · P0 · Planlandı · Dünya, görev ve model doğrulama**

- **Öncüller** — `HYD-F04-05`, `HYD-B03`
- **Doğrudan açar** — `HYD-P05`, `HYD-U03`, `HYD-A10`
- **Alan** — Core, Simulation, Runtime, senaryo hakemi

**Uygulama**

Koşullu adım, öncelik, zaman bütçesi, iptal, yeniden planlama, operatör devri ve terminal sonucu tek revizyonla işle.

**Kabul deneyi** — Çevrimli bağımlılık reddedilir. Aynı iptal iki kez etki etmez. Başarısız alt adım üst görevi başarılı yapamaz.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Görev olay geçmişi

#### HYD-F05-02 · Klasik EKF Durum Kestiricisi ve Kovaryans Belirsizlik Çıktısı

**061 / 168 · R3 · P1 · Planlandı · Kestirim ve yönlendirme**

- **Öncüller** — `HYD-F03-01`, `HYD-F05-01`
- **Doğrudan açar** — `HYD-P01`, `HYD-ADT-02`, `HYD-F11-02`
- **Alan** — `src/Hydronom.Core/Fusion/Estimation/EkfStateEstimator.cs` (yeni), `src/Hydronom.Core/Fusion/Models/StateCovariance.cs` (yeni), `tests/Hydronom.Core.Tests/`.
- **Amaç** — Sabit gürültülü sensörler altında konum/hız/yönelim belirsizliğini (kovaryans matrisi) hesaplayan, CDSE ile aynı `IStateEstimator` sözleşmesine uyan klasik bir EKF kestiricisi eklemek.

**Uygulama**

6-DoF durum tahmini + GPS/IMU/Depth ölçüm güncellemesi + Mahalanobis aykırı değer reddi + NEES/RMSE doğrulama testi.

**Kabul deneyi** — Bilinen doğrusal/dönüşlü yörüngede EKF RMSE'si ham GPS gürültüsünden düşük, aykırı GPS sıçraması Mahalanobis kapısı tarafından reddedilir, kovaryans pozitif yarı-belirli kalır.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Core.Tests`, `Hydronom.Core.FusionSmokeTest`.

**Kapanış kanıtı** — EKF + kovaryans + aykırı değer testleri yeşil.

#### HYD-F05-03 · Algı-Beslemeli Engel Haritası ve 3D/Dinamik Planlama Entegrasyonu

**062 / 168 · R3 · P1 · Planlandı · Kestirim ve yönlendirme**

- **Öncüller** — `HYD-F04-04`, `HYD-F05-01`
- **Doğrudan açar** — `HYD-P03`, `HYD-F11-04`, `HYD-F12-02`
- **Alan** — `src/Hydronom.Core/Planning/`, `src/Hydronom.Runtime/Planning/RuntimePlanningHost.cs`, `src/Hydronom.Runtime/World/Runtime/RuntimeWorldModel.cs`.
- **Amaç** — Şu an yalnızca `RuntimeWorldModel` statik engellerini kullanan planlayıcıya, taze sensör (LiDAR `ObstacleHints` / harici engel akışı) gözlemlerini zaman damgası ve belirsizlikle beslemek, UUV için derinlik (`Z`) profilini planlamaya katmak (`M05.06`, `M06.04`).

**Uygulama**

Statik dünya nesneleriyle dinamik sensör engel katmanını (`ObservationSource` + `ExpiresUtc`) ayır, planlayıcının dinamik engelde güvenli sapma ürettiğini, bayat engel kaybolduğunda güvenli yeniden planladığını test et. Süresi dolan engel bilinmeyen olarak ele alınır. Yeni gözlem olmadan boş alan varsayılmaz.

**Kabul deneyi** — Önüne bilinmeyen engel konulan araç çarpışma yaşamadan (`clearance > safetyMargin`) hedefe ulaşır, karar kayıtları neden kodlarını taşır.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Autonomy.AcceptanceTests`.

**Kapanış kanıtı** — Dinamik engel kaçınma ve 3D derinlik takip kabul testleri yeşil.

#### HYD-P01 · Çok hızlı ölçüm birleştirme

**063 / 168 · R3 · P0 · Planlandı · Dünya, görev ve model doğrulama**

- **Öncüller** — `HYD-F05-02`, `HYD-S01`
- **Doğrudan açar** — `HYD-P02`, `HYD-ADT-01`, `HYD-A02`
- **Alan** — Core, Simulation, Runtime, senaryo hakemi

**Uygulama**

Ölçüm zamanı, geliş zamanı ve geç kabul penceresini ayrı tut. Kalibrasyon değişince geçmişi geçersizleştir.

**Kabul deneyi** — Yinelenen ve sırasız IMU, GNSS ve derinlik kayıtlarında bir örnek bir kez tüketilir. Tutulan değer süresi dolunca eksik görünür.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kohort ve hata dağılımları

#### HYD-P02 · Dinamik dönüşüm geçmişi

**064 / 168 · R3 · P0 · Planlandı · Dünya, görev ve model doğrulama**

- **Öncüller** — `HYD-P01`, `HYD-F03-02`
- **Doğrudan açar** — `HYD-P03`, `HYD-ADT-01`, `HYD-Z01`
- **Alan** — Core, Simulation, Runtime, senaryo hakemi

**Uygulama**

Montaj, odometri ve harita dönüşümünü yakalama anında çöz. Zaman dışı örneğe keyfî en yakın dönüşüm verme.

**Kabul deneyi** — Dönen araçta kayık montajlı bir sensörün sabit hedefi haritada tolerans içinde kalır. Yanlış araç çerçevesi reddedilir.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Analitik montaj örnekleri

#### HYD-F05-04 · Yeteneklerden hareket hedefi seçimi ve yerel izleme

**065 / 168 · R3 · P1 · Planlandı · Kestirim ve yönlendirme**

- **Öncüller** — `HYD-F04-01`, `HYD-F06-03`, `HYD-H08`
- **Doğrudan açar** — `HYD-P08`
- **Alan** — Core yönlendirme, HydroLink hedef sözleşmesi, HydRust Host ve Simulation
- **Amaç** — USV, UUV ve UGV için çözülebilir hedef üret. Yetenek dışı ekseni reddet.

**Uygulama**

Hydronom rota, hız ve geçerli eksen sınırlarını seçer. HydRust Host geri besleme ile takip ve doygunluk yönetir. C# tahsisi sadece karşılaştırma koşusunda açılır.

**Kabul deneyi** — Her ailede basamak ve dönüş deneyinde aşım, yerleşme, hata ve doygunluk süresi profil bütçesine uyar. Eksik kabiliyet hedefi reddeder. Tek çıkış yazarı kanıtlanır.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Core.Tests`, `dotnet test tests/Hydronom.Autonomy.AcceptanceTests`.

**Kapanış kanıtı** — Üç sınıfta hedef, yerel izleme, gerçekleşen hareket ve karşı örnek kayıtları.

#### HYD-P03 · Algı ve iz sürekliliği

**066 / 168 · R3 · P0 · Planlandı · Dünya, görev ve model doğrulama**

- **Öncüller** — `HYD-P02`, `HYD-F05-03`
- **Doğrudan açar** — `HYD-P05`, `HYD-ADT-02`, `HYD-A03`, `HYD-A05`
- **Alan** — Core, Simulation, Runtime, senaryo hakemi

**Uygulama**

Tarama, görüş alanı, örtülme ve bilinmeyen alanı ayır. İz kimliğini ve son güvenilir gözlemi yaşlandır.

**Kabul deneyi** — Kesişen iki iz, geçici örtülme ve hayalet hedefte kimlik değişimi, kayıp ve yanlış alarm sayılır. Bilinmeyen alan serbest sayılmaz.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Etiketli dünya karşılaştırması

#### HYD-P05 · Kısıtlı rota ve enerji

**067 / 168 · R3 · P0 · Planlandı · Dünya, görev ve model doğrulama**

- **Öncüller** — `HYD-P04`, `HYD-P03`, `HYD-F06-04`
- **Doğrudan açar** — `HYD-P08`, `HYD-ADT-03`, `HYD-A09`, `HYD-ADT-06`
- **Alan** — Core, Simulation, Runtime, senaryo hakemi

**Uygulama**

Geçiş maliyeti, enerji rezervi, yasak alan, gözlem yaşı ve platform hareket sınırlarını tek aday değerlendirmesinde birleştir.

**Kabul deneyi** — En kısa yol yasakken uygulanabilir alternatif seçilir. Tüm yollar geçersizse gerekçeli iptal oluşur. Bilinmeyen enerji sınırsız varsayılmaz.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Aday maliyet dökümü

#### HYD-P08 · Profil aileleri

**068 / 168 · R3 · P0 · Planlandı · Dünya, görev ve model doğrulama**

- **Öncüller** — `HYD-P05`, `HYD-P07`, `HYD-S06`, `HYD-F05-04`
- **Doğrudan açar** — `HYD-M01`, `HYD-D01`, `HYD-G01`, `HYD-V01`, `HYD-Y01`, `HYD-ADT-01`, `HYD-T01`
- **Alan** — Core, Simulation, Runtime, senaryo hakemi

**Uygulama**

Rehberliği yeteneklere göre bağla. Üst seviye rota ve yerel hedef izleme sahiplerini ayır. Aileye özel fizik eklentisini kaydet.

**Kabul deneyi** — Aynı hedef iki farklı platformda ayrı yürütülür. Çekirdekte araç adına göre dallanma testi başarısız olmalıdır. Desteksiz eksen açıktır.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Yetenek ve denetleyici matrisi

#### HYD-M01 · Gövde ve itki profili

**069 / 168 · R3 · P0 · Planlandı · Mavera · USV**

- **Öncüller** — `HYD-P08`, `HYD-F06-02`
- **Doğrudan açar** — `HYD-M02`
- **Alan** — Deniz modeli, yüzey profili, HydRust Host

**Uygulama**

Ölçülmüş veya varsayımsal kütle, atalet, itici konumu, su hattı ve sürüklenme eğrisini kaynaklarıyla gir. surface_mk1 ayrı referans kalsın.

**Kabul deneyi** — Ayna simetrisinde dönüş işareti terslenir. Düz itişte sapma toleransı korunur. Akıntı hızı suya göre hesaplanır.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Profil farkı ve çekme eğrisi

#### HYD-D01 · Denge ve yükleme

**070 / 168 · R3 · P0 · Planlandı · Derun · UUV**

- **Öncüller** — `HYD-P08`, `HYD-F06-02`
- **Doğrudan açar** — `HYD-D02`
- **Alan** — Sualtı profili, sualtı modeli, HydRust Host

**Uygulama**

Kütle, hacim, yoğunluk, ağırlık ve kaldırma merkezlerini bağla. Gerçek itici geometrisini belgeyle eşle.

**Kabul deneyi** — Nötr, pozitif ve negatif kaldırmada ivmenin işareti doğru. Dengesiz yükte doğrultucu moment bağımsız hesapla karşılaştırılır.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Denge ve moment raporu

#### HYD-G01 · Tekerlek ve arazi

**071 / 168 · R3 · P0 · Planlandı · ARAZİ · UGV**

- **Öncüller** — `HYD-P08`, `HYD-F06-03`
- **Doğrudan açar** — `HYD-G02`
- **Alan** — Arazi profili, temas modeli, yerel kontrol

**Uygulama**

Diferansiyel veya Ackermann seçimini gerçek profile bağla. Teker yarıçapı, iz genişliği, dingil, eğim ve yüzey sınıfı taşı.

**Kabul deneyi** — Düz zemin, eğim ve düşük tutunmada hız ve dönüş yarıçapı analitik sınırları sağlar. Seçilmeyen direksiyon kipi reddedilir.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kinematik referans

#### HYD-V01 · VTOL model kapsamı

**072 / 168 · R3 · P0 · Planlandı · Demirağ · VTOL UAV**

- **Öncüller** — `HYD-P08`, `HYD-F06-03`
- **Doğrudan açar** — `HYD-V02`
- **Alan** — Uçuş simülatörü ve sanal uçuş yürütücüsü

**Uygulama**

Aracın gerçek konfigürasyonu için geometrik ve aerodinamik verilerin kaynağını belirle. Rotor askısı, kanatlı seyir ve geçiş bölgelerini ayır.

**Kabul deneyi** — Basit quadrotor örneği tam VTOL kabulüne sayılmaz. Eksik geçiş verisi yalnız araştırma etiketiyle çalışır.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Geçerlilik zarfı

#### HYD-Y01 · Yelken ve dümen modeli

**073 / 168 · R3 · P1 · Planlandı · Yelkin · otonom yelkenli**

- **Öncüller** — `HYD-P08`, `HYD-F06-02`
- **Doğrudan açar** — `HYD-Y02`
- **Alan** — Yelken modeli, rota planlayıcı, enerji izleme

**Uygulama**

Görünen rüzgâr, polar tablo, omurga direnci, yatma ve dümen etkisini bağla. Yardımcı motor yokken itici zorunluluğunu kaldır.

**Kabul deneyi** — İticisiz ama dümen ve yelken yetenekli profil yüklenir. Rüzgârsız durumda sahte motor kuvveti oluşmaz.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Polar uyum ve sürüklenme grafiği

#### HYD-M02 · Yüzey seyri

**074 / 168 · R3 · P0 · Planlandı · Mavera · USV**

- **Öncüller** — `HYD-M01`
- **Doğrudan açar** — `HYD-M03`
- **Alan** — Deniz modeli, yüzey profili, HydRust Host

**Uygulama**

GNSS, IMU ve uygun tarama akışını bağla. Kapı geçişlerini sıralı, yönlü ve geometrik kaydet.

**Kabul deneyi** — Ters yönde veya kapı dışında geçiş puan getirmez. İki ardışık adım arasında kesişim kaçırılmaz.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kapı hakemi testi

#### HYD-D02 · Su altında gözlenebilirlik

**075 / 168 · R3 · P0 · Planlandı · Derun · UUV**

- **Öncüller** — `HYD-D01`
- **Doğrudan açar** — `HYD-D03`
- **Alan** — Sualtı profili, sualtı modeli, HydRust Host

**Uygulama**

Basınç, IMU ve varsa DVL veya akustik kaynağı ayrı bağla. Yatay konum eksikliğini belirt.

**Kabul deneyi** — Yalnız basınç ve IMU ile küresel konum kesinleşmez. DVL kaybıyla belirsizlik büyür. Derinlik ve ENU z işareti tutarlıdır.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Bileşen kalite grafiği

#### HYD-G02 · Kayma ve odometri

**076 / 168 · R3 · P0 · Planlandı · ARAZİ · UGV**

- **Öncüller** — `HYD-G01`
- **Doğrudan açar** — `HYD-G03`
- **Alan** — Arazi profili, temas modeli, yerel kontrol

**Uygulama**

Enkoder, IMU ve dış konum tutarlılığını karşılaştır. Kaymada odometri güvenini güncelle.

**Kabul deneyi** — Yerinde dönen tekerlek kesin yol katetmiş sayılmaz. Eğim işareti ve geçersiz temas gözlemlenir.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kayma deneyi

#### HYD-V02 · Sanal uçuş kipleri

**077 / 168 · R3 · P0 · Planlandı · Demirağ · VTOL UAV**

- **Öncüller** — `HYD-V01`
- **Doğrudan açar** — `HYD-V03`
- **Alan** — Uçuş simülatörü ve sanal uçuş yürütücüsü

**Uygulama**

Askı, hızlanma, geçiş, seyir, dönüş ve iniş evrelerinin giriş ve iptal koşullarını tanımla.

**Kabul deneyi** — Sınır dışında geçiş isteği reddedilir. Kip değişiminde konum ve momentum sıçramaz. Rüzgârla hava hızı yer hızından ayrılır.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kip geçiş matrisi

#### HYD-Y02 · Tramola kararı

**078 / 168 · R3 · P1 · Planlandı · Yelkin · otonom yelkenli**

- **Öncüller** — `HYD-Y01`
- **Doğrudan açar** — `HYD-Y03`
- **Alan** — Yelken modeli, rota planlayıcı, enerji izleme

**Uygulama**

Seyredilemeyen açılar ve manevra maliyetleriyle uygun bacakları seç. Yön geçişinde histerezis uygula.

**Kabul deneyi** — Doğrudan rüzgâra karşı imkânsız komut çıkmaz. Küçük yön gürültüsü sürekli tramola yaratmaz.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Rota ve manevra tarihçesi

#### HYD-M03 · Slalom ve dönüş

**079 / 168 · R3 · P0 · Planlandı · Mavera · USV**

- **Öncüller** — `HYD-M02`
- **Doğrudan açar** — `HYD-M04`
- **Alan** — Deniz modeli, yüzey profili, HydRust Host

**Uygulama**

Yanal akıntı, değişken görüş ve dönüş yarıçapıyla gidiş, U dönüşü ve dönüş rotası çalıştır.

**Kabul deneyi** — Kapı sırası, en küçük açıklık, çapraz iz hatası, bitiş süresi ve enerji raporlanır. Temaslı koşu başarısızdır.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Üç çevre koşulunda görev kaydı

#### HYD-D03 · Dalış ve tarama

**080 / 168 · R3 · P0 · Planlandı · Derun · UUV**

- **Öncüller** — `HYD-D02`
- **Doğrudan açar** — `HYD-D04`
- **Alan** — Sualtı profili, sualtı modeli, HydRust Host

**Uygulama**

Derinlik tutma, yön koruma ve izinli yerel referansta gözlem hattı oluştur. Yatay destek yoksa yalnız derinlik görevi seç.

**Kabul deneyi** — Derinlik aşımı, yerleşme, yön hatası ve ölçüm kapsamı sınır içinde. Desteksiz güzergâh reddedilir.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Sualtı SIL görev raporu

#### HYD-G03 · Koridor görevi

**081 / 168 · R3 · P0 · Planlandı · ARAZİ · UGV**

- **Öncüller** — `HYD-G02`
- **Doğrudan açar** — `HYD-G04`
- **Alan** — Arazi profili, temas modeli, yerel kontrol

**Uygulama**

Engelli tarla veya inceleme koridorunda sınır, dönüş alanı ve durma mesafesini değerlendir.

**Kabul deneyi** — Gövde süpürme hacmi sınır dışına çıkmaz. Çıkmazda çarpışmadan gerekçeli bekleme ya da yeniden plan oluşur.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Koridor haritası ve iz

#### HYD-V03 · Sivil gözlem uçuşu

**082 / 168 · R3 · P0 · Planlandı · Demirağ · VTOL UAV**

- **Öncüller** — `HYD-V02`
- **Doğrudan açar** — `HYD-V04`
- **Alan** — Uçuş simülatörü ve sanal uçuş yürütücüsü

**Uygulama**

Önceden tanımlı sanal alanda kalkış, gözlem hattı, dönüş ve inişi kesintisiz kaydet.

**Kabul deneyi** — Tam evre sırası, yükseklik ve iz hatası, rezerv, iniş alanı ve olaylar bağımsız hakemle doğrulanır. Zaman aşımı başarı vermez.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Uçuş günlüğü ve replay

#### HYD-Y03 · Uzun süreli enerji

**083 / 168 · R3 · P1 · Planlandı · Yelkin · otonom yelkenli**

- **Öncüller** — `HYD-Y02`
- **Doğrudan açar** — `HYD-Y04`
- **Alan** — Yelken modeli, rota planlayıcı, enerji izleme

**Uygulama**

Tüketim, varsa üretim, uyku, yeniden başlatma ve kısıtlı telemetriyi hızlandırılmış birden çok gün boyunca işlet.

**Kabul deneyi** — Enerji muhasebesi dengelenir. Yeniden başlatma çift görev ilerlemesi yaratmaz. Hızlandırma ile günlük olay sırası değişmez.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Günlük enerji defteri

#### HYD-M04 · Bozulmuş yüzey görevi

**084 / 168 · R3 · P0 · Planlandı · Mavera · USV**

- **Öncüller** — `HYD-M03`
- **Doğrudan açar** — `HYD-ADT-04`, `HYD-T04`
- **Alan** — Deniz modeli, yüzey profili, HydRust Host

**Uygulama**

GNSS kesintisi ve tek itici kaybını ayrı ve birleşik senaryolarda enjekte et.

**Kabul deneyi** — Yetenek kaybıyla uygun davranışa geçilir. İmkânsız dönüşte görev tamamlandı sonucu çıkmaz.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kayıp ve toparlanma izi

#### HYD-D04 · Kısıtlı iletişim

**085 / 168 · R3 · P0 · Planlandı · Derun · UUV**

- **Öncüller** — `HYD-D03`
- **Doğrudan açar** — `HYD-ADT-04`, `HYD-T04`
- **Alan** — Sualtı profili, sualtı modeli, HydRust Host

**Uygulama**

Aralıklı bağlantı, derinlik hatası, sanal kaçak ve itici kaybını senaryolaştır. Her biri için izinli gerileme belirle.

**Kabul deneyi** — Yüzeye çıkışın engelli olduğu durumda evrensel yükselme kuralı uygulanmaz. Eski uzaktan hedef canlanmaz.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Yerel veto gerekçeleri

#### HYD-G04 · Hareket kaybı

**086 / 168 · R3 · P0 · Planlandı · ARAZİ · UGV**

- **Öncüller** — `HYD-G03`
- **Doğrudan açar** — `HYD-ADT-04`, `HYD-T04`
- **Alan** — Arazi profili, temas modeli, yerel kontrol

**Uygulama**

Sanal enkoder donması, tek teker arızası ve bloke geçit ekle.

**Kabul deneyi** — Talep edilen hızdan ilerleme uydurulmaz. Sıkışma algılanır. Güvenli duruş ve yeniden başlatma koşulları izlenir.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Arıza kabul tablosu

#### HYD-V04 · Bozuk uçuş verisi

**087 / 168 · R3 · P0 · Planlandı · Demirağ · VTOL UAV**

- **Öncüller** — `HYD-V03`
- **Doğrudan açar** — `HYD-ADT-04`, `HYD-T04`
- **Alan** — Uçuş simülatörü ve sanal uçuş yürütücüsü

**Uygulama**

Sanal rüzgâr bozucusu, hava hızı ve konum kaybında profile özgü yerel davranışı doğrula.

**Kabul deneyi** — Kontrol kaybında genel motor sıfırlama varsayımı yapılmaz. Desteklenmeyen koşul başarısız veya kapsam dışı raporlanır.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — SIL hata matrisi

#### HYD-Y04 · Değişken hava ve kopma

**088 / 168 · R3 · P1 · Planlandı · Yelkin · otonom yelkenli**

- **Öncüller** — `HYD-Y03`
- **Doğrudan açar** — `HYD-ADT-04`, `HYD-T04`
- **Alan** — Yelken modeli, rota planlayıcı, enerji izleme

**Uygulama**

Uzun iletişim kesintisi, rüzgâr yönü değişimi ve düşük rezervi birleştir.

**Kabul deneyi** — Yerel sınırlar korunur. Eski rota geri yüklenmez. Tamamlanma, kontrollü erteleme ve başarısızlık ayrı sonuçlardır.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Dayanıklılık raporu

#### HYD-ADT-01 · Live Digital Twin Runtime

**089 / 168 · R3 · P0 · Planlandı · Active Digital Twin**

- **Öncüller** — `HYD-S06`, `HYD-F13-02`, `HYD-P01`, `HYD-P02`, `HYD-P07`, `HYD-P08`
- **Doğrudan açar** — `HYD-ADT-02`
- **Alan** — Runtime, Simulation, Contracts, Data
- **Amaç** — Live Digital Twin Runtime — mevcut bileşenleri Active Digital Twin ürün kabulüne bağla.

**Uygulama**

Gerçek araç ve Integrated SIL için üretim RuntimeAutonomyHost'a sürümlü TwinSession/TwinSnapshot bağla; mevcut fizik ve kestirimi yeniden kullan. Araç başına izole bounded işçi, iptal ve kaynak bütçesi; UI/GPU bağımsız. Kabul edilmiş Estimate, çevre gözlemi ve HydRust onaylı/ölçülen geri bildirim; epoch, sıra, frame, birim, model/profil hash, tazelik, belirsizlik ve kaynak alanı. Tahmin ölçüm veya truth değildir. Varsayılan Shadow, Replay çıkışı kapalı, ikiz kaybında klasik çevrim.

**Kabul deneyi** — Eş girdiler eş iz; eski epoch/yanlış profil/bayatlık açık ret; iki araç izole; kuyruk aşımı/işçi kaybında kritik döngü korunur. Shadow sıfır etki ve no-truth.

**Doğrulama** — T0 + T1 + T2 + T3. Runtime+HydRust Host, fake clock, iki araç, kuyruk ve işçi kaybı; kaynak bütçesi ve audit izi.

**Kapanış kanıtı** — Görev kimliği, sabit sürümler, yürütülen test çıkışları, bağımsız hakem/negatif örnek ve ölçüm raporu; ilgili üretim yolu ve commit/CI.

#### HYD-ADT-02 · Online State & Parameter Synchronization

**090 / 168 · R3 · P0 · Planlandı · Active Digital Twin**

- **Öncüller** — `HYD-ADT-01`, `HYD-P03`, `HYD-F05-02`
- **Doğrudan açar** — `HYD-ADT-03`
- **Alan** — Core, Runtime/StateRuntime, Simulation, Data
- **Amaç** — Online State & Parameter Synchronization — mevcut bileşenleri Active Digital Twin ürün kabulüne bağla.

**Uygulama**

Kestirim/kovaryans, HydroLink saat eşlemesi, dönüşüm geçmişi ve ölçülen uygulama geri bildirimini hizala. Komut edilen, ölçülen, tahmin edilen ayrı. Gözlenemeyen ekseni doldurma. Reset/degrade/çekimserlik kayıtlı. Anlık durum ve çevre kestirimi ayrı, kalıcı kütle/itki/sürüklenme adayları sürümlü. Tanımlanabilirlik, fizik sınırı, held-out deney, yetkili terfi ve geri alma olmadan etkin profili değiştirme.

**Kabul deneyi** — Gecikme, jitter, tekrar paket, saat sıçraması, yanlış frame ve model değişiminde doğru geçerlilik. Tahmin kendi ölçümü olmaz; sınır dışı aday profili değiştirmez.

**Doğrulama** — T0 + T1 + T2 + T3. Zaman serisi, kopma, eksik eksen, yanlış profil ve aday reddi; S05 replay, hizalama ve kalıntı raporu.

**Kapanış kanıtı** — Görev kimliği, sabit sürümler, yürütülen test çıkışları, bağımsız hakem/negatif örnek ve ölçüm raporu; ilgili üretim yolu ve commit/CI.

#### HYD-ADT-03 · Predictive Rollout Engine

**091 / 168 · R3 · P0 · Planlandı · Active Digital Twin**

- **Öncüller** — `HYD-ADT-02`, `HYD-P05`, `HYD-P06`, `HYD-F06-04`
- **Doğrudan açar** — `HYD-ADT-04`
- **Alan** — Simulation, Runtime, Contracts, Data
- **Amaç** — Predictive Rollout Engine — mevcut bileşenleri Active Digital Twin ürün kabulüne bağla.

**Uygulama**

Geçerli snapshot'tan referans ve kabiliyetçe mümkün alternatiflerin izole sanal state fork'larını aynı başlangıç/çevrede hesapla. Mevcut nominal fizik, deterministik tohum/sıra. Profil bazında ölçülmüş ufuk, adım, aday sayısı, deadline ve bellek limiti; tahmin zarfı, enerji, açıklık, uygulanabilirlik, belirsizlik ve köken. Fork cihaz/HydroLink komut yetkisi almaz.

**Kabul deneyi** — Analitik yakınsama, eş girdi eş sonuç, farklı profil farklı dinamik; fork ana state veya yetkiyi değiştirmez, deadline aşımı iptal/çekimserlik; geçersiz kip/eksen ret.

**Doğrulama** — T0 + T1 + T2 + T3. Analitik kıyas, alternatif sanal hipotezler, kısıt/limit, kaynak aşımı, izolasyon; rollout manifesti ve gecikme.

**Kapanış kanıtı** — Görev kimliği, sabit sürümler, yürütülen test çıkışları, bağımsız hakem/negatif örnek ve ölçüm raporu; ilgili üretim yolu ve commit/CI.

#### HYD-ADT-04 · Residual & Fault Diagnostics

**092 / 168 · R3 · P0 · Planlandı · Active Digital Twin**

- **Öncüller** — `HYD-ADT-03`, `HYD-M04`, `HYD-D04`, `HYD-G04`, `HYD-V04`, `HYD-Y04`
- **Doğrudan açar** — `HYD-ADT-07`, `HYD-ADT-05`
- **Alan** — Core, Runtime, Simulation, Data
- **Amaç** — Residual & Fault Diagnostics — mevcut bileşenleri Active Digital Twin ürün kabulüne bağla.

**Uygulama**

Zaman/frame hizalı durum, enerji ve uygulama kalıntılarını belirsizlik ve gözlem kalitesiyle değerlendir. Nominal model, çevre, sensör arızası, aktüatör bozulması ve model kapsam dışı hipotezlerini mevcut hata enjeksiyonu ile sınamaya bağla. Ayrıştırılamayan nedenlerde kesin teşhis verme. Beş aile temiz, bozucu ve belirsiz senaryo; bağımsız hakem. R5 AI anomali aynı sözleşmede.

**Kabul deneyi** — Önceden kayıtlı yanlış alarm/kaçırma, tespit gecikmesi ve belirsizlik bütçesi; veri yokken kesin teşhis/sıfır hata uydurulmaz; teşhis tek başına yürütme yetkisi vermez.

**Doğrulama** — T0 + T1 + T2 + T3. Dropout/donma, itki kaybı, çevre değişimi, ayrıştırılamayan neden ve temiz karşı örnek; eski SIL regresyonu; kalıntı ve confusion matrix.

**Kapanış kanıtı** — Görev kimliği, sabit sürümler, yürütülen test çıkışları, bağımsız hakem/negatif örnek ve ölçüm raporu; ilgili üretim yolu ve commit/CI.

### R4 • Studio, görselleştirme ve Ops

#### HYD-F08-01 · Studio MVVM Mimarisi, Çalışma Alanı (Workspace) ve Proje Yönetimi

**093 / 168 · R4 · P1 · Planlandı · Studio**

- **Öncüller** — `HYD-F07-02`, `HYD-F03-03`
- **Doğrudan açar** — `HYD-F08-02`, `HYD-F08-04`, `HYD-F08-05`, `HYD-F09-01`, `HYD-U01`, `HYD-F09-02`, `HYD-F10-02`, `HYD-F14-03`
- **Alan** — `src/Hydronom.Studio/` (`ViewModels/`, `Views/`, `Services/WorkspaceService.cs`), `tests/Hydronom.Studio.Tests/` (yeni xUnit + `Avalonia.Headless`).
- **Amaç** — Tek ekranlı `MainWindow` prototipini, çalışma alanı yönetimi, çoklu sekme/panel düzeni, klavye kısayolları, tema, hata/bağlantı durum çubuğu ve başsız Avalonia UI test altyapısına sahip ölçeklenebilir bir mühendislik uygulamasına dönüştürmek.

**Uygulama**

1. MVVM altyapısı, çalışma alanı yükleme/kaydetme (`hydronom.workspace.json`), modül sekme kabuğu (`Overview/Ops`, `Vehicle Studio`, `Scenario & Mission`, `Simulation & Replay`, `Telemetry & Debug`, `3D Viewport`, `Settings`).
2. `Avalonia.Headless` ile pencere yükleme, boyutlandırma, bağlantı kopması/hata gösterimi ve veri yokluğu UI testlerini ekle.

**Kabul deneyi** — Windows ve Linux'ta 0 uyarı ile derlenir, başsız UI testleri gerçek ViewModel ve sözleşmelerle geçer, Gateway verisi olmadan hiçbir değer uydurulmaz.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.Studio.Tests -c Release`, `Hydronom.Studio.ContractSmokeTest`.

**Kapanış kanıtı** — Studio modüler kabuk ve headless UI testleri yeşil.

#### HYD-F08-02 · Araç Profili, Fizik, Sensör ve Aktüatör Görsel Editörü + Fark Görünümü

**094 / 168 · R4 · P1 · Planlandı · Studio**

- **Öncüller** — `HYD-F08-01`, `HYD-F03-04`
- **Doğrudan açar** — `HYD-F08-03`
- **Alan** — `src/Hydronom.Studio/Views/VehicleEditor/`, `ViewModels/VehicleEditorViewModel.cs`, `src/Hydronom.Core/Vehicles/Validation/`.
- **Amaç** — USV, UUV, UGV, UAV profillerinin fiziksel parametrelerini (kütle, CoM, CoB, atalet, sürüklenme), sensör montajlarını, itici konum/yön/limitlerini ve emniyet zarflarını Studio içinde canlı şema doğrulaması ve diff önizlemesiyle düzenlemek.

**Uygulama**

Profil yükleme, şema hatası vurgulama, itici/sensör ekleme-düzenleme, değişiklik farkı (diff) önizleme ve atomik kaydetme.

**Kabul deneyi** — Geçersiz parametreler (negatif kütle, sıfır itki yönü) kaydedilemez, kaydedilen profil `VehicleProfilePackageLoader` ve `VehicleProfileValidator` ile kayıpsız geri okunur.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.Studio.Tests -c Release`.

**Kapanış kanıtı** — Profil editörü gidiş-dönüş (load→edit→validate→save→reload) testleri yeşil.

#### HYD-F08-04 · Senaryo, Görev, Rota ve Otonomi Algoritması Yapılandırma Editörü

**095 / 168 · R4 · P1 · Planlandı · Studio**

- **Öncüller** — `HYD-F08-01`, `HYD-F06-02`
- **Doğrudan açar** — `HYD-U03`
- **Alan** — `src/Hydronom.Studio/Views/ScenarioEditor/`, `ViewModels/ScenarioEditorViewModel.cs`, `src/Hydronom.Runtime/Scenarios/`.
- **Amaç** — Engel, kapı, yasak bölge, hedef kuralı, waypoint dizisi, ortam koşulları ve analiz/planlama/karar/limiter parametrelerini görsel olarak düzenleyip doğrudan simülasyon koşusu başlatmak.

**Uygulama**

2D harita tuvali üzerinde nesne/waypoint düzenleme, JSON senaryo doğrulama, algoritma profili seçimi ve başsız simülasyon koşusu tetikleme.

**Kabul deneyi** — Editörde oluşturulan senaryo `ScenarioLoader` + `RuntimeAutonomyHost` tarafından hatasız yüklenip yürütülür.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.Studio.Tests -c Release`.

**Kapanış kanıtı** — Senaryo oluşturma→kaydetme→Runtime yürütme entegrasyon testi yeşil.

#### HYD-F08-05 · Telemetri Grafikleri, Zaman Çizelgesi Replay, Hata Ayıklama ve Raporlama

**096 / 168 · R4 · P1 · Planlandı · Studio**

- **Öncüller** — `HYD-F08-01`, `HYD-F13-01`
- **Doğrudan açar** — `HYD-U04`, `HYD-ADT-07`
- **Alan** — `src/Hydronom.Studio/Views/Telemetry/`, `Views/Replay/`, `ViewModels/ReplayTimelineViewModel.cs`, `src/Hydronom.Data/`.
- **Amaç** — Canlı veya `HydronomRunArchive` kayıtlı telemetriyi, 8 bileşenli füzyon kanıtını, limiter/allocator raporlarını, olay/hata kayıtlarını zaman çizelgesi üzerinde incelemek ve rapor dışa aktarmak.

**Uygulama**

Sabit kapasiteli halka tamponlu (ring-buffer) grafikler, scrub/play/pause/step replay kontrolleri, dijital ikiz gerçek-vs-sim hata grafiği, CSV/JSON/Markdown rapor üretimi.

**Kabul deneyi** — 100.000 noktalı kayıtta bellek kullanımı sabit üst sınır içinde kalır, replay imleci hareket ettirildiğinde tüm paneller aynı UTC zamanına senkronlanır.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.Studio.Tests -c Release`.

**Kapanış kanıtı** — Zaman serisi, replay senkronizasyonu ve dışa aktarma testleri yeşil.

#### HYD-F09-01 · Rust Görselleştirme Workspace ve Sürümlü Sahne Sözleşmesi (`hydronom-viz-core` + `VizSceneDeltaV1`)

**097 / 168 · R4 · P1 · Planlandı · Rust görselleştirme**

- **Öncüller** — `HYD-F03-03`, `HYD-F08-01`
- **Doğrudan açar** — `HYD-F09-02`, `HYD-F09-03`, `HYD-Z01`
- **Alan** — `visualization/Cargo.toml`, `visualization/crates/hydronom-viz-core/` (yeni), `src/Hydronom.Contracts/Visualization/VizSceneDeltaV1.cs` (yeni), `tests/Hydronom.Visualization.ContractTests/` (yeni).
- **Amaç** — Gömülü `hydrust/` no_std çekirdeğini kirletmeden ayrı `visualization/` Rust çalışma alanında `hydronom-viz-core` (`wgpu`) çekirdeğini ve .NET ↔ Rust ortak `VizSceneDeltaV1` sahne/kamera/animasyon sözleşmesini kurmak.

**Uygulama**

1. Sahne grafiği düğümleri (araç, eklem/pervane, engel, rota/waypoint, sensör konisi/LiDAR nokta bulutu, çevre parametreleri), kamera kipi (serbest, takip, yörünge, sinematik) ve sürümlü ikili/JSON delta çözücüsünü Rust'ta yaz.
2. Başsız (`wgpu` yazılım/GPU adaptörüyle offscreen doku) birim ve altın-vektör sözleşme testleri ekle.

**Kabul deneyi** — `cargo test --manifest-path visualization/Cargo.toml --locked` ve C#↔Rust ortak sözleşme testi yeşil, bozuk sahne deltası panic üretmeden yapısal hata döner.

**Doğrulama** — T0 + T1 + T4. `cargo test --manifest-path visualization/Cargo.toml --locked`, `dotnet test tests/Hydronom.Visualization.ContractTests`.

**Kapanış kanıtı** — Rust çekirdek + ortak C#/Rust sözleşme testleri yeşil.

#### HYD-U01 · Çalışma alanı ömrü

**098 / 168 · R4 · P1 · Planlandı · Studio ve deney yönetimi**

- **Öncüller** — `HYD-F08-01`, `HYD-F13-03`
- **Doğrudan açar** — `HYD-U02`
- **Alan** — Studio, Studio.Client, Contracts, Data

**Uygulama**

Proje oluşturma, açma, sürüm yükseltme, salt okunur açma, otomatik kayıt ve kurtarmayı işlemsel yap.

**Kabul deneyi** — Kayıt sırasında süreci sonlandır. Eski geçerli sürüm açılır. İkinci editör kullanıcı değişikliklerini ezmez.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kurtarma senaryosu

#### HYD-F08-03 · CAD / 3D Model İçe Aktarma ve Koordinat / Kütle Merkezi Düzenleyici

**099 / 168 · R4 · P2 · Planlandı · Studio**

- **Öncüller** — `HYD-F08-02`, `HYD-F03-02`
- **Doğrudan açar** — `HYD-F09-03`, `HYD-U02`
- **Alan** — `src/Hydronom.Studio/Services/AssetImportService.cs`, `ViewModels/ModelAlignmentViewModel.cs`, `src/Hydronom.Core/Vehicles/Models/VisualAssetDescriptor.cs`.
- **Amaç** — Araçların 3D geometrilerini Studio projelerine içe aktarmak, ölçek/eksen yönelimini (`Hydronom` SI çerçevesine) doğrulamak ve kütle merkezi/sensör/itici konumlarını görsel olarak hizalamak.

**Uygulama**

Mesh başlık/sınır kutusu doğrulaması, proje varlık manifestine içerik hash'i (SHA-256) ile kayıt, eksen dönüşüm önizlemesi ve profil JSON'una bağlama.

**Kabul deneyi** — Geçerli `.glb`/`.stl`/`.obj` dosyaları boyut ve çerçeve dönüşümüyle içe aktarılır, bozuk/aşırı büyük dosyalar bellek taşması olmadan reddedilir.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.Studio.Tests -c Release`.

**Kapanış kanıtı** — Varlık içe aktarma ve koordinat hizalama testleri yeşil.

#### HYD-F09-02 · Güvenli Native C-ABI Köprüsü (`hydronom-viz-ffi`) ve Avalonia `NativeControlHost` Entegrasyonu

**100 / 168 · R4 · P1 · Planlandı · Rust görselleştirme**

- **Öncüller** — `HYD-F09-01`, `HYD-F08-01`
- **Doğrudan açar** — `HYD-F09-04`, `HYD-Z02`, `HYD-F14-03`
- **Alan** — `visualization/crates/hydronom-viz-ffi/` (yeni), `src/Hydronom.Studio/Visualization/NativeVizBridge.cs`, `VizViewportHost.cs`, `tests/Hydronom.Visualization.ContractTests/`.
- **Amaç** — `hydronom-viz-ffi` (`cdylib`) üzerinden Avalonia `NativeControlHost` pencere koluna (`HWND` / `X11` / `Wayland`) canlı 3D sahne bağlamak, her FFI çağrısında `panic::catch_unwind`, yaşam süresi kolu doğrulaması ve GPU/sürücü hatasında Studio'nun 2D/Ops ekranlarını düşürmeden güvenli geri dönüş sağlamak.

**Uygulama**

C-ABI fonksiyon seti (`viz_create`, `viz_resize`, `viz_apply_delta`, `viz_render_frame`, `viz_get_stats`, `viz_destroy`), sürüm tokalaşması (`viz_abi_version`), P/Invoke sarmalayıcı, Avalonia `NativeControlHost` bileşeni ve FFI yaşam döngüsü/hata testi.

**Kabul deneyi** — ABI sürüm uyuşmazlığı reddedilir, geçersiz delta veya pencere yeniden boyutlandırmada bellek sızıntısı ve süreç çökmesi olmaz, otonomi döngüsüne 0 bağımlılık vardır.

**Doğrulama** — T0 + T1 + T4. `cargo test`, `dotnet test tests/Hydronom.Visualization.ContractTests`, `dotnet test tests/Hydronom.Studio.Tests`.

**Kapanış kanıtı** — C-ABI sözleşme, bellek temizliği ve Studio viewport barındırma testleri yeşil.

#### HYD-F09-03 · PBR Materyaller, Işıklandırma, Su Yüzeyi/Su Altı ve Arazi/Atmosfer Render Boru Hattı

**101 / 168 · R4 · P1 · Planlandı · Rust görselleştirme**

- **Öncüller** — `HYD-F09-01`, `HYD-F08-03`
- **Doğrudan açar** — `HYD-F09-04`, `HYD-F09-05`
- **Alan** — `visualization/crates/hydronom-viz-core/src/render/` (PBR, shadow, water, underwater, terrain, sky, gltf_loader).
- **Amaç** — glTF/GLB araç ve engel mesh'lerini PBR materyal, yönlü güneş/gölge haritası, atmosfer/gökyüzü, dalgalı su yüzeyi, su altı derinlik sisi/sönümlemesi ve kara araçları için yükseklik haritası arazisiyle render etmek.

**Uygulama**

PBR + gölge boru hattı, su yüzeyi ve su altı hacimsel sis shader'ları (WGSL), arazi mesh üretici, GPU doku/tampon bütçe yöneticisi.

**Kabul deneyi** — WGSL shader derleme testleri geçer, başsız offscreen render testi referans sahneden geçerli (sıfır olmayan, bozulmamış) RGBA kare üretir, VRAM üst sınırı aşılmaz.

**Doğrulama** — T0 + T1 + T4. `cargo test --manifest-path visualization/Cargo.toml --locked`.

**Kapanış kanıtı** — Tüm WGSL boru hatları derlenir ve offscreen kare doğrulaması geçer.

#### HYD-U02 · Araç tasarım masası

**102 / 168 · R4 · P1 · Planlandı · Studio ve deney yönetimi**

- **Öncüller** — `HYD-U01`, `HYD-F08-03`, `HYD-B04`
- **Doğrudan açar** — `HYD-U03`
- **Alan** — Studio, Studio.Client, Contracts, Data

**Uygulama**

Profil ve CAD, kütle merkezi, referans eksen, sensör konileri, aktüatör yönleri ve kalibrasyon kaynağını aynı görünümde düzenle.

**Kabul deneyi** — Milimetre içe aktarma doğru ölçeklenir. İki kez eksen çevrimi yapılmaz. Geri al, yeniden uygula ve aç-kaydet eşdeğerdir.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Profil ve dönüşüm farkı

#### HYD-F10-01 · Ortak Operasyon İstemci Çekirdeği (`Hydronom.Ops.Client`) ve Gateway API v2 Bütünleştirmesi

**103 / 168 · R4 · P1 · Planlandı · Ops**

- **Öncüller** — `HYD-F03-03`, `HYD-F07-02`, `HYD-F07-03`
- **Doğrudan açar** — `HYD-F10-02`, `HYD-O01`
- **Alan** — `src/Hydronom.Studio.Client/` (veya `Hydronom.Ops.Client`), `src/HydronomOps.Gateway/Endpoints/`, `tests/Hydronom.Studio.ContractSmokeTest/`.
- **Amaç** — `Hydronom.Studio.Client`'ı canlı WebSocket telemetri akışı, tazelik/kopma izleme, çoklu araç seçimi, alarm/olay akışı ve RBAC'li komut/ACK çağrılarını destekleyen ortak `Hydronom.Ops.Client` katmanına yükseltmek (iş mantığı kopyalamasını önlemek).

**Uygulama**

WebSocket otomatik yeniden bağlantı, üstel geri çekilme, `Hydronom.Contracts` doğrulamalı durum akışı ve `SendCommandAsync(OperatorCommandV1)` istemci metotları.

**Kabul deneyi** — Canlı Gateway ile bağlanma, akış alma, kopmada bayat/bağlantı kesik durumuna geçiş, yeniden bağlanma ve yetkilendirilmiş komut ACK doğrulaması geçer.

**Doğrulama** — T0 + T1 + T4. `Hydronom.Studio.ContractSmokeTest`, `dotnet test tests/Hydronom.Security.Tests`.

**Kapanış kanıtı** — Paylaşılan Ops istemcisi canlı Gateway testlerinden geçer.

#### HYD-F10-03 · Web Ops (`hydronom-web`) Sözleşme Hizalama, Boş Şema Temizliği ve Mock Akış İzolasyonu

**104 / 168 · R4 · P1 · Planlandı · Ops**

- **Öncüller** — `HYD-F03-03`, `HYD-F07-02`, `HYD-F07-03`, `HYD-F07-04`
- **Doğrudan açar** — `HYD-F10-04`
- **Alan** — `hydronom-ops/apps/hydronom-web/src/entities/telemetry/*`, `src/app/gateway/dispatchGatewayMessage.ts`, `src/app/gateway/startMockGatewayStream.ts`, `src/pages/mission-control/MissionControlPage.tsx`, `src/pages/sensors/SensorsPage.tsx`.
- **Amaç** — `hydronom-ops/apps/hydronom-web/src/entities/telemetry/` altındaki 4 boş (0 byte) dosyayı gerçek sürümlü şemalarla (Zod/TypeScript) doldurmak, `dispatchGatewayMessage.ts`'yi tekilleştirilmiş şema doğrulamasına bağlamak, `startMockGatewayStream.ts`'yi yalnızca açık geliştirme bayrağına kilitlemek ve RBAC token + komut/ACK akışını eklemek.

**Uygulama**

1. 4 boş dosyayı (`telemetry.types.ts`, `telemetry.schemas.ts`, `gateway-events.ts`, `normalize-gateway-payload.ts`) `Hydronom.Contracts` JSON sözleşmesine birebir uyumlu doldur.
2. Üretim build'inde (`import.meta.env.PROD`) mock akışı devre dışı bırak, simülasyon provenance (`isSimulated`, `fusionInputDomain`, 8 bileşen modu) ve bağlantı kesintisi uyarılarını tüm ilgili sayfalarda göster.
3. Vitest/TypeScript şema ve golden-vector sözleşme testleri ekle.

**Kabul deneyi** — `npm run build` ve yeni `npm test` yeşil, 0 byte kaynak dosya kalmaz, C# Gateway'den üretilen örnek JSON'lar Web Ops doğrulayıcısından kayıpsız geçer.

**Doğrulama** — T0 + T1 + T4. `npm ci`, `npm test`, `npm run build` (`hydronom-ops/apps/hydronom-web`).

**Kapanış kanıtı** — Web Ops ve Studio Ops aynı Gateway sözleşmesini paylaşıyor ve doğruluyor.

#### HYD-F10-02 · Bütünleşik **Studio Ops** Ekranlarının Uygulanması (`Hydronom.Studio`)

**105 / 168 · R4 · P1 · Planlandı · Ops**

- **Öncüller** — `HYD-F08-01`, `HYD-F10-01`
- **Doğrudan açar** — `HYD-F10-04`, `HYD-U06`
- **Alan** — `src/Hydronom.Studio/Views/Ops/`, `ViewModels/Ops/`.
- **Amaç** — Ayrı bir Ops uygulaması açmadan Studio içinde canlı çoklu araç izleme, 2D/3D taktik harita, sensör/füzyon bileşen sağlığı, alarm/olay günlüğü ve çift onaylı görev başlatma/durdurma/EStop ekranlarını sağlamak.

**Uygulama**

Filo özet kartları, canlı 2D harita + isteğe bağlı 3D viewport bağlantısı, simülasyon vs fiziksel alan rozetinin yüksek görünürlükle gösterimi, rol bazlı komut etkinleştirme (`Observer`'da kapalı, `Operator`/`SafetyOfficer`'da açık), EStop anlık erişimi.

**Kabul deneyi** — Simülasyon telemetrisi açıkça `SIM` etiketiyle görünür, `Observer` rolünde komutlar devre dışı, bağlantı koptuğunda bayat veri açıkça uyarılır ve komutlar engellenir.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.Studio.Tests -c Release`.

**Kapanış kanıtı** — Studio Ops ekranları gerçek Gateway akışı ve headless UI testleriyle doğrulanmış.

#### HYD-O01 · Yetki devri ve görünürlük

**106 / 168 · R4 · P0 · Planlandı · Operasyon ve kullanıcı erişimi**

- **Öncüller** — `HYD-F10-01`, `HYD-L04`
- **Doğrudan açar** — `HYD-O02`
- **Alan** — Gateway, Web Ops, Studio Ops, GroundStation

**Uygulama**

Gözlemci, operatör ve yönetici rollerini sunucu tarafında uygula. Araç bazlı tek geçerli kontrol kirası ve açık devir olayı oluştur.

**Kabul deneyi** — İki istemci aynı anda sahip olamaz. Devirden sonra eski istemcinin komutu reddedilir. Yetki kaybı her ikisinde görünür.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Eşzamanlılık testi

#### HYD-F10-04 · Studio Ops ↔ Web Ops Eşdeğerlik ve Eşzamanlı Çoklu İstemci Kabul Testi

**107 / 168 · R4 · P1 · Planlandı · Ops**

- **Öncüller** — `HYD-F10-02`, `HYD-F10-03`
- **Doğrudan açar** — `HYD-O02`, `HYD-ADT-07`, `HYD-F15-01`
- **Alan** — `tests/Hydronom.Autonomy.AcceptanceTests/OpsParityTests.cs`.
- **Amaç** — İki farklı istemcinin aynı anda bağlıyken aynı araç durumunu, aynı alarmı, aynı yetki reddini ve aynı görev geçmişini gördüğünü otomatik doğrulamak.

**Uygulama**

İki eşzamanlı istemci oturumu (`Observer` + `Operator`) ile Gateway senaryosu: komut gönderimi, ACK yayını, bağlantı kopması ve yeniden senkronizasyon doğrulaması.

**Kabul deneyi** — Her iki istemci aynı revizyon, aynı provenance ve aynı denetim olayını gözlemler, iş mantığı ayrışması yoktur.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.Autonomy.AcceptanceTests`.

**Kapanış kanıtı** — Çoklu istemci parite testi yeşil.

#### HYD-O02 · Ortak komut durumu

**108 / 168 · R4 · P0 · Planlandı · Operasyon ve kullanıcı erişimi**

- **Öncüller** — `HYD-O01`, `HYD-F10-04`
- **Doğrudan açar** — `HYD-O03`, `HYD-O04`, `HYD-A10`, `HYD-F12-01`
- **Alan** — Gateway, Web Ops, Studio Ops, GroundStation

**Uygulama**

İstemcilerde kimlik, hedef araç, oturum, bekliyor, kabul, yerel veto ve belirsiz sonucu aynı sürümlü akıştan göster.

**Kabul deneyi** — Gateway kabulü sonrasında yerel veto doğru görünür. Yanıt kaybında kullanıcıya sahte başarı gösterilmez. İki istemci yeniden bağlanınca aynı sürüme gelir.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kontrat karşılaştırması

#### HYD-O03 · Tarayıcıdan erişim

**109 / 168 · R4 · P0 · Planlandı · Operasyon ve kullanıcı erişimi**

- **Öncüller** — `HYD-O02`, `HYD-F07-04`
- **Doğrudan açar** — `HYD-O05`
- **Alan** — Gateway, Web Ops, Studio Ops, GroundStation

**Uygulama**

Yetkili oturum, şifreli bağlantı, uzak oturum iptali, mobil dar görünüm, çevrimdışı uyarı ve düşük bant profili oluştur.

**Kabul deneyi** — Telefon tarayıcısı uyku dönüşünde eski komutu yeniden iletmez. Erişim iptali uygulanır. Sunucusuz görünüm açıkça çevrimdışıdır.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Masaüstü ve mobil test izi

#### HYD-O04 · Eski uygulamaların geçişi

**110 / 168 · R4 · P0 · Planlandı · Operasyon ve kullanıcı erişimi**

- **Öncüller** — `HYD-O02`
- **Doğrudan açar** — `HYD-T01`
- **Alan** — Gateway, Web Ops, Studio Ops, GroundStation

**Uygulama**

GroundStation ve ControlApp içindeki her işlevi ortak servis, Studio, Web veya arşiv hedefiyle eşle. İkame doğrulanana kadar silme.

**Kabul deneyi** — Her aktif işlev için kullanıcı yolculuğu veya belgeli bırakma kararı vardır. Aynı görev iki farklı sunucu mantığında yürütülmez.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Özellik eşdeğerlik tablosu

#### HYD-U03 · Görev derleme önizlemesi

**111 / 168 · R4 · P1 · Planlandı · Studio ve deney yönetimi**

- **Öncüller** — `HYD-U02`, `HYD-F08-04`, `HYD-P04`
- **Doğrudan açar** — `HYD-U04`
- **Alan** — Studio, Studio.Client, Contracts, Data

**Uygulama**

Çizilen rotayı sürümlü görev grafiğine derle. Eksik yeteneği ilgili adım ve profil alanına bağla. Önizleme hiçbir komut göndermesin.

**Kabul deneyi** — Derun'un konumsuz senaryosunda global hedef reddedilir. Geçerli belge CLI ve Studio'da aynı görev özetini verir.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — İki istemci derleme çıktısı

#### HYD-Z01 · Sahne anlık görüntüsü

**112 / 168 · R4 · P1 · Planlandı · Görselleştirme ve video**

- **Öncüller** — `HYD-F09-01`, `HYD-P02`
- **Doğrudan açar** — `HYD-F09-04`, `HYD-Z02`
- **Alan** — Rust wgpu, Studio, sahne sözleşmesi

**Uygulama**

Araç ve varlık kimliği, referans başlangıcı, zaman, birim, yönelim ve temel revizyonu tanımla. Büyük dünya için yerel başlangıç kullan.

**Kabul deneyi** — Eksik delta veya sıra boşluğu tam görüntü ister. Gecikmiş delta başka araca uygulanmaz. Eksen test modeli doğru yöne bakar.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — C# ve Rust sahne örnekleri

#### HYD-F09-04 · Çoklu Araç Animasyonları, Sensör Görüş Alanları, Rota ve Taktik Katmanlar

**113 / 168 · R4 · P1 · Planlandı · Rust görselleştirme**

- **Öncüller** — `HYD-F09-02`, `HYD-F09-03`, `HYD-Z01`
- **Doğrudan açar** — `HYD-F09-05`, `HYD-Z03`, `HYD-ADT-07`, `HYD-F15-01`
- **Alan** — `visualization/crates/hydronom-viz-core/src/scene/`, `src/Hydronom.Studio/Visualization/SceneProjectionAdapter.cs`.
- **Amaç** — Canlı veya replay telemetrisinden çoklu araç pozları, aktüatör hızına bağlı pervane/dümen hareketi, sensör FOV konileri, LiDAR ışın/nokta bulutu, planlanan/izlenen rota ve yasak bölgeleri 3D sahnede gerçek zamanlı göstermek.

**Uygulama**

Instanced mesh + dinamik çizgi/nokta bulutu katmanları, `SceneProjectionAdapter` (Gateway/Data verisinden `VizSceneDeltaV1` üretimi).

**Kabul deneyi** — 10 eşzamanlı araç + 181 ışınlı LiDAR + rota katmanı ile 60 Hz kare bütçesi (profilleme sayaçlarıyla ölçülü) korunur, otonomi döngüsü bloklanmaz.

**Doğrulama** — T0 + T1 + T4. `cargo test`, `dotnet test tests/Hydronom.Visualization.ContractTests`.

**Kapanış kanıtı** — Çoklu araç ve sensör/rota projeksiyon testleri yeşil.

#### HYD-Z02 · GPU yaşam döngüsü

**114 / 168 · R4 · P1 · Planlandı · Görselleştirme ve video**

- **Öncüller** — `HYD-Z01`, `HYD-F09-02`
- **Doğrudan açar** — `HYD-Z03`
- **Alan** — Rust wgpu, Studio, sahne sözleşmesi

**Uygulama**

Yüzey sahipliği, pencere taşıma, ölçek değişimi, cihaz kaybı ve kapanış sırasını yönet. FFI çökmesinin Studio sürecini etkileyebileceğini hesaba kat.

**Kabul deneyi** — Yüzeyi 100 kez oluştur ve bırak. GPU yokken Studio tanı görünümü çalışır. Ayrı Runtime süreci çizici kaybında adım atar.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kaynak ve süreç ölçümü

#### HYD-U04 · Deney konsolu

**115 / 168 · R4 · P1 · Planlandı · Studio ve deney yönetimi**

- **Öncüller** — `HYD-U03`, `HYD-F08-05`, `HYD-S05`
- **Doğrudan açar** — `HYD-U05`, `HYD-U06`, `HYD-Z04`
- **Alan** — Studio, Studio.Client, Contracts, Data

**Uygulama**

Başlat, duraklat, adımla, hızlandır, iptal et ve aynı koşuyu yeni ayarla karşılaştır. Deney kaydını ve bağımsız hakemi bağla.

**Kabul deneyi** — Aynı anda A ve B koşularının zamanları karışmaz. İmleçte ölçüm, karar, uygulama ve hakem aynı adımı gösterir.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — İki koşulu karşılaştırma

#### HYD-F09-05 · İzole Başsız Render Worker (`hydronom-viz-worker`), Sinematik Kamera ve Video/Görüntü Çıktısı

**116 / 168 · R4 · P2 · Planlandı · Rust görselleştirme**

- **Öncüller** — `HYD-F09-03`, `HYD-F09-04`, `HYD-F13-01`
- **Doğrudan açar** — `HYD-Z04`
- **Alan** — `visualization/crates/hydronom-viz-worker/` (yeni), `src/Hydronom.Studio/Services/VideoExportService.cs`.
- **Amaç** — `HydronomRunArchive` kaydından sinematik kamera anahtar kareleriyle Studio'yu dondurmadan ayrı süreçte deterministik PNG/MP4 video çıktısı ve kare süresi/VRAM profili üretmek.

**Uygulama**

Kamera spline anahtar kareleri, offscreen render döngüsü, kare dizisi + harici/sistem FFmpeg veya yerleşik kapsayıcı entegrasyonu, iptal edilebilir worker yaşam döngüsü ve GPU zamanlama raporu.

**Kabul deneyi** — Örnek 2 saniyelik replay kaydından beklenen kare sayısında deterministik görüntü çıktısı üretilir, worker iptal edildiğinde 2 sn içinde temiz sonlanır.

**Doğrulama** — T0 + T1 + T4. `cargo test`, `dotnet test tests/Hydronom.Studio.Tests`.

**Kapanış kanıtı** — Çevrimdışı render worker ve iptal testleri yeşil.

#### HYD-Z03 · Çok alanlı sahne

**117 / 168 · R4 · P1 · Planlandı · Görselleştirme ve video**

- **Öncüller** — `HYD-Z02`, `HYD-F09-04`
- **Doğrudan açar** — `HYD-Z04`
- **Alan** — Rust wgpu, Studio, sahne sözleşmesi

**Uygulama**

Deniz, sualtı, arazi ve hava sahnesinde fizik verisiyle görsel katmanı ayır. Düşük ayrıntı kipinde telemetriyi koru.

**Kabul deneyi** — Çizim frekansı değiştiğinde otonomi olay dizisi aynı. Görsel dalga fiziğe ikinci kuvvet eklemez. Gizli hakem katmanı işaretlidir.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Yük altında kare ve tick raporu

#### HYD-U05 · Fizik ve sensör laboratuvarı

**118 / 168 · R4 · P1 · Planlandı · Studio ve deney yönetimi**

- **Öncüller** — `HYD-U04`
- **Doğrudan açar** — `HYD-A13`
- **Alan** — Studio, Studio.Client, Contracts, Data

**Uygulama**

Parametre taraması, sensör kör bölgesi, kayıp ve kalibrasyon karşılaştırmasını izole deneye yaz. Deney profilini kendiliğinden etkinleştirme.

**Kabul deneyi** — Parametre taramasından tek bir sonuç seçilip tekrarlanır. Kalibrasyon adayı önceki sürümle fark ve geri dönüş bilgisi taşır.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Deney manifesti

#### HYD-U06 · Masaüstü kullanılabilirliği

**119 / 168 · R4 · P1 · Planlandı · Studio ve deney yönetimi**

- **Öncüller** — `HYD-U04`, `HYD-F10-02`
- **Doğrudan açar** — `HYD-O05`, `HYD-Q03`
- **Alan** — Studio, Studio.Client, Contracts, Data

**Uygulama**

Klavye erişimi, ekran okuyucu etiketleri, yüksek DPI, çoklu monitör, Türkçe ve İngilizce hata metinlerini test et.

**Kabul deneyi** — Windows ve Linux grafik oturumlarında odağı kaybetmeden bağlanma ve kayıt açma tamamlanır. Durumlar yalnız renkle anlatılmaz.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Gerçek oturum kontrol listesi

#### HYD-Z04 · Sinematik dışa aktarma

**120 / 168 · R4 · P1 · Planlandı · Görselleştirme ve video**

- **Öncüller** — `HYD-Z03`, `HYD-F09-05`, `HYD-U04`
- **Doğrudan açar** — `HYD-F15-01`, `HYD-Q05`
- **Alan** — Rust wgpu, Studio, sahne sözleşmesi

**Uygulama**

Anahtar kare kamera, takip, sabit görüş ve çoklu kamera kesmelerini kayıt zamanına örnekle. Kare dizisi ve isteğe bağlı video çıktısı ver.

**Kabul deneyi** — 10 s yarı açık aralıkta 30 fps için 300 kare. Son kare taşmaz. Kodlayıcı olmadığında kareler korunur. İptalde kısmi sonuç tamamlandı görünmez.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kare-zaman eşleme dosyası

#### HYD-O05 · Arıza inceleme ekranı

**121 / 168 · R4 · P0 · Planlandı · Operasyon ve kullanıcı erişimi**

- **Öncüller** — `HYD-O03`, `HYD-U06`
- **Doğrudan açar** — `HYD-ADT-07`, `HYD-Q03`
- **Alan** — Gateway, Web Ops, Studio Ops, GroundStation

**Uygulama**

Alarm önem seviyesi, başlangıç, son görülme, operatör teyidi ve gerçek çözülmeyi ayrı sakla. Kayıttan ilgili adıma geç.

**Kabul deneyi** — Alarmı okumak hatayı çözmez. Çok sayıda olayda kritik durum kaybolmaz. Sim ve replay başlıkları görünür kalır.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Alarm fırtınası deneyi

#### HYD-ADT-07 · Active Twin Studio Workspace

**122 / 168 · R4 · P0 · Planlandı · Active Digital Twin**

- **Öncüller** — `HYD-ADT-04`, `HYD-F08-05`, `HYD-F10-04`, `HYD-F09-04`, `HYD-O05`
- **Doğrudan açar** — `HYD-A14`, `HYD-F15-01`, `HYD-ADT-08`
- **Alan** — Studio (.NET/Avalonia), Ops.Client, Gateway, hydronom-web, Rust viz
- **Amaç** — Active Twin Studio Workspace — mevcut bileşenleri Active Digital Twin ürün kabulüne bağla.

**Uygulama**

Mevcut zaman çizelgesi ve viz sözleşmesinde gerçek/kestirim, ikiz, tahmin zarfı, kalıntı, tazelik, model/profil sürümü, güven, arıza ayrı görünsün. SIL/Replay fiziksel etiket almaz. R4 nominal ekran, R5 AI öneri/ret aynı sürümlü şemaya bağlanır ve ADT08 doğrular. Studio + Web Ops ortak olay, arşiv, rapor ve render. UI/GPU bağımsız otonomi, Gateway RBAC; UI doğrudan yazamaz.

**Kabul deneyi** — Kaynaklar karışmaz; bayat/kopuk veri açık, sahte hareket yok; olay kimlikleri eş, UI/GPU kaybında Runtime çalışır, yetkisiz eylem reddedilir.

**Doğrulama** — T0 + T1 + T2 + T3 + T4. Studio VM, Gateway/Web contract, replay/live, kopma, GPU kaybı ve yetkisiz eylem; UI/servis, olay kanıtı.

**Kapanış kanıtı** — Görev kimliği, sabit sürümler, yürütülen test çıkışları, bağımsız hakem/negatif örnek ve ölçüm raporu; ilgili üretim yolu ve commit/CI.

### R5 • AI ve bilişsel deneyler

#### HYD-F11-01 · İçerik Adresli Model/Veri Kümesi Defteri ve SHA-256 Doğrulama (`C02`)

**123 / 168 · R5 · P1 · Planlandı · AI ve deneyler**

- **Öncüller** — `HYD-F13-01`
- **Doğrudan açar** — `HYD-A01`, `HYD-F11-03`, `HYD-F11-04`, `HYD-F11-05`
- **Alan** — `src/Hydronom.Core/Cognition/Registry/` (yeni), `src/Hydronom.AI/Registry/ArtifactVerifier.cs` (yeni), `tests/Hydronom.AI.Tests/` (yeni xUnit).
- **Amaç** — `COGNITION.md`'deki `C02` kapısını gerçekleştirmek: gerçek dosya baytları üzerinden SHA-256 doğrulama, veri kümesi soy kütüğü (lineage), eğitim/değerlendirme ayrımı (held-out split) ve onaylı sürüm terfi/geri alma.

**Uygulama**

Manifest şeması, gerçek dosya SHA-256 doğrulayıcı (değiştirilmiş tek byte yüklemeyi reddeder), model sürüm geri alma ve kendi kendini onaylama yasağı.

**Kabul deneyi** — Bozuk/değiştirilmiş artifact kesin reddedilir, geçerli kayıt deterministik olarak yeniden üretilebilir.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.AI.Tests -c Release`.

**Kapanış kanıtı** — `C02` kabul kapısı yeşil.

#### HYD-F11-02 · İstatistiksel Sensör Anomali Tespiti ve Belirsizlik Kalibrasyonu (`C03`)

**124 / 168 · R5 · P1 · Planlandı · AI ve deneyler**

- **Öncüller** — `HYD-F05-02`, `HYD-F06-04`
- **Doğrudan açar** — `HYD-A02`, `HYD-ADT-05`
- **Alan** — `src/Hydronom.AI/Anomaly/SensorAnomalyDetector.cs` (yeni), `src/Hydronom.Runtime/Cognition/`, `tests/Hydronom.AI.Tests/`.
- **Amaç** — EKF/CDSE yenilik (innovation) artıkları ve fiziksel tutarlılık kullanarak sensör donması, ani sıçrama ve sapmaları zamanında işaretleyip `World`/`StateAuthority`'ye tipli uyarı sunmak.

**Uygulama**

Kayan pencere yenilik testi + donma/sıfır-varyans dedektörü + açıklanabilir `DecisionAuditRecord` çıktısı.

**Kabul deneyi** — Enjekte edilen sensör donması ve 5σ sıçrama `< 5` örnekle yakalanır, temiz sensör verisinde yanlış pozitif oranı `< 1%`.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.AI.Tests -c Release`.

**Kapanış kanıtı** — Anomali tespiti ve belirsizlik kalibrasyon testleri yeşil.

#### HYD-A01 · C01 ve C02 deney defteri

**125 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-F11-01`, `HYD-F13-03`, `HYD-S05`
- **Doğrudan açar** — `HYD-F11-03`, `HYD-F11-04`, `HYD-F11-05`, `HYD-A02`, `HYD-A11`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Sabit hız ve pencere regresyonunu aynı başlangıç, ufuk ve referansla yeniden ölç. Eğitim, ayar ve kilitli test kümelerini koşu ailesine göre ayır.

**Kabul deneyi** — Aynı rotanın komşu kareleri farklı bölümlere sızmaz. Etiket zamanı özellik penceresine girmez. Değişmiş veri ve model karantinaya alınır.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Veri kartı ve ikili karşılaştırma

#### HYD-F11-03 · Çevrimdışı Fizik Parametre Tanımlama ve Sınırlı Artık Değerlendirme (`C05`–`C06` Temeli)

**126 / 168 · R5 · P2 · Planlandı · AI ve deneyler**

- **Öncüller** — `HYD-F11-01`, `HYD-F06-02`, `HYD-F13-02`, `HYD-A01`
- **Doğrudan açar** — `HYD-A06`, `HYD-ADT-05`
- **Alan** — `src/Hydronom.AI/Identification/` (yeni), `src/Hydronom.Simulation/Experiments/ParameterCalibrationEvaluator.cs`, `tests/Hydronom.AI.Tests/`.
- **Amaç** — Canlı fiziği asla doğrudan değiştirmeden, `HydronomRunArchive` verisinden çevrimdışı sistem tanımlama (sürüklenme/itki katsayısı kalibrasyonu) yaparak aday profil yaması üretmek ve held-out senaryoda A/B hata karşılaştırması sunmak.

**Uygulama**

Fiziksel sınır kısıtlı (pozitif kütle/sürüklenme) çevrimdışı parametre kestirici, held-out doğrulama ve sürümlü profil aday çıktısı.

**Kabul deneyi** — Bozuk başlangıç sürüklenme parametreli simülasyon kaydından gerçek katsayı `< 5%` hata ile geri kazanılır, aday canlı fiziği otomatik ezmez.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.AI.Tests -c Release`.

**Kapanış kanıtı** — Çevrimdışı kalibrasyon A/B testleri yeşil.

#### HYD-F11-04 · Güvenlik-Filtreli Görev Optimizasyonu ve Kısıtlı RL SIL Hattı (`C07`)

**127 / 168 · R5 · P2 · Planlandı · AI ve deneyler**

- **Öncüller** — `HYD-F11-01`, `HYD-F06-05`, `HYD-F05-03`, `HYD-A01`
- **Doğrudan açar** — `HYD-A09`, `HYD-ADT-06`
- **Alan** — `src/Hydronom.AI/Optimization/` (yeni), `src/Hydronom.Core/Cognition/Policy/`, `tests/Hydronom.AI.Tests/`.
- **Amaç** — Çok hedefli görevlerde enerji/risk/süre maliyetini optimize eden klasik + öğrenilmiş politika arayüzünü (`IMissionPolicyAdvisor`) kurmak, her politika önerisinin `SafetyLimiter` ve deterministik uygulanabilirlik kapısından geçmesini zorunlu kılmak.

**Uygulama**

Kısıtlı görev sıralayıcı (referans klasik çözücü), güvenlik aksiyon filtresi, held-out SIL senaryolarında referans-vs-aday karşılaştırma koşucusu, doğrudan aktüatör yetkisi kesinlikle kapalı.

**Kabul deneyi** — Yasak bölge ihlali veya enerji bütçesi aşımı öneren her aday %100 reddedilir/filtrelenir, kabul edilen öneriler deterministik olarak ölçülür.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.AI.Tests -c Release`.

**Kapanış kanıtı** — Güvenlik filtresi ve SIL politika karşılaştırma testleri yeşil.

#### HYD-F11-05 · Şema ve Kısıt Doğrulamalı SLM Görev Taslağı + İzole Çıkarım İşçisi (`C08`–`C09`)

**128 / 168 · R5 · P1 · Planlandı · AI ve deneyler**

- **Öncüller** — `HYD-F11-01`, `HYD-F07-02`, `HYD-A01`
- **Doğrudan açar** — `HYD-A10`, `HYD-A11`, `HYD-F15-01`
- **Alan** — `src/Hydronom.AI/Safety/AiSafetyGate.cs`, `src/Hydronom.AI/Planning/Validation/AiPlanValidator.cs`, `src/Hydronom.Runtime/Cognition/RuntimeCognitionHost.cs`, `tests/Hydronom.AI.Tests/`.
- **Amaç** — Mevcut `AiSafetyGate` ve `AiPlanValidator`'ı gerçek geometri/yetenek/enerji ön kontrolüne ve sürüm-bağlı operatör onay özetine yükseltmek, çıkarım zaman aşımında izole karantina uygulamak.

**Uygulama**

Tipli görev taslağı JSON şeması, dünya/görev revizyonu değiştiğinde taslak onayının otomatik iptali, adversarial/bozuk LLM yanıtı reddi, zaman aşımı karantinası ve açıklanabilir karar izi.

**Kabul deneyi** — Bozuk/saldırgan LLM çıktısı ve revizyonu eskimiş onay %100 reddedilir, çıkarım zaman aşımı kontrol döngüsü tick süresini etkilemez.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.AI.Tests -c Release`, `Hydronom.AI.GroundStationSmokeTest`.

**Kapanış kanıtı** — `C08`/`C09` güvenlik ve izolasyon testleri yeşil.

#### HYD-A02 · C03 belirsizlik

**129 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-A01`, `HYD-F11-02`, `HYD-P01`
- **Doğrudan açar** — `HYD-A03`, `HYD-A06`, `HYD-A09`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Sensör ve görev alanı başına hata, kalibrasyon, kapsama, veri kaybı ve alan dışı örnekleri raporla. Güven bilinmiyorsa belirt.

**Kabul deneyi** — Gürültü artışı güveni yapay biçimde artırmaz. Temiz ve bozuk koşulda yanlış alarm ve kaçırma ayrı sayılır.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kalibrasyon ve hata grafiği

#### HYD-A10 · C08 görev dili

**130 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-F11-05`, `HYD-P04`, `HYD-O02`
- **Doğrudan açar** — `HYD-A12`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Doğal dil taslağını tipli göreve dönüştür. Şema, geometri, yetenek, rezerv, görev sürümü ve operatör onayını ayrı denetle.

**Kabul deneyi** — Eksik birim veya belirsiz araçta açıklama gerekir. Onay sonrası görev değişince onay geçersizleşir. Metin fiziksel komut kanalına ulaşmaz.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — TR ve EN görev örnekleri

#### HYD-A11 · C09 çıkarım süreci

**131 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-A01`, `HYD-F11-05`
- **Doğrudan açar** — `HYD-A12`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Girdi bütçesi, süre, bellek, iptal, işçi yeniden başlatma ve işlemciye dönüş politikasını sürümle. GPU ve CPU farkını ölç.

**Kabul deneyi** — İşçi donması, yükleme hatası ve GPU kaybında Runtime beklemez. Geç sonuç atılır. İşlemci seçeneği bütçeyi aşarsa özellik devreden çıkar.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — p50, p95, p99, tepe bellek ve düşüm

#### HYD-A03 · Çok kipli gözlem seti

**132 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-A02`, `HYD-P03`
- **Doğrudan açar** — `HYD-A04`, `HYD-A05`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Kamera, sonar ve LiDAR için ortak zaman, kalibrasyon ve görüş alanı ilişkisinin kaydını oluştur. İlk veri olmayan kaynağı açıkça eksik işaretle.

**Kabul deneyi** — Eşlenmemiş kare bir başka sensör etiketiyle değerlendirilmez. Kalibrasyon değişiminde indeks geçersizleşir.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Senaryo ve sensör kapsamı

#### HYD-A06 · C05 PINN kalibrasyonu

**133 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-A02`, `HYD-F11-03`, `HYD-P07`
- **Doğrudan açar** — `HYD-A07`, `HYD-A08`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Fizik kalıntısı ile gözlem kaybını ayrı izle. Önce parametrenin veriyle belirlenebildiğini göster. Klasik en küçük karelerle karşılaştır.

**Kabul deneyi** — Sabit hızdan ayırt edilemeyen parametreler için kalibrasyon reddi oluşur. Ayrık deneyde hata ve fizik sınırı raporlanır. Profil otomatik yazılmaz.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Parametre aralıkları ve klasik referans

#### HYD-A09 · C07 kısıtlı RL

**134 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-F11-04`, `HYD-A02`, `HYD-P05`
- **Doğrudan açar** — `HYD-A12`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Eylem uzayını uygulanabilir görev seçenekleriyle sınırla. Başarı, enerji, açıklık ve süreyi ayrı kaydet. Klasik planlayıcıyla eş tohumlu kıyasla.

**Kabul deneyi** — Ödülü artırıp görevi yarım bırakan aday başarısızdır. Kısıt ihlali üreten öneri yürütmeye geçmez. Yalnız çevrimdışı eğitim ve SIL.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Politika kartı ve ihlal tablosu

#### HYD-A04 · C04 JEPA deneyi

**135 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-A03`
- **Doğrudan açar** — `HYD-A12`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Geçmişten maskelenmiş gelecek temsili tahmin eden adayı, sabit hareket ve klasik takip ile aynı koşullarda karşılaştır. Temsili doğrudan metrik konum sayma.

**Kabul deneyi** — Bağımsız rota, görüş kaybı ve yeni çevrede takip hatası, kaçırma, gecikme ve bellek raporlanır. Kazanç yoksa aday terfi etmez.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — C04 model kartı ve ret veya seçim kararı

#### HYD-A05 · Semantik izler

**136 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-A03`, `HYD-P03`
- **Doğrudan açar** — `HYD-A12`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Sınıf olasılığı, kaynak, ölçüm geometrisi, iz yaşı ve belirsizliği bir hipotez olarak dünya sahibine sun.

**Kabul deneyi** — Etiketi güçlü fakat geometrisi çelişkili aday işgal bilgisini silemez. Belirsiz sınıf bilinmeyen olarak korunur.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Sınıf matrisi ve iz kimliği değişimleri

#### HYD-A07 · C06 Neural ODE

**137 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-A06`
- **Doğrudan açar** — `HYD-A12`, `HYD-ADT-05`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Sadece doğrulanmış nominal modelin sınırlı artıklarını incele. Ölçülen zaman adımı, kesinti ve çözücü maliyetini kaydet.

**Kabul deneyi** — Nominal model, artık ekli model ve artık devre dışı karşılaştırılır. Uzun ufukta kararsız veya sınır dışı aday reddedilir.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Ufuk başına sapma ve süre

#### HYD-A08 · C06 LNN ve CfC

**138 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-A06`
- **Doğrudan açar** — `HYD-A12`, `HYD-ADT-05`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Düzensiz örneklemli seri üzerinde hafızalı iki adayla basit filtreyi karşılaştır. Oturum ve profil değişiminde gizli durumu temizle.

**Kabul deneyi** — Aynı dizinin yeni oturumda sonucu önceki aracın geçmişinden etkilenmez. Boşluk ve gecikme eğrileri sunulur.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Hafıza sıfırlama ve maliyet raporu

#### HYD-A12 · Uzman birleştirme

**139 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-A04`, `HYD-A05`, `HYD-A07`, `HYD-A08`, `HYD-A09`, `HYD-A10`, `HYD-A11`
- **Doğrudan açar** — `HYD-A13`, `HYD-ADT-05`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Her uzmanı zaman, görev, profil, dünya ve model sürümüne bağla. Kanıtı alan sahibi değerlendirir. Çelişki ve çekimserliği kaydet.

**Kabul deneyi** — Eski öneri, aynı kanıtın iki kez sayılması ve uyuşmayan çerçeve reddedilir. Tüm uzmanlar kapalıyken klasik görev çalışır.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Uzman katkısı çıkarma deneyi

#### HYD-A13 · AI Lab

**140 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-A12`, `HYD-U05`
- **Doğrudan açar** — `HYD-ADT-06`, `HYD-A14`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Veri seçimi, eğitim işi, kaynak sınırı, iki model kıyası, hata örneğine geçiş, gölge çalışma, terfi ve geri alma ekranları oluştur.

**Kabul deneyi** — İptal edilmiş eğitim etkin modele dönüşmez. Onaylı sürüm geri alınır. Sabit test veri kümesine yeni eğitim örneği yazılmaz.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Tekrarlanabilir operatör yolculuğu

#### HYD-ADT-05 · Hybrid AI-Physics Prediction

**141 / 168 · R5 · P0 · Planlandı · Active Digital Twin**

- **Öncüller** — `HYD-ADT-04`, `HYD-F11-02`, `HYD-F11-03`, `HYD-A07`, `HYD-A08`, `HYD-A12`
- **Doğrudan açar** — `HYD-ADT-06`
- **Alan** — AI, Simulation, Runtime, Data; C01–C10
- **Amaç** — Hybrid AI-Physics Prediction — mevcut bileşenleri Active Digital Twin ürün kabulüne bağla.

**Uygulama**

C03 belirsizlik, C04 JEPA/iz, C05 PINN parametre adayları, C06 Neural ODE/LNN/CfC sınırlı artıklarını mevcut sözleşmelerle bağla; model/profil özeti, zaman, kapsam, belirsizlik, maliyet. Her modelin her ailede etkin olması gerekmez. OOD, fizik sınırı, işçi kaybı, gecikme veya kapsam dışı durumda nominal fallback. Held-out kıyas, Shadow, sınırlı SIL A/B; onaysız online ağırlık veya profil mutasyonu yok.

**Kabul deneyi** — Saklı veri nominal/hibrit kıyası, kararlılık, güven kapsamı, budget ve sürüm rollback; kanıtsız aday etkin olmaz. AI kapalıyken nominal ikiz çalışır; doğrudan aktüatör yetkisi yok.

**Doğrulama** — T0 + T1 + T2 + T3 + T4. C01–C10, OOD, işçi çökmesi, yanlış model hash, fizik sınırı, A/B; manifest, ret/rollback matrisi.

**Kapanış kanıtı** — Görev kimliği, sabit sürümler, yürütülen test çıkışları, bağımsız hakem/negatif örnek ve ölçüm raporu; ilgili üretim yolu ve commit/CI.

#### HYD-ADT-06 · Predictive Decision Integration

**142 / 168 · R5 · P0 · Planlandı · Active Digital Twin**

- **Öncüller** — `HYD-ADT-05`, `HYD-F11-04`, `HYD-P05`, `HYD-A13`
- **Doğrudan açar** — `HYD-A14`, `HYD-F15-01`, `HYD-ADT-08`
- **Alan** — Core, Runtime, AI, Contracts, Data
- **Amaç** — Predictive Decision Integration — mevcut bileşenleri Active Digital Twin ürün kabulüne bağla.

**Uygulama**

Mevcut görev revizyonu, yetenek, dünya, enerji, gözlem yaşı ve emniyetle aday korelasyonu. Yalnız süreli üst seviye hareket hedefi önerisi; normal Runtime tek karar zinciri ve HydroLink/HydRust yerel veto korunur. OFF/Shadow sıfır etki, Integrated SIL Predictive, onaylı öneri ayrılır; fiziksel kapsam/izin yoksa etki yok. Bayat/çelişkili aday veya model kaybında referans ya da profile uygun güvenli görev politikası. İlk farklı tahmin ve karar kanıtı.

**Kabul deneyi** — Shadow referansla aynı; yalnız geçerli tahmin değişiminde SIL nedensel karar farkı; yanlış/bayat/çelişkili aday etkisiz. Veto, tek yazıcı, fallback ve replay-no-output korunur. Fiziksel X kabulü ayrı.

**Doğrulama** — T0 + T1 + T2 + T3 + T4. Üretim Runtime+HydroLink+HydRust Host, nominal A/B, görev revizyonu, no-truth, yetki, veto, model kaybı; karar audit izi.

**Kapanış kanıtı** — Görev kimliği, sabit sürümler, yürütülen test çıkışları, bağımsız hakem/negatif örnek ve ölçüm raporu; ilgili üretim yolu ve commit/CI.

#### HYD-A14 · C10 yazılım kabulü

**143 / 168 · R5 · P1 · Planlandı · Bilişsel otonomi ve AI Lab**

- **Öncüller** — `HYD-A13`, `HYD-S04`, `HYD-ADT-06`, `HYD-ADT-07`
- **Doğrudan açar** — `HYD-T05`, `HYD-ADT-08`
- **Alan** — Core.Cognition, AI, Runtime, Studio, Data

**Uygulama**

Gölge ve onaylı öneri modlarını ayır. Kapsam kaybında geri çekilme, açıklama, sürüm kilidi ve yayın kararını test et.

**Kabul deneyi** — Aday başına kabul, ret veya veri engeli gerekçesi var. Değerlendirilmeyen aday etkinleştirilemez. C10 fiziksel bölümü ayrıca bekler.

**Doğrulama** — T0 + T1 + T4. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Uzman yayın manifesti ve açık HIL listesi

### R6 • Filo

#### HYD-F12-01 · Canlı Çoklu Araç Kaydı, Gateway Filo Durumu ve Heterojen Görev Tahsisi

**144 / 168 · R6 · P2 · Planlandı · Filo**

- **Öncüller** — `HYD-F05-01`, `HYD-F07-03`, `HYD-O02`
- **Doğrudan açar** — `HYD-F12-02`, `HYD-T01`
- **Alan** — `src/Hydronom.GroundStation/`, `src/HydronomOps.Gateway/Services/State/GatewayStateStore.cs` (çoklu araç haritası), `src/Hydronom.Runtime/Fleet/VehicleFleetAgent.cs`, `tests/Hydronom.Fleet.Tests/` (yeni xUnit).
- **Amaç** — Mevcut `GroundStation` filo/tahsis kodunu canlı çoklu araç telemetri akışına bağlamak, USV + UUV + Mini ROV / UGV profillerini yeteneklerine göre görevlere atamak ve Gateway/Studio/Web Ops'ta çoklu araç görünürlüğü sağlamak.

**Uygulama**

`GatewayStateStore`'u tek araçtan `VehicleId` bazlı çoklu araç koleksiyonuna genişlet (mevcut tek araç endpoint'leriyle geriye uyumlu), `GroundStation` canlı filo kaydı + görev dağıtıcısı entegrasyonu.

**Kabul deneyi** — 3 eşzamanlı simülasyon aracı (`USV`, `UUV`, `UGV`) aynı Gateway üzerinden izlenir, su altı görevi yalnızca uyumlu UUV'ye atanır, yüzey aracı reddedilir.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Fleet.Tests -c Release`, `Hydronom.GroundStation.SmokeTest`.

**Kapanış kanıtı** — Çoklu araç kaydı ve heterojen görev tahsisi canlı entegrasyon testleri yeşil.

#### HYD-F12-02 · Araçlar Arası (V2V) Durum Paylaşımı, Lider-Takipçi ve Çarpışmadan Kaçınma

**145 / 168 · R6 · P2 · Planlandı · Filo**

- **Öncüller** — `HYD-F12-01`, `HYD-F05-03`
- **Doğrudan açar** — `HYD-F12-03`, `HYD-T02`
- **Alan** — `src/Hydronom.Core/Fleet/`, `src/Hydronom.Runtime/Fleet/VehicleFleetAgent.cs`, `src/Hydronom.GroundStation/Coordination/`, `tests/Hydronom.Fleet.Tests/`.
- **Amaç** — Birden fazla aracın konum/hız niyetlerini paylaşıp öncelik/koridor kurallarıyla birbirinden güvenli mesafeyi korumasını ve lider-takipçi formasyonunda hareket etmesini sağlamak.

**Uygulama**

V2V durum zarfı, eşler arası güvenlik yarıçapı (mutually-aware avoidance), lider-takipçi görev koordinatörü.

**Kabul deneyi** — Kesişen rotalı 3 araç senaryosunda hiçbir çift arası mesafe tanımlı minimum ayırma yarıçapının altına düşmez, tüm araçlar görevini tamamlar.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Fleet.Tests -c Release`.

**Kapanış kanıtı** — Kesişen rota çarpışmadan kaçınma ve lider-takipçi kabul testleri yeşil.

#### HYD-F12-03 · Filo Bağlantı Kaybı, Çelişki Çözümü ve Yerel Otonom Gerileme

**146 / 168 · R6 · P2 · Planlandı · Filo**

- **Öncüller** — `HYD-F12-02`, `HYD-F07-04`
- **Doğrudan açar** — `HYD-T03`, `HYD-F15-01`
- **Alan** — `src/Hydronom.Runtime/Fleet/`, `src/Hydronom.GroundStation/LinkHealth/`, `tests/Hydronom.Fleet.Tests/`.
- **Amaç** — Filo koordinatörü veya V2V bağlantısı kesildiğinde her aracın yerel `Runtime` politikasına (güvenli duruş, yüzeye çıkış veya eve dönüş) otonom geçmesini ve bağlantı geri geldiğinde görev revizyonu çakışmalarını güvenli çözmesini doğrulamak.

**Uygulama**

Bağlantı kaybı politikası, revizyon bazlı çelişki çözümü (eski yer istasyonu komutu yeni yerel acil durumu ezemez), ağ bölünmesi (split-brain) testi.

**Kabul deneyi** — Ağ bölünmesinde hiçbir araç kontrolsüz hareket etmez, yerel emniyet katmanı her koşulda uzaktan komutun üstündedir.

**Doğrulama** — T0 + T2 + T3. `dotnet test tests/Hydronom.Fleet.Tests -c Release`.

**Kapanış kanıtı** — Ağ bölünmesi ve kurtarma testleri yeşil.

#### HYD-T01 · Yetenek tabanlı tahsis

**147 / 168 · R6 · P1 · Planlandı · Filo ve ortak dünya**

- **Öncüller** — `HYD-F12-01`, `HYD-O04`, `HYD-P08`
- **Doğrudan açar** — `HYD-T02`
- **Alan** — Fleet, GroundStation, Gateway, Studio Ops

**Uygulama**

Yetenek, erişilebilir bölge, görev maliyeti ve rezervle araç seç. Görev kiralarını araç ve revizyonla bağla.

**Kabul deneyi** — Aynı adım iki araçta etkin olmaz. Uyumlu araç yoksa atanmamış nedeni görünür. Ölen oturumdan gelen durum aktif kalamaz.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Tahsis geçmişi

#### HYD-T02 · Paylaşılan dünya

**148 / 168 · R6 · P1 · Planlandı · Filo ve ortak dünya**

- **Öncüller** — `HYD-T01`, `HYD-F12-02`
- **Doğrudan açar** — `HYD-T03`
- **Alan** — Fleet, GroundStation, Gateway, Studio Ops

**Uygulama**

Komşu izini kaynağı, saati, dönüşümü ve belirsizliğiyle taşı. Tekrar yayımlanan kanıtı bağımsız gözlem sanma.

**Kabul deneyi** — Aynı hedef iki kez dolaştığında güven artmaz. Çerçeve kopunca iz ayrılır. Yerel güvenlik uzak öneriye üstün gelir.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Birleşme ve ayrılma örnekleri

#### HYD-T03 · Bölünmüş filo

**149 / 168 · R6 · P1 · Planlandı · Filo ve ortak dünya**

- **Öncüller** — `HYD-T02`, `HYD-F12-03`
- **Doğrudan açar** — `HYD-T04`
- **Alan** — Fleet, GroundStation, Gateway, Studio Ops

**Uygulama**

Bağlantı bölünmesi, lider kaybı, gecikmiş iptal, yeniden katılma ve çakışan görev revizyonlarını dene.

**Kabul deneyi** — Eski sahip geri dönünce görevi zorla devralamaz. Yerel davranış her araçta kayıtlıdır. İletişim yokken tutarlılık iddiası sınırlandırılır.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Hata zaman çizelgesi

#### HYD-T04 · Ortak sivil görev

**150 / 168 · R6 · P1 · Planlandı · Filo ve ortak dünya**

- **Öncüller** — `HYD-T03`, `HYD-M04`, `HYD-D04`, `HYD-G04`, `HYD-V04`, `HYD-Y04`
- **Doğrudan açar** — `HYD-T05`
- **Alan** — Fleet, GroundStation, Gateway, Studio Ops

**Uygulama**

Yüzey haritalama, sualtı gözlem, kıyı inceleme, hava gözlemi ve yelkenli veri toplama işlerini yetenekle dağıt. Ortak koordinat kökenini sabitle.

**Kabul deneyi** — Bir araç çekilince görev yalnız yetenek uyuyorsa devredilir. Araç bazlı sonuçlar ve ortak kapsam bağımsız hesaplanır.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Beş araçlı SIL kaydı

#### HYD-T05 · Çok ajanlı öğrenme

**151 / 168 · R6 · P1 · Planlandı · Filo ve ortak dünya**

- **Öncüller** — `HYD-T04`, `HYD-A14`
- **Doğrudan açar** — `HYD-F15-01`, `HYD-Q05`
- **Alan** — Fleet, GroundStation, Gateway, Studio Ops

**Uygulama**

Çevrimdışı aday tahsisini klasik maliyet ve kural tabanlı referanslarla karşılaştır. İletişim maliyetini ödülden bağımsız izle.

**Kabul deneyi** — Yeni filo büyüklüğünde görev başarısı, gecikme, mesaj sayısı ve çakışma raporlanır. Daha yüksek ortalama ciddi tekil ihlali örtmez.

**Doğrulama** — T0 + T2 + T3. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Çok ajanlı araştırma kararı

### R7 • Sürüm ve ürünleşme

#### HYD-F14-01 · Araç Profili JSON Schema ve Genişletilebilirlik SDK Arayüzleri

**152 / 168 · R7 · P2 · Planlandı · SDK ve araçlar**

- **Öncüller** — `HYD-F03-03`, `HYD-F03-04`, `HYD-F06-01`
- **Doğrudan açar** — `HYD-F14-02`
- **Alan** — `src/Hydronom.Sdk/` (yeni), `schemas/vehicle-profile.v1.schema.json` (yeni), `schemas/scenario.v1.schema.json` (yeni), `tests/Hydronom.Sdk.Tests/` (yeni).
- **Amaç** — Üçüncü taraf veya yeni araç geliştiricilerinin çekirdeği değiştirmeden yeni araç profili, sensör adaptörü, dinamik model veya planlama stratejisi ekleyebileceği, güvenlik sınırlarını aşamayan eklenti yükleme ve şema doğrulama SDK'sını oluşturmak.

**Uygulama**

JSON Schema dosyaları, `IHydronomPlugin` + sürüm uyumluluk kontrolü, emniyet katmanını devre dışı bırakmaya çalışan eklenti reddi, örnek 1 yeni araç eklenti projesi.

**Kabul deneyi** — Örnek harici eklenti çekirdek kaynak kodu değiştirilmeden yüklenip simülasyon görevi tamamlar, uyumsuz API sürümlü eklenti reddedilir.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.Sdk.Tests -c Release`.

**Kapanış kanıtı** — SDK şema, eklenti yükleme ve sürüm reddi testleri yeşil.

#### HYD-F14-02 · Birleşik Geliştirici CLI Aracı (`hydronom-cli`)

**153 / 168 · R7 · P2 · Planlandı · SDK ve araçlar**

- **Öncüller** — `HYD-F14-01`, `HYD-F13-02`, `HYD-F06-05`
- **Doğrudan açar** — `HYD-F14-03`
- **Alan** — `src/Hydronom.Cli/` (yeni), `Hydronom.sln`, `tests/Hydronom.Sdk.Tests/`.
- **Amaç** — Dağınık betikler yerine geliştiricilerin ve CI'ın tek araçla (`hydronom validate`, `hydronom sim run`, `hydronom replay diff`, `hydronom archive export`) çalışmasını sağlamak.

**Uygulama**

Komut ayrıştırıcı, makine okunabilir JSON + insan okunabilir tablo çıktıları, deterministik çıkış kodları.

**Kabul deneyi** — Tüm CLI alt komutları geçerli ve geçersiz girdilerde doğru çıkış kodu ve yapısal rapor döndürür.

**Doğrulama** — T0 + T1 + T4. `dotnet test tests/Hydronom.Sdk.Tests -c Release`.

**Kapanış kanıtı** — CLI entegrasyon testleri yeşil.

#### HYD-F14-03 · API Belgeleri, Örnek Projeler ve SemVer Paketleme

**154 / 168 · R7 · P2 · Planlandı · SDK ve araçlar**

- **Öncüller** — `HYD-F14-02`, `HYD-F08-01`, `HYD-F09-02`
- **Doğrudan açar** — `HYD-Q01`, `HYD-F15-03`
- **Alan** — `docs/developer/` (yeni), `examples/` (yeni), `.csproj` paket meta verileri, `.github/workflows/`.
- **Amaç** — `Hydronom.Contracts`, `Hydronom.Core`, `Hydronom.Simulation`, `Hydronom.Sdk` paketlerinin sürümlü derlenebilirliğini, örnek projeleri ve Studio Windows/Linux dağıtım paketlerini doğrulamak.

**Uygulama**

`dotnet pack -c Release`, Studio self-contained paketleme (Windows/Linux + native Rust `hydronom-viz-ffi` ikilisi dahil) ve geliştirici örnekleri.

**Kabul deneyi** — Tüm paketler 0 uyarıyla paketlenir, örnek projeler paketlenmiş bağımlılıklarla derlenip geçer.

**Doğrulama** — T0 + T1 + T4. `dotnet pack -c Release`, örnek proje derleme ve testleri.

**Kapanış kanıtı** — Paketleme ve örnek doğrulamaları yeşil.

#### HYD-Q02 · Veri ömrü

**155 / 168 · R7 · P0 · Planlandı · Ürün, dağıtım ve destek**

- **Öncüller** — `HYD-F13-03`, `HYD-F07-04`
- **Doğrudan açar** — `HYD-Q03`
- **Alan** — CLI, SDK, Data, CI, sürüm ekibi

**Uygulama**

Kayıt kotası, kişisel alan minimizasyonu, izinli dışa aktarma, redaksiyon ve silme politikasını uygula.

**Kabul deneyi** — Disk dolduğunda kontrol kilitlenmez. Dışa aktarılan tanıda anahtar yok. Silinen veri kümesiyle eğitim tekrar edilemez olarak görünür.

**Doğrulama** — T0 + T4 + T5. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Saklama politikası ve örnek arşiv

#### HYD-Q01 · Harici adaptör sınavı

**156 / 168 · R7 · P0 · Planlandı · Ürün, dağıtım ve destek**

- **Öncüller** — `HYD-F14-03`, `HYD-S06`
- **Doğrudan açar** — `HYD-Q04`
- **Alan** — CLI, SDK, Data, CI, sürüm ekibi

**Uygulama**

Temiz tüketici projesinde yalnız yayımlanmış paketlerle yeni sivil araç yeteneği ve sanal sensör ekle.

**Kabul deneyi** — Çekirdek diff boş, sürüm uyuşmazlığı açık ret, kötü eklenti yetki kazanamaz. Örnek baştan kurulabilir.

**Doğrulama** — T0 + T4 + T5. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Bağımsız geliştirici günlüğü

#### HYD-Q03 · Kurulum ve geçiş

**157 / 168 · R7 · P0 · Planlandı · Ürün, dağıtım ve destek**

- **Öncüller** — `HYD-Q02`, `HYD-U06`, `HYD-O05`
- **Doğrudan açar** — `HYD-Q04`
- **Alan** — CLI, SDK, Data, CI, sürüm ekibi

**Uygulama**

Windows ve Linux temiz kurulum, ilk açılış, temel demo, sürüm yükseltme, çevrimdışı açma ve kaldırmayı yürüt.

**Kabul deneyi** — Kullanıcı projesi korunur. Yarım güncellemede önceki sürüm ve uyumlu veri geri gelir. GPU yokken tanı ve kayıt açılır.

**Doğrulama** — T0 + T4 + T5. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kurulum matrisi

#### HYD-Q04 · Tedarik ve yayın

**158 / 168 · R7 · P0 · Planlandı · Ürün, dağıtım ve destek**

- **Öncüller** — `HYD-Q03`, `HYD-Q01`
- **Doğrudan açar** — `HYD-F15-01`, `HYD-Q05`
- **Alan** — CLI, SDK, Data, CI, sürüm ekibi

**Uygulama**

Bağımlılık envanteri, lisanslar, kaynak özeti, paket imzası, erişim yetkisi, sürüm notu ve geri çekme kaydı oluştur.

**Kabul deneyi** — Değiştirilmiş paket reddedilir. Önceki istemci ve yeni sunucu için destek matrisi denenir. Dağıtım çıktısı doğrulanmış commit'e bağlıdır.

**Doğrulama** — T0 + T4 + T5. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — SBOM ve sürüm manifesti

#### HYD-F15-01 · Uzun Süreli Kararlılık (Soak), Bellek/GC ve Tick Jitter Performans Paketi

**159 / 168 · R7 · P1 · Planlandı · Sürüm kabulü**

- **Öncüller** — `HYD-F09-04`, `HYD-F10-04`, `HYD-F11-05`, `HYD-F12-03`, `HYD-T05`, `HYD-Q04`, `HYD-Z04`, `HYD-ADT-06`, `HYD-ADT-07`
- **Doğrudan açar** — `HYD-F15-02`
- **Alan** — `tests/Hydronom.Performance.Tests/` (yeni), `docs/architecture/HYDRONOM_ACCEPTANCE_MATRIX.md`.
- **Amaç** — 100.000+ deterministik simülasyon tick'i ve çok dakikalık canlı akış altında bellek sızıntısı, kuyruk taşması, tick overrun oranı ve 3D render kare süresi p50/p95/p99 ölçümlerini doğrulamak.

**Uygulama**

Otomatik soak koşusu, GC/allocated-bytes bütçesi, kuyruk drop=0 (normal yükte) ve overload'da sınırlı drop doğrulaması, p95/p99 gecikme raporu.

**Kabul deneyi** — Bellek artışı sabit platoda kalır (sızıntı yok), 3D render yükü altında Runtime kontrol döngüsü p99 jitter eşiği aşılmaz.

**Doğrulama** — T0 + T4 + T5. `dotnet test tests/Hydronom.Performance.Tests -c Release`.

**Kapanış kanıtı** — Ölçümlü performans ve soak raporu arşivlenmiş.

#### HYD-F15-02 · Sistem Çapında Hata Enjeksiyonu ve Siber/Emniyet Dayanıklılık Kampanyası

**160 / 168 · R7 · P1 · Planlandı · Sürüm kabulü**

- **Öncüller** — `HYD-F15-01`
- **Doğrudan açar** — `HYD-Q05`, `HYD-ADT-08`, `HYD-F15-03`
- **Alan** — `tests/Hydronom.Autonomy.AcceptanceTests/CombinedFaultCampaignTests.cs`.
- **Amaç** — Eşzamanlı arızalar altında (ör. GPS kaybı + itici arızası + Gateway kopması + yetkisiz komut + bozuk LLM çıktısı + 3D render hatası) sistemin tüm güvenlik ve bütünlük garantilerini koruduğunu kanıtlamak.

**Uygulama**

Çoklu bileşik hata senaryoları matrisi ve otomatik olay/denetim doğrulaması.

**Kabul deneyi** — Hiçbir bileşik arıza senaryosunda kontrolsüz itki, yetkisiz komut kabulü, sahte fiziksel provenance veya süreç çökmesi oluşmaz.

**Doğrulama** — T0 + T4 + T5. `dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release`.

**Kapanış kanıtı** — Bileşik arıza kampanyası 100% yeşil.

#### HYD-Q05 · Bağımsız ürün provası

**161 / 168 · R7 · P0 · Planlandı · Ürün, dağıtım ve destek**

- **Öncüller** — `HYD-T05`, `HYD-Q04`, `HYD-Z04`, `HYD-F15-02`
- **Doğrudan açar** — `HYD-ADT-08`, `HYD-F15-03`
- **Alan** — CLI, SDK, Data, CI, sürüm ekibi

**Uygulama**

Temiz makinede yeni kullanıcı proje oluşturur, profil aktarır, görevi çalıştırır, Ops'ta izler, arıza inceler, replay ve video alır.

**Kabul deneyi** — Depo içi geliştirici yolu gerekmez. Beş profilin raporuna sürümden erişilir. Geri alma sonrası altın görev tekrar geçer.

**Doğrulama** — T0 + T4 + T5. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kabul tutanağı ve bilinen kısıtlar

#### HYD-ADT-08 · Closed-Loop Digital Twin Acceptance

**162 / 168 · R7 · P0 · Planlandı · Active Digital Twin**

- **Öncüller** — `HYD-ADT-06`, `HYD-ADT-07`, `HYD-A14`, `HYD-F15-02`, `HYD-Q05`
- **Doğrudan açar** — `HYD-F15-03`, `HYD-X04`
- **Alan** — Autonomy.AcceptanceTests, Architecture, Runtime, Simulation, Data, Security, Studio/Web, CI
- **Amaç** — Closed-Loop Digital Twin Acceptance — mevcut bileşenleri Active Digital Twin ürün kabulüne bağla.

**Uygulama**

Beş ailede gerçek üretim Runtime/Gateway/HydroLink/HydRust Host, uygun fizik ve OFF/Shadow/Predictive SIL kıyası; temiz, bozucu, arıza, yanlış tahmin, gecikme, model/işçi kaybı. Bağımsız hakem, deterministik replay ve ilk sapma. Deney öncesi aile/profil/işlemci bütçesi ve model/binary özeti; p50/p95/p99, en kötü gecikme, kaçan deadline, tepe bellek, enerji, başarı, belirsizlik. R2/R3 regresyonları ve Studio/Web/AI audit. X04/X05 ayrı izinli HIL/saha; gerçek ölçüm, emniyet, yetki ve süre bütçesi olmadan fiziksel etki açık. Yazılım hiçbir X kartına bağımlı olmaz.

**Kabul deneyi** — Beş ailede zorunlu SIL deneyleri; Shadow sıfır etki, predictive nedensellik, fallback, no-truth, tek yazıcı, deadline reddi, replay-no-output. Tüm eşikler/başarısız işler görünür; eski testler yeşil. HIL saha sadece ölçülen sürüm ve koşula ait.

**Doğrulama** — T0 + T1 + T2 + T3 + T4 + T5. Full Release -warnaserror, xUnit/smoke, Rust, Windows/Ubuntu/Web CI, beş aile + soak + hata; UI eşleme. HIL/Field X04/X05 ayrı. Sürüm matrisi, CI ve açık fiziksel rapor.

**Kapanış kanıtı** — Görev kimliği, sabit sürümler, yürütülen test çıkışları, bağımsız hakem/negatif örnek ve ölçüm raporu; ilgili üretim yolu ve commit/CI.

#### HYD-F15-03 · Yazılım Sürüm Kabul Raporu ve Açık Kısıtlar Beyanı

**163 / 168 · R7 · P1 · Planlandı · Sürüm kabulü**

- **Öncüller** — `HYD-F15-02`, `HYD-F14-03`, `HYD-Q05`, `HYD-ADT-08`
- **Doğrudan açar** — `HYD-X05`
- **Alan** — `archive/development/`, `README.md`, `docs/architecture/HYDRONOM_ACCEPTANCE_MATRIX.md`, `.github/workflows/`.
- **Amaç** — Tüm yazılım kabul kapılarının (`HYDRONOM_ACCEPTANCE_MATRIX.md`) kanıtlı CI çıktılarını toplamak, `dotnet`/`cargo`/`npm` bağımlılık güvenlik denetimini çalıştırmak ve fiziksel araç / HIL kabulünün ayrı olduğunu açıkça beyan eden yazılım sürüm paketini yayınlamak.

**Uygulama**

Tam CI koşusu, bağımlılık denetimi (`dotnet list package --vulnerable`, `cargo audit`, `npm audit`), imzalı yazılım sürüm notu ve açık fiziksel sınır beyanı.

**Kabul deneyi** — Kritik/yüksek bilinen bağımlılık açığı 0, tüm yazılım kabul kapıları kanıtlı CI koşu bağlantılarıyla yeşil, fiziksel hazır olma iddiası yok. 163 yazılım kartı için kapsam ve kanıt denetimi yapılır. HIL ayrıca raporlanır.

**Doğrulama** — T0 + T4 + T5. Tam CI matrisi (Windows + Linux .NET, Rust, Web, Acceptance, Performance).

**Kapanış kanıtı** — Yazılım sürüm paketi ve kabul arşivi tamamlanmış.

### HIL • Hedef donanım ve saha

#### HYD-X01 · Hedef uygunluğu

**164 / 168 · HIL · P0 · Dış kabul bekliyor · Hedef donanımda ayrı kabul**

- **Öncüller** — `HYD-H09`, `HYD-L08`, `HYD-F07-04`
- **Doğrudan açar** — `HYD-X02`
- **Alan** — HydRust hedef adaptörü, bağımsız test sorumlusu

**Uygulama**

Seçilen kart, işletim alanı, araç sürümü, çevre birimleri, bellek ve saat bütçesini kaydet. Kart tasarımı kapsam dışı.

**Kabul deneyi** — Çapraz derleme ayrı, gerçek açılış ayrı kanıttır. Hedef bulunmuyorsa engelli kalır. Referans SKU diğer kartları kapsamaz.

**Doğrulama** — TX. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Hedef uyumluluk formu

#### HYD-X02 · Salt okunur ölçüm kabulü

**165 / 168 · HIL · P0 · Dış kabul bekliyor · Hedef donanımda ayrı kabul**

- **Öncüller** — `HYD-X01`
- **Doğrudan açar** — `HYD-X03`
- **Alan** — HydRust hedef adaptörü, bağımsız test sorumlusu

**Uygulama**

İzole tezgâhta gerçek ölçümleri bağımsız referansla karşılaştır. Kaynak, birim, kalibrasyon ve saat eşlemesini kaydet.

**Kabul deneyi** — Hiçbir çıkış yetkisi yok. Eksik ve bozuk ölçüm geçerli görünmez. Gerçek zaman bütçesi hedefte ölçülür.

**Doğrulama** — TX. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Kalibrasyon ve gecikme dağılımı

#### HYD-X03 · Bağımsız emniyet incelemesi

**166 / 168 · HIL · P0 · Dış kabul bekliyor · Hedef donanımda ayrı kabul**

- **Öncüller** — `HYD-X02`, `HYD-S04`
- **Doğrudan açar** — `HYD-X04`
- **Alan** — HydRust hedef adaptörü, bağımsız test sorumlusu

**Uygulama**

Araç başına tehlike, güvenli durum, durdurma, yetki, bağımsız kesme, bağlantı kaybı ve kurtarma gereksinimlerini incelet.

**Kabul deneyi** — Açık kritik tehlike ve onaysız deney planı varken çıkışlı deneye geçilmez. Yazılım testi bağımsız değerlendirme yerine sayılmaz.

**Doğrulama** — TX. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Sorumlu inceleme ve karar kaydı

#### HYD-X04 · Kontrollü HIL

**167 / 168 · HIL · P0 · Dış kabul bekliyor · Hedef donanımda ayrı kabul**

- **Öncüller** — `HYD-X03`, `HYD-ADT-08`
- **Doğrudan açar** — `HYD-X05`
- **Alan** — HydRust hedef adaptörü, bağımsız test sorumlusu

**Uygulama**

Onaylı sınırlar içinde simüle yük ve izole düzenekle sürücü eşlemesi, gerçek geri okuma ve arıza tepkisini ölç. Deneme sürümünü sabitle.

**Kabul deneyi** — Her desteklenen cihaz için bağımsız gözlemle talep ve ölçüm ayrılır. Zaman aşımı ve yeniden başlama onaylı politikayı sağlar.

**Doğrulama** — TX. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Cihaz başına HIL raporu

#### HYD-X05 · Araç bazında saha kararı

**168 / 168 · HIL · P0 · Dış kabul bekliyor · Hedef donanımda ayrı kabul**

- **Öncüller** — `HYD-X04`, `HYD-F15-03`
- **Doğrudan açar** — Dış kabul dosyası
- **Alan** — HydRust hedef adaptörü, bağımsız test sorumlusu

**Uygulama**

Yetkili ekip ve uygun koşullarda ayrı doğrulama dosyası hazırla. SIL ve ölçülen hareket arasındaki farkı belgele. C10 için etkin model kapsamını ayrıca değerlendir.

**Kabul deneyi** — Kabul yalnız test edilen araç, ortam ve sürüm için geçerli. İkinci farklı hedef M08 taşınabilirlik için ayrı koşul. Onay yoksa saha iddiası yok.

**Doğrulama** — TX. Uygun doğrulama paketinde yukarıdaki kabul deneyini otomatikleştir. Olumsuz karşı örneği de çalıştır.

**Kapanış kanıtı** — Araç başına izin ve kısıt dosyası

## 21 • Kaynaklar ve sürüm kaydı

- [Depo ve M kapıları](https://github.com/TunahanDso/Hydronom/blob/9f9ab0509024538491730c0a27e4d9f078dcccab/README.md)
- [K01–K11 tarihsel karar kaydı](https://github.com/TunahanDso/Hydronom/blob/9f9ab0509024538491730c0a27e4d9f078dcccab/archive/development/0020-2026-12-16-cognitive-architecture.md)
- [Bilişsel kapılar](https://github.com/TunahanDso/Hydronom/blob/9f9ab0509024538491730c0a27e4d9f078dcccab/docs/architecture/COGNITION.md)
- [F görevlerinin başlangıç sürümü](https://github.com/TunahanDso/Hydronom/blob/9f9ab0509024538491730c0a27e4d9f078dcccab/docs/architecture/HYDRONOM_ENGINEERING_BACKLOG.md)
- [Önceki yol haritası](https://github.com/TunahanDso/Hydronom/blob/9f9ab0509024538491730c0a27e4d9f078dcccab/docs/architecture/HYDRONOM_MASTER_ROADMAP.md)
- [Kabul matrisi](https://github.com/TunahanDso/Hydronom/blob/9f9ab0509024538491730c0a27e4d9f078dcccab/docs/architecture/HYDRONOM_ACCEPTANCE_MATRIX.md)
- [HydRust](https://github.com/TunahanDso/Hydronom/blob/9f9ab0509024538491730c0a27e4d9f078dcccab/hydrust/README.md) ve [HR/1](https://github.com/TunahanDso/Hydronom/blob/9f9ab0509024538491730c0a27e4d9f078dcccab/hydrust/docs/hr1.md)
- [Runtime giriş noktası](https://github.com/TunahanDso/Hydronom/blob/9f9ab0509024538491730c0a27e4d9f078dcccab/src/Hydronom.Runtime/Program.cs) ve [modül seçimi](https://github.com/TunahanDso/Hydronom/blob/9f9ab0509024538491730c0a27e4d9f078dcccab/src/Hydronom.Runtime/ProgramParts/Program.Modules.cs)

V2.0 yeni kapsamı ve önerilen kabul koşullarını kaydeder. Yeni yazılım uygulandığı anlamına gelmez. Bir sonraki sürümde gerekçe, değişen kartlar, önceki kimlikle ilişki ve etkilenen kabul kapıları kaydedilir. İlk işlem B01’in güncel dalda gerçekten açık olup olmadığını doğrulamaktır.


---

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
