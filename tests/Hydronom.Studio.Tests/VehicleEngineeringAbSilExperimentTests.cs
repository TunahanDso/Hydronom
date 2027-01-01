using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.VehicleEngineering;
using Hydronom.Studio.Client.ViewModels;
using Xunit;

namespace Hydronom.Studio.Tests;

/// <summary>
/// Real end-to-end A/B virtual prototyping experiment (P14A Section 8):
/// - Builds Design A (narrow thruster spacing y = ±0.20 m) from a blank project.
/// - Clones into Design B (wide thruster spacing y = ±0.34 m inside the same 0.72 m hull; identical mass, battery, IMU, GNSS).
/// - Validates both through the real Hydronom.Runtime validator (--sil-route ProfileReport).
/// - Runs Straight Cruise, 90° Turn, and Single-Thruster Loss in real isolated offline SIL (--sil-route, Mode=Sim, Mock motors, zero physical I/O).
/// - Verifies that analytical differences (Izz, yaw torque) and real SIL telemetry differences are separated clearly and exported to offline HTML/CSV/JSON.
/// </summary>
public sealed class VehicleEngineeringAbSilExperimentTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"hydronom-p14a-ab-{Guid.NewGuid():N}");

    public VehicleEngineeringAbSilExperimentTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true);
    }

    private static string? FindRuntimeDll()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
            dir = dir.Parent;
        if (dir is null) return null;
        string rel = Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        if (File.Exists(rel)) return rel;
        string dbg = Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "bin", "Debug", "net8.0", "Hydronom.Runtime.dll");
        return File.Exists(dbg) ? dbg : null;
    }

    private static (VehicleEngineeringProject DesignA, VehicleEngineeringProject DesignB, VehicleEngineeringProject InvalidDraftC) BuildAbAndInvalidC()
    {
        var catalog = new VehicleComponentCatalog();
        var baseProj = VehicleProjectWorkflow.CreateBlankProject("P14A USV Tasarim A (Dar)", VehicleFamily.SurfaceVessel, 1.30, 0.72, 0.34, customProfileId: "p14a_usv_narrow_a");

        var hull = catalog.Instantiate("hull_usv_twin_catamaran_130", "hull_1", "Katamaran Gövde 1.30m", new(0, 0, 0));
        var batt = catalog.Instantiate("battery_4s_lipo_240wh", "batt_1", "Ana Batarya 240Wh", new(0.05, 0, -0.04));
        var compute = catalog.Instantiate("compute_companion_sbc", "sbc_1", "Görev Bilgisayarı", new(0.0, 0, 0.04));
        var imu = catalog.Instantiate("sensor_imu_9axis", "imu_1", "9-Eksen IMU", new(0.0, 0, 0.06));
        var gnss = catalog.Instantiate("sensor_gnss_rtk", "gnss_1", "RTK GNSS", new(0.0, 0, 0.24));

        // Design A: narrow symmetric thrusters at y = ±0.20 m (fits comfortably inside 0.72 m hull width)
        var tPortA = catalog.Instantiate("thruster_underwater_30n", "thruster_port", "İskele İtici", new(-0.52, 0.20, -0.08));
        tPortA = tPortA with { Thruster = tPortA.Thruster! with { Channel = "pwm_port" }, BusAddress = "pwm_port" };
        var tStbdA = VehicleProjectWorkflow.CreateSymmetricMirror(tPortA, "thruster_stbd", "Sancak İtici", "pwm_stbd");
        tStbdA = tStbdA with { BusAddress = "pwm_stbd" };

        var designA = baseProj with
        {
            Description = "P14A USV Design A: twin 30N thrusters at narrow spacing y=±0.20 m.",
            Components = [hull, batt, compute, imu, gnss, tPortA, tStbdA]
        };

        // Design B: cloned from A, ONLY thruster Y spacing widened to ±0.34 m (still physically inside 0.72 m hull beam ±0.36 m)
        var designBBase = VehicleProjectWorkflow.DuplicateProject(designA, "P14A USV Tasarim B (Genis)");
        var designB = designBBase with
        {
            ProfileId = "p14a_usv_wide_b",
            VehicleId = "p14a-usv-wide-b",
            Description = "P14A USV Design B: identical mass/sensors, twin 30N thrusters widened to y=±0.34 m.",
            Components = designA.Components.Select(c =>
                c.Id == "thruster_port" ? c with { PositionM = new(-0.52, 0.34, -0.08) }
                : c.Id == "thruster_stbd" ? c with { PositionM = new(-0.52, -0.34, -0.08) }
                : c).ToArray()
        };

        // Invalid Draft C: missing thrusters + negative hull mass (must be rejected before export)
        var invalidC = VehicleProjectWorkflow.CreateBlankProject("P14A Gecersiz Taslak C", VehicleFamily.SurfaceVessel, 1.30, 0.72, 0.34, customProfileId: "p14a_usv_invalid_c") with
        {
            Components = [hull with { MassKg = new TrackedScalar(-3.5, "kg", ValueProvenance.UserInput) }, batt, imu]
        };

        return (designA, designB, invalidC);
    }

    [Fact]
    public async Task DesignA_vs_DesignB_RealRuntimeValidation_OfflineSil_AndOfflineHtmlCsvJsonArtifacts()
    {
        var (designA, designB, invalidC) = BuildAbAndInvalidC();

        // 1. Export A and B into isolated user folder; verify Invalid Draft C fails without harming A
        string userProfiles = Path.Combine(_tempRoot, "UserProfiles");
        string dirA = Path.Combine(userProfiles, designA.ProfileId);
        string dirB = Path.Combine(userProfiles, designB.ProfileId);
        VehicleProjectWorkflow.ExportToPackage(designA, dirA);
        VehicleProjectWorkflow.ExportToPackage(designB, dirB);

        string draftCPath = Path.Combine(_tempRoot, "Draft_C_Invalid.vehproj.json");
        VehicleProjectWorkflow.SaveDraft(invalidC, draftCPath);
        Assert.True(File.Exists(draftCPath));
        Assert.Throws<InvalidDataException>(() => VehicleProjectWorkflow.ExportToPackage(invalidC, dirA));

        // 2. Analytical verification (independent of Runtime)
        var analytical = DesignComparisonEngine.CompareAnalytical(designA, designB);
        Assert.Equal(analytical.AnalyticalA.MassAndInertia.TotalMassKg, analytical.AnalyticalB.MassAndInertia.TotalMassKg, 12);
        Assert.Equal(analytical.AnalyticalA.MassAndInertia.CenterOfMassM.Y, analytical.AnalyticalB.MassAndInertia.CenterOfMassM.Y, 12);

        // Moving two 0.45 kg thrusters from y=±0.20 to y=±0.34 increases Izz by exact 2 * 0.45 * (0.34^2 - 0.20^2) = 0.06804 kg*m^2!
        double expectedDeltaIzz = 2.0 * 0.45 * (0.34 * 0.34 - 0.20 * 0.20);
        double actualDeltaIzz = analytical.AnalyticalB.MassAndInertia.RuntimeDiagonalInertiaKgM2.Z - analytical.AnalyticalA.MassAndInertia.RuntimeDiagonalInertiaKgM2.Z;
        Assert.Equal(expectedDeltaIzz, actualDeltaIzz, 5);

        // Yaw torque max: each thruster can push +30 N forward and -18 N reverse -> max positive yaw = 30*y + 18*y = 48*y
        // A: 48 * 0.20 = 9.6 N*m; B: 48 * 0.34 = 16.32 N*m -> delta = +6.72 N*m!
        Assert.Equal(9.60, analytical.AnalyticalA.Actuation.MaxPositiveYawNm, 6);
        Assert.Equal(16.32, analytical.AnalyticalB.Actuation.MaxPositiveYawNm, 6);
        Assert.True(analytical.AnalyticalB.Actuation.MaxPositiveYawNm > analytical.AnalyticalA.Actuation.MaxPositiveYawNm);

        // 3. Real Runtime Validation + Real Isolated Offline SIL Comparison (--sil-route, Mode=Sim, Mock motors, PhysicalOutput=0)
        string? runtimeDll = FindRuntimeDll();
        Assert.True(runtimeDll is not null, "Expected built Hydronom.Runtime.dll for P14A real offline SIL verification.");

        var fullReport = await DesignComparisonEngine.CompareWithOfflineSilAsync(designA, dirA, designB, dirB, runtimeDll!, seed: 1337);
        Assert.NotNull(fullReport.RuntimeValidationA);
        Assert.NotNull(fullReport.RuntimeValidationB);
        Assert.True(fullReport.RuntimeValidationA!.Valid, string.Join("; ", fullReport.RuntimeValidationA.Errors));
        Assert.True(fullReport.RuntimeValidationB!.Valid, string.Join("; ", fullReport.RuntimeValidationB.Errors));

        Assert.Equal(3, fullReport.SilScenarios.Count);
        Assert.All(fullReport.SilScenarios, sc =>
        {
            Assert.True(sc.DesignA.Samples > 10, $"Scenario {sc.ScenarioId} A had too few samples.");
            Assert.True(sc.DesignB.Samples > 10, $"Scenario {sc.ScenarioId} B had too few samples.");
            Assert.Contains("PhysicalOutput=0", sc.DesignA.RuntimeStartupEvidence);
            Assert.Contains("PhysicalOutput=0", sc.DesignB.RuntimeStartupEvidence);
        });

        // Prove Design A & Design B actually produced measurable dynamic differences in the real Runtime SIL!
        Assert.Contains(fullReport.SilScenarios, sc => sc.MeasurableDifferenceObserved);

        // 4. Write offline HTML + CSV + JSON artifacts and verify zero external CDN dependencies
        string reportDir = Path.Combine(_tempRoot, "Report");
        DesignComparisonEngine.WriteComparisonArtifacts(fullReport, reportDir);
        string html = File.ReadAllText(Path.Combine(reportDir, "comparison_report.html"));
        string csv = File.ReadAllText(Path.Combine(reportDir, "comparison_metrics.csv"));
        string json = File.ReadAllText(Path.Combine(reportDir, "comparison_report.json"));

        Assert.DoesNotContain("http://", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Analitik Hesap", html);
        Assert.Contains("SIL Gözlemi", html);
        Assert.Contains("Calculated", csv);
        Assert.Contains("Observed_SIL", csv);
        Assert.Contains("p14a_usv_narrow_a", json);
        Assert.Contains("p14a_usv_wide_b", json);

        // 5. Optional local delivery pack export when HYDRONOM_P14A_DELIVERY_DIR is set
        if (Environment.GetEnvironmentVariable("HYDRONOM_P14A_DELIVERY_DIR") is { Length: > 0 } deliveryDir)
        {
            Directory.CreateDirectory(deliveryDir);
            VehicleProjectWorkflow.ExportToPackage(designA, Path.Combine(deliveryDir, "Design_A_Narrow", designA.ProfileId));
            VehicleProjectWorkflow.ExportToPackage(designB, Path.Combine(deliveryDir, "Design_B_Wide", designB.ProfileId));
            VehicleProjectWorkflow.SaveDraft(invalidC, Path.Combine(deliveryDir, "Draft_C_Invalid.vehproj.json"));
            DesignComparisonEngine.WriteComparisonArtifacts(fullReport, deliveryDir);
        }
    }
}
