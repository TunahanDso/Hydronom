# P12 ilerleme

Donmuş sürüm `1eb1b445`, 1 Ocak 2027. Bütün kampanyalar bu kayıttan uçtu. Ondan önce `402e452b` (F-54, F-55), `6cc88866` (F-59) ve `74237e49` (F-60) birer güvenlik kusuru gösterdi; ayrıntı [MISSION_OUTCOME_ANALYSIS.md](MISSION_OUTCOME_ANALYSIS.md).

| Paket | Durum | Not |
|---|---|---|
| P12-01 Denetim ve belgeler | tamam | |
| P12-02 Fizik | tamam | 13/13 kusur kapandı; 77 fizik sınaması geçti |
| P12-03 Nehir havzası | tamam | Kurgu havza, hiçbir değeri ölçülmedi |
| P12-04 Dinamik afet ortamı | tamam | |
| P12-05 Dört araç profili | tamam | Katsayılar gerçek araçta ölçülmedi |
| P12-06 İş birliği | tamam | Yardımlaşmanın ek yararı gösterilemedi (B → C) |
| P12-07 Röle | tamam | 52 deneme |
| P12-08 Ortak algı | kısmi | Algılama geometrik modeldir; gerçek görüntü işleme yok |
| P12-09, 10 Buluşma, güverte, şarj | tamam | 68 uçuş, 146 istek; görev başarısına katkısı gösterilemedi (C → D) |
| P12-11 İkmal ve kurtarma | tamam | |
| P12-12, 13 Studio sayfaları | tamam | |
| P12-14 Arazi ve görüntü | tamam | |
| P12-15 Kampanya | tamam | 156 ana görev, 15 karma arıza, 36 sensör, 24 enerji, 47 deniz uçuşu |
| P12-16 Kanıt | tamam | Gerçek zamanlı görev ve hızlandırılmış eşi karşılaştırıldı |
| P12-17 Teslimat | tamam | https://github.com/TunahanDso/Hydronom/pull/59 |

Testler: 1823 geçti, 2 hata, 3 atlandı. Hatalar: Resilience Lab içindeki `arazi_ground_slip` (F-87) ve Twin Validation içinde main dalında da eskimiş olan `blue horizon absent`.

## Geliştirme hedefleri

| Hedef | Sonuç |
|---|---|
| Normal havada görevin en az %80'i eksiksiz | **Sağlanmadı** (3/52) |
| Mobil inişte güvenli sonuç en az %95 | Sağlandı: 146 isteğin hiçbirinde sert iniş ya da çarpışma yok (71 şarj, 68 ret, 7 yarıda bırakma). Ayrı olarak bir uçuşta Demirağ rezervin 0,2 Wh altında indi (A-08, `aircraft-low-s1`) |
| E-01 Aynı tohum aynı kaydı verir | Kısmen: güverte teması olmayan görevlerde evet. Güverte temasında bir yarış uçuşları ayırabiliyor (F-85; yüklü bilgisayarda sık, boş bilgisayarda seyrek); donmuş sürümden sonra düzeltildi |

P09 kendi dondurulmuş sürümünde (`9fa08718`) kaldı; sonuçları bu sürümle karıştırılmaz.
