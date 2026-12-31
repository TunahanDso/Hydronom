# Cooperative Autonomy

Operation Blue Horizon'un yol haritasındaki karşılığı. Mevcut kartların kimliği, sırası ve durumu değişmedi. Bir kart ancak kendi kabul deneyinin tamamı geçince kapanır; aşağıdaki hiçbir satır bir kartı kapatmaz.

| Paket | İlgili kartlar | Yazılımda olan | Kanıt | Açık kabul koşulu |
|---|---|---|---|---|
| CA-01 Ortak dünya | T02, T04 | Üç ortam, tek zaman çizgisi, tohumla aynı dünya | `ChannelAndWorldTests` | — |
| CA-02 Çok süreçli filo | F12-01 | Üç Runtime, üç `hydrust-host`, tek Gateway | `LiveFleetTests`, `FleetThroughGatewayTests` | Web Ops filo sayfası |
| CA-03 Koordinasyon | F12-01, T01, T03 | Kayıt, tahsis, ret, iptal, devir, yeniden planlama, eski revizyon reddi | `CooperationTests` | Koordinatör kaybı ve bölünmüş filo |
| CA-04 İletişim | F12-03, T02 | RF ve akustik kanal, gecikme, kayıp, bant genişliği, kesinti, sıra bozulması | `ChannelAndWorldTests` | Çerçeve kopması |
| CA-05 Algılama | T02 | Geometrik sensör modelleri, belirsizlik ve kaynak bilgisi | `ChannelAndWorldTests`, `CooperationTests` | Görüntüden algılama yok |
| CA-06 Parkur ve görev | T04 | `operation_blue_horizon_v1`, olaylara bağlı altı faz | `EvaluationTests`, kampanya kayıtları | Kara ve yelkenli aileleri |
| CA-07 Araçlar arası çarpışmadan kaçınma | F12-02 | Niyet paylaşımı, öncelik, kaçış, yüzeye çıkış ve iniş kontrolü | `CooperationTests`, kampanya kayıtları | Lider–takipçi formasyonu |
| CA-08 Enerji | F12-01, T01 | Bileşen bazlı tüketim, dönüş öngörüsü, enerji nedeniyle ret | `CooperationTests` | Pil sıcaklığı ve yaşlanması |
| CA-09 Aktif ikiz | ADT-01…03 | OFF, SHADOW, PREDICTIVE aynı koşulda | Kampanya raporu | ADT-04…08 |
| CA-10 Öğrenme | ADT-02, T05 | Fixed, Passive, Active; ayrılmış veriyle kabul | Öğrenme raporu | T05 başlamadı |
| CA-11 Studio | Z02 | Üç araçlı canlı ekran, tekrar, film | `FleetOperationViewTests` | GPU cihaz kaybı deneyi |
| CA-12 Bağımsız kabul | — | Operasyonun beyanından ayrı değerlendirici | `EvaluationTests` | — |

Boşlukların ayrıntısı: [ön denetim](../../blue-horizon/GAP_AUDIT.md). Başarı kuralı: [bağımsız değerlendirme](../../blue-horizon/INDEPENDENT_EVALUATION.md).
