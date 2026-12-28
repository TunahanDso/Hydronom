using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Controls;

namespace Hydronom.Studio.Views;

public sealed partial class DataPanelView : UserControl
{
    private StudioAppViewModel? _studio;

    public DataPanelView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (ReferenceEquals(DataContext, _studio) || DataContext is not StudioAppViewModel studio) return;
            _studio = studio;
            studio.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(StudioAppViewModel.Charts)) BuildCharts(); };
            studio.Ticked += Refresh;
            studio.Console.CollectionChanged += (_, _) => { if (studio.Console.Count > 0) Log.ScrollIntoView(studio.Console.Count - 1); };
            BuildCharts();
        };
    }

    private void BuildCharts()
    {
        Charts.Children.Clear();
        foreach (var model in _studio!.Charts)
        {
            var chart = new TelemetryChart { Model = model, MinWidth = 248, Margin = new Thickness(0, 0, 4, 0) };
            chart.Seek += seconds => _studio.TimelineSeconds = seconds;
            Charts.Children.Add(chart);
        }
        Refresh();
    }

    private void Refresh()
    {
        bool any = _studio?.Run is { Count: > 1 };
        Charts.IsVisible = any;
        ChartsEmpty.IsVisible = !any;
        if (!Charts.IsEffectivelyVisible) return;
        foreach (var chart in Charts.Children.OfType<TelemetryChart>()) chart.Show(_studio!.Run, _studio.Head.Seconds);
    }

    private void OpenRecording(object? sender, TappedEventArgs e) => _studio?.OpenRecordingCommand.Execute();
}
