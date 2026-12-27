using System.Diagnostics;
using Hydronom.Core.Domain;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Modules;
using Hydronom.Core.Time;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Control;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Runtime.Vehicles;
using Hydronom.Runtime.Vehicles.Loading;
using Xunit;
using RuntimeThrusterDesc = Hydronom.Runtime.Actuators.ThrusterDesc;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// HYD-B02 verification suite:
/// - Empty thruster configuration from start produces zero force/torque and zero motor ApplyAsync calls.
/// - Transition from active thrusters to all-unusable (unhealthy or stale feedback) clears prior force immediately,
///   does not replay previous commands, produces zero new motor ApplyAsync calls, and feeds only zero force to physics.
/// </summary>
public sealed class ZeroThrusterStaleForceTests
{
    private static readonly DateTime FixedEpochUtc = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void EmptyFromStart_ProducesZeroWrenchAndZeroMotorControllerCalls()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc);
        var spyMotor = new RecordingMotorController();
        var wrenchTrace = new List<(Vec3 Force, Vec3 Torque)>();

        using var manager = new ActuatorManager(Array.Empty<RuntimeThrusterDesc>(), spyMotor, clock);
        manager.WrenchComputed += (f, t) => wrenchTrace.Add((f, t));

        Assert.Empty(manager.Thrusters);

        manager.Apply(new DecisionCommand(fx: 20.0, fy: 5.0, fz: 4.0, tx: 1.0, ty: 1.0, tz: 3.0));

        var (hostState, report) = manager.ReadHostOutput();
        Assert.Equal(Vec3.Zero, hostState.LinearForce);
        Assert.Equal(Vec3.Zero, hostState.AngularTorque);
        Assert.Equal(Vec3.Zero, manager.LastForceBody);
        Assert.Equal(Vec3.Zero, manager.LastTorqueBody);
        Assert.False(report.Success);
        Assert.Equal("NO_THRUSTERS", report.Reason);
        Assert.Equal(Vec3.Zero, report.AchievedForceBody);
        Assert.Equal(Vec3.Zero, report.AchievedTorqueBody);
        Assert.Single(wrenchTrace);
        Assert.Equal((Vec3.Zero, Vec3.Zero), wrenchTrace[0]);

        // Critical HYD-B02 guarantee: NO_THRUSTERS must NEVER dispatch raw cmd to IMotorController.
        Assert.Empty(spyMotor.Calls);

        // Physics integrator fed by the host output receives strictly zero wrench -> zero motion.
        var loader = new VehicleProfilePackageLoader();
        var profile = loader.LoadProfile(FindProfileDir("hydronom_uuv_main_2026"));
        var physics = VehicleProfilePhysicsResolver.Resolve(profile);
        var nextState = physics.IntegrateBodyWrench(VehicleState.Zero, hostState.LinearForce, hostState.AngularTorque, 0.05);
        Assert.Equal(Vec3.Zero, nextState.LinearVelocity);
        Assert.Equal(Vec3.Zero, nextState.Position);
    }

    [Fact]
    public void PopulatedThenAllUnusable_ClearsPriorForceImmediatelyAndNeverReplaysPreviousCommand()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc);
        var spyMotor = new RecordingMotorController();
        var wrenchTrace = new List<(Vec3 Force, Vec3 Torque)>();

        var loader = new VehicleProfilePackageLoader();
        var profile = loader.LoadProfile(FindProfileDir("hydronom_uuv_main_2026"));
        var physics = VehicleProfilePhysicsResolver.Resolve(profile);

        using var manager = VehicleProfileActuationMapper.CreateActuatorManager(profile, spyMotor, clock);
        manager.OutputSlewRatePerSec = 0.0;
        manager.WrenchComputed += (f, t) => wrenchTrace.Add((f, t));

        // Step 1: Successful allocation produces real thrust and accelerates the vehicle.
        manager.Apply(new DecisionCommand(fx: 18.0, fy: 0.0, fz: 0.0, tx: 0.0, ty: 0.0, tz: 0.0));
        Assert.InRange(manager.LastForceBody.X, 17.99, 18.01);
        Assert.Single(spyMotor.Calls);
        Assert.InRange(spyMotor.Calls[0].Fx, 17.99, 18.01);

        var movingState = VehicleState.Zero;
        for (var i = 0; i < 3; i++)
            movingState = physics.IntegrateBodyWrench(movingState, manager.LastForceBody, manager.LastTorqueBody, 0.05);
        Assert.True(movingState.LinearVelocity.X > 0.1, $"Vehicle must accelerate during healthy allocation (got Vx={movingState.LinearVelocity.X}).");

        // Step 2: All thrusters become unusable (e.g. fault/disable).
        foreach (var thruster in manager.Thrusters)
        {
            Assert.True(manager.SetThrusterHealth(thruster.Channel, isHealthy: false, ThrusterHealthFlags.ControllerWarning));
        }

        // Step 3: Next Apply with a non-zero command must produce ZERO force, ZERO residual current,
        // and ZERO new motor controller calls (prior command must never be repeated).
        clock.Step(TimeSpan.FromMilliseconds(20));
        manager.Apply(new DecisionCommand(fx: 25.0, fy: 4.0, fz: 0.0, tx: 0.0, ty: 0.0, tz: 2.0));

        var (hostState, report) = manager.ReadHostOutput();
        Assert.False(report.Success);
        Assert.Equal("NO_HEALTHY_THRUSTERS", report.Reason);
        Assert.Equal(0, report.HealthyThrusterCount);
        Assert.True(report.HadUnhealthyThruster);
        Assert.Equal(Vec3.Zero, hostState.LinearForce);
        Assert.Equal(Vec3.Zero, hostState.AngularTorque);
        Assert.Equal(Vec3.Zero, manager.LastForceBody);
        Assert.Equal(Vec3.Zero, manager.LastTorqueBody);
        Assert.All(manager.Thrusters, t => Assert.Equal(0.0, t.Current));

        // Call counter must remain at 1 (zero new dispatches while unusable).
        Assert.Single(spyMotor.Calls);
        Assert.Equal((Vec3.Zero, Vec3.Zero), wrenchTrace[^1]);

        // Physics simulator receives strictly zero wrench -> velocity decreases under hydrodynamic drag.
        var coastingState = physics.IntegrateBodyWrench(movingState, hostState.LinearForce, hostState.AngularTorque, 0.1);
        Assert.True(
            coastingState.LinearVelocity.X < movingState.LinearVelocity.X,
            $"Expected drag deceleration with zero force, got {coastingState.LinearVelocity.X} vs {movingState.LinearVelocity.X}.");
    }

    [Fact]
    public void StaleFeedbackTimeoutMakingAllThrustersUnusable_ZeroesForceWithoutResidualSlew()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc);
        var spyMotor = new RecordingMotorController();

        var loader = new VehicleProfilePackageLoader();
        var profile = loader.LoadProfile(FindProfileDir("hydronom_surface_mk1"));

        using var manager = VehicleProfileActuationMapper.CreateActuatorManager(profile, spyMotor, clock);
        manager.FeedbackStaleTimeoutMs = 100;
        manager.OutputSlewRatePerSec = 5.0; // Non-zero slew rate: unhealthy cut must bypass slew!

        foreach (var t in manager.Thrusters)
            t.LastFeedbackUtc = clock.UtcNow;

        manager.Apply(new DecisionCommand(fx: 20.0, fy: 0.0, fz: 0.0, tx: 0.0, ty: 0.0, tz: 0.0));
        Assert.True(manager.LastForceBody.X > 1.0);
        var callsBeforeFault = spyMotor.Calls.Count;

        // Advance beyond FeedbackStaleTimeoutMs so all thrusters become stale/unhealthy during Apply.
        clock.Step(TimeSpan.FromMilliseconds(200));
        manager.Apply(new DecisionCommand(fx: 20.0, fy: 0.0, fz: 0.0, tx: 0.0, ty: 0.0, tz: 0.0));

        var (hostState, report) = manager.ReadHostOutput();
        Assert.False(report.Success);
        Assert.Equal("NO_HEALTHY_THRUSTERS", report.Reason);
        Assert.Equal(Vec3.Zero, hostState.LinearForce);
        Assert.Equal(Vec3.Zero, hostState.AngularTorque);
        Assert.All(manager.Thrusters, t => Assert.Equal(0.0, t.Current));
        Assert.Equal(callsBeforeFault, spyMotor.Calls.Count);
    }

    [Fact]
    public void SimulationActuationGate_WithEmptyThrusters_DeliversZeroWrenchToPhysics()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc);
        var spyMotor = new RecordingMotorController();
        var limiter = new SafetyLimiter(throttleRatePerSec: 100.0, rudderRatePerSec: 100.0);
        using var manager = new ActuatorManager(Array.Empty<RuntimeThrusterDesc>(), spyMotor, clock);

        var gate = new SimulationActuationGate(limiter, manager, heartbeatTimeoutMs: 1000, manualTimeoutMs: 1000);
        var nowTick = Stopwatch.GetTimestamp();
        var nowUtc = DateTime.UtcNow;

        var controlState = new SimulationControlState("hydronom-empty-test", false);
        controlState.CommitSynthetic(VehicleState.Zero, nowUtc);

        var authority = new ControlAuthoritySnapshot(
            Epoch: 1,
            Armed: true,
            EmergencyStop: false,
            ManualMode: true,
            HeartbeatTick: nowTick,
            ManualTick: nowTick,
            ManualDrive: default);

        var result = gate.Tick(
            authority: authority,
            state: controlState.Current,
            automatic: null,
            manual: new DecisionCommand(fx: 12.0, fy: 0.0, fz: 0.0, tx: 0.0, ty: 0.0, tz: 0.0),
            nowTick: nowTick,
            nowUtc: nowUtc,
            dt: 0.05,
            applyDue: true);

        Assert.Equal(Vec3.Zero, result.WrenchState.LinearForce);
        Assert.Equal(Vec3.Zero, result.WrenchState.AngularTorque);
        Assert.Equal("NO_THRUSTERS", result.AllocationReport.Reason);
        Assert.Empty(spyMotor.Calls);
    }

    private static string FindProfileDir(string profileId)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles", profileId);
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Hydronom repository root.");
    }

    private sealed class RecordingMotorController : IMotorController
    {
        public List<DecisionCommand> Calls { get; } = new();

        public Task ApplyAsync(DecisionCommand command, CancellationToken ct = default)
        {
            Calls.Add(command);
            return Task.CompletedTask;
        }
    }
}
