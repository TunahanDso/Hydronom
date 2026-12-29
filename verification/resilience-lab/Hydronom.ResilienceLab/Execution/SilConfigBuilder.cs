using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hydronom.Core.Vehicles;
using Hydronom.ResilienceLab.Domain;

namespace Hydronom.ResilienceLab.Execution;

public sealed record BuiltSilConfig(
    string ConfigJson,
    string ConfigDigestSha256,
    string? LinkProxyConfigJson,
    string? LinkProxyWrapperPath,
    ProfileConfigurationMode ProfileConfigMode,
    bool ProfileModifiedFromOriginal,
    IReadOnlyList<string> AddedAuxiliarySensors,
    IReadOnlyList<string> RemovedSensors);

/// <summary>
/// Builds deterministic, auditable JSON configurations for production <c>Hydronom.Runtime.dll --sil-session</c>
/// and <c>RuntimeAutonomyHost</c>. Explicitly tracks any deviation from the vehicle's original sensor profile
/// (HYD-RL-14: OriginalProfile vs ModifiedSensorDisabled vs ModifiedAuxiliarySensorAdded).
/// </summary>
public static class SilConfigBuilder
{
    public static BuiltSilConfig Build(
        ScenarioDefinition scenario,
        VehicleProfile profile,
        ResolvedRepoPaths paths,
        bool applyFaults,
        string isolatedWorkDir)
    {
        var activeFaults = applyFaults ? scenario.Faults : Array.Empty<FaultSpec>();

        double currentEast = scenario.Environment.CurrentEastMps;
        double currentNorth = scenario.Environment.CurrentNorthMps;
        double currentOsc = scenario.Environment.CurrentOscillationAmpMps;
        double? windNorth = scenario.Environment.WindNorthMps;
        double windOsc = scenario.Environment.WindOscillationAmpMps;
        double slipStart = scenario.Environment.GroundSlipStartSec;
        double slipEnd = scenario.Environment.GroundSlipEndSec;
        double slipFactor = scenario.Environment.GroundSlipFactor;
        double hiddenMassScale = scenario.Environment.HiddenMassScale;
        double hiddenDragScale = scenario.Environment.HiddenLinearDragScale;

        double? initialBatteryWh = scenario.Energy.InitialBatteryWh;
        double minReserveWh = scenario.Energy.MinReserveBatteryWh;
        bool enableEcoCruise = scenario.Mission.EnableEcoCruise;
        int abortAtTick = scenario.Mission.AbortAtTick;
        bool localVirtualArm = scenario.Mission.LocalVirtualArm;
        int hydRustReadTimeoutMs = scenario.Mission.HydRustReadTimeoutMs;

        bool origGps = profile.Sensors.HasGps;
        bool origImu = profile.Sensors.HasImu;
        bool origDepth = profile.Sensors.HasDepthSensor;
        bool origLidar = profile.Sensors.HasAny(
            Hydronom.Core.Vehicles.Sensors.VehicleSensorKind.Lidar,
            Hydronom.Core.Vehicles.Sensors.VehicleSensorKind.Sonar);

        string sensorSource = "Profile";
        bool enableGps = origGps;
        bool enableImu = origImu;
        bool enableDepth = origDepth;
        bool enableLidar = origLidar;
        double lidarNoiseMeters = 0.01;

        double? observedAgeBiasMs = null;
        double? maxEstimateAgeMs = null;

        bool useLinkProxy = false;
        var proxyRules = new List<Dictionary<string, object?>>();

        foreach (var fault in activeFaults)
        {
            switch (fault.Domain.ToLowerInvariant())
            {
                case "sensor_gps":
                    if (fault.FaultType.Equals("static_loss", StringComparison.OrdinalIgnoreCase))
                    {
                        sensorSource = "Config";
                        enableGps = false;
                        if (fault.Parameters.TryGetValue("enableDepthFallback", out var edf) && edf >= 0.5)
                            enableDepth = true;
                        if (fault.Parameters.TryGetValue("disableDepth", out var dd) && dd >= 0.5)
                            enableDepth = false;
                    }
                    else if (fault.FaultType.Equals("all_measurements_unavailable", StringComparison.OrdinalIgnoreCase))
                    {
                        sensorSource = "Config";
                        enableGps = false;
                        enableImu = false;
                        enableDepth = false;
                        enableLidar = false;
                    }
                    else if (fault.FaultType.Equals("delayed_observation_age_bias", StringComparison.OrdinalIgnoreCase))
                    {
                        observedAgeBiasMs = GetParam(fault, "observedAgeBiasMs", 2500.0);
                        maxEstimateAgeMs = GetParam(fault, "maxEstimateAgeMs", 1000.0);
                        initialBatteryWh ??= 50.0;
                    }
                    break;

                case "sensor_imu":
                    if (fault.FaultType.Equals("static_loss", StringComparison.OrdinalIgnoreCase))
                    {
                        sensorSource = "Config";
                        enableImu = false;
                    }
                    break;

                case "sensor_depth":
                    if (fault.FaultType.Equals("static_loss", StringComparison.OrdinalIgnoreCase))
                    {
                        sensorSource = "Config";
                        enableDepth = false;
                    }
                    break;

                case "sensor_lidar":
                    if (fault.FaultType.Equals("static_loss", StringComparison.OrdinalIgnoreCase))
                    {
                        sensorSource = "Config";
                        enableLidar = false;
                    }
                    else if (fault.FaultType.Equals("range_noise", StringComparison.OrdinalIgnoreCase))
                    {
                        sensorSource = "Config";
                        enableLidar = true;
                        lidarNoiseMeters = GetParam(fault, "noiseMeters", 0.75);
                    }
                    break;

                case "virtual_actuator":
                    if (fault.FaultType.Equals("actuator_unavailable", StringComparison.OrdinalIgnoreCase))
                    {
                        localVirtualArm = false;
                    }
                    else if (fault.FaultType is "reduced_efficiency" or "asymmetric_output" or "response_lag")
                    {
                        useLinkProxy = true;
                        proxyRules.Add(BuildProxyRule(fault, scenario.TickMs));
                    }
                    break;

                case "process_link":
                    if (fault.FaultType.Equals("session_cancellation", StringComparison.OrdinalIgnoreCase))
                    {
                        abortAtTick = fault.Start.TickIndex ?? (int)Math.Max(1, Math.Round((fault.Start.SimulationTimestampSec ?? 1.0) * 1000.0 / scenario.TickMs));
                    }
                    else if (fault.FaultType is "link_interruption" or "link_latency" or "packet_loss"
                             or "packet_corruption" or "missing_response" or "host_unexpected_exit" or "delayed_telemetry")
                    {
                        useLinkProxy = true;
                        if (fault.Parameters.TryGetValue("readTimeoutMs", out var rtMs))
                            hydRustReadTimeoutMs = (int)Math.Clamp(rtMs, 100, 15_000);
                        proxyRules.Add(BuildProxyRule(fault, scenario.TickMs));
                    }
                    break;

                case "energy":
                    if (fault.FaultType.Equals("low_initial_battery", StringComparison.OrdinalIgnoreCase) ||
                        fault.FaultType.Equals("reserve_threshold_crossing", StringComparison.OrdinalIgnoreCase) ||
                        fault.FaultType.Equals("mission_energy_insufficiency", StringComparison.OrdinalIgnoreCase))
                    {
                        initialBatteryWh = GetParam(fault, "initialBatteryWh", 10.05);
                        minReserveWh = GetParam(fault, "minReserveBatteryWh", 10.0);
                        enableEcoCruise = GetParam(fault, "enableEcoCruise", 1.0) >= 0.5;
                    }
                    else if (fault.FaultType.Equals("reduced_capacity", StringComparison.OrdinalIgnoreCase))
                    {
                        double baseWh = initialBatteryWh ?? 20.0;
                        double scale = Math.Clamp(GetParam(fault, "capacityScale", 0.5025), 0.05, 1.0);
                        initialBatteryWh = baseWh * scale;
                        minReserveWh = GetParam(fault, "minReserveBatteryWh", 10.0);
                        enableEcoCruise = true;
                    }
                    else if (fault.FaultType.Equals("unexpected_consumption", StringComparison.OrdinalIgnoreCase))
                    {
                        hiddenDragScale *= GetParam(fault, "dragMultiplier", 2.2);
                        hiddenMassScale *= GetParam(fault, "massMultiplier", 1.5);
                        if (fault.Parameters.TryGetValue("initialBatteryWh", out var bWh))
                            initialBatteryWh = bWh;
                    }
                    break;

                case "environment":
                    if (fault.FaultType is "cross_current" or "changing_current" or "underwater_current" or "crosswind")
                    {
                        currentEast += GetParam(fault, "currentEastMps", 0.0);
                        currentNorth += GetParam(fault, "currentNorthMps", 0.0);
                        currentOsc += GetParam(fault, "oscillationAmpMps", 0.0);
                    }
                    else if (fault.FaultType.Equals("ground_slip", StringComparison.OrdinalIgnoreCase))
                    {
                        slipStart = fault.Start.SimulationTimestampSec ?? ((fault.Start.TickIndex ?? 10) * scenario.TickMs / 1000.0);
                        double dur = fault.DurationSec ?? 20.0;
                        slipEnd = slipStart + Math.Max(1.0, dur);
                        slipFactor = Math.Clamp(GetParam(fault, "slipFactor", 0.55), 0.0, 0.75);
                    }
                    else if (fault.FaultType.Equals("payload_change", StringComparison.OrdinalIgnoreCase))
                    {
                        hiddenMassScale *= GetParam(fault, "massScale", 1.45);
                    }
                    else if (fault.FaultType is "reduced_wind" or "oscillating_wind")
                    {
                        if (fault.Parameters.TryGetValue("windNorthMps", out var wN))
                            windNorth = wN;
                        windOsc += GetParam(fault, "windOscillationAmpMps", 0.0);
                    }
                    break;
            }
        }

        // HYD-RL-14: Classify exact sensor profile integrity delta vs original vehicle profile
        var addedAux = new List<string>();
        var removed = new List<string>();
        if (enableGps && !origGps) addedAux.Add("sim_gps");
        if (!enableGps && origGps) removed.Add("sim_gps");
        if (enableImu && !origImu) addedAux.Add("sim_imu");
        if (!enableImu && origImu) removed.Add("sim_imu");
        if (enableDepth && !origDepth) addedAux.Add("sim_depth");
        if (!enableDepth && origDepth) removed.Add("sim_depth");
        if (enableLidar && !origLidar) addedAux.Add("sim_lidar");
        if (!enableLidar && origLidar) removed.Add("sim_lidar");

        var profileMode = addedAux.Count > 0
            ? ProfileConfigurationMode.ModifiedAuxiliarySensorAdded
            : (removed.Count > 0 ? ProfileConfigurationMode.ModifiedSensorDisabled : ProfileConfigurationMode.OriginalProfile);
        bool profileModified = addedAux.Count > 0;

        string hydRustExecutable = paths.HydRustHostExePath;
        string? proxyConfigJson = null;
        string? wrapperPath = null;

        if (useLinkProxy)
        {
            Directory.CreateDirectory(isolatedWorkDir);
            string proxyCfgPath = Path.Combine(isolatedWorkDir, "link_proxy_config.json");
            string proxyLogPath = Path.Combine(isolatedWorkDir, "link_proxy_events.jsonl");
            var proxyConfig = new Dictionary<string, object?>
            {
                ["realHydRustHostPath"] = paths.HydRustHostExePath,
                ["eventLogPath"] = proxyLogPath,
                ["seed"] = scenario.Seed,
                ["rules"] = proxyRules
            };
            proxyConfigJson = JsonSerializer.Serialize(proxyConfig, ResilienceJson.Pretty);
            File.WriteAllText(proxyCfgPath, proxyConfigJson, new UTF8Encoding(false));

            string linkProxyExe = Path.ChangeExtension(paths.LinkProxyDllPath, OperatingSystem.IsWindows() ? ".exe" : null);
            if (OperatingSystem.IsWindows() && File.Exists(linkProxyExe))
            {
                hydRustExecutable = linkProxyExe;
                wrapperPath = proxyCfgPath;
            }
            else if (OperatingSystem.IsWindows())
            {
                string cmdShim = Path.Combine(isolatedWorkDir, "hydrust-link-proxy.cmd");
                string dotnetExe = Environment.ProcessPath ?? "dotnet";
                File.WriteAllText(cmdShim,
                    $"@echo off\r\nset \"HYDRONOM_RL_PROXY_CONFIG={proxyCfgPath}\"\r\n\"{dotnetExe}\" \"{paths.LinkProxyDllPath}\" %*\r\n",
                    Encoding.ASCII);
                hydRustExecutable = cmdShim;
                wrapperPath = proxyCfgPath;
            }
            else
            {
                string shShim = Path.Combine(isolatedWorkDir, "hydrust-link-proxy.sh");
                File.WriteAllText(shShim,
                    $"#!/bin/sh\nexport HYDRONOM_RL_PROXY_CONFIG=\"{proxyCfgPath}\"\nexec dotnet \"{paths.LinkProxyDllPath}\" \"$@\"\n",
                    new UTF8Encoding(false));
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(shShim,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
                hydRustExecutable = shShim;
                wrapperPath = proxyCfgPath;
            }
        }

        var adtSection = new Dictionary<string, object?>
        {
            ["Mode"] = scenario.Mission.AdtMode,
            ["SilEnergyWh"] = (initialBatteryWh ?? 200.0).ToString(CultureInfo.InvariantCulture),
            ["MinRemainingEnergyWh"] = minReserveWh.ToString(CultureInfo.InvariantCulture),
            ["RolloutDeadlineMs"] = "100",
            ["EnableEcoCruise"] = enableEcoCruise ? "true" : "false",
            ["AllowRolloutWithObstacles"] = "true",
            ["AdaptiveControlFromActiveTwin"] = "false"
        };
        if (observedAgeBiasMs.HasValue)
            adtSection["ObservedAgeBiasMs"] = observedAgeBiasMs.Value.ToString(CultureInfo.InvariantCulture);
        if (maxEstimateAgeMs.HasValue)
            adtSection["MaxEstimateAgeMs"] = maxEstimateAgeMs.Value.ToString(CultureInfo.InvariantCulture);

        var firstWp = scenario.Mission.Waypoints[0];
        var silSection = new Dictionary<string, object?>
        {
            ["LongMission"] = scenario.Mission.LongMission ? "true" : "false",
            ["Ticks"] = Math.Max(1, (int)Math.Ceiling(scenario.SimulationDurationSec * 1000.0 / scenario.TickMs)),
            ["MaxSimSeconds"] = scenario.SimulationDurationSec.ToString(CultureInfo.InvariantCulture),
            ["TaskName"] = scenario.Mission.TaskName,
            ["TargetX"] = firstWp.X.ToString(CultureInfo.InvariantCulture),
            ["TargetY"] = firstWp.Y.ToString(CultureInfo.InvariantCulture),
            ["TargetZ"] = firstWp.Z.ToString(CultureInfo.InvariantCulture),
            ["Arm"] = scenario.InitialState.Armed,
            ["EmitPerTick"] = true,
            ["ArrivalRadiusM"] = scenario.Mission.ArrivalRadiusM.ToString(CultureInfo.InvariantCulture),
            ["VerticalArrivalRadiusM"] = scenario.Mission.VerticalArrivalRadiusM.ToString(CultureInfo.InvariantCulture),
            ["StationHoldSeconds"] = scenario.Mission.StationHoldSeconds.ToString(CultureInfo.InvariantCulture),
            ["MinReserveBatteryWh"] = minReserveWh.ToString(CultureInfo.InvariantCulture),
            ["CurrentOscillationAmpMps"] = currentOsc.ToString(CultureInfo.InvariantCulture),
            ["WindOscillationAmpMps"] = windOsc.ToString(CultureInfo.InvariantCulture),
            ["EnableSailTacking"] = scenario.Mission.EnableSailTacking ? "true" : "false",
            ["GroundSlipStartSec"] = slipStart.ToString(CultureInfo.InvariantCulture),
            ["GroundSlipEndSec"] = slipEnd.ToString(CultureInfo.InvariantCulture),
            ["GroundSlipFactor"] = slipFactor.ToString(CultureInfo.InvariantCulture),
            ["AbortAtTick"] = abortAtTick
        };

        if (initialBatteryWh.HasValue)
            silSection["InitialBatteryWh"] = initialBatteryWh.Value.ToString(CultureInfo.InvariantCulture);

        if (scenario.Mission.LongMission)
        {
            silSection["Waypoints"] = scenario.Mission.Waypoints.Select(w => new
            {
                X = w.X.ToString(CultureInfo.InvariantCulture),
                Y = w.Y.ToString(CultureInfo.InvariantCulture),
                Z = w.Z.ToString(CultureInfo.InvariantCulture)
            }).ToArray();
        }

        if (scenario.Mission.Obstacles.Count > 0)
        {
            silSection["Obstacles"] = scenario.Mission.Obstacles.Select(o => new
            {
                o.Id,
                X = o.X.ToString(CultureInfo.InvariantCulture),
                Y = o.Y.ToString(CultureInfo.InvariantCulture),
                Z = o.Z.ToString(CultureInfo.InvariantCulture),
                RadiusM = o.RadiusM.ToString(CultureInfo.InvariantCulture)
            }).ToArray();
        }

        var cfg = new Dictionary<string, object?>
        {
            ["Simulation"] = new Dictionary<string, object?>
            {
                ["Mode"] = "Sim",
                ["AllowExternalPoseOverride"] = false,
                ["CurrentEastMps"] = currentEast.ToString(CultureInfo.InvariantCulture),
                ["CurrentNorthMps"] = currentNorth.ToString(CultureInfo.InvariantCulture),
                ["WindNorthMps"] = windNorth?.ToString(CultureInfo.InvariantCulture),
                ["HiddenPlant"] = new Dictionary<string, object?>
                {
                    ["MassScale"] = hiddenMassScale.ToString(CultureInfo.InvariantCulture),
                    ["InertiaScale"] = "1.0",
                    ["LinearDragScale"] = hiddenDragScale.ToString(CultureInfo.InvariantCulture),
                    ["AngularDragScale"] = "1.0",
                    ["SailEfficiencyScale"] = "1.0",
                    ["RudderEfficiencyScale"] = "1.0"
                }
            },
            ["SensorSource"] = new { Type = "None" },
            ["VehicleProfile"] = new
            {
                Enabled = true,
                ProfilesRoot = paths.ProfilesRoot,
                ProfileId = profile.Identity.ProfileId,
                VehicleId = profile.Identity.VehicleId,
                SensorSource = sensorSource
            },
            ["Execution"] = new
            {
                HydRustHost = new
                {
                    Enabled = scenario.Mission.RequireHydRustHost,
                    ExecutablePath = hydRustExecutable,
                    ExecutorId = "hydrust-rl-01",
                    LocalVirtualArm = localVirtualArm,
                    StepBudgetUs = 4000,
                    ReadTimeoutMs = hydRustReadTimeoutMs,
                    SessionId = 8100 + Math.Abs(scenario.Seed % 1000),
                    SessionEpoch = 1
                }
            },
            ["ActiveDigitalTwin"] = adtSection,
            ["SilSession"] = silSection,
            ["ScenarioRuntime"] = new { Enabled = false },
            ["MotorController"] = new { Type = "Mock" },
            ["AI"] = new { Provider = "disabled" },
            ["Runtime"] = new
            {
                TickMs = scenario.TickMs,
                DecisionStateMode = "EstimatedOnly",
                EnforceMissionObservability = true,
                UseSyntheticStateWhenNoExternal = true,
                Cognition = new { Enabled = false },
                TelemetrySummary = new
                {
                    Enabled = true,
                    VehicleId = profile.Identity.VehicleId,
                    Every = 1,
                    RandomSeed = scenario.Seed,
                    EnableDefaultSimSensors = enableImu || enableGps || enableDepth || enableLidar,
                    EnableImu = enableImu,
                    EnableGps = enableGps,
                    EnableDepth = enableDepth,
                    EnableLidar = enableLidar,
                    EnableCamera = false,
                    Lidar = new
                    {
                        NoiseMeters = lidarNoiseMeters
                    }
                }
            }
        };

        string json = JsonSerializer.Serialize(cfg, ResilienceJson.Pretty);
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
        return new BuiltSilConfig(
            ConfigJson: json,
            ConfigDigestSha256: digest,
            LinkProxyConfigJson: proxyConfigJson,
            LinkProxyWrapperPath: wrapperPath,
            ProfileConfigMode: profileMode,
            ProfileModifiedFromOriginal: profileModified,
            AddedAuxiliarySensors: addedAux,
            RemovedSensors: removed);
    }

    private static Dictionary<string, object?> BuildProxyRule(FaultSpec fault, int tickMs)
    {
        int startFrame = fault.Start.TriggerKind switch
        {
            FaultTriggerKind.TickIndex => Math.Max(1, fault.Start.TickIndex ?? 10),
            FaultTriggerKind.SimulationTimestamp => Math.Max(1, (int)Math.Round((fault.Start.SimulationTimestampSec ?? 0.5) * 1000.0 / tickMs)),
            _ => 10
        };
        int? durationFrames = fault.DurationSec is { } d && d > 0
            ? Math.Max(1, (int)Math.Round(d * 1000.0 / tickMs))
            : null;

        return new Dictionary<string, object?>
        {
            ["faultId"] = fault.FaultId,
            ["domain"] = fault.Domain,
            ["faultType"] = fault.FaultType,
            ["startFrame"] = startFrame,
            ["durationFrames"] = durationFrames,
            ["parameters"] = fault.Parameters
        };
    }

    private static double GetParam(FaultSpec fault, string key, double fallback) =>
        fault.Parameters.TryGetValue(key, out var val) && double.IsFinite(val) ? val : fallback;
}
