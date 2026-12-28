using System.Globalization;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.ViewModels;

public sealed record VideoSize(int Width, int Height) { public override string ToString() => $"{Width} × {Height}"; }

/// <summary>Draws the open run again into PNG pictures or an MP4 file, with the camera and layers of the simulation view.</summary>
public sealed class VideoExportViewModel : ObservableObject
{
    private readonly StudioAppViewModel _studio;
    private readonly Action<Action> _post;
    private readonly string _baseDirectory;
    private CancellationTokenSource? _cancel;
    private VideoSize _size;
    private int _format, _fps = 30, _done, _total;
    private decimal? _from, _to;
    private string _status = "", _file = "";
    private bool _failed;

    public VideoExportViewModel(StudioAppViewModel studio, Action<Action> post, string baseDirectory)
    {
        (_studio, _post, _baseDirectory, _size) = (studio, post, baseDirectory, Sizes[0]);
        ExportCommand = new(() => _ = ExportAsync(), () => _studio.CanExportVideo && !IsBusy && Frames > 0 && !NeedsEncoder);
        CancelCommand = new(() => _cancel?.Cancel(), () => IsBusy);
    }

    public IReadOnlyList<VideoSize> Sizes { get; } = [new(1920, 1080), new(1280, 720), new(3840, 2160)];
    public IReadOnlyList<int> Rates { get; } = [30, 60];
    public RelayCommand ExportCommand { get; }
    public RelayCommand CancelCommand { get; }

    public int FormatIndex { get => _format; set { if (value >= 0 && Set(ref _format, value)) Refresh(); } }
    public VideoFormat Format => (VideoFormat)_format;
    public VideoSize Size { get => _size; set { if (value != null) Set(ref _size, value); } }
    public int Fps { get => _fps; set { if (value > 0 && Set(ref _fps, value)) Refresh(); } }
    public decimal? FromS { get => _from; set { if (Set(ref _from, value)) Refresh(); } }
    public decimal? ToS { get => _to; set { if (Set(ref _to, value)) Refresh(); } }
    public bool IsBusy => _cancel != null;
    public double Progress => _total == 0 ? 0 : 100.0 * _done / _total;
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool Failed { get => _failed; private set => Set(ref _failed, value); }
    /// <summary>The last finished file or directory.</summary>
    public string File { get => _file; private set => Set(ref _file, value); }

    public string EncoderPath
    {
        get => _studio.Preferences.FfmpegPath;
        set { _studio.Preferences = _studio.Preferences with { FfmpegPath = value?.Trim() ?? "" }; Raise(); Refresh(); }
    }

    private string? Encoder => VideoEncoder.Locate(EncoderPath, _baseDirectory);
    public bool NeedsEncoder => Format == VideoFormat.Mp4 && Encoder is null;
    public string EncoderText => Format == VideoFormat.Png ? "" : Encoder is { } path ? Localizer.Instance.Format("video.encoder", path)
        : Localizer.Instance[EncoderPath.Length > 0 ? "video.encoderGone" : "video.encoderMissing"];

    private (double From, double To) Range
    {
        get
        {
            double end = _studio.Run?.EndSeconds ?? 0, from = Math.Clamp((double)(FromS ?? 0), 0, end);
            return (from, Math.Clamp((double)(ToS ?? (decimal)end), from, end));
        }
    }
    public int Frames => VideoRequest.FrameCount(Range.From, Range.To, Fps);
    public string LengthText => _studio.Run is { Count: > 1 } ? Localizer.Instance.Format("video.length", Frames, (Frames / (double)Fps).ToString("0.00", CultureInfo.InvariantCulture)) : Localizer.Instance["video.noRun"];
    public string CameraText => Localizer.Instance.Format("video.camera", Localizer.Instance["camera." + _studio.Camera.Kind]);

    /// <summary>Another run is open. The range belongs to a run, the other settings stay.</summary>
    internal void Reset() { (_from, _to) = (null, null); Raise(nameof(FromS)); Raise(nameof(ToS)); Refresh(); }

    public void Refresh()
    {
        Raise(nameof(NeedsEncoder)); Raise(nameof(EncoderText)); Raise(nameof(Frames)); Raise(nameof(LengthText)); Raise(nameof(CameraText));
        Raise(nameof(IsBusy)); Raise(nameof(Progress));
        ExportCommand.Refresh();
        CancelCommand.Refresh();
    }

    internal void Close() => _cancel?.Cancel();

    public async Task ExportAsync()
    {
        if (IsBusy || _studio.VideoSource(Size, Fps) is not { } name) return;
        var (from, to) = Range;
        bool video = Format == VideoFormat.Mp4;
        string output = name + (video ? ".mp4" : "");
        for (int i = 2; System.IO.File.Exists(output) || Directory.Exists(output); i++) output = $"{name}_{i}{(video ? ".mp4" : "")}";
        var request = new VideoRequest(_studio.Run!, _studio.SelectedVehicle!.Domain, _studio.SelectedVehicle.RenderModelUtf8, _studio.Camera.Detach(), _studio.Layers, _studio.Atmosphere,
            Format, Size.Width, Size.Height, Fps, from, to, output);
        string? encoder = video ? Encoder : null;
        using var cancel = _cancel = new CancellationTokenSource();
        (_done, _total, Failed, File) = (0, request.Frames, false, "");
        Status = Localizer.Instance["log.exporting"];
        Refresh();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long shown = 0;
        void OnFrame(int n)
        {
            if (n < request.Frames && clock.ElapsedMilliseconds - shown < 100) return;
            shown = clock.ElapsedMilliseconds;
            _post(() => { _done = n; Raise(nameof(Progress)); Status = Localizer.Instance.Format("video.progress", n, request.Frames); });
        }
        try
        {
            string codec = await Task.Run(() => VideoExporter.ExportAsync(VideoExporter.WorkerPath(_baseDirectory), encoder, request, OnFrame, cancel.Token));
            _post(() =>
            {
                File = output;
                Status = Localizer.Instance.Format("video.done", request.Frames, codec, clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture));
                _studio.Log(LogLevel.Info, "log.exported", output);
            });
        }
        catch (OperationCanceledException) { _post(() => { _done = 0; Status = Localizer.Instance["video.cancelled"]; }); }
        catch (Exception e) { _post(() => { _done = 0; Failed = true; Status = Localizer.Instance.Format("video.failed", e.Message); _studio.LogText(LogLevel.Error, Status); }); }
        finally { _cancel = null; _post(Refresh); }
    }
}
