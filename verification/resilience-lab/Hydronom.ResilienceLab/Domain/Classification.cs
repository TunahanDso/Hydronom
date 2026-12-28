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

    /// <summary>Direct verification of production Hydronom.Core / Hydronom.Simulation classes (not --sil-session).</summary>
    CoreSimulationSubsystem,

    /// <summary>Not executed (unsupported, blocked, or invalid configuration).</summary>
    None
}
