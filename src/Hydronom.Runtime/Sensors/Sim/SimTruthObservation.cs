using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Simulation.Truth;

namespace Hydronom.Runtime.Sensors.Sim;

/// <summary>Truth-fed backends must never fall back to fabricated measurements.</summary>
internal static class SimTruthObservation
{
    public const double MaxTruthAgeMs = 2000;

    public static PhysicsTruthState Require(IPhysicsTruthProvider? provider, DateTime? nowUtc = null)
    {
        // One read, including the original timestamp; no separate availability/timestamp race.
        var truth = provider?.GetLatestTruth() ?? default;
        var now = nowUtc ?? DateTime.UtcNow;
        if (now == default || now.Kind != DateTimeKind.Utc)
            throw new InvalidOperationException("PHYSICS_TRUTH_CLOCK_INVALID");
        if (!truth.IsValidObservationAt(now) || (now - truth.TimestampUtc).TotalMilliseconds > MaxTruthAgeMs)
            throw new InvalidOperationException("PHYSICS_TRUTH_UNAVAILABLE_OR_STALE");
        if (!string.Equals(truth.FrameId, "map", StringComparison.Ordinal))
            throw new InvalidOperationException("PHYSICS_TRUTH_FRAME_UNSUPPORTED");
        return truth;
    }

    public static SimObservationProvenance From(PhysicsTruthState truth) =>
        new(truth.VehicleId, truth.FrameId, truth.TraceId, truth.TimestampUtc);
}
