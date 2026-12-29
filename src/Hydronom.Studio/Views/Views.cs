using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Visualization;
using Hydronom.Studio.Controls;

namespace Hydronom.Studio.Views;

public sealed class SpeedText : IValueConverter
{
    public static SpeedText Instance { get; } = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double s ? s <= 0 ? Localizer.Instance["sim.speedMax"] : s.ToString("0.##", CultureInfo.InvariantCulture) + "×" : "";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Text to value for number fields. Avalonia calls Convert for text and ConvertBack for the value.</summary>
public sealed class NumberText : IValueConverter
{
    public static NumberText Instance { get; } = new();
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is string s ? DecimalText.Parse(s) : null;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is decimal d ? DecimalText.Write(d) : "";
}

/// <summary>Gives a number field the converter that also reads other units, such as "35 cm" in a field in metres.</summary>
public sealed class UnitConverter : IValueConverter
{
    public static UnitConverter Instance { get; } = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => new UnitNumberText(value as string ?? "");
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();

    private sealed class UnitNumberText(string unit) : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is string s ? UnitText.Parse(s, unit) : null;
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is decimal d ? d.ToString("0.######", CultureInfo.InvariantCulture) : "";
    }
}

/// <summary>Shows a mark only when the flag is set, without moving its neighbours.</summary>
public sealed class FlagOpacity : IValueConverter
{
    public static FlagOpacity Instance { get; } = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? 1.0 : 0.0;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class FileNameText : IValueConverter
{
    public static FileNameText Instance { get; } = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (Path.GetFileName(value as string) ?? "").Replace(StudioProject.FileExtension, "");
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Chooses the camera of one viewport.</summary>
public sealed class CameraBox : ComboBox
{
    private StudioAppViewModel? _studio;
    private ISceneSource? _source;
    private bool _syncing;
    protected override Type StyleKeyOverride => typeof(ComboBox);

    /// <summary>The operator chose a camera here.</summary>
    public event Action? Changed;

    public void Attach(StudioAppViewModel studio, ISceneSource source)
    {
        if (_studio is null)
        {
            studio.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(StudioAppViewModel.SelectedVehicle)) Sync(); };
            Localizer.Instance.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Localizer.Language)) Sync(); };
        }
        (_studio, _source) = (studio, source);
        Sync();
    }

    public void Sync()
    {
        if (_studio is not { } studio || _source is not { } source) return;
        _syncing = true;
        ItemsSource = studio.Cameras.Select(k => Localizer.Instance[$"camera.{k}"]).ToArray();
        SelectedIndex = studio.Cameras.ToList().IndexOf(source.Camera.Kind);
        _syncing = false;
    }

    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != SelectedIndexProperty || _syncing || SelectedIndex < 0 || _studio is not { } studio || _source is not { } source) return;
        studio.SelectCamera(studio.Cameras[SelectedIndex], source.Camera);
        Changed?.Invoke();
    }
}

public sealed partial class TimelineView : UserControl
{
    public TimelineView() => InitializeComponent();
}

public sealed partial class TwinWorkspaceView : UserControl
{
    public TwinWorkspaceView()
    {
        InitializeComponent();
        Viewport.CameraChanged += CameraBox.Sync;
    }

    public SceneViewport Scene => Viewport;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not StudioAppViewModel studio) return;
        Viewport.Source = studio.Twin;
        CameraBox.Attach(studio, studio.Twin);
    }
}

public sealed partial class ProjectTreeView : UserControl
{
    public ProjectTreeView() => InitializeComponent();
    private void NodeSelected(object? sender, SelectionChangedEventArgs e) => (DataContext as StudioAppViewModel)?.SelectNode(Nodes.SelectedItem as StudioTreeNode);
    private void NodeOpened(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (DataContext is StudioAppViewModel vm && Nodes.SelectedItem is StudioTreeNode { Payload: RecordingRow }) vm.OpenRecordingCommand.Execute();
    }
}

public sealed partial class InspectorView : UserControl
{
    public InspectorView() => InitializeComponent();
}

public sealed partial class StartView : UserControl
{
    public StartView() => InitializeComponent();
    private StudioAppViewModel? Studio => DataContext as StudioAppViewModel;
    private void OpenSample(object? sender, RoutedEventArgs e) => Studio?.OpenSample();
    private void OpenFile(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OpenProject(sender, e);
    private void OpenSampleFile(object? sender, RoutedEventArgs e) { if (sender is Button { DataContext: string file }) Studio?.OpenSampleFile(file); }
    private void OpenRecent(object? sender, RoutedEventArgs e) { if (sender is Button { DataContext: string file }) Studio?.OpenProjectFile(file); }
    private async void OpenFleet(object? sender, RoutedEventArgs e) { if (TopLevel.GetTopLevel(this) is MainWindow window) await window.BeginAsync(new(BlueHorizon: true)); }
    private void OpenVehicle(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: VehicleProfileSummary v }) Studio?.OpenVehicle(v);
    }
}

public sealed partial class ExperimentsView : UserControl
{
    public ExperimentsView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => { if (TopLevel.GetTopLevel(this) is MainWindow { DataContext: StudioAppViewModel studio }) Comparison.Attach(studio); };
    }

    private async void OpenReport(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window) await window.OpenLabReport();
    }
    private void OpenCampaign(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OpenCampaign(sender, e);
}

public sealed partial class VehicleDesignerView : UserControl
{
    private static readonly FilePickerFileType PackageType = new("Hydronom vehicle") { Patterns = ["*" + VehiclePackageDocument.BundleExtension, "manifest.json"] };

    public VehicleDesignerView() => InitializeComponent();
    private StudioAppViewModel? Studio => DataContext as StudioAppViewModel;
    public SceneViewport Scene => Viewport;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Viewport.Source = Studio?.Designer;
    }

    private async void Import(object? sender, RoutedEventArgs e) => await Pick(PackageType, (studio, file) => studio.Designer.Import(file));
    private async void ImportMesh(object? sender, RoutedEventArgs e) =>
        await Pick(new FilePickerFileType("glTF 2.0") { Patterns = ["*.glb", "*.gltf"] }, (studio, file) => studio.Designer.ImportMesh(file));

    private async Task Pick(FilePickerFileType type, Action<StudioAppViewModel, string> use)
    {
        if (Studio is not { } studio || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [type], AllowMultiple = false });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } file) studio.Guard(() => use(studio, file));
    }

    private async void Export(object? sender, RoutedEventArgs e)
    {
        if (Studio is not { Designer.Package: { } package } studio || TopLevel.GetTopLevel(this) is not { } top) return;
        var target = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = package.ProfileId + VehiclePackageDocument.BundleExtension, FileTypeChoices = [PackageType]
        });
        if (target?.TryGetLocalPath() is { } file) studio.Guard(() => studio.Designer.Export(file));
    }
}
