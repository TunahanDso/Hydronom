using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hydronom.Studio.Client.Workspace;

public enum StudioModuleTab
{
    OverviewOps = 0,
    VehicleStudio = 1,
    ScenarioMission = 2,
    SimulationReplay = 3,
    TelemetryDebug = 4,
    Viewport3D = 5,
    Settings = 6
}

public enum WorkspaceOpenStatus
{
    Opened = 0,
    OpenedReadOnly = 1,
    UpgradedFromLegacy = 2,
    RecoveredFromBackup = 3,
    FailedCorrupt = 4
}

public enum WorkspaceSaveStatus
{
    Saved = 0,
    RejectedReadOnly = 1,
    ConflictExternalModification = 2,
    FailedValidation = 3
}

/// <summary>
/// Versioned Hydronom Studio workspace manifest (<c>hydronom.workspace.json</c>) (HYD-F08-01 / HYD-U01).
/// </summary>
public sealed record StudioWorkspaceDocument
{
    public const int CurrentSchemaVersion = 1;
    public const string CurrentSchemaId = "hydronom.studio.workspace.v1";

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string SchemaId { get; init; } = CurrentSchemaId;
    public required string WorkspaceId { get; init; }
    public required string Name { get; init; }
    public long Revision { get; init; } = 1;
    public string GatewayOrigin { get; init; } = "http://127.0.0.1:5186";
    public string ActiveProfileId { get; init; } = "hydronom_usv_mavera_2026";
    public string? ActiveScenarioPath { get; init; }
    public StudioModuleTab SelectedTab { get; init; } = StudioModuleTab.OverviewOps;
    public DateTimeOffset LastModifiedUtc { get; init; } = DateTimeOffset.UtcNow;
    public string ContentDigestSha256 { get; init; } = string.Empty;

    public bool IsValid(out string error)
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            error = $"Unsupported SchemaVersion {SchemaVersion}; expected {CurrentSchemaVersion}.";
            return false;
        }

        if (!string.Equals(SchemaId, CurrentSchemaId, StringComparison.Ordinal))
        {
            error = $"Unsupported SchemaId '{SchemaId}'; expected '{CurrentSchemaId}'.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(WorkspaceId))
        {
            error = "WorkspaceId is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            error = "Workspace Name is required.";
            return false;
        }

        if (Revision < 1)
        {
            error = "Revision must be >= 1.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public StudioWorkspaceDocument WithComputedDigest()
    {
        string canonical = $"{SchemaVersion}|{SchemaId}|{WorkspaceId}|{Name}|{Revision}|{GatewayOrigin}|{ActiveProfileId}|{ActiveScenarioPath ?? string.Empty}|{(int)SelectedTab}";
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        return this with { ContentDigestSha256 = digest };
    }
}

public sealed record StudioWorkspaceOpenResult(
    WorkspaceOpenStatus Status,
    StudioWorkspaceDocument? Document,
    string FilePath,
    bool IsReadOnly,
    string Message);

public sealed record StudioWorkspaceSaveResult(
    WorkspaceSaveStatus Status,
    StudioWorkspaceDocument? SavedDocument,
    string Message);

/// <summary>
/// Crash-safe, transactional workspace persistence store supporting creation, version upgrade,
/// read-only opening, autosave snapshots, backup recovery, and optimistic-concurrency conflict
/// protection so a second editor NEVER silently overwrites another editor's saved changes (HYD-U01).
/// </summary>
public sealed class StudioWorkspaceStore
{
    public const string DefaultFileName = "hydronom.workspace.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public StudioWorkspaceDocument CreateNew(
        string workspaceDirectory,
        string workspaceName,
        string activeProfileId = "hydronom_usv_mavera_2026")
    {
        if (string.IsNullOrWhiteSpace(workspaceDirectory))
            throw new ArgumentException("workspaceDirectory is required.", nameof(workspaceDirectory));
        if (string.IsNullOrWhiteSpace(workspaceName))
            throw new ArgumentException("workspaceName is required.", nameof(workspaceName));

        Directory.CreateDirectory(workspaceDirectory);
        string filePath = Path.Combine(workspaceDirectory, DefaultFileName);

        var doc = new StudioWorkspaceDocument
        {
            WorkspaceId = $"ws-{Guid.NewGuid():N}",
            Name = workspaceName.Trim(),
            Revision = 1,
            ActiveProfileId = activeProfileId,
            LastModifiedUtc = DateTimeOffset.UtcNow
        }.WithComputedDigest();

        WriteAtomically(filePath, doc);
        return doc;
    }

    public StudioWorkspaceOpenResult Open(string workspaceFilePath, bool readOnly = false)
    {
        if (string.IsNullOrWhiteSpace(workspaceFilePath))
            throw new ArgumentException("workspaceFilePath is required.", nameof(workspaceFilePath));

        string backupPath = workspaceFilePath + ".bak";

        // Attempt primary file first; if corrupt/truncated (e.g., power loss mid-save), attempt .bak recovery.
        if (TryLoadAndUpgrade(workspaceFilePath, out var doc, out bool upgraded, out string loadErr))
        {
            var status = readOnly
                ? WorkspaceOpenStatus.OpenedReadOnly
                : (upgraded ? WorkspaceOpenStatus.UpgradedFromLegacy : WorkspaceOpenStatus.Opened);
            return new StudioWorkspaceOpenResult(status, doc, workspaceFilePath, readOnly,
                upgraded ? "Opened and upgraded legacy v0 workspace manifest to v1." : "Workspace opened.");
        }

        if (File.Exists(backupPath) && TryLoadAndUpgrade(backupPath, out var recovered, out _, out _))
        {
            if (!readOnly && recovered is not null)
            {
                WriteAtomically(workspaceFilePath, recovered);
            }

            return new StudioWorkspaceOpenResult(
                WorkspaceOpenStatus.RecoveredFromBackup,
                recovered,
                workspaceFilePath,
                readOnly,
                $"Primary workspace file was corrupt ({loadErr}); recovered last valid revision from backup.");
        }

        return new StudioWorkspaceOpenResult(
            WorkspaceOpenStatus.FailedCorrupt,
            null,
            workspaceFilePath,
            readOnly,
            $"Unable to open workspace: {loadErr}");
    }

    /// <summary>
    /// Atomically saves <paramref name="updatedDocument"/> only if the session is writable and the
    /// on-disk revision matches <paramref name="expectedDiskRevision"/> (preventing silent clobbering
    /// by a second concurrent editor).
    /// </summary>
    public StudioWorkspaceSaveResult SaveTransactional(
        string workspaceFilePath,
        StudioWorkspaceDocument updatedDocument,
        long expectedDiskRevision,
        bool isReadOnlySession,
        Action<string>? beforeCommitHookForTesting = null)
    {
        ArgumentNullException.ThrowIfNull(updatedDocument);

        if (isReadOnlySession)
        {
            return new StudioWorkspaceSaveResult(
                WorkspaceSaveStatus.RejectedReadOnly,
                null,
                "Workspace was opened read-only; save rejected.");
        }

        if (!updatedDocument.IsValid(out string validationError))
        {
            return new StudioWorkspaceSaveResult(
                WorkspaceSaveStatus.FailedValidation,
                null,
                validationError);
        }

        if (File.Exists(workspaceFilePath) &&
            TryLoadAndUpgrade(workspaceFilePath, out var currentDisk, out _, out _) &&
            currentDisk is not null &&
            currentDisk.Revision != expectedDiskRevision)
        {
            return new StudioWorkspaceSaveResult(
                WorkspaceSaveStatus.ConflictExternalModification,
                currentDisk,
                $"Concurrent modification detected: disk revision is {currentDisk.Revision}, expected {expectedDiskRevision}. Refusing to overwrite newer changes.");
        }

        var nextDoc = (updatedDocument with
        {
            Revision = expectedDiskRevision + 1,
            LastModifiedUtc = DateTimeOffset.UtcNow
        }).WithComputedDigest();

        WriteAtomically(workspaceFilePath, nextDoc, beforeCommitHookForTesting);
        return new StudioWorkspaceSaveResult(
            WorkspaceSaveStatus.Saved,
            nextDoc,
            $"Saved revision {nextDoc.Revision} atomically.");
    }

    public string WriteAutosaveSnapshot(string workspaceFilePath, StudioWorkspaceDocument draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        string autosavePath = workspaceFilePath + ".autosave.json";
        WriteAtomically(autosavePath, draft.WithComputedDigest());
        return autosavePath;
    }

    private static bool TryLoadAndUpgrade(
        string filePath,
        out StudioWorkspaceDocument? document,
        out bool upgraded,
        out string error)
    {
        document = null;
        upgraded = false;
        error = string.Empty;

        if (!File.Exists(filePath))
        {
            error = "File does not exist.";
            return false;
        }

        try
        {
            string raw = File.ReadAllText(filePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "File is empty.";
                return false;
            }

            using var jsonDoc = JsonDocument.Parse(raw);
            var root = jsonDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Root JSON element is not an object.";
                return false;
            }

            int version = root.TryGetProperty("schemaVersion", out var vProp) && vProp.TryGetInt32(out int parsedV)
                ? parsedV
                : 0;

            if (version == 0)
            {
                // Upgrade legacy v0 workspace manifest losslessly to v1.
                string name = root.TryGetProperty("name", out var n) && !string.IsNullOrWhiteSpace(n.GetString())
                    ? n.GetString()!.Trim()
                    : "Upgraded Hydronom Workspace";
                string profileId = root.TryGetProperty("activeProfileId", out var p) && !string.IsNullOrWhiteSpace(p.GetString())
                    ? p.GetString()!.Trim()
                    : "hydronom_usv_mavera_2026";
                document = new StudioWorkspaceDocument
                {
                    WorkspaceId = root.TryGetProperty("workspaceId", out var w) && !string.IsNullOrWhiteSpace(w.GetString())
                        ? w.GetString()!.Trim()
                        : $"ws-upgraded-{Guid.NewGuid():N}",
                    Name = name,
                    Revision = 1,
                    ActiveProfileId = profileId,
                    LastModifiedUtc = DateTimeOffset.UtcNow
                }.WithComputedDigest();
                upgraded = true;
                return true;
            }

            var parsed = JsonSerializer.Deserialize<StudioWorkspaceDocument>(raw, JsonOptions);
            string validErr = string.Empty;
            if (parsed is null || !parsed.IsValid(out validErr))
            {
                error = parsed is null ? "Deserialized null document." : validErr;
                return false;
            }

            document = parsed;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void WriteAtomically(
        string targetPath,
        StudioWorkspaceDocument doc,
        Action<string>? beforeCommitHookForTesting = null)
    {
        string dir = Path.GetDirectoryName(targetPath) ?? ".";
        Directory.CreateDirectory(dir);

        string tempPath = $"{targetPath}.tmp.{Guid.NewGuid():N}";
        string backupPath = targetPath + ".bak";
        string json = JsonSerializer.Serialize(doc, JsonOptions);

        using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            writer.Write(json);
            writer.Flush();
            fs.Flush(flushToDisk: true);
        }

        // Hook lets crash-resilience tests abort cleanly right before atomic commit while .tmp exists.
        beforeCommitHookForTesting?.Invoke(tempPath);

        if (File.Exists(targetPath))
        {
            File.Copy(targetPath, backupPath, overwrite: true);
        }

        File.Move(tempPath, targetPath, overwrite: true);
    }
}
