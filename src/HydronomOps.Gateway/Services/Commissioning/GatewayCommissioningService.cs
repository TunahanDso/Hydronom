using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using HydronomOps.Gateway.Contracts.Common;
using HydronomOps.Gateway.Infrastructure.Broadcast;
using HydronomOps.Gateway.Infrastructure.Time;
using HydronomOps.Gateway.Services.State;

namespace HydronomOps.Gateway.Services.Commissioning;

public sealed record GatewayCommissioningDeviceDto(
    string StableIdentityKey,
    string BoardId,
    string Revision,
    string Mode,
    string MatchStatus,
    string PathsDisplay,
    bool AutomaticWritePermitted);

public sealed record GatewayParameterConfidenceDto(
    string ParameterName,
    string ValueDisplay,
    string Unit,
    bool Identifiable,
    string Provenance,
    string EnvelopeNote);

public sealed record GatewayCommissioningSnapshotDto(
    int SchemaVersion,
    string VehicleId,
    string Role,
    bool LinkConnected,
    long SessionRevision,
    string SessionStatus,
    string ActiveModelHash,
    string? ShadowModelHash,
    string? PreviousModelHash,
    string? ActiveExperimentId,
    IReadOnlyList<GatewayCommissioningDeviceDto> Devices,
    IReadOnlyList<ComponentEvidenceV1> Inventory,
    IReadOnlyList<string> ProfileBuilderPrompts,
    IReadOnlyList<ExperimentPlanV1> PlannedExperiments,
    IReadOnlyList<ExperimentResultV1> LearningTimeline,
    IReadOnlyList<GatewayParameterConfidenceDto> ParameterConfidences,
    IReadOnlyList<ModelDecisionV1> ModelHistory,
    DateTimeOffset UpdatedAtUtc);

public sealed record GatewayCommissioningIngestRequest(
    string? VehicleId,
    string? SessionStatus,
    string? ActiveModelHash,
    string? ShadowModelHash,
    string? ActiveExperimentId,
    IReadOnlyList<GatewayCommissioningDeviceDto>? Devices,
    IReadOnlyList<ComponentEvidenceV1>? Inventory,
    IReadOnlyList<string>? ProfileBuilderPrompts,
    IReadOnlyList<ExperimentPlanV1>? PlannedExperiments,
    IReadOnlyList<ExperimentResultV1>? LearningTimeline,
    IReadOnlyList<GatewayParameterConfidenceDto>? ParameterConfidences);

public sealed record GatewayPromoteModelRequest(
    long ExpectedRevision,
    string CandidateModelHash,
    IReadOnlyList<string>? ValidationRunIds,
    IReadOnlyDictionary<string, double>? ValidatedMetricDiff);

public sealed record GatewayRollbackModelRequest(
    long ExpectedRevision,
    string? Reason);

public sealed record GatewayCancelExperimentRequest(
    string? Reason);

public sealed record GatewayCommissioningMutationOutcome(
    bool Succeeded,
    int StatusCode,
    string Reason,
    GatewayCommissioningSnapshotDto Snapshot);

/// <summary>
/// HYD-AC-19: Authoritative Gateway commissioning state store shared by Studio Ops, Web Ops, and CLI.
/// Holds only real ingested commissioning records (zero fabricated mock devices/metrics), enforces
/// optimistic revision checks, records atomic model promotion/rollback decisions, and broadcasts
/// live <c>commissioning.state</c> frames over WebSocket.
/// </summary>
public sealed class GatewayCommissioningService
{
    private readonly object _sync = new();
    private readonly IGatewayStateStore _gatewayStateStore;
    private readonly GatewayBroadcastService _broadcastService;
    private readonly ISystemClock _clock;

    private string _vehicleId = "hydronom-main";
    private long _sessionRevision;
    private string _sessionStatus = "Idle — awaiting live passive discovery or Runtime commissioning session";
    private string _activeModelHash = "nominal_6dof_v1";
    private string? _shadowModelHash;
    private string? _previousModelHash;
    private string? _activeExperimentId;
    private DateTimeOffset _updatedAtUtc;

    private readonly List<GatewayCommissioningDeviceDto> _devices = new();
    private readonly List<ComponentEvidenceV1> _inventory = new();
    private readonly List<string> _profileBuilderPrompts = new();
    private readonly List<ExperimentPlanV1> _plannedExperiments = new();
    private readonly List<ExperimentResultV1> _learningTimeline = new();
    private readonly List<GatewayParameterConfidenceDto> _parameterConfidences = new();
    private readonly List<ModelDecisionV1> _modelHistory = new();

    public GatewayCommissioningService(
        IGatewayStateStore gatewayStateStore,
        GatewayBroadcastService broadcastService,
        ISystemClock clock)
    {
        _gatewayStateStore = gatewayStateStore;
        _broadcastService = broadcastService;
        _clock = clock;
        _updatedAtUtc = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
    }

    public GatewayCommissioningSnapshotDto GetSnapshot(string callerRole)
    {
        lock (_sync)
        {
            return BuildSnapshotLocked(callerRole);
        }
    }

    public async Task<GatewayCommissioningMutationOutcome> IngestSessionAsync(
        GatewayCommissioningIngestRequest request,
        string callerRole,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        GatewayCommissioningSnapshotDto snapshot;
        lock (_sync)
        {
            if (!string.IsNullOrWhiteSpace(request.VehicleId))
                _vehicleId = request.VehicleId.Trim();
            if (!string.IsNullOrWhiteSpace(request.ActiveModelHash))
                _activeModelHash = request.ActiveModelHash.Trim();
            if (request.ShadowModelHash is not null)
                _shadowModelHash = string.IsNullOrWhiteSpace(request.ShadowModelHash) ? null : request.ShadowModelHash.Trim();
            if (request.ActiveExperimentId is not null)
                _activeExperimentId = string.IsNullOrWhiteSpace(request.ActiveExperimentId) ? null : request.ActiveExperimentId.Trim();

            if (request.Devices is not null)
            {
                _devices.Clear();
                _devices.AddRange(request.Devices);
            }
            if (request.Inventory is not null)
            {
                _inventory.Clear();
                _inventory.AddRange(request.Inventory);
            }
            if (request.ProfileBuilderPrompts is not null)
            {
                _profileBuilderPrompts.Clear();
                _profileBuilderPrompts.AddRange(request.ProfileBuilderPrompts);
            }
            if (request.PlannedExperiments is not null)
            {
                _plannedExperiments.Clear();
                _plannedExperiments.AddRange(request.PlannedExperiments);
            }
            if (request.LearningTimeline is not null)
            {
                _learningTimeline.Clear();
                _learningTimeline.AddRange(request.LearningTimeline);
            }
            if (request.ParameterConfidences is not null)
            {
                _parameterConfidences.Clear();
                _parameterConfidences.AddRange(request.ParameterConfidences);
            }

            _sessionRevision++;
            _updatedAtUtc = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
            _sessionStatus = string.IsNullOrWhiteSpace(request.SessionStatus)
                ? $"Commissioning snapshot updated (rev={_sessionRevision}, devices={_devices.Count}, inventory={_inventory.Count})."
                : request.SessionStatus.Trim();
            snapshot = BuildSnapshotLocked(callerRole);
        }

        await BroadcastSnapshotAsync(snapshot, ct);
        return new GatewayCommissioningMutationOutcome(true, 200, "SESSION_UPDATED", snapshot);
    }

    public async Task<GatewayCommissioningMutationOutcome> PromoteShadowModelAsync(
        GatewayPromoteModelRequest request,
        string callerRole,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        GatewayCommissioningSnapshotDto snapshot;
        lock (_sync)
        {
            if (request.ExpectedRevision != _sessionRevision)
            {
                return new GatewayCommissioningMutationOutcome(
                    false, 409,
                    $"REVISION_CONFLICT(expected={request.ExpectedRevision},actual={_sessionRevision})",
                    BuildSnapshotLocked(callerRole));
            }

            if (string.IsNullOrWhiteSpace(request.CandidateModelHash) ||
                !string.Equals(_shadowModelHash, request.CandidateModelHash.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new GatewayCommissioningMutationOutcome(
                    false, 400, "SHADOW_CANDIDATE_MISMATCH", BuildSnapshotLocked(callerRole));
            }

            string prev = _activeModelHash;
            string next = request.CandidateModelHash.Trim();
            _previousModelHash = prev;
            _activeModelHash = next;
            _shadowModelHash = null;
            _sessionRevision++;
            _updatedAtUtc = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);

            _modelHistory.Add(new ModelDecisionV1(
                SchemaVersion: 1,
                BaseModelHashSha256: prev,
                CandidateModelHashSha256: next,
                ValidationRunIds: request.ValidationRunIds ?? Array.Empty<string>(),
                MetricDiff: request.ValidatedMetricDiff ?? new Dictionary<string, double>(),
                Authority: callerRole,
                Decision: "PROMOTED_VIA_GATEWAY",
                RollbackModelHashSha256: prev,
                DecidedAtUtc: _updatedAtUtc));

            _sessionStatus = $"Promoted model '{next}' (previous='{prev}', role={callerRole}).";
            snapshot = BuildSnapshotLocked(callerRole);
        }

        await BroadcastSnapshotAsync(snapshot, ct);
        return new GatewayCommissioningMutationOutcome(true, 200, "PROMOTED", snapshot);
    }

    public async Task<GatewayCommissioningMutationOutcome> RollbackModelAsync(
        GatewayRollbackModelRequest request,
        string callerRole,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        GatewayCommissioningSnapshotDto snapshot;
        lock (_sync)
        {
            if (request.ExpectedRevision != _sessionRevision)
            {
                return new GatewayCommissioningMutationOutcome(
                    false, 409,
                    $"REVISION_CONFLICT(expected={request.ExpectedRevision},actual={_sessionRevision})",
                    BuildSnapshotLocked(callerRole));
            }

            if (string.IsNullOrWhiteSpace(_previousModelHash))
            {
                return new GatewayCommissioningMutationOutcome(
                    false, 400, "NO_ROLLBACK_VERSION_AVAILABLE", BuildSnapshotLocked(callerRole));
            }

            string from = _activeModelHash;
            _activeModelHash = _previousModelHash;
            _previousModelHash = from;
            _sessionRevision++;
            _updatedAtUtc = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);

            _modelHistory.Add(new ModelDecisionV1(
                SchemaVersion: 1,
                BaseModelHashSha256: from,
                CandidateModelHashSha256: _activeModelHash,
                ValidationRunIds: Array.Empty<string>(),
                MetricDiff: new Dictionary<string, double>(),
                Authority: callerRole,
                Decision: string.IsNullOrWhiteSpace(request.Reason) ? "ROLLBACK_VIA_GATEWAY" : $"ROLLBACK:{request.Reason.Trim()}",
                RollbackModelHashSha256: from,
                DecidedAtUtc: _updatedAtUtc));

            _sessionStatus = $"Rolled back active model to '{_activeModelHash}' (from='{from}', role={callerRole}).";
            snapshot = BuildSnapshotLocked(callerRole);
        }

        await BroadcastSnapshotAsync(snapshot, ct);
        return new GatewayCommissioningMutationOutcome(true, 200, "ROLLED_BACK", snapshot);
    }

    public async Task<GatewayCommissioningMutationOutcome> CancelActiveExperimentAsync(
        GatewayCancelExperimentRequest request,
        string callerRole,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        GatewayCommissioningSnapshotDto snapshot;
        string cancelled;
        lock (_sync)
        {
            cancelled = _activeExperimentId ?? "none";
            _activeExperimentId = null;
            _sessionRevision++;
            _updatedAtUtc = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
            string reason = string.IsNullOrWhiteSpace(request.Reason) ? "OPERATOR_CANCEL" : request.Reason.Trim();
            _sessionStatus = $"Experiment cancelled ({cancelled}, reason={reason}, role={callerRole}).";
            snapshot = BuildSnapshotLocked(callerRole);
        }

        await BroadcastSnapshotAsync(snapshot, ct);
        return new GatewayCommissioningMutationOutcome(true, 200, $"CANCELLED:{cancelled}", snapshot);
    }

    private GatewayCommissioningSnapshotDto BuildSnapshotLocked(string callerRole)
    {
        bool linkConnected = _gatewayStateStore.GetCurrent().RuntimeConnected;
        return new GatewayCommissioningSnapshotDto(
            SchemaVersion: 1,
            VehicleId: _vehicleId,
            Role: callerRole,
            LinkConnected: linkConnected,
            SessionRevision: _sessionRevision,
            SessionStatus: _sessionStatus,
            ActiveModelHash: _activeModelHash,
            ShadowModelHash: _shadowModelHash,
            PreviousModelHash: _previousModelHash,
            ActiveExperimentId: _activeExperimentId,
            Devices: _devices.ToArray(),
            Inventory: _inventory.ToArray(),
            ProfileBuilderPrompts: _profileBuilderPrompts.ToArray(),
            PlannedExperiments: _plannedExperiments.ToArray(),
            LearningTimeline: _learningTimeline.ToArray(),
            ParameterConfidences: _parameterConfidences.ToArray(),
            ModelHistory: _modelHistory.ToArray(),
            UpdatedAtUtc: _updatedAtUtc);
    }

    private Task BroadcastSnapshotAsync(GatewayCommissioningSnapshotDto snapshot, CancellationToken ct)
    {
        var env = new GatewayEnvelope
        {
            Type = "commissioning.state",
            TimestampUtc = _clock.UtcNow,
            VehicleId = snapshot.VehicleId,
            Source = "gateway.commissioning",
            Sequence = snapshot.SessionRevision,
            Payload = snapshot
        };
        return _broadcastService.BroadcastAsync(env, ct);
    }
}
