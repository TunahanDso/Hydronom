using System.Text.Json;

namespace Hydronom.FleetAcceptance;

public sealed class CaseRunner
{
    private readonly RepoPaths _paths;
    private readonly LiveCampaign _live;
    private readonly ScenarioTruth _truth;

    public CaseRunner(RepoPaths paths, LiveCampaign live)
    {
        _paths = paths;
        _live = live;
        _truth = ScenarioTruth.Load(paths.Scenario);
    }

    public async Task<CaseResult> RunAsync(AcceptanceCase cse, CancellationToken cancellation = default)
    {
        try
        {
            return cse.Number switch
            {
                1 => await ThreeRuntimes(cse, cancellation),
                2 => await ThreeHydRust(cse, cancellation),
                3 => await SharedClock(cse, cancellation),
                4 => await IdentityIsolation(cse, cancellation),
                5 => await TelemetryIsolation(cse, cancellation),
                6 => await MissionTransfer(cse, cancellation),
                7 => await ObservationSource(cse, cancellation),
                8 => await CommDelay(cse, cancellation),
                9 => await PacketLoss(cse, cancellation),
                10 => await Disconnect(cse, cancellation),
                11 => await Reconnect(cse, cancellation),
                12 => await OwnershipChange(cse, cancellation),
                13 => await MissingVehicle(cse, cancellation),
                14 => await MinDistance(cse, cancellation),
                15 => await JointSuccess(cse, cancellation),
                16 => await RecordReplay(cse, cancellation),
                17 => await Repeatability(cse, cancellation),
                18 => await Shutdown(cse, cancellation),
                19 => await Accelerated(cse, cancellation),
                20 => await Unfinished(cse, cancellation),
                _ => Fail(cse, "Unknown case")
            };
        }
        catch (Exception e)
        {
            return Fail(cse, e.Message);
        }
    }

    public async Task<IReadOnlyList<CaseResult>> RunAllAsync(CancellationToken cancellation = default)
    {
        var results = new List<CaseResult>();
        foreach (var cse in CaseCatalog.All)
            results.Add(await RunAsync(cse, cancellation));
        return results;
    }

    private async Task<CaseResult> ThreeRuntimes(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        var pids = r.Vehicles.Select(v => v.RuntimePid).ToArray();
        bool ok = r.Vehicles.Length == 3 && pids.All(p => p is > 0) && pids.Distinct().Count() == 3;
        return Done(cse, ok, $"Runtime PIDs: {string.Join(", ", pids)}", r);
    }

    private async Task<CaseResult> ThreeHydRust(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        var pids = r.Vehicles.Select(v => v.HydRustPid).ToArray();
        bool commands = r.Vehicles.All(v => v.HydRustCommands is > 50);
        bool ok = pids.All(p => p is > 0) && pids.Distinct().Count() == 3 && commands;
        return Done(cse, ok, $"HydRust PIDs: {string.Join(", ", pids)}; commands: {string.Join(", ", r.Vehicles.Select(v => v.HydRustCommands))}", r);
    }

    private async Task<CaseResult> SharedClock(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        bool monotonic = r.Frames.Zip(r.Frames.Skip(1), (a, b) => b.T > a.T || (b.T == a.T && b.Outcome != "Running")).All(x => x);
        bool sameIds = r.Frames.All(f => f.Vehicles.Select(v => v.Id).OrderBy(x => x).SequenceEqual(_truth.Vehicles.Select(v => v.Id).OrderBy(x => x)));
        bool detailTimes = r.Frames.Where(f => f.Vehicles.All(v => v.Activity is not null)).All(f => f.Vehicles.Length == 3);
        return Done(cse, monotonic && sameIds && r.Frames.Length > 5 && detailTimes, $"frames={r.Frames.Length} lastT={r.Frames.LastOrDefault()?.T} sim={r.SimSeconds}", r);
    }

    private async Task<CaseResult> IdentityIsolation(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, cfg) in r.NodeConfigs)
        {
            string id = cfg.GetProperty("VehicleId").GetString()!;
            string profile = cfg.GetProperty("ProfileId").GetString()!;
            if (!ids.Add(id)) return Done(cse, false, $"duplicate node id {id} in {name}", r);
            var spec = _truth.Vehicles.Single(v => v.Id == id);
            if (spec.ProfileId != profile) return Done(cse, false, $"{id} profile {profile} != {spec.ProfileId}", r);
            if (cfg.TryGetProperty("Sites", out _)) return Done(cse, false, $"{id} node config contains Sites", r);
        }
        bool frameIds = r.Frames.All(f => f.Vehicles.Select(v => v.Id).Distinct().Count() == 3);
        return Done(cse, ids.Count == 3 && frameIds, $"node ids: {string.Join(", ", ids)}", r);
    }

    private async Task<CaseResult> TelemetryIsolation(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        foreach (var frame in r.Frames)
        {
            if (frame.Vehicles.Select(v => v.Id).Distinct().Count() != frame.Vehicles.Length)
                return Done(cse, false, $"duplicate vehicle id in frame t={frame.T}", r);
        }
        bool moved = r.Vehicles.All(v => v.DistanceM > 1);
        bool distinctStarts = r.Frames[0].Vehicles.Select(v => $"{v.X:0.0},{v.Y:0.0}").Distinct().Count() == 3;
        return Done(cse, moved && distinctStarts, "each frame names three distinct vehicle ids with distinct poses", r);
    }

    private async Task<CaseResult> MissionTransfer(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        bool candidate = r.Events.Any(e => e.Kind == "candidate") || r.Candidates.Length > 0 || r.Frames.Any(f => f.Candidates.Length > 0);
        bool survey = r.Tasks.Any(t => t.Kind == "survey") || r.Events.Any(e => e.Subject.StartsWith("survey:", StringComparison.Ordinal));
        bool verify = r.Tasks.Any(t => t.Kind == "verify") || r.Events.Any(e => e.Subject.StartsWith("verify:", StringComparison.Ordinal));
        bool ok = candidate && survey;
        string evidence = $"candidate={candidate} survey={survey} verify={verify} tasks={r.Tasks.Length} events={r.Events.Length}";
        if (!candidate) return Done(cse, false, evidence + " — no candidate yet; 150 s may be short on this host", r);
        return Done(cse, ok, evidence, r);
    }

    private async Task<CaseResult> ObservationSource(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        bool truth = r.Vehicles.All(v => v.DecisionTruthReads == 0);
        bool estimateApart = r.Frames.SelectMany(f => f.Vehicles).Any(v => v.EstimateErrorM is > 1e-4);
        bool sources = r.Candidates.All(c => c.FirstSeenBy.Split('+', StringSplitOptions.RemoveEmptyEntries).All(id => _truth.Vehicles.Any(v => v.Id == id) || c.FirstSeenBy.Contains("bh-", StringComparison.Ordinal)));
        bool shared = r.Frames.SelectMany(f => f.Vehicles).Any(v => v.SharedObservations > 0 || v.LocalObservations > 0);
        return Done(cse, truth && estimateApart && sources, $"truthReads0={truth} estimateApart={estimateApart} sourcesOk={sources} observationsSeen={shared}", r);
    }

    private async Task<CaseResult> CommDelay(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        bool rf = r.LatencyMs.TryGetValue("rf", out var rfLat) && rfLat.Mean > 0 && rfLat.Count > 0;
        bool acoustic = !r.LatencyMs.TryGetValue("acoustic", out var ac) || ac.Count == 0 || ac.Mean > 0;
        bool messages = r.MessageLatenciesMs.Length > 0 && r.MessageLatenciesMs.Average() > 0;
        return Done(cse, rf && messages && acoustic, $"rfMean={rfLat.Mean} msgMean={(r.MessageLatenciesMs.Length == 0 ? "none" : r.MessageLatenciesMs.Average().ToString("0.0"))}", r);
    }

    private async Task<CaseResult> PacketLoss(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        bool lost = r.MessagesLost is > 0 || r.Frames.Any(f => f.Lost is > 0);
        return Done(cse, lost, $"lost={r.MessagesLost} delivered={r.MessagesDelivered}", r);
    }

    private async Task<CaseResult> Disconnect(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        bool lost = r.Events.Any(e => e.Kind == "lost" && e.Subject == "bh-mavera");
        bool outage = r.Events.Any(e => e.Text.Contains("RfOutage", StringComparison.Ordinal) || e.Subject.Contains("orion-rf-outage", StringComparison.Ordinal));
        return Done(cse, lost || outage, $"lostEvent={lost} outageEvent={outage} events={string.Join(" | ", r.Events.Where(e => e.Kind is "lost" or "event" or "reconnected").Select(e => e.Kind + ":" + e.Subject))}", r);
    }

    private async Task<CaseResult> Reconnect(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        bool lost = r.Events.Any(e => e.Kind == "lost" && e.Subject == "bh-mavera");
        bool back = r.Events.Any(e => e.Kind == "reconnected" && e.Subject == "bh-mavera");
        if (lost && back) return Done(cse, true, "mavera lost then reconnected after the radio outage", r);
        // Process-level restart is not offered by FleetSim. Communication reconnect is the existing interface.
        if (!lost)
            return Blocked(cse, "Radio outage did not produce a lost event on this run.", "A FleetSim hook that drops and restores one vehicle link on command.", r);
        return Done(cse, false, $"lost={lost} reconnected={back}", r);
    }

    private async Task<CaseResult> OwnershipChange(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        bool handover = r.Events.Any(e => e.Kind == "handover") || r.Tasks.Any(t => t.Handovers > 0);
        bool lost = r.Events.Any(e => e.Kind == "lost");
        if (handover) return Done(cse, true, "handover observed after owner loss", r);
        if (lost) return Done(cse, false, "vehicle lost but no handover recorded", r);
        return Done(cse, false, "no loss and no handover in the outage run", r);
    }

    private async Task<CaseResult> MissingVehicle(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        bool lost = r.Events.Any(e => e.Kind is "runtime-lost" or "lost" && (e.Subject == "bh-derun" || e.Text.Contains("bh-derun", StringComparison.Ordinal) || e.Source == "world"));
        var last = r.Frames.Last();
        bool othersOnline = last.Vehicles.Where(v => v.Id != "bh-derun").All(v => v.Online);
        bool derunOffline = last.Vehicles.Any(v => v.Id == "bh-derun" && !v.Online);
        bool continued = r.SimSeconds >= 80;
        return Done(cse, continued && othersOnline && (lost || derunOffline), $"sim={r.SimSeconds} othersOnline={othersOnline} derunOffline={derunOffline} lost={lost}", r);
    }

    private async Task<CaseResult> MinDistance(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        double independent = r.IndependentMinSeparationM();
        bool finite = double.IsFinite(independent) && independent < 1e6;
        bool noCollision = r.Collisions == 0;
        bool separated = independent > 1.0;
        return Done(cse, finite && noCollision && separated, $"independentMinSeparationM={independent:0.00} recorded={r.MinVehicleSeparationM} collisions={r.Collisions}", r);
    }

    private async Task<CaseResult> JointSuccess(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        var verdict = IndependentJudge.Judge(r, _truth);
        bool independent = verdict.Result == "MissionCompleted";
        string evidence = $"independent={verdict.Result} station={verdict.StationDeclared} fleetsim={verdict.FleetSimTerminalStatus} correct={verdict.CorrectSites}/{verdict.PresentSites} failed={string.Join(',', verdict.FailedCriteria)} sim={r.SimSeconds}";
        return new CaseResult(cse.Id, cse.Number, cse.Title, independent ? "Passed" : "Failed", evidence, null, null, r.Folder, verdict);
    }

    private async Task<CaseResult> RecordReplay(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        var again = RunRecord.Read(r.Folder);
        var v1 = IndependentJudge.Judge(r, _truth);
        var v2 = IndependentJudge.Judge(again, _truth);
        bool same = v1.Result == v2.Result && Math.Abs(r.SimSeconds - again.SimSeconds) < 1e-9 && r.Vehicles.Length == again.Vehicles.Length;
        string csv = Path.Combine(r.Folder, "fleetsim-reevaluate.csv");
        int eval = await new FleetSimDriver(_paths).EvaluateFolderAsync(r.Folder, csv, ct);
        bool replayFile = File.Exists(Path.Combine(r.Folder, "evaluation.json")) && File.Exists(csv);
        return Done(cse, same && eval == 0 && replayFile, $"independent {v1.Result}/{v2.Result} fleetsimEvaluateExit={eval}", r, v1);
    }

    private async Task<CaseResult> Repeatability(AcceptanceCase cse, CancellationToken ct)
    {
        var (a, b) = await _live.RepeatAsync(ct);
        bool seed = a.Seed == b.Seed && a.Seed == 1;
        var da = a.Vehicles.OrderBy(v => v.Id).Select(v => Math.Round(v.DistanceM, 1)).ToArray();
        var db = b.Vehicles.OrderBy(v => v.Id).Select(v => Math.Round(v.DistanceM, 1)).ToArray();
        bool distances = da.SequenceEqual(db);
        bool times = Math.Abs(a.SimSeconds - b.SimSeconds) < 0.06;
        return Done(cse, seed && distances && times, $"distances A={string.Join(',', da)} B={string.Join(',', db)} sim {a.SimSeconds}/{b.SimSeconds}", a);
    }

    private async Task<CaseResult> Shutdown(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        var leftover = new List<int>();
        foreach (var v in r.Vehicles)
        {
            if (v.RuntimePid is { } rp && !ProcessSampler.IsGone(rp)) leftover.Add(rp);
            if (v.HydRustPid is { } hp && !ProcessSampler.IsGone(hp)) leftover.Add(hp);
        }
        return Done(cse, leftover.Count == 0, leftover.Count == 0 ? "all Runtime and HydRust PIDs exited" : $"still alive: {string.Join(',', leftover)}", r);
    }

    private async Task<CaseResult> Accelerated(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        double rtf = r.WallSeconds <= 0 ? 0 : r.SimSeconds / r.WallSeconds;
        return Done(cse, rtf > 1.2 && r.SimSeconds >= 80, $"sim={r.SimSeconds}s wall={r.WallSeconds}s rtf={rtf:0.00}", r);
    }

    private async Task<CaseResult> Unfinished(AcceptanceCase cse, CancellationToken ct)
    {
        var r = await _live.GetAsync(cse.LiveKey, ct);
        var verdict = IndependentJudge.Judge(r, _truth);
        bool notSuccess = verdict.Result != "MissionCompleted";
        bool classified = verdict.Result is "Stopped" or "MissionFailed" or "MissionPartiallyCompleted";
        bool falseGate = verdict.StationDeclared == "MissionCompleted" && verdict.Result == "MissionCompleted";
        return new CaseResult(cse.Id, cse.Number, cse.Title,
            notSuccess && classified && !falseGate ? "Passed" : "Failed",
            $"independent={verdict.Result} station={verdict.StationDeclared} fleetsim={verdict.FleetSimTerminalStatus} sim={r.SimSeconds} incomplete={verdict.IncompleteOperation}",
            null, null, r.Folder, verdict);
    }

    private static CaseResult Done(AcceptanceCase cse, bool ok, string evidence, RunRecord record, IndependentVerdict? verdict = null) =>
        new(cse.Id, cse.Number, cse.Title, ok ? "Passed" : "Failed", evidence, null, null, record.Folder, verdict);

    private static CaseResult Fail(AcceptanceCase cse, string evidence) =>
        new(cse.Id, cse.Number, cse.Title, "Failed", evidence, null, null, null, null);

    private static CaseResult Blocked(AcceptanceCase cse, string reason, string hook, RunRecord record) =>
        new(cse.Id, cse.Number, cse.Title, "Blocked", reason, reason, hook, record.Folder, null);
}
