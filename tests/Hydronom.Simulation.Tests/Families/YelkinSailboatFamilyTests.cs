using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Missions;
using Xunit;

namespace Hydronom.Simulation.Tests.Families;

/// <summary>
/// HYD-Y01..Y04: Yelkin autonomous sailboat family acceptance and negative counter-example tests.
/// </summary>
public sealed class YelkinSailboatFamilyTests
{
    private static VehicleProfile LoadYelkinProfile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        string profilesRoot = Path.Combine(dir!.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);
        var profile = profiles.Single(p => string.Equals(p.Identity.ProfileId, "hydronom_sailboat_yelkin_2026", StringComparison.OrdinalIgnoreCase));
        var validation = VehicleProfileValidator.Validate(profile);
        Assert.True(validation.IsValid, string.Join(" | ", validation.Errors));
        return profile;
    }

    [Fact]
    public void Y01_SailAndRudderModel_LoadsThrusterlessProfile_AndProducesZeroFakeMotorForceInCalm()
    {
        var yelkin = LoadYelkinProfile();

        // Thrusterless sailboat profile loads cleanly with sail + rudder authority and zero motor thrusters.
        Assert.False(yelkin.Actuation.HasAnyActiveThruster);
        Assert.True(yelkin.Actuation.HasRudderAuthority);
        Assert.True(yelkin.Actuation.HasSailAuthority);

        var cap = VehicleCapabilityProfileFactory.FromVehicleProfile(yelkin);
        Assert.False(cap.HasAnyThruster);
        Assert.True(cap.CanGenerateYawMoment);
        Assert.Equal(0.0, cap.PositiveSurgeAuthority, precision: 9);

        var model = new SailboatDynamicsModel(SailboatPhysicalSpec.FromProfile(yelkin));

        // Negative: ZERO true wind => strictly ZERO propulsion force (no fake motor!).
        var stationaryState = RigidBody6DofState.Zero;
        var calmEval = model.ComputeWrench(stationaryState, trueWindVelocityWorldMps: Vec3.Zero, sailTrimAngleDeg: 45.0, rudderDeflectionDeg: 20.0);
        Assert.Equal(0.0, calmEval.SailDriveForceBodyN, precision: 12);
        Assert.Equal(0.0, calmEval.WrenchWorld.ForceWorldN.Length, precision: 12);
        Assert.Equal(0.0, calmEval.RudderYawTorqueNm, precision: 12); // Zero water flow => zero rudder authority.

        // Positive: Beam reach wind (wind blowing from +Y toward -Y, boat heading +X -> TWA = 90 deg) drives forward & heels.
        var reachState = new RigidBody6DofState(Vec3.Zero, Orientation.Zero, new Vec3(1.5, 0.0, 0.0), Vec3.Zero);
        var reachEval = model.ComputeWrench(reachState, trueWindVelocityWorldMps: new Vec3(0.0, -7.0, 0.0), sailTrimAngleDeg: 45.0, rudderDeflectionDeg: 15.0);
        Assert.False(reachEval.InNoGoZone);
        Assert.True(reachEval.SailDriveForceBodyN > 15.0);
        Assert.True(Math.Abs(reachEval.EquilibriumHeelAngleDeg) > 1.0);
        Assert.True(Math.Abs(reachEval.RudderYawTorqueNm) > 1.0);

        // Negative: Head-to-wind inside no-go zone (wind blowing from +X toward -X while heading +X -> TWA = 0 deg) never drives forward.
        var noGoEval = model.ComputeWrench(stationaryState, trueWindVelocityWorldMps: new Vec3(-7.0, 0.0, 0.0), sailTrimAngleDeg: 15.0, rudderDeflectionDeg: 0.0);
        Assert.True(noGoEval.InNoGoZone);
        Assert.True(noGoEval.SailDriveForceBodyN <= 0.0);
    }

    [Fact]
    public void Y02_TackingDecision_ForbidsNoGoHeading_AndSuppressesOscillationWithHysteresis()
    {
        var model = new SailboatDynamicsModel(SailboatPhysicalSpec.FromProfile(LoadYelkinProfile()));
        var planner = new SailboatMissionEvaluator(model);

        // Target directly into wind (desired=0 deg, windFrom=0 deg) -> MUST NOT output heading inside +/-40 deg no-go zone!
        var initialCmd = planner.PlanTackHeading(
            desiredBearingDeg: 0.0,
            windFromDeg: 0.0,
            currentTack: SailTackSide.Direct,
            crossTrackErrorM: 0.0,
            secondsSinceLastTack: 60.0);

        Assert.True(initialCmd.IsUpwindBeating);
        Assert.True(initialCmd.TrueWindAngleDeg >= model.Spec.NoGoHalfAngleDeg);

        // Negative / stability: Small wind-direction noise (+/-4 deg) MUST NOT cause continuous tack switching!
        var currentTack = initialCmd.TackSide;
        int switchesUnderNoise = 0;
        double[] windNoise = { -3.5, 2.0, -4.0, 3.8, -1.5, 4.0, -2.5, 1.0 };
        for (int i = 0; i < windNoise.Length; i++)
        {
            var cmd = planner.PlanTackHeading(
                desiredBearingDeg: 0.0,
                windFromDeg: windNoise[i],
                currentTack: currentTack,
                crossTrackErrorM: 5.0, // Well within 18 m hysteresis corridor
                secondsSinceLastTack: 30.0);
            Assert.True(cmd.TrueWindAngleDeg >= model.Spec.NoGoHalfAngleDeg);
            if (cmd.TackSwitched)
            {
                switchesUnderNoise++;
                currentTack = cmd.TackSide;
            }
        }

        Assert.Equal(0, switchesUnderNoise);

        // Positive: Exceeding cross-track corridor after hold window deliberately executes a clean tack.
        var deliberateTack = planner.PlanTackHeading(
            desiredBearingDeg: 0.0,
            windFromDeg: 0.0,
            currentTack: SailTackSide.StarboardTack,
            crossTrackErrorM: 25.0,
            secondsSinceLastTack: 45.0);
        Assert.True(deliberateTack.TackSwitched);
        Assert.Equal(SailTackSide.PortTack, deliberateTack.TackSide);
    }

    [Fact]
    public void Y03_LongEnduranceEnergy_BalancesLedger_IdempotentReboots_AndAccelerationInvariantOrder()
    {
        var model = new SailboatDynamicsModel(SailboatPhysicalSpec.FromProfile(LoadYelkinProfile()));
        var evaluator = new SailboatMissionEvaluator(model);

        var reboots = new HashSet<int> { 14, 37, 65 };
        var normalSpeed = evaluator.RunMultiDayEndurance(days: 4, accelerationFactor: 1.0, rebootHoursFromStart: reboots);
        var accelerated = evaluator.RunMultiDayEndurance(days: 4, accelerationFactor: 60.0, rebootHoursFromStart: reboots);

        // Exact energy conservation ledger balance.
        Assert.True(normalSpeed.EnergyBalanceErrorWh < 1e-9);
        Assert.True(accelerated.EnergyBalanceErrorWh < 1e-9);
        Assert.Equal(normalSpeed.FinalBatteryWh, accelerated.FinalBatteryWh, precision: 9);

        // Reboot idempotency: 4 days = exactly 4 unique waypoints despite 3 mid-mission reboots!
        Assert.Equal(4, normalSpeed.CompletedWaypointsUnique);
        Assert.Equal(3, normalSpeed.TotalReboots);
        Assert.False(normalSpeed.DuplicateProgressDetected);

        // Time acceleration MUST preserve exact daily event ordering.
        Assert.Equal(normalSpeed.FlattenedEventSequence, accelerated.FlattenedEventSequence);
    }

    [Fact]
    public void Y04_VariableWeatherAndCommsLoss_PreservesGeofence_NeverRestoresOldRoute_SeparatesOutcomes()
    {
        var model = new SailboatDynamicsModel(SailboatPhysicalSpec.FromProfile(LoadYelkinProfile()));
        var evaluator = new SailboatMissionEvaluator(model);

        // 1. Completed: moderate comms outage + 90-deg wind shift + healthy reserve.
        var completed = evaluator.EvaluateVariableWeatherAndCommsLoss(
            commsOutageHours: 12.0,
            initialWindFromDeg: 0.0,
            shiftedWindFromDeg: 90.0,
            initialBatteryPercent: 75.0,
            geofenceRadiusM: 500.0);
        Assert.Equal(SailMissionOutcome.Completed, completed.Outcome);
        Assert.True(completed.GeofencePreserved);
        Assert.False(completed.OldRouteRestoredAfterWindShift);
        Assert.True(completed.ActiveRouteRevision > completed.InitialRouteRevision);

        // 2. ControlledDeferred: low reserve triggers safe low-power deferral inside geofence.
        var deferred = evaluator.EvaluateVariableWeatherAndCommsLoss(
            commsOutageHours: 24.0,
            initialWindFromDeg: 0.0,
            shiftedWindFromDeg: 110.0,
            initialBatteryPercent: 32.0,
            geofenceRadiusM: 500.0);
        Assert.Equal(SailMissionOutcome.ControlledDeferred, deferred.Outcome);
        Assert.True(deferred.GeofencePreserved);
        Assert.False(deferred.OldRouteRestoredAfterWindShift);

        // 3. Failed (negative): prolonged outage drains reserve below critical survival threshold.
        var failed = evaluator.EvaluateVariableWeatherAndCommsLoss(
            commsOutageHours: 48.0,
            initialWindFromDeg: 0.0,
            shiftedWindFromDeg: 135.0,
            initialBatteryPercent: 30.0,
            geofenceRadiusM: 500.0);
        Assert.Equal(SailMissionOutcome.Failed, failed.Outcome);
        Assert.False(failed.OldRouteRestoredAfterWindShift);
    }
}
