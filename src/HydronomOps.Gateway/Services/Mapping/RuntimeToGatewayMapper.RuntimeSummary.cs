using System.Globalization;
using HydronomOps.Gateway.Contracts.Diagnostics;
using HydronomOps.Gateway.Contracts.Sensors;
using HydronomOps.Gateway.Contracts.Vehicle;
using System.Text.Json;

namespace HydronomOps.Gateway.Services.Mapping;

public sealed partial class RuntimeToGatewayMapper
{
    private static readonly HashSet<string> ValidFusionDomains = new(StringComparer.Ordinal)
    {
        "SimulationTruth",
        "ProceduralSimulation",
        "Physical",
        "Replay",
        "External"
    };

    private static readonly HashSet<string> ValidComponentModes = new(StringComparer.Ordinal)
    {
        "Unavailable",
        "Measured",
        "Derived",
        "Held"
    };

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
        var timestampUtc = RequireSummaryTimestampUtc(root, now, "timestampUtc", "TimestampUtc");
        var schemaVersion = ReadSummarySchemaVersion(root);

        if (!TryGetProperty(root, out var vehicleIdProp, "vehicleId", "VehicleId") ||
            vehicleIdProp.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(vehicleIdProp.GetString()))
            throw new JsonException("Missing or invalid RuntimeTelemetrySummary vehicleId.");
        var vehicleId = vehicleIdProp.GetString()!.Trim();

        var sensorCount = GetInt(root, 0, "sensorCount", "SensorCount");
        var healthySensorCount = GetInt(root, 0, "healthySensorCount", "HealthySensorCount");
        if (sensorCount < 0 || healthySensorCount < 0 || healthySensorCount > sensorCount)
            throw new JsonException("Invalid RuntimeTelemetrySummary sensor counts.");

        var anySensorSimulated = ReadStrictNullableBool(root, "anySensorSimulated", "AnySensorSimulated");
        var allSensorsSimulated = ReadStrictNullableBool(root, "allSensorsSimulated", "AllSensorsSimulated");
        var anySensorReplay = ReadStrictNullableBool(root, "anySensorReplay", "AnySensorReplay");

        if (allSensorsSimulated == true && anySensorSimulated == false)
            throw new JsonException("Inconsistent sensor simulation flags.");
        if (schemaVersion >= 2 && sensorCount > 0 &&
            (!anySensorSimulated.HasValue || !allSensorsSimulated.HasValue || !anySensorReplay.HasValue))
            throw new JsonException("Schema v2 RuntimeTelemetrySummary with sensors requires explicit simulation/replay provenance flags.");

        var stateTimestampUtc = ReadOptionalSummaryTimestampUtc(root, now, "stateTimestampUtc", "StateTimestampUtc");
        var temporalEvidence = ReadOptionalTemporalEvidence(root, now);

        if (temporalEvidence is not null)
        {
            if (stateTimestampUtc.HasValue &&
                (temporalEvidence.CohortEndUtc != stateTimestampUtc.Value ||
                 temporalEvidence.OldestObservationUtc > stateTimestampUtc.Value))
                throw new JsonException("TemporalEvidence timestamps do not match stateTimestampUtc.");

            if (temporalEvidence.Domain == "Physical" &&
                (anySensorSimulated == true || allSensorsSimulated == true || anySensorReplay == true))
                throw new JsonException("Simulated or replay sensors cannot claim Physical fusion domain.");

            if ((temporalEvidence.Domain is "SimulationTruth" or "ProceduralSimulation") &&
                anySensorSimulated == false)
                throw new JsonException("Simulation fusion domain conflicts with anySensorSimulated=false.");

            if (temporalEvidence.Domain == "Replay" && anySensorReplay == false)
                throw new JsonException("Replay fusion domain conflicts with anySensorReplay=false.");
        }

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

        var isSimulated =
            anySensorSimulated == true ||
            allSensorsSimulated == true ||
            temporalEvidence?.Domain is "SimulationTruth" or "ProceduralSimulation";

        var isReplay =
            anySensorReplay == true ||
            temporalEvidence?.Domain == "Replay";

        var provenance = ResolveSummaryProvenance(
            isSimulated,
            isReplay,
            anySensorSimulated,
            anySensorReplay,
            temporalEvidence?.Domain);

        var effectiveSampleUtc = temporalEvidence?.OldestObservationUtc ?? stateTimestampUtc ?? timestampUtc;

        var metrics = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["runtime.sensorCount"] = sensorCount,
            ["runtime.healthySensorCount"] = healthySensorCount,
            ["runtime.fusionConfidence"] = GetDouble(root, "fusionConfidence", "FusionConfidence"),
            ["runtime.stateConfidence"] = GetDouble(root, "stateConfidence", "StateConfidence"),
            ["runtime.acceptedStateUpdateCount"] = GetDouble(root, "acceptedStateUpdateCount", "AcceptedStateUpdateCount"),
            ["runtime.rejectedStateUpdateCount"] = GetDouble(root, "rejectedStateUpdateCount", "RejectedStateUpdateCount")
        };

        if (TryGetProperty(root, out _, "capabilityCount", "CapabilityCount"))
        {
            metrics["runtime.capabilityCount"] = GetInt(root, 0, "capabilityCount", "CapabilityCount");
            metrics["runtime.availableCapabilityCount"] = GetInt(root, 0, "availableCapabilityCount", "AvailableCapabilityCount");
            metrics["runtime.degradedCapabilityCount"] = GetInt(root, 0, "degradedCapabilityCount", "DegradedCapabilityCount");
            metrics["runtime.missingCapabilityCount"] = GetInt(root, 0, "missingCapabilityCount", "MissingCapabilityCount");
        }

        if (temporalEvidence is not null)
        {
            metrics["runtime.oldestComponentAgeMs"] = Math.Max(0.0, (now - temporalEvidence.OldestObservationUtc).TotalMilliseconds);
        }

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["origin"] = "runtime-telemetry-summary",
            ["runtime.schemaVersion"] = schemaVersion.ToString(CultureInfo.InvariantCulture),
            ["runtime.provenance"] = provenance,
            ["runtime.isSimulated"] = BoolText(isSimulated),
            ["runtime.isReplay"] = BoolText(isReplay),
            ["runtime.overallHealth"] = GetString(root, "overallHealth", "OverallHealth") ?? "Unknown",
            ["runtime.fusionEngineName"] = fusionEngineName,
            ["runtime.fusionProducedCandidate"] = BoolText(GetBool(root, "fusionProducedCandidate", "FusionProducedCandidate")),
            ["runtime.lastStateDecision"] = GetString(root, "lastStateDecision", "LastStateDecision") ?? "Unknown",
            ["runtime.lastStateAccepted"] = BoolText(GetBool(root, "lastStateAccepted", "LastStateAccepted")),
            ["runtime.hasWarnings"] = BoolText(hasWarnings),
            ["runtime.summary"] = summary
        };

        if (anySensorSimulated.HasValue)
            fields["runtime.anySensorSimulated"] = BoolText(anySensorSimulated.Value);
        if (allSensorsSimulated.HasValue)
            fields["runtime.allSensorsSimulated"] = BoolText(allSensorsSimulated.Value);
        if (anySensorReplay.HasValue)
            fields["runtime.anySensorReplay"] = BoolText(anySensorReplay.Value);
        if (stateTimestampUtc.HasValue)
            fields["runtime.stateTimestampUtc"] = stateTimestampUtc.Value.ToString("O", CultureInfo.InvariantCulture);

        if (TryGetProperty(root, out _, "capabilitySummary", "CapabilitySummary"))
        {
            fields["runtime.capabilitySummary"] = GetString(root, "capabilitySummary", "CapabilitySummary") ?? string.Empty;
            fields["runtime.hasGlobalPositionCapability"] = BoolText(GetBool(root, "hasGlobalPositionCapability", "HasGlobalPositionCapability"));
            fields["runtime.hasLocalPositionCapability"] = BoolText(GetBool(root, "hasLocalPositionCapability", "HasLocalPositionCapability"));
            fields["runtime.hasAttitudeCapability"] = BoolText(GetBool(root, "hasAttitudeCapability", "HasAttitudeCapability"));
            fields["runtime.hasDepthCapability"] = BoolText(GetBool(root, "hasDepthCapability", "HasDepthCapability"));
            fields["runtime.hasObstacleDetectionCapability"] = BoolText(GetBool(root, "hasObstacleDetectionCapability", "HasObstacleDetectionCapability"));
        }

        if (temporalEvidence is not null)
        {
            fields["runtime.fusionInputDomain"] = temporalEvidence.Domain;
            fields["runtime.cohortStartUtc"] = temporalEvidence.CohortStartUtc.ToString("O", CultureInfo.InvariantCulture);
            fields["runtime.cohortEndUtc"] = temporalEvidence.CohortEndUtc.ToString("O", CultureInfo.InvariantCulture);
            fields["runtime.oldestComponentObservationUtc"] = temporalEvidence.OldestObservationUtc.ToString("O", CultureInfo.InvariantCulture);
            fields["runtime.component.xy"] = temporalEvidence.HorizontalPosition.Mode;
            fields["runtime.component.z"] = temporalEvidence.VerticalPosition.Mode;
            fields["runtime.component.yaw"] = temporalEvidence.Yaw.Mode;
            fields["runtime.component.roll"] = temporalEvidence.Roll.Mode;
            fields["runtime.component.pitch"] = temporalEvidence.Pitch.Mode;
            fields["runtime.component.vxy"] = temporalEvidence.HorizontalVelocity.Mode;
            fields["runtime.component.vz"] = temporalEvidence.VerticalVelocity.Mode;
            fields["runtime.component.rates"] = temporalEvidence.AngularVelocity.Mode;
        }

        return new SensorStateDto
        {
            TimestampUtc = timestampUtc,
            VehicleId = vehicleId,

            SensorName = "RuntimeSensorSummary",
            SensorType = "runtime-summary",
            Source = "csharp-primary-runtime",
            Backend = "runtime-diagnostics",

            IsSimulated = isSimulated,
            IsReplay = isReplay,
            Provenance = provenance,
            IsEnabled = sensorCount > 0,
            IsHealthy = isHealthy,

            ConfiguredRateHz = null,
            EffectiveRateHz = null,
            LastSampleUtc = effectiveSampleUtc,
            TemporalEvidence = temporalEvidence,

            LastError = hasCritical
                ? string.IsNullOrWhiteSpace(summary)
                    ? "Runtime reported critical issue."
                    : summary
                : null,

            Metrics = metrics,
            Fields = fields,
            Freshness = BuildFreshness(effectiveSampleUtc, "runtime-summary")
        };
    }

    public DiagnosticsStateDto MapDiagnosticsStateFromRuntimeSummary(JsonElement root)
    {
        var now = _clock.UtcNow;
        var timestampUtc = RequireSummaryTimestampUtc(root, now, "timestampUtc", "TimestampUtc");
        _ = ReadSummarySchemaVersion(root);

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

    private static DateTime RequireSummaryTimestampUtc(JsonElement root, DateTime nowUtc, params string[] names)
    {
        if (!TryGetProperty(root, out var prop, names) || prop.ValueKind == JsonValueKind.Null)
            throw new JsonException($"Missing required RuntimeTelemetrySummary timestamp ({names[0]}).");

        var parsed = ParseStrictUtc(prop, names[0]);
        if (parsed == default || parsed > nowUtc)
            throw new JsonException($"Invalid or future RuntimeTelemetrySummary timestamp ({names[0]}).");
        return parsed;
    }

    private static DateTime? ReadOptionalSummaryTimestampUtc(JsonElement root, DateTime nowUtc, params string[] names)
    {
        if (!TryGetProperty(root, out var prop, names) || prop.ValueKind == JsonValueKind.Null)
            return null;

        var parsed = ParseStrictUtc(prop, names[0]);
        if (parsed == default || parsed > nowUtc)
            throw new JsonException($"Invalid or future RuntimeTelemetrySummary timestamp ({names[0]}).");
        return parsed;
    }

    private static DateTime ParseStrictUtc(JsonElement prop, string fieldName)
    {
        if (prop.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(
                prop.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var dto) &&
            dto.Offset == TimeSpan.Zero)
        {
            return DateTime.SpecifyKind(dto.UtcDateTime, DateTimeKind.Utc);
        }

        throw new JsonException($"Timestamp field '{fieldName}' must be an ISO-8601 UTC string.");
    }

    private static int ReadSummarySchemaVersion(JsonElement root)
    {
        if (!TryGetProperty(root, out var prop, "schemaVersion", "SchemaVersion") || prop.ValueKind == JsonValueKind.Null)
            return 1;

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var version) || version is not (1 or 2))
            throw new JsonException("Unsupported RuntimeTelemetrySummary schemaVersion.");

        return version;
    }

    private static bool? ReadStrictNullableBool(JsonElement root, params string[] names)
    {
        if (!TryGetProperty(root, out var prop, names) || prop.ValueKind == JsonValueKind.Null)
            return null;

        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new JsonException($"Boolean provenance field '{names[0]}' has invalid JSON type {prop.ValueKind}.")
        };
    }

    private static string ResolveSummaryProvenance(
        bool isSimulated,
        bool isReplay,
        bool? anySensorSimulated,
        bool? anySensorReplay,
        string? fusionDomain)
    {
        if (isSimulated && isReplay)
            return "SimulatedReplay";
        if (isSimulated)
            return "Simulated";
        if (isReplay)
            return "Replay";
        if (anySensorSimulated == false && (fusionDomain == "Physical" || (anySensorReplay == false && fusionDomain is null)))
            return "Physical";
        return "Unclassified";
    }

    private static FusionTemporalEvidenceDto? ReadOptionalTemporalEvidence(JsonElement root, DateTime nowUtc)
    {
        if (!TryGetProperty(root, out var te, "temporalEvidence", "TemporalEvidence") || te.ValueKind == JsonValueKind.Null)
            return null;

        if (te.ValueKind != JsonValueKind.Object)
            throw new JsonException("temporalEvidence must be a JSON object.");

        var domain = RequireNonEmptyString(te, "domain", "Domain");
        if (!ValidFusionDomains.Contains(domain))
            throw new JsonException($"Unsupported fusion temporal evidence domain '{domain}'.");

        var evaluatedUtc = RequireSummaryTimestampUtc(te, nowUtc, "evaluatedUtc", "EvaluatedUtc");
        var cohortStartUtc = RequireSummaryTimestampUtc(te, nowUtc, "cohortStartUtc", "CohortStartUtc");
        var cohortEndUtc = RequireSummaryTimestampUtc(te, nowUtc, "cohortEndUtc", "CohortEndUtc");
        var oldestObservationUtc = RequireSummaryTimestampUtc(te, nowUtc, "oldestObservationUtc", "OldestObservationUtc");

        if (cohortStartUtc > cohortEndUtc || cohortEndUtc > evaluatedUtc || oldestObservationUtc > cohortStartUtc)
            throw new JsonException("Inconsistent TemporalEvidence cohort timestamps.");

        bool requiresTruthTrace = domain == "SimulationTruth";

        var xy = ParseComponent(te, "horizontalPosition", "HorizontalPosition", cohortStartUtc, cohortEndUtc, requiresTruthTrace);
        var z = ParseComponent(te, "verticalPosition", "VerticalPosition", cohortStartUtc, cohortEndUtc, requiresTruthTrace);
        var yaw = ParseComponent(te, "yaw", "Yaw", cohortStartUtc, cohortEndUtc, requiresTruthTrace);
        var roll = ParseComponent(te, "roll", "Roll", cohortStartUtc, cohortEndUtc, requiresTruthTrace);
        var pitch = ParseComponent(te, "pitch", "Pitch", cohortStartUtc, cohortEndUtc, requiresTruthTrace);
        var vxy = ParseComponent(te, "horizontalVelocity", "HorizontalVelocity", cohortStartUtc, cohortEndUtc, requiresTruthTrace);
        var vz = ParseComponent(te, "verticalVelocity", "VerticalVelocity", cohortStartUtc, cohortEndUtc, requiresTruthTrace);
        var rates = ParseComponent(te, "angularVelocity", "AngularVelocity", cohortStartUtc, cohortEndUtc, requiresTruthTrace);

        FusionComponentEvidenceDto[] all = [xy, z, yaw, roll, pitch, vxy, vz, rates];
        if (!all.Any(c => c.Mode is "Measured" or "Derived"))
            throw new JsonException("TemporalEvidence must contain at least one Measured or Derived component.");

        var computedOldest = all
            .SelectMany(c => new[] { c.Observation, c.PreviousObservation })
            .Where(o => o is not null)
            .Select(o => o!.CaptureUtc)
            .Append(cohortStartUtc)
            .Min();

        if (oldestObservationUtc != computedOldest)
            throw new JsonException("TemporalEvidence oldestObservationUtc does not match component observations.");

        return new FusionTemporalEvidenceDto
        {
            Domain = domain,
            EvaluatedUtc = evaluatedUtc,
            CohortStartUtc = cohortStartUtc,
            CohortEndUtc = cohortEndUtc,
            OldestObservationUtc = oldestObservationUtc,
            HorizontalPosition = xy,
            VerticalPosition = z,
            Yaw = yaw,
            Roll = roll,
            Pitch = pitch,
            HorizontalVelocity = vxy,
            VerticalVelocity = vz,
            AngularVelocity = rates
        };
    }

    private static FusionComponentEvidenceDto ParseComponent(
        JsonElement parent,
        string camelName,
        string pascalName,
        DateTime cohortStartUtc,
        DateTime cohortEndUtc,
        bool requiresTruthTrace)
    {
        if (!TryGetProperty(parent, out var comp, camelName, pascalName) || comp.ValueKind != JsonValueKind.Object)
            throw new JsonException($"Missing or invalid TemporalEvidence component '{camelName}'.");

        var mode = RequireNonEmptyString(comp, "mode", "Mode");
        if (!ValidComponentModes.Contains(mode))
            throw new JsonException($"Invalid TemporalEvidence component mode '{mode}' for '{camelName}'.");

        var obs = ParseOptionalObservation(comp, "observation", "Observation", cohortEndUtc, requiresTruthTrace);
        var prev = ParseOptionalObservation(comp, "previousObservation", "PreviousObservation", cohortEndUtc, requiresTruthTrace);

        switch (mode)
        {
            case "Unavailable":
                if (obs is not null || prev is not null)
                    throw new JsonException($"Unavailable component '{camelName}' cannot carry observations.");
                break;

            case "Measured":
                if (obs is null || prev is not null || obs.CaptureUtc < cohortStartUtc)
                    throw new JsonException($"Measured component '{camelName}' requires a single in-cohort observation.");
                break;

            case "Held":
                if (obs is null || prev is not null)
                    throw new JsonException($"Held component '{camelName}' requires a single original observation.");
                break;

            case "Derived":
                if (obs is null || obs.CaptureUtc < cohortStartUtc)
                    throw new JsonException($"Derived component '{camelName}' requires a valid in-cohort observation.");
                if (prev is not null &&
                    (prev.CaptureUtc >= obs.CaptureUtc ||
                     prev.SensorId != obs.SensorId ||
                     prev.SourceId != obs.SourceId ||
                     prev.DataKind != obs.DataKind))
                    throw new JsonException($"Derived component '{camelName}' previousObservation must be an earlier sample from the same sensor.");
                break;
        }

        return new FusionComponentEvidenceDto
        {
            Mode = mode,
            Observation = obs,
            PreviousObservation = prev
        };
    }

    private static FusionObservationDto? ParseOptionalObservation(
        JsonElement comp,
        string camelName,
        string pascalName,
        DateTime cohortEndUtc,
        bool requiresTruthTrace)
    {
        if (!TryGetProperty(comp, out var prop, camelName, pascalName) || prop.ValueKind == JsonValueKind.Null)
            return null;

        if (prop.ValueKind != JsonValueKind.Object)
            throw new JsonException($"Observation '{camelName}' must be a JSON object.");

        var sampleId = RequireNonEmptyString(prop, "sampleId", "SampleId");
        var sensorId = RequireNonEmptyString(prop, "sensorId", "SensorId");
        var sourceId = RequireNonEmptyString(prop, "sourceId", "SourceId");
        var dataKind = RequireNonEmptyString(prop, "dataKind", "DataKind");
        var captureUtc = RequireSummaryTimestampUtc(prop, cohortEndUtc, "captureUtc", "CaptureUtc");

        string? truthTraceId = null;
        if (TryGetProperty(prop, out var traceProp, "truthTraceId", "TruthTraceId") &&
            traceProp.ValueKind != JsonValueKind.Null)
        {
            if (traceProp.ValueKind != JsonValueKind.String)
                throw new JsonException("truthTraceId must be a string or null.");
            var raw = traceProp.GetString();
            truthTraceId = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        }

        if (requiresTruthTrace != !string.IsNullOrWhiteSpace(truthTraceId))
            throw new JsonException("Observation truthTraceId does not match TemporalEvidence domain.");

        return new FusionObservationDto
        {
            SampleId = sampleId,
            SensorId = sensorId,
            SourceId = sourceId,
            DataKind = dataKind,
            CaptureUtc = captureUtc,
            TruthTraceId = truthTraceId
        };
    }

    private static string RequireNonEmptyString(JsonElement parent, params string[] names)
    {
        if (!TryGetProperty(parent, out var prop, names) ||
            prop.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(prop.GetString()))
            throw new JsonException($"Missing or invalid string field '{names[0]}'.");

        return prop.GetString()!.Trim();
    }
}