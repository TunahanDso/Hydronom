using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules;
using Hydronom.Core.State.Authority;
using Hydronom.Runtime.StateRuntime;

namespace Hydronom.Runtime.Control;

public enum PerceptionSource { SimulationWorld, SimulationWorldAndExternal }

/// <summary>Original observation timing, distinct from analysis/decision publication time.</summary>
public readonly record struct PerceptionEvidence(
    PerceptionSource Source, VehicleStateSourceKind StateSource, long StateRevision,
    DateTime StateSampleUtc, DateTime? ExternalSampleUtc, double ExternalMaxAgeMs, long CapturedTick, long TaskRevision = -1, long WorldRevision = -1)
{
    public static bool FreshUtc(DateTime sample, DateTime now, double maxAgeMs) =>
        sample != default && sample.Kind == DateTimeKind.Utc && now.Kind == DateTimeKind.Utc &&
        double.IsFinite(maxAgeMs) && maxAgeMs > 0 && sample <= now &&
        (now - sample).TotalMilliseconds <= maxAgeMs;

    public bool IsFresh(DateTime nowUtc, long nowTick) =>
        StateRevision > 0 && SimulationActuationGate.Fresh(CapturedTick, nowTick, SimulationActuationGate.MaxControlAgeMs) &&
        FreshUtc(StateSampleUtc, nowUtc, SimulationActuationGate.MaxControlAgeMs) &&
        (Source == PerceptionSource.SimulationWorld && ExternalSampleUtc is null ||
         Source == PerceptionSource.SimulationWorldAndExternal && ExternalSampleUtc is { } external &&
         FreshUtc(external, nowUtc, ExternalMaxAgeMs));

    public bool CanSupport(PerceptionEvidence current, DateTime nowUtc, long nowTick) =>
        IsFresh(nowUtc, nowTick) && current.IsFresh(nowUtc, nowTick) &&
        Source == current.Source && StateSource == current.StateSource && TaskRevision == current.TaskRevision && WorldRevision == current.WorldRevision &&
        StateRevision <= current.StateRevision;
}

public sealed record RuntimePerceptionSnapshot(FusedFrame? Frame, PerceptionEvidence? Evidence, string Reason)
{
    public static RuntimePerceptionSnapshot Unavailable(string reason) => new(null, null, reason);
}

/// <summary>Validate original values before downstream sanitizers can turn invalid data into clear space.</summary>
public static class PerceptionValidation
{
    public const int MaxObstacleCount = 2048;

    public static bool ValidFrame(FusedFrame? frame)
    {
        if (frame is null || frame.TimestampUtc == default || frame.TimestampUtc.Kind != DateTimeKind.Utc ||
            !Finite(frame.Position) || !double.IsFinite(frame.HeadingDeg) ||
            (frame.Target is { } target && !Finite(target)) ||
            frame.Obstacles is null || frame.Obstacles.Count > MaxObstacleCount)
            return false;

        foreach (var obstacle in frame.Obstacles)
        {
            if (obstacle is null || !Finite(obstacle.Position) || !double.IsFinite(obstacle.RadiusM) ||
                obstacle.RadiusM < 0 || !FiniteDistance(frame.Position, obstacle.Position))
                return false;
        }

        return frame.Target is not { } t || FiniteDistance(frame.Position, t);
    }

    public static bool TryEvidence(SimulationControlSnapshot state, FusedFrame? external,
        bool externalRequired, double externalMaxAgeMs, DateTime nowUtc, long nowTick,
        out PerceptionEvidence evidence, long taskRevision = -1, long worldRevision = -1)
    {
        evidence = default;
        if (!state.State.IsFinite || state.Revision <= 0 || state.SampleUtc is not { } sample ||
            state.Source is not (VehicleStateSourceKind.PhysicsTruth or VehicleStateSourceKind.ExternalPose) ||
            !PerceptionEvidence.FreshUtc(sample, nowUtc, SimulationActuationGate.MaxControlAgeMs))
            return false;
        var limit = Math.Min(externalMaxAgeMs, SimulationActuationGate.MaxControlAgeMs);
        if (external is null)
        {
            if (externalRequired || state.Source == VehicleStateSourceKind.ExternalPose)
                return false;
        }
        else if (!ValidFrame(external) || !PerceptionEvidence.FreshUtc(external.TimestampUtc, nowUtc, limit) ||
            (state.Source == VehicleStateSourceKind.ExternalPose && sample != external.TimestampUtc))
            return false;

        evidence = new(external is null ? PerceptionSource.SimulationWorld : PerceptionSource.SimulationWorldAndExternal,
            state.Source, state.Revision, sample, external?.TimestampUtc, limit, nowTick, taskRevision, worldRevision);
        return evidence.IsFresh(nowUtc, nowTick);
    }

    public static bool ValidAnalysis(Insights? insights, AdvancedAnalysisReport report, DecisionAdviceProfile advice)
    {
        return insights is not null && Clearance(insights.ClearanceLeft) && Clearance(insights.ClearanceRight) &&
            Clearance(report.ClearanceLeft) && Clearance(report.ClearanceRight) &&
            Clearance(report.ClosestSurfaceDistanceM) && double.IsFinite(report.FrontRiskScore) &&
            double.IsFinite(report.LeftScore) && double.IsFinite(report.RightScore) &&
            double.IsFinite(report.BestHeadingOffsetDeg) && double.IsFinite(report.CorridorCenterOffsetDeg) &&
            double.IsFinite(report.CorridorWidthMeters) && double.IsFinite(report.CorridorClearanceMeters) &&
            double.IsFinite(report.CorridorConfidence) && double.IsFinite(advice.MaxSpeedScale) &&
            double.IsFinite(advice.ThrottleScale) && double.IsFinite(advice.YawAggressionScale) &&
            double.IsFinite(advice.ArrivalCautionScale) && double.IsFinite(advice.ObstacleAvoidanceUrgency) &&
            double.IsFinite(advice.HoldPreference) && double.IsFinite(advice.CorridorCenterOffsetDeg) &&
            double.IsFinite(advice.CorridorWidthMeters) && double.IsFinite(advice.CorridorClearanceMeters) &&
            double.IsFinite(advice.CorridorConfidence);
    }

    public static bool ValidIntent(ControlIntent? intent) =>
        intent is not null && Enum.IsDefined(intent.Kind) &&
        double.IsFinite(intent.TargetPosition.X) && double.IsFinite(intent.TargetPosition.Y) &&
        double.IsFinite(intent.TargetPosition.Z) && double.IsFinite(intent.TargetHeadingDeg) &&
        double.IsFinite(intent.DesiredForwardSpeedMps) && double.IsFinite(intent.DesiredDepthMeters) &&
        double.IsFinite(intent.DesiredAltitudeMeters) && double.IsFinite(intent.RiskLevel) &&
        intent.RiskLevel >= 0 && intent.RiskLevel <= 1;

    private static bool Clearance(double value) => value >= 0 && !double.IsNaN(value);
    private static bool Finite(Vec2 p) => double.IsFinite(p.X) && double.IsFinite(p.Y);
    private static bool FiniteDistance(Vec2 a, Vec2 b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return double.IsFinite(dx * dx + dy * dy);
    }
}
