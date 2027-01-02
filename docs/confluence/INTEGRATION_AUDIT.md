# Entegrasyon denetimi

Sürüm `e924d630`. Yetenek satırları için [CURRENT_CAPABILITY_MATRIX.md](CURRENT_CAPABILITY_MATRIX.md).

## Bir görev gerçekte hangi yoldan geçiyor

1. `Hydronom.FleetSim run` senaryoyu okur, `SharedMarineWorld` ve `FleetChannel` kurar.
2. Araç başına bir `Hydronom.Runtime --fleet-node` süreci ve onun altında bir `hydrust-host` süreci başlar.
3. Her 50 ms'de FleetSim her Runtime'a bir `FleetNodeStepV1` yollar: akıntı, dış kuvvet, zemin, sensör dönüşleri, gelen paketler, arızalar.
4. Runtime kendi sensör modellerini, kestirimini, kararını, güdümünü, HydRust tahsisini ve gövde fiziğini bir adım ilerletir; gerçek konumunu yalnız simülatöre raporlar.
5. Yer istasyonu (`CooperativeOperation`) yalnız kanaldan gelen mesajları görür.
6. Bağımsız hakem (`MissionEvaluator`) kaydı görevden sonra gerçekle karşılaştırır.

Studio, FleetSim'i alt süreç olarak başlatır veya kaydı oynatır. Gateway, Runtime telemetrisini taşır.

## Bulgular

| No | Bulgu | Kanıt | Karar |
|---|---|---|---|
| IA-01 | P13 ve P13.3'ün algı, izleme, coğrafi haberleşme ve GNSS'siz konumlama sınıfları yalnız kütüphanede ve testlerde yaşıyor | Tür izlemesi: `src` içinde hiçbir kullanıcı yok; `StateEstimatorRunner` süzgeci seçenek olarak biliyor, filo açmıyor | P12 havzası `IWorldGeometryQuery` sözleşmesini gerçek dünya olarak uygular; GNSS ve LiDAR yolu bu sözleşmeden beslenir. Kalanı "entegre değil" diye yazılır |
| IA-02 | Üç kanal modeli var: `FleetChannel` (çalışan), `RealisticFleetLinkChannel`, `GeographicFleetLinkChannel` | Aynı | Tek otorite `FleetChannel`. Dağın kestiği görüş hattı ona eklenir |
| IA-03 | İki ortak nesne belleği var: `ObservationStore` (çalışan), `MultiVehicleObjectTracker` | Aynı | Tek otorite `ObservationStore`; aynı kaynağı iki kez saymama kuralı onda zaten var |
| IA-04 | Simülatördeki gövde, tahmin eden ikiz ve doğrulama laboratuvarı ayrı denklemler kullanıyordu | 13 açık kusur | P12-02: tek gövde modeli. Bedeli: ikiz ile gövde artık aynı yapıyı paylaşıyor, uyumları gerçeğe kanıt değildir |
| IA-05 | Kara aracı filoda `surface_water` alanı alırdı | `Program.FleetNode.cs`, `AbilityOf` | Alan, gövdenin fiziksel yeteneğinden türetilir |
| IA-06 | Filo zarfları imzasız; `FleetMessageSecurityService` kullanılmıyor | Tür izlemesi | SIL içinde kabul edilir, sahaya çıkış engeli olarak yazılır |
| IA-07 | Studio'nun donanım bağdaştırıcısı (`HardwareTelemetryClientAdapter`) hiçbir ekrana bağlı değil | Aynı | Donanım hazırlık raporunda belirtilir |
| IA-08 | Yer istasyonu kıyıda görülen her adayı haritaya bakıp "yanlış" sayıyor | `CooperativeOperation` | Kara görevleri için kural alan bilgisine bağlanır; deniz görevlerinde davranış değişmez |

## Tekrar koşularak doğrulananlar (P12 başlangıcı)

Referans sonuçlar (birleştirmeyi yapan ekipten): .NET 1064 başarılı, 3 uzun test atlandı; HydRust 43; duman 32; Resilience Lab 98; Intelligence Lab 53; Self-Modeling 12; Autonomy Benchmark 14; Fleet Acceptance 28; Web Ops 2. P12 dalındaki güncel sonuçlar [P12_CURRENT_STATE.json](P12_CURRENT_STATE.json) dosyasındadır.
