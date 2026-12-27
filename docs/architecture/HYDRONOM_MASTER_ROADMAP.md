# HYDRONOM — Ana Geliştirme Yol Haritası (Master Roadmap)

> **V2 ekosistem planı** · [Tam belge, diyagramlar ve 160 görev](roadmap-v2/HYDRONOM_MASTER_V2.md) · [JSON ve çevrimdışı rehber](roadmap-v2/README.md). V2, aşağıdaki tarihsel planın HydRust, HydroLink, araç programları ve ürün kabulü kapsamını genişletir. M00–M09 kabul kayıtları korunur.

**Sürüm:** 1.0 (2026-12-27)  
**Taban Commit:** `24835a108ca2f7b8c9a3bfa65079bed29a0b972d` (`origin/main`)  
**Hizalama:** Depodaki `README.md` (`M00–M09`) ve `docs/architecture/COGNITION.md` (`C01–C10`) kabul kapılarını bozmadan, tüm yazılım ekosistemini (A–M) kapsayan 15 fazlı uygulanabilir mühendislik programına genişletir.  
**Kapsam Sınırı:** Yalnızca Hydronom yazılım ekosistemi (donanım kartı, PCB, HydRust firmware, HydroOS ve mekanik imalat bu programın dışındadır).

> **Temel Kabul Kuralı:** Hiçbir faz, çıkış kapısındaki otomatik testler çalıştırılıp gerçek çıktılarla doğrulanmadan tamamlanmış sayılmaz. Simülasyon/SIL kabulü fiziksel araç hazır olma beyanı değildir.

---

## 1. Faz Bağımlılık Grafiği ve Paralel Çalışma Kanalları

```mermaid
flowchart TD
    F01["F01: Kod Tabanı Sabitleme &<br/>Sensör/Provenance Kusur Kapatma"]
    F02["F02: Derleme, PS 5.1/7 &<br/>xUnit Test Altyapısı"]
    F03["F03: Core Sözleşmeleri,<br/>Saat, Çerçeve & Profil Şeması"]
    F04["F04: Runtime Uçtan Uca<br/>Otonomi & 8 Kabul Kapısı"]
    F05["F05: Füzyon Kapalı Döngü,<br/>Planlama, Karar & Kontrol"]
    F06["F06: Çok Alanlı Fizik &<br/>Deterministik Simülasyon Motoru"]
    F07["F07: İletişim Sürümleme,<br/>Gateway Komut Köprüsü & Güvenlik"]
    F08["F08: Hydronom Studio<br/>Mühendislik Ortamı (.NET/Avalonia)"]
    F09["F09: Rust + wgpu 3D<br/>Görselleştirme Motoru"]
    F10["F10: Studio Ops & Web Ops<br/>Ortak Operasyon Bütünleşmesi"]
    F11["F11: Çok Uzmanlı AI,<br/>Model Defteri & Açıklanabilirlik"]
    F12["F12: Çoklu Araç Koordinasyonu<br/>ve Filo Yönetimi"]
    F13["F13: Veri Altyapısı, Replay &<br/>Dijital İkiz Eşleştirmesi"]
    F14["F14: Geliştirici SDK,<br/>Eklenti Sistemi & CLI"]
    F15["F15: Sistem Çapında Doğrulama,<br/>Soak, Performans & Sürüm"]

    F01 --> F02
    F02 --> F03
    F02 --> F04
    F03 --> F04
    F03 --> F06
    F03 --> F07
    F04 --> F05
    F06 --> F05
    F04 --> F07
    F03 --> F13
    F06 --> F13
    F07 --> F08
    F07 --> F10
    F08 --> F09
    F08 --> F10
    F13 --> F08
    F13 --> F11
    F05 --> F11
    F06 --> F11
    F05 --> F12
    F07 --> F12
    F09 --> F15
    F10 --> F15
    F11 --> F15
    F12 --> F15
    F13 --> F14
    F03 --> F14
    F14 --> F15
```

### Kritik Yol (Critical Path)
`F01 → F02 → F03 → F04 → F05 → F07 → F08 → F09 → F15`

### Paralel İş Akışları (Bağımlılık Kapıları Sağlandıktan Sonra)
- **Kanal 1 (Otonomi & Fizik):** `F04 → F05` ile paralel olarak `F03 → F06` (Fizik motoru) ve `F06 → F13` (Veri/Replay).
- **Kanal 2 (Operasyon & Güvenlik):** `F04 + F03 → F07` (İletişim & Güvenlik) → `F10` (Studio Ops + Web Ops) ve `F12` (Filo).
- **Kanal 3 (Masaüstü & 3D):** `F07 + F13 → F08` (Studio temel kabuk & editörler) → `F09` (Rust + wgpu motoru, F10/F11/F12 ile tamamen paralel geliştirilebilir).
- **Kanal 4 (Bilişsel Otonomi & SDK):** `F05 + F06 + F13 → F11` (C02–C08 AI uzmanları); `F03 + F13 → F14` (Developer SDK/CLI).

---

## 2. Faz Özeti ve Kilometre Taşları (F01–F15)

| Faz | Başlık | Mevcut Eşleme | Öncelik | Giriş Koşulu | Çıkış / Kabul Kapısı | İlgili Görevler |
|---|---|---|---|---|---|---|
| **F01** | Mevcut Kod Tabanının Sabitlenmesi, Sensör Yaşam Döngüsü ve Harici Provenance Kusurunun Kapatılması | `M01.04`, `M01.07` | **P0 — ✅ Tamamlandı (Yerel Windows · `0044`)** | Senkronize repo (`24835a10`) + korunan 12 dosya | 12 dosyadaki değişikliklerin Release `-warnaserror` derlemesi ve testleri yeşil; `IsSimulated=false` sabit kodlama kusuru kapatılmış; 8 bileşenli kanıt + yetenekler `Runtime → TCP → Gateway` hattında uçtan uca doğrulanmış; tek-sahip config bütünlüğü ve başlangıç doğrulaması eklenmiş; `development` dalında sabitlenmiş. | `HYD-F01-01` .. `HYD-F01-04` |
| **F02** | Derleme ve Çok Platformlu Test Altyapısının Güvenilir Hâle Getirilmesi | `M01.08`, `M01.09` | **P0 — ✅ Kritik Çekirdek Tamamlandı (`F02-01`..`F02-02`; `F02-03` P1 opsiyonel)** | F01 | Tüm 32/32 standalone + canlı Gateway smoke testleri hem PS 5.1 hem PS 7 hem Linux'ta tek komutla yeşil; xUnit test projesi kurulu ve `Hydronom.sln` + politika bekçileriyle uyumlu; mimari bağımlılık testi aktif. | `HYD-F02-01` .. `HYD-F02-03` |
| **F03** | `Hydronom.Core` Sözleşmeleri, Deterministik Saat, Çerçeveler ve Profil Şeması | `M02.01–M02.04`, `M02.07` | **P0 — ✅ Tamamlandı (`F03-01`..`F03-04`)** | F02 | `ITimeSource` / `DeterministicSimulationClock`, `IFrameTransformProvider` / `StaticFrameTree` (`map/odom/base_link/sensor_link`), sürümlü V1 telemetri/komut sözleşmeleri (`Hydronom.Contracts`), ve tek otorite `VehicleProfileValidator` + `VehicleProfileJsonLoader` xUnit + altın vektör testleriyle doğrulanmış. | `HYD-F03-01` .. `HYD-F03-04` |
| **F04** | `Hydronom.Runtime` Uçtan Uca Otonomi Bütünleşmesi ve 8 Kabul Testi | `M01.04`, `M06.03`, `M06.07` | **P0** | F02, F03 | `Program.cs` test edilebilir `RuntimeAutonomyHost`'a ayrılmış; `VehicleProfile` fizik/itici/sensör parametreleri gerçek `ActuatorManager`, `PhysicsOptions` ve `CSharpSensorRuntime`'a bağlanmış; Windows saat çözünürlüğü riski giderilmiş; **Phase 3'ün 8 zorunlu uçtan uca kabul testi** gerçek Runtime hattında yeşil. | `HYD-F04-01` .. `HYD-F04-05` |
| **F05** | Kapalı Döngü Sensör Füzyonu, Planlama, Karar ve Çok Platformlu Kontrol | `M05.03–M05.07`, `M06.04–M06.05` | **P0** | F04, F06 (kısmen) | `SimulationClosedLoopEstimated` SIL modu (sensör+CDSE/EKF kestirimi kontrolü besler, fizik gerçeği ayrı ölçülür), sensör arıza/kayıp gerilemesi, 3D/engel farkındalıklı planlama, ve USV/UUV/UGV kontrol strateji ayrımı doğrulanmış. | `HYD-F05-01` .. `HYD-F05-04` |
| **F06** | `Hydronom.Simulation` — Çok Alanlı, Deterministik Fizik ve Ortam Motoru | `M06.01–M06.02`, `M06.06` | **P0** | F03 | Bağımsız `Hydronom.Simulation` kütüphanesi; 6-DoF rijit cisim + hidrodinamik (kaldırma/CoB-CoM/ek kütle/akıntı/dalga/rüzgâr), kara aracı (UGV-Demirağ) ve hava aracı (UAV) dinamik modelleri; sensör hata/gecikme/kayıp enjeksiyonu; analitik fizik doğrulama + Monte Carlo koşucusu yeşil. | `HYD-F06-01` .. `HYD-F06-05` |
| **F07** | İletişim Sürümleme, Güvenli Komut Köprüsü ve Siber Güvenlik Altyapısı | `M04.01–M04.06` | **P0** | F03, F04 | `Gateway ↔ Runtime` kimlik doğrulamalı/imzalı komut-ACK köprüsü (`Core.Communication` güvenlik katmanı entegre); Gateway RBAC (`Observer`/`Operator`/`SafetyOfficer`/`Admin`), TLS hazır yapılandırma, değiştirilemez denetim günlüğü ve siber güvenlik + emniyet ayrımı regresyon testleri yeşil. | `HYD-F07-01` .. `HYD-F07-04` |
| **F08** | `Hydronom.Studio` (.NET/Avalonia) — Bütünleşik Mühendislik Çalışma Ortamı | `M07.01–M07.06` | **P1** | F07, F13 | Modüler çalışma alanı kabuğu, araç profili + fizik/sensör/aktüatör görsel editörü, CAD/3D mesh içe aktarma ve CoM editörü, senaryo/görev editörü, telemetri grafikleri, replay zaman çizelgesi ve Windows/Linux masaüstü oturum kabulü. | `HYD-F08-01` .. `HYD-F08-05` |
| **F09** | `Hydronom.Visualization` — Rust + wgpu 3D Görselleştirme Motoru | `M07.06` (3D) | **P1** | F08 (temel kabuk) | `hydronom-viz-core` + `hydronom-viz-ffi` (sürümlü `VizSceneDeltaV1` C-ABI, `catch_unwind`, Avalonia `NativeControlHost`) + `hydronom-viz-worker` (başsız video/kare çıktısı); PBR, su yüzeyi/su altı, arazi/gökyüzü, sensör FOV, rota, çoklu araç, performans profili ve otonomi izolasyon testleri yeşil. | `HYD-F09-01` .. `HYD-F09-05` |
| **F10** | `Hydronom.Ops` — Studio Ops ve Web Ops Ortak Operasyon Bütünleşmesi | `M07.07`, `M07.09` | **P1** | F07, F08 | Studio içinde bütünleşik **Studio Ops** ekranları; Web Ops'ta 4 boş şema dosyasının doldurulması ve `startMockGatewayStream` yalıtımı; her iki istemcinin tek Gateway + tek `Hydronom.Contracts` üzerinde canlı telemetri, alarm, yetkilendirilmiş görev/komut, bağlantı kesintisi ve çoklu araç izleme kabulü. | `HYD-F10-01` .. `HYD-F10-04` |
| **F11** | `Hydronom.AI` — Model/Deney Defteri, Klasik Referanslar ve Kısıtlı Uzmanlar | `C02–C08`, `M09.03` | **P1** | F05, F06, F13 | SHA-256 doğrulamalı model/veri defteri (`C02`), kalibre belirsizlik ve sensör anomali dedektörü (`C03`), çevrimdışı fizik parametre tanımlama (`C05`), güvenlik-filtreli görev optimizasyonu / kısıtlı RL SIL hattı (`C07`), şema/kural doğrulamalı SLM görev taslağı + operatör onayı (`C08`) ve izole çıkarım işçisi (`C09`). | `HYD-F11-01` .. `HYD-F11-05` |
| **F12** | `Hydronom.Fleet` — Çoklu Araç Koordinasyonu ve Filo Yönetimi | `M09.01–M09.02` | **P2** | F05, F07 | `GroundStation` filo koordinatörünün canlı çoklu Runtime ve Gateway'e bağlanması; heterojen araç (USV+UUV+ROV/UGV) görev paylaşımı, lider-takipçi, araçlar arası çarpışmadan kaçınma ve bağlantı kopmasında yerel otonom gerileme testleri. | `HYD-F12-01` .. `HYD-F12-03` |
| **F13** | `Hydronom.Data` — Zaman Serisi, Kayıt/Replay ve Dijital İkiz Altyapısı | `M06.06`, `M07.04`, `C02` | **P1** | F03, F06 | Değişmez `HydronomRunArchive v1` kayıtçısı/okuyucusu, konfigürasyon/profil sürümleme, deterministik dosya tabanlı replay, gerçek-vs-sim dijital ikiz sapma metrikleri ve CSV/Parquet/JSON dışa aktarma. | `HYD-F13-01` .. `HYD-F13-03` |
| **F14** | Hydronom Developer Platform — SDK, Eklentiler, CLI ve Paketleme | `M07.08`, `M09.06` | **P2** | F03, F13 | `VehicleProfile` JSON Schema + SDK, harici sensör/dinamik/planlama eklenti arayüzleri, birleşik `hydronom-cli`, örnek projeler, API belgeleri ve SemVer paket doğrulaması. | `HYD-F14-01` .. `HYD-F14-03` |
| **F15** | Sistem Çapında Doğrulama, Uzun Süreli Kararlılık, Performans ve Yazılım Sürümü | `M09.05–M09.07` | **P1** | F09–F14 | Uzun süreli (soak) bellek/jitter testi, çoklu hata enjeksiyonu, tam ekosistem kabul matrisi (%100 yazılım kapıları), Windows/Linux sürüm paketleri ve açık kısıtlar bildirimi (SIL ≠ fiziksel araç onayı). | `HYD-F15-01` .. `HYD-F15-03` |

---

## 3. Aşamalı Sürüm Kilometre Taşları (Software Releases)

1. **R1 — Güvenilir Otonomi Çekirdeği (F01 + F02 + F03 + F04):**
   - Tüm provenance/yaşam döngüsü kusurları kapalı, xUnit + 32/32 smoke + 8 zorunlu uçtan uca Runtime kabul testi yeşil, araç profili fizik/itici/sensörlere tam bağlı.
2. **R2 — Gerçekçi Çok Alanlı SIL ve Güvenli Operasyon Omurgası (F05 + F06 + F07 + F13):**
   - Bağımsız `Hydronom.Simulation` (USV/UUV/UGV/UAV), kestirim-tabanlı kapalı döngü SIL modu, AuthN/AuthZ + imzalı komut köprüsü, kalıcı kayıt/replay ve dijital ikiz sapma ölçümü.
3. **R3 — Hydronom Studio + Rust/wgpu 3D + Birleşik Ops (F08 + F09 + F10):**
   - Avalonia Studio mühendislik ortamı, gömülü Rust + wgpu 3D sahne & çevrimdışı video motoru, Studio Ops ve Web Ops'un ortak Gateway/Contracts üzerinde bütünleşmesi.
4. **R4 — Bilişsel Uzmanlar, Filo, SDK ve Tam Ekosistem Doğrulaması (F11 + F12 + F14 + F15):**
   - SHA-256 doğrulamalı AI/deney ekosistemi, heterojen çoklu araç filosu, geliştirici SDK/CLI, soak/hata enjeksiyonu ve imzalı yazılım sürümü.

---

## 4. Hemen Uygulanacak Sonraki Mühendislik Görevi

F01 (`HYD-F01-01`..`HYD-F01-04`), F02 çekirdek (`HYD-F02-01`..`HYD-F02-02`) ve F03 (`HYD-F03-01`..`HYD-F03-04`) tamamlandı. Faz 04 için tüm ön koşullar (`HYD-F02-02`, `HYD-F03-01`, `HYD-F03-02`, `HYD-F03-03`, `HYD-F03-04`) sağlanmıştır. Sıradaki aktif P0 görev:
- **`HYD-F04-01`:** `VehicleProfile` fizik, itici başına asimetrik `MaxForwardThrustN`/`MaxReverseThrustN` limitleri ve sensör setinin gerçek `ActuatorManager`, `PhysicsOptions` ve `Program.RuntimeTelemetry.cs` hattına bağlanması.

