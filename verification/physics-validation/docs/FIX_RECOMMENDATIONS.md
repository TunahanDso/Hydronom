# Fizik motoru düzeltme önerileri

Bu laboratuvar üretim kodunu değiştirmez. Aşağıdaki maddeler doğrulanmış veya yeniden üretilmiş bulgulardır; giderilmiş sayılmaz.

| FindingId | Durum | Öneri | Laboratuvar kanıtı |
|---|---|---|---|
| NEPTUNE-001 | reproduced | Canlı bitkiyi tek kuvvet yasasına bağla; aile 6-DoF modelleri Runtime adımında yok. | E03-LIVE-UUV, E18-LIVE, E20-LIVE-VTOL |
| NEPTUNE-002 | reproduced | Derun canlı adıma `mg`, `ρVg` ve CoB momenti ekle. | E07-LIVE, E08-LIVE, E03-LIVE-UUV |
| NEPTUNE-003 | reproduced | `dt` kırpmasını alt adıma indir; toplam süreyi koru. | E15-LIVE-ARAZI |
| NEPTUNE-004 | validated-partial | Çerçeve gidiş-dönüşü geçti. Aileler arası +Y etiketi bu pakette tahsis sondasıyla yeniden ölçülmedi. | E13-CORE, E13-YAW |
| NEPTUNE-005 | reproduced | Yüzey/kara kelepçesi roll ve Z'yi siliyor. | E17-HEEL, E18-LIVE |
| NEPTUNE-006 | not-re-run | İkiz rollout bu laboratuvarın 20 deneyinin dışında bırakıldı; denklem farkı kaynakta duruyor. | — |
| NEPTUNE-007 | reproduced | Akıntıyı `v-U` bağıl doğrusal+karesel sürükleme yap. | E09-LIVE, E09-LIVE-QUAD; kütüphane E09-LIB geçti |
| NEPTUNE-008 | not-re-run | Aktüatör gecikmesi 20 deney listesinde yok; Runtime hâlâ anlık kuvvet. | — |
| NEPTUNE-009 | source-confirmed | `wind_tunnel_bench_v1` etiketi veri dosyasına bağlı değil. | profil tags; E20-LIVE-VTOL canlıda VTOL modeli yok |
| NEPTUNE-010 | source-confirmed | main UUV `physical.json` linear X=4.8, sidecar 8.0. Laboratuvar sidecar kullanır. | ProfileCatalog |
| NEPTUNE-011 | source-confirmed | Ek kütle canlı `IntegrateMarine` imzasında yok. | canlı sabit kuvvet ivmesi m ile, m+ma ile değil |
| NEPTUNE-012 | reproduced on main; P04/P06 library pass | VTOL gövde sürüklemesini gövde hızına al. P04/P06 kütüphane koşusunda dF=0. Canlı Demirağ hâlâ bu modeli çağırmaz. | E16-LIB-VTOL |
| NEPTUNE-013 | reproduced / absent on live path | Canlı lastik yasası kayma oranı/eğim içermiyor. E18-LIVE Absent, değerler unmeasured. | E18-LIVE, E19-SLIPRATIO, E19-LIB |
| NEPTUNE-014 | reproduced | Yelken yatması kelepçeyle siliniyor. | E17-HEEL |
| NEPTUNE-015 | absent on live aerial helper | `AerialFlightPhysics` imzasında rüzgâr yok; bağıl rüzgâr kuvveti unmeasured. | E16-LIVE-GROUNDSPD |
| NEPTUNE-016 | reproduced | 1 kg kütle tabanını kaldır. | E15-MASS-FLOOR |
| NEPTUNE-017 | reproduced | Hız tavanını dinamik denge diye sunma. | E04-LIVE-CAP |
| NEPTUNE-018 | source-confirmed | `WorldPhysicsEngine` canlı adıma bağlı değil. | çağrı zinciri |
| NEPTUNE-019 | source-confirmed | Katsayılar ölçüm veri setine bağlı değil. | profil etiketleri |
| NEPTUNE-020 | P04 inspection | P04 canlı bitki hâlâ `IntegrateMarine`. | P04 kaynak |
| NEPTUNE-022 | P06 inspection | P06 Runtime'a bağlı değil. | P06 kaynak |
| NEPTUNE-023 | P06 inspection | Dalga atalet kuvveti varsayılan kapalı. | P06 `includeWaveInertialForce=false` |
| NEPTUNE-025 | source-confirmed | `Sanitized` NaN'i 0 yapar. | VehicleState |
| NA-001 | reproduced | Yelken/ikiz girişinde `FromVehicleState` kullan. | E17-UNITS |
| HN-005 | reproduced | Aynı yelken birim hatası. | E17-UNITS |
| HN-001..004, HN-006 | out of scope | Kontrol/tahsis; bu fizik laboratuvarı tahsis kapalı çevrimini koşmadı. | — |

Öncelik sırası: hidrostatik ve bağıl akıntı, dt kırpması, kelepçe yerine temas/hidrostatik, rüzgâr bağıl hız, yelken birimi, kütle tabanı, sonra P04/P06 birleşimi.
