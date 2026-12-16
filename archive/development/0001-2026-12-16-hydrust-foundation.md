# 0001 · HydRust begins without a board dependency

Date: 16 December 2026 (Europe/Istanbul)  
Base: `2063612c0acded7793a30d0b46c607ba2463db11` on main  
Status: implementation, not hardware validated; review and test before merge.

## Story and motivation

Hydronom's mission is to build the common autonomy core once and adapt it to civil platforms; neither the 64 GB Jetson reference nor a particular transport may become a permanent requirement. The project owner selected the AVerMedia D315-1 + AGX Orin kit and explicitly retired Pico and Python. Existing .NET runtime, 6-DoF decisions, fusion, vehicle profiles and simulation are important prior work. The existing Pico firmware depended on RP235x/Embassy and had a separate HY/1 packet while the C# actuator manager uses a different COBS packet; silently treating them as interchangeable would be an integration defect.

NVIDIA documents a FreeRTOS-based SPE on Cortex-R5 and IVC communication. We adopt it as a candidate reference path but do not claim the carrier's pin routes, linker/ABI, BSP or firmware support is already proven. A clean HR/1 protocol and transport-neutral Rust library better serve that end state than copying an old MCU implementation.

## Changes and reasons

- Preserve original trees in archive/legacy: Pico firmware, radio, sensor sources, Python, dedicated C# backends/protocol, smoke tests and Python launcher/runtime. Remove archived paths from active tree and remove Pico test GUIDs from solution. Generic C# architecture remains.
- Python autostart and PythonBackup now explicitly reject retired mode. Generic serial default disabled; no /dev/ttyACM0 assumption. Existing explicit non-Pico serial support retained; no automatic transport binding.
- New no_std allocation-free, unsafe-forbidden HydRust core; bounded envelope + CRC, local clock link monitor, duplicate/reorder rejection, wrap-around and latched fault behavior. No hardware output or command channel.
- C# HR/1 codec plus standalone smoke test, shared fixed vector; this establishes interoperability without changing live I/O.
- Reference hardware documents, transport contract, archive policy and CI target checks.

## Verification

Source inspection: existing main branch structure, C# application entry, sensor selectors, serial setup, old firmware and protocol were examined. Rust/C# test cases are added; host and Armv7-R cross-check and .NET build are required. Current execution environment lacks cargo/rustc and .NET SDK, so no local compilation was possible. GitHub Actions results must be checked separately; no board connected. CRC reference and heartbeat vector independently checked using a scripting implementation. No timing, sensor, actuator or deployment performance claim is made.

## Risks / acceptance gates

- Retired code still exists in historical snapshots. Generic C# native and TCP code stays in the active system; full source and solution builds must identify overlooked references before merging. Legacy configurations that relied on Python/Pico intentionally stop operating.
- HR/1 CRC isn't authentication; sensor/status schemas, transport, authenticated session lifecycle and cross-domain time synchronization remain undefined.
- LinkMonitor is diagnostic/supervisory state, not a physical safety interlock. Trusted reset must be adapter-enforced; a new link session cannot grant motor authority.
- Exact reference BSP and SPE peripheral access unknown. Hardware readiness requires the checklist in hydrust/docs/reference-d315.md.

## Next increment

Compile and test all impacted .NET projects; run host and ARM compile checks; define transport and sensor sample contracts and adapters. Bring up Jetson IVC read-only on a verified matching BSP, then replay/simulation parity before physical integration. Retire remaining legacy documentation and generic compatibility shims only after proving replacement behavior.

## Rollback

Restore baseline paths and solution from the base commit if needed; revert this change on the development branch as a unit, never force-reset main. Keep the archive and append correction reports rather than destroying project history.
