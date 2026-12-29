# 11 — Araştırma kaynakları (PROMETHEUS kaynakçası)

> **Yayın notu (koordinatör):** Bu dosya denetçinin özgün raporudur; içerik değiştirilmedi. Yalnız herkese açık depo için güvenlik ayrıntıları ve yerel çalışma yolları çıkarıldı. İncelenen commit SHA'ları korunmuştur. PROMETHEUS kaynakçası, ayrı bir PROMETHEUS botu olmadığı için koordinatör tarafından hazırlanmıştır.

Bu kaynakça, ayrı bir PROMETHEUS botu bulunmadığı için koordinatör (Grok Bot) tarafından hazırlanmıştır.

İnceleme tarihi: 29 Aralık 2026. Depo: TunahanDso/Hydronom, main `44c663533402305c7f611c56434aad2d34491bf5`.

## Doğrulama yöntemi

Her akademik kaydın DOI'si doi.org üzerinden CSL-JSON ile çözüldü veya arXiv kayıt sayfasından kimlik, başlık, yazar ve yıl okundu. Crossref ve Semantic Scholar bazı isteklerde 429 döndü; bu durumda doi.org kullanıldı. Başlık aramasıyla bulunan ama hedef makaleyle eşleşmeyen sonuçlar listeye alınmadı. Uydurma DOI yoktur.

Okuma düzeyi her kayıtta yazılıdır:

- **Özet okundu:** arXiv özeti veya Semantic Scholar özeti görüldü. Tam metin okunmadı.
- **Yalnız bibliyografik kayıt:** DOI çözüldü; başlık, yazar, yıl ve yayın yeri doğrulandı. Özet ve tam metin bu incelemede okunmadı. Yöntem ve sınırlama notları, kaydın bilinen kapsamına dayanır ve tam metinle ayrıca kontrol edilmelidir.

Hedef 30 idi. Aşağıda 36 akademik kayıt vardır. Kalite, sayı için düşürülmedi; bibliyografik kaydı doğrulanamayan adaylar çıkarıldı.

Platform karşılaştırması akademik kayıt değildir. Resmi belge ve depo lisansları ayrıca listelenmiştir.

---

## Akademik kaynaklar

### B01. Kalman, durum kestirimi
- **Başlık:** A New Approach to Linear Filtering and Prediction Problems
- **Yazarlar:** R. E. Kalman
- **Yıl:** 1960
- **DOI:** [10.1115/1.3662552](https://doi.org/10.1115/1.3662552)
- **Okuma:** Yalnız bibliyografik kayıt. Journal of Basic Engineering.
- **Temel yöntem:** Doğrusal dinamik sistemde ölçüm ve süreç gürültüsü altında özyinelemeli durum kestirimi.
- **Ana sonuç:** Kestirimin, model ve gürültü kovaryansları verildiğinde özyinelemeli olarak güncellenebileceğini kurar.
- **Sınırlamalar:** Doğrusallık ve bilinen gürültü istatistiği varsayar. Doğrusal olmayan deniz aracı için doğrudan yeterli değildir.
- **Hydronom'a uygulanabilirlik:** Sensör füzyonunun istatistiksel kestirim olup olmadığını değerlendirmek için referans. Canlı kestirici CapabilityDrivenStateEstimator; EKF kütüphanede duruyor.
- **Gerekli deneyler:** Aynı kayıt üzerinde ölçüm birleştirme ile kovaryanslı kestirimin innovation tutarlılığını karşılaştırmak.

### B02. Willsky, arıza tespiti
- **Başlık:** A survey of design methods for failure detection in dynamic systems
- **Yazarlar:** Alan S. Willsky
- **Yıl:** 1976
- **DOI:** [10.1016/0005-1098(76)90041-8](https://doi.org/10.1016/0005-1098(76)90041-8)
- **Okuma:** Yalnız bibliyografik kayıt. Automatica.
- **Temel yöntem:** Dinamik sistemlerde arıza tespit ve izolasyon yöntemlerinin taraması.
- **Ana sonuç:** Artık (residual) tabanlı tespit ile model tabanlı izolasyonu sistematik olarak ayırır.
- **Sınırlamalar:** 1976 taramasıdır; modern öğrenme tabanlı dedektörleri kapsamaz.
- **Hydronom'a uygulanabilirlik:** Sensör sapması ile dinamik değişimi ayırmak, Self-Discovery'nin değişiklik tespiti için temel çerçevedir.
- **Gerekli deneyler:** Bilinen sensör bias'ı ile bilinen kütle değişimini aynı artık üzerinde ayıran SIL deneyi.

### B03. Fossen, dinamik konumlu gemi kimliklendirme
- **Başlık:** Identification of dynamically positioned ships
- **Yazarlar:** T. I. Fossen; S. I. Sagatun; A. J. Sørensen
- **Yıl:** 1996
- **DOI:** [10.1016/0967-0661(96)00014-7](https://doi.org/10.1016/0967-0661(96)00014-7)
- **Okuma:** Yalnız bibliyografik kayıt. Control Engineering Practice.
- **Temel yöntem:** Dinamik konumlu gemilerde hidrodinamik model kimliklendirme.
- **Ana sonuç:** Gemi modelinin ölçümden kimliklendirilebileceğini deniz aracı bağlamında ele alır.
- **Sınırlamalar:** Tam metin okunmadığı için deney koşulları ve hata büyüklükleri burada raporlanmaz.
- **Hydronom'a uygulanabilirlik:** Mavera için pasif ve aktif kimliklendirme deneyinin literatürdeki karşılığı.
- **Gerekli deneyler:** Mavera SIL'de bilinen gizli sürükleme ile kestirim hatasını, uyarım yeterli ve yetersiz koşulda ölçmek.

### B04. Forssell ve Ljung, kapalı çevrim kimliklendirme
- **Başlık:** Closed-loop identification revisited
- **Yazarlar:** Urban Forssell; Lennart Ljung
- **Yıl:** 1999
- **DOI:** [10.1016/s0005-1098(99)00022-9](https://doi.org/10.1016/s0005-1098(99)00022-9)
- **Okuma:** Yalnız bibliyografik kayıt. Automatica.
- **Temel yöntem:** Kapalı çevrimde toplanan veriden sistem kimliklendirmenin koşulları.
- **Ana sonuç:** Geri besleme altındaki verinin, açık çevrim varsayımıyla kimliklendirmeyi yanlı hale getirebileceğini ele alır.
- **Sınırlamalar:** Sonuçların araç tipine aktarımı tam metinle kontrol edilmelidir.
- **Hydronom'a uygulanabilirlik:** Görev sırasında toplanan telemetri kapalı çevrimdir. Pasif öğrenme kolu bu yanlılığı hesaba katmalıdır.
- **Gerekli deneyler:** Aynı bitkide açık uyarımlı deney ile görev içi kapalı çevrim kaydından kestirilen parametreleri karşılaştırmak.

### B05. Gerkey ve Matarić, çok robotlu görev tahsisi
- **Başlık:** A Formal Analysis and Taxonomy of Task Allocation in Multi-Robot Systems
- **Yazarlar:** Brian P. Gerkey; Maja J. Matarić
- **Yıl:** 2004
- **DOI:** [10.1177/0278364904045564](https://doi.org/10.1177/0278364904045564)
- **Okuma:** Yalnız bibliyografik kayıt. The International Journal of Robotics Research.
- **Temel yöntem:** Çok robotlu görev tahsisi problemlerinin biçimsel sınıflandırması.
- **Ana sonuç:** Tahsis problemlerini robot ve görev kısıtlarına göre ayıran bir taksonomi verir.
- **Sınırlamalar:** İletişim kaybı ve heterojen deniz-hava görevlerinin tümünü çözmez.
- **Hydronom'a uygulanabilirlik:** Üç araçlı ortak görevden önce tahsis probleminin hangi sınıfa girdiğini tanımlamak için.
- **Gerekli deneyler:** Blue Horizon benzeri zincirde görev atamasının gözleme bağlı değişip değişmediğini ölçmek. Bu, ORION kapsamındadır; burada yalnız araştırma çerçevesi olarak anılır.

### B06. Rasmussen ve Williams, Gauss süreçleri
- **Başlık:** Gaussian Processes for Machine Learning
- **Yazarlar:** Carl Edward Rasmussen; Christopher K. I. Williams
- **Yıl:** 2005
- **DOI:** [10.7551/mitpress/3206.001.0001](https://doi.org/10.7551/mitpress/3206.001.0001)
- **Okuma:** Yalnız bibliyografik kayıt. The MIT Press.
- **Temel yöntem:** Gauss süreci regresyonu ve belirsizlik tahmini.
- **Ana sonuç:** Tahminle birlikte belirsizlik veren çekirdek yöntemlerin standart başvurusudur.
- **Sınırlamalar:** Hesap maliyeti veri sayısıyla hızla büyür. Gömülü döngü için doğrudan uygun olmayabilir.
- **Hydronom'a uygulanabilirlik:** Dijital ikiz artıklarının belirsizliğini modellemek için aday; önce doğrusal artık modeli yeterliliği ölçülmelidir.
- **Gerekli deneyler:** Küçük bir artık veri kümesinde GP ile sabit belirsizlik varsayımının kapsama oranını karşılaştırmak.

### B07. Bongard, sürekli öz-modelleme
- **Başlık:** Resilient Machines Through Continuous Self-Modeling
- **Yazarlar:** Josh Bongard; Victor Zykov; Hod Lipson
- **Yıl:** 2006
- **DOI:** [10.1126/science.1133687](https://doi.org/10.1126/science.1133687)
- **Okuma:** Yalnız bibliyografik kayıt. Science.
- **Temel yöntem:** Robotun kendi morfolojisini ve davranışını eylem-duyu verisinden modellemesi.
- **Ana sonuç:** Öz-modelin hasar sonrası telafi davranışına temel olabileceğini gösterir. Ayrıntılı sayısal sonuç bu incelemede tam metinden alınmadı.
- **Sınırlamalar:** Belirli bir robot ve deney düzeneği içindir. Deniz, hava ve kara araçlarına otomatik genellenmez.
- **Hydronom'a uygulanabilirlik:** Self-Discovery vizyonunun en yakın bilimsel öncüllerinden biridir. "Kendi modelini kurma" yeni bir fikir değildir; özgünlük, çok aileli sivil devreye alma protokolünde aranmalıdır.
- **Gerekli deneyler:** Bilinen bir aktüatör kaybından sonra modelin değişimi fark edip etmediğini, saklı görevde ölçmek.

### B08. Soylu, itici arızasında kuvvet tahsisi
- **Başlık:** Robust Control of Underwater Vehicles with Fault-Tolerant Infinity-Norm Thruster Force Allocation
- **Yazarlar:** Serdar Soylu; Bradley J. Buckham; Ron P. Podhorodeski
- **Yıl:** 2007
- **DOI:** [10.1109/oceans.2007.4449388](https://doi.org/10.1109/oceans.2007.4449388)
- **Okuma:** Yalnız bibliyografik kayıt. OCEANS 2007.
- **Temel yöntem:** Su altı aracında itici arızasına dayanıklı kuvvet tahsisi.
- **Ana sonuç:** Arızalı itici durumunda tahsisin yeniden dağıtılabileceğini ele alır.
- **Sınırlamalar:** Tam metin okunmadı; deneysel doğrulama düzeyi burada iddia edilmez.
- **Hydronom'a uygulanabilirlik:** Derun aktüatör yönetimi için, öğrenmeden önce klasik arıza tahsisi yeterliliğini sınamak.
- **Gerekli deneyler:** Tek itici kaybında tahsisin yeniden dağılımını ve görev sapmasını SIL'de ölçmek.

### B09. Benjamin ve diğerleri, MOOS-IvP
- **Başlık:** Nested autonomy for unmanned marine vehicles with MOOS-IvP
- **Yazarlar:** Michael R. Benjamin; Henrik Schmidt; Paul M. Newman; John J. Leonard
- **Yıl:** 2010
- **DOI:** [10.1002/rob.20370](https://doi.org/10.1002/rob.20370)
- **Okuma:** Yalnız bibliyografik kayıt. Journal of Field Robotics.
- **Temel yöntem:** Deniz araçlarında iç içe otonomi ve davranış tabanlı karar.
- **Ana sonuç:** MOOS-IvP mimarisinin deniz aracı otonomisinde kullanımını anlatır.
- **Sınırlamalar:** Tam metin okunmadı.
- **Hydronom'a uygulanabilirlik:** Deniz otonomisinde davranış hakemliği ve görev katmanı için olgun bir karşılaştırma noktası.
- **Gerekli deneyler:** Aynı Mavera rotasında mevcut karar zinciri ile davranış hakemliğinin salınım ve görev iptali davranışını karşılaştırmak. Bu bir araştırma önerisidir, yapılmış deney değildir.

### B10. Kelly ve Sukhatme, görsel-ataletsel öz-kalibrasyon
- **Başlık:** Visual-Inertial Sensor Fusion: Localization, Mapping and Sensor-to-Sensor Self-calibration
- **Yazarlar:** Jonathan Kelly; Gaurav S. Sukhatme
- **Yıl:** 2010
- **DOI:** [10.1177/0278364910382802](https://doi.org/10.1177/0278364910382802)
- **Okuma:** Yalnız bibliyografik kayıt. The International Journal of Robotics Research.
- **Temel yöntem:** Görsel ve ataletsel ölçümlerin birlikte kullanımı ve sensörler arası öz-kalibrasyon.
- **Ana sonuç:** Sensörler arası dönüşümün hareket verisinden kestirilebileceği koşulları ele alır.
- **Sınırlamalar:** Kamera-IMU çifti içindir. Montaj bilgisi olmadan her sensör için geçerli değildir.
- **Hydronom'a uygulanabilirlik:** Otomatik kalibrasyonun hangi dış referanslara ihtiyaç duyduğunu sınırlar.
- **Gerekli deneyler:** Bilinen dışsal dönüşümle, hareket uyarımı olan ve olmayan kayıtlarda kalibrasyon hatasını ölçmek.

### B11. Pan ve Yang, transfer öğrenme
- **Başlık:** A Survey on Transfer Learning
- **Yazarlar:** Sinno Jialin Pan; Qiang Yang
- **Yıl:** 2010
- **DOI:** [10.1109/TKDE.2009.191](https://doi.org/10.1109/TKDE.2009.191)
- **Okuma:** Yalnız bibliyografik kayıt. IEEE Transactions on Knowledge and Data Engineering.
- **Temel yöntem:** Transfer öğrenme yaklaşımlarının taraması.
- **Ana sonuç:** Kaynak ve hedef alan farklı olduğunda bilginin aktarım koşullarını sınıflandırır.
- **Sınırlamalar:** Robot dinamiğine özel değildir.
- **Hydronom'a uygulanabilirlik:** Bir ailede öğrenilen modelin başka aileye taşınamayacağı varsayımını deneyle sınamak için çerçeve.
- **Gerekli deneyler:** Mavera'da öğrenilen parametrelerin Surface MK1'e aktarımını, aileye özel yeniden kimliklendirme ile karşılaştırmak.

### B12. Deisenroth, veri açısından verimli model tabanlı öğrenme
- **Başlık:** Learning to Control a Low-Cost Manipulator using Data-Efficient Reinforcement Learning
- **Yazarlar:** Marc Deisenroth; Carl Rasmussen; Dieter Fox
- **Yıl:** 2011
- **DOI:** [10.15607/rss.2011.vii.008](https://doi.org/10.15607/rss.2011.vii.008)
- **Okuma:** Yalnız bibliyografik kayıt. Robotics: Science and Systems VII.
- **Temel yöntem:** Olasılıksal dinamik modeliyle veri açısından verimli politika arama.
- **Ana sonuç:** Az etkileşimle kontrol öğrenmenin mümkün olduğu bir manipülatör örneği sunar.
- **Sınırlamalar:** Laboratuvar manipülatörüdür. Deniz aracı ve uzun görev için doğrudan sonuç vermez.
- **Hydronom'a uygulanabilirlik:** Model tabanlı pekiştirmeli öğrenmeye geçmeden önce, az veriyle model öğrenmenin maliyetini gösterir.
- **Gerekli deneyler:** Aynı bütçede parametrik kimliklendirme ile olasılıksal modelin saklı tahmin hatasını karşılaştırmak.

### B13. Todorov, MuJoCo
- **Başlık:** MuJoCo: A physics engine for model-based control
- **Yazarlar:** Emanuel Todorov; Tom Erez; Yuval Tassa
- **Yıl:** 2012
- **DOI:** [10.1109/iros.2012.6386109](https://doi.org/10.1109/iros.2012.6386109)
- **Okuma:** Yalnız bibliyografik kayıt. IROS 2012.
- **Temel yöntem:** Temaslı çok eklemli dinamik için fizik motoru.
- **Ana sonuç:** Model tabanlı kontrol araştırması için hızlı temas dinamiği sunar.
- **Sınırlamalar:** Deniz hidrodinamiği bu motorun birincil hedefi değildir.
- **Hydronom'a uygulanabilirlik:** Kara aracı temas ve eklem deneyi için karşılaştırma motoru olabilir; deniz fiziğinin yerine geçmez.
- **Gerekli deneyler:** ARAZİ için aynı komut dizisinde Hydronom bitkisi ile bağımsız bir temas motorunun yörünge farkını ölçmek. Katsayılar ölçülmeden doğruluk iddiası kurulmaz.

### B14. Kober, Bagnell ve Peters, robotikte pekiştirmeli öğrenme
- **Başlık:** Reinforcement learning in robotics: A survey
- **Yazarlar:** Jens Kober; J. Andrew Bagnell; Jan Peters
- **Yıl:** 2013
- **DOI:** [10.1177/0278364913495721](https://doi.org/10.1177/0278364913495721)
- **Okuma:** Yalnız bibliyografik kayıt. The International Journal of Robotics Research.
- **Temel yöntem:** Robotikte pekiştirmeli öğrenme taraması.
- **Ana sonuç:** Örnek verimsizliği, güvenlik ve gerçek robot maliyeti temel sınırlar olarak ele alınır.
- **Sınırlamalar:** Tarama olduğu için tek bir algoritmanın Hydronom'daki faydasını göstermez.
- **Hydronom'a uygulanabilirlik:** RL'yi görev başarısı kanıtlanmadan ürün yoluna koymamak için gerekçe.
- **Gerekli deneyler:** Önce klasik kontrol ve kimliklendirmenin görev metriğini ölçmek; RL ancak bu taban çizgisinden sonra.

### B15. Hong, Meng ve Chitre, çevrimiçi AUV kimliklendirme
- **Başlık:** Online system identification of the dynamics of an Autonomous Underwater vehicle
- **Yazarlar:** Eng You Hong; Teo Kwong Meng; M. Chitre
- **Yıl:** 2013
- **DOI:** [10.1109/ut.2013.6519846](https://doi.org/10.1109/ut.2013.6519846)
- **Okuma:** Yalnız bibliyografik kayıt. IEEE Underwater Technology Symposium 2013.
- **Temel yöntem:** AUV dinamiğinin çevrimiçi kimliklendirilmesi.
- **Ana sonuç:** AUV parametrelerinin çalışma sırasında kimliklendirilmesini ele alır.
- **Sınırlamalar:** Tam metin ve özet bu incelemede okunmadı.
- **Hydronom'a uygulanabilirlik:** Derun için çevrimiçi kimliklendirmenin literatürde çalışılmış olduğunu gösterir.
- **Gerekli deneyler:** Derun SIL'de derinlik uyarımı varken ve yokken düşey sönüm kestiriminin güven aralığını raporlamak.

### B16. Pillonetto ve diğerleri, çekirdek yöntemleriyle kimliklendirme
- **Başlık:** Kernel methods in system identification, machine learning and function estimation: A survey
- **Yazarlar:** Gianluigi Pillonetto; Francesco Dinuzzo; Tianshi Chen; Giuseppe De Nicolao; Lennart Ljung
- **Yıl:** 2014
- **DOI:** [10.1016/j.automatica.2014.01.001](https://doi.org/10.1016/j.automatica.2014.01.001)
- **Okuma:** Yalnız bibliyografik kayıt. Automatica. Semantic Scholar bu DOI için özet döndürmedi.
- **Temel yöntem:** Sistem kimliklendirmede çekirdek ve düzenlileştirme yöntemleri.
- **Ana sonuç:** Kimliklendirmede düzenlileştirmenin model seçimiyle ilişkisini tarar.
- **Sınırlamalar:** Tam metin okunmadı.
- **Hydronom'a uygulanabilirlik:** Intelligence Lab'deki ridge/OLS karşılaştırmasının literatürdeki karşılığı. Yeni bir öğrenici icat etmek gerekmez.
- **Gerekli deneyler:** Aynı uyarımda OLS, ridge ve fiziksel sınırlı kestiricinin saklı hata ve fiziksel geçerliliğini karşılaştırmak.

### B17. Cully ve diğerleri, hasara uyum
- **Başlık:** Robots that can adapt like animals
- **Yazarlar:** Antoine Cully; Jeff Clune; Danesh Tarapore; Jean-Baptiste Mouret
- **Yıl:** 2015
- **DOI:** [10.1038/nature14422](https://doi.org/10.1038/nature14422)
- **Okuma:** Özet okundu. Tam metin okunmadı.
- **Temel yöntem:** Önceden üretilmiş davranış haritasından, hasar sonrası hızlı uyum.
- **Ana sonuç:** Özet, robotların hasar karşısında telafi davranışı bulmakta sınırlı kaldığını ve bu çalışmanın uyum sorununu ele aldığını söyler.
- **Sınırlamalar:** Belirli robot deneyleridir. Deniz aracı filosuna doğrudan aktarılmaz.
- **Hydronom'a uygulanabilirlik:** Arıza sonrası davranış değişimi, önceden doğrulanmış davranış kütüphanesiyle başlayabilir; çevrimiçi RL şart değildir.
- **Gerekli deneyler:** Bilinen itici kaybında önceden tanımlı güvenli davranış ile öğrenilmiş telafiyi karşılaştırmak.

### B18. Brunton, Proctor ve Kutz, SINDy
- **Başlık:** Discovering governing equations from data by sparse identification of nonlinear dynamical systems
- **Yazarlar:** Steven L. Brunton; Joshua L. Proctor; J. Nathan Kutz
- **Yıl:** 2016
- **DOI:** [10.1073/pnas.1517384113](https://doi.org/10.1073/pnas.1517384113)
- **Okuma:** Özet/önem notu Semantic Scholar üzerinden kısmen görüldü. Tam metin okunmadı.
- **Temel yöntem:** Aday fonksiyon kitaplığından seyrek regresyonla yönetici denklem keşfi.
- **Ana sonuç:** Veriden seyrek dinamik denklem seçilebileceğini gösterir.
- **Sınırlamalar:** Gürültü, kapalı çevrim ve eksik uyarım seyrek seçimi bozabilir.
- **Hydronom'a uygulanabilirlik:** Aile fiziği bilinen terimlerle kurulmalı; SINDy ancak artık yapı keşfi için, saklı doğrulama ile kullanılmalı.
- **Gerekli deneyler:** Bilinen sürükleme biçiminde seyrek seçimin doğru terimi bulup bulmadığını, gürültülü SIL verisinde ölçmek.

### B19. Manhães ve diğerleri, UUV Simulator
- **Başlık:** UUV Simulator: A Gazebo-based package for underwater intervention and multi-robot simulation
- **Yazarlar:** Musa Morena Marcusso Manhães; Sebastian A. Scherer; Martin Voss; Luiz Ricardo Douat; Thomas Rauschenbach
- **Yıl:** 2016
- **DOI:** [10.1109/oceans.2016.7761080](https://doi.org/10.1109/oceans.2016.7761080)
- **Okuma:** Yalnız bibliyografik kayıt. OCEANS 2016.
- **Temel yöntem:** Gazebo üzerinde su altı aracı simülasyonu.
- **Ana sonuç:** Su altı müdahale ve çok robotlu simülasyon için Gazebo paketini tanıtır.
- **Sınırlamalar:** Depo arşivlenmiş durumdadır; güncel bakım ayrı kontrol edilmelidir.
- **Hydronom'a uygulanabilirlik:** Derun fiziğini bağımsız bir su altı simülatörüyle karşılaştırmak için referans.
- **Gerekli deneyler:** Aynı açık çevrim komutta derinlik ve hız tepkisini iki simülatörde karşılaştırmak. Bu, gerçek araç doğrulaması değildir.

### B20. Grieves ve Vickers, dijital ikiz
- **Başlık:** Digital Twin: Mitigating Unpredictable, Undesirable Emergent Behavior in Complex Systems
- **Yazarlar:** Michael Grieves; John Vickers
- **Yıl:** 2016
- **DOI:** [10.1007/978-3-319-38756-7_4](https://doi.org/10.1007/978-3-319-38756-7_4)
- **Okuma:** Yalnız bibliyografik kayıt.
- **Temel yöntem:** Dijital ikiz kavramının karmaşık sistemlerdeki rolü.
- **Ana sonuç:** Fiziksel sistem ile dijital karşılığı arasındaki bağın, beklenmeyen davranışı izlemek için kullanılabileceğini tartışır.
- **Sınırlamalar:** Kavramsal metindir; Hydronom ikizinin doğruluğunu ölçmez.
- **Hydronom'a uygulanabilirlik:** İkiz ile simülasyon gerçeğinin ayrı tutulması gerektiğini kavramsal olarak destekler.
- **Gerekli deneyler:** İkiz tahmini ile sonraki ölçüm arasındaki hatayı, karar etkisi olmadan Shadow kipinde kaydetmek.

### B21. Kirkpatrick ve diğerleri, katastrofik unutma
- **Başlık:** Overcoming catastrophic forgetting in neural networks
- **Yazarlar:** James Kirkpatrick; Razvan Pascanu; Neil Rabinowitz; Joel Veness; Guillaume Desjardins; Andrei A. Rusu ve diğerleri
- **Yıl:** 2017
- **DOI:** [10.1073/pnas.1611835114](https://doi.org/10.1073/pnas.1611835114)
- **Okuma:** Özet Semantic Scholar üzerinden kısmen görüldü. Tam metin okunmadı.
- **Temel yöntem:** Önceki görevler için önemli ağırlıkları koruyarak ardışık öğrenme.
- **Ana sonuç:** Sinir ağlarının ardışık görevlerde önceki bilgiyi kaybetme sorununu ele alır.
- **Sınırlamalar:** Hydronom'da sinir ağı öğrenicisi üretimde yoktur. Yöntem, parametrik model güncellemesine doğrudan gerekmez.
- **Hydronom'a uygulanabilirlik:** Sürekli öğrenme ancak birden fazla araç veya koşul arasında unutma ölçülürse gündeme gelmelidir.
- **Gerekli deneyler:** İki farklı yük koşulunda güncellenen modelin önceki koşuldaki saklı hatasını ölçmek.

### B22. Tobin ve diğerleri, alan rastgeleleştirme
- **Başlık:** Domain randomization for transferring deep neural networks from simulation to the real world
- **Yazarlar:** Josh Tobin; Rachel Fong; Alex Ray; Jonas Schneider; Wojciech Zaremba; Pieter Abbeel
- **Yıl:** 2017
- **DOI:** [10.1109/IROS.2017.8202133](https://doi.org/10.1109/IROS.2017.8202133)
- **arXiv:** [1703.06907](https://arxiv.org/abs/1703.06907)
- **Okuma:** arXiv özeti okundu.
- **Temel yöntem:** Simülasyon görüntüsünü rastgeleleştirerek gerçek görüntüye aktarım.
- **Ana sonuç:** Özet, nesne yerelleştirmede simülasyonda eğitilen dedektörün gerçek görüntüye aktarılabildiğini bildirir.
- **Sınırlamalar:** Görüntü algısı içindir. Dinamik parametre kimliklendirmesinin yerine geçmez.
- **Hydronom'a uygulanabilirlik:** Görsel algı henüz karar zincirinin doğrulanmış parçası değilse erken bir yatırımdır.
- **Gerekli deneyler:** Önce algı çıktısının karara girdiği bir hat kurulmalı; sonra rastgeleleştirme denenmeli.

### B23. Forster ve diğerleri, görsel-ataletsel ön-entegrasyon
- **Başlık:** On-Manifold Preintegration for Real-Time Visual-Inertial Odometry
- **Yazarlar:** Christian Forster; Luca Carlone; Frank Dellaert; Davide Scaramuzza
- **Yıl:** 2017
- **DOI:** [10.1109/tro.2016.2597321](https://doi.org/10.1109/tro.2016.2597321)
- **Okuma:** Yalnız bibliyografik kayıt. IEEE Transactions on Robotics.
- **Temel yöntem:** Manifold üzerinde IMU ön-entegrasyonu ile görsel-ataletsel odometri.
- **Ana sonuç:** IMU ölçümlerinin yeniden doğrusallaştırmayı azaltacak biçimde önceden bütünleştirilebileceğini kurar.
- **Sınırlamalar:** Görsel-ataletsel kurulum ister. Su altında görüş kısıtlıdır.
- **Hydronom'a uygulanabilirlik:** Demirağ ve Mavera için, kamera eklendiğinde hazır bir kestirim yöntemi. Bugün yeniden yazılmamalıdır.
- **Gerekli deneyler:** Donanım sonrası, bilinen yörüngede konum sürüklenmesini ölçmek.

### B24. Negri, Fumagalli ve Macchi, dijital ikiz rolleri
- **Başlık:** A Review of the Roles of Digital Twin in CPS-based Production Systems
- **Yazarlar:** Elisa Negri; Luca Fumagalli; Marco Macchi
- **Yıl:** 2017
- **DOI:** [10.1016/j.promfg.2017.07.198](https://doi.org/10.1016/j.promfg.2017.07.198)
- **Okuma:** Yalnız bibliyografik kayıt. Procedia Manufacturing.
- **Temel yöntem:** Üretim sistemlerinde dijital ikiz rollerinin taraması.
- **Ana sonuç:** Dijital ikiz kullanımlarını rol bazında sınıflandırır.
- **Sınırlamalar:** Üretim sistemi odaklıdır; araç dinamiği doğruluğu vermez.
- **Hydronom'a uygulanabilirlik:** Shadow, tahmin ve karar desteği rollerini ayırmak için.
- **Gerekli deneyler:** İkizin karar değiştirmediği Shadow ile karar değiştirdiği Predictive kipini ayrı raporlamak.

### B25. Peng ve diğerleri, dinamik rastgeleleştirme
- **Başlık:** Sim-to-Real Transfer of Robotic Control with Dynamics Randomization
- **Yazarlar:** Xue Bin Peng; Marcin Andrychowicz; Wojciech Zaremba; Pieter Abbeel
- **Yıl:** 2018
- **DOI:** [10.1109/icra.2018.8460528](https://doi.org/10.1109/icra.2018.8460528)
- **Okuma:** Özet okundu.
- **Temel yöntem:** Eğitim sırasında simülatör dinamiğini rastgeleleştirmek.
- **Ana sonuç:** Özet, modelleme hatası yüzünden simülasyonda başarılı stratejilerin gerçek dünyaya geçmeyebileceğini ve dinamik rastgeleleştirmenin farklı dinamiklere uyum sağlayabildiğini bildirir.
- **Sınırlamalar:** Öğrenilmiş politika içindir. Fizik katsayılarının gerçek araçta doğru olduğunu kanıtlamaz.
- **Hydronom'a uygulanabilirlik:** Dayanıklılık testi için parametre aralığı taraması olarak kullanılabilir. Gerçek ölçüm olmadan sim-to-real başarısı iddia edilmemelidir.
- **Gerekli deneyler:** Kütle ve sürüklemeyi bilinen aralıkta değiştirip görev metriğinin dağılımını raporlamak.

### B26. Chen ve diğerleri, Neural ODE
- **Başlık:** Neural Ordinary Differential Equations
- **Yazarlar:** Ricky T. Q. Chen; Yulia Rubanova; Jesse Bettencourt; David Duvenaud
- **Yıl:** 2018
- **DOI/bağlantı:** [arXiv:1806.07366](https://arxiv.org/abs/1806.07366)
- **Okuma:** arXiv özeti okundu.
- **Temel yöntem:** Gizli durumun türevini sinir ağıyla parametreleyip diferansiyel denklem çözücüyle ilerletmek.
- **Ana sonuç:** Özet, sürekli derinlikli modellerin bellek ve sayısal hassasiyet özelliklerini ve sürekli normalleştirici akışları anlatır.
- **Sınırlamalar:** Araç dinamiği kimliklendirmesi için doğrudan bir saha sonucu vermez.
- **Hydronom'a uygulanabilirlik:** Fizik modeli ve parametrik kimliklendirme kurulmadan Neural ODE araştırma önceliği değildir.
- **Gerekli deneyler:** Aynı saklı yörüngede parametrik model ile Neural ODE artığının hata ve hesap maliyetini karşılaştırmak.

### B27. Paine ve Whitcomb, eksik tahrikli UUV kimliklendirme
- **Başlık:** Adaptive Parameter Identification of Underactuated Unmanned Underwater Vehicles: A Preliminary Simulation Study
- **Yazarlar:** Tyler M. Paine; Louis L. Whitcomb
- **Yıl:** 2018
- **DOI:** [10.1109/oceans.2018.8604828](https://doi.org/10.1109/oceans.2018.8604828)
- **Okuma:** Özet okundu.
- **Temel yöntem:** Eksik tahrikli 3-DoF UUV için çevrimiçi uyarlamalı parametre kimliklendirici; OLS ile karşılaştırma.
- **Ana sonuç:** Özet, yöntemin tam tahrikli 6-DoF sonuçlarından eksik tahrikli araca genişletildiğini ve simülasyonda OLS ile karşılaştırıldığını söyler. Sayısal üstünlük bu incelemede tam metinden alınmadı.
- **Sınırlamalar:** Ön simülasyon çalışmasıdır. Gerçek araç doğrulaması olarak okunmamalıdır.
- **Hydronom'a uygulanabilirlik:** Derun kimliklendirmesinde eksik tahrik ve uyarım koşulları ayrıca yazılmalıdır.
- **Gerekli deneyler:** Yalnız surge ve yaw yetkisi olan koşulda hangi parametrelerin belirsiz kaldığını raporlamak.

### B28. Raissi, Perdikaris ve Karniadakis, PINN
- **Başlık:** Physics-informed neural networks: A deep learning framework for solving forward and inverse problems involving nonlinear partial differential equations
- **Yazarlar:** M. Raissi; P. Perdikaris; G. E. Karniadakis
- **Yıl:** 2019
- **DOI:** [10.1016/j.jcp.2018.10.045](https://doi.org/10.1016/j.jcp.2018.10.045)
- **Okuma:** Özet Semantic Scholar üzerinden kısmen görüldü.
- **Temel yöntem:** Fizik yasasını kayıp fonksiyonuna kısıt olarak ekleyen sinir ağı.
- **Ana sonuç:** İleri ve ters problemlerde PDE kısıtlı öğrenmeyi tanıtır.
- **Sınırlamalar:** Eğitim zorluğu ve başarısızlık kipleri ayrıca belgelenmiştir (B33).
- **Hydronom'a uygulanabilirlik:** Araç dinamiği çoğunlukla adi diferansiyel denklem ve ölçülmemiş katsayı sorunudur. PINN, ilk kimliklendirme aracı değildir.
- **Gerekli deneyler:** Parametrik gri kutu model saklı hatada yeterliyse PINN eklenmemelidir.

### B29. Cieślak, Stonefish
- **Başlık:** Stonefish: An Advanced Open-Source Simulation Tool Designed for Marine Robotics, With a ROS Interface
- **Yazarlar:** Patryk Cieślak
- **Yıl:** 2019
- **DOI:** [10.1109/oceanse.2019.8867434](https://doi.org/10.1109/oceanse.2019.8867434)
- **Okuma:** Yalnız bibliyografik kayıt. OCEANS 2019 Marseille.
- **Temel yöntem:** Deniz robotları için fizik ve görselleştirme kütüphanesi.
- **Ana sonuç:** Geometriye dayalı hidrodinamik yaklaşımını tanıtır. Ayrıntı README ile de kontrol edildi.
- **Sınırlamalar:** Simülasyon karşılaştırması gerçek deniz ölçümü değildir.
- **Hydronom'a uygulanabilirlik:** Mavera ve Derun için bağımsız fizik karşılaştırması.
- **Gerekli deneyler:** Açık çevrim itki basamağında hız ve dönüş tepkisini karşılaştırmak.

### B30. Bingham ve diğerleri, VRX / Gazebo deniz simülasyonu
- **Başlık:** Toward Maritime Robotic Simulation in Gazebo
- **Yazarlar:** Brian Bingham; Carlos Agüero; Michael McCarrin; Joseph Klamo; Joshua Malia ve diğerleri
- **Yıl:** 2019
- **DOI:** [10.23919/oceans40490.2019.8962724](https://doi.org/10.23919/oceans40490.2019.8962724)
- **Okuma:** Yalnız bibliyografik kayıt. OCEANS 2019.
- **Temel yöntem:** Gazebo üzerinde deniz robotu simülasyonu ve VRX ortamı.
- **Ana sonuç:** RobotX benzeri su üstü görevleri için simülasyon ortamını anlatır.
- **Sınırlamalar:** Yarışma simülasyonu, saha doğruluğu belgesi değildir.
- **Hydronom'a uygulanabilirlik:** Mavera için ortak görev ve yarışma senaryosu zemini.
- **Gerekli deneyler:** Aynı parkur tanımında görev tamamlanma ölçütünü bağımsız değerlendirmek.

### B31. Parisi ve diğerleri, sürekli öğrenme
- **Başlık:** Continual lifelong learning with neural networks: A review
- **Yazarlar:** German I. Parisi; Ronald Kemker; Jose L. Part; Christopher Kanan; Stefan Wermter
- **Yıl:** 2019
- **DOI:** [10.1016/j.neunet.2019.01.012](https://doi.org/10.1016/j.neunet.2019.01.012)
- **Okuma:** Yalnız bibliyografik kayıt. Neural Networks.
- **Temel yöntem:** Sürekli öğrenme taraması.
- **Ana sonuç:** Yeni bilgi öğrenilirken eski bilginin korunması sorununu tarar.
- **Sınırlamalar:** Araç dinamiğine özel değildir.
- **Hydronom'a uygulanabilirlik:** Model sürümleme ve geri alma, sürekli öğrenmeden önce gelmelidir. Hydronom'da gölge model ve geri alma sözleşmesi bu yönde bir tasarım kararıdır.
- **Gerekli deneyler:** Yeni koşulda güncellenen modelin eski koşuldaki saklı hatasını ve geri alma süresini ölçmek.

### B32. Barricelli, Casiraghi ve Fogli, dijital ikiz taraması
- **Başlık:** A Survey on Digital Twin: Definitions, Characteristics, Applications, and Design Implications
- **Yazarlar:** Barbara Rita Barricelli; Elena Casiraghi; Daniela Fogli
- **Yıl:** 2019
- **DOI:** [10.1109/ACCESS.2019.2953499](https://doi.org/10.1109/ACCESS.2019.2953499)
- **Okuma:** Yalnız bibliyografik kayıt. IEEE Access.
- **Temel yöntem:** Dijital ikiz tanımları ve tasarım sonuçlarının taraması.
- **Ana sonuç:** Dijital ikiz kavramının farklı tanımlarını ve uygulama alanlarını sınıflandırır.
- **Sınırlamalar:** Tanım taramasıdır; tahmin doğruluğu vermez.
- **Hydronom'a uygulanabilirlik:** "Dijital ikiz" iddiasının ölçümle bağlı bir model mi, yoksa sunum katmanı mı olduğunu ayırmak için.
- **Gerekli deneyler:** İkiz tahmininin hangi ölçümle güncellendiğini çağrı zincirinde göstermek.

### B33. Krishnapriyan ve diğerleri, PINN başarısızlık kipleri
- **Başlık:** Characterizing possible failure modes in physics-informed neural networks
- **Yazarlar:** Aditi S. Krishnapriyan; Amir Gholami; Shandian Zhe; Robert M. Kirby; Michael W. Mahoney
- **Yıl:** 2021
- **DOI/bağlantı:** [arXiv:2109.01050](https://arxiv.org/abs/2109.01050)
- **Okuma:** arXiv özeti okundu. NeurIPS 2021 olarak kayıtlı.
- **Temel yöntem:** PINN eğitiminde başarısızlık kiplerinin incelenmesi.
- **Ana sonuç:** Özet, PINN'lerin görece basit problemlerde iyi çalışabildiğini, biraz daha karmaşık fizikte ilgili olguyu öğrenmekte başarısız olabildiğini bildirir.
- **Sınırlamalar:** Belirli PDE örnekleridir.
- **Hydronom'a uygulanabilirlik:** PINN'i erken ürün hedefi yapmamak için doğrudan uyarı.
- **Gerekli deneyler:** Yok; önce parametrik model yeterliliği ölçülmelidir.

### B34. Hewing ve diğerleri, öğrenmeli MPC
- **Başlık:** Learning-Based Model Predictive Control: Toward Safe Learning in Control
- **Yazarlar:** Lukas Hewing; Kim P. Wabersich; Marcel Menner; Melanie N. Zeilinger
- **Yıl:** 2020
- **DOI:** [10.1146/annurev-control-090419-075625](https://doi.org/10.1146/annurev-control-090419-075625)
- **Okuma:** Özet okundu.
- **Temel yöntem:** MPC ile öğrenmenin birleştirilmesi ve güvenlik kısıtları.
- **Ana sonuç:** Özet, öğrenmeli MPC'yi güvenli öğrenme açısından sınıflandıran bir tarama olduğunu söyler.
- **Sınırlamalar:** Hesap maliyeti gömülü döngüde ayrıca ölçülmelidir.
- **Hydronom'a uygulanabilirlik:** Öğrenilmiş modelin kontrole bağlanması ancak kısıt ve geri dönüş ile yapılmalıdır. Bugünkü öncelik değildir.
- **Gerekli deneyler:** Öğrenilmiş model Predictive karara bağlanmadan önce saklı görevde enerji ve tamamlanma farkı ölçülmelidir.

### B35. Karniadakis ve diğerleri, fizik bilgili makine öğrenmesi
- **Başlık:** Physics-informed machine learning
- **Yazarlar:** George Em Karniadakis; Ioannis G. Kevrekidis; Lu Lu; Paris Perdikaris; Sifan Wang
- **Yıl:** 2021
- **DOI:** [10.1038/s42254-021-00314-5](https://doi.org/10.1038/s42254-021-00314-5)
- **Okuma:** Yalnız bibliyografik kayıt. Nature Reviews Physics.
- **Temel yöntem:** Fizik bilgisi ile makine öğrenmesinin birleştirilmesi.
- **Ana sonuç:** Fizik kısıtlı öğrenme yaklaşımlarını tarar.
- **Sınırlamalar:** Tam metin okunmadı.
- **Hydronom'a uygulanabilirlik:** Hibrit model ancak gri kutu artıklarında sistematik hata kalırsa düşünülmelidir.
- **Gerekli deneyler:** Parametrik model artığının yapısal olup olmadığını saklı koşulda incelemek.

### B36. Ruff ve diğerleri, anomali tespiti
- **Başlık:** A Unifying Review of Deep and Shallow Anomaly Detection
- **Yazarlar:** Lukas Ruff; Jacob R. Kauffmann; Robert A. Vandermeulen; Gregoire Montavon ve diğerleri
- **Yıl:** 2021
- **DOI:** [10.1109/jproc.2021.3052449](https://doi.org/10.1109/jproc.2021.3052449)
- **Okuma:** Yalnız bibliyografik kayıt. Proceedings of the IEEE.
- **Temel yöntem:** Derin ve sığ anomali tespiti taraması.
- **Ana sonuç:** Anomali tespiti yaklaşımlarını ortak bir çerçevede toplar.
- **Sınırlamalar:** Araç arızası etiketleri olmadan eşik seçilemez.
- **Hydronom'a uygulanabilirlik:** Değişiklik tespiti için önce artık eşikleri ve yanlış alarm oranı tanımlanmalıdır.
- **Gerekli deneyler:** Etiketli sensör sapması ve dinamik değişiminde yanlış alarm ve kaçırma oranını ölçmek.

### B37. Newaz ve diğerleri, uzun süreli AUV otonomisi
- **Başlık:** Long-Term Autonomy for AUVs Operating Under Uncertainties in Dynamic Marine Environments
- **Yazarlar:** Abdullah Al Redwan Newaz; Tauhidul Alam; Gregory Murad Reis; Leonardo Bobadilla ve diğerleri
- **Yıl:** 2021
- **DOI:** [10.1109/lra.2021.3091697](https://doi.org/10.1109/lra.2021.3091697)
- **Okuma:** Yalnız bibliyografik kayıt. IEEE Robotics and Automation Letters.
- **Temel yöntem:** Belirsiz ve dinamik deniz ortamında uzun süreli AUV otonomisi.
- **Ana sonuç:** Uzun süreli görevde belirsizlik altında karar vermeyi ele alır.
- **Sınırlamalar:** Tam metin okunmadı.
- **Hydronom'a uygulanabilirlik:** Uzun görev kabulü, kısa SIL penceresinden ayrı tutulmalıdır.
- **Gerekli deneyler:** Görev tamamlanması, enerji ve durma nedenlerini uzun süreli aktif görevde ayrı kaydetmek.

### B38. Carlsson, Skog ve Jaldén, ataletsel dizi öz-kalibrasyonu
- **Başlık:** Self-Calibration of Inertial Sensor Arrays
- **Yazarlar:** Hakan Carlsson; Isaac Skog; Joakim Jaldén
- **Yıl:** 2021
- **DOI:** [10.1109/jsen.2021.3050010](https://doi.org/10.1109/jsen.2021.3050010)
- **Okuma:** Yalnız bibliyografik kayıt. IEEE Sensors Journal.
- **Temel yöntem:** Birden fazla ataletsel sensörün birbirine göre kalibrasyonu.
- **Ana sonuç:** IMU dizisinde öz-kalibrasyon problemini ele alır.
- **Sınırlamalar:** Dizi geometrisi ve uyarım gerekir.
- **Hydronom'a uygulanabilirlik:** İki IMU varsa kimlik ile montaj yönü ayrı kaydedilmelidir.
- **Gerekli deneyler:** Bilinen montaj açısıyla kalibrasyon hatasını, yetersiz uyarımda belirsiz bırakma davranışıyla birlikte ölçmek.

### B39. Brunke ve diğerleri, güvenli öğrenme
- **Başlık:** Safe Learning in Robotics: From Learning-Based Control to Safe Reinforcement Learning
- **Yazarlar:** Lukas Brunke; Melissa Greeff; Adam W. Hall; Zhaocong Yuan; Siqi Zhou; Jacopo Panerati; Angela P. Schoellig
- **Yıl:** 2022
- **DOI:** [10.1146/annurev-control-042920-020211](https://doi.org/10.1146/annurev-control-042920-020211)
- **Okuma:** Yalnız bibliyografik kayıt. Annual Review of Control, Robotics, and Autonomous Systems. Yazar listesinin son kısmı doi.org kaydında kısaltılmış göründü; ilk yazarlar doğrulandı.
- **Temel yöntem:** Öğrenmeli kontrol ve güvenli pekiştirmeli öğrenme taraması.
- **Ana sonuç:** Güvenlik kısıtı altında öğrenmeyi sınıflandırır.
- **Sınırlamalar:** Tam metin okunmadı.
- **Hydronom'a uygulanabilirlik:** Öğrenme, güvenlik kapısının dışında aktüatör yazmamalıdır. Mevcut AI güvenlik kapısı bu ilkeyle uyumludur.
- **Gerekli deneyler:** Öğrenme kolunun güvenlik sınırını ihlal edip etmediğini ayrı saymak.

### B40. Arnold ve diğerleri, işbirlikçi algı
- **Başlık:** Cooperative Perception for 3D Object Detection in Driving Scenarios Using Infrastructure Sensors
- **Yazarlar:** Eduardo Arnold; Mehrdad Dianati; Robert de Temple; Saber Fallah
- **Yıl:** 2022
- **DOI:** [10.1109/tits.2020.3028424](https://doi.org/10.1109/tits.2020.3028424)
- **Okuma:** Yalnız bibliyografik kayıt. IEEE Transactions on Intelligent Transportation Systems.
- **Temel yöntem:** Altyapı sensörleriyle işbirlikçi 3B nesne tespiti.
- **Ana sonuç:** Başka bir bakış noktasındaki sensörün tespiti iyileştirebileceği sürüş senaryosunu ele alır.
- **Sınırlamalar:** Karayolu ve altyapı senaryosudur. Deniz filosuna doğrudan aktarılmaz.
- **Hydronom'a uygulanabilirlik:** Bir aracın gözleminin diğerinin davranışını değiştirmesi, ortak algı iddiasının ölçütüdür.
- **Gerekli deneyler:** Gözlem paylaşımı kapalı ve açıkken diğer aracın karar farkını ölçmek.

### B41. Rucker ve Wensing, eylemsizlik parametrelemesi
- **Başlık:** Smooth Parameterization of Rigid-Body Inertia
- **Yazarlar:** Caleb Rucker; Patrick M. Wensing
- **Yıl:** 2022
- **DOI:** [10.1109/LRA.2022.3144517](https://doi.org/10.1109/LRA.2022.3144517)
- **Okuma:** Yalnız bibliyografik kayıt. IEEE Robotics and Automation Letters.
- **Temel yöntem:** Rijit cisim eylemsizlik parametrelerinin fiziksel olarak geçerli ve düzgün parametrelenmesi.
- **Ana sonuç:** Eylemsizlik kestiriminde fiziksel geçerlilik kısıtını ele alır.
- **Sınırlamalar:** Tam metin okunmadı.
- **Hydronom'a uygulanabilirlik:** Kimliklendirmede fiziksel olmayan kütle veya eylemsizlik üretilmemesi gerekir. Intelligence Lab, fiziksel sınırı bozan regresyonları ayrıca sayıyor.
- **Gerekli deneyler:** Kestirimlerin pozitif kütle ve geçerli eylemsizlik koşullarını ihlal etme oranını raporlamak.

### B42. Chakraa ve diğerleri, çok robotlu görev tahsisi
- **Başlık:** Optimization techniques for Multi-Robot Task Allocation problems: Review on the state-of-the-art
- **Yazarlar:** Hamza Chakraa; François Guérin; Edouard Leclercq; Dimitri Lefebvre
- **Yıl:** 2023
- **DOI:** [10.1016/j.robot.2023.104492](https://doi.org/10.1016/j.robot.2023.104492)
- **Okuma:** Yalnız bibliyografik kayıt. Robotics and Autonomous Systems.
- **Temel yöntem:** Çok robotlu görev tahsisi optimizasyon tekniklerinin taraması.
- **Ana sonuç:** Tahsis yöntemlerini optimizasyon açısından tarar.
- **Sınırlamalar:** Tam metin okunmadı.
- **Hydronom'a uygulanabilirlik:** Filo tahsisi için yeni bir çözücü yazmadan önce problem sınıfı ve mevcut yöntem seçilmelidir.
- **Gerekli deneyler:** Üç araçta atama değişiminin gözleme bağlı olduğunu ve önceden verilmiş koordinat olmadığını göstermek.

### B43. Solà, Deray ve Atchuthan, robotikte Lie teorisi
- **Başlık:** A micro Lie theory for state estimation in robotics
- **Yazarlar:** Joan Solà; Jérémie Deray; Dinesh Atchuthan
- **Yıl:** 2018
- **DOI/bağlantı:** [arXiv:1812.01537](https://arxiv.org/abs/1812.01537)
- **Okuma:** arXiv özeti okundu.
- **Temel yöntem:** Durum kestirimi için Lie gruplarının kısa ve uygulamalı anlatımı.
- **Ana sonuç:** Özet, Lie teorisinin robotik kestirimde kullanımının arttığını ve matematik literatürünün robotikçi için zor olduğunu söyler.
- **Sınırlamalar:** Yöntem notudur; bir kestiricinin doğruluğunu ölçmez.
- **Hydronom'a uygulanabilirlik:** Yönelim ve çerçeve dönüşümlerinde tutarlılık için başvuru. Yeni bir matematik katmanı yazmak gerekmez.
- **Gerekli deneyler:** Quaternion ve Euler dönüşümlerinin aynı hareket için aynı çerçevede kaldığını birim testle kontrol etmek.

### B44. Lakshminarayanan, Pritzel ve Blundell, derin topluluklarla belirsizlik
- **Başlık:** Simple and Scalable Predictive Uncertainty Estimation using Deep Ensembles
- **Yazarlar:** Balaji Lakshminarayanan; Alexander Pritzel; Charles Blundell
- **Yıl:** 2016
- **DOI/bağlantı:** [arXiv:1612.01474](https://arxiv.org/abs/1612.01474)
- **Okuma:** arXiv özeti okundu.
- **Temel yöntem:** Birden fazla ağın topluluğuyla tahmin belirsizliği.
- **Ana sonuç:** Özet, yöntemin Bayesian ağlara göre daha basit uygulanabildiğini ve belirsizlik tahmini verdiğini bildirir.
- **Sınırlamalar:** Derin ağ gerektirir. Küçük parametrik model için ilk seçenek değildir.
- **Hydronom'a uygulanabilirlik:** Belirsizlik kalibrasyonu için ileri aşama. Önce parametre kovaryansı ve kapsama oranı ölçülmelidir.
- **Gerekli deneyler:** Tahmin aralığının saklı ölçümü kapsama oranını raporlamak.

### B45. Assran ve diğerleri, V-JEPA 2
- **Başlık:** V-JEPA 2: Self-Supervised Video Models Enable Understanding, Prediction and Planning
- **Yazarlar:** Mido Assran; Adrien Bardes; David Fan; Quentin Garrido; Russell Howes ve diğerleri
- **Yıl:** 2025
- **DOI/bağlantı:** [arXiv:2506.09985](https://arxiv.org/abs/2506.09985)
- **Okuma:** arXiv özeti okundu.
- **Temel yöntem:** Büyük ölçekli videodan öz-denetimli ortak gömme tahmini ve az etkileşim verisiyle planlama.
- **Ana sonuç:** Özet, video ön eğitiminden sonra anlama, tahmin ve planlama görevlerinde sonuçlar bildirir. Bu sonuçlar Hydronom verisinde tekrarlanmamıştır.
- **Sınırlamalar:** İnternet ölçeğinde video ve robot yörüngesi kullanır. Küçük bir öğrenci ekibinin ilk araştırma aracı değildir.
- **Hydronom'a uygulanabilirlik:** Depodaki makale JEPA'yı kaynak olarak anar. Üretimde JEPA uygulaması bu incelemede görülmedi. Erken yatırım önerilmez.
- **Gerekli deneyler:** Yok; görsel dünya modeli için önce kamera verisi ve görev metriği gerekir.

---

## Platform belgeleri (akademik kayıt değil)

| Platform | Kullanılan birincil kaynak | Lisans gözlemi |
|---|---|---|
| ROS 2 | [ros2/rcl LICENSE](https://github.com/ros2/rcl/blob/rolling/LICENSE); docs.ros.org bu ortamda bot doğrulaması döndürdü | Apache-2.0 (rcl) |
| ArduPilot | [lisans sayfası](https://ardupilot.org/dev/docs/license-gplv3.html), [araç tipleri](https://ardupilot.org/ardupilot/docs/common-all-vehicle-types.html) | GPLv3 |
| PX4 | [lisanslar](https://docs.px4.io/main/en/contribute/licenses), [simülasyon](https://docs.px4.io/main/en/simulation/) | BSD-3-Clause |
| Gazebo | [Gazebo Jetty başlangıç](https://gazebosim.org/docs/latest/getstarted/), [gz-sim](https://github.com/gazebosim/gz-sim) | Apache-2.0 |
| Webots | [Webots](https://github.com/cyberbotics/webots) | Apache-2.0 |
| Isaac Sim | [belge](https://docs.isaacsim.omniverse.nvidia.com/latest/index.html), [isaac-sim/IsaacSim LICENSE](https://github.com/isaac-sim/IsaacSim) | Depo kodu Apache-2.0; Omniverse bileşenleri ayrı lisanslı |
| Isaac ROS | [belge](https://nvidia-isaac-ros.github.io/) | NVIDIA Isaac ROS Software License |
| MOOS-IvP | [ana sayfa](https://oceanai.mit.edu/moos-ivp/pmwiki/pmwiki.php), [COPYING.md](https://github.com/moos-ivp/moos-ivp/blob/master/COPYING.md) | GPLv3 / LGPLv3 ve ticari seçenek |
| DUNE | [LSTS/dune LICENCE.md](https://github.com/LSTS/dune/blob/master/LICENCE.md) | Ticari lisans veya değiştirilmiş EUPL v1.1 |
| Neptus | [LSTS/neptus README](https://github.com/LSTS/neptus) | Ticari lisans veya değiştirilmiş EUPL v1.1 |
| OpenCPN | [OpenCPN/OpenCPN](https://github.com/OpenCPN/OpenCPN) | GPL-2.0 (GitHub lisans alanı) |
| VRX | [osrf/vrx](https://github.com/osrf/vrx) | Apache-2.0 |
| UUV Simulator | [uuvsimulator/uuv_simulator](https://github.com/uuvsimulator/uuv_simulator) | Apache-2.0; depo arşivlenmiş, son itme 2023-08-08 |
| Stonefish | [patrykcieslak/stonefish](https://github.com/patrykcieslak/stonefish) | GPL-3.0 |
| Project Chrono | [projectchrono.org](https://projectchrono.org/) | BSD-3-Clause |
| MuJoCo | [belge](https://mujoco.readthedocs.io/en/stable/overview.html) | Apache-2.0 |
| FlightGear | [flightgear.org](https://www.flightgear.org/), GitHub aynası | GPL-2.0 (GitHub lisans alanı) |
| JSBSim | [JSBSim-Team/jsbsim](https://github.com/JSBSim-Team/jsbsim) | LGPL-2.1 |

ROS 2 kavram sayfası docs.ros.org üzerinde bu ortamda bot doğrulaması nedeniyle okunamadı. ROS 2 için lisans, resmi rcl deposundaki LICENSE dosyasından alındı.
