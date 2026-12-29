using System.Text.Json;

namespace Hydronom.Discovery;

public sealed class RecordedHydroLinkCapabilityDocument
{
    public string Schema { get; set; } = "hydrolink-capability-description-v2";
    public List<RecordedHydroLinkComponent> Components { get; set; } = new();
}

public sealed class RecordedHydroLinkComponent
{
    public ushort ComponentId { get; set; }
    public string? Kind { get; set; }
    public string? Bus { get; set; }
    public string? Provenance { get; set; }
    public string? Health { get; set; }
    public string? Unit { get; set; }
    public double? RateHz { get; set; }
    public uint? HardwareSignature { get; set; }
    public string? HardwareUid { get; set; }
    public string? Vendor { get; set; }
    public string? Product { get; set; }
    public string? HardwareRevision { get; set; }
    public string? FirmwareRevision { get; set; }
}

public static class RecordedDescriptionLoader
{
    public static RecordedHydroLinkCapabilityDocument LoadHydroLink(string path)
    {
        using var stream = File.OpenRead(path);
        var doc = JsonSerializer.Deserialize<RecordedHydroLinkCapabilityDocument>(stream, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        });
        return doc ?? throw new InvalidOperationException("Recorded HydroLink capability description was empty.");
    }

    public static IReadOnlyList<VirtualEndpointObservation> ToObservations(RecordedHydroLinkCapabilityDocument doc)
    {
        var list = new List<VirtualEndpointObservation>();
        foreach (var c in doc.Components)
        {
            bool identified = !string.IsNullOrWhiteSpace(c.HardwareUid) && c.HardwareSignature is > 0;
            list.Add(new VirtualEndpointObservation
            {
                Transport = TransportKind.HydroLink,
                EndpointLocator = $"hydrolink:component:{c.ComponentId}",
                ObservedIdentity = identified ? c.HardwareUid : null,
                DeviceType = c.Kind,
                Vendor = identified ? c.Vendor : null,
                Product = identified ? c.Product : null,
                HardwareRevision = identified ? c.HardwareRevision : null,
                FirmwareRevision = identified ? c.FirmwareRevision : null,
                Capabilities = string.IsNullOrWhiteSpace(c.Kind) ? Array.Empty<string>() : new[] { c.Kind },
                Units = string.IsNullOrWhiteSpace(c.Unit) ? Array.Empty<string>() : new[] { c.Unit },
                SamplingRateHz = c.RateHz,
                SensorQuality = string.Equals(c.Health, "Healthy", StringComparison.OrdinalIgnoreCase) ? 1.0 : null,
                HardwareSignature = c.HardwareSignature,
                IsActuatorChannel = string.Equals(c.Kind, "DeclaredPwm", StringComparison.OrdinalIgnoreCase),
                Responded = !string.Equals(c.Health, "Unknown", StringComparison.OrdinalIgnoreCase),
                EvidenceSource = "recorded-hydrolink-capability",
                RecordedDescriptionId = $"component:{c.ComponentId}",
                BusAddress = c.Bus
            });
        }

        return list;
    }
}
