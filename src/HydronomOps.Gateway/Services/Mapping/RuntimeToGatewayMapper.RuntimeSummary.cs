using HydronomOps.Gateway.Contracts.Diagnostics;
using HydronomOps.Gateway.Contracts.Sensors;
using HydronomOps.Gateway.Contracts.Vehicle;
using System.Text.Json;

namespace HydronomOps.Gateway.Services.Mapping;

public sealed partial class RuntimeToGatewayMapper
{
    public VehicleTelemetryDto MapVehicleTelemetryFromRuntimeTelemetry(JsonElement root)
    {
        var timestampUtc = GetNullableDateTime(root, "timestampUtc", "TimestampUtc")
            ?? throw new JsonException("Missing or invalid movement timestamp.");
        if (timestampUtc == default || timestampUtc > _clock.UtcNow)
            throw new JsonException("Invalid or future movement timestamp.");
        if (!TryGetProperty(root, out var id, "vehicleId", "VehicleId") ||
            id.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(id.GetString()))
            throw new JsonException("Missing movement vehicle id.");
        var vehicleId = id.GetString()!.Trim();

        var mode = "Unknown";
        var source = "Unknown";
        if (TryGetProperty(root, out _, "executionMode", "ExecutionMode", "poseSource", "PoseSource"))
        {
            if (GetString(root, "executionMode", "ExecutionMode") != "Sim" ||
                GetString(root, "poseSource", "PoseSource") is not ("SyntheticPhysics" or "ExternalXYHeading"))
                throw new JsonException("Unsupported movement provenance.");
            mode = "Sim";
            source = GetString(root, "poseSource", "PoseSource")!;
        }

        double RequiredCoordinate(params string[] names)
        {
            if (!TryGetProperty(root, out var field, names) || field.ValueKind != JsonValueKind.Number ||
                !field.TryGetDouble(out var value) || !double.IsFinite(value))
                throw new JsonException($"Invalid movement coordinate {names[0]}.");
            return value;
        }

        var x = RequiredCoordinate("x", "X", "stateX", "StateX");
        var y = RequiredCoordinate("y", "Y", "stateY", "StateY");
        var z = RequiredCoordinate("z", "Z", "stateZ", "StateZ");

        var rollDeg = GetDouble(root, "rollDeg", "RollDeg");
        var pitchDeg = GetDouble(root, "pitchDeg", "PitchDeg");
        var yawDeg = RequiredCoordinate("yawDeg", "YawDeg", "headingDeg", "HeadingDeg");
        var headingDeg = RequiredCoordinate("headingDeg", "HeadingDeg", "yawDeg", "YawDeg");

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
            ["runtime.executionMode"] = mode,
            ["runtime.poseSource"] = source,
            ["runtime.messageType"] = "RuntimeTelemetry"
        };

        // New Runtime instances publish a revision and an explicit map frame together.
        if (TryGetProperty(root, out _, "stateRevision", "StateRevision", "frameId", "FrameId"))
        {
            if (mode != "Sim" ||
                !TryGetProperty(root, out var revision, "stateRevision", "StateRevision") ||
                revision.ValueKind != JsonValueKind.Number || !revision.TryGetInt64(out var value) || value <= 0 ||
                GetString(root, "frameId", "FrameId") != "map")
                throw new JsonException("Invalid committed state metadata.");
            fields["runtime.stateRevision"] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            fields["runtime.frameId"] = "map";
        }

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