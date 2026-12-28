<div align="center">

# HYDRONOM

**Platform bağımsız sivil otonomi, simülasyon ve operasyon altyapısı**

*One autonomy architecture. Many platforms. Evidence before capability.*

[![.NET and Web](https://github.com/TunahanDso/Hydronom/actions/workflows/foundation.yml/badge.svg?branch=main)](https://github.com/TunahanDso/Hydronom/actions/workflows/foundation.yml)
[![HydRust](https://github.com/TunahanDso/Hydronom/actions/workflows/hydrust-contracts.yml/badge.svg?branch=main)](https://github.com/TunahanDso/Hydronom/actions/workflows/hydrust-contracts.yml)
[![SIL rendering](https://github.com/TunahanDso/Hydronom/actions/workflows/sil-render.yml/badge.svg?branch=main)](https://github.com/TunahanDso/Hydronom/actions/workflows/sil-render.yml)

**[Mimari](#mimari) · [Araç aileleri](#araç-aileleri) · [Çalıştırma](#çalıştırma) · [Kabul durumu](#mevcut-durum) · [Yol haritası](#yol-haritası) · [English](#english-overview)**

</div>

---

## Proje vizyonu

Hydronom, farklı araç tipleri için ortak bir otonomi çekirdeği geliştiren bağımsız bir sivil Ar-Ge ekosistemidir. Algılama, sensör füzyonu, dünya modeli, görev planlama, bilişsel karar, hareket hedefleri, dijital ikiz ve operasyon yönetimi aynı sürümlü sözleşmeler üzerinde birleşir. Araç değiştikçe fizik, sensörler, kısıtlar ve hareket kabiliyetleri profil üzerinden tanımlanır.

Geliştirme .NET 8 ve Rust ile yürütülür. Studio masaüstü deneyimi Avalonia üzerine kuruludur. Web Ops tarayıcıdan gözlem için ayrı bir uygulama olarak korunur. Fiziksel donanımın yerel yürütme ve emniyet sorumluluğu HydRust'a aittir.

> **V2.1 geliştirme sürümü · `main`** — Yazılım kabulü açık. Fiziksel araç, firmware, HIL ve saha hazır olma beyanı yoktur.

## Mimari

```mermaid
flowchart TB
    subgraph Ops["Operasyon"]
        Studio["Studio · .NET / Avalonia"]
        Web["Web Ops"]
    end
    Gateway["Gateway · gözlem ve API"]
    Runtime["Runtime · üst seviye otonomi"]
    Core["Core · algı, kestirim, görev ve karar"]
    AI["AI · bilişsel uzmanlar"]
    Sim["Simulation · fizik ve SIL"]
    Twin["Active Digital Twin"]
    Data["Data · kayıt ve replay"]
    Viz["Rust / wgpu · 3B ve video"]
    Link["HydroLink · sürümlü sözleşmeler"]
    Rust["HydRust · yerel gözetim ve kontrol"]
    IO["Fiziksel sensör ve aktüatörler"]
    Studio --> Gateway
    Web --> Gateway
    Gateway --- Runtime
    Runtime --- Core
    Runtime --- AI
    Runtime --- Sim
    Runtime --- Twin
    Runtime --> Data
    Studio --> Viz
    Studio -->|"Yerel SIL"| Runtime
    Runtime -.-> Link
    Link -.-> Rust
    Rust -.-> IO
```

Kesikli çizgiler, ayrı donanım kabulü gerektiren hedef yürütme sınırını gösterir. Diyagram bileşenlerin sorumluluğunu özetler. Her bağlantının tüm üretim senaryolarında doğrulandığı anlamına gelmez.

| Bileşen | Sorumluluk | Kaynak |
|---|---|---|
| Hydronom Core ve Runtime | Ortak otonomi, durum, görev, güvenlik politikası ve hareket isteği | [Core](src/Hydronom.Core) · [Runtime](src/Hydronom.Runtime) |
| Hydronom Simulation | 6-DoF fizik, araç dinamikleri, bozucu etkiler ve SIL | [Simulation](src/Hydronom.Simulation) |
| Hydronom AI / Active Digital Twin | Tahmin, seçilebilir karar desteği, Shadow ve Predictive deneyleri | [AI](src/Hydronom.AI) · [Bilişsel mimari](docs/architecture/COGNITION.md) |
| HydroLink | Sürümlü komut, ölçüm, telemetri, oturum ve taşıma sözleşmeleri | [Contracts](src/Hydronom.Contracts) |
| HydRust | Rust gömülü çekirdek, yerel güvenlik ve hedef donanım adaptörleri | [HydRust](hydrust) |
| Studio | Araç profili, yerel SIL rota çalıştırma, telemetri, 3B viewport ve replay | [Studio](src/Hydronom.Studio) · [Client](src/Hydronom.Studio.Client) |
| Visualization | Rust / wgpu render, C-ABI ve izole video worker | [Visualization](visualization) |
| Gateway ve Web Ops | Gözlem, API, operatör arayüzü ve filo hedefleri | [Gateway](src/HydronomOps.Gateway) · [Web](hydronom-ops/apps/hydronom-web) |
| Hydronom Data | Deney arşivi, replay ve karşılaştırma | [Data](src/Hydronom.Data) |

[Mimari ayrıntılar](ARCHITECTURE.md) · [Filo ve yer istasyonu tasarımı](docs/architecture/fleet-ground-station-architecture.md) · [Mimari karar kayıtları](docs/architecture/adr)

## Araç aileleri

| Referans araç | Aile | Yazılım deney kapsamı |
|---|---|---|
| Mavera | USV | Su üstü seyir, gövde ve itki modeli |
| Derun | UUV | Sualtı hareketi, yüzebilirlik ve gözlenebilirlik |
| ARAZİ | UGV | Tekerlek, direksiyon ve arazi etkileri |
| Demirağ | VTOL | Uçuş kipleri ve nominal hareket modeli |
| Yelkin | Otonom yelkenli | Rüzgâr, yelken, dümen ve enerji kısıtları |

Beş aile, yerel Predictive SIL karşılaştırmasında değerlendirilmiştir. Model katsayılarının gerçek araçtan kalibrasyonu, aileye özgü bütün görevlerin uçtan uca kabulü ve fiziksel işletim ayrı değerlendirmelerdir. [Araç profilleri](src/Hydronom.Runtime/Vehicles/Profiles).

## Mevcut durum

28 Aralık 2026 tarihli [R3–R7 kabul denetimi](docs/architecture/roadmap-v2/R3_R7_AUDIT.md) temel alınır.

| Alan | Doğrulanmış davranış ve açık sınır |
|---|---|
| Çekirdek | .NET Release derlemesi, sözleşme ve regresyon testleri |
| Studio / SIL | Yerel Mavera rotası ayrı Runtime sürecinde başlatılabiliyor. Canlı viewport, duraklatma, tek adım ve kayıt açma denendi |
| Rust görselleştirme | Gerçek wgpu çizimi ve 150 farklı 960×540 kareden 30 FPS MP4. FFmpeg kodlama ve bağımsız GStreamer/OpenH264 çözümleme doğrulandı |
| Active Digital Twin | Beş ailede izole Runtime OFF, Shadow ve Predictive enerji karşılaştırması. Shadow kararları değiştirmedi, düşük enerji koşulunda Predictive karar ve sonraki hareket farklılığı gözlendi |
| Performans | 100.000 tick hızlandırılmış deney ve süreli yük ölçümleri mevcut. Yükte 50 ms eşiği aşıldığından dayanıklılık kabulü açık |
| Ürün entegrasyonu | AI, filo, SDK, CLI, gelişmiş fizik ve tam Studio/Web Ops için açık veya kısmi kartlar bulunuyor |
| Donanım | HydRust gerçek hedef adaptörleri ve fiziksel saha kabulü ayrı çalışma gerektirir |

Render kanıtı Mesa yazılım adaptörü ile elde edildi. Fiziksel ekran kartı performansı ve fotogerçekçi deniz, arazi, atmosfer veya CAD görünümü henüz onaylanmadı. Ayrıntılı [SIL ölçümleri ve tekrar üretim talimatı](docs/architecture/roadmap-v2/SIL_MEASUREMENTS.md).

## Çalıştırma

### Gereksinimler

- .NET 8 SDK, Rust stable ve Cargo.
- PowerShell 7, depo ve smoke testleri için.
- Studio için Windows/Linux desteklenen grafik oturumu ve wgpu uyumlu grafik adaptörü.
- MP4 için FFmpeg (libx264 önerilir; PNG kareler onsuz da çıkar), Linux bağımsız video doğrulaması için GStreamer/OpenH264.
- Web Ops için Node.js 22 ve npm.

### Studio ve yerel simülasyon (SIL)

Komutları depo kökünde çalıştırın.

```sh
dotnet build Hydronom.sln -c Release -warnaserror
dotnet build src/Hydronom.Studio -c Release -p:BuildViz=true
dotnet run --project src/Hydronom.Studio -c Release --no-build
```

1. **Başlangıç** sekmesinde MAVERA örneğini, bir örnek projeyi veya başka bir aracı açın.
2. Görevi ve dünyayı **Görev** panelinde ya da **Dünyayı düzenle** ile 3B görünümde kurun.
3. **F5** başlatır, **F6** duraklatır, **F10** tek adım ilerletir, **Shift+F5** durdurur.
4. Biten her çalışma kaydedilir. Kaydı yeniden oynatın veya CSV, PNG ya da MP4 olarak dışa aktarın.

Kurulum gerektirmeyen Windows x64 paketi için `./scripts/package-studio.ps1 -Zip` çalıştırın. Hangi araç ailesinin görevini gerçekten tamamladığı [Studio belgesinde](src/Hydronom.Studio/README.md#what-each-vehicle-family-can-do) yazılıdır.

Bu akış izole simülasyon içindir. Fiziksel çıkış kullanmaz. [Studio ve replay ayrıntıları](docs/architecture/roadmap-v2/R3_R7_AUDIT.md#doğrulanabilir-girişler).

### Gateway ve Web Ops

Gateway'i yerelde başlatın.

```sh
dotnet run --project src/HydronomOps.Gateway -- --urls http://127.0.0.1:5186
```

Studio'da **Overview / Ops → Monitor** ile yerel Gateway'i izleyin. Runtime bağlı değilse bunu arayüzde kontrol edin. Web arayüzünü ayrı terminalde başlatın.

```sh
cd hydronom-ops/apps/hydronom-web
npm ci
npm run dev
```

Operasyon erişimini güvenilmeyen ağa açmayın. Tam operatör komut zinciri ve fiziksel yürütme kabulü açık kalır.

### Testler

Komutları depo kökünde çalıştırın.

```sh
dotnet restore Hydronom.sln
pwsh -File scripts/verify-local.ps1 -Mode Full -IncludeRust
cargo test --locked --manifest-path visualization/Cargo.toml
dotnet test tests/Hydronom.Autonomy.AcceptanceTests -c Release --filter Adt08_RuntimeEnergyCounterfactual
```

Linux'ta bağımsız render ve decoder kontrolü için yukarıdaki Release derlemelerinden sonra çalıştırın.

```sh
bash scripts/check-sil-video.sh
```

CI, Windows ve Ubuntu .NET, Web derleme, HydRust sözleşmeleri ve Linux SIL render işlerini çalıştırır. Süreli yük deneyleri ayrıca seçilir. [GitHub Actions](https://github.com/TunahanDso/Hydronom/actions).

## Yol haritası

**V2.1 · 168 görev · 7 yazılım teslimi · 5 araç ailesi**

| Kabul envanteri | Görev |
|---|---:|
| Önceki kayıtlar (son denetimde yeniden onaylanmadı) | 54 |
| R3–R7 yeniden açılan yazılım kartları | 109 |
| Ayrı fiziksel kabul kartları X01–X05 | 5 |
| **Toplam** | **168** |

- [V2.2 · Otonom devreye alma ve model öğrenme](docs/architecture/roadmap-v2/AUTONOMOUS_COMMISSIONING.md) · 192 görev içinde 24 yeni plan kartı
- [Ana yol haritası ve geliştirme talimatları](docs/architecture/roadmap-v2/HYDRONOM_MASTER_V2.md)
- [Makine tarafından okunabilir görevler](docs/architecture/roadmap-v2/HYDRONOM_TASKS_V2.json) · [HTML rehberi](docs/architecture/roadmap-v2/HYDRONOM_MASTER_V2.html)
- [R3–R7 görev bazında açık kanıtlar](docs/architecture/roadmap-v2/R3_R7_AUDIT.md) · [Sürüm kabul kararı](docs/architecture/roadmap-v2/HYDRONOM_SOFTWARE_RELEASE_ACCEPTANCE_V2_1.md)
- [M00–M09 tarihsel kabul kapıları](docs/architecture/MILESTONE_ACCEPTANCE_M00_M09.md) · [C01–C10 bilişsel kabul kapıları](docs/architecture/COGNITION.md)

Her yeni çalışma `origin/main` ile hizalanır. Görev kimlikleri, test kriterleri, bağımlılıklar ve geçmiş kanıtlar korunur. Kabul, kullanıcı tarafından çalıştırılabilir davranış ve ilgili testle gösterilir.

## Mühendislik arşivi

- [Geliştirme kayıtları](archive/development/INDEX.md) · [Tarihsel kaynaklar](archive/legacy)
- [Hydronom: Bir otonom araç nasıl karar verir? (PDF)](docs/architecture/Hydronom-Makale.pdf) · [Bilişsel mimari makalesi (PDF)](docs/architecture/Hydronom.pdf)
- [Katkı kuralları](CONTRIBUTING.md) · [Güvenlik politikası](SECURITY.md)

Hydronom bağımsız bir sivil araştırma projesidir. Kaynağın görünür olması tek başına ticari kullanım veya katkı izni anlamına gelmez.

## English overview

Hydronom is an independent, platform-neutral civilian autonomy ecosystem. .NET owns high-level autonomy, simulation, mission reasoning and operations. HydroLink defines versioned messages, while Rust/HydRust owns the embedded execution boundary. Studio uses Avalonia and a Rust/wgpu renderer with live isolated SIL and replay. Web Ops remains independently accessible via a browser.

The five reference vehicle families are USV, UUV, UGV, VTOL and sailboat. Local tests demonstrate selected simulation, predictive decision and rendering paths. V2.1 software release acceptance remains open, and hardware/HIL/field readiness is assessed separately.

[Architecture](ARCHITECTURE.md) · [V2.2 roadmap](docs/architecture/roadmap-v2/README.md) · [Evidence and limitations](docs/architecture/roadmap-v2/R3_R7_AUDIT.md) · [Security](SECURITY.md)
