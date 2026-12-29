# Operation Blue Horizon: ilerleme

Bu dosya, işe kaldığı yerden devam edecek kişi içindir. Dal: `development/operation-blue-horizon`.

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
| `campaign-3` | `5ca148f1` (son) | 42 tamamlandı, 31 kısmen, 2 süre doldu; temas yok; 9 yanlış bildirim yakalandı |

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

Teslim klasörü `%USERPROFILE%\Hydronom-Blue-Horizon` olacak: uygulama, senaryolar, görüntüler, filmler, kayıtlar, grafikler, raporlar ve `EVIDENCE_MANIFEST.json`. Büyük dosyalar depoya konmaz. Rapor ve grafik üreten programlar `06_Experiments\tools` altındadır.

PR: https://github.com/TunahanDso/Hydronom/pull/40 (merge yapılmadı).

## Duraklatma noktası: 29.12.2026 akşamı

Bilgisayar kapatılacağı için iş kontrollü durduruldu.

| İş | Durum |
|---|---|
| Kampanya 1, 2, 3 (30 + 75 + 75 koşu) ve öğrenme deneyi (7 koşu) | Bitti, kayıtlar diskte; yeniden uçurulmaz |
| Filmler için 20 Hz kayıtları (5 koşu) | Bitti |
| Ekran görüntüleri (56) | Çekildi; arıza koşullarının adını gösteren düzeltmeden önce, yeniden çekilecek |
| Grafikler (33) | Çizildi; gerçek zamanlı görevin iki grafiği (25 ve 26) eksik |
| Filmler 02–10 | **Hiçbiri tamam değil.** Çekim yarıda durduruldu, `.partial.mp4` dosyaları sayılmaz |
| Film 01: gerçek zamanlı tam görev ve bilgisayar yükü ölçümü | **Yapılmadı**, yalnız bir dakikalık kurulum denemesi var |
| Paket (`01_Application`, `07eed6d0`) | Derlendi, **henüz denenmedi**; masaüstü kısayolu yok |
| Mühendislik raporu | Son kampanyayla taslak üretildi; test ve canlı görev bölümleri boş |
| Etkileşimli rapor, PDF, kabul matrisi, `EVIDENCE_MANIFEST.json` | Üreticileri hazır, son hâlleri üretilmedi |
| Bütün regresyonlar | **Son kodla topluca çalıştırılmadı.** Son değişiklikten sonra yalnız Studio testleri (173) geçti |
| PR 40 | Taslak; CI sonucu beklenmedi |

Kanıt klasörü şimdilik `%USERPROFILE%\Hydronom-Blue-Horizon-Evidence` adındadır; teslimde adı değişecek. Yalnız eksikleri çalıştıran komutlar oradaki `06_Experiments\resume\DEVAM.md` dosyasındadır. Filmler için:

```powershell
& "C:\Program Files\Git\bin\bash.exe" -lc "~/Hydronom-Blue-Horizon-Evidence/06_Experiments/resume/films.sh"
```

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

Resilience Lab'da 1, Intelligence Lab'da 1 test bu bilgisayarda kalıyor, CI'da geçiyor. İkisi de başka ajanların alanıdır ve değiştirilmedi.

## Sıradaki adımlar

1. Derun'a sıradaki görevi önceden vermek. Bozuk iletişimde görev süresinin üçte birini emir bekleyerek geçiriyor.
2. Zayıf işaretler için hava taramasını ikinci bir açıyla tekrarlamak; hiç görülmeyen bölgeler dokuz koşuyu bozdu.
3. Koordinatör kaybı deneyi ve Web Ops filo sayfası.

Açık teknik konuların tamamı [boşluk listesindedir](GAP_AUDIT.md).
