namespace Hydronom.Discovery;

public sealed record VirtualEndpointObservation
{
    public required TransportKind Transport { get; init; }
    public required string EndpointLocator { get; init; }
    public string? ClaimedIdentity { get; init; }
    public string? ObservedIdentity { get; init; }
    public string? DeviceType { get; init; }
    public string? Vendor { get; init; }
    public string? Product { get; init; }
    public string? HardwareRevision { get; init; }
    public string? FirmwareRevision { get; init; }
    public IReadOnlyList<string> Capabilities { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Units { get; init; } = Array.Empty<string>();
    public double? SamplingRateHz { get; init; }
    public double? SensorQuality { get; init; }
    public string? MountId { get; init; }
    public string? BusAddress { get; init; }
    public uint? HardwareSignature { get; init; }
    public bool Responded { get; init; } = true;
    public bool IsActuatorChannel { get; init; }
    public bool ObservedPhysicalEffect { get; init; }
    public string EvidenceSource { get; init; } = "virtual-transport";
    public string? RecordedDescriptionId { get; init; }
}

/// <summary>
/// In-memory transport fabric. Never opens USB, serial, I2C, SPI, CAN, or sockets.
/// </summary>
public sealed class VirtualTransportBus
{
    private readonly List<VirtualEndpointObservation> _observations = new();

    public IReadOnlyList<VirtualEndpointObservation> Observations => _observations;

    public void Attach(VirtualEndpointObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        if (observation.EndpointLocator.Contains("/dev/", StringComparison.OrdinalIgnoreCase) ||
            observation.EndpointLocator.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("PHYSICAL_ENDPOINT_FORBIDDEN: discovery accepts virtual locators only.");
        }

        _observations.Add(observation);
    }

    public IReadOnlyList<VirtualEndpointObservation> ForTransport(TransportKind transport) =>
        _observations.Where(o => o.Transport == transport).ToArray();
}

public interface IDiscoveryAdapter
{
    TransportKind Transport { get; }
    IReadOnlyList<HardwareInventoryRecord> Discover(VirtualTransportBus bus);
}
