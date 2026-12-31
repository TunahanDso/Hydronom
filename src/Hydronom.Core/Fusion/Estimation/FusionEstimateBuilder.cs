using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Fusion.Quality;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Dvl.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.State.Models;

namespace Hydronom.Core.Fusion.Estimation;

/// <summary>Build numeric diagnostics together with original component evidence; zero without evidence is unavailable.</summary>
internal static class FusionEstimateBuilder
{
    public static FusedState Build(SensorSample[] used, FusionContext context, FusedState? previous,
        double confidence, int rejectedCount, string summary, HorizontalDeadReckoning? reckoning = null)
    {
        var gpsSample = used.FirstOrDefault(x => x.DataKind == SensorDataKind.Gps);
        var imuSample = used.FirstOrDefault(x => x.DataKind == SensorDataKind.Imu);
        var depthSample = used.FirstOrDefault(x => x.DataKind == SensorDataKind.Depth);
        var gps = gpsSample.Data is GpsSampleData g ? g : GpsSampleData.Empty;
        var imu = imuSample.Data is ImuSampleData i ? i : ImuSampleData.Zero;
        var depth = depthSample.Data is DepthSampleData d ? d : DepthSampleData.Empty;
        var hasGps = gpsSample.Data is GpsSampleData;
        var hasImu = imuSample.Data is ImuSampleData;
        var hasDepth = depthSample.Data is DepthSampleData;
        var end = used.Max(x => x.TimestampUtc);
        var domain = FusionSampleCohort.Domain(used[0]);

        // Never retain values from a different vehicle, coordinate frame, source domain or future estimate.
        if (previous is { } prev &&
            (prev.VehicleId != context.VehicleId || prev.FrameId != context.FrameId ||
             prev.TimestampUtc > end || prev.TemporalEvidence is not { } e || e.Domain != domain))
            previous = null;
        var prior = previous?.TemporalEvidence;

        var xy = hasGps ? FusionComponentEvidence.Measured(gpsSample) :
            prior?.HorizontalPosition.Hold(context, end) ?? default;
        // A value whose evidence is Unavailable is no value. The zero only fills the field; the state authority keeps the last known one instead.
        var x = hasGps ? gps.X!.Value : xy.Mode == FusionComponentMode.Held ? previous!.Value.Pose.X : 0;
        var y = hasGps ? gps.Y!.Value : xy.Mode == FusionComponentMode.Held ? previous!.Value.Pose.Y : 0;

        // Bottom track carries the last known position on. It stays a derived value: only GNSS or a fix from outside measures the position itself.
        var dvlSample = used.FirstOrDefault(s => s.DataKind == SensorDataKind.Dvl);
        bool reckoned = false;
        if (reckoning is not null && hasImu && imu.YawDeg is { } heading)
        {
            reckoned = reckoning.Advance(end, heading, imu.RollDeg ?? 0, imu.PitchDeg ?? 0);
            if (hasGps) reckoning.CorrectWithGnss(end, x, y, gps.Hdop);
            else if (reckoned) xy = FusionComponentEvidence.Derived(dvlSample.Data is DvlSampleData ? dvlSample : imuSample);
            if (hasGps || reckoned) (x, y) = (reckoning.X, reckoning.Y);
        }

        var zEvidence = hasDepth ? FusionComponentEvidence.Measured(depthSample) :
            gps.Z.HasValue || gps.AltitudeMeters.HasValue ? FusionComponentEvidence.Measured(gpsSample) :
            prior?.VerticalPosition.Hold(context, end) ?? default;
        var z = hasDepth ? (depth.AltitudeMeters ?? -depth.DepthMeters) : gps.Z ?? gps.AltitudeMeters ??
            (zEvidence.Mode == FusionComponentMode.Held ? previous!.Value.Pose.Z : 0);

        var yawEvidence = imu.YawDeg.HasValue ? FusionComponentEvidence.Measured(imuSample) :
            gps.CourseDeg.HasValue ? FusionComponentEvidence.Derived(gpsSample) :
            prior?.Yaw.Hold(context, end) ?? default;
        var yaw = imu.YawDeg ?? gps.CourseDeg ??
            (yawEvidence.Mode == FusionComponentMode.Held ? previous!.Value.Pose.YawDeg : 0);

        var rollEvidence = imu.RollDeg.HasValue ? FusionComponentEvidence.Measured(imuSample) :
            prior?.Roll.Hold(context, end) ?? default;
        var pitchEvidence = imu.PitchDeg.HasValue ? FusionComponentEvidence.Measured(imuSample) :
            prior?.Pitch.Hold(context, end) ?? default;
        var roll = imu.RollDeg ?? (rollEvidence.Mode == FusionComponentMode.Held ? previous!.Value.Attitude.RollDeg : 0);
        var pitch = imu.PitchDeg ?? (pitchEvidence.Mode == FusionComponentMode.Held ? previous!.Value.Attitude.PitchDeg : 0);

        // GPS ground velocity requires both speed and course. Heading is not a substitute for course.
        var horizontalVelocity = gps.SpeedMps.HasValue && gps.CourseDeg.HasValue
            ? FusionComponentEvidence.Derived(gpsSample) : default;
        var courseRad = ((gps.CourseDeg ?? 0) % 360) * Math.PI / 180;
        var vx = horizontalVelocity.Mode == FusionComponentMode.Derived ? gps.SpeedMps!.Value * Math.Cos(courseRad) : 0;
        var vy = horizontalVelocity.Mode == FusionComponentMode.Derived ? gps.SpeedMps!.Value * Math.Sin(courseRad) : 0;

        if (reckoned && !hasGps)
        {
            horizontalVelocity = xy;
            (vx, vy) = (reckoning!.WorldVx, reckoning.WorldVy);
        }

        var verticalVelocity = default(FusionComponentEvidence);
        double vz = 0;
        if (zEvidence.Mode == FusionComponentMode.Measured && zEvidence.Observation is { } currentZ &&
            prior?.VerticalPosition is { Mode: FusionComponentMode.Measured, Observation: { } oldZ } &&
            currentZ.SameSensor(oldZ) && oldZ.CaptureUtc < currentZ.CaptureUtc &&
            (context.TimestampUtc - oldZ.CaptureUtc).TotalMilliseconds <= context.MaxSampleAgeMs)
        {
            var dt = (currentZ.CaptureUtc - oldZ.CaptureUtc).TotalSeconds;
            var estimate = (z - previous!.Value.Pose.Z) / dt;
            if (double.IsFinite(estimate))
            {
                vz = estimate;
                verticalVelocity = new(FusionComponentMode.Derived, currentZ, oldZ);
            }
        }

        var angularVelocity = hasImu ? FusionComponentEvidence.Measured(imuSample) : default;
        var rates = 180.0 / Math.PI;
        var yawRate = hasImu ? imu.GzRadSec * rates : 0;

        var evidence = new FusionTemporalEvidence(domain, context.TimestampUtc, used.Min(x => x.TimestampUtc), end,
            xy, zEvidence, yawEvidence, rollEvidence, pitchEvidence, horizontalVelocity, verticalVelocity, angularVelocity);
        summary += $"; xy={xy.Mode}; z={zEvidence.Mode}; yaw={yawEvidence.Mode}; roll={rollEvidence.Mode}; " +
            $"pitch={pitchEvidence.Mode}; vxy={horizontalVelocity.Mode}; vz={verticalVelocity.Mode}; rates={angularVelocity.Mode}";

        return new FusedState(
            VehicleId: context.VehicleId, TimestampUtc: end,
            Pose: new VehiclePose(x, y, z, yaw, context.FrameId),
            Twist: new VehicleTwist(vx, vy, vz, yawRate),
            Attitude: new VehicleAttitude(roll, pitch, yaw,
                hasImu ? imu.GxRadSec * rates : 0, hasImu ? imu.GyRadSec * rates : 0, yawRate),
            Quality: FusionQuality.FromInputs(confidence, evidence.AgeMsAt(context.TimestampUtc), used.Length, rejectedCount, summary),
            FrameId: context.FrameId, InputSampleIds: used.Select(x => x.SampleId).ToArray(), TraceId: context.TraceId
        ) { TemporalEvidence = evidence };
    }
}
