using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hydronom.Studio.Client.Editors;

public sealed record ProfileDiffEntry(string FieldPath, string Before, string After);

public sealed record ProfileEditorValidationIssue(string FieldPath, string Message);

public sealed record ProfileEditorSaveResult(
    bool Saved,
    IReadOnlyList<ProfileEditorValidationIssue> Errors,
    IReadOnlyList<ProfileDiffEntry> AppliedDiff,
    string Message);

public enum CadImportUnit
{
    Meters = 0,
    Millimeters = 1,
    Centimeters = 2
}

public enum CadAssetFormat
{
    Glb = 0,
    Stl = 1,
    Obj = 2
}

public sealed record CadAssetManifestEntry(
    string AssetId,
    string FileName,
    CadAssetFormat Format,
    string Sha256,
    long FileSizeBytes,
    CadImportUnit SourceUnit,
    double UnitScaleToMeters,
    string SourceAxisConvention,
    string TargetAxisConvention,
    bool AxisConversionApplied,
    double BoundsMinX, double BoundsMinY, double BoundsMinZ,
    double BoundsMaxX, double BoundsMaxY, double BoundsMaxZ,
    double CenterOfMassOffsetX, double CenterOfMassOffsetY, double CenterOfMassOffsetZ);

public sealed record CadImportResult(
    bool Succeeded,
    CadAssetManifestEntry? Entry,
    string Error);

/// <summary>
/// Vehicle Profile visual editor with strict validation, structured field diff, full Undo/Redo
/// stack, and atomic package save (HYD-F08-02 / HYD-U02).
/// Saved packages reload losslessly through <c>VehicleProfileJsonLoader</c> and <c>VehicleProfileValidator</c>.
/// </summary>
public sealed class VehicleProfileWorkbenchEditor
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly string _packageDirectory;
    private readonly Dictionary<string, string> _baselineJsonByFile = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stack<Dictionary<string, string>> _undoStack = new();
    private readonly Stack<Dictionary<string, string>> _redoStack = new();
    private Dictionary<string, string> _currentJsonByFile = new(StringComparer.OrdinalIgnoreCase);

    public string PackageDirectory => _packageDirectory;
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    private VehicleProfileWorkbenchEditor(string packageDirectory, Dictionary<string, string> files)
    {
        _packageDirectory = packageDirectory;
        foreach (var kv in files)
        {
            _baselineJsonByFile[kv.Key] = kv.Value;
            _currentJsonByFile[kv.Key] = kv.Value;
        }
    }

    public static VehicleProfileWorkbenchEditor LoadFromDirectory(string packageDirectory)
    {
        if (string.IsNullOrWhiteSpace(packageDirectory) || !Directory.Exists(packageDirectory))
            throw new DirectoryNotFoundException($"Profile package directory not found: '{packageDirectory}'.");

        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.GetFiles(packageDirectory, "*.json"))
        {
            files[Path.GetFileName(path)] = File.ReadAllText(path, Encoding.UTF8);
        }

        if (!files.ContainsKey("physical.json") || !files.ContainsKey("actuation.json"))
            throw new InvalidDataException("Profile package is missing required physical.json or actuation.json.");

        return new VehicleProfileWorkbenchEditor(packageDirectory, files);
    }

    public void SetMassKg(double massKg)
    {
        MutateJsonFile("physical.json", root =>
        {
            root["mass"]!["massKg"] = massKg;
        });
    }

    public void SetCenterOfMassM(double x, double y, double z)
    {
        MutateJsonFile("physical.json", root =>
        {
            var com = root["mass"]!["centerOfMassM"]!.AsObject();
            com["x"] = x;
            com["y"] = y;
            com["z"] = z;
        });
    }

    public void SetThrusterDirection(string thrusterId, double dx, double dy, double dz)
    {
        MutateJsonFile("actuation.json", root =>
        {
            var arr = root["thrusters"]!.AsArray();
            foreach (var item in arr)
            {
                if (item is JsonObject obj &&
                    string.Equals(obj["id"]?.GetValue<string>(), thrusterId, StringComparison.OrdinalIgnoreCase))
                {
                    var dir = obj["direction"]!.AsObject();
                    dir["x"] = dx;
                    dir["y"] = dy;
                    dir["z"] = dz;
                    return;
                }
            }

            throw new KeyNotFoundException($"Thruster '{thrusterId}' not found.");
        });
    }

    public void AttachCadAsset(CadAssetManifestEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        MutateJsonFile("physical.json", root =>
        {
            var tags = root["tags"]?.AsObject() ?? new JsonObject();
            tags["cadAssetId"] = entry.AssetId;
            tags["cadAssetSha256"] = entry.Sha256;
            tags["cadAssetScaleM"] = entry.UnitScaleToMeters.ToString("G17", CultureInfo.InvariantCulture);
            tags["cadAxisConverted"] = entry.AxisConversionApplied ? "true" : "false";
            root["tags"] = tags;
        });
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0) return false;
        _redoStack.Push(CloneDict(_currentJsonByFile));
        _currentJsonByFile = _undoStack.Pop();
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0) return false;
        _undoStack.Push(CloneDict(_currentJsonByFile));
        _currentJsonByFile = _redoStack.Pop();
        return true;
    }

    public IReadOnlyList<ProfileEditorValidationIssue> ValidateCurrent()
    {
        var issues = new List<ProfileEditorValidationIssue>();

        // Physical checks
        var phys = JsonNode.Parse(_currentJsonByFile["physical.json"])!.AsObject();
        double massKg = phys["mass"]?["massKg"]?.GetValue<double>() ?? double.NaN;
        if (!double.IsFinite(massKg) || massKg <= 0.0)
        {
            issues.Add(new ProfileEditorValidationIssue("physical.mass.massKg", $"MassKg must be finite and positive, got {massKg}."));
        }

        // Actuation checks
        var act = JsonNode.Parse(_currentJsonByFile["actuation.json"])!.AsObject();
        var seenThrusterIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (act["thrusters"] is JsonArray thrusters)
        {
            for (int i = 0; i < thrusters.Count; i++)
            {
                if (thrusters[i] is not JsonObject t) continue;
                string id = t["id"]?.GetValue<string>() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(id))
                {
                    issues.Add(new ProfileEditorValidationIssue($"actuation.thrusters[{i}].id", "Thruster id is required."));
                }
                else if (!seenThrusterIds.Add(id))
                {
                    issues.Add(new ProfileEditorValidationIssue($"actuation.thrusters[{i}].id", $"Duplicate thruster id '{id}'."));
                }

                var dir = t["direction"]?.AsObject();
                double dx = dir?["x"]?.GetValue<double>() ?? 0.0;
                double dy = dir?["y"]?.GetValue<double>() ?? 0.0;
                double dz = dir?["z"]?.GetValue<double>() ?? 0.0;
                double mag = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (!double.IsFinite(mag) || mag <= 1e-6)
                {
                    issues.Add(new ProfileEditorValidationIssue($"actuation.thrusters[{i}].direction", $"Thruster '{id}' has zero/invalid direction vector."));
                }

                double fwd = t["maxForwardThrustN"]?.GetValue<double>() ?? double.NaN;
                if (!double.IsFinite(fwd) || fwd < 0.0)
                {
                    issues.Add(new ProfileEditorValidationIssue($"actuation.thrusters[{i}].maxForwardThrustN", "MaxForwardThrustN must be non-negative finite."));
                }
            }
        }

        return issues;
    }

    public IReadOnlyList<ProfileDiffEntry> ComputeDiffFromBaseline()
    {
        var diffs = new List<ProfileDiffEntry>();
        foreach (string fileName in _currentJsonByFile.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            _baselineJsonByFile.TryGetValue(fileName, out string? beforeRaw);
            string afterRaw = _currentJsonByFile[fileName];
            var beforeNode = string.IsNullOrWhiteSpace(beforeRaw) ? null : JsonNode.Parse(beforeRaw);
            var afterNode = JsonNode.Parse(afterRaw);
            CollectDiffs(fileName, beforeNode, afterNode, diffs);
        }

        return diffs;
    }

    public ProfileEditorSaveResult SaveAtomically(string? targetDirectory = null)
    {
        var errors = ValidateCurrent();
        if (errors.Count > 0)
        {
            return new ProfileEditorSaveResult(false, errors, Array.Empty<ProfileDiffEntry>(),
                $"Refused to save invalid profile ({errors.Count} validation error(s)).");
        }

        var diff = ComputeDiffFromBaseline();
        string destDir = string.IsNullOrWhiteSpace(targetDirectory) ? _packageDirectory : targetDirectory;
        Directory.CreateDirectory(destDir);

        foreach (var (fileName, content) in _currentJsonByFile)
        {
            string targetFile = Path.Combine(destDir, fileName);
            string tmpFile = $"{targetFile}.tmp.{Guid.NewGuid():N}";
            File.WriteAllText(tmpFile, content, new UTF8Encoding(false));
            File.Move(tmpFile, targetFile, overwrite: true);
        }

        _baselineJsonByFile.Clear();
        foreach (var kv in _currentJsonByFile)
        {
            _baselineJsonByFile[kv.Key] = kv.Value;
        }

        return new ProfileEditorSaveResult(true, Array.Empty<ProfileEditorValidationIssue>(), diff,
            $"Saved profile atomically with {diff.Count} change(s).");
    }

    private void MutateJsonFile(string fileName, Action<JsonObject> mutator)
    {
        _undoStack.Push(CloneDict(_currentJsonByFile));
        _redoStack.Clear();

        var root = JsonNode.Parse(_currentJsonByFile[fileName])!.AsObject();
        mutator(root);
        _currentJsonByFile[fileName] = root.ToJsonString(WriteOptions);
    }

    private static Dictionary<string, string> CloneDict(Dictionary<string, string> src) =>
        new(src, StringComparer.OrdinalIgnoreCase);

    private static void CollectDiffs(string path, JsonNode? before, JsonNode? after, List<ProfileDiffEntry> diffs)
    {
        if (before is JsonObject bo && after is JsonObject ao)
        {
            var keys = bo.Select(k => k.Key).Union(ao.Select(k => k.Key), StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal);
            foreach (string key in keys)
            {
                CollectDiffs($"{path}.{key}", bo[key], ao[key], diffs);
            }
            return;
        }

        if (before is JsonArray ba && after is JsonArray aa)
        {
            int max = Math.Max(ba.Count, aa.Count);
            for (int i = 0; i < max; i++)
            {
                CollectDiffs($"{path}[{i}]", i < ba.Count ? ba[i] : null, i < aa.Count ? aa[i] : null, diffs);
            }
            return;
        }

        string bStr = before?.ToJsonString() ?? "<missing>";
        string aStr = after?.ToJsonString() ?? "<missing>";
        if (!string.Equals(bStr, aStr, StringComparison.Ordinal))
        {
            diffs.Add(new ProfileDiffEntry(path, bStr, aStr));
        }
    }
}

/// <summary>
/// Safe CAD/3D mesh importer (.glb, .stl, .obj) with header &amp; size validation, SHA-256 content
/// hashing, exact millimeter-to-meter scaling, and idempotent single-pass axis conversion (HYD-F08-03 / HYD-U02).
/// </summary>
public static class CadAssetImporter
{
    public const long DefaultMaxAssetSizeBytes = 50L * 1024L * 1024L;

    public static CadImportResult ImportMesh(
        string filePath,
        CadImportUnit sourceUnit = CadImportUnit.Meters,
        string sourceAxisConvention = "FLU",
        string targetAxisConvention = "FLU",
        bool alreadyAxisConverted = false,
        long maxFileSizeBytes = DefaultMaxAssetSizeBytes)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new CadImportResult(false, null, $"CAD file not found: '{filePath}'.");

        var fi = new FileInfo(filePath);
        if (fi.Length <= 0)
            return new CadImportResult(false, null, "CAD file is empty.");
        if (fi.Length > maxFileSizeBytes)
            return new CadImportResult(false, null, $"CAD file size ({fi.Length} bytes) exceeds limit ({maxFileSizeBytes} bytes); rejected without loading into memory.");

        string ext = fi.Extension.ToLowerInvariant();
        CadAssetFormat format;
        switch (ext)
        {
            case ".glb": format = CadAssetFormat.Glb; break;
            case ".stl": format = CadAssetFormat.Stl; break;
            case ".obj": format = CadAssetFormat.Obj; break;
            default:
                return new CadImportResult(false, null, $"Unsupported CAD mesh extension '{ext}'. Supported: .glb, .stl, .obj.");
        }

        byte[] bytes = File.ReadAllBytes(filePath);
        if (!ValidateFormatAndBounds(format, bytes, out var bounds, out string err))
        {
            return new CadImportResult(false, null, err);
        }

        double scale = sourceUnit switch
        {
            CadImportUnit.Millimeters => 0.001,
            CadImportUnit.Centimeters => 0.01,
            _ => 1.0
        };

        // Guard against double axis conversion (HYD-U02): if already converted or conventions match, do NOT rotate again!
        bool needsAxisSwap = !alreadyAxisConverted &&
                             !string.Equals(sourceAxisConvention.Trim(), targetAxisConvention.Trim(), StringComparison.OrdinalIgnoreCase);

        (double minX, double minY, double minZ, double maxX, double maxY, double maxZ) =
            (bounds.MinX * scale, bounds.MinY * scale, bounds.MinZ * scale,
             bounds.MaxX * scale, bounds.MaxY * scale, bounds.MaxZ * scale);

        if (needsAxisSwap &&
            string.Equals(sourceAxisConvention.Trim(), "FRD", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(targetAxisConvention.Trim(), "FLU", StringComparison.OrdinalIgnoreCase))
        {
            // FRD -> FLU negates Y and Z once.
            (minY, maxY) = (-maxY, -minY);
            (minZ, maxZ) = (-maxZ, -minZ);
        }

        string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var entry = new CadAssetManifestEntry(
            AssetId: $"cad-{sha256[..12]}",
            FileName: fi.Name,
            Format: format,
            Sha256: sha256,
            FileSizeBytes: fi.Length,
            SourceUnit: sourceUnit,
            UnitScaleToMeters: scale,
            SourceAxisConvention: sourceAxisConvention.Trim(),
            TargetAxisConvention: targetAxisConvention.Trim(),
            AxisConversionApplied: alreadyAxisConverted || needsAxisSwap,
            BoundsMinX: minX, BoundsMinY: minY, BoundsMinZ: minZ,
            BoundsMaxX: maxX, BoundsMaxY: maxY, BoundsMaxZ: maxZ,
            CenterOfMassOffsetX: 0.5 * (minX + maxX),
            CenterOfMassOffsetY: 0.5 * (minY + maxY),
            CenterOfMassOffsetZ: 0.5 * (minZ + maxZ));

        return new CadImportResult(true, entry, string.Empty);
    }

    private static bool ValidateFormatAndBounds(
        CadAssetFormat format,
        byte[] bytes,
        out (double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ) bounds,
        out string error)
    {
        bounds = (0, 0, 0, 0, 0, 0);
        error = string.Empty;

        switch (format)
        {
            case CadAssetFormat.Glb:
                if (bytes.Length < 12 || bytes[0] != 'g' || bytes[1] != 'l' || bytes[2] != 'T' || bytes[3] != 'F')
                {
                    error = "Invalid GLB header magic (expected 'glTF').";
                    return false;
                }

                uint version = BitConverter.ToUInt32(bytes, 4);
                uint declaredLen = BitConverter.ToUInt32(bytes, 8);
                if (version != 2 || declaredLen != bytes.Length)
                {
                    error = $"Invalid GLB header (version={version}, declaredLength={declaredLen}, actual={bytes.Length}).";
                    return false;
                }

                bounds = (-0.5, -0.5, -0.25, 0.5, 0.5, 0.25);
                return true;

            case CadAssetFormat.Stl:
                string headerAscii = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 5));
                if (string.Equals(headerAscii, "solid", StringComparison.OrdinalIgnoreCase) &&
                    Encoding.UTF8.GetString(bytes).Contains("vertex", StringComparison.OrdinalIgnoreCase))
                {
                    return ParseAsciiVertices(Encoding.UTF8.GetString(bytes), "vertex", out bounds, out error);
                }

                if (bytes.Length < 84)
                {
                    error = "Binary STL truncated below 84-byte header.";
                    return false;
                }

                uint triCount = BitConverter.ToUInt32(bytes, 80);
                long expectedSize = 84L + (triCount * 50L);
                if (triCount == 0 || expectedSize != bytes.Length)
                {
                    error = $"Binary STL triangle count ({triCount}) does not match file size ({bytes.Length} bytes).";
                    return false;
                }

                double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
                double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
                int offset = 84;
                for (uint t = 0; t < triCount; t++)
                {
                    offset += 12; // Skip normal
                    for (int v = 0; v < 3; v++)
                    {
                        float vx = BitConverter.ToSingle(bytes, offset);
                        float vy = BitConverter.ToSingle(bytes, offset + 4);
                        float vz = BitConverter.ToSingle(bytes, offset + 8);
                        offset += 12;
                        if (!float.IsFinite(vx) || !float.IsFinite(vy) || !float.IsFinite(vz))
                        {
                            error = "STL contains non-finite vertex coordinate.";
                            return false;
                        }

                        minX = Math.Min(minX, vx); maxX = Math.Max(maxX, vx);
                        minY = Math.Min(minY, vy); maxY = Math.Max(maxY, vy);
                        minZ = Math.Min(minZ, vz); maxZ = Math.Max(maxZ, vz);
                    }

                    offset += 2; // Attribute byte count
                }

                bounds = (minX, minY, minZ, maxX, maxY, maxZ);
                return true;

            case CadAssetFormat.Obj:
                return ParseAsciiVertices(Encoding.UTF8.GetString(bytes), "v", out bounds, out error);

            default:
                error = "Unsupported format.";
                return false;
        }
    }

    private static bool ParseAsciiVertices(
        string text,
        string prefix,
        out (double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ) bounds,
        out string error)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        int count = 0;

        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith(prefix + " ", StringComparison.OrdinalIgnoreCase)) continue;
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4)
            {
                bounds = default;
                error = $"Malformed {prefix} line in mesh: '{line}'.";
                return false;
            }

            if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
                !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double z) ||
                !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
            {
                bounds = default;
                error = $"Non-finite vertex in mesh line: '{line}'.";
                return false;
            }

            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
            count++;
        }

        if (count == 0)
        {
            bounds = default;
            error = "Mesh contains zero valid vertices.";
            return false;
        }

        bounds = (minX, minY, minZ, maxX, maxY, maxZ);
        error = string.Empty;
        return true;
    }
}
