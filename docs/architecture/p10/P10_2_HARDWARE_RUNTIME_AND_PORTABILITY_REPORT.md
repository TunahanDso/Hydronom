# HYDRONOM — P10.2 TEKNİK VE MİMARİ RAPOR
## Hardware Runtime Integration, Sensor Intelligence & Communication Infrastructure

- **Depo:** `https://github.com/TunahanDso/Hydronom`
- **PR:** `#48` (`development/hardware-communications-p10`, temel dal: `development/crosscurrent-studio-p08` @ `a1138b83`)
- **Önceki İncelenen Commit:** `03e6553ce2f0dab927e9d8a2662328ee305316ae`
- **Tarih:** 2026-12-30
- **Güvenlik ve Dürüstlük Beyanı:** Hiçbir fiziksel motor sürülmemiş, hiçbir aktüatör çıkışı verilmemiş, operatör onaysız OS seri portu açılmamıştır. Sentetik veriler hiçbir koşulda fiziksel donanım kanıtı kabul edilmez (`PhysicalBenchVerified = false`, `FieldVerified = false`).

---

## 1. P10 Bağımsız Denetim Bulgularının Kapatılması (P10.2-01 .. P10.2-03)

### P10.2-01 — Gerçek Salt-Okunur L4 Bench Runner (`HardwareBenchRunner.cs`)
- `RunReadOnlyL4PhysicalBenchAsync(L4PhysicalBenchRequest, ...)` eklendi.
- Gereksinimler: `ExplicitOperatorApproval = true`, `OperatorId`, belirli port/baud/protokol seçimi, okuma zaman aşımı (`ReadTimeoutMs`), hedef örnek sayısı (`TargetSampleCount`), geçerli paket oranı (`ValidPacketRate01`), ölçülen frekans (`MeasuredFrequencyHz`), cihaz kimliği ve SHA-256 parmak izi, veri bütünlüğü, tekdüze UTC zaman damgası doğrulaması, fiziksel ölçüm tutarlılığı, bağlantı kopması tespiti (`DisconnectDetected`), `finally` içinde güvenli kapatma (`SafeCleanupCompleted`) ve makine tarafından okunabilir JSON (`L4PhysicalBenchReport.ToJson()`).
- `BytesWrittenToDevice == 0` ve `MotorActuationAllowed == false` zorunlu sabitlerdir. Fiziksel cihaz bağlı olmadığında veya onay verilmediğinde sonuç **`NotVerified`** döner ve sanal transport asla `PhysicalHardwareVerified = true` işaretleyemez.

### P10.2-02 — 7 Seviyeli Veri Kökeni Ayrımı ve Gerçek Kayıt İçeri Alma (`HardwareEvidenceProvenance.cs`)
- `HardwareEvidenceSource`: `SyntheticFixture`, `SyntheticFileReplay`, `RecordedPhysicalCapture`, `VirtualTransport`, `PhysicalSensor`, `HardwareInTheLoop`, `FieldMeasurement`.
- `HardwareEvidenceSourceGuards.ThrowIfSyntheticClaimsPhysical(...)`: sentetik veya sanal verilerin L4–L6 iddia etmesini çalışma zamanında reddeder.
- `RecordedCaptureImporter` + `RecordedCaptureManifestV1`: kullanıcının ileride sağlayacağı gerçek NMEA/UBX/WT901/BNO085/TFmini-S kayıtlarının SHA-256 doğrulamalı manifest ile doğrudan üretim sürücülerine beslenmesini sağlar.

### P10.2-03 — ARAZİ Regresyonu ve HydRust Windows IPC Stres Ölçümleri
*Ortam: `Microsoft Windows NT 10.0.26340.0`, 16 çekirdek, `.NET 8.0.34`, Release `hydrust-host.exe`, üretim okuma zaman aşımı `1500 ms` (Gevşetilmedi!)*

- **Orijinal Başarısız Test:** `CapabilityTargetAndHydRustTrackingTests.HydF05_04_ThreeVehicleClasses_StepAndTurnTrackingThroughRealHydRustHost_MeetBudgetsAndRejectUnsupportedAxes` (`hydronom_ugv_arazi_ref` dahil) — **GEÇTİ (3 s, 0 zaman aşımı)**.
- **Kök Neden Teyidi:** Önceki `HYDRUST_HOST_READ_TIMEOUT` hatası, Windows anonim borularında `ReadAsync` çağrısının iş parçacığı havuzunu beklemesi kaynaklıydı; `HydRustHostProcessExecutor` içindeki özel `hydrust-host-reader` iş parçacığı ile hem 8 çekirdekli yapay CPU yükü altında hem de 1000 adımlık kesintisiz IPC akışında **0 zaman aşımı** ve **0 kontrol döngüsü bütçe aşımı** gözlemlenmiştir.

| Senaryo | Araç | n | CPU İşçi | P50 (ms) | P95 (ms) | P99 (ms) | P99.9 (ms) | Maks (ms) | Zaman Aşımı | 20ms Aşım | 2ms Aşım | WS (MB) |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| ARAZİ Tek Host (Düşük CPU) | `hydronom-ugv-arazi-ref` | 120 | 0 | 0.154 | 1.112 | 3.392 | 4.214 | 4.278 | 0 | 0 | 0 | 81.1 |
| Mavera Tek Host (Düşük CPU) | `mavera-usv-2026` | 120 | 0 | 0.159 | 3.314 | 5.527 | 17.277 | 18.856 | 0 | 0 | 0 | 82.6 |
| 3 Eşzamanlı — Demirağ | `hydronom-vtol-demirag-01` | 80 | 0 | 0.181 | 1.323 | 1.869 | 2.852 | 2.961 | 0 | 0 | 0 | 85.8 |
| 3 Eşzamanlı — Mavera | `mavera-usv-2026` | 80 | 0 | 0.179 | 4.359 | 9.968 | 14.847 | 15.390 | 0 | 0 | 0 | 85.8 |
| 3 Eşzamanlı — Derun | `hydronom-uuv-main` | 80 | 0 | 0.169 | 3.648 | 5.620 | 7.237 | 7.416 | 0 | 0 | 0 | 85.8 |
| ARAZİ Kontrollü Yüksek CPU | `hydronom-ugv-arazi-ref` | 120 | 8 | 0.935 | 3.163 | 3.950 | 4.391 | 4.450 | 0 | 0 | 0 | 87.8 |
| ARAZİ Uzun Süreli Akış | `hydronom-ugv-arazi-ref` | 1000 | 0 | 0.148 | 1.751 | 4.851 | 7.619 | 8.447 | 0 | 0 | 0 | 88.1 |
| ARAZİ Temiz Kapanış + Restart | `hydronom-ugv-arazi-ref` | 40 | 0 | 0.130 | 0.550 | 2.103 | 2.126 | 2.129 | 0 | 0 | 0 | 88.4 |
| Beklenmedik Süreç Kapanması | `hydronom-ugv-arazi-ref` | — | 0 | — | — | — | — | — | 0 | — | — | Fail-Closed (`FaultLatched=true`, 0 N, C# fallback=false) |

---

## 2. Gerçek Runtime Donanım Zinciri (`HardwareRuntimePipeline.cs`)

`src/Hydronom.Runtime/Sensors/Hardware/HardwareRuntimePipeline.cs` üretim zincirinin tamamını `CSharpSensorRuntime`, `GpsImuStateEstimator` ve `StateAuthorityManager` üzerinden uçtan uca çalıştırır:

```
MultiBusHardwareDiscoveryManager (11 Bus, Salt-Okunur)
  → HardwareDeviceIdentity (SHA-256 Parmak İzi)
  → UniversalSensorRegistry.SelectBestDriverForProtocol (Sürücü Seçimi)
  → NmeaGnss / UbxGnss / WitMotion / Bno085 / Ms5837 / TfminiS → CSharpSensorRuntime.AddBackend()
  → SensorTimeSynchronizer (9 Zaman Arızası Koruması)
  → CalibrationLifecycleManager (10 Durumlu Kalibrasyon)
  → SensorHealthMonitor (12 Arıza Algılaması)
  → SensorSample (Yalnızca Güvenilir Örnekler)
  → GpsImuStateEstimator (Fusion + FusionTemporalEvidence)
  → StateAuthorityManager (VehicleOperationalState)
  → HardwareSensorSuiteSnapshotV1 → Gateway (/api/v1/hardware/telemetry) → Studio (HardwareTelemetryClientAdapter)
```

---

## 3. Genişletilmiş Protokol Sürücüleri ve Değerlendirme (Bölüm 5)

| Protokol / Sensör | Durum | Kaynak Dosya | Doğrulama |
|---|---|---|---|
| **NMEA 0183** | Üretim Sürücüsü (L2/L3) | `Nmea0183Parser.cs`, `NmeaGnssSensorBackend.cs` | GGA/RMC/GSA/GSV + XOR + WGS-84→ENU |
| **u-blox UBX** | Üretim Sürücüsü (L2/L3) | `UbxProtocolCodec.cs`, `UbxGnssSensorBackend.cs` | `NAV-PVT` (RTK Float/Fixed) + `MON-VER` + Fletcher-8 |
| **WitMotion WT901** | Üretim Sürücüsü (L2/L3) | `WitMotionProtocolCodec.cs`, `HardwareImuSensorBackend.cs` | 11B 9-DOF+Temp + akış resync + FLU |
| **BNO085 UART-RVC** | Üretim Sürücüsü (L2/L3) | `Bno085RvcProtocolCodec.cs`, `HardwareImuSensorBackend.cs` | 19B `0xAA 0xAA` + akış resync |
| **MS5837-30BA/02BA** | Üretim Sürücüsü (L3 Virtual I2C) | `Ms5837AndBmp280Codecs.cs` | TE datasheet PROM CRC-4 + 2. derece telafi + derinlik |
| **BMP280 / BME280** | Üretim Kodeği (L3) | `Ms5837AndBmp280Codecs.cs` | Bosch Section 8.2 referans vektörü (`25.08°C`, `100653 Pa`) |
| **INA226 (INA219 ailesi)** | Üretim Monitörü (L3 Virtual I2C) | `Ina226PowerCodec.cs` | TI `0x5449`/`0x2260` kimlik + CAL + V/I/W |
| **Benewake TFmini-S** | Üretim Sürücüsü (L2/L3) | `TfminiSProtocolCodec.cs` | 9B `0x59 0x59` + sinyal gücü `<100` koruması |
| **BNO055 / MPU6050 / ICM-20948** | Değerlendirildi — HydRust Gömülü HAL | `UniversalSensorRegistry.cs` | Gerçek zamanlı I2C/SPI okuma HydRust MCU katmanına ayrıldı |
| **RPLIDAR** | Değerlendirildi — Sözleşme + Sim/TCP | `UniversalSensorRegistry.cs`, `SimLidarSensorBackend.cs` | Fiziksel 2B tarama sürücüsü donanım tezgâhında eklenecek |

---

## 4. Hedef Donanım Taşınabilirlik ve Sorumluluk Sınırı (Bölüm 11)

### Sorumluluk Ayrımı
- **.NET Runtime (`Hydronom.Core` / `Hydronom.Runtime` / `Gateway`):** Üst seviye algılama, füzyon, dünya modeli, görev planlama, aktif dijital ikiz, kalibrasyon yaşam döngüsü, sağlık denetimi, USB/UART seri GNSS/IMU yüksek seviye sürücüleri (`IByteStreamTransport` üzerinden Core'da izole) ve operasyon telemetrisi.
- **HydRust Gömülü Katmanı (`hydrust/crates/hydrust-core`, `no_std`):** Gerçek zamanlı kontrol, aktüatör tahsisi, yerel güvenlik vetosu, bağımsız failsafe, PWM/DShot/CAN motor sürücüleri, yüksek hızlı I2C/SPI IMU/basınç/ADC/sızıntı GPIO kesmeleri.

| Hedef Platform | Mimari / OS | Görev Katmanı | Derleme Durumu | Simülasyon / SIL | Fiziksel Doğrulama | Notlar |
|---|---|---|---|---|---|---|
| **Windows x64** | x86_64 / Windows | .NET 8 Runtime + Studio + HydRust Host | **Doğrulandı** (Yerel + CI) | **Doğrulandı** (ARAZİ/Mavera/Derun/Demirağ) | **NOT_VERIFIED** | `System.IO.Ports` COM adaptörü Core'da izole |
| **Linux x64** | x86_64 / Ubuntu | .NET 8 Runtime + Gateway + HydRust Host | **Doğrulandı** (GitHub Actions CI) | **Doğrulandı** (CI Foundation/Resilience/Replay) | **NOT_VERIFIED** | `/dev/ttyUSB*`, `/dev/ttyACM*` için `OsSerialPortByteStreamTransport` uyumlu |
| **Linux ARM64** | aarch64 / Linux | .NET 8 Runtime + HydRust Host | **Hedef Uyumlu** (`net8.0` taşınabilir, ARM64 CI yok) | **NOT_VERIFIED** (ARM64 koşucu yok) | **NOT_VERIFIED** | Native bağımlılık yok; `libudev`/serial grup izni gerekir |
| **Raspberry Pi 5** | aarch64 / Linux | Görev bilgisayarı (.NET 8) + UART/USB | **Hedef Uyumlu** (Doğrulanmadı) | **NOT_VERIFIED** | **NOT_VERIFIED** | `/dev/i2c-1` için ince `LinuxI2cRegisterBus : II2cRegisterBus` adaptörü hazır soyutlamaya oturur |
| **Jetson Orin Nano** | aarch64 / Ubuntu | Görev + Görüntü/AI (.NET 8 + CUDA dış) | **Hedef Uyumlu** (Doğrulanmadı) | **NOT_VERIFIED** | **NOT_VERIFIED** | Kamera/AI işleme Core dışı süreç olarak ayrılmıştır |
| **Intel N200** | x86_64 / Linux-Win | Görev bilgisayarı (.NET 8 + Gateway) | **Doğrulandı (x64)** | **Doğrulandı (x64)** | **NOT_VERIFIED** | Düşük TDP x64; mevcut x64 çıktıları doğrudan çalışır |
| **STM32 Hydrocard** | ARM Cortex-M (`no_std`) | **Yalnızca HydRust** (Kontrol + Veto + I/O) | `hydrust-core` `no_std` sözleşmesi **Doğrulandı** | **Doğrulandı** (`hydrust-host` SIL) | **NOT_VERIFIED** | .NET çalışmaz; HydroLink HR/2 UART/CAN üzerinden bağlanır |

---

## 5. Claude ve Pıt Pıt ile Ortak Dosyalar ve Çakışma İzolasyonu

- **Pıt Pıt (PR #47 — `development/cooperative-intelligence-p11`):**
  - `FleetChannel.cs`, `FleetSim`, `FleetView.axaml*`, `CooperativeOperation.cs` dosyalarına **hiç dokunulmadı** (0 çakışma!).
  - `FleetChannelBridgeAdapter.cs` tamamen yeni dosya olarak eklendi.
- **Claude (`development/crosscurrent-studio-p08` / P09):**
  - Studio XAML görünümleri, `AdvancedTaskManager`, `AdvancedDecision` ve hareket kontrol politikalarına **hiç dokunulmadı**.
  - P10.2 içinde paylaşılan tek dosya: `src/HydronomOps.Gateway/Program.cs` (yalnızca **+2 satır**, ayrı `d96e23d0` commit'inde izole edildi).
  - P10 (önceki faz) ile PR #44'ten alınan paylaşılan dosyalar: `CommandServer.cs`, `HydRustHostProcessExecutor.cs`, `Hydronom.Runtime/Program.cs`, `HydronomOps.Gateway/Program.cs`.
