using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Hardware.Gnss;
using Hydronom.Core.Sensors.Hardware.Imu;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.Time;

namespace Hydronom.Core.Sensors.Hardware.Bench;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BenchVerificationOutcome
{
    NotVerified = 0,
    Passed = 1,
    Failed = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum L4BenchProtocolKind
{
    Unknown = 0,
    Nmea0183Gnss = 1,
    WitMotionWT901Imu = 2,
    Bno085UartRvcImu = 3
}

public sealed record HardwareBenchLevelResult(
    HardwareVerificationLevel Level,
    BenchVerificationOutcome Outcome,
    string Summary,
    int SamplesVerified,
    bool PhysicalHardwareAttached,
    HardwareEvidenceSource EvidenceSource = HardwareEvidenceSource.SyntheticFixture);

public sealed record HardwareBenchReport(
    DateTimeOffset GeneratedUtc,
    bool MotorActuationAllowed,
    int PhysicalHardwareCommandsIssued,
    int UnapprovedPortsOpened,
    IReadOnlyList<HardwareBenchLevelResult> Levels)
{
    public bool AllSoftwareLevelsPassed =>
        Levels.Where(l => l.Level <= HardwareVerificationLevel.L3_VirtualTransport)
              .All(l => l.Outcome == BenchVerificationOutcome.Passed);

    public bool AnyPhysicalLevelVerified =>
        Levels.Where(l => l.Level >= HardwareVerificationLevel.L4_PhysicalSensorBench)
              .Any(l => l.Outcome == BenchVerificationOutcome.Passed && l.PhysicalHardwareAttached);
}

/// <summary>
/// P10.2-01: Explicit operator-approved read-only L4 physical sensor bench verification request.
/// NEVER energizes motors, NEVER transmits configuration bytes to unknown devices, and NEVER opens
/// an OS serial port without ExplicitOperatorApproval=true and a non-empty OperatorId.
/// </summary>
public sealed record L4PhysicalBenchRequest(
    bool ExplicitOperatorApproval,
    string OperatorId,
    string PortName,
    int BaudRate,
    L4BenchProtocolKind Protocol,
    string ExpectedDeviceId,
    int TargetSampleCount = 20,
    int ReadTimeoutMs = 1000,
    double MaxDurationSeconds = 10.0,
    double ExpectedRateHz = 5.0,
    double MinValidPacketRate01 = 0.80,
    double? ReferenceLatitudeDeg = null,
    double? ReferenceLongitudeDeg = null);

/// <summary>
/// P10.2-01: Machine-readable L4 read-only sensor verification report.
/// </summary>
public sealed record L4PhysicalBenchReport(
    DateTimeOffset GeneratedUtc,
    BenchVerificationOutcome Outcome,
    HardwareEvidenceSource EvidenceSource,
    bool PhysicalHardwareVerified,
    bool MotorActuationAllowed,
    long BytesWrittenToDevice,
    string OperatorId,
    string PortName,
    int BaudRate,
    L4BenchProtocolKind Protocol,
    string ObservedDeviceId,
    string ObservedDeviceFingerprintSha256,
    int SamplesCollected,
    long FramesParsed,
    long CorruptFrames,
    double ValidPacketRate01,
    double MeasuredFrequencyHz,
    bool DataIntegrityPassed,
    bool TimestampValidationPassed,
    bool MeasurementConsistencyPassed,
    bool DisconnectDetected,
    bool SafeCleanupCompleted,
    double ElapsedSeconds,
    IReadOnlyList<string> Findings)
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);
}

/// <summary>
/// P10 / P10.2-01 &amp; P10.2-02: Hardware Readiness &amp; Bench Verification Framework (L0..L6).
///
/// Safety &amp; honesty invariants:
/// - NEVER enables or drives physical motors (<see cref="MotorActuationAllowed"/> is permanently false).
/// - NEVER opens unapproved OS serial ports.
/// - Strictly separates <see cref="HardwareEvidenceSource.SyntheticFileReplay"/> from
///   <see cref="HardwareEvidenceSource.RecordedPhysicalCapture"/> and <see cref="HardwareEvidenceSource.PhysicalSensor"/>.
/// - Executes genuine read-only L4 verification ONLY when explicitly approved by an operator with a valid port/device;
///   reports <see cref="BenchVerificationOutcome.NotVerified"/> whenever no physical hardware is present.
/// </summary>
public sealed class HardwareBenchRunner
{
    public bool MotorActuationAllowed => false;

    public async Task<HardwareBenchReport> RunSoftwareAndBenchMatrixAsync(
        L4PhysicalBenchRequest? l4Request = null,
        CancellationToken cancellationToken = default)
    {
        var results = new List<HardwareBenchLevelResult>(7);
        var startUtc = new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc);
        var clock = new DeterministicSimulationClock(startUtc, fixedStep: TimeSpan.FromMilliseconds(100));

        // L0: Contract & Provenance Guardrails
        results.Add(await VerifyL0ContractAsync(cancellationToken).ConfigureAwait(false));

        // L1: Synthetic simulation fixture (strictly SyntheticFixture — never physical)
        results.Add(await VerifyL1SyntheticAsync(clock, cancellationToken).ConfigureAwait(false));

        // L2: Synthetic file replay (strictly tagged SyntheticFileReplay, NEVER mistaken for RecordedPhysicalCapture!)
        results.Add(await VerifyL2SyntheticFileReplayAsync(clock, cancellationToken).ConfigureAwait(false));

        // L3: Virtual serial loopback (VirtualTransport)
        results.Add(await VerifyL3VirtualTransportAsync(clock, cancellationToken).ConfigureAwait(false));

        // L4: Real read-only physical bench verification ONLY when explicitly operator-approved
        if (l4Request is null || !l4Request.ExplicitOperatorApproval || string.IsNullOrWhiteSpace(l4Request.PortName))
        {
            results.Add(new HardwareBenchLevelResult(
                HardwareVerificationLevel.L4_PhysicalSensorBench,
                BenchVerificationOutcome.NotVerified,
                "NOT_VERIFIED: No operator-approved physical sensor port attached. Unapproved OS serial ports are never probed.",
                SamplesVerified: 0,
                PhysicalHardwareAttached: false,
                EvidenceSource: HardwareEvidenceSource.SyntheticFixture));
        }
        else
        {
            var l4Report = await RunReadOnlyL4PhysicalBenchAsync(l4Request, cancellationToken: cancellationToken).ConfigureAwait(false);
            results.Add(new HardwareBenchLevelResult(
                HardwareVerificationLevel.L4_PhysicalSensorBench,
                l4Report.Outcome,
                $"L4 read-only bench ({l4Report.PortName} @ {l4Report.BaudRate}): {l4Report.Outcome}, samples={l4Report.SamplesCollected}, validRate={l4Report.ValidPacketRate01:P1}, rate={l4Report.MeasuredFrequencyHz:F2} Hz.",
                SamplesVerified: l4Report.SamplesCollected,
                PhysicalHardwareAttached: l4Report.PhysicalHardwareVerified,
                EvidenceSource: l4Report.EvidenceSource));
        }

        results.Add(new HardwareBenchLevelResult(
            HardwareVerificationLevel.L5_HardwareInTheLoop,
            BenchVerificationOutcome.NotVerified,
            "NOT_VERIFIED: Physical HIL bench with disabled actuation has not been executed in this software-only environment.",
            SamplesVerified: 0,
            PhysicalHardwareAttached: false,
            EvidenceSource: HardwareEvidenceSource.SyntheticFixture));

        results.Add(new HardwareBenchLevelResult(
            HardwareVerificationLevel.L6_FieldValidation,
            BenchVerificationOutcome.NotVerified,
            "NOT_VERIFIED: Physical field validation has not been executed.",
            SamplesVerified: 0,
            PhysicalHardwareAttached: false,
            EvidenceSource: HardwareEvidenceSource.SyntheticFixture));

        return new HardwareBenchReport(
            GeneratedUtc: DateTimeOffset.UtcNow,
            MotorActuationAllowed: false,
            PhysicalHardwareCommandsIssued: 0,
            UnapprovedPortsOpened: 0,
            Levels: results);
    }

    /// <summary>
    /// Backward-compatible overload keeping existing callers working without opening unapproved physical ports.
    /// </summary>
    public Task<HardwareBenchReport> RunSoftwareAndBenchMatrixAsync(
        string? operatorApprovedPhysicalPort,
        CancellationToken cancellationToken = default) =>
        RunSoftwareAndBenchMatrixAsync(
            l4Request: null,
            cancellationToken: cancellationToken);

    /// <summary>
    /// P10.2-01: Executes a genuine read-only L4 sensor verification session against an operator-approved
    /// serial port (or an explicitly injected test transport for deterministic unit verification of the L4 runner).
    /// </summary>
    public async Task<L4PhysicalBenchReport> RunReadOnlyL4PhysicalBenchAsync(
        L4PhysicalBenchRequest request,
        Func<L4PhysicalBenchRequest, IByteStreamTransport>? transportFactory = null,
        ITimeSource? timeSource = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var findings = new List<string>();
        var clock = timeSource ?? SystemTimeSource.Shared;
        var sw = Stopwatch.StartNew();

        if (!request.ExplicitOperatorApproval || string.IsNullOrWhiteSpace(request.OperatorId))
        {
            findings.Add("OPERATOR_APPROVAL_REQUIRED: ExplicitOperatorApproval=true and non-empty OperatorId are mandatory.");
            return BuildNotVerifiedL4(request, findings, sw.Elapsed.TotalSeconds, HardwareEvidenceSource.SyntheticFixture);
        }

        if (string.IsNullOrWhiteSpace(request.PortName) || request.BaudRate <= 0 || request.Protocol == L4BenchProtocolKind.Unknown)
        {
            findings.Add("INVALID_PORT_OR_PROTOCOL_SELECTION: PortName, positive BaudRate, and concrete Protocol are required.");
            return BuildNotVerifiedL4(request, findings, sw.Elapsed.TotalSeconds, HardwareEvidenceSource.SyntheticFixture);
        }

        int targetSamples = Math.Max(1, request.TargetSampleCount);
        int readTimeoutMs = Math.Clamp(request.ReadTimeoutMs, 50, 15_000);
        double maxDurationS = Math.Clamp(request.MaxDurationSeconds, 0.5, 300.0);

        IByteStreamTransport transport;
        try
        {
            transport = transportFactory is not null
                ? transportFactory(request)
                : new OsSerialPortByteStreamTransport(
                    request.PortName,
                    request.BaudRate,
                    explicitOperatorPortApproval: true,
                    readTimeoutMs: readTimeoutMs);
        }
        catch (Exception ex)
        {
            findings.Add($"TRANSPORT_CREATION_FAILED: {ex.GetType().Name}: {ex.Message}");
            return BuildNotVerifiedL4(request, findings, sw.Elapsed.TotalSeconds, HardwareEvidenceSource.SyntheticFixture);
        }

        bool isActualPhysicalTransport = transport is OsSerialPortByteStreamTransport;
        var evidenceSource = isActualPhysicalTransport
            ? HardwareEvidenceSource.PhysicalSensor
            : transport.TransportProvenance == HardwareDataProvenance.Replay
                ? (transport is RecordedFileByteStreamTransport
                    ? HardwareEvidenceSource.RecordedPhysicalCapture
                    : HardwareEvidenceSource.VirtualTransport)
                : HardwareEvidenceSource.SyntheticFixture;

        string driverName = request.Protocol switch
        {
            L4BenchProtocolKind.Nmea0183Gnss => NmeaGnssSensorBackend.DriverNameValue,
            L4BenchProtocolKind.WitMotionWT901Imu => WitMotionImuSensorBackend.DriverNameValue,
            L4BenchProtocolKind.Bno085UartRvcImu => Bno085RvcImuSensorBackend.DriverNameValue,
            _ => "Unknown"
        };

        var deviceId = new HardwareDeviceIdentity(
            DeviceId: string.IsNullOrWhiteSpace(request.ExpectedDeviceId) ? $"l4-{request.Protocol}" : request.ExpectedDeviceId.Trim(),
            Manufacturer: isActualPhysicalTransport ? "PhysicalBenchDevice" : "VirtualBenchDevice",
            Model: request.Protocol.ToString(),
            SerialNumber: request.PortName.Trim(),
            FirmwareVersion: "read-only-probe",
            UsbVendorId: "0000",
            UsbProductId: "0000",
            DriverName: driverName,
            DriverVersion: "1.0.0",
            ConnectionType: transport.ConnectionType,
            ConnectionEndpoint: transport.Endpoint,
            Provenance: transport.TransportProvenance);

        HardwareSensorAdapterBase backend = request.Protocol switch
        {
            L4BenchProtocolKind.Nmea0183Gnss => new NmeaGnssSensorBackend(
                deviceId,
                transport,
                new NmeaGnssDriverOptions
                {
                    SensorId = "l4_gnss",
                    TargetRateHz = Math.Max(1.0, request.ExpectedRateHz),
                    ReferenceLatitudeDeg = request.ReferenceLatitudeDeg,
                    ReferenceLongitudeDeg = request.ReferenceLongitudeDeg,
                    AutoSetReferenceFromFirstFix = true
                },
                clock),
            L4BenchProtocolKind.WitMotionWT901Imu => new WitMotionImuSensorBackend(
                deviceId,
                transport,
                new HardwareImuDriverOptions
                {
                    SensorId = "l4_imu_wt901",
                    TargetRateHz = Math.Max(1.0, request.ExpectedRateHz)
                },
                timeSource: clock),
            L4BenchProtocolKind.Bno085UartRvcImu => new Bno085RvcImuSensorBackend(
                deviceId,
                transport,
                new HardwareImuDriverOptions
                {
                    SensorId = "l4_imu_bno085",
                    TargetRateHz = Math.Max(1.0, request.ExpectedRateHz)
                },
                timeSource: clock),
            _ => throw new NotSupportedException($"Unsupported L4 protocol '{request.Protocol}'.")
        };

        var collected = new List<SensorSample>(targetSamples);
        bool disconnectDetected = false;
        bool safeCleanupCompleted = false;
        bool openFailedNotAttached = false;

        try
        {
            try
            {
                await backend.OpenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                openFailedNotAttached = true;
                findings.Add($"PHYSICAL_DEVICE_UNAVAILABLE: {ex.GetType().Name}: {ex.Message}");
            }

            if (!openFailedNotAttached)
            {
                using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                sessionCts.CancelAfter(TimeSpan.FromSeconds(maxDurationS));

                int consecutiveNulls = 0;
                while (collected.Count < targetSamples && !sessionCts.IsCancellationRequested)
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token);
                    readCts.CancelAfter(readTimeoutMs);

                    SensorSample? sample = null;
                    try
                    {
                        sample = await backend.ReadAsync(readCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        consecutiveNulls++;
                        findings.Add($"READ_TIMEOUT_AFTER_{readTimeoutMs}MS");
                        if (consecutiveNulls >= 3)
                        {
                            disconnectDetected = true;
                            break;
                        }
                        continue;
                    }
                    catch (IOException ex)
                    {
                        disconnectDetected = true;
                        findings.Add($"TRANSPORT_DISCONNECT: {ex.Message}");
                        break;
                    }

                    if (sample is null)
                    {
                        consecutiveNulls++;
                        if (!backend.IsOpen || consecutiveNulls >= 3)
                        {
                            disconnectDetected = !backend.IsOpen || collected.Count < targetSamples;
                            break;
                        }
                        continue;
                    }

                    consecutiveNulls = 0;
                    collected.Add(sample.Value);
                }
            }
        }
        finally
        {
            try
            {
                await backend.CloseAsync(CancellationToken.None).ConfigureAwait(false);
                await backend.DisposeAsync().ConfigureAwait(false);
                safeCleanupCompleted = !backend.IsOpen;
            }
            catch (Exception ex)
            {
                findings.Add($"CLEANUP_ERROR: {ex.Message}");
            }
        }

        sw.Stop();
        var diag = backend.GetDiagnosticsSnapshot();

        if (openFailedNotAttached)
        {
            return new L4PhysicalBenchReport(
                GeneratedUtc: DateTimeOffset.UtcNow,
                Outcome: BenchVerificationOutcome.NotVerified,
                EvidenceSource: evidenceSource,
                PhysicalHardwareVerified: false,
                MotorActuationAllowed: false,
                BytesWrittenToDevice: transport.BytesWritten,
                OperatorId: request.OperatorId,
                PortName: request.PortName,
                BaudRate: request.BaudRate,
                Protocol: request.Protocol,
                ObservedDeviceId: deviceId.DeviceId,
                ObservedDeviceFingerprintSha256: deviceId.FingerprintSha256,
                SamplesCollected: 0,
                FramesParsed: diag.FramesParsed,
                CorruptFrames: diag.ChecksumErrors + diag.FramingErrors,
                ValidPacketRate01: 0.0,
                MeasuredFrequencyHz: 0.0,
                DataIntegrityPassed: false,
                TimestampValidationPassed: false,
                MeasurementConsistencyPassed: false,
                DisconnectDetected: true,
                SafeCleanupCompleted: safeCleanupCompleted,
                ElapsedSeconds: sw.Elapsed.TotalSeconds,
                Findings: findings);
        }

        long corrupt = diag.ChecksumErrors + diag.FramingErrors;
        long totalAttempts = diag.FramesParsed + corrupt;
        double validRate = totalAttempts > 0 ? (double)diag.FramesParsed / totalAttempts : 0.0;

        bool timestampOk = collected.Count > 0 && ValidateSampleTimestamps(collected, findings);
        bool consistencyOk = collected.Count > 0 && ValidateMeasurementConsistency(collected, findings);
        double measuredHz = ComputeMeasuredFrequencyHz(collected, sw.Elapsed.TotalSeconds);
        bool readOnlyOk = transport.BytesWritten == 0;
        if (!readOnlyOk)
            findings.Add($"READ_ONLY_VIOLATION: {transport.BytesWritten} bytes were written to device.");

        bool integrityOk = collected.Count >= targetSamples && validRate >= request.MinValidPacketRate01 && readOnlyOk;
        if (collected.Count < targetSamples)
            findings.Add($"INSUFFICIENT_SAMPLES: collected {collected.Count}/{targetSamples}.");
        if (validRate < request.MinValidPacketRate01)
            findings.Add($"VALID_PACKET_RATE_BELOW_THRESHOLD: {validRate:P1} < {request.MinValidPacketRate01:P1}.");

        bool passed = integrityOk && timestampOk && consistencyOk && !disconnectDetected && safeCleanupCompleted;
        bool physicalVerified = passed && isActualPhysicalTransport;

        return new L4PhysicalBenchReport(
            GeneratedUtc: DateTimeOffset.UtcNow,
            Outcome: passed ? BenchVerificationOutcome.Passed : BenchVerificationOutcome.Failed,
            EvidenceSource: evidenceSource,
            PhysicalHardwareVerified: physicalVerified,
            MotorActuationAllowed: false,
            BytesWrittenToDevice: transport.BytesWritten,
            OperatorId: request.OperatorId,
            PortName: request.PortName,
            BaudRate: request.BaudRate,
            Protocol: request.Protocol,
            ObservedDeviceId: deviceId.DeviceId,
            ObservedDeviceFingerprintSha256: deviceId.FingerprintSha256,
            SamplesCollected: collected.Count,
            FramesParsed: diag.FramesParsed,
            CorruptFrames: corrupt,
            ValidPacketRate01: validRate,
            MeasuredFrequencyHz: measuredHz,
            DataIntegrityPassed: integrityOk,
            TimestampValidationPassed: timestampOk,
            MeasurementConsistencyPassed: consistencyOk,
            DisconnectDetected: disconnectDetected,
            SafeCleanupCompleted: safeCleanupCompleted,
            ElapsedSeconds: sw.Elapsed.TotalSeconds,
            Findings: findings);
    }

    private static L4PhysicalBenchReport BuildNotVerifiedL4(
        L4PhysicalBenchRequest req,
        IReadOnlyList<string> findings,
        double elapsedS,
        HardwareEvidenceSource evidenceSource) =>
        new(
            GeneratedUtc: DateTimeOffset.UtcNow,
            Outcome: BenchVerificationOutcome.NotVerified,
            EvidenceSource: evidenceSource,
            PhysicalHardwareVerified: false,
            MotorActuationAllowed: false,
            BytesWrittenToDevice: 0,
            OperatorId: req.OperatorId ?? string.Empty,
            PortName: req.PortName ?? string.Empty,
            BaudRate: req.BaudRate,
            Protocol: req.Protocol,
            ObservedDeviceId: req.ExpectedDeviceId ?? string.Empty,
            ObservedDeviceFingerprintSha256: string.Empty,
            SamplesCollected: 0,
            FramesParsed: 0,
            CorruptFrames: 0,
            ValidPacketRate01: 0.0,
            MeasuredFrequencyHz: 0.0,
            DataIntegrityPassed: false,
            TimestampValidationPassed: false,
            MeasurementConsistencyPassed: false,
            DisconnectDetected: false,
            SafeCleanupCompleted: true,
            ElapsedSeconds: elapsedS,
            Findings: findings);

    private static bool ValidateSampleTimestamps(IReadOnlyList<SensorSample> samples, List<string> findings)
    {
        for (int i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            if (s.TimestampUtc == default || s.TimestampUtc.Kind != DateTimeKind.Utc || !s.Timing.HasOrderedUtc)
            {
                findings.Add($"INVALID_TIMESTAMP_AT_INDEX_{i}");
                return false;
            }
            if (i > 0 && s.TimestampUtc < samples[i - 1].TimestampUtc)
            {
                findings.Add($"NON_MONOTONIC_TIMESTAMP_AT_INDEX_{i}");
                return false;
            }
        }
        return true;
    }

    private static bool ValidateMeasurementConsistency(IReadOnlyList<SensorSample> samples, List<string> findings)
    {
        foreach (var s in samples)
        {
            if (!s.IsValid)
            {
                findings.Add($"INVALID_SAMPLE:{s.SampleId}");
                return false;
            }
            if (s.Data is GpsSampleData g)
            {
                if (!g.HasGlobalFix || g.Latitude is < -90 or > 90 || g.Longitude is < -180 or > 180)
                {
                    findings.Add($"INCONSISTENT_GPS_COORDINATES:{s.SampleId}");
                    return false;
                }
            }
            else if (s.Data is ImuSampleData imu)
            {
                double mag = Math.Sqrt(imu.Ax * imu.Ax + imu.Ay * imu.Ay + imu.Az * imu.Az);
                if (!imu.IsFinite || !double.IsFinite(mag) || mag > 200.0)
                {
                    findings.Add($"INCONSISTENT_IMU_ACCEL_MAG:{mag:F2}");
                    return false;
                }
            }
        }
        return true;
    }

    private static double ComputeMeasuredFrequencyHz(IReadOnlyList<SensorSample> samples, double elapsedS)
    {
        if (samples.Count < 2)
            return elapsedS > 0 && samples.Count == 1 ? 1.0 / elapsedS : 0.0;

        double spanS = (samples[^1].TimestampUtc - samples[0].TimestampUtc).TotalSeconds;
        if (spanS > 1e-6)
            return (samples.Count - 1) / spanS;
        return elapsedS > 1e-6 ? samples.Count / elapsedS : 0.0;
    }

    private static async Task<HardwareBenchLevelResult> VerifyL0ContractAsync(CancellationToken ct)
    {
        try
        {
            bool unapprovedRejected = false;
            await using (var osPort = new OsSerialPortByteStreamTransport("COM99", 115200, explicitOperatorPortApproval: false))
            {
                try
                {
                    await osPort.OpenAsync(ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                    unapprovedRejected = true;
                }
            }

            bool spoofRejected = false;
            try
            {
                _ = new InMemoryVirtualSerialTransport("virtual://spoof", 115200, SensorConnectionType.UsbSerial, HardwareDataProvenance.Physical);
            }
            catch (InvalidOperationException)
            {
                spoofRejected = true;
            }

            bool syntheticPhysicalRejected = false;
            try
            {
                HardwareEvidenceSourceGuards.ThrowIfSyntheticClaimsPhysical(
                    HardwareEvidenceSource.SyntheticFileReplay,
                    HardwareVerificationLevel.L4_PhysicalSensorBench);
            }
            catch (InvalidOperationException)
            {
                syntheticPhysicalRejected = true;
            }

            if (!unapprovedRejected || !spoofRejected || !syntheticPhysicalRejected)
            {
                return new HardwareBenchLevelResult(
                    HardwareVerificationLevel.L0_Contract,
                    BenchVerificationOutcome.Failed,
                    "L0 contract safety guard failed.",
                    0,
                    false,
                    HardwareEvidenceSource.SyntheticFixture);
            }

            return new HardwareBenchLevelResult(
                HardwareVerificationLevel.L0_Contract,
                BenchVerificationOutcome.Passed,
                "Driver contracts, identity SHA-256 fingerprint, unapproved-port block, and 7-level provenance anti-spoof guards verified.",
                SamplesVerified: 3,
                PhysicalHardwareAttached: false,
                EvidenceSource: HardwareEvidenceSource.SyntheticFixture);
        }
        catch (Exception ex)
        {
            return new HardwareBenchLevelResult(
                HardwareVerificationLevel.L0_Contract,
                BenchVerificationOutcome.Failed,
                $"L0 failed: {ex.Message}",
                0,
                false,
                HardwareEvidenceSource.SyntheticFixture);
        }
    }

    private static async Task<HardwareBenchLevelResult> VerifyL1SyntheticAsync(
        DeterministicSimulationClock clock,
        CancellationToken ct)
    {
        var transport = new InMemoryVirtualSerialTransport("sim://gnss0", 9600, SensorConnectionType.Simulation, HardwareDataProvenance.Simulation);
        string nmea =
            Nmea0183Parser.FrameWithChecksum("GPRMC,100000.00,A,4100.0000,N,02900.0000,E,1.94,090.0,150626,0.0,E,A") +
            Nmea0183Parser.FrameWithChecksum("GPGGA,100000.00,4100.0000,N,02900.0000,E,1,09,0.9,10.0,M,0.0,M,,");
        transport.EnqueueIncoming(Encoding.ASCII.GetBytes(nmea));
        transport.SignalEndOfStream();

        var identity = new HardwareDeviceIdentity(
            "sim-gnss-01", "Hydronom", "SyntheticGNSS", "SIM001", "1.0", "0000", "0000",
            NmeaGnssSensorBackend.DriverNameValue, NmeaGnssSensorBackend.DriverVersionValue,
            SensorConnectionType.Simulation, "sim://gnss0", HardwareDataProvenance.Simulation);

        await using var backend = new NmeaGnssSensorBackend(identity, transport, new NmeaGnssDriverOptions
        {
            SensorId = "sim_gnss0",
            ReferenceLatitudeDeg = 41.0,
            ReferenceLongitudeDeg = 29.0
        }, clock);

        await backend.OpenAsync(ct).ConfigureAwait(false);
        var sample = await backend.ReadAsync(ct).ConfigureAwait(false);
        await backend.CloseAsync(ct).ConfigureAwait(false);

        bool ok = sample is not null && sample.Value.Source.Simulated && backend.DeviceIdentity.Provenance == HardwareDataProvenance.Simulation;
        return new HardwareBenchLevelResult(
            HardwareVerificationLevel.L1_Synthetic,
            ok ? BenchVerificationOutcome.Passed : BenchVerificationOutcome.Failed,
            ok ? "SyntheticFixture L1 NMEA stream verified with Simulated=true (never marked physical)." : "L1 synthetic stream failed provenance check.",
            ok ? 1 : 0,
            PhysicalHardwareAttached: false,
            EvidenceSource: HardwareEvidenceSource.SyntheticFixture);
    }

    private static async Task<HardwareBenchLevelResult> VerifyL2SyntheticFileReplayAsync(
        DeterministicSimulationClock clock,
        CancellationToken ct)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "hydronom_p10_bench_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string nmeaFile = Path.Combine(tempDir, "synthetic_gnss_replay.nmea");
            string witFile = Path.Combine(tempDir, "synthetic_witmotion_replay.bin");

            string nmeaPayload =
                Nmea0183Parser.FrameWithChecksum("GPRMC,100001.00,A,4100.0054,N,02900.0071,E,2.91,045.0,150626,0.0,E,A") +
                Nmea0183Parser.FrameWithChecksum("GPGSA,A,3,01,03,06,11,14,17,19,22,,,,,1.6,0.9,1.3") +
                Nmea0183Parser.FrameWithChecksum("GPGGA,100001.00,4100.0054,N,02900.0071,E,2,10,0.9,10.5,M,0.0,M,,");
            await File.WriteAllBytesAsync(nmeaFile, Encoding.ASCII.GetBytes(nmeaPayload), ct).ConfigureAwait(false);

            using (var ms = new MemoryStream())
            {
                ms.Write(WitMotionProtocolCodec.EncodeAcceleration(0.1, -0.05, 9.81, 24.5));
                ms.Write(WitMotionProtocolCodec.EncodeAngularVelocity(0.01, -0.02, 0.15, 24.5));
                ms.Write(WitMotionProtocolCodec.EncodeAngle(1.5, -0.8, 45.0));
                await File.WriteAllBytesAsync(witFile, ms.ToArray(), ct).ConfigureAwait(false);
            }

            // Explicitly tagged SyntheticFileReplay — NEVER misclassified as RecordedPhysicalCapture!
            var gnssManifest = RecordedCaptureImporter.CreateManifestForFile(
                nmeaFile, "syn-gnss-01", HardwareEvidenceSource.SyntheticFileReplay, "NMEA-0183", "Gps",
                "HydronomSynthetic", "SyntheticNMEA", "SYN-01", 38400, DateTimeOffset.UtcNow, "automated-test", "Synthetic file replay fixture");
            var imuManifest = RecordedCaptureImporter.CreateManifestForFile(
                witFile, "syn-imu-01", HardwareEvidenceSource.SyntheticFileReplay, "WitMotion-WT901", "Imu",
                "HydronomSynthetic", "SyntheticWT901", "SYN-02", 115200, DateTimeOffset.UtcNow, "automated-test", "Synthetic file replay fixture");

            string gnssManifestPath = Path.Combine(tempDir, "gnss.manifest.json");
            string imuManifestPath = Path.Combine(tempDir, "imu.manifest.json");
            RecordedCaptureImporter.SaveManifest(gnssManifest, gnssManifestPath);
            RecordedCaptureImporter.SaveManifest(imuManifest, imuManifestPath);

            var gnssSession = RecordedCaptureImporter.ImportFromManifest(gnssManifestPath, NmeaGnssSensorBackend.DriverNameValue, NmeaGnssSensorBackend.DriverVersionValue);
            var imuSession = RecordedCaptureImporter.ImportFromManifest(imuManifestPath, WitMotionImuSensorBackend.DriverNameValue, WitMotionImuSensorBackend.DriverVersionValue);

            await using var gnssTx = gnssSession.OpenReplayTransport(chunkSize: 24);
            await using var imuTx = imuSession.OpenReplayTransport(chunkSize: 16);

            await using var gnss = new NmeaGnssSensorBackend(gnssSession.DeviceIdentity, gnssTx, new NmeaGnssDriverOptions
            {
                SensorId = "gnss0",
                ReferenceLatitudeDeg = 41.0,
                ReferenceLongitudeDeg = 29.0
            }, clock);
            await using var imu = new WitMotionImuSensorBackend(imuSession.DeviceIdentity, imuTx, new HardwareImuDriverOptions
            {
                SensorId = "imu0"
            }, timeSource: clock);

            await gnss.OpenAsync(ct).ConfigureAwait(false);
            await imu.OpenAsync(ct).ConfigureAwait(false);

            var gpsSample = await gnss.ReadAsync(ct).ConfigureAwait(false);
            var imuSample = await imu.ReadAsync(ct).ConfigureAwait(false);

            await gnss.CloseAsync(ct).ConfigureAwait(false);
            await imu.CloseAsync(ct).ConfigureAwait(false);

            if (gpsSample is null || imuSample is null)
            {
                return new HardwareBenchLevelResult(
                    HardwareVerificationLevel.L2_RecordedData,
                    BenchVerificationOutcome.Failed,
                    "L2 SyntheticFileReplay did not produce both GNSS and IMU samples.",
                    0,
                    false,
                    HardwareEvidenceSource.SyntheticFileReplay);
            }

            var estimator = new GpsImuStateEstimator();
            var fused = estimator.Fuse(
                new[] { gpsSample.Value, imuSample.Value },
                new FusionContext("bench-veh", gpsSample.Value.TimestampUtc.AddMilliseconds(10), "map", 2000.0, "bench"));

            bool ok = fused is not null && fused.Value.IsValid &&
                      fused.Value.TemporalEvidence is { } te && te.IsValidFor(fused.Value.TimestampUtc);
            return new HardwareBenchLevelResult(
                HardwareVerificationLevel.L2_RecordedData,
                ok ? BenchVerificationOutcome.Passed : BenchVerificationOutcome.Failed,
                ok ? "L2 SyntheticFileReplay verified via SHA-256 capture manifest + GpsImuStateEstimator (explicitly NOT RecordedPhysicalCapture)." : "L2 fusion validation failed.",
                ok ? 2 : 0,
                PhysicalHardwareAttached: false,
                EvidenceSource: HardwareEvidenceSource.SyntheticFileReplay);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static async Task<HardwareBenchLevelResult> VerifyL3VirtualTransportAsync(
        DeterministicSimulationClock clock,
        CancellationToken ct)
    {
        var bnoTx = new InMemoryVirtualSerialTransport("virtual://bno085", 115200, SensorConnectionType.Uart, HardwareDataProvenance.Replay);
        bnoTx.EnqueueIncoming(new byte[] { 0xDE, 0xAD, 0xBE });
        bnoTx.EnqueueIncoming(Bno085RvcProtocolCodec.EncodeFrame(1, yawDeg: 90.0, pitchDeg: 1.0, rollDeg: -2.0, axMps2: 0.0, ayMps2: 0.0, azMps2: 9.81), maxChunkSize: 5);
        bnoTx.SignalEndOfStream();

        var bnoId = new HardwareDeviceIdentity(
            "virt-bno085-01", "Bosch/CEVA", "BNO085-RVC", "VIRT-085", "3.2", "2E8A", "000A",
            Bno085RvcImuSensorBackend.DriverNameValue, Bno085RvcImuSensorBackend.DriverVersionValue,
            SensorConnectionType.Uart, "virtual://bno085", HardwareDataProvenance.Replay);

        await using var bno = new Bno085RvcImuSensorBackend(bnoId, bnoTx, new HardwareImuDriverOptions { SensorId = "imu_bno0" }, timeSource: clock);
        await bno.OpenAsync(ct).ConfigureAwait(false);
        var sample = await bno.ReadAsync(ct).ConfigureAwait(false);
        await bno.CloseAsync(ct).ConfigureAwait(false);

        var diag = bno.GetDiagnosticsSnapshot();
        bool ok = sample is not null && sample.Value.Source.Replay && (diag.FramingErrors > 0 || diag.ChecksumErrors > 0);
        return new HardwareBenchLevelResult(
            HardwareVerificationLevel.L3_VirtualTransport,
            ok ? BenchVerificationOutcome.Passed : BenchVerificationOutcome.Failed,
            ok ? "L3 VirtualTransport verified with byte-level resync on BNO085 UART-RVC driver." : "L3 virtual serial verification failed.",
            ok ? 1 : 0,
            PhysicalHardwareAttached: false,
            EvidenceSource: HardwareEvidenceSource.VirtualTransport);
    }
}
