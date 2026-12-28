using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Hydronom.Studio.Client.Experiments;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Controls;

namespace Hydronom.Studio.Views;

public sealed partial class ComparisonView : UserControl
{
    private ComparisonViewModel? _model;
    public ComparisonView() => InitializeComponent();

    /// <summary>The comparison and the command that belongs to the open project.</summary>
    public void Attach(StudioAppViewModel studio)
    {
        if (_model != null) return;
        DataContext = _model = studio.Comparison;
        Series.Command = studio.RecordModesCommand;
        _model.Changed += Draw;
        Draw();
    }

    private void Draw()
    {
        var text = Localizer.Instance;
        PlotLine Line(ComparedEntry e, Func<ComparedSample, Point> at) => new(e.Slot, e.Label, e.Run.Samples.Select(at).ToArray());
        var m = _model!;
        PathPlot.Show(text["compare.path"], text["compare.pathAxis"], m.Runs.Select(e => Line(e, s => new(s.X, s.Y))).ToArray(),
            m.Runs.SelectMany(e => e.Run.Obstacles).DistinctBy(o => (o.X, o.Y, o.RadiusM)).Select(o => (new Point(o.X, o.Y), o.RadiusM)).ToArray());
        ValuePlot.Show(text["compare.quantity." + m.Quantity], text[$"compare.axis.{m.Axis}.unit"], m.Runs.Select(e => Line(e, s =>
            new(RunComparison.At(e.Run, s, m.Axis, m.AlignedEvent) ?? double.NaN, RunComparison.Read(s, m.Quantity) ?? double.NaN))).ToArray());
    }

    private async void OpenLab(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window) await window.OpenLabRuns();
    }
}
