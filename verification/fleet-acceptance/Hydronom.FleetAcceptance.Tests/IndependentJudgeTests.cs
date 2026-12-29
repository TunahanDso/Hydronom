using System.Text.Json;
using Hydronom.FleetAcceptance;
using Xunit;

namespace Hydronom.FleetAcceptance.Tests;

public class IndependentJudgeTests
{
    [Fact]
    public void Station_claim_of_completion_does_not_override_a_missed_site()
    {
        string folder = WriteRecord(station: "MissionCompleted", fleetSim: "MissionCompleted", simSeconds: 2800, candidates: []);
        var record = RunRecord.Read(folder);
        var verdict = IndependentJudge.Judge(record, LoadTruth());
        Assert.Equal("MissionCompleted", verdict.StationDeclared);
        Assert.Equal("MissionCompleted", verdict.FleetSimTerminalStatus);
        Assert.NotEqual("MissionCompleted", verdict.Result);
        Assert.True(verdict.FalseCompletion);
        Assert.True(verdict.CorrectSites < verdict.PresentSites);
    }

    [Fact]
    public void Early_stop_is_not_classified_as_a_completed_mission()
    {
        string folder = WriteRecord(station: "Running", fleetSim: "Stopped", simSeconds: 25, candidates: []);
        var verdict = IndependentJudge.Judge(RunRecord.Read(folder), LoadTruth());
        Assert.Equal("Stopped", verdict.Result);
        Assert.True(verdict.IncompleteOperation);
        Assert.False(verdict.Result == "MissionCompleted");
    }

    [Fact]
    public void Html_and_csv_reports_label_unmeasured_metrics()
    {
        string dir = Path.Combine(Path.GetTempPath(), "orion-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var cases = new[]
        {
            new CaseResult("BH-20", 20, "Unfinished", "Passed", "independent=Stopped", null, null, null, null)
        };
        var endurance = new EnduranceReport
        {
            Commit = "abc",
            Seed = 1,
            DurationName = "pilot",
            RequestedWallSeconds = 45,
            WallSeconds = 45,
            Configuration = new { seed = 1 },
            Metrics =
            [
                Metric.Measured("ActiveMissionTime", "s", 12),
                Metric.NotMeasured("RenderPerformance", "ms", "no renderer")
            ],
            Missions = ["m1"],
            Failed = false,
            Failure = null
        };
        ReportWriter.Write(dir, "abc", cases, endurance, null);
        string csv = File.ReadAllText(Path.Combine(dir, "endurance-metrics.csv"));
        string html = File.ReadAllText(Path.Combine(dir, "report.html"));
        Assert.Contains("not_measured", csv);
        Assert.Contains("not measured", html);
        Assert.DoesNotContain("RenderPerformance,ms,0,", csv);
        Assert.True(File.Exists(Path.Combine(dir, "acceptance-matrix.csv")));
    }

    private static ScenarioTruth LoadTruth()
    {
        var paths = RepoPaths.Find(AppContext.BaseDirectory);
        return ScenarioTruth.Load(paths.Scenario);
    }

    private static string WriteRecord(string station, string fleetSim, double simSeconds, object[] candidates)
    {
        string folder = Path.Combine(Path.GetTempPath(), "orion-judge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var summary = new Dictionary<string, object?>
        {
            ["RunId"] = "synthetic",
            ["Seed"] = 1,
            ["GitCommit"] = "test",
            ["DigitalTwinMode"] = "Shadow",
            ["LearningMode"] = "Fixed",
            ["TerminalStatus"] = fleetSim,
            ["OperationOutcome"] = station,
            ["SimSeconds"] = simSeconds,
            ["WallSeconds"] = 10,
            ["Failure"] = null,
            ["Vehicles"] = new[]
            {
                Vehicle("bh-mavera", -15, -438, 0),
                Vehicle("bh-derun", -12, -212, -0.2),
                Vehicle("bh-demirag", 25, -468, 0)
            },
            ["Tasks"] = Array.Empty<object>(),
            ["Contacts"] = Array.Empty<object>(),
            ["Fleet"] = new { DuplicateOwnershipCount = 0, MinVehicleSeparationM = 20, Collisions = 0 },
            ["Communication"] = new { Lost = 1, Delivered = 10, QueueDrops = 0, LatencyMs = new { rf = new { Mean = 100.0, P95 = 120.0, Max = 140.0, Count = 4 } } },
            ["WorldEvents"] = Array.Empty<object>()
        };
        File.WriteAllText(Path.Combine(folder, "summary.json"), JsonSerializer.Serialize(summary));
        var frame = new
        {
            T = simSeconds,
            Phase = "Done",
            Outcome = station,
            Vehicles = new[]
            {
                FrameVehicle("bh-mavera", -15, -438, 0),
                FrameVehicle("bh-derun", -12, -212, -0.2),
                FrameVehicle("bh-demirag", 25, -468, 0)
            },
            Links = new { Lost = 1, Delivered = 10, QueueDrops = 0, RfLatencyMs = 100.0, AcousticLatencyMs = 900.0 },
            Score = new { MinVehicleSeparationM = 20 },
            Candidates = candidates,
            Tasks = Array.Empty<object>()
        };
        File.WriteAllText(Path.Combine(folder, "frames.jsonl"), JsonSerializer.Serialize(frame) + "\n");
        File.WriteAllText(Path.Combine(folder, "events.jsonl"), "");
        return folder;
    }

    private static object Vehicle(string id, double x, double y, double z) => new
    {
        VehicleId = id,
        RuntimePid = 1,
        HydRustPid = 2,
        DistanceM = 10,
        ActiveS = 8,
        IdleS = 2,
        DecisionTruthReadCount = 0,
        HydRustCommands = 100,
        PhysicalOutputCount = 0
    };

    private static object FrameVehicle(string id, double x, double y, double z) => new
    {
        Id = id,
        Position = new { X = x, Y = y, Z = z },
        Velocity = new { X = 0.0, Y = 0.0, Z = 0.0 },
        Online = true,
        EstimateErrorM = 0.4,
        Detail = new { TaskId = (string?)null, Activity = "Hold", GcCollections = 1, WorkingSetMb = 80.0, SharedObservations = 0, LocalObservations = 0, DecisionTruthReads = 0 }
    };
}
