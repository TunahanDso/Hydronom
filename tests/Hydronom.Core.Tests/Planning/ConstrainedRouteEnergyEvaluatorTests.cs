using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Planning.Evaluation;
using Xunit;

namespace Hydronom.Core.Tests.Planning;

public sealed class ConstrainedRouteEnergyEvaluatorTests
{
    [Fact]
    public void HydP05_SelectsFeasibleDetourWhenShortestIsForbidden_AbortsWhenAllInvalid_AndNeverAssumesUnknownEnergyUnlimited()
    {
        var noGo = new[] { new NoGoZoneCylinder("restricted_port", new Vec3(50.0, 0.0, 0.0), RadiusM: 12.0) };

        var shortestForbidden = new RouteCandidate(
            "direct_short",
            new[] { new Vec3(0, 0, 0), new Vec3(100, 0, 0) },
            PlannedSpeedMps: 1.5,
            ObservationAgeSeconds: 0.3);

        var feasibleDetour = new RouteCandidate(
            "detour_north",
            new[] { new Vec3(0, 0, 0), new Vec3(50, 20, 0), new Vec3(100, 0, 0) },
            PlannedSpeedMps: 1.5,
            ObservationAgeSeconds: 0.4);

        var sharpHairpin = new RouteCandidate(
            "sharp_hairpin",
            new[] { new Vec3(0, 0, 0), new Vec3(2, 0, 0), new Vec3(2, 2, 0), new Vec3(100, 25, 0) },
            PlannedSpeedMps: 1.5,
            ObservationAgeSeconds: 0.3);

        var constraints = new RouteEnergyAndMotionConstraints(
            AvailableEnergyWh: 120.0,
            MinimumReserveEnergyWh: 20.0,
            NominalEnergyRateWhPerMeter: 0.6,
            HeadwindEnergyFactorWhPerMeterPerMps: 0.1,
            MaxAllowedObservationAgeSeconds: 2.0,
            MinTurningRadiusM: 3.0,
            MaxSpeedMps: 2.5);

        // 1. Shortest enters no-go zone, hairpin violates MinTurningRadiusM -> feasible detour selected!
        var decision = ConstrainedRouteEnergyEvaluator.EvaluateCandidates(
            new[] { shortestForbidden, feasibleDetour, sharpHairpin }, constraints, noGo);

        Assert.True(decision.HasFeasibleRoute);
        Assert.False(decision.Aborted);
        Assert.NotNull(decision.SelectedCandidate);
        Assert.Equal("detour_north", decision.SelectedCandidate!.CandidateId);
        Assert.Contains(decision.AllEvaluations, e => e.CandidateId == "direct_short" && e.RejectionReasons.Contains("NO_GO_ZONE_VIOLATION:restricted_port"));
        Assert.Contains(decision.AllEvaluations, e => e.CandidateId == "sharp_hairpin" && e.RejectionReasons[0].StartsWith("TURNING_RADIUS_VIOLATION"));

        // 2. Insufficient energy reserve across ALL candidates -> explicit justified abort!
        var lowBattery = constraints with { AvailableEnergyWh = 35.0 };
        var abortLowBatt = ConstrainedRouteEnergyEvaluator.EvaluateCandidates(
            new[] { shortestForbidden, feasibleDetour }, lowBattery, noGo);
        Assert.False(abortLowBatt.HasFeasibleRoute);
        Assert.True(abortLowBatt.Aborted);
        Assert.Null(abortLowBatt.SelectedCandidate);
        Assert.Contains("ENERGY_RESERVE_INSUFFICIENT", abortLowBatt.ReasonCode);

        // 3. CRITICAL NEGATIVE INVARIANT: Unknown energy (null) is NEVER assumed unlimited!
        var unknownEnergy = constraints with { AvailableEnergyWh = null };
        var abortUnknownEnergy = ConstrainedRouteEnergyEvaluator.EvaluateCandidates(
            new[] { feasibleDetour }, unknownEnergy, noGo);
        Assert.False(abortUnknownEnergy.HasFeasibleRoute);
        Assert.True(abortUnknownEnergy.Aborted);
        Assert.Contains("ENERGY_UNKNOWN_NOT_ASSUMED_UNLIMITED", abortUnknownEnergy.ReasonCode);

        // 4. Stale observation age rejected!
        var staleCandidate = feasibleDetour with { ObservationAgeSeconds = 5.5 };
        var abortStale = ConstrainedRouteEnergyEvaluator.EvaluateCandidates(new[] { staleCandidate }, constraints, noGo);
        Assert.True(abortStale.Aborted);
        Assert.Contains("STALE_OBSERVATION", abortStale.ReasonCode);
    }
}
