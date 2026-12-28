using System;
using System.Collections.Generic;
using Hydronom.Contracts;

namespace Hydronom.Runtime.Commissioning;

public sealed record ExperimentAuditEntry(
    DateTimeOffset UtcTimestamp,
    string SessionId,
    string Action,
    bool Allowed,
    string Reason);

public sealed record ExperimentStepAuthorization(
    bool Allowed,
    string Reason,
    double RemainingDurationSeconds,
    double RemainingEnergyWh);

/// <summary>
/// HYD-AC-09: Experiment session authority, resource budget, mutual exclusion, and irreversible cancellation.
/// - Strictly separates active experiments from concurrent mission execution.
/// - Enforces single-vehicle lease expiry, duration &amp; energy budgets, and target bounds.
/// - Operator cancel/takeover, link disconnect, or HydRust veto permanently revokes the session
///   so a cancelled session can NEVER produce output again and reconnect never auto-resumes!
/// </summary>
public sealed class ExperimentAuthorityController
{
    private readonly object _sync = new();
    private readonly HashSet<string> _revokedSessions = new(StringComparer.Ordinal);
    private readonly List<ExperimentAuditEntry> _auditLog = new();

    private ExperimentPlanV1? _activePlan;
    private double _usedDurationSeconds;
    private double _usedEnergyWh;
    private double _maxAllowedForceN;
    private double _maxAllowedTorqueNm;
    private bool _linkHealthy = true;

    public bool HasActiveSession { get { lock (_sync) return _activePlan is not null; } }
    public IReadOnlyList<ExperimentAuditEntry> AuditLog { get { lock (_sync) return _auditLog.ToArray(); } }

    public bool TryAuthorizeSession(
        ExperimentPlanV1 plan,
        bool concurrentMissionActive,
        bool hydRustLocalVetoActive,
        DateTimeOffset nowUtc,
        double maxAllowedForceN,
        double maxAllowedTorqueNm,
        out string reason)
    {
        ArgumentNullException.ThrowIfNull(plan);
        lock (_sync)
        {
            if (_revokedSessions.Contains(plan.SessionId))
            {
                reason = "SESSION_PERMANENTLY_REVOKED_AFTER_CANCEL_OR_VETO";
                RecordLocked(nowUtc, plan.SessionId, "AUTHORIZE", false, reason);
                return false;
            }
            if (concurrentMissionActive)
            {
                reason = "CONCURRENT_MISSION_ACTIVE_REJECTED";
                RecordLocked(nowUtc, plan.SessionId, "AUTHORIZE", false, reason);
                return false;
            }
            if (hydRustLocalVetoActive)
            {
                reason = "HYDRUST_LOCAL_VETO_ACTIVE";
                RecordLocked(nowUtc, plan.SessionId, "AUTHORIZE", false, reason);
                return false;
            }
            if (_activePlan is not null)
            {
                reason = "ANOTHER_EXPERIMENT_SESSION_ALREADY_ACTIVE";
                RecordLocked(nowUtc, plan.SessionId, "AUTHORIZE", false, reason);
                return false;
            }
            if (nowUtc >= plan.ExpiresAtUtc || plan.MaxDurationSeconds <= 0 || plan.MaxEnergyWh <= 0)
            {
                reason = "EXPIRED_OR_INVALID_BUDGET";
                RecordLocked(nowUtc, plan.SessionId, "AUTHORIZE", false, reason);
                return false;
            }

            _activePlan = plan;
            _usedDurationSeconds = 0.0;
            _usedEnergyWh = 0.0;
            _maxAllowedForceN = Math.Max(0.0, maxAllowedForceN);
            _maxAllowedTorqueNm = Math.Max(0.0, maxAllowedTorqueNm);
            _linkHealthy = true;
            reason = "EXPERIMENT_SESSION_AUTHORIZED";
            RecordLocked(nowUtc, plan.SessionId, "AUTHORIZE", true, reason);
            return true;
        }
    }

    public ExperimentStepAuthorization ValidateStepCommand(
        string sessionId,
        string vehicleId,
        double forceNormN,
        double torqueNormNm,
        double stepDurationSeconds,
        double stepEnergyWh,
        DateTimeOffset nowUtc,
        bool targetIsStale = false,
        bool hydRustVetoTripped = false)
    {
        lock (_sync)
        {
            if (_revokedSessions.Contains(sessionId) || _activePlan is null || _activePlan.SessionId != sessionId)
            {
                string r = _revokedSessions.Contains(sessionId) ? "SESSION_ALREADY_CANCELLED" : "NO_ACTIVE_EXPERIMENT_SESSION";
                RecordLocked(nowUtc, sessionId, "STEP", false, r);
                return new ExperimentStepAuthorization(false, r, 0, 0);
            }

            if (!string.Equals(_activePlan.VehicleId, vehicleId, StringComparison.Ordinal))
            {
                RevokeLocked(nowUtc, "VEHICLE_IDENTITY_MISMATCH");
                return new ExperimentStepAuthorization(false, "VEHICLE_IDENTITY_MISMATCH", 0, 0);
            }

            if (!_linkHealthy)
            {
                RevokeLocked(nowUtc, "LINK_DISCONNECTED_NO_AUTO_RESUME");
                return new ExperimentStepAuthorization(false, "LINK_DISCONNECTED_NO_AUTO_RESUME", 0, 0);
            }

            if (hydRustVetoTripped)
            {
                RevokeLocked(nowUtc, "HYDRUST_INDEPENDENT_VETO_TRIPPED");
                return new ExperimentStepAuthorization(false, "HYDRUST_INDEPENDENT_VETO_TRIPPED", 0, 0);
            }

            if (targetIsStale || nowUtc >= _activePlan.ExpiresAtUtc)
            {
                string r = targetIsStale ? "STALE_EXPERIMENT_TARGET_REJECTED" : "EXPERIMENT_LEASE_EXPIRED";
                RevokeLocked(nowUtc, r);
                return new ExperimentStepAuthorization(false, r, 0, 0);
            }

            if (!double.IsFinite(forceNormN) || !double.IsFinite(torqueNormNm) ||
                forceNormN > _maxAllowedForceN + 1e-9 || torqueNormNm > _maxAllowedTorqueNm + 1e-9)
            {
                RecordLocked(nowUtc, sessionId, "STEP", false, "TARGET_EXCEEDS_AUTHORIZED_ENVELOPE");
                return new ExperimentStepAuthorization(false, "TARGET_EXCEEDS_AUTHORIZED_ENVELOPE",
                    Math.Max(0, _activePlan.MaxDurationSeconds - _usedDurationSeconds),
                    Math.Max(0, _activePlan.MaxEnergyWh - _usedEnergyWh));
            }

            if (_usedDurationSeconds + stepDurationSeconds > _activePlan.MaxDurationSeconds + 1e-9 ||
                _usedEnergyWh + stepEnergyWh > _activePlan.MaxEnergyWh + 1e-9)
            {
                RevokeLocked(nowUtc, "EXPERIMENT_RESOURCE_BUDGET_EXHAUSTED");
                return new ExperimentStepAuthorization(false, "EXPERIMENT_RESOURCE_BUDGET_EXHAUSTED", 0, 0);
            }

            _usedDurationSeconds += stepDurationSeconds;
            _usedEnergyWh += stepEnergyWh;
            RecordLocked(nowUtc, sessionId, "STEP", true, "AUTHORIZED_EXPERIMENT_STEP");
            return new ExperimentStepAuthorization(
                true,
                "AUTHORIZED_EXPERIMENT_STEP",
                Math.Max(0, _activePlan.MaxDurationSeconds - _usedDurationSeconds),
                Math.Max(0, _activePlan.MaxEnergyWh - _usedEnergyWh));
        }
    }

    public void CancelByOperatorOrTakeover(DateTimeOffset nowUtc, string reason = "OPERATOR_CANCELLED")
    {
        lock (_sync)
        {
            RevokeLocked(nowUtc, reason);
        }
    }

    public void NotifyLinkLost(DateTimeOffset nowUtc)
    {
        lock (_sync)
        {
            _linkHealthy = false;
            RevokeLocked(nowUtc, "LINK_LOST_SESSION_REVOKED");
        }
    }

    private void RevokeLocked(DateTimeOffset nowUtc, string reason)
    {
        if (_activePlan is not null)
        {
            _revokedSessions.Add(_activePlan.SessionId);
            RecordLocked(nowUtc, _activePlan.SessionId, "REVOKE", false, reason);
            _activePlan = null;
        }
    }

    private void RecordLocked(DateTimeOffset utc, string sessionId, string action, bool allowed, string reason) =>
        _auditLog.Add(new ExperimentAuditEntry(utc, sessionId, action, allowed, reason));
}
