using System.Text.Json;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Sensors.Common.Abstractions;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Simulation.Truth;
using Hydronom.Core.State.Authority;
using Hydronom.Core.Time;
using Hydronom.Runtime.FusionRuntime;
using Hydronom.Runtime.Operations.Snapshots;
using Hydronom.Runtime.Sensors.Backends.Common;
using Hydronom.Runtime.Sensors.Backends.Sim;
using Hydronom.Runtime.Sensors.Runtime;
using Hydronom.Runtime.Sensors.Sim;
using Hydronom.Runtime.Simulation.Physics;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Runtime.Telemetry;
using Hydronom.Runtime.World.Runtime;

Console.WriteLine("=== Hydronom Runtime Telemetry Pipeline Smoke Test ===");
Console.WriteLine();

var vehicleId = "TELEMETRY-PIPELINE-SMOKE-001";

var truthProvider = new PhysicsTruthProvider("TelemetryPipelineSmokeTruthProvider");

var truth = new PhysicsTruthState(
    VehicleId: vehicleId,
    TimestampUtc: DateTime.UtcNow.AddMilliseconds(-200),
    Position: new Vec3(21.40, -8.20, 0.90),
    Velocity: new Vec3(1.10, 0.35, 0.0),
    Acceleration: Vec3.Zero,
    Orientation: new Orientation(4.0, -2.0, 72.0),
    AngularVelocityDegSec: new Vec3(0.0, 0.0, 6.0),
    AngularAccelerationDegSec: Vec3.Zero,
    LastAppliedLoads: PhysicsLoads.Zero,
    EnvironmentSummary: "TELEMETRY_PIPELINE_SMOKE",
    FrameId: "map",
    TraceId: "telemetry-pipeline-smoke-truth"
);

truthProvider.Publish(truth);

var sensorOptions = SensorRuntimeOptions.Default();
sensorOptions.Mode = SensorRuntimeMode.CSharpPrimary;
sensorOptions.EnableDefaultSimSensors = true;
sensorOptions.EnableImu = true;
sensorOptions.EnableGps = true;
sensorOptions.EnableLidar = false;
sensorOptions.EnableCamera = false;

var registry = new SensorBackendRegistry()
    .Register(
        key: "sim_imu",
        factory: _ => new Hydronom.Runtime.Sensors.Backends.Sim.SimImuSensor(truthProvider: truthProvider)
    )
    .Register(
        key: "sim_gps",
        factory: _ => new Hydronom.Runtime.Sensors.Backends.Sim.SimGpsSensor(truthProvider: truthProvider)
    );

var sensorRuntime = new SensorRuntimeBuilder(registry).Build(sensorOptions);

var policy = StateAuthorityPolicy.CSharpPrimary with
{
    MaxStateAgeMs = 2_000.0,

    /*
     * Runtime telemetry smoke test artık CDSE primary estimator ile çalışır.
     * CDSE GPS+IMU ile yüksek güven üretir; GPS kaybı senaryolarında IMU/Depth gibi
     * degraded kaynaklardan gelen state adaylarının da authority kapısından geçebilmesi için
     * varsayılan eşik 0.45 tutulur.
     */
    MinConfidence = 0.45,

    MaxTeleportDistanceMeters = 50.0,
    MaxPlausibleSpeedMps = 50.0,
    MaxPlausibleYawRateDegSec = 360.0,
    RequireFrameMatch = true
};

var authority = new StateAuthorityManager(policy);
var stateStore = new VehicleStateStore(vehicleId, StateAuthorityMode.CSharpPrimary);
var statePipeline = new StateUpdatePipeline(authority, stateStore);
var stateTelemetryBridge = new StateTelemetryBridge();

/*
 * Runtime smoke test artık CDSE primary estimator üzerinden çalışır.
 * Böylece test sadece GPS+IMU özel estimatorünü değil,
 * Hydronom'un capability tabanlı state estimation zincirini doğrular.
 */
var estimator = new CapabilityDrivenStateEstimator();
var runner = new StateEstimatorRunner(estimator);

var fusionHost = new FusionRuntimeHost(
    estimatorRunner: runner,
    statePipeline: statePipeline,
    stateStore: stateStore,
    stateTelemetryBridge: stateTelemetryBridge
);

var memoryPublisher = new MemoryRuntimeTelemetryPublisher();

var telemetryHost = new RuntimeTelemetryHost(
    snapshotBuilder: new RuntimeOperationSnapshotBuilder("telemetry_pipeline_smoke_runtime"),
    telemetryBridge: new TelemetryBridge(),
    publisher: memoryPublisher
);

await using var pipeline = new RuntimeTelemetryPipeline(
    sensorRuntime: sensorRuntime,
    fusionHost: fusionHost,
    stateStore: stateStore,
    telemetryHost: telemetryHost,
    vehicleId: vehicleId,
    frameId: "map",
    maxSampleAgeMs: 2_000.0
);

Console.WriteLine("[1] Pipeline created");
Console.WriteLine($"Started      : {pipeline.IsStarted}");
Console.WriteLine($"TickIndex    : {pipeline.TickIndex}");
Console.WriteLine($"VehicleId    : {vehicleId}");
Console.WriteLine($"Truth ready  : {truthProvider.IsAvailable}");
Console.WriteLine($"Estimator    : {estimator.Name}");
Console.WriteLine();

Require(!pipeline.IsStarted, "Pipeline başlangıçta started false olmalı.");
Require(pipeline.TickIndex == 0, "Pipeline başlangıç tick index 0 olmalı.");
Require(truthProvider.IsAvailable, "Truth provider available olmalı.");
Require(estimator.Name == "capability_driven_state_estimator", "Estimator CDSE olmalı.");

await pipeline.StartAsync();

Console.WriteLine("[2] Pipeline started");
Console.WriteLine($"Started      : {pipeline.IsStarted}");
Console.WriteLine();

Require(pipeline.IsStarted, "Pipeline StartAsync sonrası started true olmalı.");

var tick1 = await pipeline.TickAsync();

Console.WriteLine("[3] Pipeline tick #1");
Console.WriteLine($"Executed             : {tick1.Executed}");
Console.WriteLine($"TickIndex            : {tick1.TickIndex}");
Console.WriteLine($"SampleCount          : {tick1.SampleCount}");
Console.WriteLine($"SensorCount          : {tick1.SensorCount}");
Console.WriteLine($"HealthySensorCount   : {tick1.HealthySensorCount}");
Console.WriteLine($"CandidateProduced    : {tick1.CandidateProduced}");
Console.WriteLine($"StateSubmitted       : {tick1.StateSubmitted}");
Console.WriteLine($"StateAccepted        : {tick1.StateAccepted}");
Console.WriteLine($"Published            : {tick1.Published}");
Console.WriteLine($"RuntimeId            : {tick1.RuntimeId}");
Console.WriteLine($"VehicleId            : {tick1.VehicleId}");
Console.WriteLine($"OverallHealth        : {tick1.OverallHealth}");
Console.WriteLine($"Reason               : {tick1.Reason}");
Console.WriteLine();

Require(tick1.Executed, "Tick #1 executed true olmalı.");
Require(tick1.TickIndex == 0, "Tick #1 index 0 olmalı.");
Require(tick1.SampleCount == 2, "Tick #1 sample count 2 olmalı.");
Require(tick1.SensorCount == 2, "Tick #1 sensor count 2 olmalı.");
Require(tick1.HealthySensorCount == 2, "Tick #1 healthy sensor count 2 olmalı.");
Require(tick1.CandidateProduced, "Tick #1 candidate produced true olmalı.");
Require(tick1.StateSubmitted, "Tick #1 state submitted true olmalı.");
Require(tick1.StateAccepted, "Tick #1 state accepted true olmalı.");
Require(tick1.Published, "Tick #1 published true olmalı.");
Require(tick1.RuntimeId == "telemetry_pipeline_smoke_runtime", "Tick #1 runtime id doğru olmalı.");
Require(tick1.VehicleId == vehicleId, "Tick #1 vehicle id doğru olmalı.");
Require(tick1.OverallHealth == "Healthy", "Tick #1 overall health Healthy olmalı.");
Require(tick1.Reason == "published", "Tick #1 reason published olmalı.");

Require(pipeline.TickIndex == 1, "Pipeline tick index #1 sonrası 1 olmalı.");
Require(memoryPublisher.PublishCount == 1, "Memory publisher #1 sonrası publish count 1 olmalı.");

var summary1 = memoryPublisher.LastSummary.Sanitized();

Console.WriteLine("[4] Summary after tick #1");
Console.WriteLine($"RuntimeId             : {summary1.RuntimeId}");
Console.WriteLine($"OverallHealth         : {summary1.OverallHealth}");
Console.WriteLine($"SensorCount           : {summary1.SensorCount}");
Console.WriteLine($"HealthySensorCount    : {summary1.HealthySensorCount}");
Console.WriteLine($"CapabilityCount       : {summary1.CapabilityCount}");
Console.WriteLine($"AvailableCapabilities : {summary1.AvailableCapabilityCount}");
Console.WriteLine($"DegradedCapabilities  : {summary1.DegradedCapabilityCount}");
Console.WriteLine($"MissingCapabilities   : {summary1.MissingCapabilityCount}");
Console.WriteLine($"HasGlobalPosition     : {summary1.HasGlobalPositionCapability}");
Console.WriteLine($"HasLocalPosition      : {summary1.HasLocalPositionCapability}");
Console.WriteLine($"HasAttitude           : {summary1.HasAttitudeCapability}");
Console.WriteLine($"HasDepth              : {summary1.HasDepthCapability}");
Console.WriteLine($"CapabilitySummary     : {summary1.CapabilitySummary}");
Console.WriteLine($"FusionEngine          : {summary1.FusionEngineName}");
Console.WriteLine($"FusionProduced        : {summary1.FusionProducedCandidate}");
Console.WriteLine($"FusionConfidence      : {summary1.FusionConfidence:F3}");
Console.WriteLine($"VehicleId             : {summary1.VehicleId}");
Console.WriteLine($"HasState              : {summary1.HasState}");
Console.WriteLine($"State                 : X={summary1.StateX:F3}, Y={summary1.StateY:F3}, Z={summary1.StateZ:F3}, Yaw={summary1.StateYawDeg:F3}");
Console.WriteLine($"LastStateDecision     : {summary1.LastStateDecision}");
Console.WriteLine($"LastStateAccepted     : {summary1.LastStateAccepted}");
Console.WriteLine($"AcceptedUpdateCount   : {summary1.AcceptedStateUpdateCount}");
Console.WriteLine($"RejectedUpdateCount   : {summary1.RejectedStateUpdateCount}");
Console.WriteLine($"Summary               : {summary1.Summary}");
Console.WriteLine();

Require(summary1.RuntimeId == "telemetry_pipeline_smoke_runtime", "Summary #1 runtime id doğru olmalı.");
Require(summary1.OverallHealth == "Healthy", "Summary #1 health Healthy olmalı.");
Require(!summary1.HasCriticalIssue, "Summary #1 critical issue olmamalı.");
Require(!summary1.HasWarnings, "Summary #1 warning olmamalı.");
Require(summary1.SensorCount == 2, "Summary #1 sensor count 2 olmalı.");
Require(summary1.HealthySensorCount == 2, "Summary #1 healthy sensor count 2 olmalı.");
Require(summary1.CapabilityCount > 0, "Summary #1 capability count 0'dan büyük olmalı.");
Require(summary1.AvailableCapabilityCount >= 2, "Summary #1 en az GPS/IMU capability'leri available olmalı.");
Require(summary1.HasGlobalPositionCapability, "Summary #1 global_position capability true olmalı.");
Require(summary1.HasLocalPositionCapability, "Summary #1 local_position capability true olmalı.");
Require(summary1.HasAttitudeCapability, "Summary #1 attitude capability true olmalı.");
Require(!summary1.HasDepthCapability, "Summary #1 depth capability false olmalı çünkü bu testte depth sensör kapalı.");
Require(summary1.CapabilitySummary.Contains("global_position", StringComparison.OrdinalIgnoreCase), "Summary #1 capability summary global_position içermeli.");
Require(summary1.CapabilitySummary.Contains("attitude", StringComparison.OrdinalIgnoreCase), "Summary #1 capability summary attitude bilgisini içermeli.");
Require(summary1.FusionEngineName == "capability_driven_state_estimator", "Summary #1 fusion engine CDSE olmalı.");
Require(summary1.FusionProducedCandidate, "Summary #1 fusion produced true olmalı.");
Require(summary1.FusionConfidence >= 0.75, "Summary #1 CDSE fusion confidence yeterli olmalı.");
Require(summary1.VehicleId == vehicleId, "Summary #1 vehicle id doğru olmalı.");
Require(summary1.HasState, "Summary #1 has state true olmalı.");
Require(Math.Abs(summary1.StateX - truth.Position.X) < 0.25, "Summary #1 StateX truth/GPS X'e yakın olmalı.");
Require(Math.Abs(summary1.StateY - truth.Position.Y) < 0.25, "Summary #1 StateY truth/GPS Y'ye yakın olmalı.");
Require(Math.Abs(summary1.StateZ - truth.Position.Z) < 0.001, "Summary #1 StateZ truth/GPS Z olmalı.");
Require(Math.Abs(summary1.StateYawDeg - truth.Orientation.YawDeg) < 0.001, "Summary #1 yaw IMU truth yaw olmalı.");
Require(summary1.LastStateDecision == StateUpdateDecision.Accepted.ToString(), "Summary #1 last decision Accepted olmalı.");
Require(summary1.LastStateAccepted, "Summary #1 last accepted true olmalı.");
Require(summary1.AcceptedStateUpdateCount == 1, "Summary #1 accepted count 1 olmalı.");
Require(summary1.RejectedStateUpdateCount == 0, "Summary #1 rejected count 0 olmalı.");
Require(summary1.SchemaVersion == TelemetryBridge.CurrentSummarySchemaVersion, "Summary #1 schemaVersion v2 olmalı.");
Require(summary1.AnySensorSimulated == true && summary1.AllSensorsSimulated == true && summary1.AnySensorReplay == false,
    "Summary #1 simülasyon/replay provenance bayraklarını doğru taşımalı.");
Require(summary1.StateTimestampUtc == truth.TimestampUtc, "Summary #1 stateTimestampUtc truth zamanını korumalı.");
Require(summary1.TemporalEvidence is { } te1 &&
    te1.Domain == "SimulationTruth" &&
    te1.CohortEndUtc == truth.TimestampUtc &&
    te1.HorizontalPosition.Mode == "Measured" &&
    te1.HorizontalPosition.Observation is { SensorId: "gps0", TruthTraceId: "telemetry-pipeline-smoke-truth" } &&
    te1.Yaw.Mode == "Measured" &&
    te1.Yaw.Observation is { SensorId: "imu0", TruthTraceId: "telemetry-pipeline-smoke-truth" } &&
    te1.AngularVelocity.Mode == "Measured" &&
    te1.VerticalVelocity.Mode == "Unavailable" &&
    te1.VerticalVelocity.Observation is null &&
    te1.VerticalVelocity.PreviousObservation is null,
    "Summary #1 tüm 8 FusionTemporalEvidence bileşenini ve gözlem kimliklerini kayıpsız taşımalı.");

var truth2 = truth with
{
    TimestampUtc = DateTime.UtcNow,
    Position = new Vec3(22.10, -8.00, 0.90),
    Velocity = new Vec3(1.20, 0.25, 0.0),
    Orientation = new Orientation(4.0, -2.0, 74.0),
    AngularVelocityDegSec = new Vec3(0.0, 0.0, 5.0),
    TraceId = "telemetry-pipeline-smoke-truth-2"
};

truthProvider.Publish(truth2);

var tick2 = await pipeline.TickAsync();

Console.WriteLine("[5] Pipeline tick #2");
Console.WriteLine($"Executed             : {tick2.Executed}");
Console.WriteLine($"TickIndex            : {tick2.TickIndex}");
Console.WriteLine($"SampleCount          : {tick2.SampleCount}");
Console.WriteLine($"SensorCount          : {tick2.SensorCount}");
Console.WriteLine($"HealthySensorCount   : {tick2.HealthySensorCount}");
Console.WriteLine($"CandidateProduced    : {tick2.CandidateProduced}");
Console.WriteLine($"StateSubmitted       : {tick2.StateSubmitted}");
Console.WriteLine($"StateAccepted        : {tick2.StateAccepted}");
Console.WriteLine($"Published            : {tick2.Published}");
Console.WriteLine($"RuntimeId            : {tick2.RuntimeId}");
Console.WriteLine($"VehicleId            : {tick2.VehicleId}");
Console.WriteLine($"OverallHealth        : {tick2.OverallHealth}");
Console.WriteLine($"Reason               : {tick2.Reason}");
Console.WriteLine();

Require(tick2.Executed, "Tick #2 executed true olmalı.");
Require(tick2.TickIndex == 1, "Tick #2 index 1 olmalı.");
Require(tick2.SampleCount == 2, "Tick #2 sample count 2 olmalı.");
Require(tick2.SensorCount == 2, "Tick #2 sensor count 2 olmalı.");
Require(tick2.HealthySensorCount == 2, "Tick #2 healthy sensor count 2 olmalı.");
Require(tick2.CandidateProduced, "Tick #2 candidate produced true olmalı.");
Require(tick2.StateSubmitted, "Tick #2 state submitted true olmalı.");
Require(tick2.StateAccepted, "Tick #2 state accepted true olmalı.");
Require(tick2.Published, "Tick #2 published true olmalı.");
Require(tick2.RuntimeId == "telemetry_pipeline_smoke_runtime", "Tick #2 runtime id doğru olmalı.");
Require(tick2.VehicleId == vehicleId, "Tick #2 vehicle id doğru olmalı.");
Require(tick2.OverallHealth == "Healthy", "Tick #2 overall health Healthy olmalı.");
Require(tick2.Reason == "published", "Tick #2 reason published olmalı.");

Require(pipeline.TickIndex == 2, "Pipeline tick index #2 sonrası 2 olmalı.");
Require(memoryPublisher.PublishCount == 2, "Memory publisher #2 sonrası publish count 2 olmalı.");

var summary2 = memoryPublisher.LastSummary.Sanitized();

Console.WriteLine("[6] Summary after tick #2");
Console.WriteLine($"FusionEngine          : {summary2.FusionEngineName}");
Console.WriteLine($"FusionConfidence      : {summary2.FusionConfidence:F3}");
Console.WriteLine($"CapabilitySummary     : {summary2.CapabilitySummary}");
Console.WriteLine($"HasGlobalPosition     : {summary2.HasGlobalPositionCapability}");
Console.WriteLine($"HasLocalPosition      : {summary2.HasLocalPositionCapability}");
Console.WriteLine($"HasAttitude           : {summary2.HasAttitudeCapability}");
Console.WriteLine($"HasDepth              : {summary2.HasDepthCapability}");
Console.WriteLine($"State                 : X={summary2.StateX:F3}, Y={summary2.StateY:F3}, Z={summary2.StateZ:F3}, Yaw={summary2.StateYawDeg:F3}");
Console.WriteLine($"AcceptedUpdateCount   : {summary2.AcceptedStateUpdateCount}");
Console.WriteLine($"RejectedUpdateCount   : {summary2.RejectedStateUpdateCount}");
Console.WriteLine();

Require(summary2.FusionEngineName == "capability_driven_state_estimator", "Summary #2 fusion engine CDSE olmalı.");
Require(summary2.FusionConfidence >= 0.75, "Summary #2 CDSE fusion confidence yeterli olmalı.");
Require(summary2.HasGlobalPositionCapability, "Summary #2 global_position capability true kalmalı.");
Require(summary2.HasLocalPositionCapability, "Summary #2 local_position capability true kalmalı.");
Require(summary2.HasAttitudeCapability, "Summary #2 attitude capability true kalmalı.");
Require(!summary2.HasDepthCapability, "Summary #2 depth capability false kalmalı çünkü bu testte depth sensör kapalı.");
Require(Math.Abs(summary2.StateX - truth2.Position.X) < 0.25, "Summary #2 StateX yeni truth/GPS X'e yakın olmalı.");
Require(Math.Abs(summary2.StateY - truth2.Position.Y) < 0.25, "Summary #2 StateY yeni truth/GPS Y'ye yakın olmalı.");
Require(Math.Abs(summary2.StateZ - truth2.Position.Z) < 0.001, "Summary #2 StateZ yeni truth/GPS Z olmalı.");
Require(Math.Abs(summary2.StateYawDeg - truth2.Orientation.YawDeg) < 0.001, "Summary #2 yaw yeni IMU truth yaw olmalı.");
Require(summary2.AcceptedStateUpdateCount == 2, "Summary #2 accepted count 2 olmalı.");
Require(summary2.RejectedStateUpdateCount == 0, "Summary #2 rejected count 0 olmalı.");

// Verify TcpRuntimeTelemetryPublisher payload parity with TelemetryBridge (HYD-F01-02)
var publishedJson = JsonSerializer.Serialize(TcpRuntimeTelemetryPublisher.BuildPayload(summary2));
using (var doc = JsonDocument.Parse(publishedJson))
{
    var root = doc.RootElement;
    Require(root.GetProperty("schemaVersion").GetInt32() == TelemetryBridge.CurrentSummarySchemaVersion,
        "TCP payload schemaVersion v2 olmalı.");
    Require(root.GetProperty("anySensorSimulated").GetBoolean() &&
            root.GetProperty("allSensorsSimulated").GetBoolean() &&
            !root.GetProperty("anySensorReplay").GetBoolean(),
        "TCP payload simülasyon/replay provenance bayraklarını korumalı.");
    Require(root.GetProperty("capabilityCount").GetInt32() == summary2.CapabilityCount &&
            root.GetProperty("hasGlobalPositionCapability").GetBoolean() == summary2.HasGlobalPositionCapability &&
            root.GetProperty("hasAttitudeCapability").GetBoolean() == summary2.HasAttitudeCapability,
        "TCP payload capability alanlarını düşürmeden taşımalı.");
    var teJson = root.GetProperty("temporalEvidence");
    Require(teJson.GetProperty("domain").GetString() == "SimulationTruth" &&
            teJson.GetProperty("horizontalPosition").GetProperty("observation").GetProperty("truthTraceId").GetString() == truth2.TraceId &&
            teJson.GetProperty("yaw").GetProperty("observation").GetProperty("sensorId").GetString() == "imu0" &&
            teJson.GetProperty("verticalVelocity").GetProperty("mode").GetString() == "Derived" &&
            teJson.GetProperty("verticalVelocity").GetProperty("observation").GetProperty("truthTraceId").GetString() == truth2.TraceId &&
            teJson.GetProperty("verticalVelocity").GetProperty("previousObservation").GetProperty("truthTraceId").GetString() == truth.TraceId,
        "TCP payload FusionTemporalEvidence ve bileşen gözlemlerini kayıpsız serileştirmeli.");
}

// Verify derived VerticalVelocity (Observation + PreviousObservation) survives TelemetryBridge + TCP payload losslessly
{
    var depthTruthProvider = new PhysicsTruthProvider("DepthDerivedEvidenceTruth");
    var depthBase = DateTime.UtcNow.AddMilliseconds(-400);
    depthTruthProvider.Publish(truth with { TimestampUtc = depthBase, Position = new Vec3(10, 2, -1.0), TraceId = "depth-derived-1" });

    var depthRegistry = new SensorBackendRegistry()
        .Register("sim_imu", _ => new Hydronom.Runtime.Sensors.Backends.Sim.SimImuSensor(truthProvider: depthTruthProvider))
        .Register("sim_gps", _ => new Hydronom.Runtime.Sensors.Backends.Sim.SimGpsSensor(truthProvider: depthTruthProvider))
        .Register("sim_depth", _ => new Hydronom.Runtime.Sensors.Backends.Sim.SimDepthSensor(truthProvider: depthTruthProvider));
    var depthOpts = SensorRuntimeOptions.Default();
    depthOpts.Mode = SensorRuntimeMode.CSharpPrimary;
    depthOpts.EnableDefaultSimSensors = true;
    depthOpts.EnableImu = true;
    depthOpts.EnableGps = true;
    depthOpts.EnableDepth = true;
    var depthSensorRuntime = new SensorRuntimeBuilder(depthRegistry).Build(depthOpts);
    var depthStore = new VehicleStateStore(vehicleId, StateAuthorityMode.CSharpPrimary);
    var depthFusion = new FusionRuntimeHost(
        new StateEstimatorRunner(new CapabilityDrivenStateEstimator()),
        new StateUpdatePipeline(new StateAuthorityManager(policy), depthStore),
        depthStore,
        new StateTelemetryBridge());
    var depthMemPub = new MemoryRuntimeTelemetryPublisher();
    await using var depthPipeline = new RuntimeTelemetryPipeline(
        depthSensorRuntime,
        depthFusion,
        depthStore,
        new RuntimeTelemetryHost(new RuntimeOperationSnapshotBuilder("depth_derived_rt"), new TelemetryBridge(), depthMemPub),
        vehicleId);

    await depthPipeline.TickAsync();
    depthTruthProvider.Publish(truth with { TimestampUtc = depthBase.AddMilliseconds(200), Position = new Vec3(10.2, 2.0, -1.4), TraceId = "depth-derived-2" });
    await depthPipeline.TickAsync();

    var depthSummary = depthMemPub.LastSummary.Sanitized();
    Require(depthSummary.TemporalEvidence is { } dte &&
        dte.VerticalVelocity.Mode == "Derived" &&
        dte.VerticalVelocity.Observation is { SensorId: "depth0", TruthTraceId: "depth-derived-2" } dObs &&
        dte.VerticalVelocity.PreviousObservation is { SensorId: "depth0", TruthTraceId: "depth-derived-1" } dPrev &&
        dPrev.CaptureUtc < dObs.CaptureUtc &&
        dte.OldestObservationUtc == dPrev.CaptureUtc,
        "Derived VerticalVelocity Observation + PreviousObservation + OldestObservationUtc kayıpsız taşınmalı.");

    var depthPayloadJson = JsonSerializer.Serialize(TcpRuntimeTelemetryPublisher.BuildPayload(depthSummary));
    using var depthDoc = JsonDocument.Parse(depthPayloadJson);
    var vzJson = depthDoc.RootElement.GetProperty("temporalEvidence").GetProperty("verticalVelocity");
    Require(vzJson.GetProperty("mode").GetString() == "Derived" &&
            vzJson.GetProperty("observation").GetProperty("truthTraceId").GetString() == "depth-derived-2" &&
            vzJson.GetProperty("previousObservation").GetProperty("truthTraceId").GetString() == "depth-derived-1",
        "TCP payload Derived bileşenin hem observation hem previousObservation kimliklerini kayıpsız taşımalı.");
}

await pipeline.StopAsync();

Console.WriteLine("[7] Pipeline stopped");
Console.WriteLine($"Started : {pipeline.IsStarted}");
Console.WriteLine();

Require(!pipeline.IsStarted, "Pipeline StopAsync sonrası started false olmalı.");

// [8] Pipeline constructor & cancellation boundary regressions (HYD-F01-01)
foreach (Action invalidPipelineCtor in new Action[]
{
    () => _ = new RuntimeTelemetryPipeline(sensorRuntime, fusionHost, stateStore, telemetryHost, " ", "map", 2_000.0),
    () => _ = new RuntimeTelemetryPipeline(sensorRuntime, fusionHost, stateStore, telemetryHost, vehicleId, " ", 2_000.0),
    () => _ = new RuntimeTelemetryPipeline(sensorRuntime, fusionHost, stateStore, telemetryHost, vehicleId, "map", 0.0),
    () => _ = new RuntimeTelemetryPipeline(sensorRuntime, fusionHost, stateStore, telemetryHost, vehicleId, "map", -100.0),
    () => _ = new RuntimeTelemetryPipeline(sensorRuntime, fusionHost, stateStore, telemetryHost, vehicleId, "map", double.NaN),
    () => _ = new RuntimeTelemetryPipeline(sensorRuntime, fusionHost, stateStore, telemetryHost, vehicleId, "map", 2_000.0, -1.0)
})
{
    var rejected = false;
    try { invalidPipelineCtor(); }
    catch (ArgumentException) { rejected = true; }
    Require(rejected, "RuntimeTelemetryPipeline geçersiz vehicleId/frameId/maxSampleAgeMs/maxInterSampleSkewMs argümanını reddetmeli.");
}

using (var canceledCts = new CancellationTokenSource())
{
    canceledCts.Cancel();
    var threwCanceled = false;
    try
    {
        await pipeline.StartAsync(canceledCts.Token);
    }
    catch (OperationCanceledException)
    {
        threwCanceled = true;
    }
    Require(threwCanceled && !pipeline.IsStarted, "İptal edilmiş token ile StartAsync OperationCanceledException fırlatmalı ve started false kalmalı.");
}

// [10] DeterministicSimulationClock uçtan uca RuntimeTelemetryPipeline doğrulaması (duvar saatinden tamamen bağımsız)
{
    var detEpoch = new DateTime(2025, 3, 1, 9, 0, 0, DateTimeKind.Utc);
    var detClock = new DeterministicSimulationClock(detEpoch, TimeSpan.FromMilliseconds(100));
    var detSensorClock = new SimSensorClock(detClock);
    Require(detSensorClock.Domain == TimeDomainKind.Simulation && !detSensorClock.IsRealWallClock && detClock.RealWallClockUtc is null,
        "SimSensorClock deterministik simülasyon saatinde gerçek duvar saati olarak raporlanmamalı.");

    var detControlState = new SimulationControlState(vehicleId, allowExternalPose: false, timeSource: detClock);
    var detTruthProvider = new PhysicsTruthProvider("DetTelemetryPipelineTruthProvider", detClock);
    var detSensorRuntime = new CSharpSensorRuntime(
        new SensorRuntimeOptions
        {
            Mode = SensorRuntimeMode.CSharpPrimary,
            EnableDefaultSimSensors = false
        },
        timeSource: detClock);

    var detImuOptions = SimImuSensorOptions.Default();
    detImuOptions.RandomSeed = 11;
    var detGpsOptions = SimGpsSensorOptions.Default();
    detGpsOptions.RandomSeed = 22;
    var detDepthOptions = SimDepthSensorOptions.Default();
    detDepthOptions.RandomSeed = 33;
    var detLidarOptions = SimLidarBackendOptions.Default();
    detLidarOptions.RandomSeed = 44;

    var detWorldModel = new RuntimeWorldModel(detClock);
    Require(detWorldModel.UpdatedUtc.UtcDateTime == detEpoch,
        "RuntimeWorldModel deterministik saat başlangıç zamanını duvar saatinden bağımsız kullanmalı.");

    detSensorRuntime.AddBackend(new SimImuSensor(
        detImuOptions,
        clock: detSensorClock,
        truthProvider: detTruthProvider));
    detSensorRuntime.AddBackend(new SimGpsSensor(
        detGpsOptions,
        clock: detSensorClock,
        truthProvider: detTruthProvider));
    detSensorRuntime.AddBackend(new SimDepthSensor(
        detDepthOptions,
        clock: detSensorClock,
        truthProvider: detTruthProvider));
    detSensorRuntime.AddBackend(new SimLidarBackend(
        detLidarOptions,
        clock: detSensorClock,
        truthProvider: detTruthProvider,
        worldModel: detWorldModel));

    var detEstimatorRunner = new StateEstimatorRunner(new CapabilityDrivenStateEstimator());
    var detStateStore = new VehicleStateStore(vehicleId, StateAuthorityMode.CSharpPrimary, timeSource: detClock);
    var detStatePipeline = new StateUpdatePipeline(
        new StateAuthorityManager(StateAuthorityPolicy.CSharpPrimary),
        detStateStore);
    var detFusionHost = new FusionRuntimeHost(detEstimatorRunner, detStatePipeline, detStateStore, timeSource: detClock);
    var detPublisher = new MemoryRuntimeTelemetryPublisher();
    var detTelemetryHost = new RuntimeTelemetryHost(
        new RuntimeOperationSnapshotBuilder("det_pipeline_runtime", detClock),
        new TelemetryBridge(),
        detPublisher);

    await using var detPipeline = new RuntimeTelemetryPipeline(
        sensorRuntime: detSensorRuntime,
        fusionHost: detFusionHost,
        stateStore: detStateStore,
        telemetryHost: detTelemetryHost,
        vehicleId: vehicleId,
        frameId: "map",
        maxSampleAgeMs: 1_000.0,
        timeSource: detClock);

    detClock.Step(); // +100ms
    detControlState.CommitSynthetic(VehicleState.Zero with
    {
        Position = new Vec3(5.0, -2.0, -0.5),
        LinearVelocity = new Vec3(0.5, 0.0, 0.0),
        Orientation = new Orientation(0.0, 0.0, 45.0)
    });
    Require(detControlState.Current.SampleUtc == detEpoch.AddMilliseconds(100),
        "SimulationControlState CommitSynthetic deterministik saat zamanını kullanmalı.");
    Require(detControlState.Current.TryCreatePhysicsTruth(out var detTruth1),
        "Deterministik kontrol durumu geçerli PhysicsTruth üretmeli.");
    detTruthProvider.Publish(detTruth1);

    var detTick1 = await detPipeline.TickAsync();
    Require(detTick1.Executed && detTick1.StateAccepted && detTick1.Published && detTick1.SampleCount == 4,
        $"Deterministik saat ile RuntimeTelemetryPipeline tick #1 (IMU+GPS+Depth+LiDAR) duvar saatinden bağımsız kabul edilmeli " +
        $"(exec={detTick1.Executed}, samples={detTick1.SampleCount}, cand={detTick1.CandidateProduced}, sub={detTick1.StateSubmitted}, acc={detTick1.StateAccepted}, pub={detTick1.Published}, " +
        $"fusion={detFusionHost.LastFusionDiagnostics.Summary}, auth={detFusionHost.LastStateUpdateResult?.Decision}:{detFusionHost.LastStateUpdateResult?.Reason}).");
    var t1 = detEpoch.AddMilliseconds(100);
    Require(detFusionHost.LastFusionDiagnostics.TimestampUtc == t1 &&
            detFusionHost.LastStateUpdateResult is { } detAuth1 && detAuth1.EvaluatedUtc == t1,
        "FusionDiagnostics ve StateUpdateResult deterministik saatle damgalanmalı (duvar saati sızıntısı olmamalı).");
    Require(detPublisher.LastSummary.TimestampUtc == t1 &&
            detPublisher.LastSummary.TimestampUtc.Kind == DateTimeKind.Utc &&
            detPublisher.LastSummary.StateTimestampUtc == t1 &&
            detPublisher.LastSummary.AnySensorSimulated == true &&
            detPublisher.LastSummary.AllSensorsSimulated == true &&
            detPublisher.LastSummary.AnySensorReplay == false &&
            detPublisher.LastSummary.HasDepthCapability &&
            detPublisher.LastSummary.HasObstacleDetectionCapability,
        "Deterministik pipeline özeti UTC sözleşmesini koruyarak simülasyon zaman çizelgesini ve provenance bilgisini taşımalı.");

    // Tick #2 (+200ms) -> türetilmiş hız ve monotonik deterministik ilerleme doğrulaması
    detClock.Step();
    var t2 = detEpoch.AddMilliseconds(200);
    detControlState.CommitSynthetic(VehicleState.Zero with
    {
        Position = new Vec3(5.05, -2.0, -0.55),
        LinearVelocity = new Vec3(0.5, 0.0, -0.5),
        Orientation = new Orientation(0.0, 0.0, 46.0)
    });
    Require(detControlState.Current.TryCreatePhysicsTruth(out var detTruth2),
        "Deterministik kontrol durumu tick #2 için geçerli PhysicsTruth üretmeli.");
    detTruthProvider.Publish(detTruth2);

    var detTick2 = await detPipeline.TickAsync();
    Require(detTick2.Executed && detTick2.StateAccepted && detTick2.Published && detTick2.SampleCount == 4,
        "Deterministik saat ile RuntimeTelemetryPipeline tick #2 kabul edilmeli.");
    Require(detPublisher.LastSummary.TimestampUtc == t2 &&
            detPublisher.LastSummary.StateTimestampUtc == t2 &&
            detPublisher.LastSummary.TemporalEvidence is { } detTe2 &&
            detTe2.CohortEndUtc == t2 &&
            detTe2.VerticalVelocity.Mode == "Derived" &&
            detTe2.VerticalVelocity.Observation is { CaptureUtc: var detCurUtc } && detCurUtc == t2 &&
            detTe2.VerticalVelocity.PreviousObservation is { CaptureUtc: var detPrevUtc } && detPrevUtc == t1,
        "Deterministik tick #2 Derived VerticalVelocity bileşeni t1 ve t2 simülasyon zaman damgalarını kayıpsız korumalı.");
}

Console.ForegroundColor = ConsoleColor.Green;
Console.WriteLine("PASS: RuntimeTelemetryPipeline gerçek CSharpSensorRuntime + CDSE + FusionRuntimeHost + RuntimeTelemetryHost + capability telemetry zincirini doğru çalıştırdı.");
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

public sealed class MemoryRuntimeTelemetryPublisher : IRuntimeTelemetryPublisher
{
    public int PublishCount { get; private set; }

    public RuntimeTelemetrySummary LastSummary { get; private set; }

    public Task PublishAsync(RuntimeTelemetrySummary summary, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.CompletedTask;
        }

        LastSummary = summary.Sanitized();
        PublishCount++;

        return Task.CompletedTask;
    }
}