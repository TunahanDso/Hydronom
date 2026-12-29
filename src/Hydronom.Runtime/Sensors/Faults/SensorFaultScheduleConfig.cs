using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Sensors.Common.Models;
using Microsoft.Extensions.Configuration;

namespace Hydronom.Runtime.Sensors.Faults;

public enum ScheduledRuntimeSensorFaultType
{
    None = 0,
    GpsDropout = 1,
    GpsLatency = 2,
    ImuStuck = 3,
    ImuBiasDrift = 4,
    DepthOffset = 5,
    Outlier = 6,
    LidarEmptyScan = 7,
    LidarPartialScan = 8,
    WrongFrame = 9,
    StaleMeasurement = 10
}

public enum LatencyQueueExitPolicy
{
    /// <summary>
    /// On fault-window exit, explicitly discard all pending delayed entries in the FIFO queue,
    /// recording exact discard counts and reasons, and immediately resume fresh live delivery.
    /// </summary>
    DiscardPendingOnFaultEnd = 0,

    /// <summary>
    /// On fault-window exit, continue draining pending delayed entries in strict FIFO order
    /// (without silent drops) until the queue is empty; sensor restoration is declared only
    /// once the FIFO queue is fully drained and a fresh non-delayed sample is delivered.
    /// </summary>
    DrainPendingOnFaultEnd = 1
}

public sealed record ScheduledRuntimeSensorFaultRule(
    string FaultId,
    string TargetSensor,
    ScheduledRuntimeSensorFaultType FaultType,
    double StartSimTimeSec,
    double EndSimTimeSec,
    double LatencySec = 0.0,
    Vec3 ConstantBias = default,
    Vec3 RandomWalkStdDevPerSqrtSec = default,
    double OffsetMeters = 0.0,
    Vec3 OutlierOffset = default,
    double RetainedFraction = 0.5,
    string WrongFrameId = "wrong_frame",
    double StaleAgeMs = 5_000.0,
    int SeedOffset = 0,
    LatencyQueueExitPolicy LatencyExitPolicy = LatencyQueueExitPolicy.DiscardPendingOnFaultEnd)
{
    /// <summary>
    /// Deterministic composition precedence for overlapping simultaneous rules on the same sensor.
    /// Lower numeric priority executes first (suppression/latency before value mutation before metadata/age faults).
    /// </summary>
    public int CompositionPrecedence => FaultType switch
    {
        ScheduledRuntimeSensorFaultType.GpsDropout => 10,
        ScheduledRuntimeSensorFaultType.LidarEmptyScan => 20,
        ScheduledRuntimeSensorFaultType.GpsLatency => 30,
        ScheduledRuntimeSensorFaultType.ImuStuck => 40,
        ScheduledRuntimeSensorFaultType.ImuBiasDrift => 50,
        ScheduledRuntimeSensorFaultType.DepthOffset => 60,
        ScheduledRuntimeSensorFaultType.Outlier => 70,
        ScheduledRuntimeSensorFaultType.LidarPartialScan => 80,
        ScheduledRuntimeSensorFaultType.WrongFrame => 90,
        ScheduledRuntimeSensorFaultType.StaleMeasurement => 100,
        _ => 999
    };
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(FaultId))
            throw new InvalidOperationException("SENSOR_FAULT_INVALID: FaultId is required.");
        if (string.IsNullOrWhiteSpace(TargetSensor))
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): TargetSensor is required.");
        if (FaultType == ScheduledRuntimeSensorFaultType.None)
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): FaultType must be specified.");
        if (!double.IsFinite(StartSimTimeSec) || StartSimTimeSec < 0.0)
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): StartSimTimeSec must be finite and >= 0.");
        if (!double.IsFinite(EndSimTimeSec) || EndSimTimeSec < StartSimTimeSec)
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): EndSimTimeSec must be finite and >= StartSimTimeSec.");
        if (!double.IsFinite(LatencySec) || LatencySec < 0.0)
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): LatencySec must be finite and >= 0.");
        if (!IsFiniteVec(ConstantBias))
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): ConstantBias must be finite.");
        if (!IsNonNegativeFiniteVec(RandomWalkStdDevPerSqrtSec))
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): RandomWalkStdDevPerSqrtSec must be finite and non-negative.");
        if (!double.IsFinite(OffsetMeters))
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): OffsetMeters must be finite.");
        if (!IsFiniteVec(OutlierOffset))
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): OutlierOffset must be finite.");
        if (!double.IsFinite(RetainedFraction) || RetainedFraction <= 0.0 || RetainedFraction >= 1.0)
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): RetainedFraction must be in (0, 1).");
        if (string.IsNullOrWhiteSpace(WrongFrameId))
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): WrongFrameId must be non-empty.");
        if (!double.IsFinite(StaleAgeMs) || StaleAgeMs <= 0.0)
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): StaleAgeMs must be finite and > 0.");

        if (FaultType == ScheduledRuntimeSensorFaultType.GpsLatency && LatencySec <= 1e-9)
            throw new InvalidOperationException($"SENSOR_FAULT_INVALID({FaultId}): GpsLatency requires LatencySec > 0.");
    }

    public bool IsActiveAt(double simTimeSec) =>
        simTimeSec >= StartSimTimeSec - 1e-9 && simTimeSec <= EndSimTimeSec + 1e-9;

    public string ClassifyPhase(double simTimeSec)
    {
        if (simTimeSec < StartSimTimeSec - 1e-9) return "PreFault";
        if (simTimeSec <= EndSimTimeSec + 1e-9) return "DuringFault";
        return "PostFault";
    }

    /// <summary>
    /// Matches a backend deterministically by stable SensorId (e.g. "gps0", "imu0", "depth0", "lidar0"),
    /// source ID (e.g. "sim_gps", profile mount id/source), calibration ID suffix, or canonical sensor kind
    /// ("gps", "gnss", "imu", "depth", "baro", "lidar").
    /// </summary>
    public bool MatchesBackend(SensorIdentity identity, string? profileMountId = null)
    {
        string target = TargetSensor.Trim();
        if (string.Equals(target, identity.SensorId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(target, identity.SourceId, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(profileMountId) &&
             string.Equals(target, profileMountId.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        string normalized = target.ToLowerInvariant();
        return identity.DataKind switch
        {
            SensorDataKind.Gps => normalized is "gps" or "gnss" or "sim_gps" or "gps0",
            SensorDataKind.Imu => normalized is "imu" or "sim_imu" or "imu0",
            SensorDataKind.Depth => normalized is "depth" or "baro" or "pressure" or "sim_depth" or "depth0",
            SensorDataKind.Dvl => normalized is "dvl" or "sim_dvl" or "dvl0",
            SensorDataKind.Lidar => normalized is "lidar" or "laser" or "sim_lidar" or "lidar0",
            _ => false
        };
    }

    private static bool IsFiniteVec(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static bool IsNonNegativeFiniteVec(Vec3 v) =>
        IsFiniteVec(v) && v.X >= 0.0 && v.Y >= 0.0 && v.Z >= 0.0;
}

public sealed record SensorFaultScheduleConfig(
    IReadOnlyList<ScheduledRuntimeSensorFaultRule> Rules,
    int BaseSeed,
    string? AuditOutputPath)
{
    public static readonly SensorFaultScheduleConfig Empty = new(Array.Empty<ScheduledRuntimeSensorFaultRule>(), 0, null);
    public bool HasRules => Rules.Count > 0;

    /// <summary>
    /// Fail-closed guard: scheduled sensor fault injection is strictly forbidden in non-Sim execution modes
    /// (Real, Hardware, Hybrid, Replay, missing, or unknown). Must be called at startup BEFORE opening sensors.
    /// </summary>
    public static void ValidateSimulationOnlyModeOrThrow(IConfiguration config, SensorFaultScheduleConfig schedule)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(schedule);

        if (!schedule.HasRules)
            return;

        string? simMode = config["Simulation:Mode"]?.Trim();
        if (!string.Equals(simMode, "Sim", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"SENSOR_FAULT_INJECTION_SIM_ONLY: Scheduled sensor fault injection ({schedule.Rules.Count} rule(s)) " +
                $"is strictly forbidden when Simulation:Mode='{simMode ?? "(missing)"}'. Only Simulation:Mode='Sim' is permitted.");
        }

        if (bool.TryParse(config["Simulation:AllowExternalPoseOverride"], out bool allowExt) && allowExt)
        {
            throw new InvalidOperationException(
                "SENSOR_FAULT_INJECTION_SIM_ONLY: Scheduled sensor fault injection is forbidden when Simulation:AllowExternalPoseOverride=true.");
        }
    }

    public static SensorFaultScheduleConfig ParseFromConfiguration(IConfiguration config, int defaultSeed = 1337)
    {
        ArgumentNullException.ThrowIfNull(config);

        var rules = new List<ScheduledRuntimeSensorFaultRule>();
        ReadRulesFromSection(config.GetSection("Simulation:SensorFaults"), rules);
        ReadRulesFromSection(config.GetSection("SilSession:SensorFaults"), rules);

        string? auditPath = config["SilSession:SensorFaultAuditPath"]?.Trim();
        if (string.IsNullOrWhiteSpace(auditPath))
            auditPath = config["Simulation:SensorFaultAuditPath"]?.Trim();
        if (string.IsNullOrWhiteSpace(auditPath))
            auditPath = null;

        int seed = defaultSeed;
        if (int.TryParse(config["Simulation:SensorFaultSeed"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int explicitSeed))
            seed = explicitSeed;
        else if (int.TryParse(config["Runtime:TelemetrySummary:RandomSeed"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int rtSeed))
            seed = rtSeed;
        else if (int.TryParse(config["Sensors:RandomSeed"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int sSeed))
            seed = sSeed;

        // Validate all rules and reject duplicate FaultIds deterministically
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
        {
            rule.Validate();
            if (!seenIds.Add(rule.FaultId))
                throw new InvalidOperationException($"SENSOR_FAULT_DUPLICATE_ID: Duplicate FaultId '{rule.FaultId}'.");
        }

        return new SensorFaultScheduleConfig(rules, seed, auditPath);
    }

    private static void ReadRulesFromSection(IConfigurationSection section, List<ScheduledRuntimeSensorFaultRule> target)
    {
        if (!section.Exists())
            return;

        int idx = 0;
        foreach (var child in section.GetChildren())
        {
            idx++;
            string faultId = child["FaultId"]?.Trim()
                ?? child["Id"]?.Trim()
                ?? $"fault_{target.Count + 1}";
            string targetSensor = child["TargetSensor"]?.Trim()
                ?? child["SensorId"]?.Trim()
                ?? child["Sensor"]?.Trim()
                ?? string.Empty;
            string rawType = child["FaultType"]?.Trim()
                ?? child["Type"]?.Trim()
                ?? string.Empty;

            var faultType = ParseFaultType(rawType, faultId);
            double startSec = ReadDouble(child, "StartSimTimeSec", ReadDouble(child, "StartSec", 0.0));
            double endSec = ReadDouble(child, "EndSimTimeSec", ReadDouble(child, "EndSec", startSec));
            double latencySec = ReadDouble(child, "LatencySec", 0.0);
            double biasX = ReadDouble(child, "BiasX", 0.0);
            double biasY = ReadDouble(child, "BiasY", 0.0);
            double biasZ = ReadDouble(child, "BiasZ", 0.0);
            double rwX = ReadDouble(child, "RandomWalkX", ReadDouble(child, "RandomWalkStdDev", 0.0));
            double rwY = ReadDouble(child, "RandomWalkY", ReadDouble(child, "RandomWalkStdDev", 0.0));
            double rwZ = ReadDouble(child, "RandomWalkZ", ReadDouble(child, "RandomWalkStdDev", 0.0));
            double offsetM = ReadDouble(child, "OffsetMeters", ReadDouble(child, "DepthOffsetMeters", 0.0));
            double outX = ReadDouble(child, "OutlierX", 0.0);
            double outY = ReadDouble(child, "OutlierY", 0.0);
            double outZ = ReadDouble(child, "OutlierZ", 0.0);
            double retainedFraction = ReadDouble(child, "RetainedFraction", 0.5);
            string wrongFrameId = child["WrongFrameId"]?.Trim() ?? "wrong_frame";
            double staleAgeMs = ReadDouble(child, "StaleAgeMs", 5_000.0);
            int seedOffset = int.TryParse(child["SeedOffset"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int so)
                ? so
                : idx * 31;
            var exitPolicy = ParseLatencyExitPolicy(child["LatencyQueueExitPolicy"] ?? child["LatencyExitPolicy"], faultId);

            target.Add(new ScheduledRuntimeSensorFaultRule(
                FaultId: faultId,
                TargetSensor: targetSensor,
                FaultType: faultType,
                StartSimTimeSec: startSec,
                EndSimTimeSec: endSec,
                LatencySec: latencySec,
                ConstantBias: new Vec3(biasX, biasY, biasZ),
                RandomWalkStdDevPerSqrtSec: new Vec3(rwX, rwY, rwZ),
                OffsetMeters: offsetM,
                OutlierOffset: new Vec3(outX, outY, outZ),
                RetainedFraction: retainedFraction,
                WrongFrameId: wrongFrameId,
                StaleAgeMs: staleAgeMs,
                SeedOffset: seedOffset,
                LatencyExitPolicy: exitPolicy));
        }
    }

    public static LatencyQueueExitPolicy ParseLatencyExitPolicy(string? raw, string faultId)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return LatencyQueueExitPolicy.DiscardPendingOnFaultEnd;

        string key = raw.Trim().Replace("-", "_", StringComparison.Ordinal).ToLowerInvariant();
        return key switch
        {
            "discard" or "discardpending" or "discard_pending" or "discardpendingonfaultend" or "discard_pending_on_fault_end" =>
                LatencyQueueExitPolicy.DiscardPendingOnFaultEnd,
            "drain" or "drainpending" or "drain_pending" or "drainpendingonfaultend" or "drain_pending_on_fault_end" =>
                LatencyQueueExitPolicy.DrainPendingOnFaultEnd,
            _ => throw new InvalidOperationException($"SENSOR_FAULT_INVALID({faultId}): Unsupported LatencyQueueExitPolicy '{raw}'.")
        };
    }

    public static ScheduledRuntimeSensorFaultType ParseFaultType(string raw, string faultId)
    {
        string key = (raw ?? string.Empty).Trim().Replace("-", "_", StringComparison.Ordinal).ToLowerInvariant();
        return key switch
        {
            "gpsdropout" or "gps_dropout" or "dropout" or "loss" or "blackout" => ScheduledRuntimeSensorFaultType.GpsDropout,
            "gpslatency" or "gps_latency" or "latency" or "delayed" or "delay" => ScheduledRuntimeSensorFaultType.GpsLatency,
            "imustuck" or "imu_stuck" or "stuck" or "frozen" or "freeze" => ScheduledRuntimeSensorFaultType.ImuStuck,
            "imubiasdrift" or "imu_bias_drift" or "biasdrift" or "bias_drift" or "drift" => ScheduledRuntimeSensorFaultType.ImuBiasDrift,
            "depthoffset" or "depth_offset" or "depthbias" or "depth_bias" or "offset" => ScheduledRuntimeSensorFaultType.DepthOffset,
            "outlier" or "spike" => ScheduledRuntimeSensorFaultType.Outlier,
            "lidaremptyscan" or "lidar_empty_scan" or "empty_scan" => ScheduledRuntimeSensorFaultType.LidarEmptyScan,
            "lidarpartialscan" or "lidar_partial_scan" or "partial_scan" => ScheduledRuntimeSensorFaultType.LidarPartialScan,
            "wrongframe" or "wrong_frame" => ScheduledRuntimeSensorFaultType.WrongFrame,
            "stalemeasurement" or "stale_measurement" or "stale" => ScheduledRuntimeSensorFaultType.StaleMeasurement,
            _ => throw new InvalidOperationException($"SENSOR_FAULT_INVALID({faultId}): Unsupported FaultType '{raw}'.")
        };
    }

    private static double ReadDouble(IConfigurationSection section, string key, double fallback)
    {
        string? raw = section[key];
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            return value;
        throw new InvalidOperationException($"SENSOR_FAULT_INVALID: Non-numeric value '{raw}' for '{key}'.");
    }
}
