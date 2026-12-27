using System;
using Hydronom.Core.Domain;
using Hydronom.Core.State;
using Hydronom.Core.Time;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Engine;
using Hydronom.Simulation.Sensors;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// HYD-F05-01 (Estimated Closed-Loop State Source Selection) + HYD-S02 (Causality Experiment):
///   1. Under noisy GPS+IMU+Depth, closed-loop mission completes with DecisionTruthReadCount == 0.
///   2. Under GPS dropout, actuation gate immediately enters ESTIMATION_DEGRADED_HOLD and simulation
///      truth NEVER secretly takes over control.
///   3. Causality experiment: holding physical truth fixed and shifting ONE valid observation produces
///      the expected directional shift in estimate and yaw torque decision; outlier spike is rejected;
///      referee's truth-goal-reached signal NEVER leaks into the controller.
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed class EstimatedClosedLoopAndCausalityTests
{
    private static readonly DateTime EpochUtc = new(2026, 8, 1, 15, 0, 0, DateTimeKind.Utc);

    private static SimulationEngine BuildSurfacePlant(DeterministicSimulationClock clock)
    {
        var parameters = new RigidBody6DofParameters(
            MassKg: 25.0,
            InertiaBody: InertiaTensor3x3.FromDiagonal(3.0, 4.0, 5.0));
        var dynamics = new CompositeDynamicsModel(
            new IDynamicsModel[] { new LinearDampingDynamicsModel(new Vec3(10.0, 18.0, 25.0), new Vec3(3.0, 3.0, 4.0)) },
            includeExternalControlWrench: true);

        return new SimulationEngine(parameters, dynamicsModel: dynamics, clock: clock);
    }

    [Fact]
    public void HydF05_01_NoisyGpsImuDepthClosedLoopMissionCompletes_AndGpsLossDegradesSafelyWithoutTruthTakeover()
    {
        var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(50));
        var engine = BuildSurfacePlant(clock);
        var registry = new DualStateSourceRegistry(DecisionStateSourcePolicy.EstimatedOnly);
        var estimator = new NoisyGpsImuDepthEstimator(maxGpsStaleAge: TimeSpan.FromMilliseconds(350));
        var controller = new EstimatedClosedLoopController(
            ControlStateSourcePolicy.SimulationClosedLoopEstimated,
            minConfidence: 0.50,
            maxEstimateAge: TimeSpan.FromMilliseconds(350),
            acceptanceRadiusM: 0.75);

        var gpsNoise = new SensorFaultInjector(
            new SensorDisturbanceProfile(
                SensorId: "gps-main",
                IsGpsSensor: true,
                WhiteNoiseStdDev: new Vec3(0.08, 0.08, 0.0)),
            seed: 1337);
        var imuNoise = new SensorFaultInjector(
            new SensorDisturbanceProfile(
                SensorId: "imu-main",
                WhiteNoiseStdDev: new Vec3(0.01, 0.01, 0.0)),
            seed: 2026);

        var goal = new Vec3(6.0, 0.0, 0.0);
        bool reached = false;
        double maxEstErr = 0.0;

        for (int step = 1; step <= 260; step++)
        {
            var now = clock.UtcNow;
            var truthState = engine.CurrentState.ToVehicleState(engine.LastAppliedWrench);
            registry.PublishTruth(truthState, now, "profile-digest-01");

            var gpsSample = gpsNoise.Process(
                new Vec3(truthState.Position.X, truthState.Position.Y, 0.0),
                now,
                clock.Elapsed.TotalSeconds,
                dtSec: 0.05);
            var imuSample = imuNoise.Process(
                new Vec3(truthState.Orientation.YawDeg * (Math.PI / 180.0), truthState.AngularVelocity.Z, 0.0),
                now,
                clock.Elapsed.TotalSeconds,
                dtSec: 0.05);

            var estOut = estimator.Update(new NoisySensorObservation(
                TimestampUtc: now,
                GpsPositionWorldM: gpsSample.Delivered ? gpsSample.MeasuredValue : null,
                ImuYawRad: imuSample.Delivered ? imuSample.MeasuredValue.X : null,
                ImuYawRateRadPerSec: imuSample.Delivered ? imuSample.MeasuredValue.Y : null,
                DepthZMeters: 0.0,
                GpsValid: gpsSample.Delivered,
                ImuValid: imuSample.Delivered,
                DepthValid: true), dtSec: 0.05);

            registry.PublishAcceptedEstimate(step, estOut.EstimatedState, now, estOut.Confidence, "noisy-ab-estimator");

            var ctrl = controller.ComputeStep(step, now, goal, estOut, registry, registry);
            Assert.Equal(0, ctrl.DecisionTruthReadCount); // ZERO truth reads by autonomy!
            if (double.IsFinite(ctrl.EstimationPositionErrorM) && ctrl.EstimationPositionErrorM > maxEstErr)
                maxEstErr = ctrl.EstimationPositionErrorM;

            engine.Step(new Wrench6Dof(ctrl.CommandedForceBody, ctrl.CommandedTorqueBody));
            if (ctrl.ControllerReachedGoal && ctrl.RefereeTruthReachedGoal)
            {
                reached = true;
                break;
            }
        }

        Assert.True(reached, $"Closed-loop estimated mission failed to reach (6,0,0); final truth X={engine.CurrentState.PositionWorldM.X:F2}");
        Assert.True(maxEstErr > 0.0 && maxEstErr < 0.8, $"Expected realistic non-zero bounded estimation error, got {maxEstErr:F4}");
        Assert.Equal(0, registry.DecisionTruthReadCount);

        // Part 2: Inject GPS loss on a fresh mission -> MUST enter ESTIMATION_DEGRADED_HOLD with zero truth takeover!
        var clock2 = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(50));
        var engine2 = BuildSurfacePlant(clock2);
        var reg2 = new DualStateSourceRegistry(DecisionStateSourcePolicy.EstimatedOnly);
        var est2 = new NoisyGpsImuDepthEstimator(maxGpsStaleAge: TimeSpan.FromMilliseconds(250));
        var ctrl2 = new EstimatedClosedLoopController(
            ControlStateSourcePolicy.SimulationClosedLoopEstimated,
            minConfidence: 0.50,
            maxEstimateAge: TimeSpan.FromMilliseconds(250));

        bool enteredDegradedHold = false;
        for (int step = 1; step <= 25; step++)
        {
            var now = clock2.UtcNow;
            var truth = engine2.CurrentState.ToVehicleState(engine2.LastAppliedWrench);
            reg2.PublishTruth(truth, now, "profile-digest-01");

            // GPS drops permanently after step 5!
            bool gpsOnline = step <= 5;
            var estOut = est2.Update(new NoisySensorObservation(
                TimestampUtc: now,
                GpsPositionWorldM: gpsOnline ? truth.Position : null,
                ImuYawRad: 0.0,
                ImuYawRateRadPerSec: 0.0,
                DepthZMeters: 0.0,
                GpsValid: gpsOnline,
                ImuValid: true,
                DepthValid: true), dtSec: 0.05);

            reg2.PublishAcceptedEstimate(step, estOut.EstimatedState, now, estOut.Confidence, "noisy-ab-estimator");
            var res = ctrl2.ComputeStep(step, now, new Vec3(10.0, 0.0, 0.0), estOut, reg2, reg2);

            Assert.Equal(0, res.DecisionTruthReadCount); // Truth NEVER takes over!
            if (step >= 12)
            {
                Assert.False(res.ActuationAllowed);
                Assert.Equal("ESTIMATION_DEGRADED_HOLD", res.GateReasonCode);
                Assert.Equal(Vec3.Zero, res.CommandedForceBody);
                Assert.Equal(Vec3.Zero, res.CommandedTorqueBody);
                enteredDegradedHold = true;
            }
            engine2.Step(new Wrench6Dof(res.CommandedForceBody, res.CommandedTorqueBody));
        }
        Assert.True(enteredDegradedHold);
    }

    [Fact]
    public void HydS02_CausalityExperiment_SingleObservationShiftChangesDecision_OutlierRejected_AndRefereeGoalNeverLeaks()
    {
        var goal = new Vec3(5.0, 0.0, 0.0);
        var now0 = EpochUtc;
        var now1 = EpochUtc.AddMilliseconds(50);

        // Fixed physical truth at (0, 0, 0) for BOTH Run A and Run B!
        var fixedTruth = new VehicleState(Vec3.Zero, Orientation.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero);

        // Run A: nominal observation at (0, 0, 0) -> heading error 0 -> yaw torque ~ 0
        var regA = new DualStateSourceRegistry(DecisionStateSourcePolicy.EstimatedOnly);
        var estA = new NoisyGpsImuDepthEstimator();
        var ctrlA = new EstimatedClosedLoopController(ControlStateSourcePolicy.SimulationClosedLoopEstimated);
        regA.PublishTruth(fixedTruth, now0, "d1");
        var eA0 = estA.Update(new NoisySensorObservation(now0, Vec3.Zero, 0, 0, 0, true, true, true), 0.05);
        regA.PublishAcceptedEstimate(1, eA0.EstimatedState, now0, eA0.Confidence, "est");
        var eA1 = estA.Update(new NoisySensorObservation(now1, Vec3.Zero, 0, 0, 0, true, true, true), 0.05);
        regA.PublishAcceptedEstimate(2, eA1.EstimatedState, now1, eA1.Confidence, "est");
        var decA = ctrlA.ComputeStep(2, now1, goal, eA1, regA, regA);

        // Run B: IDENTICAL physical truth, shift ONLY ONE valid GPS observation to Y = +1.5m (vehicle appears left of track)
        // Expected causal reaction: estimate Y shifts positive -> desired heading shifts negative (steer RIGHT, Tz < 0)!
        var regB = new DualStateSourceRegistry(DecisionStateSourcePolicy.EstimatedOnly);
        var estB = new NoisyGpsImuDepthEstimator();
        var ctrlB = new EstimatedClosedLoopController(ControlStateSourcePolicy.SimulationClosedLoopEstimated);
        regB.PublishTruth(fixedTruth, now0, "d1");
        var eB0 = estB.Update(new NoisySensorObservation(now0, Vec3.Zero, 0, 0, 0, true, true, true), 0.05);
        regB.PublishAcceptedEstimate(1, eB0.EstimatedState, now0, eB0.Confidence, "est");
        var eB1 = estB.Update(new NoisySensorObservation(now1, new Vec3(0.0, 1.5, 0.0), 0, 0, 0, true, true, true), 0.05);
        regB.PublishAcceptedEstimate(2, eB1.EstimatedState, now1, eB1.Confidence, "est");
        var decB = ctrlB.ComputeStep(2, now1, goal, eB1, regB, regB);

        Assert.True(eB1.EstimatedState.Position.Y > eA1.EstimatedState.Position.Y + 0.5,
            "Shifted valid GPS observation must shift estimated Y positive.");
        Assert.True(decB.CommandedTorqueBody.Z < decA.CommandedTorqueBody.Z - 0.5,
            $"Expected negative yaw steering torque when estimated Y > 0; A={decA.CommandedTorqueBody.Z:F3}, B={decB.CommandedTorqueBody.Z:F3}");
        Assert.Equal(0, decB.DecisionTruthReadCount);

        // Part 2: Wild outlier (+150 m spike) is rejected without corrupting estimate
        var now2 = EpochUtc.AddMilliseconds(100);
        var eOutlier = estA.Update(new NoisySensorObservation(now2, new Vec3(150.0, -120.0, 0.0), 0, 0, 0, true, true, true), 0.05);
        Assert.True(eOutlier.OutlierRejected);
        Assert.Equal(1, estA.OutlierRejectCount);
        Assert.True(Math.Abs(eOutlier.EstimatedState.Position.X) < 1.0, "Rejected outlier must NOT pull estimate.");

        // Part 3: Referee truth has ALREADY reached goal (5.0, 0.0), while estimate is still at (2.0, 0.0):
        // Referee's goal-reached signal MUST NOT leak into controller!
        var regLeak = new DualStateSourceRegistry(DecisionStateSourcePolicy.EstimatedOnly);
        var truthAtGoal = new VehicleState(new Vec3(5.0, 0.0, 0.0), Orientation.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero);
        var estBehind = new VehicleState(new Vec3(2.0, 0.0, 0.0), Orientation.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero);
        regLeak.PublishTruth(truthAtGoal, now2, "d1");
        regLeak.PublishAcceptedEstimate(3, estBehind, now2, 0.90, "est");

        var leakCheck = ctrlA.ComputeStep(
            3, now2, goal,
            new EstimationStepOutput(estBehind, 0.90, HorizontalPositionAvailability.Available, false, "ESTIMATE_OK"),
            regLeak, regLeak);

        Assert.True(leakCheck.RefereeTruthReachedGoal);     // Independent referee sees truth at goal
        Assert.False(leakCheck.ControllerReachedGoal);       // Controller sees ONLY estimate (still 3m away!)
        Assert.True(leakCheck.CommandedForceBody.X > 5.0);   // Controller keeps commanding forward!
        Assert.Equal(0, leakCheck.DecisionTruthReadCount);   // Zero truth reads!
    }
}
