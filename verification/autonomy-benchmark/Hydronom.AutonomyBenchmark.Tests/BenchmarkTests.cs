using Hydronom.AutonomyBenchmark;
using Xunit;

namespace Hydronom.AutonomyBenchmark.Tests;

public sealed class ScenarioLoadingTests
{
    [Fact]
    public void Loads_at_least_twenty_families()
    {
        var scenarios = ScenarioCatalog.LoadDirectory(ScenarioDir());
        Assert.True(scenarios.Count >= 20);
        Assert.Equal(Enumerable.Range(1, 20), scenarios.Select(s => s.Family).Distinct().OrderBy(x => x));
    }

    [Fact]
    public void Narrow_channel_is_enclosed_and_wide_enough_for_mavera_margin()
    {
        var scenario = ScenarioCatalog.LoadFile(Path.Combine(ScenarioDir(), "f01_narrow_channel.json"));
        Assert.True(scenario.Acceptance.RequireEnclosedChannel);
        Assert.NotNull(scenario.ChannelInnerWidthM);
        Assert.True(scenario.ChannelInnerWidthM >= 2.0 * (0.78 + 1.0));
        Assert.Contains(scenario.Mission.Obstacles, o => o.X < -1);
        Assert.Contains(scenario.Mission.Obstacles, o => o.X > 14);
    }

    [Fact]
    public void Moving_obstacle_intersects_the_transit()
    {
        var scenario = ScenarioCatalog.LoadFile(Path.Combine(ScenarioDir(), "f05_moving_civilian_craft.json"));
        var mover = scenario.Mission.Obstacles.Single();
        Assert.True(PathIntersection.CrossesTransit(mover, scenario.Mission.Waypoints[^1]));
    }

    private static string ScenarioDir()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "scenarios");
        if (Directory.Exists(local)) return local;
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "scenarios"));
    }
}

public sealed class ApplicabilityTests
{
    [Fact]
    public void Gps_loss_is_not_assigned_to_uuv_without_gps()
    {
        var vehicles = ProfileCatalog.Load(ProfilesDir());
        var scenario = ScenarioCatalog.LoadFile(Path.Combine(ScenarioDir(), "f09_gps_loss.json"));
        var uuv = vehicles.Single(v => v.ProfileId == "hydronom_uuv_main_2026");
        Assert.False(uuv.HasGps);
        Assert.False(Applicability.IsApplicable(scenario, uuv, out _));
        var mavera = vehicles.Single(v => v.ProfileId == "hydronom_usv_mavera_2026");
        Assert.True(Applicability.IsApplicable(scenario, mavera, out _));
    }

    [Fact]
    public void Depth_change_is_assigned_to_vertical_vehicles_only()
    {
        var vehicles = ProfileCatalog.Load(ProfilesDir());
        var scenario = ScenarioCatalog.LoadFile(Path.Combine(ScenarioDir(), "f17_altitude_or_depth_change.json"));
        var selected = Applicability.Select(scenario, vehicles).Select(v => v.ProfileId).ToHashSet();
        Assert.Contains("hydronom_uuv_main_2026", selected);
        Assert.Contains("hydronom_vtol_demirag_2026", selected);
        Assert.DoesNotContain("hydronom_usv_mavera_2026", selected);
    }

    [Fact]
    public void Station_hold_excludes_sailboat_that_cannot_stop()
    {
        var vehicles = ProfileCatalog.Load(ProfilesDir());
        var scenario = ScenarioCatalog.LoadFile(Path.Combine(ScenarioDir(), "f18_station_hold.json"));
        var yelkin = vehicles.Single(v => v.ProfileId == "hydronom_sailboat_yelkin_2026");
        Assert.False(yelkin.CanStop);
        Assert.False(Applicability.IsApplicable(scenario, yelkin, out _));
    }

    [Fact]
    public void Quadrotor_without_horizontal_actuators_is_not_given_channel_missions()
    {
        var vehicles = ProfileCatalog.Load(ProfilesDir());
        var scenario = ScenarioCatalog.LoadFile(Path.Combine(ScenarioDir(), "f01_narrow_channel.json"));
        var quad = vehicles.Single(v => v.ProfileId == "hydronom_uav_quad_ref");
        Assert.False(quad.HasHorizontal);
        Assert.False(Applicability.IsApplicable(scenario, quad, out _));
    }

    [Fact]
    public void Narrow_channel_rejects_hulls_that_cannot_keep_the_margin()
    {
        var vehicles = ProfileCatalog.Load(ProfilesDir());
        var scenario = ScenarioCatalog.LoadFile(Path.Combine(ScenarioDir(), "f01_narrow_channel.json"));
        var yelkin = vehicles.Single(v => v.ProfileId == "hydronom_sailboat_yelkin_2026");
        Assert.False(Applicability.IsApplicable(scenario, yelkin, out var reason));
        Assert.Contains("clearance", reason, StringComparison.OrdinalIgnoreCase);
    }

    private static string ProfilesDir() =>
        Path.Combine(ScenarioLoadingTestsDir(), "src", "Hydronom.Runtime", "Vehicles", "Profiles");

    private static string ScenarioDir()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "scenarios");
        if (Directory.Exists(local)) return local;
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "scenarios"));
    }

    private static string ScenarioLoadingTestsDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}

public sealed class MetricsAndEvaluatorTests
{
    [Fact]
    public void Unmeasured_clearance_is_null_when_no_obstacles_exist()
    {
        var scenario = PointScenario();
        var vehicle = Mavera();
        var ticks = StraightTicks(endX: 8, speed: 0.2);
        var metrics = MetricsCalculator.Compute(scenario, vehicle, ticks, null, scenario.Mission.Obstacles);
        Assert.Null(metrics.MinimumClearanceM);
        Assert.Equal(0, metrics.CollisionCount);
        Assert.NotNull(metrics.FinalPositionErrorM);
    }

    [Fact]
    public void Independent_evaluator_rejects_production_completion_outside_radius_or_speed()
    {
        var scenario = PointScenario();
        var vehicle = Mavera();
        var ticks = StraightTicks(endX: 6.50, speed: 0.58);
        var production = new ProductionSummary
        {
            TerminalStatus = "MissionCompleted",
            TerminalReason = "MISSION_COMPLETED",
            MissionCompleted = true
        };
        var eval = IndependentEvaluator.Evaluate(scenario, vehicle, ticks, production);
        Assert.False(eval.IndependentSuccess);
        Assert.True(eval.ProductionClaimedSuccess);
        Assert.True(eval.Disagreement);
        Assert.Null(eval.Metrics.TimeToCompletionSec);
    }

    [Fact]
    public void Independent_evaluator_accepts_settled_arrival()
    {
        var scenario = PointScenario();
        var vehicle = Mavera();
        var ticks = StraightTicks(endX: 7.80, speed: 0.20);
        var production = new ProductionSummary { TerminalStatus = "MissionTimeout", MissionCompleted = false };
        var eval = IndependentEvaluator.Evaluate(scenario, vehicle, ticks, production);
        Assert.True(eval.IndependentSuccess);
        Assert.True(eval.Disagreement);
        Assert.NotNull(eval.Metrics.TimeToCompletionSec);
    }

    [Fact]
    public void Depth_mission_rejects_early_production_completion()
    {
        var scenario = new ScenarioDefinition
        {
            ScenarioId = "depth",
            Family = 17,
            Mission = new MissionSpec { Waypoints = [new WaypointSpec { X = 0, Y = 0, Z = -2 }] },
            Acceptance = new AcceptanceSpec
            {
                SuccessKind = "reach_vertical_goal",
                MaxVerticalErrorM = 0.25,
                MaxArrivalSpeedMps = 0.50,
                MaxCollisions = 0
            }
        };
        var vehicle = new VehicleCapability
        {
            ProfileId = "hydronom_uuv_main_2026",
            CollisionRadiusM = 0.24,
            HasVertical = true,
            CanStop = true,
            Capabilities = ["vertical", "can_stop"]
        };
        var ticks = new List<TickSample>
        {
            new() { Tick = 0, SimTimeSec = 0.05, PosX = 0, PosY = 0, PosZ = -1.00, VelX = 0, VelY = 0, VelZ = 0, EnergyStepWh = 0.001 },
            new() { Tick = 20, SimTimeSec = 1.05, PosX = 0, PosY = 0, PosZ = -1.277, VelX = 0, VelY = 0, VelZ = -0.56, EnergyStepWh = 0.001 }
        };
        var production = new ProductionSummary { TerminalStatus = "MissionCompleted", MissionCompleted = true };
        var eval = IndependentEvaluator.Evaluate(scenario, vehicle, ticks, production);
        Assert.False(eval.IndependentSuccess);
        Assert.True(eval.Disagreement);
        Assert.True(eval.Metrics.FinalPositionErrorM > 0.25);
    }

    [Fact]
    public void Csv_writes_empty_fields_for_null_metrics()
    {
        var run = new RunRecord
        {
            RunId = "r1",
            ScenarioId = "f01",
            Status = "failed",
            Evaluation = new EvaluationResult
            {
                Metrics = new MetricSet { MinimumClearanceM = null, GroundingCount = null, RecoveryTimeSec = null }
            }
        };
        string csv = ReportWriter.ToCsv([run]);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains(",,", lines[1]);
    }

    [Fact]
    public void Integrated_probe_distinguishes_motion_from_stale_obstacle_tracks()
    {
        string checkout = ApplicabilityCheckout();
        var surface = InterfaceProbe.Probe(checkout, "test");
        Assert.True(surface.Supported["sil_session"]);
        Assert.True(surface.Supported["abort_at_tick"]);
        Assert.True(surface.Supported["moving_obstacles"]);
        Assert.False(surface.Supported["stale_obstacle_tracks"]);
        Assert.False(surface.Supported["delayed_position"]);
        Assert.False(surface.Supported["actuator_degradation"]);
        Assert.False(surface.Supported["mid_mission_retarget"]);
    }

    private static ScenarioDefinition PointScenario() => new()
    {
        ScenarioId = "point",
        Family = 16,
        Mission = new MissionSpec
        {
            Waypoints = [new WaypointSpec { X = 8, Y = 0, Z = 0 }]
        },
        Acceptance = new AcceptanceSpec
        {
            SuccessKind = "reach_goal",
            MaxFinalPositionErrorM = 0.75,
            MaxArrivalSpeedMps = 0.50,
            MaxCollisions = 0
        }
    };

    private static VehicleCapability Mavera() => new()
    {
        ProfileId = "hydronom_usv_mavera_2026",
        CollisionRadiusM = 0.78,
        HasGps = true,
        HasHorizontal = true,
        CanStop = true,
        IsWater = true,
        Capabilities = ["horizontal_navigation", "gps", "can_stop", "water"]
    };

    private static List<TickSample> StraightTicks(double endX, double speed)
    {
        var ticks = new List<TickSample>();
        for (int i = 0; i <= 20; i++)
        {
            double x = endX * i / 20.0;
            ticks.Add(new TickSample
            {
                Tick = i,
                SimTimeSec = i * 0.05,
                PosX = x,
                PosY = 0,
                PosZ = 0,
                VelX = speed,
                VelY = 0,
                VelZ = 0,
                EnergyStepWh = 0.001,
                ConsumedIntentKind = "Navigate"
            });
        }
        return ticks;
    }

    private static string ApplicabilityCheckout()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
