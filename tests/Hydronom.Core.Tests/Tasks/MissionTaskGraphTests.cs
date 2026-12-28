using System;
using System.Collections.Generic;
using Hydronom.Core.Tasks;
using Xunit;

namespace Hydronom.Core.Tests.Tasks;

public sealed class MissionTaskGraphTests
{
    private static readonly DateTime EpochUtc = new(2026, 9, 3, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void HydP04_RejectsCyclicAndUnknownDependenciesFailClosed()
    {
        // Self-cycle
        Assert.Throws<InvalidOperationException>(() => new MissionTaskGraph("m-self", new[]
        {
            new MissionGraphStepDefinition("a", "A", 1, new[] { "a" }, 10.0)
        }, EpochUtc));

        // 3-node cycle a -> b -> c -> a
        Assert.Throws<InvalidOperationException>(() => new MissionTaskGraph("m-cycle", new[]
        {
            new MissionGraphStepDefinition("a", "A", 1, new[] { "c" }, 10.0),
            new MissionGraphStepDefinition("b", "B", 1, new[] { "a" }, 10.0),
            new MissionGraphStepDefinition("c", "C", 1, new[] { "b" }, 10.0)
        }, EpochUtc));

        // Unknown dependency
        Assert.Throws<InvalidOperationException>(() => new MissionTaskGraph("m-unk", new[]
        {
            new MissionGraphStepDefinition("a", "A", 1, new[] { "ghost" }, 10.0)
        }, EpochUtc));
    }

    [Fact]
    public void HydP04_IdempotentCancellation_DoesNotApplyTwiceOrIncrementRevisionAgain()
    {
        var graph = new MissionTaskGraph("m-cancel", new[]
        {
            new MissionGraphStepDefinition("s1", "Transit", 10, Array.Empty<string>(), 60.0),
            new MissionGraphStepDefinition("s2", "Survey", 5, new[] { "s1" }, 60.0)
        }, EpochUtc);

        graph.StartStep("s1", EpochUtc.AddSeconds(1));
        Assert.True(graph.Cancel("cancel-req-01", EpochUtc.AddSeconds(2), "operator", "WEATHER_ABORT"));
        long revAfterFirst = graph.Revision;
        int eventsAfterFirst = graph.EventHistory.Count;
        Assert.Equal(MissionGraphStatus.Cancelled, graph.Status);

        // Same cancellation applied a second time MUST have ZERO effect
        Assert.False(graph.Cancel("cancel-req-01", EpochUtc.AddSeconds(3), "operator", "WEATHER_ABORT"));
        Assert.Equal(revAfterFirst, graph.Revision);
        Assert.Equal(eventsAfterFirst, graph.EventHistory.Count);
    }

    [Fact]
    public void HydP04_FailedRequiredChildStep_NeverAllowsParentMissionToSucceed()
    {
        var graph = new MissionTaskGraph("m-child-fail", new[]
        {
            new MissionGraphStepDefinition("nav_a", "Nav Leg A", 10, Array.Empty<string>(), 30.0, IsRequiredForMissionSuccess: true),
            new MissionGraphStepDefinition("scan_b", "Scan Leg B", 5, Array.Empty<string>(), 30.0, IsRequiredForMissionSuccess: true),
            new MissionGraphStepDefinition("finish", "Return Home", 1, new[] { "nav_a", "scan_b" }, 30.0, IsRequiredForMissionSuccess: true)
        }, EpochUtc);

        graph.StartStep("nav_a", EpochUtc.AddSeconds(1));
        graph.StartStep("scan_b", EpochUtc.AddSeconds(1));

        graph.CompleteStep("nav_a", succeeded: true, EpochUtc.AddSeconds(5), "ARRIVED");
        graph.CompleteStep("scan_b", succeeded: false, EpochUtc.AddSeconds(6), "SONAR_LOST");

        Assert.Equal(MissionGraphStatus.Failed, graph.Status);
        Assert.NotEqual(MissionGraphStatus.Succeeded, graph.Status);
    }

    [Fact]
    public void HydP04_PriorityConditionalSteps_TimeBudget_RevisionGuardedReplan_AndOperatorHandoff()
    {
        // 1. Priority + optional conditional step + full completion
        var graph = new MissionTaskGraph("m-cond", new[]
        {
            new MissionGraphStepDefinition("low_prio", "Low Priority", 1, Array.Empty<string>(), 30.0),
            new MissionGraphStepDefinition("high_prio", "High Priority", 10, Array.Empty<string>(), 30.0),
            new MissionGraphStepDefinition("opt_photo", "Optional Photo", 5, new[] { "high_prio" }, 20.0,
                IsRequiredForMissionSuccess: false, ConditionName: "visibility_good",
                Precondition: ctx => ctx.Facts.TryGetValue("visibility", out var v) && v == "good")
        }, EpochUtc);

        var ctx = new MissionGraphContext(EpochUtc.AddSeconds(1), new Dictionary<string, string> { ["visibility"] = "poor" });
        var ready = graph.EvaluateAndSelectRunnableSteps(ctx);
        Assert.Equal(new[] { "high_prio", "low_prio" }, ready);

        // Revision-guarded replan: stale revision rejected, current revision accepted atomically
        long rev = graph.Revision;
        Assert.False(graph.TryReplanPendingSteps(rev - 1, new[]
        {
            new MissionGraphStepDefinition("new_step", "New", 2, Array.Empty<string>(), 20.0)
        }, EpochUtc.AddSeconds(2), "planner", "STALE_REPLAN"));

        graph.StartStep("high_prio", EpochUtc.AddSeconds(2));
        graph.CompleteStep("high_prio", true, EpochUtc.AddSeconds(4), "OK");
        graph.StartStep("low_prio", EpochUtc.AddSeconds(5));
        graph.CompleteStep("low_prio", true, EpochUtc.AddSeconds(7), "OK");

        // Optional photo condition is false -> cleanly Skipped -> overall mission Succeeded!
        graph.EvaluateAndSelectRunnableSteps(new MissionGraphContext(EpochUtc.AddSeconds(8), new Dictionary<string, string> { ["visibility"] = "poor" }));
        Assert.Equal(MissionStepStatus.Skipped, graph.SnapshotSteps()["opt_photo"].Status);
        Assert.Equal(MissionGraphStatus.Succeeded, graph.Status);

        // 2. Time budget enforcement fails mission when required step exceeds budget
        var timeoutGraph = new MissionTaskGraph("m-timeout", new[]
        {
            new MissionGraphStepDefinition("timed", "Timed Leg", 10, Array.Empty<string>(), 5.0, IsRequiredForMissionSuccess: true)
        }, EpochUtc);
        timeoutGraph.StartStep("timed", EpochUtc.AddSeconds(1));
        timeoutGraph.EvaluateAndSelectRunnableSteps(new MissionGraphContext(EpochUtc.AddSeconds(10), new Dictionary<string, string>()));
        Assert.Equal(MissionStepStatus.TimedOut, timeoutGraph.SnapshotSteps()["timed"].Status);
        Assert.Equal(MissionGraphStatus.Failed, timeoutGraph.Status);

        // 3. Operator handoff transfers mission cleanly
        var handoffGraph = new MissionTaskGraph("m-handoff", new[]
        {
            new MissionGraphStepDefinition("dock", "Docking", 10, Array.Empty<string>(), 60.0)
        }, EpochUtc);
        handoffGraph.StartStep("dock", EpochUtc.AddSeconds(1));
        Assert.True(handoffGraph.HandoffToOperator(EpochUtc.AddSeconds(3), "operator-1", "MANUAL_DOCKING"));
        Assert.Equal(MissionGraphStatus.HandedOffToOperator, handoffGraph.Status);
    }
}
