# Claude P12 Integration Guide — Localization, Sensor Environment & Perception Contracts (P13.2)

**Branch:** `development/perception-intelligence-p13` (PR #49)  
**Scope:** Stable, additive interfaces allowing Claude's Operation Confluence (P12) world, mission planner, and Studio visualization to connect directly to Hydronom's perception & GNSS-denied localization stack with zero tight coupling.

---

## 1. Stable Contracts Overview

| Contract | Namespace | Responsibility |
|---|---|---|
| `IWorldGeometryQuery` | `Hydronom.Core.Perception.World` | Terrain elevation, water column, sky visibility, weather, 3D raycast, object radius query, and comm-path geography. |
| `ICameraImageProvider` | `Hydronom.Core.Perception.World` | Optional rendered pixel frame supplier decoupled from Rust/wgpu. |
| `IVisualOdometryAdapter` | `Hydronom.Core.Perception.Localization` | Optional visual odometry delta supplier for GNSS-denied localization. |
| `LocalizationHealthSnapshot` | `Hydronom.Core.Perception.Localization` | Runtime localization health mode, confidence, covariance summary, per-axis observability, active aiding sensors, faulted sensors. |
| `PerceptionObservation` / `TrackedObjectSnapshot` | `Hydronom.Core.Perception.*` | Common 15-field observation & anti-echo multi-vehicle fused tracks (zero hidden truth IDs). |
| `LocalizationHealthV1` / `SensorEnvironmentQueryV1` / `PerceptionObservationV1` / `TrackedObjectV1` / `PointCloudFrameV1` | `Hydronom.Contracts` | Versioned wire/telemetry DTOs for Gateway, Studio, and Web Ops. |

---

## 2. Minimal P12 Integration Example

```csharp
// 1. Claude's Operation Confluence world implements IWorldGeometryQuery:
IWorldGeometryQuery confluenceWorld = new ConfluenceReferenceWorld(); // swap with Claude's P12 world!

// 2. Query local sensor environment conditions for telemetry / planning:
var pos = new Vec3(410, 0, 1.5);
var sky = confluenceWorld.GetSkyVisibility(pos);
var water = confluenceWorld.GetWaterColumn(pos.X, pos.Y);
var weather = confluenceWorld.GetLocalWeather(pos, simTimeSeconds: 12.0);

var envDto = new SensorEnvironmentQueryV1(
    SensorEnvironmentQueryV1.CurrentSchemaVersion,
    confluenceWorld.WorldId,
    pos.X, pos.Y, pos.Z, 12.0,
    confluenceWorld.GetTerrainHeightM(pos.X, pos.Y),
    water.IsInWater, water.WaterDepthM,
    sky.SkyViewFactor01, sky.HorizonElevationMaskDeg,
    sky.UnderBridge, sky.InTunnel, sky.ForestCanopyDensity01,
    weather.RainRateMmPerHr, weather.FogVisibilityM,
    weather.AmbientLightLux, weather.WaterTurbidityNtu);

// 3. Consume localization health & observability in P12 decision / UI layers:
//    When sky.UnderBridge == true or water.IsInWater && pos.Z < -0.15:
//    - LocalizationHealthSnapshot.HealthMode transitions to AidedDeadReckoning / InertialOnlyDegrading
//    - LocalizationHealthSnapshot.Observability.UnobservableAxes lists any drifting axes (e.g., ["PositionX", "PositionY"])
//    - Confidence01 decays monotonically as HorizontalPositionStdM grows
//    - No fake GNSS fix is ever injected!
```

---

## 3. Architectural Ownership Boundaries

- **P13 owns:** `IWorldGeometryQuery` contract, sensor physics & models (GNSS, IMU, LiDAR, Camera, Sonar, DVL, Wheel Odometry), GNSS-denied ESKF/EKF estimation, common observations, anti-echo multi-vehicle tracking, communication geography, and Linux I2C HAL.
- **Claude P12 owns:** Operation Confluence production world implementation, mission orchestration, vehicle movement control, Studio XAML views, and Rust/wgpu rendering.
- **Pıt Pıt P11 owns:** Cooperative fleet task assignment, `FleetChannel.cs`, and fleet comms center UI.
