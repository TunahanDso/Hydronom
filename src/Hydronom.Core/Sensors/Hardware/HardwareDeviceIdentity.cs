using System;
using System.Security.Cryptography;
using System.Text;
using Hydronom.Core.Sensors.Common.Models;

namespace Hydronom.Core.Sensors.Hardware;

/// <summary>
/// P10 Section 10: Explicit hardware verification maturity ladder.
/// Physical claims (L4..L6) MUST remain NotVerified unless genuine physical hardware tests ran.
/// </summary>
public enum HardwareVerificationLevel
{
    L0_Contract = 0,
    L1_Synthetic = 1,
    L2_RecordedData = 2,
    L3_VirtualTransport = 3,
    L4_PhysicalSensorBench = 4,
    L5_HardwareInTheLoop = 5,
    L6_FieldValidation = 6
}

/// <summary>
/// Strict provenance separation: simulation and replay data can NEVER be marked as Physical.
/// </summary>
public enum HardwareDataProvenance
{
    Simulation = 0,
    Replay = 1,
    Physical = 2
}

/// <summary>
/// Traceable hardware device identity, driver version, transport binding, and replacement fingerprint.
/// </summary>
public sealed record HardwareDeviceIdentity(
    string DeviceId,
    string Manufacturer,
    string Model,
    string SerialNumber,
    string FirmwareVersion,
    string UsbVendorId,
    string UsbProductId,
    string DriverName,
    string DriverVersion,
    SensorConnectionType ConnectionType,
    string ConnectionEndpoint,
    HardwareDataProvenance Provenance)
{
    /// <summary>
    /// Deterministic SHA-256 hardware fingerprint used to detect physical device replacement
    /// and invalidate stale per-device calibration profiles.
    /// </summary>
    public string FingerprintSha256
    {
        get
        {
            string canonical = string.Join("|",
                Normalize(DeviceId),
                Normalize(Manufacturer),
                Normalize(Model),
                Normalize(SerialNumber),
                Normalize(UsbVendorId),
                Normalize(UsbProductId),
                ConnectionType.ToString(),
                Provenance.ToString());
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }

    public bool IsSamePhysicalUnit(HardwareDeviceIdentity? other) =>
        other is not null &&
        string.Equals(FingerprintSha256, other.FingerprintSha256, StringComparison.OrdinalIgnoreCase);

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(DeviceId))
            throw new ArgumentException("HardwareDeviceIdentity.DeviceId is required.");
        if (string.IsNullOrWhiteSpace(DriverName))
            throw new ArgumentException("HardwareDeviceIdentity.DriverName is required.");
        if (string.IsNullOrWhiteSpace(DriverVersion))
            throw new ArgumentException("HardwareDeviceIdentity.DriverVersion is required.");
        if (!Enum.IsDefined(Provenance))
            throw new ArgumentException($"Invalid HardwareDataProvenance '{Provenance}'.");
    }

    private static string Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim().ToUpperInvariant();
}

/// <summary>
/// Structured diagnostic snapshot for any hardware sensor adapter.
/// </summary>
public sealed record HardwareAdapterDiagnostics(
    string SensorId,
    string DeviceId,
    string DeviceFingerprintSha256,
    string DriverName,
    string DriverVersion,
    SensorConnectionType ConnectionType,
    string Endpoint,
    HardwareDataProvenance Provenance,
    HardwareVerificationLevel VerificationLevel,
    bool IsOpen,
    bool DeviceReplacementDetected,
    long FramesParsed,
    long ChecksumErrors,
    long FramingErrors,
    long ReconnectCount,
    double PacketLossRate,
    double EffectiveRateHz,
    double LastLatencyMs,
    double LastDataAgeMs,
    string CalibrationId,
    string CalibrationStatus,
    string LastError,
    DateTime SnapshotUtc);
