# Claude P12 / Studio Integration Guide — P13.3 Cooperative Perception & Localization Contracts

**Branch:** `development/perception-cooperative-p13-3`  
**Contract Assembly:** `Hydronom.Contracts` (`CooperativePerceptionContractsV1.cs`, `PerceptionContractsV1.cs`)  
**Zero Studio XAML changes:** All operator read-models are exposed through `StudioPerceptionOperatorBriefV1.Project(EnvironmentalPerceptionHealthV1)`.

---

## 1. Published Versioned Contracts

| Contract | SchemaVersion | Purpose |
|---|---|---|
| `CooperativeLocalizationObservationV1` | `hydronom.cooperative_localization_observation.v1` | Relative inter-vehicle observation with `DependencyVehicleChain` anti-circularity lineage. |
| `RelativeVehiclePoseV1` | *(nested)* | Body/world relative `(dX, dY, dZ, dYaw)` and uncertainty stds. |
| `LocalizationCorrectionEventV1` | `hydronom.localization_correction_event.v1` | Auditable accept/reject event with CI weight `ω`, before/after std, and error reduction delta. |
| `SharedPerceptionTrackV1` | `hydronom.shared_perception_track.v1` | Fleet-fused static/moving object track with contributing vehicles, sensors, and echo/conflict counts. |
| `SensorVisibilitySnapshotV1` | `hydronom.sensor_visibility_snapshot.v1` | Real-time visibility factor, glare, motion blur, lens contamination, and impairment codes. |
| `EnvironmentalPerceptionHealthV1` | `hydronom.environmental_perception_health.v1` | Unified per-vehicle perception + localization + assistance snapshot. |
| `DetectionEvidenceV1` | `hydronom.detection_evidence.v1` | Pixel-pipeline / multimodal detection with 2D bbox, 3D covariance, provenance, and latency. |
| `PerceptionFailureReasonV1` | *(enum)* | Structured reason codes for rejected observations and environmental degradations. |

---

## 2. Answering All 10 Studio Operator Questions

`StudioPerceptionOperatorBriefV1.Project(health)` directly exposes:
1. **What the vehicle sees:** `WhatVehicleSees` (`trk-00001:Human(Moving)`)
2. **Which sensor sees it:** `ObservingSensors` (`demirag-01:cam_thermal`, `mavera-01:cam_rgb`)
3. **Confidence level:** `MaxTrackConfidence01`
4. **Source vehicle(s):** `InformationSourceVehicles`
5. **Localization accuracy:** `HorizontalAccuracyStdM`
6. **Rejected observations:** `RejectedObservationCount`
7. **Rejection reasons:** `RejectionReasons` (`obs-echo:CircularDependency`)
8. **Environmental sensor impairments:** `SensorEnvironmentalImpairments` (`cam_rgb:EnvironmentalDegradationFog`)
9. **Which vehicle assisted which:** `AssistingVehicles` (`demirag-01->mavera-01`)
10. **Error reduction from assistance:** `TotalCooperativeErrorReductionM`

---

## 3. Sample JSON (`CooperativeLocalizationObservationV1`)

```json
{
  "SchemaVersion": "hydronom.cooperative_localization_observation.v1",
  "ObservationId": "coop-demirag-mavera-0042",
  "ObservingVehicleId": "demirag-01",
  "TargetVehicleId": "mavera-01",
  "SensorId": "demirag_gimbal_rgb",
  "Modality": "VisualRelativePose",
  "CaptureTimestampUtc": "2026-06-01T10:05:12.0000000+00:00",
  "SentTimestampUtc": "2026-06-01T10:05:12.0600000+00:00",
  "CoordinateFrame": "map",
  "ObserverWorldX": 410.0,
  "ObserverWorldY": 5.0,
  "ObserverWorldZ": 48.0,
  "ObserverPositionStdM": 0.9,
  "RelativePose": {
    "CoordinateFrame": "map",
    "DeltaX": 0.4,
    "DeltaY": -5.0,
    "DeltaZ": -46.5,
    "RelativeYawDeg": 0.0,
    "PositionStdXM": 1.2,
    "PositionStdYM": 1.2,
    "PositionStdZM": 1.8,
    "YawStdDeg": 3.0
  },
  "EstimatedTargetWorldX": 410.4,
  "EstimatedTargetWorldY": 0.0,
  "EstimatedTargetWorldZ": 1.5,
  "CombinedTargetStdXM": 1.5,
  "CombinedTargetStdYM": 1.5,
  "CombinedTargetStdZM": 2.0,
  "Confidence01": 0.86,
  "DependencyVehicleChain": ["demirag-01"]
}
```
