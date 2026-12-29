using System.Globalization;
using System.Text.Json;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.DigitalTwin;

namespace Hydronom.TwinValidation.Rollout;

internal sealed class Series
{
    public List<double> T { get; } = [];
    public List<double?[]> Est { get; } = [];
    public List<double?[]> Truth { get; } = [];
    public List<double?> EstYaw { get; } = [];
    public List<double?> TruthYaw { get; } = [];
    public List<double?> Fx { get; } = [];
    public List<double?> Fy { get; } = [];
    public List<double?> Fz { get; } = [];
    public List<double?> Tz { get; } = [];
    public List<double?> Energy { get; } = [];
    public List<double?[]>? TruthVel { get; set; }
    public string Source { get; set; } = "";
}

internal sealed class Origin
{
    public string RunId { get; set; } = "";
    public string Family { get; set; } = "";
    public int Seed { get; set; }
    public string LearningArm { get; set; } = "";
    public string AdtMode { get; set; } = "";
    public double HorizonS { get; set; }
    public int OriginIndex { get; set; }
    public int? FutureIndex { get; set; }
    public bool HorizontalEstimateValid { get; set; }
    public string Split { get; set; } = "";
    public bool ForecastValid { get; set; }
    public bool Scored { get; set; }
    public string? SkipReason { get; set; }
    public double? PositionErrorEstimateM { get; set; }
    public double? PositionErrorPhysicsM { get; set; }
    public double? VelocityErrorEstimateMps { get; set; }
    public double? VelocityErrorPhysicsMps { get; set; }
    public double? HeadingErrorEstimateDeg { get; set; }
    public double? HeadingErrorPhysicsDeg { get; set; }
    public double? DepthErrorPhysicsM { get; set; }
    public double? AltitudeErrorPhysicsM { get; set; }
    public double? EnergyErrorWh { get; set; }
    public double? PredX { get; set; }
    public double? RefTruthX { get; set; }
}

internal static class Evaluator
{
    public static Dictionary<string, object?> EvaluateCampaign(string campaignId, string evidenceDir, string outputDir, bool useRawTicks)
    {
        var csvRows = CampaignIo.LoadCsv(Path.Combine(evidenceDir, "campaign_runs.csv"));
        using var telemetryDoc = CampaignIo.LoadJson(Path.Combine(evidenceDir, "telemetry_runs_v1.json"));
        var telemetry = telemetryDoc.RootElement.EnumerateArray().Select(e => e.Clone()).ToDictionary(e => CampaignIo.Str(e, "run_id"), e => e);
        var raw = useRawTicks ? CampaignIo.LoadRawTicks(Path.Combine(evidenceDir, "raw_ticks_all_runs.jsonl.gz")) : null;
        string artifactDir = Path.Combine(evidenceDir, "model_artifacts");

        var loader = new VehicleProfileJsonLoader();
        var profiles = new Dictionary<string, VehicleProfile>(StringComparer.Ordinal);
        var engine = new PredictiveRolloutEngine();
        var seriesByRun = new Dictionary<string, Series>(StringComparer.Ordinal);
        var origins = new List<Origin>();
        int valid = 0, invalid = 0;

        foreach (var row in csvRows)
        {
            string runId = row["run_id"];
            if (!telemetry.TryGetValue(runId, out var meta)) continue;
            Series series;
            if (useRawTicks)
            {
                if (raw is null || !raw.TryGetValue(runId, out var ticks)) continue;
                series = SeriesFromRaw(ticks);
            }
            else series = SeriesFromTelemetry(meta);
            seriesByRun[runId] = series;
            ScoreRun(campaignId, row, meta, series, artifactDir, loader, profiles, engine, origins, ref valid, ref invalid);
        }

        var summary = Summarize(origins, campaignId);
        summary["provenance"] = new Dictionary<string, object?>
        {
            ["evaluation_base_sha"] = Paths.BaseSha,
            ["base_sha"] = Paths.BaseSha,
            ["producer_sha"] = campaignId.StartsWith("v2", StringComparison.Ordinal) ? Paths.V2ProducerSha : null,
            ["predictor"] = "PredictiveRolloutEngine",
            ["force_input"] = "recorded achieved wrench held constant over the horizon",
            ["force_input_note"] = "Production SilReserve uses a desired-speed heuristic. Desired speed is not archived, so this evaluation drives the real engine with recorded achieved forces and labels that contract.",
            ["initial_velocity"] = "finite difference of recorded estimates",
            ["angular_unit_mode"] = "production_main_deg_as_rad",
            ["origin_stride_s"] = Paths.OriginStrideS,
            ["calibration_seeds"] = Paths.CalibrationSeeds,
            ["evaluation_seeds"] = Paths.EvaluationSeeds,
            ["horizons_s"] = Paths.HorizonsS,
            ["valid_forecasts"] = valid,
            ["invalid_forecasts"] = invalid,
            ["generated_utc"] = DateTime.UtcNow.ToString("o"),
            ["evaluation_commit_note"] = "Evaluation ran on the package working tree based on 44c663533402305c7f611c56434aad2d34491bf5."
        };

        Directory.CreateDirectory(outputDir);
        WriteJson(Path.Combine(outputDir, "summary.json"), summary);
        WriteHorizonCsv(Path.Combine(outputDir, "metrics_by_horizon.csv"), summary);
        WriteSliceCsv(Path.Combine(outputDir, "metrics_by_arm_mode_4s.csv"), summary);
        WriteFamilyCsv(Path.Combine(outputDir, "metrics_by_family_horizon.csv"), summary);
        var byHorizon = (Dictionary<string, object?>)summary["by_horizon"]!;
        Plots.WriteReliabilitySvg(
            Path.Combine(outputDir, "calibration_coverage.svg"),
            $"{campaignId} 90% interval coverage (evaluation split)",
            Paths.HorizonsS,
            Paths.HorizonsS.Select(h => CoverageOf(byHorizon, h)).ToArray(),
            0.90);
        Plots.WriteRmseSvg(
            Path.Combine(outputDir, "position_rmse_by_horizon.svg"),
            $"{campaignId} position RMSE",
            Paths.HorizonsS,
            new Dictionary<string, IReadOnlyList<double?>>
            {
                ["physics truth"] = Paths.HorizonsS.Select(h => NumOf(byHorizon, h, "position_rmse_physics_m")).ToArray(),
                ["estimate"] = Paths.HorizonsS.Select(h => NumOf(byHorizon, h, "position_rmse_estimate_m")).ToArray(),
            });
        Console.Error.WriteLine($"rollout complete valid={valid} invalid_or_failed={invalid}");
        return summary;
    }

    private static void ScoreRun(
        string campaignId,
        Dictionary<string, string> csv,
        JsonElement meta,
        Series series,
        string artifactDir,
        VehicleProfileJsonLoader loader,
        Dictionary<string, VehicleProfile> profiles,
        PredictiveRolloutEngine engine,
        List<Origin> origins,
        ref int valid,
        ref int invalid)
    {
        if (series.T.Count < 3) return;
        string family = csv["family"];
        string profileDir = Path.Combine(Paths.ProfileRoot(), Paths.FamilyProfileDir[family]);
        if (!profiles.TryGetValue(profileDir, out var profile))
        {
            profile = loader.LoadProfile(profileDir);
            profiles[profileDir] = profile;
        }
        var dynamics = DynamicsOverride(csv, meta, artifactDir, profile);
        double east = 0, north = 0;
        if (meta.TryGetProperty("environment", out var env))
        {
            east = CampaignIo.Num(env, "CurrentEastMps") ?? 0;
            north = CampaignIo.Num(env, "CurrentNorthMps") ?? 0;
        }

        double originT = Math.Ceiling(series.T[0] / Paths.OriginStrideS) * Paths.OriginStrideS;
        double tol = 0.5 * (series.T.Count > 1 ? series.T[1] - series.T[0] : Paths.TickDtS) + 1e-6;
        while (originT <= series.T[^1] + 1e-9)
        {
            int? i = Nearest(series.T, originT, tol);
            originT += Paths.OriginStrideS;
            if (i is null || i == 0) continue;
            int idx = i.Value;
            var est = series.Est[idx];
            var yaw = series.EstYaw[idx];
            var vel = VelAt(series, idx, series.Est);
            double dt = series.T[idx] - series.T[idx - 1];
            var yawRate = Metrics.YawRateDeg(series.EstYaw[idx - 1], series.EstYaw[idx], dt);
            var fx = series.Fx[idx]; var fy = series.Fy[idx]; var fz = series.Fz[idx]; var tz = series.Tz[idx];
            if (est.Any(v => v is null) || yaw is null || vel.Any(v => v is null) || yawRate is null || fx is null || fy is null || fz is null || tz is null)
                continue;
            bool horizOk = Metrics.HorizontalEstimateValid(family, est[0], est[1]);
            foreach (var horizon in Paths.HorizonsS)
            {
                int? j = Nearest(series.T, series.T[idx] + horizon, tol);
                var origin = new Origin
                {
                    RunId = csv["run_id"],
                    Family = family,
                    Seed = int.Parse(csv["seed"], CultureInfo.InvariantCulture),
                    LearningArm = csv["learning_arm"],
                    AdtMode = csv["adt_mode"],
                    HorizonS = horizon,
                    OriginIndex = idx,
                    FutureIndex = j,
                    HorizontalEstimateValid = horizOk,
                    Split = Paths.CalibrationSeeds.Contains(int.Parse(csv["seed"], CultureInfo.InvariantCulture)) ? "calibration" : "evaluation"
                };
                if (j is null)
                {
                    origin.SkipReason = "insufficient_future_reference";
                    origins.Add(origin);
                    continue;
                }

                var pred = RunEngine(engine, profile, est, yaw.Value, vel, yawRate.Value, fx.Value, fy.Value, fz.Value, tz.Value, east, north, horizon, origin.Seed, dynamics);
                origin.ForecastValid = pred.valid;
                if (!pred.valid)
                {
                    origin.SkipReason = "forecast_invalid";
                    invalid++;
                    origins.Add(origin);
                    continue;
                }
                valid++;
                int fut = j.Value;
                double?[] predPos = [pred.x, pred.y, pred.z];
                double?[] predVel = [pred.vx, pred.vy, pred.vz];
                int[] axesEst = horizOk ? [0, 1, 2] : [2];
                origin.PositionErrorEstimateM = Metrics.PositionError(predPos, series.Est[fut], axesEst);
                origin.PositionErrorPhysicsM = Metrics.PositionError(predPos, series.Truth[fut], [0, 1, 2]);
                var estVel = VelAt(series, fut, series.Est);
                var truthVel = series.TruthVel is not null ? series.TruthVel[fut] : VelAt(series, fut, series.Truth);
                origin.VelocityErrorEstimateMps = estVel.Any(v => v is null) ? null : Metrics.PositionError(predVel, estVel, [0, 1, 2]);
                origin.VelocityErrorPhysicsMps = truthVel.Any(v => v is null) ? null : Metrics.PositionError(predVel, truthVel, [0, 1, 2]);
                origin.HeadingErrorEstimateDeg = Metrics.HeadingError(pred.yaw, series.EstYaw[fut]);
                origin.HeadingErrorPhysicsDeg = Metrics.HeadingError(pred.yaw, series.TruthYaw[fut]);
                var depthPred = Metrics.DepthFromZ(pred.z, family);
                var depthTruth = Metrics.DepthFromZ(series.Truth[fut][2], family);
                origin.DepthErrorPhysicsM = depthPred is null || depthTruth is null ? null : Math.Abs(depthPred.Value - depthTruth.Value);
                var altPred = Metrics.AltitudeFromZ(pred.z, family);
                var altTruth = Metrics.AltitudeFromZ(series.Truth[fut][2], family);
                origin.AltitudeErrorPhysicsM = altPred is null || altTruth is null ? null : Math.Abs(altPred.Value - altTruth.Value);
                var refEnergy = EnergyOver(series, idx, fut);
                origin.EnergyErrorWh = pred.energy is null || refEnergy is null ? null : pred.energy - refEnergy;
                origin.PredX = pred.x;
                origin.RefTruthX = series.Truth[fut][0];
                origin.Scored = origin.PositionErrorPhysicsM is not null;
                origin.SkipReason = origin.Scored ? null : "nonfinite_reference";
                origins.Add(origin);
            }
        }
    }

    private static (bool valid, double? x, double? y, double? z, double? yaw, double? vx, double? vy, double? vz, double? energy) RunEngine(
        PredictiveRolloutEngine engine, VehicleProfile profile, double?[] est, double yaw, double?[] vel, double yawRate,
        double fx, double fy, double fz, double tz, double east, double north, double horizon, int seed, TwinDynamicsOverride? dynamics)
    {
        var initial = new RigidBody6DofState(
            new Vec3(est[0]!.Value, est[1]!.Value, est[2]!.Value),
            new Orientation(0, 0, yaw),
            new Vec3(vel[0]!.Value, vel[1]!.Value, vel[2]!.Value),
            new Vec3(0, 0, yawRate)); // main SilReserve writes deg/s into the rad/s field
        int steps = Math.Max(1, (int)Math.Round(horizon / 0.05));
        var budget = new PredictiveRolloutBudget(horizon, 0.05, 1, 5000, Math.Max(256, steps + 8), 0.0, 0.0);
        var candidate = new RolloutCandidateHypothesis("recorded_wrench", true, new Vec3(fx, fy, fz), new Vec3(0, 0, tz), 3.5, 5.0);
        var manifest = engine.EvaluateRollouts(profile, initial, new Vec3(east, north, 0), 0.0, 1.0e6, [candidate], null, budget, seed, dynamicsOverride: dynamics);
        var outcome = manifest.Candidates.Count > 0 ? manifest.Candidates[0] : null;
        bool ok = manifest.Status == RolloutRunStatus.Completed && outcome is not null && outcome.Status == RolloutCandidateStatus.Feasible && outcome.FinalState.IsFinite;
        if (!ok || outcome is null) return (false, null, null, null, null, null, null, null, null);
        return (true, outcome.FinalState.PositionWorldM.X, outcome.FinalState.PositionWorldM.Y, outcome.FinalState.PositionWorldM.Z,
            outcome.FinalState.Orientation.YawDeg, outcome.FinalState.LinearVelocityWorldMps.X, outcome.FinalState.LinearVelocityWorldMps.Y,
            outcome.FinalState.LinearVelocityWorldMps.Z, outcome.PredictedEnergyWh);
    }

    private static TwinDynamicsOverride? DynamicsOverride(Dictionary<string, string> csv, JsonElement meta, string artifactDir, VehicleProfile profile)
    {
        if (csv["learning_arm"] == "Fixed") return null;
        string hash = csv.GetValueOrDefault("model_hash") ?? "";
        if (string.IsNullOrWhiteSpace(hash) || !Directory.Exists(artifactDir)) return null;
        string? path = Directory.GetFiles(artifactDir, $"*_{hash[..Math.Min(12, hash.Length)]}.json").FirstOrDefault();
        if (path is null) return null;
        using var doc = CampaignIo.LoadJson(path);
        var root = doc.RootElement;
        var p = root.GetProperty("Parameters");
        var nom = profile;
        var hydro = nom.Physical.Hydrodynamics;
        bool useHydro = hydro is not null && hydro.Enabled;
        Vec3 lin = useHydro ? hydro!.LinearDrag : Vec3.Zero;
        Vec3 quad = useHydro ? hydro!.QuadraticDrag : Vec3.Zero;
        Vec3 ang = useHydro ? hydro!.AngularLinearDrag : Vec3.Zero;
        Vec3 angq = useHydro ? hydro!.AngularQuadraticDrag : Vec3.Zero;
        double mass = CampaignIo.Num(p, "mass_kg") ?? nom.Physical.Mass.MassKg;
        var inertia = nom.Physical.Mass.InertiaKgM2;
        double iz = CampaignIo.Num(p, "inertia_zz_kgm2") ?? inertia.Z;
        lin = new Vec3(CampaignIo.Num(p, "linear_drag_x_ns_m") ?? lin.X, lin.Y, CampaignIo.Num(p, "linear_drag_z_ns_m") ?? lin.Z);
        ang = new Vec3(ang.X, ang.Y, CampaignIo.Num(p, "angular_linear_drag_z_nms_rad") ?? ang.Z);
        return new TwinDynamicsOverride(
            CampaignIo.Str(root, "ModelHashSha256"),
            CampaignIo.Str(root, "ModelVersion"),
            csv["learning_arm"],
            CampaignIo.Str(root, "VehicleId"),
            csv["profile_id"],
            mass,
            new Vec3(inertia.X, inertia.Y, iz),
            lin, quad, ang, angq,
            CampaignIo.Num(p, "sail_drive_efficiency_scale") ?? 1.0,
            CampaignIo.Num(p, "rudder_yaw_effectiveness_scale") ?? 1.0);
    }

    private static Series SeriesFromRaw(List<JsonElement> rows)
    {
        var s = new Series { Source = "raw_ticks_0.05s" };
        foreach (var r in rows)
        {
            s.T.Add(CampaignIo.Num(r, "simTimeSec") ?? 0);
            s.Est.Add([CampaignIo.Num(r, "estX"), CampaignIo.Num(r, "estY"), CampaignIo.Num(r, "estZ")]);
            s.Truth.Add([CampaignIo.Num(r, "posX"), CampaignIo.Num(r, "posY"), CampaignIo.Num(r, "posZ")]);
            s.EstYaw.Add(CampaignIo.Num(r, "estYawDeg"));
            s.TruthYaw.Add(CampaignIo.Num(r, "yawDeg"));
            s.Fx.Add(CampaignIo.Num(r, "achievedFx"));
            s.Fy.Add(CampaignIo.Num(r, "achievedFy"));
            s.Fz.Add(CampaignIo.Num(r, "achievedFz"));
            s.Tz.Add(CampaignIo.Num(r, "achievedTz"));
            s.Energy.Add(CampaignIo.Num(r, "energyStepWh"));
        }
        return s;
    }

    private static Series SeriesFromTelemetry(JsonElement run)
    {
        var s = new Series { Source = "telemetry_0.5s", TruthVel = [] };
        foreach (var sample in run.GetProperty("samples").EnumerateArray())
        {
            s.T.Add(CampaignIo.Num(sample, "simTimeSec") ?? 0);
            var est = sample.GetProperty("estimatedState");
            var truth = sample.GetProperty("truth");
            s.Est.Add([CampaignIo.Num(est, "x") ?? CampaignIo.Num(sample, "estX"), CampaignIo.Num(est, "y") ?? CampaignIo.Num(sample, "estY"), CampaignIo.Num(est, "z") ?? CampaignIo.Num(sample, "estZ")]);
            s.Truth.Add([CampaignIo.Num(truth, "x"), CampaignIo.Num(truth, "y"), CampaignIo.Num(truth, "z")]);
            s.EstYaw.Add(CampaignIo.Num(est, "yawDeg"));
            s.TruthYaw.Add(CampaignIo.Num(truth, "yawDeg"));
            JsonElement force = sample.TryGetProperty("virtualOutput", out var vo) ? vo : sample.GetProperty("hydroLinkCommand");
            s.Fx.Add(CampaignIo.Num(force, "fx"));
            s.Fy.Add(CampaignIo.Num(force, "fy"));
            s.Fz.Add(CampaignIo.Num(force, "fz"));
            s.Tz.Add(CampaignIo.Num(force, "tz"));
            s.Energy.Add(CampaignIo.Num(sample, "energyStepWh"));
            s.TruthVel!.Add([CampaignIo.Num(truth, "vx"), CampaignIo.Num(truth, "vy"), CampaignIo.Num(truth, "vz")]);
        }
        return s;
    }

    private static double?[] VelAt(Series series, int i, List<double?[]> key)
    {
        if (i <= 0) return [null, null, null];
        double dt = series.T[i] - series.T[i - 1];
        return [
            Metrics.FiniteDifference(key[i - 1][0], key[i][0], dt),
            Metrics.FiniteDifference(key[i - 1][1], key[i][1], dt),
            Metrics.FiniteDifference(key[i - 1][2], key[i][2], dt)
        ];
    }

    private static int? Nearest(List<double> times, double target, double tol)
    {
        int best = -1;
        double bestD = double.PositiveInfinity;
        for (int i = 0; i < times.Count; i++)
        {
            double d = Math.Abs(times[i] - target);
            if (d < bestD) { bestD = d; best = i; }
        }
        return best >= 0 && bestD <= tol ? best : null;
    }

    private static double? EnergyOver(Series series, int i, int j)
    {
        double sum = 0;
        for (int k = i + 1; k <= j; k++)
        {
            if (series.Energy[k] is not { } v) return null;
            sum += v;
        }
        return sum;
    }

    private static Dictionary<string, object?> Summarize(List<Origin> scored, string campaignId)
    {
        int origins = scored.Count;
        int missing = scored.Count(r => r.SkipReason == "insufficient_future_reference");
        int attempted = origins - missing;
        int valid = scored.Count(r => r.ForecastValid);
        var byHorizon = new Dictionary<string, object?>();
        foreach (var horizon in Paths.HorizonsS)
        {
            var subset = scored.Where(r => r.HorizonS == horizon).ToList();
            var scoredH = subset.Where(r => r.Scored).ToList();
            int missH = subset.Count(r => r.SkipReason == "insufficient_future_reference");
            var cal = scoredH.Where(r => r.Split == "calibration" && r.PositionErrorPhysicsM is not null).Select(r => r.PositionErrorPhysicsM!.Value).ToList();
            var ev = scoredH.Where(r => r.Split == "evaluation" && r.PositionErrorPhysicsM is not null).Select(r => r.PositionErrorPhysicsM!.Value).ToList();
            var interval = Uncertainty.EmpiricalHalfWidth(cal);
            var coverage = Uncertainty.EvaluateInterval(ev, interval);
            byHorizon[horizon.ToString("0.0", CultureInfo.InvariantCulture)] = new Dictionary<string, object?>
            {
                ["n_origins"] = subset.Count,
                ["n_scored"] = scoredH.Count,
                ["missing_reference_ratio"] = Metrics.MissingRatio(missH, subset.Count),
                ["forecast_validity"] = subset.Count - missH == 0 ? null : subset.Count(r => r.ForecastValid) / (double)(subset.Count - missH),
                ["position_rmse_physics_m"] = Metrics.Rmse(scoredH.Where(r => r.PositionErrorPhysicsM is not null).Select(r => r.PositionErrorPhysicsM!.Value).ToList()),
                ["position_rmse_estimate_m"] = Metrics.Rmse(scoredH.Where(r => r.PositionErrorEstimateM is not null).Select(r => r.PositionErrorEstimateM!.Value).ToList()),
                ["velocity_rmse_physics_mps"] = Metrics.Rmse(scoredH.Where(r => r.VelocityErrorPhysicsMps is not null).Select(r => r.VelocityErrorPhysicsMps!.Value).ToList()),
                ["velocity_rmse_estimate_mps"] = Metrics.Rmse(scoredH.Where(r => r.VelocityErrorEstimateMps is not null).Select(r => r.VelocityErrorEstimateMps!.Value).ToList()),
                ["heading_rmse_physics_deg"] = Metrics.Rmse(scoredH.Where(r => r.HeadingErrorPhysicsDeg is not null).Select(r => r.HeadingErrorPhysicsDeg!.Value).ToList()),
                ["heading_rmse_estimate_deg"] = Metrics.Rmse(scoredH.Where(r => r.HeadingErrorEstimateDeg is not null).Select(r => r.HeadingErrorEstimateDeg!.Value).ToList()),
                ["depth_rmse_physics_m"] = Metrics.Rmse(scoredH.Where(r => r.DepthErrorPhysicsM is not null).Select(r => r.DepthErrorPhysicsM!.Value).ToList()),
                ["altitude_rmse_physics_m"] = Metrics.Rmse(scoredH.Where(r => r.AltitudeErrorPhysicsM is not null).Select(r => r.AltitudeErrorPhysicsM!.Value).ToList()),
                ["energy_rmse_wh"] = Metrics.Rmse(scoredH.Where(r => r.EnergyErrorWh is not null).Select(r => r.EnergyErrorWh!.Value).ToList()),
                ["position_bias_physics_x_m"] = Metrics.Mean(scoredH.Where(r => r.PredX is not null && r.RefTruthX is not null).Select(r => r.PredX!.Value - r.RefTruthX!.Value).ToList()),
                ["uncertainty"] = coverage,
                ["calibration_n"] = cal.Count,
                ["evaluation_n"] = ev.Count
            };
        }

        var slices = new Dictionary<string, object?>();
        foreach (var arm in new[] { "Fixed", "Passive", "Active" })
        foreach (var mode in new[] { "Disabled", "Shadow", "PredictiveAdvisory" })
        {
            var subset = scored.Where(r => r.Scored && r.LearningArm == arm && r.AdtMode == mode && r.HorizonS == 4.0).ToList();
            slices[$"{arm}|{Paths.AdtModeLabel[mode]}"] = new Dictionary<string, object?>
            {
                ["learning_arm"] = arm,
                ["adt_mode"] = mode,
                ["adt_mode_label"] = Paths.AdtModeLabel[mode],
                ["n"] = subset.Count,
                ["position_rmse_physics_m"] = Metrics.Rmse(subset.Where(r => r.PositionErrorPhysicsM is not null).Select(r => r.PositionErrorPhysicsM!.Value).ToList()),
                ["position_rmse_estimate_m"] = Metrics.Rmse(subset.Where(r => r.PositionErrorEstimateM is not null).Select(r => r.PositionErrorEstimateM!.Value).ToList())
            };
        }

        var family4 = new Dictionary<string, object?>();
        var familyByHorizon = new Dictionary<string, object?>();
        var familyAcceptance = new Dictionary<string, object?>();
        foreach (var family in scored.Select(r => r.Family).Distinct().OrderBy(x => x))
        {
            var horizons = new Dictionary<string, object?>();
            foreach (var horizon in Paths.HorizonsS)
            {
                var subset = scored.Where(r => r.Scored && r.Family == family && r.HorizonS == horizon).ToList();
                horizons[horizon.ToString("0.0", CultureInfo.InvariantCulture)] = new Dictionary<string, object?>
                {
                    ["n"] = subset.Count,
                    ["position_rmse_physics_m"] = Metrics.Rmse(subset.Where(r => r.PositionErrorPhysicsM is not null).Select(r => r.PositionErrorPhysicsM!.Value).ToList()),
                    ["position_rmse_estimate_m"] = Metrics.Rmse(subset.Where(r => r.PositionErrorEstimateM is not null).Select(r => r.PositionErrorEstimateM!.Value).ToList()),
                    ["heading_rmse_physics_deg"] = Metrics.Rmse(subset.Where(r => r.HeadingErrorPhysicsDeg is not null).Select(r => r.HeadingErrorPhysicsDeg!.Value).ToList())
                };
            }
            familyByHorizon[family] = horizons;
            var subset4 = scored.Where(r => r.Scored && r.Family == family && r.HorizonS == 4.0).ToList();
            family4[family] = Metrics.Rmse(subset4.Where(r => r.PositionErrorPhysicsM is not null).Select(r => r.PositionErrorPhysicsM!.Value).ToList());
            var evalRmse = Metrics.Rmse(subset4.Where(r => r.Split == "evaluation" && r.PositionErrorPhysicsM is not null).Select(r => r.PositionErrorPhysicsM!.Value).ToList());
            var reasons = new List<string> { "seed_count_below_10" };
            string status = "RESEARCH_ONLY";
            if (evalRmse is null) reasons.Add("position_rmse_unmeasured");
            else if (evalRmse > 5.0) { reasons.Add("position_rmse_physics_above_5m"); status = "REJECT"; }
            familyAcceptance[family] = new Dictionary<string, object?>
            {
                ["campaign_id"] = $"{campaignId}:{family}",
                ["status"] = status,
                ["reasons"] = reasons,
                ["evaluation_position_rmse_physics_m"] = evalRmse,
                ["promotion_to_runtime"] = false
            };
        }

        var eval4 = (Dictionary<string, object?>)byHorizon["4.0"]!;
        var unc = (Dictionary<string, object?>)eval4["uncertainty"]!;
        var acceptance = Acceptance.Decide(
            3,
            eval4["position_rmse_physics_m"] as double?,
            unc["coverage"] as double?,
            eval4["missing_reference_ratio"] as double?,
            eval4["forecast_validity"] as double?,
            false,
            campaignId);

        return new Dictionary<string, object?>
        {
            ["campaign_id"] = campaignId,
            ["n_origin_horizon_rows"] = origins,
            ["missing_reference_ratio"] = Metrics.MissingRatio(missing, origins),
            ["forecast_validity"] = attempted == 0 ? null : valid / (double)attempted,
            ["invalid_forecasts"] = scored.Count(r => r.SkipReason == "forecast_invalid"),
            ["by_horizon"] = byHorizon,
            ["learning_x_twin_mode_4s"] = slices,
            ["family_position_rmse_physics_4s"] = family4,
            ["family_by_horizon"] = familyByHorizon,
            ["family_acceptance"] = familyAcceptance,
            ["acceptance"] = acceptance,
            ["pooled_rmse_note"] = "Pooled RMSE mixes families. Demirag runs are short, so 15 s and 30 s pooled scores drop the aerial family. Read family_by_horizon before using a pooled number.",
            ["references"] = new Dictionary<string, object?>
            {
                ["estimate"] = "recorded estimated pose; Derun horizontal estimate excluded when placeholder zeros",
                ["physics_truth"] = "recorded posX/posY/posZ and yawDeg",
                ["velocity"] = "finite difference of recorded pose; body velocity is not archived",
                ["energy"] = "sum of recorded energyStepWh versus PredictiveRolloutEngine PredictedEnergyWh"
            }
        };
    }

    private static double? CoverageOf(Dictionary<string, object?> byHorizon, double horizon)
    {
        var row = (Dictionary<string, object?>)byHorizon[horizon.ToString("0.0", CultureInfo.InvariantCulture)]!;
        var unc = (Dictionary<string, object?>)row["uncertainty"]!;
        return unc["coverage"] as double?;
    }

    private static double? NumOf(Dictionary<string, object?> byHorizon, double horizon, string key)
    {
        var row = (Dictionary<string, object?>)byHorizon[horizon.ToString("0.0", CultureInfo.InvariantCulture)]!;
        return row[key] as double?;
    }

    public static void WriteJson(string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    private static void WriteHorizonCsv(string path, Dictionary<string, object?> summary)
    {
        var byHorizon = (Dictionary<string, object?>)summary["by_horizon"]!;
        using var w = new StreamWriter(path);
        w.WriteLine("horizon_s,n_origins,n_scored,missing_reference_ratio,forecast_validity,position_rmse_physics_m,position_rmse_estimate_m,velocity_rmse_physics_mps,velocity_rmse_estimate_mps,heading_rmse_physics_deg,heading_rmse_estimate_deg,depth_rmse_physics_m,altitude_rmse_physics_m,energy_rmse_wh,position_bias_physics_x_m,coverage,calibration_error,half_width_m,uncertainty_status");
        foreach (var horizon in Paths.HorizonsS)
        {
            var row = (Dictionary<string, object?>)byHorizon[horizon.ToString("0.0", CultureInfo.InvariantCulture)]!;
            var unc = (Dictionary<string, object?>)row["uncertainty"]!;
            w.WriteLine(string.Join(",",
                horizon.ToString("0.0", CultureInfo.InvariantCulture),
                row["n_origins"], row["n_scored"], Csv(row["missing_reference_ratio"]), Csv(row["forecast_validity"]),
                Csv(row["position_rmse_physics_m"]), Csv(row["position_rmse_estimate_m"]),
                Csv(row["velocity_rmse_physics_mps"]), Csv(row["velocity_rmse_estimate_mps"]),
                Csv(row["heading_rmse_physics_deg"]), Csv(row["heading_rmse_estimate_deg"]),
                Csv(row["depth_rmse_physics_m"]), Csv(row["altitude_rmse_physics_m"]),
                Csv(row["energy_rmse_wh"]), Csv(row["position_bias_physics_x_m"]),
                Csv(unc["coverage"]), Csv(unc["calibration_error"]), Csv(unc["half_width"]), unc["status"]));
        }
    }

    private static void WriteSliceCsv(string path, Dictionary<string, object?> summary)
    {
        var slices = (Dictionary<string, object?>)summary["learning_x_twin_mode_4s"]!;
        using var w = new StreamWriter(path);
        w.WriteLine("learning_arm,adt_mode,adt_mode_label,n,position_rmse_physics_m,position_rmse_estimate_m");
        foreach (var item in slices.Values)
        {
            var row = (Dictionary<string, object?>)item!;
            w.WriteLine($"{row["learning_arm"]},{row["adt_mode"]},{row["adt_mode_label"]},{row["n"]},{Csv(row["position_rmse_physics_m"])},{Csv(row["position_rmse_estimate_m"])}");
        }
    }

    private static void WriteFamilyCsv(string path, Dictionary<string, object?> summary)
    {
        var families = (Dictionary<string, object?>)summary["family_by_horizon"]!;
        using var w = new StreamWriter(path);
        w.WriteLine("family,horizon_s,n,position_rmse_physics_m,position_rmse_estimate_m,heading_rmse_physics_deg");
        foreach (var (family, horizonsObj) in families)
        {
            var horizons = (Dictionary<string, object?>)horizonsObj!;
            foreach (var horizon in Paths.HorizonsS)
            {
                var row = (Dictionary<string, object?>)horizons[horizon.ToString("0.0", CultureInfo.InvariantCulture)]!;
                w.WriteLine($"{family},{horizon.ToString("0.0", CultureInfo.InvariantCulture)},{row["n"]},{Csv(row["position_rmse_physics_m"])},{Csv(row["position_rmse_estimate_m"])},{Csv(row["heading_rmse_physics_deg"])}");
            }
        }
    }

    private static string Csv(object? value) => value switch
    {
        null => "",
        double d => d.ToString("G17", CultureInfo.InvariantCulture),
        float f => f.ToString("G9", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
    };
}
