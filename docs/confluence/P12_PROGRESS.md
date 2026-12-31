# P12 ilerleme

| Paket | Durum | Not |
|---|---|---|
| P12-01 Denetim ve belgeler | tamam | 31.12.2026 |
| P12-02 Fizik | tamam | 13/13 kusur kapandı |
| P12-03 Nehir havzası | tamam | |
| P12-04 Dinamik afet ortamı | tamam | |
| P12-05 Dört araç profili | tamam | |
| P12-06 İş birliği | çalışıyor, açık kusurlar var | F-08, F-10 |
| P12-07 Röle | yazıldı, istasyon testi geçti | Görevde henüz uçurulmadı |
| P12-10 Güverteye iniş ve şarj | çalışıyor | 17 koşul birer kez uçtu; 60+ deney yapılmadı |
| P12-08, 09, 11 … 17 | bitmedi | [P12_NEXT_ACTIONS.md](P12_NEXT_ACTIONS.md) |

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
