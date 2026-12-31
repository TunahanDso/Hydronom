using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hydronom.Core.Sensors.Hardware.Registry;

public sealed record SensorInventoryAggregateCounts(
    int TotalSensorFamilies,
    int NavigationCount,
    int EnvironmentalPerceptionCount,
    int MarineAndUnderwaterCount,
    int PowerAndSystemHealthCount,
    int ContractDefinedCount,
    int SimulationSupportedCount,
    int DriverImplementedCount,
    int ReplayVerifiedCount,
    int VirtualTransportVerifiedCount,
    int PhysicalBenchVerifiedCount,
    int FieldVerifiedCount,
    int ContractOnlyCount,
    int SimulationWithoutDriverCount);

public sealed record SensorInventorySnapshot(
    int SchemaVersion,
    SensorInventoryAggregateCounts Counts,
    IReadOnlyList<UniversalSensorEntry> Entries);

/// <summary>
/// P13-03: Single-source-of-truth sensor inventory exporter.
/// Generates exact, reconciled counts and CSV / JSON / Markdown outputs directly from
/// <see cref="UniversalSensorRegistry"/> so code, docs, CSV, JSON, and tests can NEVER diverge.
/// Explicitly distinguishes ContractDefined from DriverImplemented and SimulationSupported.
/// </summary>
public static class SensorInventoryExporter
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static SensorInventorySnapshot BuildSnapshot(UniversalSensorRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var entries = registry.GetAll();
        var counts = new SensorInventoryAggregateCounts(
            TotalSensorFamilies: entries.Count,
            NavigationCount: entries.Count(e => e.Domain == SensorFamilyDomain.Navigation),
            EnvironmentalPerceptionCount: entries.Count(e => e.Domain == SensorFamilyDomain.EnvironmentalPerception),
            MarineAndUnderwaterCount: entries.Count(e => e.Domain == SensorFamilyDomain.MarineAndUnderwater),
            PowerAndSystemHealthCount: entries.Count(e => e.Domain == SensorFamilyDomain.PowerAndSystemHealth),
            ContractDefinedCount: entries.Count(e => e.Support.ContractDefined),
            SimulationSupportedCount: entries.Count(e => e.Support.SimulationSupported),
            DriverImplementedCount: entries.Count(e => e.Support.DriverImplemented),
            ReplayVerifiedCount: entries.Count(e => e.Support.ReplayVerified),
            VirtualTransportVerifiedCount: entries.Count(e => e.Support.VirtualTransportVerified),
            PhysicalBenchVerifiedCount: entries.Count(e => e.Support.PhysicalBenchVerified),
            FieldVerifiedCount: entries.Count(e => e.Support.FieldVerified),
            ContractOnlyCount: entries.Count(e => e.Support.ContractDefined && !e.Support.SimulationSupported && !e.Support.DriverImplemented),
            SimulationWithoutDriverCount: entries.Count(e => e.Support.SimulationSupported && !e.Support.DriverImplemented));

        // Hard mathematical consistency invariant: domain sum == total, and mutually exclusive buckets sum == total!
        int domainSum = counts.NavigationCount + counts.EnvironmentalPerceptionCount + counts.MarineAndUnderwaterCount + counts.PowerAndSystemHealthCount;
        int exclusiveSum = counts.DriverImplementedCount + counts.SimulationWithoutDriverCount + counts.ContractOnlyCount;
        if (domainSum != counts.TotalSensorFamilies || exclusiveSum != counts.TotalSensorFamilies)
        {
            throw new InvalidOperationException(
                $"INVENTORY_RECONCILIATION_ERROR: total={counts.TotalSensorFamilies}, domainSum={domainSum}, exclusiveSum={exclusiveSum}.");
        }

        return new SensorInventorySnapshot(SchemaVersion: 1, Counts: counts, Entries: entries);
    }

    public static string ExportJson(UniversalSensorRegistry registry) =>
        JsonSerializer.Serialize(BuildSnapshot(registry), JsonOpts);

    public static string ExportCsv(UniversalSensorRegistry registry)
    {
        var snap = BuildSnapshot(registry);
        var sb = new StringBuilder();
        sb.AppendLine("sensor_type_id,display_name,domain,contract_defined,simulation_supported,driver_implemented,replay_verified,virtual_transport_verified,physical_bench_verified,field_verified,ownership_layer,protocols");
        foreach (var e in snap.Entries)
        {
            sb.Append(EscapeCsv(e.SensorTypeId)).Append(',')
              .Append(EscapeCsv(e.DisplayName)).Append(',')
              .Append(e.Domain).Append(',')
              .Append(e.Support.ContractDefined).Append(',')
              .Append(e.Support.SimulationSupported).Append(',')
              .Append(e.Support.DriverImplemented).Append(',')
              .Append(e.Support.ReplayVerified).Append(',')
              .Append(e.Support.VirtualTransportVerified).Append(',')
              .Append(e.Support.PhysicalBenchVerified).Append(',')
              .Append(e.Support.FieldVerified).Append(',')
              .Append(EscapeCsv(e.OwnershipLayer)).Append(',')
              .Append(EscapeCsv(string.Join(";", e.SupportedProtocols)))
              .AppendLine();
        }
        return sb.ToString();
    }

    public static string ExportMarkdown(UniversalSensorRegistry registry)
    {
        var snap = BuildSnapshot(registry);
        var c = snap.Counts;
        var sb = new StringBuilder();
        sb.AppendLine("# Hydronom Universal Sensor Inventory (Single Source of Truth)");
        sb.AppendLine();
        sb.AppendLine($"- **Total Sensor Families:** {c.TotalSensorFamilies} (Navigation: {c.NavigationCount}, Environmental: {c.EnvironmentalPerceptionCount}, Marine/Underwater: {c.MarineAndUnderwaterCount}, Power/Health: {c.PowerAndSystemHealthCount})");
        sb.AppendLine($"- **Mutually Exclusive Implementation Breakdown:** Driver Implemented = **{c.DriverImplementedCount}**, Simulation Only (No Physical Driver) = **{c.SimulationWithoutDriverCount}**, Contract Only = **{c.ContractOnlyCount}** (Sum = {c.DriverImplementedCount + c.SimulationWithoutDriverCount + c.ContractOnlyCount}/{c.TotalSensorFamilies})");
        sb.AppendLine($"- **Verification Counts:** ContractDefined={c.ContractDefinedCount}, SimulationSupported={c.SimulationSupportedCount}, DriverImplemented={c.DriverImplementedCount}, ReplayVerified={c.ReplayVerifiedCount}, VirtualTransportVerified={c.VirtualTransportVerifiedCount}, PhysicalBenchVerified={c.PhysicalBenchVerifiedCount}, FieldVerified={c.FieldVerifiedCount}");
        sb.AppendLine();
        sb.AppendLine("| Sensor ID | Name | Domain | Contract | Sim | Driver | Replay | VirtTx | PhysL4 | FieldL6 |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (var e in snap.Entries)
        {
            sb.Append("| `").Append(e.SensorTypeId).Append("` | ").Append(e.DisplayName).Append(" | ").Append(e.Domain)
              .Append(" | ").Append(B(e.Support.ContractDefined))
              .Append(" | ").Append(B(e.Support.SimulationSupported))
              .Append(" | ").Append(B(e.Support.DriverImplemented))
              .Append(" | ").Append(B(e.Support.ReplayVerified))
              .Append(" | ").Append(B(e.Support.VirtualTransportVerified))
              .Append(" | ").Append(B(e.Support.PhysicalBenchVerified))
              .Append(" | ").Append(B(e.Support.FieldVerified))
              .AppendLine(" |");
        }
        return sb.ToString();
    }

    private static string B(bool v) => v ? "Yes" : "No";

    private static string EscapeCsv(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        return s.Contains(',') || s.Contains('"') || s.Contains('\n')
            ? $"\"{s.Replace("\"", "\"\"")}\""
            : s;
    }
}
