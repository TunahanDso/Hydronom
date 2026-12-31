# Hata ve başarısızlık kaydı

| No | Tarih | Olay | Kök neden | Sonuç |
|---|---|---|---|---|
| F-01 | 31.12.2026 | Yeni gövdeyle ARAZİ yerinde dönemedi | Dört tekerlekli kayarak dönüşte lastiklerin yan direnci hesaba katılmıyordu | `SkidSteer`, `MoveOnWheels` |
| F-02 | 31.12.2026 | Derun −1,84 m'de takıldı | Kullanılmayan varsayılan taban düzlemi | Taban artık `SimulatedSeabedZ` |
| F-03 | 31.12.2026 | Gizli kütle payıyla Derun battı | Taşınan su kütlesinin kaldırması yoktu | Hacim, taşınan suyla birlikte artıyor |
| F-04 | 31.12.2026 | İkiz, ARAZİ'nin dönüşünü 83° yanlış öngördü | İkiz lastik direncini bilmiyordu; tek adımlı kestirim gecikmeye takıldı | 0,4 s pencereli kestirim; hata 3,3° |
| F-05 | 31.12.2026 | ARAZİ teslimat noktasında 500 s bekledi | Hedef, bekleyen kişinin kendi lidar yankısının üstündeydi | Kişiden en az 3,5 m + araç yarıçapı uzakta durur; art arda takılırsa NO_WAY der |
| F-06 | 31.12.2026 | Verilmiş kit "gerçekleşmemiş teslimat" sayıldı (A-03) | İstasyon, sürüklenen kişinin tahmini yerini teslimattan sonra da taşıyordu | Kayıt teslim yerinde donar |
| F-07 | 31.12.2026 | Demirağ kalkıştan önce yerde kaydı | İlk yükseklik tahmini hatalıyken görevsiz araç çember atmaya başlıyordu | Ayakları yere basan araç yerinde bekler |
| F-08 | 31.12.2026 | Demirağ rezervin 0,4 Wh altına indi (`torrent`, seed 1) | Batarya arızasında kayıp sürerken dönüş kararı geç kaldı | Kayıp payı eklendi, ama yetmedi: yeni uçuşta −1,7 Wh. **Açık** |
| F-09 | 31.12.2026 | Dağ arkasındaki aracın yetkisi 150 s'de doldu, iş yeniden dağıtıldı | Başka aday yokken de kısa yetki veriliyordu | Tek adayda yetki en çok 600 s |
| F-10 | 31.12.2026 | `torrent`, seed 2: bir karaya oturma, bir dayanaksız "teslim edildi" | Araştırılmadı | **Açık** |
