using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Hydronom.Core.Extensibility;

public sealed record HydronomPluginManifest(
    string PluginId,
    string SemVer,
    int TargetSdkApiMajor,
    string Author,
    bool RequestsSafetyBypass,
    string ExpectedPackageSha256);

public interface IHydronomPlugin
{
    HydronomPluginManifest Manifest { get; }
    string ExecuteVirtualSensorHook(double simulationTimeSeconds);
}

public enum PluginLoadStatus
{
    Loaded = 0,
    RejectedIncompatibleSdkVersion = 1,
    RejectedSafetyBypassAttempt = 2,
    RejectedTamperedPackageHash = 3,
    RejectedDuplicatePluginId = 4
}

public sealed record PluginLoadResult(
    PluginLoadStatus Status,
    string PluginId,
    string Reason);

/// <summary>
/// Versioned Hydronom Developer SDK plugin host enforcing SemVer API compatibility, SHA-256 package
/// integrity, and unconditional rejection of safety-bypass plugins (HYD-F14-01 / HYD-Q01 / HYD-Q04).
/// </summary>
public sealed class HydronomPluginHost
{
    public const int CurrentSdkApiMajor = 1;

    private readonly Dictionary<string, IHydronomPlugin> _loaded = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> LoadedPluginIds => _loaded.Keys.ToArray();

    public PluginLoadResult TryRegister(IHydronomPlugin plugin, byte[] packagePayloadBytes)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(packagePayloadBytes);

        var m = plugin.Manifest;

        if (m.RequestsSafetyBypass)
        {
            return new PluginLoadResult(PluginLoadStatus.RejectedSafetyBypassAttempt, m.PluginId,
                $"Plugin '{m.PluginId}' attempted to request safety-layer bypass; strictly rejected.");
        }

        if (m.TargetSdkApiMajor != CurrentSdkApiMajor)
        {
            return new PluginLoadResult(PluginLoadStatus.RejectedIncompatibleSdkVersion, m.PluginId,
                $"Plugin '{m.PluginId}' targets SDK API v{m.TargetSdkApiMajor}, host requires v{CurrentSdkApiMajor}.");
        }

        string actualHash = Convert.ToHexString(SHA256.HashData(packagePayloadBytes)).ToLowerInvariant();
        if (!string.Equals(actualHash, m.ExpectedPackageSha256?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return new PluginLoadResult(PluginLoadStatus.RejectedTamperedPackageHash, m.PluginId,
                $"Plugin '{m.PluginId}' package SHA-256 mismatch (expected '{m.ExpectedPackageSha256}', got '{actualHash}').");
        }

        if (!_loaded.TryAdd(m.PluginId, plugin))
        {
            return new PluginLoadResult(PluginLoadStatus.RejectedDuplicatePluginId, m.PluginId,
                $"Plugin '{m.PluginId}' is already registered.");
        }

        return new PluginLoadResult(PluginLoadStatus.Loaded, m.PluginId,
            $"Plugin '{m.PluginId}' v{m.SemVer} verified and loaded without Core modifications.");
    }
}

public sealed record DataQuotaDecision(
    bool LogAccepted,
    bool ControlLoopBlocked,
    string PolicyAction);

/// <summary>
/// Data lifecycle, quota protection, secret redaction, and deleted-dataset reproducibility guard (HYD-Q02).
/// </summary>
public sealed class DataLifecycleGovernor
{
    private static readonly Regex SecretPattern = new(
        @"(?i)(bearer\s+[a-z0-9\-._~+/]+=*|(?:api[_-]?key|secret|password|token)\s*[:=]\s*\S+)",
        RegexOptions.Compiled);

    private readonly long _diskQuotaBytes;
    private long _usedBytes;
    private readonly HashSet<string> _deletedDatasetIds = new(StringComparer.OrdinalIgnoreCase);

    public DataLifecycleGovernor(long diskQuotaBytes)
    {
        _diskQuotaBytes = Math.Max(1, diskQuotaBytes);
    }

    /// <summary>
    /// Enforces disk quota WITHOUT ever blocking or stalling the real-time autonomy control loop.
    /// </summary>
    public DataQuotaDecision TryReserveLogWrite(long bytesToWrite)
    {
        if (_usedBytes + bytesToWrite > _diskQuotaBytes)
        {
            return new DataQuotaDecision(
                LogAccepted: false,
                ControlLoopBlocked: false,
                PolicyAction: "Disk quota full: dropped telemetry log write gracefully while keeping autonomy control loop unblocked.");
        }

        _usedBytes += Math.Max(0, bytesToWrite);
        return new DataQuotaDecision(true, ControlLoopBlocked: false, "Log write within quota.");
    }

    public static string RedactDiagnosticExport(string rawDiagnosticText)
    {
        if (string.IsNullOrEmpty(rawDiagnosticText)) return string.Empty;
        return SecretPattern.Replace(rawDiagnosticText, "[REDACTED]");
    }

    public void MarkDatasetDeleted(string datasetId) => _deletedDatasetIds.Add(datasetId);

    public (bool Reproducible, string Status) CheckTrainingReproducibility(string datasetId) =>
        _deletedDatasetIds.Contains(datasetId)
            ? (false, "NotReproducibleDatasetDeleted")
            : (true, "Reproducible");
}
