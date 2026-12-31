using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Contracts;
using Microsoft.Extensions.Options;

namespace HydronomOps.Gateway.Security;

public sealed record VehicleManualLeaseSnapshot(
    string VehicleId,
    string OwnerOperatorId,
    string SessionId,
    DateTime AcquiredUtc,
    DateTime LastRenewedUtc,
    DateTime ExpiresUtc,
    long LeaseEpoch);

public sealed record LeaseEvaluationOutcome(
    bool Allowed,
    string ReasonCode,
    VehicleManualLeaseSnapshot? ActiveLease = null);

public interface IVehicleOperatorLeaseManager
{
    LeaseEvaluationOutcome AcquireOrRenew(
        string vehicleId,
        string operatorId,
        string sessionId,
        DateTime nowUtc,
        TimeSpan? leaseDuration = null);

    LeaseEvaluationOutcome EvaluateCommandAuthority(
        OperatorCommandV1 command,
        string operatorId,
        string sessionId,
        DateTime nowUtc);

    LeaseEvaluationOutcome Release(
        string vehicleId,
        string operatorId,
        bool forceSafetyOverride = false);

    int RevokeOperator(string operatorId, string reason);

    int OnSessionDisconnected(string sessionId);

    VehicleManualLeaseSnapshot? GetActiveLease(string vehicleId, DateTime nowUtc);

    IReadOnlyList<VehicleManualLeaseSnapshot> GetAllActiveLeases(DateTime nowUtc);
}

/// <summary>
/// P07-08: Per-vehicle manual-control operator lease manager.
///
/// INVARIANTS:
/// - At most ONE active manual-control owner per VehicleId at any instant.
/// - Different vehicles hold completely independent leases (supports Blue Horizon 3-vehicle ops).
/// - Read-only observers never contend for manual leases (multiple simultaneous observers allowed).
/// - EmergencyStop is ALWAYS permitted regardless of lease holder and immediately revokes any active
///   manual lease on that vehicle.
/// - Leases expire deterministically at ExpiresUtc, can be renewed by owner, released explicitly,
///   revoked on operator revocation, or cleared immediately on session disconnect.
/// </summary>
public sealed class VehicleOperatorLeaseManager : IVehicleOperatorLeaseManager
{
    private readonly IOptionsMonitor<GatewayAuthOptions> _options;
    private readonly ConcurrentDictionary<string, VehicleManualLeaseSnapshot> _leases = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private long _epoch;

    public VehicleOperatorLeaseManager(IOptionsMonitor<GatewayAuthOptions> options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public LeaseEvaluationOutcome AcquireOrRenew(
        string vehicleId,
        string operatorId,
        string sessionId,
        DateTime nowUtc,
        TimeSpan? leaseDuration = null)
    {
        if (string.IsNullOrWhiteSpace(vehicleId) || string.IsNullOrWhiteSpace(operatorId))
            return new LeaseEvaluationOutcome(false, "INVALID_LEASE_IDENTITY");

        string vId = vehicleId.Trim();
        string opId = operatorId.Trim();
        string sessId = string.IsNullOrWhiteSpace(sessionId) ? opId : sessionId.Trim();
        var duration = leaseDuration ?? TimeSpan.FromSeconds(Math.Max(1, _options.CurrentValue.ManualControlLeaseSeconds));

        lock (_gate)
        {
            if (_leases.TryGetValue(vId, out var existing))
            {
                if (nowUtc < existing.ExpiresUtc &&
                    !string.Equals(existing.OwnerOperatorId, opId, StringComparison.Ordinal))
                {
                    return new LeaseEvaluationOutcome(false, "MANUAL_LEASE_HELD_BY_OTHER_OPERATOR", existing);
                }

                if (nowUtc < existing.ExpiresUtc &&
                    string.Equals(existing.OwnerOperatorId, opId, StringComparison.Ordinal))
                {
                    var renewed = existing with
                    {
                        SessionId = sessId,
                        LastRenewedUtc = nowUtc,
                        ExpiresUtc = nowUtc.Add(duration)
                    };
                    _leases[vId] = renewed;
                    return new LeaseEvaluationOutcome(true, "MANUAL_LEASE_RENEWED", renewed);
                }
            }

            var acquired = new VehicleManualLeaseSnapshot(
                VehicleId: vId,
                OwnerOperatorId: opId,
                SessionId: sessId,
                AcquiredUtc: nowUtc,
                LastRenewedUtc: nowUtc,
                ExpiresUtc: nowUtc.Add(duration),
                LeaseEpoch: ++_epoch);
            _leases[vId] = acquired;
            return new LeaseEvaluationOutcome(true, "MANUAL_LEASE_ACQUIRED", acquired);
        }
    }

    public LeaseEvaluationOutcome EvaluateCommandAuthority(
        OperatorCommandV1 command,
        string operatorId,
        string sessionId,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(command);

        string vId = command.VehicleId.Trim();

        // EmergencyStop ALWAYS succeeds and immediately revokes any active manual lease on that vehicle
        if (command.Kind == OperatorCommandKindV1.EmergencyStop)
        {
            lock (_gate)
            {
                _leases.TryRemove(vId, out _);
            }
            return new LeaseEvaluationOutcome(true, "EMERGENCY_STOP_LEASE_OVERRIDE");
        }

        // Disarm / AbortMission revoke active manual lease if held by same operator or SafetyOfficer
        if (command.Kind is OperatorCommandKindV1.Disarm or OperatorCommandKindV1.AbortMission)
        {
            lock (_gate)
            {
                if (_leases.TryGetValue(vId, out var active) &&
                    (nowUtc >= active.ExpiresUtc || string.Equals(active.OwnerOperatorId, operatorId, StringComparison.Ordinal)))
                {
                    _leases.TryRemove(vId, out _);
                }
            }
            return new LeaseEvaluationOutcome(true, "SAFETY_OR_ABORT_ALLOWED");
        }

        if (!_options.CurrentValue.EnforceManualControlLease)
            return new LeaseEvaluationOutcome(true, "LEASE_ENFORCEMENT_DISABLED");

        bool requiresManualLease = command.Kind == OperatorCommandKindV1.SetManualWrench ||
                                   (command.Kind == OperatorCommandKindV1.SetMode &&
                                    string.Equals(command.TargetMode?.Trim(), "Manual", StringComparison.OrdinalIgnoreCase));

        if (!requiresManualLease)
        {
            // Non-manual mission commands are blocked only if a DIFFERENT operator currently holds an active manual lease
            lock (_gate)
            {
                if (_leases.TryGetValue(vId, out var active))
                {
                    if (nowUtc >= active.ExpiresUtc)
                    {
                        _leases.TryRemove(vId, out _);
                        return new LeaseEvaluationOutcome(true, "NO_ACTIVE_MANUAL_LEASE");
                    }

                    if (!string.Equals(active.OwnerOperatorId, operatorId, StringComparison.Ordinal))
                    {
                        return new LeaseEvaluationOutcome(false, "MANUAL_LEASE_HELD_BY_OTHER_OPERATOR", active);
                    }
                }
            }
            return new LeaseEvaluationOutcome(true, "LEASE_COMPATIBLE");
        }

        // Manual control command: enforce single active owner per vehicle (acquire if free/expired, renew if owner, reject if another operator)
        return AcquireOrRenew(vId, operatorId, sessionId, nowUtc);
    }

    public LeaseEvaluationOutcome Release(string vehicleId, string operatorId, bool forceSafetyOverride = false)
    {
        if (string.IsNullOrWhiteSpace(vehicleId))
            return new LeaseEvaluationOutcome(false, "INVALID_VEHICLE_ID");

        string vId = vehicleId.Trim();
        lock (_gate)
        {
            if (!_leases.TryGetValue(vId, out var active))
                return new LeaseEvaluationOutcome(true, "NO_ACTIVE_LEASE");

            if (!forceSafetyOverride &&
                !string.Equals(active.OwnerOperatorId, operatorId?.Trim(), StringComparison.Ordinal))
            {
                return new LeaseEvaluationOutcome(false, "NOT_LEASE_OWNER", active);
            }

            _leases.TryRemove(vId, out _);
            return new LeaseEvaluationOutcome(true, "MANUAL_LEASE_RELEASED");
        }
    }

    public int RevokeOperator(string operatorId, string reason)
    {
        if (string.IsNullOrWhiteSpace(operatorId))
            return 0;

        string target = operatorId.Trim();
        int removed = 0;
        lock (_gate)
        {
            foreach (var kv in _leases.ToArray())
            {
                if (string.Equals(kv.Value.OwnerOperatorId, target, StringComparison.Ordinal))
                {
                    if (_leases.TryRemove(kv.Key, out _))
                        removed++;
                }
            }
        }
        return removed;
    }

    public int OnSessionDisconnected(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return 0;

        string target = sessionId.Trim();
        int removed = 0;
        lock (_gate)
        {
            foreach (var kv in _leases.ToArray())
            {
                if (string.Equals(kv.Value.SessionId, target, StringComparison.Ordinal))
                {
                    if (_leases.TryRemove(kv.Key, out _))
                        removed++;
                }
            }
        }
        return removed;
    }

    public VehicleManualLeaseSnapshot? GetActiveLease(string vehicleId, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(vehicleId))
            return null;

        string vId = vehicleId.Trim();
        lock (_gate)
        {
            if (!_leases.TryGetValue(vId, out var active))
                return null;
            if (nowUtc >= active.ExpiresUtc)
            {
                _leases.TryRemove(vId, out _);
                return null;
            }
            return active;
        }
    }

    public IReadOnlyList<VehicleManualLeaseSnapshot> GetAllActiveLeases(DateTime nowUtc)
    {
        lock (_gate)
        {
            var result = new List<VehicleManualLeaseSnapshot>();
            foreach (var kv in _leases.ToArray())
            {
                if (nowUtc >= kv.Value.ExpiresUtc)
                    _leases.TryRemove(kv.Key, out _);
                else
                    result.Add(kv.Value);
            }
            return result;
        }
    }
}
