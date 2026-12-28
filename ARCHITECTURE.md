# Hydronom system architecture / Sistem mimarisi

Hydronom is a platform-neutral civilian autonomy ecosystem. The architecture separates high-level decisions, simulated execution, physical execution, visualization and operations. See the [V2.1 roadmap](docs/architecture/roadmap-v2/README.md) and [current acceptance evidence](docs/architecture/roadmap-v2/R3_R7_AUDIT.md) for implemented scope and remaining requirements.

```mermaid
flowchart TB
    Studio["Studio · local SIL and observations"]
    Web["Web Ops · Gateway"]
    Host["Runtime · decisions and motion targets"]
    State["Estimated state · sensor fusion"]
    Twin["Active Digital Twin · bounded prediction"]
    Sim["Simulation · isolated actuation"]
    Viz["Rust / wgpu · visualization"]
    Gateway["Gateway · telemetry and API"]
    Link["HydroLink · versioned messages"]
    HydRust["HydRust · local execution and veto"]
    Devices["Physical target I/O"]
    Studio --> Host
    Studio --> Viz
    Studio --> Gateway
    Web --> Gateway
    Host --> Gateway
    State --> Host
    Host --> Twin
    Twin --> Host
    Host --> Sim
    Sim --> State
    Host -.-> Link
    Link -.-> HydRust
    HydRust -.-> Devices
```

Solid connections summarize software responsibilities. Dashed connections show the target physical execution boundary, which requires independent hardware acceptance. This diagram does not establish complete production integration.

## Ownership rules / Sorumluluklar

| Layer | Ownership |
|---|---|
| Runtime / Core | High-level mission, fusion, world, safety policy and platform-independent motion intent |
| Simulation | Dynamics, synthetic sensors, faults and isolated simulated actuation |
| Digital Twin / AI | Bounded predictions and advisory or policy-governed decision support |
| Contracts / HydroLink | Versioned communication, identity, validity, time, provenance and message integrity |
| HydRust | Local embedded supervision, transport and target-specific sensor/actuator execution with independent veto |
| Gateway / Studio / Web | Observations, validated operator requests and presentation |
| Rust visualization | Scene decoding and graphical rendering. No authority over motion |
| Data | Run evidence, replay and comparisons |

No UI or AI component receives direct physical output authority. Simulation truth and estimates remain separate. Shadow predictions must not alter decisions. Predictive SIL must show a traceable causal effect within its acceptance scope. Replay must not produce physical outputs.

Gerçek PWM/CAN/UART/SPI/I²C ve diğer donanım işlemleri HydRust hedef adaptörlerine aittir. Hydronom hareket hedefi üretir ve fiziksel sürücüyü bilmeden simülasyon yapabilir. HydroLink taşıma bağımsız ortak sözleşmeyi tanımlar. D315-1/Jetson AGX Orin yalnız referans hedef olup çekirdek için zorunlu değildir.

## Evidence and boundaries / Kanıt ve sınırlar

- [Local Studio route, replay and render](docs/architecture/roadmap-v2/R3_R7_AUDIT.md#doğrulanabilir-girişler)
- [SIL performance measurements and remaining gates](docs/architecture/roadmap-v2/SIL_MEASUREMENTS.md)
- [Cognitive architecture and C01–C10](docs/architecture/COGNITION.md)
- [HydRust](hydrust/README.md) · [HR/1](hydrust/docs/hr1.md) · [Reference target](hydrust/docs/reference-d315.md)
- [Fleet and ground station design](docs/architecture/fleet-ground-station-architecture.md)
- [Architecture decision records](docs/architecture/adr)
- [Historical M00–M09 acceptance gates](docs/architecture/MILESTONE_ACCEPTANCE_M00_M09.md)

The software release gate remains open. Physical output, HIL and field readiness are separate X01–X05 decisions.
