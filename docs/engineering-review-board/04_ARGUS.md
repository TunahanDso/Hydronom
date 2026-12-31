# ARGUS — Sensör, Algılama, Durum Kestirimi, Keşif ve Kalibrasyon Denetimi

> **Yayın notu (koordinatör):** Bu dosya denetçinin özgün raporudur; içerik değiştirilmedi. Yalnız herkese açık depo için güvenlik ayrıntıları ve yerel çalışma yolları çıkarıldı. İncelenen commit SHA'ları korunmuştur.

Denetçi: ARGUS  
Depo: `TunahanDso/Hydronom`  
Ana inceleme: `main` @ `44c663533402305c7f611c56434aad2d34491bf5`  
Kısıt: salt okunur. Depo dosyası değiştirilmedi, commit/push/PR yok.  
Çapraz denetim yapılmadı.

Bulgu kimlikleri tekildir. Bir geliştirme dalında düzeltilmiş main sorunu `Branch=main`, main SHA'sı ve `Status=Fixed In Branch` taşır; düzelten dal, SHA ve satırlar `Evidence` alanındadır. Bu sorunlar main'de hâlâ mevcuttur.

---

## 1. İncelenen SHA’lar

| Dal / PR | SHA | Not |
|---|---|---|
| main | `44c663533402305c7f611c56434aad2d34491bf5` | Ana inceleme |
| PR #36 `development/simulation-engine-p04` | `bb94d40caeb6d7ea8325bbf64940d77176e6023b` | Arıza enjeksiyonu; worktree testleri koşuldu |
| PR #37 `development/autonomy-core-p04` | `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454` | EstimatedOnly yalıtımı; worktree testleri koşuldu |
| PR #38 `development/environment-engine-p06` | `ba5f3f65a4e2b669a4fbbd0239f3ca01e28236b0` | P04 arıza dosyalarını taşır |
| PR #30 `development/intelligence-learning` | `9f10f5d7c37bab5c0055ddc9716bd2df0de039fe` | Çevrimdışı kimliklendirme |
| PR #35 `development/resilience-recovery-semantics` | `ba187efc9f6ec05c9e7a2fe53c7cd3a93f640768` | ARGUS kaynak diff’i boş |
| PR #29 `development/resilience-verification` | `e3185e854666b4ac58313c655629cdb38a835d6f` | Lab; üretim füzyonunu değiştirmiyor |
| `development/system-integrity-p07` | `b34d100593a2a4426144cb5c77c9fac0241d3734` | Füzyon değişmedi |
| `development/operation-blue-horizon` | `d1f5899fb7fe09bdae695431194de557df9b1adf` | Snapshot'taki `439a5b5152a110cc6767ee3f1caf8e8c30c697ab` güncel değil. İnceleme `1aed6b47ef261f3bfda26caeaf45e3a90f2ce0ee` üzerinde yapıldı; yeni uçla ARGUS yollarında fark yok |
| `development/autonomy-integration` | `9b0e57db9d7653e96489bd9ff6fd4b9e1b5599a0` | ARGUS kapsamında yalnız `Program.SilRoute.cs` değişmiş; daha eski düzlemsel SIL rotası |
| `integration/hydronom-p03-p04-20261229` | `2807fe76f8ecd0d5442d935e3def5a540c98964b` | ARGUS diff’i boş |

Blue Horizon CI: `1aed6b47` üzerinde foundation ubuntu ve windows **failure**. Yeni uç `d1f5899f` için web success; foundation ubuntu/windows ve replay inceleme anında `in_progress`.

---

## 2. Gerçek üretim zinciri (main)

İddia edilen sıra sensör → doğrulama → füzyon → kestirim → algı → karar değildir.

1. Fizik adımı `_controlState` üretir; `_state` bu gerçektir (`Program.cs` 1064–1065, 1146–1147).
2. Telemetri hattı sim IMU/GPS/depth/LiDAR okur, `CapabilityDrivenStateEstimator` çalıştırır, `VehicleStateStore`’a yazar (`Program.RuntimeTelemetry.cs` 267).
3. Kabul edilen kestirim `PublishAcceptedOperationalEstimate` ile karar deposuna yazılır (`Program.cs` 1067–1073, 1185–1191).
4. Algı çerçevesi `committed.State` konumunu kullanır (`Program.FrameBuilder.cs` 61–98).
5. Planlama `_planningHost.Tick(_state, ...)` (`Program.cs` 548).
6. Görev varışı `_tasks.TryUpdate(..., _state, ...)` (`Program.cs` 665). `AdvancedTaskManager` mesafeyi `state.Position` ile ölçer.
7. Karar: `Runtime:DecisionStateMode=EstimatedOnly` ise kestirim; aksi halde `TryReadForDecision` fizik gerçeğini döner (`Program.cs` 255–258; `DualStateSourceBoundary.cs` 296–335).
8. Kontrol EstimatedOnly’de `_lastDecisionState`, aksi halde `_state` (`Program.cs` 899–903).
9. `--sil-session` waypoint varışını `step.State` ile hesaplar ve görevi ilerletir (`Program.SilSession.cs` 361, 432–433, 554–589). `step.State` host `_state` değeridir (`Program.cs` 1289).

Studio `--sil-route` ve Studio `--sil-session` JSON’u `EstimatedOnly` ve `EnforceMissionObservability=true` yazar. `Configs/runtime.json` ve `appsettings.json` bu anahtarları yazmaz. `EnforceMissionObservability` varsayılanı `false` (`Program.cs` 390).

`TcpJsonFrameSource` ikinci bir algı/poz yoludur. `TryApplyExternalPose` sim kipinde `Simulation:AllowExternalPoseOverride=false` iken uygulanmaz (`Program.ExternalPose.cs` 25–33; `Program.Bootstrap.cs` 55). Studio SIL bu bayrağı false yazar. Yol vardır; varsayılan SIL’de kapalıdır.

Zaman: SIL `DeterministicSimulationClock` verir. `SimSensorClock` bu kaynağı kullanır; parametresiz kurulum duvar saatine düşer (`SimSensorClock.cs` 6–26). Örnek `TimestampUtc` capture anıdır; truth-fed yolda bu fizik truth zamanıdır (`SimGpsSensor.cs` 131–133).

---

## 3. Öncelikli durum yalıtımı bulguları

### ARGUS-001 — P0, Fixed In Branch

main'de planlama, görev güncellemesi ve algı çerçevesi fizik gerçeğini okur. `DualStateSourceBoundaryTests.RealRuntimeAutonomyHost_InEstimatedOnlyMode_AdvancesMissionWithZeroDecisionTruthReads` bu koşuda geçti. Test yalnız `DecisionTruthReadCount` değerini ölçer; `_planningHost.Tick(_state)` ve `_tasks.TryUpdate(..., _state)` bu sayacı artırmaz. Testin geçmesi sızıntının kapandığını göstermez.

PR #37 @ `7e52a5b8b8960a4d0ddbc41bbdd74ca2f9157454`:

- `Program.cs` 207–209: `AutonomyState` EstimatedOnly’de kabul edilen kestirimdir.
- `Program.cs` 644: `TryUpdate(..., AutonomyState, ...)`.
- `Program.cs` 983–989: planlama `planningState` kullanır; kestirim yoksa `ESTIMATED_STATE_UNAVAILABLE`.
- `Program.cs` 1014–1016 ve `Program.FrameBuilder.cs` 64–66, 97–100: algı konumu `autonomyState`.
- `Program.cs` 897–899: kontrol `AutonomyState`.

Kalan sınırlar, düzeltmeyi main’e taşımadan önce bilinmelidir:

- Varsayılan politika PR #37’de de `ReferenceSilTruthAllowed` (`Program.cs` 279–282). `AutonomyState` bu kipte `_state` döner.
- `Program.cs` 391 `AutoStartFromConfigAsync(_state)` hâlâ fizik gerçeğiyle başlar.
- `Program.cs` 562 `AutonomyState ?? VehicleState.Zero` yalnız acil durdurma/manuel niyet içindir; yorum, bu niyetlerin hedefe sürmediğini söyler.
- Algıdaki engel listesi hâlâ `RuntimeWorldModel` nesnelerinden gelir; konum kestirim olsa da engel haritası senaryo gerçeğidir.

Durum: **Fixed In Branch** (PR #37; Blue Horizon'da da benzer yol var). main'de sorun sürüyor. Varsayılan truth-allowed kip ayrı bulgudur (ARGUS-010).

### ARGUS-002 — P1, Fixed In Branch

Yer gerçeğiyle yol uzunluğu, çarpışma sayısı ve hakem mesafesi yazmak, dış SIL değerlendiricisi için meşrudur. Kusur, değerlendiricinin görevi yer gerçeğiyle ilerletmesidir.

main `Program.SilSession.cs` 554–589: `wpReached` `step.State` mesafesinden hesaplanır; doğruysa `waypointsCompleted` artar ve sonraki görev atanır. Yorum, GPS’siz UUV HeadingHold için truth XY sızıntısını bilerek dışlar; diğer görev adlarında yatay varış truth XY’dir. Bu, otonomi döngüsüne sızan bir kabul kararıdır. EstimatedOnly kontrol kullanılsa bile `MissionCompleted` fizik konumuna göre yazılabilir.

Bu yüzden main şiddeti **P1**’dir: yanlış görev başarısı üretebilir, fakat Studio yolunda görev yöneticisi de main’de truth kullandığı için asıl mimari sızıntı ARGUS-001’dir. Dış puanlama tek başına P0 değildir.

PR #37 @ `7e52a5b8`:

- `Program.SilSession.cs` 138: varış kararını Runtime görev otoritesine bırakır.
- `Program.SilSession.cs` 576–586: `CompletedTaskCount` artınca waypoint ilerler.
- `Program.SilSession.cs` 578–580: truth yalnız `refereeArrivalErrorM` olarak raporlanır; yorum “decides nothing” der.
- Çarpışma sayacı hâlâ `step.State` kullanır ve `MissionFailed` üretebilir. Bu, değerlendiricinin güvenlik puanıdır; otonomi girdisi değildir.

Durum: **Fixed In Branch** (PR #37). main'de sorun sürüyor. PR #36 @ `bb94d40c` SilSession hâlâ `wpReached`/`distXY` kullanır; orada düzeltilmemiştir.

PR #37 worktree'sinde Runtime filtresi 13, Core filtresi 22 test geçti.

---

## 4. Teslim 1–2 — Sensör destek matrisi ve sürücü ayrımı

Sütunlar brief BÖLÜM 9.A ile aynıdır. “Yok” aktif `src/`, `hydrust/` ve `research/` taramasına dayanır. `archive/legacy` aktif derlemeden dışlanır (`scripts/check-repository.ps1` satır 4).

Aktif `ISensorBackend` uygulamaları yalnız sim sınıflarıdır: `SimImuSensor`, `SimGpsSensor`, `SimDepthSensor`, `SimLidarBackend`. HydRust `hydrust-host` çıkış alanını `VirtualSimulation` sabitler; I2C/SPI/UART sürücüsü yoktur. HydRust `inventory.rs` WHO_AM_I sınıflandırıcısıdır, veri yolu sürücüsü değildir. Arşivde `PicoUsbSensorBackend` “gerçek serial read henüz pasif” der; BNO085 ve NMEA kodu `archive/legacy` altındadır.

Kanıt dosyaları: sözleşmeler `GpsSampleData.cs`, `ImuSampleData.cs`, `DepthSampleData.cs`, `LaserScan.cs`, `CameraSampleData.cs`, `PowerSampleData.cs`, `EncoderSampleData.cs`, `SensorDataKind.cs`, `VehicleSensorKind.cs`; bağlama `VehicleProfileSensorMapper.cs`, `SensorRuntimeBuilder.cs`.

| Sensör | Sözleşme | Sim | Sürücü | Runtime | Füzyon | Karar | Kalibrasyon | Arıza | Test |
|---|---|---|---|---|---|---|---|---|---|
| GPS | `GpsSampleData` | `SimGpsSensor` | Yok | Profilde GPS varsa | CDSE XY | Gözlenebilirlik kapısı; Studio’da EstimatedOnly | `CalibrationId` etiketi | Sağlık/bayat; enjektör Runtime’da yok | Fusion smoke, sınır testleri |
| GNSS | enum `Gnss`; ayrı örnek tipi yok | GPS montajı `SimGpsSensor` | Yok | GPS ile aynı | GPS gibi | GPS gibi | Etiket | GPS gibi | Profil bağlama |
| RTK GNSS | enum `RtkGps`; RTK çözümü yok | Aynı `SimGpsSensor` | Yok | GPS ile aynı | GPS gibi | GPS gibi | Etiket | GPS gibi | Yok (RTK’ya özel) |
| IMU | `ImuSampleData` | `SimImuSensor` | Yok (arşiv BNO085) | Evet | Yaw, roll, pitch, hız | HeadingHold | Etiket | Sağlık | Sensor/CDSE smoke |
| Accelerometer | IMU içinde Ax/Ay/Az | IMU ivmesi + gürültü | Yok | IMU ile | Kullanılmaz (CDSE ivmeyi tümlemez) | Dolaylı | Yok | IMU sağlığı | IMU smoke |
| Gyroscope | IMU Gx/Gy/Gz | Truth kopyası, gürültüsüz | Yok | IMU ile | YawRate | Dolaylı | Yok | IMU sağlığı | IMU smoke |
| Magnetometer | `Mx/My/Mz` alanları | Sim IMU `Mx: null` | Yok | Hayır | Hayır | Hayır | Yok | Yok | Yok |
| Barometer | Depth/Pressure + `MeasureAltitude` | `SimDepthSensor` hava/irtifa | Yok | VTOL/quad basınç montajı | Z | Dikey görev | Etiket | Sağlık | Depth yolu |
| Depth sensor | `DepthSampleData` | `SimDepthSensor` | Yok | UUV/ROV | Z | DepthHold | Etiket | Sağlık | CDSE degraded smoke |
| Pressure sensor | `PressureSensor` kind | Depth/baro backend | Yok | Tek `FindPrimary` | Z | Dikey | Etiket | Sağlık | Profil |
| LiDAR | `LaserScan` | `SimLidarBackend` | Yok | Mavera/ARAZİ | Kohort eler | Engel listesi dünya modelinden | Etiket | Sağlık | Sensor smoke ışın testi |
| Radar | `SensorDataKind.Radar` | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok |
| Sonar | kind var | Ayrı model yok; mapper LiDAR’a bağlar | Yok | Profilde yok | Yok | Yok | Yok | Yok | Yok |
| Multibeam sonar | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok |
| DVL | kind `Dvl`; main’de örnek tipi yok | main’de yok | Yok | main’de yok | main’de yok | Yok | Yok | Yok | Yok |
| RGB camera | `CameraSampleData` | Yok | Yok | `EnableCamera` set; builder eklemez | Yok | Yok | Yok | Yok | Yok |
| Stereo camera | kind var | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok |
| Depth camera | `DepthCamera` kind | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok |
| Thermal camera | kind var | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok |
| Optical flow | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok |
| Ultrasonic | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok |
| Wheel encoder | `EncoderSampleData` | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok |
| Motor RPM | `MotorEncoder` kind | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok |
| Current sensor | kind + `PowerSampleData.CurrentAmp` | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok |
| Voltage sensor | `PowerSampleData.Voltage` | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok |
| Battery monitoring | profil `BatteryMonitor` | Batarya fizik modeli ayrı; sensör örneği yok | Yok | Profilde var, örnek üretilmez | Yok | Enerji SIL ayrı sayaç | Yok | Yok | Batarya modeli birim testi |
| Temperature | IMU/Power sıcaklık alanı | IMU `SimTemperatureC` | Yok | IMU örneğinde | Yok | Yok | Yok | Yok | Yok |
| Wind sensor | Yelkin `Custom` anemometre | Rüzgâr `Simulation:WindNorthMps` | Yok | Örnek yok | Yok | Yelken fiziği config rüzgârını kullanır | Yok | Yok | Yok |
| Water speed | `WaterSpeed` kind | Yok | Yok | Yok | Yok | Yok | Yok | Yok | Yok |
| Airspeed | VTOL pitot `PressureSensor` `role=airspeed` | Ayrı model yok | Yok | İkinci basınç montajı seçilmez | Yok | Yok | Yok | Yok | Yok |

Profilde olup runtime örneği üretmeyenler: kamera, sızıntı, batarya, Yelkin rüzgârı, Mini ROV tether `Custom`, VTOL pitot.

Sim GPS truth XY’ye gürültü ekler; Z truth kopyasıdır ve su altı kesmesi yoktur (`SimGpsSensor.cs` 130–136, 277). Sim IMU ivmesi gürültülüdür; truth-fed jiroskop ve yaw/roll/pitch gürültüsüzdür (`SimImuSensor.cs` 277–285). LiDAR ışını truth poz ve dünya modelinden üretilir; güven 1.0’dır.

Montaj: profil `positionM`/`rotationDeg` taşır (Mavera GNSS z=0.32 m). Mapper yalnız kaynak, hız, CalibrationId ve LiDAR menzil/FOV kopyalar. Sim GPS araç truth konumunu kullanır; anten kolu uygulanmaz (ARGUS-024).

---

## 5. Teslim 3 — Sensör füzyonu

Canlı kestirici yalnız CDSE’dir. Bu, ölçüm birleştirmedir: kohorttan bir GPS, bir IMU, bir depth seçilir; XY GPS’ten kopyalanır; yoksa kısa Hold; o da yoksa sayısal 0. Kovaryans, innovation, bias ve IMU ölü hesabı yoktur.

`EkfStateEstimator` 9 durumlu EKF, Joseph biçimi ve Mahalanobis kapısı içerir. Birim testleri bu koşuda geçti. Runtime `new EkfStateEstimator` çağırmaz. `GpsImuStateEstimator` ve `MultiRateMeasurementBuffer` de üretim host’unda örneklenmez.

CDSE degraded smoke testi, GPS yokken IMU+depth ile güven 0.48 ve `xy=unavailable_placeholder` üretir; test, `Pose.X/Y` değerinin 0 kalmasını ve state authority’nin kabul etmesini **ister**. Yani yer tutucu XY, kabul edilmiş kestirim olur. `MissionObservabilityGate` GlobalWaypoint için ölçülmüş yatay konum ister; kapı varsayılan olarak kapalıdır. Studio kapıyı açar. `PlatformCapabilityEvaluator` UUV için `NO_HORIZONTAL_POSITION_SENSOR:UNDERWATER_GPS_LESS_NO_DVL` yazar.

Zaman: kohort skew ve bileşen tazeliği vardır. Gecikmiş ölçüm tamponu kütüphanede durur, telemetri hattına bağlı değildir. LiDAR füzyona girmez.

Ölçüm birleştirme ile istatistiksel kestirim farkı: CDSE son ölçümü taşır. EKF sınıfı istatistiksel güncelleme yapar fakat canlı hatta yoktur. Sim IMU yaw gürültüsüz olduğu için EstimatedOnly başlık kontrolü gerçeğe çok yakındır; bu, füzyon başarısı değildir.

### BÖLÜM 9.B maddeleri

| Madde | Canlı Runtime | Yalnız kütüphane / yok |
|---|---|---|
| Complementary filter | Yok | Yok |
| Kalman filter | Yok | Yok (EKF ayrı) |
| EKF | Runtime örneklemez | `EkfStateEstimator` |
| UKF | Yok | Yok |
| Particle filter | Yok | Yok |
| Bias estimation | Yok | Yok |
| Covariance | CDSE yayınlamaz | EKF `StateCovariance` |
| Outlier rejection | Kohort/sonlu/bayat reddi | EKF Mahalanobis |
| Sensor dropout | Örnek yoksa CDSE null veya Hold | PR #36 enjektörü |
| Delayed measurements | Kohort skew 250 ms | `MultiRateMeasurementBuffer` bağlı değil |
| Time sync | `ITimeSource` + bileşen tazeliği | Tampon kütüphanede |
| Observability | `MissionObservabilityGate`; varsayılan kapalı | Kapasite değerlendirici |
| Innovation consistency | Yok | Mahalanobis kapısı var; NIS ortalaması yok |
| Dead reckoning | main yok | Blue Horizon DVL ölü hesabı; profilde DVL yok |
| Frame transformations | CDSE çerçeve eşleşmesi ister; montaj dönüşü yok | `StaticFrameTree`, `DynamicFrameTransformHistory` testte; füzyon çağırmaz |

Canlı yöntem ölçüm birleştirmedir. GPS kursu `atan2(vy, vx)` (`SimGpsSensor.cs` 285–287). CDSE ve EKF `vx=speed*cos(course)`, `vy=speed*sin(course)` kullanır (`FusionEstimateBuilder.cs` 63–65; `EkfStateEstimator.cs` 327–329). Bu, yaw=0 iken +X ileri ve yaw artışının +Y’ye dönmesiyle uyumludur. Pusula kuzeyi değildir. Profil etiketi FLU’dur; dünya ekseni Map/ENU diye işaretlenir (`SensorFrameExtensions.cs` 17–19). İç tutarlılık vardır; kuzey referanslı kurs varsayılmamalıdır.

### EKF kütüphane doğruluğu

Durum `[px, py, pz, vx, vy, vz, roll, pitch, yaw]`; tutum radyan, konum metre (`EkfStateEstimator.cs` 50–53). Tahmin sabit hız + isteğe bağlı ivme; `Fuse` ivmeyi vermez, jiroskop verir (`Fuse` 297–301; `Predict` 116–135). GPS ölçümü doğrusaldır, 2 serbestlik Mahalanobis kapısı `13.816` (`UpdateGpsHorizontalPosition`). Joseph güncellemesi vardır. Açı innovation sarılır.

Kusurlar (ARGUS-023):

- `UpdateDepth` negatif derinliği reddeder ve `z=-depth` yazar (`EkfStateEstimator.cs` 237–245). `Fuse` irtifayı `-AltitudeMeters` yapıp `UpdateDepth` çağırır (`334–337`). Pozitif irtifa `DEPTH_INVALID` olur. Hava aracı barosu EKF’de düşer.
- Hız güncellemesi her eksene 2 serbestlik eşiği `13.816` uygular (`263–264`). 1 serbestlik %99.9 eşiği `10.828`’dir.
- Süreç gürültüsü köşegen `q*dt` olarak eklenir (`147–152`). Bu geçerli bir ayrık yaklaşımdır, ancak beyaz ivme modelinin konum-hız çapraz terimlerini içermez; ayar gerektirir.
- Gövde eksenindeki jiroskop hızları doğrudan Euler açılarına eklenir (`Predict`). Bu yalnız küçük roll/pitch için yaklaşık doğrudur.
- Bias durumu yoktur. NIS = innovation²/S hesaplanır ama pencere ortalaması ve tutarlılık testi yoktur.
- `Fuse` çıkış pozunu EKF durumundan yazar; `TemporalEvidence` ise `FusionEstimateBuilder` CDSE kanıtından kalır (`345–372`). Kanıt ile sayı ayrışır.
- GPS yoksa başlangıç XY 0’dır (`286–287`).
- Montaj kolu uygulanmaz.

Birim test dönüş yörüngesinde RMSE ve aykırı GPS reddini doğrular; irtifa yolu bu testte yoktur.

---

## 6. Teslim 4 — Otomatik keşif fizibilitesi

| Arabirim | Kimlik verebilir mi | Kendiliğinden keşfedilemeyen | Kullanıcı bilgisi | Kod durumu (main) |
|---|---|---|---|---|
| USB | VID/PID, seri numarası çoğu cihazda | Montaj pozu, eksen yönü | Evet, montaj | Aktif sürücü yok |
| UART | Protokol kimliği (NMEA vb.) bazen | Baud, çerçeve, montaj | Sık gerekir | Aktif sürücü yok; arşiv NMEA |
| I2C | WHO_AM_I bazı IMU’larda | Aynı adreste iki cihaz, montaj | Adres çakışmasında | HydRust sınıflandırıcı; bus yok |
| SPI | Bazı çiplerde WHO_AM_I | Çip seçimi, montaj | Genelde gerekir | Yok |
| CAN | Node/PGN kimliği | Fiziksel yerleşim | Evet | Yok |
| Ethernet | MAC/IP | Montaj, zaman | Ağ planı | Sensör sürücüsü yok |
| PWM | Kimlik vermez | Motorun bağlı olup olmadığı | Kanal haritası | HydRust “DeclaredChannelOnly” bunu doğru ayırır |
| Linux `/dev` | Cihaz düğümü | Kalıcı kimlik değil | Seri/USB kimliği | `PassiveDeviceDiscoveryService` bunu söyler; host çağırmaz |
| MCU | Kart kimliği mümkün | Sensörün MCU’ya bağlı olduğu | Pin haritası | Katalog ve test var; tarama yok |

**Kimlik ve montaj.** Cihaz kimliği (USB seri, I2C WHO_AM_I, CAN NAME) ile gövde montaj pozu ayrı kayıtlardır. Kimlik `SensorIdentity` / seri numarasıdır. Poz profil `positionM` ve `rotationDeg` içindedir ve kalibrasyonla doğrulanır. Kimlik değişince poz taşınmaz; yeni montaj yeniden ölçülür. `PassiveDeviceDiscoveryService` seri numarasız ikizi belirsiz bırakır ve tarama sırasında yazmaz; host bunu çağırmaz.

**Aynı türden birden fazla sensör.** Bugün mapper tür başına tek `FindPrimary` seçer. Doğru kural: her montajın kararlı `id` değeri, bus adresi ve montaj pozu birlikte anahtar olur. İki IMU aynı WHO_AM_I taşıyorsa adres veya SPI chip-select ayırır; yine de gövde pozu ayrı kalibrasyon ister. Füzyon birincil/yedek seçimini sağlık ve innovation ile yapmalıdır.

**Kopma ve değişen cihaz.** Kopma: örnek kesilir, sağlık `Stale`/`Offline` olur, füzyon Hold süresini aşınca bileşen Unavailable olur, zorunlu eksen görevi durur. Yerine takılan cihaz: yeni seri/WHO_AM_I eski kalibrasyonu geçersiz kılar (`MultiRateMeasurementBuffer` kimlik değişince geçmişi siler; canlı hat bu tamponu kullanmaz). Operatör onayı olmadan yeni cihaz yazma yetkisi almamalıdır.

| Arabirim | Keşif sınırı |
|---|---|
| USB | VID/PID ve seri çoğu cihazda vardır. USB-seri köprü (FTDI, CP210x) köprünün kimliğini gösterir; asıl sensör protokol açılmadan bilinmez. |
| UART / NMEA | NMEA 0183 kimlik vermez; cümle dinlenerek tür tahmin edilir. Baud kullanıcı veya tarama ister. |
| NMEA 2000 | ISO address claim ve NAME alanı kimlik verebilir. Montaj vermez. |
| I2C | Birçok IMU WHO_AM_I verir. Aynı adreste iki cihaz çakışır. Montaj vermez. |
| SPI | Bazı çipler WHO_AM_I verir; chip-select kullanıcı bilgisidir. Kimlik her SPI cihazda yoktur. |
| CAN / DroneCAN | Node ID ve GetNodeInfo kimlik verebilir. Dinamik node ID yeniden başlayınca değişebilir; kalıcı kimlik donanım UID olmalıdır. |
| Ethernet | mDNS/SSDP bazı kameraları bulur. Montaj ve zaman ofseti vermez. |
| PWM | Kimlik vermez. Kanalın varlığı motorun bağlı olduğunu kanıtlamaz. HydRust `DeclaredChannelOnly` bunu doğru ayırır. |
| Linux `/dev` | Düğüm adı kalıcı kimlik değildir. |
| MCU | Kart kimliği mümkün; pin haritası kullanıcı veya katalog ister. |

---

## 7. Teslim 5 — Kalibrasyon gereksinimleri

| Öğe | Bugün | Yöntem | Koşul / veri | Kabul (öneri) |
|---|---|---|---|---|
| IMU bias | Uygulanmıyor; `PassiveSensorCalibrationService` testte | Durgun ortalama | ≥10 s, hız < 0.03 m/s | Bias sonrası durgun gyro < 0.01 rad/s |
| İvme ölçeği | Yok | 6 yüz, bilinen g | Her eksen ±1 g | Ölçek hatası < %1 |
| Manyetometre | Sim Mx null | Dönüş, elipsoid uydurma | Araç tam donanımlı, dış manyetik bozulmadan uzak | Başlık artığı < 3° |
| Kamera iç parametre | Kamera yok | Kalibrasyon ızgarası | ≥15 poz, tüm alan | Yeniden izdüşüm < 0.5 px |
| Kamera dış parametre | Yok | Gövdeye göre PnP | İç parametre sabit, bilinen hedef | Öteleme < 1 cm, açı < 0.5° |
| LiDAR dış parametre | Montaj okunmuyor | Düzlem / hedef | Bilinen duvar | Menzil artığı < 5 cm |
| Basınç ofseti | Yok | Bilinen derinlik | Sabit sıcaklık | Ofset < 0.05 m |
| Sensör hizası | Profil rotationDeg uygulanmıyor | Statik yerçekimi + hareket | Montaj sabit | Eksen hatası < 1° |
| Zaman ofseti | Kohort skew | Ortak olay | GPS PPS veya darbe | Ofset < 5 ms |
| Sıcaklık sürüklenmesi | Sim sabit | Sıcaklık taraması | Bias tablosu | Artık bias < 0.02 rad/s |
| Aktüatör nötr | AutoDiscovery yüklemesi boş | Düşük güç tarama | Araç bağlı | Nötrde ivme < 0.05 m/s² |
| Aktüatör tepkisi | Lab `actuator()`; `ChannelEffectAndDelayEstimator` testte | Gecikme, kazanç, tau | `desiredFx` ve `achievedFx` | Öneri: bilinen sentetik parametreleri %10 içinde geri kazanmak |

`CalibrationId` bugün `profileId:mountId` etiketidir. İç ve dış kamera kalibrasyonu ayrı kayıtlardır; biri diğerinin yerine geçmez.

---

## 8. Teslim 6 — Self-Discovery ve sistem kimliklendirme

Çalışma simülasyon ve kavramsal araştırma kapsamındadır. Gerçek araç deneyi yoktur.

### Kimliklendirme kodunun gerçek girdisi

`identification.py` docstring: “External applied wrench must be measured.” `observations.py` surge ekseninde `u = sample['achievedFx']`, durum `estimatedState.surge_mps`. Bu komut değildir. `interval` regresörü `[u, -v, -|v|v]`, hedef `dv/dt` (`observations.py` 22–36, 54–56). Model `a = (F - d v - q |v| v) / m`. `serialize()` katsayılar `[β0, β1, β2]` üzerinden `physical = [1/β0, β1/β0, β2/β0]` ile mutlak `m`, `d`, `q` döner (`identification.py` 107–114). Test `[10, 2, 0.7]` bekler. `diagnose()` rank, koşul sayısı ve sütun durumunu verir; rank 3 ve tüm sütunlar `IDENTIFIABLE` değilse fiziksel değer `None` olur. `actuator()` `desiredFx` ile `achievedFx` arasından gecikme, kazanç ve `tau` uydurur (`125–141`). Lab Runtime’a bağlı değildir.

Komut `u_cmd` kullanılsaydı `F = k u_cmd` olur ve `k/m` ancak bilinen kuvvet veya bilinen kütle ile ayrılırdı. Lab ölçülmüş `achievedFx` kullandığı için mutlak kütleyi geri kazanır; bu, kuvvetin ölçüldüğü sentetik kayıttır.

### Parametre tablosu

| Parametre | Telemetriden | Ek ölçüm / önbilgi | Matematik |
|---|---|---|---|
| Kütle m | Hayır, yalnız komut varsa | Ölçülmüş kuvvet, bilinen k veya tartı | `a = (k/m)u - (d/m)v - (q/m)|v|v`; komuttan yalnız `k/m` çıkar. `k` ve `m` ayrı ayrı ölçeklenince çıktı değişmez |
| Atalet | Hayır, yalnız komut varsa | Moment (kuvvet × kol) veya bilinen atalet | `I α = τ - d_r ω`; `τ = r × F`; komutla yalnız `k_τ/I` çıkar |
| Sürükleme d, q | Komutla yalnız `d/m`, `q/m` | Mutlak değer için F veya m;  Akıntı/rüzgâr ayrımı | `[F, -v, -|v|v]` sütunları bağımsız olmalı; durgun kayıt `INSUFFICIENT_EXCITATION` |
| Aktüatör yönü | İvme/jiro işareti | Montaj | İşaret, komut ile ölçülen tepki korelasyonu |
| Aktüatör başarımı | desired ve achieved varsa | Yoksa yalnız komut yetmez | `actuator()` gecikme/kazanç/tau; uyarma yoksa hata |
| Kontrol otoritesi | İvme cinsinden evet | Kuvvet cinsinden için kütle veya kuvvet ölçümü | Doyumda en büyük ivme `a_max = F_max/m`; doyuma yaklaşmayan kayıt sınırı göstermez |
| Min. dönüş yarıçapı | Evet, konum ve hız varsa | Kayma varsa yol eğriliği kullanılmalı | `R = v / yaw_rate` |
| Enerji | V ve I ölçülürse evet | Batarya örneği bugün yok | `E = ∫ V I dt` |
| Model belirsizliği | Artık kovaryans | Holdout | OLS `coefficient_covariance`; rank eksikse yok |
| Tanımlanabilirlik | `diagnose()` | Uyarma deneyi | rank, koşul > 1e4 zayıf; kalıcı uyarma yoksa sütun normu ~0 |

### Mimari öneri

Aşamalar:

1. Salt okunur kimlik: bus taraması, yazma yok. Çıkış: cihaz listesi, belirsiz ikizler.
2. Montaj bağlama: operatör veya ölçülmüş poz. Çıkış: `VehicleSensorMount`.
3. Pasif kalibrasyon: durgun bias, basınç ofseti. Kapı: hareket varsa reddet.
4. Düşük güçlü aktüatör yönü: tek kanal, kısa darbe, IMU tepkisi. Kapı: hız ve eğim sınırı, acil durdurma.
5. Kimliklendirme: ölçülmüş kuvvet veya tartılmış kütle ile `m,d,q`. Kapı: `diagnose()` IDENTIFIABLE ve holdout RMSE.
6. Profil taslağı: insan onayı. Runtime yalnız onaylı profili yükler.

Giriş: sensör örnekleri, montaj, ölçülmüş wrench veya kütle. Çıkış: kalibrasyon kaydı, parametre ve kovaryans, görev uygunluk bayrağı. Bağlantı: `PassiveDeviceDiscoveryService`, `PassiveSensorCalibrationService`, `VehicleProfileSensorMapper`, `MissionObservabilityGate`, lab `identification.train`. Efor: M–L. Doğrulama: aynı kayıt iki kez aynı parametre; kuvvet silinince sonuç yok; hareketli pencerede bias reddi. Alternatif: keşfi ayrı commissioning aracında tutmak, Runtime’ın yalnız onaylı profil yüklemesi.

Kalıcı uyarma: `XᵀX` tam ranklı ve iyi koşullu olmalıdır. Sabit hızda seyirde `a ≈ 0` olduğundan yalnız `F = d v + q |v| v` dengesi gözlenir; kütle için hızlanma ve yavaşlama manevraları gerekir. Belirsizlik, artıkların bağımsız ve sıfır ortalamalı olduğu varsayımıyla `σ²(XᵀX)⁻¹` ile verilir; sensör bias'ı bu varsayımı bozar ve parametreleri kaydırır.

---

## 9. Teslim 7 — Eksik donanım soyutlama katmanları

Eksik olanlar:

- Aktif `ISensorBackend` donanım uygulamaları (USB, UART, I2C, SPI, CAN).
- HydRust tarafında bus okuyan sürücü; envanter sınıflandırıcısı örnek bekler, örnek üretmez.
- Kamera, DVL (main), rüzgâr, pitot, batarya, sızıntı, enkoder örnekleyicileri.
- Tür başına birden fazla montaj.
- Keşif sonucunu profil taslağına bağlayan host adımı. `HydAc06_And_Ac07` testi vardır; Runtime başlangıcı bu servisi çağırmaz.
- Kalibrasyon sonucunu `SensorSample` üzerine yazan uygulayıcı.
- Montaj pozunu (`positionM`, `rotationDeg`) ölçüme uygulayan çerçeve dönüşümü.
- Cihaz kimliği, montaj pozu ve kalibrasyon sürümünü birlikte tutan kayıt.

Korunması gereken sınır: Runtime şu an yalnız `Simulation:Mode=Sim` kabul eder. Donanım sürücüsü eklenmeden bu kapı açılmamalıdır.

---

## 10. Teslim 8 — Sensör bazlı kabul testleri

Tam liste `ARGUS_acceptance.csv`. Araçtan bağımsız testler `Genel` taşır. Eşikler öneridir: dropout sonrası 200 ms içinde örnek kesilmeli; gecikme capture zamanını korumalı; GPS XY gürültüsü truth’tan sapmalı ama 5σ içinde kalmalı; EKF bağlanırsa pencere ortalama NIS, serbestlik derecesine göre %95 ki-kare aralığında olmalı. Kamera, rüzgâr, hava hızı, batarya, enkoder ve DVL için bugün üretim örneği yoktur; testler öneri durumundadır.

Toplam 30 kabul testi `ARGUS_acceptance.csv` içindedir. Kabul testleri projesi `Hydronom.Autonomy.AcceptanceTests` bu ortamda derlenemedi.

---

## 11. Dal bulguları (kendi SHA’ları)

**PR #36 @ `bb94d40c`:** `FaultInjectingSensorBackend.WrapIfTargeted` sim IMU/GPS/depth/LiDAR fabrikalarını sarar (`VehicleProfileSensorMapper.cs` 198+; `Program.RuntimeTelemetry.cs` 213+). ARGUS-011 bu dalda **Fixed In Branch**. Worktree'de `ScheduledSensorFaultInjectionTests` dahil 21 arıza testi geçti. EstimatedOnly sızıntısı ve SilSession truth varışı bu dalda durur (`Program.cs` 548; SilSession `wpReached`).

**PR #37 @ `7e52a5b8`:** ARGUS-001 ve ARGUS-002 EstimatedOnly/varış otoritesi için **Fixed In Branch**. CDSE, kamera, LiDAR tüketimi, donanım sürücüsü değişmemiştir. SilSession `DecisionStateMode` yazmaz; Studio JSON yazar.

**PR #38 @ `ba5f3f65`:** P04 arıza dosyalarını taşır. ARGUS açısından #36 ile aynı sensör farkı.

**Blue Horizon @ `1aed6b47` (yeni uç `d1f5899f`, ARGUS yollarında fark yok):** `SimDvlSensor`, GPS su altı/engel kesmesi, CDSE `HorizontalDeadReckoning`. Mapper DVL montajı arar. Bu SHA’daki profil `sensors.json` dosyalarında `Dvl` satırı yoktur; UUV hâlâ IMU, depth, kamera, sızıntı, bataryadır. Kamera builder’a eklenmemiştir. AutonomyState benzeri yol vardır. ARGUS-018 bu dalda **Fixed In Branch** (`SimGpsSensor.cs` 133–135, `VehicleProfileSensorMapper.cs` 111–112 @ `d1f5899f`); ARGUS-021 açıktır.

**PR #30:** çevrimdışı kimliklendirme. Runtime füzyonuna bağlı değildir.

**P07 @ `b34d1005`:** ARGUS füzyon dosyalarına dokunmaz.

**`development/autonomy-integration` @ `9b0e57db`:** main'e göre ARGUS dosyalarında yalnız `Program.SilRoute.cs` farklıdır; daha dar eski rota. Füzyon veya sürücü düzeltmesi yok.

---

## 12. Testler

Çalıştırılanlar, checkout `main` @ `44c66353`, depo dosyası değiştirilmeden:

| Koşu | Sonuç |
|---|---|
| `Hydronom.Core.Tests` filtresi Fusion/Ekf/DeterministicTime/Sensor | 24 geçti |
| Aynı projenin Ekf/MultiRate/Fusion filtresi | 7 geçti (öncekiyle örtüşür) |
| `Hydronom.Runtime.Tests` filtresi SourceAndCapability/VehicleProfile/Sensor/Commissioning/Fusion/Estim | 21 geçti |
| `Hydronom.Core.FusionSmokeTest` | çıkış 0 |
| `Hydronom.Runtime.SensorSmokeTest` | çıkış 0 |
| `Hydronom.Runtime.CdseDegradedSmokeTest` | çıkış 0; placeholder XY kabulünü doğrular |
| `Hydronom.Simulation.Tests` filtresi Calibrat/Sensor/Fault | 9 geçti |
| HydRust `commissioning_ac05_ac06` (rustc 1.84.0) | 2 geçti |
| `research/intelligence-lab/tests/test_identification.py` | 4 geçti |

Geliştirme dalları (ayrı worktree):

- PR #36 @ `bb94d40c`: Runtime filtresi 31, Simulation 6, Fault filtresi 21 geçti.
- PR #37 @ `7e52a5b8`: Runtime 13, Core 22 geçti.

Çalıştırılmayanlar:

- `Hydronom.Autonomy.AcceptanceTests`: `Hydronom.Studio.Client` bu VM’de `StudioAppViewModel.Vehicles.cs` 121 CS1003 ile derlenmedi. `LangVersion=preview` de aynı hatayı verdi. CI daha önce foundation geçirmişti; bu yerel derleme ortamı farkıdır, test sonucu uydurulmadı.
- Tam çözüm xUnit, 8 saat soak, SIL video, uzun görev kampanyası.
- PR #38 ve Blue Horizon çalışma ağaçlarında test çalıştırılmadı.
- Varsayılan rustc 1.83.0 `hydrust-core` derlemesi `f64::abs` nedeniyle düştü. 1.84.0 ile test geçti.

CI (GitHub check-runs):

- main @ `44c66353`: 2026-12-28 koşusunda foundation ubuntu/windows, rust, intelligence, replay, web başarılı; resilience başarısız. 2026-12-29 12:34 UTC yeniden koşusunda foundation windows **failure**, ubuntu success. Bu ARGUS sensör testinin kendisi değildir; kayıt için yazıldı.
- PR #37: foundation ubuntu success; bir windows koşusu failure, sonraki windows success; rust/dotnet/resilience success.
- PR #36: listelenen işler success (endurance skipped).
- PR #38: bir windows foundation failure, sonraki success; diğerleri success.
- Blue Horizon @ `1aed6b47`: foundation ubuntu ve windows failure. @ `d1f5899f`: web success; foundation ubuntu/windows ve replay inceleme anında `in_progress`.

---

## 13. Korunması gereken kararlar

- `FusionTemporalEvidence`: ölçülemeyen bileşeni ölçüm saymama; kohortta truth izi ile prosedürel örneği karıştırmama.
- `MissionObservabilityGate`: toplu güven 0.45 olsa bile GPS’siz araçta GlobalWaypoint reddi.
- `DualStateSourceRegistry`: EstimatedOnly’de karar okumasının truth’a dokunmaması ve sayaç tutması.
- Sim GPS XY gürültüsü ve truth izi zorunluluğu.
- HydRust envanter kuralı: sessiz sensör “yok” sayılmaz; PWM kanalı motor kanıtı değildir.
- Pasif keşif: tarama sırasında yazma yetkisi yok; seri numarasız ikiz belirsiz.
- Kalibrasyon değerlendiricisinde kalibrasyon/holdout ayrımı.
- Simülasyon kipi kapısı: fiziksel çıkış kapalı.
- `identification.py` içindeki rank/koşul sayısı kontrolü ve ölçülmüş kuvvet şartı.

---

## 14. BÖLÜM 20 — kapsam içi cevaplar

1. **Bugün ne yapabiliyor?** SIL içinde sim IMU, GPS, derinlik/baro ve LiDAR örneği üretir; CDSE ile kestirim telemetrisi yazar; Studio SIL EstimatedOnly karar/kontrol çalıştırabilir. Gerçek sensör okumaz.
2. **Yalnız kod seviyesinde olanlar:** EKF, çok hızlı tampon, pasif keşif, pasif kalibrasyon, kamera sözleşmesi, HydRust envanter sınıflandırıcısı, arşiv sürücüleri.
3. **Runtime’a bağlı olanlar:** sim IMU/GPS/depth/LiDAR, CDSE, state authority, telemetri. Kamera bayrağı runtime seçeneğine yazılır, backend oluşmaz.
8. **Yeni aracı otomatik tanıma:** Bugün profil dosyası seçilir. USB/I2C taraması host’ta yoktur. Hydronom yeni aracı kendiliğinden tanımaz.
9. **Otomatik kalibrasyon:** Yok. `CalibrationId` montaj etiketidir. Pasif kalibrasyon sınıfı testtedir.
10. **Dinamik özellik öğrenme:** Çevrimdışı laboratuvar ölçülmüş kuvvet (`achievedFx`) verildiğinde mutlak kütle ve sürüklemeyi kestirebilir. Runtime bunu kullanmaz. Gerçek araçta yalnız komut ve hareket telemetrisiyle mutlak kütle çıkmaz; tartı veya ölçülmüş kuvvet gerekir.
16. **Hydrocard öncesi:** Sensör zaman damgası, çerçeve, kalibrasyon kimliği ve “örnek yok” sözleşmesi netleşmeli. Bus sürücüsü ile montaj pozu ayrı tutulmalı.
17. **Fiziksel test öncesi ARGUS maddeleri:** EstimatedOnly sızıntısını kapatmak; görev başarısını kestirim/görev otoritesine bağlamak; UUV yatay konum için DVL veya eşdeğeri; kamera/rüzgâr/pitot örnekleri; gerçek sürücü; gözlenebilirlik kapısını varsayılan açmak; sim IMU başlığını gürültüsüz bırakmamak; montaj pozunu ölçüme uygulamak; EKF kullanılacaksa irtifa kusurunu gidermek.
18. **Donanımsız bitebilecekler:** füzyonun EKF’ye bağlanması, LiDAR’ın algıya bağlanması, profildeki eksik örnekleyiciler, arıza enjeksiyonunun main’e alınması, kabul testinin truth sızıntısını ölçmesi.
19. **Yalnız gerçek ölçümle doğrulanacaklar:** bias, manyetik bozulma, DVL dip kilidi, kamera iç parametreleri, montaj pozu, su altı akustik fix.
20. **Yol haritasında unutulanlar:** su altı yatay navigasyon, çoklu aynı tür sensör, pitot’un ayrı örnek olması, rüzgârın ölçülmesi, sensör montaj kolu.
21. **Gereksiz karmaşıklık:** Kullanılmayan EKF/tampon ile canlı CDSE’nin yan yana durması. Önce tek kestirici seçilmeli.
22. **Açık kaynak:** Konum/hız kestirimi için PX4 EKF2, ArduPilot EKF3 veya ROS `robot_localization` yeniden yazılmadan incelenebilir. Bunlar Hydronom’a henüz bağlı değildir.
25. **90 gün sırası:** (1) PR #37 durum yalıtımını main’e almak, (2) SilSession varışını görev otoritesine bağlamak, (3) gözlenebilirlik kapısını açmak, (4) UUV DVL veya yatay konum yokluğunu görev kabulüne yazmak, (5) LiDAR’ı algıya bağlamak, (6) kamera ve pitot örnekleyicisi, (7) tek kestirici seçimi ve EKF kusurlarının giderilmesi, (8) HIL öncesi salt okunur sürücü iskeleti.

---

## 15. Hazırlık (BÖLÜM 21)

| Alt sistem | Seviye | Gerekçe |
|---|---|---|
| Sensör simülasyonu | R4 | Dört sim backend Runtime telemetrisine bağlı; uzun SIL bu koşuda ölçülmedi. |
| Sensör füzyonu | R3 | CDSE canlı; EKF kütüphanede ve irtifa kusuru var; istatistiksel kestirim canlı değil. |
| Otomatik keşif | R2 | Sınıf ve test var; host taramıyor. |
| Kalibrasyon | R2 | Analiz sınıfı var; örneğe uygulanmıyor. |
| Algılama | R2 | Engel listesi senaryo dünya modelinden kopyalanır; LiDAR karara girmez. R3 için gözlenen izin karara girmesi gerekir. |
| Sistem kimliklendirme | R2 | Lab achievedFx ile m,d,q kestirir; Runtime kullanmaz. |
| Sensör donanım hazırlığı | R1 | Aktif sürücü yok. |

Engel algısı senaryo `RuntimeWorldModel` nesnelerinin truth veya main’de fizik konumuna göre kopyalanmasıdır. LiDAR taraması karar zincirine girmez. Bu, sensör algısı değildir. Hazırlık **R2**: dünya modeli prototipi vardır, gözleme dayalı algı yoktur. R3 için LiDAR veya kamera izinin karara girdiği bileşen testi gerekir.

Yüzde verilmedi.

---

## 16. Bulgu özeti

Toplam 25 tekil bulgu: P0 1, P1 11, P2 11, P3 2, P4 0.
Durum: Open 21, Fixed In Branch 4 (ARGUS-001, ARGUS-002, ARGUS-011, ARGUS-018).
ARGUS-021 yalnız Blue Horizon dalına aittir.

| ID | Şiddet | Durum | Başlık |
|---|---|---|---|
| ARGUS-001 | P0 | Fixed In Branch | EstimatedOnly kipinde algı planlama ve görev varışı fizik gerçeğini kullanıyor |
| ARGUS-002 | P1 | Fixed In Branch | SIL oturumu waypoint varışını ve görev ilerletmeyi fizik gerçeğiyle yapıyor |
| ARGUS-003 | P1 | Open | Canlı füzyon ölçüm kopyası; EKF Runtime'da yok; GPS'siz XY yer tutucu kabul ediliyor |
| ARGUS-004 | P1 | Open | LiDAR taraması üretiliyor fakat füzyon ve karar engel listesi onu kullanmıyor |
| ARGUS-005 | P1 | Open | UUV ve Mini ROV kamerayı otonomi için zorunlu işaretliyor; kamera backend oluşmuyor |
| ARGUS-006 | P1 | Open | Yelkin anemometresi Custom kalıyor; yelken kontrolü simülasyon rüzgârını okuyor |
| ARGUS-007 | P1 | Open | VTOL pitot ikinci basınç montajı; mapper tür başına tek basınç sensörü seçiyor |
| ARGUS-008 | P1 | Open | Aktif ağaçta gerçek sensör sürücüsü yok; arşiv ve HydRust envanteri sürücü değil |
| ARGUS-009 | P1 | Open | Pasif keşif ve kalibrasyon sınıfları üretim host başlangıcında çağrılmıyor |
| ARGUS-010 | P1 | Open | Varsayılan Runtime karar politikası fizik gerçeğine izin veriyor ve gözlenebilirlik kapısı kapalı |
| ARGUS-011 | P1 | Fixed In Branch | SensorFaultInjector main Runtime sim backend'lerine bağlı değil |
| ARGUS-012 | P2 | Open | Truth-fed sim IMU jiroskop ve tutumu gürültüsüz kopyalıyor |
| ARGUS-013 | P2 | Open | GNSS ve RTK türleri aynı sim GPS modeline indirgeniyor |
| ARGUS-014 | P2 | Open | Sonar ve görüntüleme sonarı LiDAR backend'ine bağlanıyor |
| ARGUS-015 | P2 | Open | Batarya sızıntı ve enkoder profilleri runtime sensör örneği üretmiyor |
| ARGUS-016 | P2 | Open | CalibrationId montaj etiketidir; kalibrasyon uygulanmaz |
| ARGUS-017 | P2 | Open | Çok hızlı ölçüm tamponu kütüphanede; canlı füzyon hattı kullanmıyor |
| ARGUS-018 | P2 | Fixed In Branch | Sim GPS su altında da fix üretmeye devam ediyor |
| ARGUS-019 | P2 | Open | Kimliklendirme çevrimdışı; Runtime parametreyi kullanmıyor |
| ARGUS-020 | P3 | Open | AutoDiscovery itici geometrisi yüklemesi placeholder |
| ARGUS-021 | P1 | Open | Blue Horizon DVL ekliyor; UUV profilinde DVL yok |
| ARGUS-022 | P2 | Open | EstimatedOnly testi karar truth sayacını ölçüyor; planlama ve görev truth okumasını ölçmüyor |
| ARGUS-023 | P2 | Open | EKF kütüphanesi irtifa örneğini reddediyor ve NIS tutarlılığı yok |
| ARGUS-024 | P2 | Open | Sensör montaj ötelemesi ve dönüşü sim örneğe uygulanmıyor |
| ARGUS-025 | P3 | Open | Harici poz yolu sim kipinde varsayılan kapalı; açılırsa fizik durumunu ezer |

---

## 17. Devam özeti

Sonraki adımlar: Blue Horizon `d1f5899f` CI sonucunu ve DVL/GPS kesmesi testlerini o dalda çalıştırmak; PR #38 worktree testleri; `Hydronom.Studio.Client` derlemesini CI ile aynı SDK'da yeniden deneyip `Hydronom.Autonomy.AcceptanceTests` çalıştırmak; planlama ve görev truth okumasını ölçen bir kabul testi eklemek. Çapraz denetim koordinatör başlatınca yapılacak; bu raporda yapılmış sayılmamalıdır.

Dosyalar:

- `04_ARGUS.md` (bu dosya)
- denetçi teslim dosyası (bu yayın paketine alınmadı): `ARGUS.csv`
- denetçi teslim dosyası (bu yayın paketine alınmadı): `ARGUS_readiness.csv`
- denetçi teslim dosyası (bu yayın paketine alınmadı): `ARGUS_acceptance.csv`
