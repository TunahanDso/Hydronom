using Hydronom.Core.Domain;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Modules;
using Hydronom.Runtime.Scenarios;
using Hydronom.Runtime.Tasks;
using Hydronom.Core.Scenarios.Loading;
using Hydronom.Core.Scenarios.Models;
using Hydronom.Runtime.Scenarios.Execution;
using Hydronom.Runtime.Scenarios.Mission;
using Hydronom.Runtime.Scenarios.Replay;
using Hydronom.Runtime.Scenarios.Runtime;
using Hydronom.Runtime.Scenarios.Telemetry;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Hydronom.Runtime.Telemetry;
using Hydronom.Runtime.Testing.Scenarios;
using Hydronom.Runtime.World.Runtime;

Console.WriteLine("=== Hydronom Runtime Scenario Smoke Test ===");

var scenarioPath = Path.GetFullPath(
    Path.Combine(
        AppContext.BaseDirectory,
        "..",
        "..",
        "..",
        "..",
        "..",
        "tests",
        "Hydronom.Runtime.ScenarioSmokeTest",
        "Fixtures",
        "teknofest_2026_parkur_1_point_tracking.json"));

Console.WriteLine($"Legacy scenario path: {scenarioPath}");

if (!File.Exists(scenarioPath))
{
    throw new FileNotFoundException("Legacy scenario sample file not found.", scenarioPath);
}

var loader = new ScenarioLoader();
var scenario = await loader.LoadAsync(scenarioPath);

PrintLoadedScenario("Legacy single-file scenario", scenario);
ValidateLoadedScenario(scenario);

var packagePath = await CreateTemporaryScenarioPackageFromLegacyJsonAsync(
    scenarioPath,
    "teknofest_2026_parkur_1_point_tracking_package_smoke");

Console.WriteLine();
Console.WriteLine($"Temporary package path: {packagePath}");

var packageScenario = await loader.LoadAsync(packagePath);

PrintLoadedScenario("Split package scenario", packageScenario);
ValidateLoadedScenario(packageScenario);
ValidatePackageScenarioMerge(scenario, packageScenario);

RunScenarioRuntimeBinderSmokeTest(scenario);
RunScenarioRuntimeBinderSmokeTest(packageScenario);

RunScenarioMissionAdapterSmokeTest(scenario);
RunScenarioMissionAdapterSmokeTest(packageScenario);

RunRuntimeScenarioExecutionHostSmokeTest(scenario);
RunRuntimeScenarioExecutionHostSmokeTest(packageScenario);

await RunRuntimeScenarioControllerPackagePathSmokeTest(packagePath);
await RunScenarioStartCancellationSmokeTest(packagePath, packageScenario);

await RunRuntimeScenarioControllerScenarioIdPackageSmokeTest(scenarioPath);
await RunRuntimeScenarioControllerSlalomUTurnPackageSmokeTest();

var runner = new RuntimeScenarioTestRunner();

RunSingleEvaluationSmokeTest(scenario, runner);
RunTimelineEvaluationSmokeTest(scenario, runner);

var executionResult = RunKinematicExecutionSmokeTest(scenario);

RunScenarioExecutionTelemetrySmokeTest(executionResult);
await RunScenarioTelemetryReplayPublisherSmokeTest(executionResult);

Console.WriteLine();
Console.WriteLine("=== Scenario smoke test passed ===");

static async Task RunScenarioStartCancellationSmokeTest(string path, ScenarioDefinition scenario)
{
    var tasks = new RuntimeTaskAuthority(new AdvancedTaskManager());
    var loader = new DelayedScenarioLoader();
    var controller = new RuntimeScenarioController(BuildRuntimeScenarioControllerConfig(), tasks, scenarioLoader: loader);
    var pending = controller.StartScenarioAsync(path);
    await loader.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    controller.StopScenario("STOP while loading");
    tasks.SetTask(TaskDefinition.GoTo("replacement", new Vec3(123, 45, 0)));
    var replacement = tasks.Snapshot();
    loader.Result.SetResult(scenario);
    var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
    if (result.StartAccepted != false || result.IsRunning || controller.Tick(VehicleState.Zero, 1) is not null ||
        tasks.Snapshot().Revision != replacement.Revision)
        throw new InvalidOperationException("A superseded scenario start must not overwrite the replacement task.");
    controller.StopScenario("No active scenario");
    if (tasks.Snapshot().Revision != replacement.Revision)
        throw new InvalidOperationException("Stopping an absent scenario must preserve a direct task.");
    Console.WriteLine("PASS: Delayed scenario start revoked; replacement task preserved.");
}

static void PrintLoadedScenario(
    string title,
    Hydronom.Core.Scenarios.Models.ScenarioDefinition scenario)
{
    Console.WriteLine();
    Console.WriteLine($"{title}:");
    Console.WriteLine($"  Id               : {scenario.Id}");
    Console.WriteLine($"  Name             : {scenario.Name}");
    Console.WriteLine($"  Objects          : {scenario.Objects.Count}");
    Console.WriteLine($"  Objectives       : {scenario.Objectives.Count}");
    Console.WriteLine($"  Fault injections : {scenario.FaultInjections.Count}");
    Console.WriteLine($"  Tags             : {scenario.Tags.Count}");
}

static void ValidateLoadedScenario(
    Hydronom.Core.Scenarios.Models.ScenarioDefinition scenario)
{
    if (string.IsNullOrWhiteSpace(scenario.Id))
    {
        throw new InvalidOperationException("Scenario id should not be empty.");
    }

    if (scenario.Objects.Count == 0)
    {
        throw new InvalidOperationException("Scenario objects should not be empty.");
    }

    if (scenario.Objectives.Count == 0)
    {
        throw new InvalidOperationException("Scenario objectives should not be empty.");
    }
}

static void ValidatePackageScenarioMerge(
    Hydronom.Core.Scenarios.Models.ScenarioDefinition legacyScenario,
    Hydronom.Core.Scenarios.Models.ScenarioDefinition packageScenario)
{
    Console.WriteLine();
    Console.WriteLine("Package merge validation:");
    Console.WriteLine($"  LegacyId          : {legacyScenario.Id}");
    Console.WriteLine($"  PackageId         : {packageScenario.Id}");
    Console.WriteLine($"  LegacyObjects     : {legacyScenario.Objects.Count}");
    Console.WriteLine($"  PackageObjects    : {packageScenario.Objects.Count}");
    Console.WriteLine($"  LegacyObjectives  : {legacyScenario.Objectives.Count}");
    Console.WriteLine($"  PackageObjectives : {packageScenario.Objectives.Count}");

    if (!string.Equals(legacyScenario.Id, packageScenario.Id, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            $"Package scenario id should match legacy scenario id. Legacy={legacyScenario.Id}, Package={packageScenario.Id}");
    }

    if (packageScenario.Objects.Count != legacyScenario.Objects.Count)
    {
        throw new InvalidOperationException(
            $"Package object count should match legacy object count. Legacy={legacyScenario.Objects.Count}, Package={packageScenario.Objects.Count}");
    }

    if (packageScenario.Objectives.Count != legacyScenario.Objectives.Count)
    {
        throw new InvalidOperationException(
            $"Package objective count should match legacy objective count. Legacy={legacyScenario.Objectives.Count}, Package={packageScenario.Objectives.Count}");
    }

    if (!packageScenario.Tags.TryGetValue("scenario.package", out var packageTag) ||
        !string.Equals(packageTag, "true", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Package-loaded scenario should contain scenario.package=true tag.");
    }

    if (!packageScenario.Tags.TryGetValue("scenario.packagePath", out var packagePath) ||
        string.IsNullOrWhiteSpace(packagePath))
    {
        throw new InvalidOperationException("Package-loaded scenario should contain scenario.packagePath tag.");
    }
}

static void RunScenarioRuntimeBinderSmokeTest(
    Hydronom.Core.Scenarios.Models.ScenarioDefinition scenario)
{
    var worldModel = new RuntimeWorldModel();
    var binder = new ScenarioRuntimeBinder();
    var boundObjects = binder.Bind(scenario, worldModel);

    Console.WriteLine();
    Console.WriteLine("Scenario runtime binder report:");
    Console.WriteLine($"  ScenarioId        : {scenario.Id}");
    Console.WriteLine($"  ScenarioObjects   : {scenario.Objects.Count}");
    Console.WriteLine($"  BoundWorldObjects : {boundObjects.Count}");

    if (boundObjects.Count != scenario.Objects.Count(x => x.IsActive))
    {
        throw new InvalidOperationException("Bound object count does not match active scenario object count.");
    }
}

static async Task RunRuntimeScenarioControllerPackagePathSmokeTest(string packagePath)
{
    var config = BuildRuntimeScenarioControllerConfig();
    var taskManager = new InMemoryScenarioTaskManager();
    var worldModel = new RuntimeWorldModel();

    var controller = new RuntimeScenarioController(
        config,
        taskManager,
        worldModel);

    var snapshot = await controller.StartScenarioAsync(
        packagePath,
        "package-path-smoke");

    Console.WriteLine();
    Console.WriteLine("Runtime scenario controller package path report:");
    Console.WriteLine($"  Message           : {snapshot.Message}");
    Console.WriteLine($"  ScenarioId        : {snapshot.ScenarioId}");
    Console.WriteLine($"  HasActiveScenario : {snapshot.HasActiveScenario}");
    Console.WriteLine($"  IsRunning         : {snapshot.IsRunning}");
    Console.WriteLine($"  TotalObjectives   : {snapshot.TotalObjectiveCount}");
    Console.WriteLine($"  RoutePoints       : {snapshot.RoutePoints.Count}");
    Console.WriteLine($"  WorldObjects      : {snapshot.WorldObjects.Count}");
    Console.WriteLine($"  CurrentTask       : {taskManager.CurrentTask?.Name ?? "null"}");

    if (!snapshot.HasActiveScenario)
    {
        throw new InvalidOperationException("RuntimeScenarioController should start package scenario by explicit package path.");
    }

    if (!snapshot.IsRunning)
    {
        throw new InvalidOperationException("RuntimeScenarioController package path scenario should be running after start.");
    }

    if (snapshot.TotalObjectiveCount <= 0)
    {
        throw new InvalidOperationException("RuntimeScenarioController package path scenario should expose objectives.");
    }

    if (snapshot.RoutePoints.Count <= 0)
    {
        throw new InvalidOperationException("RuntimeScenarioController package path scenario should expose route points.");
    }

    if (snapshot.WorldObjects.Count <= 0)
    {
        throw new InvalidOperationException("RuntimeScenarioController package path scenario should expose world objects.");
    }

    if (taskManager.CurrentTask is null)
    {
        throw new InvalidOperationException("RuntimeScenarioController package path start should apply first task.");
    }

    controller.StopScenario("package path smoke completed");
}

static async Task RunRuntimeScenarioControllerScenarioIdPackageSmokeTest(string legacyScenarioPath)
{
    var scenarioId = "teknofest_2026_controller_package_id_smoke";
    var outputSamplesRoot = Path.GetFullPath(
        Path.Combine(
            AppContext.BaseDirectory,
            "Scenarios",
            "Samples"));

    Directory.CreateDirectory(outputSamplesRoot);

    var packagePath = await CreateTemporaryScenarioPackageFromLegacyJsonAsync(
        legacyScenarioPath,
        scenarioId,
        outputSamplesRoot);

    var config = BuildRuntimeScenarioControllerConfig(scenarioId);
    var taskManager = new InMemoryScenarioTaskManager();
    var worldModel = new RuntimeWorldModel();

    var controller = new RuntimeScenarioController(
        config,
        taskManager,
        worldModel);

    var snapshot = await controller.StartScenarioAsync(
        null,
        "scenario-id-package-smoke");

    Console.WriteLine();
    Console.WriteLine("Runtime scenario controller ScenarioId package report:");
    Console.WriteLine($"  ScenarioIdConfig  : {scenarioId}");
    Console.WriteLine($"  PackagePath       : {packagePath}");
    Console.WriteLine($"  Message           : {snapshot.Message}");
    Console.WriteLine($"  ScenarioId        : {snapshot.ScenarioId}");
    Console.WriteLine($"  HasActiveScenario : {snapshot.HasActiveScenario}");
    Console.WriteLine($"  IsRunning         : {snapshot.IsRunning}");
    Console.WriteLine($"  TotalObjectives   : {snapshot.TotalObjectiveCount}");
    Console.WriteLine($"  RoutePoints       : {snapshot.RoutePoints.Count}");
    Console.WriteLine($"  WorldObjects      : {snapshot.WorldObjects.Count}");
    Console.WriteLine($"  CurrentTask       : {taskManager.CurrentTask?.Name ?? "null"}");

    if (!snapshot.HasActiveScenario)
    {
        throw new InvalidOperationException("RuntimeScenarioController should resolve package scenario from ScenarioRuntime:ScenarioId.");
    }

    if (!snapshot.IsRunning)
    {
        throw new InvalidOperationException("RuntimeScenarioController ScenarioId package scenario should be running after start.");
    }

    if (snapshot.TotalObjectiveCount <= 0)
    {
        throw new InvalidOperationException("RuntimeScenarioController ScenarioId package scenario should expose objectives.");
    }

    if (taskManager.CurrentTask is null)
    {
        throw new InvalidOperationException("RuntimeScenarioController ScenarioId package start should apply first task.");
    }

    controller.StopScenario("scenario id package smoke completed");
}

static async Task RunRuntimeScenarioControllerSlalomUTurnPackageSmokeTest()
{
    const string scenarioId = "teknofest_2026_parkur_s_slalom_uturn";

    var config = BuildRuntimeScenarioControllerConfig(scenarioId);
    var taskManager = new InMemoryScenarioTaskManager();
    var worldModel = new RuntimeWorldModel();

    var controller = new RuntimeScenarioController(
        config,
        taskManager,
        worldModel);

    var snapshot = await controller.StartScenarioAsync(
        null,
        "slalom-uturn-package-smoke");

    Console.WriteLine();
    Console.WriteLine("Runtime scenario controller Slalom/U-turn package report:");
    Console.WriteLine($"  ScenarioIdConfig  : {scenarioId}");
    Console.WriteLine($"  Message           : {snapshot.Message}");
    Console.WriteLine($"  ScenarioId        : {snapshot.ScenarioId}");
    Console.WriteLine($"  HasActiveScenario : {snapshot.HasActiveScenario}");
    Console.WriteLine($"  IsRunning         : {snapshot.IsRunning}");
    Console.WriteLine($"  TotalObjectives   : {snapshot.TotalObjectiveCount}");
    Console.WriteLine($"  RoutePoints       : {snapshot.RoutePoints.Count}");
    Console.WriteLine($"  WorldObjects      : {snapshot.WorldObjects.Count}");
    Console.WriteLine($"  CurrentTask       : {taskManager.CurrentTask?.Name ?? "null"}");

    var grouped = snapshot.WorldObjects
        .GroupBy(x => x.Type, StringComparer.OrdinalIgnoreCase)
        .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
        .Select(x => $"{x.Key}={x.Count()}")
        .ToArray();

    Console.WriteLine($"  WorldObjectTypes  : {string.Join(", ", grouped)}");

    RequireScenarioObjectType(snapshot, "start_zone");
    RequireScenarioObjectType(snapshot, "waypoint");
    RequireScenarioObjectType(snapshot, "finish");
    RequireScenarioObjectType(snapshot, "gate_left");
    RequireScenarioObjectType(snapshot, "gate_right");
    RequireScenarioObjectType(snapshot, "obstacle");
    RequireScenarioObjectType(snapshot, "boundary");
    RequireScenarioObjectType(snapshot, "no_go_zone");

    if (!snapshot.HasActiveScenario)
    {
        throw new InvalidOperationException("Slalom/U-turn package scenario should start from ScenarioRuntime:ScenarioId.");
    }

    if (!snapshot.IsRunning)
    {
        throw new InvalidOperationException("Slalom/U-turn package scenario should be running after start.");
    }

    if (!string.Equals(snapshot.ScenarioId, scenarioId, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            $"Expected Slalom/U-turn scenario id {scenarioId}, got {snapshot.ScenarioId ?? "null"}.");
    }

    if (snapshot.TotalObjectiveCount != 10)
    {
        throw new InvalidOperationException(
            $"Expected Slalom/U-turn objective count 10, got {snapshot.TotalObjectiveCount}.");
    }

    if (snapshot.RoutePoints.Count != 10)
    {
        throw new InvalidOperationException(
            $"Expected Slalom/U-turn route point count 10, got {snapshot.RoutePoints.Count}.");
    }

    if (snapshot.WorldObjects.Count < 38)
    {
        throw new InvalidOperationException(
            $"Expected Slalom/U-turn world object count >= 38, got {snapshot.WorldObjects.Count}.");
    }

    if (taskManager.CurrentTask is null)
    {
        throw new InvalidOperationException("Slalom/U-turn package start should apply first task.");
    }

    controller.StopScenario("slalom u-turn package smoke completed");
}

static void RequireScenarioObjectType(RuntimeScenarioSnapshot snapshot, string type)
{
    var count = snapshot.WorldObjects.Count(x =>
        string.Equals(x.Type, type, StringComparison.OrdinalIgnoreCase));

    Console.WriteLine($"  RequireType[{type}] : {count}");

    if (count <= 0)
    {
        throw new InvalidOperationException(
            $"Expected at least one Slalom/U-turn world object with Type={type}.");
    }
}

static IConfiguration BuildRuntimeScenarioControllerConfig(string? scenarioId = null)
{
    var values = new Dictionary<string, string?>
    {
        ["ScenarioRuntime:Enabled"] = "true",
        ["ScenarioRuntime:AutoApplyFirstTarget"] = "true",
        ["ScenarioRuntime:AutoAdvanceObjectives"] = "true",
        ["ScenarioRuntime:ClearTaskOnCompletion"] = "true",
        ["ScenarioRuntime:ClearTaskOnStop"] = "true",
        ["ScenarioRuntime:UseDistanceTrackerForAdvance"] = "true",
        ["ScenarioRuntime:SettleSeconds"] = "0",
        ["ScenarioRuntime:MaxArrivalSpeedMps"] = "999",
        ["ScenarioRuntime:MaxArrivalYawRateDegPerSec"] = "999",
        ["ScenarioRuntime:DefaultToleranceMeters"] = "1.0",
        ["ScenarioRuntime:EvaluateJudgeEveryTick"] = "true",
        ["Runtime:TelemetrySummary:VehicleId"] = "hydronom-scenario-smoke"
    };

    if (!string.IsNullOrWhiteSpace(scenarioId))
    {
        values["ScenarioRuntime:ScenarioId"] = scenarioId.Trim();
    }

    return new ConfigurationBuilder()
        .AddInMemoryCollection(values)
        .Build();
}

static async Task<string> CreateTemporaryScenarioPackageFromLegacyJsonAsync(
    string legacyScenarioPath,
    string packageId,
    string? packageRootOverride = null)
{
    var packageRoot = packageRootOverride is null
        ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "ScenarioPackageSmoke"))
        : Path.GetFullPath(packageRootOverride);

    var packagePath = Path.GetFullPath(Path.Combine(packageRoot, packageId));

    if (Directory.Exists(packagePath))
    {
        Directory.Delete(packagePath, recursive: true);
    }

    var objectsPath = Path.Combine(packagePath, "objects");

    Directory.CreateDirectory(objectsPath);

    var rawJson = await File.ReadAllTextAsync(legacyScenarioPath);
    var root = JsonNode.Parse(rawJson)?.AsObject()
        ?? throw new InvalidOperationException("Legacy scenario JSON root should be an object.");

    var objectsNode = CloneRequiredJsonProperty(root, "objects");
    var objectivesNode = CloneRequiredJsonProperty(root, "objectives");
    var judgeNode = CloneOptionalJsonProperty(root, "judge");
    var faultInjectionsNode = CloneOptionalJsonProperty(root, "faultInjections");

    RemoveJsonPropertyIgnoreCase(root, "objects");
    RemoveJsonPropertyIgnoreCase(root, "objectives");
    RemoveJsonPropertyIgnoreCase(root, "judge");
    RemoveJsonPropertyIgnoreCase(root, "faultInjections");

    await WriteJsonNodeAsync(Path.Combine(packagePath, "scenario.json"), root);
    await WriteJsonNodeAsync(Path.Combine(objectsPath, "mission_objects.json"), objectsNode);
    await WriteJsonNodeAsync(Path.Combine(packagePath, "objectives.json"), objectivesNode);

    if (judgeNode is not null)
    {
        await WriteJsonNodeAsync(Path.Combine(packagePath, "judge.json"), judgeNode);
    }

    if (faultInjectionsNode is not null)
    {
        await WriteJsonNodeAsync(Path.Combine(packagePath, "fault_injections.json"), faultInjectionsNode);
    }

    var metadataNode = new JsonObject
    {
        ["tags"] = new JsonObject
        {
            ["scenario.packageSmoke"] = "true",
            ["scenario.packageSmokeSource"] = Path.GetFileName(legacyScenarioPath)
        }
    };

    await WriteJsonNodeAsync(Path.Combine(packagePath, "metadata.json"), metadataNode);

    return packagePath;
}

static JsonNode CloneRequiredJsonProperty(JsonObject root, string propertyName)
{
    var node = CloneOptionalJsonProperty(root, propertyName);

    if (node is null)
    {
        throw new InvalidOperationException($"Required scenario JSON property not found: {propertyName}");
    }

    return node;
}

static JsonNode? CloneOptionalJsonProperty(JsonObject root, string propertyName)
{
    foreach (var pair in root)
    {
        if (string.Equals(pair.Key, propertyName, StringComparison.OrdinalIgnoreCase))
        {
            return pair.Value?.DeepClone();
        }
    }

    return null;
}

static void RemoveJsonPropertyIgnoreCase(JsonObject root, string propertyName)
{
    var keys = root
        .Select(x => x.Key)
        .Where(x => string.Equals(x, propertyName, StringComparison.OrdinalIgnoreCase))
        .ToArray();

    foreach (var key in keys)
    {
        root.Remove(key);
    }
}

static async Task WriteJsonNodeAsync(string path, JsonNode node)
{
    var directory = Path.GetDirectoryName(path);

    if (!string.IsNullOrWhiteSpace(directory))
    {
        Directory.CreateDirectory(directory);
    }

    await File.WriteAllTextAsync(
        path,
        node.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true
        }));
}

static void RunScenarioMissionAdapterSmokeTest(
    Hydronom.Core.Scenarios.Models.ScenarioDefinition scenario)
{
    var adapter = new ScenarioMissionAdapter();

    var plan = adapter.BuildPlan(scenario);

    Console.WriteLine();
    Console.WriteLine("Scenario mission adapter report:");
    Console.WriteLine($"  ScenarioId        : {plan.ScenarioId}");
    Console.WriteLine($"  ScenarioName      : {plan.ScenarioName}");
    Console.WriteLine($"  VehicleId         : {plan.VehicleId}");
    Console.WriteLine($"  VehiclePlatform   : {plan.VehiclePlatform}");
    Console.WriteLine($"  TargetCount       : {plan.Targets.Count}");
    Console.WriteLine($"  MinimumScore      : {plan.MinimumSuccessScore}");
    Console.WriteLine($"  HasTargets        : {plan.HasTargets}");

    if (!plan.HasTargets)
    {
        throw new InvalidOperationException("Scenario mission plan should contain targets.");
    }

    if (plan.Targets.Count != scenario.Objectives.Count)
    {
        throw new InvalidOperationException(
            $"Expected mission target count to match objective count. Targets={plan.Targets.Count}, Objectives={scenario.Objectives.Count}");
    }

    var first = plan.FirstTarget;

    if (first is null)
    {
        throw new InvalidOperationException("Scenario mission plan should expose first target.");
    }

    Console.WriteLine("  First target:");
    Console.WriteLine($"    ObjectiveId    : {first.ObjectiveId}");
    Console.WriteLine($"    TargetObjectId : {first.TargetObjectId}");
    Console.WriteLine($"    Target         : ({first.Target.X:F2}, {first.Target.Y:F2}, {first.Target.Z:F2})");
    Console.WriteLine($"    Tolerance      : {first.ToleranceMeters:F2}");
    Console.WriteLine($"    TaskName       : {first.TaskName}");

    if (string.IsNullOrWhiteSpace(first.ObjectiveId))
    {
        throw new InvalidOperationException("First scenario mission target objective id should not be empty.");
    }

    if (string.IsNullOrWhiteSpace(first.TargetObjectId))
    {
        throw new InvalidOperationException("First scenario mission target object id should not be empty.");
    }

    if (!double.IsFinite(first.Target.X) ||
        !double.IsFinite(first.Target.Y) ||
        !double.IsFinite(first.Target.Z))
    {
        throw new InvalidOperationException("First scenario mission target Vec3 should be finite.");
    }

    if (first.ToleranceMeters <= 0.0)
    {
        throw new InvalidOperationException("First scenario mission target tolerance should be positive.");
    }

    var task = adapter.ToTaskDefinition(first);

    Console.WriteLine("  First task:");
    Console.WriteLine($"    Name           : {task.Name}");
    Console.WriteLine($"    Target         : {FormatVec3(task.Target)}");
    Console.WriteLine($"    Waypoints      : {task.Waypoints.Count}");
    Console.WriteLine($"    HoldOnArrive   : {task.HoldOnArrive}");
    Console.WriteLine($"    HasTarget      : {task.HasTarget}");

    if (string.IsNullOrWhiteSpace(task.Name))
    {
        throw new InvalidOperationException("TaskDefinition name should not be empty.");
    }

    if (task.Target is null)
    {
        throw new InvalidOperationException("TaskDefinition.Target should be Vec3 for GoTo target.");
    }

    if (!task.HasTarget)
    {
        throw new InvalidOperationException("TaskDefinition should report HasTarget=true.");
    }

    if (task.Waypoints.Count != 1)
    {
        throw new InvalidOperationException($"Expected first task to contain exactly one waypoint, got {task.Waypoints.Count}.");
    }

    if (!Vec3AlmostEquals(task.Target.Value, first.Target))
    {
        throw new InvalidOperationException("TaskDefinition.Target does not match first scenario mission target.");
    }

    var routeTask = adapter.ToRouteTaskDefinition(plan);

    Console.WriteLine("  Route task:");
    Console.WriteLine($"    Name           : {routeTask.Name}");
    Console.WriteLine($"    Target         : {FormatVec3(routeTask.Target)}");
    Console.WriteLine($"    Waypoints      : {routeTask.Waypoints.Count}");
    Console.WriteLine($"    HoldOnArrive   : {routeTask.HoldOnArrive}");
    Console.WriteLine($"    Loop           : {routeTask.Loop}");
    Console.WriteLine($"    HasTarget      : {routeTask.HasTarget}");

    if (routeTask.Waypoints.Count != plan.Targets.Count)
    {
        throw new InvalidOperationException(
            $"Route task waypoint count should match mission target count. Waypoints={routeTask.Waypoints.Count}, Targets={plan.Targets.Count}");
    }

    if (!routeTask.HasTarget)
    {
        throw new InvalidOperationException("Route task should report HasTarget=true.");
    }

    var taskManager = new InMemoryScenarioTaskManager();

    var applied = adapter.ApplyFirstTarget(plan, taskManager);

    if (taskManager.CurrentTask is null)
    {
        throw new InvalidOperationException("ApplyFirstTarget should set task manager CurrentTask.");
    }

    if (taskManager.SetTaskCount != 1)
    {
        throw new InvalidOperationException($"Expected task manager SetTask count 1, got {taskManager.SetTaskCount}.");
    }

    if (!string.Equals(applied.ObjectiveId, first.ObjectiveId, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Applied first target does not match plan first target.");
    }

    if (taskManager.CurrentTask.Target is null)
    {
        throw new InvalidOperationException("Applied task should contain Vec3 target.");
    }

    if (!Vec3AlmostEquals(taskManager.CurrentTask.Target.Value, first.Target))
    {
        throw new InvalidOperationException("Applied task target does not match first scenario mission target.");
    }
}

static void RunRuntimeScenarioExecutionHostSmokeTest(
    Hydronom.Core.Scenarios.Models.ScenarioDefinition scenario)
{
    var adapter = new ScenarioMissionAdapter();
    var plan = adapter.BuildPlan(scenario);

    if (!plan.HasTargets)
    {
        throw new InvalidOperationException("Runtime scenario execution host test requires mission targets.");
    }

    var taskManager = new InMemoryScenarioTaskManager();

    var options = new RuntimeScenarioExecutionOptions
    {
        AutoApplyFirstTarget = true,
        AutoAdvanceObjectives = true,
        ClearTaskOnCompletion = true,
        ClearTaskOnStop = true,
        UseDistanceTrackerForAdvance = true,

        // Smoke testte state doğrudan waypoint'e taşındığı için bekleme süresi sıfırlanır.
        SettleSeconds = 0.0,

        // Bu test dinamik frenleme testi değildir.
        // Amaç objective/task geçiş hattını izole biçimde doğrulamaktır.
        MaxArrivalSpeedMps = 999.0,
        MaxArrivalYawRateDegPerSec = 999.0,

        DefaultToleranceMeters = 1.0,
        EvaluateJudgeEveryTick = true
    };

    var session = new RuntimeScenarioSession(plan);

    var host = new RuntimeScenarioExecutionHost(
        session,
        taskManager,
        options,
        adapter);

    var initialState = CreateScenarioSmokeVehicleState(
        x: 0.0,
        y: 0.0,
        z: 0.0,
        yawDeg: 0.0);

    var startResult = host.Start(initialState);

    Console.WriteLine();
    Console.WriteLine("Runtime scenario execution host report:");
    Console.WriteLine($"  StartState          : {startResult.SessionState}");
    Console.WriteLine($"  StartCurrentObj     : {startResult.CurrentObjectiveId}");
    Console.WriteLine($"  StartAppliedTask    : {startResult.AppliedNewTask}");
    Console.WriteLine($"  TaskSetCount        : {taskManager.SetTaskCount}");
    Console.WriteLine($"  CurrentTask         : {taskManager.CurrentTask?.Name ?? "null"}");

    if (session.State != RuntimeScenarioSessionState.Running)
    {
        throw new InvalidOperationException($"Expected runtime scenario session state Running after start, got {session.State}.");
    }

    if (taskManager.CurrentTask is null)
    {
        throw new InvalidOperationException("Runtime scenario host should apply first target task on start.");
    }

    if (taskManager.SetTaskCount != 1)
    {
        throw new InvalidOperationException($"Expected first task to be applied once on start, got {taskManager.SetTaskCount}.");
    }

    var orderedTargets = plan.Targets
        .OrderBy(x => x.Order)
        .ThenBy(x => x.ObjectiveId, StringComparer.OrdinalIgnoreCase)
        .ToList();

    if (orderedTargets.Count != scenario.Objectives.Count)
    {
        throw new InvalidOperationException(
            $"Expected ordered target count to match objective count. Targets={orderedTargets.Count}, Objectives={scenario.Objectives.Count}");
    }

    for (var i = 0; i < orderedTargets.Count; i++)
    {
        var target = orderedTargets[i];

        var stateAtTarget = CreateScenarioSmokeVehicleState(
            x: target.Target.X,
            y: target.Target.Y,
            z: target.Target.Z,
            yawDeg: 0.0);

        var tick = host.Tick(stateAtTarget);

        Console.WriteLine($"  Tick {i + 1}:");
        Console.WriteLine($"    TargetObjective   : {target.ObjectiveId}");
        Console.WriteLine($"    CompletedObjective: {tick.CompletedObjectiveId ?? "null"}");
        Console.WriteLine($"    CurrentObjective  : {tick.CurrentObjectiveId ?? "null"}");
        Console.WriteLine($"    AppliedNewTask    : {tick.AppliedNewTask}");
        Console.WriteLine($"    ObjectiveCompleted: {tick.ObjectiveCompleted}");
        Console.WriteLine($"    AllCompleted      : {tick.AllObjectivesCompleted}");
        Console.WriteLine($"    DistanceXY        : {tick.DistanceToCurrentTargetMeters:F3}");
        Console.WriteLine($"    Distance3D        : {tick.Distance3DToCurrentTargetMeters:F3}");
        Console.WriteLine($"    SessionState      : {tick.SessionState}");
        Console.WriteLine($"    CurrentTask       : {taskManager.CurrentTask?.Name ?? "null"}");

        if (!tick.ObjectiveCompleted)
        {
            throw new InvalidOperationException($"Expected objective {target.ObjectiveId} to be completed.");
        }

        if (!string.Equals(tick.CompletedObjectiveId, target.ObjectiveId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Expected completed objective {target.ObjectiveId}, got {tick.CompletedObjectiveId ?? "null"}.");
        }

        if (!session.CompletedObjectiveIds.Contains(target.ObjectiveId, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Session should contain completed objective {target.ObjectiveId}.");
        }

        var isLastTarget = i == orderedTargets.Count - 1;

        if (!isLastTarget)
        {
            var nextTarget = orderedTargets[i + 1];

            if (!string.Equals(session.CurrentObjectiveId, nextTarget.ObjectiveId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Expected current objective to advance to {nextTarget.ObjectiveId}, got {session.CurrentObjectiveId ?? "null"}.");
            }

            if (taskManager.CurrentTask is null)
            {
                throw new InvalidOperationException("Task manager should contain next objective task before final completion.");
            }

            if (taskManager.CurrentTask.Target is null)
            {
                throw new InvalidOperationException("Next objective task should contain Vec3 target.");
            }

            if (!Vec3AlmostEquals(taskManager.CurrentTask.Target.Value, nextTarget.Target))
            {
                throw new InvalidOperationException(
                    $"Current task target does not match next mission target {nextTarget.ObjectiveId}.");
            }
        }
    }

    Console.WriteLine("  Final session:");
    Console.WriteLine($"    State             : {session.State}");
    Console.WriteLine($"    CompletedCount    : {session.CompletedObjectiveIds.Count}/{orderedTargets.Count}");
    Console.WriteLine($"    CurrentObjective  : {session.CurrentObjectiveId ?? "null"}");
    Console.WriteLine($"    SetTaskCount      : {taskManager.SetTaskCount}");
    Console.WriteLine($"    ClearTaskCount    : {taskManager.ClearTaskCount}");
    Console.WriteLine($"    LastReportNull    : {session.LastReport is null}");
    Console.WriteLine($"    Summary           : {session.Summary}");

    if (session.State != RuntimeScenarioSessionState.Completed)
    {
        throw new InvalidOperationException($"Expected runtime scenario session Completed, got {session.State}.");
    }

    if (session.CompletedObjectiveIds.Count != orderedTargets.Count)
    {
        throw new InvalidOperationException(
            $"Expected all objectives completed. Completed={session.CompletedObjectiveIds.Count}, Total={orderedTargets.Count}");
    }

    if (session.CurrentObjectiveId is not null)
    {
        throw new InvalidOperationException($"Expected CurrentObjectiveId null after completion, got {session.CurrentObjectiveId}.");
    }

    if (taskManager.CurrentTask is not null)
    {
        throw new InvalidOperationException("Expected CurrentTask null after scenario completion.");
    }

    if (taskManager.ClearTaskCount < 1)
    {
        throw new InvalidOperationException("Expected task manager ClearTask to be called after scenario completion.");
    }

    if (session.LastReport is null)
    {
        throw new InvalidOperationException("Expected runtime scenario host to keep last judge report.");
    }

    if (session.LastReport.TotalObjectiveCount != scenario.Objectives.Count)
    {
        throw new InvalidOperationException(
            $"Expected last report total objective count to match scenario. TotalInReport={session.LastReport.TotalObjectiveCount}, ScenarioTotal={scenario.Objectives.Count}");
    }

    if (session.LastReport.CompletedObjectiveCount < 1)
    {
        throw new InvalidOperationException(
            $"Expected last report to confirm at least one completed objective on final evaluation. Completed={session.LastReport.CompletedObjectiveCount}");
    }
}

static void RunSingleEvaluationSmokeTest(
    Hydronom.Core.Scenarios.Models.ScenarioDefinition scenario,
    RuntimeScenarioTestRunner runner)
{
    var now = DateTime.UtcNow;

    var nearFirstWaypoint = new RuntimeScenarioVehicleState
    {
        VehicleId = scenario.VehicleId,
        TimestampUtc = now,
        X = 12.0,
        Y = 4.0,
        Z = 0.0,
        YawDeg = 0.0,
        Vx = 0.0,
        Vy = 0.0,
        Vz = 0.0
    };

    var report = runner.RunSingleEvaluation(
        scenario,
        nearFirstWaypoint,
        new RuntimeScenarioTestOptions
        {
            CurrentObjectiveId = "reach_wp_1",
            StartedUtc = now.AddSeconds(-10),
            TimestampUtc = now
        });

    Console.WriteLine();
    Console.WriteLine("Single evaluation report:");
    PrintReport(report);

    if (report.TotalObjectiveCount != scenario.Objectives.Count)
    {
        throw new InvalidOperationException("Report objective count does not match scenario objective count.");
    }

    if (report.CompletedObjectiveCount < 1)
    {
        throw new InvalidOperationException("Expected at least first waypoint objective to be completed.");
    }

    if (report.Score <= 0.0)
    {
        throw new InvalidOperationException("Expected positive score after reaching first waypoint.");
    }

    if (!string.Equals(report.FinalObjectiveId, "reach_wp_2", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Expected next/final objective to be reach_wp_2, got {report.FinalObjectiveId}.");
    }
}

static void RunTimelineEvaluationSmokeTest(
    Hydronom.Core.Scenarios.Models.ScenarioDefinition scenario,
    RuntimeScenarioTestRunner runner)
{
    var start = DateTime.UtcNow;

    var timeline = new List<RuntimeScenarioVehicleState>
    {
        new()
        {
            VehicleId = scenario.VehicleId,
            TimestampUtc = start,
            X = 0.0,
            Y = 0.0,
            Z = 0.0,
            YawDeg = 0.0
        },
        new()
        {
            VehicleId = scenario.VehicleId,
            TimestampUtc = start.AddSeconds(15),
            X = 12.0,
            Y = 4.0,
            Z = 0.0,
            YawDeg = 20.0
        },
        new()
        {
            VehicleId = scenario.VehicleId,
            TimestampUtc = start.AddSeconds(30),
            X = 24.0,
            Y = -4.0,
            Z = 0.0,
            YawDeg = -20.0
        },
        new()
        {
            VehicleId = scenario.VehicleId,
            TimestampUtc = start.AddSeconds(45),
            X = 36.0,
            Y = 4.0,
            Z = 0.0,
            YawDeg = 20.0
        },
        new()
        {
            VehicleId = scenario.VehicleId,
            TimestampUtc = start.AddSeconds(60),
            X = 48.0,
            Y = 0.0,
            Z = 0.0,
            YawDeg = 0.0
        }
    };

    var report = runner.RunTimelineEvaluation(
        scenario,
        timeline,
        new RuntimeScenarioTestOptions
        {
            StartedUtc = start,
            TimestampUtc = start,
            CurrentObjectiveId = "reach_wp_1"
        });

    Console.WriteLine();
    Console.WriteLine("Timeline evaluation report:");
    PrintReport(report);

    if (report.TotalObjectiveCount != scenario.Objectives.Count)
    {
        throw new InvalidOperationException("Timeline report objective count does not match scenario objective count.");
    }

    if (report.CompletedObjectiveCount != scenario.Objectives.Count)
    {
        throw new InvalidOperationException(
            $"Expected all objectives completed. Completed={report.CompletedObjectiveCount}, Total={scenario.Objectives.Count}");
    }

    if (!string.Equals(report.FinalStatus, Hydronom.Core.Scenarios.Runtime.ScenarioRunStatus.Completed, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Expected final status Completed, got {report.FinalStatus}.");
    }

    if (!string.Equals(report.JudgeStatus, Hydronom.Core.Scenarios.Judging.ScenarioJudgeStatus.Success, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Expected judge status Success, got {report.JudgeStatus}.");
    }

    if (report.Score < scenario.MinimumSuccessScore)
    {
        throw new InvalidOperationException(
            $"Expected score >= minimum success score. Score={report.Score}, Minimum={scenario.MinimumSuccessScore}");
    }

    if (Math.Abs(report.CompletionRatio - 1.0) > 0.0001)
    {
        throw new InvalidOperationException($"Expected completion ratio 1.0, got {report.CompletionRatio}");
    }
}

static ScenarioExecutionResult RunKinematicExecutionSmokeTest(
    Hydronom.Core.Scenarios.Models.ScenarioDefinition scenario)
{
    var executor = new ScenarioKinematicExecutor();

    var result = executor.Execute(
        scenario,
        new ScenarioExecutionOptions
        {
            DtSeconds = 0.2,
            CruiseSpeedMetersPerSecond = 1.5,
            VerticalSpeedMetersPerSecond = 0.5,
            MaxDurationSeconds = 300.0,
            KeepTimelineSamples = true,
            MaxStoredTimelineSamples = 5000
        });

    Console.WriteLine();
    Console.WriteLine("Kinematic execution report:");
    Console.WriteLine($"  RunId              : {result.RunId}");
    Console.WriteLine($"  FinalStatus        : {result.FinalStatus}");
    Console.WriteLine($"  IsSuccess          : {result.IsSuccess}");
    Console.WriteLine($"  IsTimedOut         : {result.IsTimedOut}");
    Console.WriteLine($"  SimElapsedSeconds  : {result.SimulatedElapsedSeconds}");
    Console.WriteLine($"  TickCount          : {result.TickCount}");
    Console.WriteLine($"  TimelineSamples    : {result.Timeline.Count}");
    PrintReport(result.Report);

    if (!result.IsSuccess)
    {
        throw new InvalidOperationException($"Expected kinematic execution success. Summary={result.Summary}");
    }

    if (result.IsTimedOut)
    {
        throw new InvalidOperationException("Kinematic execution should not time out.");
    }

    if (result.Timeline.Count == 0)
    {
        throw new InvalidOperationException("Expected kinematic executor to keep timeline samples.");
    }

    if (result.Report.CompletedObjectiveCount != scenario.Objectives.Count)
    {
        throw new InvalidOperationException(
            $"Expected kinematic executor to complete all objectives. Completed={result.Report.CompletedObjectiveCount}, Total={scenario.Objectives.Count}");
    }

    if (!string.Equals(result.Report.FinalStatus, Hydronom.Core.Scenarios.Runtime.ScenarioRunStatus.Completed, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Expected report final status Completed, got {result.Report.FinalStatus}.");
    }

    if (!string.Equals(result.Report.JudgeStatus, Hydronom.Core.Scenarios.Judging.ScenarioJudgeStatus.Success, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Expected report judge status Success, got {result.Report.JudgeStatus}.");
    }

    return result;
}

static void RunScenarioExecutionTelemetrySmokeTest(ScenarioExecutionResult executionResult)
{
    var projector = new ScenarioExecutionTelemetryProjector();

    var timelineSummaries = projector.ProjectTimeline(executionResult);
    var finalSummary = projector.ProjectFinalSummary(executionResult);

    Console.WriteLine();
    Console.WriteLine("Scenario execution telemetry report:");
    Console.WriteLine($"  TimelineTelemetryCount : {timelineSummaries.Count}");
    Console.WriteLine($"  FinalRuntimeId         : {finalSummary.RuntimeId}");
    Console.WriteLine($"  FinalVehicleId         : {finalSummary.VehicleId}");
    Console.WriteLine($"  FinalOverallHealth     : {finalSummary.OverallHealth}");
    Console.WriteLine($"  FinalHasState          : {finalSummary.HasState}");
    Console.WriteLine($"  FinalStateX            : {finalSummary.StateX}");
    Console.WriteLine($"  FinalStateY            : {finalSummary.StateY}");
    Console.WriteLine($"  FinalStateZ            : {finalSummary.StateZ}");
    Console.WriteLine($"  FinalYawDeg            : {finalSummary.StateYawDeg}");
    Console.WriteLine($"  FinalSummary           : {finalSummary.Summary}");

    if (timelineSummaries.Count == 0)
    {
        throw new InvalidOperationException("Expected timeline telemetry summaries.");
    }

    if (!string.Equals(finalSummary.RuntimeId, "hydronom_scenario_executor", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Expected RuntimeId hydronom_scenario_executor, got {finalSummary.RuntimeId}.");
    }

    if (!finalSummary.HasState)
    {
        throw new InvalidOperationException("Expected final telemetry summary to contain state.");
    }

    if (!string.Equals(finalSummary.OverallHealth, "Healthy", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Expected final telemetry health Healthy, got {finalSummary.OverallHealth}.");
    }

    if (Math.Abs(finalSummary.StateX - executionResult.Report.FinalVehicleX) > 0.0001)
    {
        throw new InvalidOperationException("Final telemetry StateX does not match report final X.");
    }

    if (Math.Abs(finalSummary.StateY - executionResult.Report.FinalVehicleY) > 0.0001)
    {
        throw new InvalidOperationException("Final telemetry StateY does not match report final Y.");
    }

    if (Math.Abs(finalSummary.StateZ - executionResult.Report.FinalVehicleZ) > 0.0001)
    {
        throw new InvalidOperationException("Final telemetry StateZ does not match report final Z.");
    }

    var first = timelineSummaries[0];
    var last = timelineSummaries[^1];

    if (!first.HasState || !last.HasState)
    {
        throw new InvalidOperationException("Expected first and last timeline telemetry summaries to contain state.");
    }

    if (last.AcceptedStateUpdateCount < first.AcceptedStateUpdateCount)
    {
        throw new InvalidOperationException("Telemetry accepted state update count should be monotonic.");
    }
}

static async Task RunScenarioTelemetryReplayPublisherSmokeTest(ScenarioExecutionResult executionResult)
{
    var projector = new ScenarioExecutionTelemetryProjector();
    var inMemoryPublisher = new InMemoryRuntimeTelemetryPublisher();

    var replayPublisher = new ScenarioTelemetryReplayPublisher(
        projector,
        inMemoryPublisher);

    var result = await replayPublisher.PublishTimelineAsync(
        executionResult,
        new ScenarioTelemetryReplayOptions
        {
            DelayBetweenFramesMs = 0,
            FrameStride = 2,
            PublishFinalSummary = true
        });

    Console.WriteLine();
    Console.WriteLine("Scenario telemetry replay publisher report:");
    Console.WriteLine($"  Published              : {result.Published}");
    Console.WriteLine($"  TimelineFrameCount     : {result.TimelineFrameCount}");
    Console.WriteLine($"  PublishedFrameCount    : {result.PublishedFrameCount}");
    Console.WriteLine($"  SkippedFrameCount      : {result.SkippedFrameCount}");
    Console.WriteLine($"  FrameStride            : {result.FrameStride}");
    Console.WriteLine($"  PublishedFinalSummary  : {result.PublishedFinalSummary}");
    Console.WriteLine($"  CapturedSummaries      : {inMemoryPublisher.PublishedSummaries.Count}");
    Console.WriteLine($"  Summary                : {result.Summary}");

    if (!result.Published)
    {
        throw new InvalidOperationException("Expected scenario telemetry replay to be published.");
    }

    if (result.TimelineFrameCount <= 0)
    {
        throw new InvalidOperationException("Expected replay timeline frame count to be positive.");
    }

    if (result.PublishedFrameCount <= 0)
    {
        throw new InvalidOperationException("Expected replay published frame count to be positive.");
    }

    if (!result.PublishedFinalSummary)
    {
        throw new InvalidOperationException("Expected replay publisher to publish final summary.");
    }

    if (inMemoryPublisher.PublishedSummaries.Count != result.PublishedFrameCount)
    {
        throw new InvalidOperationException(
            $"Captured summary count must match published frame count. Captured={inMemoryPublisher.PublishedSummaries.Count}, Published={result.PublishedFrameCount}");
    }

    var last = inMemoryPublisher.PublishedSummaries[^1];

    if (!string.Equals(last.RuntimeId, "hydronom_scenario_executor", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Expected last published RuntimeId hydronom_scenario_executor, got {last.RuntimeId}.");
    }

    if (!last.HasState)
    {
        throw new InvalidOperationException("Expected last published summary to contain vehicle state.");
    }

    if (!string.Equals(last.OverallHealth, "Healthy", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Expected last published health Healthy, got {last.OverallHealth}.");
    }

    if (Math.Abs(last.StateX - executionResult.Report.FinalVehicleX) > 0.0001)
    {
        throw new InvalidOperationException("Last published StateX does not match report final X.");
    }

    if (Math.Abs(last.StateY - executionResult.Report.FinalVehicleY) > 0.0001)
    {
        throw new InvalidOperationException("Last published StateY does not match report final Y.");
    }

    if (Math.Abs(last.StateZ - executionResult.Report.FinalVehicleZ) > 0.0001)
    {
        throw new InvalidOperationException("Last published StateZ does not match report final Z.");
    }
}

static void PrintReport(Hydronom.Core.Scenarios.Reports.ScenarioRunReport report)
{
    Console.WriteLine($"  ReportRunId        : {report.RunId}");
    Console.WriteLine($"  FinalStatus        : {report.FinalStatus}");
    Console.WriteLine($"  JudgeStatus        : {report.JudgeStatus}");
    Console.WriteLine($"  Score              : {report.Score}");
    Console.WriteLine($"  Penalty            : {report.Penalty}");
    Console.WriteLine($"  NetScore           : {report.NetScore}");
    Console.WriteLine($"  CompletionRatio    : {report.CompletionRatio}");
    Console.WriteLine($"  CompletedObjectives: {report.CompletedObjectiveCount}/{report.TotalObjectiveCount}");
    Console.WriteLine($"  FinalObjective     : {report.FinalObjectiveId}");
    Console.WriteLine($"  Summary            : {report.Summary}");
}

static string FormatVec3(Vec3? value)
{
    return value.HasValue
        ? $"({value.Value.X:F2}, {value.Value.Y:F2}, {value.Value.Z:F2})"
        : "null";
}

static bool Vec3AlmostEquals(Vec3 a, Vec3 b, double epsilon = 0.0001)
{
    return
        Math.Abs(a.X - b.X) <= epsilon &&
        Math.Abs(a.Y - b.Y) <= epsilon &&
        Math.Abs(a.Z - b.Z) <= epsilon;
}

static VehicleState CreateScenarioSmokeVehicleState(
    double x,
    double y,
    double z,
    double yawDeg,
    double vx = 0.0,
    double vy = 0.0,
    double vz = 0.0,
    double yawRateDegPerSec = 0.0)
{
    return new VehicleState(
        Position: new Vec3(x, y, z),
        Orientation: new Orientation(
            0.0,
            0.0,
            yawDeg),
        LinearVelocity: new Vec3(vx, vy, vz),
        AngularVelocity: new Vec3(0.0, 0.0, yawRateDegPerSec),
        LinearForce: Vec3.Zero,
        AngularTorque: Vec3.Zero
    ).Sanitized();
}

/// <summary>
/// Smoke test içinde gerçek TCP kullanmadan RuntimeTelemetrySummary yayınlarını yakalayan test publisher'ı.
/// </summary>
public sealed class InMemoryRuntimeTelemetryPublisher : IRuntimeTelemetryPublisher
{
    private readonly List<RuntimeTelemetrySummary> _publishedSummaries = new();

    public IReadOnlyList<RuntimeTelemetrySummary> PublishedSummaries => _publishedSummaries;

    public Task PublishAsync(RuntimeTelemetrySummary summary, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.CompletedTask;
        }

        _publishedSummaries.Add(summary.Sanitized());
        return Task.CompletedTask;
    }
}

/// <summary>
/// Scenario mission adapter testinde gerçek TaskManager'a bağımlı olmadan
/// ITaskManager.SetTask hattını doğrulayan küçük test implementation'ı.
/// </summary>
public sealed class InMemoryScenarioTaskManager : ITaskManager
{
    public TaskDefinition? CurrentTask { get; private set; }

    public TaskPhase Phase { get; private set; } = TaskPhase.None;

    public int SetTaskCount { get; private set; }

    public int ClearTaskCount { get; private set; }

    public int UpdateCount { get; private set; }

    public void SetTask(TaskDefinition task)
    {
        CurrentTask = task;
        Phase = TaskPhase.Active;
        SetTaskCount++;
    }

    public void Update(Insights insights, VehicleState? state = null)
    {
        if (CurrentTask is null && Phase != TaskPhase.Aborted)
            Phase = TaskPhase.None;

        UpdateCount++;
    }

    public void ClearTask()
    {
        CurrentTask = null;

        if (Phase != TaskPhase.Aborted)
            Phase = TaskPhase.None;

        ClearTaskCount++;
    }
}
sealed class DelayedScenarioLoader : IScenarioLoader
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<ScenarioDefinition> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<ScenarioDefinition> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        Entered.TrySetResult();
        return Result.Task.WaitAsync(cancellationToken);
    }
}
