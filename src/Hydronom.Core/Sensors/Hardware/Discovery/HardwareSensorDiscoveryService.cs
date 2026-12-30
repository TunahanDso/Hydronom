using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Hardware.Gnss;
using Hydronom.Core.Sensors.Hardware.Imu;

namespace Hydronom.Core.Sensors.Hardware.Discovery;

public enum RecognizedHardwareProtocol
{
    Unknown = 0,
    Nmea0183Gnss = 1,
    WitMotionBinaryImu = 2,
    Bno085UartRvcImu = 3
}

public sealed record KnownUsbDeviceProfile(
    string VendorIdHex,
    string ProductIdHex,
    string VendorName,
    string DeviceFamily,
    SensorDataKind LikelyDataKind,
    int DefaultBaudRate,
    string Notes);

public sealed record ProtocolRecognitionResult(
    RecognizedHardwareProtocol Protocol,
    SensorDataKind DataKind,
    int ValidFramesDetected,
    double Confidence01,
    string Summary);

public sealed record SensorSignalQualityAssessment(
    string SensorId,
    double MeasuredRateHz,
    bool UnitsWithinPhysicalRange,
    double NoiseStd,
    bool IsStationary,
    bool IsStuck,
    double EstimatedClockDriftPpm,
    double DataQualityScore01,
    SensorHealthState RecommendedHealth,
    IReadOnlyList<string> Findings);

/// <summary>
/// P10 Section 4: Platform-independent hardware sensor discovery, USB VID/PID identification,
/// passive byte-stream protocol recognition, and signal quality / health characterization.
/// Never auto-opens unapproved physical OS serial ports.
/// </summary>
public sealed class HardwareSensorDiscoveryService
{
    private static readonly IReadOnlyList<KnownUsbDeviceProfile> KnownUsbCatalog = new[]
    {
        new KnownUsbDeviceProfile("1546", "01A8", "u-blox AG", "u-blox 8/M8 GNSS Receiver", SensorDataKind.Gps, 9600, "Native USB CDC-ACM NMEA/UBX GNSS"),
        new KnownUsbDeviceProfile("1546", "01A9", "u-blox AG", "u-blox 9/F9P GNSS Receiver", SensorDataKind.Gps, 38400, "High-precision RTK/NMEA GNSS"),
        new KnownUsbDeviceProfile("0403", "6001", "FTDI", "FT232R USB-UART Bridge", SensorDataKind.Unknown, 115200, "Common IMU/GNSS/RF USB-serial bridge; protocol probe required"),
        new KnownUsbDeviceProfile("10C4", "EA60", "Silicon Labs", "CP210x USB-UART Bridge", SensorDataKind.Unknown, 115200, "Common LiDAR/GNSS/IMU bridge; protocol probe required"),
        new KnownUsbDeviceProfile("1A86", "7523", "WCH", "CH340 USB-Serial Bridge", SensorDataKind.Unknown, 9600, "Common WitMotion WT901/GNSS USB adapter; protocol probe required"),
        new KnownUsbDeviceProfile("067B", "2303", "Prolific", "PL2303 USB-Serial Bridge", SensorDataKind.Unknown, 9600, "Legacy NMEA GNSS USB-serial bridge"),
        new KnownUsbDeviceProfile("0483", "5740", "STMicroelectronics", "STM32 Virtual COM Port", SensorDataKind.Unknown, 115200, "Embedded sensor/telemetry MCU node"),
        new KnownUsbDeviceProfile("2E8A", "000A", "Raspberry Pi", "RP2040/RP2350 Pico CDC", SensorDataKind.Imu, 115200, "Hydronom Pico BNO085/sensor bridge node")
    };

    public IReadOnlyList<KnownUsbDeviceProfile> GetKnownUsbCatalog() => KnownUsbCatalog;

    public KnownUsbDeviceProfile? LookupUsbDevice(string? vendorIdHex, string? productIdHex)
    {
        if (string.IsNullOrWhiteSpace(vendorIdHex) || string.IsNullOrWhiteSpace(productIdHex))
            return null;

        string vid = NormalizeHex(vendorIdHex);
        string pid = NormalizeHex(productIdHex);
        return KnownUsbCatalog.FirstOrDefault(p =>
            string.Equals(p.VendorIdHex, vid, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.ProductIdHex, pid, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Passively identifies a sensor protocol directly from a raw byte sample (file capture,
    /// virtual serial buffer, or explicitly approved serial capture) using strict checksum validation.
    /// </summary>
    public ProtocolRecognitionResult RecognizeProtocol(ReadOnlySpan<byte> sample)
    {
        if (sample.Length == 0)
            return new ProtocolRecognitionResult(RecognizedHardwareProtocol.Unknown, SensorDataKind.Unknown, 0, 0.0, "Empty byte buffer.");

        int nmeaHits = CountValidNmeaSentences(sample);
        int witHits = CountValidWitMotionFrames(sample);
        int bnoHits = CountValidBno085Frames(sample);

        if (nmeaHits > 0 && nmeaHits >= witHits && nmeaHits >= bnoHits)
        {
            double conf = Math.Min(1.0, 0.65 + 0.1 * nmeaHits);
            return new ProtocolRecognitionResult(
                RecognizedHardwareProtocol.Nmea0183Gnss,
                SensorDataKind.Gps,
                nmeaHits,
                conf,
                $"Recognized NMEA 0183 GNSS stream ({nmeaHits} checksum-verified sentences).");
        }

        if (witHits > 0 && witHits >= bnoHits)
        {
            double conf = Math.Min(1.0, 0.65 + 0.08 * witHits);
            return new ProtocolRecognitionResult(
                RecognizedHardwareProtocol.WitMotionBinaryImu,
                SensorDataKind.Imu,
                witHits,
                conf,
                $"Recognized WitMotion WT901/JY901 binary IMU stream ({witHits} checksum-verified 11-byte packets).");
        }

        if (bnoHits > 0)
        {
            double conf = Math.Min(1.0, 0.70 + 0.1 * bnoHits);
            return new ProtocolRecognitionResult(
                RecognizedHardwareProtocol.Bno085UartRvcImu,
                SensorDataKind.Imu,
                bnoHits,
                conf,
                $"Recognized Bosch/CEVA BNO085 UART-RVC IMU stream ({bnoHits} checksum-verified 19-byte frames).");
        }

        return new ProtocolRecognitionResult(
            RecognizedHardwareProtocol.Unknown,
            SensorDataKind.Unknown,
            0,
            0.0,
            "No recognized checksum-valid sensor protocol found in byte sample.");
    }

    /// <summary>
    /// Characterizes sampling rate, physical range, stationary condition, stuck sensor detection,
    /// noise floor, clock drift (ppm), and recommended health from a window of timestamped scalar readings.
    /// </summary>
    public SensorSignalQualityAssessment AssessSignalWindow(
        string sensorId,
        IReadOnlyList<(DateTime DeviceUtc, DateTime HostUtc, double Value)> samples,
        double minPhysicalRange,
        double maxPhysicalRange,
        double expectedRateHz,
        double stationaryStdThreshold = 0.02,
        int stuckRunLengthThreshold = 10)
    {
        var findings = new List<string>();
        if (samples is null || samples.Count < 3)
        {
            findings.Add("INSUFFICIENT_SAMPLES");
            return new SensorSignalQualityAssessment(
                sensorId, 0.0, false, double.NaN, false, false, 0.0, 0.0, SensorHealthState.Degraded, findings);
        }

        bool rangeOk = true;
        var values = new double[samples.Count];
        var dts = new List<double>(samples.Count - 1);
        int maxIdenticalRun = 1;
        int currentRun = 1;

        for (int i = 0; i < samples.Count; i++)
        {
            double v = samples[i].Value;
            values[i] = v;
            if (!double.IsFinite(v) || v < minPhysicalRange || v > maxPhysicalRange)
                rangeOk = false;

            if (i > 0)
            {
                double dt = (samples[i].HostUtc - samples[i - 1].HostUtc).TotalSeconds;
                if (dt > 1e-6)
                    dts.Add(dt);

                if (BitConverter.DoubleToInt64Bits(v) == BitConverter.DoubleToInt64Bits(values[i - 1]))
                {
                    currentRun++;
                    if (currentRun > maxIdenticalRun) maxIdenticalRun = currentRun;
                }
                else
                {
                    currentRun = 1;
                }
            }
        }

        double meanDt = dts.Count > 0 ? dts.Average() : 0.0;
        double measuredHz = meanDt > 1e-6 ? 1.0 / meanDt : 0.0;

        double mean = values.Where(double.IsFinite).DefaultIfEmpty(0.0).Average();
        double variance = values.Where(double.IsFinite).Sum(x => (x - mean) * (x - mean)) / Math.Max(1, values.Length - 1);
        double std = Math.Sqrt(Math.Max(0.0, variance));

        bool isStuck = samples.Count >= stuckRunLengthThreshold && maxIdenticalRun >= stuckRunLengthThreshold;
        bool isStationary = !isStuck && rangeOk && std <= stationaryStdThreshold;

        // Estimate device-vs-host clock drift in ppm across the window
        double hostSpan = (samples[^1].HostUtc - samples[0].HostUtc).TotalSeconds;
        double devSpan = (samples[^1].DeviceUtc - samples[0].DeviceUtc).TotalSeconds;
        double driftPpm = hostSpan > 0.1 ? ((devSpan - hostSpan) / hostSpan) * 1_000_000.0 : 0.0;

        double quality = 1.0;
        if (!rangeOk) { findings.Add("OUT_OF_PHYSICAL_RANGE"); quality -= 0.5; }
        if (isStuck) { findings.Add($"STUCK_MEASUREMENT(run={maxIdenticalRun})"); quality -= 0.6; }
        if (expectedRateHz > 0 && Math.Abs(measuredHz - expectedRateHz) / expectedRateHz > 0.35)
        {
            findings.Add($"RATE_DEVIATION(measured={measuredHz:F2}Hz,expected={expectedRateHz:F2}Hz)");
            quality -= 0.25;
        }
        if (Math.Abs(driftPpm) > 500.0)
        {
            findings.Add($"HIGH_CLOCK_DRIFT({driftPpm:F1}ppm)");
            quality -= 0.2;
        }

        quality = Math.Clamp(quality, 0.0, 1.0);
        SensorHealthState health =
            (!rangeOk || isStuck) ? SensorHealthState.Failing :
            quality < 0.75 ? SensorHealthState.Degraded :
            SensorHealthState.Healthy;

        return new SensorSignalQualityAssessment(
            sensorId, measuredHz, rangeOk, std, isStationary, isStuck, driftPpm, quality, health, findings);
    }

    private static int CountValidNmeaSentences(ReadOnlySpan<byte> sample)
    {
        string text = Encoding.ASCII.GetString(sample);
        int hits = 0;
        foreach (string line in text.Split('\n'))
        {
            var res = Nmea0183Parser.ParseLine(line);
            if (res.Success && res.Kind != NmeaSentenceKind.Unknown)
                hits++;
        }
        return hits;
    }

    private static int CountValidWitMotionFrames(ReadOnlySpan<byte> sample)
    {
        int hits = 0;
        int i = 0;
        while (i + WitMotionProtocolCodec.FrameLength <= sample.Length)
        {
            if (sample[i] == WitMotionProtocolCodec.HeaderByte &&
                WitMotionProtocolCodec.TryDecodeFrame(sample.Slice(i, WitMotionProtocolCodec.FrameLength), out _, out _))
            {
                hits++;
                i += WitMotionProtocolCodec.FrameLength;
            }
            else
            {
                i++;
            }
        }
        return hits;
    }

    private static int CountValidBno085Frames(ReadOnlySpan<byte> sample)
    {
        int hits = 0;
        int i = 0;
        while (i + Bno085RvcProtocolCodec.FrameLength <= sample.Length)
        {
            if (sample[i] == Bno085RvcProtocolCodec.Header0 &&
                sample[i + 1] == Bno085RvcProtocolCodec.Header1 &&
                Bno085RvcProtocolCodec.TryDecodeFrame(sample.Slice(i, Bno085RvcProtocolCodec.FrameLength), out _, out _))
            {
                hits++;
                i += Bno085RvcProtocolCodec.FrameLength;
            }
            else
            {
                i++;
            }
        }
        return hits;
    }

    private static string NormalizeHex(string raw)
    {
        string s = raw.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            s = s[2..];
        return s.ToUpperInvariant();
    }
}
