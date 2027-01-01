# P12 ilerleme

Donmuş sürüm `1eb1b445`, 1 Ocak 2027. Ondan önce `402e452b` (F-54, F-55), `6cc88866` (F-59) ve `74237e49` (F-60) birer güvenlik kusuru gösterdi; ayrıntı [MISSION_OUTCOME_ANALYSIS.md](MISSION_OUTCOME_ANALYSIS.md). 1406 .NET testi, 43 Rust testi ve 77 fizik deneyi bu sürümde geçti. Pilot ve ana kampanya uçuyor.

| Paket | Durum | Not |
|---|---|---|
| P12-01 Denetim ve belgeler | tamam | |
| P12-02 Fizik | tamam | 13/13 kusur kapandı, 12 bağımsız deney |
| P12-03 Nehir havzası | tamam | |
| P12-04 Dinamik afet ortamı | tamam | |
| P12-05 Dört araç profili | tamam | |
| P12-06 İş birliği | tamam | Açık negatif örnekler F-42, F-45, F-48, F-53 |
| P12-07 Röle | uçuyor | 13 deneme uçtu, 52'lik kampanya sırada |
| P12-08 Ortak algı | tamam | |
| P12-09, 10 Buluşma, güverte, şarj | uçuyor | 17 koşul birer kez uçtu, 68'lik kampanya sırada |
| P12-11 İkmal ve kurtarma | tamam | |
| P12-12, 13 Studio sayfaları | tamam | Canlı uçuşta denenmesi gerçek zamanlı göreve kaldı |
| P12-14 Arazi ve görüntü | tamam | |
| P12-15 Kampanya | sürüyor | |
| P12-16, 17 Kanıt, teslimat | bitmedi | [P12_NEXT_ACTIONS.md](P12_NEXT_ACTIONS.md) |

## Ara uçuş `ops-2` (31.12.2026, D grubu, pilot öncesi)

`e6decca4` üzerine henüz kaydedilmemiş düzeltmelerle uçuldu; röle çağrısı ve hakemin son hâli bu uçuşta yoktu. Kampanya sonucu değildir.

| Koşu | Sonuç | Kit alan | Karşılanmayan ölçüt |
|---|---|---|---|
| normal, seed 1 | PartialMission | 3/6 | A-01, A-02 |
| normal, seed 2 | PartialMission | 3/6 | A-01, A-02 |
| storm, seed 1 | PartialMission | 5/6 | A-01, A-02 |
| storm, seed 2 | MissionCompleted | 6/6 | yok |
| torrent, seed 1 | SafetyFailure | 3/6 | A-01, A-02, A-08 |
| torrent, seed 2 | SafetyFailure | 2/6 | A-01, A-02, A-03, A-07 |

Çarpışma yok, bir karaya oturma var. `normal` seed 1 önceki turda 4/6 idi, burada 3/6: düzeltmelerin görev sonucunu iyileştirdiği gösterilmiş değildir.

P09 kendi dondurulmuş sürümünde (`9fa08718`) kaldı; sonuçları bu sürümle karıştırılmaz.
