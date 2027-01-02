using Hydronom.Contracts;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules;
using Hydronom.Core.State;
using Hydronom.Core.Time;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Control;
using Hydronom.Runtime.DigitalTwin;
using Hydronom.Runtime.Execution;
using Hydronom.Runtime.Lifecycle;
using Hydronom.Runtime.Scenarios.Runtime;
using Hydronom.Runtime.Sensors.Faults;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Runtime.Tasks;
using Hydronom.Runtime.Telemetry;
using Hydronom.Runtime.Vehicles;
using Hydronom.Runtime.World.Runtime;
using Hydronom.Simulation.DigitalTwin;
using Microsoft.Extensions.Configuration;

namespace Hydronom.Runtime.Hosting;

/// <summary>
/// Immutable per-tick execution snapshot emitted by <see cref="RuntimeAutonomyHost.StepOnceAsync"/>.
/// Exposes actual Runtime authority, decision chain, observability gate, actuation, physics, and telemetry outputs.
/// </summary>
public sealed record RuntimeAutonomyStepResult(
    long TickIndex,
    DateTime TimestampUtc,
    double DtSeconds,
    string ControlMode,
    string ActiveProfileId,
    string ProfileDigest,
    string VehicleId,
    VehicleState State,
    Vec3 ForceBody,
    Vec3 TorqueBody,
    SafetyLimitReport LimitReport,
    ActuatorAllocationReport AllocationReport,
    DecisionChainValidationResult? LastDecisionChainValidation,
    MissionObservabilityDecision? LastObservabilityDecision,
    DecisionStateProvenanceRecord? LastDecisionStateProvenance,
    RuntimeTelemetryPipelineTickResult? TelemetryTickResult,
    bool SyntheticIntegrated,
    bool ExternalApplied,
    HydRustHostExecutionResult? ExternalHydRustResult = null,
    TwinSnapshotV1? LastTwinSnapshot = null);

/// <summary>
/// Production-grade, steppable Hydronom autonomy execution host (HYD-F04-02).
///
/// Both <c>Program.Main</c> (live executable process) and automated acceptance/SIL tests drive the
/// exact same <see cref="InitializeAsync"/>, <see cref="StepOnceAsync"/>, <see cref="RunLoopAsync"/>,
/// and <see cref="DisposeAsync"/> execution path with zero duplicated autonomy logic.
///
/// Supports injectable <see cref="ITimeSource"/> (production <see cref="SystemTimeSource"/> or
/// deterministic <see cref="DeterministicSimulationClock"/>) while preserving all V2/R1 boundaries
/// (<c>VehicleActuationWriterRegistry</c>, <c>VehicleProfileViewProjector</c>,
/// <c>MissionObservabilityGate</c>, and <c>DecisionChainGuard</c>).
/// </summary>
public sealed class RuntimeAutonomyHost : IAsyncDisposable
{
    private readonly Program.RuntimeHostEngine _engine;

    public RuntimeAutonomyHost(
        IConfiguration config,
        ITimeSource? timeSource = null,
        string? baseDirectory = null,
        bool startNetworkServers = true,
        RuntimeLifetime? externalLifetime = null,
        IRuntimeTelemetryPublisher? telemetryPublisherOverride = null,
        HydRustHostProcessExecutor? externalHydRustExecutor = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        _engine = new Program.RuntimeHostEngine(
            config: config,
            timeSource: timeSource ?? SystemTimeSource.Shared,
            baseDirectory: baseDirectory ?? AppContext.BaseDirectory,
            startNetworkServers: startNetworkServers,
            externalLifetime: externalLifetime,
            telemetryPublisherOverride: telemetryPublisherOverride,
            externalHydRustExecutor: externalHydRustExecutor);
    }

    public bool IsInitialized => _engine.IsInitialized;
    public bool IsDisposed => _engine.IsDisposed;
    public long TickIndex => _engine.TickIndex;
    public ITimeSource TimeSource => _engine.TimeSource;
    public ActiveVehicleContext ActiveVehicleContext => _engine.ActiveVehicleContext;
    public RuntimeTaskAuthority Tasks => _engine.Tasks;
    public RuntimeWorldModel WorldModel => _engine.WorldModel;
    public ActuatorManager ActuatorManager => _engine.ActuatorManager;
    public SimulationControlState ControlState => _engine.ControlState;
    public RuntimeTelemetryPipeline? TelemetryPipeline => _engine.TelemetryPipeline;
    public SensorFaultAuditRecorder? SensorFaultAudit => _engine.SensorFaultAudit;
    public SensorFaultTelemetrySnapshotV1? CaptureSensorFaultTelemetrySnapshot() => _engine.CaptureSensorFaultTelemetrySnapshot();
    public PhysicsTelemetryV1? CapturePhysicsTelemetrySnapshot() => _engine.CapturePhysicsTelemetrySnapshot();
    public CommandServer CommandServer => _engine.CommandServer;
    public RuntimeScenarioController ScenarioController => _engine.ScenarioController;
    public VehicleActuationWriterRegistry WriterRegistry => _engine.WriterRegistry;
    public DualStateSourceRegistry DualStateSources => _engine.DualStateSources;
    public DecisionChainValidationResult? LastDecisionChainValidation => _engine.LastDecisionChainValidation;
    public MissionObservabilityDecision? LastObservabilityDecision => _engine.LastObservabilityDecision;
    public DecisionStateProvenanceRecord? LastDecisionStateProvenance => _engine.LastDecisionStateProvenance;
    public RuntimeAutonomyStepResult? LastStepResult => _engine.LastStepResult;
    public long CSharpAllocatorCallCount => _engine.CSharpAllocatorCallCount;
    public long ExternalHydRustCommandCount => _engine.ExternalHydRustCommandCount;
    public long ExternalHydRustFailedCount => _engine.ExternalHydRustFailedCount;
    public long PhysicalOutputCount => _engine.PhysicalOutputCount;
    public int? ExternalHydRustHostPid => _engine.ExternalHydRustHostPid;
    public double? AdvisedSpeedLimitMps { set => _engine.AdvisedSpeedLimitMps = value; }
    public Func<double, double, double>? WaterBelowM { get => _engine.WaterBelowM; set => _engine.WaterBelowM = value; }
    public HydRustHostExecutionResult? LastExternalHydRustResult => _engine.LastExternalHydRustResult;
    public LiveDigitalTwinRuntime DigitalTwinRuntime => _engine.DigitalTwinRuntime;
    public LiveDigitalTwinSession? DigitalTwinSession => _engine.DigitalTwinSession;
    public ControlIntent? LastConsumedIntent => _engine.LastConsumedIntent;
    public PredictiveMotionTargetProposal? LastSilProposal => _engine.LastSilProposal;
    /// <inheritdoc cref="RuntimeHostEngine.SilProposalSkipped"/>
    public string? SilProposalSkipped => _engine.SilProposalSkipped;
    public SailGuidanceDecision? LastSailGuidance => _engine.LastSailGuidance;
    public TwinSnapshotV1? LastTwinSnapshot => _engine.LastTwinSnapshot;
    public TwinDynamicsOverride? ActiveTwinDynamicsModel => _engine.ActiveTwinDynamicsModel;
    public double LastPredictedTrackEnergyWh => _engine.LastPredictedTrackEnergyWh;
    public double LastSailRudderDeflectionDeg => _engine.LastSailRudderDeflectionDeg;
    public double LastWindNorthMps => _engine.LastWindNorthMps;
    public bool AdaptiveControlActive => _engine.AdaptiveControlActive;
    /// <summary>Result of the last route search of the planner. Null before the first plan.</summary>
    public Hydronom.Core.Planning.Planners.ObstacleRoute? PlannedRoute => _engine.PlannedRoute;
    /// <summary>The present plan with its age, or an invalid one that names the reason.</summary>
    public Hydronom.Runtime.Planning.RuntimePlanningSnapshot PlanningSnapshot => _engine.PlanningSnapshot;
    /// <inheritdoc cref="Program.RuntimeHostEngine.LastClearance"/>
    public Hydronom.Contracts.SilClearanceV1? LastClearance => _engine.LastClearance;
    public double? CurrentBatteryWhOverride { get => _engine.CurrentBatteryWhOverride; set => _engine.CurrentBatteryWhOverride = value; }
    public double? DynamicCurrentEastOverride { get => _engine.DynamicCurrentEastOverride; set => _engine.DynamicCurrentEastOverride = value; }
    public double? DynamicCurrentNorthOverride { get => _engine.DynamicCurrentNorthOverride; set => _engine.DynamicCurrentNorthOverride = value; }
    public double? DynamicWindNorthOverride { get => _engine.DynamicWindNorthOverride; set => _engine.DynamicWindNorthOverride = value; }
    public double SimulatedSeabedZ { get => _engine.SimulatedSeabedZ; set => _engine.SimulatedSeabedZ = value; }
    /// <summary>False while nothing measures the place of the vehicle and its estimate only carries the last one on.</summary>
    public bool KnowsItsPlace => _engine.KnowsItsPlace;
    public Hydronom.Runtime.Sensors.Backends.Sim.SimSurroundings SimulatedSurroundings => _engine.SimulatedSurroundings;
    /// <inheritdoc cref="Program.RuntimeHostEngine.SharedSurroundings"/>
    public PlantSurroundings? SharedSurroundings { get => _engine.SharedSurroundings; set => _engine.SharedSurroundings = value; }
    /// <inheritdoc cref="Program.RuntimeHostEngine.LastPlantStep"/>
    public PlantStepReport? LastPlantStep => _engine.LastPlantStep;
    internal bool StandsOnItsGear => _engine.StandsOnItsGear;
    /// <summary>Height of the ground below a flying vehicle by its chart.</summary>
    internal double GroundZ { set => _engine.GroundZ = value; }
    internal Hydronom.Core.Modules.Control.HoverGoal? Hover { set => _engine.Hover = value; }
    internal Vec3 DriftWorldMps => _engine.DriftWorldMps;
    public Vec3 ExternalForceWorldN { get => _engine.ExternalForceWorldN; set => _engine.ExternalForceWorldN = value; }
    /// <inheritdoc cref="Program.RuntimeHostEngine.SimulatedDrives"/>
    public Hydronom.Runtime.Actuators.SimulatedDrives SimulatedDrives => _engine.SimulatedDrives;
    /// <inheritdoc cref="Program.RuntimeHostEngine.DriveHealth"/>
    internal Program.DriveHealth? DriveHealth => _engine.DriveHealth;
    public double? DeadReckoningStdM => _engine.DeadReckoningStdM;
    public Hydronom.Core.Fusion.Estimation.PositionFixResult ApplyExternalPositionFix(Hydronom.Core.Fusion.Estimation.ExternalPositionFix fix) => _engine.ApplyExternalPositionFix(fix);
    public double DynamicGroundSlipFactor { get => _engine.DynamicGroundSlipFactor; set => _engine.DynamicGroundSlipFactor = value; }

    public ValueTask InitializeAsync(CancellationToken ct = default) =>
        _engine.InitializeAsync(ct);

    public ValueTask<RuntimeAutonomyStepResult> StepOnceAsync(CancellationToken ct = default) =>
        _engine.StepOnceAsync(ct);

    public Task RunLoopAsync(CancellationToken ct = default) =>
        _engine.RunLoopAsync(ct);

    public ValueTask DisposeAsync() =>
        _engine.DisposeAsync();
}
