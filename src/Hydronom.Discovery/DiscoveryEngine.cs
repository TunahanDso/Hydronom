namespace Hydronom.Discovery;

public sealed class DiscoveryEngine
{
    private readonly IReadOnlyList<IDiscoveryAdapter> _adapters;

    public DiscoveryEngine(IEnumerable<IDiscoveryAdapter>? adapters = null)
    {
        _adapters = adapters?.ToArray() ?? DefaultAdapters();
    }

    public static IDiscoveryAdapter[] DefaultAdapters() =>
    [
        new UsbDiscoveryAdapter(),
        new UartDiscoveryAdapter(),
        new I2cDiscoveryAdapter(),
        new SpiDiscoveryAdapter(),
        new CanDiscoveryAdapter(),
        new EthernetDiscoveryAdapter(),
        new HydroLinkCapabilityAdapter(),
        new PwmDeclarationAdapter(),
        new AnalogDeclarationAdapter()
    ];

    public DiscoveryResult Discover(VirtualTransportBus bus, IReadOnlyList<string>? expectedSensorTypes = null)
    {
        ArgumentNullException.ThrowIfNull(bus);
        var inventory = new List<HardwareInventoryRecord>();
        foreach (var adapter in _adapters)
            inventory.AddRange(adapter.Discover(bus));

        var presentTypes = inventory
            .Where(r => r.IdentityStatus != IdentityStatus.MissingExpected && !string.IsNullOrWhiteSpace(r.DeviceType))
            .Select(r => r.DeviceType!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missing = new List<string>();
        if (expectedSensorTypes is not null)
        {
            foreach (var expected in expectedSensorTypes)
            {
                if (!presentTypes.Contains(expected))
                {
                    missing.Add(expected);
                    inventory.Add(new HardwareInventoryRecord
                    {
                        InventoryKey = $"missing:{expected}",
                        DeviceIdentity = null,
                        DeviceType = expected,
                        Vendor = null,
                        Product = null,
                        HardwareRevision = null,
                        FirmwareRevision = null,
                        Transport = TransportKind.Virtual,
                        EndpointLocator = null,
                        SupportedCapabilities = Array.Empty<string>(),
                        MeasurementUnits = Array.Empty<string>(),
                        SamplingRateHz = null,
                        SensorQuality = null,
                        CalibrationStatus = null,
                        Confidence = null,
                        DiscoveryEvidence = new DiscoveryEvidence(
                            "expected-suite",
                            $"Expected sensor '{expected}' was not observed on any virtual transport.",
                            WriteAttempted: false,
                            PhysicalHardwareAccessed: false),
                        IdentityStatus = IdentityStatus.MissingExpected,
                        EvidenceState = InventoryEvidenceState.MissingExpected,
                        DiagnosticNote = "Missing sensor reported as absent observation; values stay null."
                    });
                }
            }
        }

        return new DiscoveryResult(inventory, missing);
    }
}

public sealed record DiscoveryResult(
    IReadOnlyList<HardwareInventoryRecord> Inventory,
    IReadOnlyList<string> MissingExpectedSensors);
