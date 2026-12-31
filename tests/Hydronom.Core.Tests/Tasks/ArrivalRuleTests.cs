using System;
using System.Diagnostics;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules;
using Xunit;

namespace Hydronom.Core.Tests.Tasks;

/// <summary>Negative and positive cases of the one arrival rule, seen through the task manager that every execution path uses.</summary>
public sealed class ArrivalRuleTests
{
    private long _ticks = Stopwatch.Frequency;

    private AdvancedTaskManager Manager(ArrivalVehicle? vehicle = null, double maxNoProgressSeconds = 60)
    {
        var manager = new AdvancedTaskManager(maxNoProgressSeconds: maxNoProgressSeconds, clockTicks: () => _ticks);
        if (vehicle is not null) manager.SetArrivalVehicle(vehicle);
        return manager;
    }

    private static VehicleState At(double x, double y, double z, double vx = 0, double vz = 0) =>
        VehicleState.Zero with { Position = new Vec3(x, y, z), LinearVelocity = new Vec3(vx, 0, vz) };

    private void Update(AdvancedTaskManager manager, VehicleState state, double seconds = 0.1)
    {
        _ticks += (long)(seconds * Stopwatch.Frequency);
        manager.Update(Insights.Clear, state);
    }

    private static TaskDefinition Depth(double z, double toleranceM = 0.75) => new("climb", new Vec3(0, 0, z))
    {
        Kind = TaskKind.DiveToDepth,
        Completion = TaskCompletionCriteria.ForKind(TaskKind.DiveToDepth) with { AcceptanceRadiusM = toleranceM }
    };

    /// <summary>The measured defect: an aircraft climbing at 4.3 m/s was "done" 0.45 m past a 5 m target.</summary>
    [Fact]
    public void ClimbingThroughTheLastTarget_IsNotArrival()
    {
        var manager = Manager();
        manager.SetTask(Depth(5));
        for (double z = 0; z < 9; z += 0.43)
        {
            Update(manager, At(0, 0, z, vz: 4.3));
            Assert.NotNull(manager.CurrentTask);
            Assert.NotEqual(TaskPhase.Arrived, manager.Phase);
        }
        Assert.Equal(0, manager.LastReport.CompletedTaskCount);

        Update(manager, At(0, 0, 5.1, vz: 0.1));
        Update(manager, At(0, 0, 5.1, vz: 0.1));
        Assert.Equal(1, manager.LastReport.CompletedTaskCount);
    }

    [Fact]
    public void DriftingThroughTheLastWaypoint_IsNotArrival()
    {
        var manager = Manager();
        manager.SetTask(TaskDefinition.GoTo("end", new Vec3(5, 0, 0)));
        for (double x = 0; x < 9; x += 0.2) Update(manager, At(x, 0, 0, vx: 2));
        Assert.NotNull(manager.CurrentTask);
    }

    [Fact]
    public void IntermediateWaypoint_IsPassedAtSpeed_EvenBetweenTwoEvaluations()
    {
        var manager = Manager();
        manager.SetTask(TaskDefinition.Route("route", [new Vec3(5, 0, 0), new Vec3(20, 0, 0)]));
        Update(manager, At(3, 0, 0, vx: 40));
        Update(manager, At(7, 0, 0, vx: 40));
        Assert.Equal(1, manager.LastReport.CurrentWaypointIndex);
    }

    [Theory]
    [InlineData(1.0, false)]
    [InlineData(0.7, true)]
    public void IntermediateTolerance_DoesNotGrowWithSpeed(double missDistanceM, bool passed)
    {
        var manager = Manager();
        manager.SetTask(TaskDefinition.Route("route", [new Vec3(5, 0, 0), new Vec3(20, 0, 0)]));
        for (double x = 0; x < 10; x += 0.3) Update(manager, At(x, missDistanceM, 0, vx: 3));
        Assert.Equal(passed ? 1 : 0, manager.LastReport.CurrentWaypointIndex);
    }

    [Theory]
    [InlineData(0.3)]
    [InlineData(0.75)]
    [InlineData(2.0)]
    public void Tolerance_IsTheValueOfTheTask(double toleranceM)
    {
        TaskDefinition Task() { var task = TaskDefinition.GoTo("end", new Vec3(5, 0, 0)); task.Completion = task.Completion with { AcceptanceRadiusM = toleranceM }; return task; }
        var outside = Manager();
        outside.SetTask(Task());
        for (int i = 0; i < 5; i++) Update(outside, At(5 - toleranceM - 0.05, 0, 0));
        Assert.NotNull(outside.CurrentTask);

        var inside = Manager();
        inside.SetTask(Task());
        for (int i = 0; i < 2; i++) Update(inside, At(5 - toleranceM + 0.05, 0, 0));
        Assert.Equal(1, inside.LastReport.CompletedTaskCount);
    }

    [Fact]
    public void DepthTask_IsJudgedOnTheVerticalAxisOnly()
    {
        var manager = Manager();
        manager.SetTask(Depth(-5));
        for (int i = 0; i < 2; i++) Update(manager, At(30, -12, -5.1));
        Assert.Equal(1, manager.LastReport.CompletedTaskCount);
    }

    [Fact]
    public void VehicleWithoutVerticalControl_IsJudgedInThePlane()
    {
        var manager = Manager(new ArrivalVehicle(ControlsVertical: false));
        manager.SetTask(TaskDefinition.GoTo("end", new Vec3(5, 0, 0)));
        for (int i = 0; i < 2; i++) Update(manager, At(5, 0, 3));
        Assert.Equal(1, manager.LastReport.CompletedTaskCount);
    }

    [Fact]
    public void VehicleThatCannotStop_ArrivesByPosition()
    {
        var manager = Manager(new ArrivalVehicle(CanStop: false, ControlsVertical: false));
        manager.SetTask(TaskDefinition.GoTo("end", new Vec3(5, 0, 0)));
        for (int i = 0; i < 2; i++) Update(manager, At(4.8 + i * 0.1, 0, 0, vx: 1.2));
        Assert.Equal(1, manager.LastReport.CompletedTaskCount);
    }

    [Fact]
    public void Hold_CountsOnlyContinuousTimeInsideTheTolerance_OnTheInjectedClock()
    {
        var manager = Manager();
        manager.SetTask(TaskDefinition.HoldStation("hold", new Vec3(5, 0, 0), holdSeconds: 3));
        for (int i = 0; i < 25; i++) Update(manager, At(5, 0, 0));
        Update(manager, At(7, 0, 0));
        for (int i = 0; i < 25; i++) Update(manager, At(5, 0, 0));
        Assert.NotNull(manager.CurrentTask);
        for (int i = 0; i < 8; i++) Update(manager, At(5, 0, 0));
        Assert.Equal(1, manager.LastReport.CompletedTaskCount);
    }

    [Fact]
    public void Stall_AbortsOnTheInjectedClock_ButHoldingDoesNot()
    {
        var stalled = Manager(maxNoProgressSeconds: 10);
        stalled.SetTask(TaskDefinition.GoTo("end", new Vec3(5, 0, 0)));
        for (int i = 0; i < 12; i++) Update(stalled, At(0, 0, 0), 1);
        Assert.Equal(TaskPhase.Aborted, stalled.Phase);

        var holding = Manager(maxNoProgressSeconds: 10);
        holding.SetTask(TaskDefinition.GoTo("end", new Vec3(5, 0, 0), holdOnArrive: true));
        for (int i = 0; i < 30; i++) Update(holding, At(5, 0, 0), 1);
        Assert.Equal(TaskPhase.Arrived, holding.Phase);
    }

    [Fact]
    public void FinalPointThatTheMissionGoesOnFrom_IsPassedAtSpeed()
    {
        var manager = Manager();
        var task = TaskDefinition.GoTo("leg", new Vec3(5, 0, 0));
        task.Completion = task.Completion with { PassThroughFinalPoint = true };
        manager.SetTask(task);
        for (double x = 0; x < 6; x += 0.3) if (manager.CurrentTask is not null) Update(manager, At(x, 0, 0, vx: 3));
        Assert.Equal(1, manager.LastReport.CompletedTaskCount);
    }

    /// <summary>The way to the next slow point runs through gentle bends and ends at a sharp turn, a wait or an end that is not passed.</summary>
    [Fact]
    public void DistanceToStop_EndsAtASharpTurnOrTheEnd()
    {
        Vec3 a = new(10, 0, 0), b = new(20, 2, 0), c = new(20, 12, 0);
        TaskDefinition Route(params Vec3[] points) => new("r", null) { Waypoints = [.. points] };
        Assert.Equal(10 + Math.Sqrt(104), ArrivalRule.DistanceToStopM(Route(a, b, c), 0, Vec3.Zero)!.Value, 6);
        Assert.Equal(10, ArrivalRule.DistanceToStopM(Route(a, b, c), 2, b)!.Value, 6);
        Assert.Equal(10, ArrivalRule.DistanceToStopM(Route(a, b) with { WaitSecondsPerPoint = 2 }, 0, Vec3.Zero)!.Value, 6);
        var passing = Route(a, b);
        Assert.Null(ArrivalRule.DistanceToStopM(passing with { Completion = passing.Completion with { PassThroughFinalPoint = true } }, 0, Vec3.Zero));
        Assert.Equal(5, ArrivalRule.DistanceToStopM(new TaskDefinition("t", new Vec3(3, 4, 9)), 0, Vec3.Zero)!.Value, 6);
    }
}
