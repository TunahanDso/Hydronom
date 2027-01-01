using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Controls;

namespace Hydronom.Studio.Views;

/// <summary>Films and pictures of the operation screen. A picture is always the screen as an operator sees it.</summary>
public sealed partial class FleetView
{
    /// <summary>Takes pictures of the screen and gives them to the encoder on a thread of its own.</summary>
    private sealed class Film : IDisposable
    {
        private readonly BlockingCollection<(byte[] Pixels, int Times)> _waiting = new(4);
        private readonly ConcurrentBag<byte[]> _free = [];
        private readonly FilmWriter _writer;
        private readonly RenderTargetBitmap _screen;
        private readonly Task _writing;
        private volatile bool _broken;
        private readonly int _bytes;
        private readonly double _scale;

        public Film(string file, PixelSize size, double scale, int fps)
        {
            _screen = new(size, new Vector(96, 96));
            _scale = scale;
            _bytes = size.Width * size.Height * 4;
            _writer = new(file, size.Width, size.Height, fps);
            (File, Size) = (file, size);
            _writing = Task.Run(() =>
            {
                try
                {
                    foreach (var (pixels, times) in _waiting.GetConsumingEnumerable())
                    {
                        for (int i = 0; i < times; i++) _writer.Add(pixels);
                        _free.Add(pixels);
                    }
                }
                catch { _broken = true; while (_waiting.TryTake(out _)) { } throw; }
            });
        }

        public string File { get; }
        public PixelSize Size { get; }
        public int Fps => _writer.Fps;
        /// <summary>Pictures in the film, and how many of them repeat the one before because the screen had no newer one in time.</summary>
        public int Pictures { get; private set; }
        public int Repeated { get; private set; }

        /// <param name="times">How often the picture stands in the film.</param>
        public void Take(Visual screen, int times)
        {
            if (_broken) return; // Finish reports it.
            if (!_free.TryTake(out var pixels)) pixels = GC.AllocateUninitializedArray<byte>(_bytes, pinned: true);
            Paint(_screen, screen, _scale);
            _screen.CopyPixels(new PixelRect(Size), Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0), _bytes, Size.Width * 4);
            try { _waiting.Add((pixels, times)); } catch (InvalidOperationException) { return; }
            Pictures += times;
            Repeated += times - 1;
        }

        public async Task FinishAsync()
        {
            _waiting.CompleteAdding();
            await _writing;
            await Task.Run(_writer.Finish);
        }

        public void Dispose()
        {
            if (!_waiting.IsAddingCompleted) _waiting.CompleteAdding();
            try { _writing.Wait(5000); } catch (AggregateException) { }
            _writer.Dispose();
            _screen.Dispose();
            _waiting.Dispose();
        }
    }

    /// <summary>
    /// Draws a control with a number of pixels in a unit of the layout. The bitmap keeps 96 dots in an inch, because Avalonia 11.3 applies
    /// another resolution once more after every ellipse that a control draws itself.
    /// </summary>
    private static void Paint(RenderTargetBitmap target, Visual screen, double scale)
    {
        if (scale == 1) { target.Render(screen); return; } // Three times as fast, which a live film needs.
        using var context = target.CreateDrawingContext(true);
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            context.DrawRectangle(new VisualBrush(screen) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(screen.Bounds.Size));
    }

    private static readonly JsonSerializerOptions IndexText = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    // ---- Film of the operator ---------------------------------------------------------------------------------------

    private Film? _film;
    private readonly Stopwatch _filmClock = new();

    private double PixelScale => (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1) is var s and > 0 ? s : 1;

    private PixelSize ScreenSize(double scale) => new((int)(Bounds.Width * scale) & ~1, (int)(Bounds.Height * scale) & ~1);

    private async void ToggleFilm(object? sender, RoutedEventArgs e)
    {
        if (_film is { } running) { await EndFilm(running); return; }
        try
        {
            string file = Path.Combine(_fleet!.OutputsFolder, "Videos", $"{_fleet.Scene?.RunId ?? "studio"}-{DateTime.Now:yyyyMMdd-HHmmss}.mp4");
            _film = new(file, ScreenSize(PixelScale), PixelScale, 30);
            _filmClock.Restart();
        }
        catch (Exception x) when (x is IOException or ArgumentException or UnauthorizedAccessException) { _fleet!.Log(LogLevel.Error, Localizer.Instance.Format("fleet.filmFailed", x.Message)); }
        FilmButton.IsChecked = _film is not null;
    }

    private async Task EndFilm(Film film)
    {
        _film = null;
        FilmButton.IsChecked = false;
        try
        {
            await film.FinishAsync();
            _fleet?.Log(LogLevel.Info, Localizer.Instance.Format("fleet.filmSaved", film.File, film.Pictures, (double)film.Pictures / film.Fps));
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { _fleet?.Log(LogLevel.Error, Localizer.Instance.Format("fleet.filmFailed", x.Message)); }
        finally { film.Dispose(); }
    }

    /// <summary>Keeps the film in step with the wall clock: what came too late stands longer in place of a gap.</summary>
    private void FilmTick()
    {
        if (_film is not { } film) return;
        if (ScreenSize(PixelScale) != film.Size) { _ = EndFilm(film); return; } // A film has one size.
        int due = (int)(_filmClock.Elapsed.TotalSeconds * film.Fps) + 1 - film.Pictures;
        if (due > 0) film.Take(this, due);
    }

    // ---- Pictures without an operator ------------------------------------------------------------------------------

    /// <summary>Carries out a plan and lists every result with its run, time, camera and phase in <c>captures.jsonl</c>.</summary>
    public async Task CaptureAsync(CapturePlan plan, Action<string> report, CancellationToken stop = default)
    {
        Directory.CreateDirectory(plan.Output);
        string index = Path.Combine(plan.Output, "captures.jsonl");
        var rows = TalkList.ItemsPanel;
        try
        {
            TalkList.ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel());
            _fleet!.TalkLimit = 12;
            foreach (var job in plan.Jobs)
            {
                stop.ThrowIfCancellationRequested();
                Localizer.Instance.Use(plan.Language);
                (Width, Height, HorizontalAlignment, VerticalAlignment) = (job.Width / job.Scale, job.Height / job.Scale, HorizontalAlignment.Left, VerticalAlignment.Top);
                UpdateLayout();
                if (job.Live is { } live) await FilmLive(plan, job, live, index, report, stop);
                else await FilmRecord(plan, job, index, report, stop);
            }
        }
        finally
        {
            Stepped(false, null);
            _fleet!.TalkLimit = int.MaxValue;
            TalkList.ItemsPanel = rows;
            (Width, Height, HorizontalAlignment, VerticalAlignment) = (double.NaN, double.NaN, HorizontalAlignment.Stretch, VerticalAlignment.Stretch);
            Caption(null, 1);
        }
    }

    private void Stepped(bool on, double? scale)
    {
        foreach (var p in _panes) (p.View.Stepped, p.View.PixelScale) = (on, scale);
    }

    private void Caption(CaptureShot? shot, double speed)
    {
        CaptionTitle.Text = shot?.Title ?? "";
        CaptionDetail.Text = shot?.Subtitle ?? "";
        CaptionRate.Text = speed == 1 ? "" : Localizer.Instance.Format("fleet.rate", speed);
        CaptionDetail.IsVisible = CaptionDetail.Text.Length > 0;
        CaptionRate.IsVisible = CaptionRate.Text.Length > 0;
        CaptionBox.IsVisible = CaptionTitle.Text.Length > 0 || CaptionDetail.IsVisible || CaptionRate.IsVisible && shot is not null;
    }

    private void Arrange(CaptureShot shot, CapturePlan plan, CaptureJob job, double speed)
    {
        Localizer.Instance.Use(shot.Language ?? plan.Language);
        ShowPanels(shot.Panels);
        Bar.IsVisible = shot.Panels;
        ShowPage(shot.Panels && Enum.TryParse(shot.Page, true, out OperationPage page) ? page : OperationPage.Live);
        if (shot.Choice is { } choice) OpenPage?.Choose(choice);
        if ((_panes.Count > 1) != shot.Split) Split(shot.Split);
        _fleet!.Conversation = shot.Conversation;
        ShowLayers(shot.ShownLayers ?? FleetLayers.Default);
        Stepped(job.Live is null, job.Scale);
        _active = 0;
        _panes[0].Source.Take(shot);
        for (int i = 1; i < _panes.Count; i++) _panes[i].Source.Take(new CaptureShot { Camera = FleetCamera.Follow, Vehicle = _fleet!.Scene!.Vehicles[i - 1].Id });
        for (int i = 0; i < _charts.Count && i < (shot.Charts?.Length ?? 0); i++) _charts[i].Metric = Enum.Parse<FleetMetric>(shot.Charts![i]);
        _fleet!.ForceResult(shot.Result);
        Caption(shot, speed);
        Label();
        SyncChoices();
        UpdateLayout();
    }

    private void Note(string index, CaptureJob job, CaptureShot shot, string file, double start, int repeated, string method)
    {
        var f = _fleet!;
        var line = new
        {
            File = Path.GetRelativePath(Path.GetDirectoryName(index)!, file).Replace('\\', '/'), f.Scene!.RunId, f.Scene.ScenarioId, f.Scene.Seed, f.Scene.TwinMode, f.Scene.LearningMode, SourceCommit = f.Scene.Commit,
            SimSeconds = Math.Round(f.HeadSeconds, 2), From = shot.File is null ? shot.From : (double?)null, To = shot.File is null ? Math.Round(f.HeadSeconds, 2) : (double?)null, Speed = shot.File is null ? job.Live?.Speed ?? shot.Speed : (double?)null,
            FilmSeconds = shot.File is null ? Math.Round(start, 3) : (double?)null, Camera = shot.Camera.ToString(), Vehicle = shot.Vehicle, Phase = f.Frame?.Phase, shot.Split, shot.Page, Language = Localizer.Instance.Language, shot.Title, job.Width, job.Height,
            RepeatedPictures = repeated, CreatedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), Method = method
        };
        File.AppendAllText(index, JsonSerializer.Serialize(line, IndexText) + "\n", new UTF8Encoding(false));
    }

    private async Task Draw(double seconds)
    {
        BasinMini.InvalidateVisual();
        ShowPageNow(true);
        foreach (var p in _panes) await p.View.DrawAsync(seconds);
        Map.InvalidateVisual();
        Timeline.InvalidateVisual();
        foreach (var c in _charts) c.InvalidateVisual();
        UpdateLayout();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded); // Lists fill themselves after a layout.
    }

    private async Task FilmRecord(CapturePlan plan, CaptureJob job, string index, Action<string> report, CancellationToken stop)
    {
        var size = new PixelSize(job.Width, job.Height);
        string? path = job.Film is null ? null : Path.Combine(plan.Output, job.Film);
        using var film = path is null ? null : new Film(path, size, job.Scale, job.Fps);
        var watch = Stopwatch.StartNew();
        foreach (var shot in job.Shots)
        {
            if (shot.Card is not null) { await FilmCard(shot, job, film!, size, index, path!, stop); continue; }
            string folder = Path.GetFullPath(shot.Record ?? job.Record!);
            if (_fleet!.Recording?.Folder is not { } open || !string.Equals(Path.GetFullPath(open), folder, StringComparison.OrdinalIgnoreCase)) { await _fleet.OpenAsync(folder); await _fleet.Land; }
            if (_fleet.Recording is not { } record) throw new InvalidDataException($"{folder}: {_fleet.Message}");
            _fleet.Seek(shot.From);
            Arrange(shot, plan, job, shot.File is null ? shot.Speed : 1);
            if (shot.File is not null)
            {
                for (int i = 0; i < 3; i++) await Draw(1); // The view of the whole fleet takes a moment to find its distance.
                string file = Path.Combine(plan.Output, shot.File);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using (var picture = new RenderTargetBitmap(size, new Vector(96, 96))) { Paint(picture, this, job.Scale); picture.Save(file); }
                Note(index, job, shot, file, 0, 0, "Studio screen drawn from the record");
                report(file);
                continue;
            }
            double begin = (double)film!.Pictures / job.Fps, step = shot.Speed / job.Fps;
            int count = (int)Math.Round((shot.To - shot.From) / step), shown = -1, repeated = 0;
            for (int i = 0; i < count; i++)
            {
                stop.ThrowIfCancellationRequested();
                int at = Math.Max(0, record.History.IndexAt(shot.From + i * step + 1e-6));
                if (at != shown) _fleet.SeekIndex(at, panels: i % 6 == 0); else repeated++;
                shown = at;
                if (shot.Turn != 0) _panes[0].Source.Camera.Orbit(shot.Turn / job.Fps, 0);
                await Draw(1.0 / job.Fps);
                film.Take(this, 1);
                if (i % 150 == 0) { report($"{job.Film} {film.Pictures} ({film.Pictures / watch.Elapsed.TotalSeconds:0.0}/s)"); await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background); }
            }
            Note(index, job, shot, path!, begin, repeated, "Studio screen drawn from the record, picture by picture");
        }
        if (film is null) return;
        await film.FinishAsync();
        report($"{path} {film.Pictures}");
    }

    /// <summary>A card comes out of the dark and goes back into it.</summary>
    private static async Task FilmCard(CaptureShot shot, CaptureJob job, Film film, PixelSize size, string index, string path, CancellationToken stop)
    {
        const double fade = 0.5;
        using var picture = new Bitmap(shot.Card!);
        var image = new Image { Source = picture, Stretch = Stretch.Uniform };
        var card = new Border { Background = Brushes.Black, Child = image, Width = size.Width / job.Scale, Height = size.Height / job.Scale };
        var room = new Size(card.Width, card.Height);
        double begin = (double)film.Pictures / job.Fps, length = shot.To - shot.From;
        int count = (int)Math.Round(length * job.Fps);
        for (int i = 0; i < count; i++)
        {
            stop.ThrowIfCancellationRequested();
            double t = (double)i / job.Fps;
            image.Opacity = Math.Clamp(Math.Min(t, length - t) / fade, 0, 1);
            card.Measure(room);
            card.Arrange(new Rect(room));
            film.Take(card, 1);
            if (i % 30 == 0) await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
        var line = new { File = Path.GetFileName(path), Card = Path.GetFileName(shot.Card), FilmSeconds = Math.Round(begin, 3), Seconds = length, shot.Title, job.Width, job.Height, CreatedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), Method = "Prepared card, not a picture of a record" };
        File.AppendAllText(index, JsonSerializer.Serialize(line, IndexText) + "\n", new UTF8Encoding(false));
    }

    /// <summary>Flies an operation and films the screen against the wall clock at the same time.</summary>
    private async Task FilmLive(CapturePlan plan, CaptureJob job, CaptureLive live, string index, Action<string> report, CancellationToken stop)
    {
        var fleet = _fleet!;
        (fleet.Seed, fleet.Speed) = (live.Seed, live.Speed);
        if (live.Scenario is { } map) fleet.Scenario = fleet.Scenarios.First(c => c.Value == map);
        if (live.Relief is { } together) fleet.Relief = fleet.ReliefModes.First(c => c.Value == together);
        fleet.Twin = fleet.TwinModes.First(c => c.Value == live.Twin);
        fleet.Learning = fleet.LearningModes.First(c => c.Value == live.Learning);
        fleet.Condition = fleet.Conditions.First(c => c.Value == live.Condition);
        await fleet.PrepareAsync(startAtOnce: false);
        while (fleet.State == FleetState.Starting) await Task.Delay(50, stop);
        if (fleet.State != FleetState.Ready) throw new InvalidOperationException(fleet.Message);
        string path = Path.Combine(plan.Output, job.Film!);
        using var film = new Film(path, new PixelSize(job.Width, job.Height), job.Scale, job.Fps);
        Arrange(job.Shots[0], plan, job, live.Speed);
        await Task.Delay(1000, stop);
        var frames = new List<string> { "wall_s,sim_s,fps,render_ms,real_time_factor,step_ms,step_p95_ms,fleet_cpu_percent,studio_working_set_mb,studio_gc2,film_pictures,film_repeated" };
        var watch = Stopwatch.StartNew();
        int shot = 0, repeated = 0;
        double begin = 0, noted = 0;
        bool stopped = false, started = false;
        long ended = 0;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            double wall = watch.Elapsed.TotalSeconds;
            if (!started && wall > 4) { started = true; fleet.StartCommand.Execute(); }
            if (shot + 1 < job.Shots.Length && fleet.HeadSeconds >= job.Shots[shot + 1].From)
            {
                Note(index, job, job.Shots[shot], path, begin, film.Repeated - repeated, "Studio screen filmed while the operation ran");
                (begin, repeated) = ((double)film.Pictures / job.Fps, film.Repeated);
                Arrange(job.Shots[++shot], plan, job, live.Speed);
            }
            if (job.Shots[shot].Turn != 0) _panes[0].Source.Camera.Orbit(job.Shots[shot].Turn / job.Fps, 0);
            int due = (int)(watch.Elapsed.TotalSeconds * job.Fps) + 1 - film.Pictures;
            if (due > 0) film.Take(this, due);
            if (wall - noted >= 1)
            {
                noted = wall;
                using var self = Process.GetCurrentProcess();
                var p = fleet.Frame?.Performance;
                string N(double? v) => v?.ToString("0.###", CultureInfo.InvariantCulture) ?? "";
                frames.Add(string.Join(',', N(wall), N(fleet.HeadSeconds), N(_panes[0].View.FramesPerSecond), N(_panes[0].View.RenderMilliseconds), N(p?.RealTimeFactor), N(p?.StepWallMs), N(p?.StepWallP95Ms), N(p?.CpuPercent),
                    N(self.WorkingSet64 / 1048576.0), GC.CollectionCount(2), film.Pictures, film.Repeated));
                if (frames.Count % 60 == 0) report($"{job.Film} {fleet.HeadSeconds:0} s, {film.Pictures} pictures, {film.Repeated} repeated");
            }
            if (live.StopAt is { } limit && fleet.HeadSeconds >= limit && !stopped) { stopped = true; await fleet.StopAsync(); }
            // The end stays in the picture for some seconds, with the evaluation of the run.
            if (fleet.State is FleetState.Replay or FleetState.Failed)
            {
                if (ended == 0) ended = Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(ended).TotalSeconds > 12) break;
            }
            await Task.Delay(1, stop);
        }
        Note(index, job, job.Shots[shot], path, begin, film.Repeated - repeated, "Studio screen filmed while the operation ran");
        File.WriteAllLines(Path.ChangeExtension(path, ".performance.csv"), frames, new UTF8Encoding(false));
        await film.FinishAsync();
        report($"{path} {film.Pictures} pictures, {film.Repeated} repeated, record {fleet.RunFolder}");
    }
}
