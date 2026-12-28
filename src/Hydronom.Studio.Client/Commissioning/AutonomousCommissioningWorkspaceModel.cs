using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Commissioning;

public sealed record StudioDiscoveredDeviceSummary(
    string StableIdentityKey,
    string BoardId,
    string Revision,
    string Mode,
    string MatchStatus,
    string PathsDisplay,
    bool AutomaticWritePermitted);

public sealed record StudioParameterConfidenceSummary(
    string ParameterName,
    string ValueDisplay,
    string Unit,
    bool Identifiable,
    string Provenance,
    string EnvelopeNote);

/// <summary>
/// HYD-AC-19: Shared production ViewModel backing all 11 Autonomous Commissioning screens in Hydronom Studio
/// (Device Manager, Hardware Inventory, Firmware Compatibility, Vehicle Profile Builder, Calibration Workspace,
/// Experiment Planner, Live Learning Monitor, Parameter Confidence, Digital Twin Comparison, Model History, Model Rollback)
/// and identical JSON projection for CLI / Web Ops parity.
/// Enforces RBAC (ReadOnly/Observer cannot mutate), link-loss visibility, and concurrent client revision checks.
/// </summary>
public sealed class AutonomousCommissioningWorkspaceModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private string _activeRole = "Observer";
    private bool _linkConnected = true;
    private long _sessionRevision;
    private string _sessionStatus = "Idle — passive discovery only (no write authority)";
    private string _activeModelHash = "nominal_6dof_v1";
    private string? _shadowModelHash;
    private string? _previousModelHash;
    private string? _activeExperimentId;

    private readonly List<StudioDiscoveredDeviceSummary> _devices = new();
    private readonly List<ComponentEvidenceV1> _inventory = new();
    private readonly List<string> _profileBuilderPrompts = new();
    private readonly List<ExperimentPlanV1> _plannedExperiments = new();
    private readonly List<ExperimentResultV1> _learningTimeline = new();
    private readonly List<StudioParameterConfidenceSummary> _parameterConfidences = new();
    private readonly List<ModelDecisionV1> _modelHistory = new();

    public string ActiveRole { get => _activeRole; set { _activeRole = value; OnPropertyChanged(); OnPropertyChanged(nameof(CanMutate)); } }
    public bool LinkConnected { get => _linkConnected; set { _linkConnected = value; OnPropertyChanged(); OnPropertyChanged(nameof(ConnectionBanner)); } }
    public long SessionRevision { get => _sessionRevision; private set { _sessionRevision = value; OnPropertyChanged(); } }
    public string SessionStatus { get => _sessionStatus; private set { _sessionStatus = value; OnPropertyChanged(); } }
    public string ActiveModelHash { get => _activeModelHash; private set { _activeModelHash = value; OnPropertyChanged(); } }
    public string? ShadowModelHash { get => _shadowModelHash; private set { _shadowModelHash = value; OnPropertyChanged(); } }
    public string? PreviousModelHash { get => _previousModelHash; private set { _previousModelHash = value; OnPropertyChanged(); } }
    public string? ActiveExperimentId { get => _activeExperimentId; private set { _activeExperimentId = value; OnPropertyChanged(); } }

    public bool CanMutate =>
        string.Equals(_activeRole, "Operator", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(_activeRole, "SafetyOfficer", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(_activeRole, "Engineer", StringComparison.OrdinalIgnoreCase);

    public string ConnectionBanner => _linkConnected
        ? $"Connected · Role={_activeRole} · Rev={_sessionRevision}"
        : "LINK DISCONNECTED — Commissioning actions frozen (read-only cache)";

    public IReadOnlyList<StudioDiscoveredDeviceSummary> Devices => _devices;
    public IReadOnlyList<ComponentEvidenceV1> Inventory => _inventory;
    public IReadOnlyList<string> ProfileBuilderPrompts => _profileBuilderPrompts;
    public IReadOnlyList<ExperimentPlanV1> PlannedExperiments => _plannedExperiments;
    public IReadOnlyList<ExperimentResultV1> LearningTimeline => _learningTimeline;
    public IReadOnlyList<StudioParameterConfidenceSummary> ParameterConfidences => _parameterConfidences;
    public IReadOnlyList<ModelDecisionV1> ModelHistory => _modelHistory;

    public string SummaryReport =>
        $"Devices={_devices.Count} | Inventory={_inventory.Count} | Prompts={_profileBuilderPrompts.Count} | " +
        $"Plans={_plannedExperiments.Count} | Runs={_learningTimeline.Count} | ActiveModel={_activeModelHash} | " +
        $"Shadow={_shadowModelHash ?? "none"} | History={_modelHistory.Count}";

    public void LoadDiscoveryAndInventory(
        IEnumerable<StudioDiscoveredDeviceSummary> devices,
        IEnumerable<ComponentEvidenceV1> inventory,
        IEnumerable<string> minimalUserPrompts)
    {
        _devices.Clear();
        _devices.AddRange(devices);
        _inventory.Clear();
        _inventory.AddRange(inventory);
        _profileBuilderPrompts.Clear();
        _profileBuilderPrompts.AddRange(minimalUserPrompts);
        SessionRevision++;
        SessionStatus = $"Passive discovery loaded: {_devices.Count} device(s), {_inventory.Count} component(s), {_profileBuilderPrompts.Count} prompt(s).";
        NotifyAll();
    }

    public void LoadLearningAndConfidence(
        IEnumerable<ExperimentPlanV1> plans,
        IEnumerable<ExperimentResultV1> timeline,
        IEnumerable<StudioParameterConfidenceSummary> confidences,
        string? shadowModelHash)
    {
        _plannedExperiments.Clear();
        _plannedExperiments.AddRange(plans);
        _learningTimeline.Clear();
        _learningTimeline.AddRange(timeline);
        _parameterConfidences.Clear();
        _parameterConfidences.AddRange(confidences);
        ShadowModelHash = shadowModelHash;
        SessionRevision++;
        SessionStatus = $"Learning snapshot updated: {_learningTimeline.Count} experiment(s), shadow={shadowModelHash ?? "none"}.";
        NotifyAll();
    }

    public bool TryPromoteShadowModel(
        long expectedRevision,
        string candidateHash,
        DateTimeOffset nowUtc,
        out string reason,
        IReadOnlyDictionary<string, double>? validatedMetricDiff = null,
        IReadOnlyList<string>? validationRunIds = null)
    {
        if (!_linkConnected)
        {
            reason = "REJECTED_LINK_DISCONNECTED";
            return false;
        }
        if (!CanMutate)
        {
            reason = "REJECTED_READONLY_ROLE";
            return false;
        }
        if (expectedRevision != _sessionRevision)
        {
            reason = $"REJECTED_CONCURRENT_CLIENT_REVISION_CONFLICT(expected={expectedRevision},actual={_sessionRevision})";
            return false;
        }
        if (string.IsNullOrWhiteSpace(candidateHash) || !string.Equals(_shadowModelHash, candidateHash, StringComparison.OrdinalIgnoreCase))
        {
            reason = "REJECTED_SHADOW_CANDIDATE_MISMATCH";
            return false;
        }

        string prev = _activeModelHash;
        PreviousModelHash = prev;
        ActiveModelHash = candidateHash;
        ShadowModelHash = null;
        SessionRevision++;

        _modelHistory.Add(new ModelDecisionV1(
            1,
            prev,
            candidateHash,
            validationRunIds ?? Array.Empty<string>(),
            validatedMetricDiff ?? new Dictionary<string, double>(),
            _activeRole,
            "PROMOTED_FROM_STUDIO",
            prev,
            nowUtc));
        SessionStatus = $"Promoted model {candidateHash} (previous={prev}).";
        reason = "PROMOTED";
        NotifyAll();
        return true;
    }

    /// <summary>
    /// Synchronizes this Studio workspace directly from the authoritative Gateway <c>/api/v1/commissioning/status</c>
    /// JSON payload (shared schema across Studio Ops, Web Ops, and CLI).
    /// </summary>
    public bool TryApplyGatewayStatusJson(string json, out string error)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("role", out var roleEl) && roleEl.ValueKind == JsonValueKind.String)
                _activeRole = roleEl.GetString() ?? _activeRole;
            if (r.TryGetProperty("linkConnected", out var linkEl) && linkEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _linkConnected = linkEl.GetBoolean();
            if (r.TryGetProperty("sessionRevision", out var revEl) && revEl.TryGetInt64(out var rev))
                _sessionRevision = rev;
            if (r.TryGetProperty("sessionStatus", out var statusEl) && statusEl.ValueKind == JsonValueKind.String)
                _sessionStatus = statusEl.GetString() ?? _sessionStatus;
            if (r.TryGetProperty("activeModelHash", out var actEl) && actEl.ValueKind == JsonValueKind.String)
                _activeModelHash = actEl.GetString() ?? _activeModelHash;
            _shadowModelHash = r.TryGetProperty("shadowModelHash", out var shEl) && shEl.ValueKind == JsonValueKind.String
                ? shEl.GetString() : null;
            _previousModelHash = r.TryGetProperty("previousModelHash", out var prevEl) && prevEl.ValueKind == JsonValueKind.String
                ? prevEl.GetString() : null;
            _activeExperimentId = r.TryGetProperty("activeExperimentId", out var expEl) && expEl.ValueKind == JsonValueKind.String
                ? expEl.GetString() : null;

            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            if (r.TryGetProperty("devices", out var devEl) && devEl.ValueKind == JsonValueKind.Array)
            {
                _devices.Clear();
                var parsed = JsonSerializer.Deserialize<List<StudioDiscoveredDeviceSummary>>(devEl.GetRawText(), opts);
                if (parsed is not null) _devices.AddRange(parsed);
            }
            if (r.TryGetProperty("inventory", out var invEl) && invEl.ValueKind == JsonValueKind.Array)
            {
                _inventory.Clear();
                var parsed = JsonSerializer.Deserialize<List<ComponentEvidenceV1>>(invEl.GetRawText(), opts);
                if (parsed is not null) _inventory.AddRange(parsed);
            }
            if (r.TryGetProperty("profileBuilderPrompts", out var pEl) && pEl.ValueKind == JsonValueKind.Array)
            {
                _profileBuilderPrompts.Clear();
                var parsed = JsonSerializer.Deserialize<List<string>>(pEl.GetRawText(), opts);
                if (parsed is not null) _profileBuilderPrompts.AddRange(parsed);
            }
            if (r.TryGetProperty("plannedExperiments", out var peEl) && peEl.ValueKind == JsonValueKind.Array)
            {
                _plannedExperiments.Clear();
                var parsed = JsonSerializer.Deserialize<List<ExperimentPlanV1>>(peEl.GetRawText(), opts);
                if (parsed is not null) _plannedExperiments.AddRange(parsed);
            }
            if (r.TryGetProperty("learningTimeline", out var ltEl) && ltEl.ValueKind == JsonValueKind.Array)
            {
                _learningTimeline.Clear();
                var parsed = JsonSerializer.Deserialize<List<ExperimentResultV1>>(ltEl.GetRawText(), opts);
                if (parsed is not null) _learningTimeline.AddRange(parsed);
            }
            if (r.TryGetProperty("parameterConfidences", out var pcEl) && pcEl.ValueKind == JsonValueKind.Array)
            {
                _parameterConfidences.Clear();
                var parsed = JsonSerializer.Deserialize<List<StudioParameterConfidenceSummary>>(pcEl.GetRawText(), opts);
                if (parsed is not null) _parameterConfidences.AddRange(parsed);
            }
            if (r.TryGetProperty("modelHistory", out var mhEl) && mhEl.ValueKind == JsonValueKind.Array)
            {
                _modelHistory.Clear();
                var parsed = JsonSerializer.Deserialize<List<ModelDecisionV1>>(mhEl.GetRawText(), opts);
                if (parsed is not null) _modelHistory.AddRange(parsed);
            }

            OnPropertyChanged(nameof(ActiveRole));
            OnPropertyChanged(nameof(CanMutate));
            OnPropertyChanged(nameof(LinkConnected));
            OnPropertyChanged(nameof(SessionRevision));
            OnPropertyChanged(nameof(SessionStatus));
            OnPropertyChanged(nameof(ActiveModelHash));
            OnPropertyChanged(nameof(ShadowModelHash));
            OnPropertyChanged(nameof(PreviousModelHash));
            OnPropertyChanged(nameof(ActiveExperimentId));
            NotifyAll();
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public bool TryRollbackModel(long expectedRevision, DateTimeOffset nowUtc, out string reason)
    {
        if (!_linkConnected)
        {
            reason = "REJECTED_LINK_DISCONNECTED";
            return false;
        }
        if (!CanMutate)
        {
            reason = "REJECTED_READONLY_ROLE";
            return false;
        }
        if (expectedRevision != _sessionRevision)
        {
            reason = $"REJECTED_CONCURRENT_CLIENT_REVISION_CONFLICT(expected={expectedRevision},actual={_sessionRevision})";
            return false;
        }
        if (string.IsNullOrWhiteSpace(_previousModelHash))
        {
            reason = "REJECTED_NO_ROLLBACK_VERSION";
            return false;
        }

        string from = _activeModelHash;
        ActiveModelHash = _previousModelHash;
        PreviousModelHash = from;
        SessionRevision++;
        _modelHistory.Add(new ModelDecisionV1(
            1, from, _activeModelHash, Array.Empty<string>(), new Dictionary<string, double>(),
            _activeRole, "ROLLBACK_FROM_STUDIO", from, nowUtc));
        SessionStatus = $"Rolled back to {_activeModelHash}.";
        reason = "ROLLED_BACK";
        NotifyAll();
        return true;
    }

    /// <summary>
    /// Deterministic JSON snapshot shared across Studio, Web Ops, and CLI clients (HYD-AC-19 parity).
    /// </summary>
    public string ExportCanonicalSnapshotJson() => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        role = _activeRole,
        linkConnected = _linkConnected,
        sessionRevision = _sessionRevision,
        activeModelHash = _activeModelHash,
        shadowModelHash = _shadowModelHash,
        deviceCount = _devices.Count,
        inventoryCount = _inventory.Count,
        promptCount = _profileBuilderPrompts.Count,
        experimentCount = _learningTimeline.Count,
        historyCount = _modelHistory.Count
    });

    private void NotifyAll()
    {
        OnPropertyChanged(nameof(Devices));
        OnPropertyChanged(nameof(Inventory));
        OnPropertyChanged(nameof(ProfileBuilderPrompts));
        OnPropertyChanged(nameof(PlannedExperiments));
        OnPropertyChanged(nameof(LearningTimeline));
        OnPropertyChanged(nameof(ParameterConfidences));
        OnPropertyChanged(nameof(ModelHistory));
        OnPropertyChanged(nameof(SummaryReport));
        OnPropertyChanged(nameof(ConnectionBanner));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
