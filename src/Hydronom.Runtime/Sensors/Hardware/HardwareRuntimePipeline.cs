using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Sensors.Common.Abstractions;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Hardware;
using Hydronom.Core.Sensors.Hardware.Calibration;
using Hydronom.Core.Sensors.Hardware.Discovery;
using Hydronom.Core.Sensors.Hardware.Gnss;
using Hydronom.Core.Sensors.Hardware.Health;
using Hydronom.Core.Sensors.Hardware.Imu;
using Hydronom.Core.Sensors.Hardware.Range;
using Hydronom.Core.Sensors.Hardware.Registry;
using Hydronom.Core.Sensors.Hardware.Timing;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;
using Hydronom.Core.Time;
using Hydronom.Runtime.Sensors.Runtime;

namespace Hydronom.Runtime.Sensors.Hardware;

public sealed record HardwarePipelineTickResult(
    int RawSamplesRead,
    int TimingAcceptedCount,
    int HealthAcceptedCount,
    IReadOnlyList<SensorSample> ValidatedSamples,
    FusedState? FusedState,
    StateUpdateResult? StateAuthorityResult,
    VehicleOperationalState AuthoritativeState,
    HardwareSensorSuiteSnapshotV1 TelemetrySnapshot);

/// <summary>
/// P10.2 Section 3: Production Runtime Hardware Sensor Execution Chain.
///
/// Wires EVERY required stage inside Hydronom.Runtime with zero direct OS serial/hardware I/O coupling:
///   Hardware Discovery (MultiBusHardwareDiscoveryManager)
///   → Device Identification (HardwareDeviceIdentity)
///   → Driver Selection (UniversalSensorRegistry)
///   → Sensor Backend registered into CSharpSensorRuntime
///   → Timing Validation (SensorTimeSynchronizer)
///   → Calibration (CalibrationLifecycleManager / HardwareCalibrationStore)
///   → Health Evaluation (12-fault SensorHealthMonitor)
///   → SensorSample Batch
///   → Fusion (GpsImuStateEstimator + FusionTemporalEvidence)
///   → Runtime State Authority (StateAuthorityManager)
///   → Telemetry (HardwareSensorSuiteSnapshotV1 for Gateway &amp; Studio)
/// </summary>
public sealed class HardwareRuntimePipeline : IAsyncDisposable
{
    private readonly string _vehicleId;
    private readonly ITimeSource _timeSource;
    private readonly MultiBusHardwareDiscoveryManager _discovery;
    private readonly UniversalSensorRegistry _registry;
    private readonly CSharpSensorRuntime _sensorRuntime;
    private readonly GpsImuStateEstimator _estimator;
    private readonly StateAuthorityManager _stateAuthority;
    private readonly Dictionary<string, BoundChannelState> _channels = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _sessionId;
    private readonly DateTime _startSimUtc;
    private long _snapshotSequence;
    private VehicleOperationalState _authoritativeState;

    private sealed class BoundChannelState
    {
        public required ISensorBackend Backend { get; init; }
        public required HardwareDeviceIdentity DeviceIdentity { get; init; }
        public required DiscoveredHardwareEndpoint DiscoveryRecord { get; init; }
        public required SensorTimeSynchronizer TimeSync { get; init; }
        public required CalibrationLifecycleManager Calibration { get; init; }
        public required SensorHealthMonitor HealthMonitor { get; init; }
        public required HardwareEvidenceSource EvidenceSource { get; init; }
        public SensorHealthAssessmentResult? LastHealth { get; set; }
        public TimeSyncEvaluationResult? LastTimeSync { get; set; }
        public DateTime LastSampleUtc { get; set; }
    }

    public HardwareRuntimePipeline(
        string vehicleId,
        ITimeSource? timeSource = null,
        MultiBusHardwareDiscoveryManager? discovery = null,
        UniversalSensorRegistry? registry = null,
        StateAuthorityPolicy? authorityPolicy = null)
    {
        if (string.IsNullOrWhiteSpace(vehicleId))
            throw new ArgumentException("VehicleId is required.", nameof(vehicleId));

        _vehicleId = vehicleId.Trim();
        _timeSource = timeSource ?? SystemTimeSource.Shared;
        _sessionId = $"hw-rt-{Guid.NewGuid():N}";
        _startSimUtc = _timeSource.UtcNow;
        _discovery = discovery ?? new MultiBusHardwareDiscoveryManager();
        _registry = registry ?? new UniversalSensorRegistry();
        _sensorRuntime = new CSharpSensorRuntime(
            new SensorRuntimeOptions { Mode = SensorRuntimeMode.CSharpPrimary, EnableDefaultSimSensors = false },
            _timeSource);
        _estimator = new GpsImuStateEstimator();
        _stateAuthority = new StateAuthorityManager(authorityPolicy ?? StateAuthorityPolicy.CSharpPrimary);
        _authoritativeState = VehicleOperationalState.CreateInitial(_vehicleId) with { TimestampUtc = _timeSource.UtcNow };
    }

    public CSharpSensorRuntime SensorRuntime => _sensorRuntime;
    public VehicleOperationalState AuthoritativeState => _authoritativeState;
    public IReadOnlyCollection<string> AttachedSensorIds => _channels.Keys;

    /// <summary>
    /// Runs Discovery → Identification → Driver Selection → Backend Creation → Registration into CSharpSensorRuntime
    /// for a byte-stream transport (L2 capture, L3 virtual serial, or operator-approved L4 serial created in Core).
    /// </summary>
    public DiscoveredHardwareEndpoint DiscoverAndAttachByteStreamSensor(
        HardwareDiscoveryBusKind busKind,
        string sensorId,
        IByteStreamTransport transport,
        ReadOnlySpan<byte> passiveDiscoveryBytes,
        HardwareEvidenceSource evidenceSource,
        string? usbVid = null,
        string? usbPid = null,
        string? serialNumber = null,
        double? referenceLatDeg = null,
        double? referenceLonDeg = null,
        CalibrationRecordV1? preloadedCalibration = null,
        double expectedRateHz = 10.0)
    {
        ArgumentNullException.ThrowIfNull(transport);
        var discovered = _discovery.ClassifyPassiveEndpoint(
            busKind: busKind,
            endpoint: transport.Endpoint,
            usbVendorId: usbVid,
            usbProductId: usbPid,
            serialNumber: serialNumber,
            passiveRxSample: passiveDiscoveryBytes);

        if (!discovered.IdentityConfirmedByProtocol || discovered.CompatibleDriverIds.Count == 0)
        {
            throw new InvalidOperationException(
                $"HARDWARE_DRIVER_SELECTION_FAILED: Endpoint '{transport.Endpoint}' protocol='{discovered.DetectedProtocol}' could not be matched to a verified driver.");
        }

        string driverId = discovered.CompatibleDriverIds[0];
        var identity = new HardwareDeviceIdentity(
            DeviceId: $"{_vehicleId}:{sensorId}",
            Manufacturer: discovered.Manufacturer,
            Model: discovered.Model,
            SerialNumber: discovered.SerialNumber,
            FirmwareVersion: discovered.FirmwareVersion,
            UsbVendorId: discovered.UsbVendorId,
            UsbProductId: discovered.UsbProductId,
            DriverName: driverId,
            DriverVersion: "1.0.0",
            ConnectionType: transport.ConnectionType,
            ConnectionEndpoint: transport.Endpoint,
            Provenance: HardwareEvidenceSourceGuards.ToLegacyProvenance(evidenceSource));

        ISensorBackend backend = driverId switch
        {
            NmeaGnssSensorBackend.DriverNameValue => new NmeaGnssSensorBackend(
                identity, transport,
                new NmeaGnssDriverOptions
                {
                    SensorId = sensorId,
                    TargetRateHz = expectedRateHz,
                    ReferenceLatitudeDeg = referenceLatDeg,
                    ReferenceLongitudeDeg = referenceLonDeg
                }, _timeSource),
            UbxGnssSensorBackend.DriverNameValue => new UbxGnssSensorBackend(
                identity, transport,
                new NmeaGnssDriverOptions
                {
                    SensorId = sensorId,
                    SourceId = "gnss_ubx",
                    TargetRateHz = expectedRateHz,
                    ReferenceLatitudeDeg = referenceLatDeg,
                    ReferenceLongitudeDeg = referenceLonDeg
                }, _timeSource),
            WitMotionImuSensorBackend.DriverNameValue => new WitMotionImuSensorBackend(
                identity, transport,
                new HardwareImuDriverOptions { SensorId = sensorId, TargetRateHz = expectedRateHz },
                calibration: preloadedCalibration is not null && preloadedCalibration.MatchesDevice(identity)
                    ? HardwareCalibrationService.ToImuParameters(preloadedCalibration, identity)
                    : null,
                timeSource: _timeSource),
            Bno085RvcImuSensorBackend.DriverNameValue => new Bno085RvcImuSensorBackend(
                identity, transport,
                new HardwareImuDriverOptions { SensorId = sensorId, TargetRateHz = expectedRateHz },
                timeSource: _timeSource),
            TfminiSRangeSensorBackend.DriverNameValue => new TfminiSRangeSensorBackend(
                identity, transport, sensorId: sensorId, targetRateHz: expectedRateHz, timeSource: _timeSource),
            _ => throw new NotSupportedException($"Driver '{driverId}' is not wired into HardwareRuntimePipeline.")
        };

        AttachBackend(sensorId, backend, identity, discovered, evidenceSource, expectedRateHz, preloadedCalibration);
        return discovered;
    }

    public void AttachPrebuiltBackend(
        string sensorId,
        ISensorBackend backend,
        HardwareDeviceIdentity identity,
        DiscoveredHardwareEndpoint discoveryRecord,
        HardwareEvidenceSource evidenceSource,
        double expectedRateHz = 10.0,
        CalibrationRecordV1? preloadedCalibration = null)
    {
        AttachBackend(sensorId, backend, identity, discoveryRecord, evidenceSource, expectedRateHz, preloadedCalibration);
    }

    private void AttachBackend(
        string sensorId,
        ISensorBackend backend,
        HardwareDeviceIdentity identity,
        DiscoveredHardwareEndpoint discoveryRecord,
        HardwareEvidenceSource evidenceSource,
        double expectedRateHz,
        CalibrationRecordV1? preloadedCalibration)
    {
        _sensorRuntime.AddBackend(backend);

        var calMgr = new CalibrationLifecycleManager(identity);
        if (preloadedCalibration is not null && preloadedCalibration.HasValidIntegrity() && preloadedCalibration.MatchesDevice(identity))
        {
            calMgr.BeginCollecting();
            calMgr.SubmitCandidate(new CalibrationOutcome(true, "PRELOADED", preloadedCalibration, preloadedCalibration.Confidence01, Array.Empty<string>()));
        }

        _channels[sensorId] = new BoundChannelState
        {
            Backend = backend,
            DeviceIdentity = identity,
            DiscoveryRecord = discoveryRecord,
            TimeSync = new SensorTimeSynchronizer(new SensorTimeSynchronizerOptions
            {
                ExpectedVehicleId = _vehicleId,
                MaxSampleAgeMs = 3000.0,
                MaxFutureSkewMs = 250.0,
                StuckRunThreshold = 8
            }),
            Calibration = calMgr,
            HealthMonitor = new SensorHealthMonitor(new SensorHealthMonitorOptions
            {
                SensorId = sensorId,
                ExpectedRateHz = expectedRateHz,
                MaxSampleAgeMs = 3000.0,
                MaxPhysicalValue = 5000.0,
                MinPhysicalValue = -5000.0,
                MaxPhysicalRatePerSec = 5000.0
            }),
            EvidenceSource = evidenceSource
        };
    }

    public ValueTask StartAsync(CancellationToken ct = default) => _sensorRuntime.StartAsync(ct);
    public ValueTask StopAsync(CancellationToken ct = default) => _sensorRuntime.StopAsync(ct);

    /// <summary>
    /// Executes one full production Runtime step:
    /// CSharpSensorRuntime.ReadBatchAsync -> SensorTimeSynchronizer -> SensorHealthMonitor
    /// -> GpsImuStateEstimator (Fusion) -> StateAuthorityManager -> HardwareSensorSuiteSnapshotV1.
    /// </summary>
    public async Task<HardwarePipelineTickResult> StepOnceAsync(
        IReadOnlyList<HardwareCommLinkTelemetryV1>? commLinks = null,
        CancellationToken ct = default)
    {
        var nowUtc = _timeSource.UtcNow;
        var rawBatch = await _sensorRuntime.ReadBatchAsync(ct).ConfigureAwait(false);
        var validated = new List<SensorSample>(rawBatch.Count);
        int timeOk = 0;
        int healthOk = 0;

        foreach (var sample in rawBatch)
        {
            if (!_channels.TryGetValue(sample.Sensor.SensorId, out var ch))
                continue;

            string stuckSig = BuildPayloadSignature(sample);
            var tsRes = ch.TimeSync.EvaluateAndAlign(
                sample,
                deviceTimestampUtc: sample.TimestampUtc,
                hostReceiveUtc: nowUtc,
                fusionClockUtc: nowUtc,
                sampleVehicleId: _vehicleId,
                payloadSignatureForStuckCheck: stuckSig);

            ch.LastTimeSync = tsRes;
            if (!tsRes.Accepted || tsRes.SynchronizedSample is null)
                continue;
            timeOk++;

            double scalar = ExtractHealthScalar(sample);
            var healthRes = ch.HealthMonitor.EvaluateObservation(
                sample.Sequence,
                sample.TimestampUtc,
                nowUtc,
                scalar);
            ch.LastHealth = healthRes;
            if (!healthRes.SampleTrustedForFusion)
                continue;

            healthOk++;
            ch.LastSampleUtc = sample.TimestampUtc;
            validated.Add(tsRes.SynchronizedSample.Value);
        }

        // Fusion via production GpsImuStateEstimator (only trusted samples enter fusion!)
        FusedState? fused = null;
        StateUpdateResult? authorityResult = null;
        if (validated.Count > 0)
        {
            var context = new FusionContext(_vehicleId, nowUtc, "map", 3000.0, "hardware_runtime_pipeline");
            fused = _estimator.Fuse(validated, context);
            if (fused is { IsValid: true } f)
            {
                var sourceKind = VehicleStateSourceKind.CSharpEstimator;

                var candidate = new StateUpdateCandidate(
                    CandidateId: Guid.NewGuid().ToString("N"),
                    VehicleId: _vehicleId,
                    TimestampUtc: f.TimestampUtc,
                    Pose: f.Pose,
                    Twist: f.Twist,
                    Attitude: f.Attitude,
                    SourceKind: sourceKind,
                    Confidence: f.Quality.Confidence,
                    FrameId: f.Pose.FrameId,
                    Reason: "HARDWARE_FUSION_UPDATE",
                    InputSampleIds: validated.Select(s => s.SampleId).ToArray(),
                    TraceId: Guid.NewGuid().ToString("N"))
                {
                    TemporalEvidence = f.TemporalEvidence
                };

                authorityResult = _stateAuthority.Evaluate(_authoritativeState, candidate, nowUtc);
                if (authorityResult.Value.Accepted)
                    _authoritativeState = authorityResult.Value.StateAfter;
            }
        }

        var snapshot = BuildTelemetrySnapshot(nowUtc, commLinks);
        return new HardwarePipelineTickResult(
            RawSamplesRead: rawBatch.Count,
            TimingAcceptedCount: timeOk,
            HealthAcceptedCount: healthOk,
            ValidatedSamples: validated,
            FusedState: fused,
            StateAuthorityResult: authorityResult,
            AuthoritativeState: _authoritativeState,
            TelemetrySnapshot: snapshot);
    }

    public HardwareSensorSuiteSnapshotV1 BuildTelemetrySnapshot(
        DateTime nowUtc,
        IReadOnlyList<HardwareCommLinkTelemetryV1>? commLinks = null)
    {
        var sensors = new List<HardwareSensorTelemetryV1>(_channels.Count);
        foreach (var (sensorId, ch) in _channels)
        {
            var snap = ch.Backend.GetHealthSnapshot();
            double ageMs = double.IsFinite(snap.LastSampleAgeMs) ? snap.LastSampleAgeMs : 999_999.0;
            double latencyMs = ch.LastTimeSync is { } ts && double.IsFinite(ts.Metrics.LatencyMs) ? Math.Max(0.0, ts.Metrics.LatencyMs) : 0.0;
            double loss = ch.Backend is HardwareSensorAdapterBase hwBase ? hwBase.GetDiagnosticsSnapshot().PacketLossRate : 0.0;

            var calState = ch.Calibration.State switch
            {
                CalibrationLifecycleState.Active or CalibrationLifecycleState.Approved => HardwareCalibrationStateV1.CalibratedValid,
                CalibrationLifecycleState.Expired => HardwareCalibrationStateV1.Expired,
                CalibrationLifecycleState.Rejected => HardwareCalibrationStateV1.Failed,
                _ => HardwareCalibrationStateV1.Uncalibrated
            };

            var prov = ch.EvidenceSource switch
            {
                HardwareEvidenceSource.SyntheticFixture => HardwareTelemetryProvenanceV1.Simulation,
                HardwareEvidenceSource.PhysicalSensor or HardwareEvidenceSource.HardwareInTheLoop or HardwareEvidenceSource.FieldMeasurement => HardwareTelemetryProvenanceV1.Physical,
                _ => HardwareTelemetryProvenanceV1.Replay
            };

            var level = ch.EvidenceSource switch
            {
                HardwareEvidenceSource.SyntheticFixture => HardwareVerificationLevelV1.L1_SyntheticSimulation,
                HardwareEvidenceSource.SyntheticFileReplay or HardwareEvidenceSource.RecordedPhysicalCapture => HardwareVerificationLevelV1.L2_RecordedCaptureReplay,
                HardwareEvidenceSource.VirtualTransport => HardwareVerificationLevelV1.L3_VirtualSerialLoopback,
                HardwareEvidenceSource.PhysicalSensor => HardwareVerificationLevelV1.L4_PhysicalBenchReadOnly,
                HardwareEvidenceSource.HardwareInTheLoop => HardwareVerificationLevelV1.L5_VehicleBenchNoActuation,
                HardwareEvidenceSource.FieldMeasurement => HardwareVerificationLevelV1.L6_FieldVerified,
                _ => HardwareVerificationLevelV1.L0_Contract
            };

            string? lastErr = !string.IsNullOrWhiteSpace(snap.LastError)
                ? snap.LastError
                : (ch.LastHealth is { SampleTrustedForFusion: false } h && h.Diagnostics.Count > 0 ? h.Diagnostics[0] : null);

            sensors.Add(new HardwareSensorTelemetryV1(
                SchemaVersion: HardwareSensorTelemetryV1.CurrentSchemaVersion,
                SensorName: sensorId,
                SensorKind: ch.Backend.Identity.DataKind.ToString(),
                DeviceId: ch.DeviceIdentity.DeviceId,
                ConnectionType: ch.DeviceIdentity.ConnectionType.ToString(),
                MeasurementFrequencyHz: snap.EffectiveRateHz,
                DataAgeMs: ageMs,
                LatencyMs: latencyMs,
                CalibrationStatus: calState,
                Confidence01: ch.LastHealth?.ReliabilityScore01 ?? (snap.State == SensorHealthState.Offline ? 0.0 : 0.85),
                PacketLossRate: Math.Clamp(loss, 0.0, 1.0),
                LastError: lastErr,
                ProvenanceMode: prov,
                VerificationLevel: level,
                DriverName: ch.DeviceIdentity.DriverName,
                DriverVersion: ch.DeviceIdentity.DriverVersion,
                LifecycleState: snap.State.ToString(),
                UpdatedUtc: new DateTimeOffset(nowUtc, TimeSpan.Zero),
                EvidenceSource: (HardwareEvidenceSourceV1)(int)ch.EvidenceSource));
        }

        long seq = ++_snapshotSequence;
        double simSeconds = Math.Max(0.0, (nowUtc - _startSimUtc).TotalSeconds);
        return new HardwareSensorSuiteSnapshotV1(
            SchemaVersion: HardwareSensorSuiteSnapshotV1.CurrentSchemaVersion,
            VehicleId: _vehicleId,
            GeneratedUtc: new DateTimeOffset(nowUtc, TimeSpan.Zero),
            MotorActuationEnabled: false,
            Sensors: sensors,
            CommunicationLinks: commLinks,
            SessionId: _sessionId,
            Sequence: seq,
            SimTimeSeconds: simSeconds,
            RealWallClockUtc: DateTimeOffset.UtcNow);
    }

    private static string BuildPayloadSignature(SensorSample sample) => sample.Data switch
    {
        GpsSampleData g => $"gps:{g.Latitude:F7},{g.Longitude:F7},{g.AltitudeMeters:F3},{g.SpeedMps:F3}",
        ImuSampleData i => $"imu:{i.Ax:F4},{i.Ay:F4},{i.Az:F4},{i.GzRadSec:F5},{i.YawDeg:F3}",
        DepthSampleData d => $"depth:{d.DepthMeters:F4},{d.PressureKPa:F4}",
        TfminiSReading r => $"tfmini:{r.DistanceMeters:F3},{r.SignalStrength}",
        _ => $"seq:{sample.Sequence}"
    };

    private static double ExtractHealthScalar(SensorSample sample) => sample.Data switch
    {
        GpsSampleData g => g.X ?? g.Latitude ?? 0.0,
        ImuSampleData i => Math.Sqrt(i.Ax * i.Ax + i.Ay * i.Ay + i.Az * i.Az),
        DepthSampleData d => d.DepthMeters,
        TfminiSReading r => r.DistanceMeters,
        _ => 0.0
    };

    public async ValueTask DisposeAsync()
    {
        await _sensorRuntime.StopAsync(CancellationToken.None).ConfigureAwait(false);
    }
}
