using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Simulation.Collision;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.DigitalTwin;
using Xunit;

namespace Hydronom.Simulation.Tests.DigitalTwin;

/// <summary>
/// HYD-ADT-03: Predictive Rollout Engine acceptance and negative counter-example tests.
/// </summary>
public sealed class PredictiveRolloutEngineTests
{
    private static VehicleProfile LoadProfile(string profileId)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        string profilesRoot = Path.Combine(dir!.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);
        return profiles.Single(p => string.Equals(p.Identity.ProfileId, profileId, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Adt03_PredictiveRollout_Deterministic_DifferentProfilesDifferentDynamics_AndZeroOriginMutation()
    {
        var engine = new PredictiveRolloutEngine();
        Assert.False(engine.ForkHasActuationAuthority);

        var usv = LoadProfile("hydronom_usv_mavera_2026");
        var ugv = LoadProfile("hydronom_ugv_arazi_ref");

        var initial = new RigidBody6DofState(new Vec3(0, 0, 0), Orientation.Zero, Vec3.Zero, Vec3.Zero);
        var candidates = new[]
        {
            new RolloutCandidateHypothesis("ref_surge", IsReferencePlan: true, new Vec3(30.0, 0, 0), Vec3.Zero),
            new RolloutCandidateHypothesis("alt_turn_left", IsReferencePlan: false, new Vec3(24.0, 0, 0), new Vec3(0, 0, 6.0))
        };

        var budget = new PredictiveRolloutBudget(HorizonSeconds: 3.0, DtSeconds: 0.05);

        // Identical inputs -> identical digest.
        var run1 = engine.EvaluateRollouts(usv, initial, Vec3.Zero, 0.1, 200.0, candidates, budget: budget, deterministicSeed: 77);
        var run2 = engine.EvaluateRollouts(usv, initial, Vec3.Zero, 0.1, 200.0, candidates, budget: budget, deterministicSeed: 77);
        Assert.Equal(RolloutRunStatus.Completed, run1.Status);
        Assert.False(run1.ForkHasDeviceAuthority);
        Assert.Equal(run1.RolloutDigestSha256, run2.RolloutDigestSha256);
        Assert.Equal(Vec3.Zero, initial.PositionWorldM); // Origin state untouched!

        // Different vehicle profile -> distinct physical trajectory under identical command!
        var ugvRun = engine.EvaluateRollouts(ugv, initial, Vec3.Zero, 0.1, 200.0, candidates, budget: budget, deterministicSeed: 77);
        Assert.Equal(RolloutRunStatus.Completed, ugvRun.Status);
        Assert.NotEqual(
            run1.Candidates[0].FinalState.PositionWorldM.X,
            ugvRun.Candidates[0].FinalState.PositionWorldM.X);
    }

    /// <summary>
    /// A forecast that follows a heading ends at that heading and stops paying for the turn. With a constant moment the vehicle went on turning, and
    /// the energy of the turn was counted for the whole horizon.
    /// </summary>
    [Fact]
    public void Action_IsAppliedInEveryStep_AndEndsTheTurn()
    {
        var usv = LoadProfile("hydronom_usv_mavera_2026");
        const double wanted = 0.7;
        var turn = new RolloutCandidateHypothesis("turn", true, Vec3.Zero, new Vec3(0, 0, 4), SteeringPowerWPerNm: 5);
        var follow = turn with
        {
            Act = s => new RolloutAction(Vec3.Zero, new Vec3(0, 0, Math.Clamp(20 * (wanted - s.Orientation.YawDeg * Math.PI / 180) - 12 * s.AngularVelocityBodyRadPerSec.Z, -4, 4)))
        };
        RolloutCandidateOutcome Run(RolloutCandidateHypothesis c) => new PredictiveRolloutEngine()
            .EvaluateRollouts(usv, new RigidBody6DofState(Vec3.Zero, Orientation.Zero, Vec3.Zero, Vec3.Zero), Vec3.Zero, 0.1, 200, [c]).Candidates[0];
        var (constant, followed) = (Run(turn), Run(follow));
        Assert.InRange(followed.FinalState.Orientation.YawDeg * Math.PI / 180, wanted - 0.05, wanted + 0.05);
        Assert.NotInRange(constant.FinalState.Orientation.YawDeg * Math.PI / 180, wanted - 0.5, wanted + 0.5);
        Assert.True(followed.PredictedEnergyWh < constant.PredictedEnergyWh);
        Assert.Equal(4.0, followed.HorizonSeconds);
    }

    /// <summary>The roll axis of the submarine is light and has much drag. The step diverged, and the exception stopped every decision of the vehicle.</summary>
    [Fact]
    public void LightAxisWithMuchDrag_StaysFinite()
    {
        var uuv = LoadProfile("hydronom_uuv_main_2026");
        var h = uuv.Physical.Hydrodynamics!;
        var model = new TwinDynamicsOverride("hash", "v", "Fixed", uuv.Identity.VehicleId, uuv.Identity.ProfileId, uuv.Physical.Mass.MassKg,
            uuv.Physical.Mass.InertiaKgM2 * 0.1, h.LinearDrag, h.QuadraticDrag, h.AngularLinearDrag * 10, h.AngularQuadraticDrag * 10);
        var spin = new RigidBody6DofState(Vec3.Zero, Orientation.Zero, new Vec3(1, 0.3, 0), new Vec3(2, -2, 1));
        var run = new PredictiveRolloutEngine().EvaluateRollouts(uuv, spin, Vec3.Zero, 0.1, 200, [new("track", true, new Vec3(10, 0, 0), new Vec3(0, 0, 2))], dynamicsOverride: model);
        Assert.Equal(RolloutRunStatus.Completed, run.Status);
        Assert.True(run.Candidates[0].FinalState.IsFinite);
        Assert.InRange(run.Candidates[0].FinalState.AngularVelocityBodyRadPerSec.Length, 0, 2);
    }

    [Fact]
    public void Adt03_AnalyticalConvergence_ObstacleAvoidance_UnsupportedAxisRejection_AndDeadlineAbstention()
    {
        var engine = new PredictiveRolloutEngine();
        var usv = LoadProfile("hydronom_usv_mavera_2026");
        var uuv = LoadProfile("hydronom_uuv_main_2026");

        // 1. Obstacle clearance separates collision reference plan from clear turn alternative.
        var obstacleAhead = new[]
        {
            Collider3D.Capsule("buoy_ahead", new Vec3(4.0, 0.0, -2.0), new Vec3(4.0, 0.0, 2.0), radiusM: 0.8)
        };
        var collisionVsClear = new[]
        {
            new RolloutCandidateHypothesis("straight_into_buoy", IsReferencePlan: true, new Vec3(36.0, 0, 0), Vec3.Zero),
            new RolloutCandidateHypothesis("yaw_clear", IsReferencePlan: false, new Vec3(22.0, 0, 0), new Vec3(0, 0, 12.0))
        };
        var avoidManifest = engine.EvaluateRollouts(
            usv,
            RigidBody6DofState.Zero,
            Vec3.Zero,
            0.1,
            200.0,
            collisionVsClear,
            obstacles: obstacleAhead,
            budget: new PredictiveRolloutBudget(HorizonSeconds: 4.0, DtSeconds: 0.05));
        Assert.Equal(RolloutRunStatus.Completed, avoidManifest.Status);
        Assert.Equal(RolloutCandidateStatus.InfeasibleCollision, avoidManifest.Candidates.Single(c => c.CandidateId == "straight_into_buoy").Status);
        Assert.Equal(RolloutCandidateStatus.Feasible, avoidManifest.Candidates.Single(c => c.CandidateId == "yaw_clear").Status);

        // 2. Negative: Requesting unsupported lateral sway or vertical heave on underactuated USV is REJECTED,
        //    whereas omnidirectional UUV accepts the same lateral/heave candidate!
        var heaveCand = new[]
        {
            new RolloutCandidateHypothesis("heave_dive", IsReferencePlan: true, new Vec3(10.0, 8.0, -10.0), Vec3.Zero)
        };
        var usvHeave = engine.EvaluateRollouts(usv, RigidBody6DofState.Zero, Vec3.Zero, 0.1, 200.0, heaveCand);
        Assert.Equal(RolloutCandidateStatus.RejectedUnsupportedAxis, usvHeave.Candidates[0].Status);

        var uuvHeave = engine.EvaluateRollouts(uuv, RigidBody6DofState.Zero, Vec3.Zero, 0.1, 200.0, heaveCand);
        Assert.Equal(RolloutCandidateStatus.Feasible, uuvHeave.Candidates[0].Status);

        // 3. Negative: Deadline budget overrun cleanly cancels and abstains!
        double fakeClockMs = 0.0;
        var deadlineManifest = engine.EvaluateRollouts(
            usv,
            RigidBody6DofState.Zero,
            Vec3.Zero,
            0.1,
            200.0,
            collisionVsClear,
            budget: new PredictiveRolloutBudget(HorizonSeconds: 2.0, DtSeconds: 0.05, DeadlineBudgetMs: 5.0),
            elapsedMsProvider: () => fakeClockMs += 3.0);
        Assert.Equal(RolloutRunStatus.AbstainedDeadlineExceeded, deadlineManifest.Status);
        Assert.False(deadlineManifest.ForkHasDeviceAuthority);

        // 4. Negative: Exceeding max candidate budget rejected fail-closed!
        var tooMany = engine.EvaluateRollouts(
            usv,
            RigidBody6DofState.Zero,
            Vec3.Zero,
            0.1,
            200.0,
            collisionVsClear,
            budget: new PredictiveRolloutBudget(MaxCandidateCount: 1));
        Assert.Equal(RolloutRunStatus.RejectedBudgetExceeded, tooMany.Status);
    }
}
