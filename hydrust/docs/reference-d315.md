# Reference target: AVerMedia D315-1 + Jetson AGX Orin 64GB

The reference kit uses an NVIDIA Jetson AGX Orin module and an AVerMedia carrier board. The A-class CPU runs Jetson Linux; the always-on Sensor Processing Engine (SPE) is a built-in Cortex-R5 with NVIDIA FreeRTOS-based firmware. NVIDIA documents IVC examples for the SPE, but this does NOT establish that a specific carrier exposes every required SPE-controlled pin or that Rust can be flashed unchanged.

## Platform architecture

- Linux: Hydronom .NET runtime, perception, decision, mission, digital twin and telemetry. GPU acceleration is optional behind an interface.
- Embedded: HydRust no_std core plus a board/RTOS adapter. Safety supervision consumes local monotonic time; no network, allocator, C# or kernel dependency in the core.
- Proposed internal transport: NVIDIA SPE IVC, versioned HR/1 payload inside the BSP's actual channel framing. No USB/UART inter-processor dependency is required in this target concept. Other boards may use UART, CAN, shared memory or another transport adapter.
- Existing C# native/simulation paths remain for development. No real actuator or sensor transport is enabled by this milestone.

## Acceptance gates (not performed)

1. Acquire exact carrier revision and NVIDIA module SKU; record JetPack/L4T and vendor BSP compatibility.
2. Verify SPE IVC sample on the matched BSP; verify channel access, buffer limits, reset and timestamp behavior.
3. Verify AON pin ownership, voltage, mux and carrier routing. Do not assume 40-pin header is accessible from SPE or that it can safely drive loads.
4. Validate Rust linkage, ABI, linker layout and startup integration against the vendor FSP. Cortex-R5 cross-check alone is insufficient. No firmware flash without recovery path.
5. Implement read-only sensor data and health path; then test host/SPE link restart, duplicate, malformed, lost messages and timing.
6. Only after independent physical interlocks, watchdog, target-specific safety analysis and bench validation may output drivers be introduced.
7. Repeat on a non-Jetson target; board differences belong in adapters, not the core.

Sources (checked 2026-12-16):
- https://openzeka.com/urun/d315-5g-nvidia-jetson-agx-orin-64gb-yapay-zeka-kiti/
- https://docs.nvidia.com/jetson/spe/
- https://docs.nvidia.com/jetson/archives/r36.4/spe/md__home_jenkins_workspace_Utilities_rt_aux_cpu_demo_fsp_docs_work_rt_aux_cpu_demo_doc_ivc.html
- https://docs.nvidia.com/jetson/archives/r35.3.1/spe/index.html
