using System.Diagnostics;
using System.Text.Json;

namespace Hydronom.FleetAcceptance;

public sealed class EnduranceReport
{
    public required string Commit { get; init; }
    public required int Seed { get; init; }
    public required string DurationName { get; init; }
    public required int RequestedWallSeconds { get; init; }
    public required double WallSeconds { get; init; }
    public required object Configuration { get; init; }
    public required Metric[] Metrics { get; init; }
    public required string[] Missions { get; init; }
    public required bool Failed { get; init; }
    public required string? Failure { get; init; }
}

/// <summary>
/// Independent endurance measurement. Samples OS processes and FleetSim records.
/// Does not keep per-tick lists, does not treat cumulative allocation as memory, and does not count post-mission idle as active time.
/// </summary>
public sealed class EnduranceAgent
{
    private readonly RepoPaths _paths;
    private readonly FleetSimDriver _driver;

    public EnduranceAgent(RepoPaths paths)
    {
        _paths = paths;
        _driver = new FleetSimDriver(paths);
    }

    public async Task<EnduranceReport> RunAsync(string durationName, int wallSeconds, int seed, string outFolder, double missionStopAtS, CancellationToken cancellation = default)
    {
        Directory.CreateDirectory(outFolder);
        string commit = RepoPaths.GitHead(_paths.Root);
        var clock = new MissionClock();
        var step = new BoundedStats(5000);
        var ipc = new BoundedStats(5000);
        var rss = new BoundedStats(8192);
        var heap = new BoundedStats(8192);
        var cpu = new BoundedStats(400);
        var memory = new MemoryTrend();
        var sampler = new ProcessSampler();
        var missions = new List<string>();
        int completedTasks = 0;
        double simSeconds = 0;
        long telemetryLost = 0, telemetryDelivered = 0, queueDrops = 0;
        int maxProcesses = 0;
        int workerFaults = 0;
        int? lastGc = null;
        int gcDelta = 0;
        bool sawGc = false, sawQueue = false, sawLoss = false, sawIpc = false;
        string? failure = null;
        var wall = Stopwatch.StartNew();
        int missionIndex = 0;
        double lastFrameT = 0;
        FrameSample? lastFrame = null;

        try
        {
            while (wall.Elapsed.TotalSeconds < wallSeconds && !cancellation.IsCancellationRequested)
            {
                missionIndex++;
                string runId = $"endurance-{durationName}-m{missionIndex}";
                string folder = Path.Combine(outFolder, runId);
                Directory.CreateDirectory(folder);
                var launch = new FleetLaunch(runId, folder, seed, missionStopAtS, ["--skip-events", "*"], "orion-endurance", TimeSpan.FromSeconds(Math.Max(120, missionStopAtS * 2 + 60)));
                var runTask = _driver.RunAsync(launch, cancellation);
                lastFrameT = 0;
                lastFrame = null;
                lastGc = null;

                while (!runTask.IsCompleted)
                {
                    SampleOnce(folder, clock, step, ipc, rss, heap, cpu, memory, sampler, wall.Elapsed.TotalSeconds, ref lastFrameT, ref lastFrame, ref maxProcesses, ref lastGc, ref gcDelta, ref sawGc, ref sawQueue, ref sawLoss, ref sawIpc, ref telemetryLost, ref telemetryDelivered, ref queueDrops, ref workerFaults);
                    await Task.Delay(250, cancellation);
                }
                SampleOnce(folder, clock, step, ipc, rss, heap, cpu, memory, sampler, wall.Elapsed.TotalSeconds, ref lastFrameT, ref lastFrame, ref maxProcesses, ref lastGc, ref gcDelta, ref sawGc, ref sawQueue, ref sawLoss, ref sawIpc, ref telemetryLost, ref telemetryDelivered, ref queueDrops, ref workerFaults);

                var result = await runTask;
                missions.Add(runId);
                if (result.TimedOut || !File.Exists(Path.Combine(folder, "summary.json")))
                {
                    failure = $"mission {runId} failed: timeout={result.TimedOut} exit={result.ExitCode} {result.StdErr}";
                    break;
                }
                var record = RunRecord.Read(folder);
                simSeconds += record.SimSeconds;
                completedTasks += record.Tasks.Count(t => t.State == "Completed");
                if (record.MessagesLost is { } lost) { telemetryLost = lost; sawLoss = true; }
                if (record.MessagesDelivered is { } delivered) telemetryDelivered = delivered;
                if (record.QueueDrops is { } drops) { queueDrops = drops; sawQueue = true; }
                RunFolders.WriteProvenance(folder, commit, seed, runId, new { durationName, wallSeconds, missionStopAtS });
                // Keep the summary and provenance; drop bulky frames after metrics are taken so a 24 h loop does not fill the disk.
                TrimRaw(folder);
            }
        }
        catch (Exception e)
        {
            failure = e.Message;
        }

        wall.Stop();
        var metrics = BuildMetrics(clock, step, ipc, rss, heap, cpu, memory, simSeconds, wall.Elapsed.TotalSeconds, completedTasks, telemetryLost, telemetryDelivered, queueDrops, maxProcesses, workerFaults, gcDelta, sawGc, sawQueue, sawLoss, sawIpc);
        var report = new EnduranceReport
        {
            Commit = commit,
            Seed = seed,
            DurationName = durationName,
            RequestedWallSeconds = wallSeconds,
            WallSeconds = wall.Elapsed.TotalSeconds,
            Configuration = new { seed, missionStopAtS, twin = "Shadow", learning = "Fixed", skipEvents = true, samplePeriodMs = 250 },
            Metrics = metrics,
            Missions = [.. missions],
            Failed = failure is not null,
            Failure = failure
        };
        File.WriteAllText(Path.Combine(outFolder, "endurance.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return report;
    }

    private static void SampleOnce(
        string folder, MissionClock clock, BoundedStats step, BoundedStats ipc, BoundedStats rss, BoundedStats heap, BoundedStats cpu, MemoryTrend memory, ProcessSampler sampler,
        double wallSeconds, ref double lastFrameT, ref FrameSample? lastFrame, ref int maxProcesses, ref int? lastGc, ref int gcDelta, ref bool sawGc, ref bool sawQueue, ref bool sawLoss, ref bool sawIpc,
        ref long telemetryLost, ref long telemetryDelivered, ref long queueDrops, ref int workerFaults)
    {
        var pids = ProcessSampler.FindFleetProcesses();
        maxProcesses = Math.Max(maxProcesses, pids.Count);
        var snaps = sampler.Sample(pids);
        double rssMb = snaps.Where(s => s.Alive).Sum(s => s.RssMb);
        if (rssMb > 0) rss.Add(rssMb);
        if (sampler.CpuPercent(snaps, DateTime.UtcNow) is { } cpuPct) cpu.Add(cpuPct);

        string frames = Path.Combine(folder, "frames.jsonl");
        if (!File.Exists(frames)) return;
        FrameSample[] parsed;
        try { parsed = ReadNewFrames(frames, lastFrameT); }
        catch (IOException) { return; }
        catch (JsonException) { return; }

        foreach (var frame in parsed)
        {
            if (frame.T < lastFrameT) continue;
            if (frame.T == lastFrameT && lastFrame is not null) continue;
            if (lastFrame is { } prev)
            {
                double dt = frame.T - prev.T;
                var motion = prev.Vehicles.Select(v => new VehicleMotion(v.Id, v.Online, v.SpeedMps, v.TaskId)).ToArray();
                bool running = prev.Outcome is "Running" or "";
                clock.Observe(dt, running, motion);
            }
            lastFrame = frame;
            lastFrameT = frame.T;
            if (frame.RfLatencyMs is { } rf) { ipc.Add(rf); sawIpc = true; }
            if (frame.AcousticLatencyMs is { } ac and > 0) ipc.Add(ac);
            if (frame.Lost is { } lost) { telemetryLost = lost; sawLoss = true; }
            if (frame.Delivered is { } delivered) telemetryDelivered = delivered;
            if (frame.QueueDrops is { } drops) { queueDrops = drops; sawQueue = true; }
            foreach (var v in frame.Vehicles)
            {
                if (v.WorkingSetMb is { } ws) heap.Add(ws);
                if (v.GcCollections is { } gc)
                {
                    sawGc = true;
                    if (lastGc is { } before && gc >= before) gcDelta += gc - before;
                    lastGc = gc;
                }
            }
        }
        double? heapMb = heap.Count == 0 ? null : heap.Mean;
        if (rssMb >= 100) memory.Add(wallSeconds, heapMb, rssMb);
        if (parsed.Length >= 2) step.Add((parsed[^1].T - parsed[0].T) * 1000.0 / Math.Max(1, parsed.Length - 1));
    }

    private static FrameSample[] ReadNewFrames(string path, double afterT)
    {
        var lines = new List<string>();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            lines.Add(line);
        }
        if (lines.Count == 0) return [];
        // Parse only frames newer than the last observed simulation time. The parser does not retain the mission history.
        var parsed = ParseFrames(lines);
        return [.. parsed.Where(f => f.T > afterT)];
    }

    private static FrameSample[] ParseFrames(IEnumerable<string> lines)
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "orion-frame-parse");
        Directory.CreateDirectory(tmpDir);
        string frames = Path.Combine(tmpDir, "frames.jsonl");
        File.WriteAllLines(frames, lines);
        // Minimal summary so RunRecord.Read can parse frames; we only need Frames.
        File.WriteAllText(Path.Combine(tmpDir, "summary.json"), """
            {"RunId":"tail","Seed":1,"GitCommit":"tail","DigitalTwinMode":"Shadow","LearningMode":"Fixed","TerminalStatus":"Running","OperationOutcome":"Running","SimSeconds":0,"WallSeconds":0,"Vehicles":[],"Tasks":[],"Contacts":[],"Fleet":{"DuplicateOwnershipCount":0},"Communication":{"Lost":0,"Delivered":0,"QueueDrops":0,"LatencyMs":{}},"WorldEvents":[]}
            """);
        return RunRecord.Read(tmpDir).Frames;
    }

    private static Metric[] BuildMetrics(
        MissionClock clock, BoundedStats step, BoundedStats ipc, BoundedStats rss, BoundedStats heap, BoundedStats cpu, MemoryTrend memory,
        double simSeconds, double wallSeconds, int completedTasks, long lost, long delivered, long drops, int processes, int faults,
        int gcDelta, bool sawGc, bool sawQueue, bool sawLoss, bool sawIpc)
    {
        return
        [
            Metric.Measured("ActiveMissionTime", "s", clock.ActiveMissionS),
            Metric.Measured("IdleTime", "s", clock.IdleS),
            Metric.Measured("PostMissionIdleTime", "s", clock.PostMissionS),
            Metric.Measured("TaskCompletionCount", "count", completedTasks),
            Metric.Measured("SimulationTime", "s", simSeconds),
            Metric.Measured("WallTime", "s", wallSeconds),
            cpu.Count == 0 ? Metric.NotMeasured("CPU", "%", "no process CPU sample") : Metric.Measured("CPU", "%", cpu.Mean),
            rss.Count == 0 ? Metric.NotMeasured("RAM", "MiB", "no RSS sample") : Metric.Measured("RAM", "MiB", rss.Max),
            heap.Count == 0 ? Metric.NotMeasured("HeapWorkingSet", "MiB", "Runtime detail WorkingSetMb not present") : Metric.Measured("HeapWorkingSet", "MiB", heap.Max),
            sawGc ? Metric.Measured("GC", "collections", gcDelta) : Metric.NotMeasured("GC", "collections", "GcCollections missing from Runtime detail"),
            Metric.NotMeasured("CumulativeAllocatedBytes", "bytes", "cumulative allocation is not memory; not used as a RAM metric"),
            sawIpc ? Metric.Measured("IpcLatency", "ms", ipc.Percentile(0.95)) : Metric.NotMeasured("IpcLatency", "ms", "no link latency in frames"),
            Metric.NotMeasured("QueueDepth", "frames", "FleetSim records QueueDrops, not instantaneous queue depth"),
            sawQueue ? Metric.Measured("QueueDrops", "count", drops) : Metric.NotMeasured("QueueDrops", "count", "QueueDrops missing"),
            sawLoss ? Metric.Measured("TelemetryLoss", "count", lost) : Metric.NotMeasured("TelemetryLoss", "count", "loss counter missing"),
            delivered > 0 || sawLoss ? Metric.Measured("TelemetryDelivered", "count", delivered) : Metric.NotMeasured("TelemetryDelivered", "count", "delivered counter missing"),
            Metric.NotMeasured("RenderPerformance", "ms", "FleetSim run mode has no renderer; Studio was not started"),
            processes == 0 ? Metric.NotMeasured("ProcessCount", "count", "no fleet process observed") : Metric.Measured("ProcessCount", "count", processes),
            Metric.Measured("WorkerFaults", "count", faults),
            wallSeconds >= 180 && memory.RssSlopeMbPerHour is { } slope ? Metric.Measured("RssSlope", "MiB/h", slope) : Metric.NotMeasured("RssSlope", "MiB/h", "need a continuous window of at least 180 s; short looping pilots restart the fleet"),
            step.Count == 0 ? Metric.NotMeasured("FrameInterval", "ms", "no frames") : Metric.Measured("FrameInterval", "ms", step.Mean)
        ];
    }

    private static void TrimRaw(string folder)
    {
        foreach (string name in new[] { "frames.jsonl", "messages.jsonl", "scene.json" })
        {
            string path = Path.Combine(folder, name);
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
        }
    }
}
