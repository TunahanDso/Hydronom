# HYDRONOM — P10 TECHNICAL REPORT (EN)
## Communication, Sensor Interoperability and Hardware Readiness

- **Repository:** `https://github.com/TunahanDso/Hydronom`
- **Base Branch / PR:** `development/crosscurrent-studio-p08` (PR #46, SHA `a1138b83b386d02acfb5bbf86e0d239b80ac1c97`)
- **P10 Development Branch:** `development/hardware-communications-p10`
- **Date:** 2026-12-30
- **Safety & Verification Honesty Statement:** Throughout this delivery, **zero physical motors were energized**, **zero real vehicle actuator outputs were issued**, and **zero unapproved OS serial ports were opened**. Because no physical hardware unit was attached in this software/virtual-bench environment, `L4_PhysicalSensorBench`, `L5_HardwareInTheLoop`, and `L6_FieldValidation` are explicitly reported as **`NOT_VERIFIED`**.

---

## 1. Source-Verified Hardware & Communication Inventory (22 Sensors + 16 Links)

The full source- and test-backed inventory is recorded in [`P10_HARDWARE_COMM_INVENTORY.csv`](P10_HARDWARE_COMM_INVENTORY.csv):

### Sensors (22/22 audited)
- **`BENCH_VERIFIED` (L2 recorded capture + L3 virtual serial, 6 channels):** `GPS/GNSS` (NMEA 0183 GGA/RMC/GSA/GSV + WGS-84→Local ENU), `IMU` (WitMotion WT901 + Bosch/CEVA BNO085 UART-RVC), `Accelerometer`, `Gyroscope`, `Magnetometer`, `Temperature`. (Physical L4 hardware remains `NOT_VERIFIED`.)
- **`SIMULATION` (10 channels):** `Depth`, `LiDAR`, `Sonar`, `Wheel encoder`, `Motor RPM`, `Battery voltage`, `Current sensor`, `Wind sensor`, `Airspeed`, `ESC telemetry`.
- **`CONTRACT_ONLY` (6 channels):** `Barometer`, `Pressure`, `Radar`, `DVL`, `Camera`, `Water ingress`.
- **`HARDWARE_VERIFIED`:** **0** (honestly 0 without attached physical hardware).

### Communication Links (16/16 audited)
- **`BENCH_VERIFIED` (4 links):** `UART`, `USB Serial`, `TCP` (live OS sockets for telemetry, fail-closed HMAC `CommandServer`, `SignedCommandBridgeServer`, Gateway TCP ingress), `WebSocket`.
- **`IMPLEMENTED_UNVERIFIED` (3 links):** `Ethernet`, `Wi-Fi`, `Serial RF` (`SerialRfHydronomPacketTransport` implemented; physical two-radio/NIC RF bench test not executed).
- **`SIMULATION` (2 links):** `LoRa`, `Acoustic modem` (physically grounded `RealisticFleetLinkChannel` verified).
- **`CONTRACT_ONLY` (4 links):** `I2C`, `SPI`, `CAN`, `UDP`.
- **`NOT_IMPLEMENTED` (3 links):** `CAN FD`, `Bluetooth`, `Satellite communication`.

---

## 2. Common Hardware Adapter & Layer Integrity

Implemented cleanly in `Hydronom.Core` (zero `Hydronom.*` dependencies, zero vehicle-name branching, zero `System.IO.Ports` references in `Hydronom.Runtime` — verified by `Hydronom.Architecture.Tests` 32/32):

- `src/Hydronom.Core/Sensors/Hardware/HardwareDeviceIdentity.cs`: Device identity, driver metadata, USB VID/PID, strict provenance (`Simulation`, `Replay`, `Physical`), and deterministic **SHA-256 hardware unit fingerprint** for swap detection.
- `src/Hydronom.Core/Sensors/Hardware/ByteStreamTransports.cs`:
  - `IByteStreamTransport`: Unified async byte-stream contract shared identically across L2, L3, and L4.
  - `RecordedFileByteStreamTransport` (`L2_RecordedData`, `Replay`).
  - `InMemoryVirtualSerialTransport` (`L3_VirtualTransport`, blocks spoofing `Physical` provenance, supports chunking, corruption, disconnect/reconnect).
  - `OsSerialPortByteStreamTransport` (`L4_PhysicalSensorBench`, fails closed on `OpenAsync()` unless `explicitOperatorPortApproval: true`).
- `src/Hydronom.Core/Sensors/Hardware/HardwareSensorAdapterBase.cs`: Lifecycle, reconnect management, device-swap alarm, checksum/framing error counters, and health diagnostics.

---

## 3. End-to-End GNSS & IMU Drivers (Identical Driver Code Across L2 and L3)

- **GNSS (`Nmea0183Parser.cs`, `LocalEnuProjector.cs`, `NmeaGnssSensorBackend.cs`):** Strict NMEA 0183 GGA, RMC, GSA, GSV parsing with XOR checksum & printable-ASCII guard (consistent with P08 `gnss_probe.py`), plus WGS-84 ECEF ↔ Local ENU projection (`< 1e-4 m` round-trip).
- **IMU (`WitMotionProtocolCodec.cs`, `Bno085RvcProtocolCodec.cs`, `HardwareImuSensorBackend.cs`):** Documented **WitMotion WT901/JY901** 11-byte binary protocol (`0x55 0x51..0x54/0x59`) and **Bosch/CEVA BNO085 UART-RVC** 19-byte protocol (`0xAA 0xAA`) with stream resync on garbage bytes, FLU/FRD/ENU/NED axis conversion, and device-bound calibration.
- **Real Fusion Verification:** Identical production GNSS + IMU driver instances executed over both L2 recorded files and L3 virtual serial pipes, feeding `GpsImuStateEstimator` directly and producing valid `FusionTemporalEvidence` (`Domain = Replay`) with matching ENU coordinates.

---

## 4. Discovery, Calibration & Time Synchronization

- **Discovery (`HardwareSensorDiscoveryService.cs`):** 8 known USB VID/PID entries, checksum-verified raw-byte protocol recognizer (NMEA / WitMotion / BNO085), and signal quality characterization (rate, range, clock drift ppm, noise, stationary, stuck detection).
- **Calibration (`HardwareCalibrationService.cs`):** Stationary gyro bias, 6-face accelerometer offset/scale, 3D magnetometer hard/soft-iron, and surface pressure zeroing. Unmeasured parameters remain `Unmeasured` / `RequiresIndependentReference`. `HardwareCalibrationStore` enforces SHA-256 integrity, revision rollback, and automatic rejection on device swap (`DEVICE_IDENTITY_CHANGED_CALIBRATION_REJECTED`). `OperatorBenchCalibrationWorkflow` enforces `MotorActuationAllowed == false` and explicit operator safety approval.
- **Time Synchronization (`SensorTimeSynchronizer.cs`):** Tracks `Device`, `Capture`, `HostReceive`, and `Fusion` timestamps, offset, drift (ppm), latency, jitter, and uncertainty; verified against **all 9 required fault cases** (stale/delayed, duplicate, future skew, clock jump/regression, sensor restart, connection drop, USB reconnect, stuck measurement, and cross-vehicle contamination).

---

## 5. Authenticated Fleet Communication & Realistic RF/Acoustic Link Physics

- **Authenticated Fleet Messaging (`src/Hydronom.Core/Fleet/Security/FleetMessageSecurity.cs`):** Wraps PR #46's typed `FleetWire` / `HydronomEnvelope` messages in standard **HMAC-SHA256** `SignedFleetMessageEnvelopeV1` with device identity, session, monotonic sequence, replay/expiry/tamper rejection, key rotation, instant key/device revocation, placeholder-key blocking, audit trail, and strict `SimulationOnly` vs `PhysicalOperational` credential isolation. `GrantsCommandAuthority` is permanently `false`; local safety evaluation remains mandatory.
- **Realistic Link Physics (`src/Hydronom.Simulation/Fleet/RealisticFleetLinkChannel.cs`):** Models baud-rate serialization, wire framing overhead, queue delay, RF (`~3e8 m/s`) vs underwater acoustic (`~1500 m/s`) propagation delay, independent + Gilbert-Elliott burst loss, duplicates, out-of-order arrivals, half-duplex blocking, ACK/retry, transmission energy (J/Wh), reconnection tracking, and low-bandwidth priority shedding. Verified in a **3-vehicle scenario (Demirağ VTOL + Mavera USV + Derun UUV)**: submerged Derun (`z = -12 m`) is physically blocked from RF (`RF_BLOCKED_SUBMERGED`), communicates acoustically to Mavera (`~0.20 s` propagation + `~0.44 s` serialization at 1200 bps), Mavera relays over RF to Demirağ, and Derun reconnects RF upon surfacing (`z = 0 m`).

---

## 6. Gateway/Runtime P07 Alignment & Windows HydRust IPC Benchmark

- Audited PR #44 (`development/grok-atlas-p07-completion`) and integrated its Gateway/Runtime security, command bridge, rate limiter, operator lease, persistent audit, telemetry integrity, and P07-09 actuator capacity validation cleanly onto PR #46 while preserving 100% of PR #46's `Fleet*`, `ControlMissionDirect`, and `ReportActuatorHealth` capabilities (`c76d40b0`).
- `HydRustHostProcessExecutor` runs with the dedicated `hydrust-host-reader` thread and retains the unmodified production **1500 ms** read timeout.

### Measured Windows `hydrust-host.exe` IPC Latency
*Host: `Microsoft Windows NT 10.0.26340.0`, 16 cores, `.NET 8.0.34`, Release `hydrust-host.exe`, read timeout budget `1500 ms`*

| Scenario | Vehicle ID | Samples (n) | P50 (ms) | P95 (ms) | P99 (ms) | Max (ms) | Mean (ms) | Timeouts | Faults | Clean Shutdown |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---|
| Single Host (Mavera USV) | `mavera-usv-2026` | 120 | 0.146 | 0.470 | 1.099 | 1.374 | 0.198 | 0 | 0 | Yes |
| 3 Concurrent Hosts — Demirağ | `hydronom-vtol-demirag-01` | 80 | 0.149 | 0.367 | 0.636 | 1.445 | 0.189 | 0 | 0 | Yes |
| 3 Concurrent Hosts — Mavera | `mavera-usv-2026` | 80 | 0.130 | 0.368 | 1.180 | 1.365 | 0.190 | 0 | 0 | Yes |
| 3 Concurrent Hosts — Derun | `hydronom-uuv-main` | 80 | 0.129 | 0.469 | 0.793 | 1.078 | 0.179 | 0 | 0 | Yes |
| Clean Shutdown + Restart | `mavera-usv-2026` | 40 | 0.124 | 0.281 | 0.523 | 0.543 | 0.157 | 0 | 0 | Yes |

---

## 7. Hardware Bench Framework (L0..L6) & Studio Hardware Telemetry Contract

- **`HardwareBenchRunner`:** `L0_Contract` **PASSED**, `L1_Synthetic` **PASSED**, `L2_RecordedData` **PASSED**, `L3_VirtualTransport` **PASSED**; `L4_PhysicalSensorBench`, `L5_HardwareInTheLoop`, `L6_FieldValidation` = **`NOT_VERIFIED`**.
- **Versioned Studio Contract (`HardwareSensorTelemetryV1` + `HardwareTelemetryClientAdapter`):** Delivered cleanly in `Hydronom.Contracts` and `Hydronom.Studio.Client` without modifying shared Studio XAML views; strictly blocks non-physical provenance from claiming L4..L6 physical verification.

---

## 8. Verification Summary & Open Gaps

- **Full Solution Build (`Hydronom.sln`, 56 projects, Release, `-p:TreatWarningsAsErrors=true`):** **0 Warnings, 0 Errors**.
- **Automated Tests:** **797/797 PASSED** (`Architecture` 32, `Core` 201, `Simulation` 77, `Runtime` 103, `Security` 14, `Studio` 182, `Data` 7, `FleetSim` 129, `ProcessEndToEnd` 13, `P10HydRustWindowsIpcBenchmark` 1, `HydRust cargo test` 38) + 4 standalone smoke tests (`SensorSmokeTest`, `LifecycleSmokeTest`, `CommunicationPipelineSmokeTest`, `HydRust.ContractSmokeTest`) PASSED.

### Open Technical Gaps (Honest Inventory)
1. **L4 Physical Sensor Bench:** Connect operator-approved physical USB GNSS (e.g., u-blox M8/M9) and physical IMU (WT901 / BNO085) for live read-only bench verification.
2. **Physical RF / LoRa & Acoustic Modem Hardware:** Bench-test two-radio `SerialRfHydronomPacketTransport` and integrate real acoustic modem vendor framing.
3. **Embedded Bus Drivers (I2C/SPI/CAN/CAN FD, Barometer, MS5837 Depth, DVL, Physical ESC Telemetry):** Implement on the HydRust embedded target HAL during physical bring-up.
4. **L5 / L6 Physical HIL & Field Validation:** Execute only after L4 sign-off under explicit operator safety control.
