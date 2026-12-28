using Hydronom.Studio.Client.Simulation;

namespace Hydronom.Studio.Client.ViewModels;

public sealed partial class StudioAppViewModel
{
    private readonly List<RunMarker> _markers = [];
    private readonly List<SimulationController> _series = [];
    private string? _runDirectory;
    private int _markedTo;
    private decimal? _rangeFrom, _rangeTo;

    // ---- Marks ------------------------------------------------------------------------------------------------
    /// <summary>Events of the shown run and the operator's bookmarks, in the order of time.</summary>
    public IReadOnlyList<RunMarker> Markers => _markers;
    public event Action? MarkersChanged;
    public RelayCommand BookmarkCommand { get; private set; } = null!;
    public RelayCommand PreviousMarkerCommand { get; private set; } = null!;
    public RelayCommand NextMarkerCommand { get; private set; } = null!;
    public RelayCommand ExportRangeCommand { get; private set; } = null!;
    public RelayCommand ExportArchiveCommand { get; private set; } = null!;
    public RelayCommand RecordModesCommand { get; private set; } = null!;
    public ComparisonViewModel Comparison { get; private set; } = null!;

    /// <summary>Range for the exports in seconds. Empty means the start or the end of the run.</summary>
    public decimal? RangeFrom { get => _rangeFrom; set => Set(ref _rangeFrom, value); }
    public decimal? RangeTo { get => _rangeTo; set => Set(ref _rangeTo, value); }

    private RelayCommand[] CreateReplayCommands()
    {
        Comparison = new(_post, e => Log(LogLevel.Warning, "log.error", e.Message));
        BookmarkCommand = new(() => Guard(ToggleBookmark), () => _run is { Count: > 0 });
        PreviousMarkerCommand = new(() => JumpToMarker(-1), () => _run is { Count: > 1 });
        NextMarkerCommand = new(() => JumpToMarker(1), () => _run is { Count: > 1 });
        ExportRangeCommand = new(() => Guard(ExportRange), () => _run is { Count: > 0 } && !_controller.IsActive);
        ExportArchiveCommand = new(() => Guard(ExportArchive), () => _run is { Count: > 0 } && !_controller.IsActive);
        RecordModesCommand = new(() => Guard(RecordTwinModes), () => HasProject);
        return [BookmarkCommand, PreviousMarkerCommand, NextMarkerCommand, ExportRangeCommand, ExportArchiveCommand, RecordModesCommand];
    }

    private void ResetMarkers(string? directory)
    {
        _markers.Clear();
        _markedTo = 0;
        _runDirectory = directory;
        RangeFrom = RangeTo = null;
        if (directory != null) Guard(() => _markers.AddRange(RunMarkers.LoadBookmarks(directory)));
        AdvanceMarkers();
        MarkersChanged?.Invoke();
    }

    private void AdvanceMarkers()
    {
        if (_run is not { } run || run.Count is var n && n <= _markedTo) return;
        int before = _markers.Count;
        foreach (var m in RunMarkers.Events(run, _markedTo)) _markers.Insert(PlaceOf(m.Seconds), m);
        _markedTo = n;
        if (_markers.Count != before) MarkersChanged?.Invoke();
    }

    private int PlaceOf(double seconds)
    {
        int i = _markers.Count;
        while (i > 0 && _markers[i - 1].Seconds > seconds) i--;
        return i;
    }

    /// <summary>Adds a bookmark at the shown time, or removes the one that is there.</summary>
    private void ToggleBookmark()
    {
        double at = _run![_run.IndexAt(Head.Seconds)].Seconds;
        int there = _markers.FindIndex(m => m.Kind == MarkerKind.Bookmark && Math.Abs(m.Seconds - at) < SimulationRun.TickSeconds / 2);
        if (there >= 0) _markers.RemoveAt(there);
        else if (_markers.Count(m => m.Kind == MarkerKind.Bookmark) >= RunMarkers.MaxBookmarks) throw new InvalidOperationException(Text.Format("log.tooManyBookmarks", RunMarkers.MaxBookmarks));
        else _markers.Insert(PlaceOf(at), new(MarkerKind.Bookmark, at, $"{Show.N(at)} s"));
        SaveBookmarks();
        if (_runDirectory is null && !_controller.IsActive) Log(LogLevel.Warning, "log.bookmarkNotKept");
        MarkersChanged?.Invoke();
    }

    private void SaveBookmarks() { if (_runDirectory is { } folder) RunMarkers.SaveBookmarks(folder, _markers); }

    /// <summary>The recording of the live run has its folder now, so the bookmarks that were set meanwhile can be kept.</summary>
    private void OnRecorded(string directory)
    {
        _runDirectory = directory;
        if (_markers.Any(m => m.Kind == MarkerKind.Bookmark)) Guard(SaveBookmarks);
    }

    private void JumpToMarker(int direction)
    {
        double now = Head.Seconds;
        var next = direction > 0 ? _markers.Find(m => m.Seconds > now + 1e-3) : _markers.FindLast(m => m.Seconds < now - 1e-3);
        if (next != null) TimelineSeconds = next.Seconds;
    }

    // ---- Exports ----------------------------------------------------------------------------------------------
    private (double From, double To) SelectedRange()
    {
        double from = (double)(RangeFrom ?? 0), to = RangeTo is { } t ? (double)t : _run!.EndSeconds;
        return to > from ? (from, to) : throw new InvalidOperationException(Text["log.badRange"]);
    }

    private void ExportRange()
    {
        var (from, to) = SelectedRange();
        string saved = SimulationRunArchive.Save(_run!.Slice(from, to), Paths.Recordings);
        Log(LogLevel.Info, "log.recorded", saved);
        RefreshRecordings();
        SelectedRecording = Recordings.FirstOrDefault(r => r.Entry.Directory == saved) ?? SelectedRecording;
    }

    private void ExportArchive()
    {
        var (from, to) = SelectedRange();
        string folder = Projects.AtomicFile.Unused(RunFile(Path.Combine(Paths.Documents, "Exports"), ".hydronom-archive"));
        Log(LogLevel.Info, "log.exported", HydronomArchive.Write(_run!, folder, _markers, from, to));
    }

    /// <summary>Opens a folder of the format hydronom.run_archive.v1 for replay. The folder is only read.</summary>
    public async Task OpenArchiveAsync(string directory)
    {
        if (_controller.IsActive) { Log(LogLevel.Warning, "log.stopFirst"); return; }
        int request = ++_opening;
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Task.Run(() =>
        {
            Action show;
            try
            {
                using var archive = HydronomArchive.Open(directory);
                var run = archive.ToRun();
                var bookmarks = archive.ReadEvents().Where(e => e.Category == "bookmark").ToArray();
                show = () => ShowArchive(archive, run, bookmarks);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException) { show = () => Log(LogLevel.Error, "log.error", e.Message); }
            _post(() => { if (request == _opening) Guard(show); shown.SetResult(); });
        }).ConfigureAwait(false);
        await shown.Task.ConfigureAwait(false);
    }

    private void ShowArchive(HydronomArchive archive, SimulationRun run, ArchiveEvent[] bookmarks)
    {
        if (_controller.IsActive) { Log(LogLevel.Warning, "log.stopFirst"); return; }
        AdoptMission(run);
        ShowRun(run, true);
        // Bookmarks of an archive are its own events. New ones are not written, because the folder is sealed.
        foreach (var e in bookmarks)
            _markers.Insert(PlaceOf((e.TimestampUtc - run.StartedUtc.UtcDateTime).TotalSeconds), new(MarkerKind.Bookmark, (e.TimestampUtc - run.StartedUtc.UtcDateTime).TotalSeconds, e.Message));
        MarkersChanged?.Invoke();
        Document = StudioDocument.Simulation;
        Log(LogLevel.Info, "log.archiveOpened", archive.RunId, run.Count, archive.FrameCount);
        if (archive.ChangedFiles.Count > 0) Log(LogLevel.Warning, "log.archiveChanged", string.Join(", ", archive.ChangedFiles));
    }

    // ---- Matched series ----------------------------------------------------------------------------------------
    /// <summary>
    /// Records the open mission once in every twin mode, in sessions of their own. Everything else stays equal, so the recordings are matched. They are
    /// compared when the last one has ended.
    /// </summary>
    private void RecordTwinModes()
    {
        if (SimulationSessionManager.MaxActive - _sessions.ActiveCount < TwinModes.Count) throw new InvalidOperationException(Text.Format("session.tooMany", SimulationSessionManager.MaxActive));
        var request = Request(false);
        _series.Clear();
        foreach (string mode in new[] { "Disabled", "Shadow", "PredictiveAdvisory" })
        {
            var session = _sessions.Create();
            session.Speed = SimulationController.MaximumSpeed;
            _series.Add(session);
            _sessions.Start(session, request with { Mission = request.Mission with { TwinMode = mode } });
        }
        Log(LogLevel.Info, "log.seriesStarted", _series.Count);
    }

    private void OnSeriesSessionEnded(SimulationController session)
    {
        if (!_series.Contains(session) || _series.Any(s => s.IsActive)) return;
        var folders = _series.Select(s => s.RecordingDirectory).OfType<string>().ToArray();
        _series.Clear();
        Comparison.Choose(folders);
        Experiments.Page = ExperimentsViewModel.ComparisonPage;
        Document = StudioDocument.Experiments;
    }
}
