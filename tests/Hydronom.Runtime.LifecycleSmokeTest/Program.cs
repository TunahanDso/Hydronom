using System.Net;
using Hydronom.AI.Cognition.Motion;
using Hydronom.Core.Cognition.Models;
using Hydronom.Core.Cognition.Motion;
using Hydronom.Runtime.Cognition;
using System.Net.Sockets;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Lifecycle;
using Hydronom.Runtime.Networking;
using System.Text;
using System.Text.Json;
using System.Diagnostics;
using Hydronom.Runtime.Control;
using Hydronom.Runtime.Tasks;
using Hydronom.Runtime.Planning;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Core.Control;
using Hydronom.Runtime.World.Runtime;
using Hydronom.Core.World.Models;
using Hydronom.Runtime.Scenarios.Runtime;
using Microsoft.Extensions.Configuration;
using System.Reflection;

await NormalShutdown();
await FailedCleanupStillReleasesOthers();
await CriticalServiceFailure();
await UnexpectedServiceExit();
await BindFailure();
await IdleConnectionShutdown(command: true);
await IdleConnectionShutdown(command: false);
await TcpFrameTransport();
await TcpSlowPeerIsolation();
HostActuatorNeutralization();
SimulationControlGate();
TaskAuthorityContracts();
await WorldAuthorityContracts();
await CommandAuthorityTransitions();
PerceptionValidationContracts();
await FrameIngressAndExpiry();
await CognitionContracts();

Console.WriteLine("PASS: Runtime lifetime, service failure and real loopback shutdown contracts.");

static async Task CognitionContracts()
{
    var session = Guid.NewGuid();
    var start = DateTime.UtcNow.AddSeconds(-5);
    MotionObservation Observe(int index, double seconds, long taskRevision = 0, long worldRevision = 0) =>
        new(new CognitiveContextStamp(session, "cognition-test", "test-profile", "map",
            CognitiveObservationDomain.SimulationTruth, index, taskRevision, worldRevision,
            start.AddSeconds(seconds), start.AddSeconds(seconds).AddMilliseconds(1)),
            new Vec3(seconds * seconds, 0, 0), new Vec3(2 * seconds, 0, 0));

    var horizon = TimeSpan.FromMilliseconds(500);
    var engine = new MotionComparisonEngine(horizon);
    MotionEvaluationPair? paired = null;
    MotionForecastPair? fitted = null;

    for (int i = 0; i <= 10; i++)
    {
        var observation = Observe(i + 1, i / 10.0);
        var step = engine.Advance(observation, observation.Context.ContextCapturedUtc);
        Check(step.Accepted, "Ordered simulation observation must be accepted.");
        if (step.NewForecast is { Adaptive: not null } forecast) fitted = forecast;
        if (step.Evaluation is { Adaptive: not null } evaluation) paired = evaluation;
    }
    Check(paired.HasValue && paired.Value.Adaptive.HasValue &&
        Math.Abs(paired.Value.Baseline.PositionErrorMeters - 0.25) < 1e-9 &&
        paired.Value.Adaptive.Value.PositionErrorMeters < 1e-9 &&
        paired.Value.Baseline.ReferenceKind == MotionReferenceKind.ExactCapture,
        "Matched constant-acceleration experiment: fitted predictor improves known analytical baseline.");
    Check(fitted.HasValue && fitted.Value.Adaptive.HasValue &&
        fitted.Value.Adaptive.Value.FitStateRevisions!.Count >= 3 &&
        fitted.Value.Adaptive.Value.FitStateRevisions![^1] == fitted.Value.Adaptive.Value.Origin.StateRevision,
        "Regression preserves exact bounded fit input revision identities.");

    var origin = Observe(1, 0);
    Check(MotionForecastModels.TryBaseline(origin, horizon, origin.Context.ContextCapturedUtc, out var forecast0),
        "Baseline forecast valid.");
    Check(MotionForecastEvaluator.TryEvaluate(forecast0, Observe(5, 0.4), Observe(7, 0.6),
        MotionForecastModels.MaximumWindowGap, out var interpolated) &&
        interpolated.ReferenceKind == MotionReferenceKind.InterpolatedBetweenCaptures,
        "Bracketing evaluation explicitly labels interpolated truth reference.");
    Check(!MotionForecastEvaluator.TryEvaluate(forecast0, Observe(3, 0.2), Observe(7, 0.6),
        MotionForecastModels.MaximumWindowGap, out _), "Large reference gap cannot be silently interpolated.");
    Check(!MotionForecastEvaluator.TryEvaluate(forecast0, Observe(5, 0.4), Observe(7, 0.6, taskRevision: 1),
        MotionForecastModels.MaximumWindowGap, out _), "Forecast evaluation rejects cross-task evidence.");
    Check(!forecast0.IsCurrentFor(Observe(2, 0.1, worldRevision: 1).Context, start.AddMilliseconds(110)),
        "World revision change invalidates prediction use.");
    Check(!forecast0.IsCurrentFor(Observe(6, 0.5).Context, start.AddMilliseconds(501)),
        "Expired prediction does not become current.");
    Check(!MotionForecastModels.TryAdaptive(new[] { Observe(1, 0), Observe(2, 0.1) }, horizon,
        start.AddMilliseconds(101), out _), "Insufficient history produces no fitted forecast.");
    Check(!MotionForecastModels.TryAdaptive(new[] { Observe(1, 0), Observe(2, 0.1), Observe(2, 0.1) }, horizon,
        start.AddMilliseconds(101), out _), "Duplicate time/revision cannot train a fit.");
    var malformed = origin with { VelocityMps = new Vec3(double.NaN, 0, 0) };
    Check(!MotionForecastModels.TryBaseline(malformed, horizon, start.AddMilliseconds(1), out _),
        "Non-finite observed motion is rejected, not repaired.");
    Check(!(MotionForecastModels.Adaptive with { Kind = CognitiveModelKind.TrainedArtifact }).IsValid,
        "Trained artifact identity cannot omit artifact, dataset and evaluation hashes.");
    var changed = Observe(12, 1.1, taskRevision: 1);
    var reset = engine.Advance(changed, changed.Context.ContextCapturedUtc);
    Check(reset.EpochChanged && reset.WindowCount == 1 && reset.NewForecast?.Adaptive is null,
        "Task change resets local fit rather than transferring history across epochs.");
    Check(!engine.Advance(Observe(11, 1.0), start.AddSeconds(1.2)).Accepted,
        "Regressing observation cannot update cognition.");

    // Actual host injection: no language model, no fake provider, no control-state mutation.
    await using var host = new RuntimeCognitionHost("cognition-injection");
    var owner = new SimulationControlState("cognition-injection", allowExternalPose: true);
    Check(!host.TryOffer(owner.Current, null, 0, 0, DateTime.UtcNow), "Uncommitted initial state rejected.");
    var externalTime = DateTime.UtcNow.AddMilliseconds(-5);
    Check(owner.TryCommitExternal(VehicleState.Zero, externalTime, DateTime.UtcNow, TimeSpan.FromSeconds(1)),
        "External pose fixture committed.");
    Check(!host.TryOffer(owner.Current, null, 0, 0, DateTime.UtcNow), "External pose does not enter truth-only cognition.");
    var actualState = VehicleState.Zero with { Position = new Vec3(2, 3, 0), LinearVelocity = new Vec3(1, 0, 0) };
    owner.CommitSynthetic(actualState, DateTime.UtcNow);
    var committed = owner.Current;
    Check(host.TryOffer(committed, "test-profile", 0, 0, DateTime.UtcNow), "Committed physics state offered to worker.");
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    while (host.Snapshot().Processed == 0 && !host.Snapshot().Failed)
        await Task.Delay(5, deadline.Token);
    var diagnostics = host.Snapshot();
    Check(!diagnostics.Failed && diagnostics.LastForecast is { } injected &&
        injected.Baseline.Origin.StateRevision == committed.Revision &&
        injected.Baseline.Origin.StateSampleUtc == committed.SampleUtc &&
        Math.Abs(injected.Baseline.PositionMeters.X - 2.5) < 1e-9 && owner.Current == committed,
        "Asynchronous worker predicts from actual committed state without modifying it.");
    await host.DisposeAsync();
    Check(host.Snapshot().Stopped && !host.TryOffer(committed, null, 0, 0, DateTime.UtcNow),
        "Worker shutdown rejects new work and is idempotent.");

    Console.WriteLine("PASS: cognition epoch isolation, bounded measured-time regression, matched forecast evaluation and non-authoritative Runtime injection.");
}

static void PerceptionValidationContracts()
{
    var owner = new SimulationControlState("perception-test", true);
    DateTime now = DateTime.UtcNow;
    long tick = Stopwatch.GetTimestamp();
    var external = new FusedFrame(now.AddMilliseconds(-100), Vec2.Zero, 0,
        new[] { new Obstacle(new Vec2(3, 4), 0.5) }, null);
    Check(!PerceptionValidation.TryEvidence(owner.Current, null, false, 300, now, tick, out _),
        "Uncommitted initial state cannot produce valid perception.");
    owner.CommitSynthetic(VehicleState.Zero, now);
    Check(PerceptionValidation.TryEvidence(owner.Current, null, false, 300, now, tick, out var world),
        "Known simulation world is valid without an external session.");
    Check(!PerceptionValidation.TryEvidence(owner.Current, null, true, 300, now, tick, out _),
        "An established external feed cannot expire into world-only clear space.");
    Check(PerceptionValidation.TryEvidence(owner.Current, external, true, 300, now, tick, out var mixed),
        "Valid external observation contributes original timing.");
    Check(!world.CanSupport(world with { TaskRevision = 2 }, now, tick), "Evidence cannot cross task revisions.");
    Check(!world.CanSupport(world with { WorldRevision = 2 }, now, tick), "Evidence cannot cross world revisions.");
    Check(!world.CanSupport(mixed, now, tick), "World-only analysis cannot authorize a mixed-source decision.");
    owner.CommitSynthetic(VehicleState.Zero, now.AddMilliseconds(250));
    var later = external with { TimestampUtc = now.AddMilliseconds(250) };
    Check(PerceptionValidation.TryEvidence(owner.Current, later, true, 300, now.AddMilliseconds(250), tick + Stopwatch.Frequency / 4, out var updated),
        "New mixed observation accepted.");
    Check(!mixed.CanSupport(updated, now.AddMilliseconds(250), tick + Stopwatch.Frequency / 4),
        "Fresh analysis publication cannot renew an expired external sample.");
    Check(!PerceptionValidation.ValidFrame(external with { Obstacles = new[] { new Obstacle(new Vec2(double.NaN, 1), 1) } }) &&
        !PerceptionValidation.ValidFrame(external with { Obstacles = new[] { new Obstacle(Vec2.Zero, -1) } }),
        "NaN geometry and negative radius are invalid.");
    Check(!PerceptionValidation.ValidAnalysis(new Insights(false, double.NaN, 0), AdvancedAnalysisReport.Empty, DecisionAdviceProfile.Neutral),
        "NaN clearance cannot authorize decision.");
    Check(!PerceptionValidation.ValidIntent(ControlIntent.Idle with { RiskLevel = double.NaN }) &&
        !PerceptionValidation.ValidIntent(ControlIntent.Idle with { DesiredDepthMeters = double.PositiveInfinity }),
        "Invalid intent rejected before controller.");
    var externalOwner = new SimulationControlState("external-perception-test", true);
    Check(externalOwner.TryCommitExternal(VehicleState.Zero, external.TimestampUtc, now, TimeSpan.FromMilliseconds(300)) &&
        !PerceptionValidation.TryEvidence(externalOwner.Current, external with { TimestampUtc = now }, true, 300, now, tick, out _) &&
        PerceptionValidation.TryEvidence(externalOwner.Current, external, true, 300, now, tick, out _),
        "An external pose must match the obstacle sample used by the same control observation.");
    Console.WriteLine("PASS: Perception evidence, provenance, expiry and raw decision validity.");
}

static async Task FrameIngressAndExpiry()
{
    // Pure parsing checks before exercising the actual TCP source cache.
    static bool Parse(string name, string json)
    {
        var method = typeof(TcpJsonServer).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(name);
        object?[] arguments = { json, null };
        return (bool)method.Invoke(null, arguments)!;
    }
    static string Frame(DateTime utc, double x) => JsonSerializer.Serialize(new
    {
        TimestampUtc = utc, Position = new { X = x, Y = 0 }, HeadingDeg = 0,
        Obstacles = Array.Empty<object>()
    });
    DateTime sample = DateTime.UtcNow.AddMilliseconds(-10);
    Check(Parse("TryDeserializeFrame", Frame(sample, 1)), "Explicit empty legacy observation is accepted.");
    Check(!Parse("TryDeserializeFrame", JsonSerializer.Serialize(new { TimestampUtc = sample, Position = new { X = 1 }, HeadingDeg = 0, Obstacles = Array.Empty<object>() })),
        "Missing planar coordinate is rejected.");
    Check(!Parse("TryDeserializeFrame", JsonSerializer.Serialize(new { TimestampUtc = sample, Position = new { X = 1, Y = 0 }, HeadingDeg = 0 })),
        "Missing obstacle collection is not clear space.");
    Check(!Parse("TryDeserializeFrame", JsonSerializer.Serialize(new { TimestampUtc = sample, Position = new { X = 1, Y = 0 }, HeadingDeg = 0,
        Obstacles = new[] { new { Position = new { X = 2, Y = 0 }, RadiusM = -1 } } })),
        "Malformed obstacle rejects the whole frame.");
    double seconds = new DateTimeOffset(sample).ToUnixTimeMilliseconds() / 1000.0;
    Check(Parse("TryTranslateFusedStateToFrame", JsonSerializer.Serialize(new { Type = "FusedState", T = seconds, Pose = new { X = 1, Y = 0, HeadingDeg = 0 }, Obstacles = Array.Empty<object>() })),
        "FusedState explicit empty observation accepted.");
    Check(!Parse("TryTranslateFusedStateToFrame", JsonSerializer.Serialize(new { Type = "FusedState", T = seconds, Pose = new { X = 1, Y = 0, HeadingDeg = 0 } })),
        "FusedState without perception observation rejected.");

    int port = ReserveLocalPort();
    await using var source = new TcpJsonFrameSource("127.0.0.1", port, TimeSpan.FromMilliseconds(2000));
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var running = source.StartAsync(timeout.Token);
    using var client = new TcpClient();
    await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
    using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true };

    // Test the actual Runtime builder, not only the validator.
    var builder = typeof(SimulationControlState).Assembly.GetType("Program")!
        .GetMethod("BuildRuntimeFrame", BindingFlags.NonPublic | BindingFlags.Static)!;
    var owner = new SimulationControlState("frame-boundary-test", false);
    var tasks = new RuntimeTaskAuthority(new AdvancedTaskManager());
    var world = new RuntimeWorldModel();
    RuntimePerceptionSnapshot Build()
    {
        owner.CommitSynthetic(VehicleState.Zero, DateTime.UtcNow);
        return (RuntimePerceptionSnapshot)builder.Invoke(null,
            new object?[] { source, owner.Current, tasks.Snapshot(), world.Capture(), false, false, false })!;
    }

    Check(Build().Evidence?.Source == PerceptionSource.SimulationWorld,
        "Runtime self-contained simulation begins with explicit world evidence.");
    sample = DateTime.UtcNow.AddMilliseconds(-20);
    await writer.WriteLineAsync(Frame(sample, 1).AsMemory(), timeout.Token);
    await Until(() => source.TryGetLatestFrame(out var frame) && frame?.Position.X == 1, timeout.Token);
    Check(Build().Evidence?.Source == PerceptionSource.SimulationWorldAndExternal, "Live TCP frame contributes mixed evidence.");
    await writer.WriteLineAsync(Frame(sample, 99).AsMemory(), timeout.Token);
    await writer.WriteLineAsync(Frame(sample.AddTicks(-1), 98).AsMemory(), timeout.Token);
    // Capability is processed by the same TCP reader, after the two ordering candidates.
    await writer.WriteLineAsync(JsonSerializer.Serialize(new { Type = "Capability", PreferExternalState = false }).AsMemory(), timeout.Token);
    await Until(() => !source.PreferExternal, timeout.Token);
    Check(source.TryGetLatestFrame(out var retained) && retained is { } current && current.Position.X == 1 && current.TimestampUtc == sample,
        "Duplicate and older external samples cannot replace current observation.");
    await Until(() => !source.TryGetLatestFrame(out _), timeout.Token);
    Check(source.HasEverReceivedFrame && !source.TryGetLatestExternal(out _),
        "Expired TCP sample cannot supply either frame or external pose.");
    Check(Build().Evidence is null, "Runtime builder cannot silently fall back after established external source expires.");
    var recoveredTime = DateTime.UtcNow.AddMilliseconds(-10);
    await writer.WriteLineAsync(Frame(recoveredTime, 2).AsMemory(), timeout.Token);
    await Until(() => source.TryGetLatestFrame(out var frame) && frame?.Position.X == 2, timeout.Token);
    Check(Build().Evidence?.Source == PerceptionSource.SimulationWorldAndExternal, "New valid observation restores mixed perception.");
    await source.StopAsync();
    await running;
    Console.WriteLine("PASS: Raw TCP observation rejection, source ordering and runtime degraded-perception boundary.");
}

static async Task WorldAuthorityContracts()
{
    static HydronomWorldObject Obstacle(string id, double x) => new()
    {
        Id = id, Kind = "obstacle", X = x, Radius = 0.5, IsBlocking = true,
        Tags = new Dictionary<string, string> { ["test"] = "original" }
    };
    var model = new RuntimeWorldModel();
    var old = Obstacle("old", 8);
    model.ReplaceAll(new[] { old });
    var captured = model.Capture();
    old.Tags["test"] = "caller mutation";
    captured.ActiveObjects.Single().Tags["test"] = "reader mutation";
    Check(model.Capture().ActiveObjects.Single().Tags["test"] == "original" &&
        captured.ActiveObjects.Single().Tags["test"] == "original",
        "World publication and captured readers own detached mutable tags.");
    model.ReplaceAll(new[] { Obstacle("old", 8) });
    Check(model.Capture().Revision == captured.Revision &&
        model.UpdatedUtc == captured.Diagnostics.UpdatedUtc,
        "Identical world publication preserves revision and original content update time.");

    var staging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    IEnumerable<HydronomWorldObject> NextWorld()
    {
        yield return Obstacle("new-a", 15);
        staging.SetResult();
        release.Task.Wait(TimeSpan.FromSeconds(5));
        yield return Obstacle("new-b", 25);
    }
    var replace = Task.Run(() => model.ReplaceAll(NextWorld()));
    try
    {
        await staging.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(model.Capture().Revision == captured.Revision && model.Count == 1,
            "Incomplete batch is not visible to readers.");
    }
    finally { release.TrySetResult(); }
    await replace.WaitAsync(TimeSpan.FromSeconds(5));
    var current = model.Capture();
    Check(current.Revision == captured.Revision + 1 &&
        current.Objects.Select(x => x.Id).OrderBy(x => x).SequenceEqual(new[] { "new-a", "new-b" }) &&
        current.Diagnostics.ObjectCount == 2 && captured.Diagnostics.ObjectCount == 1,
        "Atomic replacement removes absent objects and preserves prior capture.");
    bool rejected = false;
    try { model.UpsertMany(new[] { Obstacle("valid", 2), Obstacle("invalid", double.NaN) }); }
    catch (ArgumentException) { rejected = true; }
    Check(rejected && model.Capture().Revision == current.Revision && model.Count == 2,
        "Invalid batch is rejected without partial publication.");

    var configuration = new ConfigurationBuilder().Build();
    var tasks = new RuntimeTaskAuthority(new AdvancedTaskManager());
    tasks.SetTask(TaskDefinition.GoTo("target", new Vec3(30, 0, 0)));
    var task = tasks.Snapshot();
    var owner = new SimulationControlState("world-test", false);
    DateTime now = DateTime.UtcNow;
    long tick = Stopwatch.GetTimestamp();
    owner.CommitSynthetic(VehicleState.Zero, now);
    Check(PerceptionValidation.TryEvidence(owner.Current, null, false, 300, now, tick, out var observation,
        task.Revision, captured.Revision), "Captured world evidence accepted.");
    var host = new RuntimePlanningHost(configuration, tasks, model);
    var plan = host.Tick(VehicleState.Zero, now, task.Task, captured) with
    {
        TaskRevision = task.Revision,
        Evidence = new RuntimePlanEvidence(observation.StateRevision, observation.StateSource, now, tick)
    };
    var geometry = new RuntimeScenarioGeometryAuthority(configuration, model)
        .Update(VehicleState.Zero, new Vec3(30, 0, 0), 1, now, captured);
    Check(plan.WorldRevision == captured.Revision && plan.Context.WorldObjects.Single().Id == "old" &&
        plan.Context.Diagnostics?.ObjectCount == 1 && geometry.WorldRevision == captured.Revision &&
        geometry.NearestObstacleId == "old",
        "Planner, diagnostics and geometry consume the supplied capture, not the newer live store.");
    var cache = new RuntimePlanningCache();
    cache.Update(plan);
    Check(cache.SnapshotFor(observation, now, tick).WorldRevision == captured.Revision,
        "Matching world and pose evidence admits the plan.");
    Check(cache.SnapshotFor(observation with { WorldRevision = current.Revision }, now, tick).WorldRevision is null &&
        cache.SnapshotFor(observation, now.AddSeconds(1), tick + Stopwatch.Frequency).WorldRevision is null &&
        cache.SnapshotFor(observation with { StateRevision = 0 }, now, tick).WorldRevision is null,
        "World mismatch, stale pose and invalid observation cannot authorize cached planning.");
    model.Clear();
    var cleared = model.Capture();
    Check(cleared.Revision == current.Revision + 1 && model.Count == 0, "Clear revokes prior world.");
    model.Clear();
    Check(model.Capture().Revision == cleared.Revision, "Repeated clear is a no-op.");
    Console.WriteLine("PASS: Atomic world ownership, immutable capture, planner/geometry revision and expiry.");
}

static void TaskAuthorityContracts()
{
    var authority = new RuntimeTaskAuthority(new AdvancedTaskManager());
    var route = TaskDefinition.Route("route", new[] { new Vec3(10, 0, 0), new Vec3(20, 0, 0) });
    route.Tags["owner"] = "original";
    authority.SetTask(route);
    var first = authority.Snapshot();
    route.Waypoints[0] = Vec3.Zero;
    route.Tags["owner"] = "mutated";
    first.Task!.Waypoints.Clear();
    first.Task.Tags.Clear();
    var detached = authority.Snapshot();
    Check(detached.Task!.Target == new Vec3(10, 0, 0) &&
        detached.Task.Waypoints.Count == 2 && detached.Task.Tags["owner"] == "original",
        "Task authority detaches caller and reader collections.");
    Check(authority.TryUpdate(first.Revision, Insights.Clear, VehicleState.Zero, out var stable) &&
        stable.Revision == first.Revision, "Ordinary progress report does not replace task authority.");
    var plan = new RuntimePlanningCache();
    var planAt = DateTime.UtcNow;
    PerceptionEvidence EvidenceOf(long revision) => new(PerceptionSource.SimulationWorld, Hydronom.Core.State.Authority.VehicleStateSourceKind.CSharpEstimator, 1, planAt, null, 0, 1_000, revision, 0);
    string PlanFor(long revision) => plan.SnapshotFor(EvidenceOf(revision), planAt, 1_000).Summary;
    plan.Update(RuntimePlanningSnapshot.Empty with { TaskRevision = first.Revision, WorldRevision = 0, Evidence = new(1, Hydronom.Core.State.Authority.VehicleStateSourceKind.CSharpEstimator, planAt, 1_000), Summary = "FIRST" });
    Check(PlanFor(first.Revision) == "FIRST", "Plan bound to its task revision.");
    var atFirst = VehicleState.Zero with { Position = new Vec3(10, 0, 0) };
    // docs/autonomy/ARRIVAL_RULE.md: a point that the route goes on from counts at once, a point with a stop has an arrival phase first.
    // That phase keeps task and target, so it keeps the authority too: the vehicle may go on braking with the running command.
    Check(authority.TryUpdate(first.Revision, Insights.Clear, atFirst, out var next) &&
        next.Revision > first.Revision && next.Task?.Target == new Vec3(20, 0, 0),
        "Waypoint progression changes authority and projects the next target.");
    var stopping = new RuntimeTaskAuthority(new AdvancedTaskManager());
    stopping.SetTask(TaskDefinition.Route("stops", new[] { new Vec3(10, 0, 0), new Vec3(20, 0, 0) }, waitSecondsPerPoint: 0.05));
    var beforeStop = stopping.Snapshot();
    Check(stopping.TryUpdate(beforeStop.Revision, Insights.Clear, atFirst, out var arrived) &&
        arrived.Phase == TaskPhase.Arrived && arrived.Revision == beforeStop.Revision && arrived.Task?.Target == new Vec3(10, 0, 0),
        "Arrival phase comes before advancing and keeps the authority of the same target.");
    Thread.Sleep(100);
    Check(stopping.TryUpdate(arrived.Revision, Insights.Clear, atFirst, out var afterStop) &&
        afterStop.Revision > arrived.Revision && afterStop.Task?.Target == new Vec3(20, 0, 0),
        "The route goes on after the stop.");
    Check(PlanFor(next.Revision) == "PLAN_EVIDENCE_UNAVAILABLE",
        "Previous waypoint plan cannot authorize new waypoint.");
    Check(!authority.TryUpdate(first.Revision, Insights.Clear, VehicleState.Zero, out _),
        "Old analysis cannot update a replacement task.");
    authority.SetTask(TaskDefinition.GoTo("same", new Vec3(20, 0, 0)));
    var replacement = authority.Snapshot();
    authority.SetTask(TaskDefinition.GoTo("same", new Vec3(20, 0, 0)));
    Check(authority.Snapshot().Revision > replacement.Revision, "Identical explicit replacement revokes old authority.");
    authority.ClearTask();
    Check(!authority.Snapshot().HasActiveTask && authority.CurrentTask is null, "Clear revokes active task.");
    Console.WriteLine("PASS: Runtime task ownership, revision and waypoint projection.");
}

static void SimulationControlGate()
{
    using var manager = new ActuatorManager();
    var limiter = new SafetyLimiter(100, 100);
    var gate = new SimulationActuationGate(limiter, manager, 1500, 1000);
    var owner = new SimulationControlState("gate-test", false);
    var now = DateTime.UtcNow;
    owner.CommitSynthetic(VehicleState.Zero, now);
    long tick = Stopwatch.GetTimestamp();
    var authority = new ControlAuthoritySnapshot(1, true, false, false, tick, tick, CommandServer.ManualDriveState.Zero);
    var command = new DecisionCommand(10, 0);
    var candidate = new AutomaticControlCandidate(command, 1, tick, tick);
    SimulationActuationResult Run(ControlAuthoritySnapshot a, AutomaticControlCandidate? c,
        bool due = true, long? clock = null, double dt = 0.1, DecisionCommand? manual = null) =>
        gate.Tick(a, owner.Current, c, manual ?? command, clock ?? tick, now, dt, due);

    void Neutral(SimulationActuationResult result, string reason)
    {
        Check(result.Reason == reason && result.LimitReport.Output.IsZero &&
            result.WrenchState.LinearForce == Vec3.Zero && result.WrenchState.AngularTorque == Vec3.Zero &&
            manager.Thrusters.All(t => t.Current == 0), $"Immediate host neutral: {reason}");
    }

    var active = Run(authority, candidate);
    Check(active.Reason == "ACTUATOR_COMMAND_APPLIED" && !active.LimitReport.Output.IsZero &&
        active.WrenchState.LinearForce != Vec3.Zero, "Valid auto command creates nonzero host wrench.");
    var bound = candidate with { TaskRevision = 10 };
    Check(gate.Tick(authority, owner.Current, bound, command, tick, now, 0.1, true, 10).Reason ==
        "ACTUATOR_COMMAND_APPLIED", "Matching task revision applies.");
    Neutral(gate.Tick(authority, owner.Current, bound, command, tick, now, 0.1, false, 11),
        "AUTO_OUTPUT_UNAVAILABLE");
    Check(gate.Tick(authority, owner.Current, bound, command, tick, now, 0.1, true, 10).Reason ==
        "ACTUATOR_COMMAND_APPLIED", "Reapply authorized task.");
    Neutral(gate.Tick(authority, owner.Current, bound with { TaskRevision = 11 }, command, tick, now, 0.1, false, 11),
        "AWAITING_AUTHORIZED_ACTUATOR_TICK");
    var worldBound = bound with { WorldRevision = 4 };
    Check(gate.Tick(authority, owner.Current, worldBound, command, tick, now, 0.1, true, 10, 4).Reason ==
        "ACTUATOR_COMMAND_APPLIED", "Matching world revision applies.");
    Neutral(gate.Tick(authority, owner.Current, worldBound, command, tick, now, 0.1, false, 10, 5),
        "AUTO_OUTPUT_UNAVAILABLE");
    Check(gate.Tick(authority, owner.Current, worldBound, command, tick, now, 0.1, true, 10, 4).Reason ==
        "ACTUATOR_COMMAND_APPLIED", "Reapply world-bound output.");
    Neutral(gate.Tick(authority, owner.Current, worldBound with { WorldRevision = 5 }, command, tick, now, 0.1, false, 10, 5),
        "AWAITING_AUTHORIZED_ACTUATOR_TICK");
    manager.OutputSlewRatePerSec = 0.001;
    Neutral(Run(authority with { EmergencyStop = true, Armed = false, Epoch = 2 }, candidate, due: false), "ESTOP");
    Neutral(Run(authority with { Epoch = 3 }, candidate), "AUTO_OUTPUT_UNAVAILABLE");
    var newAuto = candidate with { Epoch = 3 };
    Neutral(Run(authority with { Epoch = 3 }, newAuto, due: false), "AWAITING_AUTHORIZED_ACTUATOR_TICK");
    Neutral(Run(authority with { Epoch = 3 }, newAuto with { IntentTick = tick - Stopwatch.Frequency }), "AUTO_OUTPUT_UNAVAILABLE");
    Neutral(Run(authority with { Epoch = 3 }, newAuto with { OutputTick = tick + 1 }), "AUTO_OUTPUT_UNAVAILABLE");
    Neutral(Run(authority with { Epoch = 3 }, newAuto with { Command = command with { Fz = double.NaN } }), "INVALID_WRENCH");
    Neutral(Run(authority, candidate, dt: 0.4), "INVALID_CONTROL_DT");
    var manualAuthority = authority with { ManualMode = true, Epoch = 4 };
    Neutral(Run(manualAuthority with { ManualTick = 0 }, null), "MANUAL_LEASE_EXPIRED");
    Neutral(Run(manualAuthority with { HeartbeatTick = tick + 1 }, null), "MANUAL_LEASE_EXPIRED");
    Neutral(Run(manualAuthority, null, manual: DecisionCommand.Zero), "ZERO_WRENCH");
    Neutral(Run(authority with { Armed = false }, candidate), "DISARMED");
    var staleState = owner.Current with { SampleUtc = now.AddSeconds(-1) };
    Neutral(gate.Tick(authority, staleState, candidate, command, tick, now, 0.1, true), "CONTROL_STATE_UNAVAILABLE");
    Console.WriteLine("PASS: Simulation actuation authority, leases, immediate neutral and stale-cache isolation.");
}

static async Task CommandAuthorityTransitions()
{
    int port = ReserveLocalPort();
    var tasks = new RuntimeTaskAuthority(new AdvancedTaskManager());
    const string vehicleId = "lifecycle-smoke";
    string commandKey = CommandServerAuthenticatedEnvelope.CreateEphemeralTestKey();
    byte[] commandKeyBytes = CommandServerAuthenticatedEnvelope.ResolveKeyBytes(commandKey);
    var server = new CommandServer(
        "127.0.0.1",
        port,
        tasks,
        options: new CommandServerOptions
        {
            RequireAuthenticatedCommands = true,
            AllowUnsafeLegacyDevProtocol = false,
            ExpectedVehicleId = vehicleId,
            SharedHmacKey = commandKeyBytes
        });
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    using var shutdown = new CancellationTokenSource();
    var running = server.StartAsync(shutdown.Token);
    try
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        Check(await reader.ReadLineAsync(timeout.Token) is not null, "Command greeting.");
        async Task<bool> Send(object payload, string role = "Operator")
        {
            string json = JsonSerializer.Serialize(payload);
            string signed = CommandServerAuthenticatedEnvelope.SignJson(json, vehicleId, commandKeyBytes, role: role);
            await writer.WriteLineAsync(signed.AsMemory(), timeout.Token);
            string? line = await reader.ReadLineAsync(timeout.Token);
            using var response = JsonDocument.Parse(line ?? throw new IOException("Missing command ACK."));
            return response.RootElement.GetProperty("ok").GetBoolean();
        }
        // Unauthenticated legacy command must be rejected on the production path.
        await writer.WriteLineAsync(JsonSerializer.Serialize(new { Type = "Ping" }).AsMemory(), timeout.Token);
        using (var rejected = JsonDocument.Parse(await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("Missing unauthenticated ACK.")))
            Check(!rejected.RootElement.GetProperty("ok").GetBoolean(), "Unauthenticated command rejected.");
        Check(await Send(new { Type = "Arm" }), "Arm accepted from disarmed state.");
        var armed = server.GetControlAuthority();
        Check(armed.Armed && armed.HeartbeatTick == 0, "Startup does not invent a manual heartbeat.");
        Check(!await Send(new { Type = "GoToPoint", Target = new { X = 4.0 } }), "Incomplete target rejected.");
        Check(await Send(new { Type = "GoToPoint", Target = new { X = 4.0, Y = 2.0 } }), "Valid task accepted.");
        long revision = tasks.Snapshot().Revision;
        Check(await Send(new { Type = "GoToPoint", Target = new { X = 4.0, Y = 2.0 } }) &&
            tasks.Snapshot().Revision > revision, "Repeated task advances revision.");
        Check(await Send(new { Type = "Heartbeat" }), "Heartbeat accepted.");
        Check(await Send(new { Type = "ManualDrive", Manual = new { Surge = 0.5 } }), "Manual drive accepted.");
        var manual = server.GetControlAuthority();
        Check(manual.ManualMode && manual.Epoch > armed.Epoch && manual.ManualTick > 0 &&
            manual.HeartbeatTick > 0 && manual.ManualDrive.Surge == 0.5, "Coherent manual authority snapshot.");
        Check(await Send(new { Type = "EmergencyStop" }), "EStop accepted.");
        var stopped = server.GetControlAuthority();
        Check(stopped.EmergencyStop && !stopped.Armed && stopped.ManualTick == 0 && stopped.Epoch > manual.Epoch,
            "EStop revokes cached authority and manual lease.");
        Check(tasks.CurrentTask is null, "EStop atomically revokes task.");
        Check(!await Send(new { Type = "GoToPoint", Target = new { X = 4.0, Y = 2.0 } }), "EStop rejects mission replacement.");
        Check(!await Send(new { Type = "Arm" }), "Arm cannot implicitly clear EStop.");
        Check(await Send(new { Type = "ClearEmergencyStop" }, role: "SafetyOfficer"), "Explicit EStop clear accepted.");
        Check(!server.GetControlAuthority().Armed, "Clearing EStop alone does not arm.");
        Check(await Send(new { Type = "Arm" }) && server.GetControlAuthority().Epoch > stopped.Epoch, "Rearm creates new epoch.");
        Check(await Send(new { Type = "SetManualMode", Enabled = true }), "Manual mode accepted.");
        Check(server.GetControlAuthority().ManualTick == 0, "Mode selection does not restore old drive lease.");
    }
    finally
    {
        shutdown.Cancel();
        await running.WaitAsync(TimeSpan.FromSeconds(5));
    }
}

static async Task NormalShutdown()
{
    var released = new List<string>();
    var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var lifetime = new RuntimeLifetime();
    lifetime.RegisterCleanup("first", () => { released.Add("first"); return ValueTask.CompletedTask; });
    lifetime.RegisterCleanup("second", () => { released.Add("second"); return ValueTask.CompletedTask; });
    lifetime.StartCritical("worker", async token =>
    {
        try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
        finally { stopped.SetResult(); }
    });
    lifetime.RequestStop();
    await lifetime.StopAsync();
    await lifetime.StopAsync();
    Check(stopped.Task.IsCompletedSuccessfully, "Critical worker was awaited.");
    Check(released.SequenceEqual(new[] { "second", "first" }), "Resources release once in reverse order.");
    Check(!lifetime.HasFailures, "Ordinary cancellation does not fail the host.");
}

static async Task FailedCleanupStillReleasesOthers()
{
    bool released = false;
    await using var lifetime = new RuntimeLifetime();
    lifetime.RegisterCleanup("remaining", () => { released = true; return ValueTask.CompletedTask; });
    lifetime.RegisterCleanup("faulty", () => ValueTask.FromException(new IOException("Injected cleanup error")));
    await lifetime.StopAsync();
    Check(released, "A failing cleanup cannot skip later resource releases.");
    Check(lifetime.HasFailures && lifetime.Failures.Any(x => x.Contains("faulty")), "Cleanup failure remains visible.");
}

static async Task CriticalServiceFailure()
{
    var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var lifetime = new RuntimeLifetime();
    lifetime.StartCritical("critical", _ => completion.Task);
    completion.SetException(new IOException("Injected service fault"));
    await WaitCancellation(lifetime.Token);
    await lifetime.StopAsync();
    Check(lifetime.HasFailures && lifetime.Failures.Any(x => x.Contains("critical")), "Service fault cancels host and remains visible.");
}

static async Task UnexpectedServiceExit()
{
    await using var lifetime = new RuntimeLifetime();
    try
    {
        lifetime.StartCritical("premature", _ => Task.CompletedTask);
        throw new InvalidOperationException("Unexpected startup success.");
    }
    catch (OperationCanceledException) when (lifetime.Token.IsCancellationRequested) { }
    await lifetime.StopAsync();
    Check(lifetime.HasFailures, "Unexpected service exit blocks startup.");
}

static async Task BindFailure()
{
    var occupied = new TcpListener(IPAddress.Loopback, 0);
    occupied.Start();
    try
    {
        int port = ((IPEndPoint)occupied.LocalEndpoint).Port;
        foreach (bool command in new[] { true, false })
        {
            bool released = false;
            await using var lifetime = new RuntimeLifetime();
            lifetime.RegisterCleanup("already allocated", () => { released = true; return ValueTask.CompletedTask; });
            try
            {
                if (command)
                {
                    var server = new CommandServer("127.0.0.1", port, new SimpleTaskManager());
                    lifetime.StartCritical("occupied command", server.StartAsync);
                }
                else
                {
                    var server = new TcpJsonServer("127.0.0.1", port);
                    lifetime.StartCritical("occupied frame", server.StartAsync);
                }
                throw new InvalidOperationException("A busy local port must not report startup success.");
            }
            catch (OperationCanceledException) when (lifetime.Token.IsCancellationRequested) { }
            await lifetime.StopAsync();
            Check(lifetime.HasFailures && released, "Real port bind failure cancels startup and releases earlier resources.");
        }
    }
    finally { occupied.Stop(); }
}

static async Task IdleConnectionShutdown(bool command)
{
    var reserved = new TcpListener(IPAddress.Loopback, 0);
    reserved.Start();
    int port = ((IPEndPoint)reserved.LocalEndpoint).Port;
    reserved.Stop();

    await using var lifetime = new RuntimeLifetime();
    if (command)
    {
        var server = new CommandServer("127.0.0.1", port, new SimpleTaskManager());
        lifetime.StartCritical("command", server.StartAsync);
    }
    else
    {
        var server = new TcpJsonServer("127.0.0.1", port, logRawFrames: false);
        lifetime.StartCritical("frames", server.StartAsync);
    }
    using var client = new TcpClient();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
    using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
    string? greeting = await reader.ReadLineAsync(timeout.Token);
    Check(!string.IsNullOrWhiteSpace(greeting), "Real local connection reaches the server handler.");

    lifetime.RequestStop();
    await lifetime.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    Check(!lifetime.HasFailures, "Idle client does not prevent a clean service shutdown.");
    using var readTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    try
    {
        string? after = await reader.ReadLineAsync(readTimeout.Token);
        Check(after is null, "Idle client connection closed after shutdown.");
    }
    catch (IOException) { /* Connection reset also means the server closed the socket. */ }
}


static async Task TcpFrameTransport()
{
    int port = ReserveLocalPort();
    var limits = new TcpJsonTransportLimits(MaxPeers: 2, MaxFrameBytes: 1024,
        MaxPendingFrames: 16, MaxPendingBytes: 4096);
    var server = new TcpJsonServer("127.0.0.1", port, logRawFrames: false, transportLimits: limits);
    await using var lifetime = new RuntimeLifetime();
    lifetime.StartCritical("bounded frame listener", server.StartAsync);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var token = timeout.Token;
    using var first = new TcpClient();
    using var second = new TcpClient();
    await first.ConnectAsync(IPAddress.Loopback, port, token);
    await second.ConnectAsync(IPAddress.Loopback, port, token);
    using var firstReader = new StreamReader(first.GetStream(), Encoding.UTF8, leaveOpen: true);
    using var secondReader = new StreamReader(second.GetStream(), Encoding.UTF8, leaveOpen: true);
    Check((await firstReader.ReadLineAsync(token))?.Contains("StreamSubscribe") == true &&
          (await secondReader.ReadLineAsync(token))?.Contains("StreamSubscribe") == true,
        "Each peer receives the greeting before broadcast frames.");

    for (int i = 0; i < 4; i++)
        await server.BroadcastAsync($"{{\"sequence\":{i}}}\r\n");
    for (int i = 0; i < 4; i++)
    {
        string expected = $"{{\"sequence\":{i}}}";
        Check(await firstReader.ReadLineAsync(token) == expected &&
              await secondReader.ReadLineAsync(token) == expected,
            "Each peer receives frames in FIFO order without extra line endings.");
    }

    // Split the UTF-8 sequence across writes and combine two lines in the same write.
    string incoming = "{\"probe\":\"ç\"}";
    byte[] message = Encoding.UTF8.GetBytes(incoming + "\r\n{\"probe\":2}\n");
    int split = Array.IndexOf(message, (byte)0xc3) + 1;
    await first.GetStream().WriteAsync(message.AsMemory(0, split), token);
    await first.GetStream().WriteAsync(message.AsMemory(split), token);
    Check(await secondReader.ReadLineAsync(token) == incoming &&
          await secondReader.ReadLineAsync(token) == "{\"probe\":2}",
        "Fragmented UTF-8 and coalesced NDJSON lines mirror correctly.");
    const string marker = "{\"marker\":true}";
    await server.BroadcastAsync(marker);
    Check(await firstReader.ReadLineAsync(token) == marker &&
          await secondReader.ReadLineAsync(token) == marker, "Sender does not receive its own mirrored lines.");

    using var excess = new TcpClient();
    await excess.ConnectAsync(IPAddress.Loopback, port, token);
    await Until(() => server.TransportSnapshot.RejectedConnections == 1, token);
    Check(server.TransportSnapshot.RegisteredPeers == 2, "Peer admission limit rejects extra sessions.");
    await ExpectClosed(excess, token);

    // Exact wire limit: 1023 ASCII bytes plus LF. Multibyte oversize must be rejected.
    string exact = "\"" + new string('a', 1021) + "\"";
    await server.BroadcastAsync(exact);
    Check(await firstReader.ReadLineAsync(token) == exact && await secondReader.ReadLineAsync(token) == exact,
        "Exactly MaxFrameBytes including LF is accepted.");
    foreach (string invalid in new[] { "\"" + new string('ç', 512) + "\"", "{}\n{}" })
    {
        try
        {
            await server.BroadcastAsync(invalid);
            throw new InvalidOperationException("Invalid outgoing frame was accepted.");
        }
        catch (ArgumentException) { }
    }
    Check(server.TransportSnapshot.RejectedOutboundFrames == 2, "Oversize and multiline outgoing frames are rejected.");

    // No terminating LF is needed to trigger the inbound limit.
    await first.GetStream().WriteAsync(Encoding.UTF8.GetBytes(new string('a', 1024)), token);
    await Until(() => server.TransportSnapshot.InvalidInboundDisconnects == 1 &&
                      server.TransportSnapshot.RegisteredPeers == 1, token);
    await ExpectClosed(first, token);
    await server.BroadcastAsync(marker);
    Check(await secondReader.ReadLineAsync(token) == marker, "An oversized ingress peer cannot poison another connection.");

    // Invalid UTF-8 disconnects rather than inserting replacement characters.
    await second.GetStream().WriteAsync(new byte[] { 0xff, 0x0a }, token);
    await Until(() => server.TransportSnapshot.InvalidInboundDisconnects == 2, token);
    await ExpectClosed(second, token);
    lifetime.RequestStop();
    await lifetime.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    Check(!lifetime.HasFailures && server.TransportSnapshot.RegisteredPeers == 0,
        "Bounded transport closes and joins all sessions.");
}

static async Task TcpSlowPeerIsolation()
{
    int port = ReserveLocalPort();
    var limits = new TcpJsonTransportLimits(MaxPeers: 2, MaxFrameBytes: 65536,
        MaxPendingFrames: 2, MaxPendingBytes: 65536, WriteTimeoutMs: 2000);
    var server = new TcpJsonServer("127.0.0.1", port, logRawFrames: false,
        sendDefaultSubscribe: false, transportLimits: limits);
    await using var lifetime = new RuntimeLifetime();
    lifetime.StartCritical("slow frame listener", server.StartAsync);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var token = timeout.Token;
    using var slow = new TcpClient { ReceiveBufferSize = 1024 };
    await slow.ConnectAsync(IPAddress.Loopback, port, token);
    await Until(() => server.TransportSnapshot.RegisteredPeers == 1, token);

    string payload = "\"" + new string('x', 60000) + "\"";
    for (int i = 0; i < 512 && server.TransportSnapshot.OverflowDisconnects == 0; i++)
        await server.BroadcastAsync(payload);
    await Until(() => server.TransportSnapshot.OverflowDisconnects == 1 &&
                      server.TransportSnapshot.RegisteredPeers == 0, token);
    Check(server.TransportSnapshot.OverflowDisconnects == 1,
        "A non-reading peer exceeds the byte budget and is disconnected, not queued indefinitely.");

    using var healthy = new TcpClient();
    await healthy.ConnectAsync(IPAddress.Loopback, port, token);
    await Until(() => server.TransportSnapshot.RegisteredPeers == 1, token);
    using var reader = new StreamReader(healthy.GetStream(), Encoding.UTF8);
    await server.BroadcastAsync("{\"healthy\":true}");
    Check(await reader.ReadLineAsync(token) == "{\"healthy\":true}", "Listener accepts a healthy peer after overload.");
    lifetime.RequestStop();
    await lifetime.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    Check(!lifetime.HasFailures && server.TransportSnapshot.RegisteredPeers == 0,
        "Overflow and active peer shutdown leave no owned sessions.");
}

static int ReserveLocalPort()
{
    var reserved = new TcpListener(IPAddress.Loopback, 0);
    reserved.Start();
    try { return ((IPEndPoint)reserved.LocalEndpoint).Port; }
    finally { reserved.Stop(); }
}

static async Task Until(Func<bool> condition, CancellationToken token)
{
    while (!condition()) await Task.Delay(10, token);
}

static async Task ExpectClosed(TcpClient client, CancellationToken token)
{
    try
    {
        byte[] buffer = new byte[1];
        Check(await client.GetStream().ReadAsync(buffer.AsMemory(), token) == 0, "TCP peer was closed.");
    }
    catch (IOException) { /* Reset is also a closed connection. */ }
}

static void HostActuatorNeutralization()
{
    using var manager = new ActuatorManager();
    manager.OutputSlewRatePerSec = 0;
    manager.Apply(new DecisionCommand(fx: 15, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0));
    Check(manager.Thrusters.Any(x => Math.Abs(x.Current) > 1e-6), "Host allocation test has nonzero output before shutdown.");
    manager.Dispose();
    Check(manager.Thrusters.All(x => x.Current == 0), "Host allocation is neutralized synchronously.");
    Check(manager.LastAllocationReport.Reason == "SHUTDOWN", "Shutdown allocation is explicitly labeled.");
}

static async Task WaitCancellation(CancellationToken token)
{
    try { await Task.Delay(TimeSpan.FromSeconds(5), token); }
    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    Check(token.IsCancellationRequested, "Critical failure cancelled the lifetime.");
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    Console.WriteLine($"PASS: {message}");
}
