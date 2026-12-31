using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Sensors.Common.Abstractions;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Simulation.Truth;
using Hydronom.Core.State.Authority;
using Hydronom.Core.Time;
using Hydronom.Runtime.FusionRuntime;
using Hydronom.Runtime.Operations.Snapshots;
using Hydronom.Runtime.Sensors.Backends.Common;
using Hydronom.Runtime.Sensors.Backends.Sim;
using Hydronom.Runtime.Sensors.Faults;
using Hydronom.Runtime.Sensors.Runtime;
using Hydronom.Runtime.Simulation.Physics;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Runtime.Telemetry;
using Hydronom.Runtime.World.Runtime;
using Hydronom.Runtime.Vehicles;
using Microsoft.Extensions.Configuration;

partial class Program
{
    /// <summary>
    /// Runtime ana dÃƒÂ¶ngÃƒÂ¼sÃƒÂ¼nde kullanÃ„Â±lacak C# Primary telemetry pipeline ÃƒÂ§alÃ„Â±Ã…Å¸ma zamanÃ„Â± tutucusu.
    ///
    /// Bu yapÃ„Â± sensÃƒÂ¶r verisini TCP'den almaz.
    /// C# Primary akÃ„Â±Ã…Å¸ta sensÃƒÂ¶rler runtime iÃƒÂ§inde okunur; TCP yalnÃ„Â±zca Gateway/Ops telemetry yayÃ„Â±nÃ„Â± iÃƒÂ§in kullanÃ„Â±lÃ„Â±r.
    /// </summary>
    private sealed class RuntimeTelemetryRuntime : IAsyncDisposable
    {
        private readonly PhysicsTruthProvider _truthProvider;

        public RuntimeTelemetryRuntime(
            RuntimeTelemetryPipeline pipeline,
            PhysicsTruthProvider truthProvider,
            string vehicleId,
            int everyTicks,
            int logEveryTicks,
            SensorFaultAuditRecorder? faultAudit = null)
        {
            Pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
            _truthProvider = truthProvider ?? throw new ArgumentNullException(nameof(truthProvider));

            VehicleId = string.IsNullOrWhiteSpace(vehicleId)
                ? "hydronom-main"
                : vehicleId.Trim();

            EveryTicks = everyTicks <= 0 ? 1 : everyTicks;
            LogEveryTicks = logEveryTicks <= 0 ? 50 : logEveryTicks;
            FaultAudit = faultAudit;
        }

        public RuntimeTelemetryPipeline Pipeline { get; }

        public CapabilityDrivenStateEstimator? Estimator { get; init; }

        public string VehicleId { get; }

        public int EveryTicks { get; }

        public int LogEveryTicks { get; }

        public SensorFaultAuditRecorder? FaultAudit { get; }

        public bool TryPublishSimulationTruth(SimulationControlSnapshot committed)
        {
            if (!string.Equals(committed.VehicleId, VehicleId, StringComparison.Ordinal) ||
                !committed.TryCreatePhysicsTruth(out var truth))
                return false;

            _truthProvider.Publish(truth);
            return true;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                FaultAudit?.TryWriteAuditFileIfConfigured();
            }
            finally
            {
                await Pipeline.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// RuntimeTelemetryPipeline kurulmalÃ„Â± mÃ„Â±?
    /// </summary>
    private static bool IsRuntimeTelemetryEnabled(IConfiguration config)
    {
        return ReadBool(config, "Runtime:TelemetrySummary:Enabled", true);
    }

    /// <summary>
    /// C# Primary RuntimeTelemetryPipeline oluÃ…Å¸turur.
    ///
    /// Not:
    /// - Bu pipeline runtime iÃƒÂ§indeki C# sensÃƒÂ¶r/fusion/state hattÃ„Â±nÃ„Â± kullanÃ„Â±r.
    /// - TcpJsonServer yalnÃ„Â±zca RuntimeTelemetrySummary yayÃ„Â±nlamak iÃƒÂ§in kullanÃ„Â±lÃ„Â±r.
    /// - Python/TcpJsonFrameSource fallback hattÃ„Â± bundan baÃ„Å¸Ã„Â±msÃ„Â±z kalÃ„Â±r.
    /// - Sim LiDAR aynÃ„Â± RuntimeWorldModel instance'Ã„Â±nÃ„Â± okuyarak senaryo dubalarÃ„Â±nÃ„Â±/engellerini raycast eder.
    /// </summary>
    private static RuntimeTelemetryRuntime CreateRuntimeTelemetryRuntime(
        IConfiguration config,
        TcpJsonServer? tcpJsonServer,
        string vehicleId,
        RuntimeWorldModel? runtimeWorldModel = null,
        ActiveVehicleContext? activeVehicleContext = null,
        ITimeSource? timeSource = null,
        IRuntimeTelemetryPublisher? publisherOverride = null,
        Hydronom.Runtime.Sensors.Backends.Sim.SimSurroundings? surroundings = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        var resolvedTimeSource = timeSource ?? SystemTimeSource.Shared;

        var runtimeId = ReadString(config, "Runtime:TelemetrySummary:RuntimeId", "hydronom_runtime");
        var frameId = ReadString(config, "Runtime:TelemetrySummary:FrameId", SimulationControlSnapshot.FrameId);
        if (!string.Equals(frameId, SimulationControlSnapshot.FrameId, StringComparison.Ordinal))
            throw new InvalidOperationException("Simulation diagnostic frame must be map until frame transforms are implemented.");

        var everyTicks = ReadInt(config, "Runtime:TelemetrySummary:Every", 10);
        if (everyTicks <= 0)
            throw new InvalidOperationException($"Runtime:TelemetrySummary:Every must be positive (got {everyTicks}).");

        var logEveryTicks = ReadInt(config, "Runtime:TelemetrySummary:LogEvery", 50);
        if (logEveryTicks <= 0)
            throw new InvalidOperationException($"Runtime:TelemetrySummary:LogEvery must be positive (got {logEveryTicks}).");

        var maxSampleAgeMs = ReadDouble(config, "Runtime:TelemetrySummary:MaxSampleAgeMs", 2_000.0);
        var maxInterSampleSkewMs = ReadDouble(config, "Runtime:TelemetrySummary:MaxInterSampleSkewMs", 250.0);
        if (!double.IsFinite(maxSampleAgeMs) || maxSampleAgeMs <= 0.0)
            throw new InvalidOperationException($"Runtime:TelemetrySummary:MaxSampleAgeMs must be finite and positive (got {maxSampleAgeMs}).");
        if (!double.IsFinite(maxInterSampleSkewMs) || maxInterSampleSkewMs < 0.0)
            throw new InvalidOperationException($"Runtime:TelemetrySummary:MaxInterSampleSkewMs must be finite and non-negative (got {maxInterSampleSkewMs}).");

        var truthProvider = new PhysicsTruthProvider("RuntimeTelemetryTruthProvider");
        var sensorRandomSeed =
            ReadStrictNullableInt(config, "Runtime:TelemetrySummary:RandomSeed") ??
            ReadStrictNullableInt(config, "Sensors:RandomSeed");

        SensorRuntimeOptions sensorOptions;
        ISensorRuntime sensorRuntime;
        var faultSchedule = ParseAndValidateSimSensorFaultSchedule(config);
        var sensorSourceMode = config["VehicleProfile:SensorSource"];
        var useProfileSensors =
            activeVehicleContext?.Profile is not null &&
            !string.Equals(sensorSourceMode, "Config", StringComparison.OrdinalIgnoreCase);

        SensorFaultAuditRecorder? faultAudit = faultSchedule.HasRules
            ? new SensorFaultAuditRecorder(faultSchedule, useProfileSensors ? "vehicle-profile" : "config")
            : null;

        if (useProfileSensors)
        {
            var profile = activeVehicleContext!.Profile!;
            var forceLidar = ReadBool(config, "Runtime:TelemetrySummary:Lidar:ForceWithProfile", false);
            var sensorBinding = VehicleProfileSensorMapper.Resolve(
                profile: profile,
                staleSampleMs: maxSampleAgeMs,
                randomSeedBase: sensorRandomSeed,
                forceEnableLidar: forceLidar);
            sensorOptions = sensorBinding.Options;
            sensorRuntime = VehicleProfileSensorMapper.BuildSensorRuntime(
                binding: sensorBinding,
                truthProvider: truthProvider,
                worldModel: runtimeWorldModel,
                timeSource: resolvedTimeSource,
                faultSchedule: faultSchedule,
                faultAudit: faultAudit,
                surroundings: surroundings);
        }
        else
        {
            sensorOptions = SensorRuntimeOptions.Default();
            sensorOptions.Mode = SensorRuntimeMode.CSharpPrimary;
            sensorOptions.StaleSampleMs = maxSampleAgeMs;
            sensorOptions.EnableDefaultSimSensors = ReadBool(config, "Runtime:TelemetrySummary:EnableDefaultSimSensors", true);
            sensorOptions.EnableImu = ReadBool(config, "Runtime:TelemetrySummary:EnableImu", true);
            sensorOptions.EnableGps = ReadBool(config, "Runtime:TelemetrySummary:EnableGps", true);
            sensorOptions.EnableDepth = ReadBool(config, "Runtime:TelemetrySummary:EnableDepth", false);
            sensorOptions.EnableLidar = ReadBool(config, "Runtime:TelemetrySummary:EnableLidar", true);
            sensorOptions.EnableCamera = ReadBool(config, "Runtime:TelemetrySummary:EnableCamera", false);

            var imuOptions = SimImuSensorOptions.Default();
            imuOptions.RandomSeed = sensorRandomSeed.HasValue ? sensorRandomSeed.Value + 1 : null;
            imuOptions = imuOptions.CloneValidated();

            var gpsOptions = SimGpsSensorOptions.Default();
            gpsOptions.RandomSeed = sensorRandomSeed.HasValue ? sensorRandomSeed.Value + 2 : null;
            gpsOptions = gpsOptions.CloneValidated();

            var depthOptions = SimDepthSensorOptions.Default();
            depthOptions.RandomSeed = sensorRandomSeed.HasValue ? sensorRandomSeed.Value + 3 : null;
            depthOptions = depthOptions.CloneValidated();

            var lidarOptions = SimLidarBackendOptions.Default();
            lidarOptions.SensorId = ReadString(config, "Runtime:TelemetrySummary:Lidar:SensorId", "lidar0");
            lidarOptions.Source = ReadString(config, "Runtime:TelemetrySummary:Lidar:Source", "sim_lidar");
            lidarOptions.FrameId = ReadString(config, "Runtime:TelemetrySummary:Lidar:FrameId", "lidar_link");
            lidarOptions.RateHz = ReadDouble(config, "Runtime:TelemetrySummary:Lidar:RateHz", 10.0);
            lidarOptions.BeamCount = ReadInt(config, "Runtime:TelemetrySummary:Lidar:BeamCount", 181);
            lidarOptions.FovDeg = ReadDouble(config, "Runtime:TelemetrySummary:Lidar:FovDeg", 120.0);
            lidarOptions.RangeMinMeters = ReadDouble(config, "Runtime:TelemetrySummary:Lidar:RangeMinMeters", 0.05);
            lidarOptions.RangeMaxMeters = ReadDouble(config, "Runtime:TelemetrySummary:Lidar:RangeMaxMeters", 30.0);
            lidarOptions.NoiseMeters = ReadDouble(config, "Runtime:TelemetrySummary:Lidar:NoiseMeters", 0.01);
            lidarOptions.CalibrationId = ReadString(config, "Runtime:TelemetrySummary:Lidar:CalibrationId", "sim-lidar-default");
            lidarOptions.RandomSeed = sensorRandomSeed.HasValue ? sensorRandomSeed.Value + 4 : null;

            lidarOptions = lidarOptions.CloneValidated();

            var registry = new SensorBackendRegistry()
                .Register(
                    key: "sim_imu",
                    factory: _ => FaultInjectingSensorBackend.WrapIfTargeted(
                        new Hydronom.Runtime.Sensors.Backends.Sim.SimImuSensor(
                            options: imuOptions,
                            clock: new Hydronom.Runtime.Sensors.Sim.SimSensorClock(resolvedTimeSource),
                            truthProvider: truthProvider),
                        resolvedTimeSource,
                        faultSchedule,
                        faultAudit)
                )
                .Register(
                    key: "sim_gps",
                    factory: _ => FaultInjectingSensorBackend.WrapIfTargeted(
                        new Hydronom.Runtime.Sensors.Backends.Sim.SimGpsSensor(
                            options: gpsOptions,
                            clock: new Hydronom.Runtime.Sensors.Sim.SimSensorClock(resolvedTimeSource),
                            truthProvider: truthProvider),
                        resolvedTimeSource,
                        faultSchedule,
                        faultAudit)
                )
                .Register(
                    key: "sim_depth",
                    factory: _ => FaultInjectingSensorBackend.WrapIfTargeted(
                        new Hydronom.Runtime.Sensors.Backends.Sim.SimDepthSensor(
                            options: depthOptions,
                            clock: new Hydronom.Runtime.Sensors.Sim.SimSensorClock(resolvedTimeSource),
                            truthProvider: truthProvider),
                        resolvedTimeSource,
                        faultSchedule,
                        faultAudit)
                )
                .Register(
                    key: "sim_lidar",
                    factory: _ => FaultInjectingSensorBackend.WrapIfTargeted(
                        new SimLidarBackend(
                            options: lidarOptions,
                            clock: new Hydronom.Runtime.Sensors.Sim.SimSensorClock(resolvedTimeSource),
                            truthProvider: truthProvider,
                            worldModel: runtimeWorldModel),
                        resolvedTimeSource,
                        faultSchedule,
                        faultAudit)
                );

            sensorRuntime = new SensorRuntimeBuilder(registry).Build(sensorOptions, resolvedTimeSource);
        }

        // This diagnostic estimator reads simulated sensors, not physical observations.
        var maxStateAgeMs = ReadDouble(config, "Runtime:TelemetrySummary:StateAuthority:MaxStateAgeMs", 2_000.0);
        var minConfidence = ReadDouble(config, "Runtime:TelemetrySummary:StateAuthority:MinConfidence", 0.45);
        var maxTeleportMeters = ReadDouble(config, "Runtime:TelemetrySummary:StateAuthority:MaxTeleportDistanceMeters", 50.0);
        var maxPlausibleSpeedMps = ReadDouble(config, "Runtime:TelemetrySummary:StateAuthority:MaxPlausibleSpeedMps", 50.0);
        var maxPlausibleYawRateDegSec = ReadDouble(config, "Runtime:TelemetrySummary:StateAuthority:MaxPlausibleYawRateDegSec", 360.0);
        if (!double.IsFinite(maxStateAgeMs) || maxStateAgeMs <= 0.0)
            throw new InvalidOperationException($"Runtime:TelemetrySummary:StateAuthority:MaxStateAgeMs must be finite and positive (got {maxStateAgeMs}).");
        if (!double.IsFinite(minConfidence) || minConfidence < 0.0 || minConfidence > 1.0)
            throw new InvalidOperationException($"Runtime:TelemetrySummary:StateAuthority:MinConfidence must be within [0, 1] (got {minConfidence}).");
        if (!double.IsFinite(maxTeleportMeters) || maxTeleportMeters <= 0.0)
            throw new InvalidOperationException($"Runtime:TelemetrySummary:StateAuthority:MaxTeleportDistanceMeters must be finite and positive (got {maxTeleportMeters}).");
        if (!double.IsFinite(maxPlausibleSpeedMps) || maxPlausibleSpeedMps <= 0.0)
            throw new InvalidOperationException($"Runtime:TelemetrySummary:StateAuthority:MaxPlausibleSpeedMps must be finite and positive (got {maxPlausibleSpeedMps}).");
        if (!double.IsFinite(maxPlausibleYawRateDegSec) || maxPlausibleYawRateDegSec <= 0.0)
            throw new InvalidOperationException($"Runtime:TelemetrySummary:StateAuthority:MaxPlausibleYawRateDegSec must be finite and positive (got {maxPlausibleYawRateDegSec}).");

        var policy = StateAuthorityPolicy.Simulation with
        {
            AllowPhysicsTruthAsAuthorityInSimulation = false,
            MaxStateAgeMs = maxStateAgeMs,

            /*
             * CDSE degraded modda GPS yokken IMU + Depth ile yaklaÃ…Å¸Ã„Â±k 0.48 confidence ÃƒÂ¼retebilir.
             * 0.45 eÃ…Å¸iÃ„Å¸i bu durumu kabul eder; depth-only gibi ÃƒÂ§ok dÃƒÂ¼Ã…Å¸ÃƒÂ¼k gÃƒÂ¼venli ÃƒÂ§Ã„Â±ktÃ„Â±lar ise reddedilmeye devam eder.
             */
            MinConfidence = minConfidence,

            MaxTeleportDistanceMeters = maxTeleportMeters,
            MaxPlausibleSpeedMps = maxPlausibleSpeedMps,
            MaxPlausibleYawRateDegSec = maxPlausibleYawRateDegSec,
            RequireFrameMatch = ReadBool(config, "Runtime:TelemetrySummary:StateAuthority:RequireFrameMatch", true)
        };

        var authority = new StateAuthorityManager(policy);
        var stateStore = new VehicleStateStore(vehicleId, StateAuthorityMode.Simulation, timeSource: resolvedTimeSource);
        var statePipeline = new StateUpdatePipeline(authority, stateStore);
        var stateTelemetryBridge = new StateTelemetryBridge();

        /*
         * CDSE artık runtime telemetry hattının primary estimator'ıdır.
         */
        var estimator = new CapabilityDrivenStateEstimator();
        var runner = new StateEstimatorRunner(estimator);

        var fusionHost = new FusionRuntimeHost(
            estimatorRunner: runner,
            statePipeline: statePipeline,
            stateStore: stateStore,
            stateTelemetryBridge: stateTelemetryBridge,
            timeSource: resolvedTimeSource
        );

        var activeProfileId = activeVehicleContext?.HasProfile == true
            ? activeVehicleContext.ProfileId
            : null;

        IRuntimeTelemetryPublisher publisher = publisherOverride
            ?? (tcpJsonServer is not null
                ? new TcpRuntimeTelemetryPublisher(tcpJsonServer)
                : NullRuntimeTelemetryPublisher.Instance);
        var telemetryHost = new RuntimeTelemetryHost(
            snapshotBuilder: new RuntimeOperationSnapshotBuilder(runtimeId),
            telemetryBridge: new TelemetryBridge(),
            publisher: publisher,
            activeProfileId: activeProfileId
        );

        var pipeline = new RuntimeTelemetryPipeline(
            sensorRuntime: sensorRuntime,
            fusionHost: fusionHost,
            stateStore: stateStore,
            telemetryHost: telemetryHost,
            vehicleId: vehicleId,
            frameId: frameId,
            maxSampleAgeMs: maxSampleAgeMs,
            maxInterSampleSkewMs: maxInterSampleSkewMs,
            timeSource: resolvedTimeSource
        );

        var runtime = new RuntimeTelemetryRuntime(
            pipeline: pipeline,
            truthProvider: truthProvider,
            vehicleId: vehicleId,
            everyTicks: everyTicks,
            logEveryTicks: logEveryTicks,
            faultAudit: faultAudit
        ) { Estimator = estimator };

        if (faultSchedule.HasRules)
        {
            Console.WriteLine(
                $"[SENSOR-FAULT] Armed rules={faultSchedule.Rules.Count} seed={faultSchedule.BaseSeed} " +
                $"sensorSource={(useProfileSensors ? "vehicle-profile" : "config")} " +
                $"ids={string.Join(",", faultSchedule.Rules.Select(r => $"{r.FaultId}:{r.FaultType}@{r.TargetSensor}[{r.StartSimTimeSec:F2}..{r.EndSimTimeSec:F2}s]"))}");
        }

        Console.WriteLine(
            "[RT-TEL] Enabled -> " +
            $"runtimeId={runtimeId} vehicleId={vehicleId} profileId={activeProfileId ?? "none"} " +
            $"sensorSource={(useProfileSensors ? "vehicle-profile" : "config")} every={everyTicks} ticks " +
            $"estimator={estimator.Name} " +
            $"sensors=imu:{sensorOptions.EnableImu},gps:{sensorOptions.EnableGps},depth:{sensorOptions.EnableDepth},lidar:{sensorOptions.EnableLidar},camera:{sensorOptions.EnableCamera} " +
            $"worldModel={(runtimeWorldModel is null ? "none" : "shared")}"
        );

        return runtime;
    }

    /// <summary>
    /// Belirli tick'te runtime telemetry pipeline ÃƒÂ§alÃ„Â±Ã…Å¸tÃ„Â±rÃ„Â±lmalÃ„Â± mÃ„Â±?
    /// </summary>
    private static bool ShouldTickRuntimeTelemetry(
        RuntimeTelemetryRuntime? telemetryRuntime,
        long tickIndex)
    {
        if (telemetryRuntime is null)
        {
            return false;
        }

        if (tickIndex < 0)
        {
            return false;
        }

        return tickIndex % telemetryRuntime.EveryTicks == 0;
    }

    /// <summary>
    /// Runtime telemetry pipeline'Ã„Â± gÃƒÂ¼venli Ã…Å¸ekilde ÃƒÂ§alÃ„Â±Ã…Å¸tÃ„Â±rÃ„Â±r.
    ///
    /// Telemetry yayÃ„Â±n hatasÃ„Â± ana runtime kontrol dÃƒÂ¶ngÃƒÂ¼sÃƒÂ¼nÃƒÂ¼ dÃƒÂ¼Ã…Å¸ÃƒÂ¼rmemelidir;
    /// bu yÃƒÂ¼zden exception yakalanÃ„Â±r ve yalnÃ„Â±zca loglanÃ„Â±r.
    /// </summary>
    private static async Task<RuntimeTelemetryPipelineTickResult?> TryTickRuntimeTelemetryPipelineAsync(
        RuntimeTelemetryRuntime? telemetryRuntime,
        RuntimeOptions runtime,
        SimulationControlSnapshot? committed,
        long tickIndex,
        CancellationToken cancellationToken)
    {
        if (!ShouldTickRuntimeTelemetry(telemetryRuntime, tickIndex))
        {
            return null;
        }

        if (telemetryRuntime is null)
        {
            return null;
        }

        try
        {
            // A paused loop or external pose must not manufacture fresh simulated sensor data.
            if (committed is not { } snapshot || !telemetryRuntime.TryPublishSimulationTruth(snapshot))
                return null;

            var result = await telemetryRuntime.Pipeline
                .TickAsync(cancellationToken)
                .ConfigureAwait(false);

            if (runtime.LogVerbose || tickIndex % telemetryRuntime.LogEveryTicks == 0)
            {
                Console.WriteLine(
                    "[RT-TEL] " +
                    $"tick={tickIndex} executed={result.Executed} " +
                    $"samples={result.SampleCount} sensors={result.HealthySensorCount}/{result.SensorCount} " +
                    $"candidate={result.CandidateProduced} accepted={result.StateAccepted} " +
                    $"published={result.Published} health={result.OverallHealth} reason={result.Reason}"
                );
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            // Normal kapanış.
            return null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RT-TEL] publish error: {ex.Message}");
            return null;
        }
    }
}