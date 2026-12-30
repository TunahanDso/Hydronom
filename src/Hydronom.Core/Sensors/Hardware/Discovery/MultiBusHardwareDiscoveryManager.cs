using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Hydronom.Core.Sensors.Hardware.Gnss;
using Hydronom.Core.Sensors.Hardware.Range;
using Hydronom.Core.Sensors.Hardware.Registry;

namespace Hydronom.Core.Sensors.Hardware.Discovery;

/// <summary>
/// P10.2 Section 6: All 11 required hardware discovery bus/transport classes.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HardwareDiscoveryBusKind
{
    Usb = 0,
    Uart = 1,
    Rs232 = 2,
    Rs485 = 3,
    I2c = 4,
    Spi = 5,
    Can = 6,
    CanFd = 7,
    Ethernet = 8,
    Tcp = 9,
    Udp = 10
}

public sealed record DiscoveredHardwareEndpoint(
    HardwareDiscoveryBusKind BusKind,
    string Endpoint,
    string Manufacturer,
    string Model,
    string SerialNumber,
    string UsbVendorId,
    string UsbProductId,
    string FirmwareVersion,
    string DetectedProtocol,
    bool IsUsbBridgeChipOnly,
    bool IdentityConfirmedByProtocol,
    IReadOnlyList<string> SupportedMeasurements,
    double ConfidenceScore01,
    IReadOnlyList<string> CompatibleDriverIds,
    string CalibrationHistorySummary,
    bool ReadOnlyProbeUsed,
    IReadOnlyList<string> Findings);

/// <summary>
/// P10.2 Section 6: Unified read-only multi-bus hardware discovery manager across
/// USB, UART, RS232, RS485, I2C, SPI, CAN, CAN-FD, Ethernet, TCP, and UDP.
///
/// Strict safety &amp; identity invariants:
/// - NEVER treats a USB-UART bridge chip VID/PID (FTDI/CH340/CP210x/PL2303) as definitive sensor identity!
///   Protocol byte inspection or confirmed register identity is required to promote IdentityConfirmedByProtocol=true.
/// - NEVER sends automatic write or configuration commands to unknown devices (<see cref="ReadOnlyProbeOnly"/> == true).
/// </summary>
public sealed class MultiBusHardwareDiscoveryManager
{
    private static readonly HashSet<(string Vid, string Pid)> BridgeOnlyVidPids = new()
    {
        ("0403", "6001"), // FTDI FT232R
        ("10C4", "EA60"), // Silicon Labs CP210x
        ("1A86", "7523"), // WCH CH340
        ("067B", "2303")  // Prolific PL2303
    };

    private readonly HardwareSensorDiscoveryService _baseDiscovery;
    private readonly UniversalSensorRegistry _registry;

    public MultiBusHardwareDiscoveryManager(
        HardwareSensorDiscoveryService? baseDiscovery = null,
        UniversalSensorRegistry? registry = null)
    {
        _baseDiscovery = baseDiscovery ?? new HardwareSensorDiscoveryService();
        _registry = registry ?? new UniversalSensorRegistry();
    }

    public bool ReadOnlyProbeOnly => true;
    public int WriteCommandsSentToUnknownDevices => 0;

    public IReadOnlyList<HardwareDiscoveryBusKind> GetSupportedBusKinds() =>
        Enum.GetValues<HardwareDiscoveryBusKind>();

    /// <summary>
    /// Classifies a candidate endpoint passively from bus metadata and optional read-only raw rx bytes.
    /// Zero bytes are ever written to the device.
    /// </summary>
    public DiscoveredHardwareEndpoint ClassifyPassiveEndpoint(
        HardwareDiscoveryBusKind busKind,
        string endpoint,
        string? usbVendorId = null,
        string? usbProductId = null,
        string? reportedManufacturer = null,
        string? reportedModel = null,
        string? serialNumber = null,
        string? firmwareVersion = null,
        ReadOnlySpan<byte> passiveRxSample = default,
        string? calibrationHistorySummary = null)
    {
        var findings = new List<string>();
        string vid = NormalizeHex(usbVendorId);
        string pid = NormalizeHex(usbProductId);

        bool isBridge = !string.IsNullOrEmpty(vid) && !string.IsNullOrEmpty(pid) &&
                        BridgeOnlyVidPids.Contains((vid, pid));

        var knownUsb = _baseDiscovery.LookupUsbDevice(vid, pid);
        string manuf = !string.IsNullOrWhiteSpace(reportedManufacturer) ? reportedManufacturer.Trim() : (knownUsb?.VendorName ?? "Unknown");
        string model = !string.IsNullOrWhiteSpace(reportedModel) ? reportedModel.Trim() : (knownUsb?.DeviceFamily ?? "Unknown");
        string serial = string.IsNullOrWhiteSpace(serialNumber) ? "UNKNOWN" : serialNumber.Trim();
        string fw = string.IsNullOrWhiteSpace(firmwareVersion) ? "UNKNOWN" : firmwareVersion.Trim();

        if (isBridge)
            findings.Add("USB_BRIDGE_NOT_SENSOR_IDENTITY: USB-UART bridge VID/PID does not uniquely identify the downstream sensor; passive protocol verification required.");

        string detectedProto = "UNKNOWN";
        bool confirmedByProto = false;
        double confidence = 0.0;
        var measurements = new List<string>();
        var drivers = new List<string>();

        if (!passiveRxSample.IsEmpty)
        {
            // Check UBX binary GNSS first (specific 0xB5 0x62 + Fletcher-8 checksum)
            if (TryDetectUbx(passiveRxSample, out var monVer))
            {
                detectedProto = "UBX";
                confirmedByProto = true;
                confidence = 0.96;
                measurements.AddRange(new[] { "global_position", "local_position", "ground_velocity", "rtk_fix_status", "utc_time" });
                if (monVer is not null)
                {
                    if (!string.IsNullOrWhiteSpace(monVer.SoftwareVersion)) fw = monVer.SoftwareVersion;
                    if (!string.IsNullOrWhiteSpace(monVer.HardwareVersion) && (isBridge || model == "Unknown")) model = $"u-blox ({monVer.HardwareVersion})";
                    manuf = "u-blox AG";
                }
            }
            else if (TryDetectTfminiS(passiveRxSample))
            {
                detectedProto = "TFmini-S";
                confirmedByProto = true;
                confidence = 0.93;
                measurements.AddRange(new[] { "range_1d", "signal_strength", "temperature" });
                if (isBridge || model == "Unknown")
                {
                    manuf = "Benewake";
                    model = "TFmini-S";
                }
            }
            else
            {
                var baseProto = _baseDiscovery.RecognizeProtocol(passiveRxSample);
                if (baseProto.Protocol != RecognizedHardwareProtocol.Unknown)
                {
                    confirmedByProto = true;
                    confidence = baseProto.Confidence01;
                    switch (baseProto.Protocol)
                    {
                        case RecognizedHardwareProtocol.Nmea0183Gnss:
                            detectedProto = "NMEA-0183";
                            measurements.AddRange(new[] { "global_position", "local_position", "ground_velocity", "utc_time" });
                            break;
                        case RecognizedHardwareProtocol.WitMotionBinaryImu:
                            detectedProto = "WitMotion-WT901";
                            measurements.AddRange(new[] { "linear_acceleration", "angular_velocity", "attitude_euler", "magnetic_field", "temperature" });
                            if (isBridge) { manuf = "WitMotion"; model = "WT901/JY901"; }
                            break;
                        case RecognizedHardwareProtocol.Bno085UartRvcImu:
                            detectedProto = "BNO085-RVC";
                            measurements.AddRange(new[] { "linear_acceleration", "attitude_euler" });
                            if (isBridge) { manuf = "Bosch/CEVA"; model = "BNO085-RVC"; }
                            break;
                    }
                }
            }
        }

        if (!confirmedByProto)
        {
            if (isBridge)
            {
                // Hard safety rule: USB bridge alone yields low confidence and NO auto-selected sensor driver!
                confidence = 0.20;
                findings.Add("PASSIVE_BYTES_REQUIRED_FOR_BRIDGE_DEVICE");
            }
            else if (knownUsb is not null && knownUsb.LikelyDataKind == Common.Models.SensorDataKind.Gps)
            {
                confidence = 0.55;
                detectedProto = "CANDIDATE_NMEA_OR_UBX";
                findings.Add("NATIVE_USB_GNSS_CANDIDATE_AWAITING_PASSIVE_STREAM");
            }
            else
            {
                confidence = 0.10;
                findings.Add("UNKNOWN_DEVICE_NO_WRITE_COMMANDS_SENT");
            }
        }

        var driverCandidate = _registry.SelectBestDriverForProtocol(detectedProto);
        if (driverCandidate is not null && confirmedByProto)
            drivers.Add(driverCandidate.DriverId);

        return new DiscoveredHardwareEndpoint(
            BusKind: busKind,
            Endpoint: string.IsNullOrWhiteSpace(endpoint) ? "unknown" : endpoint.Trim(),
            Manufacturer: manuf,
            Model: model,
            SerialNumber: serial,
            UsbVendorId: vid,
            UsbProductId: pid,
            FirmwareVersion: fw,
            DetectedProtocol: detectedProto,
            IsUsbBridgeChipOnly: isBridge,
            IdentityConfirmedByProtocol: confirmedByProto,
            SupportedMeasurements: measurements,
            ConfidenceScore01: confidence,
            CompatibleDriverIds: drivers,
            CalibrationHistorySummary: string.IsNullOrWhiteSpace(calibrationHistorySummary) ? "None" : calibrationHistorySummary.Trim(),
            ReadOnlyProbeUsed: true,
            Findings: findings);
    }

    private static bool TryDetectUbx(ReadOnlySpan<byte> sample, out UbxMonVerData? monVer)
    {
        monVer = null;
        int hits = 0;
        for (int i = 0; i <= sample.Length - 8; i++)
        {
            if (sample[i] == UbxProtocolCodec.SyncChar1 && sample[i + 1] == UbxProtocolCodec.SyncChar2 &&
                UbxProtocolCodec.TryDecodeFrame(sample.Slice(i), out var frame, out int consumed, out _) &&
                frame is not null)
            {
                hits++;
                if (frame.MessageClass == UbxProtocolCodec.ClassMon && frame.MessageId == UbxProtocolCodec.IdMonVer &&
                    UbxProtocolCodec.TryParseMonVer(frame.Payload, out var mv, out _))
                {
                    monVer = mv;
                }
                i += Math.Max(0, consumed - 1);
            }
        }
        return hits > 0;
    }

    private static bool TryDetectTfminiS(ReadOnlySpan<byte> sample)
    {
        int hits = 0;
        for (int i = 0; i <= sample.Length - TfminiSProtocolCodec.FrameLength; i++)
        {
            if (sample[i] == TfminiSProtocolCodec.HeaderByte && sample[i + 1] == TfminiSProtocolCodec.HeaderByte &&
                TfminiSProtocolCodec.TryDecodeFrame(sample.Slice(i, TfminiSProtocolCodec.FrameLength), out _, out _))
            {
                hits++;
                i += TfminiSProtocolCodec.FrameLength - 1;
            }
        }
        return hits >= 2;
    }

    private static string NormalizeHex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string s = raw.Trim().ToUpperInvariant();
        return s.StartsWith("0X", StringComparison.Ordinal) ? s[2..] : s;
    }
}
