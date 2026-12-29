# Hydronom.Discovery — ARGUS self-discovery and calibration

Independent Phase 02 package for simulated device discovery, hardware inventory, and calibration records. It does not open USB, UART, I2C, SPI, CAN, Ethernet, PWM, or analog hardware, and it does not flash firmware or command motors.

## Run

From the repository root, after a .NET 8 SDK is installed:

```bash
dotnet test src/Hydronom.Discovery/Hydronom.Discovery.sln -c Release
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --discover-simulated --scenario default --seed 20261229 --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --list-inventory --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --show-capabilities --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --run-calibration --seed 20261229 --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --evaluate-calibration --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --show-calibration-history --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --rollback-calibration --device <inventoryKey> --kind ImuBias --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --export-json --out /tmp/hydronom-discovery/report.json --state-dir /tmp/hydronom-discovery
```

Verb aliases `discover`, `inventory`, `capabilities`, `calibrate`, `evaluate`, `history`, `rollback`, and `export` are accepted. Flag names follow the Runtime `--sil-session` style.

## Design

- Inventory fields: identity, type, vendor, product, hardware/firmware revision, transport, capabilities, units, sampling rate, sensor quality, calibration status, confidence, discovery evidence.
- Adapters: USB, UART, I2C, SPI, CAN, Ethernet, HydroLink capability descriptions, plus PWM/analog declaration guards.
- Inputs: simulated devices, recorded HydroLink descriptions, virtual transports, deterministic emulators.
- Calibration kinds: IMU bias, accelerometer offset, magnetometer hard-iron, pressure offset, sensor time offset, coordinate alignment, noise, drift.
- Record states: Candidate, Validated, Rejected, Active, Expired, RolledBack.
- Unmeasured values stay `null`. Insufficient or unobservable windows do not emit fabricated parameters.

Identity rules reuse the production commissioning constraints: OS paths are locators, serial-less twins stay ambiguous, PWM/analog never imply a motor or sensor identity, and HydroLink silent/unknown components stay unidentified.

## Limits

- No physical bus scan, no HIL, no Runtime host wiring.
- UART NMEA without a serial remains unidentified.
- Magnetometer yaw alignment needs a heading reference; otherwise `yawRad` stays null.
- Production `CalibrationId` on Runtime samples is unchanged.

## Integration notes

Şap Şup can later call `DiscoveryEngine` / `CalibrationStore` from a commissioning host. Runtime should continue to load only operator-approved profiles. Adding this project under `src/` requires solution membership, architecture-matrix registration, and smoke-inventory classification; those shared-file updates are kept in a separate commit.
