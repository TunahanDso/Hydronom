# Fizik doğrulamasının bağımsızlığı

Soru: Laboratuvar, beklenen değeri ölçtüğü kodun kendisinden mi alıyor? Bu belge cevabı, bulunan boşlukları, eklenen deneyleri ve değişen test beklentilerinin nedenini yazar.

## Beklenen değer nereden geliyor?

| Kaynak | Üretim kodunu çağırıyor mu? | Sonuç |
|---|---|---|
| `AnalyticReferences` (kapalı çözümler) | Hayır | Bağımsız |
| `E23-LIVE-ROLL` | Evet: metasantr yüksekliğini `Hull.RollGmM` değerinden alıyordu | Yalnız hareketi sınar, GM'yi sınamaz |
| `E23-LIVE-DRAFT` | Evet: su hattı alanını `WaterplaneAreaM2` değerinden alıyordu | Yalnız dengeyi sınar, alanı sınamaz |
| `E19-LIVE` | Evet: iki üretim yolunu karşılaştırır | Uygulama tutarlılığı; doğruluk kanıtı değil |

İki boşluk I01 ve I02 ile kapandı: su hattı bu deneylerde laboratuvarın kendi şerit toplamıyla hesaplanır. Eski satırlar yerinde duruyor.

## Eklenen bağımsız deneyler

| Deney | Dayanak | Neyi ayırır |
|---|---|---|
| I01-GM | τ = −m·g·(KB + I/V − KG)·sin φ, I şeritlerden | Doğrultma momenti |
| I02-DRAFT | ΔT = Δm / (ρ·A), A şeritlerden | Su çekimi |
| I03-BALLAST | Sabit hacim, artan kütle | Balast gövdeyi **batırır** |
| I04-CARRIED-WATER | Kütle ve hacim birlikte artar (Δm/ρ) | Taşınan su dengeyi **değiştirmez** |
| I05-LOAD | Yükün kendi hacmi vardır | Net etki yükün yoğunluğuna bağlıdır |
| I06-VOLUME | Kütle aynı, hacim büyür | Gövdeyi **kaldırır** |
| I07-SHIPPED-BALLAST | V(m + Δm) = V(m) | Üretim profil çeviricisinin kendisi |
| I08-ENERGY-PATH | ∫(F − D(v))·v dt = ΔE_k + ΔE_p, yalnız yoldan | Enerji hesabı motorun sayaçlarını kullanmaz |
| I09-MOMENTUM | ∫(F − D(v − U)) dt = m·v | Akıntıda itme ve momentum |
| I10-SURFACE | ρ·V·s·g = m·g | Sınır koşulu: gövde yüzeyi keser |
| I11-SENSITIVITY | d ln v / d ln c₂ kapalı türevi | Parametreye duyarlılık |
| I12-CONVERGENCE | Hata dt⁴ ile küçülür | Zaman adımı yakınsaması |

I12 için not: gövde uzun adımı kendi içinde böler (0,04 s adımda 7 parça). Bu yüzden canlı adımlar arasında mertebe ölçülemez; ilk denemede deney bu nedenle başarısız oldu. Tolerans değişmedi: mertebe artık gövdenin bölmediği 5 ms ve 2,5 ms adımlarda ölçülür. Canlı 50 ms adımda konum hatası 1e‑9 m altındadır.

## Kütle artışı hacim artışı değildir

Önceki sürümde `VehiclePlantProfile.Model` kütle artınca hacmi her zaman Δm/ρ kadar büyütüyordu. Sabit hacimli balast bu yüzden temsil edilemiyordu: ağırlaşan araç batmıyordu. Şimdi dört durum ayrıdır:

| Durum | Ayar | Kütle | Hacim |
|---|---|---|---|
| Sabit hacimli balast | `Simulation:HiddenPlant:LoadKg` | artar | aynı |
| Kendi hacmi olan yük | `LoadKg` + `LoadVolumeM3` | artar | yükün hacmi kadar artar |
| Gövdeyle taşınan su | `MassScale` (eski anlam korunur) | artar | Δm/ρ kadar artar |
| Yer değiştiren hacim farkı | `DisplacedVolumeScale` | aynı | değişir |

`MassScale` anlamını koruduğu için önceki deneyler ve Resilience Lab karşılaştırılabilir kalır.

## Değişen test beklentileri

Üretim düzeltmesi ve test değişikliği ayrı kayıtlardadır (`73f919a9`, `5c62580a`). Hiçbir tolerans genişletilmedi.

| Test | Eski beklenti | Neden yanlıştı | Yeni beklenti |
|---|---|---|---|
| `Bug01_Derun…` | İtkisiz Derun 1 mm'den az yol alır | Derun nötr değildir: 0,0137 m³ ve 13,5 kg net kaldırma verir | ½·a·t² ile sınırlı yol, a net kaldırmadan |
| `CoordinateAndOrientationTests` | v = 0,1 m/s | 0,1 s'lik adım sessizce 0,05 s'ye kırpılıyordu | v = a·t = 0,2 m/s |
| `PhysicsTelemetryBuilderTests` | Eski model adı | Yalnız ad değişti | Yeni model adı |

## Bilinen basitleştirmeler

- Sabit katı cisme temas, yaklaşma hızını 0,1 s zaman sabitiyle söndüren ve girişimi geri iten bir kuvvettir (F-51). Kırılma, ezilme ve sürtünme yoktur. İki aracın birbirine teması sayılır, itme hesaplanmaz.
- Karaya oturma iki yerde farklı ölçülür. Hakem gövde ayak izini ve 0,45 m yarı yüksekliği kullanır; temas fiziği dört ayağı ve su çekimini (Mavera'da yaklaşık 0,10 m) kullanır. Hakem daha serttir: temas fiziği dokunma görmeden önce koşu A‑07'den kalır.
- Eklenik su kütlesi yoktur (K‑02). Tahmin denklemleri gövdeyle aynı yapıyı paylaşır (K‑03).
- Referanslarla uyum matematiksel doğrulamadır. Profil katsayıları ölçülmemiş tahmindir; fiziksel araç doğrulaması yoktur.
