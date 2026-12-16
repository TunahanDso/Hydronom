# Hydronom system architecture / Sistem mimarisi

Hydronom is a platform-neutral civilian autonomy stack. Implemented components are distinguished from design targets.

```text
Studio (Windows / Linux)      Existing Ops / GroundStation
       | read-only v1 status             |
       +---------- Gateway --------------+
                         |
Hydronom Runtime (.NET)  |   fusion, world, mission, decision, control, simulation
                         |
            HR/1 shared codec (foundation; live transport pending)
                         |
HydRust (Rust no_std)        embedded supervision foundation
                         |
       Target-specific Rust device/RTOS adapters (not implemented)
                         |
                 Physical sensors and outputs
```

## Ownership rules / Sorumluluklar

- HydRust: future physical I/O, embedded watchdogs, deterministic timing and device safety; hardware-specific code belongs in Rust target adapters. No C, Python or Pico production targets.
- Hydronom Runtime: high-level autonomy and simulated inputs; no new direct GPIO/PWM/native sensor control. Existing generic host transport is audited separately.
- Contracts: versioned data only, no dependencies on UI or Gateway.
- Gateway: state observations and compatibility APIs. Studio: presentation and supervision; initial release is strictly read-only.
- D315-1 / Jetson AGX Orin 64 GB is a reference only. Linux and SPE/FreeRTOS remain separate execution domains; board BSP and IVC must be verified before live operation.

Studio'nun gerçek Gateway verisi olmayan bir değer göstermesi yasaktır. Fiziksel I/O HydRust'ta olacak; gerçek cihaz bağdaştırıcıları henüz uygulanmadı. Mevcut sentetik ve fiziksel yolların ayrımı sonraki kabul adımıdır. Yeni işlev ancak çalışan kod ve testle aktif ağaca girer.

See [HydRust](hydrust/README.md), [reference target](hydrust/docs/reference-d315.md), [HR/1](hydrust/docs/hr1.md), [Studio](src/Hydronom.Studio/README.md), and [development archive](archive/development/INDEX.md).
