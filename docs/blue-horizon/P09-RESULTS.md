# P09 sonuçları: arızaya dayanıklı özerklik

Dal `development/fault-tolerant-autonomy-p09`, donmuş sürüm `9fa087186b49df89475be9c43ab03793a1653787` ([PR 50](https://github.com/TunahanDso/Hydronom/pull/50)). Kod, `696d6e39` ile ana dala alındı. Yalnız SIL: motor çıkışı, port taraması ve gerçek araç yok. Hakem, arızalar, hedef sayısı, fizik sınırları ve rezerv P08 ile aynıdır.

## Hedefler

| Hedef | Sonuç | Durum |
|---|---|---|
| Olağan görev 15/15 | Aynı 15 görevde 15/15; iki kat tohumla 28/30 | 15 görevde sağlandı, genişletilmiş kümede sağlanmadı |
| Yanlış "tamamlandı" 0 | 150 görevde 0 (P08: 75'te 4) | Sağlandı |
| Kaçınılabilir çarpışma 0 | 150 görevde 0 (P08: 75'te 4) | Sağlandı |
| Rezerv ihlali 0 | 150 görevde 0 (P08: 75'te 4) | Sağlandı |

## Aynı 75 görev: P08 ve P09

| Grup | P08 tam | P09 tam |
|---|---|---|
| Olağan | 15/15 | 15/15 |
| Zor ortam | 13/15 | 15/15 |
| Bozuk haberleşme | 6/15 | 15/15 |
| Sensör arızası | 12/15 | 15/15 |
| Enerji ve itici arızası | 0/15 | 1/15 |
| **Toplam** | **46/75** | **61/75** |
| Doğru hedef | 711/750 | 731/750 |
| Haritada olmayan "hayalet" hedef | 25 | 7 |

Yeni tohumlarla 150 görevin 119'u tam, 31'i kısmen bitti; 1458/1500 hedef doğru. Otuz bir kısmi görevin 29'u enerji ve itici grubundadır, ikisi `nominal-s9`: Derun son hedefi süresinde eve dönemeyeceği için reddetti (`NOT_HOME_IN_TIME`). İkizin üç kipi arasında fark yok: kapalı 40/50, gölge 39/50, öngörülü 40/50. İkizin üstün olduğu söylenemez.

## Ayrı sınamalar

| Sınama | Sonuç |
|---|---|
| Tek itici arızası, 48 koşu | 0 çarpışma, 0 yakın geçiş (önce 4 ve 8); en yakın 5,93 m. Arıza hepsinde fark edildi, ortanca 4 s. 4 koşuda önce yanlış itici suçlandı |
| İniş, 45 koşu | 45'i de pistte; merkezden en çok 4,56 m, ortanca 0,68 m; en sert iniş 1,67 m/s. Önce uydusuz 5 inişin hepsi kaçmıştı |
| Tek batarya kaybı, 16 görev | 7 tam, 9 kısmi; çarpışma, karaya oturma ve rezerv ihlali yok |
| Tek sensör arızası, 10 görev | 10 tam |
| Kırık Boğaz, bütün turu hesaplayan sıra | 4/5 tam |
| Kırık Boğaz, hep en yakın hedef | 0/5 tam, her birinde 1 hedef eksik |
| Öğrenme, edilgen ve etkin | 10/10 tam; başarıda fark ölçülmedi |

## Gerçek zamanlı görev

Studio, Gateway, üç Runtime ve üç HydRust aynı bilgisayarda 41 dakika çalıştı (tohum 4, enerji ve itici arızası).

| Ölçüm | Değer |
|---|---|
| Görev süresi / duvar saati | 2468 s / 2479 s |
| Sonuç | Kısmen tamamlandı: on hedefin dokuzu doğru, biri sonuçsuz |
| Çarpışma, yakın geçiş, rezerv ihlali | 0 |
| 50 ms'lik adımın hesap süresi | ortalama 2,2 ms, P95 3,2 ms, P99 4,6 ms, en uzun 493 ms |
| İşlemci | filo %1, Studio %11,5 (3B çizim ve film) |
| Bellek | filo 373 MB, Studio 916 MB, Gateway 282 MB (ortalama) |
| Aynı görevin 21 kat hızlı koşusuyla fark | Yok: 4.937 ortak karede konum farkı 0, olaylar aynı |
| Film | 74.763 kare, hepsi çözülüyor; saniyede ortalama 18 yeni görüntü, aradaki 19.655 kare yineleme |

Kayıt, film ve ölçümler `Hydronom-Operasyon-P09` teslim klasöründedir.

## Ne değişti

- **Çarpışma kaçınılabilirdi.** P08'deki çarpışmada gerçek durumdan başlayan bir arama, temastan 30 s önce 6,1 m, 10 s önce 1,3 m açıklığın hâlâ mümkün olduğunu gösterdi; son 4 saniyede değil. Tekne ötekini 19 s önceden görüyordu. Denetim artık arızalı iticinin sınırı içinde kaçış arıyor.
- **"Görmedim" ile "yok" ayrıldı.** Hedef, bulunabileceği yerlerin neredeyse tamamına yeterince bakılınca yok sayılır; yoksa görev "kısmen" der.
- **Dönüş enerjisi** gerçeğin 1,45–1,76 katı tahmin ediliyordu. Uzun yol artık olağan hızla hesaplanıyor; rezerv ve belirsizlik payı aynı.
- **Sıralama** bütün turun maliyetine bakar.
- **Karar zinciri** ölçümden itki emrine kadar kaydedilir. Kayıt %13 büyür.

## Çözülmeyenler

- Enerji ve itici grubunda 29/30 görev kısmi: Derun son bir ya da iki hedefi 1–3 Wh farkla reddediyor. Rezerv gevşetilmedi.
- Uydusu ve hız sensörü olmayan tekne yalnız sürüklenebilir.
- Haritada doğrulanmış ikinci bir iniş yeri yok.
- Yaklaşık %20'den küçük itki kaybı fark edilmiyor.
- Enerji sayacı gerçek değil, inanılan kuvveti yazar.
- Hakemin beş görevde saydığı "sert iniş", 0,5 s'lik karelerden uzatılmış hızdır; kayıttaki temas 1,2–1,35 m/s.

## Donmadan önceki başarısız sürümler

`8773116e`, `hard-environment-s3-predictive` görevini yanlışlıkla tamamlandı saydı. `d247588b`, sensör ve enerji sınamalarında gerileme gösterdi. İkisi de düzeltildi ve kayıtları teslim klasöründeki `10_FailureCases` ile `05_Telemetry` altında saklanıyor.

## Yeniden üretme

```
dotnet build Hydronom.sln -c Release
cargo build --release --manifest-path hydrust/Cargo.toml
Hydronom.FleetSim campaign missions --seeds 1,2,3,4,5,6,7,8,9,10 --out campaign-6
Hydronom.FleetSim campaign drive-faults --out drive-faults
Hydronom.FleetSim campaign landings --out landings
Hydronom.FleetSim campaign energy --out energy
Hydronom.FleetSim campaign sensors --out sensors
```
