using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.ViewModels;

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

public sealed class FileNameText : IValueConverter
{
    public static FileNameText Instance { get; } = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Path.GetFileName(value as string) ?? "";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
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
    private void OpenRecent(object? sender, RoutedEventArgs e) { if (sender is Button { DataContext: string file }) Studio?.OpenProjectFile(file); }
    private void OpenVehicle(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: VehicleProfileSummary v }) Studio?.OpenProject(StudioProject.StarterFor(v.ProfileId, v.DisplayName), null);
    }
}

public sealed partial class ExperimentsView : UserControl
{
    public ExperimentsView() => InitializeComponent();
    private void OpenCampaign(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OpenCampaign(sender, e);
}

public sealed partial class VehiclePackageView : UserControl
{
    public VehiclePackageView() => InitializeComponent();

    private void Edit(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not StudioAppViewModel vm || sender is not Button { Tag: string action }) return;
        vm.Guard(() => Changes.Text = vm.Gateway.EditVehicle(action, Package.Text ?? "", Mass.Text ?? "", Destination.Text ?? ""));
    }
}
