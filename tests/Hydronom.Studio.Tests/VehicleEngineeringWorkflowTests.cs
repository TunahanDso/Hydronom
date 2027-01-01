using System.Security.Cryptography;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.VehicleEngineering;
using Hydronom.Studio.Client.ViewModels;
using Xunit;

namespace Hydronom.Studio.Tests;

/// <summary>
/// Verifies blank vehicle creation (no leaked parts/coefficients), catalog snapshot isolation,
/// TR/EN localization and Turkish comma decimals, lock/mirror/canvas-drag sync, draft vs valid package separation,
/// stale validation invalidation, and shipped package immutability.
/// </summary>
public sealed class VehicleEngineeringWorkflowTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"hydronom-p14a-wf-{Guid.NewGuid():N}");

    public VehicleEngineeringWorkflowTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true);
    }

    [Fact]
    public void BlankVehicle_StartsTrulyEmpty_WithVisibleAssumptions_AndNotValidatedBadgeInTrAndEn()
    {
        var ws = new VehicleEngineeringWorkspaceViewModel(_tempRoot, _ => false, a => a(), _ => { });
        ws.NewBlankName = "Boş Teknem";
        ws.NewBlankFamily = VehicleFamily.SurfaceVessel;
        ws.NewBlankLengthText = "1,30"; // Turkish comma decimal!
        ws.NewBlankWidthText = "0,72";
        ws.NewBlankHeightText = "0,34";
        ws.CreateBlankCommand.Execute();

        Assert.Equal("bos_teknem", ws.Project.ProfileId);
        Assert.Equal(1.30, ws.Project.LengthM, 6);
        Assert.Equal(0.72, ws.Project.WidthM, 6);
        Assert.Equal(0.34, ws.Project.HeightM, 6);
        Assert.Empty(ws.Project.Components);
        Assert.NotEmpty(ws.Project.Assumptions);
        Assert.Equal(ValidationState.NotValidated, ws.Project.RuntimeValidationState);
        Assert.Equal(Localizer.Instance["eng.validation.notValidated"], ws.ValidationBadgeText);
        Assert.False(ws.CanLaunchSil);
        Assert.False(ws.ExportPackageCommand.CanExecute());

        // Verify TR and EN resource parity (without mutating global Localizer.Instance concurrently across xUnit classes)
        var tr = Localizer.ReadResource("tr");
        var en = Localizer.ReadResource("en");
        Assert.Equal("DOĞRULANMADI", tr["eng.validation.notValidated"]);
        Assert.Equal("NOT VALIDATED", en["eng.validation.notValidated"]);
        var engKeysTr = tr.Keys.Where(k => k.StartsWith("eng.", StringComparison.Ordinal)).OrderBy(k => k).ToArray();
        var engKeysEn = en.Keys.Where(k => k.StartsWith("eng.", StringComparison.Ordinal)).OrderBy(k => k).ToArray();
        Assert.Equal(engKeysEn, engKeysTr);
        Assert.True(engKeysTr.Length >= 40);
    }

    [Fact]
    public void CatalogEdit_NeverSilentlyModifiesExistingProjectSnapshot()
    {
        var ws = new VehicleEngineeringWorkspaceViewModel(_tempRoot, _ => false, a => a(), _ => { });
        ws.CreateBlankCommand.Execute();
        ws.AddComponentFromCatalog("thruster_underwater_30n", "Port Motor", new(-0.5, 0.25, -0.08));
        double originalMass = ws.Project.Components[0].MassKg.Value;
        double originalThrust = ws.Project.Components[0].Thruster!.MaxForwardThrustN;

        // Mutate catalog entry to a totally different version/mass/thrust
        ws.Catalog.RegisterOrReplace(new CatalogComponentEntry(
            "thruster_underwater_30n", "2.0.0-updated", ComponentCategory.Thruster,
            "Yeni", "New", "", "", ValueProvenance.SampleAssumption,
            (id, name) => ws.Project.Components[0] with
            {
                Id = id, Name = name, CatalogSnapshotVersion = "2.0.0-updated",
                MassKg = new TrackedScalar(9.9, "kg", ValueProvenance.SampleAssumption),
                Thruster = ws.Project.Components[0].Thruster! with { MaxForwardThrustN = 99.0 }
            }));

        // Existing component in project MUST keep its snapshot values untouched
        Assert.Equal(originalMass, ws.Project.Components[0].MassKg.Value, 9);
        Assert.Equal(originalThrust, ws.Project.Components[0].Thruster!.MaxForwardThrustN, 9);
        Assert.Equal("1.0.0-sample", ws.Project.Components[0].CatalogSnapshotVersion);
    }

    [Fact]
    public async Task EndToEndDraft_BuildEquipEditMirrorLockCanvasUndo_SaveDraft_ExportPackage_AndStaleValidationGuard()
    {
        VehiclePackageDocument? exportedDoc = null;
        var ws = new VehicleEngineeringWorkspaceViewModel(
            _tempRoot,
            _ => false,
            a => a(),
            doc => exportedDoc = doc,
            (id, _, _) => Task.FromResult(new SilProfileReportV2(2, id, true, [], [], [])));

        ws.NewBlankName = "Irmak USV 01";
        ws.NewBlankLengthText = "1,30";
        ws.NewBlankWidthText = "0,72";
        ws.NewBlankHeightText = "0,34";
        ws.CreateBlankCommand.Execute();

        // Equip boat from catalog: hull, battery, port thruster -> symmetric mirror, IMU, GNSS
        ws.AddComponentFromCatalog("hull_usv_twin_catamaran_130");
        ws.AddComponentFromCatalog("battery_4s_lipo_240wh");
        ws.AddComponentFromCatalog("thruster_underwater_30n", "İskele İtici", new(-0.52, 0.24, -0.08));
        ws.MirrorComponentCommand.Execute(); // Creates symmetric starboard thruster at y = -0.24
        ws.AddComponentFromCatalog("sensor_imu_9axis");
        ws.AddComponentFromCatalog("sensor_gnss_rtk");

        Assert.Equal(6, ws.Project.Components.Count);
        var thrusters = ws.Project.Components.Where(c => c.Category == ComponentCategory.Thruster).ToArray();
        Assert.Equal(2, thrusters.Length);
        Assert.Equal(0.24, thrusters[0].PositionM.Y, 6);
        Assert.Equal(-0.24, thrusters[1].PositionM.Y, 6);

        // Turkish comma & English dot decimal editing + Canvas drag sync
        ws.SelectComponentById(thrusters[0].Id);
        ws.CompPosYText = "0,28";
        Assert.Equal(0.28, ws.SelectedComponent!.PositionM.Y, 6);
        ws.CompPosYText = "0.24";
        Assert.Equal(0.24, ws.SelectedComponent!.PositionM.Y, 6);

        // Canvas drag moves unlocked part and updates numeric text
        ws.MoveComponentFromCanvas(thrusters[0].Id, -0.50, 0.30, -0.08);
        Assert.Equal(-0.50, ws.SelectedComponent!.PositionM.X, 6);
        Assert.Equal("0.3", ws.CompPosYText);

        // Undo reverts canvas drag cleanly
        ws.UndoCommand.Execute();
        Assert.Equal(0.24, ws.Project.Components.First(c => c.Id == thrusters[0].Id).PositionM.Y, 6);

        // Locking prevents canvas move and deletion
        ws.SelectComponentById(thrusters[0].Id);
        ws.ToggleLockComponentCommand.Execute();
        Assert.True(ws.SelectedComponent!.IsLocked);
        Assert.False(ws.RemoveComponentCommand.CanExecute());
        ws.MoveComponentFromCanvas(thrusters[0].Id, 0.99, 0.99, 0.99);
        Assert.Equal(0.24, ws.SelectedComponent!.PositionM.Y, 6);
        ws.ToggleLockComponentCommand.Execute();

        // Save draft & reopen cleanly
        string draftFile = Path.Combine(_tempRoot, "irmak_usv.vehproj.json");
        ws.SaveDraft(draftFile);
        Assert.True(File.Exists(draftFile));
        ws.OpenDraft(draftFile);
        Assert.Equal(6, ws.Project.Components.Count);

        // Export to standard Hydronom package + validate with Runtime mock
        var pkg = ws.ExportCurrentToPackage();
        Assert.NotNull(exportedDoc);
        Assert.Equal("irmak_usv_01", pkg.ProfileId);
        Assert.True(File.Exists(Path.Combine(pkg.Directory, VehicleEngineeringProject.ProjectFileName)));
        Assert.True(File.Exists(Path.Combine(pkg.Directory, "physical.json")));

        var verdict = await ws.ValidateWithRuntimeAsync();
        Assert.NotNull(verdict);
        Assert.True(verdict!.Valid);
        Assert.True(ws.CanLaunchSil);
        Assert.Equal(ValidationState.Valid, ws.Project.RuntimeValidationState);

        // Any subsequent edit MUST mark previous validation STALE and block SIL
        ws.SelectComponentById(thrusters[0].Id);
        ws.CompPosYText = "0,32";
        Assert.Equal(ValidationState.Stale, ws.Project.RuntimeValidationState);
        Assert.False(ws.CanLaunchSil);
    }

    [Fact]
    public void InvalidDraftC_RefusesExport_AndLeavesPreviouslyValidPackageUntouched()
    {
        // 1. Export a valid package first
        var validWs = new VehicleEngineeringWorkspaceViewModel(_tempRoot, _ => false, a => a(), _ => { });
        validWs.NewBlankName = "Gecerli Tekne";
        validWs.CreateBlankCommand.Execute();
        validWs.AddComponentFromCatalog("hull_usv_twin_catamaran_130");
        validWs.AddComponentFromCatalog("battery_4s_lipo_240wh");
        validWs.AddComponentFromCatalog("thruster_underwater_30n", "Port", new(-0.5, 0.22, -0.08));
        validWs.MirrorComponentCommand.Execute();
        validWs.AddComponentFromCatalog("sensor_imu_9axis");
        validWs.AddComponentFromCatalog("sensor_gnss_rtk");
        var validDoc = validWs.ExportCurrentToPackage();

        var beforeHashes = HashDirectory(validDoc.Directory);

        // 2. Construct invalid Draft C targeting the SAME directory (no thrusters + negative mass!)
        var invalidC = validWs.Project with
        {
            Components =
            [
                validWs.Project.Components[0] with { MassKg = new TrackedScalar(-4.0, "kg", ValueProvenance.UserInput) }
            ]
        };

        var ex = Assert.Throws<InvalidDataException>(() => VehicleProjectWorkflow.ExportToPackage(invalidC, validDoc.Directory));
        Assert.Contains("COMPONENT_INVALID_MASS", ex.Message);
        Assert.Contains("ACTUATION_NO_THRUSTERS", ex.Message);

        // Previous valid package on disk MUST remain byte-for-byte identical!
        Assert.Equal(beforeHashes, HashDirectory(validDoc.Directory));
    }

    [Fact]
    public void LoadingShippedMavera_UsesUnbrokenMassMode_AndNeverModifiesShippedPackageHashes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hydronom.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        string maveraDir = Path.Combine(dir!.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles", "hydronom_usv_mavera_2026");
        var beforeHashes = HashDirectory(maveraDir);

        var loaded = VehicleProjectWorkflow.LoadFromPackageDirectory(maveraDir);
        Assert.Equal("hydronom_usv_mavera_2026", loaded.ProfileId);
        Assert.Equal(MassBreakdownMode.ProfileDeclaredUnbroken, loaded.MassMode);
        var rep = EngineeringMath.Analyze(loaded, VehicleProjectWorkflow.ComputeDesignFingerprint(loaded));
        Assert.Equal(16.5, rep.MassAndInertia.TotalMassKg, 6);
        Assert.Contains(rep.Findings, f => f.Code == "MASS_PROFILE_UNBROKEN_NO_AUTOSUM");

        // Shipped Mavera files remain byte-for-byte unchanged
        Assert.Equal(beforeHashes, HashDirectory(maveraDir));
    }

    private static Dictionary<string, string> HashDirectory(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToDictionary(
                p => Path.GetRelativePath(dir, p),
                p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
}
