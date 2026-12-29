# 07 — PROMETHEUS araştırma, yenilik ve gelecek sistemler incelemesi

> **Yayın notu (koordinatör):** Bu dosya denetçinin özgün raporudur; içerik değiştirilmedi. Yalnız herkese açık depo için güvenlik ayrıntıları ve yerel çalışma yolları çıkarıldı. İncelenen commit SHA'ları korunmuştur. PROMETHEUS incelemesi, ayrı bir PROMETHEUS botu olmadığı için koordinatör tarafından hazırlanmıştır.

**Bu inceleme, ayrı bir PROMETHEUS botu bulunmadığı için koordinatör (Grok Bot) tarafından hazırlanmıştır.** Başka bir botun çalışması gibi sunulmamıştır.

- **Rol:** PROMETHEUS — araştırma, yenilik ve gelecek sistemler (görev belgesi Bölüm 13)
- **Depo:** [TunahanDso/Hydronom](https://github.com/TunahanDso/Hydronom)
- **İncelenen main:** `44c663533402305c7f611c56434aad2d34491bf5`
- **Kaydedilen dal uçları:** `development/operation-blue-horizon` inceleme sırasında `d1f5899fb7fe09bdae695431194de557df9b1adf`; `development/system-integrity-p07` `b34d100593a2a4426144cb5c77c9fac0241d3734`. Bu dalların içeriği bu araştırma incelemesinde satır satır denetlenmedi. Dalda düzeltilmiş bir sorun, main'de düzelmiş sayılmadı.
- **Yetki:** Salt okunur. Klon yok. Depo içeriği dış servise yüklenmedi. Kod, commit, PR veya yorum yok.
- **Test:** Bu rolde test çalıştırılmadı. Depodaki kampanya sayıları, depo belgelerinden ve kardeş denetimlerin kaydettiği sonuçlardan ayrı tutuldu; bağımsız yeniden koşu değildir.
- **Çapraz denetim:** PROMETHEUS + tüm botlar çapraz denetimi koordinatör tarafından sonra yapılacak. Burada çapraz doğrulama yapıldığı iddia edilmez.

## Çalışma planı ve yapılanlar

1. Görev belgesi, koordinasyon protokolü, repo anlık görüntüsü ve önceki genel analiz okundu.
2. main ağacı, devreye alma belgeleri, Intelligence Lab belgeleri ve Self-Discovery ile ilgili sınıflar okundu.
3. Sınıfların üretim çağrısına girip girmediği GitHub kod aramasıyla kontrol edildi.
4. Platformlar resmi belge, depo README ve lisans dosyalarından karşılaştırıldı.
5. Akademik kaynaklar doi.org, arXiv ve gerektiğinde Crossref/Semantic Scholar ile doğrulandı.

---

## 1. Uluslararası teknoloji karşılaştırması

Hydronom bugün bir SIL araştırma prototipidir. Aşağıdaki platformların çoğu yıllardır donanım, sürücü veya yarışma ortamı taşır. Hydronom'un bunları yeniden yazması küçük bir üniversite ekibi için doğru öncelik değildir. Karşılaştırma, neyin alınabileceğini ayırmak içindir.

| Platform | Temel kullanım | Mimari | Avantaj | Sınırlama | Fizik | Donanım | Otonomi | Çoklu araç | Dijital ikiz | Öğrenme | Lisans | Hydronom'a fikir |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| ROS 2 | Robot yazılım ara katmanı | Düğüm, konu, servis, eylem; DDS | Sürücü ve araç ekosistemi | Tek başına otonomi veya fizik değildir | Yok | Çok geniş sürücü ekosistemi | Üstüne kurulur | Çok düğümlü | Dış araçlarla | Dış kütüphanelerle | Apache-2.0 (rcl) | İleride köprü; çekirdeği ROS'a taşımak şart değil |
| ArduPilot | Uçuş ve araç otopilotu | Araç firmware + yer istasyonu | Copter, Plane, Rover, Sub; SITL | GPL; üst seviye araştırma katmanı değil | SITL | Geniş kart ve araç desteği | Olgun görev ve failsafe | Çoklu araç yer istasyonuyla | SITL | Sınırlı, dış | GPLv3 | Alt seviye kontrol ve failsafe için aday; kod kopyalanmamalı |
| PX4 | Otopilot | Uçuş yığını + middleware | BSD; Gazebo, JSBSim, HITL | Rover ve denizaltı desteği deneysel olarak belgelenmiş | SITL/Gazebo/JSBSim | Pixhawk sınıfı | Olgun uçuş kipleri | Çoklu araç simülasyonu belgeli | SITL | Dış | BSD-3-Clause | Demirağ ve quadrotor için alt seviye aday |
| Gazebo | Robot simülasyonu | Sunucu, eklenti, SDF | ROS 2 entegrasyonu, sensörler | Deniz fiziği eklentiye bağlı | Çoklu fizik motoru seçenekleri | Simülasyon | Dış | Evet | Sahne ikizi | Eklenti | Apache-2.0 | Bağımsız karşılaştırma simülatörü |
| Webots | Genel robot simülasyonu | Sahne + denetleyici | Kurulumu görece kolay, eğitim | Deniz hidrodinamiği birincil hedef değil | ODE tabanlı | Simülasyon | Denetleyici | Evet | Sahne | Denetleyici API | Apache-2.0 | Eğitim ve kara robotu karşılaştırması |
| Isaac Sim | AI robot simülasyonu | Omniverse, PhysX | Sensör, alan rastgeleleştirme, RL | GPU ve NVIDIA bağımlılığı; lisans katmanlı | PhysX | Simülasyon | Politika örnekleri | Çoklu robot | Sahne / sentetik veri | RL ve domain randomization | Depo Apache-2.0; Omniverse bileşenleri ayrı | İleri aşama; bugün gerekli değil |
| Isaac ROS | Jetson üzerinde hızlandırılmış ROS 2 | ROS 2 paketleri, NITROS | Algı hızlandırma | NVIDIA donanımı | Yok | Jetson | Algı paketleri | ROS 2 üzerinden | Isaac Sim ile | DNN çıkarımı | NVIDIA Isaac ROS lisansı | Kamera/Jetson gelirse algı için; şimdi değil |
| MOOS-IvP | Deniz aracı otonomisi | MOOS + IvP davranış hakemliği | Deniz görevlerinde olgun | GPL ailesi | Dış simülasyon | Deniz araçları | Davranış tabanlı | Çoklu araç pratikleri | Sınırlı | Dış | GPLv3/LGPLv3 ve ticari seçenek | Davranış hakemliği ve görev katmanı karşılaştırması |
| DUNE | İnsansız sistem yazılımı | Taşınabilir C++ çalışma ortamı | Gömülü taşınabilirlik | Çift lisans | Dış | Gömülü hedefler | Navigasyon ve kontrol | LSTS zinciri | Dış | Dış | Ticari veya değiştirilmiş EUPL | Gömülü sınır için karşılaştırma; lisans dikkat |
| Neptus | Komuta kontrol | Java yer istasyonu | Görev planı ve izleme | Çift lisans | Yok | Operatör tarafı | Görev yönetimi | Evet | İzleme | Yok | Ticari veya değiştirilmiş EUPL | Studio/Web Ops için operatör akışı karşılaştırması |
| OpenCPN | Harita ve seyir | Masaüstü chartplotter | Deniz haritası, GPS | Otonomi çekirdeği değil | Yok | GPS/NMEA | Seyir yardımı | Sınırlı | Yok | Yok | GPL-2.0 | Saha gösterimi için harita; çekirdek değil |
| VRX | Su üstü yarışma simülasyonu | Gazebo + ROS, WAM-V | RobotX görevleri | Gazebo Classic'ten yeni Gazebo'ya geçiş notu var | Gazebo | Simülasyon | Yarışmacı geliştirir | Yarışma ortamı | Sahne | Dış | Apache-2.0 | Mavera için ortak senaryo zemini |
| UUV Simulator | Su altı simülasyonu | Gazebo/ROS eklentileri | Fossen denklemleri, itici modeli | Depo arşivlenmiş | Gazebo + hidrodinamik | Simülasyon | ROS uygulamaları | Çoklu robot | Sahne | Dış | Apache-2.0 | Derun karşılaştırması; bakım durumu nedeniyle dikkat |
| Stonefish | Deniz robotu simülasyonu | C++ kütüphane, Bullet tabanlı | Geometriye dayalı hidrodinamik, su altı görüntü | GPL-3.0; Linux, GPU | Deniz fiziği odaklı | Simülasyon | Dış | ROS ile | Görsel sahne | Araştırma kullanımı | GPL-3.0 | Mavera/Derun bağımsız fizik karşılaştırması |
| Project Chrono | Çoklu fizik | C++ çoklu cisim | Araç, palet, zemin | Deniz birincil hedef değil | Çoklu cisim, zemin | Simülasyon | Dış | Evet | Sahne | Dış | BSD-3-Clause | ARAZİ zemin etkileşimi karşılaştırması |
| MuJoCo | Temaslı dinamik | mjModel / mjData | Hızlı temas, MJX/Warp | Deniz hidrodinamiği değil | Temas ve eklem | Simülasyon | Model tabanlı kontrol araştırması | Çoklu model | Sahne | RL araştırması | Apache-2.0 | Kontrol ve temas deneyi; deniz yerine geçmez |
| FlightGear | Uçuş simülatörü | Görsel uçuş ortamı | Olgun uçuş görselleştirme | Araç otonomi platformu değil | JSBSim ile kullanılabilir | Simülasyon | Dış | Sınırlı | Görsel | Dış | GPL-2.0 | Demirağ görsel karşılaştırma; çekirdek değil |
| JSBSim | Uçuş dinamiği | C++ FDM, konsol veya entegrasyon | Doğrulanmış uçuş dinamiği geleneği | Deniz/kara değil | Uçuş dinamiği | Simülasyon | Dış kontrol | Sınırlı | FDM | Dış | LGPL-2.1 | Demirağ için bağımsız uçuş dinamiği karşılaştırması |

**Karşılaştırmadan çıkan sonuç.** Hydronom'un ayırt edici olabileceği yer, alt seviye otopilot veya genel fizik motoru değildir. Ayırt edici aday, beş sivil aile için ortak sözleşme, kanıt etiketli devreye alma ve öğrenilen modelin gölgede tutulup geri alınabilmesidir. Bu aday henüz üretim zincirinde kapanmış değildir.

---

## 2. Akademik literatür incelemesi

Ayrıntılı kayıtlar [17_BIBLIOGRAPHY.md](17_BIBLIOGRAPHY.md) içindedir. 45 akademik kayıt doğrulandı. Çoğu yalnız bibliyografik kayıttır; özet okunanlar ayrıca işaretlidir. Tam metin okunmuş gibi sunulmaz.

| Alan | Literatürün söylediği | Hydronom için anlamı |
|---|---|---|
| Durum kestirimi | Kalman tipi özyinelemeli kestirim, model ve gürültü varsayımı ister (B01). Lie grubu gösterimi yönelim için standartlaşmıştır (B43). | Ölçüm birleştirme, kovaryanslı kestirim değildir. Yeni bir filtre icat etmek gerekmez. |
| Sistem kimliklendirme | Kapalı çevrim veri yanlılık üretebilir (B04). Deniz araçlarında kimliklendirme çalışılmıştır (B03, B15, B27). Çekirdek ve düzenlileştirme yöntemleri vardır (B16). | Pasif görev kaydı, açık uyarımlı deneyle aynı şey değildir. |
| Tanımlanabilirlik | Kütle ile itki ölçeği, bağımsız referans yoksa ayrılamayabilir. Eylemsizlik fiziksel kısıt ister (B41). | Kodda IdentifiabilityAnalyzer bu sınırı yazıyor; üretim döngüsüne bağlı değil. |
| Öz-modelleme | Robotun kendi modelini eylem-duyu verisinden kurması 2006'da yayımlanmıştır (B07). Hasara uyum 2015'te gösterilmiştir (B17). | "Kendi dijital ikizini kurma" fikri tek başına özgün değildir. |
| Öz-kalibrasyon | Görsel-ataletsel dışsal kalibrasyon ve IMU dizisi kalibrasyonu çalışılmıştır (B10, B38). | Montaj yönü, cihaz kimliğinden ayrıdır. Kullanıcı bilgisi bazı durumlarda gerekir. |
| Fizik bilgili öğrenme | PINN ileri/ters problem için vardır (B28), fakat biraz daha karmaşık fizikte başarısız olabilir (B33). SINDy seyrek denklem seçer (B18). Neural ODE sürekli derinlik modelidir (B26). | Bunlar ilk ürün hedefi değildir. |
| Sim-to-real | Görüntü ve dinamik rastgeleleştirme gerçeklik farkını azaltmayı hedefler (B22, B25). | Simülasyonda çok koşu, gerçek dünya doğruluğu değildir. |
| Güvenli öğrenme | Öğrenmeli MPC ve güvenli öğrenme, kısıt ve geri dönüş ister (B34, B39). RL robotikte örnek ve güvenlik maliyeti taşır (B14). | Öğrenme aktüatör yetkisini tek başına almamalıdır. |
| Sürekli öğrenme | Ardışık öğrenmede unutma bilinen sorundur (B21, B31). | Önce model sürümü, gölge ve geri alma gerekir. |
| Arıza | Artık tabanlı tespit klasiktir (B02). İtici arızasında tahsis çalışılmıştır (B08). | Arıza ile dinamik değişim ayrılmadan "öğrenme" yapılmamalıdır. |
| Dijital ikiz | Tanımlar ve roller çeşitlidir (B20, B24, B32). | İkiz, ölçümle güncellenmiyorsa sunum katmanı olabilir. |
| Filo | Görev tahsisi sınıflandırılmıştır (B05, B42). İşbirlikçi algı başka bakışın faydasını ölçer (B40). | Ortak görev, bir gözlemin diğer aracın kararını değiştirmesiyle kanıtlanır. |
| Uzun süreli otonomi | Dinamik deniz ortamında uzun süreli AUV otonomisi ayrı problemdir (B37). | Kısa SIL penceresi uzun görev kabulü değildir. |
| Belirsizlik | GP ve topluluk yöntemleri belirsizlik verir (B06, B44). | Sabit belirsizlik, kalibre edilmiş aralık değildir. |

---

## 3. Hydronom özgünlük değerlendirmesi

### Kodda görülen durum

Self-Discovery'nin yazılım parçaları main'de vardır, fakat üretim zinciri kapalı değildir.

- `PassiveDeviceDiscoveryService` pasif keşfi, yazma izni vermeden ve port adını kalıcı kimlik yapmadan tanımlar (`src/Hydronom.Runtime/Commissioning/PassiveDeviceDiscovery.cs`, yaklaşık 49–56). Kod araması bu sınıfı tanım dosyası ve `AutonomousCommissioningAc02To07Tests.cs` dışında göstermedi.
- `HardwareInventoryService` PWM kanalını motor kanıtı saymaz ve yanıtsızlığı yokluk saymaz (`HardwareInventoryService.cs`, yaklaşık 23–28). Arama, bunu da test dışında üretim çağrısında göstermedi.
- `ClosedLoopLearningOrchestrator` ACK'yi hareket kanıtı saymama kuralını yazar (`ClosedLoopLearningOrchestrator.cs`, yaklaşık 43–48 ve 135). Arama, sınıfı kabul testlerinde buldu.
- `DynamicsSystemIdentifier` gözlemden parametre kestirir ve kötü koşulda nominal modele döner (`DynamicsSystemIdentifier.cs`, yaklaşık 145–162 ve 459). Arama, üretim Runtime parçalarında değil, kabul testlerinde kullanım gösterdi.
- Gateway devreye alma deposu Studio ve Web Ops tarafından okunur. `POST /api/v1/commissioning/session` vardır. Kod araması `commissioning/session` ifadesini yalnız Gateway uç dosyasında buldu. Runtime'ın bu depoyu doldurduğu doğrulanmadı. Başlangıç durumu "Idle — awaiting live passive discovery or Runtime commissioning session" metnidir (`GatewayCommissioningService.cs`, yaklaşık 96–98).
- Öğrenilmiş model Runtime'a yapılandırma ile girebilir: `ActiveDigitalTwin:LearnedModel:Enabled` varsayılan kapalıdır (`Program.SilReserve.cs`, yaklaşık 96). Kimlik uyuşmazlığı reddedilir (yaklaşık 108–114). Bu, çevrimiçi kimliklendirmenin kendiliğinden çalıştığı anlamına gelmez.
- AC-20 kabul testleri ayrı Runtime ve hydrust-host süreçleri başlatır (`AutonomousCommissioningAc15To20AcceptanceTests.cs`). Bu, test koşucusunun kurduğu SIL zinciridir; kullanıcının Studio'dan başlattığı devreye alma ürün yolu değildir.
- `docs/architecture/roadmap-v2/AUTONOMOUS_COMMISSIONING.md` V2.2 için 192 görev tanımlar ve yeni kartların kapatılmadığını kendisi yazar. Belgedeki "planned" durumu, kodda sınıf bulunmasıyla çelişmez: sınıf vardır, kart kabulü ayrıdır.

### Özgün olabilecek yönler

1. **Kanıt etiketli devreye alma.** Cihaz bildirimi, ölçüm, kestirim ve bilinmeyeni ayırmak; bilinmeyeni sıfırla doldurmamak. Bu, iyi bir mühendislik sözleşmesidir. Tek başına yeni bilim değildir, ama ürün güvenilirliği için değerlidir.
2. **Çok aileli, sivil ve geri alınabilir model terfisi.** Beş aile için aynı deney protokolü, gölge model ve geri alma. Özgünlük, bu protokolün saklı görevde fayda göstermesine bağlıdır.
3. **Öğrenme maliyetini görev enerjisinden ayırmak.** Intelligence Lab bunu raporlama kuralı olarak yazıyor. Bilimsel katkı, maliyet dahil edildiğinde faydanın kalıp kalmadığıdır.
4. **HydRust'ın yerel veto yetkisi.** Deney isteğinin yerel kabul veya veto ile ayrılması, güvenli deney tasarımı için doğru yöndür. Donanım adaptörü yoktur.

### Literatürde zaten çözülmüş veya çalışılmış olanlar

- Öz-modelleme ve hasara uyum (B07, B17).
- Deniz aracı parametre kimliklendirme (B03, B15, B27).
- Kalman ve görsel-ataletsel kestirim (B01, B23).
- Çok robotlu görev tahsisi (B05, B42).
- Dijital ikiz kavramı (B20, B24, B32).
- Alan rastgeleleştirme (B22, B25).

### Makaleye dönüşebilecek konular

1. Kanıt etiketli, aile bazlı devreye alma protokolü: pasif kayıt, uyarım, tanımlanabilirlik ve saklı doğrulama.
2. Öğrenme maliyetinin dahil edildiği görev faydası: tahmin hatası düşüşü ile görev başarısının ayrılması.
3. Kapalı çevrim görev kaydından kimliklendirmenin yanlılığı, açık uyarımlı deneyle karşılaştırma.
4. Simülasyon gerçeği ile kestirim ayrımının öğrenme sonucuna etkisi. Bu, ancak truth sızıntısı kapandıktan sonra temiz bir deney olur.

### Bilimsel katkıyı kanıtlayabilecek deneyler

- Aynı saklı görevde sabit, pasif ve aktif kol; eşit bütçe; öğrenme enerjisi dahil.
- Tek gizli fizik parametresi değişince zincirin gözlem → deney seçimi → model farkı → saklı tahmin olarak izlenmesi.
- Öğrenme dondurulmuş tekrar.
- Başarısız koşuların paydada kalması.
- En az bir ailede, sonra ayrı ailede tekrar. Bir aile sonucu diğerine aktarılmaz.

### Yüksek lisans ve doktora

- **Yüksek lisans:** Mavera için gri kutu kimliklendirme, tanımlanabilirlik ve saklı tahmin. Deney tasarımı ve kapalı çevrim yanlılığı.
- **Yüksek lisans:** Pasif kalibrasyon ve sensör sapması ile dinamik değişimin ayrılması.
- **Doktora:** Çok aileli, maliyet bilinçli ve güvenli deney seçimi; ancak tek ailede fayda gösterildikten sonra.
- **Doktora değil, mühendislik:** ROS köprüsü, otopilot entegrasyonu, lisans, komut zinciri.

### Ticari farklılaşma

Şimdilik düşük. Lisans yok, donanım yok, operatör komut zinciri tamam değil. Farklılaşma adayı, sivil araç için izlenebilir devreye alma ve model geri alma olabilir. Bu, saha verisi olmadan satış iddiası değildir.

### Kendimiz geliştirmek yerine alınabilecekler

| İhtiyaç | Öneri |
|---|---|
| Alt seviye uçuş kontrolü | PX4 veya ArduPilot; Hydronom üst seviye kalsın |
| Deniz fiziği karşılaştırması | Stonefish veya VRX/Gazebo; kendi motoru tek doğruluk kaynağı olmasın |
| Kara zemin karşılaştırması | Project Chrono |
| Uçuş dinamiği karşılaştırması | JSBSim |
| Sürücü ekosistemi | ROS 2 köprüsü, çekirdeği değiştirmeden |
| Harita gösterimi | OpenCPN, ayrı araç |
| Görev tahsisi | Gerkey taksonomisine göre mevcut yöntem; yeni çözücü yazmamak |

GPL lisanslı kod, Hydronom'a kopyalanmadan önce lisans kararı ister. Kökte `LICENSE` yoktur.

---

## 4. En yüksek potansiyelli 15 Ar-Ge önerisi

Her öneri: problem, neden, uygulama, doğrulama, alternatif, yük.

### P-R01. Devreye alma zincirini tek SIL yolunda kapat
- **Problem:** Keşif, envanter, kimliklendirme ve Gateway ekranı ayrı duruyor.
- **Neden:** Sınıf varlığı, kullanıcının çalıştırabildiği özellik değildir.
- **Uygulama:** Mavera SIL'de Runtime oturumu Gateway `/api/v1/commissioning/session` deposuna yazsın. Studio yalnız bu kaydı göstersin.
- **Doğrulama:** Studio'da görünen cihaz ve parametre, Runtime oturum kaydıyla aynı kimlikte olsun. Elle ingest olmadan dolsun.
- **Alternatif:** Gateway deposunu ürün kapsamından çıkarıp yalnız test raporu olarak bırakmak.
- **Yük:** M

### P-R02. Öğrenilmiş modeli yapılandırmadan, kayıtlı terfi kararına bağla
- **Problem:** Model, `ActiveDigitalTwin:LearnedModel` yapılandırmasıyla giriyor.
- **Neden:** Sonraki görevde kullanım, elle verilen parametreyle karışır.
- **Uygulama:** Terfi kararı, model özeti ve araç kimliği arşivden okunsun. Uyuşmazlık reddedilsin.
- **Doğrulama:** Yanlış araç kimliği reddedilsin; doğru terfi saklı görevde izlensin.
- **Alternatif:** Öğrenilmiş modeli yalnız çevrimdışı raporda tutmak.
- **Yük:** M

### P-R03. Mavera gri kutu kimliklendirme deneyi
- **Problem:** Parametre kestiriminin görev faydası gösterilmedi.
- **Neden:** Tahmin hatası düşüşü görev başarısı değildir.
- **Uygulama:** Surge ve yaw için kütle/sürükleme, uyarım yeterliyse kestirilsin. Bağımsız referans yoksa kütle ile itki ölçeği ayrı yayımlanmasın.
- **Doğrulama:** Saklı yörünge RMSE ve görev tamamlanması ayrı raporlansın.
- **Alternatif:** Yalnız nominal profil.
- **Yük:** M

### P-R04. Kapalı çevrim yanlılığı deneyi
- **Problem:** Görev içi kayıt kapalı çevrimdir.
- **Neden:** Pasif öğrenme, kontrolcünün ürettiği veriyi bitki sanabilir.
- **Uygulama:** Aynı bitkide görev kaydı ve açık uyarımlı deney ayrı kestirilsin.
- **Doğrulama:** İki kestirim farkı ve güven aralığı raporlansın.
- **Alternatif:** Pasif kolu yalnız izleme olarak etiketlemek.
- **Yük:** S

### P-R05. Tanımlanabilirlik kapısını kullanıcıya göster
- **Problem:** Ayrılamayan parametre tek sayı gibi görünebilir.
- **Neden:** Yanlış kesinlik, yanlış model terfisi üretir.
- **Uygulama:** IdentifiabilityAnalyzer sonucunu devreye alma ekranına bağla; tekil olmayan parametre aralık olarak kalsın.
- **Doğrulama:** Kasıtlı ölçek belirsizliğinde tek değer yayımlanmasın.
- **Alternatif:** Raporu yalnız test çıktısında tutmak.
- **Yük:** S

### P-R06. Pasif kalibrasyonu kayıtlı örneğe uygula
- **Problem:** Kalibrasyon sınıfı var, host akışına bağlı değil.
- **Neden:** Hareketli pencereyi statik bias sanmak yanlış kalibrasyon üretir.
- **Uygulama:** Hareketsiz pencere, saat sıçraması ve referanssız yönelim ayrı sonuç versin.
- **Doğrulama:** Bilinen bias enjekte edilince rapor doğru işareti versin; hareketli pencerede bias yazılmasın.
- **Alternatif:** Kalibrasyonu laboratuvar komutu olarak bırakmak.
- **Yük:** S

### P-R07. Değişiklik ile sensör sapmasını ayır
- **Problem:** Model hatası hem dinamik değişim hem sensör bias olabilir.
- **Neden:** Yanlış neden, yanlış öğrenme veya yanlış arıza kararı üretir.
- **Uygulama:** Artık, komut, ölçüm sağlığı ve bağımsız referans birlikte kullanılsın.
- **Doğrulama:** Yalnız bias ve yalnız kütle değişimi ayrı sınıflansın.
- **Alternatif:** İkisini de "model bozuldu" diye işaretleyip insan incelemesine bırakmak.
- **Yük:** M

### P-R08. Bağımsız fizik karşılaştırması
- **Problem:** Kendi simülasyonu kendi doğrusunu üretir.
- **Neden:** Çok koşu, fiziksel doğruluk değildir.
- **Uygulama:** Mavera ve Derun için Stonefish veya VRX; Demirağ için JSBSim; ARAZİ için Chrono. Aynı açık çevrim komut.
- **Doğrulama:** Hız, dönüş ve enerji farkı raporlansın. Gerçek araç doğrulaması diye yazılmasın.
- **Alternatif:** Analitik basamak yanıtı.
- **Yük:** M

### P-R09. Aile görev kabulünü araştırma öncesi taban yap
- **Problem:** Bazı aileler görevi tamamlamıyor.
- **Neden:** Tamamlanmayan görevde öğrenme faydası ölçülemez.
- **Uygulama:** Önce Mavera görev kabulü. Diğer aileler ayrı.
- **Doğrulama:** Tamamlanma, durma nedeni ve enerji birlikte.
- **Alternatif:** Yalnız kısa pencere tahmini.
- **Yük:** M

### P-R10. Enerji geri ödeme deneyi
- **Problem:** Öğrenme ek enerji harcar.
- **Neden:** Ek maliyet geri kazanılmazsa öğrenme görev açısından zararlıdır.
- **Uygulama:** Öğrenme enerjisi toplam maliyete eklensin. Kaç görev sonra geri ödendiği hesaplansın.
- **Doğrulama:** Geri ödeme yoksa "fayda yok" yazılsın.
- **Alternatif:** Yalnız tahmin hatası raporu, fayda iddiası olmadan.
- **Yük:** S

### P-R11. Model sürümü, gölge ve geri alma
- **Problem:** Yeni model eski koşulu bozabilir.
- **Neden:** Sürekli güncelleme unutma ve sessiz bozulma üretir.
- **Uygulama:** Aday model gölgede kalsın; terfi saklı doğrulama istesin; geri alma önceki özeti geri getirsin.
- **Doğrulama:** Bozuk aday terfi edilmesin; geri alma sonrası davranış önceki modelle aynı olsun.
- **Alternatif:** Modeli hiç terfi etmemek.
- **Yük:** M

### P-R12. Üst seviye otonomi ile alt seviye otopilot sınırı
- **Problem:** HydRust donanım adaptörü yok; otopilot yeniden yazılırsa ekip dağılır.
- **Neden:** PX4 ve ArduPilot alt seviye kontrol, failsafe ve kart desteğinde olgundur.
- **Uygulama:** Hydrocard öncesi karar: HydRust yerel güvenlik katmanı mı, tam otopilot mu?
- **Doğrulama:** Karar belgesi; bir hedef kart ve bir arayüz.
- **Alternatif:** Yalnız HydRust, ama donanım kabulü ayrı ve daha uzun.
- **Yük:** S karar, L uygulama

### P-R13. ROS 2 köprüsü, çekirdek değişimi değil
- **Problem:** Sürücü ve simülatör ekosistemi ROS 2 etrafındadır.
- **Neden:** Her sürücüyü yeniden yazmak araştırma kapasitesini yer.
- **Uygulama:** Salt okunur telemetri köprüsü. Komut yetkisi ayrı kapıda kalsın.
- **Doğrulama:** Köprü hareket yetkisi üretmesin; zaman damgası korunsun.
- **Alternatif:** Köprüyü ertelemek.
- **Yük:** M

### P-R14. Lisans ve yeniden kullanım sınırı
- **Problem:** Kökte lisans yok.
- **Neden:** Açık kaynak almak ve vermek lisanssız belirsizdir.
- **Uygulama:** Lisans seçilsin. GPL bağımlılık kopyalanmasın.
- **Doğrulama:** Kökte LICENSE ve üçüncü taraf listesi.
- **Alternatif:** Depoyu kapalı tutmak; bu da açıkça yazılmalı.
- **Yük:** XS

### P-R15. Tek aile yayın deneyi
- **Problem:** Beş aile ve 192 görev, yayın için fazla geniştir.
- **Neden:** Bilimsel katkı, dar ve tekrarlı deneyle gösterilir.
- **Uygulama:** Mavera SIL protokolünü dondur; eşleşmiş tohum; başarısızlıkları sakla.
- **Doğrulama:** Önceden yazılmış eşik; sonuçtan sonra eşik değişmesin.
- **Alternatif:** Yalnız teknik rapor.
- **Yük:** M

---

## 5. Teknoloji yol haritası

Ayrıntı [12_RESEARCH_ROADMAP.md](12_RESEARCH_ROADMAP.md) içindedir.

| Ufuk | Hedef |
|---|---|
| 3 ay | Komut ve güvenlik boşlukları diğer denetimlerin önceliğidir. Araştırma tarafında Mavera görev tabanı, lisans, devreye alma zincirinin tek SIL yolu. Yeni öğrenici yok. |
| 6 ay | Mavera kimliklendirme, tanımlanabilirlik, kapalı çevrim yanlılığı, enerji geri ödeme. Bağımsız fizik karşılaştırması. |
| 12 ay | İkinci aile ayrı protokolle. Gölge terfi ve geri alma. Bir bağımsız simülatör karşılaştırması. HIL ancak yazılım zinciri kapandıktan sonra. |
| 24 ay | Kontrollü fiziksel ölçüm, tek araç. Çok araç ancak tek araç kanıtından sonra. PINN, Neural ODE, JEPA ve RL ancak taban çizgisi yetersizse. |

---

## 6. Akademik yayın adayları

| Aday | Tür | Önkoşul | Şimdiki durum |
|---|---|---|---|
| Kanıt etiketli Mavera devreye alma protokolü | Konferans veya yüksek lisans tezi | Zincirin Runtime'dan ekrana bağlanması; saklı doğrulama | Protokol belgesi var; ürün zinciri kapalı değil |
| Öğrenme maliyeti dahil görev faydası | Deney makalesi | Tamamlanan görevler; eşleşmiş tohum; maliyet muhasebesi | Depo belgeleri önceki 450 koşuda 0 tamamlanma bildiriyor; bu inceleme kampanyayı yeniden koşmadı |
| Kapalı çevrim ve açık uyarım kimliklendirmesi | Yöntem karşılaştırması | Aynı bitki, iki veri rejimi | Yapılmadı |
| Aileler arası aktarımın reddi | Kısa deney | İki ailede ayrı saklı test | Yapılmadı |

Depodaki `docs/architecture/Hydronom-Makale.tex` öğretim amaçlı bir metindir. Özeti, sayısal örneklerin öğretim için kurulduğunu ve çalışmanın saha performans raporu olmadığını söyler. Yayın adayı olarak deney makalesi yerine geçmez.

---

## 7. Self-Discovery araştırma programı

### Bugün uygulanabilir

- Profil dosyasından araç ailesi, kütle ve sensör listesini okumak.
- Pasif keşif kurallarını sanal uçlarda sınamak: yazma yok, port adı kimlik değil, seri numarasız ikiz kart belirsiz.
- PWM kanalını motor kanıtı saymamak.
- Tanımlanabilirlik raporunu çevrimdışı üretmek.
- Öğrenilmiş modeli gölgede tutmak ve kimlik uyuşmazlığında reddetmek.

### Araştırma gerektiren

- Gerçek USB/UART/CAN keşfi.
- Montaj yönünün otomatik bulunması.
- Kapalı çevrim veriden yanlılıksız kimliklendirme.
- Sensör sapması ile dinamik değişimin ayrılması.
- Öğrenmenin görev faydası ve enerji geri ödemesi.
- Aileler arası aktarım.

### Matematiksel sınırlar

- Kapalı çevrimde giriş ile bozucu etki ilişkili olabilir; açık çevrim kimliklendirme varsayımı bozulur (B04).
- Kütle ve itki ölçeği, bağımsız kuvvet veya kütle referansı yoksa birlikte ölçeklenebilir.
- Uyarım yoksa sürükleme ve eylemsizlik gürültüden ayrılamaz. Kodda persistence-of-excitation koruması bu sınırı tanır.
- Su altında GPS yoksa konum, hız ölçeri veya dış konum referansı olmadan sürüklenir.
- Montaj dönüşümü, cihaz kimliğinden çıkmaz.

### Sensör gereksinimleri

- Mavera: konum ve hız için GNSS veya eşdeğer; yönelim için IMU; mümkünse akıntıyı ayıracak referans.
- Derun: derinlik, IMU; yatay hız için DVL veya eşdeğer. GPS yok.
- ARAZİ: tekerlek ölçümü ve bağımsız gövde hareketi; kayma için ikisi birden.
- Demirağ: IMU, irtifa veya basınç; rejim ayrımı.
- Yelkin: görünür rüzgâr, yönelim, hız; gerçek rüzgâr ile görünür rüzgâr ayrımı.

### Donanım gereksinimleri

- Bugün yok. İlk referans düzenek belgede PC ve STM32H7 olarak önerilmiş; seçilmiş ve kabul edilmiş değildir.
- HydRust host sanal çıkıştadır. Host testi gömülü doğrulama değildir.

### Hesaplama maliyeti

- Parametrik kimliklendirme ve ridge, Intelligence Lab ölçümünde milisaniye mertebesindedir; bu sentetik laboratuvar ölçümüdür, gömülü süre değildir.
- GP maliyeti veri ile büyür (B06).
- Neural ODE, PINN ve JEPA, küçük ekip için hesap ve veri maliyeti yüksek, beklenen yakın faydası düşüktür.

### Genellenebilirlik

- Bir ailede kimliklenen parametre başka aileye taşınmaz.
- Bir yük, zemin veya akıntı koşulu başka koşula taşınmaz.
- Simülasyonda bulunan katsayı gerçek araç katsayısı değildir.

---

## 8. Gereksiz yeniden geliştirmeyi azaltma

1. Alt seviye otopilotu yeniden yazma. PX4 veya ArduPilot ile sınırı kararlaştır.
2. Genel fizik motorunu tek doğruluk kaynağı yapma. Bağımsız simülatörle karşılaştır.
3. JEPA, PINN, Neural ODE ve RL'yi ürün yoluna ekleme. Önce parametrik kimliklendirme.
4. İkinci arşiv biçimi ve ikinci devreye alma sözleşmesi üretme. Mevcut HR/2, VehicleProfile ve arşiv ile karşılaştır.
5. Beş aileyi aynı anda derinleştirme. Mavera ile başla.
6. Filo öğrenmesi, tek araç öğrenmesi fayda göstermeden başlamasın.
7. Studio görselleştirmesini fizik doğruluğu sanma.

---

## Korunması gereken iyi kararlar

- Bilinmeyeni sıfırla doldurmama ve PWM'i motor kanıtı saymama kuralları.
- ACK'yi hareket kanıtı saymama.
- Öğrenilmiş modelin araç kimliği ve özet ile bağlanması.
- AI'nin hareket yetkisi yazmaması.
- Shadow kipinin kararı değiştirmemesi.
- Ailelerin ayrı değerlendirilmesi.
- Öğrenme maliyeti ile görev enerjisinin ayrılması.
- Katman bağımlılıklarının testle kilitlenmesi.

---

## Bölüm 20 ile ilgili cevaplar

| Soru | Cevap |
|---|---|
| 7. Öğrenme fayda sağlıyor mu? | Bu rol kampanyayı yeniden koşmadı. Depo ve kardeş denetim kayıtları, tahmin hatası değişimi ile görev faydasının ayrılmadığını ve enerji geri ödemesinin gösterilmediğini bildiriyor. Fayda kanıtlanmış değildir. |
| 8. Yeni araç otomatik tanınır mı? | Hayır. Keşif sınıfları ve testleri var; host taraması ve Runtime'dan Gateway'e canlı oturum doğrulanmadı. |
| 9. Sensörler otomatik kalibre edilir mi? | Hayır. Pasif kalibrasyon sınıfı var; üretim akışına bağlı değil. |
| 10. Dinamik özellikler öğrenilebilir mi? | SIL ve çevrimdışı kestirim sınıfları var. Gerçek araçta öğrenildiği gösterilmedi. Tanımlanabilirlik sınırı vardır. |
| 18. Donanımsız tamamlanabilecekler | Zincir bağlama, kimliklendirme deneyi, bağımsız simülatör karşılaştırması, lisans, protokol. |
| 19. Gerçek ölçüm isteyenler | Katsayı doğruluğu, kalibrasyon, sensör sapması, sim-to-real, donanım keşfi. |
| 21. Gereksiz veya aşırı karmaşık | Erken JEPA/PINN/Neural ODE/RL; beş aileyi aynı anda derinleştirmek; alt seviye otopilotu yeniden yazmak. |
| 22. Açık kaynak | PX4/ArduPilot alt seviye; Stonefish/VRX/Gazebo deniz karşılaştırması; JSBSim uçuş; Chrono kara; ROS 2 köprü. |
| 23. Uluslararası farklılaşma | Henüz yok. Aday: kanıt etiketli, geri alınabilir, çok aileli sivil devreye alma. |
| 24. Özgün akademik katkı | Protokol ve maliyet dahil görev faydası deneyi olabilir. Öz-modelleme fikrinin kendisi yeni değildir. |
| 25. 90 gün | Önce entegrasyon ve güvenlik, sonra Mavera görev tabanı, sonra tek kimliklendirme deneyi. Ayrıntı yol haritasında. |

---

## Hazırlık

Yüzde verilmedi. Seviyeler `findings/PROMETHEUS_readiness.csv` içindedir. Araştırma açısından otomatik keşif ve kalibrasyon R2, öğrenme R3, donanım hazırlığı R1 olarak değerlendirildi. Bu, kardeş denetimlerin aynı alt sistemler için verdiği seviyelerle uyumludur; çapraz denetim yerine geçmez.

## Devam özeti

- main `44c66353` üzerinde kalındı.
- Blue Horizon ucu `d1f5899f` olarak görüldü; içerik bu raporda denetlenmedi.
- Test çalıştırılmadı.
- Kaynakça 45 akademik kayıt içerir; çoğu bibliyografik doğrulamadır.
- Sonraki iş: koordinatörün çapraz denetimi ve diğer raporlarla tekrarların birleştirilmesi.
