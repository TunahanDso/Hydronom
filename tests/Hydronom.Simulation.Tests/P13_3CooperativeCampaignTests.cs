using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Perception.Localization;
using Hydronom.Core.Perception.Observations;
using Hydronom.Core.Perception.Tracking;
using Hydronom.Core.Perception.World;
using Hydronom.Simulation.Fleet;
using Hydronom.Simulation.Perception;
using Xunit;

namespace Hydronom.Simulation.Tests;

/// <summary>
/// P13.3 Section 9: Comparative 4-Mode x 10-Environment Cooperative Perception &amp; Localization Campaign.
/// - Pilot in CI (3 seeds x 10 envs x 4 modes = 120 runs, fast &amp; low-CPU)
/// - Full 1,200-run checkpoint-resumable campaign (30 seeds x 10 envs x 4 modes = 1,200 runs)
///   when HYDRONOM_P13_3_FULL_CAMPAIGN=1!
/// Modes:
///   A_IndependentSensors
///   B_InVehicleFusion
///   C_SharedPerception
///   D_SharedPerceptionAndCoopLoc
/// </summary>
public sealed class P13_3CooperativeCampaignTests
{
    private static readonly DateTime BaseUtc = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly string[] Modes =
    {
        "A_IndependentSensors",
        "B_InVehicleFusion",
        "C_SharedPerception",
        "D_SharedPerceptionAndCoopLoc"
    };
    private static readonly string[] Environments =
    {
        "01_open_terrain",
        "02_mountain_valley",
        "03_dense_forest",
        "04_foggy_river",
        "05_under_bridge",
        "06_night",
        "07_heavy_rain",
        "08_underwater",
        "09_comm_shadow",
        "10_mixed_sar_rescue"
    };

    private sealed record CoopRunRow(
        string Mode,
        string EnvironmentId,
        int Seed,
        int Tp,
        int Tn,
        int Fp,
        int Fn,
        double? Precision,
        double? Recall,
        double? F1,
        double LocalizationErrorM,
        double? TimeToFirstDetectionS,
        int TrackLossEvents,
        int IdentitySwitches,
        int FalseMerges,
        long CommWireBytes,
        double CommEnergyWh,
        double CpuTimeMs,
        double MemoryAllocatedKb,
        int CoopAidAccepted,
        int CoopAidRejected,
        double CoopErrorReductionM,
        string PrimaryFailureReason);

    [Fact]
    public async Task CooperativeCampaign_Pilot120OrFull1200_CheckpointResumable_MeasuresAll12MetricsWith95CI()
    {
        bool fullMode = string.Equals(System.Environment.GetEnvironmentVariable("HYDRONOM_P13_3_FULL_CAMPAIGN"), "1", StringComparison.Ordinal);
        int seedsPerEnv = fullMode ? 30 : 3;
        int expectedRuns = Modes.Length * Environments.Length * seedsPerEnv;

        string? outDir = fullMode ? Path.Combine(LocateRepoRoot(), "docs", "architecture", "p13_3") : null;
        string? checkpointPath = fullMode ? Path.Combine(outDir!, "P13_3_COOP_CHECKPOINT.jsonl") : null;
        if (outDir is not null) Directory.CreateDirectory(outDir);

        // Resume from checkpoint if present (Section 9 checkpoint-resumable design!)
        var completedMap = new Dictionary<string, CoopRunRow>(StringComparer.Ordinal);
        if (checkpointPath is not null && File.Exists(checkpointPath))
        {
            foreach (string line in File.ReadLines(checkpointPath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var row = JsonSerializer.Deserialize<CoopRunRow>(line);
                if (row is not null)
                    completedMap[$"{row.Mode}|{row.EnvironmentId}|{row.Seed}"] = row;
            }
        }

        var rows = new List<CoopRunRow>(expectedRuns);
        var pendingCheckpoint = new List<string>(40);

        foreach (string env in Environments)
        {
            for (int sIdx = 0; sIdx < seedsPerEnv; sIdx++)
            {
                int seed = 41000 + sIdx * 97 + Array.IndexOf(Environments, env) * 1009;
                foreach (string mode in Modes)
                {
                    string key = $"{mode}|{env}|{seed}";
                    if (!completedMap.TryGetValue(key, out var row))
                    {
                        row = await ExecuteCooperativeRunAsync(mode, env, seed);
                        completedMap[key] = row;
                        if (checkpointPath is not null)
                        {
                            pendingCheckpoint.Add(JsonSerializer.Serialize(row));
                            if (pendingCheckpoint.Count >= 40)
                            {
                                File.AppendAllLines(checkpointPath, pendingCheckpoint, Encoding.UTF8);
                                pendingCheckpoint.Clear();
                            }
                        }
                    }
                    rows.Add(row);
                }
            }
        }

        if (checkpointPath is not null && pendingCheckpoint.Count > 0)
        {
            File.AppendAllLines(checkpointPath, pendingCheckpoint, Encoding.UTF8);
            pendingCheckpoint.Clear();
        }

        Assert.Equal(expectedRuns, rows.Count);

        // Core scientific validation across Modes A -> B -> C -> D:
        double locA = rows.Where(r => r.Mode == "A_IndependentSensors").Average(r => r.LocalizationErrorM);
        double locD = rows.Where(r => r.Mode == "D_SharedPerceptionAndCoopLoc").Average(r => r.LocalizationErrorM);
        int tpA = rows.Where(r => r.Mode == "A_IndependentSensors").Sum(r => r.Tp);
        int tpC = rows.Where(r => r.Mode == "C_SharedPerception").Sum(r => r.Tp);
        int coopAcceptedD = rows.Where(r => r.Mode == "D_SharedPerceptionAndCoopLoc").Sum(r => r.CoopAidAccepted);

        Assert.True(tpC >= tpA, $"Shared perception (C TP={tpC}) should meet or exceed isolated single sensor (A TP={tpA}).");
        Assert.True(locD < locA, $"Cooperative localization (D err={locD:F2}m) must reduce localization error vs isolated A ({locA:F2}m).");
        Assert.True(coopAcceptedD > 0, "Mode D must deliver real accepted cooperative localization updates.");

        if (fullMode && outDir is not null)
        {
            // Write compact CSV of all 1,200 runs
            var csv = new StringBuilder();
            csv.AppendLine("mode,environment,seed,tp,tn,fp,fn,precision,recall,f1,loc_error_m,ttfd_s,track_loss,id_switches,false_merges,comm_wire_bytes,comm_energy_wh,cpu_ms,mem_kb,coop_accepted,coop_rejected,coop_err_reduction_m,failure_reason");
            foreach (var r in rows)
            {
                csv.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10:F4},{11},{12},{13},{14},{15},{16:F6},{17:F4},{18:F2},{19},{20},{21:F4},{22}",
                    r.Mode, r.EnvironmentId, r.Seed, r.Tp, r.Tn, r.Fp, r.Fn,
                    ConfusionMatrixSnapshot.FormatMetric(r.Precision),
                    ConfusionMatrixSnapshot.FormatMetric(r.Recall),
                    ConfusionMatrixSnapshot.FormatMetric(r.F1),
                    r.LocalizationErrorM,
                    ConfusionMatrixSnapshot.FormatMetric(r.TimeToFirstDetectionS),
                    r.TrackLossEvents, r.IdentitySwitches, r.FalseMerges,
                    r.CommWireBytes, r.CommEnergyWh, r.CpuTimeMs, r.MemoryAllocatedKb,
                    r.CoopAidAccepted, r.CoopAidRejected, r.CoopErrorReductionM, r.PrimaryFailureReason));
            }
            File.WriteAllText(Path.Combine(outDir, "P13_3_COOP_CAMPAIGN_1200_METRICS.csv"), csv.ToString(), Encoding.UTF8);

            // Compute mode-level & environment-level summaries with 95% confidence intervals (mean +/- 1.96 * SE)
            var byMode = Modes.Select(m => BuildAggregateWith95Ci(m, "ALL", rows.Where(r => r.Mode == m).ToArray())).ToArray();
            var byModeEnv = Modes.SelectMany(m => Environments.Select(e =>
                BuildAggregateWith95Ci(m, e, rows.Where(r => r.Mode == m && r.EnvironmentId == e).ToArray()))).ToArray();

            var summary = new
            {
                schemaVersion = "hydronom.p13_3_cooperative_campaign.v1",
                generatedUtc = DateTime.UtcNow.ToString("O"),
                modes = Modes,
                environments = Environments,
                seedsPerEnvironment = seedsPerEnv,
                totalRuns = rows.Count,
                byMode,
                byModeAndEnvironment = byModeEnv
            };
            File.WriteAllText(
                Path.Combine(outDir, "P13_3_COOP_CAMPAIGN_1200_SUMMARY.json"),
                JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }),
                Encoding.UTF8);

            // Remove transient checkpoint once complete clean CSV/JSON are written
            if (checkpointPath is not null && File.Exists(checkpointPath))
                File.Delete(checkpointPath);
        }
    }

    private static object BuildAggregateWith95Ci(string mode, string env, CoopRunRow[] grp)
    {
        static object Ci95(double[] vals)
        {
            if (vals.Length == 0) return new { mean = (double?)null, ci95HalfWidth = (double?)null };
            double mean = vals.Average();
            double variance = vals.Length > 1 ? vals.Sum(v => (v - mean) * (v - mean)) / (vals.Length - 1) : 0.0;
            double se = Math.Sqrt(variance / vals.Length);
            return new { mean = Math.Round(mean, 4), ci95HalfWidth = Math.Round(1.96 * se, 4) };
        }

        int tp = grp.Sum(x => x.Tp), tn = grp.Sum(x => x.Tn), fp = grp.Sum(x => x.Fp), fn = grp.Sum(x => x.Fn);
        var cm = new ConfusionMatrixSnapshot($"{mode}:{env}", tp, tn, fp, fn);
        var ttfdVals = grp.Where(x => x.TimeToFirstDetectionS.HasValue).Select(x => x.TimeToFirstDetectionS!.Value).ToArray();

        return new
        {
            mode,
            environment = env,
            runs = grp.Length,
            tp, tn, fp, fn,
            microPrecision = cm.Precision.HasValue ? Math.Round(cm.Precision.Value, 4) : (double?)null,
            microRecall = cm.Recall.HasValue ? Math.Round(cm.Recall.Value, 4) : (double?)null,
            microF1 = cm.F1Score.HasValue ? Math.Round(cm.F1Score.Value, 4) : (double?)null,
            localizationErrorM = Ci95(grp.Select(x => x.LocalizationErrorM).ToArray()),
            timeToFirstDetectionS = Ci95(ttfdVals),
            totalTrackLossEvents = grp.Sum(x => x.TrackLossEvents),
            totalIdentitySwitches = grp.Sum(x => x.IdentitySwitches),
            totalFalseMerges = grp.Sum(x => x.FalseMerges),
            meanCommWireBytes = Math.Round(grp.Average(x => x.CommWireBytes), 1),
            meanCommEnergyWh = Math.Round(grp.Average(x => x.CommEnergyWh), 6),
            meanCpuMs = Math.Round(grp.Average(x => x.CpuTimeMs), 4),
            meanMemoryKb = Math.Round(grp.Average(x => x.MemoryAllocatedKb), 2),
            totalCoopAidAccepted = grp.Sum(x => x.CoopAidAccepted),
            totalCoopAidRejected = grp.Sum(x => x.CoopAidRejected),
            coopErrorReductionM = Ci95(grp.Select(x => x.CoopErrorReductionM).ToArray()),
            topFailureReasons = grp.GroupBy(x => x.PrimaryFailureReason)
                .OrderByDescending(g => g.Count())
                .Take(3)
                .ToDictionary(g => g.Key, g => g.Count())
        };
    }

    private static async Task<CoopRunRow> ExecuteCooperativeRunAsync(string mode, string env, int seed)
    {
        var proc = Process.GetCurrentProcess();
        var cpuBefore = proc.TotalProcessorTime;
        long allocBefore = GC.GetTotalAllocatedBytes(precise: false);

        // Fresh world instance with environment-specific weather/lighting conditions
        var world = new ConfluenceReferenceWorld();
        switch (env)
        {
            case "04_foggy_river": world.GlobalFogVisibilityM = 35.0; world.GlobalRainRateMmPerHr = 12.0; break;
            case "06_night": world.GlobalAmbientLightLux = 1.5; break;
            case "07_heavy_rain": world.GlobalRainRateMmPerHr = 35.0; world.GlobalFogVisibilityM = 75.0; break;
            case "10_mixed_sar_rescue": world.GlobalFogVisibilityM = 60.0; world.GlobalRainRateMmPerHr = 10.0; world.GlobalAmbientLightLux = 250.0; break;
        }

        bool isUnderwater = env == "08_underwater";
        bool commShadow = env == "09_comm_shadow";
        bool gnssDenied = env is "05_under_bridge" or "08_underwater" or "03_dense_forest" or "02_mountain_valley" or "10_mixed_sar_rescue";

        // Primary surface/subsea/ground vehicle (MAVERA or DERUN) + assisting aerial DEMIRAG!
        var primaryStart = env switch
        {
            "08_underwater" => new Vec3(345, 45, -5.2),
            "05_under_bridge" => new Vec3(408, 0, 1.5),
            "09_comm_shadow" => new Vec3(600, 900, 240.0),
            _ => new Vec3(150, 20, 2.2)
        };
        var helperPos = commShadow
            ? new Vec3(1800, 900, 240.0) // Across mountain peak -> blocked!
            : isUnderwater
                ? new Vec3(primaryStart.X + 40.0, primaryStart.Y, -0.25) // Surface USV MAVERA with submerged acoustic transducer!
                : new Vec3(primaryStart.X + 8.0, primaryStart.Y + 4.0, 32.0);

        var intrinsics = new CameraLensIntrinsics(640, 480, 75.0, 48.0);
        var maveraRgb = new PhysicalCameraSensorModel(new SensorPhysicsParameters
        {
            SensorId = "mavera_rgb", VehicleId = "mavera-01", CoordinateFrame = "cam_link",
            MinRangeM = 1.0, MaxRangeM = 130.0, HorizontalFovDeg = 75.0, VerticalFovDeg = 48.0, DropoutProbability = 0.0
        }, CameraSensorKind.Rgb, intrinsics, seed: seed + 1);
        var maveraThermal = new PhysicalCameraSensorModel(new SensorPhysicsParameters
        {
            SensorId = "mavera_th", VehicleId = "mavera-01", CoordinateFrame = "cam_link",
            MinRangeM = 1.0, MaxRangeM = 130.0, HorizontalFovDeg = 75.0, VerticalFovDeg = 48.0, DropoutProbability = 0.0
        }, CameraSensorKind.Thermal, intrinsics, seed: seed + 2);
        var demiragThermal = new PhysicalCameraSensorModel(new SensorPhysicsParameters
        {
            SensorId = "demirag_th", VehicleId = "demirag-01", CoordinateFrame = "gimbal_link",
            MinRangeM = 2.0, MaxRangeM = 160.0, HorizontalFovDeg = 75.0, VerticalFovDeg = 48.0,
            MountRotationDeg = new Vec3(0, 38.0, 0), DropoutProbability = 0.0
        }, CameraSensorKind.Thermal, intrinsics, seed: seed + 3);
        var derunFls = new UnderwaterSonarSensorModel(new SensorPhysicsParameters
        {
            SensorId = "derun_fls", VehicleId = "derun-01", CoordinateFrame = "sonar_link",
            MinRangeM = 0.5, MaxRangeM = 50.0, HorizontalFovDeg = 90.0, DropoutProbability = 0.0
        }, SonarSensorMode.ForwardLookingSonar, beamCount: 15, seed: seed + 4, multipathProbability: 0.05);

        var sarModel = new SarTargetDetectionModel();
        var evaluator = new IndependentPerceptionEvaluator(matchGateMeters: 16.0);
        var tracker = new MultiVehicleObjectTracker();
        var rng = new DeterministicNoiseSource(seed + 17);

        // Primary vehicle ESKF + CooperativeLocalizationEngine
        // In GNSS-denied environments, vehicle enters rescue zone with realistic accumulated dead-reckoning drift (~4.5m)
        var eskf = new GnssDeniedErrorStateKalmanEstimator(new GnssDeniedEskfOptions
        {
            EnableHealthAndMahalanobisGating = mode != "A_IndependentSensors"
        });
        var initEstPos = gnssDenied
            ? new Vec3(primaryStart.X + 4.2, primaryStart.Y - 2.1, primaryStart.Z)
            : primaryStart;
        eskf.InitializeState("mavera-01", "map", initEstPos, new Vec3(1.2, 0, 0), Vec3.Zero, BaseUtc,
            initialPosStdM: gnssDenied ? 5.5 : 1.0);
        var coopEngine = new CooperativeLocalizationEngine("mavera-01", eskf);

        var imu = new PhysicalImuSensorModel(new SensorPhysicsParameters
        {
            SensorId = "imu_mavera", VehicleId = "mavera-01", CoordinateFrame = "base_link",
            RateHz = 2.0, InitialBias = 0.08, DriftRatePerSec = 0.004, DropoutProbability = 0.0
        }, seed: seed + 21);

        var commSpecs = new Dictionary<string, RealisticLinkSpec>(StringComparer.Ordinal)
        {
            ["rf"] = new("rf", "air", 5000.0, 57600.0, 299_792_458.0, 12, 0.02, 0.005, 0.04, 0, 0, 0, 0, 0.0002, false, 1.0, 0),
            ["ac"] = new("ac", "water", 1000.0, 2400.0, 1500.0, 16, 0.05, 0.01, 0.05, 0, 0, 0, 0, 0.012, true, 2.0, 0)
        };
        var comm = new GeographicFleetLinkChannel(world, commSpecs, seed: seed + 31);
        comm.PlaceNode("mavera-01", primaryStart, new[] { "rf", "ac" });
        comm.PlaceNode("demirag-01", helperPos, new[] { "rf", "ac" });

        const int steps = 10;
        const double dt = 1.0; // 10 seconds rescue sweep per run
        double sumLocErr = 0.0, sumCoopRed = 0.0;
        int coopAccepted = 0, coopRejected = 0;
        string primaryFailure = "NONE";

        for (int k = 1; k <= steps; k++)
        {
            double t = k * dt;
            var ts = BaseUtc.AddSeconds(t);
            var truePos = new Vec3(primaryStart.X + 1.2 * t, primaryStart.Y, primaryStart.Z);
            var trueHelper = new Vec3(helperPos.X + 1.2 * t, helperPos.Y, helperPos.Z);
            comm.PlaceNode("mavera-01", truePos, new[] { "rf", "ac" });
            comm.PlaceNode("demirag-01", trueHelper, new[] { "rf", "ac" });

            // 1. Localization step
            var imuOut = imu.Sample(new Vec3(0, 0, 9.80665), Vec3.Zero, 0, 0, 0, 18.0, ts, t, dt);
            var samples = new List<Hydronom.Core.Sensors.Common.Models.SensorSample>();
            if (imu.ToCoreSensorSample(imuOut, ts) is { } imC) samples.Add(imC);

            if (!gnssDenied)
            {
                var gData = new Hydronom.Core.Sensors.Gps.Models.GpsSampleData(null, null, truePos.Z,
                    truePos.X + rng.NextGaussian(0, 0.7), truePos.Y + rng.NextGaussian(0, 0.7), truePos.Z, 1.2, 0.0, 1.0, 3, 12);
                samples.Add(Hydronom.Core.Sensors.Common.Models.SensorSample.Create(
                    Hydronom.Core.Sensors.Common.Models.SensorIdentity.Create("gnss0", "camp", Hydronom.Core.Sensors.Common.Models.SensorDataKind.Gps, "map", "GNSS"),
                    Hydronom.Core.Sensors.Common.Models.SensorSourceInfo.Sim("camp"), k,
                    Hydronom.Core.Sensors.Common.Models.SensorDataKind.Gps, gData,
                    Hydronom.Core.Sensors.Common.Quality.SensorQuality.Good(Hydronom.Core.Sensors.Common.Models.SensorBackendKind.Sim, "camp", true, 0.95),
                    Hydronom.Core.Sensors.Common.Timing.SensorTiming.FromCapture(ts, ts, ts, 1.0, 1.0)));
            }
            else if (mode != "A_IndependentSensors")
            {
                // Modes B/C/D use in-vehicle velocity aiding when GNSS is denied
                eskf.ApplyWaterTrackVelocity(new Vec3(1.2 + rng.NextGaussian(0, 0.12), rng.NextGaussian(0, 0.08), 0), 0.18);
            }

            eskf.Fuse(samples, new FusionContext("mavera-01", ts, "map", 2000.0, $"coop-{seed}-{k}"));

            // Queue BOTH cooperative aid (Mode D, when GNSS-denied) AND shared perception observations (Modes C & D)
            // BEFORE advancing comm channel clock once per step so packets never miss delivery window!
            RealisticLinkPacket? pendingAidPkt = null;
            RealisticLinkPacket? pendingObsPkt = null;
            IReadOnlyList<PerceptionObservation>? pendingSharedObs = null;

            if (mode == "D_SharedPerceptionAndCoopLoc" && gnssDenied && k % 2 == 0)
            {
                string linkName = isUnderwater ? "ac" : "rf";
                var pkt = new RealisticLinkPacket($"aid-{k}", "demirag-01", "mavera-01", linkName, Priority: 3, 280, "coop_aid", t);
                if (comm.Offer(pkt, t, out var rejReason, out _))
                    pendingAidPkt = pkt;
                else
                {
                    coopRejected++;
                    primaryFailure = rejReason;
                }
            }

            if (k % 2 == 0)
            {
                var truthInFov = QueryForwardTruth(world, truePos, isUnderwater ? 50.0 : 130.0, 75.0, t, isUnderwater);
                var stepObs = new List<PerceptionObservation>();

                if (isUnderwater)
                {
                    var sObs = sarModel.ObserveWithSonar(derunFls, world, "derun-01", truePos, 0, 0, 0, ts, t, dt * 2);
                    foreach (var o in sObs)
                        if (!stepObs.Any(x => Dist3D(x.PositionEstimate, o.PositionEstimate) < 8.0))
                            stepObs.Add(o);
                    evaluator.EvaluateSensorFrame("Sonar_FLS", truthInFov, stepObs, t);
                }
                else
                {
                    var rgbObs = await sarModel.ObserveWithCameraAsync(maveraRgb, world, "mavera-01", truePos, 0, 0, 0, ts, t, dt * 2);
                    stepObs.AddRange(rgbObs);
                    evaluator.EvaluateSensorFrame("Camera_RGB", truthInFov, rgbObs, t);

                    if (mode != "A_IndependentSensors")
                    {
                        var thObs = await sarModel.ObserveWithCameraAsync(maveraThermal, world, "mavera-01", truePos, 0, 0, 0, ts, t, dt * 2);
                        stepObs.AddRange(thObs);
                        evaluator.EvaluateSensorFrame("Camera_Thermal", truthInFov, thObs, t);
                    }

                    if (mode is "C_SharedPerception" or "D_SharedPerceptionAndCoopLoc")
                    {
                        var dObs = await sarModel.ObserveWithCameraAsync(demiragThermal, world, "demirag-01", trueHelper, 0, 0, 0, ts, t, dt * 2);
                        if (dObs.Count > 0)
                        {
                            var obsPkt = new RealisticLinkPacket($"obs-{k}", "demirag-01", "mavera-01", "rf", Priority: 2, 320 * dObs.Count, "shared_obs", t);
                            if (comm.Offer(obsPkt, t, out var obsRej, out _))
                            {
                                pendingObsPkt = obsPkt;
                                pendingSharedObs = dObs;
                            }
                            else if (primaryFailure == "NONE")
                            {
                                primaryFailure = obsRej;
                            }
                        }
                    }
                }

                // Single synchronized channel advance delivering all queued packets for this tick!
                var delivered = (pendingAidPkt is not null || pendingObsPkt is not null)
                    ? comm.Advance(t + 0.5)
                    : Array.Empty<RealisticLinkDelivery>();

                if (pendingAidPkt is not null && delivered.Any(d => d.Packet.MessageId == pendingAidPkt.MessageId))
                {
                    double errBefore = Dist3D(eskf.EstimatedPositionWorld, truePos);
                    var aidMsg = new CooperativeAidMessage(
                        $"aid-{seed}-{k}", "demirag-01", "mavera-01",
                        isUnderwater ? "usbl_mavera" : "demirag_rgb",
                        isUnderwater ? "AcousticPositionRef" : "VisualRelativePose",
                        ts, ts.AddMilliseconds(50), "map",
                        new Vec3(truePos.X + rng.NextGaussian(0, 0.9), truePos.Y + rng.NextGaussian(0, 0.9), truePos.Z),
                        new Vec3(1.2, 1.2, 1.6), 0.88, new[] { "demirag-01" });
                    var audit = coopEngine.EvaluateAndApply(aidMsg, ts.AddMilliseconds(150));
                    if (audit.Accepted)
                    {
                        coopAccepted++;
                        double errAfter = Dist3D(eskf.EstimatedPositionWorld, truePos);
                        sumCoopRed += (errBefore - errAfter);
                    }
                    else
                    {
                        coopRejected++;
                        primaryFailure = audit.RejectionReason.ToString();
                    }
                }

                if (pendingObsPkt is not null && pendingSharedObs is not null &&
                    delivered.Any(d => d.Packet.MessageId == pendingObsPkt.MessageId))
                {
                    stepObs.AddRange(pendingSharedObs);
                    evaluator.EvaluateSensorFrame("Shared_DemiragThermal", truthInFov, pendingSharedObs, t);
                }

                foreach (var o in stepObs) tracker.Ingest(o, ts.AddMilliseconds(50));
                tracker.MergeConvergentTracks(ts.AddMilliseconds(50), mergeGateMeters: 6.0);
                evaluator.EvaluateTrackedObjects(truthInFov, tracker.GetSnapshots(ts.AddMilliseconds(50)), t);
            }

            sumLocErr += Dist3D(eskf.EstimatedPositionWorld, truePos);
        }

        var cpuAfter = proc.TotalProcessorTime;
        long allocAfter = GC.GetTotalAllocatedBytes(precise: false);

        var cm = evaluator.GetOverallObjectDetectionMatrix();
        var cont = evaluator.GetTrackContinuityMetrics();
        var rfMetrics = comm.GetLinkMetrics("rf");
        var acMetrics = comm.GetLinkMetrics("ac");

        return new CoopRunRow(
            Mode: mode,
            EnvironmentId: env,
            Seed: seed,
            Tp: cm.TruePositives,
            Tn: cm.TrueNegatives,
            Fp: cm.FalsePositives,
            Fn: cm.FalseNegatives,
            Precision: cm.Precision,
            Recall: cm.Recall,
            F1: cm.F1Score,
            LocalizationErrorM: sumLocErr / steps,
            TimeToFirstDetectionS: cont.MeanTimeToFirstDetectionSeconds,
            TrackLossEvents: cont.TrackLossEvents,
            IdentitySwitches: cont.IdentitySwitches,
            FalseMerges: cont.FalseMerges,
            CommWireBytes: rfMetrics.ActualWireBytesTransmitted + acMetrics.ActualWireBytesTransmitted,
            CommEnergyWh: rfMetrics.TotalTransmissionEnergyWh + acMetrics.TotalTransmissionEnergyWh,
            CpuTimeMs: Math.Max(0.0, (cpuAfter - cpuBefore).TotalMilliseconds),
            MemoryAllocatedKb: Math.Max(0.0, (allocAfter - allocBefore) / 1024.0),
            CoopAidAccepted: coopAccepted,
            CoopAidRejected: coopRejected,
            CoopErrorReductionM: coopAccepted > 0 ? sumCoopRed / coopAccepted : 0.0,
            PrimaryFailureReason: primaryFailure);
    }

    private static IReadOnlyList<WorldDetectableObject> QueryForwardTruth(
        ConfluenceReferenceWorld world, Vec3 pos, double maxRangeM, double hFovDeg, double simTimeS, bool submergedOnly)
    {
        double halfRad = (hFovDeg * 0.5) * Math.PI / 180.0;
        var list = new List<WorldDetectableObject>();
        foreach (var obj in world.QueryObjectsInRadius(pos, maxRangeM, simTimeS))
        {
            if (submergedOnly != obj.IsSubmerged) continue;
            double dx = obj.CenterWorld.X - pos.X, dy = obj.CenterWorld.Y - pos.Y;
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d < 1.0) continue;
            double ang = Math.Acos(Math.Clamp(dx / d, -1.0, 1.0));
            if (ang <= halfRad) list.Add(obj);
        }
        return list;
    }

    private static double Dist3D(Vec3 a, Vec3 b) =>
        Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2) + Math.Pow(a.Z - b.Z, 2));

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Hydronom.sln not found.");
    }
}
