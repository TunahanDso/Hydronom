# Hydronom System Architecture (active direction)

Hydronom is a platform-neutral autonomy architecture. Runtime (C#/.NET) owns sensor fusion, world model, mission, decision, control and simulation; HydRust (Rust) is the portable embedded layer. Hydronom Ops and gateway observe and supervise. Vehicle-specific geometry and capabilities remain profile based.

```text
Sensor adapters / simulation
        ↓
Hydronom C# Runtime (fusion → world → mission → decision → limiter)
        ↕  versioned transport contract (HR/1 foundation)
HydRust no_std core + target-specific RTOS/device adapter
        ↓  [future verified hardware/output layer]
Physical world
```

Jetson AGX Orin 64GB on D315-1 is the reference, not a dependency. Jetson Linux runs the upper-level system; the FreeRTOS-based SPE is a candidate embedded execution target. Alternate targets require adapters. No physical I/O is implemented by the new shared core yet. Current legacy generic C# sensor/serial interfaces remain; archived Pico and Python targets are excluded and disabled. Serial output is opt-in. HR/1 is not backward compatible with retired Pico or the generic legacy COBS interface.

See [HydRust](hydrust/README.md), [reference target and verification gates](hydrust/docs/reference-d315.md), [HR/1](hydrust/docs/hr1.md), and [engineering archive](archive/README.md). The preceding architecture document is preserved under archive/legacy/docs/ARCHITECTURE.md.
