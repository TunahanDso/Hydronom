using System.Text.Json;

namespace Hydronom.AutonomyBenchmark;

public static class TelemetryParser
{
    public static (List<TickSample> Ticks, ProductionSummary? Summary) ParseJsonl(string jsonl)
    {
        var ticks = new List<TickSample>();
        ProductionSummary? summary = null;
        foreach (var raw in jsonl.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] != '{')
                continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.TryGetProperty("recordType", out var rt) && rt.GetString() == "mission_summary")
            {
                summary = new ProductionSummary
                {
                    TerminalStatus = GetString(root, "terminalStatus"),
                    TerminalReason = GetString(root, "terminalReason"),
                    MissionCompleted = root.TryGetProperty("missionCompleted", out var mc) && mc.ValueKind == JsonValueKind.True,
                    MissionDurationSec = GetNullableDouble(root, "missionDurationSec"),
                    EnergyConsumedWh = GetNullableDouble(root, "energyConsumedWh"),
                    CollisionCount = GetNullableInt(root, "collisionCount"),
                    ReplanCount = GetNullableInt(root, "replanCount"),
                    HydRustCommandCount = GetNullableInt(root, "hydRustCommandCount") ?? 0,
                    HydRustPid = GetNullableInt(root, "hydRustPid"),
                    DecisionTruthReadCount = GetNullableInt(root, "decisionTruthReadCount") ?? 0
                };
                continue;
            }

            if (!root.TryGetProperty("tick", out _))
                continue;

            ticks.Add(new TickSample
            {
                Tick = GetNullableInt(root, "tick") ?? 0,
                SimTimeSec = GetNullableDouble(root, "simTimeSec") ?? 0,
                PosX = GetNullableDouble(root, "posX"),
                PosY = GetNullableDouble(root, "posY"),
                PosZ = GetNullableDouble(root, "posZ"),
                VelX = GetNullableDouble(root, "velX"),
                VelY = GetNullableDouble(root, "velY"),
                VelZ = GetNullableDouble(root, "velZ"),
                EstX = GetNullableDouble(root, "estX"),
                EstY = GetNullableDouble(root, "estY"),
                EstZ = GetNullableDouble(root, "estZ"),
                ControlMode = GetString(root, "controlMode"),
                ConsumedIntentKind = GetString(root, "consumedIntentKind"),
                ConsumedIntentReason = GetString(root, "consumedIntentReason"),
                EnergyStepWh = GetNullableDouble(root, "energyStepWh"),
                HydRustCommandCount = GetNullableInt(root, "hydRustCommandCount") ?? 0,
                HydRustPid = GetNullableInt(root, "hydRustPid"),
                DecisionTruthReadCount = GetNullableInt(root, "decisionTruthReadCount") ?? 0
            });
        }
        return (ticks, summary);
    }

    private static string GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static double? GetNullableDouble(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var v) || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d))
            return d;
        return null;
    }

    private static int? GetNullableInt(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var v) || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i))
            return i;
        return null;
    }
}
