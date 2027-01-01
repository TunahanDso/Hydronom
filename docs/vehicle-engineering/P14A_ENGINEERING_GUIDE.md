# HYDRONOM P14A — Araç Tasarımı ve Sanal Prototipleme Mühendislik Kılavuzu

**YTÜ CORE • Hydronom Studio (`development/vehicle-engineering-p14a`)**

---

## 1. Takım Üyesi İçin Kod / JSON Yazmadan Sıfırdan Tekne Kurma Akışı

1. **Hydronom Studio**'yu açın ve üst menüden / sekmeden **Araç Tasarımcısı (Vehicle Designer)** ekranına geçin.
2. Sağ paneldeki **Mühendislik (Engineering)** sekmesini açın.
3. **1. Yeni Boş Araç / Taslak** bölümünde:
   - Araç adını yazın (ör. `YTÜ CORE USV A`), aileyi `SurfaceVessel`, boyutları `1,30` / `0,72` / `0,34` m (Türkçe virgül veya İngilizce nokta desteklenir) girin.
   - **Boş Araç Başlat (Start Blank Vehicle)** düğmesine tıklayın.
   - Hiçbir başka aracın motoru, sensörü veya gizli katsayısı taşınmaz; doğrulama rozeti açıkça **`DOĞRULANMADI`** gösterir.
4. **2. Bileşen Kataloğu ve Yerleşim** bölümünde katalogdan sırayla ekleyin (**Katalogdan Ekle**):
   - `USV Katamaran Gövde (1.30 m Örnek)`
   - `Batarya Paketi (240 Wh, 14.8 V Örnek)`
   - `Görev Bilgisayarı (SBC Örnek)`
   - `9-Eksen IMU (100 Hz Örnek)` ve `GNSS / RTK Alıcı (10 Hz Örnek)`
   - `Çift Yönlü İtici (30 N / 18 N Örnek)` → konumunu `X = -0,52`, `Y = 0,20`, `Z = -0,08` yapın (ya da **Ölçekli Üst/Yan Görünüş** üzerinde sürükleyin) → **Simetrik Eşle (Y→−Y)** ile sancak iticisini tek tıkla oluşturun.
5. **4. Canlı Mühendislik Hesapları** ve **5. Mühendislik Bulguları** listesinde toplam kütle, boş gövde kütlesi, ağırlık merkezi (CG), 3×3 atalet tensörü, sapma momenti (`τ = (r − c) × F`), batarya süresi ve eksik/hatalı bulguları canlı izleyin; varsa hataları düzeltin.
6. **Taslak Kaydet** ile `.vehproj.json` olarak saklayabilir, **Pakete Kaydet** ile standart Hydronom araç paketine (`hydronom.vehicle-profile.v1` + ayrı `studio-engineering.json`) dönüştürebilir ve **Runtime Doğrula** ile gerçek `Hydronom.Runtime` doğrulayıcısından geçirebilirsiniz.
7. **6. A/B Tasarım Karşılaştırması** bölümünde:
   - **Çoğalt (Tasarım B)** düğmesine tıklayın (mevcut araç Tasarım A olarak sabitlenir, bağımsız kimlikli Tasarım B açılır).
   - Tasarım B'de iskele ve sancak iticilerinin `Y` konumunu `±0,34 m` yapın, **Pakete Kaydet** ve **Runtime Doğrula** adımlarını tamamlayın.
   - **Analitik Karşılaştır** ve **HTML/CSV/JSON Rapor** ile hesaplanan ve (çevrimdışı SIL çalıştırıldığında) simülasyonda gözlenen farkları yan yana inceleyin.

---

## 2. Görsel vs Analitik Mühendislik vs Gerçek Runtime SIL Etki Matrisi

| Bileşen / Girdi | Görsel (2B/3B) | Analitik Hesap (`EngineeringMath`) | Gerçek Runtime SIL (`--sil-route`) |
|---|:---:|:---:|:---:|
| **İçe aktarılan 3B Mesh (`.glb`/`.gltf`)** | Evet | **Hayır** (kesinlikle ayrı) | **Hayır** (yalnız görsel) |
| **Gövde boyutları (`L×W×H`)** | Evet | Evet (kutu ataleti, serbest borda, sınır uyarısı) | Evet (`physical.json`) |
| **Gövde + Bileşen Kütleleri ve Konumları** | Evet (CG imleci) | Evet (`M = Σm_i`, `c = Σm_i r_i / M`, paralel eksen `I`) | Evet (toplam `massKg`, `centerOfMassM`, köşegen `inertiaKgM2`) |
| **3×3 Köşegen Dışı Atalet (`Ixy, Ixz, Iyz`)** | Hayır | Evet (tam 3×3 tensör + kayıp uyarısı) | **Hayır** (`VehicleMassProperties` yalnız köşegen taşır) |
| **İtici Konumu (`r`), Yönü (`u`), İleri/Geri İtki (`N`)** | Evet (itki okları) | Evet (`τ = (r − c) × F`, rank, tek motor kaybı) | Evet (`actuation.json` → `ActuatorManager` → hareket/tork) |
| **CG Kaymasının İtici Torkuna Etkisi (`r − c` vs `r`)** | Evet | Evet (`τ = (r − c) × F` + fark uyarısı) | **Kısmi / Eksik** (`ActuatorManager.Allocation.cs:129` gövde orijini `r × F` kullanır) |
| **Batarya Nominal / Rezerv / Elektronik Güç (`W`)** | Evet | Evet (teorik sabit yük süresi) | Kısmi (`SilEnergyMeter` kendi profil/komut akışından ayrı Wh ölçer) |
| **ESC, Bilgisayar, Sabit Yük, Radyo Modülü** | Evet | Evet (kütle, CG, atalet, elektronik W, bus/voltaj kontrolü) | Dolaylı (toplam kütle, CG, atalet üzerinden `physical.json`'a yansır) |
| **IMU, GNSS, LiDAR, Kamera, Sonar** | Evet | Evet (kütle, CG, atalet, hız/FOV/bus kontrolü; görüş engeli % uydurulmaz) | Evet (`sensors.json` → `RuntimeProfileInspector` + sim sensörleri) |

---

## 3. Koordinat Sözleşmesi ve Tespit Edilen Core/Runtime Önerileri (Değişiklik Yapılmadan Raporlandı)

- **Doğrulanan Gövde Ekseni (`Hydronom.Core.Coordinates.SiUnits`):** Sağ elli **FLU** (`+X` İleri, `+Y` İskele/Sol, `+Z` Yukarı).
- **Moment İşareti (`Vec3.Cross`):** İskele iticisi (`y = +0,30 m`) ileri itki (`+20 N`) uyguladığında `τz = −6,0 N·m` (saat yönü / sancağa dönüş); sancak iticisi (`y = −0,30 m`) ileri itki uyguladığında `τz = +6,0 N·m` (saat yönü tersi / iskeleye dönüş).
- **Core/Runtime Değiştirilmeden Önerilen İyileştirmeler:**
  1. `src/Hydronom.Runtime/Actuators/ActuatorManager.Allocation.cs:129` ve `SimulatedDrives.cs:65`: `Vec3.Cross(t.Position, force)` yerine profildeki `CenterOfMassM` çıkarılarak `Vec3.Cross(t.Position - centerOfMass, force)` kullanılması önerilir.
  2. `src/Hydronom.Core/Vehicles/Physics/VehicleMassProperties.cs`: Asimetrik yerleşimler için isteğe bağlı köşegen dışı atalet alanları (`Ixy, Ixz, Iyz`) eklenmesi önerilir.

---

## 4. Araç Ailesi Kapsam Sınırları

- **`SurfaceVessel` (Su Üstü — USV):** P14A'da uçtan uca desteklenir (boş başlatma, katalog, kütle/CG/atalet, itici wrench/rank/tek motor kaybı, batarya, prizmatik yaklaşık hidrostatik, gerçek çevrimdışı Runtime doğrulama ve SIL A/B karşılaştırması).
- **`UnderwaterVehicle` (Su Altı):** Kütle/CG/atalet, itici, enerji ve deplasman hesabı desteklenir; tam derinlik/hidrostatik GM stabilitesi kapsam dışıdır (`VerticalBuoyancyArmOnly_NoFullGM`).
- **`GroundVehicle` (Kara) & `AerialVehicle` (Hava):** Genel kütle/CG/atalet, itici/enerji ve katalog yapısı çalışır; hidrostatik açıkça **`OutOfScopeForFamily`** işaretlenir, kara tekerlek kayması ve hava aerodinamik taşıma analizleri bu sürümde kapsam dışıdır.

---

## 5. Claude P12 (`development/operation-confluence-p12`) Çakışma Haritası

- P12'nin Studio içinde dokunduğu dosyalar (`Fleet*`, `VehicleProfileCatalog.cs`, `SceneViewport.cs`, `SceneSource.cs`, `PersistentNativeVizRenderer.cs`) P14A'da **hiç değiştirilmedi**.
- P14A'nın mevcut dosyalara yaptığı tek minimal dokunuşlar (P12'nin hiç dokunmadığı dosyalar):
  - `src/Hydronom.Studio.Client/ViewModels/VehicleDesignerViewModel.cs` (+1 satır: `_engineering?.Relabel();`)
  - `src/Hydronom.Studio/Views/VehicleDesignerView.axaml` (+3 satır: `Mühendislik` sekmesi)
  - `src/Hydronom.Studio.Client/Localization/strings.tr.json` ve `strings.en.json` (yalnız yeni `eng.*` anahtarları eklendi)
- Tüm yeni mühendislik çekirdeği, ViewModel partial'ı, 2B blueprint tuvali, panel, testler ve belgeler tamamen yeni dosyalarda yer alır → **sıfır birleştirme çakışması**.
