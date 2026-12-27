using Hydronom.Core.Domain;
using Hydronom.Core.Sensors.Common.Models;

namespace Hydronom.Core.Coordinates;

/// <summary>
/// Bridges sensor observation identities/samples to strongly-typed coordinate frames and conventions.
/// </summary>
public static class SensorFrameExtensions
{
    public static FrameId GetCoordinateFrameId(this SensorIdentity identity) =>
        FrameId.Parse(identity.FrameId);

    public static CoordinateConvention GetCoordinateConvention(this SensorIdentity identity) =>
        identity.FrameConvention switch
        {
            SensorFrameConvention.World => CoordinateConvention.Enu,
            SensorFrameConvention.Map => CoordinateConvention.Enu,
            SensorFrameConvention.LocalEnu => CoordinateConvention.Enu,
            SensorFrameConvention.LocalNed => CoordinateConvention.Ned,
            SensorFrameConvention.Body => CoordinateConvention.Flu,
            SensorFrameConvention.BaseLink => CoordinateConvention.Flu,
            SensorFrameConvention.SensorFrame => CoordinateConvention.Flu,
            SensorFrameConvention.ImuFrame => CoordinateConvention.Flu,
            SensorFrameConvention.GpsFrame => CoordinateConvention.Flu,
            SensorFrameConvention.LidarFrame => CoordinateConvention.Flu,
            SensorFrameConvention.CameraOptical => CoordinateConvention.Optical,
            _ => CoordinateConvention.Unknown
        };

    public static FramedVector3 ToFramedVector(this SensorSample sample, Vec3 value, string siUnit)
    {
        SiUnits.EnsureFinite(value, nameof(value));
        var frameId = sample.Sensor.GetCoordinateFrameId();
        var convention = sample.Sensor.GetCoordinateConvention();
        return new FramedVector3(
            Frame: frameId,
            Convention: convention,
            Value: value,
            Unit: siUnit,
            TimestampUtc: sample.TimestampUtc != default && sample.TimestampUtc.Kind == DateTimeKind.Utc
                ? sample.TimestampUtc
                : null);
    }
}
