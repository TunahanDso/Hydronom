using System;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Sensors.Common.Abstractions;
using Hydronom.Core.Sensors.Common.Capabilities;
using Hydronom.Core.Sensors.Common.Diagnostics;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Time;

namespace Hydronom.Core.Sensors.Hardware;

/// <summary>
/// P10 Section 2: Common platform-independent hardware sensor adapter base.
///
/// Enforces:
/// - Traceable <see cref="HardwareDeviceIdentity"/> (model, serial, driver version, endpoint).
/// - Strict provenance boundary: simulation/replay transports can NEVER emit Physical samples.
/// - Connection lifecycle, bounded reconnection, health monitoring, error &amp; packet-loss counters.
/// - Automatic device replacement detection: if hardware fingerprint changes, calibration is invalidated.
/// </summary>
public abstract class HardwareSensorAdapterBase : ISensorBackend, ISensorSelfTest, IAsyncDisposable
{
    private readonly object _diagGate = new();
    private readonly ITimeSource _timeSource;

    private HardwareDeviceIdentity _deviceIdentity;
    private string _boundCalibrationDeviceFingerprint;
    private string _calibrationId;
    private string _calibrationStatus;
    private bool _deviceReplacementDetected;

    private long _sequence;
    private long _framesParsed;
    private long _checksumErrors;
    private long _framingErrors;
    private int _errorCount;
    private int _consecutiveFailures;
    private string _lastError = string.Empty;
    private DateTime _lastSampleUtc;
    private DateTime _lastGoodSampleUtc;
    private double _effectiveRateHz;
    private double _lastLatencyMs;

    protected HardwareSensorAdapterBase(
        SensorIdentity identity,
        HardwareDeviceIdentity deviceIdentity,
        IByteStreamTransport transport,
        SensorCapabilitySet capabilities,
        double targetRateHz,
        ITimeSource? timeSource = null,
        string calibrationId = "uncalibrated",
        string calibrationStatus = "Uncalibrated")
    {
        ArgumentNullException.ThrowIfNull(deviceIdentity);
        ArgumentNullException.ThrowIfNull(transport);
        deviceIdentity.Validate();

        // STRICT PROVENANCE BOUNDARY (P10 Section 2):
        // Simulated or replay transport can NEVER be stamped as Physical hardware!
        if (transport.TransportProvenance != HardwareDataProvenance.Physical &&
            deviceIdentity.Provenance == HardwareDataProvenance.Physical)
        {
            throw new InvalidOperationException(
                $"PROVENANCE_VIOLATION: Transport '{transport.Endpoint}' has provenance '{transport.TransportProvenance}', " +
                $"so device '{deviceIdentity.DeviceId}' cannot be declared Physical.");
        }

        if (targetRateHz <= 0 || !double.IsFinite(targetRateHz))
            throw new ArgumentOutOfRangeException(nameof(targetRateHz), "TargetRateHz must be finite and positive.");

        Identity = identity.Sanitized();
        _deviceIdentity = deviceIdentity;
        _boundCalibrationDeviceFingerprint = deviceIdentity.FingerprintSha256;
        Transport = transport;
        Capabilities = capabilities.Sanitized();
        TargetRateHz = targetRateHz;
        _timeSource = timeSource ?? SystemTimeSource.Shared;
        _calibrationId = string.IsNullOrWhiteSpace(calibrationId) ? "uncalibrated" : calibrationId.Trim();
        _calibrationStatus = string.IsNullOrWhiteSpace(calibrationStatus) ? "Uncalibrated" : calibrationStatus.Trim();

        Source = BuildSourceInfo(deviceIdentity, transport);
    }

    public SensorIdentity Identity { get; }
    public SensorSourceInfo Source { get; private set; }
    public SensorCapabilitySet Capabilities { get; }
    public IByteStreamTransport Transport { get; }
    public double TargetRateHz { get; }
    public bool IsOpen => Transport.IsOpen;
    public HardwareDeviceIdentity DeviceIdentity { get { lock (_diagGate) return _deviceIdentity; } }
    public bool DeviceReplacementDetected { get { lock (_diagGate) return _deviceReplacementDetected; } }
    public string ActiveCalibrationId { get { lock (_diagGate) return _calibrationId; } }
    public string ActiveCalibrationStatus { get { lock (_diagGate) return _calibrationStatus; } }
    protected ITimeSource TimeSource => _timeSource;

    /// <summary>
    /// Validates a newly observed hardware identity (e.g., after USB reconnect).
    /// If the fingerprint changed, flags <see cref="DeviceReplacementDetected"/> and immediately
    /// invalidates the prior calibration so old offsets are NEVER reused on a different physical sensor!
    /// </summary>
    public bool NotifyObservedDeviceIdentity(HardwareDeviceIdentity observed)
    {
        ArgumentNullException.ThrowIfNull(observed);
        observed.Validate();

        if (Transport.TransportProvenance != HardwareDataProvenance.Physical &&
            observed.Provenance == HardwareDataProvenance.Physical)
        {
            throw new InvalidOperationException("PROVENANCE_VIOLATION: Non-physical transport cannot claim Physical identity.");
        }

        lock (_diagGate)
        {
            if (!_deviceIdentity.IsSamePhysicalUnit(observed))
            {
                _deviceIdentity = observed;
                _deviceReplacementDetected = true;
                _calibrationId = "invalidated_device_replaced";
                _calibrationStatus = "InvalidatedDeviceReplaced";
                _lastError = "DEVICE_REPLACEMENT_DETECTED_CALIBRATION_INVALIDATED";
                Source = BuildSourceInfo(observed, Transport);
                OnDeviceReplaced(observed);
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Binds a validated calibration profile ONLY if its device fingerprint matches the active hardware unit.
    /// </summary>
    public bool TryBindCalibration(string calibrationId, string calibrationStatus, string targetDeviceFingerprintSha256)
    {
        if (string.IsNullOrWhiteSpace(calibrationId) || string.IsNullOrWhiteSpace(targetDeviceFingerprintSha256))
            return false;

        lock (_diagGate)
        {
            if (!string.Equals(_deviceIdentity.FingerprintSha256, targetDeviceFingerprintSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                _lastError = "CALIBRATION_DEVICE_FINGERPRINT_MISMATCH";
                return false;
            }

            _boundCalibrationDeviceFingerprint = targetDeviceFingerprintSha256.Trim();
            _calibrationId = calibrationId.Trim();
            _calibrationStatus = string.IsNullOrWhiteSpace(calibrationStatus) ? "Verified" : calibrationStatus.Trim();
            _deviceReplacementDetected = false;
            return true;
        }
    }

    protected virtual void OnDeviceReplaced(HardwareDeviceIdentity newIdentity) { }

    public virtual async ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        await Transport.OpenAsync(cancellationToken).ConfigureAwait(false);
        lock (_diagGate)
        {
            _consecutiveFailures = 0;
        }
    }

    public virtual ValueTask CloseAsync(CancellationToken cancellationToken = default) =>
        Transport.CloseAsync(cancellationToken);

    public async ValueTask<bool> TryReconnectAsync(int maxAttempts = 3, int delayMs = 25, CancellationToken cancellationToken = default)
    {
        for (int attempt = 1; attempt <= Math.Max(1, maxAttempts); attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await CloseAsync(cancellationToken).ConfigureAwait(false);
                await OpenAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                RecordError($"RECONNECT_ATTEMPT_{attempt}_FAILED:{ex.Message}");
                if (attempt < maxAttempts && delayMs > 0)
                    await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
            }
        }
        return false;
    }

    public abstract ValueTask<SensorSample?> ReadAsync(CancellationToken cancellationToken = default);

    public ValueTask<SensorHealthSnapshot> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(GetHealthSnapshot());
    }

    public SensorHealthSnapshot GetHealthSnapshot()
    {
        var nowUtc = _timeSource.UtcNow;
        lock (_diagGate)
        {
            double ageMs = _lastGoodSampleUtc == default
                ? double.PositiveInfinity
                : Math.Max(0.0, (nowUtc - _lastGoodSampleUtc).TotalMilliseconds);

            SensorHealthState state;
            if (!Transport.IsOpen)
                state = SensorHealthState.Offline;
            else if (_consecutiveFailures >= 5)
                state = SensorHealthState.Failing;
            else if (Transport.TransportProvenance == HardwareDataProvenance.Replay)
                state = _framesParsed > 0 ? SensorHealthState.Replay : SensorHealthState.Degraded;
            else if (Transport.TransportProvenance == HardwareDataProvenance.Simulation)
                state = SensorHealthState.Simulated;
            else if (_lastGoodSampleUtc == default || ageMs > Math.Max(2000.0, 5000.0 / TargetRateHz))
                state = SensorHealthState.Stale;
            else if (_deviceReplacementDetected || _consecutiveFailures > 0)
                state = SensorHealthState.Degraded;
            else
                state = SensorHealthState.Healthy;

            return new SensorHealthSnapshot(
                SensorId: Identity.SensorId,
                SourceId: Identity.SourceId,
                DataKind: Identity.DataKind,
                State: state,
                TimestampUtc: nowUtc,
                LastSampleUtc: _lastSampleUtc,
                LastGoodSampleUtc: _lastGoodSampleUtc,
                LastSampleAgeMs: ageMs,
                EffectiveRateHz: _effectiveRateHz,
                TargetRateHz: TargetRateHz,
                ErrorCount: _errorCount,
                ConsecutiveFailureCount: _consecutiveFailures,
                LastError: _lastError,
                BackendKind: Source.BackendKind,
                BackendName: Source.BackendName,
                Simulated: Source.Simulated,
                Replay: Source.Replay,
                Summary: $"{_deviceIdentity.DriverName} v{_deviceIdentity.DriverVersion} ({Transport.VerificationLevel}, {Transport.TransportProvenance}) frames={_framesParsed} err={_errorCount}"
            ).Sanitized();
        }
    }

    public HardwareAdapterDiagnostics GetDiagnosticsSnapshot()
    {
        var nowUtc = _timeSource.UtcNow;
        lock (_diagGate)
        {
            long totalAttempts = _framesParsed + _checksumErrors + _framingErrors;
            double lossRate = totalAttempts > 0
                ? (double)(_checksumErrors + _framingErrors) / totalAttempts
                : 0.0;
            double ageMs = _lastGoodSampleUtc == default
                ? double.PositiveInfinity
                : Math.Max(0.0, (nowUtc - _lastGoodSampleUtc).TotalMilliseconds);

            return new HardwareAdapterDiagnostics(
                SensorId: Identity.SensorId,
                DeviceId: _deviceIdentity.DeviceId,
                DeviceFingerprintSha256: _deviceIdentity.FingerprintSha256,
                DriverName: _deviceIdentity.DriverName,
                DriverVersion: _deviceIdentity.DriverVersion,
                ConnectionType: Transport.ConnectionType,
                Endpoint: Transport.Endpoint,
                Provenance: Transport.TransportProvenance,
                VerificationLevel: Transport.VerificationLevel,
                IsOpen: Transport.IsOpen,
                DeviceReplacementDetected: _deviceReplacementDetected,
                FramesParsed: _framesParsed,
                ChecksumErrors: _checksumErrors,
                FramingErrors: _framingErrors,
                ReconnectCount: Transport.ReconnectCount,
                PacketLossRate: lossRate,
                EffectiveRateHz: _effectiveRateHz,
                LastLatencyMs: _lastLatencyMs,
                LastDataAgeMs: ageMs,
                CalibrationId: _calibrationId,
                CalibrationStatus: _calibrationStatus,
                LastError: _lastError,
                SnapshotUtc: nowUtc);
        }
    }

    public virtual ValueTask<SensorSelfTestResult> RunSelfTestAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diag = GetDiagnosticsSnapshot();
        if (!diag.IsOpen)
            return ValueTask.FromResult(SensorSelfTestResult.Fail("TRANSPORT_CLOSED", $"Transport '{diag.Endpoint}' is not open."));
        if (diag.DeviceReplacementDetected)
            return ValueTask.FromResult(SensorSelfTestResult.Fail("DEVICE_REPLACED_UNCALIBRATED", "Hardware identity changed; recalibration required."));
        if (diag.FramesParsed == 0)
            return ValueTask.FromResult(SensorSelfTestResult.Fail("NO_VALID_FRAMES", "No valid frames parsed from transport yet."));
        if (diag.PacketLossRate > 0.25)
            return ValueTask.FromResult(SensorSelfTestResult.Fail("EXCESSIVE_PACKET_LOSS", $"Packet loss rate {diag.PacketLossRate:P1} exceeds 25%."));
        return ValueTask.FromResult(SensorSelfTestResult.Pass(
            $"Driver {diag.DriverName} v{diag.DriverVersion} verified at {diag.VerificationLevel} ({diag.FramesParsed} frames, loss={diag.PacketLossRate:P2})."));
    }

    protected long NextSequence() => Interlocked.Increment(ref _sequence);

    protected void RecordGoodFrame(DateTime captureUtc, DateTime receiveUtc)
    {
        lock (_diagGate)
        {
            if (_lastGoodSampleUtc != default)
            {
                double dt = (captureUtc - _lastGoodSampleUtc).TotalSeconds;
                if (dt > 1e-4 && dt < 60.0)
                {
                    double instHz = 1.0 / dt;
                    _effectiveRateHz = _effectiveRateHz <= 0.0 ? instHz : (0.7 * _effectiveRateHz + 0.3 * instHz);
                }
            }
            _framesParsed++;
            _lastSampleUtc = receiveUtc;
            _lastGoodSampleUtc = captureUtc;
            _lastLatencyMs = Math.Max(0.0, (receiveUtc - captureUtc).TotalMilliseconds);
            _consecutiveFailures = 0;
        }
    }

    protected void RecordChecksumError(string reason)
    {
        lock (_diagGate)
        {
            _checksumErrors++;
            _errorCount++;
            _consecutiveFailures++;
            _lastError = reason;
        }
    }

    protected void RecordFramingError(string reason)
    {
        lock (_diagGate)
        {
            _framingErrors++;
            _errorCount++;
            _consecutiveFailures++;
            _lastError = reason;
        }
    }

    protected void RecordError(string reason)
    {
        lock (_diagGate)
        {
            _errorCount++;
            _consecutiveFailures++;
            _lastError = reason;
        }
    }

    private static SensorSourceInfo BuildSourceInfo(HardwareDeviceIdentity id, IByteStreamTransport transport)
    {
        if (transport.TransportProvenance == HardwareDataProvenance.Replay)
        {
            return new SensorSourceInfo(
                BackendKind: SensorBackendKind.Replay,
                RuntimeMode: SensorRuntimeMode.Replay,
                BackendName: $"{id.DriverName}@{id.DriverVersion}",
                Transport: transport.ConnectionType.ToString(),
                Endpoint: transport.Endpoint,
                Simulated: false,
                Replay: true,
                External: false,
                TraceSource: "HardwareReplayDriver");
        }

        if (transport.TransportProvenance == HardwareDataProvenance.Simulation)
        {
            return new SensorSourceInfo(
                BackendKind: SensorBackendKind.Sim,
                RuntimeMode: SensorRuntimeMode.Simulation,
                BackendName: $"{id.DriverName}@{id.DriverVersion}",
                Transport: transport.ConnectionType.ToString(),
                Endpoint: transport.Endpoint,
                Simulated: true,
                Replay: false,
                External: false,
                TraceSource: "HardwareVirtualSimDriver");
        }

        var backendKind = transport.ConnectionType switch
        {
            SensorConnectionType.Serial or SensorConnectionType.UsbSerial or SensorConnectionType.Uart => SensorBackendKind.Serial,
            SensorConnectionType.I2c => SensorBackendKind.I2c,
            SensorConnectionType.Spi => SensorBackendKind.Spi,
            SensorConnectionType.Can => SensorBackendKind.Can,
            SensorConnectionType.NetworkTcp or SensorConnectionType.NetworkUdp => SensorBackendKind.Network,
            _ => SensorBackendKind.RealHardware
        };

        return SensorSourceInfo.Real(
            backendKind: backendKind,
            backendName: $"{id.DriverName}@{id.DriverVersion}",
            transport: transport.ConnectionType.ToString(),
            endpoint: transport.Endpoint);
    }

    public virtual ValueTask DisposeAsync() => Transport.DisposeAsync();
}
