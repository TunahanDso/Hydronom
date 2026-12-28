using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Ops;

public enum OpsRole
{
    Observer = 0,
    Operator = 1,
    SafetyOfficer = 2,
    Admin = 3
}

public enum OpsCommandState
{
    Pending = 0,
    GatewayAccepted = 1,
    LocalHydRustVetoed = 2,
    Executed = 3,
    RejectedUnauthorized = 4,
    RejectedLeaseLost = 5,
    AmbiguousLostResponse = 6
}

public sealed record OpsControlLease(
    string VehicleId,
    string LeaseId,
    string HolderClientId,
    OpsRole HolderRole,
    long Revision,
    DateTimeOffset GrantedUtc);

public sealed record OpsLeaseAuditEvent(
    long Revision,
    string VehicleId,
    string EventKind,
    string? PreviousHolderClientId,
    string? NewHolderClientId,
    DateTimeOffset TimestampUtc,
    string Reason);

public sealed record OpsCommandLifecycleEntry(
    string CommandId,
    string VehicleId,
    string SessionId,
    string SenderClientId,
    OpsCommandState State,
    long Revision,
    DateTimeOffset UpdatedUtc,
    string Reason);

public enum OpsAlarmSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2
}

public sealed record OpsAlarmEntry(
    string AlarmId,
    string VehicleId,
    OpsAlarmSeverity Severity,
    DateTimeOffset FirstSeenUtc,
    DateTimeOffset LastSeenUtc,
    string? AcknowledgedBy,
    DateTimeOffset? AcknowledgedUtc,
    bool IsResolved,
    DateTimeOffset? ResolvedUtc,
    DataSourceDomainV1 SourceDomain,
    double ReplayTimestampSeconds,
    string Message);

/// <summary>
/// Shared server-side authoritative Ops coordination hub used identically by Studio Ops and Web Ops
/// (HYD-F10-01, HYD-F10-04, HYD-O01, HYD-O02).
/// Guarantees:
/// - Exclusive single-holder control lease per vehicle (two clients never hold write authority simultaneously).
/// - Explicit handover events visible to both old and new clients; old holder commands rejected immediately.
/// - Unified versioned command lifecycle separating GatewayAccepted, LocalHydRustVetoed, and AmbiguousLostResponse.
/// </summary>
public sealed class UnifiedOpsAuthorityHub
{
    private readonly Dictionary<string, OpsControlLease> _leasesByVehicle = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<OpsLeaseAuditEvent> _auditEvents = new();
    private readonly Dictionary<string, OpsCommandLifecycleEntry> _commandsById = new(StringComparer.OrdinalIgnoreCase);
    private long _revision;

    public long CurrentRevision => _revision;
    public IReadOnlyList<OpsLeaseAuditEvent> AuditEvents => _auditEvents;
    public IReadOnlyCollection<OpsCommandLifecycleEntry> CommandStatuses => _commandsById.Values;

    public bool TryGetLease(string vehicleId, out OpsControlLease? lease) =>
        _leasesByVehicle.TryGetValue(vehicleId, out lease);

    public (bool Granted, OpsControlLease? ActiveLease, string Reason) RequestControlLease(
        string vehicleId,
        string clientId,
        OpsRole role,
        DateTimeOffset nowUtc)
    {
        if (role == OpsRole.Observer)
        {
            return (false, _leasesByVehicle.GetValueOrDefault(vehicleId),
                "Observer role cannot acquire a vehicle control lease.");
        }

        if (_leasesByVehicle.TryGetValue(vehicleId, out var current))
        {
            if (string.Equals(current.HolderClientId, clientId, StringComparison.OrdinalIgnoreCase))
            {
                return (true, current, "Client already holds active control lease.");
            }

            return (false, current,
                $"Vehicle '{vehicleId}' is already leased by '{current.HolderClientId}'; explicit handover required.");
        }

        long rev = ++_revision;
        var granted = new OpsControlLease(vehicleId, $"lease-{rev}", clientId, role, rev, nowUtc);
        _leasesByVehicle[vehicleId] = granted;
        _auditEvents.Add(new OpsLeaseAuditEvent(rev, vehicleId, "LEASE_GRANTED", null, clientId, nowUtc,
            $"Control lease granted to {clientId} ({role})."));
        return (true, granted, "Control lease granted.");
    }

    public (bool Transferred, OpsControlLease? ActiveLease, string Reason) HandoverControlLease(
        string vehicleId,
        string fromClientId,
        string toClientId,
        OpsRole toRole,
        DateTimeOffset nowUtc)
    {
        if (toRole == OpsRole.Observer)
        {
            return (false, _leasesByVehicle.GetValueOrDefault(vehicleId),
                "Cannot hand over control lease to an Observer role.");
        }

        if (!_leasesByVehicle.TryGetValue(vehicleId, out var current) ||
            !string.Equals(current.HolderClientId, fromClientId, StringComparison.OrdinalIgnoreCase))
        {
            return (false, _leasesByVehicle.GetValueOrDefault(vehicleId),
                $"Client '{fromClientId}' does not hold active lease for '{vehicleId}'.");
        }

        long rev = ++_revision;
        var next = new OpsControlLease(vehicleId, $"lease-{rev}", toClientId, toRole, rev, nowUtc);
        _leasesByVehicle[vehicleId] = next;
        _auditEvents.Add(new OpsLeaseAuditEvent(rev, vehicleId, "LEASE_HANDOVER", fromClientId, toClientId, nowUtc,
            $"Explicit handover from {fromClientId} to {toClientId} ({toRole})."));
        return (true, next, "Lease handed over cleanly.");
    }

    public OpsCommandLifecycleEntry SubmitCommand(
        string commandId,
        string vehicleId,
        string sessionId,
        string clientId,
        OpsRole role,
        bool isEmergencyStop,
        DateTimeOffset nowUtc)
    {
        long rev = ++_revision;

        if (role == OpsRole.Observer)
        {
            var rej = new OpsCommandLifecycleEntry(commandId, vehicleId, sessionId, clientId,
                OpsCommandState.RejectedUnauthorized, rev, nowUtc, "Observer role is read-only; command rejected.");
            _commandsById[commandId] = rej;
            return rej;
        }

        // EStop is allowed for SafetyOfficer/Admin even without active navigation lease; normal commands require active lease.
        bool hasLease = _leasesByVehicle.TryGetValue(vehicleId, out var lease) &&
                        string.Equals(lease.HolderClientId, clientId, StringComparison.OrdinalIgnoreCase);

        if (!hasLease && !(isEmergencyStop && role is OpsRole.SafetyOfficer or OpsRole.Admin))
        {
            var lost = new OpsCommandLifecycleEntry(commandId, vehicleId, sessionId, clientId,
                OpsCommandState.RejectedLeaseLost, rev, nowUtc,
                $"Client '{clientId}' does not hold the active control lease for '{vehicleId}'.");
            _commandsById[commandId] = lost;
            return lost;
        }

        var accepted = new OpsCommandLifecycleEntry(commandId, vehicleId, sessionId, clientId,
            OpsCommandState.GatewayAccepted, rev, nowUtc, "Accepted by Gateway; awaiting local HydRust execution.");
        _commandsById[commandId] = accepted;
        return accepted;
    }

    public OpsCommandLifecycleEntry RecordLocalHydRustVeto(string commandId, string vetoReason, DateTimeOffset nowUtc)
    {
        var cur = _commandsById[commandId];
        long rev = ++_revision;
        var vetoed = cur with
        {
            State = OpsCommandState.LocalHydRustVetoed,
            Revision = rev,
            UpdatedUtc = nowUtc,
            Reason = vetoReason
        };
        _commandsById[commandId] = vetoed;
        return vetoed;
    }

    public OpsCommandLifecycleEntry RecordLostResponseAmbiguous(string commandId, DateTimeOffset nowUtc)
    {
        var cur = _commandsById[commandId];
        long rev = ++_revision;
        var ambiguous = cur with
        {
            State = OpsCommandState.AmbiguousLostResponse,
            Revision = rev,
            UpdatedUtc = nowUtc,
            Reason = "Response lost/timed out; status is ambiguous (never reported as fake success)."
        };
        _commandsById[commandId] = ambiguous;
        return ambiguous;
    }
}

/// <summary>
/// Integrated Studio Ops ViewModel &amp; shared client projection (HYD-F10-01 / HYD-F10-02).
/// </summary>
public sealed class StudioOpsClientSession
{
    public string ClientId { get; }
    public OpsRole Role { get; }
    public bool IsConnected { get; private set; }
    public bool IsTelemetryStale { get; private set; } = true;
    public DataSourceDomainV1 SourceDomain { get; private set; } = DataSourceDomainV1.Unknown;
    public long LastSyncedRevision { get; private set; }
    public int ReconnectAttemptCount { get; private set; }

    public string ProvenanceBadge => SourceDomain switch
    {
        DataSourceDomainV1.Physical => "PHYSICAL",
        DataSourceDomainV1.SimulationEstimated or DataSourceDomainV1.SimulationTruth => "SIM",
        DataSourceDomainV1.Replay => "REPLAY",
        _ => "OFFLINE"
    };

    public bool CanSendControlCommands =>
        IsConnected && !IsTelemetryStale && Role is OpsRole.Operator or OpsRole.SafetyOfficer or OpsRole.Admin;

    public bool CanTriggerEmergencyStop =>
        IsConnected && Role is OpsRole.Operator or OpsRole.SafetyOfficer or OpsRole.Admin;

    public StudioOpsClientSession(string clientId, OpsRole role)
    {
        ClientId = clientId;
        Role = role;
    }

    public void SyncFromHub(UnifiedOpsAuthorityHub hub, DataSourceDomainV1 domain, bool connected, bool stale)
    {
        IsConnected = connected;
        IsTelemetryStale = !connected || stale;
        SourceDomain = connected ? domain : DataSourceDomainV1.Unknown;
        if (connected)
        {
            LastSyncedRevision = hub.CurrentRevision;
            ReconnectAttemptCount = 0;
        }
    }

    public TimeSpan ComputeNextReconnectBackoff()
    {
        ReconnectAttemptCount++;
        double seconds = Math.Min(30.0, Math.Pow(2.0, Math.Min(5, ReconnectAttemptCount - 1)) * 0.5);
        return TimeSpan.FromSeconds(seconds);
    }
}

/// <summary>
/// Alarm &amp; fault inspection store separating severity, acknowledgement, and true resolution
/// while pinning critical faults under high-volume event floods (HYD-O05).
/// </summary>
public sealed class OpsAlarmInspectionStore
{
    private readonly int _maxNonCriticalCount;
    private readonly List<OpsAlarmEntry> _criticalAlarms = new();
    private readonly Queue<OpsAlarmEntry> _nonCriticalAlarms = new();

    public OpsAlarmInspectionStore(int maxNonCriticalCount = 100)
    {
        _maxNonCriticalCount = Math.Max(10, maxNonCriticalCount);
    }

    public IReadOnlyList<OpsAlarmEntry> ActiveCriticalAlarms => _criticalAlarms.Where(a => !a.IsResolved).ToArray();
    public IReadOnlyList<OpsAlarmEntry> AllVisibleAlarms => _criticalAlarms.Concat(_nonCriticalAlarms).ToArray();

    public void RaiseOrUpdate(
        string alarmId,
        string vehicleId,
        OpsAlarmSeverity severity,
        DataSourceDomainV1 domain,
        DateTimeOffset nowUtc,
        double replayTimeSeconds,
        string message)
    {
        if (severity == OpsAlarmSeverity.Critical)
        {
            int idx = _criticalAlarms.FindIndex(a => string.Equals(a.AlarmId, alarmId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _criticalAlarms[idx] = _criticalAlarms[idx] with { LastSeenUtc = nowUtc, Message = message };
            }
            else
            {
                _criticalAlarms.Add(new OpsAlarmEntry(alarmId, vehicleId, severity, nowUtc, nowUtc, null, null, false, null, domain, replayTimeSeconds, message));
            }

            return;
        }

        while (_nonCriticalAlarms.Count >= _maxNonCriticalCount)
        {
            _nonCriticalAlarms.Dequeue();
        }

        _nonCriticalAlarms.Enqueue(new OpsAlarmEntry(alarmId, vehicleId, severity, nowUtc, nowUtc, null, null, false, null, domain, replayTimeSeconds, message));
    }

    /// <summary>
    /// Operator acknowledgement records who read the alarm WITHOUT marking the underlying fault resolved!
    /// </summary>
    public bool AcknowledgeAlarm(string alarmId, string operatorId, DateTimeOffset nowUtc)
    {
        int idx = _criticalAlarms.FindIndex(a => string.Equals(a.AlarmId, alarmId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            _criticalAlarms[idx] = _criticalAlarms[idx] with
            {
                AcknowledgedBy = operatorId,
                AcknowledgedUtc = nowUtc
                // Intentionally does NOT set IsResolved = true!
            };
            return true;
        }

        return false;
    }

    public bool ResolveAlarm(string alarmId, DateTimeOffset nowUtc)
    {
        int idx = _criticalAlarms.FindIndex(a => string.Equals(a.AlarmId, alarmId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            _criticalAlarms[idx] = _criticalAlarms[idx] with
            {
                IsResolved = true,
                ResolvedUtc = nowUtc
            };
            return true;
        }

        return false;
    }
}
