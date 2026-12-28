using System.Text.Json.Serialization;

namespace Hydronom.ResilienceLab.Domain;

/// <summary>
/// Strict test classification taxonomy required by Hydronom V2.2 System Resilience Lab.
/// A scenario that did not execute MUST NEVER receive PASS.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TestClassification
{
    PASS,
    FAIL,
    NOT_EXECUTED,
    UNSUPPORTED,
    INCONCLUSIVE,
    BLOCKED_BY_RUNTIME,
    INVALID_CONFIGURATION
}

/// <summary>
/// Separates mission outcome from fault-handling outcome so mission failure due to safe fail-closed
/// or energy reserve protection is never confused with unsafe behavior or ignored faults.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MissionOutcomeKind
{
    NotExecuted,
    MissionCompleted,
    MissionFailed,
    MissionAborted,
    MissionTimeout,
    EnergyReserveReached,
    FixedTicksComplete
}

/// <summary>
/// Evaluates how the system handled an injected fault independently from whether the nominal mission finished.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FaultHandlingOutcomeKind
{
    NotApplicable,
    Recovered,
    SafeDegraded,
    SafeFailClosed,
    SafeReserveHold,
    IgnoredFault,
    UnsafeBehavior,
    Unsupported,
    NotEvaluated
}

/// <summary>
/// Explicitly records the execution boundary that produced the evidence.
/// Never conflates subsystem verification with full two-process production SIL execution.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ExecutionScopeKind
{
    /// <summary>Real separate Hydronom.Runtime.dll --sil-session OS process + real hydrust-host OS process.</summary>
    ProductionSilTwoProcess,

    /// <summary>Real separate Hydronom.Runtime.dll + real hydrust-host via local controlled HR/2 fault proxy.</summary>
    ProductionSilWithLinkProxy,

    /// <summary>Real live Hydronom.Runtime.dll (TCP command/telemetry) + real hydrust-host OS supervision.</summary>
    ProductionLiveProcessSupervision,

    /// <summary>Real production RuntimeAutonomyHost + real external hydrust-host OS process with direct proposal/observability inspection.</summary>
    ProductionHostWithHydRust,

    /// <summary>Direct verification of production Hydronom.Core / Hydronom.Simulation classes (not --sil-session).</summary>
    CoreSimulationSubsystem,

    /// <summary>Not executed (unsupported, blocked, or invalid configuration).</summary>
    None
}

/// <summary>
/// HYD-RL-14 — Explicitly tracks whether an experiment used the vehicle's original sensor profile
/// or modified sensor configuration (e.g. auxiliary sensor added or profile sensor disabled).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProfileConfigurationMode
{
    OriginalProfile,
    ModifiedSensorDisabled,
    ModifiedAuxiliarySensorAdded
}

/// <summary>
/// HYD-RL-15 — Strict verdict taxonomy for cross-version Hydronom commit comparison.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VersionComparisonVerdict
{
    IMPROVED,
    REGRESSED,
    UNCHANGED,
    INCONCLUSIVE,
    UNSUPPORTED,
    INVALID_COMPARISON
}

/// <summary>
/// HYD-RL-14 — Separates historical defect reproduction from permanent PASS criteria.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DefectProbeStatus
{
    DEFECT_REPRODUCED,
    DEFECT_FIXED,
    INCONCLUSIVE
}

/// <summary>
/// HYD-RL-19 — Scenario inventory classification for automated regression campaigns.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScenarioInventoryCategory
{
    ProductionSil,
    SimulationSubsystem,
    SyntheticFixture,
    Unsupported,
    Blocked
}

/// <summary>
/// HYD-RL-21 — Independent per-dimension evidence verification state.
/// Never derived automatically from an overall PASS verdict.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CoverageEvidenceState
{
    VERIFIED,
    NOT_VERIFIED,
    NOT_APPLICABLE,
    INCONCLUSIVE
}
