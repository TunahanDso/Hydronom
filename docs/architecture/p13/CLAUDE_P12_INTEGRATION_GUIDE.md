# Hydronom P13 → Claude P12 (Operation Confluence) Integration Guide

This document defines the stable, versioned integration surface so **Claude (P12 — Operation Confluence)** can bind its 12×12 km river/mountain/settlement world directly to Hydronom's P13 multimodal perception, sensor physics, tracking, and terrain-aware communication infrastructure without tight coupling or merge conflicts.

## 1. Interfaces Owned by P13 (Implement in P12)

| Contract | Location | Role for P12 |
|---|---|---|
| `IWorldGeometryQuery` | `Hydronom.Core/Perception/World/IWorldGeometryQuery.cs` | Single query interface Claude implements on Confluence's 12×12 km world (`RayCast`, `GetTerrainHeightM`, `GetWaterColumn`, `GetSkyVisibility`, `GetLocalWeather`, `QueryObjectsInRadius`, `EvaluateCommPath`). |
| `ICameraImageProvider` | `Hydronom.Core/Perception/World/IWorldGeometryQuery.cs` | Optional camera pixel provider for Claude's Rust/wgpu offscreen renderer without modifying P13 sensor physics. |
| `PerceptionObservationV1` | `Hydronom.Contracts/PerceptionContractsV1.cs` | Common observation DTO emitted by all vehicles & sensors (zero hidden simulation truth IDs!). |
| `TrackedObjectV1` | `Hydronom.Contracts/PerceptionContractsV1.cs` | Multi-sensor / multi-vehicle fused track DTO consumable by P11 cooperation & P12 mission planning. |
| `PointCloudFrameV1` | `Hydronom.Contracts/PerceptionContractsV1.cs` | 3D LiDAR / Sonar point cloud frame contract ready for Studio visualization. |
| `CommGeographyQueryResultV1` | `Hydronom.Contracts/PerceptionContractsV1.cs` | Terrain/bridge/forest/submerged comm path attenuation & LOS blockage contract. |

## 2. Minimal Working Integration Example

```csharp
// 1. Provide any IWorldGeometryQuery (ConfluenceReferenceWorld or Claude's P12 world)
IWorldGeometryQuery world = new ConfluenceReferenceWorld("operation_confluence_p12");

// 2. Query terrain, water column, sky visibility, weather, raycast occlusion, and comm LOS
double groundZ = world.GetTerrainHeightM(180.0, 20.0);
var water = world.GetWaterColumn(360.0, 0.0);
var sky = world.GetSkyVisibility(new Vec3(410.0, 0.0, 2.0)); // Under bridge!
var ray = world.RayCast(new Vec3(150, 20, 2), new Vec3(1, 0, 0), maxRangeM: 120.0);
var comm = world.EvaluateCommPath(new Vec3(0, 0, 10), new Vec3(1200, 900, 10), "air", simTimeSeconds: 10.0);
```

## 3. Architectural & Ownership Boundaries
- **P13 NEVER modifies** Studio XAML, Rust wgpu renderer, P12 mission/map generation, vehicle control policies, or P11 `FleetChannel.cs` / task assignment.
- **Zero truth leakage:** `WorldDetectableObject.SimulationTruthId` exists strictly inside simulation-side `IWorldGeometryQuery`; Runtime receives only `PerceptionObservationV1` / `TrackedObjectV1`.
- **Detection level honesty:** `PerceptionDetectionLevelV1.GeometryBasedDetection` is explicitly distinct from `ImageProcessing` and `TrainedModelInference`.
