using System.Text.Json;
using HydronomOps.Gateway.Infrastructure.TcpIngress;
using HydronomOps.Gateway.Infrastructure.Time;
using HydronomOps.Gateway.Services.Mapping;
using HydronomOps.Gateway.Services.RuntimeOps;
using HydronomOps.Gateway.Services.State;

Console.WriteLine("=== HydronomOps Gateway Runtime Summary Ingress Smoke Test ===");
Console.WriteLine();

var stateStore = new GatewayStateStore();
var clock = new SystemClock();
var mapper = new RuntimeToGatewayMapper(clock);
var parser = new RuntimeFrameParser(stateStore, mapper);
var projection = new GatewayRuntimeOpsProjectionService();

// Retired and unknown frames must not fabricate a connected Runtime or vehicle.
foreach (var type in new[] { "FusedState", "ExternalState", "Sample", "Health", "Event", "Capability", "TwinImu", "TwinGps", "Unknown", "StreamSubscribe" })
    parser.ProcessLine(JsonSerializer.Serialize(new { type }));
var before = stateStore.GetCurrent();
Require(!before.RuntimeConnected && before.TotalMessagesReceived == 0 && before.VehicleTelemetry is null,
    "Retired/unknown frames must not create runtime observations.");

var timestampUtc = DateTime.UtcNow.AddMilliseconds(-100);

var runtimeSummary = new
{
    type = "RuntimeTelemetrySummary",
    runtimeId = "runtime-summary-ingress-test",
    timestampUtc,
    overallHealth = "Healthy",
    hasCriticalIssue = false,
    hasWarnings = false,

    sensorCount = 2,
    healthySensorCount = 2,

    fusionEngineName = "gps_imu_state_estimator",
    fusionProducedCandidate = true,
    fusionConfidence = 0.95,

    vehicleId = "RUNTIME-SUMMARY-INGRESS-001",
    hasState = true,
    stateX = 18.75,
    stateY = -6.50,
    stateZ = 0.35,
    stateYawDeg = 64.0,
    stateConfidence = 0.92,

    lastStateDecision = "Accepted",
    lastStateAccepted = true,
    acceptedStateUpdateCount = 3,
    rejectedStateUpdateCount = 0,

    summary = "Healthy: runtime summary ingress smoke test."
};

var json = JsonSerializer.Serialize(runtimeSummary);

Console.WriteLine("[1] RuntimeTelemetrySummary JSON");
Console.WriteLine(json);
Console.WriteLine();

parser.ProcessLine(json);

var state = stateStore.GetCurrent();

Console.WriteLine("[2] Gateway state after parser");
Console.WriteLine($"VehicleId              : {state.VehicleTelemetry?.VehicleId}");
Console.WriteLine($"Runtime connected      : {state.RuntimeConnected}");
Console.WriteLine($"Total ingress messages : {state.TotalMessagesReceived}");
Console.WriteLine($"Has vehicle telemetry  : {state.VehicleTelemetry is not null}");
Console.WriteLine($"Has sensor state       : {state.SensorState is not null}");
Console.WriteLine($"Has diagnostics state  : {state.DiagnosticsState is not null}");
Console.WriteLine();

Require(state.RuntimeConnected, "RuntimeConnected true olmalı.");
Require(state.TotalMessagesReceived == 1, "Ingress message count 1 olmalı.");
Require(state.VehicleTelemetry is null, "Health summary must not fabricate vehicle telemetry.");
Require(state.SensorState is not null, "Sensor state oluşmalı.");
Require(state.DiagnosticsState is not null, "Diagnostics state oluşmalı.");

var movement = new
{
    type = "RuntimeTelemetry",
    vehicleId = "RUNTIME-SUMMARY-INGRESS-001",
    timestampUtc,
    x = 18.75,
    y = -6.50,
    z = 0.35,
    yawDeg = 64.0,
    headingDeg = 64.0,
    vx = 1.5,
    vy = -0.25,
    vz = 0.1,
    yawRateDeg = 2.0
};
parser.ProcessLine(JsonSerializer.Serialize(movement));
Require(stateStore.GetCurrent().VehicleTelemetry is not null, "Actual movement telemetry must create vehicle telemetry.");
// A subsequent summary with distinct pose fields must not overwrite movement.
parser.ProcessLine(JsonSerializer.Serialize(runtimeSummary with { stateX = 999.0, stateY = 999.0 }));
state = stateStore.GetCurrent();
Require(state.TotalMessagesReceived == 3, "Only the three legitimate runtime frames count.");
var vehicle = state.VehicleTelemetry!;

Console.WriteLine("[3] Vehicle telemetry from movement frame");
Console.WriteLine($"VehicleId : {vehicle.VehicleId}");
Console.WriteLine($"Pose      : X={vehicle.X:F3}, Y={vehicle.Y:F3}, Z={vehicle.Z:F3}, Yaw={vehicle.YawDeg:F3}");
Console.WriteLine($"Heading   : {vehicle.HeadingDeg:F3}");
Console.WriteLine($"Origin    : {vehicle.Fields?["origin"]}");
Console.WriteLine();

Require(vehicle.VehicleId == "RUNTIME-SUMMARY-INGRESS-001", "Vehicle id movement frame’den gelmeli.");
Require(Math.Abs(vehicle.X - 18.75) < 0.001, "Vehicle X doğru map edilmeli.");
Require(Math.Abs(vehicle.Y - -6.50) < 0.001, "Vehicle Y doğru map edilmeli.");
Require(Math.Abs(vehicle.Z - 0.35) < 0.001, "Vehicle Z doğru map edilmeli.");
Require(Math.Abs(vehicle.YawDeg - 64.0) < 0.001, "Vehicle yaw doğru map edilmeli.");
Require(Math.Abs(vehicle.HeadingDeg - 64.0) < 0.001, "Heading yaw ile eşlenmeli.");
Require(vehicle.Fields is not null && vehicle.Fields["origin"] == "runtime-telemetry", "Vehicle telemetry must retain movement origin.");
Require(Math.Abs(vehicle.Vx - 1.5) < 0.001 && Math.Abs(vehicle.Vy + 0.25) < 0.001 &&
        Math.Abs(vehicle.Vz - 0.1) < 0.001 && Math.Abs(vehicle.YawRateDeg - 2.0) < 0.001,
        "Health summary must not overwrite velocities or yaw rate.");

var sensor = state.SensorState!;

Console.WriteLine("[4] Sensor state from runtime summary");
Console.WriteLine($"SensorName   : {sensor.SensorName}");
Console.WriteLine($"SensorType   : {sensor.SensorType}");
Console.WriteLine($"Source       : {sensor.Source}");
Console.WriteLine($"Backend      : {sensor.Backend}");
Console.WriteLine($"IsEnabled    : {sensor.IsEnabled}");
Console.WriteLine($"IsHealthy    : {sensor.IsHealthy}");
Console.WriteLine($"LastError    : {sensor.LastError}");
Console.WriteLine();

Require(sensor.VehicleId == "RUNTIME-SUMMARY-INGRESS-001", "Sensor state vehicle id doğru olmalı.");
Require(sensor.SensorName == "RuntimeSensorSummary", "Sensor name RuntimeSensorSummary olmalı.");
Require(sensor.SensorType == "runtime-summary", "Sensor type runtime-summary olmalı.");
Require(sensor.Source == "csharp-primary-runtime", "Sensor source csharp-primary-runtime olmalı.");
Require(sensor.Backend == "runtime-diagnostics", "Sensor backend runtime-diagnostics olmalı.");
Require(sensor.IsEnabled, "Sensor summary enabled olmalı.");
Require(sensor.IsHealthy, "Sensor summary healthy olmalı.");
Require(sensor.Provenance == "Unclassified" && !sensor.IsSimulated && !sensor.IsReplay,
    "Legacy v1 summary provenance olmadan Unclassified kalmalı.");
Require(sensor.LastError is null, "Healthy runtime summary sensor last error üretmemeli.");

var diagnostics = state.DiagnosticsState!;

Console.WriteLine("[5] Diagnostics state from runtime summary");
Console.WriteLine($"GatewayStatus         : {diagnostics.GatewayStatus}");
Console.WriteLine($"RuntimeConnected      : {diagnostics.RuntimeConnected}");
Console.WriteLine($"LastRuntimeMessageUtc : {diagnostics.LastRuntimeMessageUtc:O}");
Console.WriteLine($"LastError             : {diagnostics.LastError}");
Console.WriteLine();

Require(diagnostics.GatewayStatus == "Healthy", "Diagnostics GatewayStatus runtime overall health olmalı.");
Require(diagnostics.RuntimeConnected, "Diagnostics RuntimeConnected true olmalı.");
Require(diagnostics.LastError is null, "Healthy runtime summary diagnostics last error üretmemeli.");

var telemetrySummary = projection.BuildTelemetrySummary(state);

Console.WriteLine("[6] Runtime ops telemetry projection");
Console.WriteLine($"RuntimeId           : {telemetrySummary.RuntimeId}");
Console.WriteLine($"OverallHealth       : {telemetrySummary.OverallHealth}");
Console.WriteLine($"RuntimeConnected    : {telemetrySummary.RuntimeConnected}");
Console.WriteLine($"VehicleId           : {telemetrySummary.VehicleId}");
Console.WriteLine($"HasVehicleTelemetry : {telemetrySummary.HasVehicleTelemetry}");
Console.WriteLine($"Pose                : X={telemetrySummary.X:F3}, Y={telemetrySummary.Y:F3}, Z={telemetrySummary.Z:F3}, Yaw={telemetrySummary.YawDeg:F3}");
Console.WriteLine($"SensorHealthy       : {telemetrySummary.SensorHealthy}");
Console.WriteLine($"Summary             : {telemetrySummary.Summary}");
Console.WriteLine();

Require(telemetrySummary.OverallHealth == "Healthy", "Projection overall health Healthy olmalı.");
Require(telemetrySummary.RuntimeConnected, "Projection runtime connected true olmalı.");
Require(telemetrySummary.VehicleId == "RUNTIME-SUMMARY-INGRESS-001", "Projection vehicle id doğru olmalı.");
Require(telemetrySummary.HasVehicleTelemetry, "Projection has vehicle telemetry true olmalı.");
Require(Math.Abs(telemetrySummary.X - 18.75) < 0.001, "Projection X doğru olmalı.");
Require(Math.Abs(telemetrySummary.Y - -6.50) < 0.001, "Projection Y doğru olmalı.");
Require(Math.Abs(telemetrySummary.YawDeg - 64.0) < 0.001, "Projection yaw doğru olmalı.");
Require(telemetrySummary.SensorHealthy, "Projection sensor healthy true olmalı.");

var runtimeDiagnostics = projection.BuildDiagnostics(state);

Console.WriteLine("[7] Runtime ops diagnostics projection");
Console.WriteLine($"OverallHealth       : {runtimeDiagnostics.OverallHealth}");
Console.WriteLine($"HasCriticalIssue    : {runtimeDiagnostics.HasCriticalIssue}");
Console.WriteLine($"HasWarnings         : {runtimeDiagnostics.HasWarnings}");
Console.WriteLine($"RuntimeConnected    : {runtimeDiagnostics.RuntimeConnected}");
Console.WriteLine($"HasVehicleTelemetry : {runtimeDiagnostics.HasVehicleTelemetry}");
Console.WriteLine($"HasSensorState      : {runtimeDiagnostics.HasSensorState}");
Console.WriteLine($"HasDiagnosticsState : {runtimeDiagnostics.HasDiagnosticsState}");
Console.WriteLine($"Issue count         : {runtimeDiagnostics.Issues.Count}");
Console.WriteLine($"Summary             : {runtimeDiagnostics.Summary}");
Console.WriteLine();

Require(runtimeDiagnostics.OverallHealth == "Healthy", "Diagnostics projection health Healthy olmalı.");
Require(!runtimeDiagnostics.HasCriticalIssue, "Diagnostics projection critical issue olmamalı.");
Require(!runtimeDiagnostics.HasWarnings, "Diagnostics projection warning olmamalı.");
Require(runtimeDiagnostics.RuntimeConnected, "Diagnostics projection runtime connected true olmalı.");
Require(runtimeDiagnostics.HasVehicleTelemetry, "Diagnostics projection vehicle telemetry true olmalı.");
Require(runtimeDiagnostics.HasSensorState, "Diagnostics projection sensor state true olmalı.");
Require(runtimeDiagnostics.HasDiagnosticsState, "Diagnostics projection diagnostics state true olmalı.");
Require(runtimeDiagnostics.Issues.Count == 0, "Diagnostics projection issue count 0 olmalı.");

Require(vehicle.Fields!["runtime.poseSource"] == "Unknown", "Legacy movement stays unclassified.");
var sampleTime = DateTime.UtcNow;
var tagged = new { type = "RuntimeTelemetry", movement.vehicleId, timestampUtc = sampleTime,
    executionMode = "Sim", poseSource = "ExternalXYHeading", stateRevision = 2L, frameId = "map", x = 4.0, y = 2.0, z = 0.0, headingDeg = 9.0 };
parser.ProcessLine(JsonSerializer.Serialize(tagged));
var first = stateStore.GetCurrent();
Require(first.VehicleTelemetry!.Fields!["runtime.poseSource"] == "ExternalXYHeading" &&
    first.VehicleTelemetry.Fields!["runtime.executionMode"] == "Sim" &&
    first.VehicleTelemetry.Fields!["runtime.stateRevision"] == "2" &&
    first.VehicleTelemetry.Fields!["runtime.frameId"] == "map", "Gateway preserves declared simulation source and revision.");
parser.ProcessLine(JsonSerializer.Serialize(tagged with { x = 42.0 }));
parser.ProcessLine(JsonSerializer.Serialize(tagged with { x = 43.0, timestampUtc = timestampUtc }));
var held = stateStore.GetCurrent();
Require(held.VehicleTelemetry!.X == 4 && held.LastVehicleTelemetryUtc == first.LastVehicleTelemetryUtc,
    "Repeated and older samples cannot refresh movement.");
foreach (var invalid in new object[] {
    new { tagged.type, tagged.vehicleId, tagged.timestampUtc },
    new { tagged.type, tagged.vehicleId, tagged.x, tagged.y, tagged.z, tagged.headingDeg },
    tagged with { executionMode = "Real" },
    tagged with { timestampUtc = sampleTime.AddDays(1) },
    tagged with { vehicleId = " " },
    tagged with { poseSource = "Unknown" },
    tagged with { stateRevision = 0L },
    tagged with { frameId = "body" }
})
    parser.ProcessLine(JsonSerializer.Serialize(invalid));
Require(stateStore.GetCurrent().TotalMessagesReceived == held.TotalMessagesReceived,
    "Malformed movement must not count as valid ingress.");

// [8] Schema v2 RuntimeTelemetrySummary: simulation/replay provenance + lossless 8-component FusionTemporalEvidence (HYD-F01-02)
var nowUtc = DateTime.UtcNow;
var heldCaptureUtc = nowUtc.AddMilliseconds(-450);
var prevDepthCaptureUtc = nowUtc.AddMilliseconds(-300);
var cohortUtc = nowUtc.AddMilliseconds(-100);
var evaluatedUtc = nowUtc.AddMilliseconds(-50);

static object MakeObs(string sampleId, string sensorId, string sourceId, string dataKind, DateTime captureUtc, string? truthTraceId) => new
{
    sampleId,
    sensorId,
    sourceId,
    dataKind,
    captureUtc,
    truthTraceId
};

var v2SimulatedSummary = new
{
    type = "RuntimeTelemetrySummary",
    schemaVersion = 2,
    runtimeId = "runtime-summary-v2-test",
    timestampUtc = evaluatedUtc,
    overallHealth = "Healthy",
    hasCriticalIssue = false,
    hasWarnings = false,
    sensorCount = 3,
    healthySensorCount = 3,
    anySensorSimulated = true,
    allSensorsSimulated = true,
    anySensorReplay = false,
    capabilityCount = 5,
    availableCapabilityCount = 5,
    degradedCapabilityCount = 0,
    missingCapabilityCount = 0,
    hasGlobalPositionCapability = true,
    hasLocalPositionCapability = true,
    hasAttitudeCapability = true,
    hasDepthCapability = true,
    hasObstacleDetectionCapability = false,
    capabilitySummary = "global_position,local_position,attitude,depth",
    fusionEngineName = "capability_driven_state_estimator",
    fusionProducedCandidate = true,
    fusionConfidence = 0.88,
    vehicleId = "RUNTIME-SUMMARY-INGRESS-001",
    hasState = true,
    stateTimestampUtc = cohortUtc,
    stateX = 12.0,
    stateY = -4.0,
    stateZ = -1.2,
    stateYawDeg = 45.0,
    stateConfidence = 0.88,
    lastStateDecision = "Accepted",
    lastStateAccepted = true,
    acceptedStateUpdateCount = 5,
    rejectedStateUpdateCount = 0,
    temporalEvidence = new
    {
        domain = "SimulationTruth",
        evaluatedUtc,
        cohortStartUtc = cohortUtc,
        cohortEndUtc = cohortUtc,
        oldestObservationUtc = heldCaptureUtc,
        horizontalPosition = new { mode = "Held", observation = MakeObs("gps-held-1", "gps0", "sim_gps", "Gps", heldCaptureUtc, "sim-truth-1"), previousObservation = (object?)null },
        verticalPosition = new { mode = "Measured", observation = MakeObs("depth-2", "depth0", "sim_depth", "Depth", cohortUtc, "sim-truth-2"), previousObservation = (object?)null },
        yaw = new { mode = "Measured", observation = MakeObs("imu-2", "imu0", "sim_imu", "Imu", cohortUtc, "sim-truth-2"), previousObservation = (object?)null },
        roll = new { mode = "Measured", observation = MakeObs("imu-2", "imu0", "sim_imu", "Imu", cohortUtc, "sim-truth-2"), previousObservation = (object?)null },
        pitch = new { mode = "Measured", observation = MakeObs("imu-2", "imu0", "sim_imu", "Imu", cohortUtc, "sim-truth-2"), previousObservation = (object?)null },
        horizontalVelocity = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
        verticalVelocity = new
        {
            mode = "Derived",
            observation = MakeObs("depth-2", "depth0", "sim_depth", "Depth", cohortUtc, "sim-truth-2"),
            previousObservation = MakeObs("depth-1", "depth0", "sim_depth", "Depth", prevDepthCaptureUtc, "sim-truth-1")
        },
        angularVelocity = new { mode = "Measured", observation = MakeObs("imu-2", "imu0", "sim_imu", "Imu", cohortUtc, "sim-truth-2"), previousObservation = (object?)null }
    },
    summary = "Healthy v2 simulated summary with full 8-component temporal evidence."
};

parser.ProcessLine(JsonSerializer.Serialize(v2SimulatedSummary));
var v2State = stateStore.GetCurrent();
var v2Sensor = v2State.RuntimeSensorState!;
Require(v2Sensor.IsSimulated && !v2Sensor.IsReplay && v2Sensor.Provenance == "Simulated",
    "Schema v2 simülasyon özetinde IsSimulated=true, IsReplay=false ve Provenance=Simulated olmalı.");
Require(v2Sensor.LastSampleUtc == heldCaptureUtc,
    "LastSampleUtc tutulan en eski bileşenin (oldestObservationUtc) yakalama zamanını yansıtmalı.");
Require(v2Sensor.TemporalEvidence is { } gte &&
    gte.Domain == "SimulationTruth" &&
    gte.EvaluatedUtc == evaluatedUtc &&
    gte.CohortStartUtc == cohortUtc &&
    gte.CohortEndUtc == cohortUtc &&
    gte.OldestObservationUtc == heldCaptureUtc &&
    gte.HorizontalPosition.Mode == "Held" &&
    gte.HorizontalPosition.Observation?.SampleId == "gps-held-1" &&
    gte.HorizontalPosition.Observation?.TruthTraceId == "sim-truth-1" &&
    gte.VerticalVelocity.Mode == "Derived" &&
    gte.VerticalVelocity.Observation?.SampleId == "depth-2" &&
    gte.VerticalVelocity.PreviousObservation?.SampleId == "depth-1" &&
    gte.HorizontalVelocity.Mode == "Unavailable" &&
    gte.HorizontalVelocity.Observation is null &&
    gte.AngularVelocity.Mode == "Measured",
    "Gateway SensorStateDto tüm 8 FusionTemporalEvidence bileşenini veri kaybı olmadan taşımalı.");
Require(v2Sensor.Fields["runtime.component.xy"] == "Held" &&
    v2Sensor.Fields["runtime.component.vz"] == "Derived" &&
    v2Sensor.Fields["runtime.fusionInputDomain"] == "SimulationTruth" &&
    v2Sensor.Metrics.ContainsKey("runtime.oldestComponentAgeMs") &&
    v2Sensor.Metrics["runtime.capabilityCount"] == 5,
    "Gateway Fields ve Metrics ortak Ops bileşen ve capability semantiğini taşımalı.");

var v2OpsSummary = projection.BuildTelemetrySummary(v2State);
Require(v2OpsSummary.SensorSimulated == true &&
    v2OpsSummary.SensorReplay == false &&
    v2OpsSummary.SensorProvenance == "Simulated" &&
    v2OpsSummary.SensorTemporalEvidence?.VerticalVelocity.PreviousObservation?.SampleId == "depth-1",
    "GatewayRuntimeOpsProjectionService simülasyon provenance ve TemporalEvidence bilgisini korumalı.");

// Replay provenance check
var v2ReplaySummary = new
{
    type = "RuntimeTelemetrySummary",
    schemaVersion = 2,
    runtimeId = "runtime-summary-replay-test",
    timestampUtc = evaluatedUtc,
    overallHealth = "Healthy",
    hasCriticalIssue = false,
    hasWarnings = false,
    sensorCount = 1,
    healthySensorCount = 1,
    anySensorSimulated = false,
    allSensorsSimulated = false,
    anySensorReplay = true,
    fusionEngineName = "capability_driven_state_estimator",
    fusionProducedCandidate = true,
    fusionConfidence = 0.85,
    vehicleId = "RUNTIME-SUMMARY-INGRESS-001",
    hasState = true,
    stateTimestampUtc = cohortUtc,
    temporalEvidence = new
    {
        domain = "Replay",
        evaluatedUtc,
        cohortStartUtc = cohortUtc,
        cohortEndUtc = cohortUtc,
        oldestObservationUtc = cohortUtc,
        horizontalPosition = new { mode = "Measured", observation = MakeObs("rep-1", "gps0", "replay_gps", "Gps", cohortUtc, null), previousObservation = (object?)null },
        verticalPosition = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
        yaw = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
        roll = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
        pitch = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
        horizontalVelocity = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
        verticalVelocity = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
        angularVelocity = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null }
    },
    summary = "Replay summary test."
};
parser.ProcessLine(JsonSerializer.Serialize(v2ReplaySummary));
var replayState = stateStore.GetCurrent();
Require(!replayState.RuntimeSensorState!.IsSimulated &&
    replayState.RuntimeSensorState.IsReplay &&
    replayState.RuntimeSensorState.Provenance == "Replay",
    "Replay özeti IsSimulated=false, IsReplay=true, Provenance=Replay olarak taşınmalı.");

// Malformed / future / missing timestamp / contradictory provenance summaries must be rejected without mutating state or ingress count.
var beforeInvalidCount = replayState.TotalMessagesReceived;
var invalidSummaries = new object[]
{
    new { type = "RuntimeTelemetrySummary", vehicleId = "RUNTIME-SUMMARY-INGRESS-001", sensorCount = 1, healthySensorCount = 1 }, // missing timestampUtc
    new { type = "RuntimeTelemetrySummary", vehicleId = "RUNTIME-SUMMARY-INGRESS-001", timestampUtc = "not-a-timestamp", sensorCount = 1, healthySensorCount = 1 },
    new { type = "RuntimeTelemetrySummary", vehicleId = "RUNTIME-SUMMARY-INGRESS-001", timestampUtc = "2026-12-27T12:00:00+03:00", sensorCount = 1, healthySensorCount = 1 }, // non-UTC offset
    new { type = "RuntimeTelemetrySummary", vehicleId = "RUNTIME-SUMMARY-INGRESS-001", timestampUtc = DateTime.UtcNow.AddMinutes(5), sensorCount = 1, healthySensorCount = 1 }, // future
    new { type = "RuntimeTelemetrySummary", vehicleId = " ", timestampUtc = evaluatedUtc, sensorCount = 1, healthySensorCount = 1 }, // empty vehicleId
    new { type = "RuntimeTelemetrySummary", vehicleId = "RUNTIME-SUMMARY-INGRESS-001", timestampUtc = evaluatedUtc, sensorCount = 1, healthySensorCount = 2 }, // healthy > total
    new { type = "RuntimeTelemetrySummary", schemaVersion = 99, vehicleId = "RUNTIME-SUMMARY-INGRESS-001", timestampUtc = evaluatedUtc, sensorCount = 1, healthySensorCount = 1 }, // unsupported schema
    new { type = "RuntimeTelemetrySummary", schemaVersion = 2, vehicleId = "RUNTIME-SUMMARY-INGRESS-001", timestampUtc = evaluatedUtc, sensorCount = 1, healthySensorCount = 1 }, // v2 missing provenance flags
    new { type = "RuntimeTelemetrySummary", schemaVersion = 2, vehicleId = "RUNTIME-SUMMARY-INGRESS-001", timestampUtc = evaluatedUtc, sensorCount = 1, healthySensorCount = 1, anySensorSimulated = false, allSensorsSimulated = true, anySensorReplay = false }, // contradictory sim flags
    v2SimulatedSummary with { anySensorSimulated = false, allSensorsSimulated = false }, // SimulationTruth with anySensorSimulated=false
    new
    {
        type = "RuntimeTelemetrySummary",
        schemaVersion = 2,
        vehicleId = "RUNTIME-SUMMARY-INGRESS-001",
        timestampUtc = evaluatedUtc,
        sensorCount = 1,
        healthySensorCount = 1,
        anySensorSimulated = true,
        allSensorsSimulated = true,
        anySensorReplay = false,
        temporalEvidence = new
        {
            domain = "Physical",
            evaluatedUtc,
            cohortStartUtc = cohortUtc,
            cohortEndUtc = cohortUtc,
            oldestObservationUtc = cohortUtc,
            horizontalPosition = new { mode = "Measured", observation = MakeObs("bad-phys", "gps0", "sim_gps", "Gps", cohortUtc, null), previousObservation = (object?)null },
            verticalPosition = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
            yaw = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
            roll = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
            pitch = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
            horizontalVelocity = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
            verticalVelocity = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
            angularVelocity = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null }
        }
    }, // simulated sensor claiming Physical domain
    new
    {
        type = "RuntimeTelemetrySummary",
        schemaVersion = 2,
        vehicleId = "RUNTIME-SUMMARY-INGRESS-001",
        timestampUtc = evaluatedUtc,
        sensorCount = 1,
        healthySensorCount = 1,
        anySensorSimulated = true,
        allSensorsSimulated = true,
        anySensorReplay = false,
        temporalEvidence = new
        {
            domain = "SimulationTruth",
            evaluatedUtc,
            cohortStartUtc = cohortUtc,
            cohortEndUtc = cohortUtc,
            oldestObservationUtc = cohortUtc,
            horizontalPosition = new { mode = "Unavailable", observation = MakeObs("bad-unavail", "gps0", "sim_gps", "Gps", cohortUtc, "trace-1"), previousObservation = (object?)null },
            verticalPosition = new { mode = "Measured", observation = MakeObs("ok-z", "depth0", "sim_depth", "Depth", cohortUtc, "trace-1"), previousObservation = (object?)null },
            yaw = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
            roll = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
            pitch = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
            horizontalVelocity = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
            verticalVelocity = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null },
            angularVelocity = new { mode = "Unavailable", observation = (object?)null, previousObservation = (object?)null }
        }
    } // Unavailable carrying an observation
};

foreach (var invalidSummary in invalidSummaries)
    parser.ProcessLine(JsonSerializer.Serialize(invalidSummary));

var afterInvalid = stateStore.GetCurrent();
Require(afterInvalid.TotalMessagesReceived == beforeInvalidCount &&
    afterInvalid.RuntimeSensorState!.Provenance == "Replay",
    "Eksik/gelecek zaman damgalı, tutarsız provenance veya bozuk TemporalEvidence özetleri reddedilmeli ve önceki durumu korumalı.");

Console.ForegroundColor = ConsoleColor.Green;
Console.WriteLine("PASS: RuntimeTelemetrySummary ingress parser, gateway state ve runtime ops projection doğru çalıştı.");
Console.ResetColor();

return 0;

static void Require(bool condition, string message)
{
    if (condition)
    {
        Console.WriteLine($"PASS: {message}");
        return;
    }

    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine($"FAIL: {message}");
    Console.ResetColor();

    throw new InvalidOperationException(message);
}