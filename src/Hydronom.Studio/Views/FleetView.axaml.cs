using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Controls;

namespace Hydronom.Studio.Views;

/// <summary>The operation screen: pictures of all vehicles, their state, the shared tasks and the events of the run.</summary>
public sealed partial class FleetView : UserControl, IDisposable
{
    private static readonly FleetMetric[] ChartChoices = Enum.GetValues<FleetMetric>();
    private readonly List<(SceneViewport View, FleetViewport Source, Border Frame, TextBlock Name)> _panes = [];
    private readonly List<FleetChart> _charts = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private FleetViewModel? _fleet;
    private FleetLayers _layers = FleetLayers.Default;
    private int _active;
    private bool _filling;
    private object? _shownFrame;
    private double _shownHead = -1;
    private long _plotsAt;

    public FleetView()
    {
        InitializeComponent();
        // On a small screen the map and the foot give room, never the list of events: an alarm must be in sight.
        SizeChanged += (_, e) => (TalkPanel.Height, Charts.Height) = e.NewSize.Height < 800 ? (150, 110) : (214, 150);
        RightSide.SizeChanged += (_, e) => RightRows.RowDefinitions[0].Height = new(Math.Clamp(e.NewSize.Height - 260, 80, 320));
        Timeline.Seek += t => _fleet?.Seek(t);
        foreach (var metric in new[] { FleetMetric.Energy, FleetMetric.Speed, FleetMetric.Height, FleetMetric.EstimateError })
        {
            var chart = new FleetChart { Metric = metric };
            chart.Seek += t => _fleet?.Seek(t);
            var menu = new ContextMenu();
            chart.ContextMenu = menu;
            menu.Opening += (_, _) => menu.ItemsSource = ChartChoices.Select(m =>
            {
                var item = new MenuItem { Header = Localizer.Instance["fleet.metric." + m] };
                item.Click += (_, _) => chart.Metric = m;
                return item;
            }).ToArray();
            Grid.SetColumn(chart, _charts.Count);
            Charts.Children.Add(chart);
            _charts.Add(chart);
        }
        Localizer.Instance.PropertyChanged += (_, e) => { if (e.PropertyName == "Item[]") FillChoices(); };
    }

    public IEnumerable<SceneViewport> Scenes => _panes.Select(p => p.View);
    /// <summary>The first picture, which stays when the split screen closes.</summary>
    public SceneViewport? Scene => _panes.Count > 0 ? _panes[0].View : null;
    public event Action<bool, string>? AvailabilityChanged;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not FleetViewModel fleet || ReferenceEquals(fleet, _fleet)) return;
        _fleet = fleet;
        Map.Fleet = Timeline.Fleet = fleet;
        foreach (var c in _charts) c.Fleet = fleet;
        fleet.SceneChanged += () => { FillChoices(); Label(); };
        ArrangePanes(1);
        FillChoices();
    }

    // ---- Pictures --------------------------------------------------------------------------------------------------

    private void ArrangePanes(int count)
    {
        while (_panes.Count > count)
        {
            var last = _panes[^1];
            _panes.RemoveAt(_panes.Count - 1);
            Panes.Children.Remove(last.Frame);
            last.View.Dispose();
        }
        while (_panes.Count < count)
        {
            int index = _panes.Count;
            var source = new FleetViewport(_fleet!, Localizer.Instance) { Shown = _layers };
            source.Select(index == 0 ? FleetCamera.Fleet : FleetCamera.Follow, Math.Max(0, index - 1));
            var view = new SceneViewport { Source = source };
            if (index == 0) view.AvailabilityChanged += (ok, detail) => AvailabilityChanged?.Invoke(ok, detail);
            view.PointerPressed += (_, _) => Activate(view);
            view.CameraChanged += Label;
            var name = new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 4) };
            var tag = new Border { Child = name, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8), IsHitTestVisible = false };
            tag.Classes.Add("hud");
            var frame = new Border { BorderThickness = new Thickness(count > 1 ? 1.5 : 0), Child = new Panel { Children = { view, tag } } };
            Panes.Children.Add(frame);
            _panes.Add((view, source, frame, name));
        }
        int columns = count > 1 ? 2 : 1, rows = count > 2 ? 2 : 1;
        Panes.ColumnDefinitions = new(string.Join(',', Enumerable.Repeat("*", columns)));
        Panes.RowDefinitions = new(string.Join(',', Enumerable.Repeat("*", rows)));
        for (int i = 0; i < _panes.Count; i++) { Grid.SetColumn(_panes[i].Frame, i % columns); Grid.SetRow(_panes[i].Frame, i / columns); }
        _active = Math.Min(_active, count - 1);
        Label();
    }

    private void Activate(SceneViewport view)
    {
        _active = Math.Max(0, _panes.FindIndex(p => ReferenceEquals(p.View, view)));
        Label();
        SyncChoices();
    }

    private void Label()
    {
        for (int i = 0; i < _panes.Count; i++)
        {
            var (_, source, frame, name) = _panes[i];
            string camera = Localizer.Instance["fleet.camera." + (source.Kind is FleetCamera.Fleet or FleetCamera.Top || source.Camera.TracksVehicle ? source.Kind : FleetCamera.Free)];
            name.Text = source.Kind is FleetCamera.Fleet or FleetCamera.Top or FleetCamera.Free || _fleet?.Scene is not { } s ? camera : $"{s.Vehicles[source.Vehicle].Name} · {camera}";
            frame.BorderThickness = new Thickness(_panes.Count > 1 ? 1.5 : 0);
            frame.BorderBrush = PlotInk.Of(_panes.Count > 1 && i == _active ? "#2BB8A3" : "#2A3441");
        }
    }

    public void SelectCamera(FleetCamera kind, int vehicle, int pane = -1)
    {
        if (_panes.Count == 0) return;
        if (pane >= 0 && pane < _panes.Count) _active = pane;
        _panes[_active].Source.Select(kind, vehicle);
        Label();
        SyncChoices();
    }

    public FleetViewport Pane(int index) => _panes[index].Source;

    public void Split(bool on)
    {
        SplitButton.IsChecked = on;
        ArrangePanes(on ? 1 + Math.Min(3, _fleet?.Scene?.Vehicles.Length ?? 3) : 1);
    }

    public void ShowLayers(FleetLayers layers)
    {
        _layers = layers;
        foreach (var p in _panes) p.Source.Shown = layers;
        FillLayers();
    }

    /// <summary>Hides everything around the pictures.</summary>
    public void ShowPanels(bool on)
    {
        PanelsButton.IsChecked = on;
        LeftSide.IsVisible = RightSide.IsVisible = Foot.IsVisible = on;
        Body.ColumnDefinitions = new(on ? "336,4,*,4,330" : "0,0,*,0,0");
    }

    // ---- Choices ---------------------------------------------------------------------------------------------------

    private void FillChoices()
    {
        _filling = true;
        CameraBox.ItemsSource = Enum.GetValues<FleetCamera>().Select(k => Localizer.Instance["fleet.camera." + k]).ToArray();
        VehicleBox.ItemsSource = _fleet?.Scene?.Vehicles.Select(v => v.Name).ToArray() ?? [];
        _filling = false;
        SyncChoices();
        FillLayers();
        Label();
    }

    private void SyncChoices()
    {
        if (_panes.Count == 0) return;
        _filling = true;
        CameraBox.SelectedIndex = (int)_panes[_active].Source.Kind;
        VehicleBox.SelectedIndex = Math.Min(_panes[_active].Source.Vehicle, (_fleet?.Scene?.Vehicles.Length ?? 0) - 1);
        _filling = false;
    }

    private void FillLayers()
    {
        LayerList.Children.Clear();
        foreach (var layer in Enum.GetValues<FleetLayers>().Where(l => l != FleetLayers.None && l != FleetLayers.Default))
        {
            var box = new CheckBox { Content = Localizer.Instance["fleet.layer." + layer], IsChecked = _layers.HasFlag(layer), MinHeight = 26 };
            box.IsCheckedChanged += (_, _) => { _layers = box.IsChecked == true ? _layers | layer : _layers & ~layer; foreach (var p in _panes) p.Source.Shown = _layers; };
            LayerList.Children.Add(box);
        }
    }

    private void ChooseCamera(object? sender, SelectionChangedEventArgs e)
    {
        if (_filling || CameraBox.SelectedIndex < 0) return;
        var kind = (FleetCamera)CameraBox.SelectedIndex;
        if (ReferenceEquals(sender, VehicleBox) && kind is FleetCamera.Fleet or FleetCamera.Top) kind = FleetCamera.Follow;
        SelectCamera(kind, Math.Max(0, VehicleBox.SelectedIndex));
    }

    /// <summary>Shows the moment of the chosen event or message. A live run has only its present.</summary>
    private void GoToMoment(object? sender, RoutedEventArgs e)
    {
        double? at = (sender as ListBox)?.SelectedItem switch { FleetTalkRow t => t.T, FleetEventRow r => r.T, _ => null };
        if (at is { } moment && _fleet is { IsReplay: true }) _fleet.Seek(moment);
    }

    private void GoToMomentByKey(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key != Avalonia.Input.Key.Enter) return;
        e.Handled = true;
        GoToMoment(sender, e);
    }

    private void ToggleSplit(object? sender, RoutedEventArgs e) => Split(SplitButton.IsChecked == true);
    private void TogglePanels(object? sender, RoutedEventArgs e) => ShowPanels(PanelsButton.IsChecked == true);

    // ---- Files -----------------------------------------------------------------------------------------------------

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException) { _fleet?.Log(LogLevel.Error, e.Message); }
    }

    private void SavePicture(object? sender, RoutedEventArgs e) => Guard(() =>
    {
        string file = Path.Combine(_fleet!.OutputsFolder, "Pictures", $"{_fleet.Scene?.RunId}-{_fleet.HeadSeconds:0}-{DateTime.Now:HHmmss}.png");
        SaveScreen(file);
        _fleet.Log(LogLevel.Info, file);
    });

    /// <summary>The whole operation screen as it is.</summary>
    public void SaveScreen(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)(Bounds.Width * scale), (int)(Bounds.Height * scale)), new Vector(96, 96));
        Paint(image, this, scale);
        image.Save(file);
    }

    private void ExportTelemetry(object? sender, RoutedEventArgs e) => Guard(() => _fleet!.Log(LogLevel.Info, _fleet.ExportTelemetry(Path.Combine(_fleet.OutputsFolder, "Telemetry"))));

    private void RefreshRecords(object? sender, EventArgs e) => _fleet?.RefreshRecordings();
    private async void OpenRecord(object? sender, RoutedEventArgs e) { if (RecordList.SelectedItem is FleetRecordRow row && _fleet is { } f) await f.OpenAsync(row.Folder); }

    private async void PickRecord(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || _fleet is not { } fleet) return;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) await fleet.OpenAsync(path);
    }

    private readonly Avalonia.Threading.DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); _clock.Restart(); _timer.Tick += OnTimer; _timer.Start(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { _timer.Stop(); _timer.Tick -= OnTimer; base.OnDetachedFromVisualTree(e); }
    private void OnTimer(object? sender, EventArgs e) => Tick();

    // ---- Clock -----------------------------------------------------------------------------------------------------

    /// <summary>Moves a replay on and draws the plots again when their data changed.</summary>
    private void Tick()
    {
        double seconds = _clock.Elapsed.TotalSeconds;
        _clock.Restart();
        if (_fleet is not { } f) return;
        f.Tick(seconds);
        FilmTick();
        if (Scene is { Stepped: true }) FrameText.Text = "";
        else if (Scene is { } s) FrameText.Text = string.Join(" · ", _panes.Select(p => Localizer.Instance.Format("status.fps", p.View.FramesPerSecond, p.View.RenderMilliseconds))) + $" · {s.RenderSize.Width}×{s.RenderSize.Height}";
        if (ReferenceEquals(f.Frame, _shownFrame) && f.HeadSeconds == _shownHead) return;
        (_shownFrame, _shownHead) = (f.Frame, f.HeadSeconds);
        if (f.Conversation && FollowTalk.IsChecked == true && f.Talks.Count > 0) TalkList.ScrollIntoView(0);
        if (Environment.TickCount64 - _plotsAt < 100 && (f.IsPlaying || f.State == FleetState.Running)) return;
        _plotsAt = Environment.TickCount64;
        Map.InvalidateVisual();
        Timeline.InvalidateVisual();
        foreach (var c in _charts) c.InvalidateVisual();
    }

    public void Dispose()
    {
        if (_film is { } film) { _film = null; film.Dispose(); }
        foreach (var p in _panes) p.View.Dispose();
        _panes.Clear();
    }
}
