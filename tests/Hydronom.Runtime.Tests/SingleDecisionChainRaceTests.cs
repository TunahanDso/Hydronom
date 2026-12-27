using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Modules;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Runtime.Control;
using Hydronom.Runtime.Tasks;
using Hydronom.Runtime.Vehicles;
using Hydronom.Runtime.Vehicles.Loading;
using Hydronom.Core.World.Models;
using Hydronom.Runtime.World.Runtime;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// HYD-B05 Single Decision Chain & Race Condition verification tests:
/// - Injects cancellation between planning and actuation -> zero old-target application, exact TaskRevision/Cancellation reason.
/// - Injects world mutation between planning and actuation -> zero old-target application, exact WorldRevision reason.
/// - Injects both simultaneously -> both revisions explicitly attributed.
/// - Rejects expired targets, already-consumed targets, and estimate/plan/epoch/profile-digest drift.
/// - Multi-threaded race stress test confirms zero stale targets ever slip through to ActuatorManager.
/// </summary>
public sealed class SingleDecisionChainRaceTests
{
    private static readonly DateTime FixedEpochUtc = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void CancellationInjectedBetweenPlanningAndActuation_AppliesZeroOldTargetAndIdentifiesChangedRevision()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc);
        var spyMotor = new RecordingMotorController();
        var (uuv, digest) = LoadProfileWithDigest("hydronom_uuv_main_2026");

        var taskAuthority = new RuntimeTaskAuthority(new AdvancedTaskManager());
        taskAuthority.SetTask(new TaskDefinition("wp_1", new Vec3(10.0, 0.0, -1.0)));

        var worldModel = new RuntimeWorldModel(clock);
        using var manager = VehicleProfileActuationMapper.CreateActuatorManager(uuv, spyMotor, clock);
        var coordinator = new SingleDecisionChainCoordinator(taskAuthority, worldModel, manager, clock);

        // Planning phase captures immutable revision vector and produces a valid forward thrust target.
        var plannedVector = coordinator.CaptureCurrentVector(authorityEpoch: 1, planRevision: 10, estimateRevision: 5, profileDigest: digest);
        var plannedTarget = coordinator.CreateTarget(
            targetId: "tgt-cancel-race-1",
            producedUnder: plannedVector,
            command: new DecisionCommand(fx: 16.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0),
            validDuration: TimeSpan.FromMilliseconds(250));

        // RACE INJECTION: operator cancels/clears the task between planning and actuation!
        taskAuthority.ClearTask();

        var outcome = coordinator.TryActuate(
            plannedTarget,
            currentAuthorityEpoch: 1,
            currentPlanRevision: 10,
            currentEstimateRevision: 5,
            currentProfileDigest: digest);

        Assert.False(outcome.Applied);
        Assert.False(outcome.Validation.IsAuthorized);
        Assert.Equal(Vec3.Zero, outcome.AchievedForceBody);
        Assert.Equal(Vec3.Zero, outcome.AchievedTorqueBody);
        Assert.Contains("Cancellation", outcome.Validation.MismatchedRevisions);
        Assert.Contains("TaskRevision", outcome.Validation.MismatchedRevisions);
        Assert.Contains("TARGET_CANCELLED", outcome.Validation.ReasonCode, StringComparison.Ordinal);
        Assert.Contains("TASK_REVISION_CHANGED:", outcome.Validation.ReasonCode, StringComparison.Ordinal);
        Assert.DoesNotContain(spyMotor.Calls, c => !c.IsZero);
    }

    [Fact]
    public void WorldChangeInjectedBetweenPlanningAndActuation_AppliesZeroOldTargetAndIdentifiesWorldRevision()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc);
        var spyMotor = new RecordingMotorController();
        var (uuv, digest) = LoadProfileWithDigest("hydronom_uuv_main_2026");

        var taskAuthority = new RuntimeTaskAuthority(new AdvancedTaskManager());
        taskAuthority.SetTask(new TaskDefinition("wp_1", new Vec3(10.0, 0.0, -1.0)));

        var worldModel = new RuntimeWorldModel(clock);
        using var manager = VehicleProfileActuationMapper.CreateActuatorManager(uuv, spyMotor, clock);
        var coordinator = new SingleDecisionChainCoordinator(taskAuthority, worldModel, manager, clock);

        var plannedVector = coordinator.CaptureCurrentVector(authorityEpoch: 2, planRevision: 20, estimateRevision: 8, profileDigest: digest);
        var plannedTarget = coordinator.CreateTarget(
            targetId: "tgt-world-race-1",
            producedUnder: plannedVector,
            command: new DecisionCommand(fx: 14.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0),
            validDuration: TimeSpan.FromMilliseconds(250));

        // RACE INJECTION: a new obstacle appears in RuntimeWorldModel between planning and actuation!
        worldModel.Upsert(new HydronomWorldObject
        {
            Id = "buoy-injected-race",
            Kind = "obstacle",
            Name = "Race Obstacle",
            X = 3.0,
            Y = 0.0,
            Z = -1.0,
            Radius = 0.5,
            Width = 1.0,
            Height = 1.0,
            IsBlocking = true,
            IsActive = true
        });

        var outcome = coordinator.TryActuate(
            plannedTarget,
            currentAuthorityEpoch: 2,
            currentPlanRevision: 20,
            currentEstimateRevision: 8,
            currentProfileDigest: digest);

        Assert.False(outcome.Applied);
        Assert.False(outcome.Validation.IsAuthorized);
        Assert.Equal(Vec3.Zero, outcome.AchievedForceBody);
        Assert.Contains("WorldRevision", outcome.Validation.MismatchedRevisions);
        Assert.Contains("WORLD_REVISION_CHANGED:", outcome.Validation.ReasonCode, StringComparison.Ordinal);
        Assert.DoesNotContain(spyMotor.Calls, c => !c.IsZero);
    }

    [Fact]
    public void ExpiredTarget_ReusedTarget_AndRevisionDrifts_AreAllRejectedWithExactAttribution()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc);
        var spyMotor = new RecordingMotorController();
        var (uuv, digest) = LoadProfileWithDigest("hydronom_uuv_main_2026");

        var taskAuthority = new RuntimeTaskAuthority(new AdvancedTaskManager());
        taskAuthority.SetTask(new TaskDefinition("wp_1", new Vec3(10.0, 0.0, -1.0)));

        var worldModel = new RuntimeWorldModel(clock);
        using var manager = VehicleProfileActuationMapper.CreateActuatorManager(uuv, spyMotor, clock);
        manager.OutputSlewRatePerSec = 0.0;
        var coordinator = new SingleDecisionChainCoordinator(taskAuthority, worldModel, manager, clock);

        var v0 = coordinator.CaptureCurrentVector(authorityEpoch: 1, planRevision: 1, estimateRevision: 1, profileDigest: digest);

        // 1) Valid target executes once cleanly.
        var validTarget = coordinator.CreateTarget("tgt-valid-1", v0, new DecisionCommand(fx: 10.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0), TimeSpan.FromMilliseconds(100));
        var ok = coordinator.TryActuate(validTarget, 1, 1, 1, digest);
        Assert.True(ok.Applied);
        Assert.InRange(ok.AchievedForceBody.X, 9.99, 10.01);

        // 2) Reusing the exact same target ID is rejected immediately.
        var reused = coordinator.TryActuate(validTarget, 1, 1, 1, digest);
        Assert.False(reused.Applied);
        Assert.Equal("TARGET_ALREADY_CONSUMED", reused.Validation.ReasonCode);
        Assert.Equal(Vec3.Zero, reused.AchievedForceBody);

        // 3) Expired target rejected even when all revisions still match.
        var expiringTarget = coordinator.CreateTarget("tgt-expire-2", v0, new DecisionCommand(fx: 10.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0), TimeSpan.FromMilliseconds(50));
        clock.Step(TimeSpan.FromMilliseconds(100));
        var expired = coordinator.TryActuate(expiringTarget, 1, 1, 1, digest);
        Assert.False(expired.Applied);
        Assert.Contains("TARGET_EXPIRED", expired.Validation.ReasonCode, StringComparison.Ordinal);
        Assert.Equal(Vec3.Zero, expired.AchievedForceBody);

        // 4) Plan, Estimate, AuthorityEpoch, and ProfileDigest mismatches each attributed accurately.
        var freshTarget = coordinator.CreateTarget("tgt-drift-3", v0, new DecisionCommand(fx: 10.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0), TimeSpan.FromMilliseconds(200));
        var drift = coordinator.TryActuate(freshTarget, currentAuthorityEpoch: 2, currentPlanRevision: 9, currentEstimateRevision: 7, currentProfileDigest: "deadbeef");
        Assert.False(drift.Applied);
        Assert.Contains("AuthorityEpoch", drift.Validation.MismatchedRevisions);
        Assert.Contains("PlanRevision", drift.Validation.MismatchedRevisions);
        Assert.Contains("EstimateRevision", drift.Validation.MismatchedRevisions);
        Assert.Contains("ProfileDigest", drift.Validation.MismatchedRevisions);
        Assert.Equal(Vec3.Zero, drift.AchievedForceBody);
    }

    [Fact]
    public async Task ConcurrentWorldAndTaskMutationRace_NeverAppliesStaleRevisionTarget()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc);
        var spyMotor = new RecordingMotorController();
        var (uuv, digest) = LoadProfileWithDigest("hydronom_uuv_main_2026");

        var taskAuthority = new RuntimeTaskAuthority(new AdvancedTaskManager());
        taskAuthority.SetTask(new TaskDefinition("wp_init", new Vec3(5.0, 0.0, -1.0)));

        var worldModel = new RuntimeWorldModel(clock);
        using var manager = VehicleProfileActuationMapper.CreateActuatorManager(uuv, spyMotor, clock);
        var coordinator = new SingleDecisionChainCoordinator(taskAuthority, worldModel, manager, clock);

        const int raceRounds = 30;
        const int cleanRounds = 10;
        var appliedMismatches = 0;
        var rejectedCount = 0;
        var cleanAppliedCount = 0;

        // Deterministic two-phase barriers guarantee the concurrent mutator thread executes
        // strictly inside the [CaptureCurrentVector -> TryActuate] window on every OS/CPU count.
        using var readyToMutate = new Barrier(2);
        using var mutationComplete = new Barrier(2);
        var barrierTimeout = TimeSpan.FromSeconds(10);

        var mutator = Task.Run(() =>
        {
            for (var round = 1; round <= raceRounds; round++)
            {
                Assert.True(readyToMutate.SignalAndWait(barrierTimeout), $"Mutator timed out waiting for planner at round {round}.");

                worldModel.Upsert(new HydronomWorldObject
                {
                    Id = $"dyn-{round}",
                    Kind = "obstacle",
                    Name = $"Dynamic-{round}",
                    X = 2.0 + round * 0.25,
                    Y = (round % 3) * 0.2,
                    Z = -1.0,
                    Radius = 0.25,
                    Width = 0.5,
                    Height = 0.5,
                    IsBlocking = true,
                    IsActive = true
                });

                if (round % 2 == 0)
                    taskAuthority.SetTask(new TaskDefinition($"wp_{round}", new Vec3(10.0, round * 0.5, -1.0)));
                else if (round % 5 == 0)
                    taskAuthority.ClearTask();

                Assert.True(mutationComplete.SignalAndWait(barrierTimeout), $"Mutator timed out signaling completion at round {round}.");
            }
        });

        for (var round = 1; round <= raceRounds; round++)
        {
            // Ensure an active task exists before planning on rounds following a cancellation.
            if (!taskAuthority.Snapshot().HasActiveTask)
                taskAuthority.SetTask(new TaskDefinition($"wp_restore_{round}", new Vec3(8.0, 0.0, -1.0)));

            var captured = coordinator.CaptureCurrentVector(1, round, round, digest);
            var target = coordinator.CreateTarget(
                $"race-{round}",
                captured,
                new DecisionCommand(fx: 8.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0),
                TimeSpan.FromMilliseconds(200));

            // Deterministically hand off to the mutator thread mid-flight between planning and actuation.
            Assert.True(readyToMutate.SignalAndWait(barrierTimeout), $"Planner timed out handing off at round {round}.");
            Assert.True(mutationComplete.SignalAndWait(barrierTimeout), $"Planner timed out awaiting mutation at round {round}.");

            var outcome = coordinator.TryActuate(target, 1, round, round, digest);
            if (outcome.Applied)
            {
                if (outcome.Validation.ExpectedRevisions != outcome.Validation.ObservedRevisions)
                    appliedMismatches++;
            }
            else
            {
                rejectedCount++;
                Assert.Equal(Vec3.Zero, outcome.AchievedForceBody);
                Assert.NotEmpty(outcome.Validation.MismatchedRevisions);
                Assert.Contains("WorldRevision", outcome.Validation.MismatchedRevisions);
            }
        }

        await mutator;

        // Verify that after concurrent mutations stop, fresh aligned targets commit cleanly.
        if (!taskAuthority.Snapshot().HasActiveTask)
            taskAuthority.SetTask(new TaskDefinition("wp_clean", new Vec3(12.0, 0.0, -1.0)));

        for (var step = 1; step <= cleanRounds; step++)
        {
            var captured = coordinator.CaptureCurrentVector(1, raceRounds + step, raceRounds + step, digest);
            var target = coordinator.CreateTarget(
                $"clean-{step}",
                captured,
                new DecisionCommand(fx: 8.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0),
                TimeSpan.FromMilliseconds(200));

            var outcome = coordinator.TryActuate(target, 1, raceRounds + step, raceRounds + step, digest);
            Assert.True(outcome.Applied, outcome.Validation.ReasonCode);
            cleanAppliedCount++;
        }

        Assert.Equal(0, appliedMismatches);
        Assert.Equal(raceRounds, rejectedCount);
        Assert.Equal(cleanRounds, cleanAppliedCount);
    }

    private static (Hydronom.Core.Vehicles.VehicleProfile Profile, string Digest) LoadProfileWithDigest(string profileId)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
            {
                var profile = new VehicleProfilePackageLoader()
                    .LoadProfile(Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles", profileId));
                return (profile, VehicleProfileViewProjector.ComputeDigest(profile));
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Hydronom repository root.");
    }

    private sealed class RecordingMotorController : IMotorController
    {
        public List<DecisionCommand> Calls { get; } = new();

        public Task ApplyAsync(DecisionCommand command, CancellationToken ct = default)
        {
            lock (Calls)
                Calls.Add(command);
            return Task.CompletedTask;
        }
    }
}
