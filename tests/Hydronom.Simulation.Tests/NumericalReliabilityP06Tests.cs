using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Engine;
using Hydronom.Simulation.Environment;
using Hydronom.Simulation.Validation;
using Xunit;

namespace Hydronom.Simulation.Tests;

public sealed class NumericalReliabilityP06Tests
{
    [Fact]
    public void HydP06_Rk4StepHalvingAndQuartering_MeetsFourthOrderConvergence_AndEmitsConvergenceTable()
    {
        // Closed-form analytical benchmark: m * dv/dt + c * v = F, v(0) = 0, x(0) = 0
        const double mass = 10.0;
        const double drag = 5.0;
        const double forceN = 25.0;
        const double duration = 2.0;

        double vInf = forceN / drag;
        double tau = mass / drag;
        double analyticalX = vInf * (duration - tau * (1.0 - Math.Exp(-duration / tau)));

        var table = NumericalReliabilityVerifier.RunStepHalvingConvergence(
            benchmarkName: "RK4_LinearDampedTranslation",
            baseDtSeconds: 0.20,
            totalDurationSeconds: duration,
            expectedMinOrder: 3.5,
            referenceValue: analyticalX,
            runAtDt: (dt, steps) =>
            {
                var body = new RigidBody6DofParameters(mass, InertiaTensor3x3.FromDiagonal(1, 1, 1));
                var model = new CompositeDynamicsModel(new IDynamicsModel[] { new LinearDampingDynamicsModel(new Vec3(drag, drag, drag)) });
                var engine = new SimulationEngine(body, model, new DeterministicSimulationClock(fixedStep: TimeSpan.FromSeconds(dt)), RigidBody6DofState.Zero);
                var wrench = new Wrench6Dof(new Vec3(forceN, 0, 0), Vec3.Zero);
                for (int i = 0; i < steps; i++)
                {
                    var st = engine.Step(wrench).Report.State;
                    var check = NumericalStabilityGuard.CheckState(st, body);
                    if (!check.IsStable)
                        return (double.NaN, true, check.ReasonCode);
                }
                return (engine.CurrentState.PositionWorldM.X, false, "OK");
            });

        Assert.True(table.Passed, table.MarkdownTable);
        Assert.Equal(3, table.Entries.Count);
        Assert.False(table.Entries[0].UsedAbsoluteErrorNearZero);
        Assert.True(table.Entries[1].ObservedConvergenceOrder >= 3.8);
        Assert.True(table.Entries[2].ObservedConvergenceOrder >= 3.8);
        Assert.Contains("| dt [s] |", table.MarkdownTable);
    }

    [Fact]
    public void HydP06_NearZeroReference_UsesAbsoluteError_EnergyConserved_AndFrameSignsVerified()
    {
        // 1. Near-zero reference: projectile launched upward at v0 = g * (T/2) returns to exact z(T) = 0.0 m!
        const double g = GravityDynamicsModel.StandardGravityMps2;
        const double duration = 2.0;
        double v0 = 0.5 * g * duration;

        var table = NumericalReliabilityVerifier.RunStepHalvingConvergence(
            benchmarkName: "FreeFall_ReturnToZeroZ",
            baseDtSeconds: 0.10,
            totalDurationSeconds: duration,
            expectedMinOrder: 3.5,
            referenceValue: 0.0,
            runAtDt: (dt, steps) =>
            {
                var body = new RigidBody6DofParameters(5.0, InertiaTensor3x3.FromDiagonal(0.5, 0.5, 0.5));
                var model = new CompositeDynamicsModel(new IDynamicsModel[] { new GravityDynamicsModel(g) });
                var initial = RigidBody6DofState.Zero with { LinearVelocityWorldMps = new Vec3(0, 0, v0) };
                var engine = new SimulationEngine(body, model, new DeterministicSimulationClock(fixedStep: TimeSpan.FromSeconds(dt)), initial);
                engine.StepMultiple(steps);
                return (engine.CurrentState.PositionWorldM.Z, false, "OK");
            });

        Assert.True(table.Passed, table.MarkdownTable);
        Assert.All(table.Entries, e =>
        {
            Assert.True(e.UsedAbsoluteErrorNearZero);
            Assert.Null(e.RelativeError);
            Assert.True(e.AbsoluteError < 1e-11);
        });

        // 2. Energy conservation check on conservative gravity ballistic arc
        var bParams = new RigidBody6DofParameters(5.0, InertiaTensor3x3.FromDiagonal(0.5, 0.5, 0.5));
        var init = RigidBody6DofState.Zero with
        {
            PositionWorldM = new Vec3(0, 0, 10.0),
            LinearVelocityWorldMps = new Vec3(3.0, -2.0, 5.0)
        };
        var gravEngine = new SimulationEngine(
            bParams,
            new CompositeDynamicsModel(new IDynamicsModel[] { new GravityDynamicsModel(g) }),
            new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(10)),
            init);
        gravEngine.StepMultiple(100);
        var energy = NumericalReliabilityVerifier.VerifyEnergyBalance(init, gravEngine.CurrentState, bParams, g, 0.0, 0.0, 1e-9);
        Assert.True(energy.Passed, $"Energy conservation residual too large: {energy.ResidualJ:E3} J.");

        // 3. Right-handed frame sign conventions
        var signs = NumericalReliabilityVerifier.VerifyFrameSignConventions();
        Assert.True(signs.Passed);
    }

    [Fact]
    public void HydP06_NegativeCounterExample_UnstableOversizedTimestepOnStiffSystem_HaltsExplicitly()
    {
        // Classic stiff linear damping: m = 10 kg, c = 500 Ns/m -> eigenvalue lambda = -50 1/s.
        // RK4 real stability limit is |lambda * dt| <= 2.785 (dt <= 0.0557 s).
        // Running at base dt = 0.25 s (|lambda * dt| = 12.5 >> 2.785) MUST diverge and be explicitly halted!
        var stiffDamping = new CompositeDynamicsModel(new IDynamicsModel[] { new LinearDampingDynamicsModel(new Vec3(500.0, 500.0, 500.0)) });
        var body = new RigidBody6DofParameters(10.0, InertiaTensor3x3.FromDiagonal(0.5, 0.5, 0.5));

        var table = NumericalReliabilityVerifier.RunStepHalvingConvergence(
            benchmarkName: "UnstableStiffDampingCounterExample",
            baseDtSeconds: 0.25,
            totalDurationSeconds: 2.0,
            expectedMinOrder: 2.0,
            referenceValue: 0.02,
            runAtDt: (dt, steps) =>
            {
                var initial = RigidBody6DofState.Zero with { LinearVelocityWorldMps = new Vec3(1.0, 0.0, 0.0) };
                var engine = new SimulationEngine(body, stiffDamping, new DeterministicSimulationClock(fixedStep: TimeSpan.FromSeconds(dt)), initial);
                for (int i = 0; i < steps; i++)
                {
                    var st = engine.Step().Report.State;
                    var check = NumericalStabilityGuard.CheckState(st, body, new NumericalStabilityLimits(MaxPositionMagnitudeM: 100.0, MaxLinearSpeedMps: 100.0));
                    if (!check.IsStable)
                        return (double.NaN, true, check.ReasonCode);
                }
                return (engine.CurrentState.PositionWorldM.X, false, "OK");
            });

        Assert.False(table.Passed);
        Assert.True(table.Entries[0].HaltedUnstable, "Oversized timestep exceeding RK4 stability limit MUST explicitly halt as unstable.");
        Assert.StartsWith("HALTED_UNSTABLE:", table.Entries[0].Status);
    }
}
