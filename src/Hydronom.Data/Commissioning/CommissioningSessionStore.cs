using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Data.Commissioning;

public sealed record CommissioningSessionState(
    string SessionId,
    string VehicleId,
    string BoardId,
    string ProfileDigestSha256,
    string FirmwareDigestSha256,
    CommissioningPhase CurrentPhase,
    bool AuthorizationActive,
    string LastReasonCode,
    DateTimeOffset UpdatedUtc,
    IReadOnlyList<CommissioningTransitionRecordV1> Transitions);

public enum TransitionOutcomeStatus
{
    Applied,
    IdempotentReplay,
    RejectedConflictingCorrelationId,
    RejectedIdentityMismatch,
    RejectedInvalidTransition,
    RejectedAuthorizationRevoked
}

public sealed record TransitionOutcome(
    TransitionOutcomeStatus Status,
    CommissioningSessionState State,
    string Reason);

/// <summary>
/// HYD-AC-01: Persistent, crash-safe commissioning session &amp; evidence store.
/// Persists atomic JSON state + append-only transition journal with SHA-256 request digests.
/// Guarantees:
/// - Restart never duplicates an already-applied correlationId (idempotent same-content, rejects conflicting content).
/// - Identity change (vehicleId, boardId, or profileDigest) immediately revokes prior authorization.
/// - Reopen after process interruption NEVER auto-resumes prior actuation authority.
/// </summary>
public sealed class CommissioningSessionStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _sessionDir;
    private readonly string _statePath;
    private readonly string _journalPath;
    private readonly object _sync = new();

    private CommissioningSessionState _state;

    private CommissioningSessionStore(string sessionDir, CommissioningSessionState state)
    {
        _sessionDir = sessionDir;
        _statePath = Path.Combine(sessionDir, "session.json");
        _journalPath = Path.Combine(sessionDir, "transitions.jsonl");
        _state = state;
    }

    public CommissioningSessionState CurrentState { get { lock (_sync) return _state; } }

    public static CommissioningSessionStore OpenOrCreate(
        string sessionDirectory,
        string sessionId,
        string vehicleId,
        string boardId,
        string profileDigestSha256,
        string firmwareDigestSha256,
        DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(sessionDirectory)) throw new ArgumentException("Session directory required.", nameof(sessionDirectory));
        if (string.IsNullOrWhiteSpace(sessionId)) throw new ArgumentException("SessionId required.", nameof(sessionId));
        if (string.IsNullOrWhiteSpace(vehicleId)) throw new ArgumentException("VehicleId required.", nameof(vehicleId));
        if (string.IsNullOrWhiteSpace(boardId)) throw new ArgumentException("BoardId required.", nameof(boardId));

        Directory.CreateDirectory(sessionDirectory);
        string statePath = Path.Combine(sessionDirectory, "session.json");

        if (File.Exists(statePath))
        {
            string raw = File.ReadAllText(statePath, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<CommissioningSessionState>(raw, JsonOpts)
                ?? throw new InvalidDataException("Corrupt commissioning session.json.");

            // HYD-AC-01 invariant: Reopening after restart NEVER auto-resumes prior actuation authorization!
            bool identityMatches =
                string.Equals(loaded.VehicleId, vehicleId.Trim(), StringComparison.Ordinal) &&
                string.Equals(loaded.BoardId, boardId.Trim(), StringComparison.Ordinal) &&
                string.Equals(loaded.ProfileDigestSha256, profileDigestSha256.Trim(), StringComparison.OrdinalIgnoreCase);

            var reopened = loaded with
            {
                AuthorizationActive = false,
                LastReasonCode = identityMatches
                    ? "SESSION_REOPENED_AUTHORITY_SUSPENDED"
                    : "AUTHORIZATION_REVOKED_IDENTITY_CHANGED",
                UpdatedUtc = nowUtc
            };

            var store = new CommissioningSessionStore(sessionDirectory, reopened);
            store.PersistAtomicLocked();
            return store;
        }

        var initial = new CommissioningSessionState(
            SessionId: sessionId.Trim(),
            VehicleId: vehicleId.Trim(),
            BoardId: boardId.Trim(),
            ProfileDigestSha256: profileDigestSha256.Trim(),
            FirmwareDigestSha256: firmwareDigestSha256.Trim(),
            CurrentPhase: CommissioningPhase.Discovery,
            AuthorizationActive: false,
            LastReasonCode: "SESSION_CREATED",
            UpdatedUtc: nowUtc,
            Transitions: Array.Empty<CommissioningTransitionRecordV1>());

        var created = new CommissioningSessionStore(sessionDirectory, initial);
        created.PersistAtomicLocked();
        return created;
    }

    public TransitionOutcome TryTransition(
        string correlationId,
        string requestPayloadCanonical,
        CommissioningPhase targetPhase,
        string reasonCode,
        string vehicleId,
        string boardId,
        string profileDigestSha256,
        string firmwareDigestSha256,
        DateTimeOffset utcTimestamp,
        double monotonicSeconds,
        double? simTimeSeconds,
        string timeDomain,
        bool grantAuthorization = false)
    {
        if (string.IsNullOrWhiteSpace(correlationId))
            throw new ArgumentException("CorrelationId required.", nameof(correlationId));
        if (string.IsNullOrWhiteSpace(timeDomain))
            throw new ArgumentException("TimeDomain required.", nameof(timeDomain));

        string digest = ComputeSha256Hex($"{targetPhase}|{reasonCode}|{vehicleId}|{boardId}|{profileDigestSha256}|{firmwareDigestSha256}|{requestPayloadCanonical}");

        lock (_sync)
        {
            // 1. Idempotency check: same correlationId + same digest -> return cached state without duplicating!
            var existing = _state.Transitions.FirstOrDefault(t => string.Equals(t.CorrelationId, correlationId, StringComparison.Ordinal));
            if (existing is not null)
            {
                if (string.Equals(existing.RequestDigestSha256, digest, StringComparison.OrdinalIgnoreCase))
                {
                    return new TransitionOutcome(TransitionOutcomeStatus.IdempotentReplay, _state, "IDEMPOTENT_REPLAY_IGNORED");
                }
                return new TransitionOutcome(TransitionOutcomeStatus.RejectedConflictingCorrelationId, _state, "CONFLICTING_CORRELATION_ID_PAYLOAD");
            }

            // 2. Identity binding check: changing vehicle, board, or profile digest IMMEDIATELY revokes prior authority!
            bool identityMatches =
                string.Equals(_state.VehicleId, vehicleId.Trim(), StringComparison.Ordinal) &&
                string.Equals(_state.BoardId, boardId.Trim(), StringComparison.Ordinal) &&
                string.Equals(_state.ProfileDigestSha256, profileDigestSha256.Trim(), StringComparison.OrdinalIgnoreCase);

            if (!identityMatches)
            {
                _state = _state with
                {
                    AuthorizationActive = false,
                    LastReasonCode = "IDENTITY_MISMATCH_AUTHORITY_REVOKED",
                    UpdatedUtc = utcTimestamp
                };
                PersistAtomicLocked();
                return new TransitionOutcome(TransitionOutcomeStatus.RejectedIdentityMismatch, _state, "IDENTITY_MISMATCH_AUTHORITY_REVOKED");
            }

            if (_state.CurrentPhase is CommissioningPhase.Aborted or CommissioningPhase.Completed &&
                targetPhase != CommissioningPhase.Discovery)
            {
                return new TransitionOutcome(TransitionOutcomeStatus.RejectedInvalidTransition, _state, "TERMINAL_PHASE_LOCKED");
            }

            if (targetPhase == CommissioningPhase.AuthorizedExperiment && !grantAuthorization && !_state.AuthorizationActive)
            {
                return new TransitionOutcome(TransitionOutcomeStatus.RejectedAuthorizationRevoked, _state, "EXPLICIT_AUTHORIZATION_REQUIRED");
            }

            var record = new CommissioningTransitionRecordV1(
                SchemaVersion: 1,
                SessionId: _state.SessionId,
                CorrelationId: correlationId.Trim(),
                RequestDigestSha256: digest,
                FromPhase: _state.CurrentPhase,
                ToPhase: targetPhase,
                ReasonCode: reasonCode.Trim(),
                UtcTimestamp: utcTimestamp,
                MonotonicSeconds: monotonicSeconds,
                SimTimeSeconds: simTimeSeconds,
                TimeDomain: timeDomain.Trim(),
                VehicleId: _state.VehicleId,
                BoardId: _state.BoardId,
                ProfileDigestSha256: _state.ProfileDigestSha256,
                FirmwareDigestSha256: firmwareDigestSha256.Trim());

            var updatedList = _state.Transitions.Concat(new[] { record }).ToArray();
            bool nextAuth = targetPhase == CommissioningPhase.Aborted
                ? false
                : (grantAuthorization || _state.AuthorizationActive);

            _state = _state with
            {
                CurrentPhase = targetPhase,
                FirmwareDigestSha256 = firmwareDigestSha256.Trim(),
                AuthorizationActive = nextAuth,
                LastReasonCode = reasonCode.Trim(),
                UpdatedUtc = utcTimestamp,
                Transitions = updatedList
            };

            PersistAtomicLocked();
            AppendJournalLocked(record);

            return new TransitionOutcome(TransitionOutcomeStatus.Applied, _state, reasonCode.Trim());
        }
    }

    private void PersistAtomicLocked()
    {
        string tmpPath = _statePath + ".tmp";
        string json = JsonSerializer.Serialize(_state, JsonOpts);
        File.WriteAllText(tmpPath, json, Encoding.UTF8);
        File.Move(tmpPath, _statePath, overwrite: true);
    }

    private void AppendJournalLocked(CommissioningTransitionRecordV1 record)
    {
        string line = JsonSerializer.Serialize(record) + Environment.NewLine;
        File.AppendAllText(_journalPath, line, Encoding.UTF8);
    }

    private static string ComputeSha256Hex(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
