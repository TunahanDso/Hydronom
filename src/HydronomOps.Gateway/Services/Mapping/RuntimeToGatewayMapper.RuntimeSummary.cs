using HydronomOps.Gateway.Contracts.Diagnostics;
using HydronomOps.Gateway.Contracts.Sensors;
using HydronomOps.Gateway.Contracts.Vehicle;
using System.Text.Json;

namespace HydronomOps.Gateway.Services.Mapping;

public sealed partial class RuntimeToGatewayMapper
{
    public VehicleTelemetryDto MapVehicleTelemetryFromRuntimeTelemetry(JsonElement root)
    {
        var now = _clock.UtcNow;

        var timestampUtc =
            GetNullableDateTime(root, "timestampUtc", "TimestampUtc") ??
            now;

        var vehicleId =
            GetString(root, "vehicleId", "VehicleId") ??
            "hydronom-main";

        var x = GetDouble(root, "x", "X", "stateX", "StateX");
        var y = GetDouble(root, "y", "Y", "stateY", "StateY");
        var z = GetDouble(root, "z", "Z", "stateZ", "StateZ");

        var rollDeg = GetDouble(root, "rollDeg", "RollDeg");
        var pitchDeg = GetDouble(root, "pitchDeg", "PitchDeg");
        var yawDeg = GetDouble(root, "yawDeg", "YawDeg", "headingDeg", "HeadingDeg");
        var headingDeg = GetDouble(root, "headingDeg", "HeadingDeg", "yawDeg", "YawDeg");

        var vx = GetDouble(root, "vx", "Vx");
        var vy = GetDouble(root, "vy", "Vy");
        var vz = GetDouble(root, "vz", "Vz");

        var rollRateDeg = GetDouble(root, "rollRateDeg", "RollRateDeg");
        var pitchRateDeg = GetDouble(root, "pitchRateDeg", "PitchRateDeg");
        var yawRateDeg = GetDouble(root, "yawRateDeg", "YawRateDeg");

        var speed = GetDouble(root, "speed", "Speed");
        if (speed <= 0.0)
        {
            speed = Math.Sqrt(vx * vx + vy * vy + vz * vz);
        }

        var metrics = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["vehicle.x"] = x,
            ["vehicle.y"] = y,
            ["vehicle.z"] = z,
            ["vehicle.rollDeg"] = rollDeg,
            ["vehicle.pitchDeg"] = pitchDeg,
            ["vehicle.yawDeg"] = yawDeg,
            ["vehicle.headingDeg"] = headingDeg,
            ["vehicle.vx"] = vx,
            ["vehicle.vy"] = vy,
            ["vehicle.vz"] = vz,
            ["vehicle.speed"] = speed,
            ["vehicle.rollRateDeg"] = rollRateDeg,
            ["vehicle.pitchRateDeg"] = pitchRateDeg,
            ["vehicle.yawRateDeg"] = yawRateDeg
        };

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["origin"] = "runtime-telemetry",
            ["runtime.messageType"] = "RuntimeTelemetry"
        };

        return new VehicleTelemetryDto
        {
            TimestampUtc = timestampUtc,
            VehicleId = vehicleId,

            X = x,
            Y = y,
            Z = z,

            RollDeg = rollDeg,
            PitchDeg = pitchDeg,
            YawDeg = yawDeg,
            HeadingDeg = headingDeg,

            Vx = vx,
            Vy = vy,
            Vz = vz,

            RollRateDeg = rollRateDeg,
            PitchRateDeg = pitchRateDeg,
            YawRateDeg = yawRateDeg,

            ObstacleAhead = false,
            ObstacleCount = 0,
            Obstacles = new List<ObstacleDto>(),
            Landmarks = new List<LandmarkDto>(),

            Metrics = metrics,
            Fields = fields,
            Freshness = BuildFreshness(timestampUtc, "runtime-telemetry")
        };
    }

    public SensorStateDto MapSensorStateFromRuntimeSummary(JsonElement root)
    {
        var now = _clock.UtcNow;

        var timestampUtc =
            GetNullableDateTime(root, "timestampUtc", "TimestampUtc") ??
            now;

        var vehicleId =
            GetString(root, "vehicleId", "VehicleId") ??
            "hydronom-main";

        var sensorCount = GetInt(root, 0, "sensorCount", "SensorCount");
        var healthySensorCount = GetInt(root, 0, "healthySensorCount", "HealthySensorCount");

        var hasCritical = GetBool(root, "hasCriticalIssue", "HasCriticalIssue");
        var hasWarnings = GetBool(root, "hasWarnings", "HasWarnings");

        var fusionEngineName =
            GetString(root, "fusionEngineName", "FusionEngineName") ??
            "unknown_fusion";

        var summary =
            GetString(root, "summary", "Summary") ??
            string.Empty;

        var isHealthy =
            !hasCritical &&
            sensorCount > 0 &&
            healthySensorCount >= sensorCount;

        var metrics = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["runtime.sensorCount"] = sensorCount,
            ["runtime.healthySensorCount"] = healthySensorCount,
            ["runtime.fusionConfidence"] = GetDouble(root, "fusionConfidence", "FusionConfidence"),
            ["runtime.stateConfidence"] = GetDouble(root, "stateConfidence", "StateConfidence"),
            ["runtime.acceptedStateUpdateCount"] = GetDouble(root, "acceptedStateUpdateCount", "AcceptedStateUpdateCount"),
            ["runtime.rejectedStateUpdateCount"] = GetDouble(root, "rejectedStateUpdateCount", "RejectedStateUpdateCount")
        };

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["origin"] = "runtime-telemetry-summary",
            ["runtime.overallHealth"] = GetString(root, "overallHealth", "OverallHealth") ?? "Unknown",
            ["runtime.fusionEngineName"] = fusionEngineName,
            ["runtime.fusionProducedCandidate"] = BoolText(GetBool(root, "fusionProducedCandidate", "FusionProducedCandidate")),
            ["runtime.lastStateDecision"] = GetString(root, "lastStateDecision", "LastStateDecision") ?? "Unknown",
            ["runtime.lastStateAccepted"] = BoolText(GetBool(root, "lastStateAccepted", "LastStateAccepted")),
            ["runtime.hasWarnings"] = BoolText(hasWarnings),
            ["runtime.summary"] = summary
        };

        return new SensorStateDto
        {
            TimestampUtc = timestampUtc,
            VehicleId = vehicleId,

            SensorName = "RuntimeSensorSummary",
            SensorType = "runtime-summary",
            Source = "csharp-primary-runtime",
            Backend = "runtime-diagnostics",

            IsSimulated = false,
            IsEnabled = sensorCount > 0,
            IsHealthy = isHealthy,

            ConfiguredRateHz = null,
            EffectiveRateHz = null,
            LastSampleUtc = timestampUtc,

            LastError = hasCritical
                ? string.IsNullOrWhiteSpace(summary)
                    ? "Runtime reported critical issue."
                    : summary
                : null,

            Metrics = metrics,
            Fields = fields,
            Freshness = BuildFreshness(timestampUtc, "runtime-summary")
        };
    }

    public DiagnosticsStateDto MapDiagnosticsStateFromRuntimeSummary(JsonElement root)
    {
        var now = _clock.UtcNow;

        var timestampUtc =
            GetNullableDateTime(root, "timestampUtc", "TimestampUtc") ??
            now;

        var overallHealth =
            GetString(root, "overallHealth", "OverallHealth") ??
            "Unknown";

        var summary =
            GetString(root, "summary", "Summary") ??
            $"Runtime summary health={overallHealth}";

        var hasCritical = GetBool(root, "hasCriticalIssue", "HasCriticalIssue");

        return new DiagnosticsStateDto
        {
            TimestampUtc = timestampUtc,

            GatewayStatus = overallHealth,
            RuntimeConnected = true,

            HasWebSocketClients = false,
            ConnectedWebSocketClients = 0,

            LastRuntimeMessageUtc = timestampUtc,
            RuntimeFreshness = BuildFreshness(timestampUtc, "runtime-summary"),

            LastError = hasCritical
                ? $"Runtime critical: {summary}"
                : null,

            LastErrorUtc = hasCritical ? timestampUtc : null,

            IngressMessageCount = GetLong(root, 0, "ingressMessageCount", "IngressMessageCount"),
            BroadcastMessageCount = GetLong(root, 0, "broadcastMessageCount", "BroadcastMessageCount")
        };
    }
}