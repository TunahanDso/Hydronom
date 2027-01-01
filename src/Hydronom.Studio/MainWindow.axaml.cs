using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Controls;

namespace Hydronom.Studio;

public sealed partial class MainWindow : Window
{
    private readonly StudioAppViewModel _studio;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Stopwatch _cpuClock = Stopwatch.StartNew();
    private TimeSpan _cpuTime = Process.GetCurrentProcess().TotalProcessorTime;
    private bool _fullScreen, _readyToClose, _closing;
    private WindowState _stateBefore;

    public MainWindow() : this(CreateStudio()) { }

    public MainWindow(StudioAppViewModel studio)
    {
        _studio = studio;
        DataContext = studio;
        InitializeComponent();
        ApplyLayout();
        Fleet.AvailabilityChanged += (available, detail) => studio.Log(available ? LogLevel.Info : LogLevel.Error, available ? "log.gpu" : "log.renderFailed", detail);
        Simulation.Scene.AvailabilityChanged += (available, detail) =>
            studio.Log(available ? LogLevel.Info : LogLevel.Error, available ? "log.gpu" : "log.renderFailed", detail);
        studio.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(StudioAppViewModel.Document)) { RememberSizes(); ApplyLayout(); } };
        _timer.Tick += (_, _) => { studio.Tick(); UpdateStatus(); };
        _timer.Start();
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
    }

    /// <summary>Does what the command line asks for. Returns the exit code when Studio is to close afterwards.</summary>
    internal async Task<int?> BeginAsync(Hydronom.Studio.Client.Fleet.StudioStart start)
    {
        if (start.Language is { } language) Localizer.Instance.Use(language);
        if (!start.BlueHorizon) return null;
        _studio.Document = StudioDocument.Fleet;
        ApplyLayout();
        if (start.Capture is { } plan)
        {
            string report = Path.ChangeExtension(Path.GetFullPath(plan), ".log");
            void Say(string line) => File.AppendAllText(report, $"{DateTime.Now:HH:mm:ss} {line}\n");
            try
            {
                await Fleet.CaptureAsync(Hydronom.Studio.Client.Fleet.CapturePlan.Load(plan), Say);
                Say("done");
                await CloseStudioAsync();
                return 0;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                Say("failed: " + e);
                await CloseStudioAsync();
                return 1;
            }
        }
        if (start.Replay is { } folder) await _studio.Fleet.OpenAsync(Path.GetFullPath(folder));
        else await _studio.Fleet.PrepareAsync(startAtOnce: false);
        if (start.Replay is not null && Environment.GetEnvironmentVariable("HYDRONOM_P11_REPLAY_CHECK") == "1")
        {
            bool ok = await Fleet.ValidateReplayAsync(_studio.Fleet);
            await CloseStudioAsync();
            return ok ? 0 : 1;
        }
        return null;
    }

    private static StudioAppViewModel CreateStudio() =>
        new(StudioPaths.Resolve(), StudioPaths.LocateRuntime(AppContext.BaseDirectory), action => Dispatcher.UIThread.Post(action));

    /// <summary>Viewports on the screen that have drawn a frame.</summary>
    private IEnumerable<SceneViewport> ShownScenes()
    {
        SceneViewport?[] scenes = [_studio.Document switch { StudioDocument.Simulation => Simulation.Scene, StudioDocument.Twin => TwinWorkspace.Scene, StudioDocument.Vehicle => Vehicle.Scene, _ => null },
            _studio.Document == StudioDocument.Simulation ? Simulation.SecondScene : null];
        return scenes.OfType<SceneViewport>().Concat(_studio.InFleet ? Fleet.Scenes : []).Where(s => s.RenderSize.Width > 0);
    }

    private void LogFrameTimes(object? sender, RoutedEventArgs e)
    {
        foreach (var scene in ShownScenes())
            if (scene.Times.Summarize() is { } t)
                _studio.Log(LogLevel.Info, "log.frameTimes", scene.RenderSize.Width, scene.RenderSize.Height, t.Frames, t.RenderMs.P50, t.RenderMs.P95, t.RenderMs.P99,
                    t.IntervalMs.P50, t.IntervalMs.P95, t.IntervalMs.P99, t.MissedRefreshes, scene.AdapterName);
    }

    // ---- Status bar ------------------------------------------------------------------------------------------
    private void UpdateStatus()
    {
        var text = _studio.Text;
        FactorText.Text = _studio.IsRunning ? text.Format("status.factor", _studio.MeasuredSpeed) : "";
        FpsText.Text = string.Join(" | ", ShownScenes().Select(s => text.Format("status.fps", s.FramesPerSecond, s.RenderMilliseconds)));
        var size = Simulation.Scene.RenderSize;
        Simulation.ShowPerformance(_fullScreen ? $"{size.Width}×{size.Height} · {FpsText.Text}" : null);
        ConnectionText.Text = _studio.Gateway.IsMonitoring ? _studio.Gateway.ConnectionStatus : text["status.notConnected"];
        if (_cpuClock.Elapsed.TotalSeconds < 1) return;
        using var process = Process.GetCurrentProcess();
        double load = (process.TotalProcessorTime - _cpuTime).TotalSeconds / _cpuClock.Elapsed.TotalSeconds / Environment.ProcessorCount * 100;
        _cpuTime = process.TotalProcessorTime;
        _cpuClock.Restart();
        CpuText.Text = text.Format("status.cpu", load) + " · " + text.Format("status.memory", process.WorkingSet64 / 1048576.0);
    }

    // ---- Layout ----------------------------------------------------------------------------------------------
    private void ApplyLayout()
    {
        var p = _studio.Preferences;
        bool left = p.ShowLeft && !_fullScreen && !_studio.InFleet, right = p.ShowRight && !_fullScreen && !_studio.HidesInspector, bottom = p.ShowBottom && !_fullScreen && !_studio.HidesRunData;
        LeftPanel.IsVisible = LeftSplitter.IsVisible = left;
        RightPanel.IsVisible = RightSplitter.IsVisible = right;
        BottomPanel.IsVisible = BottomSplitter.IsVisible = bottom;
        Body.ColumnDefinitions[0].Width = new GridLength(left ? p.LeftWidth : 0);
        Body.ColumnDefinitions[1].Width = new GridLength(left ? 4 : 0);
        Body.ColumnDefinitions[3].Width = new GridLength(right ? 4 : 0);
        Body.ColumnDefinitions[4].Width = new GridLength(right ? p.RightWidth : 0);
        Centre.RowDefinitions[1].Height = new GridLength(bottom ? 4 : 0);
        Centre.RowDefinitions[2].Height = new GridLength(bottom ? p.BottomHeight : 0);
        foreach (var tab in Documents.Items.OfType<TabItem>()) tab.IsVisible = !_fullScreen;
        Simulation.FillWithPicture(_fullScreen);
        MainMenu.IsVisible = StatusBar.IsVisible = !_fullScreen;
        ToolBar.IsVisible = !_fullScreen && !_studio.InFleet;
        LeftItem.IsChecked = p.ShowLeft;
        RightItem.IsChecked = p.ShowRight;
        BottomItem.IsChecked = p.ShowBottom;
    }

    private void RememberSizes()
    {
        if (_fullScreen) return;
        var p = _studio.Preferences;
        _studio.Preferences = p with
        {
            LeftWidth = LeftPanel.IsVisible ? Body.ColumnDefinitions[0].ActualWidth : p.LeftWidth,
            RightWidth = RightPanel.IsVisible ? Body.ColumnDefinitions[4].ActualWidth : p.RightWidth,
            BottomHeight = BottomPanel.IsVisible ? Centre.RowDefinitions[2].ActualHeight : p.BottomHeight
        };
    }

    private void TogglePanels(object? sender, RoutedEventArgs e)
    {
        RememberSizes();
        _studio.Preferences = _studio.Preferences with { ShowLeft = LeftItem.IsChecked, ShowRight = RightItem.IsChecked, ShowBottom = BottomItem.IsChecked };
        ApplyLayout();
    }

    private void ResetLayout(object? sender, RoutedEventArgs e)
    {
        _studio.Preferences = _studio.Preferences.WithDefaultLayout() with { Layers = _studio.Preferences.Layers };
        ApplyLayout();
    }

    private void ToggleFullScreen(object? sender, RoutedEventArgs? e)
    {
        RememberSizes();
        _fullScreen = !_fullScreen;
        if (_fullScreen) { _stateBefore = WindowState; if (!_studio.InFleet) _studio.Document = StudioDocument.Simulation; WindowState = WindowState.FullScreen; }
        else WindowState = _stateBefore;
        ApplyLayout();
    }

    // ---- Menu ------------------------------------------------------------------------------------------------
    private void OpenSample(object? sender, RoutedEventArgs e) => _studio.OpenSample();
    private void ShowStart(object? sender, RoutedEventArgs e) => _studio.Document = StudioDocument.Start;
    private void Exit(object? sender, RoutedEventArgs e) => Close();
    private void ShowHelp(object? sender, RoutedEventArgs e) { _studio.Log(LogLevel.Info, "help.text"); _studio.BottomIndex = 5; }
    private void ChooseLanguage(object? sender, RoutedEventArgs e) => Localizer.Instance.Use((sender as MenuItem)?.Tag as string);

    private static readonly FilePickerFileType ProjectType = new("Hydronom Studio") { Patterns = ["*" + StudioProject.FileExtension] };

    public async void OpenProject(object? sender, RoutedEventArgs? e)
    {
        if (await PickFile(ProjectType) is { } file) _studio.OpenProjectFile(file);
    }

    private async void OpenSceneFile(object? sender, RoutedEventArgs e)
    {
        if (await PickFile(new FilePickerFileType("NDJSON") { Patterns = ["*.ndjson"] }) is { } file) _studio.OpenSceneFile(file);
    }

    private async void OpenWorkspace(object? sender, RoutedEventArgs e)
    {
        if (await PickFile(new FilePickerFileType("Hydronom workspace") { Patterns = ["*.json"] }) is { } file)
            _studio.Guard(() => _studio.LogText(LogLevel.Info, _studio.Gateway.OpenWorkspace(file, true).Message));
    }

    public async void OpenCampaign(object? sender, RoutedEventArgs e)
    {
        if (await PickFile(new FilePickerFileType("CSV") { Patterns = ["*.csv"] }) is { } file) _studio.Guard(() => _studio.Experiments.Open(file));
    }

    internal async Task OpenLabReport()
    {
        if (await PickFile(new FilePickerFileType("analysis.json") { Patterns = ["*.json"] }) is { } file) _studio.Guard(() => _studio.Experiments.OpenReport(file));
    }

    internal async Task OpenLabRuns()
    {
        if (await PickFile(new FilePickerFileType("telemetry_runs_v1.json") { Patterns = ["*.json"] }) is { } file) _studio.Guard(() => _studio.Comparison.OpenLab(file));
    }

    /// <summary>The manifest names the archive, whose other files lie beside it.</summary>
    internal async void OpenArchive(object? sender, RoutedEventArgs e)
    {
        if (await PickFile(new FilePickerFileType("Hydronom archive") { Patterns = ["manifest.json"] }) is { } file) await _studio.OpenArchiveAsync(Path.GetDirectoryName(file)!);
    }

    internal async Task<string?> PickFile(FilePickerFileType type)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [type], AllowMultiple = false });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private void SaveProject(object? sender, RoutedEventArgs? e)
    {
        if (_studio.Document == StudioDocument.Vehicle) _studio.Designer.SaveCommand.Execute();
        else if (_studio.ProjectFile is { } file) _studio.SaveProject(file);
        else SaveProjectAs(sender, e);
    }

    private async void SaveProjectAs(object? sender, RoutedEventArgs? e)
    {
        if (_studio.Project is not { } project) return;
        IStorageFolder? folder = null;
        _studio.Guard(() => Directory.CreateDirectory(_studio.Paths.Projects));
        if (Directory.Exists(_studio.Paths.Projects)) folder = await StorageProvider.TryGetFolderFromPathAsync(_studio.Paths.Projects);
        var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedStartLocation = folder, SuggestedFileName = project.Name + StudioProject.FileExtension, FileTypeChoices = [ProjectType]
        });
        if (target?.TryGetLocalPath() is { } file) _studio.SaveProject(file);
    }

    private void SaveScreenshot(object? sender, RoutedEventArgs e) => _studio.Guard(() =>
    {
        string file = Path.Combine(_studio.Paths.Documents, "Images", $"{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
        Simulation.Scene.SaveImage(file);
        _studio.Log(LogLevel.Info, "log.exported", file);
    });

    private async void OpenRecordingsFolder(object? sender, RoutedEventArgs e)
    {
        _studio.Guard(() => Directory.CreateDirectory(_studio.Paths.Recordings));
        if (await StorageProvider.TryGetFolderFromPathAsync(_studio.Paths.Recordings) is { } folder) await Launcher.LaunchFileAsync(folder);
    }

    // ---- Keyboard --------------------------------------------------------------------------------------------
    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        bool typing = FocusManager?.GetFocusedElement() is TextBox;
        Action? action = (e.KeyModifiers, e.Key) switch
        {
            (KeyModifiers.None, Key.F5) when _studio.InFleet => () => _studio.Fleet.StartCommand.Execute(),
            (KeyModifiers.Shift, Key.F5) when _studio.InFleet => () => _studio.Fleet.StopCommand.Execute(),
            (KeyModifiers.None, Key.F6) when _studio.InFleet => () => _studio.Fleet.PauseCommand.Execute(),
            (KeyModifiers.None, Key.F10) when _studio.InFleet => () => _studio.Fleet.StepCommand.Execute(),
            (KeyModifiers.Control, >= Key.D0 and <= Key.D9) when _studio.InFleet => () => Fleet.ShowPage((Views.OperationPage)((e.Key - Key.D0 + 9) % 10)),
            (KeyModifiers.Control, Key.M) when _studio.InFleet => () => _studio.Fleet.Conversation = !_studio.Fleet.Conversation,
            (KeyModifiers.None, Key.F5) => () => _studio.StartCommand.Execute(),
            (KeyModifiers.Shift, Key.F5) => () => _studio.StopCommand.Execute(),
            (KeyModifiers.None, Key.F6) => () => _studio.PauseCommand.Execute(),
            (KeyModifiers.None, Key.F10) => () => _studio.StepCommand.Execute(),
            (KeyModifiers.Control, Key.B) => () => _studio.BookmarkCommand.Execute(),
            (KeyModifiers.Control, Key.Left) when !typing => () => _studio.PreviousMarkerCommand.Execute(),
            (KeyModifiers.Control, Key.Right) when !typing => () => _studio.NextMarkerCommand.Execute(),
            (KeyModifiers.None, Key.F11) => () => ToggleFullScreen(null, null),
            (KeyModifiers.None, Key.Escape) when _fullScreen => () => ToggleFullScreen(null, null),
            (KeyModifiers.Control, Key.O) => () => OpenProject(null, null),
            (KeyModifiers.Control, Key.S) => () => SaveProject(null, null),
            (KeyModifiers.Control, Key.Z) when !typing => () => _studio.UndoCommand.Execute(),
            (KeyModifiers.Control, Key.Y) when !typing => () => _studio.RedoCommand.Execute(),
            (KeyModifiers.Control, Key.A) when Simulation.Scene.IsFocused => () => _studio.SelectAllCommand.Execute(),
            (KeyModifiers.Control, Key.C) when Simulation.Scene.IsFocused => () => _studio.CopySelectionCommand.Execute(),
            (KeyModifiers.Control, Key.V) when Simulation.Scene.IsFocused => () => _studio.PasteCommand.Execute(),
            (KeyModifiers.None, Key.Space) when Simulation.Scene.IsFocused => () => _studio.PlayCommand.Execute(),
            (KeyModifiers.None, Key.Delete) when Simulation.Scene.IsFocused => () => _studio.DeleteSelectionCommand.Execute(),
            (KeyModifiers.None, Key.F) when Simulation.Scene.IsFocused => () => Simulation.FocusVehicle(null, null),
            (KeyModifiers.None, >= Key.D1 and <= Key.D9) when Simulation.Scene.IsFocused => () => Simulation.SelectCamera(e.Key - Key.D1),
            _ => null
        };
        if (action is null) return;
        e.Handled = true;
        action();
    }

    // ---- Shutdown --------------------------------------------------------------------------------------------
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_readyToClose || e.Cancel) return;
        e.Cancel = true;
        if (_closing) return;
        await CloseStudioAsync();
        Close();
    }

    private async Task CloseStudioAsync()
    {
        _closing = true;
        RememberSizes();
        await _studio.StopSimulationAsync().ConfigureAwait(true);
        _studio.Guard(() => _studio.Preferences.Save(_studio.Paths.PreferencesFile));
        _timer.Stop();
        Operations.Dispose();
        Fleet.Dispose();
        await _studio.Fleet.DisposeAsync();
        Simulation.Scene.Dispose();
        Simulation.CloseSecondView();
        TwinWorkspace.Scene.Dispose();
        Vehicle.Scene.Dispose();
        await _studio.DisposeAsync();
        _readyToClose = true;
    }
}
