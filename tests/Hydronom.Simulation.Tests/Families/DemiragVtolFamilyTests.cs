using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Missions;
using Xunit;

namespace Hydronom.Simulation.Tests.Families;

/// <summary>
/// HYD-V01..V04: Demirağ VTOL UAV family acceptance and negative counter-example tests.
/// </summary>
public sealed class DemiragVtolFamilyTests
{
    private static VehicleProfile LoadProfile(string profileId)
    {
        string repoRoot = FindRepoRoot();
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);
        var profile = profiles.Single(p => string.Equals(p.Identity.ProfileId, profileId, StringComparison.OrdinalIgnoreCase));
        var validation = VehicleProfileValidator.Validate(profile);
        Assert.True(validation.IsValid, string.Join(" | ", validation.Errors));
        return profile;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate Hydronom.sln.");
    }

    [Fact]
    public void V01_VtolModelScope_ValidatesDemirag_RejectsQuadrotorAndMissingTransitionData()
    {
        // Positive: Demirağ 4+1 VTOL profile passes strict schema and full VTOL qualification.
        var demirag = LoadProfile("hydronom_vtol_demirag_2026");
        var vtolSpec = VtolAeroSpecification.FromProfile(demirag);
        var vtolModel = new VtolAerialDynamicsModel(vtolSpec);

        var qual = vtolModel.EvaluateQualification();
        Assert.True(qual.IsQualifiedForProductionVtol);
        Assert.Equal(VtolModelMaturity.ValidatedEnvelope, qual.Maturity);
        Assert.Equal("wind_tunnel_bench_v1", qual.DataSource);

        // Negative 1: Simple quadrotor profile MUST NOT qualify for full VTOL acceptance.
        var quad = LoadProfile("hydronom_uav_quad_ref");
        var quadModel = new VtolAerialDynamicsModel(VtolAeroSpecification.FromProfile(quad));
        var quadQual = quadModel.EvaluateQualification();
        Assert.False(quadQual.IsQualifiedForProductionVtol);
        Assert.Equal(VtolModelMaturity.UnqualifiedQuadrotorOnly, quadQual.Maturity);
        Assert.Throws<InvalidOperationException>(() =>
            quadModel.ComputeWrench(RigidBody6DofState.Zero, Vec3.Zero, 30.0, 0.0, 0.0, Vec3.Zero, VtolAerodynamicRegime.FixedWingCruise));

        // Negative 2: Missing transition aerodynamic data cannot pass production VTOL; runs ONLY under ResearchOnly.
        var missingTransitionSpec = vtolSpec with { HasTransitionAeroData = false };
        var researchModel = new VtolAerialDynamicsModel(missingTransitionSpec);
        Assert.False(researchModel.EvaluateQualification().IsQualifiedForProductionVtol);
        Assert.Equal(VtolModelMaturity.ResearchOnly, researchModel.Maturity);
        Assert.Throws<InvalidOperationException>(() =>
            researchModel.ComputeWrench(
                new RigidBody6DofState(new Vec3(0, 0, 30), Orientation.Zero, new Vec3(12, 0, 0), Vec3.Zero),
                Vec3.Zero, 40.0, 20.0, 0.05, Vec3.Zero, VtolAerodynamicRegime.Transition, allowResearchOnly: false));

        var researchEval = researchModel.ComputeWrench(
            new RigidBody6DofState(new Vec3(0, 0, 30), Orientation.Zero, new Vec3(12, 0, 0), Vec3.Zero),
            Vec3.Zero, 40.0, 20.0, 0.05, Vec3.Zero, VtolAerodynamicRegime.Transition, allowResearchOnly: true);
        Assert.True(researchEval.WingLiftN > 0.0);
    }

    [Fact]
    public void V02_VirtualFlightModes_EnforcesEnvelopes_Continuity_AndAirspeedVsGroundspeed()
    {
        var demirag = LoadProfile("hydronom_vtol_demirag_2026");
        var model = new VtolAerialDynamicsModel(VtolAeroSpecification.FromProfile(demirag));
        var evaluator = new VtolMissionEvaluator(model);

        // Negative: Out-of-envelope transitions rejected (low altitude, direct Hover->Cruise jump, low airspeed).
        var lowAlt = evaluator.EvaluateModeTransition(VtolFlightMode.Hover, VtolFlightMode.Accelerate, altitudeAglM: 5.0, airspeedMps: 0.0, batteryPercent: 90.0, 0.0, 0.0);
        Assert.False(lowAlt.Accepted);
        Assert.Equal(VtolFlightMode.Hover, lowAlt.ResultingMode);

        var directJump = evaluator.EvaluateModeTransition(VtolFlightMode.Hover, VtolFlightMode.Cruise, altitudeAglM: 35.0, airspeedMps: 20.0, batteryPercent: 90.0, 0.0, 0.0);
        Assert.False(directJump.Accepted);

        // Tailwind: groundspeed is 18 m/s, tailwind +8 m/s => true airspeed is only 10 m/s (< 14.5 m/s cruise margin) -> REJECTED!
        var stateTailwind = new RigidBody6DofState(new Vec3(0, 0, 30), Orientation.Zero, new Vec3(18.0, 0.0, 0.0), Vec3.Zero);
        var evalTailwind = model.ComputeWrench(stateTailwind, windWorldMps: new Vec3(8.0, 0.0, 0.0), 30.0, 20.0, 0.05, Vec3.Zero, VtolAerodynamicRegime.Transition);
        Assert.Equal(18.0, evalTailwind.GroundspeedMps, precision: 6);
        Assert.Equal(10.0, evalTailwind.AirspeedMps, precision: 6);

        var tailwindCruiseReq = evaluator.EvaluateModeTransition(
            VtolFlightMode.Transition, VtolFlightMode.Cruise, altitudeAglM: 30.0, airspeedMps: evalTailwind.AirspeedMps, batteryPercent: 85.0, 0.0, 4.0);
        Assert.False(tailwindCruiseReq.Accepted);

        // Headwind: groundspeed is 10 m/s, headwind -8 m/s => true airspeed is 18 m/s (>= 14.5 m/s) -> ACCEPTED and produces strong wing lift!
        var stateHeadwind = new RigidBody6DofState(new Vec3(0, 0, 30), Orientation.Zero, new Vec3(10.0, 0.0, 0.0), Vec3.Zero);
        var evalHeadwind = model.ComputeWrench(stateHeadwind, windWorldMps: new Vec3(-8.0, 0.0, 0.0), 10.0, 20.0, 0.06, Vec3.Zero, VtolAerodynamicRegime.FixedWingCruise);
        Assert.Equal(10.0, evalHeadwind.GroundspeedMps, precision: 6);
        Assert.Equal(18.0, evalHeadwind.AirspeedMps, precision: 6);
        Assert.True(evalHeadwind.WingLiftN > evalTailwind.WingLiftN * 2.5);

        var headwindCruiseReq = evaluator.EvaluateModeTransition(
            VtolFlightMode.Transition, VtolFlightMode.Cruise, altitudeAglM: 30.0, airspeedMps: evalHeadwind.AirspeedMps, batteryPercent: 85.0, 0.0, 4.0);
        Assert.True(headwindCruiseReq.Accepted);
        Assert.Equal(VtolFlightMode.Cruise, headwindCruiseReq.ResultingMode);
    }

    [Fact]
    public void V03_CivilObservationFlight_IndependentRefereeVerifiesCompleteFlight_AndRejectsTimeout()
    {
        var demirag = LoadProfile("hydronom_vtol_demirag_2026");
        var model = new VtolAerialDynamicsModel(VtolAeroSpecification.FromProfile(demirag));
        var evaluator = new VtolMissionEvaluator(model);

        var report1 = evaluator.RunCivilObservationFlight(windWorldMps: new Vec3(-3.0, 1.0, 0.0));
        var report2 = evaluator.RunCivilObservationFlight(windWorldMps: new Vec3(-3.0, 1.0, 0.0));

        Assert.Equal(VtolMissionOutcome.Completed, report1.Outcome);
        Assert.Contains(VtolFlightMode.Accelerate, report1.ObservedPhases);
        Assert.Contains(VtolFlightMode.Transition, report1.ObservedPhases);
        Assert.Contains(VtolFlightMode.Cruise, report1.ObservedPhases);
        Assert.Contains(VtolFlightMode.Return, report1.ObservedPhases);
        Assert.Contains(VtolFlightMode.Land, report1.ObservedPhases);
        Assert.True(report1.LandingDistanceFromPadM <= 5.0);
        Assert.True(report1.FinalBatteryPercent >= 22.0);
        Assert.Equal(report1.ReplayDigestSha256, report2.ReplayDigestSha256);

        // Zero position/momentum jump across every mode transition (HYD-V02).
        Assert.NotEmpty(report1.ModeTransitions);
        foreach (var tr in report1.ModeTransitions)
        {
            Assert.Equal(0.0, tr.PositionJumpM, precision: 12);
            Assert.Equal(0.0, tr.MomentumJumpKgMps, precision: 12);
        }

        // Negative: Timeout MUST NEVER produce Completed.
        var timeoutReport = evaluator.RunCivilObservationFlight(
            windWorldMps: new Vec3(-3.0, 1.0, 0.0),
            maxFlightTimeSeconds: 12.0);
        Assert.Equal(VtolMissionOutcome.FailedTimeout, timeoutReport.Outcome);
    }

    [Fact]
    public void V04_DegradedFlightData_PreservesProfileFallback_NeverBlindZerosMotors_ReportsOutOfScope()
    {
        var demirag = LoadProfile("hydronom_vtol_demirag_2026");
        var model = new VtolAerialDynamicsModel(VtolAeroSpecification.FromProfile(demirag));
        var evaluator = new VtolMissionEvaluator(model);

        var gust = evaluator.EvaluateDegradedFlight(VtolDegradedFaultKind.ControllableWindGust);
        Assert.Equal(VtolMissionOutcome.Completed, gust.Outcome);
        Assert.False(gust.BlindMotorZeroApplied);
        Assert.True(gust.MinimumLiftRotorThrustDuringFallbackN > 50.0);
        Assert.NotEqual(gust.PeakAirspeedMps, gust.PeakGroundspeedMps);

        var airspeedLoss = evaluator.EvaluateDegradedFlight(VtolDegradedFaultKind.AirspeedSensorLoss);
        Assert.Equal(VtolFlightMode.ControlledHoverFallback, airspeedLoss.FinalMode);
        Assert.False(airspeedLoss.BlindMotorZeroApplied);
        Assert.True(airspeedLoss.MinimumLiftRotorThrustDuringFallbackN > 50.0);

        var gnssLoss = evaluator.EvaluateDegradedFlight(VtolDegradedFaultKind.PositionGnssLoss);
        Assert.Equal(VtolFlightMode.ControlledAttitudeDescend, gnssLoss.FinalMode);
        Assert.False(gnssLoss.BlindMotorZeroApplied);
        Assert.True(gnssLoss.MinimumLiftRotorThrustDuringFallbackN > 50.0);

        // Negative: Unsupported extreme gust & total sensor blackout report OutOfScope cleanly.
        var extremeGust = evaluator.EvaluateDegradedFlight(VtolDegradedFaultKind.ExtremeUnsupportableGust);
        Assert.Equal(VtolMissionOutcome.OutOfScope, extremeGust.Outcome);
        Assert.False(extremeGust.BlindMotorZeroApplied);

        var totalLoss = evaluator.EvaluateDegradedFlight(VtolDegradedFaultKind.TotalNavigationAndAttitudeLoss);
        Assert.Equal(VtolMissionOutcome.OutOfScope, totalLoss.Outcome);
    }
}
