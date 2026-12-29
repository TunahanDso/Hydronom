# P04 ve P06 karşılaştırması

Laboratuvar kaynağı bu daldadır. P04 ve P06 salt okunur worktree olarak derlendi; bu dallar birleştirilmedi.

| Dal | Tested source | Deney | Pass | Fail | Absent |
|---|---|---:|---:|---:|---:|
| Bu dal, üretim kaynakları `44c66353` ile aynı | `6e3b8efc47963fc4c2b8b06fa82b1f1529866084` | 57 | 42 | 12 | 3 |
| P04 PR #36 | `bb94d40caeb6d7ea8325bbf64940d77176e6023b` | 57 | 43 | 11 | 3 |
| P06 PR #38 | `ba5f3f65a4e2b669a4fbbd0239f3ca01e28236b0` | 57 | 43 | 11 | 3 |

Sonuç farkı `E16-LIB-VTOL`: ana üretim ağacında doğu/kuzey `|F|` farkı 4.95 N (Fail, NEPTUNE-012). P04 ve P06'da fark 0 (Pass).

P04/P06 canlı yolda duran kusurlar: hidrostatik yok, bağıl karesel akıntı yok, ARAZİ `dt=0.10` kırpması, kütle tabanı, yelken birimi, yatma kelepçesi. Canlı eğim ve rüzgâr bağıl hızı Absent/unmeasured kaldı.

P06 ortam motoru Runtime'a bağlı olmadığı için canlı deney sonuçları P04 ile aynı kaldı.

Seed her koşuda `20261230`.
