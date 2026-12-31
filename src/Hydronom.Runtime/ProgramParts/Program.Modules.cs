using System;
using System.Net.Http;
using Hydronom.AI.Clients;
using Hydronom.AI.Orchestration;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Interfaces.AI;
using Hydronom.Core.Modules;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.AI;
using Hydronom.Runtime.AI.Tools;
using Hydronom.Runtime.Buses;
using Hydronom.Runtime.Control;
using Hydronom.Runtime.Tuning;
using Hydronom.Runtime.Vehicles;
using Microsoft.Extensions.Configuration;

partial class Program
{
    /// <summary>
    /// Runtime analiz modülünü oluşturur.
    /// Şimdilik varsayılan olarak AdvancedAnalysis kullanılır.
    /// </summary>
    private static AdvancedAnalysis CreateAnalysisModule(IConfiguration config)
    {
        var aheadM = ReadDouble(config, "Analysis:AheadDistanceM", 12.0);
        var fovDeg = ReadDouble(config, "Analysis:HalfFovDeg", 45.0);

        var analysis = new AdvancedAnalysis(
            aheadDistanceM: aheadM,
            halfFovDeg: fovDeg,
            sectorCount: ReadInt(config, "Analysis:Advanced:SectorCount", 31),
            safetyMarginM: ReadDouble(config, "Analysis:Advanced:SafetyMarginM", 0.80),
            dangerDistanceM: ReadDouble(config, "Analysis:Advanced:DangerDistanceM", 4.0),
            sideWindowDeg: ReadDouble(config, "Analysis:Advanced:SideWindowDeg", 70.0),
            frontWeight: ReadDouble(config, "Analysis:Advanced:FrontWeight", 1.35),
            sizeWeight: ReadDouble(config, "Analysis:Advanced:SizeWeight", 0.90),
            centerBiasWeight: ReadDouble(config, "Analysis:Advanced:CenterBiasWeight", 0.10),
            frontCriticalRiskThreshold: ReadDouble(config, "Analysis:Advanced:FrontCriticalRiskThreshold", 1.15)
        );

        Console.WriteLine(
            $"[CFG] Analysis → AdvancedAnalysis Ahead={analysis.AheadDistanceM:F1} m, " +
            $"HalfFov={analysis.HalfFovDeg:F0}°, Sectors={analysis.SectorCount}"
        );

        return analysis;
    }

    /// <summary>
    /// Karar modülünü oluşturur.
    /// </summary>
    private static IDecisionModule CreateDecisionModule(IConfiguration config)
    {
        var type = ReadString(config, "Decision:Type", "AdvancedDecision");

        if (!type.Equals("AdvancedDecision", StringComparison.OrdinalIgnoreCase))
            Console.WriteLine($"[CFG] Decision:Type={type} desteklenmiyor, AdvancedDecision kullanılacak.");

        Console.WriteLine("[CFG] Decision → AdvancedDecision");
        return new AdvancedDecision();
    }

    /// <summary>
    /// Görev yöneticisini oluşturur.
    /// </summary>
    private static AdvancedTaskManager CreateTaskManager(IConfiguration config, Func<long>? clockTicks = null)
    {
        var manager = new AdvancedTaskManager(
            arriveThresholdM: ReadDouble(config, "Task:ArriveThresholdM", 0.75),
            maxTaskDurationSeconds: ReadDouble(config, "Task:MaxTaskDurationSeconds", 600.0),
            maxNoProgressSeconds: ReadDouble(config, "Task:MaxNoProgressSeconds", 60.0),
            maxObstacleHoldSeconds: ReadDouble(config, "Task:MaxObstacleHoldSeconds", 120.0),
            minProgressDeltaM: ReadDouble(config, "Task:MinProgressDeltaM", 0.25),
            clockTicks: clockTicks
        );

        Console.WriteLine(
            "[CFG] TaskManager → AdvancedTaskManager " +
            $"arrive={manager.LastReport.EffectiveArrivalThresholdM:F2}m"
        );

        return manager;
    }

    /// <summary>
    /// Feedback recorder oluşturur.
    /// </summary>
    private static IFeedbackRecorder CreateFeedbackRecorder(IConfiguration config)
    {
        var type = ReadString(config, "Feedback:Type", "Console");

        if (!type.Equals("Console", StringComparison.OrdinalIgnoreCase))
            Console.WriteLine($"[CFG] Feedback:Type={type} desteklenmiyor, ConsoleFeedbackRecorder kullanılacak.");

        Console.WriteLine("[CFG] Feedback → ConsoleFeedbackRecorder");
        return new ConsoleFeedbackRecorder();
    }

    /// <summary>
    /// Motor controller oluşturur.
    /// Şimdilik mock controller kullanılır.
    /// </summary>
    private static IMotorController CreateMotorController(IConfiguration config)
    {
        var type = ReadString(config, "MotorController:Type", "Mock");

        if (!type.Equals("Mock", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"MotorController type {type} is not implemented; only the host simulation model is available.");

        Console.WriteLine("[CFG] MotorController → MockMotorController");
        return new MockMotorController();
    }

    /// <summary>
    /// Builds the host-side allocation model. Physical output belongs to HydRust.
    /// Reject old requested serial settings rather than silently ignoring them.
    /// </summary>
    private static (ActuatorManager Manager, ActuatorBus Bus, ActuationWriterLease WriterLease) CreateActuatorSystem(
        IConfiguration config,
        IMotorController motors,
        ActiveVehicleContext? activeVehicleContext,
        VehicleActuationWriterRegistry writerRegistry,
        string vehicleId,
        Hydronom.Core.Time.ITimeSource? timeSource = null)
    {
        if (ReadBool(config, "Actuator:Serial:Enabled", false) ||
            ReadBool(config, "Actuator:Serial:ForceEnabled", false) ||
            !string.IsNullOrWhiteSpace(config["Actuator:Serial:Port"]))
            throw new InvalidOperationException("Direct Runtime actuator serial output is retired; HydRust physical I/O is not enabled.");

        var writerLease = writerRegistry.AcquireWriter(
            vehicleId: vehicleId,
            writerId: "ActuatorManager.ReferenceSil",
            writerKind: ActuationWriterKind.CSharpReferenceSimAdapter,
            accessesPhysicalIo: false);

        var thrusterDescs = LoadThrusterDescriptions(config, activeVehicleContext);
        var actuatorManager = new ActuatorManager(thrusterDescs, motors, timeSource);
        if (thrusterDescs.Any(t => t.MaxForwardThrustN.HasValue))
        {
            var profileMaxThrust = thrusterDescs
                .Where(t => t.MaxForwardThrustN.HasValue)
                .Max(t => t.MaxForwardThrustN!.Value);
            if (double.IsFinite(profileMaxThrust) && profileMaxThrust > 0.0)
                actuatorManager.MaxThrustN = profileMaxThrust;
        }
        var actuatorBus = new ActuatorBus(new IActuator[] { actuatorManager });

        Console.WriteLine(
            $"[CFG] Actuator allocation bound as sole ReferenceSil writer (vehicle={vehicleId}, writer={writerLease.WriterId}, physicalIo=false).");
        return (actuatorManager, actuatorBus, writerLease);
    }

    /// <summary>
    /// SafetyLimiter oluşturur ve config'teki eksen bazlı ayarları uygular.
    /// When <c>Control:Limiter:AxisRates:Fz</c> is not explicitly configured and the active
    /// <see cref="ActiveVehicleContext"/> exposes high-authority vertical lift (e.g. aerial VTOL
    /// multi-rotors counteracting gravity with MaxPositiveHeaveN > 60 N), derives the default
    /// vertical slew rate from the profile's vertical thrust authority (~0.9 s full-scale spool)
    /// so lift rotors are not artificially starved by small-thruster defaults.
    /// </summary>
    private static SafetyLimiter CreateSafetyLimiter(
        IConfiguration config,
        ActiveVehicleContext? activeVehicleContext = null)
    {
        var limiter = new SafetyLimiter(
            throttleRatePerSec: ReadDouble(config, "Control:Limiter:ThrottleRatePerSec", 40.0),
            rudderRatePerSec: ReadDouble(config, "Control:Limiter:RudderRatePerSec", 15.0)
        );

        double? configuredFzRate = ReadNullableDouble(config, "Control:Limiter:AxisRates:Fz");
        if (!configuredFzRate.HasValue &&
            activeVehicleContext?.Profile?.Actuation is { HasVerticalAuthority: true } act)
        {
            double maxPosHeaveN = 0.0;
            foreach (var thruster in act.Thrusters)
            {
                if (!thruster.IsValid || thruster.Direction.Z <= 0.05)
                    continue;
                double mag = Math.Sqrt(
                    thruster.Direction.X * thruster.Direction.X +
                    thruster.Direction.Y * thruster.Direction.Y +
                    thruster.Direction.Z * thruster.Direction.Z);
                if (mag > 1e-6)
                    maxPosHeaveN += thruster.MaxForwardThrustN * (thruster.Direction.Z / mag);
            }
            if (double.IsFinite(maxPosHeaveN) && maxPosHeaveN > 60.0)
                configuredFzRate = Math.Max(limiter.ThrottleRatePerSec * 0.85, maxPosHeaveN * 1.1);
        }

        // Geared wheel motors reach their force within a fraction of a second. The rates for small thrusters would leave a turn half begun.
        double? configuredFxRate = ReadNullableDouble(config, "Control:Limiter:AxisRates:Fx"), configuredTzRate = ReadNullableDouble(config, "Control:Limiter:AxisRates:Tz");
        if (activeVehicleContext?.Profile is { Simulation.Medium: Hydronom.Core.Simulation.Environment.SimMediumKind.Ground } rover)
        {
            var capability = PlatformCapabilityEvaluator.EvaluateStatic(rover);
            configuredFxRate ??= Math.Max(limiter.ThrottleRatePerSec, capability.MaxPositiveSurgeN);
            configuredTzRate ??= Math.Max(limiter.RudderRatePerSec, 2.0 * capability.MaxYawAuthorityNm);
        }
        else if (activeVehicleContext?.Profile is { Simulation.Medium: Hydronom.Core.Simulation.Environment.SimMediumKind.SurfaceWater } boat)
        {
            // The drives of a heavy boat go through their range in a few seconds like those of a light one. In Newtons that is a faster change.
            var capability = PlatformCapabilityEvaluator.EvaluateStatic(boat);
            if (0.5 * capability.MaxPositiveSurgeN > limiter.ThrottleRatePerSec) configuredFxRate ??= 0.5 * capability.MaxPositiveSurgeN;
            if (capability.MaxYawAuthorityNm > limiter.RudderRatePerSec) configuredTzRate ??= capability.MaxYawAuthorityNm;
        }

        limiter.SetAxisRates(
            fx: configuredFxRate,
            fy: ReadNullableDouble(config, "Control:Limiter:AxisRates:Fy"),
            fz: configuredFzRate,
            tx: ReadNullableDouble(config, "Control:Limiter:AxisRates:Tx"),
            ty: ReadNullableDouble(config, "Control:Limiter:AxisRates:Ty"),
            tz: configuredTzRate
        );

        limiter.SetAxisDeadbands(
            fx: ReadNullableDouble(config, "Control:Limiter:Deadbands:Fx"),
            fy: ReadNullableDouble(config, "Control:Limiter:Deadbands:Fy"),
            fz: ReadNullableDouble(config, "Control:Limiter:Deadbands:Fz"),
            tx: ReadNullableDouble(config, "Control:Limiter:Deadbands:Tx"),
            ty: ReadNullableDouble(config, "Control:Limiter:Deadbands:Ty"),
            tz: ReadNullableDouble(config, "Control:Limiter:Deadbands:Tz")
        );

        limiter.SetAxisAbsoluteLimits(
            enabled: ReadBool(config, "Control:Limiter:AbsoluteLimits:Enabled", false),
            fx: ReadNullableDouble(config, "Control:Limiter:AbsoluteLimits:Fx"),
            fy: ReadNullableDouble(config, "Control:Limiter:AbsoluteLimits:Fy"),
            fz: ReadNullableDouble(config, "Control:Limiter:AbsoluteLimits:Fz"),
            tx: ReadNullableDouble(config, "Control:Limiter:AbsoluteLimits:Tx"),
            ty: ReadNullableDouble(config, "Control:Limiter:AbsoluteLimits:Ty"),
            tz: ReadNullableDouble(config, "Control:Limiter:AbsoluteLimits:Tz")
        );

        limiter.SetTurnAssist(
            enabled: ReadNullableBool(config, "Control:Limiter:TurnAssist:Enabled"),
            minFxWhenTurning: ReadNullableDouble(config, "Control:Limiter:TurnAssist:MinFxWhenTurning"),
            turnTzAbsThreshold: ReadNullableDouble(config, "Control:Limiter:TurnAssist:TurnTzAbsThreshold")
        );

        Console.WriteLine($"[CFG] Limiter → FxRate={limiter.ThrottleRatePerSec:F2} TzRate={limiter.RudderRatePerSec:F2}");

        return limiter;
    }

    /// <summary>
    /// Inline tuner oluşturur.
    /// </summary>
    private static InlineTuner CreateInlineTuner(
        AdvancedAnalysis analysis,
        SafetyLimiter limiter,
        ITaskManager tasks,
        Func<int> getTickMs,
        Action<int> setTickMs)
    {
        return new InlineTuner(
            getThrRate: () => limiter.ThrottleRatePerSec,
            setThrRate: v => limiter.SetRates(v, null),
            getRudRate: () => limiter.RudderRatePerSec,
            setRudRate: v => limiter.SetRates(null, v),

            getAhead: () => analysis.AheadDistanceM,
            setAhead: v => analysis.SetParameters(aheadDistanceM: v),
            getFov: () => analysis.HalfFovDeg,
            setFov: v => analysis.SetParameters(halfFovDeg: v),

            getTickMs: getTickMs,
            setTickMs: v =>
            {
                var val = Math.Max(10, v);
                setTickMs(val);
                Console.WriteLine($"[TUNE] Tick set to {val} ms");
            },

            getTaskActive: () => tasks.CurrentTask is not null
        );
    }

    /// <summary>
    /// AI tool registry oluşturur.
    /// </summary>
    private static ToolRegistry CreateToolRegistry()
    {
        var toolRegistry = new ToolRegistry();

        toolRegistry.RegisterRange(new IAiTool[]
        {
            new TimeNowTool(),
            new RuntimeStatusTool(),
            new TelemetrySnapshotTool()
        });

        Console.WriteLine($"[AI] Tools → {string.Join(", ", toolRegistry.GetAllToolNames())}");

        return toolRegistry;
    }

    /// <summary>Explicit AI suggestion provider; never substitute a fake provider at runtime.</summary>
    private static AiGateway? CreateAiGateway(IConfiguration config, Hydronom.Runtime.Lifecycle.RuntimeLifetime lifetime)
    {
        var provider = (config["AI:Provider"] ?? "disabled").Trim();
        if (provider.Equals("disabled", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("[AI] Disabled");
            return null;
        }

        if (!provider.Equals("llama", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"AI provider {provider} is not implemented.");

        var endpoint = config["AI:Llama:Endpoint"] ?? config["AI:Endpoint"];
        if (string.IsNullOrWhiteSpace(endpoint))
            throw new InvalidOperationException("AI:Llama:Endpoint is required for the llama provider.");

        var timeoutSeconds = Math.Max(5, ReadInt(config, "AI:Llama:TimeoutSeconds", 45));
        var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
        lifetime.RegisterCleanup("AI HTTP client", () => { httpClient.Dispose(); return ValueTask.CompletedTask; });
        return new AiGateway(new LlamaJsonClient(httpClient, endpoint), CreateToolRegistry());
    }
}