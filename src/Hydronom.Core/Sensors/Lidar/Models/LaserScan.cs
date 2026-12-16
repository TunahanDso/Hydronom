namespace Hydronom.Core.Sensors.Lidar.Models;

/// <summary>
/// 2D LiDAR range scan modeli.
/// Açılar derece cinsindedir, mesafeler metredir.
/// </summary>
public readonly record struct LaserScan(
    double AngleMinDeg,
    double AngleMaxDeg,
    double AngleIncrementDeg,
    double RangeMinMeters,
    double RangeMaxMeters,
    IReadOnlyList<double> RangesMeters,
    IReadOnlyList<LidarPoint2D> Points,
    IReadOnlyList<LidarObstacleHint> ObstacleHints,
    DateTime TimestampUtc
)
{
    public int BeamCount => RangesMeters?.Count ?? 0;

    public bool HasRanges => BeamCount > 0;

    public double? NearestRangeMeters
    {
        get
        {
            if (RangesMeters is null || RangesMeters.Count == 0)
            {
                return null;
            }

            /*
             * record struct içinde lambda this/instance member'lara doğrudan erişince
             * CS1673 hatası verebilir. Bu yüzden range sınırlarını local değişkene alıyoruz.
             */
            var minRange = RangeMinMeters;
            var maxRange = RangeMaxMeters;

            var nearest = RangesMeters
                .Where(x => double.IsFinite(x) && x >= minRange && x <= maxRange)
                .DefaultIfEmpty(double.PositiveInfinity)
                .Min();

            return double.IsPositiveInfinity(nearest) ? null : nearest;
        }
    }

    /// <summary>Points are expressed in this frame; bearing angles are relative to the sensor.</summary>
    public string PointFrameId { get; init; } = "";
    public string BearingFrameId { get; init; } = "";

    public bool IsValidObservation
    {
        get
        {
            if (TimestampUtc == default || TimestampUtc.Kind != DateTimeKind.Utc ||
                !double.IsFinite(AngleMinDeg) || !double.IsFinite(AngleMaxDeg) ||
                !double.IsFinite(AngleIncrementDeg) || AngleIncrementDeg <= 0 ||
                !double.IsFinite(RangeMinMeters) || !double.IsFinite(RangeMaxMeters) ||
                RangeMinMeters < 0 || RangeMaxMeters < RangeMinMeters ||
                RangesMeters is null || Points is null || ObstacleHints is null ||
                BeamCount < 2 || Points.Count != BeamCount ||
                string.IsNullOrWhiteSpace(PointFrameId) || string.IsNullOrWhiteSpace(BearingFrameId) ||
                Math.Abs(AngleMinDeg + (BeamCount - 1) * AngleIncrementDeg - AngleMaxDeg) > 1e-6)
                return false;

            for (int i = 0; i < BeamCount; i++)
            {
                var range = RangesMeters[i];
                var point = Points[i];
                if (!double.IsFinite(range) || range < RangeMinMeters || range > RangeMaxMeters ||
                    !point.IsFinite || point.RangeMeters != range ||
                    Math.Abs(point.AngleDeg - (AngleMinDeg + i * AngleIncrementDeg)) > 1e-6 ||
                    (point.Hit && string.IsNullOrWhiteSpace(point.ObjectId)) ||
                    (!point.Hit && (range != RangeMaxMeters || !string.IsNullOrEmpty(point.ObjectId))))
                    return false;
            }

            foreach (var hint in ObstacleHints)
                if (string.IsNullOrWhiteSpace(hint.ObjectId) || !double.IsFinite(hint.RangeMeters) ||
                    hint.RangeMeters < RangeMinMeters || hint.RangeMeters > RangeMaxMeters ||
                    !double.IsFinite(hint.BearingDeg) || !double.IsFinite(hint.HitX) || !double.IsFinite(hint.HitY))
                    return false;

            return true;
        }
    }

    // Preserve raw values and timestamps. Sanitizing a corrupt beam into max range
    // would falsely mark unknown space clear; validation is a separate operation.
    public LaserScan Sanitized() => this with
    {
        RangesMeters = Array.AsReadOnly((RangesMeters ?? Array.Empty<double>()).ToArray()),
        Points = Array.AsReadOnly((Points ?? Array.Empty<LidarPoint2D>()).ToArray()),
        ObstacleHints = Array.AsReadOnly((ObstacleHints ?? Array.Empty<LidarObstacleHint>()).ToArray())
    };
}
