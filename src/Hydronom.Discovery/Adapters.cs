using System.Text;
using Hydronom.Contracts;

namespace Hydronom.Discovery;

public interface IDiscoveryAdapter
{
    TransportKind Transport { get; }
    IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric);
}

internal static class InventoryFactory
{
    public static HardwareInventoryRecord Create(
        TransportKind transport,
        string locator,
        string? identity,
        IdentityStatus status,
        InventoryEvidenceState evidence,
        CatalogDeviceProfile? profile,
        string? hardwareRevision,
        string? firmwareRevision,
        double? rateHz,
        double? quality,
        string? mountId,
        string? busAddress,
        EvidenceProvenanceKind provenance,
        string source,
        string detail,
        string note,
        IReadOnlyList<string>? capabilities = null,
        IReadOnlyList<string>? units = null)
    {
        if (IdentityRules.IsPersistentIdentityForbidden(transport) || status == IdentityStatus.DeclaredChannelOnly)
        {
            identity = null;
            status = IdentityStatus.DeclaredChannelOnly;
            evidence = InventoryEvidenceState.DeclaredChannelOnly;
        }

        if (status is IdentityStatus.Unidentified or IdentityStatus.MissingExpected or IdentityStatus.DeclaredChannelOnly)
            identity = status == IdentityStatus.DeclaredChannelOnly ? null : identity;

        if (status == IdentityStatus.Unidentified)
            identity = null;

        string key = identity is null
            ? IdentityRules.SessionLocatorKey(transport, locator)
            : IdentityRules.IdentifiedKey(identity, transport, busAddress);

        return new HardwareInventoryRecord
        {
            InventoryKey = key,
            DeviceIdentity = identity,
            DeviceType = profile?.DeviceType,
            Vendor = profile?.Vendor,
            Product = profile?.Product,
            HardwareRevision = hardwareRevision,
            FirmwareRevision = firmwareRevision,
            Transport = transport,
            EndpointLocator = locator,
            SupportedCapabilities = capabilities ?? profile?.Capabilities ?? Array.Empty<string>(),
            MeasurementUnits = units ?? profile?.Units ?? Array.Empty<string>(),
            SamplingRateHz = rateHz ?? profile?.NominalRateHz,
            SensorQuality = quality,
            CalibrationStatus = "Uncalibrated",
            Confidence = status == IdentityStatus.Identified ? 0.9 : status == IdentityStatus.DeclaredChannelOnly ? 0.25 : null,
            DiscoveryEvidence = new DiscoveryEvidence(source, detail, false, false),
            Provenance = provenance,
            IdentityStatus = status,
            EvidenceState = evidence,
            MountId = mountId,
            BusAddress = busAddress,
            DiagnosticNote = note
        };
    }
}

public sealed class UsbDiscoveryAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.Usb;

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric)
    {
        var records = new List<HardwareInventoryRecord>();
        foreach (var device in fabric.Usb.Devices)
        {
            var desc = device.GetDeviceDescriptor();
            ushort vid = (ushort)(desc[8] | (desc[9] << 8));
            ushort pid = (ushort)(desc[10] | (desc[11] << 8));
            string? serial = desc[16] == 0 ? null : device.GetSerialString();
            var profile = DeviceCatalog.FromUsb(vid, pid);
            bool bridge = profile?.DeviceType == "UsbSerialBridge";
            IdentityStatus status;
            string? identity;
            if (profile is null || serial is null)
            {
                status = IdentityStatus.Unidentified;
                identity = null;
            }
            else if (!string.IsNullOrWhiteSpace(device.ClaimedSerial) &&
                     !string.Equals(device.ClaimedSerial, serial, StringComparison.Ordinal))
            {
                status = IdentityStatus.IdentityMismatch;
                identity = serial;
            }
            else
            {
                status = IdentityStatus.Identified;
                identity = serial;
            }

            records.Add(InventoryFactory.Create(
                TransportKind.Usb,
                device.Locator,
                identity,
                status,
                status == IdentityStatus.IdentityMismatch ? InventoryEvidenceState.SwappedIdentity :
                status == IdentityStatus.Identified ? InventoryEvidenceState.IdentifiedDevice : InventoryEvidenceState.UnknownNoResponse,
                profile,
                device.HardwareRevision,
                device.FirmwareRevision,
                profile?.NominalRateHz,
                null,
                device.Locator,
                $"vid:{vid:X4}:pid:{pid:X4}",
                EvidenceProvenanceKind.HardwareReported,
                "usb-get-descriptor",
                $"VID={vid:X4} PID={pid:X4} serial={(serial ?? "null")}",
                bridge
                    ? "USB-serial bridge identity is the bridge, not the hidden sensor."
                    : profile is null
                        ? "Unknown USB VID/PID; identity not inferred."
                        : "USB device descriptor parsed."));
        }

        return records;
    }
}

public sealed class UartDiscoveryAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.Uart;
    private static readonly int[] ListenBauds = { 4800, 9600, 115200 };

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric)
    {
        var records = new List<HardwareInventoryRecord>();
        foreach (var port in fabric.UartPorts)
        {
            HardwareInventoryRecord? found = null;
            foreach (int baud in ListenBauds)
            {
                var listen = port.Listen(baud);
                if (!listen.FramingOk)
                    continue;
                if (NmeaCodec.TryParse(listen.Bytes, out var sentence))
                {
                    var profile = DeviceCatalog.FromUartProtocol("NMEA0183");
                    found = InventoryFactory.Create(
                        TransportKind.Uart, port.Locator, null, IdentityStatus.Unidentified,
                        InventoryEvidenceState.UnknownNoResponse, profile, null, null, null, null,
                        port.Locator, $"baud:{baud}", EvidenceProvenanceKind.Measured,
                        "uart-passive-nmea", sentence,
                        "NMEA talker identified by sentence; NMEA does not provide a persistent serial.");
                    break;
                }

                if (UbxCodec.TryParseUniqId(listen.Bytes, out var uid))
                {
                    var profile = DeviceCatalog.FromUartProtocol("UBX");
                    found = InventoryFactory.Create(
                        TransportKind.Uart, port.Locator, uid, IdentityStatus.Identified,
                        InventoryEvidenceState.IdentifiedDevice, profile, null, null, profile?.NominalRateHz, null,
                        port.Locator, $"baud:{baud}", EvidenceProvenanceKind.HardwareReported,
                        "uart-ubx-uniqid", uid,
                        "UBX unique ID parsed from virtual UART frames.");
                    break;
                }
            }

            records.Add(found ?? InventoryFactory.Create(
                TransportKind.Uart, port.Locator, null, IdentityStatus.Unidentified,
                InventoryEvidenceState.UnknownNoResponse, null, null, null, null, null,
                port.Locator, null, EvidenceProvenanceKind.Unknown,
                "uart-passive-listen", "no-valid-frame",
                "No valid NMEA/UBX frame at probed bauds; baud mismatch or unknown protocol."));
        }

        return records;
    }
}

public sealed class I2cDiscoveryAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.I2c;

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric)
    {
        var records = new List<HardwareInventoryRecord>();
        for (byte addr = 0x08; addr <= 0x77; addr++)
        {
            var probe = fabric.I2c.Probe(addr);
            if (!probe.Ack) continue;
            string locator = $"i2c:0x{addr:X2}";
            if (probe.Conflict)
            {
                records.Add(InventoryFactory.Create(
                    TransportKind.I2c, locator, null, IdentityStatus.AddressConflict,
                    InventoryEvidenceState.AddressConflict, null, null, null, null, null,
                    locator, $"0x{addr:X2}", EvidenceProvenanceKind.Unknown,
                    "i2c-address-scan", "conflict",
                    "Two devices ACK the same I2C address."));
                continue;
            }

            byte who = 0;
            bool gotWho = probe.Slave!.TryRead(0x75, out who) || probe.Slave.TryRead(0x0F, out who);
            var profile = gotWho ? DeviceCatalog.FromWhoAmI(who) : null;
            string? identity = gotWho && profile is not null ? $"who:0x{who:X2}@addr:0x{addr:X2}" : null;

            records.Add(InventoryFactory.Create(
                TransportKind.I2c, locator, identity,
                identity is null ? IdentityStatus.Unidentified : IdentityStatus.Identified,
                identity is null ? InventoryEvidenceState.UnknownNoResponse : InventoryEvidenceState.IdentifiedDevice,
                profile, null, null, profile?.NominalRateHz, null, locator, $"0x{addr:X2}",
                gotWho ? EvidenceProvenanceKind.HardwareReported : EvidenceProvenanceKind.Unknown,
                "i2c-who-am-i", gotWho ? $"WHO_AM_I=0x{who:X2}" : "WHO_AM_I unread",
                profile is null ? "Unknown or missing WHO_AM_I; identity left null." : "WHO_AM_I matched catalog."));
        }

        return records;
    }
}

public sealed class SpiDiscoveryAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.Spi;

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric)
    {
        var records = new List<HardwareInventoryRecord>();
        foreach (var device in fabric.Spi.Devices)
        {
            var rx = fabric.Spi.Transfer(device.ChipSelect, new byte[] { 0x8F, 0x00 });
            byte who = rx.Length > 1 ? rx[1] : (byte)0;
            var profile = DeviceCatalog.FromWhoAmI(who);
            string? identity = profile is null ? null : $"who:0x{who:X2}@cs:{device.ChipSelect}";
            records.Add(InventoryFactory.Create(
                TransportKind.Spi, $"spi:{device.ChipSelect}", identity,
                identity is null ? IdentityStatus.Unidentified : IdentityStatus.Identified,
                identity is null ? InventoryEvidenceState.UnknownNoResponse : InventoryEvidenceState.IdentifiedDevice,
                profile, null, null, profile?.NominalRateHz, null, device.ChipSelect, device.ChipSelect,
                profile is null ? EvidenceProvenanceKind.Unknown : EvidenceProvenanceKind.HardwareReported,
                "spi-who-am-i", $"CS={device.ChipSelect} WHO_AM_I=0x{who:X2}",
                profile is null ? "SPI device did not return a catalog WHO_AM_I." : "SPI WHO_AM_I matched catalog."));
        }

        return records;
    }
}

public sealed class CanDiscoveryAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.Can;

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric)
    {
        var records = new List<HardwareInventoryRecord>();
        foreach (var node in fabric.Can.Nodes)
        {
            var frame = fabric.Can.RequestNodeInfo(node.DynamicNodeId);
            string uid = Encoding.ASCII.GetString(frame, 1, 16).Trim();
            int nameLen = frame[17];
            string name = Encoding.ASCII.GetString(frame, 18, nameLen);
            var profile = DeviceCatalog.FromCanName(name);
            string? identity = string.IsNullOrWhiteSpace(uid) ? null : uid;
            if (profile is null)
            {
                // UID is still a persistent hardware identity even if type is unknown.
            }

            records.Add(InventoryFactory.Create(
                TransportKind.Can, $"can:node-{node.DynamicNodeId}", identity,
                identity is null ? IdentityStatus.Unidentified : IdentityStatus.Identified,
                identity is null ? InventoryEvidenceState.UnknownNoResponse : InventoryEvidenceState.IdentifiedDevice,
                profile, node.HardwareRevision, node.FirmwareRevision, profile?.NominalRateHz, null,
                name, $"node:{node.DynamicNodeId}", EvidenceProvenanceKind.HardwareReported,
                "can-get-node-info", $"uid={uid};name={name}",
                "CAN dynamic node ID is a locator; persistent UID is the identity."));
        }

        return records;
    }
}

public sealed class EthernetDiscoveryAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.Ethernet;

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric)
    {
        var records = new List<HardwareInventoryRecord>();
        foreach (var announcement in fabric.Ethernet.Announcements)
        {
            var decoded = VirtualEthernetAnnouncement.Decode(announcement.Encode());
            var profile = DeviceCatalog.FromEthernetService(decoded.Service);
            string? identity = string.IsNullOrWhiteSpace(decoded.Mac) ? null : $"MAC:{decoded.Mac}";
            records.Add(InventoryFactory.Create(
                TransportKind.Ethernet, $"eth:{decoded.Mac}", identity,
                identity is null ? IdentityStatus.Unidentified : IdentityStatus.Identified,
                identity is null ? InventoryEvidenceState.UnknownNoResponse : InventoryEvidenceState.IdentifiedDevice,
                profile, null, null, profile?.NominalRateHz, null, decoded.Service, decoded.Mac,
                EvidenceProvenanceKind.HardwareReported,
                "ethernet-service-announcement", decoded.Service,
                profile is null ? "MAC is identity; service type is unknown." : "Ethernet announcement parsed."));
        }

        return records;
    }
}

public sealed class HydroLinkCapabilityAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.HydroLink;

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric)
    {
        var assembler = new HydroLinkCapabilityPageAssemblerV2();
        foreach (var wire in fabric.HydroLinkPages)
        {
            if (!HydroLinkCapabilityPageV2.TryDecode(wire, out var page) || page is null)
                continue;
            assembler.Ingest(page);
        }

        var records = new List<HardwareInventoryRecord>();
        foreach (var entry in assembler.AllEntries)
        {
            string locator = $"hydrolink:component:{entry.ComponentId}";
            bool actuator = entry.KindCode == 2 || entry.BusCode == 5 || (entry.Flags & 0x02) != 0;
            fabric.HydroLinkHardwareUids.TryGetValue(entry.ComponentId, out var uid);
            string? unit = DeviceCatalog.UnitFromHydroLink(entry.UnitCode);
            double? rate = entry.RateHzX10 == 0 ? null : entry.RateHzX10 / 10.0;
            string kind = DeviceCatalog.HydroLinkKindName(entry.KindCode);
            string? bus = DeviceCatalog.HydroLinkBusName(entry.BusCode);

            if (actuator)
            {
                records.Add(InventoryFactory.Create(
                    TransportKind.HydroLink, locator, null, IdentityStatus.DeclaredChannelOnly,
                    InventoryEvidenceState.DeclaredChannelOnly,
                    new CatalogDeviceProfile("DeclaredPwm", "HydRust", "DeclaredChannel", new[] { "DeclaredChannel" }, Array.Empty<string>(), null),
                    null, null, rate, null, locator, bus, entry.Provenance,
                    "hydrolink-capability-page", $"kind={kind};bus={bus}",
                    "HydroLink actuator/PWM channel is declared only; identity is not inferred."));
                continue;
            }

            string? identity = string.IsNullOrWhiteSpace(uid) ? null : uid;
            var profile = entry.UnitCode == 3
                ? DeviceCatalog.FromWhoAmI(0x68)
                : entry.UnitCode == 1
                    ? DeviceCatalog.FromCanName("hydronom.depth")
                    : null;

            records.Add(InventoryFactory.Create(
                TransportKind.HydroLink, locator, identity,
                identity is null ? IdentityStatus.Unidentified : IdentityStatus.Identified,
                identity is null ? InventoryEvidenceState.RecordedDescription : InventoryEvidenceState.IdentifiedDevice,
                profile, null, null, rate,
                entry.Health == ComponentHealthCodeV1.Healthy ? 1.0 : null,
                locator, bus, entry.Provenance,
                "hydrolink-capability-page",
                $"component={entry.ComponentId};kind={kind};unit={unit ?? "null"};rate={rate?.ToString() ?? "null"}",
                identity is null
                    ? "Capability page parsed; no hardware UID returned."
                    : "Capability page parsed from HydroLinkCapabilityPageV2 wire format.",
                capabilities: new[] { kind },
                units: unit is null ? Array.Empty<string>() : new[] { unit }));
        }

        return records;
    }
}

public sealed class DeclaredChannelAdapter : IDiscoveryAdapter
{
    public TransportKind Transport { get; }
    public DeclaredChannelAdapter(TransportKind transport) => Transport = transport;

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric)
    {
        return fabric.DeclaredChannels
            .Where(c => c.Transport == Transport)
            .Select(c => InventoryFactory.Create(
                c.Transport, c.Locator, null, IdentityStatus.DeclaredChannelOnly,
                InventoryEvidenceState.DeclaredChannelOnly,
                new CatalogDeviceProfile(
                    c.Transport == TransportKind.Pwm ? "DeclaredPwmChannel" : "DeclaredAnalogChannel",
                    "BoardManifest", "DeclaredChannel", new[] { "DeclaredChannel" }, Array.Empty<string>(), null),
                null, null, null, null, c.MountId, c.Locator, EvidenceProvenanceKind.UserDeclared,
                "declared-channel", c.Locator,
                "PWM/analog declaration is not device identity."))
            .ToArray();
    }
}
