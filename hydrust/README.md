# HydRust — portable embedded foundation

HydRust is the Rust embedded layer of Hydronom, not an application tied to Pico or Jetson.
The D315-1 + Jetson AGX Orin 64GB is the reference development target, not a required dependency.

| Layer | Responsibility | Status |
|---|---|---|
| hydrust-core | bounded HR/1 codec, monotonic link supervision, no_std | implemented; host and Armv7-R CI passed |
| host example | deterministic link timeout demonstration, no I/O | implemented |
| Linux AArch64 adapter | device discovery, IVC transport, timestamping, diagnostics | next |
| Cortex-R5/SPE adapter | FreeRTOS FSP integration, independent local supervision | planned, BSP validation needed |
| Other RTOS / MCU | alternative adapters implementing identical contracts | planned |
| Runtime (C#) | world, mission, decisions, safety limiter, vehicle profiles | existing |
| C# HR/1 codec | shared envelope and cross-language vector | contract smoke test passed; not connected to live actuation |

## Run locally

```sh
cargo test --manifest-path hydrust/Cargo.toml --locked
cargo run --manifest-path hydrust/Cargo.toml --example host_link --locked
cargo check --manifest-path hydrust/Cargo.toml --target armv7r-none-eabi --locked
dotnet run --project tests/Hydronom.HydRust.ContractSmokeTest
```

For cross-check, first install the Rust target with `rustup target add armv7r-none-eabi`. That is only a no_std architecture compile check; it is not a Jetson SPE firmware image. The current crate has no external crates, allocator, device access or actuator control.

HR/1 is a new protocol, not the retired HY/Pico/COBS protocol. Exact envelope, CRC and limitations: [protocol](docs/hr1.md).
Reference target and acceptance gates: [D315-1](docs/reference-d315.md).
Development reports: [archive](../archive/README.md).
