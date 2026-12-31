using Hydronom.Contracts;

namespace Hydronom.Discovery;

public interface IDiscoveryAdapter
{
    TransportKind Transport { get; }
    IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric, DiscoveryManifest manifest);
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
        double? protocolRateHz,
        double? quality,
        string? mountId,
        string? busAddress,
        EvidenceProvenanceKind provenance,
        string source,
        string detail,
        string note,
        DataOrigin origin = DataOrigin.SimulatedVirtual,
        IReadOnlyList<string>? capabilities = null,
        IReadOnlyList<string>? units = null)
    {
        if (IdentityRules.IsPersistentIdentityForbidden(transport) || status == IdentityStatus.DeclaredChannelOnly)
        {
            identity = null;
            status = IdentityStatus.DeclaredChannelOnly;
            evidence = InventoryEvidenceState.DeclaredChannelOnly;
        }

        if (status is IdentityStatus.Unidentified or IdentityStatus.TypeIdentified or IdentityStatus.MissingExpected or IdentityStatus.DeclaredChannelOnly or IdentityStatus.AddressConflict)
            identity = status == IdentityStatus.IdentityMismatch ? identity : (status == IdentityStatus.Identified ? identity : null);

        if (status == IdentityStatus.IdentityMismatch && string.IsNullOrWhiteSpace(identity))
            status = IdentityStatus.Unidentified;

        string key = identity is not null
            ? IdentityRules.IdentifiedKey(identity, transport, mountId ?? locator)
            : status == IdentityStatus.TypeIdentified
                ? IdentityRules.TypeIdentifiedKey(transport, locator)
                : IdentityRules.SessionLocatorKey(transport, locator);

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
            SamplingRateHz = protocolRateHz,
            SamplingRateSource = protocolRateHz is null ? SamplingRateSource.Unmeasured : SamplingRateSource.ProtocolReported,
            CatalogNominalRateHz = profile?.NominalRateHz,
            SensorQuality = quality,
            CalibrationStatus = "Uncalibrated",
            Confidence = status == IdentityStatus.Identified ? 0.9 : status == IdentityStatus.TypeIdentified ? 0.55 : status == IdentityStatus.DeclaredChannelOnly ? 0.25 : null,
            DiscoveryEvidence = new DiscoveryEvidence(source, detail, false, false),
            Provenance = provenance,
            IdentityStatus = status,
            EvidenceState = evidence,
            MountId = mountId ?? locator,
            BusAddress = busAddress,
            DiagnosticNote = note,
            Origin = origin
        };
    }
}

public sealed class UsbDiscoveryAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.Usb;

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric, DiscoveryManifest manifest)
    {
        var records = new List<HardwareInventoryRecord>();
        foreach (var device in fabric.Usb.Devices)
        {
            var desc = device.GetDeviceDescriptor();
            if (!UsbDescriptorParser.TryParseDevice(desc, out ushort vid, out ushort pid, out byte iSerial, out byte iHw, out byte iFw))
            {
                records.Add(InventoryFactory.Create(
                    TransportKind.Usb, device.Port, null, IdentityStatus.Unidentified,
                    InventoryEvidenceState.RespondingUnidentified, null, null, null, null, null,
                    device.Port, device.Port, EvidenceProvenanceKind.Unknown,
                    "usb-get-descriptor", "malformed",
                    "USB device descriptor was malformed."));
                continue;
            }

            string? serial = iSerial == 0 ? null : UsbDescriptorParser.TryParseString(device.GetStringDescriptor(iSerial));
            string? hw = iHw == 0 ? null : UsbDescriptorParser.TryParseString(device.GetStringDescriptor(iHw));
            string? fw = iFw == 0 ? null : UsbDescriptorParser.TryParseString(device.GetStringDescriptor(iFw));
            var profile = DeviceCatalog.FromUsb(vid, pid);
            bool bridge = profile?.DeviceType == "UsbSerialBridge";
            IdentityStatus status;
            string? identity;
            if (profile is null || serial is null)
            {
                status = profile is null && serial is null ? IdentityStatus.Unidentified : IdentityStatus.TypeIdentified;
                if (profile is null)
                    status = IdentityStatus.Unidentified;
                identity = null;
            }
            else if (manifest.ExpectedUsbSerialByPort.TryGetValue(device.Port, out var expected) &&
                     !string.Equals(expected, serial, StringComparison.Ordinal))
            {
                status = IdentityStatus.IdentityMismatch;
                identity = serial;
            }
            else
            {
                status = IdentityStatus.Identified;
                identity = serial;
            }

            var evidence = status switch
            {
                IdentityStatus.IdentityMismatch => InventoryEvidenceState.SwappedIdentity,
                IdentityStatus.Identified => InventoryEvidenceState.IdentifiedDevice,
                IdentityStatus.TypeIdentified => InventoryEvidenceState.TypeIdentified,
                _ => InventoryEvidenceState.RespondingUnidentified
            };

            records.Add(InventoryFactory.Create(
                TransportKind.Usb, device.Port, identity, status, evidence, profile, hw, fw, null, null,
                device.Port, device.Port, EvidenceProvenanceKind.HardwareReported,
                "usb-get-descriptor",
                $"VID={vid:X4} PID={pid:X4} serial={(serial ?? "null")}",
                bridge
                    ? "USB-serial bridge identity is the bridge, not the hidden sensor."
                    : profile is null
                        ? "Unknown USB VID/PID; identity not inferred."
                        : "USB device and string descriptors parsed from the wire."));
        }

        return records;
    }
}

public sealed class UartDiscoveryAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.Uart;
    private static readonly int[] ListenBauds = { 4800, 9600, 115200 };

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric, DiscoveryManifest manifest)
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
                    found = InventoryFactory.Create(
                        TransportKind.Uart, port.Locator, null, IdentityStatus.TypeIdentified,
                        InventoryEvidenceState.TypeIdentified, DeviceCatalog.FromUartProtocol("NMEA0183"),
                        null, null, null, null, port.Locator, $"baud:{baud}", EvidenceProvenanceKind.Measured,
                        "uart-passive-nmea", sentence,
                        "NMEA talker identified by sentence; NMEA does not provide a persistent serial.");
                    break;
                }

                if (UbxCodec.TryParseUniqId(listen.Bytes, out var uid))
                {
                    found = InventoryFactory.Create(
                        TransportKind.Uart, port.Locator, uid, IdentityStatus.Identified,
                        InventoryEvidenceState.IdentifiedDevice, DeviceCatalog.FromUartProtocol("UBX"),
                        null, null, null, null, port.Locator, $"baud:{baud}", EvidenceProvenanceKind.HardwareReported,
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

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric, DiscoveryManifest manifest)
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
            string? uid = I2cUidReader.TryReadUid(probe.Slave);
            IdentityStatus status;
            InventoryEvidenceState evidence;
            string? identity;
            if (!string.IsNullOrWhiteSpace(uid))
            {
                identity = uid;
                status = IdentityStatus.Identified;
                evidence = InventoryEvidenceState.IdentifiedDevice;
            }
            else if (profile is not null)
            {
                identity = null;
                status = IdentityStatus.TypeIdentified;
                evidence = InventoryEvidenceState.TypeIdentified;
            }
            else
            {
                identity = null;
                status = IdentityStatus.Unidentified;
                evidence = InventoryEvidenceState.RespondingUnidentified;
            }

            records.Add(InventoryFactory.Create(
                TransportKind.I2c, locator, identity, status, evidence, profile, null, null, null, null,
                locator, $"0x{addr:X2}",
                gotWho ? EvidenceProvenanceKind.HardwareReported : EvidenceProvenanceKind.Unknown,
                "i2c-who-am-i",
                $"WHO_AM_I={(gotWho ? $"0x{who:X2}" : "unread")};uid={(uid ?? "null")}",
                uid is null
                    ? "WHO_AM_I plus address is not a per-unit identity."
                    : "Per-unit UID read from I2C registers."));
        }

        return records;
    }
}

public sealed class SpiDiscoveryAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.Spi;

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric, DiscoveryManifest manifest)
    {
        var records = new List<HardwareInventoryRecord>();
        foreach (var device in fabric.Spi.Devices)
        {
            var rx = fabric.Spi.Transfer(device.ChipSelect, new byte[] { 0x8F, 0x00 });
            byte who = rx.Length > 1 ? rx[1] : (byte)0;
            var profile = DeviceCatalog.FromWhoAmI(who);
            string? uid = SpiUidReader.TryReadUid(fabric.Spi, device.ChipSelect);
            IdentityStatus status = !string.IsNullOrWhiteSpace(uid)
                ? IdentityStatus.Identified
                : profile is not null ? IdentityStatus.TypeIdentified : IdentityStatus.Unidentified;
            var evidence = status == IdentityStatus.Identified
                ? InventoryEvidenceState.IdentifiedDevice
                : status == IdentityStatus.TypeIdentified
                    ? InventoryEvidenceState.TypeIdentified
                    : InventoryEvidenceState.RespondingUnidentified;
            records.Add(InventoryFactory.Create(
                TransportKind.Spi, $"spi:{device.ChipSelect}", uid, status, evidence, profile, null, null, null, null,
                device.ChipSelect, device.ChipSelect,
                profile is null ? EvidenceProvenanceKind.Unknown : EvidenceProvenanceKind.HardwareReported,
                "spi-who-am-i", $"CS={device.ChipSelect} WHO_AM_I=0x{who:X2} uid={(uid ?? "null")}",
                uid is null ? "SPI WHO_AM_I plus chip-select is not a per-unit identity." : "SPI per-unit UID read."));
        }

        return records;
    }
}

public sealed class CanDiscoveryAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.Can;

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric, DiscoveryManifest manifest)
    {
        var records = new List<HardwareInventoryRecord>();
        foreach (var node in fabric.Can.Nodes)
        {
            var frame = fabric.Can.RequestNodeInfo(node.DynamicNodeId);
            if (frame is null || !CanFrameParser.TryParseNodeInfo(frame, out var info) || info is null)
            {
                records.Add(InventoryFactory.Create(
                    TransportKind.Can, $"can:mount-{node.DynamicNodeId}", null, IdentityStatus.Unidentified,
                    InventoryEvidenceState.RespondingUnidentified, null, null, null, null, null,
                    $"can:mount-{node.DynamicNodeId}", null, EvidenceProvenanceKind.Unknown,
                    "can-get-node-info", "malformed",
                    "CAN GetNodeInfo frame was malformed."));
                continue;
            }

            var profile = DeviceCatalog.FromCanName(info.Name);
            string? identity = string.IsNullOrWhiteSpace(info.Uid) ? null : info.Uid;
            string locator = identity is null ? $"can:anon-{info.Name}" : $"can:uid:{identity}";
            records.Add(InventoryFactory.Create(
                TransportKind.Can, locator, identity,
                identity is null ? IdentityStatus.Unidentified : IdentityStatus.Identified,
                identity is null ? InventoryEvidenceState.RespondingUnidentified : InventoryEvidenceState.IdentifiedDevice,
                profile, info.HardwareRevision, info.FirmwareRevision, null, null,
                locator, identity, EvidenceProvenanceKind.HardwareReported,
                "can-get-node-info", $"uid={info.Uid};name={info.Name};dyn={info.DynamicNodeId}",
                "CAN dynamic node ID is not part of the inventory key; persistent UID is the identity."));
        }

        foreach (var bad in fabric.MalformedCanFrames)
        {
            if (!CanFrameParser.TryParseNodeInfo(bad, out _))
            {
                records.Add(InventoryFactory.Create(
                    TransportKind.Can, "can:malformed", null, IdentityStatus.Unidentified,
                    InventoryEvidenceState.RespondingUnidentified, null, null, null, null, null,
                    "can:malformed", null, EvidenceProvenanceKind.Unknown,
                    "can-get-node-info", "malformed",
                    "CAN frame rejected without throwing."));
            }
        }

        return records;
    }
}

public sealed class EthernetDiscoveryAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.Ethernet;

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric, DiscoveryManifest manifest)
    {
        var records = new List<HardwareInventoryRecord>();
        foreach (var announcement in fabric.Ethernet.Announcements)
        {
            if (!VirtualEthernetAnnouncement.TryDecode(announcement.Encode(), out var decoded) || decoded is null)
                continue;
            var profile = DeviceCatalog.FromEthernetService(decoded.Service);
            string? identity = string.IsNullOrWhiteSpace(decoded.Mac) ? null : $"MAC:{decoded.Mac}";
            records.Add(InventoryFactory.Create(
                TransportKind.Ethernet, $"eth:{decoded.Mac}", identity,
                identity is null ? IdentityStatus.Unidentified : IdentityStatus.Identified,
                identity is null ? InventoryEvidenceState.RespondingUnidentified : InventoryEvidenceState.IdentifiedDevice,
                profile, null, null, null, null, decoded.Service, decoded.Mac,
                EvidenceProvenanceKind.HardwareReported,
                "ethernet-service-announcement", decoded.Service,
                profile is null ? "MAC is identity; service type is unknown." : "Ethernet announcement parsed."));
        }

        foreach (var bad in fabric.MalformedEthernetFrames)
        {
            if (!VirtualEthernetAnnouncement.TryDecode(bad, out _))
            {
                records.Add(InventoryFactory.Create(
                    TransportKind.Ethernet, "eth:malformed", null, IdentityStatus.Unidentified,
                    InventoryEvidenceState.RespondingUnidentified, null, null, null, null, null,
                    "eth:malformed", null, EvidenceProvenanceKind.Unknown,
                    "ethernet-service-announcement", "malformed",
                    "Ethernet announcement rejected without throwing."));
            }
        }

        return records;
    }
}

public sealed class HydroLinkCapabilityAdapter : IDiscoveryAdapter
{
    public TransportKind Transport => TransportKind.HydroLink;

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric, DiscoveryManifest manifest)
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
            bool actuator = entry.KindCode == HydroLinkCapabilityCodes.KindActuatorChannel
                || entry.BusCode == HydroLinkCapabilityCodes.BusPwm
                || (entry.Flags & HydroLinkCapabilityCodes.FlagChannelOnlyUnverifiedLoad) != 0;
            string? unit = HydroLinkCapabilityCodes.UnitName(entry.UnitCode);
            double? rate = entry.RateHzX10 == 0 ? null : entry.RateHzX10 / 10.0;
            string kind = HydroLinkCapabilityCodes.KindName(entry.KindCode);
            string? bus = HydroLinkCapabilityCodes.BusName(entry.BusCode);

            if (actuator)
            {
                records.Add(InventoryFactory.Create(
                    TransportKind.HydroLink, locator, null, IdentityStatus.DeclaredChannelOnly,
                    InventoryEvidenceState.DeclaredChannelOnly,
                    new CatalogDeviceProfile("ActuatorChannel", null, null, new[] { "DeclaredChannel" }, Array.Empty<string>(), null),
                    null, null, rate, null, locator, bus, entry.Provenance,
                    "hydrolink-capability-page", $"kind={kind};bus={bus}",
                    "HydroLink actuator/PWM channel is declared only; identity is not inferred.",
                    DataOrigin.RecordedDescription));
                continue;
            }

            records.Add(InventoryFactory.Create(
                TransportKind.HydroLink, locator, null, IdentityStatus.TypeIdentified,
                InventoryEvidenceState.RecordedDescription,
                new CatalogDeviceProfile(kind, null, null, new[] { kind }, unit is null ? Array.Empty<string>() : new[] { unit }, null),
                null, null, rate,
                entry.Health == ComponentHealthCodeV1.Healthy ? 1.0 : null,
                locator, bus, entry.Provenance,
                "hydrolink-capability-page",
                $"component={entry.ComponentId};kind={kind};unit={unit ?? "null"};rate={rate?.ToString() ?? "null"}",
                "Capability page has no per-unit UID; identity stays null.",
                DataOrigin.RecordedDescription,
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

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualHardwareFabric fabric, DiscoveryManifest manifest)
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
