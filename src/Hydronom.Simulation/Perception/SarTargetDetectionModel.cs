using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.Observations;
using Hydronom.Core.Perception.World;
using Hydronom.Core.Sensors.Hardware;

namespace Hydronom.Simulation.Perception;

/// <summary>
/// P13 Section 12: Search-and-Rescue (SAR) &amp; environmental object observation generator across all 11
/// Operation Confluence classes.
///
/// Guarantees:
/// - Presence on the simulation map NEVER implies automatic detection; every observation is strictly
///   gated by physical camera, LiDAR, or sonar visibility, occlusion, range, and environmental conditions.
/// - Different vehicles and sensor suites naturally observe the same physical target with different
///   confidences and uncertainties.
/// - Zero hidden simulation truth IDs are emitted into PerceptionObservation!
/// </summary>
public sealed class SarTargetDetectionModel
{
    public static IReadOnlyList<WorldSarObjectCategory> AllConfluenceSarClasses { get; } = new[]
    {
        WorldSarObjectCategory.Human,
        WorldSarObjectCategory.DistressSignal,
        WorldSarObjectCategory.Lifebuoy,
        WorldSarObjectCategory.FloatingDebris,
        WorldSarObjectCategory.CivilBoat,
        WorldSarObjectCategory.SubmergedObject,
        WorldSarObjectCategory.DamagedBridge,
        WorldSarObjectCategory.BlockedRoad,
        WorldSarObjectCategory.LandslideZone,
        WorldSarObjectCategory.SafeShore,
        WorldSarObjectCategory.TraversableTerrain
    };

    public async ValueTask<IReadOnlyList<PerceptionObservation>> ObserveWithCameraAsync(
        PhysicalCameraSensorModel camera,
        IWorldGeometryQuery world,
        string vehicleId,
        Vec3 vehiclePosWorld,
        double rollDeg,
        double pitchDeg,
        double yawDeg,
        DateTime simCaptureUtc,
        double simTimeSeconds,
        double dtSeconds,
        double observationTtlSeconds = 12.0,
        CancellationToken ct = default)
    {
        var frame = await camera.CaptureAsync(
            world, vehiclePosWorld, rollDeg, pitchDeg, yawDeg, simCaptureUtc, simTimeSeconds, dtSeconds, ct)
            .ConfigureAwait(false);

        var obs = new List<PerceptionObservation>(frame.Detections.Count);
        foreach (var det in frame.Detections)
        {
            obs.Add(new PerceptionObservation(
                ObservationId: det.DetectionId,
                SourceVehicleId: vehicleId,
                SensorId: frame.SensorId,
                SensorType: $"Camera_{frame.Kind}",
                CaptureTimestampUtc: DateTime.SpecifyKind(frame.CaptureTimestampUtc, DateTimeKind.Utc),
                ReceivedTimestampUtc: DateTime.SpecifyKind(frame.DeliveryTimestampUtc, DateTimeKind.Utc),
                CoordinateFrame: "map",
                PositionEstimate: det.EstimatedWorldPosition,
                VelocityEstimate: null,
                MeasurementUncertaintyM: det.PositionUncertaintyM,
                Confidence01: det.Confidence01,
                Classification: det.Classification,
                Provenance: HardwareEvidenceSource.SyntheticFixture,
                IsValid: true,
                ExpirationUtc: DateTime.SpecifyKind(frame.CaptureTimestampUtc.AddSeconds(observationTtlSeconds), DateTimeKind.Utc),
                DetectionLevel: det.DetectionLevel.ToString(),
                ModelFidelity: frame.Fidelity.ToString()));
        }

        return obs;
    }

    public IReadOnlyList<PerceptionObservation> ObserveWithSonar(
        UnderwaterSonarSensorModel sonar,
        IWorldGeometryQuery world,
        string vehicleId,
        Vec3 vehiclePosWorld,
        double rollDeg,
        double pitchDeg,
        double yawDeg,
        DateTime simCaptureUtc,
        double simTimeSeconds,
        double dtSeconds,
        double observationTtlSeconds = 15.0)
    {
        var ping = sonar.Ping(world, vehiclePosWorld, rollDeg, pitchDeg, yawDeg, simCaptureUtc, simTimeSeconds, dtSeconds);
        if (!ping.TransducerSubmerged || ping.Returns.Count == 0)
            return Array.Empty<PerceptionObservation>();

        // Cluster non-bed structure returns into runtime-safe underwater SAR/obstacle observations
        var obs = new List<PerceptionObservation>();
        int idx = 0;
        foreach (var ret in ping.Returns)
        {
            if (ret.SurfaceMaterial is not (WorldSurfaceMaterial.SubmergedStructure or WorldSurfaceMaterial.ConcreteBridge or WorldSurfaceMaterial.MetalHull))
                continue;

            var category = ret.SurfaceMaterial switch
            {
                WorldSurfaceMaterial.ConcreteBridge => WorldSarObjectCategory.DamagedBridge,
                _ => WorldSarObjectCategory.SubmergedObject
            };

            obs.Add(new PerceptionObservation(
                ObservationId: $"{ping.SensorId}_{ping.Sequence}_{idx++}",
                SourceVehicleId: vehicleId,
                SensorId: ping.SensorId,
                SensorType: $"Sonar_{ping.Mode}",
                CaptureTimestampUtc: DateTime.SpecifyKind(ping.CaptureTimestampUtc, DateTimeKind.Utc),
                ReceivedTimestampUtc: DateTime.SpecifyKind(ping.DeliveryTimestampUtc, DateTimeKind.Utc),
                CoordinateFrame: "map",
                PositionEstimate: ret.EstimatedHitPointWorld,
                VelocityEstimate: null,
                MeasurementUncertaintyM: Math.Max(0.25, ret.MeasuredRangeM * 0.04),
                Confidence01: ret.Confidence01,
                Classification: category,
                Provenance: HardwareEvidenceSource.SyntheticFixture,
                IsValid: true,
                ExpirationUtc: DateTime.SpecifyKind(ping.CaptureTimestampUtc.AddSeconds(observationTtlSeconds), DateTimeKind.Utc),
                DetectionLevel: SensorDetectionLevel.GeometryBasedDetection.ToString(),
                ModelFidelity: ping.Fidelity.ToString()));
        }

        return obs;
    }

    public IReadOnlyList<PerceptionObservation> ObserveWithLidar(
        PhysicalLidarSensorModel lidar,
        IWorldGeometryQuery world,
        string vehicleId,
        Vec3 vehiclePosWorld,
        double rollDeg,
        double pitchDeg,
        double yawDeg,
        DateTime simCaptureUtc,
        double simTimeSeconds,
        double dtSeconds,
        double observationTtlSeconds = 10.0)
    {
        var scan = lidar.Scan(world, vehiclePosWorld, rollDeg, pitchDeg, yawDeg, simCaptureUtc, simTimeSeconds, dtSeconds);
        if (scan.Points.Count == 0) return Array.Empty<PerceptionObservation>();

        // Emit clustered geometric object detections from LiDAR surface returns (bridges, boats, debris, landslides)
        var buckets = new Dictionary<WorldSarObjectCategory, (double SumX, double SumY, double SumZ, int Count, double SumInt)>();
        foreach (var pt in scan.Points)
        {
            if (pt.IsWeatherSpuriousReturn) continue;
            var cat = pt.Material switch
            {
                WorldSurfaceMaterial.ConcreteBridge => WorldSarObjectCategory.DamagedBridge,
                WorldSurfaceMaterial.MetalHull => WorldSarObjectCategory.CivilBoat,
                WorldSurfaceMaterial.FloatingDebris => WorldSarObjectCategory.FloatingDebris,
                WorldSurfaceMaterial.LandslideSoil => WorldSarObjectCategory.LandslideZone,
                WorldSurfaceMaterial.HumanTarget => WorldSarObjectCategory.Human,
                WorldSurfaceMaterial.HighVisibilitySafetyGear => WorldSarObjectCategory.Lifebuoy,
                _ => WorldSarObjectCategory.Unknown
            };
            if (cat == WorldSarObjectCategory.Unknown) continue;

            buckets.TryGetValue(cat, out var acc);
            buckets[cat] = (acc.SumX + pt.PointWorld.X, acc.SumY + pt.PointWorld.Y, acc.SumZ + pt.PointWorld.Z, acc.Count + 1, acc.SumInt + pt.Intensity01);
        }

        var obs = new List<PerceptionObservation>(buckets.Count);
        int idx = 0;
        foreach (var (cat, acc) in buckets)
        {
            if (acc.Count < 2) continue;
            var centroid = new Vec3(acc.SumX / acc.Count, acc.SumY / acc.Count, acc.SumZ / acc.Count);
            double conf = SensorGeometryMath.Clamp(0.45 + 0.08 * Math.Min(6, acc.Count) + 0.15 * (acc.SumInt / acc.Count), 0.30, 0.94);
            obs.Add(new PerceptionObservation(
                ObservationId: $"{scan.SensorId}_{scan.Sequence}_{idx++}",
                SourceVehicleId: vehicleId,
                SensorId: scan.SensorId,
                SensorType: scan.Is3D ? "LiDAR_3D" : "LiDAR_2D",
                CaptureTimestampUtc: DateTime.SpecifyKind(scan.CaptureTimestampUtc, DateTimeKind.Utc),
                ReceivedTimestampUtc: DateTime.SpecifyKind(scan.DeliveryTimestampUtc, DateTimeKind.Utc),
                CoordinateFrame: "map",
                PositionEstimate: centroid,
                VelocityEstimate: null,
                MeasurementUncertaintyM: Math.Max(0.15, 1.2 / Math.Sqrt(acc.Count)),
                Confidence01: conf,
                Classification: cat,
                Provenance: HardwareEvidenceSource.SyntheticFixture,
                IsValid: true,
                ExpirationUtc: DateTime.SpecifyKind(scan.CaptureTimestampUtc.AddSeconds(observationTtlSeconds), DateTimeKind.Utc),
                DetectionLevel: SensorDetectionLevel.GeometryBasedDetection.ToString(),
                ModelFidelity: scan.Fidelity.ToString()));
        }

        return obs;
    }
}
