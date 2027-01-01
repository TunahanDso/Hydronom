using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Vehicles;

namespace Hydronom.Studio.Client.VehicleEngineering;

public sealed record ComparisonMetricRow(
    string MetricKey,
    string LabelTr,
    string LabelEn,
    string Unit,
    string EvidenceSource, // "Calculated" or "Observed_SIL"
    double? ValueA,
    double? ValueB,
    double? DeltaBMinusA,
    string Note = "");

public sealed record SilTrajectoryPoint(double Seconds, double X, double Y, double YawDeg, double SpeedMps, double YawRateDegps, double AchievedTorqueZNm, double EnergyWh);

public sealed record SilScenarioObservation(
    string ScenarioId,
    string ScenarioTitleTr,
    string ScenarioTitleEn,
    string ProfileId,
    string RuntimeVehicleId,
    int Samples,
    double SimulatedSeconds,
    bool CompletedAllLegs,
    double DistanceTraveledM,
    double FinalX,
    double FinalY,
    double FinalYawDeg,
    double PeakYawRateDegps,
    double? MinTurnRadiusM,
    double MeanCrossTrackErrorM,
    double MaxCrossTrackErrorM,
    double PeakAchievedTorqueZNm,
    double PeakAchievedForceXN,
    int SaturatedTickCount,
    double EnergyConsumedWh,
    string RuntimeStartupEvidence,
    IReadOnlyList<SilTrajectoryPoint> Trajectory);

public sealed record SilScenarioComparison(
    string ScenarioId,
    string ScenarioTitleTr,
    string ScenarioTitleEn,
    SilScenarioObservation DesignA,
    SilScenarioObservation DesignB,
    bool MeasurableDifferenceObserved,
    string IntegrationNote);

public sealed record DesignComparisonReport(
    DateTimeOffset GeneratedUtc,
    string DesignAProfileId,
    string DesignADisplayName,
    string DesignAFingerprint,
    string DesignBProfileId,
    string DesignBDisplayName,
    string DesignBFingerprint,
    VehicleEngineeringReport AnalyticalA,
    VehicleEngineeringReport AnalyticalB,
    SilProfileReportV2? RuntimeValidationA,
    SilProfileReportV2? RuntimeValidationB,
    IReadOnlyList<ComparisonMetricRow> Metrics,
    IReadOnlyList<SilScenarioComparison> SilScenarios,
    IReadOnlyList<string> IntegrationFindings);

/// <summary>
/// Compares two vehicle engineering designs analytically and (when Hydronom.Runtime is built) through the real
/// isolated offline SIL path (<c>--sil-route</c>, Simulation:Mode=Sim, MotorController:Type=Mock, zero physical outputs).
/// </summary>
public static class DesignComparisonEngine
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static DesignComparisonReport CompareAnalytical(VehicleEngineeringProject designA, VehicleEngineeringProject designB)
    {
        string fpA = VehicleProjectWorkflow.ComputeDesignFingerprint(designA);
        string fpB = VehicleProjectWorkflow.ComputeDesignFingerprint(designB);
        var repA = EngineeringMath.Analyze(designA, fpA);
        var repB = EngineeringMath.Analyze(designB, fpB);

        var rows = BuildAnalyticalRows(repA, repB);
        return new DesignComparisonReport(
            DateTimeOffset.UtcNow,
            designA.ProfileId, designA.DisplayName, fpA,
            designB.ProfileId, designB.DisplayName, fpB,
            repA, repB, null, null, rows, [], []);
    }

    public static async Task<DesignComparisonReport> CompareWithOfflineSilAsync(
        VehicleEngineeringProject designA,
        string packageDirA,
        VehicleEngineeringProject designB,
        string packageDirB,
        string runtimeDllPath,
        int seed = 1337,
        CancellationToken ct = default)
    {
        if (!File.Exists(runtimeDllPath))
            throw new FileNotFoundException($"Runtime DLL not found for offline SIL comparison: '{runtimeDllPath}'.");

        string fpA = VehicleProjectWorkflow.ComputeDesignFingerprint(designA);
        string fpB = VehicleProjectWorkflow.ComputeDesignFingerprint(designB);
        var repA = EngineeringMath.Analyze(designA, fpA);
        var repB = EngineeringMath.Analyze(designB, fpB);

        // 1. Validate both packages using the real Runtime validator (--sil-route ProfileReport)
        var inspector = new RuntimeProfileInspector(runtimeDllPath);
        string rootA = Path.GetDirectoryName(Path.GetFullPath(packageDirA))!;
        string rootB = Path.GetDirectoryName(Path.GetFullPath(packageDirB))!;
        var valA = await inspector.InspectAsync(designA.ProfileId, rootA, ct).ConfigureAwait(false);
        var valB = await inspector.InspectAsync(designB.ProfileId, rootB, ct).ConfigureAwait(false);

        var findings = new List<string>();
        var metrics = BuildAnalyticalRows(repA, repB).ToList();
        var silComparisons = new List<SilScenarioComparison>();

        if (!valA.Valid || !valB.Valid)
        {
            if (!valA.Valid) findings.Add($"Design A failed Runtime validation: {string.Join("; ", valA.Errors)}");
            if (!valB.Valid) findings.Add($"Design B failed Runtime validation: {string.Join("; ", valB.Errors)}");
            return new DesignComparisonReport(
                DateTimeOffset.UtcNow, designA.ProfileId, designA.DisplayName, fpA,
                designB.ProfileId, designB.DisplayName, fpB,
                repA, repB, valA, valB, metrics, silComparisons, findings);
        }

        // 2. Run identical isolated offline SIL scenarios for A and B
        var straightLegs = new[] { new SilLegV2(SilLegKindV2.Waypoint, 20.0, 0.0, 0.0, 0.0, 1.5) };
        var turnLegs = new[] { new SilLegV2(SilLegKindV2.Waypoint, 10.0, 0.0, 0.0, 0.0, 1.5), new SilLegV2(SilLegKindV2.Waypoint, 10.0, 10.0, 0.0, 0.0, 1.5) };
        var faultLegs = new[] { new SilLegV2(SilLegKindV2.Waypoint, 15.0, 0.0, 0.0, 0.0, 1.5) };
        var calmEnv = new SilEnvironmentV1(0.0, 0.0, 0.0);

        var straightA = await RunSilScenarioAsync(runtimeDllPath, designA.ProfileId, rootA, "straight_cruise", "Düz Seyir (20 m)", "Straight Cruise (20 m)", straightLegs, calmEnv, seed, 300, ct).ConfigureAwait(false);
        var straightB = await RunSilScenarioAsync(runtimeDllPath, designB.ProfileId, rootB, "straight_cruise", "Düz Seyir (20 m)", "Straight Cruise (20 m)", straightLegs, calmEnv, seed, 300, ct).ConfigureAwait(false);
        silComparisons.Add(Pair("straight_cruise", "Düz Seyir (20 m)", "Straight Cruise (20 m)", straightA, straightB));

        var turnA = await RunSilScenarioAsync(runtimeDllPath, designA.ProfileId, rootA, "turn_90deg", "90° Dönüş (10m → 10m)", "90° Turn (10m → 10m)", turnLegs, calmEnv, seed, 440, ct).ConfigureAwait(false);
        var turnB = await RunSilScenarioAsync(runtimeDllPath, designB.ProfileId, rootB, "turn_90deg", "90° Dönüş (10m → 10m)", "90° Turn (10m → 10m)", turnLegs, calmEnv, seed, 440, ct).ConfigureAwait(false);
        silComparisons.Add(Pair("turn_90deg", "90° Dönüş (10m → 10m)", "90° Turn (10m → 10m)", turnA, turnB));

        // 3. Single-thruster-loss scenario: disable the 2nd enabled thruster in isolated temp copies
        string tempFaultRoot = Path.Combine(Path.GetTempPath(), $"hydronom-p14a-fault-{Guid.NewGuid():N}");
        try
        {
            var faultAProj = DisableSecondThruster(designA, designA.ProfileId + "_one_motor");
            var faultBProj = DisableSecondThruster(designB, designB.ProfileId + "_one_motor");
            if (faultAProj is not null && faultBProj is not null)
            {
                string dirFA = Path.Combine(tempFaultRoot, faultAProj.ProfileId);
                string dirFB = Path.Combine(tempFaultRoot, faultBProj.ProfileId);
                VehicleProjectWorkflow.ExportToPackage(faultAProj, dirFA);
                VehicleProjectWorkflow.ExportToPackage(faultBProj, dirFB);

                var lossA = await RunSilScenarioAsync(runtimeDllPath, faultAProj.ProfileId, tempFaultRoot, "single_thruster_loss", "Tek İtici Kaybı (Sancak Kapalı)", "Single Thruster Loss (Starboard Off)", faultLegs, calmEnv, seed, 240, ct).ConfigureAwait(false);
                var lossB = await RunSilScenarioAsync(runtimeDllPath, faultBProj.ProfileId, tempFaultRoot, "single_thruster_loss", "Tek İtici Kaybı (Sancak Kapalı)", "Single Thruster Loss (Starboard Off)", faultLegs, calmEnv, seed, 240, ct).ConfigureAwait(false);
                silComparisons.Add(Pair("single_thruster_loss", "Tek İtici Kaybı (Sancak Kapalı)", "Single Thruster Loss (Starboard Off)", lossA, lossB));
            }
        }
        finally
        {
            try { if (Directory.Exists(tempFaultRoot)) Directory.Delete(tempFaultRoot, true); } catch (IOException) { }
        }

        // Append SIL metrics clearly separated as Observed_SIL
        foreach (var sc in silComparisons)
        {
            metrics.Add(Row($"sil.{sc.ScenarioId}.peak_yaw_rate", $"{sc.ScenarioTitleTr} — Tepe Dönüş Hızı", $"{sc.ScenarioTitleEn} — Peak Yaw Rate", "°/s", "Observed_SIL", sc.DesignA.PeakYawRateDegps, sc.DesignB.PeakYawRateDegps));
            metrics.Add(Row($"sil.{sc.ScenarioId}.min_turn_radius", $"{sc.ScenarioTitleTr} — En Küçük Dönüş Yarıçapı", $"{sc.ScenarioTitleEn} — Min Turn Radius", "m", "Observed_SIL", sc.DesignA.MinTurnRadiusM, sc.DesignB.MinTurnRadiusM));
            metrics.Add(Row($"sil.{sc.ScenarioId}.mean_xte", $"{sc.ScenarioTitleTr} — Ortalama Rota Hatası (XTE)", $"{sc.ScenarioTitleEn} — Mean Cross-Track Error", "m", "Observed_SIL", sc.DesignA.MeanCrossTrackErrorM, sc.DesignB.MeanCrossTrackErrorM));
            metrics.Add(Row($"sil.{sc.ScenarioId}.peak_torque_z", $"{sc.ScenarioTitleTr} — Gerçekleşen Tepe Sapma Momenti", $"{sc.ScenarioTitleEn} — Peak Achieved Yaw Torque", "N·m", "Observed_SIL", sc.DesignA.PeakAchievedTorqueZNm, sc.DesignB.PeakAchievedTorqueZNm));
            metrics.Add(Row($"sil.{sc.ScenarioId}.energy_wh", $"{sc.ScenarioTitleTr} — Ölçülen SIL Enerjisi", $"{sc.ScenarioTitleEn} — Measured SIL Energy", "Wh", "Observed_SIL", sc.DesignA.EnergyConsumedWh, sc.DesignB.EnergyConsumedWh));
            metrics.Add(Row($"sil.{sc.ScenarioId}.distance_m", $"{sc.ScenarioTitleTr} — Kat Edilen Mesafe", $"{sc.ScenarioTitleEn} — Distance Covered", "m", "Observed_SIL", sc.DesignA.DistanceTraveledM, sc.DesignB.DistanceTraveledM));
        }

        // Check whether changed analytical yaw torque/inertia reached the SIL simulation
        bool analyticalDiffers = Math.Abs(repB.Actuation.MaxPositiveYawNm - repA.Actuation.MaxPositiveYawNm) > 0.05 ||
                                 Math.Abs(repB.MassAndInertia.RuntimeDiagonalInertiaKgM2.Z - repA.MassAndInertia.RuntimeDiagonalInertiaKgM2.Z) > 1e-4;
        bool anySilDiffers = silComparisons.Any(s => s.MeasurableDifferenceObserved);
        if (analyticalDiffers && !anySilDiffers)
        {
            findings.Add("INTEGRATION_DEFECT: Analytical thruster spacing/inertia changed between Design A and Design B, but no measurable difference appeared in Runtime SIL telemetry.");
        }
        else if (analyticalDiffers && anySilDiffers)
        {
            findings.Add("VERIFIED_PROPAGATION: Profile mass, diagonal inertia, and thruster geometry changes measurably propagated into real offline Runtime SIL motion, torque, and energy telemetry.");
        }

        return new DesignComparisonReport(
            DateTimeOffset.UtcNow, designA.ProfileId, designA.DisplayName, fpA,
            designB.ProfileId, designB.DisplayName, fpB,
            repA, repB, valA, valB, metrics, silComparisons, findings);
    }

    private static VehicleEngineeringProject? DisableSecondThruster(VehicleEngineeringProject src, string newProfileId)
    {
        var enabledThrusters = src.Components.Where(c => c.IsEnabled && c.Category == ComponentCategory.Thruster).ToArray();
        if (enabledThrusters.Length < 2) return null;
        string disableId = enabledThrusters[1].Id;
        var nextComps = src.Components.Select(c => c.Id == disableId ? c with { IsEnabled = false } : c).ToArray();
        return src with
        {
            ProfileId = newProfileId,
            VehicleId = newProfileId.Replace('_', '-'),
            DisplayName = $"{src.DisplayName} (1-Thruster Loss)",
            Components = nextComps
        };
    }

    private static async Task<SilScenarioObservation> RunSilScenarioAsync(
        string runtimeDll, string profileId, string profilesRoot,
        string scenarioId, string titleTr, string titleEn,
        SilLegV2[] legs, SilEnvironmentV1 env, int seed, int maxTicks, CancellationToken ct)
    {
        var mission = new SilMissionV2(2, profileId, 100.0, -10.0, 10.0, legs, env, [], seed, "Shadow", profilesRoot);
        var trajectory = new List<SilTrajectoryPoint>(maxTicks);
        double dist = 0, prevX = 0, prevY = 0;
        double peakYawRate = 0, peakTorqueZ = 0, peakForceX = 0, maxXte = 0, sumXte = 0;
        double? minTurnRadius = null;
        double finalX = 0, finalY = 0, finalYaw = 0, finalEnergyWh = 0, simSec = 0;
        int satTicks = 0, samples = 0;
        bool completed = false;
        string vehicleId = "";

        await using var session = new SilRouteSession(runtimeDll, mission);
        for (int tick = 0; tick < maxTicks; tick++)
        {
            var obs = await session.StepAsync(ct).ConfigureAwait(false);
            if (obs is null) break;
            samples++;
            vehicleId = obs.VehicleId;
            simSec = obs.Seconds;
            double x = obs.Position.X, y = obs.Position.Y;
            if (samples > 1) dist += Hypot(x - prevX, y - prevY);
            (prevX, prevY) = (x, y);
            finalX = x; finalY = y; finalYaw = obs.YawDeg;

            double speed = obs.Detail?.VelocityWorldMps is { } vel ? Hypot(vel.X, vel.Y) : 0;
            double yawRateDegps = obs.Detail?.AngularVelocityDegSec?.Z ?? 0;
            double yawRateRadps = Math.Abs(yawRateDegps) * Math.PI / 180.0;
            double torqueZ = obs.Detail?.Allocation?.Achieved?.Tz ?? obs.Detail?.TorqueBodyNm.Z ?? 0;
            double forceX = obs.Detail?.Allocation?.Achieved?.Fx ?? obs.Detail?.ForceBodyN.X ?? 0;
            double energyWh = obs.Detail?.Energy?.TotalWh ?? finalEnergyWh;
            finalEnergyWh = energyWh;

            peakYawRate = Math.Max(peakYawRate, Math.Abs(yawRateDegps));
            peakTorqueZ = Math.Max(peakTorqueZ, Math.Abs(torqueZ));
            peakForceX = Math.Max(peakForceX, Math.Abs(forceX));
            if (obs.Detail?.Allocation?.Saturated == true) satTicks++;

            if (yawRateRadps > 0.08 && speed > 0.15)
            {
                double r = speed / yawRateRadps;
                if (double.IsFinite(r) && r > 0 && r < 500)
                    minTurnRadius = minTurnRadius is null ? r : Math.Min(minTurnRadius.Value, r);
            }

            double xte = ComputeMinDistanceToRoute(x, y, legs);
            sumXte += xte;
            maxXte = Math.Max(maxXte, xte);

            if (tick % 2 == 0 || tick == maxTicks - 1)
                trajectory.Add(new SilTrajectoryPoint(simSec, x, y, obs.YawDeg, speed, yawRateDegps, torqueZ, energyWh));

            if (obs.Detail?.Task?.Completed == true)
            {
                completed = true;
                break;
            }
        }

        string evidence = $"SilRouteSession(--sil-route, Simulation:Mode=Sim, MotorController:Type=Mock, PhysicalOutput=0, ProfileId={profileId}, VehicleId={vehicleId}, Samples={samples})";
        return new SilScenarioObservation(
            scenarioId, titleTr, titleEn, profileId, vehicleId, samples, simSec, completed,
            dist, finalX, finalY, finalYaw, peakYawRate, minTurnRadius,
            samples > 0 ? sumXte / samples : 0, maxXte, peakTorqueZ, peakForceX, satTicks, finalEnergyWh,
            evidence, trajectory);
    }

    private static double ComputeMinDistanceToRoute(double px, double py, SilLegV2[] legs)
    {
        double best = double.PositiveInfinity;
        double sx = 0, sy = 0;
        foreach (var leg in legs)
        {
            double ex = leg.X, ey = leg.Y;
            double dx = ex - sx, dy = ey - sy;
            double len2 = dx * dx + dy * dy;
            double t = len2 > 1e-9 ? Math.Clamp(((px - sx) * dx + (py - sy) * dy) / len2, 0.0, 1.0) : 0.0;
            double d = Hypot(px - (sx + t * dx), py - (sy + t * dy));
            best = Math.Min(best, d);
            (sx, sy) = (ex, ey);
        }
        return double.IsFinite(best) ? best : 0.0;
    }

    private static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);

    private static SilScenarioComparison Pair(string id, string tr, string en, SilScenarioObservation a, SilScenarioObservation b)
    {
        bool differs = Math.Abs(a.PeakYawRateDegps - b.PeakYawRateDegps) > 0.1 ||
                       Math.Abs(a.FinalYawDeg - b.FinalYawDeg) > 0.2 ||
                       Math.Abs(a.PeakAchievedTorqueZNm - b.PeakAchievedTorqueZNm) > 0.05 ||
                       Math.Abs(a.MeanCrossTrackErrorM - b.MeanCrossTrackErrorM) > 0.005 ||
                       Math.Abs(a.EnergyConsumedWh - b.EnergyConsumedWh) > 1e-5;
        string note = differs
            ? $"Runtime SIL observed distinct dynamics between {a.ProfileId} and {b.ProfileId}."
            : $"No measurable divergence observed in scenario '{id}'.";
        return new SilScenarioComparison(id, tr, en, a, b, differs, note);
    }

    private static IReadOnlyList<ComparisonMetricRow> BuildAnalyticalRows(VehicleEngineeringReport a, VehicleEngineeringReport b) =>
    [
        Row("calc.total_mass", "Toplam Donatılmış Kütle", "Equipped Total Mass", "kg", "Calculated", a.MassAndInertia.TotalMassKg, b.MassAndInertia.TotalMassKg),
        Row("calc.empty_hull_mass", "Boş Gövde Kütlesi", "Empty Hull Mass", "kg", "Calculated", a.MassAndInertia.EmptyHullMassKg, b.MassAndInertia.EmptyHullMassKg),
        Row("calc.com_x", "Ağırlık Merkezi X (İleri)", "Center of Mass X (Forward)", "m", "Calculated", a.MassAndInertia.CenterOfMassM.X, b.MassAndInertia.CenterOfMassM.X),
        Row("calc.com_y", "Ağırlık Merkezi Y (Sol)", "Center of Mass Y (Port)", "m", "Calculated", a.MassAndInertia.CenterOfMassM.Y, b.MassAndInertia.CenterOfMassM.Y),
        Row("calc.com_z", "Ağırlık Merkezi Z (Yukarı)", "Center of Mass Z (Up)", "m", "Calculated", a.MassAndInertia.CenterOfMassM.Z, b.MassAndInertia.CenterOfMassM.Z),
        Row("calc.ixx", "Atalet Momenti Ixx (Yalpa)", "Inertia Ixx (Roll)", "kg·m²", "Calculated", a.MassAndInertia.RuntimeDiagonalInertiaKgM2.X, b.MassAndInertia.RuntimeDiagonalInertiaKgM2.X),
        Row("calc.iyy", "Atalet Momenti Iyy (Yunuslama)", "Inertia Iyy (Pitch)", "kg·m²", "Calculated", a.MassAndInertia.RuntimeDiagonalInertiaKgM2.Y, b.MassAndInertia.RuntimeDiagonalInertiaKgM2.Y),
        Row("calc.izz", "Atalet Momenti Izz (Sapma)", "Inertia Izz (Yaw)", "kg·m²", "Calculated", a.MassAndInertia.RuntimeDiagonalInertiaKgM2.Z, b.MassAndInertia.RuntimeDiagonalInertiaKgM2.Z, "Parallel-axis theorem reflects wider thruster mass offset"),
        Row("calc.max_fwd_surge", "Teorik Azami İleri İtki", "Theoretical Max Forward Surge", "N", "Calculated", a.Actuation.MaxForwardSurgeN, b.Actuation.MaxForwardSurgeN),
        Row("calc.max_pos_yaw", "Teorik Azami Sapma Momenti (+τz)", "Theoretical Max Positive Yaw Torque", "N·m", "Calculated", a.Actuation.MaxPositiveYawNm, b.Actuation.MaxPositiveYawNm),
        Row("calc.max_neg_yaw", "Teorik Azami Sapma Momenti (−τz)", "Theoretical Max Negative Yaw Torque", "N·m", "Calculated", a.Actuation.MaxNegativeYawNm, b.Actuation.MaxNegativeYawNm),
        Row("calc.wrench_rank", "İtici Matris Rankı (6-DoF)", "Wrench Matrix Rank (6-DoF)", "rank", "Calculated", a.Actuation.WrenchMatrixRank6Dof, b.Actuation.WrenchMatrixRank6Dof),
        Row("calc.single_loss_yaw", "Tek Motor Kaybında Kalan Sapma Momenti", "Single-Thruster-Loss Residual Yaw", "N·m", "Calculated",
            a.Actuation.SingleFailureCases.FirstOrDefault()?.ResidualPositiveYawNm, b.Actuation.SingleFailureCases.FirstOrDefault()?.ResidualPositiveYawNm),
        Row("calc.usable_energy", "Kullanılabilir Batarya Enerjisi", "Usable Battery Capacity", "Wh", "Calculated", a.Energy.UsableCapacityWh, b.Energy.UsableCapacityWh),
        Row("calc.theo_endurance", "Sabit Yükte Teorik Seyir Süresi", "Theoretical Constant-Load Endurance", "h", "Calculated", a.Energy.TheoreticalConstantLoadEnduranceHours, b.Energy.TheoreticalConstantLoadEnduranceHours),
        Row("calc.req_displacement", "Gereken Deplasman Hacmi", "Required Displaced Volume", "m³", "Calculated", a.Hydrostatics.RequiredDisplacedVolumeM3, b.Hydrostatics.RequiredDisplacedVolumeM3),
        Row("calc.prismatic_draft", "Yaklaşık Prizmatik Su Çekimi", "Ideal Prismatic Draft", "m", "Calculated", a.Hydrostatics.IdealPrismaticDraftM, b.Hydrostatics.IdealPrismaticDraftM)
    ];

    private static ComparisonMetricRow Row(string key, string tr, string en, string unit, string source, double? a, double? b, string note = "") =>
        new(key, tr, en, unit, source, a, b, a.HasValue && b.HasValue ? b.Value - a.Value : null, note);

    // ---- Offline Report Exporters (JSON, CSV, Self-Contained HTML with Inline SVG Charts) --------------------
    public static void WriteComparisonArtifacts(DesignComparisonReport report, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        AtomicFile.WriteAllText(Path.Combine(outputDirectory, "comparison_report.json"), JsonSerializer.Serialize(report, JsonOptions));
        AtomicFile.WriteAllText(Path.Combine(outputDirectory, "comparison_metrics.csv"), BuildCsv(report));
        AtomicFile.WriteAllText(Path.Combine(outputDirectory, "comparison_report.html"), BuildOfflineHtml(report));
    }

    public static string BuildCsv(DesignComparisonReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("metric_key,label_tr,label_en,unit,evidence_source,design_a,design_b,delta_b_minus_a,note");
        static string N(double? v) => v.HasValue ? v.Value.ToString("0.######", CultureInfo.InvariantCulture) : "N/A";
        static string Q(string s) => $"\"{s.Replace("\"", "\"\"")}\"";
        foreach (var r in report.Metrics)
            sb.AppendLine($"{Q(r.MetricKey)},{Q(r.LabelTr)},{Q(r.LabelEn)},{Q(r.Unit)},{Q(r.EvidenceSource)},{N(r.ValueA)},{N(r.ValueB)},{N(r.DeltaBMinusA)},{Q(r.Note)}");
        return sb.ToString();
    }

    public static string BuildOfflineHtml(DesignComparisonReport report)
    {
        static string H(string s) => System.Net.WebUtility.HtmlEncode(s);
        static string N(double? v, string fmt = "0.####") => v.HasValue ? v.Value.ToString(fmt, CultureInfo.InvariantCulture) : "N/A";

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"tr\"><head><meta charset=\"utf-8\">");
        sb.AppendLine($"<title>HYDRONOM P14A — {H(report.DesignADisplayName)} vs {H(report.DesignBDisplayName)}</title>");
        sb.AppendLine("<style>body{font-family:Segoe UI,Arial,sans-serif;background:#0e1117;color:#e6edf3;margin:24px;line-height:1.5}h1,h2,h3{color:#f0f6fc}table{border-collapse:collapse;width:100%;margin:14px 0;background:#161b22}th,td{border:1px solid #30363d;padding:8px 10px;text-align:left}th{background:#21262d}.badge{display:inline-block;padding:2px 8px;border-radius:10px;font-size:12px;font-weight:600}.calc{background:#1f6feb;color:#fff}.sil{background:#238636;color:#fff}.warn{background:#9e6a03;color:#fff}.card{background:#161b22;border:1px solid #30363d;border-radius:8px;padding:16px;margin:14px 0}.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(360px,1fr));gap:16px}svg{background:#0b0f14;border:1px solid #30363d;border-radius:6px;width:100%;height:auto}.muted{color:#8b949e;font-size:13px}</style></head><body>");
        sb.AppendLine($"<h1>HYDRONOM P14A — A/B Araç Tasarımı Karşılaştırma Raporu</h1>");
        sb.AppendLine($"<p class=\"muted\">Üretim zamanı (UTC): {report.GeneratedUtc:O} • Çevrimdışı bağımsız rapor (harici CDN yok)</p>");
        sb.AppendLine("<div class=\"card\">");
        sb.AppendLine($"<p><strong>Tasarım A:</strong> {H(report.DesignADisplayName)} (<code>{H(report.DesignAProfileId)}</code>, parmak izi <code>{H(report.DesignAFingerprint)}</code>) — Runtime Doğrulama: <strong>{(report.RuntimeValidationA is null ? "DOĞRULANMADI" : report.RuntimeValidationA.Valid ? "GEÇERLİ" : "GEÇERSİZ")}</strong></p>");
        sb.AppendLine($"<p><strong>Tasarım B:</strong> {H(report.DesignBDisplayName)} (<code>{H(report.DesignBProfileId)}</code>, parmak izi <code>{H(report.DesignBFingerprint)}</code>) — Runtime Doğrulama: <strong>{(report.RuntimeValidationB is null ? "DOĞRULANMADI" : report.RuntimeValidationB.Valid ? "GEÇERLİ" : "GEÇERSİZ")}</strong></p>");
        if (report.IntegrationFindings.Count > 0)
        {
            sb.AppendLine("<ul>");
            foreach (string f in report.IntegrationFindings) sb.AppendLine($"<li>{H(f)}</li>");
            sb.AppendLine("</ul>");
        }
        sb.AppendLine("</div>");

        // Analytical vs SIL table
        sb.AppendLine("<h2>1. Hesaplanan ve SIL'de Gözlenen Farklar (B − A)</h2>");
        sb.AppendLine("<table><thead><tr><th>Metrik</th><th>Kaynak</th><th>Birim</th><th>Tasarım A</th><th>Tasarım B</th><th>Fark (B − A)</th><th>Not</th></tr></thead><tbody>");
        foreach (var r in report.Metrics)
        {
            string badge = r.EvidenceSource == "Observed_SIL"
                ? "<span class=\"badge sil\">SIL Gözlemi</span>"
                : "<span class=\"badge calc\">Analitik Hesap</span>";
            sb.AppendLine($"<tr><td>{H(r.LabelTr)}<br><span class=\"muted\">{H(r.LabelEn)}</span></td><td>{badge}</td><td>{H(r.Unit)}</td><td>{N(r.ValueA)}</td><td>{N(r.ValueB)}</td><td>{N(r.DeltaBMinusA, "+0.####;-0.####;0")}</td><td class=\"muted\">{H(r.Note)}</td></tr>");
        }
        sb.AppendLine("</tbody></table>");

        // Inline SVG bar comparison for key analytical vs SIL indicators
        sb.AppendLine("<h2>2. Görsel Grafikler (Birimli ve Kaynak Etiketli)</h2><div class=\"grid\">");
        sb.AppendLine(BuildBarChartSvg("Analitik Hesap — Sapma Momenti ve Atalet (Izz)", "Kaynak: EngineeringMath (FLU, τ=(r−c)×F)", [
            ("Max +τz (N·m)", report.AnalyticalA.Actuation.MaxPositiveYawNm, report.AnalyticalB.Actuation.MaxPositiveYawNm),
            ("Izz (kg·m²)", report.AnalyticalA.MassAndInertia.RuntimeDiagonalInertiaKgM2.Z, report.AnalyticalB.MassAndInertia.RuntimeDiagonalInertiaKgM2.Z),
            ("Tek Motor +τz (N·m)", report.AnalyticalA.Actuation.SingleFailureCases.FirstOrDefault()?.ResidualPositiveYawNm ?? 0, report.AnalyticalB.Actuation.SingleFailureCases.FirstOrDefault()?.ResidualPositiveYawNm ?? 0)
        ]));

        foreach (var sc in report.SilScenarios)
            sb.AppendLine(BuildTrajectorySvg(sc));

        sb.AppendLine("</div></body></html>");
        return sb.ToString();
    }

    private static string BuildBarChartSvg(string title, string source, IReadOnlyList<(string Label, double A, double B)> items)
    {
        double maxV = Math.Max(1e-6, items.SelectMany(i => new[] { Math.Abs(i.A), Math.Abs(i.B) }).Max());
        var sb = new StringBuilder();
        sb.AppendLine("<div class=\"card\"><svg viewBox=\"0 0 520 260\">");
        sb.AppendLine($"<text x=\"16\" y=\"24\" fill=\"#f0f6fc\" font-size=\"14\" font-weight=\"bold\">{System.Net.WebUtility.HtmlEncode(title)}</text>");
        sb.AppendLine($"<text x=\"16\" y=\"42\" fill=\"#8b949e\" font-size=\"11\">{System.Net.WebUtility.HtmlEncode(source)}</text>");
        sb.AppendLine("<rect x=\"360\" y=\"14\" width=\"12\" height=\"12\" fill=\"#58a6ff\"/><text x=\"378\" y=\"24\" fill=\"#c9d1d9\" font-size=\"11\">Tasarım A</text>");
        sb.AppendLine("<rect x=\"440\" y=\"14\" width=\"12\" height=\"12\" fill=\"#fe5d02\"/><text x=\"458\" y=\"24\" fill=\"#c9d1d9\" font-size=\"11\">Tasarım B</text>");
        int y = 74;
        foreach (var (label, a, b) in items)
        {
            double wA = Math.Abs(a) / maxV * 270.0;
            double wB = Math.Abs(b) / maxV * 270.0;
            sb.AppendLine($"<text x=\"16\" y=\"{y}\" fill=\"#c9d1d9\" font-size=\"12\">{System.Net.WebUtility.HtmlEncode(label)}</text>");
            sb.AppendLine($"<rect x=\"175\" y=\"{y - 12}\" width=\"{wA:0.0}\" height=\"12\" fill=\"#58a6ff\" rx=\"2\"/>");
            sb.AppendLine($"<text x=\"{182 + wA:0.0}\" y=\"{y - 2}\" fill=\"#58a6ff\" font-size=\"11\">{a:0.###}</text>");
            sb.AppendLine($"<rect x=\"175\" y=\"{y + 4}\" width=\"{wB:0.0}\" height=\"12\" fill=\"#fe5d02\" rx=\"2\"/>");
            sb.AppendLine($"<text x=\"{182 + wB:0.0}\" y=\"{y + 14}\" fill=\"#fe5d02\" font-size=\"11\">{b:0.###}</text>");
            y += 56;
        }
        sb.AppendLine("</svg></div>");
        return sb.ToString();
    }

    private static string BuildTrajectorySvg(SilScenarioComparison sc)
    {
        var allPts = sc.DesignA.Trajectory.Concat(sc.DesignB.Trajectory).ToArray();
        double minX = allPts.Length > 0 ? allPts.Min(p => p.X) - 1.0 : -1;
        double maxX = allPts.Length > 0 ? allPts.Max(p => p.X) + 1.0 : 10;
        double minY = allPts.Length > 0 ? allPts.Min(p => p.Y) - 1.0 : -1;
        double maxY = allPts.Length > 0 ? allPts.Max(p => p.Y) + 1.0 : 10;
        double span = Math.Max(2.0, Math.Max(maxX - minX, maxY - minY));
        double MapX(double x) => 45.0 + (x - minX) / span * 430.0;
        double MapY(double y) => 225.0 - (y - minY) / span * 165.0;

        string Poly(IReadOnlyList<SilTrajectoryPoint> pts) => string.Join(" ", pts.Select(p => $"{MapX(p.X).ToString("0.0", CultureInfo.InvariantCulture)},{MapY(p.Y).ToString("0.0", CultureInfo.InvariantCulture)}"));

        var sb = new StringBuilder();
        sb.AppendLine("<div class=\"card\"><svg viewBox=\"0 0 520 265\">");
        sb.AppendLine($"<text x=\"16\" y=\"22\" fill=\"#f0f6fc\" font-size=\"13\" font-weight=\"bold\">SIL Yörünge — {System.Net.WebUtility.HtmlEncode(sc.ScenarioTitleTr)}</text>");
        sb.AppendLine($"<text x=\"16\" y=\"38\" fill=\"#8b949e\" font-size=\"10.5\">Kaynak: Hydronom.Runtime --sil-route (Birim: m, ENU X-Y)</text>");
        sb.AppendLine("<rect x=\"40\" y=\"50\" width=\"445\" height=\"182\" fill=\"#0e131a\" stroke=\"#30363d\"/>");
        if (sc.DesignA.Trajectory.Count > 1)
            sb.AppendLine($"<polyline fill=\"none\" stroke=\"#58a6ff\" stroke-width=\"2.4\" points=\"{Poly(sc.DesignA.Trajectory)}\"/>");
        if (sc.DesignB.Trajectory.Count > 1)
            sb.AppendLine($"<polyline fill=\"none\" stroke=\"#fe5d02\" stroke-width=\"2.4\" stroke-dasharray=\"6,3\" points=\"{Poly(sc.DesignB.Trajectory)}\"/>");
        sb.AppendLine($"<text x=\"16\" y=\"252\" fill=\"#58a6ff\" font-size=\"10.5\">A: Tepe ω={sc.DesignA.PeakYawRateDegps:0.#}°/s, τz={sc.DesignA.PeakAchievedTorqueZNm:0.##} N·m</text>");
        sb.AppendLine($"<text x=\"270\" y=\"252\" fill=\"#fe5d02\" font-size=\"10.5\">B: Tepe ω={sc.DesignB.PeakYawRateDegps:0.#}°/s, τz={sc.DesignB.PeakAchievedTorqueZNm:0.##} N·m</text>");
        sb.AppendLine("</svg></div>");
        return sb.ToString();
    }
}
