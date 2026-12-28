using Hydronom.Contracts;
using Hydronom.Studio.Client.Ops;

namespace Hydronom.Studio.Client.DigitalTwin;

public sealed record ActiveTwinOverlayChannel(
    string EventId,
    string VehicleId,
    string ProfileId,
    string ProfileHashSha256,
    string ModelHashSha256,
    DataSourceDomainV1 SourceDomain,
    DateTimeOffset TimestampUtc,
    double FreshnessAgeSeconds,
    bool IsStaleOrDisconnected,
    double ObservedPosX,
    double ObservedPosY,
    double TwinPredictedPosX,
    double TwinPredictedPosY,
    double ForecastEnvelopeRadiusM,
    double ResidualZScore,
    string FaultClassification,
    double Confidence,
    string? AiAdvisorySummary = null);

public sealed record LegacyFeatureMigrationRecord(
    string LegacyApp,
    string LegacyFeature,
    string TargetOwner,
    string MigrationDisposition);

/// <summary>
/// Active Digital Twin Studio Workspace ViewModel shared semantically with Web Ops (HYD-ADT-07).
/// Enforces:
/// - Strictly separated Real/Estimate, Active Twin, Predictive Envelope, Residual, and Fault channels.
/// - SIL/Replay NEVER receives a PHYSICAL label.
/// - Stale/disconnected stream explicitly freezes motion (zero fake animation).
/// - UI NEVER holds direct hardware/actuator write authority; RBAC enforced via Gateway role.
/// </summary>
public sealed class ActiveTwinStudioWorkspaceViewModel
{
    public string ActiveEventId { get; private set; } = string.Empty;
    public string DomainLabel { get; private set; } = "OFFLINE";
    public bool IsMotionFrozenForStaleData { get; private set; } = true;
    public bool HasDirectActuatorWriteAccess => false;
    public bool RuntimeIndependentOfUiGpu => true;
    public ActiveTwinOverlayChannel? CurrentOverlay { get; private set; }
    public string StatusBanner { get; private set; } = "No twin telemetry observed.";

    public void ApplyTwinOverlay(ActiveTwinOverlayChannel overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);

        ActiveEventId = overlay.EventId;
        DomainLabel = overlay.SourceDomain switch
        {
            DataSourceDomainV1.Physical => "PHYSICAL",
            DataSourceDomainV1.SimulationEstimated or DataSourceDomainV1.SimulationTruth => "SIM",
            DataSourceDomainV1.Replay => "REPLAY",
            _ => "OFFLINE"
        };

        if (overlay.IsStaleOrDisconnected || overlay.FreshnessAgeSeconds > 5.0)
        {
            IsMotionFrozenForStaleData = true;
            StatusBanner = $"STALE/DISCONNECTED ({overlay.FreshnessAgeSeconds:F1}s) · motion frozen; no fabricated state.";
            CurrentOverlay = overlay;
            return;
        }

        IsMotionFrozenForStaleData = false;
        CurrentOverlay = overlay;
        StatusBanner = $"{DomainLabel} · {overlay.FaultClassification} · conf={overlay.Confidence:F2} · profile={overlay.ProfileId}";
    }

    public (bool Allowed, string Reason) EvaluateGovernanceAction(OpsRole role, string actionName)
    {
        if (role == OpsRole.Observer)
        {
            return (false, $"Unauthorized: Observer role cannot invoke '{actionName}'.");
        }

        if (IsMotionFrozenForStaleData)
        {
            return (false, $"Blocked: Twin stream is stale/disconnected; '{actionName}' rejected.");
        }

        return (true, $"Authorized via Gateway RBAC ({role}) for governed request '{actionName}' (no direct actuator write).");
    }
}

/// <summary>
/// Authoritative legacy application transition inventory (HYD-O04) mapping every active function of
/// Hydronom.GroundStation and Hydronom.ControlApp to its unified successor with zero duplicate server logic.
/// </summary>
public static class LegacyApplicationTransitionRegistry
{
    public static IReadOnlyList<LegacyFeatureMigrationRecord> Entries { get; } = new[]
    {
        new LegacyFeatureMigrationRecord("Hydronom.GroundStation", "Live Telemetry & Mission Monitor", "Hydronom.Studio (Overview/Ops) + Hydronom.WebOps", "Unified via HydronomOps.Gateway v1/v2"),
        new LegacyFeatureMigrationRecord("Hydronom.GroundStation", "Operator AI Advisory Panel", "Hydronom.Studio (Active Twin & AI Advisory)", "Read-only advisory routed via Gateway"),
        new LegacyFeatureMigrationRecord("Hydronom.GroundStation", "Emergency Stop / Command Dispatch", "UnifiedOpsAuthorityHub (Gateway RBAC)", "Single authoritative server path; legacy path deprecated"),
        new LegacyFeatureMigrationRecord("Hydronom.ControlApp", "Vehicle Manual Override Console", "Hydronom.Studio (Studio Ops) + Hydronom.WebOps", "Control lease & RBAC enforced via Gateway"),
        new LegacyFeatureMigrationRecord("Hydronom.ControlApp", "Direct Thruster Diagnostics", "Hydronom.Studio (Vehicle Studio) + HydRust Diagnostics", "Read-only diagnostic view; zero direct hardware bypass")
    };
}
