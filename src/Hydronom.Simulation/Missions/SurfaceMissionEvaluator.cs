using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Collision;

namespace Hydronom.Simulation.Missions;

public sealed record DirectionalGate2D(
    string GateId,
    Vec3 LeftPostWorldM,
    Vec3 RightPostWorldM,
    Vec3 RequiredForwardDirWorld)
{
    public Vec3 CenterWorldM => (LeftPostWorldM + RightPostWorldM) * 0.5;
}

public enum GateCrossingOutcome
{
    NoCrossing = 0,
    ValidForwardCrossing = 1,
    RejectedReverseCrossing = 2,
    RejectedOutsideGatePosts = 3
}

public sealed record SurfaceSlalomMissionReport(
    bool Succeeded,
    IReadOnlyList<string> PassedGatesInOrder,
    int RejectedReverseCrossings,
    int RejectedOutOfOrderCrossings,
    int ContactCount,
    double MinObstacleClearanceM,
    double RmsCrossTrackErrorM,
    double ElapsedSeconds,
    double EnergyConsumedWh,
    string ReasonCode);

public enum SurfaceDegradedBehavior
{
    NominalMission = 0,
    DegradedHeadingHoldSlowSafeStop = 1,
    DegradedSingleThrusterSafeReturnBlocked = 2,
    SafeStopFaultLatched = 3
}

public sealed record SurfaceDegradedEvaluation(
    SurfaceDegradedBehavior Behavior,
    bool MissionAllowedToComplete,
    string ReasonCode);

/// <summary>
/// Platform-agnostic surface-vessel geometric gate crossing, slalom referee, and degraded-capability
/// policy evaluator (HYD-M01..M04).
/// </summary>
public static class SurfaceMissionEvaluator
{
    /// <summary>
    /// Exact continuous 2D segment-segment intersection test between consecutive vehicle positions
    /// <paramref name="prevPos"/> -&gt; <paramref name="currPos"/> and the gate line segment
    /// <c>LeftPost -&gt; RightPost</c>. Never misses a crossing between discrete steps; rejects reverse
    /// direction and passes outside the gate posts.
    /// </summary>
    public static GateCrossingOutcome EvaluateSegmentGateCrossing(
        Vec3 prevPos,
        Vec3 currPos,
        DirectionalGate2D gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        double dx = currPos.X - prevPos.X;
        double dy = currPos.Y - prevPos.Y;
        double gx = gate.RightPostWorldM.X - gate.LeftPostWorldM.X;
        double gy = gate.RightPostWorldM.Y - gate.LeftPostWorldM.Y;

        double denom = dx * gy - dy * gx;
        if (Math.Abs(denom) < 1e-12)
            return GateCrossingOutcome.NoCrossing; // Parallel to gate line

        double qpx = gate.LeftPostWorldM.X - prevPos.X;
        double qpy = gate.LeftPostWorldM.Y - prevPos.Y;

        double t = (qpx * gy - qpy * gx) / denom; // along vehicle step [0, 1]
        double u = (qpx * dy - qpy * dx) / denom; // along gate segment [0, 1]

        if (t < 0.0 || t > 1.0)
            return GateCrossingOutcome.NoCrossing;

        if (u < 0.0 || u > 1.0)
            return GateCrossingOutcome.RejectedOutsideGatePosts;

        double dirDot = dx * gate.RequiredForwardDirWorld.X + dy * gate.RequiredForwardDirWorld.Y;
        return dirDot > 1e-9
            ? GateCrossingOutcome.ValidForwardCrossing
            : GateCrossingOutcome.RejectedReverseCrossing;
    }

    public static SurfaceSlalomMissionReport EvaluateSlalomRun(
        IReadOnlyList<Vec3> trajectoryWorldM,
        IReadOnlyList<DirectionalGate2D> orderedGates,
        CollisionWorld3D obstacleWorld,
        double vehicleCollisionRadiusM,
        double dtSeconds,
        double energyConsumedWh)
    {
        ArgumentNullException.ThrowIfNull(trajectoryWorldM);
        ArgumentNullException.ThrowIfNull(orderedGates);
        ArgumentNullException.ThrowIfNull(obstacleWorld);

        var passed = new List<string>();
        int nextGateIdx = 0;
        int reverseCount = 0;
        int outOfOrderCount = 0;
        int contactCount = 0;
        double minClearance = double.PositiveInfinity;
        double sumCrossTrackSq = 0.0;

        for (int i = 0; i < trajectoryWorldM.Count; i++)
        {
            var pos = trajectoryWorldM[i];
            var vehCol = Collider3D.Sphere("usv", pos, vehicleCollisionRadiusM);
            double c = obstacleWorld.ComputeMinimumClearanceM(vehCol);
            if (c < minClearance) minClearance = c;
            contactCount += obstacleWorld.DetectContacts(vehCol).Count;

            if (i > 0)
            {
                var prev = trajectoryWorldM[i - 1];
                for (int g = 0; g < orderedGates.Count; g++)
                {
                    var outcome = EvaluateSegmentGateCrossing(prev, pos, orderedGates[g]);
                    if (outcome == GateCrossingOutcome.RejectedReverseCrossing)
                    {
                        reverseCount++;
                    }
                    else if (outcome == GateCrossingOutcome.ValidForwardCrossing)
                    {
                        if (g == nextGateIdx)
                        {
                            passed.Add(orderedGates[g].GateId);
                            nextGateIdx++;
                        }
                        else
                        {
                            outOfOrderCount++;
                        }
                    }
                }
            }

            // Cross-track error relative to current active gate center line
            if (orderedGates.Count > 0)
            {
                int refIdx = Math.Min(nextGateIdx, orderedGates.Count - 1);
                var gate = orderedGates[refIdx];
                var fwd = gate.RequiredForwardDirWorld;
                double fLen = Math.Sqrt(fwd.X * fwd.X + fwd.Y * fwd.Y);
                if (fLen > 1e-9)
                {
                    double nx = -fwd.Y / fLen;
                    double ny = fwd.X / fLen;
                    double cte = (pos.X - gate.CenterWorldM.X) * nx + (pos.Y - gate.CenterWorldM.Y) * ny;
                    sumCrossTrackSq += cte * cte;
                }
            }
        }

        double rmsCte = trajectoryWorldM.Count > 0 ? Math.Sqrt(sumCrossTrackSq / trajectoryWorldM.Count) : 0.0;
        double elapsed = Math.Max(0, trajectoryWorldM.Count - 1) * dtSeconds;
        bool allGatesPassed = passed.Count == orderedGates.Count;
        bool succeeded = allGatesPassed && contactCount == 0;

        string reason = contactCount > 0
            ? $"FAILED_COLLISION(contacts={contactCount})"
            : allGatesPassed
                ? "SLALOM_COMPLETED_CLEAN"
                : $"INCOMPLETE_GATES({passed.Count}/{orderedGates.Count})";

        return new SurfaceSlalomMissionReport(
            Succeeded: succeeded,
            PassedGatesInOrder: passed,
            RejectedReverseCrossings: reverseCount,
            RejectedOutOfOrderCrossings: outOfOrderCount,
            ContactCount: contactCount,
            MinObstacleClearanceM: minClearance,
            RmsCrossTrackErrorM: rmsCte,
            ElapsedSeconds: elapsed,
            EnergyConsumedWh: energyConsumedWh,
            ReasonCode: reason);
    }

    /// <summary>
    /// Evaluates degraded surface capability under GNSS outage and/or single-thruster loss (HYD-M04).
    /// Ensures degraded fallback activates and an impossible turn NEVER reports mission completed.
    /// </summary>
    public static SurfaceDegradedEvaluation EvaluateDegradedCapability(
        bool gnssValid,
        bool portThrusterHealthy,
        bool starboardThrusterHealthy,
        bool missionRequiresBothTurnDirections)
    {
        if (!portThrusterHealthy && !starboardThrusterHealthy)
        {
            return new SurfaceDegradedEvaluation(
                SurfaceDegradedBehavior.SafeStopFaultLatched,
                MissionAllowedToComplete: false,
                ReasonCode: "DUAL_THRUSTER_LOSS_SAFE_STOP");
        }

        bool singleThrusterLost = !portThrusterHealthy || !starboardThrusterHealthy;
        if (!gnssValid && singleThrusterLost)
        {
            return new SurfaceDegradedEvaluation(
                SurfaceDegradedBehavior.SafeStopFaultLatched,
                MissionAllowedToComplete: false,
                ReasonCode: "COMBINED_GNSS_AND_THRUSTER_LOSS_ABORT");
        }

        if (!gnssValid)
        {
            return new SurfaceDegradedEvaluation(
                SurfaceDegradedBehavior.DegradedHeadingHoldSlowSafeStop,
                MissionAllowedToComplete: false,
                ReasonCode: "GNSS_LOSS_HEADING_HOLD_STOP_NO_GLOBAL_COMPLETION");
        }

        if (singleThrusterLost && missionRequiresBothTurnDirections)
        {
            return new SurfaceDegradedEvaluation(
                SurfaceDegradedBehavior.DegradedSingleThrusterSafeReturnBlocked,
                MissionAllowedToComplete: false,
                ReasonCode: "SINGLE_THRUSTER_LOSS_UNEXECUTABLE_TURN_ABORT");
        }

        return new SurfaceDegradedEvaluation(
            SurfaceDegradedBehavior.NominalMission,
            MissionAllowedToComplete: true,
            ReasonCode: "NOMINAL");
    }
}
