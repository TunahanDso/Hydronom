using System;
using System.Collections.Generic;
using Hydronom.Contracts;

namespace Hydronom.Runtime.DigitalTwin;

public sealed record TwinModelVersionRecord(
    string ModelHashSha256,
    string VehicleId,
    string ProfileHashSha256,
    IReadOnlyDictionary<string, double> Parameters,
    bool IsShadowOnly,
    bool PassedIndependentValidation,
    DateTimeOffset RegisteredUtc);

public sealed record ModelPromotionOutcome(
    bool Succeeded,
    string ActiveModelHashSha256,
    string? ShadowModelHashSha256,
    bool StateResynchronized,
    string Reason,
    ModelDecisionV1? DecisionRecord);

/// <summary>
/// HYD-AC-16: Active Digital Twin model versioning, shadow staging, authorized atomic promotion,
/// and atomic rollback with explicit state resynchronization.
/// - Shadow staging NEVER modifies active command outputs.
/// - Mismatched vehicle, stale profile hash, or unvalidated candidates are strictly blocked.
/// - Rollback restores the prior active hash atomically and flags state resynchronization.
/// </summary>
public sealed class DigitalTwinModelRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, TwinModelVersionRecord> _versions = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ModelDecisionV1> _history = new();

    private string _activeModelHash;
    private string? _previousActiveModelHash;
    private string? _shadowCandidateHash;

    public string VehicleId { get; }
    public string ExpectedProfileHashSha256 { get; }
    public string ActiveModelHashSha256 { get { lock (_sync) return _activeModelHash; } }
    public string? ShadowCandidateHashSha256 { get { lock (_sync) return _shadowCandidateHash; } }
    public IReadOnlyList<ModelDecisionV1> DecisionHistory { get { lock (_sync) return _history.ToArray(); } }

    public DigitalTwinModelRegistry(TwinModelVersionRecord initialActiveModel)
    {
        ArgumentNullException.ThrowIfNull(initialActiveModel);
        VehicleId = initialActiveModel.VehicleId;
        ExpectedProfileHashSha256 = initialActiveModel.ProfileHashSha256;
        _versions[initialActiveModel.ModelHashSha256] = initialActiveModel with { IsShadowOnly = false };
        _activeModelHash = initialActiveModel.ModelHashSha256;
    }

    public ModelPromotionOutcome StageShadowCandidate(TwinModelVersionRecord candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        lock (_sync)
        {
            if (!string.Equals(candidate.VehicleId, VehicleId, StringComparison.Ordinal))
                return new ModelPromotionOutcome(false, _activeModelHash, _shadowCandidateHash, false, "VEHICLE_MISMATCH_BLOCKED", null);
            if (!string.Equals(candidate.ProfileHashSha256, ExpectedProfileHashSha256, StringComparison.OrdinalIgnoreCase))
                return new ModelPromotionOutcome(false, _activeModelHash, _shadowCandidateHash, false, "STALE_PROFILE_HASH_BLOCKED", null);

            _versions[candidate.ModelHashSha256] = candidate with { IsShadowOnly = true };
            _shadowCandidateHash = candidate.ModelHashSha256;
            return new ModelPromotionOutcome(true, _activeModelHash, _shadowCandidateHash, false, "STAGED_IN_SHADOW_ZERO_COMMAND_IMPACT", null);
        }
    }

    public IReadOnlyDictionary<string, (double BaseValue, double CandidateValue, double Delta)> ComputeProfileDiff(string candidateHash)
    {
        lock (_sync)
        {
            var diff = new Dictionary<string, (double, double, double)>(StringComparer.Ordinal);
            if (!_versions.TryGetValue(_activeModelHash, out var baseMod) ||
                !_versions.TryGetValue(candidateHash, out var candMod))
                return diff;

            foreach (var kv in candMod.Parameters)
            {
                double b = baseMod.Parameters.TryGetValue(kv.Key, out var bv) ? bv : 0.0;
                diff[kv.Key] = (b, kv.Value, kv.Value - b);
            }
            return diff;
        }
    }

    public ModelPromotionOutcome PromoteShadowAtomically(
        string candidateHash,
        string authorityRole,
        IReadOnlyList<string> validationRunIds,
        IReadOnlyDictionary<string, double> metricDiff,
        DateTimeOffset nowUtc)
    {
        lock (_sync)
        {
            if (string.IsNullOrWhiteSpace(authorityRole) ||
                authorityRole.Equals("ReadOnly", StringComparison.OrdinalIgnoreCase) ||
                authorityRole.Equals("Observer", StringComparison.OrdinalIgnoreCase))
            {
                return new ModelPromotionOutcome(false, _activeModelHash, _shadowCandidateHash, false, "UNAUTHORIZED_ROLE_CANNOT_PROMOTE", null);
            }

            if (!_versions.TryGetValue(candidateHash, out var cand))
                return new ModelPromotionOutcome(false, _activeModelHash, _shadowCandidateHash, false, "CANDIDATE_NOT_FOUND", null);

            if (!string.Equals(cand.VehicleId, VehicleId, StringComparison.Ordinal) ||
                !string.Equals(cand.ProfileHashSha256, ExpectedProfileHashSha256, StringComparison.OrdinalIgnoreCase))
            {
                return new ModelPromotionOutcome(false, _activeModelHash, _shadowCandidateHash, false, "VEHICLE_OR_PROFILE_MISMATCH", null);
            }

            if (!cand.PassedIndependentValidation)
            {
                return new ModelPromotionOutcome(false, _activeModelHash, _shadowCandidateHash, false, "UNVALIDATED_CANDIDATE_BLOCKED", null);
            }

            string prev = _activeModelHash;
            _previousActiveModelHash = prev;
            _activeModelHash = candidateHash;
            _versions[candidateHash] = cand with { IsShadowOnly = false };
            if (string.Equals(_shadowCandidateHash, candidateHash, StringComparison.OrdinalIgnoreCase))
                _shadowCandidateHash = null;

            var decision = new ModelDecisionV1(
                SchemaVersion: 1,
                BaseModelHashSha256: prev,
                CandidateModelHashSha256: candidateHash,
                ValidationRunIds: validationRunIds,
                MetricDiff: metricDiff,
                Authority: authorityRole,
                Decision: "PROMOTED_ATOMIC",
                RollbackModelHashSha256: prev,
                DecidedAtUtc: nowUtc);
            _history.Add(decision);

            return new ModelPromotionOutcome(true, _activeModelHash, _shadowCandidateHash, StateResynchronized: true, "PROMOTED_ATOMICALLY", decision);
        }
    }

    public ModelPromotionOutcome RollbackAtomically(string authorityRole, string reason, DateTimeOffset nowUtc)
    {
        lock (_sync)
        {
            if (string.IsNullOrWhiteSpace(authorityRole) ||
                authorityRole.Equals("ReadOnly", StringComparison.OrdinalIgnoreCase) ||
                authorityRole.Equals("Observer", StringComparison.OrdinalIgnoreCase))
            {
                return new ModelPromotionOutcome(false, _activeModelHash, _shadowCandidateHash, false, "UNAUTHORIZED_ROLE_CANNOT_ROLLBACK", null);
            }

            if (string.IsNullOrWhiteSpace(_previousActiveModelHash) || !_versions.ContainsKey(_previousActiveModelHash))
                return new ModelPromotionOutcome(false, _activeModelHash, _shadowCandidateHash, false, "NO_ROLLBACK_TARGET_AVAILABLE", null);

            string fromHash = _activeModelHash;
            string restoreHash = _previousActiveModelHash;
            _activeModelHash = restoreHash;

            var decision = new ModelDecisionV1(
                SchemaVersion: 1,
                BaseModelHashSha256: fromHash,
                CandidateModelHashSha256: restoreHash,
                ValidationRunIds: Array.Empty<string>(),
                MetricDiff: new Dictionary<string, double>(),
                Authority: authorityRole,
                Decision: $"ROLLBACK:{reason}",
                RollbackModelHashSha256: fromHash,
                DecidedAtUtc: nowUtc);
            _history.Add(decision);

            return new ModelPromotionOutcome(true, _activeModelHash, _shadowCandidateHash, StateResynchronized: true, "ROLLED_BACK_AND_RESYNCHRONIZED", decision);
        }
    }
}
