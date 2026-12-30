# Operation Blue Horizon: ilerleme

Bu dosya, işe kaldığı yerden devam edecek kişi içindir. Dal: `development/operation-blue-horizon`.

> **Düzeltme, 30 Aralık 2026.** Bu sayfadaki `campaign-3` sayıları değerlendiricinin 1. sürümünündür ve fazla iyidir. 1. sürüm, konumunu yitiren uçağın
> yere düşmesini çarpma saymıyordu. 2. sürüm aynı kayıtlara **30 tamamlandı, 28 kısmen, 15 çarpışma, 2 süre doldu** diyor; yanlış "tamamlandı" bildirimi
> 9 değil 18. On beş çarpışmanın hepsi sensör arızası grubundadır, yani o grubun sonucu 12/15 değil **0/15**. "Temas yok" ifadesi de bu yüzden yanlıştır.
> Eski kayıtlar ve eski sonuçlar silinmedi. Neden ve düzeltmeler: [P08-RESULTS.md](P08-RESULTS.md).

## Tamamlanan paketler

| Paket | Ne var | Commit |
|---|---|---|
| CA-01 ortak dünya, CA-04 haberleşme | `src/Hydronom.Simulation/Fleet` | `0fab2c3a` |
| CA-02 üç Runtime + üç HydRust | `src/Hydronom.FleetSim`, `--fleet-node` kipi | `5b321906`, `439a5b51` |
| CA-03 koordinasyon | `CooperativeOperation`, `MissionAllocator` | `ecfa30bb` |
| CA-05…CA-08 sensör, kaçınma, enerji | `FleetVehicleAgent`, `Program.FleetNode` | `1aed6b47`, `cf6aa1f7`, `f6a4bd1a` |
| CA-09 ikiz, CA-10 öğrenme | OFF/SHADOW/PREDICTIVE, Fixed/Passive/Active | `cf6aa1f7`, `d1f5899f` |
| P0 bağımsız değerlendirme | `src/Hydronom.FleetSim/Evaluation` | `813b32ee` |
| CA-11 Studio | operasyon ekranı, canlı koşu, film | `a211c272`, `b8767e7c` |
| Paket ve PowerShell araçları | `scripts/package-studio.ps1`, `scripts/blue-horizon` | `cbeea9b9` |
| Gateway | `/api/v1/fleet`, `fleet.state` | `f0996018` |

## Kampanyalar

Tam kampanya 75 koşudur: 5 koşul grubu × 5 tohum × 3 ikiz kipi. Hiçbir kayıt silinmedi. Sonuçlar bağımsız değerlendiricinindir.

| Kampanya | Kod | Sonuç |
|---|---|---|
| `campaign` | P0 öncesi (`cf6aa1f7`) | 30 koşuda durduruldu: 2 tamamlandı, 23 kısmen, 5 çarpışma |
| `campaign-2` | `f6a4bd1a` | 42 tamamlandı, 33 kısmen; temas yok; 11 yanlış "tamamlandı" bildirimi yakalandı |
| `campaign-3` | `5ca148f1` | 42 tamamlandı, 31 kısmen, 2 süre doldu; temas yok; 9 yanlış bildirim yakalandı |
| 4 | `434d360f` | 46 tamamlandı, 25 kısmen, 4 çarpışma, 0 süre doldu; 4 yanlış "tamamlandı". Ayrıntı: `P08-RESULTS.md` |

| `campaign-3` | OFF | SHADOW | PREDICTIVE |
|---|---|---|---|
| Nominal | 5/5 | 5/5 | 5/5 |
| Zor çevre | 5/5 | 5/5 | 5/5 |
| Bozuk iletişim | 0/5 | 0/5 | 0/5 |
| Sensör arızası | 4/5 | 4/5 | 4/5 |
| Enerji ve aktüatör | 0/5 | 0/5 | 0/5 |

- İkiz hiçbir görevin sonucunu değiştirmedi. Enerji arızasında PREDICTIVE yedeği korudu (0/5 ihlal, OFF 3/5) ama biraz daha az bölge bitirdi.
- Öğrenme fayda sağlamadı: Passive uçuşlardan çıkan dokuz adayın hiçbiri kabul edilmedi, Active bu yüzden Fixed ile aynı uçtu.
- `campaign-3` programları commit'ten birkaç dakika önce aynı kaynaktan derlendi; kayıtlarda `82554f89` damgası var. Aynı kod olduğu bayt karşılaştırmasıyla gösterildi.
- Aynı tohum aynı uçuşu verir: 20 Hz ile yeniden uçurulan `nominal-s1-predictive` kampanya kaydıyla birebir eşittir.

## Kanıt

Teslim klasörü `%USERPROFILE%\Hydronom-Blue-Horizon`: uygulama, senaryolar, görüntüler, filmler, kayıtlar, grafikler, raporlar ve `EVIDENCE_MANIFEST.json`. Büyük dosyalar depoya konmaz. Rapor ve grafik üreten programlar `06_Experiments\tools` altındadır.

PR: https://github.com/TunahanDso/Hydronom/pull/40 (merge yapılmadı).

## Gerçek zamanlı tam görev

`20261230-022625-s1-predictiveadvisory`: Studio, film kaydı, Gateway, üç Runtime ve üç `hydrust-host` birlikte, 1 kat hızda, 54,1 dakika. Görev tamamlandı. Uçuş, aynı tohumun hızlandırılmış kampanya uçuşuyla birebir aynıdır (861 olay, 6.489 ortak an). Film yazılırken Studio ortanca 16 FPS çizdi; bellek sabit kaldı.

## Kampanyadan sonraki kod değişiklikleri

| Commit | Ne | Kampanyaya etkisi |
|---|---|---|
| `76eb5d69` | Benzetimdeki itki bekçisi benzetim saatine bakar. Duvar saati yüzünden bir CI işi kalmıştı | Yok: iki koşu yeniden uçuruldu, bütün uçuş değerleri aynı |
| `bb31e581` | Studio geçersiz çekim planında çökmez, hata koduyla kapanır | Yok |
| `5d23d8cc` | Biten kayıt, virüs tarayıcı dosyayı açık tutsa da kaybolmaz | Yok |

## Yeniden başlatma

```powershell
dotnet build src\Hydronom.FleetSim -c Release
```

```powershell
powershell -ExecutionPolicy Bypass -File scripts\blue-horizon\Start-BlueHorizon.ps1
```

```powershell
powershell -ExecutionPolicy Bypass -File scripts\blue-horizon\Run-BlueHorizonCampaign.ps1
```

## Bilinen test durumu

Çözümün bütün .NET testleri, Rust testleri, duman programları, Gateway sözleşmesi ve Web Ops geçiyor. Resilience Lab'da 1, Intelligence Lab'da 1 test bu bilgisayarda kalıyor, CI'da geçiyor. İkisi de başka ajanların alanıdır ve değiştirilmedi.

## Sıradaki adımlar

1. Derun'a sıradaki görevi önceden vermek. Bozuk iletişimde görev süresinin üçte birini emir bekleyerek geçiriyor.
2. Zayıf işaretler için hava taramasını ikinci bir açıyla tekrarlamak; hiç görülmeyen bölgeler dokuz koşuyu bozdu.
3. Koordinatör kaybı deneyi ve Web Ops filo sayfası.

Açık teknik konuların tamamı [boşluk listesindedir](GAP_AUDIT.md).
