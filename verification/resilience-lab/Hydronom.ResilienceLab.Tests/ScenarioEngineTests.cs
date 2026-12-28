using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Execution;
using Xunit;

namespace Hydronom.ResilienceLab.Tests;

public sealed class ScenarioEngineTests
{
    [Fact]
    public void AllRepositoryScenarios_ParseAndValidateCleanly()
    {
        var paths = RepoLocator.Resolve();
        string scenariosRoot = Path.Combine(paths.ResilienceLabRoot, "scenarios");
        var files = Directory.GetFiles(scenariosRoot, "*.json", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}campaigns{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.True(files.Length >= 15, $"Expected at least 15 scenario JSON files, found {files.Length}.");

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            var sc = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(file, Encoding.UTF8), ResilienceJson.Pretty);
            Assert.NotNull(sc);
            var res = ScenarioValidator.Validate(sc);
            Assert.True(res.IsValid, $"Scenario '{Path.GetFileName(file)}' failed validation: {string.Join("; ", res.Errors)}");
            Assert.True(seenIds.Add(sc!.ScenarioId), $"Duplicate scenarioId '{sc.ScenarioId}'.");
        }
    }

    [Theory]
    [InlineData(FaultTriggerKind.SimulationTimestamp)]
    [InlineData(FaultTriggerKind.TickIndex)]
    [InlineData(FaultTriggerKind.MissionProgress)]
    [InlineData(FaultTriggerKind.WaypointArrival)]
    [InlineData(FaultTriggerKind.RuntimeEvent)]
    public void AllFiveFaultTriggerKinds_ValidateSuccessfully(FaultTriggerKind triggerKind)
    {
        var start = triggerKind switch
        {
            FaultTriggerKind.SimulationTimestamp => new FaultStartSpec { TriggerKind = triggerKind, SimulationTimestampSec = 3.5 },
            FaultTriggerKind.TickIndex => new FaultStartSpec { TriggerKind = triggerKind, TickIndex = 20 },
            FaultTriggerKind.MissionProgress => new FaultStartSpec { TriggerKind = triggerKind, MissionProgressRatio = 0.5 },
            FaultTriggerKind.WaypointArrival => new FaultStartSpec { TriggerKind = triggerKind, WaypointIndex = 1 },
            FaultTriggerKind.RuntimeEvent => new FaultStartSpec { TriggerKind = triggerKind, RuntimeEventName = "ActiveMotionVerified" },
            _ => throw new ArgumentOutOfRangeException(nameof(triggerKind))
        };

        var sc = new ScenarioDefinition
        {
            ScenarioId = $"trigger_test_{triggerKind}",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Mission = new MissionSpec { Waypoints = new[] { new WaypointPoint(5, 0, 0) } },
            Faults = new[]
            {
                new FaultSpec
                {
                    FaultId = "f1",
                    Domain = "environment",
                    FaultType = "cross_current",
                    Start = start
                }
            }
        };

        var val = ScenarioValidator.Validate(sc);
        Assert.True(val.IsValid, string.Join("; ", val.Errors));
    }

    [Fact]
    public void InvalidScenarios_RejectedWithClearErrors()
    {
        var bad = new ScenarioDefinition
        {
            ScenarioId = "bad id with spaces!",
            SchemaVersion = "9.9.9",
            VehicleFamily = "UnknownBoat",
            VehicleProfile = "",
            SimulationDurationSec = -5.0,
            TickMs = 5,
            Mission = new MissionSpec { Waypoints = Array.Empty<WaypointPoint>() },
            Faults = new[]
            {
                new FaultSpec
                {
                    FaultId = "dup",
                    Domain = "invalid_domain",
                    FaultType = "",
                    Start = new FaultStartSpec { TriggerKind = FaultTriggerKind.MissionProgress, MissionProgressRatio = 1.5 }
                },
                new FaultSpec
                {
                    FaultId = "dup",
                    Domain = "sensor_gps",
                    FaultType = "static_loss",
                    Start = new FaultStartSpec { TriggerKind = FaultTriggerKind.TickIndex, TickIndex = -1 }
                }
            }
        };

        var val = ScenarioValidator.Validate(bad);
        Assert.False(val.IsValid);
        Assert.True(val.Errors.Count >= 6);
    }

    [Fact]
    public void CanonicalDigest_IsDeterministicForIdenticalScenario()
    {
        var sc1 = new ScenarioDefinition
        {
            ScenarioId = "det_check",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Seed = 2026,
            Mission = new MissionSpec { Waypoints = new[] { new WaypointPoint(6, 1, 0) } }
        };
        var sc2 = sc1 with { };
        var sc3 = sc1 with { Seed = 2027 };

        Assert.Equal(sc1.ComputeCanonicalDigest(), sc2.ComputeCanonicalDigest());
        Assert.NotEqual(sc1.ComputeCanonicalDigest(), sc3.ComputeCanonicalDigest());
    }
}
