using Hydronom.ResilienceLab.Domain;

namespace Hydronom.ResilienceLab.Metrics;

public sealed record RunComparisonReport(
    string LeftRunId,
    string RightRunId,
    string ScenarioId,
    string LeftTerminalStatus,
    string RightTerminalStatus,
    double DurationDeltaSec,
    double PathLengthDeltaM,
    double EnergyDeltaWh,
    double MeanXteDeltaM,
    double MaxDeviationM,
    bool IdenticalTerminalStatus,
    bool TrajectoryDiverged,
    string Summary);

/// <summary>
/// Compares two experiment runs (baseline vs fault, seed A vs seed B, or software version A vs B).
/// </summary>
public static class RunComparator
{
    public static RunComparisonReport Compare(RunExecutionRecord left, RunExecutionRecord right)
    {
        double maxDev = 0.0;
        var leftByTick = left.Trace.ToDictionary(t => t.Tick);
        foreach (var rt in right.Trace)
        {
            if (leftByTick.TryGetValue(rt.Tick, out var lt))
            {
                double d = Math.Sqrt(
                    Math.Pow(rt.PosX - lt.PosX, 2) +
                    Math.Pow(rt.PosY - lt.PosY, 2) +
                    Math.Pow(rt.PosZ - lt.PosZ, 2));
                if (double.IsFinite(d) && d > maxDev)
                    maxDev = d;
            }
        }

        double durDelta = right.MissionDurationSec - left.MissionDurationSec;
        double pathDelta = right.TotalPathLengthM - left.TotalPathLengthM;
        double energyDelta = right.EnergyConsumedWh - left.EnergyConsumedWh;
        double xteDelta = right.MeanCrossTrackErrorM - left.MeanCrossTrackErrorM;
        bool sameStatus = string.Equals(left.RawTerminalStatus, right.RawTerminalStatus, StringComparison.OrdinalIgnoreCase);
        bool diverged = !sameStatus || maxDev > 0.01 || Math.Abs(durDelta) > 0.05 || Math.Abs(energyDelta) > 1e-4;

        string summary =
            $"{left.RunId} ({left.RawTerminalStatus}) vs {right.RunId} ({right.RawTerminalStatus}): " +
            $"dDur={durDelta:+0.00;-0.00;0.00}s, dPath={pathDelta:+0.00;-0.00;0.00}m, dE={energyDelta:+0.0000;-0.0000;0.0000}Wh, maxDev={maxDev:F3}m";

        return new RunComparisonReport(
            LeftRunId: left.RunId,
            RightRunId: right.RunId,
            ScenarioId: right.ScenarioId,
            LeftTerminalStatus: left.RawTerminalStatus,
            RightTerminalStatus: right.RawTerminalStatus,
            DurationDeltaSec: durDelta,
            PathLengthDeltaM: pathDelta,
            EnergyDeltaWh: energyDelta,
            MeanXteDeltaM: xteDelta,
            MaxDeviationM: maxDev,
            IdenticalTerminalStatus: sameStatus,
            TrajectoryDiverged: diverged,
            Summary: summary);
    }
}
