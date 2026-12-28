using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Controls;

/// <summary>
/// Shows frames from the Rust renderer. One frame is rendered at a time on a worker thread into one of three
/// bitmaps, so the UI thread and the compositor never wait for the GPU.
/// </summary>
public sealed class SceneViewport : Control, IDisposable
{
    private const int MaxPixels = 3840 * 2160;
    private const double HandleHitPixels = 14;

    private readonly PersistentNativeVizRenderer _renderer = new(640, 360, 512);
    private readonly WriteableBitmap?[] _bitmaps = new WriteableBitmap?[3];
    private readonly Stopwatch _window = Stopwatch.StartNew(), _sinceFrame = Stopwatch.StartNew();
    private byte[] _pixels = [];
    private int _front = -1, _presented;
    private bool _attached, _busy, _disposed, _failed;
    private long _retryAt, _trailVersion = -1;
    private string? _message;
    private byte[]? _model;
    private ISceneSource? _drawn;
    private Point _pressed, _last;
    private bool _moved;
    private SceneHandle? _drag;
    private PlanarPoint? _dragTarget;
    private (SceneHandle Handle, Point At)[] _handles = []; // Positions are fractions of the picture.
    private StudioSceneFrame? _shown;

    static SceneViewport() => AffectsRender<SceneViewport>(BoundsProperty);

    public SceneViewport()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public double FramesPerSecond { get; private set; }
    public double RenderMilliseconds { get; private set; }
    public PixelSize RenderSize { get; private set; }
    /// <summary>Scene to show. Without one, the data context is used.</summary>
    public ISceneSource? Source { get; set; }
    public string AdapterName { get; private set; } = "";

    /// <summary>Raised on the UI thread when the renderer becomes available or fails.</summary>
    public event Action<bool, string>? AvailabilityChanged;

    private ISceneSource? Scene => Source ?? DataContext as ISceneSource;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        base.OnDetachedFromVisualTree(e);
    }

    private void RequestFrame() => TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ => OnAnimationFrame());

    private void OnAnimationFrame()
    {
        if (!_attached || _disposed) return;
        RequestFrame();
        MeasureRate();
        if (_busy || Bounds.Width < 8 || Bounds.Height < 8 || Environment.TickCount64 < _retryAt || Scene is not { } scene) return;
        if (scene.NextFrame() is not { } frame)
        {
            if (_front >= 0 || _message is null) { _front = -1; _message = scene.EmptyText; _handles = []; InvalidateVisual(); }
            return;
        }
        _busy = true;
        var size = TargetSize();
        double elapsed = _sinceFrame.Elapsed.TotalSeconds;
        _sinceFrame.Restart();
        scene.Camera.Advance(elapsed, frame.Subject);
        var view = scene.Camera.ToNative(scene.Layers, scene.Atmosphere, frame.DisplaySeconds);
        byte[]? model = ReferenceEquals(scene.VehicleModel, _model) ? null : _model = scene.VehicleModel;
        double[]? trail = frame.TrailVersion != _trailVersion || !ReferenceEquals(scene, _drawn) ? frame.Trail : null;
        (_trailVersion, _drawn) = (frame.TrailVersion, scene);
        var handles = scene.Handles;
        int target = (_front + 1) % _bitmaps.Length;
        _ = Task.Run(() => RenderInto(target, size, frame, view, model, trail, handles));
    }

    private PixelSize TargetSize()
    {
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double w = Bounds.Width * scale, h = Bounds.Height * scale;
        double shrink = Math.Min(1, Math.Sqrt(MaxPixels / (w * h)));
        return new PixelSize(Math.Clamp((int)(w * shrink), 16, 8192), Math.Clamp((int)(h * shrink), 16, 8192));
    }

    private void RenderInto(int slot, PixelSize size, StudioSceneFrame frame, VizNativeView view, byte[]? model, double[]? trail, IReadOnlyList<SceneHandle> handles)
    {
        string? error = null;
        double milliseconds = 0;
        var placed = new List<(SceneHandle, Point)>(handles.Count);
        try
        {
            long start = Stopwatch.GetTimestamp();
            _renderer.Resize(size.Width, size.Height);
            if (model != null) _renderer.SetVehicleModel(model);
            if (trail != null) _renderer.SetTrail(trail);
            _renderer.SetView(view);
            int bytes = size.Width * size.Height * 4;
            if (_pixels.Length < bytes) _pixels = new byte[bytes];
            if (!_renderer.TryRenderFrameInto(frame.SceneUtf8, _pixels, out string diagnostic)) error = diagnostic;
            else
            {
                var bitmap = _bitmaps[slot];
                if (bitmap is null || bitmap.PixelSize != size)
                {
                    bitmap?.Dispose();
                    _bitmaps[slot] = bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
                }
                using var target = bitmap.Lock();
                int row = size.Width * 4;
                if (target.RowBytes == row) Marshal.Copy(_pixels, 0, target.Address, bytes);
                else for (int y = 0; y < size.Height; y++) Marshal.Copy(_pixels, y * row, target.Address + y * target.RowBytes, row);
                foreach (var h in handles)
                    if (_renderer.TryProject(h.X, h.Y, h.Z, out double x, out double y)) placed.Add((h, new Point(x / size.Width, y / size.Height)));
                milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
        }
        catch (ObjectDisposedException) when (_disposed) { return; }
        catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or OutOfMemoryException) { error = e.Message; }
        Dispatcher.UIThread.Post(() => Present(slot, size, frame, placed.ToArray(), milliseconds, error), DispatcherPriority.Render);
    }

    private void Present(int slot, PixelSize size, StudioSceneFrame frame, (SceneHandle, Point)[] handles, double milliseconds, string? error)
    {
        _busy = false;
        if (_disposed) return;
        if (error != null)
        {
            _front = -1;
            _message = error;
            _retryAt = Environment.TickCount64 + 2000;
            if (!_failed) AvailabilityChanged?.Invoke(false, error);
            _failed = true;
        }
        else
        {
            if (_failed || AdapterName.Length == 0)
            {
                AdapterName = _renderer.AdapterName();
                AvailabilityChanged?.Invoke(true, AdapterName);
            }
            _failed = false;
            _front = slot;
            _shown = frame;
            _handles = handles;
            _message = null;
            RenderSize = size;
            RenderMilliseconds = RenderMilliseconds == 0 ? milliseconds : RenderMilliseconds * 0.9 + milliseconds * 0.1;
            _presented++;
        }
        InvalidateVisual();
    }

    private void MeasureRate()
    {
        double seconds = _window.Elapsed.TotalSeconds;
        if (seconds < 0.5) return;
        FramesPerSecond = _presented / seconds;
        _presented = 0;
        _window.Restart();
    }

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        context.FillRectangle(new SolidColorBrush(Color.Parse("#0D1217")), area);
        if (_front >= 0 && _bitmaps[_front] is { } bitmap) context.DrawImage(bitmap, area);
        else if (_message != null)
        {
            var text = new FormattedText(_message, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 14, new SolidColorBrush(Color.Parse("#93A1B1")))
            {
                MaxTextWidth = Math.Max(50, area.Width - 60), TextAlignment = TextAlignment.Center
            };
            context.DrawText(text, new Point(30, area.Height / 2 - text.Height / 2));
        }
        if (_front >= 0) foreach (var (handle, _) in _handles) DrawHandle(context, handle);
        if (_dragTarget is { } drag && ToScreen(drag, _drag!.Z) is { } at)
        {
            var pen = new Pen(Accent, 2);
            context.DrawEllipse(null, pen, at, 11, 11);
            context.DrawLine(pen, at - new Point(18, 0), at + new Point(18, 0));
            context.DrawLine(pen, at - new Point(0, 18), at + new Point(0, 18));
        }
    }

    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#2BB8A3")), Shade = new SolidColorBrush(Color.Parse("#B00D1217")), Ink = new SolidColorBrush(Color.Parse("#E6EBF0"));
    private static readonly IPen Rim = new Pen(Ink, 1.2), AccentRim = new Pen(Accent, 2);

    private Point OnScreen(Point fraction) => new(fraction.X * Bounds.Width, fraction.Y * Bounds.Height);

    private void DrawHandle(DrawingContext context, SceneHandle handle)
    {
        var at = OnScreen(_handles.First(h => h.Handle == handle).At);
        context.DrawEllipse(Shade, handle.Selected ? AccentRim : Rim, at, handle.Selected ? 7 : 4.5, handle.Selected ? 7 : 4.5);
        if (handle.Label.Length == 0) return;
        var text = new FormattedText(handle.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Ink);
        var corner = new Point(Math.Min(at.X + 14, Bounds.Width - text.Width - 8), at.Y - text.Height / 2);
        context.DrawRectangle(Shade, null, new Rect(corner, new Size(text.Width, text.Height)).Inflate(new Thickness(6, 3)), 3, 3);
        context.DrawText(text, corner);
    }

    public void SaveImage(string file)
    {
        if (_front < 0 || _bitmaps[_front] is not { } bitmap) throw new InvalidOperationException(_message ?? "No frame");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        bitmap.Save(file);
    }

    // ---- Operator input --------------------------------------------------------------------------------------
    private PlanarPoint? ToWorld(Point p, double planeZ = 0)
    {
        if (RenderSize.Width == 0) return null;
        return _renderer.TryUnproject(p.X / Bounds.Width * RenderSize.Width, p.Y / Bounds.Height * RenderSize.Height, planeZ, out double x, out double y)
            ? new PlanarPoint(x, y) : null;
    }

    private Point? ToScreen(PlanarPoint p, double z = 0) =>
        RenderSize.Width > 0 && _renderer.TryProject(p.X, p.Y, z, out double x, out double y)
            ? new Point(x / RenderSize.Width * Bounds.Width, y / RenderSize.Height * Bounds.Height) : null;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        _pressed = _last = e.GetPosition(this);
        _moved = false;
        _drag = null;
        if (Scene is { } scene && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            var hit = _handles.Select(h => (h.Handle, Distance: Distance(OnScreen(h.At), _pressed))).Where(h => h.Distance < HandleHitPixels).OrderBy(h => h.Distance).FirstOrDefault().Handle;
            if (hit != null)
            {
                _drag = hit;
                scene.SelectHandle(hit.Id);
            }
        }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Scene is not { } scene || !ReferenceEquals(e.Pointer.Captured, this)) return;
        var now = e.GetPosition(this);
        if (!_moved && Distance(now, _pressed) < 4) return;
        _moved = true;
        var properties = e.GetCurrentPoint(this).Properties;
        if (_drag is { CanMove: true } drag)
        {
            _dragTarget = ToWorld(now, drag.Z) ?? _dragTarget;
            InvalidateVisual();
        }
        else if (properties.IsRightButtonPressed || properties.IsMiddleButtonPressed || scene.Camera.Kind == ViewportCameraKind.Top)
        {
            if (ToWorld(_last) is { } a && ToWorld(now) is { } b && Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) < 500)
            {
                var vehicle = _shown?.Sample;
                scene.Camera.Pan(a.X - b.X, a.Y - b.Y, vehicle?.Position.X ?? 0, vehicle?.Position.Y ?? 0, vehicle?.Position.Z ?? 0, vehicle?.YawDeg ?? 0);
                CameraChanged?.Invoke();
            }
        }
        else if (properties.IsLeftButtonPressed) scene.Camera.Orbit((_last.X - now.X) * 0.35, (now.Y - _last.Y) * 0.3);
        _last = now;
    }

    /// <summary>The operator's gesture selected another camera kind.</summary>
    public event Action? CameraChanged;

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        if (Scene is { } scene)
        {
            if (_drag is { } drag) { if (_dragTarget is { } target) scene.MoveHandle(drag.Id, target); }
            else if (scene.CanPlace && !_moved && e.InitialPressMouseButton == MouseButton.Left && ToWorld(_pressed) is { } p) scene.Place(p);
        }
        _drag = null;
        _dragTarget = null;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Scene?.Camera.Zoom(e.Delta.Y);
        e.Handled = true;
    }

    private static double Distance(Point a, Point b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _renderer.Dispose();
    }
}
