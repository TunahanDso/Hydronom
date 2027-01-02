# Fizik düzeltmeleri (P12-02)

`verification/physics-validation` laboratuvarı, birleşik main üzerinde (`e924d630`) **44 başarılı, 13 başarısız** ölçüm verdi. Düzeltmelerden sonra (`5c62580a`) **65 başarılı, 0 başarısız**. Hiçbir tolerans genişletilmedi. İlk sonuçlar `results/` altında durur; yenileri `results/p12/` altındadır.

## Kök neden

Kusurların çoğu tek nedenden doğuyordu: Runtime'ın hareket ettirdiği gövde, araç türüne göre üç ayrı yerde, birbirini tutmayan denklemlerle hesaplanıyordu. Yerine tek yasa geldi: `src/Hydronom.Core/Domain/VehiclePlant.cs`. Ağırlık, su altındaki hacmin kaldırması, karesel ve doğrusal sürükleme (ortama göre bağıl hızla), devrilmeye karşı su üstü doğrulması, yay-sönümlü tekerlek ve takım teması, kayma sürtünmesi, eğimli zemin ve hareketli güverte aynı adımda, dördüncü dereceden Runge-Kutta ile çözülür.

## Kapanan 13 kusur

| Deney | Ölçülen (önce) | Beklenen | Ölçülen (sonra) | Birim | Denklem | Görevdeki etkisi |
|---|---|---|---|---|---|---|
| E03-LIVE-UUV | −2 | −1,60194546 | −1,60194546 | m | z(t) = (ln cosh)(kaldırma − ağırlık, sürükleme) | Derun'un batması kesiliyordu; derinlik tutma gerçekçi değildi |
| E04-LIVE-CAP | 1,2 | 1,28496222 | 1,28496222 | m/s | v = √(F/k) | Hız bir sınırla kesiliyordu; itki ile hız bağı kopuktu |
| E07-LIVE | −1,5 | −1,37883158 | −1,37883158 | m | serbest düşme, karesel hava direnci | Düşüş hızlı |
| E08-LIVE | 0 | −1,3924683 | −1,38816857 | N·m | τ = −m·g·GM·sin φ | Mavera yan yatınca doğrulmuyordu |
| E09-LIVE | −0,11334 | 0 | 0 | m/s² | akıntıyla giden cisimde bağıl hız 0 | Akıntıyla sürüklenen tekne frenleniyordu |
| E09-LIVE-QUAD | 2,48 | 4,368 | 4,368 | N | F = d₁v + d₂v² | Hızda direnç yarı yarıya düşüktü; enerji iyimserdi |
| E10-LIVE | 0,630912 | 0,625988798 | 0,625988798 | J | ∫F·v dt | Yavaşlarken enerji fazlası |
| E15-LIVE-ARAZI | 0,313157895 | 0,326315789 | 0,326315789 | m/s | F = m·a | Kara aracında gizli kütle payı |
| E15-MASS-FLOOR | 0,02 | 0,04 | 0,04 | m/s | F = m·a | 1 kg altı kütle yuvarlanıyordu |
| E16-LIVE-GROUNDSPD | ölçülemedi | 0 | 0 | N | duran cisimde sürükleme 0 | Hava aracına yer hızıyla direnç uygulanıyordu |
| E17-HEEL | 0 | 8 | 8 | ° | statik denge: devirici an = doğrultucu an | Rüzgârda yatma yoktu |
| E18-LIVE | ölçülemedi | 0 (±0,15) | 5·10⁻⁹ | m | μ·N > m·g·sin α ise kayma yok | ARAZİ yamaçta tutunamıyordu / eğim yoktu |
| E19-SLIPRATIO | ölçülemedi | 0,03767 (±0,005) | 0,03971 | – | Pacejka eğrisi, küçük kayma | Tekerlek kayması hesaplanmıyordu |

E16-LIB-VTOL ve E17-UNITS ilk sonuçlarda başarısızdı, fakat P12 başlamadan main üzerinde zaten düzelmişti; buraya sayılmadı.

## Yeni deneyler

Adım küçültme mertebesi (E21: 4,018), enerji bütçesi (E22), yalpa periyodu (E23: 0,35921 s, analitik 0,35920 s), su çekimi, yamaçta kayma ivmesi (E18-LIVE-SLIDE: 0,9288, analitik 0,9303 m/s²), fren mesafesi (E24: 0,9108, analitik 0,9164 m), tırmanma.

## Değişen üç test beklentisi

Üretim düzeltmesi (`73f919a9`) ile test değişikliği (`5c62580a`) ayrı kayıtlardadır.

- `Bug01_Derun…`: itki olmadan 1 mm'den az yol bekliyordu. Derun suda nötr değildir: hacmi 0,0137 m³, kütlesi 13,5 kg; net kaldırma kuvveti (997·0,0137/13,5 − 1)·g ivmesi verir. Yeni sınır ½·a·t² ile hesaplanır.
- `CoordinateAndOrientationTests`: 0,1 s'lik bir adım eskiden sessizce 0,05 s'ye kırpılıyordu ve test v = 0,1 m/s bekliyordu. Kırpma kalktı; v = a·t = 0,2 m/s.
- `PhysicsTelemetryBuilderTests`: yalnız model adları değişti.

Laboratuvardaki bilinen kusur deneyleri artık Runtime'ın hareket ettirdiği gövdeyi ölçer (`d24cce7d`); beklenen değerler ve toleranslar aynı kaldı.

## Açık kalanlar

- Eklenik su kütlesi yok (K-02).
- Lastik tutunması 0,7 ve planlanan pay 0,55 ölçüm değil, kuru zemin için literatür aralığından seçilmiş değerdir (K-01).
- Tahmin denklemleri gövdeyle aynı yapıyı paylaşıyor (K-03).
