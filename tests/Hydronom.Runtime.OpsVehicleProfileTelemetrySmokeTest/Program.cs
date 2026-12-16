using System.Reflection;
using System.Text.Json;
using Hydronom.Core.Domain;
using Hydronom.Runtime.Scenarios.Runtime;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Core.State.Authority;

Console.OutputEncoding = System.Text.Encoding.UTF8;

Console.WriteLine("=== Hydronom Runtime Ops Vehicle Profile Telemetry Smoke Test ===");

var runtimeAssembly = typeof(RuntimeScenarioSnapshot).Assembly;
var programType = runtimeAssembly.GetType("Program");

Assert(programType is not null, "Hydronom.Runtime Program type bulunamadı.");

var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

var snapshot = new RuntimeScenarioSnapshot
{
    Message = "ops-vehicle-profile-test",
    HasActiveScenario = true,
    IsRunning = true,
    ScenarioId = "vp4_test_scenario",
    ScenarioName = "VP4 Test Scenario",
    VehicleId = "hydronom-uuv-main",
    ScenarioVehicleId = "scenario-default-vehicle",

    VehicleProfileId = "hydronom_uuv_main_2026",
    VehiclePlatformKind = "UnderwaterVehicle",
    VehicleDisplayName = "Hydronom UUV Main 2026",
    VehicleProfileActive = true,
    VehicleIsUnderwater = true,
    VehicleIsMiniRov = false,
    VehicleHasThrusters = true,
    VehicleHasReverseAuthority = true,
    VehicleCanGenerateLateralForce = true,
    VehicleCanGenerateYawMoment = true,
    VehicleCapabilitySummary = "test capability summary",

    State = "Running",
    RunId = "run-vp4-test",
    CurrentObjectiveId = "obj-1",
    CompletedObjectiveCount = 0,
    TotalObjectiveCount = 3,
    LastDistanceToTargetMeters = 12.5,
    LastDistance3DToTargetMeters = 13.0,
    LastTickSummary = "tick ok",
    SessionSummary = "session ok",
    ActiveObjectiveTargetX = 10,
    ActiveObjectiveTargetY = 20,
    ActiveObjectiveTargetZ = -2,
    ActiveObjectiveToleranceMeters = 1.5,

    RoutePoints = new[]
    {
        new RuntimeScenarioRoutePoint
        {
            Id = "obj-1",
            Label = "Objective 1",
            ObjectiveId = "obj-1",
            Index = 0,
            X = 10,
            Y = 20,
            Z = -2,
            ToleranceMeters = 1.5,
            IsActive = true,
            IsCompleted = false
        }
    },

    WorldObjects = new[]
    {
        new RuntimeScenarioWorldObject
        {
            Id = "gate-1",
            Type = "gate",
            Kind = "gate",
            Name = "Test Gate",
            Label = "Gate 1",
            ObjectiveId = "obj-1",
            X = 10,
            Y = 20,
            Z = -2,
            Radius = 0.5,
            Width = 2.0,
            Height = 1.0,
            Color = "green",
            IsActive = true,
            IsGate = true,
            IsDetectable = true
        }
    }
};

var state = VehicleState.Zero;

var owner = new SimulationControlState("hydronom-uuv-main", allowExternalPose: true);
var initial = owner.Current;
Assert(initial.Source == VehicleStateSourceKind.Unknown && initial.Revision == 0 &&
    !initial.TryCreatePhysicsTruth(out _), "Initial placeholder must not become sensor truth.");
var builder = programType!.GetMethod("BuildRuntimeTelemetryFrame", BindingFlags.NonPublic | BindingFlags.Static)!;
Assert(builder.Invoke(null, new object?[] { snapshot, initial, now }) is null,
    "Initial placeholder produces no movement.");

var sampleTime = now.AddMilliseconds(-100);
var synthetic = state with { Position = new Vec3(1, 2, 3) };
owner.CommitSynthetic(synthetic, sampleTime);
var committed = owner.Current;
Assert(committed.Revision == 1 && committed.TryCreatePhysicsTruth(out var truth) &&
    truth.TimestampUtc == sampleTime && truth.Position == synthetic.Position &&
    truth.VehicleId == committed.VehicleId, "Diagnostic truth must use the committed state and original time.");

var telemetryFrame = InvokePrivateStatic(programType!, "BuildRuntimeTelemetryFrame", snapshot, committed, now);
using (var doc = JsonDocument.Parse(ToJson(telemetryFrame)))
{
    var root = doc.RootElement;
    Assert(root.GetProperty("poseSource").GetString() == "SyntheticPhysics" &&
        root.GetProperty("stateRevision").GetInt64() == 1 &&
        root.GetProperty("timestampUtc").GetDateTime() == sampleTime &&
        root.GetProperty("publishedUtc").GetDateTime() == now, "Synthetic movement must carry committed revision and time.");
}

var externalTime = now.AddMilliseconds(-80);
var external = synthetic with { Position = new Vec3(4, 5, 3) };
var fresh = TimeSpan.FromMilliseconds(300);
Assert(owner.TryCommitExternal(external, externalTime, now, fresh), "Fresh opt-in external pose accepted.");
Assert(owner.Current.Revision == 2 && owner.IsCurrentExternalObservation(externalTime) &&
    !owner.Current.TryCreatePhysicsTruth(out _), "External observation must never become simulated sensor truth.");
var externalFrame = InvokePrivateStatic(programType!, "BuildRuntimeTelemetryFrame", snapshot, owner.Current, now);
using (var doc = JsonDocument.Parse(ToJson(externalFrame)))
{
    var root = doc.RootElement;
    Assert(root.GetProperty("executionMode").GetString() == "Sim" &&
        root.GetProperty("poseSource").GetString() == "ExternalXYHeading" &&
        root.GetProperty("stateRevision").GetInt64() == 2 &&
        root.GetProperty("timestampUtc").GetDateTime() == externalTime &&
        root.GetProperty("publishedUtc").GetDateTime() == now, "External sample time and source must survive publication.");
}
var saved = owner.Current;
Assert(!owner.TryCommitExternal(external, externalTime, now, fresh) &&
    !owner.TryCommitExternal(external, externalTime.AddTicks(-1), now, fresh) &&
    !owner.TryCommitExternal(external, now.AddTicks(1), now, fresh) &&
    !owner.TryCommitExternal(external with { Position = new Vec3(double.NaN, 0, 0) }, now, now, fresh) &&
    owner.Current == saved, "Rejected candidates must preserve the committed state.");
var disabled = new SimulationControlState("hydronom-uuv-main", allowExternalPose: false);
Assert(!disabled.TryCommitExternal(external, externalTime, now, fresh), "External source must require opt-in.");
Assert(!owner.TryCommitExternal(external, now, now.AddSeconds(1), fresh), "Expired external pose rejected.");
owner.CommitSynthetic(synthetic, now);
Assert(owner.Current.Revision == 3 && !owner.IsCurrentExternalObservation(externalTime) &&
    !owner.TryCommitExternal(external, externalTime, now, fresh), "Cached external pose cannot reassert after simulation resumes.");
try
{
    owner.CommitSynthetic(synthetic with { Position = new Vec3(double.NaN, 0, 0) }, now.AddMilliseconds(1));
    throw new Exception("Invalid integration accepted.");
}
catch (InvalidOperationException)
{
    Assert(owner.Current.Revision == 3, "Invalid integration must not change revision.");
}
Console.WriteLine("PASS: Simulation state ownership, provenance, revision and truth isolation.");

var missionFrame = InvokePrivateStatic(
    programType!,
    "BuildRuntimeMissionStateFrame",
    snapshot,
    state,
    now,
    "hydronom-uuv-main");

var worldFrame = InvokePrivateStatic(
    programType!,
    "BuildRuntimeWorldObjectsFrame",
    snapshot,
    now,
    "hydronom-uuv-main");

AssertVehicleProfileBlock(telemetryFrame, "RuntimeTelemetry");
AssertVehicleProfileBlock(missionFrame, "RuntimeMissionState");
AssertVehicleProfileBlock(worldFrame, "RuntimeWorldObjects");

AssertJsonContains(worldFrame, "\"kind\":\"gate\"", "WorldObjects kind alanı x.Kind üzerinden gelmeli.");
AssertJsonContains(worldFrame, "\"isGate\":true", "WorldObjects isGate alanı taşınmalı.");
AssertJsonContains(worldFrame, "\"width\":2", "WorldObjects width alanı taşınmalı.");

Console.WriteLine(ToJson(telemetryFrame));
Console.WriteLine(ToJson(missionFrame));
Console.WriteLine(ToJson(worldFrame));

Console.WriteLine();
Console.ForegroundColor = ConsoleColor.Green;
Console.WriteLine("RUNTIME_OPS_VEHICLE_PROFILE_TELEMETRY_SMOKE_TEST_OK");
Console.ResetColor();

static object InvokePrivateStatic(Type type, string methodName, params object?[] args)
{
    var method = type.GetMethod(
        methodName,
        BindingFlags.NonPublic | BindingFlags.Static);

    Assert(method is not null, $"Method bulunamadı: {methodName}");

    var result = method!.Invoke(null, args);

    Assert(result is not null, $"Method null döndü: {methodName}");

    return result!;
}

static void AssertVehicleProfileBlock(object frame, string expectedType)
{
    var json = ToJson(frame);

    AssertJsonContains(frame, $"\"type\":\"{expectedType}\"", $"{expectedType} type yanlış.");
    AssertJsonContains(frame, "\"vehicleId\":\"hydronom-uuv-main\"", $"{expectedType} vehicleId yok.");
    AssertJsonContains(frame, "\"vehicleProfileId\":\"hydronom_uuv_main_2026\"", $"{expectedType} vehicleProfileId yok.");
    AssertJsonContains(frame, "\"vehiclePlatformKind\":\"UnderwaterVehicle\"", $"{expectedType} platform yok.");
    AssertJsonContains(frame, "\"vehicleDisplayName\":\"Hydronom UUV Main 2026\"", $"{expectedType} displayName yok.");
    AssertJsonContains(frame, "\"vehicleProfileActive\":true", $"{expectedType} vehicleProfileActive yok.");
    AssertJsonContains(frame, "\"vehicleIsUnderwater\":true", $"{expectedType} vehicleIsUnderwater yok.");
    AssertJsonContains(frame, "\"vehicleIsMiniRov\":false", $"{expectedType} vehicleIsMiniRov yok.");

    Assert(json.Contains("\"vehicleProfile\""), $"{expectedType} nested vehicleProfile bloğu yok.");
    Assert(json.Contains("\"capabilities\""), $"{expectedType} nested capabilities bloğu yok.");
    Assert(json.Contains("\"hasThrusters\":true"), $"{expectedType} hasThrusters yok.");
    Assert(json.Contains("\"hasReverseAuthority\":true"), $"{expectedType} hasReverseAuthority yok.");
    Assert(json.Contains("\"canGenerateLateralForce\":true"), $"{expectedType} canGenerateLateralForce yok.");
    Assert(json.Contains("\"canGenerateYawMoment\":true"), $"{expectedType} canGenerateYawMoment yok.");
}

static void AssertJsonContains(object frame, string expected, string message)
{
    var json = ToJson(frame);

    Assert(json.Contains(expected, StringComparison.Ordinal), message + $" Beklenen: {expected}");
}

static string ToJson(object value)
{
    return JsonSerializer.Serialize(value, new JsonSerializerOptions
    {
        PropertyNamingPolicy = null,
        WriteIndented = false
    });
}

static void Assert(bool condition, string message)
{
    if (condition)
        return;

    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine($"FAIL: {message}");
    Console.ResetColor();

    Environment.ExitCode = 1;
    throw new InvalidOperationException(message);
}