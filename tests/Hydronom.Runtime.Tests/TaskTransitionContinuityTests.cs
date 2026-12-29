using System.Diagnostics;
using Hydronom.Core.Domain;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Modules;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Control;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Runtime.Tasks;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>The move from one mission point to the next must not take the command away. A flying vehicle falls in that time.</summary>
public sealed class TaskTransitionContinuityTests
{
    private static readonly Insights Clear = new(false, 10, 10);
    private static VehicleState At(double z) => VehicleState.Zero with { Position = new Vec3(0, 0, z) };
    private static TaskDefinition Depth(double z, double hold = 0) => new("leg", new Vec3(0, 0, z))
    {
        Kind = TaskKind.DiveToDepth,
        Completion = TaskCompletionCriteria.ForKind(TaskKind.DiveToDepth) with
        {
            Mode = hold > 0 ? TaskCompletionMode.HoldDurationSatisfied : TaskCompletionMode.DepthReached,
            RequiredHoldSeconds = hold
        }
    };

    [Fact]
    public void Arrived_IsNoNewAuthority_ButTheEndIs()
    {
        long clock = 1;
        var tasks = new RuntimeTaskAuthority(new AdvancedTaskManager(clockTicks: () => clock));
        tasks.SetTask(Depth(5, hold: 2));
        long revision = tasks.Revision;
        tasks.Update(Clear, At(5));
        Assert.Equal(TaskPhase.Arrived, tasks.Phase);
        Assert.Equal(revision, tasks.Revision);
        clock += 3 * Stopwatch.Frequency;
        tasks.Update(Clear, At(5));
        Assert.False(tasks.Snapshot().HasActiveTask);
        Assert.True(tasks.Revision > revision);
    }

    [Fact]
    public void Standby_HoldsTheHeight_KeepsTheMissionReport_AndGivesWayToANewTask()
    {
        var tasks = new RuntimeTaskAuthority(new AdvancedTaskManager());
        tasks.SetTask(Depth(5));
        Assert.False(tasks.TryEnterStandby(tasks.Revision, new Vec3(0, 0, 5), out _)); // A running mission is never replaced.
        for (int i = 0; i < 4; i++) tasks.Update(Clear, At(5));
        var report = tasks.LastReport;
        Assert.Equal(1, report.CompletedTaskCount);
        Assert.False(tasks.TryEnterStandby(tasks.Revision - 1, new Vec3(0, 0, 5), out _));
        Assert.True(tasks.TryEnterStandby(tasks.Revision, new Vec3(0, 0, 5), out var standby));
        Assert.True(standby.HasActiveTask);
        Assert.Equal(TaskKind.MaintainDepth, standby.Task!.Kind);
        for (int i = 0; i < 50; i++) tasks.Update(Clear, At(5));
        Assert.True(tasks.Snapshot().HasActiveTask);
        Assert.True(tasks.IsStandby);
        Assert.Equal(report, tasks.LastReport);
        tasks.SetTask(Depth(2));
        Assert.False(tasks.IsStandby);
        Assert.Equal(2, tasks.CurrentTask!.Target!.Value.Z);
        tasks.ClearTask();
        Assert.False(tasks.Snapshot().HasActiveTask);
    }

    [Fact]
    public void NewTaskRevision_ContinuesFromTheRunningForce_NewAuthorityStartsFromZero()
    {
        using var manager = new ActuatorManager();
        var gate = new SimulationActuationGate(new SafetyLimiter(20, 20), manager, 1500, 1000);
        var owner = new SimulationControlState("continuity", false);
        var now = DateTime.UtcNow;
        owner.CommitSynthetic(VehicleState.Zero, now);
        long tick = Stopwatch.GetTimestamp();
        double Run(long epoch, long task) => gate.Tick(
            new ControlAuthoritySnapshot(epoch, true, false, false, tick, tick, CommandServer.ManualDriveState.Zero), owner.Current,
            new AutomaticControlCandidate(new DecisionCommand(10, 0), epoch, tick, tick, task), DecisionCommand.Zero, tick, now, 0.1, true, task).LimitReport.Output.Fx;

        double first = Run(1, 1), steady = first;
        for (int i = 0; i < 20; i++) steady = Run(1, 1);
        Assert.True(steady > first);
        Assert.Equal(steady, Run(1, 2), 6);
        Assert.InRange(Run(2, 2), 0, first);
    }

    [Theory]
    [InlineData("HeadingHold", TaskKind.HoldHeading)]
    [InlineData("depth_hold_1m", TaskKind.MaintainDepth)]
    [InlineData("depth survey, heading east", TaskKind.GoToWaypoint)]
    public void OnlyTheTwoOldCommandNames_StandForAKind(string name, TaskKind expected)
    {
        var tasks = new RuntimeTaskAuthority(new AdvancedTaskManager());
        tasks.SetTask(new TaskDefinition(name, new Vec3(1, 2, 0)));
        Assert.Equal(expected, tasks.CurrentTask!.Kind);
    }
}
