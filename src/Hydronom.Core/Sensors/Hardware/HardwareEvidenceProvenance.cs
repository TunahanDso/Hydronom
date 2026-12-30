using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hydronom.Core.Sensors.Common.Models;

namespace Hydronom.Core.Sensors.Hardware;

/// <summary>
/// P10.2-02: Explicit 7-level provenance taxonomy separating synthetic test fixtures from real
/// recorded physical captures and live hardware sessions.
/// Synthetic records can NEVER constitute physical device verification evidence.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HardwareEvidenceSource
{
    SyntheticFixture = 0,
    SyntheticFileReplay = 1,
    RecordedPhysicalCapture = 2,
    VirtualTransport = 3,
    PhysicalSensor = 4,
    HardwareInTheLoop = 5,
    FieldMeasurement = 6
}

public static class HardwareEvidenceSourceGuards
{
    public static bool IsSynthetic(HardwareEvidenceSource source) =>
        source is HardwareEvidenceSource.SyntheticFixture or HardwareEvidenceSource.SyntheticFileReplay;

    public static bool CountsAsPhysicalDeviceEvidence(HardwareEvidenceSource source) =>
        source is HardwareEvidenceSource.PhysicalSensor
            or HardwareEvidenceSource.HardwareInTheLoop
            or HardwareEvidenceSource.FieldMeasurement;

    public static bool CountsAsRealRecordedHardwareData(HardwareEvidenceSource source) =>
        source == HardwareEvidenceSource.RecordedPhysicalCapture || CountsAsPhysicalDeviceEvidence(source);

    public static HardwareDataProvenance ToLegacyProvenance(HardwareEvidenceSource source) => source switch
    {
        HardwareEvidenceSource.SyntheticFixture => HardwareDataProvenance.Simulation,
        HardwareEvidenceSource.SyntheticFileReplay => HardwareDataProvenance.Replay,
        HardwareEvidenceSource.RecordedPhysicalCapture => HardwareDataProvenance.Replay,
        HardwareEvidenceSource.VirtualTransport => HardwareDataProvenance.Replay,
        HardwareEvidenceSource.PhysicalSensor => HardwareDataProvenance.Physical,
        HardwareEvidenceSource.HardwareInTheLoop => HardwareDataProvenance.Physical,
        HardwareEvidenceSource.FieldMeasurement => HardwareDataProvenance.Physical,
        _ => HardwareDataProvenance.Simulation
    };

    public static void ThrowIfSyntheticClaimsPhysical(
        HardwareEvidenceSource actualSource,
        HardwareVerificationLevel claimedLevel)
    {
        if (!CountsAsPhysicalDeviceEvidence(actualSource) &&
            claimedLevel >= HardwareVerificationLevel.L4_PhysicalSensorBench)
        {
            throw new InvalidOperationException(
                $"PROVENANCE_VIOLATION: Evidence source '{actualSource}' cannot claim physical verification level '{claimedLevel}'.");
        }
    }
}

/// <summary>
/// P10.2-02: Self-verifying manifest accompanying a user-provided real physical sensor capture file
/// (or explicitly tagged synthetic file replay) so future field/bench captures can be replayed directly
/// through Hydronom's production drivers without confusing synthetic fixtures with physical recordings.
/// </summary>
public sealed record RecordedCaptureManifestV1(
    int SchemaVersion,
    string CaptureId,
    HardwareEvidenceSource EvidenceSource,
    string ProtocolId,
    string CaptureFileName,
    string FileSha256,
    long FileSizeBytes,
    string DeviceManufacturer,
    string DeviceModel,
    string DeviceSerialNumber,
    string SensorKind,
    int NominalBaudRate,
    DateTimeOffset CapturedUtc,
    string CapturedByOperatorId,
    string Notes)
{
    public const int CurrentSchemaVersion = 1;

    public bool IsValid(out string reason)
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            reason = "UNSUPPORTED_CAPTURE_MANIFEST_VERSION";
            return false;
        }
        if (string.IsNullOrWhiteSpace(CaptureId) || string.IsNullOrWhiteSpace(ProtocolId) || string.IsNullOrWhiteSpace(CaptureFileName))
        {
            reason = "MISSING_REQUIRED_MANIFEST_FIELDS";
            return false;
        }
        if (EvidenceSource is not (HardwareEvidenceSource.RecordedPhysicalCapture or HardwareEvidenceSource.SyntheticFileReplay))
        {
            reason = $"INVALID_FILE_CAPTURE_EVIDENCE_SOURCE:{EvidenceSource}";
            return false;
        }
        if (string.IsNullOrWhiteSpace(FileSha256) || FileSha256.Length != 64)
        {
            reason = "INVALID_FILE_SHA256";
            return false;
        }
        if (FileSizeBytes <= 0 || NominalBaudRate <= 0)
        {
            reason = "INVALID_SIZE_OR_BAUD";
            return false;
        }
        if (EvidenceSource == HardwareEvidenceSource.RecordedPhysicalCapture &&
            (string.IsNullOrWhiteSpace(CapturedByOperatorId) || string.IsNullOrWhiteSpace(DeviceModel)))
        {
            reason = "PHYSICAL_CAPTURE_REQUIRES_OPERATOR_AND_DEVICE_MODEL";
            return false;
        }

        reason = string.Empty;
        return true;
    }
}

public sealed record ImportedCaptureSession(
    RecordedCaptureManifestV1 Manifest,
    string ResolvedCapturePath,
    HardwareDeviceIdentity DeviceIdentity)
{
    public RecordedFileByteStreamTransport OpenReplayTransport(int chunkSize = 256) =>
        new(ResolvedCapturePath, chunkSize, Manifest.NominalBaudRate);
}

/// <summary>
/// Imports and verifies user-supplied recorded sensor captures (NMEA 0183, UBX, WitMotion, BNO085, TFmini-S, etc.)
/// enforcing SHA-256 integrity and strict separation between <see cref="HardwareEvidenceSource.SyntheticFileReplay"/>
/// and <see cref="HardwareEvidenceSource.RecordedPhysicalCapture"/>.
/// </summary>
public static class RecordedCaptureImporter
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string ComputeFileSha256(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static RecordedCaptureManifestV1 CreateManifestForFile(
        string captureFilePath,
        string captureId,
        HardwareEvidenceSource evidenceSource,
        string protocolId,
        string sensorKind,
        string deviceManufacturer,
        string deviceModel,
        string deviceSerialNumber,
        int nominalBaudRate,
        DateTimeOffset capturedUtc,
        string capturedByOperatorId,
        string notes = "")
    {
        if (!File.Exists(captureFilePath))
            throw new FileNotFoundException("Capture file not found.", captureFilePath);

        var fi = new FileInfo(captureFilePath);
        var manifest = new RecordedCaptureManifestV1(
            SchemaVersion: RecordedCaptureManifestV1.CurrentSchemaVersion,
            CaptureId: captureId,
            EvidenceSource: evidenceSource,
            ProtocolId: protocolId,
            CaptureFileName: fi.Name,
            FileSha256: ComputeFileSha256(captureFilePath),
            FileSizeBytes: fi.Length,
            DeviceManufacturer: deviceManufacturer,
            DeviceModel: deviceModel,
            DeviceSerialNumber: deviceSerialNumber,
            SensorKind: sensorKind,
            NominalBaudRate: nominalBaudRate,
            CapturedUtc: capturedUtc,
            CapturedByOperatorId: capturedByOperatorId,
            Notes: notes);

        if (!manifest.IsValid(out var reason))
            throw new InvalidOperationException($"INVALID_CAPTURE_MANIFEST:{reason}");

        return manifest;
    }

    public static void SaveManifest(RecordedCaptureManifestV1 manifest, string manifestPath)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (!manifest.IsValid(out var reason))
            throw new InvalidOperationException($"INVALID_CAPTURE_MANIFEST:{reason}");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!);
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, JsonOpts), new UTF8Encoding(false));
    }

    public static ImportedCaptureSession ImportFromManifest(
        string manifestPath,
        string driverName,
        string driverVersion)
    {
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException("Capture manifest file not found.", manifestPath);

        var manifest = JsonSerializer.Deserialize<RecordedCaptureManifestV1>(
            File.ReadAllText(manifestPath, Encoding.UTF8), JsonOpts)
            ?? throw new InvalidDataException("Capture manifest JSON deserialized to null.");

        if (!manifest.IsValid(out var reason))
            throw new InvalidDataException($"INVALID_CAPTURE_MANIFEST:{reason}");

        string dir = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
        string capturePath = Path.Combine(dir, manifest.CaptureFileName);
        if (!File.Exists(capturePath))
            throw new FileNotFoundException($"Capture payload '{manifest.CaptureFileName}' not found next to manifest.", capturePath);

        var fi = new FileInfo(capturePath);
        if (fi.Length != manifest.FileSizeBytes)
            throw new InvalidDataException($"CAPTURE_SIZE_MISMATCH: expected {manifest.FileSizeBytes}, got {fi.Length}.");

        string actualHash = ComputeFileSha256(capturePath);
        if (!string.Equals(actualHash, manifest.FileSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"CAPTURE_SHA256_MISMATCH: expected {manifest.FileSha256}, got {actualHash}.");

        var identity = new HardwareDeviceIdentity(
            DeviceId: manifest.CaptureId,
            Manufacturer: manifest.DeviceManufacturer,
            Model: manifest.DeviceModel,
            SerialNumber: manifest.DeviceSerialNumber,
            FirmwareVersion: "recorded-capture",
            UsbVendorId: "0000",
            UsbProductId: "0000",
            DriverName: driverName,
            DriverVersion: driverVersion,
            ConnectionType: SensorConnectionType.FileReplay,
            ConnectionEndpoint: capturePath,
            Provenance: HardwareEvidenceSourceGuards.ToLegacyProvenance(manifest.EvidenceSource));

        return new ImportedCaptureSession(manifest, capturePath, identity);
    }
}
