# Hata ve başarısızlık kaydı

| No | Tarih | Olay | Kök neden | Sonuç |
|---|---|---|---|---|
| F-01 | 31.12.2026 | Yeni gövdeyle ARAZİ yerinde dönemedi | Dört tekerlekli kayarak dönüşte lastiklerin yan direnci hesaba katılmıyordu | `SkidSteer`, `MoveOnWheels` |
| F-02 | 31.12.2026 | Derun −1,84 m'de takıldı | Kullanılmayan varsayılan taban düzlemi | Taban artık `SimulatedSeabedZ` |
| F-03 | 31.12.2026 | Gizli kütle payıyla Derun battı | Taşınan su kütlesinin kaldırması yoktu | Hacim, taşınan suyla birlikte artıyor |
| F-04 | 31.12.2026 | İkiz, ARAZİ'nin dönüşünü 83° yanlış öngördü | İkiz lastik direncini bilmiyordu; tek adımlı kestirim gecikmeye takıldı | 0,4 s pencereli kestirim; hata 3,3° |
