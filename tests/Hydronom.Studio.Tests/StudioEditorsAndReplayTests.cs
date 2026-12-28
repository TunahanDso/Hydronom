using System.Text;
using Hydronom.Core.Vehicles;
using Hydronom.Studio.Client.Editors;
using Xunit;

namespace Hydronom.Studio.Tests;

/// <summary>
/// HYD-F08-02, HYD-F08-03, HYD-U02, HYD-F08-04, HYD-U03, and HYD-F08-05 Studio editor &amp; replay tests.
/// </summary>
public sealed class StudioEditorsAndReplayTests : IDisposable
{
    private readonly string _tempDir;

    public StudioEditorsAndReplayTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hydronom-studio-editors-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static string FindProfilesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
    }

    [Fact]
    public void F08_02_And_U02_ProfileEditor_BlocksInvalidSave_UndoRedoEquivalence_AndLosslessCoreReload()
    {
        // Copy Mavera profile into isolated temp directory.
        string srcProfile = Path.Combine(FindProfilesRoot(), "hydronom_usv_mavera_2026");
        string workProfile = Path.Combine(_tempDir, "mavera_edit");
        Directory.CreateDirectory(workProfile);
        foreach (string f in Directory.GetFiles(srcProfile, "*.json"))
        {
            File.Copy(f, Path.Combine(workProfile, Path.GetFileName(f)));
        }

        var editor = VehicleProfileWorkbenchEditor.LoadFromDirectory(workProfile);

        // Negative: Negative mass + zero direction vector MUST NOT be saved!
        editor.SetMassKg(-5.0);
        editor.SetThrusterDirection("port_thruster", 0.0, 0.0, 0.0);
        var failedSave = editor.SaveAtomically();
        Assert.False(failedSave.Saved);
        Assert.True(failedSave.Errors.Count >= 2);

        // Undo both invalid edits -> diff returns to empty!
        Assert.True(editor.Undo());
        Assert.True(editor.Undo());
        Assert.Empty(editor.ComputeDiffFromBaseline());

        // Valid edit -> Undo -> Redo -> Save -> Reload through authoritative Core VehicleProfileJsonLoader + Validator!
        editor.SetMassKg(29.5);
        editor.SetCenterOfMassM(0.02, 0.0, -0.05);
        Assert.True(editor.Undo());
        Assert.True(editor.Redo());

        var diff = editor.ComputeDiffFromBaseline();
        Assert.NotEmpty(diff);

        var saveResult = editor.SaveAtomically();
        Assert.True(saveResult.Saved, saveResult.Message);

        var reloaded = new VehicleProfileJsonLoader().LoadProfile(workProfile);
        var coreValidation = VehicleProfileValidator.Validate(reloaded);
        Assert.True(coreValidation.IsValid, string.Join(" | ", coreValidation.Errors));
        Assert.Equal(29.5, reloaded.Physical.Mass.MassKg, precision: 6);
    }

    [Fact]
    public void F08_03_And_U02_CadImporter_ScalesMillimeters_PreventsDoubleAxisConversion_RejectsCorruptAndOversized()
    {
        // 1. Valid OBJ in millimeters (1000 mm x 500 mm x 200 mm) with FRD -> FLU conversion.
        string objPath = Path.Combine(_tempDir, "hull.obj");
        File.WriteAllText(objPath, "v 0 0 0\nv 1000 500 200\nf 1 2 1\n", Encoding.UTF8);

        var imp1 = CadAssetImporter.ImportMesh(objPath, CadImportUnit.Millimeters, "FRD", "FLU", alreadyAxisConverted: false);
        Assert.True(imp1.Succeeded, imp1.Error);
        Assert.Equal(1.0, imp1.Entry!.BoundsMaxX, precision: 6);
        Assert.Equal(-0.5, imp1.Entry.BoundsMinY, precision: 6); // FRD -> FLU negated Y once
        Assert.True(imp1.Entry.AxisConversionApplied);

        // Re-importing with alreadyAxisConverted=true MUST NOT invert axes a second time!
        var impNoDouble = CadAssetImporter.ImportMesh(objPath, CadImportUnit.Millimeters, "FRD", "FLU", alreadyAxisConverted: true);
        Assert.True(impNoDouble.Succeeded);
        Assert.Equal(0.5, impNoDouble.Entry!.BoundsMaxY, precision: 6);

        // 2. Negative: Corrupt GLB rejected cleanly.
        string badGlb = Path.Combine(_tempDir, "corrupt.glb");
        File.WriteAllBytes(badGlb, Encoding.ASCII.GetBytes("NOT_A_GLB_HEADER"));
        var badRes = CadAssetImporter.ImportMesh(badGlb);
        Assert.False(badRes.Succeeded);

        // 3. Negative: Oversized file rejected before allocation.
        var tooLarge = CadAssetImporter.ImportMesh(objPath, maxFileSizeBytes: 5);
        Assert.False(tooLarge.Succeeded);
    }

    [Fact]
    public void F08_04_And_U03_MissionPreviewCompiler_RejectsGlobalTargetWithoutGnss_AndIsCliStudioIdentical()
    {
        var draft = new ScenarioMissionDraft(
            ScenarioId: "derun-subsea-01",
            Name: "Submerged Pipe Survey",
            AutonomyAlgorithmProfile: "ekf_3d_mpc",
            GeofenceRadiusM: 200.0,
            Waypoints: new[]
            {
                new ScenarioWaypointDraft("wp-1", MissionWaypointKind.GlobalGnssWaypoint, 20.0, 0.0, -5.0),
                new ScenarioWaypointDraft("wp-2", MissionWaypointKind.DepthHold, 40.0, 10.0, -5.0)
            },
            Obstacles: new[] { new ScenarioObstacleDraft("obs-1", 30.0, 5.0, 2.0) });

        // Negative: Submerged Derun without global GNSS rejects GlobalGnssWaypoint and pinpoints profile field!
        var derunNoGnss = new VehicleMissionCapabilitiesSummary("hydronom_uuv_main_2026", HasGlobalPositionSensor: false, HasDepthSensor: true, HasVerticalAuthority: true, HasWindSailOnly: false);
        var rejected = MissionScenarioPreviewCompiler.CompilePreview(draft, derunNoGnss);
        Assert.False(rejected.IsValid);
        Assert.False(rejected.EmitsLiveCommand);
        Assert.Contains(rejected.Diagnostics, d => d.StepId == "wp-1" && d.ProfileFieldPath.Contains("Gps"));

        // Positive: JSON round-trip between Studio & CLI produces bitwise-identical canonical summary digest!
        string json = MissionScenarioPreviewCompiler.SerializeDraft(draft);
        var cliDraft = MissionScenarioPreviewCompiler.DeserializeDraft(json);
        var uuvWithUsbl = derunNoGnss with { HasGlobalPositionSensor = true };

        var studioPreview = MissionScenarioPreviewCompiler.CompilePreview(draft, uuvWithUsbl);
        var cliPreview = MissionScenarioPreviewCompiler.CompilePreview(cliDraft, uuvWithUsbl);
        Assert.True(studioPreview.IsValid);
        Assert.False(studioPreview.EmitsLiveCommand);
        Assert.Equal(studioPreview.CanonicalSummaryDigestSha256, cliPreview.CanonicalSummaryDigestSha256);
    }

    [Fact]
    public void F08_05_TelemetryRingBuffer_Handles100kPointsBounded_SynchronizedUtcReplay_AndExports()
    {
        var controller = new StudioReplayTimelineController(ringBufferCapacity: 2048);
        var startUtc = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);

        // Ingest 100,000 samples -> ring buffer stays strictly bounded at 2,048!
        for (int i = 0; i < 100_000; i++)
        {
            controller.Ingest(new TelemetryReplaySample(
                Sequence: i + 1,
                TimestampUtc: startUtc.AddMilliseconds(i * 100),
                PosX: i * 0.1, PosY: 0.0, PosZ: 0.0,
                SpeedMps: 1.0,
                SimulatedPosX: i * 0.1 - 0.05, SimulatedPosY: 0.0, SimulatedPosZ: 0.0,
                ActuatorForceN: 20.0));
        }

        Assert.Equal(100_000, controller.TotalIngestedCount);
        Assert.Equal(2048, controller.BufferedCount);

        // Scrub by UTC synchronizes panel cursor accurately.
        var targetUtc = startUtc.AddMilliseconds(99_500 * 100);
        var view = controller.ScrubToUtc(targetUtc);
        Assert.Equal(targetUtc, view.CursorUtc);
        Assert.Equal(0.05, view.TwinPositionErrorM, precision: 6);

        var stepped = controller.StepForward();
        Assert.Equal(targetUtc.AddMilliseconds(100), stepped.CursorUtc);

        // Exports produce valid CSV, JSON, and Markdown.
        Assert.Contains("twin_error_m", controller.ExportCsv());
        Assert.StartsWith("[", controller.ExportJson().Trim());
        Assert.Contains("Total samples ingested: 100000", controller.ExportMarkdownSummary("Mavera Run 1"));
    }
}
