# Hydronom Threat Model & Cybersecurity vs Autonomy Safety Boundary (`HYD-F07-01`)

- **Version:** 1.0 (`V2/R1`, `HYD-F07-01`)
- **Executable Policy Contract:** `src/Hydronom.Core/Security/SecurityAuthorityPolicy.cs`
- **Execution Boundary Companion:** `docs/architecture/adr/ADR-001-execution-boundary-and-single-writer.md`

---

## 1. Fundamental Separation: Cybersecurity vs Autonomy Safety

| Concern | Owner | Question Answered | Can Upper Layer Override Lower Veto? |
|---|---|---|---|
| **Cybersecurity (AuthN / AuthZ / Integrity / Audit)** | `HydronomOps.Gateway`, `HydroLink`, `SecurityAuthorityPolicy` | *Who* is allowed to connect, read telemetry, or submit a mission/mode/safety request? | No — unauthorized or expired credentials fail closed before reaching Runtime. |
| **Autonomy Safety (Policy Limits & Observability)** | `Hydronom.Runtime` (`SafetyLimiter`, `MissionObservabilityGate`, `SimulationActuationGate`) | *Is* the requested motion observable, fresh, revision-consistent, and within envelope? | **NEVER** — even an authenticated `Admin` cannot bypass `SafetyLimiter` or `MissionObservabilityGate`. |
| **Physical Local Safety Veto** | `HydRust` target core | *Is* hardware actuation locally healthy, within watchdog lease, and free of local fault? | **NEVER** — HydRust local veto and failsafe remain sovereign if Runtime or Gateway disconnects or is compromised. |

---

## 2. Trust Zones & Network Restrictions

1. **`LoopbackReadOnly` (`127.0.0.1` explicit local dev opt-in):** Read-only status/telemetry permitted for local engineering tools; **zero** command/arm/mission mutation permitted without authentication.
2. **`LoopbackCommand` (`127.0.0.1` local authenticated):** Authenticated operator commands with role enforcement and structured audit logging.
3. **`PrivateLan` (vessel / bench / lab LAN):** Mandatory TLS (`TLS 1.3`), mandatory authentication on ALL endpoints (read and write), explicit CORS/origin allowlist, single-operator command lease per vehicle.
4. **`RemoteUntrusted` (WAN / internet Web Ops):** Mandatory TLS (`TLS 1.3`), short-lived signed tokens, strict RBAC, rate limiting, mandatory audit trail, explicit E-Stop priority channel, zero direct exposure of Runtime TCP `:5055`/`:5060` (only through authenticated Gateway).

---

## 3. Role-Based Authority Matrix (RBAC)

| Role | Read Telemetry/Status | Mission / Mode / Arm | Disarm & Trigger E-Stop | Clear E-Stop | Modify Vehicle Profile | Key / User Admin |
|---|---|---|---|---|---|---|
| **`Observer`** | Allow (auth outside loopback) | Deny | Deny | Deny | Deny | Deny |
| **`Operator`** | Allow | Allow (single-lease) | Allow | **Deny** | Deny | Deny |
| **`SafetyOfficer`** | Allow | Allow (single-lease) | Allow | **Allow** | Deny | Deny |
| **`Admin`** | Allow | Allow (single-lease) | Allow | Allow | Allow | Allow |

*Note:* `TriggerEmergencyStop` is intentionally available to `Operator`, `SafetyOfficer`, and `Admin` (fail-safe bias), while `ClearEmergencyStop` requires `SafetyOfficer` or `Admin` (separation of safety reset).

---

## 4. STRIDE Threat Analysis & Endpoint Mapping

| Threat Category | Attack Vector | Affected Surfaces | Required Mitigation |
|---|---|---|---|
| **Spoofing (S)** | Forged operator command or spoofed Runtime telemetry frame | Gateway `/api/v1/commands/*`, Runtime `:5060`, HydroLink | Short-lived authenticated tokens (`HYD-F07-02`), authenticated HydroLink session keys (`HYD-L07`), strict `VehicleId` + `ProfileDigest` binding (`HYD-B04`). |
| **Tampering (T)** | In-flight modification of motion targets, sensor frames, or profile JSON | Gateway ↔ Web/Studio, HydroLink, VehicleProfile packages | Mandatory TLS outside loopback, message integrity/MAC on HydroLink, SHA-256 `ProfileDigest` validation (`HYD-B04`), signed run archives (`HYD-F13-01`). |
| **Repudiation (R)** | Unattributed Arm/E-Stop/Clear/Mission command | Gateway command endpoints, Runtime `CommandServer` | Immutable structured audit log (`SubjectId`, `Role`, `Operation`, `UtcTimestamp`, `CorrelationId`, `Outcome`) on every non-read request (`HYD-F07-02`). |
| **Information Disclosure (I)** | Leaking keys/tokens in repo, logs, or unencrypted LAN traffic | `appsettings.json`, `Configs/*.json`, logs, LAN HTTP/TCP | Zero hardcoded secrets in repo; keys loaded strictly from OS secret store or env vars; TLS outside loopback; secret redaction in logs/archives. |
| **Denial of Service (D)** | Oversized NDJSON frames, slow-reading TCP peers, command flood | Runtime `TcpJsonServer` (`:5055`), `CommandServer` (`:5060`), Gateway | Bounded frame byte limits & peer overflow disconnect (verified in `LifecycleSmokeTest`), priority E-Stop lane never queued behind normal plans, HydRust local watchdog failsafe. |
| **Elevation of Privilege (E)** | `Observer` submitting mission/arm, dual operators seizing control, AI directly actuating | Gateway RBAC, `VehicleActuationWriterRegistry`, `Hydronom.AI` | `SecurityAuthorityPolicy` role checks, single-operator command lease, single-writer actuation registry (`HYD-B01`), compile-time Architecture.Tests prohibiting `Hydronom.AI` actuation references. |

---

## 5. Endpoint-to-Policy Matrix

| Endpoint / Surface | Operation | Min Role | Auth | TLS (non-loopback) | Audit | Single Lease | Local Autonomy Veto |
|---|---|---|---|---|---|---|---|
| `GET /api/v1/runtime/status` (Gateway) | `ReadStatus` | `Observer` | Loopback opt-out / LAN+ req | Yes | No | No | No |
| `GET /api/v1/telemetry/*` (Gateway) | `ReadTelemetry` | `Observer` | Loopback opt-out / LAN+ req | Yes | No | No | No |
| `WS /ws/telemetry` (Gateway) | `ReadTelemetry` | `Observer` | Loopback opt-out / LAN+ req | Yes | No | No | No |
| `POST /api/v1/missions/*` (Gateway) | `StartOrStopMission` | `Operator` | Yes | Yes | Yes | Yes | **Yes** |
| `POST /api/v1/commands/mode` (Gateway) | `ChangeControlMode` | `Operator` | Yes | Yes | Yes | Yes | **Yes** |
| `POST /api/v1/commands/arm` (Gateway) | `ArmVehicle` | `Operator` | Yes | Yes | Yes | Yes | **Yes** |
| `POST /api/v1/commands/disarm` (Gateway) | `DisarmVehicle` | `Operator` | Yes | Yes | Yes | No | No |
| `POST /api/v1/safety/estop` (Gateway) | `TriggerEmergencyStop` | `Operator` | Yes | Yes | Yes | No | No |
| `POST /api/v1/safety/clear-estop` (Gateway) | `ClearEmergencyStop` | `SafetyOfficer` | Yes | Yes | Yes | Yes | **Yes** |
| `PUT /api/v1/profiles/*` (Gateway) | `ModifyVehicleProfile` | `Admin` | Yes | Yes | Yes | Yes | **Yes** |
| `POST /api/v1/admin/keys/*` (Gateway) | `ManageUsersOrKeys` | `Admin` | Yes | Yes | Yes | No | No |
| `TCP :5055 RuntimeTelemetryStream` (Runtime) | `ReadTelemetry` | `Observer` | Loopback only | Yes | No | No | No |
| `TCP :5060 CommandServer` (Runtime) | `StartOrStopMission` | `Operator` | Yes | Yes | Yes | Yes | **Yes** |
| `HydroLink MotionTargetChannel` (HydroLink) | `StartOrStopMission` | `Operator` | Yes | Yes | Yes | Yes | **Yes** |

---

## 6. Key Lifecycle & Rotation Policy

- **Zero Secrets in Repository:** No API keys, bearer tokens, private keys, or credentials may ever be committed to Git, `appsettings.json`, or `Configs/*.json`.
- **Short-Lived Session Tokens:** Operator access tokens must carry an explicit UTC expiry (`TokenExpiresUtc`); tokens without expiry or with `TokenExpiresUtc <= UtcNow` are strictly rejected.
- **Rotation & Revocation:** Signing/session keys rotate on a defined operational schedule and immediately on personnel/device change; revoked credentials fail closed (`CREDENTIAL_REVOKED`) without restarting the autonomy safety loop.
- **Profile Digest Binding:** Any change to an active vehicle profile invalidates prior physical device bindings (`HYD-B04`) and requires explicit re-authorization.
