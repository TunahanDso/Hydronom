# ADR-002: HydroLink HR/1 Compatibility & HR/2 Protocol Boundary (`HYD-L01`)

- **Status:** Accepted (`V2/R2`, `HYD-L01`)
- **Branch:** `development/f01-f02-core`
- **Governing Spec:** `docs/architecture/roadmap-v2/HYDRONOM_MASTER_V2.md` (§07, `HYD-L01`)

---

## 1. Legacy HR/1 (`version = 1`) Inventory

| Artifact / Reader | Language | Scope & Guarantees |
|---|---|---|
| `hydrust/docs/hr1.md` | Spec | Experimental transport-independent binary envelope |
| `hydrust/crates/hydrust-core/src/wire.rs` | Rust (`no_std`) | `encode`, `decode`, `crc16`, `Kind` (`1..3`), `MAX_PAYLOAD = 256`, `MAX_FRAME = 268` |
| `hydrust/crates/hydrust-core/tests/contracts.rs` | Rust | Shared vector `48520101785634120000e8b7`, corruption, truncation, supervision |
| `hydrust/crates/hydrust-core/examples/host_link.rs` | Rust | Reference host link example |
| `src/Hydronom.Core/Communication/HydRust/HydRustWire.cs` | C# | Exact byte-compatible codec (`HydRustMessageKind`: `Heartbeat=1`, `Status=2`, `SensorSample=3`) |
| `tests/Hydronom.HydRust.ContractSmokeTest/Program.cs` | C# | Cross-language vector verification against Rust `wire.rs` |

### Legacy HR/1 Message Types (Frozen)
1. `Kind = 1` (`Heartbeat`): **0-byte payload mandatory**; monotonic `u32` sequence refreshes local watchdog only; grants zero actuation authority.
2. `Kind = 2` (`Status`): opaque diagnostic payload (`0..256` bytes).
3. `Kind = 3` (`SensorSample`): opaque sensor payload (`0..256` bytes).

---

## 2. Architectural Decision

1. **Freeze HR/1 (`version = 1`) semantics permanently:** Message IDs `1`, `2`, and `3` under `version = 1` MUST NEVER be overloaded with motion targets, actuation commands, session authentication, or multi-part payloads. All existing HR/1 vectors continue to pass unchanged in both Rust and C#.
2. **Introduce HydroLink v2 (`HR/2`, `version = 2`) as a distinct major version:** Motion targets, profile-digest session binding, acknowledgments, and authenticated envelopes belong exclusively to `version = 2` (`HYD-L02`..`HYD-L07`).
3. **Fail-Closed Version Negotiation (`DiagnosticOnly`):**
   - Peers negotiate the highest mutually supported protocol version.
   - If version negotiation fails (no common major version, empty capability set, or an HR/1-only peer when motion-target capability is requested), the link enters **`DiagnosticOnly`** (`AllowsMotionTargets = false`, `AllowsActuation = false`) with an explicit diagnostic reason.
4. **Explicit Fragmentation & Framing Classification (No Undefined Partial Frames):**
   - HR/1 and HR/2 wire codecs operate on **whole bounded frames only** (no implicit stream fragmentation).
   - Every truncated or partially received buffer is deterministically classified as **`TruncatedOrFragmented`** (never silently accepted or left undefined); extra bytes after a complete frame are classified as **`TrailingBytes`**; unknown HR/1 message kinds (`!= 1, 2, 3`) are rejected as **`UnknownKind`**.
