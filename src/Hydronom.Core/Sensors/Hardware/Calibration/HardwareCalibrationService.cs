using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hydronom.Core.Domain;
using Hydronom.Core.Sensors.Hardware.Imu;

namespace Hydronom.Core.Sensors.Hardware.Calibration;

public enum CalibrationParameterState
{
    Unmeasured = 0,
    Verified = 1,
    Rejected = 2,
    RequiresIndependentReference = 3
}

public sealed record CalibrationRecordV1(
    int SchemaVersion,
    string CalibrationId,
    int Revision,
    string DeviceId,
    string DeviceFingerprintSha256,
    string SensorKind,
    DateTime CreatedUtc,
    double Confidence01,
    CalibrationParameterState GyroBiasState,
    Vec3? GyroBiasRadPerSec,
    CalibrationParameterState AccelOffsetScaleState,
    Vec3? AccelBiasMps2,
    Vec3? AccelScale,
    CalibrationParameterState MagState,
    Vec3? MagHardIronOffset,
    Vec3? MagSoftIronScale,
    CalibrationParameterState MountingOrientationState,
    Vec3? MountingRpyDeg,
    CalibrationParameterState PressureZeroState,
    double? SurfaceAtmosphericPressurePa,
    string Notes,
    string IntegritySha256)
{
    public const int CurrentSchemaVersion = 1;

    public string ComputeIntegritySha256()
    {
        var withoutHash = this with { IntegritySha256 = string.Empty };
        string json = JsonSerializer.Serialize(withoutHash, HardwareCalibrationStore.JsonOpts);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    public bool HasValidIntegrity() =>
        SchemaVersion == CurrentSchemaVersion &&
        !string.IsNullOrWhiteSpace(IntegritySha256) &&
        string.Equals(IntegritySha256, ComputeIntegritySha256(), StringComparison.OrdinalIgnoreCase);

    public bool MatchesDevice(HardwareDeviceIdentity device) =>
        device is not null &&
        string.Equals(DeviceFingerprintSha256, device.FingerprintSha256, StringComparison.OrdinalIgnoreCase);
}

public sealed record CalibrationOutcome(
    bool Accepted,
    string ReasonCode,
    CalibrationRecordV1? Record,
    double Confidence01,
    IReadOnlyList<string> Diagnostics);

/// <summary>
/// P10 Section 4: Hardware sensor calibration engine.
///
/// STRICT HONESTY &amp; SAFETY INVARIANTS:
/// - Never reports unmeasured parameters as estimated or verified.
/// - Rejects non-stationary / moving / noisy / NaN windows.
/// - Rejects 1-pose accelerometer scale claims (requires multi-orientation gravity coverage).
/// - Rejects magnetometer calibration without full 3-axis excitation.
/// - Explicitly flags mounting orientation as RequiresIndependentReference unless operator-verified.
/// - Binds every calibration record strictly to <see cref="HardwareDeviceIdentity.FingerprintSha256"/>;
///   swapping hardware automatically invalidates prior calibration!
/// </summary>
public sealed class HardwareCalibrationService
{
    public const double StandardGravityMps2 = 9.80665;

    public CalibrationOutcome CalibrateGyroscopeBias(
        HardwareDeviceIdentity device,
        IReadOnlyList<Vec3> rawGyroRadPerSecSamples,
        int revision = 1,
        double maxStationaryStdRadPerSec = 0.015,
        double maxPlausibleBiasRadPerSec = 0.25)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.Validate();
        var diag = new List<string>();

        if (rawGyroRadPerSecSamples is null || rawGyroRadPerSecSamples.Count < 25)
            return Reject("INSUFFICIENT_SAMPLES", "At least 25 stationary gyro samples are required.");

        if (rawGyroRadPerSecSamples.Any(v => !IsFinite(v)))
            return Reject("NON_FINITE_SAMPLE", "Gyro calibration window contains NaN or Infinity.");

        var (mean, std) = ComputeMeanAndStd(rawGyroRadPerSecSamples);
        double maxAxisStd = Math.Max(std.X, Math.Max(std.Y, std.Z));

        if (maxAxisStd > maxStationaryStdRadPerSec)
            return Reject("WINDOW_NOT_STATIONARY", $"Gyro std {maxAxisStd:F5} rad/s exceeds stationary threshold {maxStationaryStdRadPerSec:F5} rad/s.");

        if (Math.Abs(mean.X) > maxPlausibleBiasRadPerSec ||
            Math.Abs(mean.Y) > maxPlausibleBiasRadPerSec ||
            Math.Abs(mean.Z) > maxPlausibleBiasRadPerSec)
        {
            return Reject("IMPLAUSIBLE_GYRO_BIAS", $"Estimated gyro bias ({mean.X:F4},{mean.Y:F4},{mean.Z:F4}) exceeds plausible bound {maxPlausibleBiasRadPerSec} rad/s.");
        }

        double confidence = Math.Clamp(1.0 - (maxAxisStd / maxStationaryStdRadPerSec) * 0.4, 0.5, 0.99);
        diag.Add($"stationary_samples={rawGyroRadPerSecSamples.Count}");
        diag.Add($"max_axis_std_rad_s={maxAxisStd:F6}");

        var rec = SealRecord(new CalibrationRecordV1(
            SchemaVersion: CalibrationRecordV1.CurrentSchemaVersion,
            CalibrationId: $"cal-gyro-{device.DeviceId}-r{revision}",
            Revision: revision,
            DeviceId: device.DeviceId,
            DeviceFingerprintSha256: device.FingerprintSha256,
            SensorKind: "Imu",
            CreatedUtc: DateTime.UtcNow,
            Confidence01: confidence,
            GyroBiasState: CalibrationParameterState.Verified,
            GyroBiasRadPerSec: mean,
            AccelOffsetScaleState: CalibrationParameterState.Unmeasured,
            AccelBiasMps2: null,
            AccelScale: null,
            MagState: CalibrationParameterState.Unmeasured,
            MagHardIronOffset: null,
            MagSoftIronScale: null,
            MountingOrientationState: CalibrationParameterState.RequiresIndependentReference,
            MountingRpyDeg: null,
            PressureZeroState: CalibrationParameterState.Unmeasured,
            SurfaceAtmosphericPressurePa: null,
            Notes: "Stationary 3-axis gyroscope bias verified; unmeasured accel/mag/mounting explicitly marked Unmeasured/RequiresIndependentReference.",
            IntegritySha256: string.Empty));

        return new CalibrationOutcome(true, "GYRO_BIAS_CALIBRATED", rec, confidence, diag);
    }

    /// <summary>
    /// Six-face (+/-X, +/-Y, +/-Z) accelerometer offset and scale calibration.
    /// Rejects calibration if any axis lacks both positive and negative gravity excitation!
    /// </summary>
    public CalibrationOutcome CalibrateAccelerometerSixFace(
        HardwareDeviceIdentity device,
        IReadOnlyList<Vec3> sixFaceMeanMeasurementsMps2,
        int revision = 1,
        double maxScaleDeviation = 0.15)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.Validate();

        if (sixFaceMeanMeasurementsMps2 is null || sixFaceMeanMeasurementsMps2.Count < 6)
            return Reject("INSUFFICIENT_ORIENTATIONS", "Accelerometer offset+scale calibration requires at least 6 opposing gravity orientations (+/-X, +/-Y, +/-Z).");

        if (sixFaceMeanMeasurementsMps2.Any(v => !IsFinite(v)))
            return Reject("NON_FINITE_SAMPLE", "Accelerometer calibration measurements contain NaN or Infinity.");

        double maxX = sixFaceMeanMeasurementsMps2.Max(v => v.X), minX = sixFaceMeanMeasurementsMps2.Min(v => v.X);
        double maxY = sixFaceMeanMeasurementsMps2.Max(v => v.Y), minY = sixFaceMeanMeasurementsMps2.Min(v => v.Y);
        double maxZ = sixFaceMeanMeasurementsMps2.Max(v => v.Z), minZ = sixFaceMeanMeasurementsMps2.Min(v => v.Z);

        // Require genuine +/- excitation (> 0.7g each side) on all 3 axes so scale is truly observable
        const double minAxisExcitation = 0.7 * StandardGravityMps2;
        if (maxX < minAxisExcitation || minX > -minAxisExcitation ||
            maxY < minAxisExcitation || minY > -minAxisExcitation ||
            maxZ < minAxisExcitation || minZ > -minAxisExcitation)
        {
            return Reject("INSUFFICIENT_3AXIS_EXCITATION", "Accelerometer scale requires observable +g and -g orientations on all 3 axes; refusing to fabricate unmeasured scale.");
        }

        var bias = new Vec3(0.5 * (maxX + minX), 0.5 * (maxY + minY), 0.5 * (maxZ + minZ));
        var scale = new Vec3(
            (2.0 * StandardGravityMps2) / (maxX - minX),
            (2.0 * StandardGravityMps2) / (maxY - minY),
            (2.0 * StandardGravityMps2) / (maxZ - minZ));

        if (Math.Abs(scale.X - 1.0) > maxScaleDeviation ||
            Math.Abs(scale.Y - 1.0) > maxScaleDeviation ||
            Math.Abs(scale.Z - 1.0) > maxScaleDeviation)
        {
            return Reject("IMPLAUSIBLE_ACCEL_SCALE", $"Estimated accel scale ({scale.X:F3},{scale.Y:F3},{scale.Z:F3}) deviates beyond +/-{maxScaleDeviation:P0}.");
        }

        double maxResidual = sixFaceMeanMeasurementsMps2.Max(v =>
        {
            var cal = new Vec3((v.X - bias.X) * scale.X, (v.Y - bias.Y) * scale.Y, (v.Z - bias.Z) * scale.Z);
            return Math.Abs(cal.Length - StandardGravityMps2);
        });

        double conf = Math.Clamp(1.0 - maxResidual / 1.0, 0.5, 0.99);
        var rec = SealRecord(new CalibrationRecordV1(
            SchemaVersion: CalibrationRecordV1.CurrentSchemaVersion,
            CalibrationId: $"cal-accel-{device.DeviceId}-r{revision}",
            Revision: revision,
            DeviceId: device.DeviceId,
            DeviceFingerprintSha256: device.FingerprintSha256,
            SensorKind: "Imu",
            CreatedUtc: DateTime.UtcNow,
            Confidence01: conf,
            GyroBiasState: CalibrationParameterState.Unmeasured,
            GyroBiasRadPerSec: null,
            AccelOffsetScaleState: CalibrationParameterState.Verified,
            AccelBiasMps2: bias,
            AccelScale: scale,
            MagState: CalibrationParameterState.Unmeasured,
            MagHardIronOffset: null,
            MagSoftIronScale: null,
            MountingOrientationState: CalibrationParameterState.RequiresIndependentReference,
            MountingRpyDeg: null,
            PressureZeroState: CalibrationParameterState.Unmeasured,
            SurfaceAtmosphericPressurePa: null,
            Notes: $"6-face accelerometer offset/scale verified (max gravity residual={maxResidual:F4} m/s^2).",
            IntegritySha256: string.Empty));

        return new CalibrationOutcome(true, "ACCEL_SIX_FACE_CALIBRATED", rec, conf, new[] { $"max_gravity_residual_mps2={maxResidual:F5}" });
    }

    public CalibrationOutcome CalibrateMagnetometerHardSoftIron(
        HardwareDeviceIdentity device,
        IReadOnlyList<Vec3> magSamplesUt,
        int revision = 1,
        double minSpanUtPerAxis = 20.0)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.Validate();

        if (magSamplesUt is null || magSamplesUt.Count < 30)
            return Reject("INSUFFICIENT_MAG_SAMPLES", "At least 30 3D magnetometer samples are required.");
        if (magSamplesUt.Any(v => !IsFinite(v)))
            return Reject("NON_FINITE_SAMPLE", "Magnetometer samples contain NaN or Infinity.");

        double minX = magSamplesUt.Min(v => v.X), maxX = magSamplesUt.Max(v => v.X);
        double minY = magSamplesUt.Min(v => v.Y), maxY = magSamplesUt.Max(v => v.Y);
        double minZ = magSamplesUt.Min(v => v.Z), maxZ = magSamplesUt.Max(v => v.Z);
        double rx = 0.5 * (maxX - minX), ry = 0.5 * (maxY - minY), rz = 0.5 * (maxZ - minZ);

        if (2 * rx < minSpanUtPerAxis || 2 * ry < minSpanUtPerAxis || 2 * rz < minSpanUtPerAxis)
            return Reject("INSUFFICIENT_3D_MAG_COVERAGE", "Magnetometer calibration requires full 3D rotation coverage across X, Y, and Z axes.");

        var hardIron = new Vec3(0.5 * (maxX + minX), 0.5 * (maxY + minY), 0.5 * (maxZ + minZ));
        double avgR = (rx + ry + rz) / 3.0;
        var softIron = new Vec3(avgR / rx, avgR / ry, avgR / rz);
        if (softIron.X < 0.5 || softIron.X > 2.0 || softIron.Y < 0.5 || softIron.Y > 2.0 || softIron.Z < 0.5 || softIron.Z > 2.0)
            return Reject("IMPLAUSIBLE_SOFT_IRON_DISTORTION", "Magnetometer ellipsoid distortion exceeds safe calibration bounds.");

        var rec = SealRecord(new CalibrationRecordV1(
            SchemaVersion: CalibrationRecordV1.CurrentSchemaVersion,
            CalibrationId: $"cal-mag-{device.DeviceId}-r{revision}",
            Revision: revision,
            DeviceId: device.DeviceId,
            DeviceFingerprintSha256: device.FingerprintSha256,
            SensorKind: "Imu",
            CreatedUtc: DateTime.UtcNow,
            Confidence01: 0.90,
            GyroBiasState: CalibrationParameterState.Unmeasured,
            GyroBiasRadPerSec: null,
            AccelOffsetScaleState: CalibrationParameterState.Unmeasured,
            AccelBiasMps2: null,
            AccelScale: null,
            MagState: CalibrationParameterState.Verified,
            MagHardIronOffset: hardIron,
            MagSoftIronScale: softIron,
            MountingOrientationState: CalibrationParameterState.RequiresIndependentReference,
            MountingRpyDeg: null,
            PressureZeroState: CalibrationParameterState.Unmeasured,
            SurfaceAtmosphericPressurePa: null,
            Notes: "Magnetometer hard-iron offset and diagonal soft-iron scale verified across 3D sphere.",
            IntegritySha256: string.Empty));

        return new CalibrationOutcome(true, "MAG_CALIBRATED", rec, 0.90, new[] { $"avg_radius_ut={avgR:F2}" });
    }

    public CalibrationOutcome CalibratePressureZeroReference(
        HardwareDeviceIdentity device,
        IReadOnlyList<double> surfacePressureSamplesPa,
        int revision = 1,
        double maxStdPa = 40.0)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.Validate();

        if (surfacePressureSamplesPa is null || surfacePressureSamplesPa.Count < 10)
            return Reject("INSUFFICIENT_PRESSURE_SAMPLES", "At least 10 surface pressure readings are required.");
        if (surfacePressureSamplesPa.Any(p => !double.IsFinite(p) || p < 80_000.0 || p > 115_000.0))
            return Reject("OUT_OF_ATMOSPHERIC_RANGE", "Surface reference pressure must be in [80000, 115000] Pa.");

        double mean = surfacePressureSamplesPa.Average();
        double std = Math.Sqrt(surfacePressureSamplesPa.Sum(p => (p - mean) * (p - mean)) / (surfacePressureSamplesPa.Count - 1));
        if (std > maxStdPa)
            return Reject("UNSTABLE_SURFACE_PRESSURE", $"Surface pressure std {std:F2} Pa exceeds threshold {maxStdPa} Pa.");

        double conf = Math.Clamp(1.0 - (std / maxStdPa) * 0.3, 0.6, 0.99);
        var rec = SealRecord(new CalibrationRecordV1(
            SchemaVersion: CalibrationRecordV1.CurrentSchemaVersion,
            CalibrationId: $"cal-press-{device.DeviceId}-r{revision}",
            Revision: revision,
            DeviceId: device.DeviceId,
            DeviceFingerprintSha256: device.FingerprintSha256,
            SensorKind: "PressureDepth",
            CreatedUtc: DateTime.UtcNow,
            Confidence01: conf,
            GyroBiasState: CalibrationParameterState.Unmeasured,
            GyroBiasRadPerSec: null,
            AccelOffsetScaleState: CalibrationParameterState.Unmeasured,
            AccelBiasMps2: null,
            AccelScale: null,
            MagState: CalibrationParameterState.Unmeasured,
            MagHardIronOffset: null,
            MagSoftIronScale: null,
            MountingOrientationState: CalibrationParameterState.Unmeasured,
            MountingRpyDeg: null,
            PressureZeroState: CalibrationParameterState.Verified,
            SurfaceAtmosphericPressurePa: mean,
            Notes: $"Surface atmospheric zero reference verified (mean={mean:F1} Pa, std={std:F2} Pa).",
            IntegritySha256: string.Empty));

        return new CalibrationOutcome(true, "PRESSURE_ZERO_CALIBRATED", rec, conf, new[] { $"mean_pa={mean:F1}", $"std_pa={std:F2}" });
    }

    public static ImuCalibrationParameters ToImuParameters(CalibrationRecordV1 record, HardwareDeviceIdentity activeDevice)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(activeDevice);
        if (!record.HasValidIntegrity())
            throw new InvalidOperationException("CALIBRATION_INTEGRITY_FAILED: Calibration record SHA-256 verification failed.");
        if (!record.MatchesDevice(activeDevice))
            throw new InvalidOperationException(
                $"DEVICE_IDENTITY_CHANGED_CALIBRATION_INVALIDATED: Record belongs to fingerprint '{record.DeviceFingerprintSha256}', " +
                $"but active device '{activeDevice.DeviceId}' has fingerprint '{activeDevice.FingerprintSha256}'.");

        return new ImuCalibrationParameters(
            CalibrationId: record.CalibrationId,
            DeviceFingerprintSha256: record.DeviceFingerprintSha256,
            GyroBiasRadPerSec: record.GyroBiasState == CalibrationParameterState.Verified && record.GyroBiasRadPerSec.HasValue
                ? record.GyroBiasRadPerSec.Value : Vec3.Zero,
            AccelBiasMps2: record.AccelOffsetScaleState == CalibrationParameterState.Verified && record.AccelBiasMps2.HasValue
                ? record.AccelBiasMps2.Value : Vec3.Zero,
            AccelScale: record.AccelOffsetScaleState == CalibrationParameterState.Verified && record.AccelScale.HasValue
                ? record.AccelScale.Value : new Vec3(1, 1, 1),
            MagHardIronOffset: record.MagState == CalibrationParameterState.Verified && record.MagHardIronOffset.HasValue
                ? record.MagHardIronOffset.Value : Vec3.Zero,
            MagSoftIronScale: record.MagState == CalibrationParameterState.Verified && record.MagSoftIronScale.HasValue
                ? record.MagSoftIronScale.Value : new Vec3(1, 1, 1),
            Confidence01: record.Confidence01);
    }

    private static CalibrationRecordV1 SealRecord(CalibrationRecordV1 draft) =>
        draft with { IntegritySha256 = draft.ComputeIntegritySha256() };

    private static CalibrationOutcome Reject(string code, string detail) =>
        new(false, code, null, 0.0, new[] { detail });

    private static (Vec3 Mean, Vec3 Std) ComputeMeanAndStd(IReadOnlyList<Vec3> list)
    {
        double mx = list.Average(v => v.X), my = list.Average(v => v.Y), mz = list.Average(v => v.Z);
        double vx = list.Sum(v => (v.X - mx) * (v.X - mx)) / Math.Max(1, list.Count - 1);
        double vy = list.Sum(v => (v.Y - my) * (v.Y - my)) / Math.Max(1, list.Count - 1);
        double vz = list.Sum(v => (v.Z - mz) * (v.Z - mz)) / Math.Max(1, list.Count - 1);
        return (new Vec3(mx, my, mz), new Vec3(Math.Sqrt(vx), Math.Sqrt(vy), Math.Sqrt(vz)));
    }

    private static bool IsFinite(Vec3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}

/// <summary>
/// P10 Section 4: Persistent, integrity-checked, versioned calibration store with rollback and
/// strict hardware-fingerprint enforcement (refuses to load calibration for a swapped device).
/// </summary>
public sealed class HardwareCalibrationStore
{
    internal static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _rootDirectory;

    public HardwareCalibrationStore(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            throw new ArgumentException("Root directory is required.", nameof(rootDirectory));
        _rootDirectory = Path.GetFullPath(rootDirectory);
    }

    public void Save(CalibrationRecordV1 record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!record.HasValidIntegrity())
            throw new InvalidOperationException("Cannot persist calibration record with invalid SHA-256 integrity.");

        string devDir = GetDeviceDir(record.DeviceId);
        Directory.CreateDirectory(devDir);
        string revFile = Path.Combine(devDir, $"rev_{record.Revision:D4}.json");
        string activeFile = Path.Combine(devDir, "active.json");
        string json = JsonSerializer.Serialize(record, JsonOpts);
        File.WriteAllText(revFile, json, new UTF8Encoding(false));
        File.WriteAllText(activeFile, json, new UTF8Encoding(false));
    }

    public CalibrationRecordV1? LoadActiveForDevice(HardwareDeviceIdentity activeDevice, out string statusReason)
    {
        ArgumentNullException.ThrowIfNull(activeDevice);
        string activeFile = Path.Combine(GetDeviceDir(activeDevice.DeviceId), "active.json");
        if (!File.Exists(activeFile))
        {
            statusReason = "NO_CALIBRATION_STORED";
            return null;
        }

        CalibrationRecordV1? rec;
        try
        {
            rec = JsonSerializer.Deserialize<CalibrationRecordV1>(File.ReadAllText(activeFile, Encoding.UTF8), JsonOpts);
        }
        catch (JsonException)
        {
            statusReason = "CALIBRATION_FILE_CORRUPT";
            return null;
        }

        if (rec is null || !rec.HasValidIntegrity())
        {
            statusReason = "CALIBRATION_INTEGRITY_MISMATCH";
            return null;
        }

        if (!rec.MatchesDevice(activeDevice))
        {
            statusReason = "DEVICE_IDENTITY_CHANGED_CALIBRATION_REJECTED";
            return null;
        }

        statusReason = "CALIBRATION_LOADED_VERIFIED";
        return rec;
    }

    public CalibrationRecordV1? RollbackToPreviousRevision(HardwareDeviceIdentity activeDevice, out string statusReason)
    {
        ArgumentNullException.ThrowIfNull(activeDevice);
        string devDir = GetDeviceDir(activeDevice.DeviceId);
        if (!Directory.Exists(devDir))
        {
            statusReason = "NO_HISTORY_FOR_ROLLBACK";
            return null;
        }

        var current = LoadActiveForDevice(activeDevice, out _);
        int currentRev = current?.Revision ?? int.MaxValue;

        var candidates = Directory.GetFiles(devDir, "rev_*.json")
            .OrderByDescending(f => f, StringComparer.Ordinal)
            .ToArray();

        foreach (string file in candidates)
        {
            try
            {
                var rec = JsonSerializer.Deserialize<CalibrationRecordV1>(File.ReadAllText(file, Encoding.UTF8), JsonOpts);
                if (rec is not null && rec.HasValidIntegrity() && rec.MatchesDevice(activeDevice) && rec.Revision < currentRev)
                {
                    File.WriteAllText(Path.Combine(devDir, "active.json"), JsonSerializer.Serialize(rec, JsonOpts), new UTF8Encoding(false));
                    statusReason = $"ROLLED_BACK_TO_REV_{rec.Revision}";
                    return rec;
                }
            }
            catch (JsonException) { }
        }

        statusReason = "NO_PRIOR_VALID_REVISION";
        return null;
    }

    private string GetDeviceDir(string deviceId)
    {
        string safe = new string(deviceId.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());
        return Path.Combine(_rootDirectory, string.IsNullOrEmpty(safe) ? "device" : safe);
    }
}

public enum BenchCalibrationStepState
{
    PendingOperatorApproval = 0,
    ApprovedReadyToCapture = 1,
    Completed = 2,
    Aborted = 3
}

/// <summary>
/// P10 Section 4: Operator-approved physical bench calibration workflow.
/// Guarantees zero motor/actuator commands and blocks any physical-motion calibration step
/// until explicit operator approval is recorded.
/// </summary>
public sealed class OperatorBenchCalibrationWorkflow
{
    public string SessionId { get; } = $"bench-cal-{Guid.NewGuid():N}";
    public string DeviceId { get; }
    public bool MotorActuationAllowed => false; // Hard invariant: bench calibration NEVER drives motors!
    public BenchCalibrationStepState State { get; private set; } = BenchCalibrationStepState.PendingOperatorApproval;
    public string? ApprovedByOperatorId { get; private set; }
    public DateTime? ApprovedAtUtc { get; private set; }

    public OperatorBenchCalibrationWorkflow(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new ArgumentException("DeviceId required.", nameof(deviceId));
        DeviceId = deviceId.Trim();
    }

    public void ApproveStep(string operatorId, bool confirmVehicleSafeAndDisarmed, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(operatorId))
            throw new ArgumentException("OperatorId is required for bench calibration approval.", nameof(operatorId));
        if (!confirmVehicleSafeAndDisarmed)
            throw new InvalidOperationException("OPERATOR_SAFETY_CONFIRMATION_REQUIRED: Vehicle must be explicitly confirmed disarmed and safe before bench movement.");

        ApprovedByOperatorId = operatorId.Trim();
        ApprovedAtUtc = nowUtc;
        State = BenchCalibrationStepState.ApprovedReadyToCapture;
    }

    public void EnsureApprovedForPhysicalCapture()
    {
        if (State != BenchCalibrationStepState.ApprovedReadyToCapture)
            throw new InvalidOperationException($"BENCH_OPERATOR_APPROVAL_REQUIRED: Current state is '{State}'.");
    }

    public void MarkCompleted() => State = BenchCalibrationStepState.Completed;
    public void Abort() => State = BenchCalibrationStepState.Aborted;
}
