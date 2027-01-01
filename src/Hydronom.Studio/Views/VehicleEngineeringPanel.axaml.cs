using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Hydronom.Studio.Client.VehicleEngineering;
using Hydronom.Studio.Client.ViewModels;

namespace Hydronom.Studio.Views;

public sealed partial class VehicleEngineeringPanel : UserControl
{
    private static readonly FilePickerFileType DraftFileType = new("Hydronom Vehicle Draft") { Patterns = ["*" + VehicleEngineeringProject.DraftExtension, "*.json"] };

    public VehicleEngineeringPanel() => InitializeComponent();

    private VehicleEngineeringWorkspaceViewModel? Workspace => DataContext as VehicleEngineeringWorkspaceViewModel;

    private async void OnOpenDraft(object? sender, RoutedEventArgs e)
    {
        if (Workspace is not { } ws || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [DraftFileType], AllowMultiple = false });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } file) ws.OpenDraft(file);
    }

    private async void OnSaveDraft(object? sender, RoutedEventArgs e)
    {
        if (Workspace is not { } ws || TopLevel.GetTopLevel(this) is not { } top) return;
        var target = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = ws.Project.ProfileId + VehicleEngineeringProject.DraftExtension,
            FileTypeChoices = [DraftFileType]
        });
        if (target?.TryGetLocalPath() is { } file) ws.SaveDraft(file);
    }

    private async void OnValidateRuntime(object? sender, RoutedEventArgs e)
    {
        if (Workspace is { } ws) await ws.ValidateWithRuntimeAsync();
    }

    private async void OnExportComparisonReport(object? sender, RoutedEventArgs e)
    {
        if (Workspace is not { Comparison: { } report } || TopLevel.GetTopLevel(this) is not { } top) return;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } dir)
            DesignComparisonEngine.WriteComparisonArtifacts(report, dir);
    }
}
