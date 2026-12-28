using Hydronom.Contracts;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Workspace;
using Xunit;

namespace Hydronom.Studio.Tests;

/// <summary>
/// HYD-F08-01 &amp; HYD-U01: Studio MVVM ViewModel and crash-safe transactional workspace lifecycle tests.
/// </summary>
public sealed class StudioWorkspaceAndViewModelTests : IDisposable
{
    private readonly string _tempDir;

    public StudioWorkspaceAndViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hydronom-studio-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void F08_01_ViewModel_NeverFabricatesTelemetryWithoutGateway_AndClearsOnError()
    {
        var vm = new StudioShellViewModel();

        // Initially no Gateway observation: MUST NOT fabricate numeric values!
        Assert.False(vm.HasLiveObservation);
        Assert.Equal(StudioShellViewModel.MissingValueMarker, vm.RuntimeLink);
        Assert.Equal(StudioShellViewModel.MissingValueMarker, vm.MessagesReceived);
        Assert.Equal(StudioShellViewModel.MissingValueMarker, vm.ReportedVehicle);
        Assert.Equal(StudioShellViewModel.MissingValueMarker, vm.RuntimeSensorSummary);

        // Tab navigation across all 7 required Studio modules.
        foreach (StudioModuleTab tab in Enum.GetValues<StudioModuleTab>())
        {
            vm.SelectedTab = tab;
            Assert.Equal((int)tab, vm.SelectedTabIndex);
        }

        // Apply live Gateway observation -> populates exact contract values.
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 10, TimeSpan.Zero);
        var status = new RuntimeStatusV1
        {
            SchemaVersion = RuntimeStatusV1.Version,
            ObservedUtc = now,
            RuntimeConnected = true,
            ReceivedMessages = 42,
            LastIngressUtc = now.AddSeconds(-1),
            LastVehicleTelemetryUtc = now.AddSeconds(-1),
            ObservedVehicleId = "mavera-usv-2026",
            RuntimeSensorHealthy = true,
            LastRuntimeSensorObservationUtc = now.AddSeconds(-1)
        };

        vm.ApplyGatewayStatus(status);
        Assert.True(vm.HasLiveObservation);
        Assert.Contains("mavera-usv-2026", vm.ReportedVehicle);
        Assert.Contains("42", vm.MessagesReceived);

        // Disconnect / error -> clears all live observations immediately (no stale/fabricated carryover!).
        vm.ApplyGatewayError("Connection refused");
        Assert.False(vm.HasLiveObservation);
        Assert.Equal(StudioShellViewModel.MissingValueMarker, vm.RuntimeLink);
        Assert.Equal(StudioShellViewModel.MissingValueMarker, vm.MessagesReceived);
        Assert.Contains("Connection refused", vm.ConnectionStatus);
    }

    [Fact]
    public void U01_WorkspaceLifecycle_AtomicSave_CrashMidSaveRecovery_ReadOnly_LegacyUpgrade_AndConcurrentConflict()
    {
        var store = new StudioWorkspaceStore();
        var created = store.CreateNew(_tempDir, "Mavera Campaign");
        string wsPath = Path.Combine(_tempDir, StudioWorkspaceStore.DefaultFileName);

        Assert.Equal(1, created.Revision);
        Assert.True(File.Exists(wsPath));

        // 1. Crash mid-save simulation: abort right before atomic commit -> prior valid revision remains intact!
        Assert.Throws<IOException>(() =>
            store.SaveTransactional(
                wsPath,
                created with { Name = "Interrupted Save" },
                expectedDiskRevision: 1,
                isReadOnlySession: false,
                beforeCommitHookForTesting: _ => throw new IOException("Simulated process termination mid-save")));

        var afterInterrupted = store.Open(wsPath);
        Assert.Equal(WorkspaceOpenStatus.Opened, afterInterrupted.Status);
        Assert.Equal("Mavera Campaign", afterInterrupted.Document!.Name);
        Assert.Equal(1, afterInterrupted.Document.Revision);

        // 2. Clean save -> creates .bak of rev 1 and commits rev 2; then corrupt primary file -> recovers from .bak!
        var saved2 = store.SaveTransactional(wsPath, created with { Name = "Mavera Rev2" }, expectedDiskRevision: 1, isReadOnlySession: false);
        Assert.Equal(WorkspaceSaveStatus.Saved, saved2.Status);
        Assert.Equal(2, saved2.SavedDocument!.Revision);

        // 3. Concurrent second editor holding stale revision 1 MUST NOT overwrite Editor 1's revision 2!
        var secondEditorSave = store.SaveTransactional(wsPath, created with { Name = "Second Editor Clobber" }, expectedDiskRevision: 1, isReadOnlySession: false);
        Assert.Equal(WorkspaceSaveStatus.ConflictExternalModification, secondEditorSave.Status);
        Assert.Equal("Mavera Rev2", store.Open(wsPath).Document!.Name);

        // 4. Read-only open rejects save attempts.
        var roOpen = store.Open(wsPath, readOnly: true);
        Assert.Equal(WorkspaceOpenStatus.OpenedReadOnly, roOpen.Status);
        var roSave = store.SaveTransactional(wsPath, roOpen.Document! with { Name = "Illegal Write" }, roOpen.Document.Revision, isReadOnlySession: true);
        Assert.Equal(WorkspaceSaveStatus.RejectedReadOnly, roSave.Status);

        // 5. Corrupt primary file recovers cleanly from valid .bak backup.
        File.WriteAllText(wsPath, "{ truncated-corrupt-json");
        var recovered = store.Open(wsPath);
        Assert.Equal(WorkspaceOpenStatus.RecoveredFromBackup, recovered.Status);
        Assert.NotNull(recovered.Document);

        // 6. Legacy v0 manifest upgrades cleanly to v1.
        string legacyPath = Path.Combine(_tempDir, "legacy.workspace.json");
        File.WriteAllText(legacyPath, "{\"name\":\"Legacy Project\",\"activeProfileId\":\"hydronom_uuv_main_2026\"}");
        var upgraded = store.Open(legacyPath);
        Assert.Equal(WorkspaceOpenStatus.UpgradedFromLegacy, upgraded.Status);
        Assert.Equal(StudioWorkspaceDocument.CurrentSchemaVersion, upgraded.Document!.SchemaVersion);
        Assert.Equal("hydronom_uuv_main_2026", upgraded.Document.ActiveProfileId);
    }
}
