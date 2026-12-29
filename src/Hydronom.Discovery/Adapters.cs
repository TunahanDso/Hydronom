namespace Hydronom.Discovery;

internal static class AdapterMapping
{
    public static HardwareInventoryRecord Map(
        VirtualEndpointObservation observation,
        IdentityStatus? forcedStatus = null,
        string? extraNote = null)
    {
        string? identity = IdentityRules.NormalizeIdentity(observation.ObservedIdentity);
        var status = forcedStatus ?? Classify(observation, identity);
        if (IdentityRules.IsPersistentIdentityForbidden(observation.Transport) ||
            status is IdentityStatus.Unidentified or IdentityStatus.DeclaredChannelOnly or IdentityStatus.AmbiguousTwin)
        {
            identity = status == IdentityStatus.IdentityMismatch
                ? IdentityRules.NormalizeIdentity(observation.ObservedIdentity)
                : (status == IdentityStatus.DeclaredChannelOnly ? null : identity);
        }

        if (status is IdentityStatus.Unidentified or IdentityStatus.DeclaredChannelOnly or IdentityStatus.MissingExpected)
            identity = null;

        if (IdentityRules.IsPersistentIdentityForbidden(observation.Transport))
        {
            identity = null;
            status = IdentityStatus.DeclaredChannelOnly;
        }

        string key = identity is null
            ? IdentityRules.SessionLocatorKey(observation.Transport, observation.EndpointLocator)
            : IdentityRules.IdentifiedKey(identity, observation.Transport, observation.BusAddress);

        var evidenceState = status switch
        {
            IdentityStatus.DeclaredChannelOnly => InventoryEvidenceState.DeclaredChannelOnly,
            IdentityStatus.AddressConflict => InventoryEvidenceState.AddressConflict,
            IdentityStatus.IdentityMismatch => InventoryEvidenceState.SwappedIdentity,
            IdentityStatus.MissingExpected => InventoryEvidenceState.MissingExpected,
            IdentityStatus.Identified when observation.RecordedDescriptionId is not null => InventoryEvidenceState.RecordedDescription,
            IdentityStatus.Identified => InventoryEvidenceState.IdentifiedDevice,
            _ when !observation.Responded => InventoryEvidenceState.UnknownNoResponse,
            _ => InventoryEvidenceState.UnknownNoResponse
        };

        double? confidence = status switch
        {
            IdentityStatus.Identified => observation.HardwareSignature is > 0 ? 0.95 : 0.80,
            IdentityStatus.DeclaredChannelOnly => 0.25,
            IdentityStatus.IdentityMismatch => 0.10,
            IdentityStatus.AddressConflict => 0.0,
            IdentityStatus.AmbiguousTwin => 0.15,
            IdentityStatus.MissingExpected => null,
            _ => observation.Responded ? 0.20 : null
        };

        string note = extraNote ?? status switch
        {
            IdentityStatus.Unidentified => "Device cannot identify itself; identity left null.",
            IdentityStatus.DeclaredChannelOnly => "PWM/analog channel declaration is not device identity.",
            IdentityStatus.IdentityMismatch => "Claimed identity does not match observed hardware signature.",
            IdentityStatus.AmbiguousTwin => "Serial-less twins remain ambiguous.",
            IdentityStatus.AddressConflict => "Two devices share a bus address.",
            IdentityStatus.MissingExpected => "Expected sensor was not observed.",
            _ => "Passive virtual discovery; write authority is never granted."
        };

        return new HardwareInventoryRecord
        {
            InventoryKey = key,
            DeviceIdentity = identity,
            DeviceType = observation.DeviceType,
            Vendor = observation.Vendor,
            Product = observation.Product,
            HardwareRevision = observation.HardwareRevision,
            FirmwareRevision = observation.FirmwareRevision,
            Transport = observation.Transport,
            EndpointLocator = observation.EndpointLocator,
            SupportedCapabilities = observation.Capabilities,
            MeasurementUnits = observation.Units,
            SamplingRateHz = observation.SamplingRateHz,
            SensorQuality = observation.SensorQuality,
            CalibrationStatus = "Uncalibrated",
            Confidence = confidence,
            DiscoveryEvidence = new DiscoveryEvidence(
                observation.EvidenceSource,
                observation.RecordedDescriptionId ?? observation.EndpointLocator,
                WriteAttempted: false,
                PhysicalHardwareAccessed: false),
            IdentityStatus = status,
            EvidenceState = evidenceState,
            MountId = observation.MountId,
            BusAddress = observation.BusAddress,
            DiagnosticNote = note
        };
    }

    private static IdentityStatus Classify(VirtualEndpointObservation observation, string? identity)
    {
        if (IdentityRules.IsPersistentIdentityForbidden(observation.Transport) || observation.IsActuatorChannel)
            return IdentityStatus.DeclaredChannelOnly;
        if (!observation.Responded)
            return IdentityStatus.Unidentified;
        if (!string.IsNullOrWhiteSpace(observation.ClaimedIdentity) &&
            !string.IsNullOrWhiteSpace(observation.ObservedIdentity) &&
            !string.Equals(observation.ClaimedIdentity.Trim(), observation.ObservedIdentity.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return IdentityStatus.IdentityMismatch;
        }

        if (identity is null)
            return IdentityStatus.Unidentified;
        return IdentityStatus.Identified;
    }
}

public abstract class TransportDiscoveryAdapter : IDiscoveryAdapter
{
    public abstract TransportKind Transport { get; }

    public IReadOnlyList<HardwareInventoryRecord> Discover(VirtualTransportBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        var observations = bus.ForTransport(Transport);
        var records = new List<HardwareInventoryRecord>();

        var unidentified = observations
            .Where(o => IdentityRules.NormalizeIdentity(o.ObservedIdentity) is null &&
                        !IdentityRules.IsPersistentIdentityForbidden(o.Transport) &&
                        !o.IsActuatorChannel)
            .GroupBy(o => (o.DeviceType ?? "", o.Product ?? "", o.BusAddress ?? o.EndpointLocator))
            .ToArray();

        var ambiguousLocators = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in unidentified)
        {
            if (group.Count() > 1 && !string.IsNullOrWhiteSpace(group.Key.Item1))
            {
                foreach (var item in group)
                    ambiguousLocators.Add(item.EndpointLocator);
            }
        }

        var addressGroups = observations
            .Where(o => !string.IsNullOrWhiteSpace(o.BusAddress))
            .GroupBy(o => o.BusAddress!, StringComparer.OrdinalIgnoreCase);

        var conflictLocators = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in addressGroups)
        {
            var identities = group.Select(g => g.ObservedIdentity ?? g.EndpointLocator).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (group.Count() > 1 && identities.Length > 1)
            {
                foreach (var item in group)
                    conflictLocators.Add(item.EndpointLocator);
            }
        }

        foreach (var observation in observations)
        {
            if (conflictLocators.Contains(observation.EndpointLocator))
            {
                records.Add(AdapterMapping.Map(observation, IdentityStatus.AddressConflict));
                continue;
            }

            if (ambiguousLocators.Contains(observation.EndpointLocator))
            {
                records.Add(AdapterMapping.Map(observation, IdentityStatus.AmbiguousTwin,
                    "Serial-less twin endpoints share type and cannot be uniquely identified."));
                continue;
            }

            records.Add(AdapterMapping.Map(observation));
        }

        return records;
    }
}

public sealed class UsbDiscoveryAdapter : TransportDiscoveryAdapter
{
    public override TransportKind Transport => TransportKind.Usb;
}

public sealed class UartDiscoveryAdapter : TransportDiscoveryAdapter
{
    public override TransportKind Transport => TransportKind.Uart;
}

public sealed class I2cDiscoveryAdapter : TransportDiscoveryAdapter
{
    public override TransportKind Transport => TransportKind.I2c;
}

public sealed class SpiDiscoveryAdapter : TransportDiscoveryAdapter
{
    public override TransportKind Transport => TransportKind.Spi;
}

public sealed class CanDiscoveryAdapter : TransportDiscoveryAdapter
{
    public override TransportKind Transport => TransportKind.Can;
}

public sealed class EthernetDiscoveryAdapter : TransportDiscoveryAdapter
{
    public override TransportKind Transport => TransportKind.Ethernet;
}

public sealed class HydroLinkCapabilityAdapter : TransportDiscoveryAdapter
{
    public override TransportKind Transport => TransportKind.HydroLink;
}

public sealed class PwmDeclarationAdapter : TransportDiscoveryAdapter
{
    public override TransportKind Transport => TransportKind.Pwm;
}

public sealed class AnalogDeclarationAdapter : TransportDiscoveryAdapter
{
    public override TransportKind Transport => TransportKind.Analog;
}
