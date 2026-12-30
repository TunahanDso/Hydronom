# HYDRONOM — P10 TEKNİK RAPOR (TR)
## Haberleşme, Sensör Birlikte Çalışabilirliği ve Donanım Hazırlığı

- **Depo:** `https://github.com/TunahanDso/Hydronom`
- **Temel Dal / PR:** `development/crosscurrent-studio-p08` (PR #46, SHA `a1138b83b386d02acfb5bbf86e0d239b80ac1c97`)
- **P10 Geliştirme Dalı:** `development/hardware-communications-p10`
- **Tarih:** 2026-12-30
- **Güvenlik ve Dürüstlük Beyanı:** Bu çalışma kapsamında **hiçbir fiziksel motor çalıştırılmamış**, **hiçbir gerçek araç aktüatörü komutlanmamış** ve **operatör onayı olmadan hiçbir OS seri portu açılmamıştır**. Fiziksel donanım bağlı olmadığı için `L4_PhysicalSensorBench`, `L5_HardwareInTheLoop` ve `L6_FieldValidation` seviyeleri açıkça **`NOT_VERIFIED`** olarak raporlanmıştır.

---

## 1. Donanım ve Haberleşme Envanteri (22 Sensör + 16 Bağlantı)

Tam kaynak kod ve test kanıtlı envanter [`P10_HARDWARE_COMM_INVENTORY.csv`](P10_HARDWARE_COMM_INVENTORY.csv) dosyasında sunulmuştur. Özet dağılım:

### Sensörler (22/22 incelendi)
- **`BENCH_VERIFIED` (L2 kayıtlı yakalama + L3 sanal seri, 5 bileşen):** `GPS/GNSS` (NMEA 0183 GGA/RMC/GSA/GSV + WGS-84→ENU), `IMU` (WitMotion WT901 + Bosch/CEVA BNO085 UART-RVC), `Accelerometer`, `Gyroscope`, `Magnetometer`, `Temperature` (toplam 6 sensör kanalı L2/L3 doğrulanmış; L4 fiziksel bağlı değil).
- **`SIMULATION` (9 bileşen):** `Depth`, `LiDAR`, `Sonar`, `Wheel encoder`, `Motor RPM`, `Battery voltage`, `Current sensor`, `Wind sensor`, `Airspeed`, `ESC telemetry` (toplam 10 bileşen).
- **`CONTRACT_ONLY` (6 bileşen):** `Barometer`, `Pressure`, `Radar`, `DVL`, `Camera`, `Water ingress`.
- **`HARDWARE_VERIFIED`:** **0** (fiziksel cihaz bağlı olmadığı için dürüstçe 0).

### Bağlantı Katmanları (16/16 incelendi)
- **`BENCH_VERIFIED` (4 bileşen):** `UART` (L2/L3 sürücü + L4 korumalı `OsSerialPortByteStreamTransport`), `USB Serial` (8 VID/PID kataloğu + L3 yeniden bağlanma), `TCP` (canlı soketler: `TcpJsonServer`, fail-closed HMAC `CommandServer`, `SignedCommandBridgeServer`, Gateway ingress), `WebSocket` (Gateway canlı akış + auth sınırı).
- **`IMPLEMENTED_UNVERIFIED` (3 bileşen):** `Ethernet`, `Wi-Fi`, `Serial RF` (`SerialRfHydronomPacketTransport` kaynak kodda mevcut, fiziksel iki radyo/NIC testi yapılmadı).
- **`SIMULATION` (2 bileşen):** `LoRa`, `Acoustic modem` (`RealisticFleetLinkChannel` ile fiziksel yayılım, bant genişliği, patlama kaybı ve sualtı/yüzey sınırları doğrulandı).
- **`CONTRACT_ONLY` (4 bileşen):** `I2C`, `SPI`, `CAN`, `UDP`.
- **`NOT_IMPLEMENTED` (3 bileşen):** `CAN FD`, `Bluetooth`, `Satellite communication`.

---

## 2. Ortak Donanım Adaptörü ve Mimari Sınırlar

Aşağıdaki platformdan bağımsız sınıflar `Hydronom.Core` içerisinde oluşturuldu (sıfır `Hydronom.*` dış bağımlılığı, sıfır araç adına göre dallanma; `Hydronom.Runtime` içinde `System.IO.Ports` referansı yok — `Hydronom.Architecture.Tests` 32/32 geçti):

- `src/Hydronom.Core/Sensors/Hardware/HardwareDeviceIdentity.cs`: Cihaz kimliği, sürücü adı/sürümü, USB VID/PID, köken ayrımı (`Simulation`, `Replay`, `Physical`) ve donanım değişimi tespiti için deterministik **SHA-256 parmak izi**.
- `src/Hydronom.Core/Sensors/Hardware/ByteStreamTransports.cs`:
  - `IByteStreamTransport`: L2, L3 ve L4 arasında birebir ortak asenkron bayt akışı arayüzü.
  - `RecordedFileByteStreamTransport` (`L2_RecordedData`, `Replay`): Kayıtlı ham yakalama dosyalarını parçalı okuyarak gerçek sürücüye besler.
  - `InMemoryVirtualSerialTransport` (`L3_VirtualTransport`): Kopma/yeniden bağlanma ve bayt bozulması enjekte edebilen deterministik sanal seri hat; `Physical` kökeni talep edilirse istisna fırlatır.
  - `OsSerialPortByteStreamTransport` (`L4_PhysicalSensorBench`): `explicitOperatorPortApproval: true` olmadan `OpenAsync()` çağrısını fail-closed reddeder.
- `src/Hydronom.Core/Sensors/Hardware/HardwareSensorAdapterBase.cs`: Yaşam döngüsü, otomatik yeniden bağlanma, parmak izi değişim alarmı, checksum/framing sayaçları ve sağlık/tanı anlık görüntüsü.

---

## 3. Uçtan Uca GNSS ve IMU Sürücüleri (L2 ve L3 Aynı Üretim Kodu)

- **GNSS (`Nmea0183Parser.cs`, `LocalEnuProjector.cs`, `NmeaGnssSensorBackend.cs`):**
  - `GGA`, `RMC`, `GSA`, `GSV` cümle ayrıştırma, katı XOR checksum ve yazdırılabilir ASCII denetimi (P08 `gnss_probe.py` kurallarıyla uyumlu).
  - Tam WGS-84 ECEF ↔ Lokal ENU dönüşümü (`< 1e-4 m` gidiş-dönüş hassasiyeti).
- **IMU (`WitMotionProtocolCodec.cs`, `Bno085RvcProtocolCodec.cs`, `HardwareImuSensorBackend.cs`):**
  - Belgelenmiş **WitMotion WT901/JY901** 11 baytlık ikili protokol (`0x55 0x51..0x54/0x59`, ivme/jiro/açı/manyetometre/sıcaklık) ve **Bosch/CEVA BNO085 UART-RVC** 19 baytlık protokol (`0xAA 0xAA`).
  - Akış bozulmasında bayt düzeyinde yeniden senkronizasyon, FLU/FRD/ENU/NED eksen dönüşümü ve cihaza bağlı kalibrasyon uygulaması.
- **Gerçek Füzyon Doğrulaması:** Hem L2 kayıtlı dosya yakalaması hem L3 sanal seri hattı birebir aynı `NmeaGnssSensorBackend` + `WitMotionImuSensorBackend` sınıflarından geçerek doğrudan üretim `GpsImuStateEstimator` bileşenini beslemiş ve geçerli `FusionTemporalEvidence` (`Domain = Replay`) üretmiştir.

---

## 4. Sensör Keşfi, Kalibrasyon ve Zaman Senkronizasyonu

- **Keşif (`HardwareSensorDiscoveryService.cs`):** 8 yaygın USB-UART/GNSS/Pico VID/PID kaydı, ham bayttan protokol tanıma (NMEA / WitMotion / BNO085) ve örnekleme hızı / fiziksel aralık / saat kayması (ppm) / durağanlık / gürültü / donmuş veri (`IsStuck`) analizi.
- **Kalibrasyon (`HardwareCalibrationService.cs`):**
  - Jiroskop sapması (durağanlık şartlı), 6-yüzlü ivmeölçer offset+ölçek, 3B manyetometre sert/yumuşak demir ve yüzey basınç sıfır referansı.
  - Ölçülmemiş parametreleri asla tahmin edilmiş göstermeme (`Unmeasured` / `RequiresIndependentReference`).
  - `HardwareCalibrationStore`: SHA-256 bütünlük doğrulamalı kalıcı depolama, önceki sürüme geri alma (`RollbackToPreviousRevision`) ve **cihaz değiştiğinde otomatik geçersiz kılma (`DEVICE_IDENTITY_CHANGED_CALIBRATION_REJECTED`)**.
  - `OperatorBenchCalibrationWorkflow`: `MotorActuationAllowed == false` sabit kuralı ve zorunlu operatör güvenlik onayı.
- **Zaman Senkronizasyonu (`SensorTimeSynchronizer.cs`):** `Device`, `Capture`, `HostReceive` ve `Fusion` zaman damgaları; ofset, kayma (ppm), gecikme, titreşim (jitter) ve belirsizlik takibi. **9 zorunlu arıza senaryosunun tamamı** otomatik testlerle doğrulandı: (1) gecikmiş/bayat veri, (2) yinelenen veri, (3) gelecek zaman damgası, (4) saat sıçraması/gerilemesi, (5) sensör yeniden başlangıcı, (6) bağlantı kopması, (7) USB yeniden bağlanma, (8) donmuş ölçüm, (9) araçlar arası veri karışması.

---

## 5. Kimlik Doğrulamalı Filo Haberleşmesi ve Gerçekçi RF/Akustik Bağlantı Fiziği

- **Filo Güvenliği (`src/Hydronom.Core/Fleet/Security/FleetMessageSecurity.cs`):**
  - PR #46'nın `FleetWire` / `HydronomEnvelope` mesajlarını standart **HMAC-SHA256** imzalı `SignedFleetMessageEnvelopeV1` zarfıyla sarar.
  - Cihaz kimliği, oturum, tekdüze sıra numarası, replay reddi, geçerlilik süresi, anahtar rotasyonu, anında anahtar/cihaz iptali, sabit yer tutucu anahtar reddi ve tam denetim izi.
  - `SimulationOnly` kimlik bilgileri `PhysicalOperational` modda kesinlikle reddedilir.
  - **Kritik Mimari Kural:** `GrantsCommandAuthority` her zaman `false`, `RequiresLocalSafetyEvaluation` her zaman `true` döner; kimlik doğrulama hiçbir zaman doğrudan aktüatör/komut yetkisi vermez.
- **Bağlantı Fiziği (`src/Hydronom.Simulation/Fleet/RealisticFleetLinkChannel.cs`):**
  - Baud hızı serileştirme süresi, çerçeve ek yükü (`ActualWireBytesTransmitted > PayloadBytesDelivered`), kuyruk gecikmesi, akustik (~1500 m/s) ve RF (~3×10⁸ m/s) yayılım gecikmesi, bağımsız + Gilbert-Elliott patlama (burst) kaybı, kopya/sırasız teslim, yarı-çift yönlü çakışma, ACK/yeniden deneme, enerji muhasebesi (J/Wh) ve düşük bant genişliği öncelikli yük atma.
  - **3 Araçlı Senaryo (Demirağ VTOL + Mavera USV + Derun UUV):** Sualtındaki Derun'da (`z = -12 m`) RF fiziksel olarak engellenir (`RF_BLOCKED_SUBMERGED`); Derun 1200 bps akustik bağlantı üzerinden Mavera'ya iletir (~0.20 s yayılım + ~0.44 s serileştirme), Mavera RF üzerinden Demirağ'a aktarır; Derun yüzeye (`z = 0 m`) çıktığında RF yeniden bağlanır (`ReconnectionCount >= 1`).

---

## 6. Gateway/Runtime P07/PR #44 Hizalaması ve Windows HydRust IPC Ölçümü

- PR #44 (`development/grok-atlas-p07-completion`) bağımsız incelendi ve tekrar üretilmeden, PR #46'nın `FleetTcpOptions`, `FleetIngressHostedService`, `GatewayFleetStore`, `FleetV1Endpoints`, `ControlMissionDirect` ve `ReportActuatorHealth` özelliklerini koruyarak PR #46 tabanına entegre edildi (`c76d40b0`).
- `HydRustHostProcessExecutor` hem özel `hydrust-host-reader` iş parçacığını hem de P07-09 fail-closed aktüatör kapasite doğrulamasını birlikte taşır. Üretim okuma zaman aşımı (**1500 ms**) kesinlikle gevşetilmemiştir.

### Gerçek Windows `hydrust-host.exe` IPC Gecikme Ölçümleri
*Ortam: `Microsoft Windows NT 10.0.26340.0`, 16 çekirdek, `.NET 8.0.34`, Release `hydrust-host.exe`, okuma zaman aşımı bütçesi `1500 ms`*

| Senaryo | Araç Kimliği | Örnek (n) | P50 (ms) | P95 (ms) | P99 (ms) | Maks (ms) | Ort (ms) | Zaman Aşımı | Hata | Temiz Kapanış |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---|
| Tek Host (Mavera USV) | `mavera-usv-2026` | 120 | 0.146 | 0.470 | 1.099 | 1.374 | 0.198 | 0 | 0 | Evet |
| 3 Eşzamanlı Host — Demirağ | `hydronom-vtol-demirag-01` | 80 | 0.149 | 0.367 | 0.636 | 1.445 | 0.189 | 0 | 0 | Evet |
| 3 Eşzamanlı Host — Mavera | `mavera-usv-2026` | 80 | 0.130 | 0.368 | 1.180 | 1.365 | 0.190 | 0 | 0 | Evet |
| 3 Eşzamanlı Host — Derun | `hydronom-uuv-main` | 80 | 0.129 | 0.469 | 0.793 | 1.078 | 0.179 | 0 | 0 | Evet |
| Kapanış Sonrası Yeniden Başlatma | `mavera-usv-2026` | 40 | 0.124 | 0.281 | 0.523 | 0.543 | 0.157 | 0 | 0 | Evet |

---

## 7. Donanım Tezgâhı Çerçevesi (L0..L6) ve Studio Donanım Telemetri Sözleşmesi

- **`HardwareBenchRunner` (`src/Hydronom.Core/Sensors/Hardware/Bench/HardwareBenchRunner.cs`):**
  - `L0_Contract`: **PASSED**
  - `L1_Synthetic`: **PASSED**
  - `L2_RecordedData`: **PASSED**
  - `L3_VirtualTransport`: **PASSED**
  - `L4_PhysicalSensorBench`: **`NOT_VERIFIED`** (fiziksel cihaz bağlı değil)
  - `L5_HardwareInTheLoop`: **`NOT_VERIFIED`**
  - `L6_FieldValidation`: **`NOT_VERIFIED`**
- **Studio Sözleşmesi (`src/Hydronom.Contracts/HardwareSensorTelemetryV1.cs` + `src/Hydronom.Studio.Client/Hardware/HardwareTelemetryClientAdapter.cs`):**
  - Ortak XAML görünümlerine dokunulmadı (UI yerleşimi Şap Şup koordinasyonunda).
  - `Simulation`/`Replay` kökenli verinin `L4..L6` fiziksel doğrulama seviyesi iddia etmesi sözleşme katmanında reddedilir.

---

## 8. Doğrulama Özeti ve Açık Kalan Teknik Eksikler

- **Release Derleme (`Hydronom.sln`, 56 proje, `-p:TreatWarningsAsErrors=true`):** **0 Uyarı, 0 Hata**.
- **Otomatik Testler:** **797/797 GEÇTİ** (Architecture 32, Core 201, Simulation 77, Runtime 103, Security 14, Studio 182, Data 7, FleetSim 129, ProcessEndToEnd 13, HydRust Windows IPC Benchmark 1, HydRust Rust `cargo test` 38) + 4 bağımsız smoke testi (`SensorSmokeTest`, `LifecycleSmokeTest`, `CommunicationPipelineSmokeTest`, `HydRust.ContractSmokeTest`) GEÇTİ.

### Açık Kalan Eksikler (Dürüst Envanter)
1. **L4 Fiziksel Sensör Tezgâhı:** Gerçek USB GNSS (örn. u-blox M8/M9) ve gerçek IMU (WT901 / BNO085) fiziksel olarak bağlanıp operatör onaylı salt-okunur port ile doğrulanmalıdır.
2. **Fiziksel İki-Radyo Serial RF / LoRa ve Akustik Modem:** Gerçek donanımla sahada/tezgâhta test edilmemiştir.
3. **Gömülü Bus Sürücüleri (I2C/SPI/CAN/CAN FD, Barometer, MS5837 Depth, DVL, Physical ESC Telemetry):** C# üst katmanında sözleşme seviyesindedir; gerçek zamanlı donanım I/O sürücüleri HydRust gömülü hedefinde fiziksel donanım aşamasında tamamlanacaktır.
4. **L5 / L6 (Aktüatörsüz Araç Tezgâhı ve Saha Doğrulaması):** Fiziksel platform hazır olduğunda ayrı operatör güvenlik onayıyla yürütülecektir.
