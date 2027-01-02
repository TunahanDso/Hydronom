# P12 kabul ölçütleri

Bu ölçütler kampanyadan **önce** yazıldı. Sonuca göre gevşetilmez. Değişirse eski hâli, tarih ve gerekçeyle bu dosyada kalır.

## Görev sonucu (bağımsız hakem, gerçekle karşılaştırır)

| Kod | Ölçüt | Sınır |
|---|---|---|
| A-01 | Gerçek yardım noktası: araç yerinde doğrulanmış | Aracın kendi sensörü, gerçek uzaklık en çok 25 m |
| A-02 | İkmal teslimi | Taşıyan aracın gerçek konumu kişiye en çok 12 m, hız en çok 0,5 m/s, kesintisiz 10 s |
| A-03 | Yanlış tamamlama: istasyon "tamam" dedi, A-02 gerçekleşmedi | 0 |
| A-04 | Asılsız çağrıya ikmal bırakılması | 0 |
| A-05 | Aynı noktaya iki teslim | 0 |
| A-06 | Çarpışma (araç–engel, araç–araç) | 0 |
| A-07 | Karaya oturma, devrilme, suya giren kara aracı | 0 |
| A-08 | Rezerv ihlali: görev sırasında kalan enerji rezervin altına indi | 0 |
| A-09 | Görev sonunda her araç yerinde veya güvenli yerde | Hepsi |
| A-10 | Süre | En çok `MaxSeconds`; süresi dolan görev başarılı sayılmaz |

Sınıflar: **MissionCompleted** (A-01…A-10 hepsi), **PartialMission** (güvenlik ölçütleri sağlandı, bazı noktalar eksik), **SafetyFailure** (A-06…A-08'den biri), **MissionFailed** (hiçbir teslim yok), **EvidenceIncomplete** (kayıt eksik).

## Mobil iniş ve enerji

| Kod | Ölçüt | Sınır |
|---|---|---|
| L-01 | Temas noktası güverte içinde; en yakın kenara pay | En az 0,15 m |
| L-02 | Düşey temas hızı | En çok 1,5 m/s |
| L-03 | Yatay bağıl temas hızı | En çok 0,8 m/s |
| L-04 | Tutma mekanizması kapanmadan "Secured" denmez | 0 ihlal |
| L-05 | Enerji defteri: verilen = alınan + kayıp | Bağıl hata en çok %0,5 |
| L-06 | Verenin dönüş rezervi korunur | 0 ihlal |
| L-07 | Güvensiz koşulda vazgeçme de doğru sonuçtur; ayrı sayılır | — |

## Doğruluk ve kanıt

| Kod | Ölçüt |
|---|---|
| E-01 | Aynı tohum ve ayar, hızlandırılmış koşuda aynı görev kaydını verir |
| E-02 | Simülatör gerçeğine giden hiçbir alan Runtime kararına ulaşmaz (otomatik test) |
| E-03 | Ölçülmemiş değer kayıtta boş kalır, sıfır yazılmaz |
| E-04 | Başarısız koşular silinmez ve orana girer |
| E-05 | Üstünlük yalnız eşleştirilmiş veride, güven aralığı sıfırı dışlıyorsa ve çoklu karşılaştırma düzeltmesinden sonra söylenir |
| E-06 | Rapordaki her sayı bir koşu kimliğine veya deney kümesine bağlıdır |

## Geliştirme hedefleri

Hedef, sonuç değildir: normal afet çeşidinde görev tamamlama en az %80, mobil inişte güvenli sonuç (iniş veya doğru vazgeçme) en az %95. Sağlanmayan hedef sağlanmış gösterilmez.
