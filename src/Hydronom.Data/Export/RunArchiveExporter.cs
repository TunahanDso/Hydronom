using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Data.Archive;

namespace Hydronom.Data.Export;

/// <summary>
/// Deterministic exporters for verified HydronomRunArchive v1 bundles (CSV, JSON, NDJSON).
/// </summary>
public static class RunArchiveExporter
{
    public static void ExportTelemetryToNdjson(HydronomRunArchiveReader reader, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Output path is required.", nameof(outputPath));

        EnsureParentDirectory(outputPath);
        using var writer = new StreamWriter(outputPath, append: false, new UTF8Encoding(false));
        foreach (var frame in reader.ReadAllTelemetry())
        {
            writer.WriteLine(JsonSerializer.Serialize(frame, HydronomContractJson.DefaultOptions));
        }
    }

    public static void ExportTelemetryToJson(HydronomRunArchiveReader reader, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Output path is required.", nameof(outputPath));

        EnsureParentDirectory(outputPath);
        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var jsonWriter = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true });

        jsonWriter.WriteStartObject();
        jsonWriter.WritePropertyName("manifest");
        JsonSerializer.Serialize(jsonWriter, reader.Manifest, RunArchiveJson.ManifestOptions);
        jsonWriter.WritePropertyName("telemetry");
        jsonWriter.WriteStartArray();
        foreach (var frame in reader.ReadAllTelemetry())
        {
            JsonSerializer.Serialize(jsonWriter, frame, HydronomContractJson.DefaultOptions);
        }
        jsonWriter.WriteEndArray();
        jsonWriter.WriteEndObject();
    }

    public static void ExportTelemetryToCsv(HydronomRunArchiveReader reader, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Output path is required.", nameof(outputPath));

        EnsureParentDirectory(outputPath);
        using var writer = new StreamWriter(outputPath, append: false, new UTF8Encoding(false));

        writer.WriteLine("sequence,message_id,vehicle_id,domain_timestamp_utc,real_wall_clock_utc,simulation_elapsed_s,source_domain,clock_domain,payload_schema_id,payload_json");

        foreach (var frame in reader.ReadAllTelemetry())
        {
            var fields = new[]
            {
                frame.Sequence.ToString(CultureInfo.InvariantCulture),
                frame.MessageId,
                frame.VehicleId,
                frame.DomainTimestampUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                frame.RealWallClockUtc?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
                frame.SimulationElapsedSeconds?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty,
                frame.Provenance.SourceDomain.ToString(),
                frame.Provenance.ClockDomain.ToString(),
                frame.PayloadSchemaId,
                frame.Payload.GetRawText()
            };

            for (int i = 0; i < fields.Length; i++)
            {
                if (i > 0) writer.Write(',');
                writer.Write(EscapeCsv(fields[i]));
            }
            writer.WriteLine();
        }
    }

    private static string EscapeCsv(string value)
    {
        if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0)
            return value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static void EnsureParentDirectory(string outputPath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
    }
}
