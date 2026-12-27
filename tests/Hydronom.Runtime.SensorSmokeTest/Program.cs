using Hydronom.Core.Domain;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Abstractions;
using Hydronom.Runtime.Simulation.Raycasting;
using Hydronom.Core.Sensors.Common.Capabilities;
using Hydronom.Core.Sensors.Common.Diagnostics;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.Sensors.Lidar.Models;
using Hydronom.Core.Simulation.Truth;
using Hydronom.Core.World.Models;
using Hydronom.Runtime.Sensors.Backends.Common;
using Hydronom.Runtime.Sensors.Backends.Sim;
using Hydronom.Runtime.Sensors.Runtime;
using Hydronom.Runtime.Simulation.Physics;
using Hydronom.Runtime.World.Runtime;

Console.WriteLine("=== Hydronom Runtime Sensor Smoke Test ===");
Console.WriteLine();

foreach (var mode in new[] { (SensorRuntimeMode)20, SensorRuntimeMode.CompareOnly, SensorRuntimeMode.Replay, SensorRuntimeMode.Simulation, SensorRuntimeMode.HybridDebug })
{
    try
    {
        _ = new SensorRuntimeSelector(new SensorRuntimeOptions { Mode = mode }).CreateRuntime();
        throw new InvalidOperationException($"Unsupported mode {mode} silently started.");
    }
    catch (NotSupportedException) { }
}
try
{
    _ = new CommandServer("0.0.0.0", 5060, null!);
    throw new InvalidOperationException("Non-loopback listener accepted.");
}
catch (ArgumentException ex) when (ex.ParamName == "host") { }
Console.WriteLine("PASS: retired/unimplemented sensor modes and non-local command listener rejected.");

var defaultResult = await RunDefaultAutoWiringScenarioAsync();

Console.WriteLine();
Console.WriteLine("------------------------------------------------------------");
Console.WriteLine();

var truthFedResult = await RunTruthFedScenarioAsync();

Console.WriteLine();
Console.WriteLine("------------------------------------------------------------");
Console.WriteLine();

var lidarResult = await RunTruthFedLidarRaycastScenarioAsync();

Console.WriteLine();
Console.WriteLine("------------------------------------------------------------");
Console.WriteLine();

if (!defaultResult || !truthFedResult || !lidarResult ||
    !await RunObservationAuthorityScenarioAsync() ||
    !await RunLifecycleAndConfigurationValidationScenarioAsync())
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine("FAIL: Sensor smoke test başarısız.");
    Console.ResetColor();
    return 1;
}

Console.ForegroundColor = ConsoleColor.Green;
Console.WriteLine("PASS: Tüm sensor smoke test senaryoları başarılı.");
Console.ResetColor();

return 0;

static async Task<bool> RunDefaultAutoWiringScenarioAsync()
{
    Console.WriteLine("[1] Default CSharpPrimary auto-wiring scenario");
    Console.WriteLine();

    var options = SensorRuntimeOptions.Default();

    options.Mode = SensorRuntimeMode.CSharpPrimary;
    options.EnableDefaultSimSensors = true;
    options.EnableImu = true;
    options.EnableGps = true;
    options.EnableLidar = false;
    options.EnableCamera = false;

    var selector = new SensorRuntimeSelector(options);
    var runtime = selector.CreateRuntime();

    Console.WriteLine($"Runtime type : {runtime.GetType().Name}");
    Console.WriteLine($"Runtime mode : {runtime.Mode}");
    Console.WriteLine($"Is running   : {runtime.IsRunning}");

    if (runtime is not CSharpSensorRuntime csharpRuntime)
        return Fail("Runtime CSharpSensorRuntime değil.");

    Console.WriteLine($"Backend count before start : {csharpRuntime.BackendCount}");
    Console.WriteLine($"Has backends               : {csharpRuntime.HasBackends}");

    if (csharpRuntime.BackendCount != 2)
        return Fail("Beklenen backend sayısı 2 olmalıydı. Beklenen: sim_imu + sim_gps.");

    await runtime.StartAsync();

    Console.WriteLine();
    Console.WriteLine("Runtime started.");
    Console.WriteLine($"Is running : {runtime.IsRunning}");

    var samples = await runtime.ReadBatchAsync();

    PrintSamples(samples);

    var health = runtime.GetHealth();
    PrintHealth(
        health.SensorCount,
        health.HealthyCount,
        health.DegradedCount,
        health.StaleCount,
        health.OfflineCount,
        health.HasCriticalIssue,
        health.Summary
    );

    await runtime.StopAsync();

    Console.WriteLine();
    Console.WriteLine("Runtime stopped.");
    Console.WriteLine($"Is running : {runtime.IsRunning}");

    if (!ValidateHasImuAndGps(samples))
        return false;

    Console.ForegroundColor = ConsoleColor.Green;
    Console.WriteLine();
    Console.WriteLine("PASS: Default auto-wiring çalışıyor. sim_imu + sim_gps sample üretti.");
    Console.ResetColor();

    return true;
}

static async Task<bool> RunTruthFedScenarioAsync()
{
    Console.WriteLine("[2] Truth-fed CSharpPrimary sensor scenario");
    Console.WriteLine();

    var truthProvider = new PhysicsTruthProvider("SmokeTestTruthProvider");

    var truth = new PhysicsTruthState(
        VehicleId: "SMOKE-VEHICLE-001",
        TimestampUtc: DateTime.UtcNow,
        Position: new Vec3(12.5, -4.25, 1.2),
        Velocity: new Vec3(2.0, 1.0, 0.0),
        Acceleration: new Vec3(0.3, -0.1, 0.05),
        Orientation: new Orientation(3.0, -2.0, 47.0),
        AngularVelocityDegSec: new Vec3(1.5, -0.5, 12.0),
        AngularAccelerationDegSec: Vec3.Zero,
        LastAppliedLoads: PhysicsLoads.Zero,
        EnvironmentSummary: "SMOKE_TEST",
        FrameId: "map",
        TraceId: "truth-fed-smoke-test"
    );

    truthProvider.Publish(truth);

    var options = SensorRuntimeOptions.Default();

    options.Mode = SensorRuntimeMode.CSharpPrimary;
    options.EnableDefaultSimSensors = true;
    options.EnableImu = true;
    options.EnableGps = true;
    options.EnableLidar = false;
    options.EnableCamera = false;

    var registry = new SensorBackendRegistry()
        .Register(
            key: "sim_imu",
            factory: _ => new Hydronom.Runtime.Sensors.Backends.Sim.SimImuSensor(truthProvider: truthProvider)
        )
        .Register(
            key: "sim_gps",
            factory: _ => new Hydronom.Runtime.Sensors.Backends.Sim.SimGpsSensor(truthProvider: truthProvider)
        );

    var builder = new SensorRuntimeBuilder(registry);
    var runtime = builder.Build(options);

    Console.WriteLine($"Runtime type : {runtime.GetType().Name}");
    Console.WriteLine($"Runtime mode : {runtime.Mode}");
    Console.WriteLine($"Truth available : {truthProvider.IsAvailable}");
    Console.WriteLine($"Truth last UTC  : {truthProvider.LastTruthUtc:O}");

    if (runtime is not CSharpSensorRuntime csharpRuntime)
        return Fail("Truth-fed runtime CSharpSensorRuntime değil.");

    Console.WriteLine($"Backend count before start : {csharpRuntime.BackendCount}");
    Console.WriteLine($"Has backends               : {csharpRuntime.HasBackends}");

    if (csharpRuntime.BackendCount != 2)
        return Fail("Truth-fed senaryoda beklenen backend sayısı 2 olmalıydı.");

    await runtime.StartAsync();

    var samples = await runtime.ReadBatchAsync();

    PrintSamples(samples);

    await runtime.StopAsync();

    if (!ValidateHasImuAndGps(samples))
        return false;

    var gpsSample = samples.First(x => x.DataKind == SensorDataKind.Gps);
    var imuSample = samples.First(x => x.DataKind == SensorDataKind.Imu);

    if (gpsSample.Data is not GpsSampleData gps)
        return Fail("GPS sample data tipi GpsSampleData değil.");

    if (imuSample.Data is not ImuSampleData imu)
        return Fail("IMU sample data tipi ImuSampleData değil.");

    var gpsX = gps.X ?? 0.0;
    var gpsY = gps.Y ?? 0.0;
    var gpsZ = gps.Z ?? 0.0;

    var imuRollDeg = imu.RollDeg ?? 0.0;
    var imuPitchDeg = imu.PitchDeg ?? 0.0;
    var imuYawDeg = imu.YawDeg ?? 0.0;

    Console.WriteLine();
    Console.WriteLine("Truth-fed checks:");
    Console.WriteLine($"- GPS X/Y/Z          : {gpsX:F3}, {gpsY:F3}, {gpsZ:F3}");
    Console.WriteLine($"- Truth X/Y/Z        : {truth.Position.X:F3}, {truth.Position.Y:F3}, {truth.Position.Z:F3}");
    Console.WriteLine($"- IMU Roll/Pitch/Yaw : {imuRollDeg:F3}, {imuPitchDeg:F3}, {imuYawDeg:F3}");
    Console.WriteLine($"- Truth R/P/Y        : {truth.Orientation.RollDeg:F3}, {truth.Orientation.PitchDeg:F3}, {truth.Orientation.YawDeg:F3}");

    /*
     * GPS içinde noise olduğu için X/Y değerlerini birebir eşitlemiyoruz.
     * Noise scale options'a bağlıdır. Burada makul toleransla truth'a yakınlık kontrol edilir.
     */
    if (Math.Abs(gpsX - truth.Position.X) > 2.0)
        return Fail($"GPS X truth'a yakın değil. gps.X={gpsX:F3}, truth.X={truth.Position.X:F3}");

    if (Math.Abs(gpsY - truth.Position.Y) > 2.0)
        return Fail($"GPS Y truth'a yakın değil. gps.Y={gpsY:F3}, truth.Y={truth.Position.Y:F3}");

    if (Math.Abs(gpsZ - truth.Position.Z) > 0.001)
        return Fail($"GPS Z truth ile uyumlu değil. gps.Z={gpsZ:F3}, truth.Z={truth.Position.Z:F3}");

    if (Math.Abs(imuRollDeg - truth.Orientation.RollDeg) > 0.001)
        return Fail($"IMU roll truth ile uyumlu değil. imu.Roll={imuRollDeg:F3}, truth.Roll={truth.Orientation.RollDeg:F3}");

    if (Math.Abs(imuPitchDeg - truth.Orientation.PitchDeg) > 0.001)
        return Fail($"IMU pitch truth ile uyumlu değil. imu.Pitch={imuPitchDeg:F3}, truth.Pitch={truth.Orientation.PitchDeg:F3}");

    if (Math.Abs(imuYawDeg - truth.Orientation.YawDeg) > 0.001)
        return Fail($"IMU yaw truth ile uyumlu değil. imu.Yaw={imuYawDeg:F3}, truth.Yaw={truth.Orientation.YawDeg:F3}");

    Console.ForegroundColor = ConsoleColor.Green;
    Console.WriteLine();
    Console.WriteLine("PASS: Truth-fed sim IMU/GPS PhysicsTruthState üzerinden sample üretti.");
    Console.ResetColor();

    return true;
}

static async Task<bool> RunTruthFedLidarRaycastScenarioAsync()
{
    Console.WriteLine("[3] Truth-fed Sim LiDAR raycast scenario");
    Console.WriteLine();

    var truthProvider = new PhysicsTruthProvider("SmokeTestLidarTruthProvider");

    var truth = new PhysicsTruthState(
        VehicleId: "SMOKE-LIDAR-VEHICLE-001",
        TimestampUtc: DateTime.UtcNow,
        Position: Vec3.Zero,
        Velocity: Vec3.Zero,
        Acceleration: Vec3.Zero,
        Orientation: new Orientation(0.0, 0.0, 0.0),
        AngularVelocityDegSec: Vec3.Zero,
        AngularAccelerationDegSec: Vec3.Zero,
        LastAppliedLoads: PhysicsLoads.Zero,
        EnvironmentSummary: "LIDAR_RAYCAST_SMOKE_TEST",
        FrameId: "map",
        TraceId: "truth-fed-lidar-smoke-test"
    );

    truthProvider.Publish(truth);

    var worldModel = new RuntimeWorldModel();

    worldModel.Upsert(new HydronomWorldObject
    {
        Id = "obstacle_front_10m",
        Kind = "obstacle",
        Name = "Front Obstacle 10m",
        Layer = "obstacle",
        X = 10.0,
        Y = 0.0,
        Z = 0.0,
        Radius = 0.5,
        IsActive = true,
        IsBlocking = true
    });

    var options = SensorRuntimeOptions.Default();

    options.Mode = SensorRuntimeMode.CSharpPrimary;
    options.EnableDefaultSimSensors = true;
    options.EnableImu = false;
    options.EnableGps = false;
    options.EnableLidar = true;
    options.EnableCamera = false;

    var lidarOptions = new SimLidarBackendOptions
    {
        SensorId = "lidar0",
        Source = "sim_lidar",
        FrameId = "lidar_link",
        CalibrationId = "smoke_test_lidar",
        RateHz = 10.0,
        RangeMinMeters = 0.05,
        RangeMaxMeters = 30.0,
        FovDeg = 180.0,
        BeamCount = 181,
        NoiseMeters = 0.0,
        UseWorldModel = true
    };

    var registry = new SensorBackendRegistry()
        .Register(
            key: "sim_lidar",
            factory: _ => new SimLidarBackend(
                options: lidarOptions,
                truthProvider: truthProvider,
                worldModel: worldModel
            )
        );

    var builder = new SensorRuntimeBuilder(registry);
    var runtime = builder.Build(options);

    Console.WriteLine($"Runtime type : {runtime.GetType().Name}");
    Console.WriteLine($"Runtime mode : {runtime.Mode}");
    Console.WriteLine($"Truth available : {truthProvider.IsAvailable}");
    Console.WriteLine($"World object count : {worldModel.Count}");

    if (runtime is not CSharpSensorRuntime csharpRuntime)
        return Fail("LiDAR runtime CSharpSensorRuntime değil.");

    Console.WriteLine($"Backend count before start : {csharpRuntime.BackendCount}");
    Console.WriteLine($"Has backends               : {csharpRuntime.HasBackends}");

    if (csharpRuntime.BackendCount != 1)
        return Fail("LiDAR senaryoda beklenen backend sayısı 1 olmalıydı.");

    await runtime.StartAsync();

    var samples = await runtime.ReadBatchAsync();

    PrintSamples(samples);

    await runtime.StopAsync();

    if (samples.Count != 1)
        return Fail($"LiDAR senaryoda 1 sample bekleniyordu. Actual={samples.Count}");

    var lidarSample = samples.FirstOrDefault(x => x.DataKind == SensorDataKind.Lidar);

    if (lidarSample.Data is not LaserScan scan)
        return Fail("LiDAR sample data tipi LaserScan değil.");

    Console.WriteLine();
    Console.WriteLine("LiDAR checks:");
    Console.WriteLine($"- Beam count       : {scan.BeamCount}");
    Console.WriteLine($"- Has ranges       : {scan.HasRanges}");
    Console.WriteLine($"- Nearest range    : {scan.NearestRangeMeters?.ToString("F3") ?? "null"}");
    Console.WriteLine($"- Obstacle hints   : {scan.ObstacleHints.Count}");

    if (!scan.IsValidObservation || lidarSample.TimestampUtc != truth.TimestampUtc ||
        lidarSample.SimulationProvenance is not { } evidence || evidence.TruthTraceId != truth.TraceId ||
        evidence.WorldRevision != worldModel.Capture().Revision || scan.PointFrameId != "map" || scan.BearingFrameId != "lidar_link")
        return Fail("LiDAR observation evidence or frame is incorrect.");

    var corruptRanges = scan.RangesMeters.ToArray();
    corruptRanges[0] = double.NaN;
    var corruptScan = (scan with { RangesMeters = corruptRanges }).Sanitized();
    if (corruptScan.IsValidObservation || !double.IsNaN(corruptScan.RangesMeters[0]))
        return Fail("Corrupt LiDAR range must not become a clear beam.");

    if (!scan.HasRanges)
        return Fail("LaserScan range üretmedi.");

    if (scan.BeamCount != 181)
        return Fail($"LaserScan beam count 181 olmalıydı. Actual={scan.BeamCount}");

    var nearest = scan.NearestRangeMeters;

    if (nearest is null)
        return Fail("LaserScan nearest range null geldi.");

    /*
     * Obstacle merkezi 10 m'de, radius 0.5 m.
     * Ray dairenin ön yüzeyine çarpacağı için beklenen mesafe yaklaşık 9.5 m'dir.
     */
    if (Math.Abs(nearest.Value - 9.5) > 0.25)
        return Fail($"LiDAR nearest range beklenen değere yakın değil. nearest={nearest.Value:F3}, expected≈9.5");

    var hasObstacleHint = scan.ObstacleHints.Any(x =>
        x.ObjectId.Equals("obstacle_front_10m", StringComparison.OrdinalIgnoreCase));

    if (!hasObstacleHint)
        return Fail("LaserScan obstacle_front_10m için obstacle hint üretmedi.");

    Console.ForegroundColor = ConsoleColor.Green;
    Console.WriteLine();
    Console.WriteLine("PASS: Truth-fed Sim LiDAR RuntimeWorldModel içindeki obstacle'ı raycast ile gördü.");
    Console.ResetColor();

    return true;
}

static async Task<bool> RunObservationAuthorityScenarioAsync()
{
    var provider = new PhysicsTruthProvider("observation-regression");
    var world = new RuntimeWorldModel();
    var options = new SimLidarBackendOptions { BeamCount = 3, FovDeg = 20, NoiseMeters = 0 };
    ISensorBackend[] backends =
    [
        new SimGpsSensor(truthProvider: provider),
        new SimImuSensor(truthProvider: provider),
        new SimDepthSensor(truthProvider: provider),
        new SimLidarBackend(options, truthProvider: provider, worldModel: world)
    ];
    var stale = new PhysicsTruthState(
        VehicleId: "OBSERVATION-VEHICLE", TimestampUtc: DateTime.UtcNow.AddSeconds(-3),
        Position: Vec3.Zero, Velocity: Vec3.Zero, Acceleration: Vec3.Zero,
        Orientation: new Orientation(0, 0, 0), AngularVelocityDegSec: Vec3.Zero,
        AngularAccelerationDegSec: Vec3.Zero, LastAppliedLoads: PhysicsLoads.Zero,
        EnvironmentSummary: "regression", FrameId: "map", TraceId: "stale-truth");

    async Task AssertUnavailable()
    {
        foreach (var backend in backends)
        {
            var sample = await backend.ReadAsync();
            if (sample is not { } value || value.IsValid || value.Data is not null ||
                value.TimestampUtc != default || value.Quality.Valid)
                throw new InvalidOperationException("Missing or stale truth produced a usable observation.");
        }
    }

    foreach (var backend in backends)
        await backend.OpenAsync();
    try
    {
        await AssertUnavailable();
        provider.Publish(stale);
        await AssertUnavailable();

        var truth = stale with { TimestampUtc = DateTime.UtcNow.AddMilliseconds(-100), TraceId = "fresh-truth" };
        provider.Publish(truth);
        foreach (var backend in backends)
        {
            for (int i = 0; i < 2; i++)
            {
                var sample = await backend.ReadAsync();
                if (sample is not { } value || !value.IsValid ||
                    value.TimestampUtc != truth.TimestampUtc || value.Timing.CaptureUtc != truth.TimestampUtc ||
                    value.SimulationProvenance is not { } evidence || evidence.VehicleId != truth.VehicleId ||
                    evidence.TruthTraceId != truth.TraceId ||
                    (backend is SimLidarBackend && evidence.WorldRevision != world.Capture().Revision))
                    return Fail("Repeated read failed to preserve truth time and provenance.");
            }
        }

        foreach (var rejected in new[]
        {
            truth, stale, truth with { TimestampUtc = DateTime.UtcNow.AddSeconds(1) },
            truth with { TimestampUtc = DateTime.UtcNow, Position = new Vec3(double.NaN, 0, 0) }
        })
        {
            try
            {
                provider.Publish(rejected);
                return Fail("Truth provider accepted duplicate, regressing, future or non-finite truth.");
            }
            catch (ArgumentException) { }
        }
        if (provider.GetLatestTruth() != truth)
            return Fail("Rejected truth replaced the accepted observation.");

        var noWorld = new SimLidarBackend(options, truthProvider: provider);
        await noWorld.OpenAsync();
        try
        {
            if (await noWorld.ReadAsync() is not { IsValid: false, Data: null })
                return Fail("LiDAR without world must not generate a clear scan.");
        }
        finally { await noWorld.CloseAsync(); }

        provider.Clear();
        await AssertUnavailable();
    }
    finally
    {
        foreach (var backend in backends)
            await backend.CloseAsync();
    }

    world.Upsert(new HydronomWorldObject
    {
        Id = "old", Kind = "obstacle", X = 10, Radius = 0.5, IsActive = true, IsBlocking = true
    });
    var captured = world.Capture();
    var frozen = new SimWorldRaycaster2D(captured);
    var ray = SimRay2D.FromAngleDeg(0, 0, 0, 30);
    world.ReplaceAll(new[]
    {
        new HydronomWorldObject
        {
            Id = "new", Kind = "obstacle", X = 20, Radius = 0.5, IsActive = true, IsBlocking = true
        }
    });
    var current = new SimWorldRaycaster2D(world.Capture());
    if (frozen.WorldRevision == current.WorldRevision ||
        frozen.Cast(ray).ObjectId != "old" || current.Cast(ray).ObjectId != "new" ||
        !frozen.Cast(SimRay2D.FromAngleDeg(10, 0, 0, 30)).Hit ||
        frozen.Cast(SimRay2D.FromAngleDeg(10, 0, 0, 30)).DistanceMeters != 0)
        return Fail("Frozen world revision or occupied-origin raycast failed.");

    Console.WriteLine("PASS: truth outage, stale/duplicate/future/non-finite truth, timestamp preservation and frozen world revision.");
    return true;
}

static async Task<bool> RunLifecycleAndConfigurationValidationScenarioAsync()
{
    Console.WriteLine();
    Console.WriteLine("[4] Sensor lifecycle rollback, configuration validation & RandomSeed determinism");

    // 4.1 SensorRuntimeOptions validation + post-construction mutation isolation
    foreach (var bad in new[]
    {
        new SensorRuntimeOptions { StaleSampleMs = 0 },
        new SensorRuntimeOptions { StaleSampleMs = -5 },
        new SensorRuntimeOptions { StaleSampleMs = double.NaN },
        new SensorRuntimeOptions { RuntimeRateHz = 0 },
        new SensorRuntimeOptions { RuntimeRateHz = double.PositiveInfinity },
        new SensorRuntimeOptions { ConsecutiveFailureWarningThreshold = 0 },
        new SensorRuntimeOptions { ConsecutiveFailureWarningThreshold = 5, ConsecutiveFailureCriticalThreshold = 3 }
    })
    {
        try
        {
            _ = new CSharpSensorRuntime(bad);
            return Fail("CSharpSensorRuntime accepted invalid SensorRuntimeOptions.");
        }
        catch (ArgumentOutOfRangeException) { }
    }

    var mutableRuntimeOptions = new SensorRuntimeOptions { StaleSampleMs = 500.0, RuntimeRateHz = 20.0 };
    var isolatedRuntime = new CSharpSensorRuntime(mutableRuntimeOptions);
    mutableRuntimeOptions.StaleSampleMs = -10.0; // Mutating caller options must not corrupt the runtime snapshot.
    isolatedRuntime.AddBackend(new SimImuSensor());
    await isolatedRuntime.StartAsync();
    var isolatedBatch = await isolatedRuntime.ReadBatchAsync();
    await isolatedRuntime.StopAsync();
    if (isolatedBatch.Count != 1)
        return Fail("Post-construction SensorRuntimeOptions mutation affected CSharpSensorRuntime.");

    // 4.2 Duplicate SensorId rejection & AddBackend-while-running rejection
    var dupRuntime = new CSharpSensorRuntime();
    dupRuntime.AddBackend(new SimImuSensor());
    try
    {
        dupRuntime.AddBackend(new SimImuSensor());
        return Fail("CSharpSensorRuntime accepted duplicate SensorId.");
    }
    catch (ArgumentException) { }

    await dupRuntime.StartAsync();
    try
    {
        dupRuntime.AddBackend(new SimGpsSensor());
        return Fail("CSharpSensorRuntime allowed AddBackend while running.");
    }
    catch (InvalidOperationException) { }
    finally
    {
        await dupRuntime.StopAsync();
    }

    // 4.3 StopAsync leaves IsRunning=false and ReadBatchAsync returns empty; restart works cleanly
    var stoppedSamples = await dupRuntime.ReadBatchAsync();
    if (dupRuntime.IsRunning || stoppedSamples.Count != 0)
        return Fail("Stopped CSharpSensorRuntime must not report running or emit samples.");
    await dupRuntime.StartAsync();
    var restartedSamples = await dupRuntime.ReadBatchAsync();
    await dupRuntime.StopAsync();
    if (restartedSamples.Count != 1)
        return Fail("Restarted CSharpSensorRuntime failed to emit samples.");

    // 4.4 Atomic rollback when a subsequent backend fails OpenAsync
    var firstBackend = new ProbeSensorBackend("probe_first");
    var failingBackend = new ProbeSensorBackend("probe_fail", failOpen: true);
    var rollbackRuntime = new CSharpSensorRuntime();
    rollbackRuntime.AddBackend(firstBackend);
    rollbackRuntime.AddBackend(failingBackend);
    try
    {
        await rollbackRuntime.StartAsync();
        return Fail("StartAsync should have thrown when second backend OpenAsync failed.");
    }
    catch (InvalidOperationException) { }

    if (rollbackRuntime.IsRunning || firstBackend.IsOpen || firstBackend.CloseCount != 1)
        return Fail($"Atomic rollback failed: isRunning={rollbackRuntime.IsRunning}, firstOpen={firstBackend.IsOpen}, closeCount={firstBackend.CloseCount}.");

    // 4.5 StopAsync closes remaining backends even if one CloseAsync throws
    var closeFailA = new ProbeSensorBackend("probe_close_a");
    var closeFailB = new ProbeSensorBackend("probe_close_b", failClose: true);
    var stopResilienceRuntime = new CSharpSensorRuntime();
    stopResilienceRuntime.AddBackend(closeFailA);
    stopResilienceRuntime.AddBackend(closeFailB);
    await stopResilienceRuntime.StartAsync();
    await stopResilienceRuntime.StopAsync();
    if (stopResilienceRuntime.IsRunning || closeFailA.IsOpen || closeFailA.CloseCount != 1)
        return Fail("StopAsync failed to close earlier backends after a later backend CloseAsync threw.");

    // 4.6 Sim sensor options validation (IMU, GPS, Depth, LiDAR)
    foreach (Action badCtor in new Action[]
    {
        () => _ = new SimImuSensor(new SimImuSensorOptions { RateHz = 0 }),
        () => _ = new SimImuSensor(new SimImuSensorOptions { NoiseScale = -0.1 }),
        () => _ = new SimImuSensor(new SimImuSensorOptions { SimYawRateDegPerSec = double.NaN }),
        () => _ = new SimImuSensor(new SimImuSensorOptions { Source = " " }),
        () => _ = new SimGpsSensor(new SimGpsSensorOptions { RateHz = -1 }),
        () => _ = new SimGpsSensor(new SimGpsSensorOptions { OriginLat = 91.0 }),
        () => _ = new SimGpsSensor(new SimGpsSensorOptions { OriginLon = -181.0 }),
        () => _ = new SimGpsSensor(new SimGpsSensorOptions { SimHdop = 0 }),
        () => _ = new SimGpsSensor(new SimGpsSensorOptions { PositionNoiseMeters = -0.01 }),
        () => _ = new SimDepthSensor(new SimDepthSensorOptions { RateHz = double.NaN }),
        () => _ = new SimDepthSensor(new SimDepthSensorOptions { DepthNoiseMeters = -1 }),
        () => _ = new SimDepthSensor(new SimDepthSensorOptions { SurfacePressureKPa = 0 }),
        () => _ = new SimDepthSensor(new SimDepthSensorOptions { PressureKPaPerMeter = -9.81 }),
        () => _ = new SimDepthSensor(new SimDepthSensorOptions { ProceduralDepthMeters = -0.5 }),
        () => _ = new SimLidarBackend(new SimLidarBackendOptions { RangeMinMeters = 0 }),
        () => _ = new SimLidarBackend(new SimLidarBackendOptions { RangeMinMeters = 10, RangeMaxMeters = 5 }),
        () => _ = new SimLidarBackend(new SimLidarBackendOptions { BeamCount = 1 }),
        () => _ = new SimLidarBackend(new SimLidarBackendOptions { BeamCount = 4097 }),
        () => _ = new SimLidarBackend(new SimLidarBackendOptions { FovDeg = 0 }),
        () => _ = new SimLidarBackend(new SimLidarBackendOptions { FovDeg = 361 }),
        () => _ = new SimLidarBackend(new SimLidarBackendOptions { NoiseMeters = -0.1 })
    })
    {
        try
        {
            badCtor();
            return Fail("A simulated sensor accepted invalid options.");
        }
        catch (ArgumentException) { }
    }

    // 4.7 Deterministic RandomSeed verification across all 4 simulated sensor backends
    var detTruthProvider = new PhysicsTruthProvider("seed-determinism");
    detTruthProvider.Publish(new PhysicsTruthState(
        VehicleId: "SEED-VEHICLE",
        TimestampUtc: DateTime.UtcNow.AddMilliseconds(-50),
        Position: new Vec3(4.0, -3.0, -1.5),
        Velocity: new Vec3(1.2, 0.3, -0.1),
        Acceleration: new Vec3(0.2, -0.1, 0.05),
        Orientation: new Orientation(2.5, -1.5, 33.0),
        AngularVelocityDegSec: new Vec3(0.5, -0.2, 4.0),
        AngularAccelerationDegSec: Vec3.Zero,
        LastAppliedLoads: PhysicsLoads.Zero,
        EnvironmentSummary: "SEED_TEST",
        FrameId: "map",
        TraceId: "seed-truth-1"));

    var detWorld = new RuntimeWorldModel();
    detWorld.Upsert(new HydronomWorldObject
    {
        Id = "seed_obs", Kind = "obstacle", X = 12.0, Y = 0.0, Z = 0.0, Radius = 0.6, IsActive = true, IsBlocking = true
    });

    const int seed = 20261227;
    var gpsA = new SimGpsSensor(new SimGpsSensorOptions { PositionNoiseMeters = 0.25, RandomSeed = seed }, truthProvider: detTruthProvider);
    var gpsB = new SimGpsSensor(new SimGpsSensorOptions { PositionNoiseMeters = 0.25, RandomSeed = seed }, truthProvider: detTruthProvider);
    var imuA = new SimImuSensor(new SimImuSensorOptions { NoiseScale = 0.05, RandomSeed = seed }, truthProvider: detTruthProvider);
    var imuB = new SimImuSensor(new SimImuSensorOptions { NoiseScale = 0.05, RandomSeed = seed }, truthProvider: detTruthProvider);
    var depthA = new SimDepthSensor(new SimDepthSensorOptions { DepthNoiseMeters = 0.08, RandomSeed = seed }, truthProvider: detTruthProvider);
    var depthB = new SimDepthSensor(new SimDepthSensorOptions { DepthNoiseMeters = 0.08, RandomSeed = seed }, truthProvider: detTruthProvider);
    var lidarA = new SimLidarBackend(new SimLidarBackendOptions { BeamCount = 11, FovDeg = 60, NoiseMeters = 0.05, RandomSeed = seed }, truthProvider: detTruthProvider, worldModel: detWorld);
    var lidarB = new SimLidarBackend(new SimLidarBackendOptions { BeamCount = 11, FovDeg = 60, NoiseMeters = 0.05, RandomSeed = seed }, truthProvider: detTruthProvider, worldModel: detWorld);

    ISensorBackend[] detBackends = [gpsA, gpsB, imuA, imuB, depthA, depthB, lidarA, lidarB];
    foreach (var b in detBackends) await b.OpenAsync();
    try
    {
        for (int i = 0; i < 5; i++)
        {
            var gA = (GpsSampleData)(await gpsA.ReadAsync())!.Value.Data!;
            var gB = (GpsSampleData)(await gpsB.ReadAsync())!.Value.Data!;
            if (gA.X != gB.X || gA.Y != gB.Y)
                return Fail("SimGpsSensor with identical RandomSeed diverged.");

            var iA = (ImuSampleData)(await imuA.ReadAsync())!.Value.Data!;
            var iB = (ImuSampleData)(await imuB.ReadAsync())!.Value.Data!;
            if (iA.Ax != iB.Ax || iA.Ay != iB.Ay || iA.Az != iB.Az || iA.TemperatureC != iB.TemperatureC)
                return Fail("SimImuSensor with identical RandomSeed diverged.");

            var dA = (DepthSampleData)(await depthA.ReadAsync())!.Value.Data!;
            var dB = (DepthSampleData)(await depthB.ReadAsync())!.Value.Data!;
            if (dA.DepthMeters != dB.DepthMeters || dA.PressureKPa != dB.PressureKPa)
                return Fail("SimDepthSensor with identical RandomSeed diverged.");

            var lA = (LaserScan)(await lidarA.ReadAsync())!.Value.Data!;
            var lB = (LaserScan)(await lidarB.ReadAsync())!.Value.Data!;
            if (!lA.RangesMeters.SequenceEqual(lB.RangesMeters))
                return Fail("SimLidarBackend with identical RandomSeed diverged.");
        }
    }
    finally
    {
        foreach (var b in detBackends) await b.CloseAsync();
    }

    Console.WriteLine("PASS: sensor lifecycle rollback, duplicate/running guards, strict option validation and RandomSeed determinism.");
    return true;
}

static bool ValidateHasImuAndGps(IReadOnlyList<Hydronom.Core.Sensors.Common.Models.SensorSample> samples)
{
    if (samples.Count < 2)
        return Fail("En az 2 sample bekleniyordu: IMU + GPS.");

    var hasImu = samples.Any(x => x.DataKind == SensorDataKind.Imu);
    var hasGps = samples.Any(x => x.DataKind == SensorDataKind.Gps);

    if (!hasImu || !hasGps)
        return Fail($"IMU/GPS sample eksik. hasImu={hasImu}, hasGps={hasGps}");

    return true;
}

static void PrintSamples(IReadOnlyList<Hydronom.Core.Sensors.Common.Models.SensorSample> samples)
{
    Console.WriteLine();
    Console.WriteLine($"Sample count : {samples.Count}");

    foreach (var sample in samples)
    {
        Console.WriteLine(
            $"- {sample.Sensor.SensorId} | source={sample.Sensor.SourceId} | kind={sample.DataKind} | valid={sample.IsValid} | seq={sample.Sequence}"
        );
    }
}

static void PrintHealth(
    int sensorCount,
    int healthyCount,
    int degradedCount,
    int staleCount,
    int offlineCount,
    bool hasCriticalIssue,
    string summary)
{
    Console.WriteLine();
    Console.WriteLine("Health:");
    Console.WriteLine($"- Sensor count       : {sensorCount}");
    Console.WriteLine($"- Healthy count      : {healthyCount}");
    Console.WriteLine($"- Degraded count     : {degradedCount}");
    Console.WriteLine($"- Stale count        : {staleCount}");
    Console.WriteLine($"- Offline count      : {offlineCount}");
    Console.WriteLine($"- Has critical issue : {hasCriticalIssue}");
    Console.WriteLine($"- Summary            : {summary}");
}

static bool Fail(string message)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine($"FAIL: {message}");
    Console.ResetColor();
    return false;
}

sealed class ProbeSensorBackend : ISensorBackend
{
    private readonly bool _failOpen;
    private readonly bool _failClose;

    public ProbeSensorBackend(string sensorId, bool failOpen = false, bool failClose = false)
    {
        _failOpen = failOpen;
        _failClose = failClose;
        Identity = SensorIdentity.Create(sensorId, "probe", SensorDataKind.Custom, "base_link", "Probe");
        Source = SensorSourceInfo.Sim("probe");
        Capabilities = SensorCapabilitySet.Empty;
    }

    public SensorIdentity Identity { get; }
    public SensorSourceInfo Source { get; }
    public SensorCapabilitySet Capabilities { get; }
    public bool IsOpen { get; private set; }
    public int CloseCount { get; private set; }

    public ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_failOpen)
            throw new InvalidOperationException($"Simulated OpenAsync failure for {Identity.SensorId}.");
        IsOpen = true;
        return ValueTask.CompletedTask;
    }

    public ValueTask CloseAsync(CancellationToken cancellationToken = default)
    {
        CloseCount++;
        IsOpen = false;
        if (_failClose)
            throw new InvalidOperationException($"Simulated CloseAsync failure for {Identity.SensorId}.");
        return ValueTask.CompletedTask;
    }

    public ValueTask<SensorSample?> ReadAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult<SensorSample?>(null);

    public SensorHealthSnapshot GetHealthSnapshot() => new(
        SensorId: Identity.SensorId,
        SourceId: Identity.SourceId,
        DataKind: Identity.DataKind,
        State: IsOpen ? SensorHealthState.Simulated : SensorHealthState.Offline,
        TimestampUtc: DateTime.UtcNow,
        LastSampleUtc: default,
        LastGoodSampleUtc: default,
        LastSampleAgeMs: double.PositiveInfinity,
        EffectiveRateHz: 1,
        TargetRateHz: 1,
        ErrorCount: 0,
        ConsecutiveFailureCount: 0,
        LastError: "",
        BackendKind: SensorBackendKind.Sim,
        BackendName: "probe",
        Simulated: true,
        Replay: false,
        Summary: "probe");

    public ValueTask<SensorHealthSnapshot> CheckHealthAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult(GetHealthSnapshot());
}