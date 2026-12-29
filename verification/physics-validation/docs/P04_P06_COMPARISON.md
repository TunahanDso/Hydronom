# P04 ve P06 karşılaştırması

Laboratuvar kaynağı bu daldadır. P04 ve P06 salt okunur worktree olarak derlendi; bu dallar birleştirilmedi.

| Dal | SHA | Deney | Pass | Fail | Absent |
|---|---|---:|---:|---:|---:|
| main (taban) | `44c663533402305c7f611c56434aad2d34491bf5` | 48 | 32 | 15 | 1 |
| P04 PR #36 | `bb94d40caeb6d7ea8325bbf64940d77176e6023b` | 48 | 33 | 14 | 1 |
| P06 PR #38 | `ba5f3f65a4e2b669a4fbbd0239f3ca01e28236b0` | 48 | 33 | 14 | 1 |

Tek sonuç farkı `E16-LIB-VTOL`: main'de doğu/kuzey `|F|` farkı 4.95 N (Fail, NEPTUNE-012). P04 ve P06'da fark 0 (Pass).

P04/P06 canlı yolda duran main kusurları bu koşuda da Fail kaldı: hidrostatik yok, bağıl karesel akıntı yok, ARAZİ `dt=0.10` kırpması, kütle tabanı, yelken birimi, yatma kelepçesi, canlı eğim yok, rüzgâr bağıl hız yok.

P06 ortam motoru Runtime'a bağlı olmadığı için canlı deney sonuçları P04 ile aynı kaldı. P06 kütüphane ortam alanları bu 20 deneyin zorunlu girdileri arasında ayrıca kampanya olarak koşulmadı.

Seed her koşuda `20261230`.
