# 10 — Bağımsız Çapraz Denetimler (Tüm 8 Çapraz Denetim)

> **Durum: NİHAİ.** Bölüm 16'daki 8 çapraz denetimin tamamı tamamlanmıştır.

> **Herkese açık depo:** TunahanDso/Hydronom herkese açıktır. Güvenlik bulguları ATLAS-004, ATLAS-007, ATLAS-008, ATLAS-009, ATLAS-016, ATLAS-020 bu paketten çıkarılmıştır; kimlik ve önem korunur, ayrıntı koordinatörden özel olarak alınabilir.

---

## HYDRA + NEPTUNE çapraz denetim — kontrol kararları fiziksel olarak gerçekleşiyor mu?

**Soru (Brief Bölüm 16):** Kontrol kararları fiziksel olarak gerçekleşebilir mi?  
**Yetki:** Salt okunur. Önceki artefaktlar değiştirilmedi. Commit, push, PR yok.  
**Tarih:** 29 Aralık 2026

### Doğrudan yanıt

Kısmen. Mavera düz nokta, Derun derinlik itkisinin kendisi ve PR #37 Demirağ/quad hover, bu simülasyon bitkisinde üretilebilen kuvvetlerle yürüyor. Aynı kararlar her araçta ve gerçek araç varsayımlarında gerçekleşmiyor.

Kontrolcü sekiz araçta aynı `Fx` tavanı 24 N, `Tz` tavanı 8 N·m kullanır. Sonra yaw komutunu yaw güveniyle çarpar. Tahsis, üretilemeyen bileşeni sıfırlar veya doyurur; gerçekleşmeyen kuvvet için ayrı bir ret yoktur. Mini ROV yaw isteği neredeyse hiç gerçekleşmez. Surface MK1 dururken dönemez. Quadrotor yatay `Fx` komutunu itemez. Yelkin `Fx` komutu bitkiye gitmez; hareket rüzgârdan gelir. `main` yelken yolunda açısal hız derece/s olarak rad/s sanılır; dümen tepkisi zayıflar.

HYDRA’nın başarılı SIL koşuları, eksik yüzdürme, sıfır kara sürüklemesi, düzlem kelepçesi ve eksik akıntı modeli üzerinde ölçülmüştür. Bu koşular kontrolün o bitkide kapandığını gösterir. Gerçek araçta aynı kararın gerçekleşeceğini göstermez.

### İncelenen SHA’lar

| Rol | SHA | Bu çapraz denetim |
|---|---|---|
| `main` | `44c663533402305c7f611c56434aad2d34491bf5` | Kaynak, tahsis ve kontrol sondası |
| PR #37 `development/autonomy-core-p04` | `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` | `MaxTzNm` hâlâ 8. Varsayılan dinamik model kapalıyken yaw güven çarpanı durur. Yelken durumu `FromVehicleState` ile kurulur |
| `development/simulation-engine-p04` | `bb94d40caeb6d7ea8325bbf64940d77176e6023b` | Kontrol tavanları `main` ile aynı. Yelken birim hatası durur. `Program.SyntheticPhysics.cs` yalnız tanı çıktısı ekler |
| Blue Horizon, HYDRA’nın atadığı | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | PR #37 kontrol değişikliklerini içerir. Yelken `FromVehicleState` kullanır. `MaxTzNm` 8 |
| Blue Horizon, HYDRA’nın satır satır bakmadığı uç | `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` | Bu çapraz denetimde kontrol dosyaları yeniden okunmadı |

HYDRA izleri `HYDRA_evidence` içindeki ham JSON’dan yeniden okundu. Tahsis sondası üretim `PlatformControlModule` ve `ActuatorManager` kullandı; kontrolcü yeniden yazılmadı. Tam Runtime süreci bu turda yeniden koşulmadı.

### Araç bazında gerçekleşebilirlik (`main`)

| Araç | Kontrolcünün istediği | Aktüatörün üretebildiği | Gerçekleşmeyen bileşen | HYDRA izi |
|---|---|---|---|---|
| Mavera | `Fx` ≤ 24 N, yaw güveni 0,203, 90° hatada `Tz` 1,63 N·m | Surge 64 N, yaw 13 N·m, sway yok | `Fy` kontrolcüde sıfırlanır. 13 N·m isteği 9,59 N·m’de doyar | Düz nokta bitti. En yüksek hız 0,856 m/s, tavan 2,8. 24 N için sürükleme dengesi yaklaşık 1,19 m/s |
| Surface MK1 | Aynı 24 N tavan, yaw güveni 0,090 | Surge 44 N, geri itki yok, yaw 3,96 N·m yalnız diferansiyel | Duruşta `Tz` 0,5 isteği 0,02 N·m üretti. `Fx` 12 ile `Tz` 2,18 | HYDRA koşmadı |
| Derun | `Fx` 24 N, `Fz` derinlik PD, yaw güveni 0,25 | Surge 36 N, heave +28/−20 N, yaw 9 N·m | `Tz` 8 isteği 7,55 N·m. `Fz` −20 gerçekleşti | Derinlik izinde `Fz` −20, doyum 0,333. Görev −1,35 m’de bitti |
| Mini ROV | `Fx` 24 N, yaw güveni 0,115 | Surge 7,07 N, yaw 0,81 N·m | 24 N isteği 7,07 N. `Tz` 0,5 isteği 0,01 N·m. Dönüş komutu `Tz` işaretini ters çevirdi | HYDRA koşmadı |
| ARAZİ | `Fx` 24 N, yaw güveni 0,325, `Tz` 2,60 N·m | Surge 380 N, yaw 123,5 N·m, sway yok | `Fy` sıfır. Lastik yanal kuvvet üretir, kontrolcü sway istemez | `main` 0,872 m/s ile bitti, 10 s hız aynı kaldı. Sürükleme kapalı |
| Quad | Navigate `Fx` 24 N. Yaw yetkisi 0 | Yalnız +Z, toplam 72 N. Tepki torku yok | `Fx` tahsiste 0. Hover `Fz` gerçekleşir. Yaw hover’da da 0 | `main` kapı kesti. PR #37 dikey kalkışta z=4,992; hedef (0,0,5) olduğundan yatay hareket sınanmadı |
| Demirağ | Hover `Fz`, yaw güveni tabanı 0,05, `Tz` 0,40 | Heave 152 N, yaw 1,14 N·m tepki torku, itici 42 N | Yaw ancak hover itkisi varken gerçekleşir. Sonda `Fz` 83,4 + `Tz` 1 → `Tz` 0,98 | `main` `Fz` 142,9 = 152×0,94, sonra görev silinince `Fz` 0 ve düşüş. PR #37 `Fz` yaklaşık 85 N, ağırlık 83,4 N |
| Yelkin | `Fx` 24 N, yaw güveni 0,75, `Tz` 6 N·m | İtki 0. Dümen `Tz×5` derece, tavan 35° | Tahsis `NO_THRUSTERS`. `ApplySailEnvironment` kuvveti yelken modeliyle değiştirir | `main` 80 s, x=22,24, dümen −30°. PR #37 15 s’de bitti, 80 s’de x=67,45, hız 0,863 |

`SafetyLimiter` üretimde mutlak kuvvet tavanı koymaz (`SafetyLimiter.cs:62-63`). Surge slew 40 N/s, yaw slew 15 N·m/s (`Program.Modules.cs:169-171`). Büyüklük tavanı kontrolcüdedir; tahsis profil tavanındadır. Üçü aynı sayıyı kullanmaz.

### HYDRA izlerinden ölçüm

İzler yaklaşık 1 s aralıklıdır. İvme bu aralıktan hesaplandı; tik içi tepe daha yüksek olabilir.

| Koşu | En yüksek hız m/s | En yüksek ivme m/s² | En yüksek doyum | Varış / son |
|---|---:|---:|---:|---|
| Mavera `main` | 0,856 | 0,691 | 0,351 | 16,2 s, 0,282 m/s |
| Mavera PR #37 | 1,183 | 0,754 | 0,373 | 12,35 s, 0,350 m/s |
| ARAZİ `main` | 1,486 | 0,438 | 0,060 | 9,5 s, 0,872 m/s; 20 s’de hâlâ 0,872 |
| ARAZİ PR #37 | 1,390 | 0,387 | 0,055 | 20 s’de 0,436 m/s, hata 4,01 m |
| Demirağ `main` | 4,922 | 2,663 | 0,752 | 2,1 s, 4,316 m/s; sonra z=0 |
| Demirağ PR #37 | 2,001 | 1,955 | 0,752 | z=5,061, `Fz` 84,7 N |
| Derun `main` | 0,561 | — | 0,333 | z=−1,349’da bitti; 15 s’de z=−1,639 |
| Quad PR #37 | 2,670 | 2,670 | 0,880 | z=4,992, `Fz` 34,0 N |
| Yelkin `main` | 0,864 | 0,371 | 0 | 80 s, hız 0,177, dümen −30° |
| Yelkin PR #37 | 0,864 | 0,371 | 0 | görev 15 s; sonra hız 0,863 |
| Akıntı `main` | 0,894 | 0,707 | 0,351 | y=0,551 m |
| Akıntı PR #37 | 1,206 | 0,767 | 0,373 | y=0,701 m |
| U dönüş `main` | 0,855 | 0,412 | 0,282 | bitti, 0,287 m/s |
| U dönüş PR #37 | 1,176 | 0,771 | 0,668 | bitti, 0,350 m/s |

Mavera hızları profil tavanı 2,8 m/s’nin altındadır. PR #37 tepe hızı, 24 N ve Mavera sürüklemesiyle hesaplanan denge hızına yakındır. ARAZİ hızı 4,5 m/s tavanının altındadır; görev bittikten sonra hızın sabit kalması, sürükleme kapalıyken `Idle` komutunun aracı yavaşlatmamasıdır.

Dönüş: `+Tz=8` N·m, 2 s, üretim tahsis ve `IntegrateMarine`. Mavera yaw 92,9°, ARAZİ yaw 175° ve açısal hız tavanı 120°/s. Mini ROV yaw 14,2° ama gerçekleşen moment 0,14 N·m. Quad yaw 0. Bu açık çevrimdir; HYDRA U dönüşü kapalı çevrimdir.

Yelken birim sondası, üretim `SailboatDynamicsModel`: başlangıç hızı 0,6 m/s, kuzey rüzgârı 5 m/s, dümen −30°, 2 s. Üretim birimi yaw −4,53°. Doğru radyan yaw −80,36°.

### Uzlaşmalar

- HYDRA-002 ve HYDRA-005: varış hız bakmadan tamamlanabilir. Kaynak bunu doğrular. ARAZİ izi tamamlanmadan sonra hızın 0,872 m/s kaldığını gösterir.
- HYDRA-009: `MaxTzNm` 8’dir (`PlatformControlModule.cs:27`). Mavera yaw yetkisi 13 N·m’dir. Tavan yetkinin altındadır.
- HYDRA-011: `main` yelken rehberliği yoktur. Dümen `Tz×5` derecedir (`Program.SilReserve.cs:198`). İz dümenin −30°’de kaldığını gösterir.
- HYDRA-012: quad tepki torku etiketi yoktur. Tahsis yaw yetkisi 0 ölçtü. `main` kapı özeti izde `PROFILE_CAPABILITY_MISSING:Heading`.
- HYDRA-013: derinlik görevi −2 m’ye inmeden biter. İz bunu doğrular.
- HYDRA-016: planlayıcı dönüş yarıçapı kullanmaz. Mavera U dönüşü yine bitti. ARAZİ U dönüşü HYDRA’da da bu turda da koşulmadı.
- NEPTUNE-002: canlı Derun adımında yüzdürme yoktur. Derinlik izinde itki kesilince araç −1,64 m’de durur ve orada kalır.
- NEPTUNE-004: tek araç kapalı çevriminde yaw işareti kendi geometrisiyle tutarlıdır. Mavera `+Y` iskele, Derun `main` sol itici `y=−0,18`. Bu çapraz denetim kapalı çevrim yaw işaretini Runtime ile yeniden ölçmedi; tahsis sondası Mavera `+Tz` isteğini `+Tz` olarak gerçekleştirdi.
- NEPTUNE-005: yüzey ve kara düzleme kelepçelenir. HYDRA izlerinde z=0 kalması bu kelepçeyle uyumludur.
- NEPTUNE-007: akıntı doğrusal sürükleme × akıntı olarak eklenir. Mavera akıntı koşusu |y|≤1 m içinde bitti.
- NEPTUNE-008: canlı tahsiste aktüatör gecikme modeli yoktur. `ActuatorManager` slew 25 /s uygular; bu 0,08 s birinci mertebe model değildir.
- NEPTUNE-013: ARAZİ sürüklemesi kapalıdır. İz, görev sonrası sabit hızı gösterir.
- NEPTUNE_ATHENA yelken birim hatası `main` için doğrudur. Bu tur açık çevrim dümen tepkisini ölçtü.

### Çelişkiler ve kaynakla çözüm

1. **HYDRA-009 “8 N·m yaw tavanı” yeterli açıklama mı?** Hayır. Kaynak, tavanın ardından `tz *= yawConfidence` yapar (`PlatformControlModule.cs:209-211`). `yawConfidence`, yaw yetkisinin surge yetkisine oranıdır (`VehicleCapabilityProfileFactory.cs:267-278`). Mavera’da gerçekleşen dönüş momenti 1,63 N·m’dir. HYDRA yaw basamağını ölçmediğini yazmıştı. Çelişki değil, eksik ölçümdür. Yeni bulgu HN-001.

2. **HYDRA-012 quad kalkışı.** `main` reddi izde durur. PR #37 kalkışı biter. Hover kuvveti gerçekleşebilir: sonda `Fz` 31,4 N üretti, iz hover `Fz` yaklaşık 34 N. Yatay `Fx` gerçekleşmez. HYDRA yatay quad görevini ölçmedi. Kalkışın bitmesi, yatay nokta komutunun gerçekleştiği anlamına gelmez. HN-004.

3. **HYDRA-013 ve yüzdürme.** Erken varış görev kuralıdır; HYDRA’nın kök nedeni kaynakla uyumludur. Eksik yüzdürme ayrıdır: itki sıfırlanınca derinlik yerinde kalır. Gerçek Derun yaklaşık +1,56 N net kuvvetle yükselirdi (NEPTUNE-002). SIL derinlik tutuşu bu yüzden gerçek araçtan daha sakin görünür.

4. **HYDRA akıntı başarısı.** |y| 0,55–0,70 m, ölçüt 1,0 m. Bitki bağıl hızın karesel terimini kullanmaz (NEPTUNE-007). Koşu, bu eksik modelde yanal sapmanın 1 m altında kaldığını gösterir. Gerçek akıntı reddi değildir. İki rapor burada çelişmez; HYDRA fizik sorusunu kapsam dışı bırakmıştı.

5. **NEPTUNE-004 ve kontrol işareti.** Tahsis `+Tz` isteğini Mavera’da `+Tz` üretti. Mini ROV’de işaret ve büyüklük bozuldu. Bu, aileler arası `+Y` etiketi farkından ayrı bir tahsis hatasıdır. HN-002.

6. **PR #37 yaw çarpanı.** `7e52a5b8` çarpanı yalnız dinamik model ataleti yokken uygular. Varsayılan model kapalıdır; HYDRA koşularında çarpanın kalktığı bu turda ölçülmedi. `MaxTzNm` 8 durur.

7. **Simülasyon P04.** `bb94d40c` kontrol tavanını ve yelken birimini değiştirmez. HYDRA bu dalı kontrol düzeltmesi olarak kullanmadı. Bu dal `main` kontrol açığını kapatmaz.

### Birleştirilmesi gereken bulgular

- HYDRA-009 ile HN-001 birlikte okunmalı. 8 N·m tavanı ve güven çarpanı aynı yaw komutunun iki kesimidir. HN-001, HYDRA-009’un yerine geçmez.
- HYDRA-011 ile HN-005 birlikte okunmalı. Rehberlik yokluğu ve birim hatası `main` Yelkin sonucunu birlikte üretir.
- HYDRA-012 ile HN-004 birlikte okunmalı. Kapı reddi ile yatay kuvvetin itememesi ayrı kabul maddeleridir.
- HYDRA-002 ile NEPTUNE-013 birlikte okunmalı. ARAZİ’nin durmaması görev kuralı ve sıfır sürüklemenin ortak sonucudur.
- HYDRA-013 ile NEPTUNE-002 birlikte okunmalı. Erken varış ile eksik hidrostatik ayrı köklerdir.
- NEPTUNE-004, Mini ROV tahsis işareti için tek başına yeterli açıklama değildir.

### Rapor düzeltmeleri

HYDRA:

- HYDRA-009, yaw basamağının ölçülmediğini doğru yazmış. Ölçüm, 8 N·m tavanının çoğu araçta hiç görülmediğini gösteriyor; güven çarpanı momenti daha önce kesiyor.
- “Mavera yaw tavanı 8 N·m” ifadesi tahsis yetkisi 13 N·m ile karışmamalı. Kontrolcünün düzeltme sonrası tavanı güven nedeniyle yaklaşık 1,6 N·m’dir.
- Quad PR #37 kalkışının bitmesi, yatay hareketin gerçekleştiğini göstermez.
- Mini ROV ve Surface MK1 HYDRA matrisinde yoktur. Bu araçlarda kontrol kararı bu turda tahsis sondasıyla bakıldı, SIL görev koşusuyla bakılmadı.

NEPTUNE:

- NEPTUNE-004 kapalı çevrim yaw işaretinin tutarlı olduğunu Derun için göstermişti. Mini ROV tahsisi bu sonucu bütün araçlara yaymaz.
- Yelken birim hatası NEPTUNE fizik raporunun bulgu listesinde yoktu; NEPTUNE_ATHENA’da vardı. Kontrol etkisi bu çapraz denetimde ölçüldü.

### Yeni bulgular

Yalnız bu çapraz denetimin yeni kayıtları `HYDRA_NEPTUNE.csv` içindedir.

- HN-001: yaw güven çarpanı.
- HN-002: Mini ROV yaw tahsisi ve işaret.
- HN-003: MK1 duruşta yaw yok; 85° kuralı surge’ü keser.
- HN-004: quad yatay kuvvet ve pitch ile öteleme yok.
- HN-005: Yelkin derece/s sönümü dümen tepkisini düşürür (PR #37'de düzeltilmiş).
- HN-006: 24 N surge tavanı profil yetkisiyle uyumsuz.

### Eksik fiziğin kontrolü nasıl gösterdiği

- **Yüzdürme yok.** Derun derinlik, itki kesilince yerinde kalır. Kontrol daha kararlı görünür.
- **Aktüatör gecikmesi yok.** Kuvvet bir tikte uygulanır. Kazançlar gerçek ESC gecikmesine göre iyimser kalır (NEPTUNE-008). Slew vardır; ölçülmüş gecikme değildir.
- **Düzlem kelepçesi.** Mavera, MK1, ARAZİ ve Yelkin roll/pitch yapmaz. Yelken yatması silinir (NEPTUNE-005, NEPTUNE-014). Yanal kontrol daha kolay görünür.
- **Akıntı modeli.** Doğrusal ek kuvvet, bağıl akış değildir. Mavera akıntı koşusu bu modelde geçti.
- **ARAZİ sürüklemesi kapalı.** Hız komutu daha kolay tutulur; durma mesafesi sürükleme ile kısalmaz. İz, görev sonrası hızın düşmediğini gösterir.
- **Yelken birimi.** `main` sönümü aşırı büyüktür. Tekne daha zor döner. PR #37 birimi düzeltir; HYDRA PR #37 Yelkin koşusu bu yüzden `main` ile aynı fizik değildir.

### Önerilen düzeltmeler

1. Yaw komutunu profil yaw yetkisine bağla; güven çarpanını kaldır veya yalnız yetki yokken kullan. Efor S. Kabul: HN-001.
2. Mini ROV yaw tahsisini işaret ve büyüklük testine bağla. Efor M. Kabul: HN-002.
3. Tek yönlü teknede büyük başlık hatasında ileri itki tabanı bırak. Efor S. Kabul: HN-003.
4. Quad yatay hareketi pitch ile üret veya yatay görevi reddet. Tepki torkunu profile yaz. Efor M. Kabul: HN-004.
5. `main` yelken durumunda `FromVehicleState` kullan. Efor S. Kabul: HN-005.
6. Surge tavanını profil yetkisinden al. Efor S. Kabul: HN-006.
7. HYDRA-002 ve HYDRA-013 kapanmadan varış başarısı fiziksel durma sayılmasın. Efor S. Bu maddeler yeni bulgu değildir.

### Doğrulanmayanlar

- Tam Runtime ile Mini ROV, MK1, quad yatay nokta ve Yelkin kapalı çevrim birim karşılaştırması koşulmadı.
- ARAZİ U dönüşü, kayma ve durma mesafesi koşulmadı.
- Demirağ ileri uçuş geçişi koşulmadı.
- Blue Horizon `1aed6b47` kontrol satırları okunmadı.
- PR #37 dinamik model açıkken yaw çarpanının kalkıp kalkmadığı ölçülmedi.
- HYDRA izleri kuvvet ve yaw kaydetmez; doyum oranı tahsis doyumudur, gerçekleşen moment değildir.
- Gerçek araç, HIL ve saha yoktur.

### Kaynak bağları

- Yaw güven çarpanı: [PlatformControlModule.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Core/Modules/Control/PlatformControlModule.cs#L209-L211)
- Kuvvet tavanları: [PlatformControlModule.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Core/Modules/Control/PlatformControlModule.cs#L21-L27)
- 85° surge kesimi: [PlatformControlModule.Navigation.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Core/Modules/Control/PlatformControlModule.Navigation.cs#L169-L170)
- Güven oranı: [VehicleCapabilityProfileFactory.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Core/Vehicles/Actuation/VehicleCapabilityProfileFactory.cs#L267-L278)
- Limiter mutlak tavan kapalı: [SafetyLimiter.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Core/Modules/SafetyLimiter.cs#L62-L63)
- Yelken durum kurulumu: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L189)
- Yelken sönümü: [SailboatDynamicsModel.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Simulation/Dynamics/SailboatDynamicsModel.cs#L240)
- PR #37 yelken birimi: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L232)
- Simülasyon P04 yelken birimi: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/bb94d40caeb6d7ea8325bbf64940d77176e6023b/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L194)

### Yeniden üretim

Tahsis sondası: her komut için yeni `ActuatorManager`, tek `Apply`. İlk deneme aynı yöneticiyi ardışık komutlarda kullandı; slew yüzünden sonuçlar atıldı. Kontrolcü sondası `PlatformControlModule.Update`, duruş, hedef `(12,0)` ve `(0,12)`, hız 1,2 m/s, `dt` 0,05. Yelken sondası `SailboatDynamicsModel` ve `IntegrateMarine`, başlangıç 0,6 m/s, kuzey rüzgârı 5 m/s, dümen −30°, 100 × 0,02 s, düzlem kelepçe, sürükleme sıfır. HYDRA sayıları ham JSON örneklerinden yeniden hesaplandı.

Bu dosyalar depo içine yazılmadı. Önceki artefaktlar değiştirilmedi.

---

## NEPTUNE + ATHENA çapraz denetim — ikiz ve simülasyon aynı fiziği mi kullanıyor?

**Soru (Brief Bölüm 16):** Dijital ikiz ile simülasyon aynı fiziksel varsayımları kullanıyor mu?  
**Yetki:** Salt okunur. Önceki NEPTUNE artefaktları değiştirilmedi. Commit, push, PR yok.  
**Tarih:** 29 Aralık 2026

### Doğrudan yanıt

Hayır. `main` üzerinde canlı bitki ile dijital ikiz rollout aynı fiziksel varsayımları kullanmaz.

Canlı hareket `IntegrateMarine` artı aileye göre yerçekimi, lastik, yelken ve düzlem kelepçesidir. İkiz ise `PredictiveRolloutEngine` içinde RK4, ek kütle, profil sürüklemesi ve ufuk boyunca sabit gövde kuvvetidir. Yerçekimi, yüzdürme, yelken kuvveti, lastik ve düzlem kelepçesi ikizde yoktur. Ayrıca `main` ikizi, kestirimdeki açısal hızı derece/saniye olarak radyan/saniye alanına yazar. Aynı başlangıç ve aynı kuvvetle 2 saniyelik sonda, sekiz profilin hiçbirinde yörüngenin çakışmadığını gösterdi.

`development/autonomy-core-p04` @ `7e52a5b8` ve Blue Horizon @ `1aed6b47` ikize denetleyici adımı, birim dönüşümü ve hava aracı için ağırlık ekler. Bu, `main` sorununu kapatmaz. Yelken hâlâ çatalda yoktur. `development/simulation-engine-p04` @ `bb94d40c` ikiz motorunu değiştirmez; açısal hız birim hatası o dalda da durur.

### İncelenen SHA’lar

| Rol | SHA | Bu çapraz denetimde |
|---|---|---|
| `main` | `44c663533402305c7f611c56434aad2d34491bf5` | Birincil kaynak ve sonda |
| `development/simulation-engine-p04` | `bb94d40caeb6d7ea8325bbf64940d77176e6023b` | İkiz dosyası `main` ile aynı; `SilReserve` birim hatası duruyor |
| `development/autonomy-core-p04` | `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` | ATHENA’nın andığı pin. Uzak uç bu turda `97fb922dcc78747843091080139427230ba0ac6e` olmuş; pin dışı uç okunmadı |
| Blue Horizon, ATHENA | `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` | İkiz ve `LearnedModels` okundu. Uzak uç `d1f5899fb7fe09bdae695431194de557df9b1adf` olmuş; okunmadı |
| Blue Horizon, NEPTUNE | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | `1aed6b47` ile ikiz motor farkı yok; fark filo/`LearnedModels` tarafında |

Karşılaştırılan belgeler: ATHENA raporu ve `ATHENA.csv`; NEPTUNE’un son raporu ve `NEPTUNE.csv`. İki rapor da kendi sözüyle kanıt sayılmadı.

### Araç bazında canlı bitki ve ikiz (`main`)

Ortak ikiz ayarı: `PredictiveRolloutBudget` varsayılan ufku 4 s (`PredictiveRolloutEngine.cs:38`), sonda 2 s; ikiz adımı 0,05 s; RK4; kuvvet ufuk boyunca sabit. Canlı adım `TickMs=20` için 0,02 s, `IntegrateMarine`.

| Araç | Canlı bitki | İkiz rollout | Aynı mı |
|---|---|---|---|
| Mavera | `IntegrateMarine`, profil sürüklemesi, düzlem kelepçe, hız tavanı 2,8 m/s, ek kütle yok | RK4, ek kütle 2,0/5,5/6,0 kg, aynı sürükleme sayıları, kelepçe yok, tavan yok | Hayır |
| Surface MK1 | Aynı düzlem yol, sürükleme açık | RK4 + ek kütle, kelepçe yok | Hayır |
| Derun | `IntegrateMarine`, sidecar sürükleme, hidrostatik yok, Z kelepçesi | RK4 + ek kütle, hidrostatik yok, Z serbest | Kısmen: ikisi de yüzdürmez; integratör, ek kütle ve birim farklı |
| Mini ROV | Derun ile aynı yapı | RK4 + ek kütle | Hayır |
| ARAZİ | Sürükleme kapalı, lastik yanal kuvvet, düzlem kelepçe | Profil sürüklemesi `enabled=false` olsa da uygulanır; lastik yok | Hayır |
| Quad | Sürükleme kapalı, `AerialFlightPhysics` yerçekimi ve doğrusal hava sürüklemesi, zemin kelepçesi | Yerçekimi yok; kapalı sürükleme yine uygulanır | Hayır |
| Demirağ | Quad ile aynı canlı yol; kanat modeli yok | Yerçekimi ve kanat yok; profil sürüklemesi uygulanır | Hayır |
| Yelkin | `SailboatDynamicsModel`, sonra sürükleme sıfır, düzlem kelepçe. Açısal hız derece/s olarak modele girer | Yelken modeli yok; itici olmadığı için `EvaluateSilReserve` surge=0 verir | Hayır |

Diğer ortak farklar, sekiz profil için:

- **Kütle ve atalet.** İkisi de profil kütlesini kullanır. Gizli bitki ölçeği yalnız canlı `_physics` değerini çarpar (`Program.Bootstrap.cs:242-263`). İkiz nominal profili veya öğrenilmiş modeli kullanır; gizli kütle ölçeğini okumaz. Bu ayrım tasarım gereğidir (`Program.SilReserve.cs:328-329`): gizli bitki, öğrenmenin keşfetmesi gereken farktır.
- **Sürükleme bayrağı.** Canlı çözücü `EnableHydrodynamicDrag` kapalıysa sürüklemeyi sıfırlar. İkiz `profile.Physical.Hydrodynamics.LinearDrag` değerini bayrağa bakmadan alır (`PredictiveRolloutEngine.cs:276-278`).
- **Açısal sürükleme.** Canlı hem doğrusal hem karesel kullanır. İkiz yalnız doğrusal açısal sürükleme kullanır (`PredictiveRolloutEngine.cs:357-359`).
- **Akıntı.** İkiz bağıl hızla sürükler (`PredictiveRolloutEngine.cs:348-354`). Canlı, doğrusal sürükleme × akıntı ekler; karesel bağıl terim yoktur.
- **Kuvvetin kaynağı ve ufukta tutulması.** `main` ikizi kuvveti aktüatör tahsisinden almaz; istenen hızdan `min(20, v·10)` ve yön hatasından `clamp(hata/10, ±4)` gibi sezgisel değerler üretir (`Program.SilReserve.cs:348-365`). `ConstantForceBodyN` ve `ConstantTorqueBodyNm` her adımda tekrarlanır. Canlı kontrol her tikte yeni kuvvet üretir.
- **Aktüatör.** İkisi de anlık kuvvet varsayar. `ActuatorDynamicsModel` canlıda da ikizde de yoktur.
- **Enerji.** İkiz `25 W + |F| * 3,5 W/N + |τ| * 5 W/(N·m)` kullanır (`PredictiveRolloutEngine.cs:367-368`, `Program.SilReserve.cs:365`). Canlı bitki bu gücü hareket denklemine koymaz.
- **Çerçeve.** İkisi de aynı `Orientation` matematiğini kullanır. İkiz itici konumlarını kullanmaz, kuvveti doğrudan gövde ekseninde uygular; bu yüzden profil Y işareti farkı ikize taşınmaz.
- **Hız tavanı.** Canlı `MaxSimulationSpeedMps` uygular. İkiz `SimulationEngine` doğrudan kurulduğu için tavan koymaz.

### Ölçülen sapma

Sonda `main` derlemelerine karşı, depo dışında koşuldu. Canlı taraf Runtime sürecini değil, `Program.SyntheticPhysics` ve `ApplyEnvironmentalDisturbance` ile aynı sırayı yeniden kuran bir kopyadır: yelken, lastik, hava yerçekimi, düzlem kelepçe, `IntegrateMarine`. Bu yüzden sayı, tam Runtime tikinin ölçümü değildir.

Girdi: ufuk 2 s, canlı `dt=0,02`, ikiz `dt=0,05`, gövde kuvveti `(8, 0, 0) N`, moment `(0, 0, 0,4) N·m`, akıntı 0, rüzgâr 0, başlangıç hızı 0. Su altı `z=-1`, hava `z=2`, diğerleri `z=0`.

| Araç | Canlı x (m) | İkiz x (m), üretim birimi | Konum farkı (m) | Not |
|---|---:|---:|---:|---|
| Mavera | 0,671 | 0,626 | 0,044 | Başlangıç dönüşü 0 olduğu için birim hatası bu koşuda görünmedi |
| Surface MK1 | 0,846 | 0,797 | 0,050 | |
| Derun | 0,655 | 0,622 | 0,034 | |
| Mini ROV | 0,843 | 1,464 | 0,674 | |
| ARAZİ | 0,424 | 0,414 | 0,016 | İkiz kapalı sürüklemeyi yine uyguladı |
| Quad | 0,987 | 1,957 | 2,374 | Canlı z=0’a düştü; ikiz z=2’de kaldı |
| Demirağ | 1,635 | 1,801 | 2,007 | Aynı düşey ayrım |
| Yelkin | 0,000 | 0,293 | 0,293 | Eşit koşul değil: canlı kopya 8 N'yi uygulamadı. Üretimde ikiz surge=0 verir |

Başlangıç yaw hızı 20 derece/s, kuvvet 0, Derun, 2 s:

| Yol | yaw (derece) |
|---|---:|
| Canlı `IntegrateMarine` | 0,612 |
| İkiz, `main` gibi dereceyi radyan alanına yazınca | 19,069 |
| İkiz, `FromVehicleState` ile derece→radyan | 0,334 |

Aynı birim hatası canlı yelken adımında da var. Yelken sönümü, `wz=20` derece/s: üretim birimiyle `Tz=-200,0 N·m`; doğru radyanla `Tz=-3,49 N·m`. Kaynak: `main` `Program.SilReserve.cs:189` derece/s değerini `RigidBody6DofState` kurucusuna verir; `SailboatDynamicsModel.cs:240` bu alanı radyan/s sanır.

İkiz adımını 0,02 s yapmak konum farkını kapatmadı. Sapmanın ana nedeni adım boyu değildir.

### Uzlaşmalar

- NEPTUNE-006 ile ATHENA-009 aynı boşluğu söyler: ikiz, canlı bitkinin aile kuvvetlerini taşımaz. Kaynak ikisini de doğrular.
- ATHENA-007 doğrudur: kararı değiştirebilen yol `EvaluateSilReserve`’dir. `LiveDigitalTwinSession` ayrı bir yankıdır. NEPTUNE raporu bu ayrımı işlememişti; çelişki değil, kapsam farkı.
- ATHENA-011 doğrudur: `Runtime:DecisionStateMode` yoksa politika `ReferenceSilTruthAllowed` olur (`Program.cs:255-258`). `--sil-route` `EstimatedOnly` yazar (`Program.SilRoute.cs:51`).
- ATHENA-006’nın kod kapısı doğrudur: rezerv varsayılanı 10 Wh (`Program.SilReserve.cs:373-376`). Bu çapraz denetim AC20 CSV’sini yeniden saymadı; 33 sıfır mesafe sayısı ATHENA’nın kampanya ölçümüdür, burada tekrarlanmadı.
- ATHENA-010 doğrudur: `Program.cs:1261-1262` sabit 0,15 m ve 0,05 m/s yazar. Bu, fizik varsayımı farkından ayrı bir belirsizlik sorunudur.
- ATHENA-013 doğrudur: SysID üretim hareket döngüsünde yoktur. İkiz tahmini fizik rollout’tur.
- ATHENA-022’nin dal tarifi, pinli `7e52a5b8` için doğrudur: `Act` vardır (`PredictiveRolloutEngine.cs:122`, döngü `:372`). `main` hâlâ sabit kuvvet kullanır.
- ATHENA-025 doğrudur: Blue Horizon `main` değildir. `1aed6b47` ikizi `main`’den farklıdır ve `LearnedModels.cs` öğrenilmiş oranları yapılandırmaya yazar.

### Çelişkiler ve kaynakla çözüm

1. **“P04 ikizi düzeltti” ifadesi hangi dal?** ATHENA-009 “P04 dalında Act geri çağrısı eklenmiş” der ve SHA vermez. ATHENA-022 bunu `development/autonomy-core-p04` @ `7e52a5b8` diye bağlar. Kaynak: `Act` bu SHA’da vardır. `development/simulation-engine-p04` @ `bb94d40c` içinde `PredictiveRolloutEngine.cs` `main` ile aynıdır; `SilReserve.cs:400` hâlâ derece/s değerini dönüştürmeden geçirir. Çözüm: ikiz düzeltmesi PR #37 dalındadır, PR #36 dalında değildir.

2. **NEPTUNE Blue Horizon SHA’sı ile ATHENA SHA’sı.** NEPTUNE `439a5b51` denetledi. ATHENA `1aed6b47` kullandı. `git diff` bu iki SHA arasında `PredictiveRolloutEngine.cs` ve `Program.SilReserve.cs` değiştirmez. İkiz fiziği için iki rapor aynı kodu görmüştür. `LearnedModels.cs` yalnız `1aed6b47` tarafında yenidir. Çelişki, ikiz denkleminde değil, denetlenen uçtadır.

3. **İkiz sürüklemesi canlı ile aynı mı?** NEPTUNE-006 ikizin profil sürüklemesini kullandığını söyler. Canlı çözücü kapalı bayrakta sürüklemeyi sıfırlar. ARAZİ, quad ve Demirağ için ikiz, canlının kapattığı katsayıyı açar. ATHENA-009 bunu ayrıca yazmaz. Kaynak NEPTUNE’un bu ayrıntısını doğrular; ATHENA’nın “aynı varsayım yok” hükmü yine doğrudur, gerekçe eksik kalmıştır.

4. **Yelken.** ATHENA-009 itkisiz yelkenlide surge=0 der. `main` `Program.SilReserve.cs:353-356` bunu doğrular. Canlı Yelkin rüzgârla kuvvet üretir. Sonda rüzgâr 0 iken canlı yerinde kaldı. Üretim ikizi surge=0 verdiği için bu özel durumda yerinde kalabilir; rüzgâr varken canlı hareket eder, ikiz etmez. Bu çapraz denetim rüzgârlı ikiz koşusu yapmadı.

5. **Açısal hız birimi.** Ne NEPTUNE-006 ne ATHENA-009 bu hatayı yazmış. Kaynak ve sonda çelişkiyi değil, iki raporun da kaçırdığı ortak boşluğu gösterir. `main` ve simülasyon P04 etkilenir. Otonomi P04 ve Blue Horizon `FromVehicleState` kullanır (`7e52a5b8` `SilReserve.cs:456`, `1aed6b47` `:497`).

6. **ATHENA-022 “sabit moment dönüşü bitirmez”.** `main` için doğru. Otonomi P04 `PredictedControl` ile momenti duruma göre yeniler. Bu dalda sayısal 90 koşu bu çapraz denetimde koşulmadı; ATHENA da koşmadığını yazmış. Sayısal iddia hâlâ doğrulanmamış.

### Birleştirilmesi gereken bulgular

- **NEPTUNE-006 + ATHENA-009:** tek kayıt: ikiz ile canlı bitki aynı kuvvet yasasını kullanmaz. NEPTUNE integratör, ek kütle ve bayrak farkını; ATHENA yelken, hover ve lastik eksikliğini taşır.
- **NEPTUNE-011** bu birleşik kaydın ek kütle maddesi olarak kalabilir; ayrı P2 yeter.
- **ATHENA-022** `main` birleşik kaydını kapatmaz; dal durumu olarak ayrı durmalı.
- **ATHENA-007, 010, 011, 013** fizik varsayımı farkı değildir. Birleşik fizik kaydına katılmamalı.
- **ATHENA-006** karar sonucudur; fizik sapmasının tek nedeni değildir. Enerji modeli farkı ayrıca durur.

### Rapor düzeltmeleri

NEPTUNE raporuna eklenecek düzeltme, önceki dosyaya yazılmadı:

- NEPTUNE-006, `main` ikizinin açısal hızı derece/s olarak radyan/s alanına yazdığını söylemiyordu. Bu eksik, sapmayı özellikle dönen araçta büyütür.
- NEPTUNE, ikizin `EnableHydrodynamicDrag=false` bayrağını yok saydığını teslim 3 madde 8’de yazmıştı; NEPTUNE-006 metni bunu kısa geçmişti.

ATHENA raporuna eklenecek düzeltme:

- ATHENA-009’daki “P04” ifadesi `7e52a5b8` diye sabitlenmeli. Simülasyon P04 bu düzeltmeyi içermez.
- ATHENA-009, ikizin kapalı sürükleme bayrağını yok saydığını ve `main` açısal hız birimini yazmıyor.
- ATHENA-022, otonomi P04’te `PredictedControl` yelken için `null` döner (`7e52a5b8` `Program.SilReserve.cs:318`; `HasAnyActiveThruster` yoksa). Yelken çatalı bu dalda da yoktur. Hava aracında ağırlık eklenir (`SilReserve.cs:323-331`); bu, `main` için geçerli değildir.

### Önerilen düzeltmeler

1. **Birim (S).** `main` ikiz ve yelken girişinde `RigidBody6DofState.FromVehicleState` kullan. Doğrulama: 20 derece/s başlangıçta üretim ikizinin 2 s sonundaki yaw değeri, `FromVehicleState` ile kurulan referansla aynı olmalı. Bugün Derun’da 19,07° ve 0,33°.
2. **Tek kuvvet yasası (M).** İkiz, canlı bitkinin o tikteki kuvvetlerini kullansın: yerçekimi, lastik, yelken, bağıl akıntı, kapalı sürükleme bayrağı. Doğrulama: aynı kuvvet ve doğru birimle 2 s konum farkı, düzlem araçta birkaç cm mertebesine insin. Alternatif: ikizi yalnız enerji sezgiseli diye etiketle, yörünge tahmini diye sunma.
3. **Sabit kuvveti kaldır (M).** Ufuk boyunca denetleyiciyi yeniden çağır. Otonomi P04 bunu kara/deniz/hava için kısmen yapıyor; yelken hâlâ dışarıda. Doğrulama: sabit moment, dönüş bitince momenti sıfırlasın.
4. **Gizli bitki (XS).** Gizli ölçek ikize verilmemeli; bu, öğrenme deneyinin kasıtlı farkıdır. Telemetride ikizin nominal mi öğrenilmiş mi olduğu görünsün ve fizik eşdeğerliği testleri gizli ölçek 1,0 iken koşulsun.
5. **Dal birleştirme (S).** İkiz düzeltmesi alınacaksa kaynak `7e52a5b8` veya onu içeren uç olsun; `bb94d40c` bu işi yapmaz.

### Doğrulanmayanlar

- Tam Runtime süreci ile aynı senaryonun yeniden koşulması. Sonda canlı yolu yeniden kurdu.
- Rüzgârlı Yelkin’de ikiz surge=0 ile canlı yelken kuvvetinin sayısal farkı.
- Otonomi P04 ve Blue Horizon üzerinde aynı 2 s sondanın yeniden derlenmesi. Bu dallar kaynak olarak okundu, çalıştırılmadı.
- AC20 33 sıfır mesafe sayımının tekrarı.
- Uzak uçlar `97fb922d` ve `d1f5899f`.
- Gizli bitki ölçeği açıkken ikiz sapması.

### Kaynak bağları

- İkiz döngü: [PredictiveRolloutEngine.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Simulation/DigitalTwin/PredictiveRolloutEngine.cs#L347-L368)
- İkiz sürükleme seçimi: [PredictiveRolloutEngine.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Simulation/DigitalTwin/PredictiveRolloutEngine.cs#L276-L278)
- `main` birim hatası: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L371)
- Yelken surge=0: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L353-L356)
- Yelken durum kurulumu: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L189)
- Derece→radyan dönüşümü: [RigidBody6DofState.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Simulation/Core/RigidBody6DofState.cs#L87-L93)
- Karar kipi: [Program.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Runtime/Program.cs#L255-L258)
- Gizli bitki: [Program.Bootstrap.cs](https://github.com/TunahanDso/Hydronom/blob/44c663533402305c7f611c56434aad2d34491bf5/src/Hydronom.Runtime/ProgramParts/Program.Bootstrap.cs#L242-L263)
- Otonomi P04 `Act`: [PredictiveRolloutEngine.cs](https://github.com/TunahanDso/Hydronom/blob/7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454/src/Hydronom.Simulation/DigitalTwin/PredictiveRolloutEngine.cs#L118-L122)
- Simülasyon P04 birim hatası duruyor: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/bb94d40caeb6d7ea8325bbf64940d77176e6023b/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L400)
- Blue Horizon birim dönüşümü: [Program.SilReserve.cs](https://github.com/TunahanDso/Hydronom/blob/1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee/src/Hydronom.Runtime/ProgramParts/Program.SilReserve.cs#L497)

### Yeniden üretim

Sonda kaynakları bu turda `/tmp/cross-audit` altındaydı; kalıcı değildir. Aynı sayılar için: sekiz profili `VehicleProfileJsonLoader` ile yükle; canlı kopyayı yukarıdaki sırayla 100 × 0,02 s ilerlet; ikizi `EvaluateRollouts` ile 40 × 0,05 s koştur; bir kez `AngularVelocity` değerini dönüştürmeden, bir kez `FromVehicleState` ile ver. Derun birim deneyi kuvvet 0, başlangıç `wz=20` derece/s, 2 s.

Bu dosya depo içine yazılmadı. Önceki NEPTUNE artefaktları değiştirilmedi.

---

## ARGUS + ATHENA çapraz denetim — öğrenme gözlemleri

**Soru (BRIEF BÖLÜM 16):** Öğrenme modellerinin kullandığı gözlemler geçerli, yeterli ve zaman açısından tutarlı mı?

**Kapsam:** Salt okunur. Kaynak kod `main` @ `44c663533402305c7f611c56434aad2d34491bf5` üzerinde yeniden okundu. Geliştirici belgeleri ve önceki rapor cümleleri tek başına kanıt sayılmadı. Çelişkiler kaynak kod ve kampanya kayıtlarıyla çözüldü.

**Doğrudan hüküm:** Gözlemler bu üç ölçütte birlikte yeterli değildir.

- **Geçerlilik: kısmi.** Kampanya sistem kimliklendirmesi ve Predictive ikiz, kampanya yapılandırması `EstimatedOnly` iken kabul edilmiş kestirimi okur. Canlı ikiz oturumu, kabul edilmiş kestirim yokken fizik durumu değerlerini `SimulationEstimated` etiketiyle alır. Derun kayıtlarında yatay kestirim bütün örneklerde `0,0`dır. Yelkin rüzgârı anemometre örneği değildir.
- **Yeterlilik: yetersiz.** Intelligence Lab sözleşmesi gövde `surge_mps`, `yaw_rad_s`, `achievedFx` ve kimlik alanları ister. Yayımlanmış SIL telemetrisi ve ham tick arşivi bu sözleşmeyi karşılamaz. Derun profilinde GPS yoktur; yatay hız gözlenemez.
- **Zaman tutarlılığı: kısmi.** SIL saati deterministiktir ve ham tick aralığı 0,05 s’dir. Dışa aktarılan telemetri örnekleri 0,5 s aralıklıdır. Canlı ikiz zaman damgası sensör yakalama zamanı değildir. Eksik hız, held-out hız hatasında `0` yazılır.

---

### 1. İncelenen SHA’lar

| Kaynak | SHA | Not |
|---|---|---|
| `main` | `44c663533402305c7f611c56434aad2d34491bf5` | GitHub ve yerel checkout aynı. `main` ilerlememiş. |
| ARGUS raporunun PR #37 SHA’sı | `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` | ARGUS bu SHA’yı incelemiş. |
| PR #37 güncel uç | `97fb922dcc78747843091080139427230ba0ac6e` | Bu çapraz denetim sırasında dal ilerlemiş. Gözlem yolu hükmü `main` koduna dayanır; yeni uç yeniden taranmadı. |
| ARGUS Blue Horizon | `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` ve `d1f5899fb7fe09bdae695431194de557df9b1adf` | ARGUS yeni uçta ARGUS yollarında fark olmadığını yazmış. Güncel dal ucu `d1f5899f`. |
| v2 135 üreticisi | `bc49c9b650a93cb827d64d924f0e8324c1e7307c` | Kayıtlar bu SHA ile üretilmiş; `main` HEAD değil. |
| PR #30 | `9f10f5d7c37bab5c0055ddc9716bd2df0de039fe` | Lab kimliklendirme kodu `main` içeriğiyle aynı sözleşme. |

Bu çapraz denetimde yeni test koşulmadı. Sayılar mevcut `telemetry_runs_v1.json` ve `raw_ticks_all_runs.jsonl.gz` üzerinden sayıldı.

---

### 2. Gözlem yolu

Ortak ön zincir, kampanya SIL koşusunda:

```
Fizik durumu (_state)
  → sim IMU/GPS/depth
  → CapabilityDrivenStateEstimator
  → VehicleStateStore
  → SilSession estX/estVx/... (kestirim yoksa null)
```

Kampanya üreticisi `DecisionStateMode=EstimatedOnly` yazar. Varsayılan host bu anahtarı yazmaz; o durumda karar okuması fizik gerçeğine izin verir. Öğrenme tüketicileri aynı ön zinciri kullanmaz.

---

### 3. Tüketici tablosu

| Tüketici | Gerçek girdi | Geçerlilik | Yeterlilik | Zaman | Kanıt |
|---|---|---|---|---|---|
| Kampanya sistem kimliklendirmesi | SIL stdout: `estX/Y/Z`, `estVx/Vy/Vz`, `estYawDeg`, `estYawRateDeg`, `achievedFx/Fy/Fz/Tz`, `simTimeSec`. Eksik kestirim `NaN` olur. | Kampanya `EstimatedOnly` açar. Tanımlayıcı `NaN` konumu atlar. Yorum “sıfır fizik gerçeği” der; girdi kestirimdir, ham sensör değildir. | `achievedFx` ham arşivde 72322/72322 dolu. Derun’da GPS yok; surge kimliği `HasGps` ile kapanır. Yatay hız gözlemi yok. | `DtSeconds` örnekte sabit `0.05` yazılır; kimlik `simTimeSec` farkını kullanır. `dt` ≤ 1e-4 veya > 0,5 s atlanır. | `AutonomousCommissioningAc15To20AcceptanceTests.cs` 478, 564–604; `DynamicsSystemIdentifier.cs` 186–196; Derun `sensors.json` GPS satırı yok |
| Predictive dijital ikiz | `EvaluateSilReserve(intent, decisionState, …)`. Kapı: EstimatedOnly, kabul edilmiş kestirim, truth read = 0. | Kapı geçerse `decisionState` kestirimdir. Kapı geçmezse niyet değişmez. Belirsizlik kestirimden gelmez; varsayılan `0.15` m. | Rollout gövde kuvveti ve sürükleme kullanır. Yelken, hover ve kayma bu çatalda yok. Akıntı `Simulation:Current*` yapılandırmasından gelir. | Yaş `NowUtc() - store.Current.TimestampUtc`. SIL’de `NowUtc` deterministik saattir. | `Program.cs` 739–744, 837; `DualStateSourceBoundary.cs` 244–283; `Program.SilReserve.cs` 275–284, 314–317, 323–325, 393 |
| Canlı ikiz oturumu | Kabul sayısı > 0 ise store pozu; değilse `_state` konum/hız/yön. | `SimulationTruth` alanı reddedilir. Host, kestirim yokken fizik değerini `SimulationEstimated` diye etiketler. Red kapısı bu yedek yolu görmez. | Sabit belirsizlik `0.15` m ve `0.05` m/s. Ölçülmüş kuvvet yalnız başarılı HydRust sonucunda vardır. | `SampleTimestampUtc = NowUtc()`. `SimulationTimeSeconds = (tick+1)*dt`. Tazelik 2 s. Sensör yakalama zamanı taşınmaz. | `Program.cs` 1229–1262; `LiveDigitalTwinRuntime.cs` 233–238, 282–287 |
| Uyarlamalı kontrol | Canlı gözlem okumaz. `ActiveDigitalTwin:LearnedModel:*` kütle, atalet, sürükleme. | Model, önceki kimliklendirmeden gelir. Kimlik ve hash uyuşmazsa süreç durur. Varsayılan kapalı. | Aileye özgü kayma, yelken kuvveti ve hover bu uyarlamada yok. | Gözlem zamanı yok; parametre koşu başında çözülür. | `Program.SilReserve.cs` 46–47, 96–157; `Program.cs` 898 |
| Intelligence Lab dışa aktarım | `telemetry_runs_v1.json` örnekleri ve ham tick gzip. | Telemetri `estimatedState` yalnız `x,y,z,yawDeg`. Ham tick `estX` ile `posX` ilk 2000 satırda eşit değil; kestirim truth kopyası değil. | Lab `prepare()` gövde hızı ve `achievedFx` ister. Telemetri örneğinde `achievedFx` yok. Ham tick’te `achievedFx` var, `surge_mps` ve `estVx` yok. | Ham tick 0,05 s. Telemetri örneği 0,5 s. Lab `dt` ile örnek aralığının eşleşmesini ister. | `observations.py` 22–36; telemetri sayımı; `RawTickArchiveRowV1` alanları; ham arşiv anahtarları |
| Çevrimdışı lab uydurması | Sözleşme sağlanırsa `estimatedState.surge_mps` ve `achievedFx`. | `scalar()` eksik veya sonlu olmayan değeri reddeder; sıfır doldurmaz. | Mevcut SIL arşivi sözleşmeyi karşılamaz. Sentetik test bu boşluğu kapatmaz. | Kuvvet `k` aralığı `[k, k+1)` için tanımlı. C# kimlik penceresi kuvveti örnek `j` üzerinden toplar. İki tüketici aynı hizayı paylaşmaz. | `observations.py` 8–11, 22–36, 54–56; `DynamicsSystemIdentifier.cs` 227–236 |

Held-out RMSE kestirime göredir, fizik konumuna göre değil (`DynamicsSystemIdentifier.cs` 720–721). Yatay gözlem yoksa yatay konum hatası `0` yazılır. Sonlu olmayan hız, hız hatasında `0` kabul edilir (`DynamicsSystemIdentifier.cs` 725–727). Bu, eksik gözlemi geçerli sıfır hız gibi kullanır.

---

### 4. Ölçülen kayıtlar (v2 Stage B, 135 koşu)

| Ölçüm | Sonuç |
|---|---|
| Telemetri koşusu | 135 |
| Telemetri örnek aralığı | Mavera, Derun, Yelkin ilk koşularda 0,5 s |
| Ham tick aralığı | Mavera Fixed Disabled, 846 tick, adım 0,05 s |
| Ham `achievedFx` boş | 0 / 72322 |
| Telemetri `estimatedState` anahtarları | `x`, `y`, `z`, `yawDeg` |
| Telemetri `surge_mps` | ilk 5 koşunun 413 örneğinde yok |
| Derun `estimatedState.x` ve `y` | 861 / 861 örnekte `0` |
| Diğer dört ailede `x=y=0` | 0 |
| Ham tick `estX,estY` = `posX,posY` | ilk 2000 satırda 0 |

Derun’da yatay kestirimin sürekli sıfır olması, ARGUS-003 yer tutucu XY kabulü ile aynı yöndedir. Bu sayım kampanyayı yeniden koşmaz; yayımlanmış kaydı okur.

---

### 5. Örtüşmeler ve uyuşmalar

- İki denetim de canlı kestiricinin CDSE olduğunu, EKF’nin Runtime’da örneklenmediğini ve Intelligence Lab’in Runtime’a model yazmadığını söyler.
- İki denetim de öğrenmenin görev faydasını tahmin hatası düşüşünden ayırır. Bu çapraz denetim o hükmü değiştirmez; gözlem yolunun fayda sorusundan önce geldiğini ekler.
- ARGUS-006 ile ATHENA yelken boşluğu aynı yöne bakar: Yelkin rüzgârı sensör örneği değildir. v2 telemetri `observation.windNorthMps` taşır; Yelkin ilk örnekte değer `-5.5`. Bu, simülasyon rüzgârıdır.
- ARGUS-010 ile ATHENA-011 uyuşur: varsayılan host `EstimatedOnly` değildir. Kampanya üreticisi bu anahtarı ayrıca yazar. Kampanya kaydı, varsayılan host gözlemi değildir.
- ARGUS-019 ile ATHENA-008 uyuşur: kimliklendirme çevrimdışıdır; Runtime parametreyi kendiliğinden yüklemez.
- ATHENA-016 ile bu çapraz denetimin arşiv sayımı uyuşur: gövde hızı yok, lab uydurması kapalı.
- İki denetim de simülasyon kabulünü saha ölçümü saymaz.

---

### 6. Çelişkiler ve kodun çözümü

#### 6.1 Lab kütleyi kestirir / SIL uydurması kapalı

ARGUS-019 ve ARGUS BÖLÜM 20 madde 10: lab, `achievedFx` verildiğinde mutlak kütle ve sürükleme kestirebilir. ATHENA-016: SIL arşivinde gövde hızı yok, uydurma kapalı.

**Kod çözümü:** İkisi farklı katmanı anlatır. `observations.py` 22–36 `estimatedState.surge_mps` ve `achievedFx` ister; eksik değerde `ValueError` üretir. v2 telemetri örneğinde bu alanlar yok. Ham tick `achievedFx` taşır, gövde hızı taşımaz. ARGUS cümlesi sözleşme sağlanırsa doğrudur. ATHENA cümlesi yayımlanmış SIL kaydı için doğrudur. ARGUS-019 `CurrentBehavior` alanına “yayımlanmış SIL arşivi bu girdiyi vermez” eklenmelidir. ATHENA-016 ayakta kalır.

#### 6.2 `truth_reads=0` gözlem geçerliliği midir?

ATHENA v2 135 için `truth_reads=0` yazdı. ARGUS-022: `DecisionTruthReadCount` planlama ve görev güncellemesinin `_state` okumasını saymaz.

**Kod çözümü:** Sayaç kararı ölçer. Kampanya kimliklendirmesi `estX` / `estVx` okur (`AutonomousCommissioningAc15To20AcceptanceTests.cs` 564–573), `posX` okumaz. `truth_reads=0` karar yolunun EstimatedOnly olduğunu destekler; planlama ve görev varışının kestirim kullandığını kanıtlamaz. ATHENA bu sayacı gözlem geçerliliği kanıtı gibi kullanmamalıdır. Sayısal kayıt doğrudur.

#### 6.3 Canlı ikiz kestirim okur

ATHENA: kabul edilmiş kestirim varsa ikiz onu kullanır, yoksa `_state`.

**Kod çözümü:** Okuma sırası doğrudur (`Program.cs` 1229–1238). Eksik olan etiket ve kapıdır. Kestirim yokken değerler `_state` fizik durumudur; `SourceDomain` yine `SimulationEstimated` yazılır (`Program.cs` 1240–1242). `LiveDigitalTwinSession` yalnız `SimulationTruth` alanını reddeder (`LiveDigitalTwinRuntime.cs` 233–238). ATHENA nedensellik raporu bu yedek yolu “kestirim yoksa `_state`” diye yazmış, alan etiketinin fizik değerini kestirim gibi geçirdiğini yazmamıştır. Bu, ATHENA’nın kendi bulgusunun düzeltilmesidir. Yeni kayıt: XA-001.

#### 6.4 Held-out RMSE tahmin doğruluğu

ATHENA, AC20 ve v2 held-out konum RMSE düşüşünü model tahmini olarak raporladı. ARGUS, CDSE’nin ölçüm kopyası olduğunu ve GPS’siz XY’nin 0 kabul edildiğini yazdı.

**Kod çözümü:** RMSE, tahmin ile `EstX/EstY` arasındadır (`DynamicsSystemIdentifier.cs` 720–721). Fizik `posX` ile değildir. Derun’da yatay gözlem bayrağı `profile.Sensors.HasGps` olur (`AutonomousCommissioningAc15To20AcceptanceTests.cs` 730); Derun profilinde GPS yoktur. Yatay hata o ailede RMSE’ye girmez. ATHENA RMSE sayılarını kayıt olarak doğru saymıştır; bunları sensörden bağımsız fizik tahmini diye okumak yanlıştır. ATHENA raporundaki “held-out RMSE” cümleleri “kestirime göre held-out hata” diye düzeltilmelidir.

#### 6.5 Hazırlık seviyesi R2 / R3

ARGUS sistem kimliklendirmeyi R2, ATHENA öğrenmeyi R3 yazdı.

**Kod çözümü:** Doğrudan çelişki değildir. ARGUS lab kimliklendirmesini, ATHENA kampanya kayıtları ve kapılı Runtime kullanımını ayrı ölçeklemiştir. Çapraz hüküm: gözlem sözleşmesi kapanmadan iki seviye de yükseltilmemelidir.

#### 6.6 Blue Horizon ve PR #37 uçları

ARGUS, Blue Horizon için `1aed6b47` ve `d1f5899f` yazdı. ATHENA Blue Horizon için `1aed6b47` yazdı. Güncel uç `d1f5899f`. PR #37 ARGUS incelemesinde `7e52a5b8`, şimdi `97fb922d`.

**Kod çözümü:** `main` değişmedi. Dal uçlarının ilerlemesi `main` gözlem yolunu değiştirmez. Dal düzeltmesi `main` bulgusunu kapatmaz. Bu çapraz denetim yeni PR #37 ucunu satır satır yeniden okumadı.

---

### 7. Yeni bulgular

#### XA-001 — Canlı ikiz, kestirim yokken fizik durumunu kestirim diye alır

- **Şiddet:** P1
- **Kanıt:** E1
- **SHA:** `44c663533402305c7f611c56434aad2d34491bf5`
- **Dosya:** `src/Hydronom.Runtime/Program.cs` 1229–1242; `src/Hydronom.Runtime/DigitalTwin/LiveDigitalTwinRuntime.cs` 233–238
- **Davranış:** `AcceptedUpdateCount > 0` değilse konum, hız ve yön `_state` değeridir. Alan `SimulationEstimated` kalır. Oturum `SimulationTruth` reddeder; host bu alanı göndermez.
- **Beklenen:** Kestirim yoksa ikiz örneği reddedilmeli veya alan fizik kaynağı olarak işaretlenmelidir.
- **Etki:** İkiz artığı ve gölge iz, fizik durumunu kestirim sanabilir.

#### XA-002 — Derun v2 kayıtlarında yatay kestirim bütün örneklerde sıfır

- **Şiddet:** P1
- **Kanıt:** E5
- **SHA:** kayıt üreticisi `bc49c9b650a93cb827d64d924f0e8324c1e7307c`; kod `main` `44c66353`
- **Dosya:** `docs/architecture/roadmap-v2/evidence/autonomy_pkg03_v2_stage_b_135/telemetry_runs_v1.json`; `FusionEstimateBuilder.cs` 38–39; Derun `sensors.json`
- **Davranış:** 27 Derun koşusunda 861 / 861 telemetri örneğinde `estimatedState.x = 0` ve `y = 0`. Profilde GPS yok. CDSE, GPS yok ve tutulan önceki yoksa XY’ye 0 yazar.
- **Beklenen:** Gözlenemeyen yatay konum kabul edilmiş kestirim olmamalı; kimliklendirme ve RMSE bu sıfırı hareket sanmamalı.
- **Etki:** Derun öğrenme ve ikiz yatay gözlemi geçerli konum değildir. Held-out yatay hata GPS yok diye kapatılsa bile kayıt sıfır yer tutucuyu taşır.

#### XA-003 — Yayımlanmış SIL arşivi lab kimliklendirme sözleşmesini karşılamaz

- **Şiddet:** P1
- **Kanıt:** E5
- **Dosya:** `research/intelligence-lab/hydronom_intelligence/observations.py` 22–36; v2 `telemetry_runs_v1.json`; `raw_ticks_all_runs.jsonl.gz`
- **Davranış:** Lab gövde hızı, uygulanan kuvvet, `dt`, çerçeve ve kimlik ister. Telemetri örneği 0,5 s’de bir `x,y,z,yawDeg` taşır; `achievedFx` ve `surge_mps` yok. Ham tick 0,05 s, `achievedFx` dolu, gövde hızı yok.
- **Beklenen:** Arşiv, sözleşmedeki alanları ve örnek aralığını taşımalı. Taşımıyorsa uydurma yapılmamalı.
- **Etki:** Package 04 öğrenicisi yayımlanmış SIL kaydından bağımsız parametre üretemez. ARGUS’un “achievedFx verilirse” koşulu bu arşivde sağlanmaz.

#### XA-004 — Held-out hız hatası eksik hızı sıfır yazar

- **Şiddet:** P2
- **Kanıt:** E1
- **Dosya:** `src/Hydronom.AI/SystemId/DynamicsSystemIdentifier.cs` 609–611, 725–727
- **Davranış:** `EstVxWorld` sonlu değilse hız `0.0` alınır. Konum `NaN` ise örnek elenir; hız için aynı eleme yok.
- **Beklenen:** Eksik hız örneği hız RMSE paydasına girmemeli.
- **Etki:** Eksik gözlem, sıfır hız hatası gibi görünebilir.

#### XA-005 — Kampanya kimlik örneği `DtSeconds` değerini sabit 0,05 yazar

- **Şiddet:** P2
- **Kanıt:** E1
- **Dosya:** `tests/Hydronom.Autonomy.AcceptanceTests/AutonomousCommissioningAc15To20AcceptanceTests.cs` 602–604
- **Davranış:** Her örnek `DtSeconds = 0.05` ile kurulur. Tanımlayıcı asıl adımı `simTimeSec` farkından alır ve 0,5 s üstünü atar.
- **Beklenen:** Örnekteki `DtSeconds` ölçülen adıma eşit olmalı; kullanılmayan sabit alan yanıltmamalı.
- **Etki:** SIL tick 0,05 s olduğu sürece kimlik adımı bozulmaz. Alan, kayıt tüketicisine yanlış örnekleme bildirebilir.

#### XA-006 — Canlı ikiz zamanı sensör yakalama zamanı değildir

- **Şiddet:** P2
- **Kanıt:** E1
- **Dosya:** `src/Hydronom.Runtime/Program.cs` 1250–1251; `LiveDigitalTwinRuntime.cs` 282–287
- **Davranış:** İkiz örneği `SampleTimestampUtc = NowUtc()` ve `SimulationTimeSeconds = (tick+1)*dt` taşır. Store’daki kestirim zamanı bu girişe kopyalanmaz. Predictive yol ayrı olarak `store.Current.TimestampUtc` yaşını kullanır.
- **Beklenen:** İkiz girişi, kullanılan kestirimin zamanını taşımalı.
- **Etki:** İki ikiz yolu aynı gözlemin yaşını farklı saatlerden ölçer. SIL deterministik saatte sapma küçük kalabilir; sözleşme yine de yakalama zamanını taşımaz.

#### XA-007 — Yelkin kimliklendirmesi simülasyon rüzgârını gözlem gibi kullanır

- **Şiddet:** P1
- **Kanıt:** E2
- **Dosya:** `AutonomousCommissioningAc15To20AcceptanceTests.cs` 590–604; `Program.SilSession.cs` 468; Yelkin `sensors.json` anemometre; ARGUS-006
- **Davranış:** Kampanya `windNorthMps` alanını host `LastWindNorthMps` değerinden okur. Bu değer simülasyon rüzgârıdır. Anemometre örneği üretilmez. v2 Yelkin telemetrisinde `observation.windNorthMps` vardır.
- **Beklenen:** Yelken kimliği ölçülmüş rüzgâr olmadan ölçek yayımlamamalı.
- **Etki:** Yelkin öğrenilen yelken ölçeği, ölçülmüş rüzgâr kanıtı değildir.

---

### 8. ARGUS ve ATHENA düzeltmeleri

| Bulgu | Düzeltme |
|---|---|
| ARGUS-019 | `CurrentBehavior` alanına ek: yayımlanmış v2 telemetri ve ham tick, `surge_mps` / `yaw_rad_s` vermez; lab bu arşivden uydurma yapamaz. Şiddet P2 kalabilir; yeterlilik boşluğu XA-003 ile P1 izlenir. |
| ARGUS BÖLÜM 20 madde 10 | “achievedFx verildiğinde” koşulu korunmalı. Cümle, mevcut kampanya arşivinin bu koşulu sağladığını söylememeli. |
| ARGUS-003 | Derun v2 kaydında 861/861 yatay kestirim sıfırdır. Bu, yer tutucu kabulünün kampanya kaydına geçtiğini gösterir. |
| ARGUS-022 | ATHENA’nın `truth_reads=0` sayısı doğrudur. Bu sayı planlama truth okumasını ve ikiz yedek yolunu kapsamaz. |
| ATHENA nedensellik raporu | Canlı ikiz yedek yolu `_state` okur ve bunu `SimulationEstimated` diye etiketler. “Kestirim yoksa `_state`” cümlesi bu etiket hatasıyla tamamlanmalı. |
| ATHENA held-out RMSE | “Konum RMSE” kestirime göredir. Derun yatay hatası GPS yok diye RMSE dışında kalır. Fizik truth hatası değildir. |
| ATHENA-016 | Ayakta. Telemetri örneğinin 0,5 s, ham tick’in 0,05 s olduğu eklenmeli. |
| ATHENA-010 | Sabit `0.15` / `0.05` duruyor. CDSE kovaryans yayımlamadığı için bağlanacak kestirim belirsizliği de yok. |
| ATHENA-011 | Kampanya yapılandırması EstimatedOnly yazar. Varsayılan host için bulgu ayakta. Kampanya gözlemi varsayılan host gözlemi değildir. |

ATHENA’nın 450 / 0 / 33 / %122,47 / 180 sayıları bu çapraz denetimde yeniden hesaplanmadı; gözlem yolu o sayıları değiştirmez.

---

### 9. Öncelikli işler

1. **XA-001.** Canlı ikiz, kabul edilmiş kestirim yokken örnek almasın. Fizik yedeği `SimulationTruth` olarak reddedilsin.
2. **XA-002 / ARGUS-003.** Gözlenemeyen XY kabul edilmiş duruma yazılmasın. Derun yatay öğrenme ve RMSE, geçerli yatay gözlem olmadan yayımlanmasın.
3. **XA-003 / ATHENA-016.** Ham tick’e kestirim gövde hızı, zaman, `achievedFx/Tz` ve ayrık eğitim/değerlendirme kimliği eklensin. Lab uydurması bu sözleşme dolmadan açılmasın.
4. **XA-007 / ARGUS-006.** Yelkin kimliği ölçülmüş rüzgâr olmadan ölçek üretmesin.
5. **XA-004.** Held-out hız hatası eksik hızı sıfır yazmasın.
6. **XA-006.** İkiz girişi kullanılan kestirimin zaman damgasını taşısın.
7. **ARGUS-001 / ARGUS-010.** Planlama ve görev varışı kestirime bağlansın; varsayılan host EstimatedOnly olsun. Kampanya kaydı bu düzeltmenin yerine geçmez.
8. Gözlem sözleşmesi kapandıktan sonra öğrenme faydası kampanyası yeniden koşulsun. Bugünkü RMSE düşüşü, gözlem geçerliliği kanıtı değildir.

---

### 10. Sınırlar

- Kampanyalar bu çapraz denetimde yeniden koşulmadı.
- PR #37 ucu `97fb922d` satır satır yeniden okunmadı.
- Blue Horizon `d1f5899f` DVL yolu bu sorunun `main` hükmünü değiştirmez; `main` UUV profilinde GPS yoktur.
- Donanım ölçümü yoktur. Kanıt düzeyi en fazla yayımlanmış SIL kaydı ve kaynak koddur.

---

## ARGUS + HYDRA çapraz denetim — karar yalnız gözlenebilir duruma mı dayanıyor?

**Soru (BRIEF BÖLÜM 16):** Karar mekanizması yalnızca gerçekten gözlenebilen durumlara dayanıyor mu?

**Doğrudan cevap**

- **main varsayılan host: hayır.** `Runtime:DecisionStateMode` yoksa karar fizik gerçeğini okur. HYDRA’nın anahtarsız Derun `--sil-session` koşusu `MissionCompleted` verdi; `decisionTruthReadCount=107`. Gözlenebilirlik kapısı da varsayılan kapalıdır.
- **main EstimatedOnly: hayır.** Karar okuması ve kontrol kestirime bağlanır; plan, görev varışı, algı çerçevesi ve geometri kaçışı hâlâ `_state` fizik gerçeğini kullanır. Aynı Derun koşusunda kapı kapalıyken 7.55 s’de `MissionCompleted` yazıldı; gerçek x=6.52 m, kestirim x=0, `decisionTruthReadCount=0`. Bu tamamlanmayı doğrudan `--sil-session` koşucusunun truth tabanlı varış kontrolü üretir (ARGUS-002 / HYDRA-005); plan ve görev yöneticisi sızıntısı ise kaynak koddan doğrulanır. Sayaç bu okumaların hiçbirini görmez.
- **PR #37 (`7e52a5b8` ve güncel uç `97fb922d`): EstimatedOnly için kısmen evet, varsayılan kip için hayır.** EstimatedOnly’de plan, görev, algı, geometri ve kontrol `AutonomyState` kestirimini kullanır. Kapı kapalı aynı koşu 12 s’de `MissionTimeout` verdi; görev kestirim x=0 iken bitmedi. Varsayılan oturum yine `MissionCompleted` ve `decisionTruthReadCount=106`. Kapı açık EstimatedOnly koşusu her iki ağaçta `SUSTAINED_OBSERVABILITY_BLOCKED` ile durdu. Engel listesi sensör taraması değil, senaryo dünya modelidir. Yelken rehberliği simülasyon rüzgârını, enerji rezervi önerisi ise simülasyon akıntısını ve SIL batarya sayacını kullanır. Güncel uç karar dosyalarını değiştirmez; yalnız HydRust host okuma iş parçacığını değiştirir.

Karar, gözlenen durum ile yer gerçeğini ayıran bir kapıya sahiptir. Bu kapı varsayılan olarak kapalıdır. EstimatedOnly açık olsa bile main’de görev ve plan gözlenmeyen gerçeğe dayanır. PR #37 araç durumu sızıntısını kapatır; gözlenemeyen yatay konum yer tutucusu, senaryo engel gerçeği ve simülasyondan alınan çevre ve enerji girdileri durur.

---

### 1. İncelenen SHA’lar

| Kaynak | SHA | Not |
|---|---|---|
| main | `44c663533402305c7f611c56434aad2d34491bf5` | Karar girdileri bu SHA’da okundu |
| PR #37 incelenen uç | `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` | HYDRA ve ARGUS bu SHA’yı kullanmış |
| PR #37 güncel uç | `97fb922dcc78747843091080139427230ba0ac6e` | GitHub ile doğrulandı. `7e52a5b8` üzerine tek commit. Diff yalnız `HydRustHostProcessExecutor.cs`. `AutonomyState` satırları aynı |
| HYDRA kanıtı | `findings/HYDRA_evidence.zip` | Koşular yeniden çalıştırılmadı; yapılandırma ve jsonl okundu |

Bu çapraz denetim main ve PR #37 ile sınırlıdır; Blue Horizon ve diğer dallar yeniden incelenmedi.

---

### 2. Karar girdisi tablosu

Sınıflar: gözlenen/kestirim, tutulan/yer tutucu, simülasyon gerçeği, senaryo yer gerçeği, yapılandırma.

| Girdi | main varsayılan | main EstimatedOnly | PR #37 EstimatedOnly | Kanıt |
|---|---|---|---|---|
| Araç durumu, karar | Simülasyon gerçeği | Kestirim; yoksa karar durur | Kestirim | `Program.cs` 255–258, 739–756; PR #37 745–757 |
| Araç durumu, kontrol | Simülasyon gerçeği | Kestirim | Kestirim (`AutonomyState`) | main 899–903; PR #37 897–899 |
| Plan başlangıcı | Simülasyon gerçeği `_state` | Simülasyon gerçeği | Kestirim | main 548; PR #37 983–989 |
| Görev varışı | Simülasyon gerçeği | Simülasyon gerçeği | Kestirim | main 665; PR #37 644 |
| Algı çerçevesi konumu | Simülasyon gerçeği | Simülasyon gerçeği | Kestirim | main `FrameBuilder.cs` 61–98; PR #37 1014–1016 |
| Geometri / kaçış niyeti | Simülasyon gerçeği | Simülasyon gerçeği `_state` | Kestirim (`AutonomyState`, `decisionState`) | main 709–710, 768–770; PR #37 699–700, 763–767 |
| Senaryo hedefleri | Simülasyon gerçeği | Simülasyon gerçeği | Kestirim; açılış `AutoStartFromConfigAsync(_state)` | main 1152–1154; PR #37 391, 1245–1249 |
| Engel listesi | Senaryo yer gerçeği | Aynı | Aynı; hareketli iz `ExternalTrack` diye yazılır | main `SilSession.cs` 99–116; PR #37 17–31; `FrameBuilder` dünya nesnelerini kopyalar |
| LiDAR taraması | Üretilir, karara girmez | Aynı | Aynı | ARGUS-004 |
| Rüzgâr | Yalnız fizik adımı; karar kullanmaz | Aynı | Simülasyon rüzgârı `WindObservation` olarak yelken rehberliğine girer | main `Program.SilReserve.cs` 160–201; PR #37 `Program.SailGuidance.cs` 20–26, `Program.cs` 829 |
| Akıntı | Yalnız fizik adımı | `EvaluateSilReserve` simülasyon akıntısını tahmin girdisi yapar | Aynı | main `SilReserve.cs` 241–242, 323–325; PR #37 `SilReserve.cs` 405–407 |
| Enerji / batarya | SIL sayacı; oturum `EnergyReserveReached` ile bitebilir | `EvaluateSilReserve` SIL batarya sayacını veya `SilEnergyWh` değerini kullanır | Aynı | main `SilSession.cs` 223–224, 327–348, 547–549; `SilReserve.cs` 286–295; PR #37 `SilReserve.cs` 367–369 |
| Kütle / hover trim | Profil kütlesi | Aynı | Aynı | `BuildControlDynamicsAdaptation` profil kütlesi |
| Varış, `--sil-session` | Truth yarıçapı, hız yok | Aynı koşucu truth ile ilerletir | `CompletedTaskCount`; truth yalnız hakem | main `SilSession.cs` 554–589; PR #37 576–586 |
| Varış, görev yöneticisi | Mesafe; hız şartı yok | Mesafe truth konumundan | `ArrivalRule` kestirim hızı | HYDRA-002, HYDRA-013 |
| Gözlenebilirlik | Kapı hesaplanır, varsayılan kesmez | Varsayılan kesmez; bayrak açıksa keser | Varsayılan kesmez; bayrak açıksa keser | main 390, 691–695; PR #37 414 |
| Harici poz | Sim’de varsayılan kapalı | Aynı | Aynı | `Program.ExternalPose.cs` 25–33 |
| Derun yatay konum | GPS yok; CDSE XY yer tutucu 0 | Kabul edilir; kapı kapalıysa görev truth ile biter | Kestirim 0 kalır; görev bitmez, araç ilerler | HYDRA jsonl `estX=0` |

Gözlenen sayılabilecekler: GPS’li araçta CDSE’nin kopyaladığı GPS XY, IMU yaw, derinlik. Bunlar istatistiksel kestirim değildir (ARGUS-003). Sim IMU yaw gürültüsüz truth kopyasıdır (ARGUS-012).

---

### 3. Örtüşmeler

| ARGUS | HYDRA | İlişki |
|---|---|---|
| ARGUS-001 P0 Fixed In Branch | HYDRA-001 P0 Fixed In Branch | Aynı sızıntı. HYDRA geometri ve senaryoyu, ARGUS algı çerçevesini ekler. Şiddet ve durum uyumlu. HYDRA ölçümünün hangi yolu gösterdiği aşağıda |
| ARGUS-002 P1 Fixed In Branch | HYDRA-005 P1 Fixed In Branch | Aynı `--sil-session` truth varışı. İkisi de P1 |
| ARGUS-010 P1 Open | HYDRA-004 P1 ve HYDRA-010 P2 | Kapı varsayılanı konusunda uyum. Truth varsayılanında şiddet farkı aşağıda |
| ARGUS-003 P1 | HYDRA-001 / HYDRA-004 ölçümü | Yer tutucu x=0, HYDRA jsonl ile doğrulandı |
| ARGUS-004 P1 | HYDRA-003, HYDRA-007 | Engel kararı dünya modelinden. HYDRA açıklık ölçtü |
| ARGUS-006 P1 | HYDRA-011 | ARGUS eksik anemometreyi, HYDRA eksik yelken rehberliğini anlatır. PR #37 rehberliği ekler ama rüzgârı simülasyondan alır |
| ARGUS-022 P2 | HYDRA-001 | İkisi de `decisionTruthReadCount` değerinin plan/görev sızıntısını yakalamadığını söyler |

---

### 4. Çelişkiler ve kaynak çözümü

**1. ARGUS-010 P1 ile HYDRA-010 P2.**  
Kaynak: main `Program.cs` 255–258, anahtar yoksa `ReferenceSilTruthAllowed`. HYDRA'nın anahtarsız Derun oturumu `MissionCompleted` ve sayaç 107 verdi. ARGUS-010 bu varsayılanı kapı varsayılanıyla tek kayıtta toplar; HYDRA ikisini ayırır (HYDRA-004 P1, HYDRA-010 P2). Studio SIL yolu `EstimatedOnly` yazdığı için ayrılmış HYDRA-010'un P2 olması savunulabilir. Öneri: birleştirmede tek kayıt tutulursa P1; ayrı tutulursa HYDRA-010 P2 kalabilir, ancak otonom görev kabulünde truth kipinin kullanılamayacağı açıkça yazılmalıdır.

**2. HYDRA-001 ölçümü ve “4 cm fark” cümlesi.**  
`EngineeringImpact` alanındaki “Bu turdaki 4 cm fark yanlış tamamlanma üretmedi” cümlesi GPS'li Mavera koşusuna (`main_hydra001_mavera.json`, en büyük fark 0.041 m) aittir. Derun ölçümüyle aynı kayıtta durduğu için yanıltıcıdır; hangi koşuya ait olduğu yazılmalıdır.  
Derun koşusunda tamamlanma anı (posX=6.517, hedefe 1.483 m, `ArrivalRadiusM`=1.5) `--sil-session` koşucusunun `wpReached` kontrolüne denk gelir (main `Program.SilSession.cs` 554–589). Dolayısıyla bu ölçüm doğrudan ARGUS-002 / HYDRA-005 yolunu gösterir. HYDRA-001'in plan ve görev yöneticisi sızıntısı kodla doğrulanmıştır (`Program.cs` 548, 665), fakat bu koşu onu tek başına yalıtmaz.

**3. PR #37 EstimatedOnly düzeltmesi görevi durdurur, aracı durdurmaz.**  
HYDRA-001 PR #37 için `MissionTimeout` der; bu doğrudur. HYDRA-004 aynı koşuda aracın x=10.71 m’ye gittiğini yazar; jsonl bunu doğrular, estX hep 0. `AutonomyState` yer tutucu kestirimi kontrol eder; hedef x=8 kestirimde hiç yaklaşılmaz, araç truth’ta hedefi geçer. Bu, HYDRA-001’in “Fixed In Branch” durumunu bozmaz: sızıntı kapanmıştır. Kalan risk ARGUS-003 ve kapı varsayılanıdır (HYDRA-004). Yeni bulgu değildir.

**4. ARGUS-002 ile HYDRA-005.**  
İkisi de P1 ve Fixed In Branch. Kaynak uyumlu: main `SilSession.cs` 565 truth `wpReached`; PR #37 576 `CompletedTaskCount`. Çelişki yok.

**5. HYDRA kanıtındaki profil yolu.**  
`p37_obs_*.config.json` `ProfilesRoot` değerini main checkout `src/Hydronom.Runtime/Vehicles/Profiles` olarak yazar. main ile `7e52a5b8` arasında `hydronom_uuv_main_2026` profil diff’i boştur. Bu koşu için profil farkı sonucu değiştirmez. PR #37 farkında `Vehicles/Profiles` altında değişen dosya yoktur; bu nedenle profil kökü sonucu etkilemez.

**6. Güncel PR #37 ucu.**  
`97fb922d` karar, plan, görev satırlarını değiştirmez. HYDRA ve ARGUS’un `7e52a5b8` hükmü karar girdisi için güncel uçta da geçerlidir. Windows HydRust zaman aşımı (HYDRA-015) bu çapraz denetimde yeniden koşulmadı.

---

### 5. HYDRA kanıtının değerlendirmesi

Yapılandırmalar iddia edilen yolları ayırır:

- `main_obs_default_uuv.jsonl.config.json`: `DecisionStateMode` ve `EnforceMissionObservability` yok. Sonuç `MissionCompleted`, sayaç 107. Varsayılan truth yolunu çalıştırır.
- `main_obs_estimated_enforced_uuv`: EstimatedOnly ve kapı açık. `MissionAborted` / `SUSTAINED_OBSERVABILITY_BLOCKED`, sayaç 0.
- `main_obs_estimated_unenforced_uuv`: EstimatedOnly, kapı kapalı. `MissionCompleted`, sayaç 0, estX=0, posX=6.52.
- PR #37 aynı üçlü: varsayılan tamamlandı (sayaç 106); kapı açık iptal; kapı kapalı zaman aşımı, posX=10.71, estX=0.

`estX` jsonl’de sayısal 0’dır; yer tutucu telemetriye 0 olarak yazılır. Bu, ARGUS-003 ile uyumludur.

Sınırlar: hareketli engel koşusu engeli y=-4’ten +0.4 m/s ile başlatır; HYDRA yolun kesilmediğini kendisi yazar. Kaçınma kanıtı yoktur. `--sil-route` ölçümleri bu çapraz denetimde yeniden oynatılmadı. Kanıt paketi karar girdisi sorusu için yeterlidir; kontrol kararlılığı tablosu ayrıca doğrulanmadı.

---

### 6. Yeni bulgular

**AH-001 (P2) — PR #37 hareketli engel izi kusursuz senaryo gerçeğidir.**  
`--sil-session`, hareketli veya sonradan beliren engeli `ReportSeenObstacles` ile `UpsertDynamicSensorObstacle` üzerinden yayınlar (`Program.SilSession.cs` 17–31, 256). Konum ve hız senaryo tanımından hesaplanır; kaynak `ExternalTrack`, güven 1.0'dır. Menzil, görüş alanı, gürültü veya kayıp yoktur. Dünya modeli bunu `perception` katmanına yazar (`RuntimeWorldModel.cs` 32–55). Bu, planlayıcıyı sınamak için bilinçli bir SIL ikamesidir; sorun, sonucun algıya dayalı kaçınma kanıtı gibi okunabilmesidir. HYDRA-007 ve ARGUS-004 bu ikameyi ayrıca kaydetmez.

**AH-002 (P2) — Enerji rezervi önerisi simülasyon akıntısını ve SIL batarya sayacını kullanır.**  
`EvaluateSilReserve` araç durumu için EstimatedOnly ve sıfır truth okuması ister (main `Program.SilReserve.cs` 272–284). Buna karşılık enerjiyi `CurrentBatteryWhOverride` veya `ActiveDigitalTwin:SilEnergyWh` değerinden (286–295), akıntıyı ise simülasyon ortamının kendisinden (323–325) alır. `PredictiveAdvisory` kipinde sonuç niyeti `SIL_ECO_CRUISE_SPEED` veya `SIL_ENERGY_RESERVE` olarak değiştirebilir (405–422). PR #37'de aynı girdiler sürer (`Program.SilReserve.cs` 367–369, 405–407). Batarya sensör örneği yoktur (ARGUS-015). ATHENA-010, ATHENA-011 ve ATHENA-012 bu yolun belirsizliğini, kapısını ve kurtarma davranışını anlatır; girdilerin gözlem olmaması ayrıca kaydedilmemiştir.

**AH-003 (P2) — PR #37 yelken rehberliği simülasyon rüzgârını sensör gözlemi olarak kullanır.**  
`ObserveWind`, profilde rüzgâr sensörü tanımlıysa simülasyon rüzgârını o sensörün kimliğiyle `WindObservation` olarak döndürür (`Program.SailGuidance.cs` 20–26). `ApplySailGuidance` bu değerle hedef başlığı değiştirir (29–50; `Program.cs` 829). Kod yorumu bunun geçici olduğunu belirtir. ARGUS-006 eksik anemometreyi kaydeder; main'de simülasyon rüzgârı yalnız fizik adımında kullanılır. Rüzgârın karar girdisi olması PR #37 ile başlar.

---

### 7. ARGUS ve HYDRA için düzeltmeler

ARGUS:

- ARGUS-001 kapsamına geometri kaçışı ve senaryo hedeflerinin main'de `_state` kullandığı eklenmelidir (`Program.cs` 709–710, 768–770, 1152–1154).
- ARGUS-002 kanıtına HYDRA'nın Derun ölçümü eklenebilir: kestirim x=0 iken oturum truth yarıçapıyla tamamlandı.
- ARGUS-006 başlığı düzeltilmelidir. main'de `ApplySailEnvironment` rüzgârı fizik adımında kullanır; rüzgârı karar girdisi yapan yelken rehberliği PR #37'dedir (AH-003).
- ARGUS-010 ile HYDRA-004 ve HYDRA-010'un örtüştüğü yazılmalıdır.

HYDRA:

- HYDRA-001 `EngineeringImpact` alanındaki 4 cm cümlesinin Mavera koşusuna ait olduğu belirtilmelidir.
- HYDRA-001 kanıtındaki Derun tamamlanması `--sil-session` varış kontrolünden gelir. Bu ölçüm HYDRA-005'e taşınmalı veya plan ve görev yöneticisi sızıntısını yalıtan ayrı bir koşu eklenmelidir.
- HYDRA-001 `Fixed In Branch` kalır; PR #37'de aracın yer tutucu kestirimle hedefi geçmesi HYDRA-004 ve ARGUS-003 kapsamındadır.
- HYDRA-011'e, PR #37 yelken rehberliğinin simülasyon rüzgârını kullandığı notu eklenebilir.

---

### 8. Öncelikli işler

1. PR #37 `AutonomyState` yolunu main’e almak. EstimatedOnly sızıntısını kapatır.
2. `EnforceMissionObservability` varsayılanını açmak. Kapı kapalıyken yer tutucu kestirim aracı yürütür.
3. Gözlenemeyen XY’yi kabul edilmiş duruma yazmamak (ARGUS-003).
4. `--sil-session` varışını görev otoritesine bağlamak (ARGUS-002 / HYDRA-005).
5. SIL ikame girdilerini (hareketli engel izi, rüzgâr, akıntı, batarya) açıkça ikame olarak işaretlemek ve menzil, gürültü, kayıp içeren sensör modelleriyle değiştirmek (AH-001, AH-002, AH-003).
6. Varsayılan `DecisionStateMode` değerini EstimatedOnly yapmak veya truth kipini açıkça işaretlemek.

---

### 9. Sınırlar

Bu çapraz denetim SIL jsonl kayıtlarını okudu, koşuları yeniden üretmedi. Gerçek araç gözlemi yoktur. PR #37 güncel ucunda yalnız HydRust host dosyası değişti; o uçta SIL koşulmadı. Çapraz denetim HYDRA’nın kontrol kararlılığı tablosunu yeniden ölçmedi. XA öğrenme bulguları yinelenmedi.

---

## ATLAS + HYDRA çapraz denetim — kontrol zamanlama bütçesi

**Soru (BRIEF BÖLÜM 16):** Kontrol komutları gerekli zamanlama bütçesinde uygulanabiliyor mu?

**Kapsam:** Salt okunur. HYDRA raporu, bulguları ve `HYDRA_evidence.zip` okundu. Kaynak `main` @ `44c663533402305c7f611c56434aad2d34491bf5` ve PR #37 pin `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` üzerinde yeniden bakıldı.

**Doğrudan hüküm:** Kısmen. Kısa SIL adımlarında komut, 20 ms ve 50 ms tik süresinin içinde üretiliyor. Yapılandırmadaki 100 Hz aktüatör hızı ve 50 Hz kontrol hızı ise döngü tikinden hızlı çalışamıyor. HYDRA’nın asıl kontrol koşuları HydRust yolunu kullanmıyor. Duvar saatinde HydRust okuma zaman aşımı tik bütçesinin çok üstünde.

- Bu ölçümde, ısınma sonrası 80 tik: Mavera ve Demirağ HydRust açıkken adım p99 2,2–3,6 ms. Hiçbir ölçülen adım kendi tik süresini aşmadı. Bu kısa pencere uzun kuyruk gecikmesini veya duvar saati kaçırmalarını göstermez.
- `runtime.json` `TickMs=20`, `ControlHz=50`, `ActuatorCommandHz=100` yazar. Döngü 20 ms’de bir döner. 10 ms’lik aktüatör periyodu bu döngüde her tikte bir kez gelir; etkin hız 50 Hz’dir, 100 Hz değildir. SIL ve Studio `TickMs=50` kullanır; orada 50 Hz kontrol de 20 Hz’e iner.
- HYDRA `--sil-route` koşuları HydRust açmaz. `main` rota kodu HydRust sonucu görürse süreci durdurur. Studio entegre SIL ve HYDRA `--sil-session` HydRust açar, okuma zaman aşımı 2000 ms’dir. Üretim varsayılanı 1500 ms’dir.
- Demirağ için HYDRA’nın yerleşme sonucu görev ve varış kuralına bağlıdır. `main` kalkışı 2,1 s’de bitirip sonra düşmesi, bu kısa ölçümde tik aşımı olarak görünmedi. Hover’ın 20 Hz SIL’de yürümesi, 100 Hz aktüatör bütçesinin tutulduğunu göstermez.

---

### 1. İncelenen SHA’lar

| Ref | SHA | Not |
|---|---|---|
| `main` | `44c663533402305c7f611c56434aad2d34491bf5` | Yerel HEAD aynı |
| PR #37 pin | `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` | HYDRA’nın incelediği uç. Rota yine `TickMs=50` ve HydRust sonucunu reddeder |
| PR #37 güncel uç | `97fb922dcc78747843091080139427230ba0ac6e` | Bu çapraz denetimde dal ilerlemiş. Pin atadır. Güncel uçta zamanlama yeniden ölçülmedi |
| HYDRA’nın andığı Blue Horizon uç | `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` | HYDRA satır satır denetlemediğini yazmış. Bu soru için yeniden koşulmadı |

---

### 2. Uyuşmalar

- Niyet yaşı sınırı 500 ms’dir. HYDRA, `SimulationActuationGate.cs` 28 ve `Program.cs` 893. Kaynak aynı sabiti korur. Aşılırsa `CONTROL_INTENT_UNAVAILABLE` döner.
- SIL saati deterministiktir. `--sil-route` saati 50 ms adımlar (`Program.SilRoute.cs` 50, 67). HYDRA rota örneklerinde `t` 0,05 s artar. Mavera `main` varışı adım 324, `t=16,2` s; 324 × 0,05 = 16,2. Simülasyon zamanı adım sayısıyla ilerler.
- HydRust açıkken C# tahsisine düşülmez. HYDRA oturum kayıtlarında `csharpAllocatorCallCount=0`. `main_obs_default_uuv.jsonl` 213 tik, 212 HydRust komutu, arıza yok.
- ATLAS, HydRust adımının mikrosaniye mertebesinde olduğunu ölçmüştü. HYDRA oturum kayıtları aynı yöndedir: `main` hareketli engel koşusunda `hydRustStepNs` p50 3,19 µs, p99 6,88 µs, max 13,69 µs. Bu, uçtan uca tik süresi değildir.
- Aktüatör gecikmesini HYDRA ayrı ölçmediğini yazdı. Bu cümle doğrudur. Kanıt arşivindeki rota örnekleri `computeMs` taşımaz; harness bu alanı özete almamış.
- HYDRA-015, PR #37 Windows koşusunda `HYDRUST_HOST_READ_TIMEOUT` görüldüğünü ve kök nedenin kanıtlanmadığını yazar. Kaynak zaman aşımında `HYDRUST_HOST_READ_TIMEOUT` üretir (`HydRustHostProcessExecutor.cs` 443–456). Bu çapraz denetim Windows koşusunu yinelemedi. HYDRA-015 Unverified kalır.

---

### 3. Çelişkiler ve kodun çözümü

#### 3.1 “Kontrol 50 ms tik”

HYDRA gecikme satırı kontrolün 50 ms tik olduğunu yazar. ATLAS, `runtime.json` için `TickMs=20`, `ControlHz=50`, `ActuatorCommandHz=100` yazmış, Studio SIL’in 50 ms kullandığını eklemişti.

**Kod çözümü:** İkisi farklı yapılandırmayı anlatır. `--sil-route` `TickMs` değerini 50 yapar (`Program.SilRoute.cs` 50). `--sil-session` varsayılanı da 50’dir (`Program.SilSession.cs` 44). Studio entegre oturum `TickMs = 50` yazar (`IntegratedSilSession.cs` 57). `runtime.json` 3 ise 20 yazar. HYDRA’nın 50 ms cümlesi kendi SIL koşuları için doğrudur; varsayılan Runtime yapılandırması için eksiktir. ATLAS’ın üç sayıyı yan yana yazması doğrudur; bu sayılardan hangisinin SIL’de geçerli olduğunu HYDRA kadar açık ayırmamıştı.

#### 3.2 HYDRA kontrol koşusu üretim HydRust yolu mudur?

HYDRA çağrı zinciri kapıdan sonra HydRust veya `ActuatorManager` der. ATLAS, Studio/SIL HydRust yolunun bağlı olduğunu yazdı.

**Kod çözümü:** HYDRA’nın kontrol ve parkur ölçümleri `--sil-route` iledir. `main` rota yapılandırması HydRust açmaz. Adım sonucunda `ExternalHydRustResult` varsa süreç `External input/output in isolated SIL` ile durur (`Program.SilRoute.cs` 90–91). PR #37 pininde aynı ret satır 95’tedir. Bu koşular C# `ActuatorManager` yoludur. HYDRA `--sil-session` kayıtları HydRust PID ve komut sayısı taşır; o yol HydRust kullanır. Studio da HydRust açar ve `ReadTimeoutMs = 2000` verir (`IntegratedSilSession.cs` 45). HYDRA’nın Mavera, ARAZİ, Demirağ yerleşme tablosu HydRust tahsis gecikmesini ölçmez. ATLAS’ın “Studio/SIL HydRust yolu bağlı” cümlesi Studio ve `--sil-session` için doğrudur; `--sil-route` için yanlıştır. ATLAS raporundaki bu genelleme düzeltilmelidir.

#### 3.3 Zaman aşımı bütçesi

ATLAS, HydRust okuma zaman aşımının varsayılan 1500 ms olduğunu ve aşımda sürecin öldürüldüğünü yazdı. HYDRA, Windows testinde aynı zaman aşımı kodunu gördü.

**Kod çözümü:** İki gözlem uyumludur. Eksik olan bütçe karşılaştırmasıdır. 1500 ms, 20 ms tikin 75 katı, 50 ms tikin 30 katıdır. Bekleme senkron `Wait` iledir (`HydRustHostProcessExecutor.cs` 451–456). Adım başında simülasyon saati zaten ilerlemiştir (`Program.cs` 1033–1034). Duvar saati döngüsü kaçan periyotları atlar (`Program.cs` 1316–1323). Bir takılma, fail-closed olmadan önce onlarca tik geciktirir. Bu, ATLAS’ın yanlış bir sayısı değildir; iki rapor da zaman aşımını tik bütçesine bağlamamıştı. Yeni kayıt: TH-003.

#### 3.4 ATLAS iddialarının durumu

Bu karşılaştırmada ATLAS’ın tik, zaman aşımı veya 50 ms SIL cümlelerinden kaynakla çelişen bir sayı çıkmadı. Düzeltilmesi gereken yer, Studio/SIL HydRust cümlesinin `--sil-route` için de geçerli sanılmasıdır.

---

### 4. Zamanlama yolu

```
sensör / kestirim
  → analiz 10 Hz, plan 10 Hz, karar 10 Hz     runtime.json 8–10
  → kontrol ControlHz 50                      runtime.json 11; Program.cs 871–872
  → aktüatör ActuatorCommandHz 100            runtime.json 12; Program.cs 930–931
  → niyet yaşı ≤ 500 ms                       SimulationActuationGate.cs 28
  → HydRust stdio gidiş-dönüş, zaman aşımı 1500 ms varsayılan
  → due değilse HYDRUST_OUTPUT_HELD           SimulationActuationGate.cs 191–202
  → fizik, simülasyon dt = TickMs             Program.cs 1047–1049
```

Zamanlayıcı tek iş parçacıklıdır. SIL’de mantıksal saat kullanır (`Program.cs` 499–501, `NowMonotonicTicks` 198–204). Bir modül, periyodu dolmadan çalışmaz (`RuntimeModuleSlot.cs` 76–78). Döngü tikinden kısa periyot, o tikte en fazla bir kez çalışır. `TickMs=20` iken 100 Hz aktüatör her 20 ms’de bir kez uygulanır. `TickMs=50` iken hem 50 Hz kontrol hem 100 Hz aktüatör 20 Hz olur.

Due olmayan tikte HydRust yolu son wrench’i tutar. 20 ve 50 ms tikte aktüatör her tikte due olduğundan bu tutma yolu mevcut yapılandırmalarda devreye girmez; ancak `ActuatorCommandHz` döngü hızının altına indirilirse tutma penceresi oluşur.

C# yolunda `ActuatorManager` watchdog 250 ms’dir (`ActuatorManager.cs` 56–57). HydRust açıkken kapı bu watchdog’u plant için kullanmaz (ATLAS). Host kira alanı 500 ms gönderilir; host `lease_ms` işletmez (ATLAS-003). 500 ms niyet sınırı ile 1500 ms okuma zaman aşımı aynı bütçe değildir.

Heartbeat zaman aşımı varsayılanı 1500 ms’dir (`Program.cs` 387). Bu, manuel sürüş ve kalp atışı içindir; HydRust kira süresi değildir.

Simülasyon zamanı ile duvar saati ayrıdır. SIL adımı duvar süresinden bağımsız `TickMs` kadar ilerler. Bu ölçümde 10 ısınma + 80 tik, 50 ms’de 4,500 s simülasyon üretti; adım duvar p99’u 4 ms’nin altındaydı. Duvar saati döngüsünde geç kalan tik simülasyonu aynı şekilde ilerletmez; kaçan periyot atlanır. HYDRA koşuları adım adım veya oturum tikidir; duvar saati kaçırmasını ölçmez.

GC ve kuyruk: ATLAS 3 saatlik soak başka SHA’da max 187 ms görmüştü. HYDRA kanıtında tik süresi serisi yoktur. Bu turun 80 tiklik ölçümü ısınma sonrası kısa penceredir; GC kuyruğu için yeterli değildir.

---

### 5. Araç bazında bütçe

Profil hız tavanları `safety.json` içindedir. Bunlar kontrol periyodu değildir. Bir tikte alınabilecek yol, tavan hız × tik süresidir. Bu çarpım tahmindir; ölçüm değildir.

| Araç | HYDRA kontrol kanıtı | Bu turun kısa ölçümü | Zamanlama notu |
|---|---|---|---|
| Mavera | `--sil-route`, HydRust yok, 50 ms. `main` 16,0 s’de yerleşti | HydRust açık, 50 ms: p99 3,602 ms, 80/80 komut. 20 ms: p99 2,418 ms, 80/80 komut | Yüzey aracı. 20 Hz SIL yerleşme göstermiş. 100 Hz uygulanmıyor |
| ARAZİ | `--sil-route`, `main` 0,872 m/s ile bitti ve durmadı | 50 ms HydRust: p99 2,440 ms, 80/80 komut | Durmama HYDRA-002’dir; bu ölçümde tik aşımı yok |
| Demirağ | `--sil-route`. `main` 2,1 s’de 4,316 m/s ile bitti, sonra z=0. PR #37 yerleşti | 50 ms HydRust: p99 2,190 ms. 20 ms: p99 2,567 ms. HydRust kapalı 50 ms: p99 2,000 ms. Her HydRust koşusunda 80/80 komut | Hover için asıl boşluk görev silinince Fz=0 olmasıdır (HYDRA). Dikey tavan 4,5 m/s; 50 ms tikte bu hız 0,225 m eder. 20 Hz’in VTOL için yettiği HIL ile ölçülmedi |
| Derun | Derinlik `--sil-route` erken bitti (HYDRA-013). Yatay nokta kapıda durur | Bu ölçümde yatay görev kapıda kaldı; 80 tikte HydRust komutu 0 | Komut üretilmeyen tik, tahsis gecikmesi göstermez. HYDRA oturum kaydında HydRust adımı p99 25,8 µs |
| Yelkin | `--sil-route` `main` 80 s’de bitmedi | 50 ms HydRust: p99 1,892 ms, 80/80 komut | Rüzgâr ve yelken HYDRA-011’dir. Zamanlama bu kısa pencerede tik içinde kaldı |

Quadrotor HYDRA koşusu bu turda yinelenmedi.

Demirağ için gerekli bütçe depoda sayı olarak yazılmaz. `commsLossTimeoutSeconds` 3,0 ve `holdPositionOnCommsLoss` true’dur (`safety.json` 8–9). 3 s, tik bütçesi değildir. İrtifa döngüsü her kontrol tikinde bir kez çalışır. 50 ms SIL’de bu 20 Hz’dir.

---

### 6. Bu turun ölçümleri

Isınma 10 tik sonrası 80 tik. Ağ sunucuları kapalı. HydRust okuma zaman aşımı 1500 ms. Duvar süresi `StepOnceAsync` içindir. Uzun soak yoktur.

| Koşu | p50 ms | p95 ms | p99 ms | max ms | tik aşımı | HydRust komutu |
|---|---|---|---|---|---|---|
| Mavera, 50 ms, HydRust | 0,691 | 2,222 | 3,602 | 3,602 | 0 | 80 |
| Mavera, 20 ms, HydRust | 0,502 | 1,383 | 2,418 | 2,418 | 0 | 80 |
| Demirağ, 50 ms, HydRust | 0,842 | 1,524 | 2,190 | 2,190 | 0 | 80 |
| Demirağ, 20 ms, HydRust | 0,657 | 1,482 | 2,567 | 2,567 | 0 | 80 |
| Demirağ, 50 ms, HydRust kapalı | 0,662 | 1,022 | 2,000 | 2,000 | 0 | 0 |
| Derun, 50 ms, HydRust | 0,432 | 0,846 | 1,838 | 1,838 | 0 | 0 |
| ARAZİ, 50 ms, HydRust | 0,837 | 1,494 | 2,440 | 2,440 | 0 | 80 |
| Yelkin, 50 ms, HydRust | 0,730 | 1,417 | 1,892 | 1,892 | 0 | 80 |

80 örnekte p99 değeri max ile aynıdır; bu sütun kararlı bir p99 tahmini değildir.

80 tikte 80 HydRust komutu, aktüatörün her döngü tikinde bir kez çalıştığını gösterir. 20 ms koşusunda da 80 komut vardır; 100 Hz olsaydı aynı simülasyon süresinde daha sık komut gerekirdi. Döngü 20 ms olduğu için 100 Hz zaten üretilemez.

HYDRA oturum kayıtlarından, bu turun ölçümü değil:

| Kayıt | HydRust adım p50 / p99 / max |
|---|---|
| `main_obs_default_uuv.jsonl` | 15,739 / 25,791 / 32,916 µs |
| `p37_obs_default_uuv.jsonl` | 2,594 / 7,979 / 9,213 µs |
| `main_moving_obstacle.jsonl` | 3,190 / 6,875 / 13,691 µs |

`main` Derun oturumundaki daha yüksek adım süresi, aynı makinede başka yük varken alınmış olabilir. Kayıt bunu ayırmaz.

---

### 7. Yeni bulgular

Ayrıntıları `ATLAS_HYDRA.csv` içinde olan yeni kayıtlar:

- **TH-001 (P2):** `ActuatorCommandHz=100` ve `ControlHz=50`, döngü `TickMs` değerinden hızlı uygulanamaz.
- **TH-002 (P2):** HYDRA `--sil-route` kontrol kanıtı HydRust yolunu dışlar; Studio SIL HydRust kullanır.
- **TH-003 (P2):** HydRust okuma zaman aşımı 1500–2000 ms’dir; tik bütçesinin onlarca katıdır ve adımı senkron bekletir.

ATLAS-003 kira boşluğu ve HYDRA-015 Windows zaman aşımı yinelenmedi.

---

### 8. Öneriler ve kabul ölçütleri

1. Döngü periyodu ile modül hızını birlikte yaz. Kabul: `TickMs=20` iken 1 saniyede aktüatör uygulaması 50 ± 1 olsun; 100 iddiası belgeden kalksın veya tik 10 ms olsun ve 1 saniyede 100 ± 2 uygulama ölçülsün.
2. Kontrol kabul koşusu, ürünün kullandığı tahsis yolunu kullansın. Kabul: Demirağ kalkış koşusu HydRust açıkken, `ReadTimeoutMs` ürün değeriyle, tik süresi ve HydRust komut sayısı kaydıyla tekrarlansın. `--sil-route` sonucu HydRust kabulü sayılmasın.
3. HydRust okuma zaman aşımı tik bütçesine bağlansın. Kabul: host yanıt vermezse nötr çıkış, tik süresinin 2 katı içinde görülsün; 1500 ms bekleme kontrol adımını tutmasın. Fail-closed korunsun.
4. Demirağ için ayrı duvar saati koşusu. Kabul: `TickMs=20`, HydRust açık, 60 s, adım p99 ≤ 10 ms, max ≤ 20 ms, tik aşımı 0, hover `|z-5| ≤ 0,75` m. Bu koşu bu denetimde yapılmadı.
5. HYDRA yerleşme ölçütleri zamanlama kabulünün yerine geçmesin. Varış hızı HYDRA-002 olarak kalır.

---

### 9. Sınırlar

- PR #37 güncel ucu `97fb922d` zamanlama için yeniden ölçülmedi.
- HYDRA Windows zaman aşımı yinelenmedi.
- 80 tiklik ölçüm ısınma sonrası kısa penceredir; GC kuyruğu ve 3 saatlik max değer bu pencerede yoktur.
- Derun kısa koşusu yatay kapıda kaldığı için HydRust tahsis yükü üretmedi.
- Duvar saati Runtime döngüsü, kaçan tik atmasıyla, bu turda ölçülmedi.
- Fiziksel rotor gecikmesi ve HIL yoktur.
- Çapraz denetim ATLAS ve HYDRA çıktıları ile kaynak arasındadır.

---

## ORION + ATLAS çapraz denetim — çoklu araç iletişimi ve kaynakları

**Soru (BRIEF BÖLÜM 16):** Çoklu araç çalışması iletişim ve kaynak yönetimi açısından ölçeklenebilir mi?

**Kapsam:** Salt okunur. Kaynak `main` @ `44c663533402305c7f611c56434aad2d34491bf5` ve ORION’un andığı pin’ler üzerinde yeniden okundu. Rapor cümleleri tek başına kanıt sayılmadı.

**Doğrudan hüküm:** Bugün hayır. `main` ürün yolu tek araçlıdır. Blue Horizon dalı üç aracı SIL’de çalıştırır, ancak 10+ araç için ölçeklenebilirlik ne tasarımda ne ölçümde gösterilmiştir.

- **`main` ürün yolu tek araçlıdır.** Bir Runtime süreci varsayılan olarak telemetriyi `5055`, komutu `5060` üzerinde dinler. Gateway tek TCP istemcisiyle tek Runtime’a bağlanır ve durumu tek yuvada tutar. İkinci Runtime aynı varsayılan portu tutamaz. Bu denetimde `127.0.0.1:5055` üzerinde ikinci bağlama `SocketException` verdi.
- **Blue Horizon pini üç aracı ayrı süreçlerle koşturur.** Her araç bir Runtime ve bir `hydrust-host` sürecidir; ağ portu açılmaz, bağ stdio’dur. Bu, üç araçlık bir SIL düzenidir. Senaryo üç araçlıdır. On araç ölçülmedi. Adım, en yavaş aracın yanıtını bekler.
- **Kaynak maliyeti araç sayısıyla süreç sayısı olarak büyür.** Üç `hydrust-host` bu ölçümde birlikte yaklaşık 6,7 MB RSS tuttu. Üç Runtime süreci, ağ sunucuları kapalıyken, 40’ar tick sonunda toplam yaklaşık 236 MB RSS tuttu. Bu kısa koşu 10 araç kapasitesi göstermez. ORION’un pin ölçümü üç Runtime + üç HydRust için `RuntimeMb` 484,4 ve adım max yaklaşık 182 ms’dir; bu çapraz denetim o koşuyu yinelemedi.

---

### 1. İncelenen SHA’lar

| Ref | SHA | Not |
|---|---|---|
| `main` | `44c663533402305c7f611c56434aad2d34491bf5` | Yerel HEAD aynı. İlerlememiş. |
| Blue Horizon pin | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | ORION pin’i. Bu raporun filo kod kanıtı bu SHA’dadır. |
| Blue Horizon, ORION’un andığı uç | `d1f5899fb7fe09bdae695431194de557df9b1adf` | Pin’in torunu. ORION bu uçta `Classify` kapısının aynı kaldığını yazmış. |
| Blue Horizon güncel uç | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | Bu çapraz denetim sırasında dal ilerlemiş. `d1f5899f` hâlâ atadır. Güncel uçta senaryo yine 3 araç, filo düğümü yine `startNetworkServers: false`. Tam görev bu uçta koşulmadı. |
| P07 | `b34d100593a2a4426144cb5c77c9fac0241d3734` | ORION-001 / ATLAS-002 dalı. Köprü sınıfı `MultiVehicleRuntimeCommandBridge`. |

ATLAS’ın kendi denetimi P07, PR #29 ve PR #35’i ayrıca görmüştü. Bu çapraz denetim Blue Horizon’u iletişim ve kaynak sorusu için ekledi.

---

### 2. Uyuşmalar

- Gateway komut ucu `main`’de köprü yokken HTTP 202 ve `Accepted=true` döner; Runtime’a iletim yoktur. ORION-001 ve ATLAS-002 aynı kaynaktır: `GatewayCommandEndpointExtensions.cs` 117–154, `Program.cs` 85–122 köprü kaydı yok.
- P07 `b34d1005` köprüyü kaydeder; varsayılan `Enabled=false` iken kabul kapanır ve komut yine gitmez. Foundation CI kırmızıdır. İki taraf da bunu `main` düzeltmesi saymaz.
- `main` ürün host’u çoklu araç döngüsü çalıştırmaz. ORION-003: `VehicleFleetAgent` mesaj üretir, göndermez (`VehicleFleetAgent.cs` 16–18); Runtime içinde `new VehicleFleetAgent` ve `--fleet-node` yoktur. ATLAS bunu filo kabulü diye yazmamıştı; kaynak ORION’u doğrular.
- Gateway durumu tek araçtır. ORION-005: `GatewayStateStore.cs` 18–22, varsayılan kimlik `hydronom-main`. ATLAS Gateway’i tek telemetri akışı olarak görmüştü.
- Canlı HydroLink yolu Runtime ile kendi `hydrust-host` çocuğu arasındaki stdio’dur; araçlar arası taşıma değildir. ATLAS-004. Blue Horizon araçlar arası iletişimi ayrı `FleetChannel` ile yapar; bu yol `main`’de yoktur.
- 10+ araç ölçeği ölçülmemiştir. ORION Bölüm 8 ve ATLAS BÖLÜM 20 soru 13 aynı yöndedir.
- HydRust host testi gömülü doğrulama değildir. İki taraf da adaptör olmadığını söyler (ATLAS-001).

---

### 3. Çelişkiler ve kodun çözümü

#### 3.1 `hydrust-host` birim testi

ORION, `cargo test` özetinde “hydrust_core birim testleri ve 1 host testi” yazdı. ATLAS, `hydrust-host` için 0 birim testi yazdı.

**Kod çözümü:** ATLAS doğrudur. `cargo test --workspace -- --list` çıktısında `hydrust-host` için `0 tests` vardır. Host crate’inde `#[test]` yoktur. ORION’un “1 host testi” cümlesi yanlıştır. Çekirdek testlerinin geçmesi host gözetimini kanıtlamaz.

#### 3.2 Gateway port varsayılanının önemi

ORION-021 sınıf varsayılanı `5060`’ı P2 sayar. ATLAS-022 aynı satırı P3 sayar.

**Kod çözümü:** `RuntimeTcpOptions.cs` 18 varsayılanı `5060`’tır. `appsettings.json` 4 portu `5055` yapar. Varsayılan dağıtımda sınıf varsayılanı ezilir. Kusur gerçektir; varsayılan yolda ulaşılmaz. ATLAS-022 P3 kalibrasyonu bu yola daha uygundur. ORION-021’in P2’si, yapılandırma düşünce gözlemin komut portuna gitmesini ürün yolu gibi okur. Çoklu araç sorusunda asıl bağ, tek istemci ve tek porttur; 5060/5055 ayrımı ikinci sıradadır.

#### 3.3 Gateway hazırlık seviyesi

ORION Gateway’i R4, ATLAS R3 yazar.

**Kod çözümü:** İki gözlem de doğrudur; seviye ölçütü farklıdır. Telemetri, WebSocket, RBAC ve denetim host’ta çalışır. Komut Runtime’a gitmez ve durum tek araçtır (`GatewayStateStore.cs` 18–22, `RuntimeTcpClientService.cs` 43–72, `RuntimeIngressHostedService.cs` 99–100). Çoklu araç izleme için Gateway R4 sayılamaz. Bu çapraz denetim ORION’un R4’ünü filo sorusu için düşürür; ATLAS R3 bu soruya daha yakındır.

#### 3.4 ATLAS’ın 16 bayt kimlik cümlesi

ATLAS-013, mevcut profil kimliklerinin 16 karakter öneklerinin çakışmadığını yazdı. Bu, aile başına tek araç için doğrudur.

**Kod çözümü:** Sekiz `main` profilinin önekleri ayrıdır. Ölçümde HydRust günlüğü bunu gösterdi: `mavera-usv-2026` 15 karakter, kesilmedi; `hydronom-uuv-main` `hydronom-uuv-mai` oldu; `hydronom-vtol-demirag-01` `hydronom-vtol-de` oldu. Kesme `ToWireVehicleId` içindedir (`HydRustHostProcessExecutor.cs` 91–103) ve tel kimliği `activeTwin.VehicleId`’den gelir (`Program.cs` 420). `ActiveVehicleContext.VehicleId` profil kimliğidir (`ActiveVehicleContext.cs` 33–34). `VehicleDigitalTwinView` aynı profil kimliğini taşır (`VehicleProfileViews.cs` 243–245). Aynı profilin ikinci kopyası aynı 16 baytı üretir. ATLAS-013 tekil aile listesi için ayakta kalır; çoklu araç için eksiktir. Yeni kayıt: OA-002.

#### 3.5 Üç araç ölçümü ile ürün yolu

ORION, Blue Horizon pininde üç Runtime ve üç HydRust gördü. ATLAS, `main` ölçümünde tek Runtime ve tek host gördü.

**Kod çözümü:** İkisi farklı SHA ve farklı host anlatır. `main`’de FleetSim yoktur. Pin’de filo düğümü ağı kapatır (`Program.FleetNode.cs` 35) ve yönetici süreçleri stdio ile sürer (`VehicleProcess.cs` 8–9, 34–35). ATLAS’ın tek araç ölçümü `main` için doğrudur; Blue Horizon’un üç süreç düzenini yalanlamaz. ORION’un üç araç sonucu `main` ürün kabulü değildir (ORION-007).

#### 3.6 ATLAS iddialarının durumu

Bu karşılaştırmada ATLAS’ın kaynakla çelişen bir `main` iddiası çıkmadı. Eksik kalan yer ATLAS-013’ün çoklu kopya durumunu yazmamasıdır. ORION’un host testi sayısı yanlıştır.

---

### 4. Ölçeklenebilirlik

#### 4.1 Süreç yerleşimi

| Yol | Yerleşim | Kanıt |
|---|---|---|
| `main` Runtime | Tek süreç, tek araç, tek profil | `Program.cs`; filo düğümü yok |
| `main` + HydRust | Runtime’ın çocuğu olan bir `hydrust-host` | `Program.cs` 392–432 |
| Blue Horizon pin | Yönetici + araç başına bir Runtime + bir `hydrust-host` | `FleetRun.cs` 86; `VehicleProcess.cs`; pin özeti ORION’da 6 PID |
| Gateway | Tek Runtime TCP istemcisi | `RuntimeIngressHostedService.cs` 99–100; `RuntimeTcpClientService` tek bağlantı |

`main` üzerinde üç aracı yan yana açmak, her Runtime’a ayrı port vermeyi gerektirir. Varsayılan `sensors.json` 5055 ve `control.json` 5060 sabittir. Bu denetim iki Runtime sürecini varsayılan portla yarıştırmadı; aynı porta ikinci dinleyicinin bağlanamadığını ölçtü.

#### 4.2 Kimlik

Blue Horizon kimlikleri kısadır ve ayrıdır: `bh-mavera`, `bh-derun`, `bh-demirag`. `ExecutorId` `hx-` önekiyle 16 karaktere sığar (`Program.FleetNode.cs` 79). `main` aile kimliklerinin bir kısmı 16 karakteri aşar ve HydRust telinde kesilir. Aynı profilin iki örneği, profil kimliği değişmediği sürece aynı tel kimliğini alır. Host el sıkışmasının denetimleri ATLAS-004 kapsamındadır: bu güvenlik bulgusu herkese açık daldan çıkarılmıştır; ayrıntısı koordinatörden özel olarak alınabilir. İki kopya birbirinin yerine geçebilir.

#### 4.3 Telemetri yayılımı ve eş sınırı

Tek Runtime telemetri sunucusu en çok 16 eş kabul eder (`TcpJsonTransportLimits.cs` 6; `TcpJsonServer.cs` 135–139). Eş başına bekleyen kuyruk 64 çerçeve ve 4 MiB’dir (`TcpEgressPeer.cs` 31–53). Bu sınır bir aracın izleyicileri içindir. Gateway bu eşlerden biridir ve tek araca bağlanır. On Runtime, on ayrı telemetri portu ve Gateway’de on durum yuvası ister. İkisi de `main`’de yoktur.

CommandServer istemci tavanı yoktur (ATLAS-024, `CommandServer.cs` 192–215). Bu, tek süreçte yerel bağlantı sınırıdır; filo ölçeği sağlamaz.

#### 4.4 Komut yolu

`main` Gateway komutu Runtime’a gitmez (ORION-001, ATLAS-002). P07 köprüsü `VehicleId` ile uç seçebilir (`GatewayCommandBridgeOptions.cs` içindeki `MultiVehicleRuntimeCommandBridge`, `ResolveRoute`). Varsayılan kapalıdır ve CI kırmızıdır. Çok araçlı komut yönlendirmesi `main`’de yoktur; P07’de kod vardır, varsayılan kurulumda çalışmaz.

#### 4.5 Blue Horizon kuyrukları ve adım kilidi

Pin `FleetChannel` gönderici kuyruğunu 40 çerçevede tutar; dolunca düşük öncelikli çerçeveyi düşürür (`FleetChannel.cs` 21, 53–59). Bu sınır vardır.

Yönetici her adımda bütün araçlara adım yollar ve `Task.WhenAll` ile yanıt bekler (`FleetRun.cs` 160–165). Yanıt zaman aşımı 60 saniyedir (`VehicleProcess.ReadAsync`). Bir Runtime takılırsa o adım bütün filoyu bekletir. Araç sayısı artınca adım süresi en yavaş sürece bağlanır. ORION tam koşuda adım max yaklaşık 182 ms ölçtü; 50 ms bütçesi tek adımda aşılmıştı. On araçta bu kuyruk ve kilit ölçülmedi.

Filo düğümü `DOTNET_gcServer=0` ve `DOTNET_gcConcurrent=0` yazar (`VehicleProcess.cs` 37–38). Yorum, üç Runtime’ın aynı makineyi paylaştığını söyler. Bu, üç araç için bilinçli bir sınırdır; on araç bütçesi değildir.

#### 4.6 Kaynak büyümesi

Ölçümler bu makinede, kısa ve ayrıdır. ORION sayılarının yerine geçmez.

| Ölçüm | Sonuç |
|---|---|
| 3 `hydrust-host`, her biri 200 adım, paralel | Duvar 85,8 ms. RSS 2 244 608, 2 260 992, 2 211 840 bayt. Toplam 6 717 440 bayt. |
| 3 Runtime süreci, ağ kapalı, HydRust açık, 40 tick, paralel | Duvar 1360 ms. Runtime RSS 78 643 200, 77 758 464, 79 831 040 bayt. Toplam 236 232 704 bayt. HydRust çocuk RSS’i bu toplama dahil değildir. |
| Mavera ve Demirağ HydRust komutu | 40 tick’te 20’şer komut |
| Derun HydRust komutu | 0. Görev `PROFILE_CAPABILITY_MISSING:HorizontalPosition` ile bloklandı. Süreç ve host yine de ayağa kalktı. |
| Tick süresi | Mavera p50 1,053 ms, max 290 ms; Derun p50 0,654 ms, max 424 ms; Demirağ p50 1,238 ms, max 442 ms. İlk tick’ler soğuk başlangıçtır. 40 tick kararlı filo p99’u değildir. |
| Port | `5055` ikinci bağlama `SocketException` |

Tahmin, ölçüm değildir: üç Runtime’ın kısa RSS toplamı yaklaşık 236 MB ise, aynı süreç modelinde on Runtime kaba olarak 0,8 GB Runtime RSS’si ve on `hydrust-host` üretir. HydRust süreçleri küçük kalır. Asıl maliyet Runtime, ikiz ve yönetici adım kilididir. Bu tahmin kart üzerinde doğrulanmadı.

ORION pin ölçümü, yinelenmeden aktarılır: tam koşu `CpuPercent` 52,3, `RuntimeMb` 484,4, adım p95 6,155 ms, p99 20,657 ms, max 181,616 ms, gerçek zaman çarpanı 16,43. Üç araç bu koşuda sığmış görünür. Tek tohumdur. On araç sonucu değildir.

`main` 3 saatlik soak tek araçtır ve başka SHA’dadır (ATLAS-010). Filo bellek eğimi yoktur.

#### 4.7 Üç araç ve on araç

| Soru | `main` | Blue Horizon pin |
|---|---|---|
| 3 araç ayrı süreç | Ürün host’u başlatmaz | Evet, senaryo üç araç; ORION koşusu 6 PID |
| 3 araç ortak Gateway izleme | Hayır, tek yuva | FleetSim Gateway’e bağlı değil |
| 3 araç ayrı HydRust kimliği | Aynı profil kopyasında tel kimliği çakışır | `bh-*` kimlikleri ayrı |
| 10+ araç | Ölçülmedi; port, Gateway ve kimlik modeli yetmez | Ölçülmedi; senaryo 3 araç; kod araç listesini dolaşır, kabul yoktur |

---

### 5. Yeni bulgular

#### OA-001 — `main`’de çoklu Runtime için port ve Gateway yuvası modeli yok

Önem: P2. Varsayılan portun iki süreççe paylaşılamaması tek başına kusur değildir ve portlar yapılandırmadan değiştirilebilir. Asıl eksik, araç başına port ataması ve Gateway’de çoklu araç yuvasının bulunmamasıdır. Bu, ORION-003 ve ORION-005’in iletişim tarafıdır.

`Program.cs` 310 ve 345 varsayılan portları 5055 ve 5060 okur. Sunucular `_startNetworkServers` açıkken başlar (`Program.cs` 317–318, 383–384). Gateway tek porta bağlanır. İkinci bağlama bu ölçümde `SocketException` verdi.

Kabul: iki Runtime ayrı portlarda ayağa kalkmalı; ikinci süreç birincinin portunu isteyince başlamamalı veya açıkça reddedilmeli; Gateway iki kimliği ayrı tutmalı.

#### OA-002 — Aynı profilin iki örneği aynı HydRust tel kimliğini alır

Önem: P2. ATLAS-013 tekil aile önekleri için doğrudur; kopya araç için yetmez.

Tel kimliği profil `VehicleId` değerinden kesilir (`Program.cs` 420; `HydRustHostProcessExecutor.cs` 91–103; `VehicleProfileViews.cs` 245). Ölçümde UUV kimliği `hydronom-uuv-mai` oldu.

Kabul: aynı profilden iki süreç farklı tel kimliği almalı; 16 bayt çakışması el sıkışmada reddedilmeli.

#### OA-003 — Filo adımı en yavaş aracı bekler

Önem: P2, Blue Horizon pin `439a5b51`.

`FleetRun.cs` 160–165 bütün yanıtları bekler. Bir aracın 60 saniyelik zaman aşımı o adımı durdurur. Kilit adım deterministik SIL için makul bir tercihtir; sorun, gerçek zamanlı filo işletimine taşınırsa ve uzun zaman aşımında ortaya çıkar. On araçta bu kilit ölçülmedi.

Kabul: bir Runtime yanıt vermezse diğer araçların adımı ve nötrlemesi ayrı süre bütçesinde kalmalı; filo adım max değeri araç sayısıyla birlikte raporlanmalı.

---

### 6. Öneriler ve kabul ölçütleri

1. `main` ürününe filo eklenmeden önce araç başına port, kimlik ve Gateway yuvası tanımlanmalı. Kabul: 3 Runtime, 3 ayrı telemetri portu, Gateway `/snapshot` içinde 3 ayrı `VehicleId`, ikinci sürecin varsayılan 5055’i çalması engellenmiş.
2. HydRust tel kimliği örnek kimliği olmalı; 16 bayt kesme kalkmalı veya çakışma reddedilmeli. Kabul: aynı profilden iki host farklı `--vehicle-id` ile el sıkışır; aynı 16 bayta düşen iki kimlikten ikincisi reddedilir.
3. Blue Horizon, ürün kabulünden önce 10 araçlık kısa kilit adım koşusu yapmalı. Kabul: 10 Runtime + 10 `hydrust-host`, 600 s, adım p99 ≤ 50 ms, max ≤ 200 ms, kuyruk düşümü raporlu, bir aracın süreci öldürülünce arıza 1 s içinde saptanır ve tanımlı filo davranışı (diğerlerini sürdürme veya güvenli duruş) uygulanır. Bu koşu bu denetimde yapılmadı.
4. Gateway çoklu araç durumu olmadan Web filo sayfası bağlanmamalı (ORION-004, ORION-005). Kabul: iki kimlik varken sayfa iki satır gösterir; tek yuva üzerine yazma olmaz.
5. P07 çoklu komut köprüsü, CI yeşil olmadan ve varsayılan kapalıyken filo komut yolu sayılmamalı. Kabul: köprü açıkken iki `VehicleId` doğru Runtime’a gider; kapalıyken `Accepted=true` dönmez.

---

### 7. Sınırlar

- Blue Horizon tam görevi bu çapraz denetimde yeniden koşulmadı. Üç araç kaynak sayıları ORION ölçümüdür.
- Güncel uç `cf6aa1f7` üzerinde yalnız senaryo araç sayısı ve ağ bayrağı okundu.
- Üç Runtime ölçümü 40 tick ve soğuk başlangıçtır; ağ sunucuları kapalıydı. Kararlı çok araç p99’u değildir.
- Derun bu kısa görevde yatay konum yeteneği olmadığı için HydRust komutu üretmedi. Bu, üç host’un ayağa kalktığını gösterir; üç aracın tahsis yükünü göstermez.
- On araç, uzun soak ve kart üstü ölçüm yapılmadı.
- Gateway canlı POST bu turda ölçülmedi; kod yolu yeniden okundu.
- Çapraz denetim yalnız ORION ve ATLAS çıktıları ile kaynak kod arasındadır. Diğer botların raporları bu hükme katılmadı.

---

## ORION + ATHENA çapraz denetimi — filo öğrenmesi ve tahmini ortak görevi iyileştiriyor mu?

**Soru (BRIEF Bölüm 16):** Filo düzeyindeki öğrenme ve tahmin mekanizmaları ortak görev başarısını gerçekten iyileştiriyor mu?

**Yetki:** Salt okunur. Depoda kod, commit, dal, PR, issue veya yorum değişikliği yapılmadı.

**Tarih:** 29 Aralık 2026

Geliştirici belgeleri ve önceki denetim metinleri bağımsız kanıt sayılmadı. Mekanizmalar ilgili SHA’daki kaynak koddan okundu. Depoda filo öğrenmesi veya ikiz kipini ortak görev başarısıyla karşılaştıran kayıtlı bir kampanya bulunamadı; bu yüzden yeniden hesaplanacak ham filo sonuç tablosu yok. Tek araçlı AC20 ve 135 koşuluk SIL kampanyaları bu sorunun kanıtı değildir ve ayrı tutuldu.

### 1. İncelenen SHA’lar

| Rol | Dal | SHA | Not |
|---|---|---|---|
| Ürün tabanı | `main` | `44c663533402305c7f611c56434aad2d34491bf5` | GitHub `origin/main` bu denetimde aynı. `Hydronom.FleetSim` yok. |
| ORION pini | `development/operation-blue-horizon` | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | ORION’un tam görev koşusu bu SHA. `LearnedModels.cs` yok. Kimlikleme yazılmıyor. |
| ATHENA’nın baktığı ara uç | aynı dal | `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` | ATHENA-025 bu SHA. `LearnedModels.cs` var. Tutulan test, hareket örnekleri yerine tüm örneklerin ilk yüzde 70’i. |
| ORION’un güncel ucu | aynı dal | `d1f5899fb7fe09bdae695431194de557df9b1adf` | ORION raporunun uç SHA’sı. Tutulan test hareket örneklerine bağlanmış. Foundation [run 52537721935](https://github.com/TunahanDso/Hydronom/actions/runs/52537721935) kırmızı; SIL render başarılı. |
| Bu denetimin ucu | aynı dal | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | ORION raporundan sonra ilerledi. İkiz karşılaşma tahmini, kaçınmanın yeni emirde sürmesi ve `backS` ile ayrılış bu SHA’da. SIL render [run 52540585788](https://github.com/TunahanDso/Hydronom/actions/runs/52540585788) başarılı. Foundation [run 52540585705](https://github.com/TunahanDso/Hydronom/actions/runs/52540585705) bu metin yazılırken sürüyordu. |

`main` ilerlemedi. Blue Horizon, ORION’un gördüğü `d1f5899f` ucundan `cf6aa1f7` ucuna ilerledi. Pin bulguları pin SHA’da kalır. Uç farkları kendi SHA’larıyla yazıldı.

### 2. Doğrudan hüküm

**Hayır. Bugünkü kayıtlar, filo düzeyindeki öğrenme veya tahminin ortak görev başarısını iyileştirdiğini göstermiyor.**

Gerekçe, üç ayrı cümlede durur.

1. `main` üzerinde üç araçlı filo süreci yoktur. Ortak görev başarısı `main` ürününde ölçülemez.
2. Blue Horizon pininde ORION’un tohum 1, `Shadow`, `Fixed` koşusu tek görev kaydıdır. Öğrenme kipi ve ikiz kipi o denetimde koşulmadı. Bu denetimde de depoda öğrenmeli veya öngörülü bir filo sonuç dosyası yoktur. Karşılaştırılacak eşlenmiş tohum, etki büyüklüğü ve güven aralığı yoktur.
3. Kod, bazı mekanizmaların kararı değiştirebileceğini gösterir. Kararı değiştirebilmek, ortak görevi iyileştirmek değildir. Tutulan konum hatasının düşmesi de ortak görev başarısı değildir.

Pin `439a5b51` için daha dar bir kod sonucu vardır: varsayılan `Shadow` + `Fixed` koşusunda `--learning` yalnız 0,8 W öğrenme yükü ekler; kimlikleme örneği toplanmaz ve `learning-*.json` yazılmaz. Ölçülen hız ve güç, karara yalnız `--twin PredictiveAdvisory` iken girer. ORION’un pin koşusu bu yüzden öğrenme faydası deneyi değildir.

`d1f5899f` ve `cf6aa1f7` üzerinde `--learning Active`, ikiz `Shadow` olsa bile ölçülen hız ve gücü görev kabulüne, dönüşe ve iz tahminine bağlar. `--models` ile önceki koşunun kabul edilmiş dinamik modeli ikiz yuvarlamasına girer. Adaptif kontrol kazancı filo düğümünde varsayılan olarak kapalıdır. Bu bağların ortak görevi değiştirdiği canlı bir ablasyonla ölçülmedi.

### 3. Mekanizma tablosu

SHA sütunu, satırın okunduğu ağaçtır. “Kararı değiştirir” kod yoludur; ölçülmüş görev farkı değildir.

| Mekanizma | Gerçekte ne hesaplar | Filo yolunda çağrılır mı | Girdi | Kararı değiştirir mi | Kayıtlı deney | SHA ve satır |
|---|---|---|---|---|---|---|
| `main` filo öğrenmesi | Yok. `FleetSim`, `--fleet-node` ve `LearnedModels` `main` ağacında yok. | Hayır | — | Hayır | Yok | `main` `44c66353` |
| Çevrimiçi hız ve güç | Son enerji hesabı farkından güç, kestirim hızından hız. 120 s bellekli üstel ortalama. | Evet, her kipte `LearnRates` | Hız: kestirim. Güç: `SilEnergyMeter` kuvvet/tork toplamı ve sabit yükler. Batarya sensörü değil. | Pin: yalnız `TwinActs`. `d1f5899f` ve uç: `TwinActs` veya `LearningMode == Active`. | Yok | Pin `FleetVehicleAgent.cs` 146–153, 341, 840. Uç 163–171, 117, 360, 970. `VehicleEnergyModel.cs` 24–36. `Program.SilRoute.cs` 398–415. |
| Görev kabulü `Judge` | Gidiş + dönüş enerjisi ve süre. Rezervin altına düşerse ret. | Evet | Kestirim konumu; enerji hesabı; `RatesAct` ise ölçülen hız/güç. | Evet, ret filo görevini başka araca bırakabilir. İstasyon `cruise`/`watts` okumaz. | Yok | Uç `FleetVehicleAgent.cs` 345–362. `CooperativeOperation.cs` içinde `cruise`/`watts` yok. |
| Dönüş koruması `Guard` | Eve dönüş tahmini rezervi yerse görevi bırakıp döner. | Evet | Aynı enerji modeli. | Evet, yerel `ENERGY_RETURN`. | Yok | Uç 967–978. Pin 837–847, ölçülen değer yalnız `TwinActs`. |
| İz ve kalp atışı | İz, ölçülen veya nominal hızla ileri sarılır. Kalp atışı `cruise`, `watts`, uçta `backS` taşır. | Evet | Kestirim pozu ve hız. | İz, kaçınma ve ayrılış süresine girer. İstasyon tahsisi mesafeye bakar. | Yok | Uç 269–292. İstasyon `Assign` 451–458. |
| Ayrılış `MustLeave` | `backS` yoksa ayrılmaz. Varsa şimdi + 1,25×dönüş + 90 s, bitiş sınırını aşıyorsa geri çağırır. | Yalnız `cf6aa1f7` | Aracın kendi `backS` tahmini. Eksik anahtar 0 yazılmaz; önceki değer kalır. | Evet, istasyon geri çağrısı ve eve dönüş. | Yok | Uç `CooperativeOperation.cs` 180, 342, 545, 568. Kalp atışı `FleetVehicleAgent.cs` 273. Pin ve `d1f5899f` kalp atışında `backS` yok. |
| Dinamik kimlikleme | Görev bitince kestirim + HydRust itkisinden model uydurur. Kabul: tutulan pencerede konum RMSE profil modelinden küçük. | Pin: hayır. `1aed6b47` ve sonrası: `Passive`/`Active`. | Kestirim pozu, hız vektörü, HydRust itki. Yorum: simülasyon gerçeği girmez. | Aynı koşuyu değiştirmez. Sonraki koşu `--models` ile yükler. | Kayıt dosyası depoda yok. | Uç `Program.FleetNode.cs` 51, 240, 279–348. `1aed6b47` bölmesi tüm örneklerin yüzde 70’i, satır 304. |
| `LearnedModels.AddTo` | `Accepted` kaydın kütle, eylemsizlik ve sürüklemesini `ActiveDigitalTwin:LearnedModel:*` yapar. | `1aed6b47`, `d1f5899f`, `cf6aa1f7`. `--learning Active` şart. | Önceki koşu klasörü. Tohum, senaryo ve özet denetimi yok. | Model, ikiz yuvarlamasına girer. | Yok | `LearnedModels.cs` 9–28. `Program.cs` 51–54. Kimlik uyuşmazlığı `Program.SilReserve.cs` 158–164. Özet yoksa hesaplanan özet kabul edilir, 197. |
| Araç ikizi `EvaluateSilReserve` | Kestirimden aday yuvarlar. `Shadow` referansı bırakır. `PredictiveAdvisory` hızı 0,55 ile çarpabilir veya `HoldPosition` yazabilir. | Evet, filo düğümü `RuntimeAutonomyHost` kullanır. | Kabul edilmiş kestirim. `DecisionTruthReadCount != 0` ise atlanır. Enerji, canlı hesap `RemainingWh`. | Yalnız öngörülü kip niyeti değiştirir. | Filo ablasyonu yok. | Uç `Program.cs` 854. `Program.SilReserve.cs` 397–403, 515–551. Filo ayarı eco cruise açık, 79. Adaptif kazanç varsayılanı kapalı, 60. |
| Beş saniyelik ikiz hatası | Önceki tahmin ile sonraki kestirim arasındaki mesafe. | `Shadow` ve `PredictiveAdvisory` | Kestirim. Özet `MeanTwinErrorM` budur. | Hayır. Rapor alanıdır. | ORION pin koşusunda tahmin hatası kampanyası yok. | Uç `Program.FleetNode.cs` 257–274. `FleetRun.cs` 314, 468. |
| Karşılaşma tahmini `Foresee` | Kalan rotayı ölçülen hızla 60 s ileri sarar; yavaşlayınca açıklık artıyorsa tempo önerir. | Yalnız `cf6aa1f7`. `TwinComputes` iken hesaplar. | Kestirim, eş izleri, ölçülen hız. | Hız sınırı yalnız `TwinActs` iken. Birim test bunu doğrular; canlı görev değil. | Yok | Uç `FleetVehicleAgent.cs` 809–856. Test `CooperationTests.cs` 388–402. |
| Kaçınma `Evade` | 25 s ufukta yakın geçişi kestirim ve eş izinden görür, yana kaçar. | Evet, üç SHA’da. Uçta yeni emir kaçınmayı bitirmez. | Kestirim ve duyulan iz. İkiz kipi şart değil. | Evet, hareket. Öğrenme kolu değil. | ORION pininde çarpışma 0, tek tohum. | Uç 707–795. |
| Başarı sınıfı | Çarpışma gerçek gövdeden. Bitmiş operasyonda istasyon hükmü. `Sites.Correct` sınıfa girmez. | Evet | Hakem tablosu özette durur. | `MissionCompleted` bağımsız doğruluk değildir. | ORION pin tohum 1: 10/10 doğru, kapı yine tabloyu okumaz. | Pin `FleetRun.cs` 410–416. Uç 435–441, özet 476. |

### 4. Örtüşmeler ve uyuşmalar

- ORION ve ATHENA, öğrenme faydasının ölçülmediğinde birleşir. ORION Bölüm 11 madde 7: FleetSim `--learning` vardır, denetim `Fixed` koştu, fayda ölçülmedi. ATHENA, Blue Horizon için fayda ölçülmediğini yazar. Bu çapraz okuma aynı boşluğu kaynakta doğrular.
- ORION-002 durur. Pin `Classify` 410–416, `d1f5899f` 431–437, uç `cf6aa1f7` 435–441 `Sites.Correct` okumaz. Özet satırı “istasyon kaçırdığını bilemez; bu sonuç yanında durur ve onu değiştirmez” der (`FleetRun.cs` 476). Ortak başarı, öğrenme ablasyonunda da bu kapıya bağlanırsa yanlış iyimser olur.
- ORION’un pin koşusunda `DecisionTruthReadCount = 0` ile filo kimlikleme örneklerinin kestirimden alınması aynı yöndedir. `Observe` kabul edilmiş durum deposunu ve HydRust itkisini yazar (`Program.FleetNode.cs` 279–292).
- ATHENA’nın tek araç hükmü burada da geçerlidir: tahmin hatasının düşmesi görev başarısı değildir. Filo kimliklemesi kabulü tam olarak tutulan konum RMSE’sine bağlar (`Learn`, uç 333–335).
- ORION, pin hazırlığını R4’te tutar çünkü tekrarlı kampanya yoktur. Öğrenme sorusu için bu sınır daha da dardır: tek tohum, tek kip.
- İyi ayrım korunmalı: filo düğümü `EstimatedOnly` ve dış poz yazımını kapatır (`Program.FleetNode.cs` 70–72). Gözlem kimliği paylaşımda korunur. Çarpışma skoru gerçek gövdeden gelir.

### 5. Çelişkiler ve kaynağın çözümü

**ATHENA-025 sığ kaldı.** Bulgu, `1aed6b47` üzerinde dosya adına bakıp “öğrenilmiş oranlar ortak göreve bağlanabilir, fayda ölçülmedi” der. Kaynak daha kesin konuşur.

- Pin `439a5b51` ATHENA’nın baktığı SHA değildir. Pinde `LearnedModels.cs` yoktur. `Program.FleetNode.cs` kimlikleme yazmaz. `--learning Passive` veya `Active` yalnız `_learning += 0.8 W` ekler (pin 225). Ölçülen oran karara yalnız öngörülü ikizde girer.
- `1aed6b47` kimliklemeyi ekler. Tutulan bölme tüm örneklerin ilk yüzde 70’idir (o SHA, `Program.FleetNode.cs` 304). Araç işini erken bitirip beklerse test penceresi duruş olabilir.
- `d1f5899f` bölmeyi hareket örneklerine çeker (aynı dosya, uçta 306–308). ATHENA-025 bu düzeltmeyi görmedi; SHA’sı eskidir.
- `cf6aa1f7` karşılaşma temposunu ve `backS` ayrılışını ekler. ATHENA-025 ve ORION uç notu bu SHA’yı kapsamaz.

ATHENA-025 “fayda ölçülmedi” cümlesinde haklıdır. “Dosyalara dokunuyor” cümlesi mekanizma kanıtı değildir. Bulgu, aşağıdaki XO kayıtlarıyla değiştirilmelidir. Durum `Unverified` kalmamalı; kod okuması E1’dir, fayda iddiası ise kanıtsızdır.

**ORION “öğrenme kipi var, fayda ölçülmedi” ile pin kodu.** Çelişki yoktur. ORION pin SHA’da koştu. O SHA’da öğrenme kipinin karar etkisi, kimlikleme olmadığı için, öngörülü ikiz kapalıyken karar yoluna girmez. ORION metni bunu ayırmaz. Düzeltme: pin `--learning` karar ablasyonu değildir; yük muhasebesidir.

**ORION “ikiz kip Shadow, tahmin hatası kampanyası yapılmadı”.** Kodla uyumludur. Varsayılan ikiz `Shadow`’dur (`Program.cs` 45). `Shadow` yuvarlar, niyeti değiştirmez (`Program.SilReserve.cs` 515–535). Beş saniyelik hata kestirim ile tahmin arasındadır. Bu hata ortak görev başarısı değildir.

**Karar gerçeği okuması sıfır ile enerji öğrenmesi.** Çelişki kısmi ve kaynak çözer. Konum kararı kestirimdendir. `LearnRates` hızı kestirim hız vektöründen alır (`FleetBody.Velocity`, `Program.FleetNode.cs` 148). Güç ise `SilEnergyMeter` ile adım kuvvet ve torkundan kurulur (`Program.SilRoute.cs` 408–410; çağrı `Program.FleetNode.cs` 235). `RemainingWh` bu hesaptan ve sabit yüklerden düşer (uç 153). `DecisionTruthReadCount = 0` bu enerji hesabını kapsamaz. Enerji reddi ve dönüş, sensör bataryası yerine bu hesaba dayanır.

**İstasyon tahsisi öğrenilmiş hızı kullanır mı?** Kalp atışı `cruise` ve `watts` yazar. `CooperativeOperation` bu iki alanı okumaz. Tahsis yetenek ve mesafedir (`Assign` 451–458). Öğrenilmiş oran, aracın kendi reddine, dönüşüne, izine ve uçta ayrılış süresine girer. “Filo öğrenmesi istasyon skorunu iyileştirir” cümlesi kaynakta yoktur.

**Birim test ortak görev kanıtı mıdır?** `Twin_sees_a_meeting_far_ahead_and_only_the_predictive_mode_slows_down` sahte gövde üzerinde, öngörülü kipin hızı kestiğini ve gölge kipin kesmediğini gösterir. Üç süreçli görev, saha doğruluğu ve tohum tekrarı bu testte yoktur. Yeşil birim test fayda kanıtı değildir.

### 6. İstatistik

Depoda Blue Horizon için `summary.json`, öğrenme kaydı veya kip karşılaştırması yoktur. Kampanya klasöründeki JSON dosyaları olay listesidir; `nominal.json` boş dizidir. Koşulmuş sonuç değildir.

Bu yüzden:

- örneklem yok;
- eşlenmiş tohum yok;
- etki büyüklüğü ve güven aralığı yok;
- başarısız koşu paydası yok;
- öğrenme kaydının aynı tohumda yeniden kullanılıp kullanılmadığı kayıtla denetlenemiyor.

ORION’un pin tohum 1 tam koşusu (3255 s, `MissionCompleted`, 10/10 `Correct`) tek E4 gözlemidir. Öğrenme veya öngörülü ikiz kolu yoktur. ATHENA’nın AC20 450 hücresi ve v2 135 koşusu tek araç kampanyasıdır; filo sorusuna taşınmaz. AC20’de Active kolun fazla enerjisi öğrenme yüküdür; filo Active kolu ayrıca 0,8 W ekler. Bu iki muhasebe karıştırılmamalıdır.

Tutulan RMSE kabulü, aynı koşunun sonraki hareket pencereleridir. Bağımsız tohum değildir. Model bir sonraki koşuya taşınırsa, değerlendirme tohumu eğitim tohumundan ayrılmalıdır. `LearnedModels` bunu zorunlu kılmaz.

### 7. Yeni bulgular

| ID | Önem | Kanıt | SHA | Bulgu |
|---|---|---|---|---|
| XO-001 | P1 | E1 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | Filo öğrenmesi ve ikiz kipi için ortak görev başarısını karşılaştıran kayıtlı deney yok. Fayda iddiası kurulamaz. |
| XO-002 | P1 | E1 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | `Classify` hâlâ `Sites.Correct` okumaz. Öğrenme ablasyonu `MissionCompleted` ile puanlanırsa başarı şişer. ORION-002 uçta durur. Pin karşılığı `439a5b51` `FleetRun.cs` 410–416. |
| XO-003 | P2 | E1 | `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` | Pin öğrenme kipi kimlikleme yapmaz. `Passive`/`Active` 0,8 W ekler. Karar etkisi, ölçülen oranlar için, yalnız öngörülü ikizdedir. |
| XO-004 | P2 | E1 | `d1f5899fb7fe09bdae695431194de557df9b1adf` | Model kabulü aynı koşunun tutulan hareket RMSE’sidir. Kabul edilen model o koşunun kararını değiştirmez. Sonraki koşuya `--models` ile girer. RMSE düşüşü görev başarısı değildir. `1aed6b47` aynı kabulü duruş örnekleriyle böler. |
| XO-005 | P2 | E1 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | `LearnedModels` yalnız `Accepted` bakar. Tohum, senaryo, koşu kimliği ve beklenen özet zorunlu değildir. Eğitim tohumu değerlendirme tohumuna sızabilir. |
| XO-006 | P2 | E1 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | Hız öğrenmesi kestirimdendir. Güç ve kalan enerji, kuvvet toplamı ve sabit yük hesabıdır. Karar gerçeği sayacı bu hesabı kapsamaz. |
| XO-007 | P2 | E1 | `d1f5899fb7fe09bdae695431194de557df9b1adf` | `Active`, ikiz `Shadow` iken bile ölçülen hız ve gücü `Judge`, `Guard`, iz ve kalp atışına bağlar. Dinamik model ise ayrı `--models` yoludur. İki etki tek kol adında birleşir. Uç `cf6aa1f7` aynı `LearnedRatesAct` kuralını korur. |
| XO-008 | P2 | E1 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | Öngörülü ikiz niyeti `eco_cruise` veya `HoldPosition` yapabilir. `Foresee` yalnız bu kipte hızı keser. Gölge hesaplar, kesmez. Canlı filo görevinde bu müdahalenin saha doğruluğuna etkisi ölçülmedi. |
| XO-009 | P3 | E1 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | İstasyon `backS` ile ayrılışı aracın kendi tahminine bağlar. Pin ve `d1f5899f` bu alanı taşımaz. Tahmin ölçülen hızı kullanıyorsa ayrılış anı öğrenme koluna bağlıdır. Görev süresi etkisi ölçülmedi. |
| XO-010 | P3 | E3 | `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | Filo birim testleri öğrenme ablasyonu içermez. Bu denetimde canlı olmayan 38 test geçti. İki canlı süreç testi, `hydrust-host` bu izole ağaçta derli olmadığı için koşulmadı. |

### 8. ORION ve ATHENA için düzeltmeler

**ATHENA-025.** Metin envanter notu olarak kalsın, mekanizma hükmü olarak kullanılmasın. Yerine: pin öğrenme bayrağı kimlikleme yapmaz; `1aed6b47` kimliklemeyi ekler ve tutulan bölmesi tüm örneklerdedir; `d1f5899f` bölmeyi harekete çeker; `cf6aa1f7` karşılaşma temposu ve `backS` ekler. Hiçbir SHA’da ortak görev faydası ölçülmedi. Önem P3 envanter olarak kalabilir; fayda sorusu XO-001’e bağlanmalıdır. Kanıt düzeyi E1 yapılmalıdır. SHA, iddianın ait olduğu ağaç olarak ayrı yazılmalıdır.

**ATHENA devam notu.** “Blue Horizon `1aed6b47` değişmiş olabilir” gerçekleşti. Güncel uç `cf6aa1f7`’dir.

**ORION Bölüm 11 madde 7.** “Fayda ölçülmedi” kalsın. Ek: pin SHA’da `--learning` kimlikleme üretmez. Fayda deneyi, kimliklemenin bulunduğu uçta, ayrı kollarla yapılmalıdır.

**ORION-002 ve ORION-A13.** Uç `d1f5899f` için yazılan hüküm `cf6aa1f7` üzerinde de geçerlidir. `Classify` 435–441.

**ORION hazırlık R4.** Filo koordinasyonu için gerekçe durur. Öğrenme ve öngörülü ikiz için R4 verilmemelidir; tekrarlı, eşlenmiş, bağımsız saha tablolu kampanya yoktur.

**ORION Blue Horizon Bölüm 6.** “Başka tohum, öğrenme kipi ve ikiz kipi koşulmadı” doğrudur ve bu çapraz denetimde de kapanmadı.

### 9. Önerilen filo ablasyon deneyi

Amaç: öğrenme ve tahminin ortak görev başarısını değiştirip değiştirmediğini, tahmin hatasından ayrı ölçmek.

Ön kayıt:

- SHA: deney anındaki uç, tam özetiyle.
- Senaryo: `operation_blue_horizon_v1` ve ayrıca `campaign/energy-actuator` ile `campaign/hard-environment`. Koşullar ayrı tabloda kalır.
- Tohumlar: en az 10, önceden yazılı. Eğitim tohumları değerlendirme tohumlarından ayrı.
- Birincil uç: bağımsız saha tablosu. Bütün mevcut sahalar `Correct`, hayalet aday yok, çarpışma yok, süre 1800–3600 s. `MissionCompleted` yalnız yan sütun.
- İkincil: süre, filo Wh, öğrenme Wh, ikiz Wh, ret sayısı, `ENERGY_RETURN`, çarpışma, en küçük araç aralığı. `MeanTwinErrorM` ve tutulan RMSE ayrı tabloda; birincil uç değildir.
- Başarısız ve zaman aşımı koşuları paydada kalır.

Kollar, aynı tohumda eşlenir:

| Kol | İkiz | Öğrenme | Model |
|---|---|---|---|
| A | Shadow | Fixed | yok |
| B | Shadow | Passive | yok |
| C | Shadow | Active | yok |
| D | PredictiveAdvisory | Fixed | yok |
| E | PredictiveAdvisory | Active | yok |
| F | PredictiveAdvisory | Active | önceki ayrı tohumda kabul edilmiş model |

B ile A, kimlikleme yükünü ayırır. C ile B, ölçülen hız ve gücün karar etkisini ayırır. D ile A, öngörülü ikizin etkisini ayırır. F ile E, taşınan dinamik modelin etkisini ayırır. F kolunda model, o tohumun kendi kaydından yüklenmez.

İstatistik: tohum başına eşlenmiş fark. Birincil uç ikili ise McNemar; süre ve enerji için iki yönlü Wilcoxon. Aile değil, önceden yazılmış kol çiftleri üzerinde Holm. n = 10 için tek tohum farkı başarı sayılmaz. Güven aralığı farkla birlikte yazılır.

Kabul cümlesi önceden yazılır: bir kol, birincil uçta A’dan önceden seçilmiş eşikte iyi değilse “ortak görevi iyileştirir” denmez. RMSE düşüşü bu cümleyi değiştirmez.

Bu deney bu denetimde koşulmadı.

### 10. Öncelikli işler

1. Başarı kapısını bağımsız saha tablosuna bağlamak. Öğrenme karşılaştırması bundan önce `MissionCompleted` ile yapılmamalıdır.
2. Yukarıdaki ablasyonu, kimliklemenin bulunduğu uçta, ayrı eğitim ve değerlendirme tohumlarıyla koşmak.
3. `LearnedModels` yüklemesine tohum, senaryo, koşu kimliği ve model özeti zorunluluğu koymak. Değerlendirme koşusu kendi eğitim kaydını yüklememelidir.
4. `Active` kolunu ikiye ayırmak: ölçülen hız/güç kararı ve taşınan dinamik model. Rapor ikisini ayrı yazmalıdır.
5. Enerji kararının girdisini açık yazmak: hesap mı, batarya ölçümü mü. Karar gerçeği sayacı enerji hesabını kapsıyorsa bu ayrıca gösterilmelidir.
6. Pin kabulünü sonraki SHA’lara taşımadan kapatmamak. `cf6aa1f7` Foundation sonucu bu metinde henüz yoktur.

### 11. Sınırlar

- Tam filo görevi bu denetimde yeniden koşulmadı. ORION’un pin ölçümleri kendi raporunun E4 kaydıdır; ham `summary.json` depoda olmadığı için burada yeniden hesaplanmadı.
- Canlı `LiveFleetTests` koşulmadı. Koşulanlar, `cf6aa1f7` ağacının izole kopyasında, canlı süreç testleri dışındaki 38 FleetSim testidir; 38 geçti.
- Foundation sonucu `cf6aa1f7` için bu metin yazılırken açıktı. `d1f5899f` Foundation kırmızısı ORION kaydıdır ve bu denetimde günlük yeniden okunmadı.
- Fizik katsayılarının doğruluğu bu sorunun dışındadır.
- `main` tek araç ikiz bulguları ATHENA raporunda durur; filo faydasına çevrilmedi.
- Uç `cf6aa1f7` Foundation’ı bitmeden dalın birleşmeye hazır olduğu söylenemez.

### 12. Kısa kapanış

Filo yolu, kestirimle karar veren üç süreçli bir ortak görev kurar. Öğrenme ve tahmin bu yolda bazı kararları değiştirebilecek kadar bağlanmıştır. Ortak görevi iyileştirdiklerini gösteren eşlenmiş, bağımsız ve tekrarlı bir kayıt yoktur. Tahmin hatası bu boşluğun yerine geçmez.

---

## PROMETHEUS + tüm botlar çapraz denetimi — literatürde daha iyi, daha basit veya daha güvenilir alternatifler var mı?

**Soru (BRIEF Bölüm 16):** Mevcut çözümün literatürde daha iyi, daha basit veya daha güvenilir alternatifleri var mı?

**Bu çapraz denetim, ayrı bir PROMETHEUS botu bulunmadığı için koordinatör (Grok Bot) tarafından hazırlanmıştır.** Başka bir botun çalışması gibi sunulmamıştır. PROMETHEUS araştırma raporu da aynı nedenle koordinatör tarafından yazılmıştı; bu yüzden bu metin bağımsız bir ikinci göz değildir. Denetçi raporlarını PROMETHEUS önerileriyle karşılaştırır, denetçilerin kod kanıtını yeniden üretmez.

- **Yetki:** Salt okunur. Depo, dal, commit, PR veya GitHub üzerinde işlem yapılmadı. Diğer denetçilerin dosyaları değiştirilmedi.
- **Okunanlar:** `reports/01_HYDRA`, `02_NEPTUNE`, `03_ARGUS`, `04_ATHENA`, `05_ATLAS`, `06_ORION`, `07_PROMETHEUS`, `12_RESEARCH_ROADMAP`, `14_BLUE_HORIZON_REVIEW`, `15_PR_INTEGRATION_RISKS`, `17_BIBLIOGRAPHY`; `findings/*.csv` (bulgu, hazırlık, kabul); `cross/ARGUS_ATHENA.md`, `cross/NEPTUNE_ATHENA.md`, `cross/ORION_ATHENA.md`, `cross/ORION_ATLAS.md`.
- **Bu turda başlatılan diğer çapraz denetimler** (HYDRA + NEPTUNE, ARGUS + HYDRA, ATLAS + HYDRA) bu metin yazılırken `cross/` altında yoktu ve kullanılmadı.
- **Yeni test:** Koşulmadı. Sayılar denetçi raporlarının kayıtlarıdır.
- **Kaynaklar:** Yalnız `17_BIBLIOGRAPHY.md` içindeki doğrulanmış kayıtlar (B01–B45) ve oradaki platform belgeleri kullanıldı. Yeni DOI eklenmedi.

### İncelenen SHA'lar

| Rol | SHA | Not |
|---|---|---|
| `main` | `44c663533402305c7f611c56434aad2d34491bf5` | Bütün raporların birincil tabanı |
| PR #37 `development/autonomy-core-p04` | `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` | HYDRA ve ATHENA pin'i; uzak uç `97fb922d` satır satır taranmadı |
| PR #36 `development/simulation-engine-p04` | `bb94d40caeb6d7ea8325bbf64940d77176e6023b` | NEPTUNE |
| PR #38 `development/environment-engine-p06` | `ba5f3f65a4e2b669a4fbbd0239f3ca01e28236b0` | NEPTUNE |
| Blue Horizon | pin `439a5b5152a110cc6767ee3f1caf8e8c30c697ab`; uçlar `1aed6b47`, `d1f5899f`, `cf6aa1f75f75c4b1785652db91f6ca3d3098726e` | ORION, ORION + ATHENA |
| P07 `development/system-integrity-p07` | `b34d100593a2a4426144cb5c77c9fac0241d3734` | ATLAS, ORION |

---

### Doğrudan yanıt

**Kısmen evet, ama alternatiflerin çoğu yeni algoritma değil, yerleşik yöntemlerin doğru yere bağlanmasıdır.** Denetçilerin ölçtüğü en ağır hatalar (simülasyon gerçeğinin karara sızması, hız şartı olmadan varış, bağımsız olmayan görev başarısı, iletilmeyen komutun kabul edilmesi) literatürdeki bir planlayıcı veya öğrenici ile kapanmaz. Bunlar sözleşme ve kabul kapısı hatalarıdır; çözümleri daha basit bir kuraldır.

Literatür ve yerleşik ekosistemler şu alanlarda daha basit veya daha güvenilir bir yol sunar:

1. **Durum kestirimi (ARGUS):** ölçüm kopyalayan CDSE yerine kovaryanslı, innovation denetimli bir kestirici. Depoda EKF zaten var; dış kütüphane şart değil.
2. **Fizik (NEPTUNE):** yeni motor yerine tek canlı bitki, standart deniz aracı denklemleri ve bağımsız bir simülatörle karşılaştırma.
3. **Öğrenme ve ikiz (ATHENA):** PINN, Neural ODE, JEPA veya RL yerine gri kutu parametrik kimliklendirme, tanımlanabilirlik kapısı ve gölge/geri alma.
4. **Gömülü (ATLAS):** alt seviye stabilizasyon ve failsafe için olgun otopilotlar referans; HydRust yerel güvenlik katmanı olarak kalabilir. Bu bir mimari karardır, hazır entegrasyon değildir.
5. **Filo (ORION):** yeni tahsis çözücüsü yerine mevcut tahsis yöntemleri; asıl eksik bağımsız başarı hakemi ve çok araçlı ürün yoludur.

PROMETHEUS raporunun ana yönü ("önce zinciri kapat, yeni öğrenici ekleme, ekosistemden yararlan") denetçi bulgularıyla uyumludur. Aşağıdaki çelişkiler öncelik, sıra ve hazırlık seviyesi üzerinedir.

---

### Alan bazında karşılaştırma

#### 1. HYDRA — otonomi, navigasyon ve kontrol

| | |
|---|---|
| **Mevcut yaklaşım** | `main`: `DirectGlobalPlanner` engeli görmeyen düz yol, `CorridorLocalPlanner`, `PlatformControlModule` PD/ileri besleme, `SafetyLimiter`. Karar sonrası host niyeti yeniden yazıyor (HYDRA-006). Varış hız şartı olmadan kabul ediliyor (HYDRA-002). PR #37 köşe tabanlı `ObstacleAwareGlobalPlanner` ve `ArrivalRule` ekliyor. |
| **Literatür / ekosistem alternatifi** | Yol takibi için Pure Pursuit veya Stanley; kinematik kısıtlı araç için Hybrid A*; dikey kanal için küçük MPC; hover için LQR. HYDRA bunları Bölüm 7 E'de kendisi değerlendirmiş ve çalıştırmamıştır. Alt seviye stabilizasyon için PX4 veya ArduPilot (PROMETHEUS P-R12). |
| **Neden daha iyi / değil** | HYDRA'nın ölçümüne göre PR #37 duvar açıklığını 0,228 m'den 1,064 m'ye çıkardı ve çıkmazda iptal etti. Ölçülen hataların kaynağı planlayıcı ailesi değil; görev silinince niyetin Idle olması, varış kuralı ve durum kaynağıdır. LQR, görev silinince Fz=0 sorununu çözmez; MPC, erken derinlik varışını düzeltmez. Bu yüzden daha gelişmiş bir denetleyici şu an daha güvenilir değildir. Daha basit ve güvenilir olan, tek karar zinciri, hız şartlı varış ve tamamlanma sonrası tutmadır. |
| **Doğrulama** | Önce HYDRA kabul maddeleri: \|z+2\| ≤ 0,25 m ve \|vz\| ≤ 0,50 m/s; ARAZİ tamamlandıktan 10 s sonra hız ≤ 0,35 m/s; EstimatedOnly oturumunda kestirim hedef dışındayken görev bitmemeli. Ancak bu kapılar geçtikten sonra aynı parkurda Pure Pursuit/Stanley veya Hybrid A* ile eşlenmiş karşılaştırma yapılmalı; ölçüt açıklık, süre ve yerleşme olmalı. |

#### 2. NEPTUNE — fizik ve simülasyon

| | |
|---|---|
| **Mevcut yaklaşım** | Canlı SIL bitkisi `VehicleState.IntegrateMarine`; yüzey ve kara her adımda düzleme kelepçeleniyor (NEPTUNE-005); Derun canlı adımında yerçekimi ve yüzdürme yok (NEPTUNE-002); aile 6-DoF kütüphane modelleri canlı adımda çalışmıyor (NEPTUNE-001). İkiz farklı kuvvet kullanıyor (NEPTUNE-006). |
| **Literatür / ekosistem alternatifi** | Deniz araçları için Fossen tipi 6-DoF hidrodinamik model (B03 bu model ailesinin kimliklendirmesini ele alır; B19 UUV Simulator Fossen denklemlerini kullanır, depo arşivlenmiş). Bağımsız karşılaştırma için Stonefish (B29), VRX/Gazebo (B30), uçuş için JSBSim, kara için Project Chrono (PROMETHEUS P-R08). |
| **Neden daha iyi / değil** | Standart model yerçekimi, yüzdürme, doğrultma momenti, ek kütle ve bağıl akıntıyı tanımlar; bugünkü canlı bitki bunların bir kısmını içermez. Ancak dış simülatörü canlı bitki yapmak entegrasyon ve lisans yükü getirir (Stonefish GPL-3.0). NEPTUNE'un önerdiği gibi mevcut integratöre hidrostatik ve bağıl akıntı eklemek daha basittir. Dış simülatör, doğruluk kaynağı değil karşılaştırma aracı olarak daha güvenilirdir. |
| **Doğrulama** | Önce analitik kabul: itkisiz Derun'da net hidrostatik kuvvet ve uç hız `F/D` mertebesinde; `v=U` ve itki 0 iken ivme yaklaşık 0; roll kilidi kalkınca açı kalıyor. Sonra aynı açık çevrim komutla Stonefish/VRX, JSBSim veya Chrono karşılaştırması; hız, dönüş ve enerji farkı raporlanır. Bu karşılaştırma gerçek araç doğrulaması diye yazılmaz. Katsayılar için kütle, hacim, bollard ölçümü gerekir (NEPTUNE-019). |

#### 3. ARGUS — sensör, kestirim, keşif ve kalibrasyon

| | |
|---|---|
| **Mevcut yaklaşım** | Canlı kestirici CDSE ölçüm kopyasıdır; GPS yoksa XY yer tutucu 0 kabul edilir (ARGUS-003). 9 durumlu `EkfStateEstimator` kütüphanede durur, Runtime örneklemez ve irtifa kusuru taşır (ARGUS-023). LiDAR karara girmez (ARGUS-004). Keşif ve kalibrasyon sınıfları host başlangıcında çağrılmaz (ARGUS-009). |
| **Literatür / ekosistem alternatifi** | Kalman tipi özyinelemeli kestirim (B01); yönelim için Lie grubu gösterimi (B43); görsel-ataletsel ön-entegrasyon (B23). ARGUS, PX4 EKF2, ArduPilot EKF3 ve ROS `robot_localization` paketini yeniden yazmadan incelenebilecek referans olarak anar. Öz-kalibrasyon için B10 ve B38. |
| **Neden daha iyi / değil** | Kovaryanslı kestirim, gözlenemeyen bileşeni belirsizlikle ayırır; yer tutucu sıfırın kabul edilmiş kestirim olmasını engelleyen doğal bir yol sunar. Ancak gözlenebilirlik kapısı ve durum kaynağı ayrımı düzelmeden daha iyi bir filtre, gerçeği okuyan planlama yolunu düzeltmez (HYDRA-001, ARGUS-001). Dış kestiriciyi almak yerine depodaki EKF'yi düzeltip bağlamak daha basittir. |
| **Doğrulama** | GPS kesintisinde XY "Unavailable" veya büyüyen kovaryans olarak yayımlanmalı, 0 olarak değil. NIS pencere ortalaması tutarlılık bandında kalmalı. Pozitif irtifa örneği reddedilmemeli. Montaj kolu ölçüme uygulanmalı (ARGUS-024). Aynı kayıtta CDSE ile EKF karşılaştırılmalı. |

#### 4. ATHENA — öğrenme, tahmin ve dijital ikiz

| | |
|---|---|
| **Mevcut yaklaşım** | Kural tabanlı karar; kapılı Predictive fizik rollout; çevrimdışı SysID (kısıtlı en küçük kareler, ridge, RLS); öğrenilmiş model yapılandırma ile ve varsayılan kapalı giriyor (ATHENA-008, PROMETHEUS-003). AC20'de 0/450 tamamlanma; v2 135'te Active görev enerjisi Fixed'den %1,63 fazla. |
| **Literatür / ekosistem alternatifi** | Gri kutu parametrik kimliklendirme (B03, B15, B27); kapalı çevrim yanlılığı için B04; tanımlanabilirlik için B41; belirsizlik için GP (B06) ancak doğrusal artık yetmezse; model sürümü ve unutma için B21, B31; güvenli öğrenme için B34, B39. PINN (B28, B33), Neural ODE (B26), V-JEPA 2 (B45) ve RL (B14) PROMETHEUS tarafından erken yatırım olarak işaretlenmiş. |
| **Neden daha iyi / değil** | Parametrik kimliklendirme az veriyle çalışır, tanımlanabilirlik denetimi yapılabilir ve geri alınabilir. Daha karmaşık öğreniciler bugünkü veri sözleşmesiyle (XA-003: arşivde gövde hızı yok) değerlendirilemez. İkiz için literatürdeki "ikiz ölçümle güncellenir" tanımı (B20, B24, B32), önce ikizin canlı bitkiyle aynı kuvveti kullanmasını gerektirir (NEPTUNE + ATHENA). |
| **Doğrulama** | Gözlem sözleşmesi kapandıktan sonra ATHENA'nın kampanya tasarımı: aile başına birincil uç nokta MissionCompleted, süre ve görev Wh; en az 10 tohum; öğrenme enerjisi dahil; başarısız koşular paydada. Aynı bitkide görev kaydı ile açık uyarımlı deneyden kestirilen parametreler karşılaştırılmalı (PROMETHEUS P-R04, B04). |

#### 5. ATLAS — gömülü sistem ve güvenilirlik

| | |
|---|---|
| **Mevcut yaklaşım** | `hydrust-core` `no_std` ve `thumbv7em` için derleniyor; adaptör yok (ATLAS-001). `hydrust-host` kira süresini kullanmıyor ve bağımsız watchdog tick'i yok (ATLAS-003). Gateway komutu `main`'de Runtime'a gitmiyor (ATLAS-002). 8 saatlik soak kanıtı yok (ATLAS-010). |
| **Literatür / ekosistem alternatifi** | Alt seviye kontrol, failsafe ve kart desteği için PX4 (BSD-3-Clause) veya ArduPilot (GPLv3). ATLAS'ın Hydrocard önerisi: Linux uygulama işlemcisi + ayrı güvenlik MCU'su; alternatif tek SBC + köprü MCU'su. |
| **Neden daha iyi / değil** | Olgun otopilotlar alt seviye döngü, failsafe ve donanım desteğini hazır getirir; HydRust'ı tam otopilota dönüştürmek küçük ekip için uzun bir yoldur. Ancak HydRust'ın korunması gereken kararları var: `no_std`, `unsafe` yasağı, yerel arm olmadan tahrik yok, sessiz fallback yok. Bu yüzden öneri değiştirme değil, sınır kararıdır: HydRust yerel güvenlik ve veto katmanı mı, tam otopilot mu. GPL kod kopyalanmamalı; kök lisans yok (PROMETHEUS-005). |
| **Doğrulama** | Yazılı mimari karar; bir hedef kart ve bir arayüz. Host'a bağımsız kira ve watchdog: komut kesilince çıkış tanımlı sürede nötrlenmeli (ATLAS Bölüm 8 madde 7). Beş aile için 8 saat aktif görev soak. MCU WCET ve bağlantı kaybında nötrleme süresi ancak gerçek ölçümle doğrulanır. |

#### 6. ORION — filo ve ürün entegrasyonu

| | |
|---|---|
| **Mevcut yaklaşım** | `main` ürün host'ları çoklu araç döngüsünü çalıştırmıyor (ORION-003); iki ayrı filo tahsis yığını var (ORION-020). Blue Horizon üç aracı ayrı süreçlerle koşturuyor; `MissionCompleted` bağımsız saha doğruluğuna bağlı değil (ORION-002). |
| **Literatür / ekosistem alternatifi** | Çok robotlu görev tahsisi taksonomisi (B05) ve taraması (B42); davranış hakemliği için MOOS-IvP (B09); işbirlikçi algı için B40. |
| **Neden daha iyi / değil** | PROMETHEUS'un önerdiği gibi yeni tahsis çözücüsü yazmak yerine problemin hangi tahsis sınıfına girdiğini B05 ile tanımlamak daha basittir. Fakat ORION'un P0 bulgusu tahsis kalitesi değil, başarı kapısının bağımsız olmamasıdır. Hiçbir tahsis algoritması bu kapıyı düzeltmez. Filo öğrenmesinin ortak görevi iyileştirdiği gösterilmemiştir (XO-001). |
| **Doğrulama** | `MissionCompleted` kapısına `Sites.Correct`, çarpışma ve süre penceresi bağlanmalı. Sonra ORION + ATHENA'nın önerdiği eşlenmiş tohumlu ablasyon, bağımsız saha tablosuyla puanlanmalı. 10 araç ölçeği ayrı ölçülmeli (OA-001..003). |

#### 7. PROMETHEUS — Self-Discovery

Self-Discovery parçaları sınıf ve test olarak var, üretim zincirine bağlı değil (PROMETHEUS-001, PROMETHEUS-002, ARGUS-009). Literatürde öz-modelleme (B07) ve hasara uyum (B17) öncülleri vardır; fikir yeni değildir. Daha güvenilir yol, ARGUS'un önerdiği aşamalı devreye almadır: salt okunur kimlik, montaj bağlama, pasif kalibrasyon, düşük güçlü aktüatör yönü, tanımlanabilirlik kapılı kimliklendirme, insan onayı. Doğrulama: Studio'da görünen cihaz ve parametre Runtime oturum kaydıyla aynı kimlikte olmalı; kasıtlı ölçek belirsizliğinde tek değer yayımlanmamalı.

---

### PROMETHEUS raporu ile diğer denetçiler arasındaki çelişkiler ve gerilimler

| No | PROMETHEUS | Diğer denetçi | Değerlendirme |
|---|---|---|---|
| Ç1 | Hazırlık: "kardeş denetimlerin aynı alt sistemler için verdiği seviyelerle uyumludur." Filo koordinasyonu R2. | ORION: filo `main` R3, Blue Horizon pini ve `d1f5899f` R4. ORION + ATHENA: filo koordinasyonu R4 kalabilir, filo öğrenmesi ve öngörülü ikize R4 verilmemeli. | Uyum iddiası filo için doğru değil. PROMETHEUS R2 araştırma açısından verilmiş; ürün hazırlığı değil. Filo satırı "araştırma tabanı" diye etiketlenmeli. |
| Ç2 | Dijital ikiz R4; gerekçe "Self-Discovery'nin kendi ikizini kurması üretimde kapalı değil." | ATHENA dijital ikiz R4. NEPTUNE canlı fizik bitkisi R3. | Seviye aynı, gerekçe cümlesi olumsuzluk hatası taşıyor gibi okunuyor ("kapalı değil" yerine "kapalı" veya "bağlı değil" olmalı). NEPTUNE + ATHENA ikizin canlı bitkiden farklı kuvvet kullandığını gösterdi; R4 yalnız entegre yol anlamında okunmalı. |
| Ç3 | PROMETHEUS-001 ve PROMETHEUS-002 P2: devreye alma sınıfları ve Gateway deposu bağlı değil. | ARGUS-009 P1: pasif keşif ve kalibrasyon host başlangıcında çağrılmıyor. | Aynı boşluk farklı önemde. Self-Discovery bugün ürün iddiası taşımadığı için P2 savunulabilir; birleştirmede tek kayıt ve tek önem seçilmeli. |
| Ç4 | 90 gün sırası: lisans, diğer denetimlerin komut/kimlik/CI boşlukları, Mavera görev tabanı, devreye alma bağlama, kimliklendirme deneyi. | HYDRA 90 gün: derinlik varışı, ARAZİ durması, EstimatedOnly, gözlenebilirlik varsayılanı, engel kabulü. ARGUS: PR #37 durum yalıtımı, SilSession varışı, gözlenebilirlik kapısı. | Doğrudan çelişki yok; PROMETHEUS görev tabanını HYDRA ve ARGUS kapılarına açıkça bağlamıyor. Görev tabanı, varış kuralı ve durum yalıtımı düzelmeden dondurulursa hatalı tamamlanmalar tabana girer. |
| Ç5 | P-R09 "bazı aileler görevi tamamlamıyor"; yayın tablosu "önceki 450 koşuda 0 tamamlanma". | ATHENA: AC20 0/450, v2 135'te 135/135 tamamlanma, eski 135'te 69/135. HYDRA: Mavera yerleşiyor; ARAZİ, Demirağ ve Derun derinlik sorunlu. | Kampanyalar ayrılmadan "tamamlamıyor" denemez. v2 kaydında tamamlanma tavan; sorun erken veya hızlı tamamlanma ve öğrenmenin faydası. PROMETHEUS ifadesi kampanya adıyla sınırlanmalı. |
| Ç6 | P-R08 ve PROMETHEUS-008: bağımsız fizik karşılaştırması için Stonefish, VRX, JSBSim, Chrono. | NEPTUNE Bölüm 20 madde 22: o projelerin güncel kodu indirilmedi; önce kendi canlı bitki analitik testle kilitlenmeli. NEPTUNE Bölüm 21: ayrıntılı kütüphane modelleri canlı yol onları çalıştırmıyorken bakım yükü. | Çelişki değil, sıra farkı. Dış karşılaştırma, canlı bitki ile kütüphane ve ikiz aynı kuvveti kullanmadan yapılırsa farkın kaynağı ayrılamaz. Karşılaştırma NEPTUNE'un tekilleştirme adımlarından sonra gelmeli. |
| Ç7 | P-R12: PX4 veya ArduPilot alt seviye için aday; Hydrocard öncesi karar. | ATLAS: Hydrocard için Linux işlemci + güvenlik MCU'su; HydRust çekirdeği MCU adayı. HYDRA: dış planlayıcı ölçülen hataların ilk çözümü değil. | Uyumlu, fakat PROMETHEUS alt seviye otopilotun HYDRA'nın görev ve varış hatalarını çözmeyeceğini açıkça yazmıyor. Otopilot yalnız alt seviye stabilizasyon ve failsafe içindir. |
| Ç8 | PROMETHEUS-005 P2: kök lisans yok. | Diğer denetçiler lisansı bulgu olarak yazmamış. | Çelişki yok; PROMETHEUS'a özgü bulgu. Dış ekosistem kullanımı için önkoşul olarak kalmalı. |
| Ç9 | Yol haritası "çok araç, tek araç kanıtından sonra" (24 ay). | ORION: Blue Horizon pininde üç süreçli ortak görev tek tohumda tamamlandı; başarı kapısı bağımsız değil. | Zamanlama farkı. Filo SIL çalışması araştırma yol haritasında görünmüyor; filo kabulü bağımsız hakeme bağlanmadan araştırma sonucu sayılmamalı. |

PROMETHEUS ile denetçiler arasında olgusal bir kod çelişkisi bulunmadı. Farklar önem, hazırlık seviyesi ve sıra üzerinedir.

---

### Yeni bulgular

Ayrıntı `cross/PROMETHEUS_ALL.csv` içindedir.

| ID | Önem | Başlık |
|---|---|---|
| PA-001 | P3 | PROMETHEUS filo hazırlığı R2, ORION R3/R4 ile uyumlu değil |
| PA-002 | P3 | PROMETHEUS dijital ikiz R4 gerekçesi olumsuzluk hatası taşıyor ve ikiz–bitki farkını yansıtmıyor |
| PA-003 | P3 | Devreye alma zinciri boşluğu PROMETHEUS'ta P2, ARGUS'ta P1 |
| PA-004 | P2 | PROMETHEUS Mavera görev tabanı, HYDRA ve ARGUS'un varış ve durum yalıtımı kapılarına bağlanmamış |
| PA-005 | P3 | PROMETHEUS "bazı aileler görevi tamamlamıyor" ifadesi kampanyaları ayırmıyor |
| PA-006 | P3 | Bağımsız fizik karşılaştırması, canlı bitki tekilleştirilmeden yapılırsa farkın kaynağı ayrılamaz |

---

### Önerilen sıra

1. Sözleşme hataları: durum yalıtımı, varış kuralı, bağımsız görev başarısı, komut iletimi. Bunlar literatür alternatifi gerektirmez.
2. Tek kestirici seçimi ve gözlem sözleşmesi (ARGUS, XA-001..007).
3. Canlı bitkinin tekilleştirilmesi ve ikizle eşitlenmesi (NEPTUNE, NEPTUNE + ATHENA).
4. Lisans kararı; sonra dış ekosistemlerin yalnız karşılaştırma veya alt seviye katman olarak değerlendirilmesi.
5. Mavera görev tabanı ve tek gri kutu kimliklendirme deneyi, öğrenme enerjisi dahil.
6. Filo öğrenmesi ve çok araç ölçeği, tek araç faydası ve bağımsız filo hakemi sonrasında.

### Sınırlar

- Bu çapraz denetim kodu yeniden okumadı ve test koşmadı; hükümler denetçi raporlarına ve mevcut çapraz denetimlere dayanır.
- Kaynakçadaki kayıtların çoğu yalnız bibliyografik olarak doğrulanmıştır; yöntem notları tam metinle ayrıca kontrol edilmelidir.
- PROMETHEUS raporunu da koordinatör yazdığı için bu karşılaştırma bağımsız değildir.
- Blue Horizon `cf6aa1f7` sonrası uçlar bu metinde incelenmedi.
