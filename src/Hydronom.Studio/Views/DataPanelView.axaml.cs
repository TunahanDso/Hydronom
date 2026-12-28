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
            studio.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(StudioAppViewModel.Charts)) BuildList();
                if (e.PropertyName == nameof(StudioAppViewModel.VisibleCharts)) BuildCharts();
            };
            studio.Ticked += Refresh;
            studio.ChartRequested += key => Avalonia.Threading.Dispatcher.UIThread.Post(() => Charts.Children.OfType<TelemetryChart>().FirstOrDefault(c => c.Model?.TitleKey == key)?.BringIntoView(), Avalonia.Threading.DispatcherPriority.Background);
            studio.Console.CollectionChanged += (_, _) => { if (studio.Console.Count > 0) Log.ScrollIntoView(studio.Console.Count - 1); };
            studio.ChartWindow.Changed += () => AllTime.IsEnabled = studio.ChartWindow.To != null;
            AllTime.IsEnabled = false;
            BuildList();
            BuildCharts();
        };
    }

    private void BuildList()
    {
        ChartList.Children.Clear();
        foreach (var model in _studio!.Charts.Where(c => c.Group == 0))
        {
            var box = new CheckBox { Content = model.Title, IsChecked = _studio.Preferences.Charts.Contains(model.TitleKey) };
            box.IsCheckedChanged += (_, _) => _studio.ShowChart(model.TitleKey, box.IsChecked == true);
            ChartList.Children.Add(box);
        }
    }

    private void ShowAllTime(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => _studio?.ChartWindow.Reset();

    private void BuildCharts()
    {
        Charts.Children.Clear();
        foreach (var model in _studio!.VisibleCharts)
        {
            var chart = new TelemetryChart { Model = model, Window = _studio.ChartWindow, MinWidth = 262, Margin = new Thickness(0, 0, 4, 0) };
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

    private async void ChooseEncoder(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window && await window.PickFile(new Avalonia.Platform.Storage.FilePickerFileType("FFmpeg") { Patterns = ["ffmpeg", "ffmpeg.exe"] }) is { } file)
            _studio!.Video.EncoderPath = file;
    }

    /// <summary>Opens the folder of the last finished export.</summary>
    private void ShowVideoFile(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_studio is { } studio) studio.Guard(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.GetDirectoryName(studio.Video.File)!) { UseShellExecute = true })?.Dispose());
    }

    private void ShowInspectChart(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is InspectCard card) _studio?.Engineering.ShowChart(card);
    }

    private void OpenRecording(object? sender, TappedEventArgs e) => _studio?.OpenRecordingCommand.Execute();
}
