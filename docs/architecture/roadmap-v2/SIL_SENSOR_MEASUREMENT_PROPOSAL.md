# Proposal: report the sensor measurements of a SIL tick

Status: proposed by the Studio side. The Runtime change below is **not** applied on this branch. It was built and run in a separate worktree only.

## Problem

Studio can draw LiDAR returns, position fixes and other measurements, and `SilSensorV1.Measurement` carries them.
The Runtime does not report them, because `RuntimeTelemetryPipeline.TickAsync` drops the samples at the end of the tick.
Studio cannot get them in another way:

- A second read of the sensors would draw new noise and change the simulation.
- Obstacles of the scenario are not detections, so Studio must not draw them as such.

Until the Runtime reports the samples, Studio shows `PENDING_RUNTIME_DATA`.

## Change

The pipeline keeps a reference to the samples that it already read. Nothing else reads them, and no decision depends on them.
`Program.SilRoute.cs` then copies the values into the observation.

```diff
diff --git a/src/Hydronom.Runtime/ProgramParts/Program.SilRoute.cs b/src/Hydronom.Runtime/ProgramParts/Program.SilRoute.cs
index e519d616..1af9f605 100644
--- a/src/Hydronom.Runtime/ProgramParts/Program.SilRoute.cs
+++ b/src/Hydronom.Runtime/ProgramParts/Program.SilRoute.cs
@@ -169,7 +169,30 @@ partial class Program
         var used = pipeline.FusionHost.LastFusionDiagnostics.UsedSensorIds;
         return pipeline.SensorRuntime.GetHealth().Sensors.Select(s => new SilSensorV1(s.SensorId, s.DataKind.ToString(), s.State.ToString(),
             s.LastGoodSampleUtc == default ? null : (s.LastGoodSampleUtc - DeterministicSimulationClock.DefaultEpochUtc).TotalSeconds,
-            Real(s.TargetRateHz), s.ErrorCount, string.IsNullOrWhiteSpace(s.LastError) ? null : s.LastError, used.Contains(s.SensorId))).ToArray();
+            Real(s.TargetRateHz), s.ErrorCount, string.IsNullOrWhiteSpace(s.LastError) ? null : s.LastError, used.Contains(s.SensorId))
+            { Measurement = DescribeSample(pipeline.LastSamples.LastOrDefault(q => q.Sensor.SensorId == s.SensorId)) }).ToArray();
+    }
+
+    /// <summary>The values as the sensor delivered them. A beam without a return is null.</summary>
+    private static SilMeasurementV1? DescribeSample(Hydronom.Core.Sensors.Common.Models.SensorSample sample)
+    {
+        double at = (sample.TimestampUtc - DeterministicSimulationClock.DefaultEpochUtc).TotalSeconds;
+        const double degrees = 180 / Math.PI;
+        return sample.Data switch
+        {
+            Hydronom.Core.Sensors.Gps.Models.GpsSampleData { X: { } x, Y: { } y } g => new(at, "map") { PositionM = new(x, y, g.Z ?? 0) },
+            Hydronom.Core.Sensors.Imu.Models.ImuSampleData i => new(at, "base_link")
+            {
+                AccelerationMps2 = new(i.Ax, i.Ay, i.Az), AngularVelocityDegSec = new(i.GxRadSec * degrees, i.GyRadSec * degrees, i.GzRadSec * degrees),
+                AttitudeDeg = i is { RollDeg: { } r, PitchDeg: { } p, YawDeg: { } w } ? new(r, p, w) : null
+            },
+            Hydronom.Core.Sensors.Depth.Models.DepthSampleData { Valid: true } d => new(at, "map") { DepthM = d.DepthMeters, PressureKPa = d.PressureKPa, AltitudeM = d.AltitudeMeters },
+            Hydronom.Core.Sensors.Lidar.Models.LaserScan { Points.Count: > 1 } l => new(at, "base_link")
+            {
+                Scan = new(l.AngleMinDeg, l.AngleIncrementDeg, l.RangeMinMeters, l.RangeMaxMeters, l.Points.Select(q => q.Hit ? Math.Round(q.RangeMeters, 3) : (double?)null).ToArray())
+            },
+            _ => null
+        };
     }
 
     private static SilFusionV1? DescribeFusion(RuntimeAutonomyHost host) => host.TelemetryPipeline?.FusionHost.LastFusionDiagnostics is { } f
diff --git a/src/Hydronom.Runtime/Telemetry/RuntimeTelemetryPipeline.cs b/src/Hydronom.Runtime/Telemetry/RuntimeTelemetryPipeline.cs
index f13dece9..2bb8f9af 100644
--- a/src/Hydronom.Runtime/Telemetry/RuntimeTelemetryPipeline.cs
+++ b/src/Hydronom.Runtime/Telemetry/RuntimeTelemetryPipeline.cs
@@ -79,6 +79,9 @@ public sealed class RuntimeTelemetryPipeline : IAsyncDisposable
 
     public ITimeSource TimeSource => _timeSource;
 
+    /// <summary>Samples of the last tick, as the fusion host received them. For display only.</summary>
+    public IReadOnlyList<Hydronom.Core.Sensors.Common.Models.SensorSample> LastSamples { get; private set; } = [];
+
     public async ValueTask StartAsync(CancellationToken cancellationToken = default)
     {
         cancellationToken.ThrowIfCancellationRequested();
@@ -125,6 +128,7 @@ public sealed class RuntimeTelemetryPipeline : IAsyncDisposable
         }
 
         var samples = await _sensorRuntime.ReadBatchAsync(cancellationToken).ConfigureAwait(false);
+        LastSamples = samples;
         var sensorHealth = _sensorRuntime.GetHealth();
         var sensorCapabilities = _capabilityProjector.Project(_sensorRuntime, _timeSource.UtcNow);
 
```

## Evidence from the separate worktree

Seed 1337, the same mission with and without the change, compared tick by tick (position, attitude and control mode):

| Mission | Ticks | Motion | Observation size |
| --- | --- | --- | --- |
| Mavera, Shadow twin, one buoy | 600 | identical | 5.3 KB per tick |
| Mavera, PredictiveAdvisory, one buoy | 600 | identical | 5.3 KB per tick |
| Derun, depth 5 m, then 2 m | 500 | identical | 3.6 KB per tick |

Values that arrived: IMU acceleration, rate and attitude; GPS position; depth and pressure; a LiDAR scan with 181 beams.

## Notes

- The simulated LiDAR casts its rays from the vehicle origin, without the mounting offset of the profile. Studio draws the returns where they were measured.
- The estimator does not use the LiDAR sample. `UsedByFusion` says so, and Studio repeats it.
