using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Simulation;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>Studio starts the production <c>--sil-session</c> with a real, separate hydrust-host process.</summary>
[Collection("RuntimeAutonomyHost")]
public sealed class StudioIntegratedSessionTests : IDisposable
{
    private static readonly string Repo = FindRepo();
    private static readonly string Runtime = Path.Combine(Repo, "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
    private readonly string _home = Directory.CreateTempSubdirectory("hydronom-integrated-").FullName;

    public void Dispose() => Directory.Delete(_home, true);

    private static string FindRepo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Hydronom.sln"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("Repository root");
    }

    private static string Host()
    {
        if (IntegratedSilRequest.LocateHost(Runtime) is { } built) return built;
        using var cargo = Process.Start(new ProcessStartInfo("cargo", "build --release --locked -p hydrust-host") { WorkingDirectory = Path.Combine(Repo, "hydrust"), UseShellExecute = false })!;
        Assert.True(cargo.WaitForExit(240_000) && cargo.ExitCode == 0, "hydrust-host could not be built");
        return IntegratedSilRequest.LocateHost(Runtime)!;
    }

    private SimulationSessionManager Manager(string? host = null, TimeSpan? silence = null)
    {
        host ??= Host();
        return new((r, folder) => new IntegratedSilSession(Runtime, host, r.Mission, r.VehicleId!, folder!, r.MaxSimulatedSeconds, silence));
    }

    private SessionRequest Mission(double x = 12, double limit = 90, int seed = 1337) =>
        new(new SilMissionV2(2, "hydronom_usv_mavera_2026", 200, -30, 30, [new(SilLegKindV2.Waypoint, x, 1, 0)], Seed: seed), 0.6)
        {
            Mode = SimulationMode.HydRustIntegratedSil, MaxSimulatedSeconds = limit, VehicleId = "mavera-1", ScenarioName = "test", RecordingRoot = _home
        };

    private static async Task Until(Func<bool> done, double seconds = 60)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.Elapsed.TotalSeconds < seconds) await Task.Delay(10);
        Assert.True(done(), "Condition was not reached");
    }

    private static bool Alive(int? pid)
    {
        try { using var p = Process.GetProcessById(pid!.Value); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    [Fact]
    public async Task Sessions_RunSideBySide_ProveSeparation_AndReplayFromTheRuntimeTrace()
    {
        await using var manager = Manager();
        var states = new List<SessionState>();
        var (a, b) = (manager.Create(), manager.Create());
        a.StateChanged += _ => { lock (states) states.Add(a.Record!.State); };
        manager.Start(a, Mission());
        manager.Start(b, Mission(seed: 7));
        await Until(() => !a.IsActive && !b.IsActive);

        foreach (var s in new[] { a, b })
        {
            var record = s.Record!;
            Assert.True(record.State == SessionState.Completed, $"{record.State}: {record.TerminalReason}");
            Assert.Equal("MissionCompleted", record.TerminalReason);
            var proof = record.Evidence!;
            Assert.True(proof.FromSummary);
            Assert.All(proof.Checks, c => Assert.True(c.Status == EvidenceStatus.Proven, $"{c.Key} = {c.Value}: {c.Status}"));
            Assert.Equal(proof.StartedRuntimePid, proof.RuntimePid);
            Assert.Equal(proof.AnnouncedHydRustPid, proof.HydRustPid);
            Assert.False(Alive(proof.RuntimePid));
            Assert.False(Alive(proof.HydRustPid));

            var replay = SimulationRunArchive.Load(s.RecordingDirectory!);
            Assert.Equal(RunIntegrity.Intact, replay.Integrity);
            Assert.Equal(s.Run!.Count, replay.Count);
            Assert.Equal(s.Run.Last!.Position, replay.Last!.Position);
            Assert.Equal(record, replay.Session);
            Assert.True(replay.Last.Position.X > 9);
            // The session reports the same quantities as a SIL route. The thrusts are the ones that hydrust-host acknowledged.
            var d = replay.Last.Detail!;
            Assert.NotNull(d.AngularVelocityDegSec);
            Assert.True(d.Gate is { Authorized: true } && d.Fusion is not null && d.Chain is not null);
            var way = Enumerable.Range(0, replay.Count).Select(i => replay[i].Detail!).ToArray();
            Assert.Contains(way, t => t.Thrusters.Any(q => q.ThrustN > 1));
            // Without an answer of hydrust-host there are no thrusts, and the record says so.
            Assert.All(way, t => Assert.Equal(t.Thrusters.Length == 0, t.Unreported?.Contains("Thrusters") == true));
            Assert.All(way.Where(t => t.Thrusters.Length > 0), t => Assert.InRange(t.Thrusters.Sum(q => q.ThrustN) - t.ForceBodyN.X, -0.5, 0.5));
            Assert.Contains(way, t => t.Plan is { Valid: true, Status: "Direct", Points.Length: > 0 });
            Assert.Contains(way, t => t.Arrival is { ToleranceM: > 0, SpeedLimitMps: > 0 });
            Assert.Contains(way, t => t.Sensors!.Any(q => q.Measurement?.PositionM is not null));
        }
        Assert.NotEqual(a.RecordingDirectory, b.RecordingDirectory);
        Assert.Equal(4, new[] { a, b }.SelectMany(s => new[] { s.Record!.Evidence!.RuntimePid, s.Record.Evidence.HydRustPid }).Distinct().Count());
        Assert.Equal(a.Record!.ScenarioId, b.Record!.ScenarioId);
        lock (states)
        {
            Assert.Equal(states.Order(), states);
            Assert.Contains(SessionState.Running, states);
        }

        // A changed recording is reported.
        string trace = Path.Combine(a.RecordingDirectory!, IntegratedSilSession.TraceName);
        string[] lines = File.ReadAllLines(trace);
        lines[5] = lines[5].Replace("\"posX\":", "\"posX\": ", StringComparison.Ordinal);
        File.WriteAllLines(trace, lines);
        Assert.Equal(RunIntegrity.Changed, SimulationRunArchive.Load(a.RecordingDirectory!).Integrity);
    }

    [Fact]
    public async Task Stopping_EndsBothProcesses_KeepsTheRecording_AndNeverPretendsToPause()
    {
        await using var manager = Manager();
        var session = manager.Create();
        manager.Start(session, Mission(x: 190, limit: 1800));
        await Until(() => session.Record!.State == SessionState.Running && session.Run!.Count > 20 && session.Run.Session!.Evidence?.HydRustPid > 0);
        session.Pause();
        session.Step();
        Assert.Equal(SessionState.Running, session.Record!.State);
        var proof = session.Run!.Session!.Evidence!;
        await session.StopAsync();
        Assert.Equal(SessionState.Aborted, session.Record!.State);
        Assert.Equal("STOPPED_BY_OPERATOR", session.Record.TerminalReason);
        await Until(() => !Alive(proof.RuntimePid) && !Alive(proof.HydRustPid), 5);
        var replay = SimulationRunArchive.Load(session.RecordingDirectory!);
        Assert.Equal(SimulationOutcome.StoppedByOperator, replay.Outcome);
        Assert.Equal(session.Run.Count, replay.Count);
    }

    [Fact]
    public async Task RuntimeVerdicts_AndBrokenHosts_AreReportedAsTheyAre()
    {
        await using var manager = Manager();
        var late = manager.Create();
        manager.Start(late, Mission(x: 190, limit: 5));
        // Not a hydrust-host: the Runtime must fail, and Studio must not call it anything else.
        await using var broken = Manager(host: Path.Combine(Path.GetDirectoryName(Runtime)!, "Hydronom.Runtime.dll"));
        var failed = broken.Create();
        broken.Start(failed, Mission());
        await using var gone = Manager(host: Path.Combine(_home, "missing-host"));
        var missing = gone.Create();
        gone.Start(missing, Mission());
        await Until(() => !late.IsActive && !failed.IsActive && !missing.IsActive);

        Assert.Equal((SessionState.TimedOut, "MissionTimeout"), (late.Record!.State, late.Record.TerminalReason));
        Assert.Contains(failed.Record!.State, new[] { SessionState.Failed, SessionState.Disconnected, SessionState.Aborted });
        Assert.False(string.IsNullOrWhiteSpace(failed.Record.TerminalReason));
        Assert.NotEqual(EvidenceStatus.Proven, failed.Record.Evidence?.Verdict ?? EvidenceStatus.Missing);
        Assert.Equal(SessionState.Failed, missing.Record!.State);
        Assert.Null(missing.RecordingDirectory);
        Assert.Empty(Directory.GetDirectories(_home, "*.partial"));
    }

    [Fact]
    public async Task ASilentRuntime_TimesOut_AndIsEnded()
    {
        await using var manager = Manager(silence: TimeSpan.FromMilliseconds(1));
        var session = manager.Create();
        manager.Start(session, Mission());
        await Until(() => !session.IsActive);
        Assert.Equal(SessionState.TimedOut, session.Record!.State);
    }
}
