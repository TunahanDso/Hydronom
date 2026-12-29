# Hydronom.Discovery — Self-Discovery and Calibration

Independent Phase 02 package. Discovery talks to deterministic virtual transports at byte/frame level. It does not open real USB, UART, I2C, SPI, CAN, Ethernet, PWM, or analog hardware, and it does not flash firmware or command motors.

## Reuse

This package references `Hydronom.Contracts` and uses `HydroLinkCapabilityPageV2`, `HydroLinkCapabilityPageAssemblerV2`, `EvidenceProvenanceKind`, and `ComponentHealthCodeV1`.

Runtime commissioning types (`PassiveDeviceDiscoveryService`, `PassiveSensorCalibrationService`, `HardwareTargetCatalog`) live in the `Hydronom.Runtime` executable. Referencing that executable from this package is impractical, so those classes are not linked. Their rules are restated here: OS paths are not identity, serial-less twins stay ambiguous, PWM/analog never imply a motor, and passive discovery never grants write authority.

## Run

```bash
dotnet test src/Hydronom.Discovery/Hydronom.Discovery.sln -c Release
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --discover-simulated --scenario default --seed 20261229 --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --list-inventory --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --show-capabilities --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --run-calibration --seed 20261229 --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --evaluate-calibration --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --activate-calibration --device <inventoryKey> --kind ImuBias --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --show-calibration-history --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --rollback-calibration --device <inventoryKey> --kind ImuBias --state-dir /tmp/hydronom-discovery
dotnet run --project src/Hydronom.Discovery/Hydronom.Discovery.csproj -c Release -- --export-json --out /tmp/hydronom-discovery/report.json --state-dir /tmp/hydronom-discovery
```

`--evaluate-calibration` leaves records `Validated`. Activation is operator opt-in (`--activate-calibration`, or `--evaluate-calibration --activate`). Runtime should keep operator approval as the default.

## Design

- USB: device and string descriptors on the wire. Port is the bus address. USB-serial bridges identify the bridge, not the hidden sensor.
- WHO_AM_I plus I2C address or SPI chip-select is type identification only. A per-unit UID must be read over the protocol.
- HydroLink capability pages have no UID; identity stays null. Kind/bus/unit/flags follow the verified HR/2 code table.
- Recorded HydroLink pages load from `Fixtures/recorded-hydrolink-pages.json`.
- Inventory and calibration records carry `SimulatedVirtual`, `RecordedDescription`, or `SyntheticCalibration` origin.
- UART: passive listen, NMEA checksum parse, UBX unique-ID parse, baud mismatch stays unidentified.
- I2C: address scan, WHO_AM_I register read, address conflict.
- SPI: chip-select plus WHO_AM_I.
- CAN: GetNodeInfo persistent UID; dynamic node ID is only a locator.
- Ethernet: service announcement frames.
- HydroLink: real `HydroLinkCapabilityPageV2` wire pages.
- PWM/analog: declared channels only.
- Unknown signatures stay unidentified. Unmeasured fields stay null.

Calibration estimates on one window and validates on an independent holdout by applying candidate parameters and measuring residual. Missing holdout is rejected. Uncertainty comes from sample statistics or regression standard errors.

## Limits

- No physical bus scan, no HIL, no Runtime host wiring.
- NMEA without a serial remains unidentified.
- Magnetometer yaw alignment needs a heading reference.

## Integration notes

Şap Şup can later call `DiscoveryEngine` / `CalibrationStore` from a commissioning host. Runtime should load only operator-approved profiles. Architecture matrix registration of the Contracts reference is a separate commit.
