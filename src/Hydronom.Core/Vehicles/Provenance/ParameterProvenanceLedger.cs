using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hydronom.Core.Vehicles.Provenance;

public enum ParameterSourceKind
{
    Cad = 0,
    Experiment = 1,
    Manufacturer = 2,
    Assumption = 3,
    OnlineEstimate = 4
}

/// <summary>
/// Field-level provenance record for a single physical, actuation, or sensor parameter (HYD-P07).
/// </summary>
public sealed record ParameterProvenanceEntry(
    string ParameterPath,
    double NominalValue,
    double MinValidValue,
    double MaxValidValue,
    string Unit,
    ParameterSourceKind SourceKind,
    string MeasurementCondition,
    string Revision,
    string Owner,
    DateTime RecordedUtc,
    string? CalibrationDatasetId = null)
{
    /// <summary>
    /// Only CAD, controlled experiment, or manufacturer-certified parameters may support field-validation claims.
    /// Assumed or unapproved online-estimated coefficients NEVER count as field validation.
    /// </summary>
    public bool CountsAsFieldValidated =>
        SourceKind is ParameterSourceKind.Cad or ParameterSourceKind.Experiment or ParameterSourceKind.Manufacturer;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ParameterPath))
            throw new ArgumentException("ParameterPath is required.", nameof(ParameterPath));
        if (!double.IsFinite(NominalValue) || !double.IsFinite(MinValidValue) || !double.IsFinite(MaxValidValue))
            throw new ArgumentOutOfRangeException(nameof(NominalValue), $"Parameter '{ParameterPath}' values must be finite.");
        if (MinValidValue > MaxValidValue)
            throw new ArgumentOutOfRangeException(nameof(MinValidValue), $"Parameter '{ParameterPath}' MinValidValue > MaxValidValue.");
        if (NominalValue < MinValidValue || NominalValue > MaxValidValue)
            throw new ArgumentOutOfRangeException(nameof(NominalValue), $"Parameter '{ParameterPath}' NominalValue ({NominalValue}) is outside [{MinValidValue}, {MaxValidValue}].");
        if (string.IsNullOrWhiteSpace(Unit))
            throw new ArgumentException($"Parameter '{ParameterPath}' Unit is required.", nameof(Unit));
        if (string.IsNullOrWhiteSpace(MeasurementCondition))
            throw new ArgumentException($"Parameter '{ParameterPath}' MeasurementCondition is required.", nameof(MeasurementCondition));
        if (string.IsNullOrWhiteSpace(Revision))
            throw new ArgumentException($"Parameter '{ParameterPath}' Revision is required.", nameof(Revision));
        if (string.IsNullOrWhiteSpace(Owner))
            throw new ArgumentException($"Parameter '{ParameterPath}' Owner is required.", nameof(Owner));
        if (RecordedUtc == default || RecordedUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException($"Parameter '{ParameterPath}' RecordedUtc must be valid UTC.", nameof(RecordedUtc));
    }
}

public sealed record ParameterFieldReadinessDecision(
    bool IsFieldValidated,
    IReadOnlyList<string> UnverifiedCriticalPaths,
    IReadOnlyList<string> MissingCriticalPaths,
    string Summary);

public sealed record AcceptanceSetIsolationReport(
    bool IsIsolated,
    IReadOnlyList<string> ContaminatedRunIds,
    string Summary);

/// <summary>
/// Immutable, SHA-256 sealed parameter identity and provenance ledger (HYD-P07).
/// Provides field-level traceability from simulation/acceptance outputs back to parameter sources,
/// enforces calibration-vs-acceptance dataset separation, and blocks assumed coefficients from
/// being misclassified as field-validated.
/// </summary>
public sealed class ParameterProvenanceLedger
{
    private readonly SortedDictionary<string, ParameterProvenanceEntry> _entries;
    private readonly SortedSet<string> _calibrationRunIds;

    private ParameterProvenanceLedger(
        string profileId,
        string vehicleId,
        string profileRevision,
        SortedDictionary<string, ParameterProvenanceEntry> entries,
        SortedSet<string> calibrationRunIds)
    {
        ProfileId = profileId;
        VehicleId = vehicleId;
        ProfileRevision = profileRevision;
        _entries = entries;
        _calibrationRunIds = calibrationRunIds;
        LedgerDigestSha256 = ComputeDigest();
    }

    public string ProfileId { get; }
    public string VehicleId { get; }
    public string ProfileRevision { get; }
    public string LedgerDigestSha256 { get; }
    public IReadOnlyList<ParameterProvenanceEntry> Entries => _entries.Values.ToArray();
    public IReadOnlyCollection<string> CalibrationRunIds => _calibrationRunIds;

    public static ParameterProvenanceLedger Create(
        string profileId,
        string vehicleId,
        string profileRevision,
        IEnumerable<ParameterProvenanceEntry> entries,
        IEnumerable<string>? calibrationRunIds = null)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            throw new ArgumentException("profileId is required.", nameof(profileId));
        if (string.IsNullOrWhiteSpace(vehicleId))
            throw new ArgumentException("vehicleId is required.", nameof(vehicleId));
        if (string.IsNullOrWhiteSpace(profileRevision))
            throw new ArgumentException("profileRevision is required.", nameof(profileRevision));
        ArgumentNullException.ThrowIfNull(entries);

        var map = new SortedDictionary<string, ParameterProvenanceEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            ArgumentNullException.ThrowIfNull(entry);
            entry.Validate();
            string key = entry.ParameterPath.Trim();
            if (!map.TryAdd(key, entry with { ParameterPath = key }))
                throw new InvalidOperationException($"Duplicate parameter path '{key}' in provenance ledger for '{profileId}'.");
        }

        if (map.Count == 0)
            throw new ArgumentException("Provenance ledger must contain at least one parameter entry.", nameof(entries));

        var calRuns = new SortedSet<string>(StringComparer.Ordinal);
        if (calibrationRunIds is not null)
        {
            foreach (var r in calibrationRunIds)
            {
                if (!string.IsNullOrWhiteSpace(r))
                    calRuns.Add(r.Trim());
            }
        }

        return new ParameterProvenanceLedger(profileId.Trim(), vehicleId.Trim(), profileRevision.Trim(), map, calRuns);
    }

    public ParameterProvenanceEntry TraceParameter(string parameterPath)
    {
        if (string.IsNullOrWhiteSpace(parameterPath))
            throw new ArgumentException("parameterPath is required.", nameof(parameterPath));

        if (!_entries.TryGetValue(parameterPath.Trim(), out var entry))
            throw new KeyNotFoundException($"Parameter '{parameterPath}' is not registered in provenance ledger '{ProfileId}'.");

        return entry;
    }

    public bool TryTraceParameter(string parameterPath, out ParameterProvenanceEntry? entry)
    {
        if (string.IsNullOrWhiteSpace(parameterPath))
        {
            entry = null;
            return false;
        }
        return _entries.TryGetValue(parameterPath.Trim(), out entry);
    }

    /// <summary>
    /// Verifies that every critical parameter has a certified field-grade provenance source
    /// (CAD, Experiment, or Manufacturer). Assumed or OnlineEstimate coefficients fail closed.
    /// </summary>
    public ParameterFieldReadinessDecision EvaluateFieldReadiness(IEnumerable<string> criticalParameterPaths)
    {
        ArgumentNullException.ThrowIfNull(criticalParameterPaths);
        var required = criticalParameterPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (required.Length == 0)
            throw new ArgumentException("At least one critical parameter path is required.", nameof(criticalParameterPaths));

        var missing = new List<string>();
        var unverified = new List<string>();

        foreach (var path in required)
        {
            if (!_entries.TryGetValue(path, out var entry))
            {
                missing.Add(path);
                continue;
            }

            if (!entry.CountsAsFieldValidated)
                unverified.Add($"{path}({entry.SourceKind})");
        }

        bool ok = missing.Count == 0 && unverified.Count == 0;
        string summary = ok
            ? $"FIELD_VALIDATED({required.Length}/{required.Length} critical parameters certified)"
            : $"NOT_FIELD_VALIDATED: missing=[{string.Join(",", missing)}] unverified=[{string.Join(",", unverified)}]";

        return new ParameterFieldReadinessDecision(ok, unverified, missing, summary);
    }

    /// <summary>
    /// Verifies zero overlap between calibration run IDs used to identify parameters and the acceptance run IDs.
    /// </summary>
    public AcceptanceSetIsolationReport VerifyAcceptanceSetIsolation(IEnumerable<string> acceptanceRunIds)
    {
        ArgumentNullException.ThrowIfNull(acceptanceRunIds);
        var contaminated = acceptanceRunIds
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .Where(r => _calibrationRunIds.Contains(r))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToArray();

        bool isolated = contaminated.Length == 0;
        string summary = isolated
            ? $"ISOLATED: 0 overlaps against {_calibrationRunIds.Count} calibration runs."
            : $"CONTAMINATED_ACCEPTANCE_SET: {string.Join(", ", contaminated)}";

        return new AcceptanceSetIsolationReport(isolated, contaminated, summary);
    }

    /// <summary>
    /// Returns a new ledger with an updated parameter ONLY after explicit human review/approval
    /// (prevents silent unapproved online model mutation).
    /// </summary>
    public ParameterProvenanceLedger WithApprovedRevision(
        string newProfileRevision,
        ParameterProvenanceEntry updatedEntry,
        string approverId,
        IEnumerable<string>? additionalCalibrationRunIds = null)
    {
        if (string.IsNullOrWhiteSpace(newProfileRevision))
            throw new ArgumentException("newProfileRevision is required.", nameof(newProfileRevision));
        if (string.IsNullOrWhiteSpace(approverId))
            throw new ArgumentException("Explicit approverId is required for parameter promotion.", nameof(approverId));
        ArgumentNullException.ThrowIfNull(updatedEntry);
        updatedEntry.Validate();

        var nextEntries = new SortedDictionary<string, ParameterProvenanceEntry>(_entries, StringComparer.Ordinal)
        {
            [updatedEntry.ParameterPath.Trim()] = updatedEntry with { ParameterPath = updatedEntry.ParameterPath.Trim() }
        };
        var nextCal = new SortedSet<string>(_calibrationRunIds, StringComparer.Ordinal);
        if (additionalCalibrationRunIds is not null)
        {
            foreach (var r in additionalCalibrationRunIds)
                if (!string.IsNullOrWhiteSpace(r)) nextCal.Add(r.Trim());
        }

        return new ParameterProvenanceLedger(ProfileId, VehicleId, newProfileRevision.Trim(), nextEntries, nextCal);
    }

    public string ExportMarkdownLedger()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Parameter Provenance Ledger — `{ProfileId}` (`{VehicleId}` rev `{ProfileRevision}`)");
        sb.AppendLine($"- **SHA-256 Ledger Digest:** `{LedgerDigestSha256}`");
        sb.AppendLine($"- **Calibration Runs:** `{(_calibrationRunIds.Count == 0 ? "none" : string.Join(", ", _calibrationRunIds))}`");
        sb.AppendLine();
        sb.AppendLine("| Parameter | Nominal | Range | Unit | Source | Field Validated | Condition | Rev | Owner |");
        sb.AppendLine("|---|---:|---|---|---|:---:|---|---|---|");
        foreach (var e in _entries.Values)
        {
            sb.AppendLine(
                $"| `{e.ParameterPath}` | {e.NominalValue.ToString("G6", CultureInfo.InvariantCulture)} | " +
                $"[{e.MinValidValue.ToString("G6", CultureInfo.InvariantCulture)}, {e.MaxValidValue.ToString("G6", CultureInfo.InvariantCulture)}] | " +
                $"{e.Unit} | {e.SourceKind} | {e.CountsAsFieldValidated} | {e.MeasurementCondition} | {e.Revision} | {e.Owner} |");
        }
        return sb.ToString();
    }

    private string ComputeDigest()
    {
        var payload = new
        {
            profileId = ProfileId,
            vehicleId = VehicleId,
            profileRevision = ProfileRevision,
            calibrationRunIds = _calibrationRunIds.ToArray(),
            entries = _entries.Values.ToArray()
        };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() }
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }
}
