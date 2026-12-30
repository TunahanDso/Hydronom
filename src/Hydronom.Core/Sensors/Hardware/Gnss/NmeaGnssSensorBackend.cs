using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Sensors.Common.Capabilities;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Time;

namespace Hydronom.Core.Sensors.Hardware.Gnss;

public sealed record NmeaGnssDriverOptions
{
    public string SensorId { get; init; } = "gnss0";
    public string SourceId { get; init; } = "gnss_nmea0183";
    public string FrameId { get; init; } = "gps_link";
    public double TargetRateHz { get; init; } = 5.0;
    public double? ReferenceLatitudeDeg { get; init; }
    public double? ReferenceLongitudeDeg { get; init; }
    public double ReferenceAltitudeM { get; init; } = 0.0;
    public bool AutoSetReferenceFromFirstFix { get; init; } = true;
    public DateOnly? FallbackUtcDate { get; init; }
    public int MaxReadIterationsPerSample { get; init; } = 32;
}

/// <summary>
/// P10 Section 3: Production NMEA 0183 GNSS driver over platform-independent <see cref="IByteStreamTransport"/>.
/// Runs identically across L2 recorded NMEA capture files, L3 virtual serial pipes, and L4 physical UART/USB serial.
/// Correlates GGA + RMC + GSA + GSV sentences, converts WGS-84 to local ENU, and emits <see cref="SensorSample"/>
/// carrying <see cref="GpsSampleData"/> ready for <c>GpsImuStateEstimator</c> and <c>FusionTemporalEvidence</c>.
/// </summary>
public sealed class NmeaGnssSensorBackend : HardwareSensorAdapterBase
{
    public const string DriverNameValue = "Hydronom.Nmea0183Gnss";
    public const string DriverVersionValue = "1.0.0";

    private readonly NmeaGnssDriverOptions _options;
    private readonly byte[] _rxChunk = new byte[512];
    private readonly List<byte> _lineBuffer = new(512);
    private readonly Queue<string> _pendingLines = new();

    private LocalEnuProjector? _projector;
    private DateOnly? _latestUtcDate;
    private double? _latestSpeedMps;
    private double? _latestCourseDeg;
    private double? _latestGsaHdop;
    private int _latestGsaFixMode;
    private int _latestSatellitesInView;
    private int _gsvMessageCount;

    public LocalEnuProjector? ActiveProjector => _projector;
    public int LatestGsaFixMode => _latestGsaFixMode;
    public int LatestSatellitesInView => _latestSatellitesInView;
    public int GsvMessagesParsed => _gsvMessageCount;

    public NmeaGnssSensorBackend(
        HardwareDeviceIdentity deviceIdentity,
        IByteStreamTransport transport,
        NmeaGnssDriverOptions? options = null,
        ITimeSource? timeSource = null)
        : base(
            identity: SensorIdentity.Create(
                (options ?? new NmeaGnssDriverOptions()).SensorId,
                (options ?? new NmeaGnssDriverOptions()).SourceId,
                SensorDataKind.Gps,
                (options ?? new NmeaGnssDriverOptions()).FrameId,
                "NMEA-0183 GNSS Receiver"),
            deviceIdentity: deviceIdentity,
            transport: transport,
            capabilities: new SensorCapabilitySet(new[]
            {
                SensorCapability.Create("global_position", 0.95, DriverNameValue, (options ?? new NmeaGnssDriverOptions()).FrameId, (options ?? new NmeaGnssDriverOptions()).TargetRateHz),
                SensorCapability.Create("local_position", 0.90, DriverNameValue, "map", (options ?? new NmeaGnssDriverOptions()).TargetRateHz),
                SensorCapability.Create("ground_velocity", 0.85, DriverNameValue, "map", (options ?? new NmeaGnssDriverOptions()).TargetRateHz),
                SensorCapability.Create("utc_time", 0.95, DriverNameValue, (options ?? new NmeaGnssDriverOptions()).FrameId, (options ?? new NmeaGnssDriverOptions()).TargetRateHz)
            }),
            targetRateHz: (options ?? new NmeaGnssDriverOptions()).TargetRateHz,
            timeSource: timeSource,
            calibrationId: "gnss_wgs84_enu_v1",
            calibrationStatus: "ReferenceGeodetic")
    {
        _options = options ?? new NmeaGnssDriverOptions();
        _latestUtcDate = _options.FallbackUtcDate;

        if (_options.ReferenceLatitudeDeg.HasValue && _options.ReferenceLongitudeDeg.HasValue)
        {
            _projector = new LocalEnuProjector(
                _options.ReferenceLatitudeDeg.Value,
                _options.ReferenceLongitudeDeg.Value,
                _options.ReferenceAltitudeM);
        }
    }

    public override async ValueTask<SensorSample?> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!IsOpen)
            return null;

        for (int iter = 0; iter < Math.Max(1, _options.MaxReadIterationsPerSample); iter++)
        {
            string? line = await ReadNextLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
                return null;

            DateTime receiveUtc = TimeSource.UtcNow;
            var parsed = Nmea0183Parser.ParseLine(line);
            if (!parsed.Success)
            {
                if (parsed.ErrorCode.StartsWith("CHECKSUM", StringComparison.Ordinal))
                    RecordChecksumError(parsed.ErrorCode);
                else
                    RecordFramingError(parsed.ErrorCode);
                continue;
            }

            switch (parsed.Kind)
            {
                case NmeaSentenceKind.Rmc when parsed.Rmc is { } rmc:
                    if (rmc.UtcDate.HasValue)
                        _latestUtcDate = rmc.UtcDate.Value;
                    if (rmc.IsActiveValid)
                    {
                        _latestSpeedMps = rmc.SpeedMps;
                        _latestCourseDeg = rmc.CourseOverGroundDeg;
                    }
                    break;

                case NmeaSentenceKind.Gsa when parsed.Gsa is { } gsa:
                    _latestGsaFixMode = gsa.FixMode;
                    if (gsa.Hdop.HasValue)
                        _latestGsaHdop = gsa.Hdop;
                    break;

                case NmeaSentenceKind.Gsv when parsed.Gsv is { } gsv:
                    _latestSatellitesInView = gsv.SatellitesInView;
                    _gsvMessageCount++;
                    break;

                case NmeaSentenceKind.Gga when parsed.Gga is { } gga:
                    return BuildGpsSampleFromGga(gga, receiveUtc);
            }
        }

        return null;
    }

    private SensorSample BuildGpsSampleFromGga(NmeaGgaData gga, DateTime receiveUtc)
    {
        DateTime deviceUtc = ResolveCaptureUtc(gga.UtcTime, receiveUtc);
        // Ensure CaptureUtc <= ReceiveUtc invariant for SensorTiming.HasOrderedUtc
        DateTime captureUtc = deviceUtc <= receiveUtc ? deviceUtc : receiveUtc;
        DateTime publishUtc = TimeSource.UtcNow;
        if (publishUtc < receiveUtc)
            publishUtc = receiveUtc;

        double? x = null, y = null, z = null;
        if (gga.HasMeasuredFix && double.IsFinite(gga.LatitudeDeg) && double.IsFinite(gga.LongitudeDeg))
        {
            if (_projector is null && _options.AutoSetReferenceFromFirstFix)
            {
                _projector = new LocalEnuProjector(
                    gga.LatitudeDeg,
                    gga.LongitudeDeg,
                    gga.AltitudeMeters ?? _options.ReferenceAltitudeM);
            }

            if (_projector is not null)
            {
                var enu = _projector.GeodeticToEnu(gga.LatitudeDeg, gga.LongitudeDeg, gga.AltitudeMeters ?? 0.0);
                x = enu.X;
                y = enu.Y;
                z = enu.Z;
            }
        }

        double? effectiveHdop = gga.Hdop ?? _latestGsaHdop;
        var data = new GpsSampleData(
            Latitude: gga.HasMeasuredFix ? gga.LatitudeDeg : null,
            Longitude: gga.HasMeasuredFix ? gga.LongitudeDeg : null,
            AltitudeMeters: gga.AltitudeMeters,
            X: x,
            Y: y,
            Z: z,
            SpeedMps: _latestSpeedMps,
            CourseDeg: _latestCourseDeg,
            Hdop: effectiveHdop,
            FixType: gga.FixQuality,
            Satellites: gga.SatellitesUsed).Sanitized();

        double confidence = ComputeFixConfidence(gga.FixQuality, gga.SatellitesUsed, effectiveHdop);
        bool validFix = gga.HasMeasuredFix && data.HasGlobalFix && data.IsFinite;

        if (validFix)
            RecordGoodFrame(captureUtc, receiveUtc);
        else
            RecordError($"GNSS_NO_MEASURED_FIX(quality={gga.FixQuality},sats={gga.SatellitesUsed})");

        var diag = GetDiagnosticsSnapshot();
        var timing = SensorTiming.FromCapture(
            captureUtc: captureUtc,
            receiveUtc: receiveUtc,
            publishUtc: publishUtc,
            targetRateHz: TargetRateHz,
            effectiveRateHz: diag.EffectiveRateHz);

        var quality = validFix
            ? SensorQuality.Good(Source.BackendKind, Source.BackendName, simulated: Source.Simulated, confidence: confidence)
                .WithTiming(timing.CaptureAgeMs, diag.LastLatencyMs, TargetRateHz, diag.EffectiveRateHz)
            : SensorQuality.Invalid($"NO_MEASURED_FIX(q={gga.FixQuality})")
                .WithTiming(timing.CaptureAgeMs, diag.LastLatencyMs, TargetRateHz, diag.EffectiveRateHz);

        return SensorSample.Create(
            sensor: Identity,
            source: Source,
            sequence: NextSequence(),
            dataKind: SensorDataKind.Gps,
            data: data,
            quality: quality,
            timing: timing,
            calibrationId: ActiveCalibrationId)
            .WithTags(
                $"protocol:nmea0183",
                $"talker:{gga.Talker}",
                $"fix:{gga.FixQuality}",
                $"device:{DeviceIdentity.DeviceId}",
                $"level:{Transport.VerificationLevel}");
    }

    private DateTime ResolveCaptureUtc(TimeOnly ggaTime, DateTime receiveUtc)
    {
        DateOnly date = _latestUtcDate ?? DateOnly.FromDateTime(receiveUtc);
        return date.ToDateTime(ggaTime, DateTimeKind.Utc);
    }

    private async ValueTask<string?> ReadNextLineAsync(CancellationToken ct)
    {
        while (true)
        {
            if (_pendingLines.Count > 0)
                return _pendingLines.Dequeue();

            int read = await Transport.ReadAsync(_rxChunk, ct).ConfigureAwait(false);
            if (read <= 0)
                return null;

            for (int i = 0; i < read; i++)
            {
                byte b = _rxChunk[i];
                if (b == (byte)'\n')
                {
                    if (_lineBuffer.Count > 0)
                    {
                        string line = Encoding.ASCII.GetString(_lineBuffer.ToArray()).TrimEnd('\r');
                        _lineBuffer.Clear();
                        if (line.Length > 0)
                            _pendingLines.Enqueue(line);
                    }
                }
                else
                {
                    if (_lineBuffer.Count > Nmea0183Parser.MaxSentenceBytes + 8)
                    {
                        _lineBuffer.Clear();
                        RecordFramingError("NMEA_LINE_OVERFLOW");
                        continue;
                    }
                    _lineBuffer.Add(b);
                }
            }
        }
    }

    private static double ComputeFixConfidence(int fixQuality, int satellites, double? hdop)
    {
        double baseConf = fixQuality switch
        {
            4 => 0.99, // RTK Fixed
            5 => 0.92, // RTK Float
            2 => 0.90, // DGPS
            1 => 0.80, // Standard GPS
            _ => 0.0
        };
        if (baseConf <= 0.0) return 0.0;
        if (satellites < 4) baseConf *= 0.5;
        if (hdop is > 2.5) baseConf *= 0.7;
        if (hdop is > 5.0) baseConf *= 0.5;
        return Math.Clamp(baseConf, 0.0, 1.0);
    }
}
