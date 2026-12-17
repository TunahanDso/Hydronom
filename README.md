# HYDRONOM

**Platform bağımsız sivil otonomi araştırma ve geliştirme platformu**

*Hydronom Runtime · HydRust · Hydronom Studio · Gateway · GroundStation*

> Build the core once. Adapt it everywhere.

[![Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/workflows/foundation.yml/badge.svg?branch=main)](https://github.com/TunahanDso/Hydronom/actions/workflows/foundation.yml)
[![HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/workflows/hydrust-contracts.yml/badge.svg?branch=main)](https://github.com/TunahanDso/Hydronom/actions/workflows/hydrust-contracts.yml)

**Son yol haritası güncellemesi:** 17 Aralık 2026 · **Kabul edilmiş temel:** M00 · **Aktif aşama:** M01 — mimari ve sorumluluk denetimi (kod denetimi sürüyor).

[Proje vizyonu](#proje-vizyonu) · [Mimari](#mimari) · [Mevcut durum](#mevcut-durum) · [Yol haritası](#yol-haritası) · [Çalıştırma](#çalıştırma-ve-doğrulama) · [Arşiv](#mühendislik-arşivi) · [English](#english-overview)

---

[Hydronom: Bir otonom araç nasıl karar verir? · Türkçe giriş makalesi (PDF)](docs/architecture/Hydronom-Makale.pdf) · [LaTeX](docs/architecture/Hydronom-Makale.tex)

[Tek bir zekâ gibi davranmak · Mimari karar belgesi (PDF)](docs/architecture/Hydronom.pdf) · [LaTeX](docs/architecture/Hydronom.tex) · [0020 / TR + EN](archive/development/0020-2026-12-16-cognitive-architecture.md)

## Proje vizyonu

Hydronom, farklı fiziksel yapılara ve görev türlerine uyarlanabilen ortak bir otonomi yazılımı oluşturmaya yönelik bağımsız bir Ar-Ge projesidir. Amaç her araç için sıfırdan otonomi kodu yazmak değil; algılama, durum kestirimi, dünya modeli, görev, karar, kontrol, güvenlik, haberleşme, simülasyon ve operasyon yönetimi için yeniden kullanılabilir bir çekirdek geliştirmektir.

Hedef uygulamalar:

- Su üstü: araştırma, çevresel ölçüm, uzun süreli gözlem ve otonom seyir (USV).
- Su altı: gözlem, haritalama, araştırma ve ROV/AUV uygulamaları.
- Kara: arazi, tarım, mobil robotik ve endüstriyel otomasyon.
- Hava: sivil gözlem ve araştırma platformları.
- Deneysel uzay robotikleri ile benzer kontrol ve simülasyon araştırmaları.

Bunlar mimari hedeflerdir; tamamının fiziksel olarak çalıştığı iddia edilmez. Araç profili, koordinat sistemi, dinamik model, sensörler, aktüatörler, kısıtlar ve görev davranışları değişebilir. Ortak çekirdek bu farklılıkları açık sözleşmeler üzerinden taşımalıdır. Her yeni araç sınıfı ayrı doğrulama ve kabul gerektirir.

Hydronom, herhangi bir üniversite kulübünün veya yarışma organizasyonunun resmi ürünü olmayan bağımsız bir araştırma projesidir. **TYDRONOM** ile aynı proje değildir: Hydronom araştırma çekirdeği ve teknoloji geliştirme ortamı; TYDRONOM ise ayrı bir profesyonel ürün vizyonudur. Kodun görünür olması tek başına kullanım veya katkı izni anlamına gelmez; [katkı kuralları](CONTRIBUTING.md) ve [güvenlik politikası](SECURITY.md) geçerlidir.

## Mimari

**Hedef davranış (K01–K11).** Her araç aynı görev niyetine ve izlenebilir ortak duruma bağlı sürekli süreçlerle çalışır. Bilişsel mimari M02'de veri kökeni ve karar sürümlerini, M05'te füzyon ve JEPA'yı, M06'da PINN, LNN/CfC, RL ve nöro-sembolik görev doğrulamasını kapsar. SLM yalnızca öneri sunar. M09 bu yeteneklerin saha olgunluğunu değerlendirir. Bu tasarım kararı mevcut kabul durumunu değiştirmez.

### Bilişsel otonomi (AI ≠ LLM)

[Çok uzmanlı bilişsel mimari ve C01–C10 geliştirme kapıları](docs/architecture/COGNITION.md). İlk uygulama: aynı simülasyon fizik kaydından sabit hız referansı ve sınırlı pencere regresyonu ile geleceğe dönük tahmin ve eşlenmiş hata ölçümü. SLM sadece operatör etkileşimi; JEPA, PINN, Neural ODE/CfC ve RL ayrı, kanıt ve fizik sınırlı uzmanlıklardır. [0042](archive/development/0042-2026-12-17-cognition-foundation.md) uygulaması [0043](archive/development/0043-2026-12-17-cognition-foundation-acceptance.md) ile CI kabulünden geçti. Öğrenilmiş neural model veya fiziksel kontrol yetkisi iddiası yok.

```mermaid
flowchart TB
    Studio["Hydronom Studio<br/>Windows / Linux · Salt okunur v1"]
    Ops["Ops / GroundStation<br/>Mevcut istemciler"]
    Gateway["Gateway<br/>Gözlem ve sürümlü API"]
    Runtime["Hydronom Runtime · C# / .NET<br/>Algı · Füzyon · Dünya · Görev · Karar · Kontrol"]
    Contracts["Hydronom.Contracts<br/>Sürümlü veri sözleşmeleri"]
    HR["HR/1 codec<br/>Canlı taşıma henüz yok"]
    Rust["HydRust · Rust no_std<br/>Çerçeve + bağlantı gözetimi"]
    Adapter["Rust hedef / RTOS adaptörleri<br/>Planlanıyor"]
    Physical["Fiziksel sensörler ve çıkışlar<br/>Donanım kabulü bekleniyor"]
    Sim["Simülasyon / Replay<br/>Mevcut araştırma yolları · denetlenecek"]
    Studio --> Gateway
    Ops --> Gateway
    Gateway --- Contracts
    Runtime --- Contracts
    Gateway --- Runtime
    Sim --> Runtime
    Cognition["Cognition · sim shadow<br/>Baseline + data-fitted motion"]
    Runtime --> Cognition
    Runtime -. "Hedef bağlantı" .-> HR
    HR --- Rust
    Rust -. "Planlanan" .-> Adapter
    Adapter -. "Ayrı kabul gerekir" .-> Physical
```

Kesikli çizgiler tamamlanmamış hedef entegrasyonlarıdır. Gateway–Runtime mevcut gözlem mimarisini gösterir; yukarıdaki çizim tam uçtan uca donanım doğrulaması değildir.

| Katman | Sorumluluk | Güncel durum |
|---|---|---|
| [Hydronom.Core](src/Hydronom.Core) | Ortak durum, görev, kontrol, füzyon, iletişim ve alan modelleri | Mevcut kod; modül bazında denetlenecek |
| [Hydronom.Runtime](src/Hydronom.Runtime) | Üst seviye otonomi ve çalışma zamanı orkestrasyonu | Release derlemesi doğrulandı; davranış ve fiziksel/sim ayrımı denetlenecek |
| [HydRust](hydrust) | Taşınabilir Rust gömülü çekirdek; gelecekte fiziksel I/O, yerel gözetim ve hedef zamanlaması | no_std çekirdek ve HR/1 testli; gerçek adaptörler yok |
| [Hydronom.Contracts](src/Hydronom.Contracts) | UI ve Gateway uygulamasından bağımsız, sürümlü veri sözleşmeleri | Runtime durum sözleşmesi v1 mevcut |
| [HydronomOps.Gateway](src/HydronomOps.Gateway) | Runtime gözlemini operasyon istemcilerine sunar | Yerel HTTP durum endpoint'i testli; kimlik doğrulaması bekliyor |
| [Hydronom.Studio.Client](src/Hydronom.Studio.Client) | Sözleşme, bağlantı ve veri tazeliği doğrulaması | Windows/Linux HTTP sözleşme testleri geçti |
| [Hydronom Studio](src/Hydronom.Studio) | Windows ve Linux masaüstü gözlem/operasyon uygulaması | Salt okunur ilk temel derlendi; gerçek grafik oturumu kabulü bekliyor |
| [GroundStation](src/Hydronom.GroundStation) · [ControlApp](src/Hydronom.ControlApp) · [Ops web](hydronom-ops) | Mevcut operasyon araçları | GroundStation derlendi; tüm işlevler ve alan sınırları yeniden incelenecek |
| [Hydronom.AI](src/Hydronom.AI) | Çok uzmanlı hesaplama ve SLM operatör önerisi; Core ve Runtime ile ortak kanıt | Sim shadow motion karşılaştırma uygulaması; neural modeller araştırma hedefi |
| [Testler](tests) | Sözleşme, entegrasyon, regresyon ve smoke senaryoları | Seçilmiş temel testler geçti; tüm suite kabulü M01'de |

### Değişmez mühendislik kararları

1. Üst seviye sistem C#/.NET; yeni gömülü kontrol, yerel sürücüler ve fiziksel I/O Rust/HydRust tarafında geliştirilir. İşletim sistemi ve üçüncü taraf bağımlılıkları için bu dil kararı bir yeniden yazma talebi değildir.
2. Pico, Python hub ve eski C/native köprüleri emekliye ayrılmıştır. Yeni aktif proje bu eski bileşenleri kaynak hedefi olarak kullanmaz; geçmiş [arşivde](archive/legacy) korunur.
3. Referans donanım, çekirdeğin zorunlu bağımlılığı değildir. [D315-1 / Jetson AGX Orin 64GB](hydrust/docs/reference-d315.md) yalnızca ilk hedef adayımızdır. Linux ve SPE/FreeRTOS ayrı çalışma alanlarıdır; özel BSP, pin erişimi, firmware ve IVC doğrulaması yapılmadan fiziksel I/O hazır sayılmaz.
4. UI, Gateway ve AI fiziksel çıkışın otoritesi değildir. Üst seviye komut yetkisi, gömülü yerel koşullar ve bağımsız güvenlik kabulü tasarlanıp doğrulanmadan gerçek çıkış etkinleştirilmez.
5. Simülasyon, replay ve fiziksel operasyon açıkça ayrılır. Sentetik veya eski veri fiziksel ölçüm gibi gösterilemez.
6. Bir bileşenin klasörünün, arayüzünün veya ekranının var olması o işlevin tamamlandığı anlamına gelmez. Aktif kaynakta boş/yorumdan ibaret modüller ve geçici sahte başarı yolları tutulmaz.

Ayrıntı: [ARCHITECTURE.md](ARCHITECTURE.md) · [HydRust](hydrust/README.md) · [HR/1](hydrust/docs/hr1.md) · [Studio](src/Hydronom.Studio/README.md)

## Mevcut durum

[0022](archive/development/0022-2026-12-16-runtime-mode-boundary.md) ile ana Runtime executable yalnız açıkça seçilmiş `Simulation:Mode=Sim` modunda çalışacak biçimde sınırlandırıldı; Real, Hybrid, Replay ve eksik/bilinmeyen modlar reddedilir. Bağımsız replay araçları korunur. CI kabulü [0023](archive/development/0023-2026-12-16-runtime-mode-boundary-acceptance.md) ile tamamlandı.

**Doğrulama sınırı:** Son kabul edilen kod `112a93adbb637b6d3d29bce62fc980a4ce6392f6`, [PR #23](https://github.com/TunahanDso/Hydronom/pull/23) ile main'e `983d5443efc2ba0a233b0864454648927389ec6b` olarak alındı. [0043](archive/development/0043-2026-12-17-cognition-foundation-acceptance.md) test ve merge ağaçlarını doğrular. Önceki füzyon zaman kanıtı kabulü [0041](archive/development/0041-2026-12-17-fusion-temporal-evidence-acceptance.md). Önceki sensör ölçüm kökeni kabulü [0039](archive/development/0039-2026-12-17-simulation-sensor-provenance-acceptance.md). Önceki dünya/plan otoritesi kabulü [0037](archive/development/0037-2026-12-17-runtime-world-authority-acceptance.md). Önceki görev otoritesi kabulü [0035](archive/development/0035-2026-12-17-runtime-task-authority-acceptance.md). Önceki algı-karar kabulü [0033](archive/development/0033-2026-12-17-perception-decision-evidence-acceptance.md). Önceki aktüasyon kabulü [0031](archive/development/0031-2026-12-17-simulation-actuation-gate-acceptance.md). Önceki durum sahipliği kabulü [0029](archive/development/0029-2026-12-17-simulation-control-state-acceptance.md). Önceki hareket kabulü [0027](archive/development/0027-2026-12-16-movement-acceptance.md). Önceki TCP kabulü [0019](archive/development/0019-2026-12-16-bounded-tcp-transport-acceptance.md). Önceki kabuller [0017](archive/development/0017-2026-12-16-runtime-lifetime-acceptance.md), [0015](archive/development/0015-2026-12-16-smoke-suite-acceptance.md), [0012](archive/development/0012-2026-12-16-cleanup-acceptance.md) ve [0005](archive/development/0005-2026-12-16-foundation-acceptance.md). README yol haritası, mevcut kodda yeni yetenek oluşturmaz.

| Doğrulama | Son kayıt |
|---|---|
| Depo politika denetimi | ✅ Windows + Linux; kabul anında 948 aktif takip edilen yol |
| .NET Runtime Release | ✅ Windows + Linux |
| GroundStation Release | ✅ Windows + Linux |
| Studio Release | ✅ Windows + Linux |
| Gateway ve Studio sözleşme derlemesi | ✅ Windows + Linux |
| Runtime gerçek süreç çalışma modu reddi | ✅ Windows + Linux; 6 ret koşulu, açık Sim ve external pose opt-in config kontrolü |
| Gerçek yerel Gateway HTTP entegrasyonu | ✅ Her işletim sisteminde 14 koşul |
| HydRust host testleri (9 test) ve host-link örneği | ✅ Ubuntu CI |
| ARMv7-R no_std hedef kontrolü | ✅ Derleme kontrolü; firmware/flash doğrulaması değil |
| C#–Rust HR/1 protokol sözleşmesi | ✅ Ortak smoke testi |
| Tam çözüm Release derlemesi (44 proje) | ✅ Windows + Linux; 0 hata, 0 uyarı; uyarılar hata sayılır |
| 32 bağımsız smoke uygulaması + Studio canlı Gateway sözleşmesi | ✅ Windows + Linux; her sistemde 32/32 + 1/1 |
| Ops web temiz kurulum ve derleme | ✅ Ubuntu CI |
| 35 smoke projesinin envanteri | ✅ Otomatik envanter guard; 33 yazılım testi geçti, seri RF ve etkileşimli TCP replay ayrı sınıflandırıldı |
| Gerçek Studio pencere/grafik oturumu | ⬜ Bekliyor |
| Canlı HydRust–Runtime taşıma, Jetson BSP, HIL | ⬜ Bekliyor |
| Fiziksel sensörler, çıkışlar, zamanlama ve saha kabulü | ⬜ Bekliyor |

CI kanıtı: [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49919921669) · [HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/runs/49919921679).

**Şu anda gerçek bir araca bağlanmaya hazır bir ürün veya güvenlik sertifikalı denetleyici değildir.** Studio yerel ve salt okunurdur. Gateway kimlik doğrulamasına sahip değildir; güvenilmeyen ağlara açılmamalıdır. HR/1 CRC hata tespiti sağlar, kimlik doğrulaması sağlamaz. HR/1'de aktüatör komut mesajı henüz yoktur.

---

## Yol haritası

Bu bölüm tek yetkili geliştirme kontrol listemizdir. İş kimlikleri ve kabul ölçütleri sonraki güncellemelerde korunur. Bir iş parçalara ayrılırsa yeni kimlik eklenir; geçmişteki kabul kanıtı değiştirilmez.

**Durum anahtarı:** ✅ `[x]` tamamlandı ve belirtilen kapsamda doğrulandı · 🟠 `[ ]` yapılıyor (gerçekten başlamış çalışma) · ⬜ `[ ]` yapılacak · ⛔ `[ ]` bağımlılık/donanım nedeniyle bloke. Aşama etiketi, altındaki tüm maddelerin başladığı anlamına gelmez. Yüzde veya bitiş tarihi, ölçülmüş iş kapsamı yokken verilmez.

| Aşama | Odak | Durum | Başlama koşulu |
|---|---|---|---|
| M00 | Temel yeniden yapılanma | ✅ Kabul edildi | — |
| M01 | Mimari, bağımlılık ve test denetimi | 🟠 Yapılıyor — kod denetimi | M00 |
| M02 | Ortak veri sözleşmeleri ve sim/fiziksel ayrımı | ⬜ Yapılacak | M01 |
| M03 | HydRust platform bağımsız çalışma ve taşıma | ⬜ Yapılacak | M02 |
| M04 | Yetki, bağlantı güvenliği ve emniyet | ⬜ Yapılacak | M02–M03 |
| M05 | Sensörler, zaman ve durum kestirimi | ⬜ Yapılacak | M02–M04 |
| M06 | Dijital ikiz, görev, karar ve kontrol | ⬜ Yapılacak | M02–M05 |
| M07 | Studio operasyon merkezi | ⬜ Yapılacak (ilk temel M00'da) | M02; kontrol için M04 ve M06 |
| M08 | HIL, referans donanım ve alternatif hedef | ⛔ Fiziksel kabul bekliyor | M03–M06 ve donanım |
| M09 | Çoklu araç, AI, dağıtım ve saha olgunluğu | ⬜ Yapılacak | Önceki kabul kapıları |

### M00 — Sağlam temel | ✅ Kabul edildi

- [x] **M00.01** Aktif ve tarihsel kodu ayır; Pico/Python/C native kaynaklarını arşivle.
- [x] **M00.02** 166 tamamen yorumdan oluşan C# dosyasını aktif ağaçtan çıkar; eski algoritmaları tarihsel kayıtta koru.
- [x] **M00.03** Eski C sensör köprüsü ve PCA doğrudan donanım yolunu kaldır; gereksiz bağımlılıkları temizle.
- [x] **M00.04** Takip edilen bağımlılık, IDE ve derleme çıktılarını temizle; depo denetimi ekle.
- [x] **M00.05** HydRust no_std temelini, sınırlandırılmış HR/1 codec'ini ve yerel link gözetimini kur.
- [x] **M00.06** Rust ve C# ortak protokol vektörünü ve smoke testini doğrula.
- [x] **M00.07** D315 referansını, Linux/SPE ayrımını ve donanım kabul koşullarını belgele.
- [x] **M00.08** Gateway durum sözleşmesi v1 ve Studio.Client salt okunur HTTP yolunu oluştur.
- [x] **M00.09** Studio'nun Windows/Linux masaüstü temelini oluştur; bağlantı, veri yokluğu, tazelik ve hata durumlarını gerçek sözleşmeden göster.
- [x] **M00.10** İki işletim sisteminde derleme, Gateway entegrasyonu ve Rust/.NET testlerini geçir.
- [x] **M00.11** Test edilen ağacı main'e birleştir; arşivde kabul kanıtlarını sakla.

**Kabul:** [0001–0005 kayıtları](archive/development/INDEX.md). Bu aşama yalnızca yazılım temeli kabulüdür; fiziksel sistem ve tüm eski modüller kabul edilmiş değildir.

### M01 — Mimari ve sorumluluk denetimi | 🟠 Yapılıyor

- [x] **M01.01** Aşamaları, iş kimliklerini, bağımlılıkları, kabul kapılarını ve değişiklik kayıt düzenini README'de tanımla ([0006](archive/development/0006-2026-12-16-roadmap.md)).
- [x] **M01.02** Aktif kaynak ağacının modül envanterini ve hedefli sahiplik denetimini çıkar ([0007](archive/development/0007-2026-12-16-module-audit.md)); tam algoritma doğrulaması M01.04–M01.08'de.
- [x] **M01.03** 43 proje referansını, sürümleri, döngü ve çözüm üyeliğini çıkar; 6 eksik projeyi ekle ve üyelik denetimini kur ([0007](archive/development/0007-2026-12-16-module-audit.md), [0008](archive/development/0008-2026-12-16-legacy-boundary-cleanup.md)).
- [ ] 🟠 **M01.04 — ŞİMDİKİ İŞ:** Runtime'ın mevcut başlangıç/kapanış, sensör, karar, limiter, aktüatör ve simülasyon yollarını uçtan uca denetle. Başlatma/kapanma sahipliği, kritik servis hatası ve gerçek yerel soket regresyonları kabul edildi; TCP giriş/çıkış kaynak sınırları, tek yazıcı ve gerçek soket regresyonları [0019](archive/development/0019-2026-12-16-bounded-tcp-transport-acceptance.md) ile kabul edildi; [0024](archive/development/0024-2026-12-16-state-authority.md) ham aday ve eşzamanlı yazma kontrollerini ekler. Kaynak kökeni, gerçek süreç sinyali, command listener ve kalan kontrol/sensör incelemesi açık ([0017](archive/development/0017-2026-12-16-runtime-lifetime-acceptance.md)).
- [ ] 🟠 **M01.05** Gömülüye ait olup C# içinde kalan düşük seviyeli fiziksel sorumlulukları belirle; yalnızca güvenli geçiş planıyla taşı veya emekliye ayır.
- [ ] **M01.06** Ulaşılmayan, mükerrer, geçici, sahte ve kullanılmayan kodları test/çağrı kanıtıyla ayır; çalışan yolu doğrulanmış alternatif olmadan kaldırma.
- [ ] 🟠 **M01.07** Konfigürasyon, araç profili, varsayılan değer ve simülasyon başlangıç koşullarını denetle. Mod için tek config kaynağı, deterministik yükleme ve gerçek süreç ret testi eklendi ([0022](archive/development/0022-2026-12-16-runtime-mode-boundary.md), [0023 kabulü](archive/development/0023-2026-12-16-runtime-mode-boundary-acceptance.md)).
- [ ] 🟠 **M01.08** Tam çözümü ve dışarıda kalan aktif projeleri Windows/Linux'ta derle; eski smoke testleri envanterle, çalıştır ve her sonucunu kaydet. 44 proje Windows/Linux Release derlemesi 0 hata/0 uyarı, 32/32 bağımsız smoke ve 1/1 canlı Gateway/Studio geçti; donanımlı seri RF ile etkileşimli TCP replay ayrı doğrulama bekliyor ([0017](archive/development/0017-2026-12-16-runtime-lifetime-acceptance.md)).
- [ ] **M01.09** Katman bağımlılığı ve sahte başarı davranışları için otomatik mimari regresyon kuralları ekle.
- [ ] **M01.10** Kalan borçları önem ve bağımlılık sırasına koy; mimari kararlar ve doğrulama raporuyla main'e kabul et.

**Kabul kapısı:** Aktif proje/modül envanteri, çağrı ve bağımlılık haritası, donanım sahipliği matrisi, tam derleme/test sonucu ve gerekçeli açık borç listesi mevcut olmalı. Çözülmemiş kritik hata üzerine yeni fiziksel işlev kurulmaz.

### M02 — Ortak veri sözleşmeleri ve operasyon ayrımı | ⬜ Yapılacak

- [ ] **M02.01** Sürümlü ölçüm, sağlık, zaman, durum, kaynak kimliği ve kalite sözleşmelerini C# ve Rust için tanımla.
- [ ] **M02.02** SI birimleri, referans çerçeveleri, eksen yönleri, koordinat dönüşümleri, belirsizlik ve eksik veri anlamını açıkça belirle.
- [ ] **M02.03** Simülasyon, replay ve gerçek cihaz modları için birbirinden ayrılmış giriş/çıkış yolu ve açık kaynak işaretlemesi kur.
- [ ] **M02.04** Araç profilini yetenek, sensör, aktüatör, geometri, dinamik, limit ve emniyet yapılandırmalarına ayır; şema doğrulaması ekle.
- [ ] **M02.05** HR/1 status ve sensor sample yük biçimlerini, boyut sınırlarını ve sürüm uyumluluğunu belirle.
- [ ] **M02.06** İki dilde aynı golden vector, bozuk veri, sınır değer, zaman ve sürüm testleri geliştir.
- [ ] **M02.07** Eski mesaj yolları için açık uyumluluk/geçiş planı oluştur; aynı verinin birden çok gerçeğe dönüşmesini engelle.

**Kabul kapısı:** İki dilde ortak şema ve regresyon testleri; geçersiz veya belirsiz verinin otomatik reddi, kaynak modunun doğru taşınması ve belgeyle uyum.

### M03 — HydRust çalışma ortamı ve taşıma | ⬜ Yapılacak

- [ ] **M03.01** no_std çekirdeğinde hedef bağımsız saat, yerel durum, zaman bütçesi, hata ve yaşam döngüsü arayüzlerini olgunlaştır.
- [ ] **M03.02** Sınırlı kuyruk/tampon, taşma politikası, deterministik hata davranışı ve bellek bütçesi testlerini oluştur.
- [ ] **M03.03** Fiziksel I/O yerine önce Rust host test adaptörüyle Runtime–HydRust çift yönlü gözlem ve replay entegrasyonu yap.
- [ ] **M03.04** Linux AArch64 adaptörü için cihaz keşfi, zaman damgası, taşıma, kopma/yeniden bağlanma ve teşhis yaşam döngüsünü uygula.
- [ ] **M03.05** IVC, UART veya CAN gibi farklı taşıma türlerinin çekirdeği değiştirmeden eklenebileceği sınırlı adaptör sınırlarını doğrula.
- [ ] ⛔ **M03.06** D315/SPE için kesin BSP sürümü, IVC örneği, açılış, linker/ABI, pin yetkisi ve kurtarma koşullarını gerçek donanımda incele.
- [ ] **M03.07** FreeRTOS/SPE adaptörünü ancak M03.06 kabulünden sonra geliştir; fiziksel çıkış erişimi bu aşamada verilmez.
- [ ] **M03.08** Hata, restart, gecikme, sıra, kayıp ve yük senaryolarını ölç; çekirdeğin hedefe bağımlı hâle gelmediğini test et.

**Kabul kapısı:** Host üzerinde gerçek sözleşmeli Runtime–HydRust veri akışı, sınırlandırılmış kaynak kullanımı, hata/restart testi. Fiziksel BSP işi ayrı kanıtlanır; no_std cross-check bir firmware kabulü sayılmaz.

### M04 — Bağlantı güvenliği, komut otoritesi ve emniyet | ⬜ Yapılacak

- [ ] **M04.01** Tehdit modeli, güven sınırları ve yerel/uzak kimlik doğrulama gereksinimlerini tanımla.
- [ ] **M04.02** Gateway erişim politikasını, yetkileri ve güvenli oturum/taşıma kurallarını uygula; güvenilmeyen erişimi reddet.
- [ ] **M04.03** Runtime–HydRust için doğrulanmış oturum, mesaj bütünlüğü ve yeniden oynatma/oturum yenileme politikası belirle.
- [ ] **M04.04** Komut yaşam döngüsü, tek yetki kaynağı, zaman sınırı, iptal ve onay/ret sözleşmelerini oluştur; önce simülasyonda doğrula.
- [ ] **M04.05** Yerel gözetim, watchdog, bağlantı kaybı, güvensiz durum, arming/disarming ve bağımsız durdurma gereksinimlerini araç bazında tasarla.
- [ ] **M04.06** Hatalı giriş, kopma, eski veri, yetkisizlik, süreç çökmesi ve yeniden başlatma testlerini ekle.
- [ ] **M04.07** Fiziksel çıkış yetkisi için bağımsız risk incelemesi ve donanım güvenlik kabul kapısını tanımla; bu kabul tamamlanmadan gerçek çıkış kapalı kalır.

**Kabul kapısı:** Denetlenebilir yetki zinciri; yetkisiz, geçersiz, eski veya kayıp veri fiziksel çıktı yetkisi vermez. Simülasyon regresyonu ve bağımsız güvenlik incelemesi gerekir; fiziksel kabul M08'de.

### M05 — Sensör, zaman eşleme, füzyon ve dünya modeli | ⬜ Yapılacak

- [ ] **M05.01** Sensör veri sözleşmelerine göre IMU/GNSS ve uygun ölçüm adaptörlerini önce kayıt/replay ile doğrula.
- [ ] **M05.02** Hedefin sunduğu zaman, örnekleme, kalibrasyon, birim dönüşümü ve doğruluk kaynaklarını ayrı ayrı belgeleyip test et.
- [ ] **M05.03** Sağlık, veri kaybı, gecikme, stale, kalite ve sensör ayrışması durumlarını hesapla; otomatik uydurma değeri kaldır.
- [ ] **M05.04** Füzyon ve durum kestirimi için mevcut algoritmaları deterministik senaryolar ve ölçülebilir hata metrikleriyle denetle.
- [ ] **M05.05** LiDAR, görüntü, sonar veya diğer algı kaynaklarını hedefin gerçekten sunduğu yetenekler doğrultusunda ekle.
- [ ] **M05.06** Dünya modelinde gözlem kaynağı, zaman, belirsizlik, engeller ve geçerlilik ayrımını açıkça taşı.
- [ ] **M05.07** Sensör arızası ve kısıtlı veri koşullarında güvenli gerileme davranışını test et.

**Kabul kapısı:** Gerçek kayıt veya bağımsız simülasyon gerçeği ile karşılaştırılabilir kestirim sonuçları; veri kaybında açık sağlık durumu; testle kanıtlanmamış sensör destek iddiası yok.

### M06 — Simülasyon, görev, karar, kontrol ve dijital ikiz | ⬜ Yapılacak

- [ ] **M06.01** Simülasyon saatini ve deney tekrarlanabilirliğini belirle; replay ile fiziksel zamanı ayır.
- [ ] **M06.02** Araç profilleriyle dinamik/kinematik modelini değiştirilebilir hâle getir; 6-DoF, kara ve farklı araç ihtiyaçlarını ayrı değerlendir.
- [ ] **M06.03** Görev yaşam döngüsü, bağımlılıklar, öncelik, başarısızlık, duraklama ve güvenli iptal davranışını doğrula.
- [ ] **M06.04** Yol/görev planlama ve karar katmanında açık kısıtlar, ölçülebilir sonuçlar ve neden kayıtlarını oluştur.
- [ ] **M06.05** Üst seviye kontrol, aktüatör tahsisi, limitler ve araç dinamiği sorumluluklarını ayrı tut; geri besleme ve sınır testlerini yap.
- [ ] **M06.06** Dijital ikiz ile gerçek kayıt/replay verisi arasındaki farkları ve model doğrulama metriklerini çıkar.
- [ ] **M06.07** Sivil görev senaryoları, rastlantısal hata koşulları, uzun süreli simülasyon ve regresyon suite'ini oluştur.

**Kabul kapısı:** Tanımlı araç/senaryo bazında tekrar üretilebilir SIL sonuçları ve hata durumları; kontrol yetkisi fiziksel kabul verilmedikçe simülasyonla sınırlı.

### M07 — Hydronom Studio operasyon merkezi | ⬜ Yapılacak

İlk salt okunur ekran M00'da tamamlandı; aşağıdaki özellikler henüz geliştirilmiş değildir.

- [ ] **M07.01** Gerçek Windows/Linux grafik oturumu ve erişilebilirlik, boyutlandırma, hata durumları, klavye kullanımını test et.
- [ ] **M07.02** Bağlantı ve araç keşfi/kimliği, veri tazeliği ve telemetri oturumları için yalnızca gerçek sözleşmeli ekranlar ekle.
- [ ] **M07.03** Durum/geometri, sensör sağlık ve teşhis ekranlarını gerçek veriye bağla.
- [ ] **M07.04** Zaman serisi, log, olay, senaryo replay ve veri dışa aktarma yeteneklerini sınırlandırılmış kaynak bütçesiyle ekle.
- [ ] **M07.05** Araç profili ve konfigürasyon inceleme, doğrulama ve değişiklik farkı gösterimini oluştur.
- [ ] **M07.06** Dünya/simülasyon görünümü, görev akışı, telemetri ve dijital ikiz ekranlarını doğrulanmış sözleşmelerle birleştir.
- [ ] **M07.07** M04 ve M06 kabulünden sonra yetki denetimli görev/komut işlemlerini önce simülasyon için sun; fiziksel yetkiyi ayrı tut.
- [ ] **M07.08** Windows/Linux sürüm paketleme, güncelleme, sürüm uyumluluğu ve kurulum kabulü oluştur.
- [ ] **M07.09** Ops web, GroundStation ve ControlApp yeteneklerini karşılaştır; yalnızca doğrulanmış ikame sonrası birleştir veya arşivle.

**Kabul kapısı:** Her ekran gerçek kaynak/sözleşmeye dayanır; bağlantı ve yetki durumunu doğru gösterir. İşlevin gerçek entegrasyon testi ve iki işletim sisteminde UI kabulü bulunur.

### M08 — Referans donanım, HIL ve taşınabilirlik | ⛔ Donanım kabulü bekliyor

- [ ] **M08.01** D315-1 donanım revizyonu, Jetson modül SKU'su, BSP, desteklenen çevre birimleri ve güvenlik gereksinimlerini kesinleştir.
- [ ] **M08.02** Rust firmware/host adaptör entegrasyonunu, yeniden başlatma ve geri dönüş yolunu gerçek hedefte doğrula.
- [ ] **M08.03** İlk read-only canlı sensör/sağlık veri zincirini ayrı bir kontrollü test ortamında doğrula.
- [ ] **M08.04** Ölçümlü zamanlama, yük, bellek, kuyruk, gecikme dağılımı, güç ve sıcaklık davranışını kaydet.
- [ ] **M08.05** Bağımsız emniyet gereksinimleri ve test tezgâhı kabulünü tamamla; güvenli donanım interlock'ları doğrulanmadan çıkış testi yapılmaz.
- [ ] **M08.06** Kontrollü HIL ve cihaz bazında kabul testleri; yalnızca yetkili ve emniyetli test planı kapsamında fiziksel çıkış doğrulaması.
- [ ] **M08.07** Jetson olmayan ikinci bir Linux/RTOS hedef adaptöründe çekirdek değişmeden aynı sözleşme testlerini çalıştır.
- [ ] **M08.08** Tüm sistem için kayıtlı donanım, firmware, konfigürasyon, test sonuçları ve kabul sınırları matrisi oluştur.

**Kabul kapısı:** Gerçek referans cihaz ve en az bir alternatif hedef için ayrı doğrulama; fiziksel çıkış yalnızca kabul edilen cihaz/araç kapsamında. Bir hedefin kabulü tüm platformları kapsamaz.

### M09 — Çoklu araç, AI ve ürün olgunluğu | ⬜ Yapılacak

- [ ] **M09.01** Çoklu araç kimliği, ayrı oturumlar, yetki, telemetri ve ortak zaman politikası.
- [ ] **M09.02** Paylaşılan görev ve dünya bilgisi için açık dağıtık haberleşme, bağlantı kaybı ve çelişki davranışları.
- [ ] **M09.03** AI yeteneklerini açık veri sözleşmeleri, ölçülebilir doğrulama ve açıklanabilir karar desteğiyle olgunlaştır; doğrudan fiziksel çıkış yetkisi verme.
- [ ] **M09.04** Gerekli olduğunda GPU hızlandırmasını hedefe özgü adaptörle değerlendir; CPU geri dönüş ve ölçümlü performans karşılaştırması.
- [ ] **M09.05** Sivil uçtan uca görev senaryoları, uzun süreli çalışma, gözlemlenebilirlik ve güncelleme/geri dönüş testleri.
- [ ] **M09.06** Platform ve sürüm destek matrisi, API/firmware uyumluluğu, dağıtım belgeleri ve bilinen kısıtları yayımla.
- [ ] **M09.07** Her desteklenen kullanım için belgeli saha kabulü ve bakım süreci; olgunlaşan araştırma yeteneklerini ayrı ürün kararlarıyla ilişkilendir.

**Kabul kapısı:** Ölçülmüş saha ve laboratuvar sonuçları, izlenebilir sürüm/konfigürasyon ve geri dönüş. Araştırma prototipi, kabul edilmiş ürün ve güvenlik sertifikası terminolojik olarak ayrı tutulur.

---

## Bir sonraki güncelleme nasıl ilerleyecek?

1. **M01.04–M01.05** gerçek Runtime akışını ve kalan gömülü sınırını denetle; envanter ve 44 proje grafiği güncel; TCP taşıma sınırları kabul edildi; Sim dışı ana executable modlarının startup reddi kabul edildi; ham aday ve eşzamanlı kayıt kontrolleri [0025](archive/development/0025-2026-12-16-state-authority-acceptance.md) ile kabul edildi. [0026](archive/development/0026-2026-12-16-movement-provenance.md) hareket kaynağı ve zamanını Gateway'e taşır. [0027](archive/development/0027-2026-12-16-movement-acceptance.md) ile kabul edildi. Sim kontrol durumunun tek yazarlı sahipliği [0028](archive/development/0028-2026-12-17-simulation-control-state.md) ile ayrıştırıldı ve [0029](archive/development/0029-2026-12-17-simulation-control-state-acceptance.md) ile CI kabulü tamamlandı; tanısal füzyon ayrı kalır. Scheduler/limiter/aktüatör son yetki kapısı [0030](archive/development/0030-2026-12-17-simulation-actuation-gate.md) ile ayrıştırıldı ve [0031](archive/development/0031-2026-12-17-simulation-actuation-gate-acceptance.md) ile CI kabul edildi. Algıdan karara kanıt zinciri [0032](archive/development/0032-2026-12-17-perception-decision-evidence.md) ile eklendi ve [0033](archive/development/0033-2026-12-17-perception-decision-evidence-acceptance.md) ile kabul edildi. Görev revizyonu ve senaryo/command otoritesi [0034](archive/development/0034-2026-12-17-runtime-task-authority.md) ile ayrıştırıldı ve [0035](archive/development/0035-2026-12-17-runtime-task-authority-acceptance.md) ile CI kabulü tamamlandı. Dünya ve planlama sahipliği [0036](archive/development/0036-2026-12-17-runtime-world-authority.md) ile ayrıştırıldı ve [0037](archive/development/0037-2026-12-17-runtime-world-authority-acceptance.md) ile CI kabul edildi. Upstream sensör ölçüm kökeni ve tek dünya capture'lı LiDAR [0038](archive/development/0038-2026-12-17-simulation-sensor-provenance.md) ile uygulandı ve [0039](archive/development/0039-2026-12-17-simulation-sensor-provenance-acceptance.md) ile CI kabul edildi. Füzyon kohortu ve bileşen zaman kanıtı [0040](archive/development/0040-2026-12-17-fusion-temporal-evidence.md) ile uygulandı ve [0041](archive/development/0041-2026-12-17-fusion-temporal-evidence-acceptance.md) ile CI kabul edildi. [0042](archive/development/0042-2026-12-17-cognition-foundation.md) ile C01 bilişsel ortak sözleşme ve sim shadow enjeksiyonu uygulandı ve [0043](archive/development/0043-2026-12-17-cognition-foundation-acceptance.md) ile CI kabulü tamamlandı; [C01–C10 mimari ve kabul kapıları](docs/architecture/COGNITION.md) M02/M05/M06/M09'a bağlandı. Sıradaki iş sensör yaşam döngüsü/ayar sınırları ve dış telemetry bileşen projeksiyonu.
2. **M01.06–M01.08** kalan kod/konfigürasyon borçlarını ve test sonuçlarını kaydet.
3. Açık bulguları önceliklendir; küçük ve geri alınabilir değişiklikler tasarla.
4. İlgili otomatik testleri ekle ve tam kabul testini çalıştır.
5. README'de yalnızca kabul edilen işlerin kutusunu işaretle. Bir sonraki işe geçildiğini gerçek durumuyla belirt.
6. Türkçe + İngilizce numaralı arşiv raporunu commit'e dahil et; başarı koşulları geçince main'e birleştir.

Bir aşama büyükse birden fazla PR ile parçalanabilir. Aynı anda birbirinden bağımsız araştırma işleri yapılabilir; ancak bağımlı işin kabul kapısı atlanmaz. Donanım yokluğunda host/SIL araştırması devam edebilir, fiziksel kabul bayrağı yeşile dönmez.

## Çalıştırma ve doğrulama

### Gereksinimler

- .NET SDK 8 ve Rust stable/Cargo; PowerShell 7 depo denetimi için.
- Studio'nun gerçek masaüstü çalışması için desteklenen Windows/Linux grafik ortamı (Linux'ta X11/XWayland).
- Test veya salt okunur gözlem için Jetson kartı gerekmez.

**Gateway ve Studio:** İki terminalde, depo kökünden:

```sh
dotnet run --project src/HydronomOps.Gateway -- --urls http://127.0.0.1:5186
```

```sh
dotnet run --project src/Hydronom.Studio
```

Studio'da Monitor düğmesine bas. Varsayılan yerel Gateway çalışmıyorsa veri yokluğu/hata gösterilir; Runtime yoksa bağlı araç raporlanmaz. Bu komutlar fiziksel kontrol başlatmaz. Sadece yerel erişim kullan; Gateway'i güvenilmeyen ağa açma.

### Mevcut kabul kontrolleri

```sh
pwsh -File scripts/check-repository.ps1
dotnet build src/Hydronom.Runtime/Hydronom.Runtime.csproj -c Release
dotnet build src/Hydronom.GroundStation/Hydronom.GroundStation.csproj -c Release
dotnet build src/Hydronom.Studio/Hydronom.Studio.csproj -c Release
dotnet build tests/Hydronom.Studio.ContractSmokeTest/Hydronom.Studio.ContractSmokeTest.csproj -c Release
dotnet run --project tests/Hydronom.Studio.ContractSmokeTest -- http://127.0.0.1:5186
dotnet run --project tests/Hydronom.HydRust.ContractSmokeTest
cargo test --manifest-path hydrust/Cargo.toml --locked
cargo run --manifest-path hydrust/Cargo.toml --example host_link --locked
rustup target add armv7r-none-eabi
cargo check --manifest-path hydrust/Cargo.toml --target armv7r-none-eabi --locked
```

Studio HTTP testi için yerel Gateway ayrı terminalde çalışıyor olmalıdır. ARMv7-R kontrolü yalnızca hedef derleme uyumluluğunu test eder; firmware oluşturma, flash veya gerçek zaman testi değildir. Kalan testlerin çalıştırılması ve raporlanması M01'in işidir.

## Mühendislik arşivi

Her tutarlı güncelleme grubu, kaynak değişikliğiyle beraber [iki dilli geliştirme arşivine](archive/development/INDEX.md) yazılır.

| Kayıt | Ne değişti? |
|---|---|
| [0001](archive/development/0001-2026-12-16-hydrust-foundation.md) | HydRust taşınabilir temel, HR/1, D315 referansı, Pico/Python emekliliği |
| [0002](archive/development/0002-2026-12-16-ci-validation.md) | Rust, ARMv7-R ve C# CI kanıtı |
| [0003](archive/development/0003-2026-12-16-foundation-studio.md) | Yapısal temizlik, C köprüsünün emekliliği, Studio |
| [0004](archive/development/0004-2026-12-16-guard-finding.md) | Kalite denetiminin yakaladığı tarihsel karar modülü |
| [0005](archive/development/0005-2026-12-16-foundation-acceptance.md) | Windows/Linux, HydRust kabulü ve main birleşimi |
| [0006](archive/development/0006-2026-12-16-roadmap.md) | README ve kimliklendirilmiş aşamalı yol haritası |
| [0007](archive/development/0007-2026-12-16-module-audit.md) | Modül envanteri ve proje grafiği |
| [0008](archive/development/0008-2026-12-16-legacy-boundary-cleanup.md) | Eski fiziksel/Python yollarını kaldırma ve tam çözüm CI |
| [0009](archive/development/0009-2026-12-16-legacy-authority-cleanup.md) | Eski sensör kaynakları ve durum yetkisini kaldırma; regresyon testi |
| [0010](archive/development/0010-2026-12-16-retired-twin-cleanup.md) | Eski dijital ikiz köprüsü ve Python arayüz etiketlerinin kaldırılması |
| [0011](archive/development/0011-2026-12-16-telemetry-contract-regression.md) | Hareket telemetrisi ve sağlık özeti ayrımını regresyonla koruma |
| [0012](archive/development/0012-2026-12-16-cleanup-acceptance.md) | PR #9 temizlik kabulü; Windows/Linux, Rust ve web CI; main birleşimi |
| [0013](archive/development/0013-2026-12-16-smoke-inventory.md) | Derleyici uyarıları ve 34 smoke projesi için otomatik envanter |
| [0014](archive/development/0014-2026-12-16-smoke-contract-findings.md) | İlk geniş testte ortaya çıkan üç eski sözleşmenin düzeltilmesi |
| [0015](archive/development/0015-2026-12-16-smoke-suite-acceptance.md) | PR #10 kabulü, 43 proje 0 uyarı/0 hata, 32 yazılım smoke projesi Windows/Linux |
| [0016](archive/development/0016-2026-12-16-runtime-lifetime.md) | Runtime kaynak sahipliği, kritik görev gözetimi ve TCP kapanış regresyonları |
| [0017](archive/development/0017-2026-12-16-runtime-lifetime-acceptance.md) | PR #11 yaşam döngüsü kabulü; 44 proje, 33 yazılım smoke projesi Windows/Linux |
| [0018](archive/development/0018-2026-12-16-bounded-tcp-transport.md) | TCP çerçeve/bayt/bağlantı limitleri, tek yazıcı ve gerçek soket regresyonları |
| [0019](archive/development/0019-2026-12-16-bounded-tcp-transport-acceptance.md) | PR #12 TCP taşıma kabulü; Windows/Linux 32+1 smoke projesi, HydRust ve web başarılı |
| [0020](archive/development/0020-2026-12-16-cognitive-architecture.md) | K01–K11 sürekli otonomi kararları |
| [0021](archive/development/0021-2026-12-16-introductory-article.md) | Türkçe giriş makalesi |
| [0022](archive/development/0022-2026-12-16-runtime-mode-boundary.md) | Runtime çalışma modu sınırı |
| [0023](archive/development/0023-2026-12-16-runtime-mode-boundary-acceptance.md) | PR #13 çalışma modu kabulü; Windows/Linux, HydRust ve web başarılı |
| [0024](archive/development/0024-2026-12-16-state-authority.md) | Durum doğrulaması ve eşzamanlı kayıt |
| [0025](archive/development/0025-2026-12-16-state-authority-acceptance.md) | PR #14 durum güncellemelerinin kabul kanıtı |
| [0026](archive/development/0026-2026-12-16-movement-provenance.md) | Hareket kaynağı ve örnek zamanı |
| [0027](archive/development/0027-2026-12-16-movement-acceptance.md) | PR #15 hareket kaynağı kabulü |

| [0028](archive/development/0028-2026-12-17-simulation-control-state.md) | Sim kontrol durumunun tek yazarlı sahibi |

| [0029](archive/development/0029-2026-12-17-simulation-control-state-acceptance.md) | PR #16 durum sahipliği kabulü; Windows/Linux, HydRust ve web başarılı |

| [0030](archive/development/0030-2026-12-17-simulation-actuation-gate.md) | Sim kontrol komutu yetki kapısı ve doğrudan nötrleme |

| [0031](archive/development/0031-2026-12-17-simulation-actuation-gate-acceptance.md) | PR #17 aktüasyon kapısı kabulü; Windows/Linux, HydRust ve web başarılı |

| [0032](archive/development/0032-2026-12-17-perception-decision-evidence.md) | Perception kaynak zamanı, analysis/intent geçerliliği ve TCP gözlem sınırı |

| [0033](archive/development/0033-2026-12-17-perception-decision-evidence-acceptance.md) | PR #18 algı-karar kanıt zinciri kabulü; Windows/Linux, HydRust ve web başarılı |
| [0034](archive/development/0034-2026-12-17-runtime-task-authority.md) | Görev revizyonu, senaryo yarışları ve stop/command otoritesi |
| [0035](archive/development/0035-2026-12-17-runtime-task-authority-acceptance.md) | PR #19 görev otoritesi kabulü; Windows/Linux, HydRust ve web başarılı |
| [0036](archive/development/0036-2026-12-17-runtime-world-authority.md) | Dünya snapshot revizyonu, plan ve geometri kanıtı |
| [0037](archive/development/0037-2026-12-17-runtime-world-authority-acceptance.md) | PR #20 dünya/plan otoritesi kabulü; Windows/Linux, HydRust ve web başarılı |
| [0038](archive/development/0038-2026-12-17-simulation-sensor-provenance.md) | Sim sensör truth ölçüm kökeni ve tek dünya revizyonlu LiDAR |
| [0039](archive/development/0039-2026-12-17-simulation-sensor-provenance-acceptance.md) | PR #21 sensör ölçüm kökeni kabulü; Linux/Windows 32/32 smoke, HydRust ve web başarılı |
| [0040](archive/development/0040-2026-12-17-fusion-temporal-evidence.md) | Füzyon kohortları ve bileşen ölçüm zamanı |
| [0041](archive/development/0041-2026-12-17-fusion-temporal-evidence-acceptance.md) | PR #22 füzyon zaman kanıtı kabulü; Linux/Windows 32/32 smoke, HydRust ve web başarılı |
| [0042](archive/development/0042-2026-12-17-cognition-foundation.md) | Bilişsel temeller, ortak kanıt, gerçek sim shadow enjeksiyonu, C01–C10 yol haritası; CI kabulü 0043 |
| [0043](archive/development/0043-2026-12-17-cognition-foundation-acceptance.md) | PR #23 C01 kabulü; Linux/Windows 32/32 smoke, LLM kapalı gerçek Sim Runtime karşılaştırma, HydRust ve web başarılı |

Her rapor: **tarih ve temel commit · neden · alternatifler · değişen dosyalar · mimari etkiler · kesin test komutları ve sonuçları · çalıştırılmayan kontroller · risk · geri dönüş · kabul edilen görevler · sonraki görev.**

Her işin bitiş koşulu: uygulanmış kaynak + doğrulama kanıtı + güncellenmiş kontrol listesi + iki dilli rapor. Kod değişikliği gerektiren PR'lar geçerli kabul kontrolleri başarılı olmadan main'e girmez. Sadece belge güncellemeleri de bağlantı/tutarlılık kontrolüyle ve ayrı raporla kaydedilir. Geçmiş raporlar başarısızlıkları gizlemek için değiştirilmez.

[Arşiv ilkeleri](archive/README.md) · [Tarihsel kod](archive/legacy) · [Katkı kuralları](CONTRIBUTING.md) · [Güvenlik](SECURITY.md)

---

## English overview

[Architecture decisions K01–K11 (Turkish PDF)](docs/architecture/Hydronom.pdf) · [English change record](archive/development/0020-2026-12-16-cognitive-architecture.md)


Hydronom is an independent civilian, platform-neutral autonomy research stack. C#/.NET owns high-level autonomy; Rust/HydRust owns the future portable embedded and physical I/O layer. D315-1/Jetson AGX Orin 64GB is a reference target, not a required hardware dependency. Pico, Python and retired native C sources are archived, not active targets.

**Accepted (M00):** structural cleanup, no_std Rust foundation, bounded HR/1 codec and link supervision, cross-language contract smoke test, read-only Studio/Gateway status, Windows/Linux Release builds and live local HTTP checks. No physical board, firmware, HIL, graphical desktop session or certification is claimed.

**Current (M01):** module inventory and declared project graph recorded; retired device-specific serial and Python ingress removed; Runtime lifetime and bounded TCP transport accepted; simulation-only executable boundary accepted (0023); raw candidate validation and atomic submission passed CI (0025). Movement provenance through Gateway passed CI (0027). Simulation control state ownership accepted (0029); diagnostic fusion remains separate. The final simulation actuation authority gate passed CI (0031). Perception-to-decision source evidence passed CI (0033). Task/command revision ownership passed CI (0035). World/plan authority passed CI (0037). Single-capture LiDAR and upstream sensor provenance passed CI (0039). Fusion sample cohorts and component-time evidence passed CI (0041). C01 shared cognition contracts and two shadow motion predictors implemented and CI accepted (0042–0043); [cognitive architecture and C01–C10 research gates](docs/architecture/COGNITION.md). Next: sensor lifecycle/configuration boundaries and external component telemetry projection. **Upcoming:** shared contracts and simulation/physical separation (M02); portable HydRust host and target adapters (M03); authorization and safety gates (M04); sensing and estimation (M05); digital twin, missions and control (M06); Studio operations (M07); hardware/HIL and portability (M08); fleet/AI and deployment maturity (M09).

The Turkish checklist above is the single canonical backlog: task IDs, milestone dependencies and acceptance evidence govern completion. English and Turkish development records preserve the decision, implementation, test evidence, limitations and next step of every increment. An item is never complete solely because corresponding files exist.

**Hydronom is not a finished physical controller.** Studio currently observes a loopback Gateway only; the Gateway does not yet authenticate clients. Live output authority and physical acceptance are deliberately gated.

> One autonomous architecture. Many platforms. Evidence before capability.
