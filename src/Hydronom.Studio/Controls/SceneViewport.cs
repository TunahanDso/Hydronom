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
using Hydronom.Contracts;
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
    private long _retryAt, _presentedAt, _trailVersion = -1;
    private string? _message;
    private byte[]? _model;
    private ISceneSource? _drawn;
    private Point _pressed, _last;
    private bool _moved;
    private SceneHandle? _drag;
    private PlanarPoint? _dragTarget;
    private (SceneHandle Handle, Point At)[] _handles = []; // Positions are fractions of the picture.
    private StudioSceneFrame? _shown;
    private (int Axis, Point[] Line)[] _gizmo = [];
    private (SceneMark Mark, Point From, Point To)[] _marks = [];
    private (SceneLabel Label, Point At)[] _labels = [];
    private (SceneGizmo Gizmo, int Axis, double Last, double Total)? _turning;
    private int _hoverAxis = -1;

    static SceneViewport() => AffectsRender<SceneViewport>(BoundsProperty);

    public SceneViewport()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public double FramesPerSecond { get; private set; }
    public double RenderMilliseconds { get; private set; }
    public PixelSize RenderSize { get; private set; }
    public FrameTimes Times { get; } = new();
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
        if (Stepped) return;
        if (_busy) { Times.Miss(); return; }
        Draw(_sinceFrame.Elapsed.TotalSeconds);
    }

    /// <summary>Pixels in a unit of the layout, or null for those of the screen.</summary>
    public double? PixelScale { get; set; }
    /// <summary>Draws only when <see cref="DrawAsync"/> asks for it, so that every picture of a film shows its own time.</summary>
    public bool Stepped { get; set; }
    private TaskCompletionSource? _drawing;

    /// <summary>Draws the present scene once and waits until the picture stands in the control.</summary>
    /// <param name="seconds">Time that the camera moves on.</param>
    public async Task DrawAsync(double seconds)
    {
        while (_busy) await Task.Delay(1);
        var done = _drawing = new();
        if (Draw(seconds)) await done.Task;
        _drawing = null;
    }

    private bool Draw(double elapsed)
    {
        if (_disposed || Bounds.Width < 8 || Bounds.Height < 8 || Environment.TickCount64 < _retryAt || Scene is not { } scene) return false;
        if (scene.NextFrame() is not { } frame)
        {
            if (_front >= 0 || _message is null) { _front = -1; _message = scene.EmptyText; (_handles, _gizmo, _marks, _labels) = ([], [], [], []); InvalidateVisual(); }
            return false;
        }
        _busy = true;
        var size = TargetSize();
        _sinceFrame.Restart();
        scene.Camera.Advance(elapsed, frame.Subject);
        var view = scene.Camera.ToNative(scene.Layers, scene.Atmosphere, frame.DisplaySeconds);
        byte[]? model = ReferenceEquals(scene.VehicleModel, _model) ? null : _model = scene.VehicleModel;
        double[]? trail = frame.TrailVersion != _trailVersion || !ReferenceEquals(scene, _drawn) ? frame.Trail : null;
        (_trailVersion, _drawn) = (frame.TrailVersion, scene);
        var overlay = new Overlay(scene.Handles, scene.Gizmo, scene.Marks, scene.Labels, scene.VehicleModels, scene.Ground, scene.Paths, scene.Land, scene.Weather);
        int target = (_front + 1) % _bitmaps.Length;
        _ = Task.Run(() => RenderInto(target, size, frame, view, model, trail, overlay));
        return true;
    }

    private PixelSize TargetSize()
    {
        double scale = PixelScale ?? TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double w = Bounds.Width * scale, h = Bounds.Height * scale;
        double shrink = Math.Min(1, Math.Sqrt(MaxPixels / (w * h)));
        return new PixelSize(Math.Clamp((int)(w * shrink), 16, 8192), Math.Clamp((int)(h * shrink), 16, 8192));
    }

    private sealed record Overlay(IReadOnlyList<SceneHandle> Handles, SceneGizmo? Gizmo, IReadOnlyList<SceneMark> Marks, IReadOnlyList<SceneLabel> Labels,
        IReadOnlyList<byte[]> Models, SceneGround? Ground, IReadOnlyList<byte[]> Paths, SceneLand? Land, byte[]? Weather);

    /// <summary>Overlay in fractions of the picture, projected with the camera of the same frame.</summary>
    private sealed record Placed((SceneHandle, Point)[] Handles, (int, Point[])[] Gizmo, (SceneMark, Point, Point)[] Marks, (SceneLabel, Point)[] Labels);

    private Placed Place(Overlay overlay, PixelSize size)
    {
        Point? At(Vector3SiV1 p) => _renderer.TryProject(p.X, p.Y, p.Z, out double x, out double y) ? new Point(x / size.Width, y / size.Height) : null;
        var gizmo = new List<(int, Point[])>();
        if (overlay.Gizmo is { } g)
            for (int axis = 0; axis < g.Axes.Count; axis++)
            {
                IEnumerable<Vector3SiV1> line = [g.Origin, GizmoMath.Add(g.Origin, g.Axes[axis], g.LengthM)];
                if (g.Turns)
                {
                    var (u, v) = GizmoMath.Across(g.Axes[axis]);
                    line = Enumerable.Range(0, 49).Select(i => Math.SinCos(i * Math.Tau / 48)).Select(a => GizmoMath.Add(GizmoMath.Add(g.Origin, u, a.Cos * g.LengthM), v, a.Sin * g.LengthM));
                }
                gizmo.Add((axis, line.Select(At).OfType<Point>().ToArray()));
            }
        return new([.. from h in overlay.Handles let p = At(new(h.X, h.Y, h.Z)) where p != null select (h, p.Value)], [.. gizmo.Where(l => l.Item2.Length > 1)],
            [.. from m in overlay.Marks let a = At(m.From) let b = At(m.To) where a != null && b != null select (m, a.Value, b.Value)],
            [.. from l in overlay.Labels let p = At(new(l.X, l.Y, l.Z)) where p is { X: > 0 and < 1, Y: > 0 and < 1 } select (l, p.Value)]);
    }

    private void RenderInto(int slot, PixelSize size, StudioSceneFrame frame, VizNativeView view, byte[]? model, double[]? trail, Overlay overlay)
    {
        string? error = null;
        double milliseconds = 0;
        var placed = new Placed([], [], [], []);
        try
        {
            long start = Stopwatch.GetTimestamp();
            _renderer.Resize(size.Width, size.Height);
            if (model != null) _renderer.SetVehicleModel(model);
            if (trail != null) _renderer.SetTrail(trail);
            if (overlay.Models.Count > 0) _renderer.SetVehicleModels(overlay.Models);
            if (overlay.Ground is { } ground) _renderer.SetGround(ground);
            _renderer.SetLand(overlay.Land);
            if (overlay.Weather is { } weather) _renderer.SetWeather(weather);
            for (int i = 0; i < overlay.Paths.Count; i++) _renderer.SetPaths(i, overlay.Paths[i]);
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
                placed = Place(overlay, size);
                milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
        }
        catch (ObjectDisposedException) when (_disposed) { return; }
        catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or OutOfMemoryException) { error = e.Message; }
        Dispatcher.UIThread.Post(() => Present(slot, size, frame, placed, milliseconds, error), DispatcherPriority.Render);
    }

    private void Present(int slot, PixelSize size, StudioSceneFrame frame, Placed placed, double milliseconds, string? error)
    {
        _busy = false;
        _drawing?.TrySetResult();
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
            (_handles, _gizmo, _marks, _labels) = (placed.Handles, placed.Gizmo, placed.Marks, placed.Labels);
            _message = null;
            // A new size or a pause in drawing starts a new measurement.
            long now = Stopwatch.GetTimestamp();
            double interval = Stopwatch.GetElapsedTime(_presentedAt, now).TotalMilliseconds;
            if (RenderSize != size || interval > 1000) Times.Clear();
            else Times.Add(milliseconds, interval);
            _presentedAt = now;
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
        if (_front >= 0)
        {
            foreach (var (handle, _) in _handles) DrawHandle(context, handle);
            foreach (var (axis, line) in _gizmo) DrawAxis(context, axis, line, Scene?.Gizmo?.Turns == true);
            foreach (var (mark, from, to) in _marks) DrawMark(context, mark, OnScreen(from), OnScreen(to));
            DrawLabels(context);
        }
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

    /// <summary>Strong labels first. A label that would cover an earlier one is left out.</summary>
    private void DrawLabels(DrawingContext context)
    {
        var taken = new List<Rect>();
        foreach (var (label, at) in _labels.OrderByDescending(l => l.Label.Strong))
        {
            var text = new FormattedText(label.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, label.Strong ? Bold : Typeface.Default, label.Strong ? 13 : 11.5, Ink);
            var p = OnScreen(at);
            var box = new Rect(p.X - text.Width / 2 - 14, p.Y - text.Height - 12, text.Width + 22, text.Height + 5);
            if (taken.Exists(t => t.Intersects(box))) continue;
            taken.Add(box);
            context.DrawRectangle(Shade, null, box, 3, 3);
            context.DrawEllipse(new SolidColorBrush(Color.Parse(label.Color)), null, new Point(box.X + 8, box.Center.Y), 3.5, 3.5);
            context.DrawText(text, new Point(box.X + 16, box.Y + 2.5));
        }
    }

    private static readonly Typeface Bold = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);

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

    // Forward, left and up in the colours of the axes that the renderer draws.
    private static readonly IBrush[] AxisInk = [new SolidColorBrush(Color.Parse("#E5533D")), new SolidColorBrush(Color.Parse("#4CAF50")), new SolidColorBrush(Color.Parse("#4A90E2"))];
    private static readonly string[] AxisName = ["X", "Y", "Z"];

    private void DrawAxis(DrawingContext context, int axis, Point[] line, bool turns)
    {
        bool active = (_turning?.Axis ?? _hoverAxis) == axis;
        var pen = new Pen(AxisInk[axis], active ? 4.5 : 2.5) { LineCap = PenLineCap.Round };
        for (int i = 1; i < line.Length; i++) context.DrawLine(pen, OnScreen(line[i - 1]), OnScreen(line[i]));
        var end = OnScreen(turns ? line[line.Length / 8] : line[^1]);
        context.DrawEllipse(AxisInk[axis], null, end, 9, 9);
        var name = new FormattedText(AxisName[axis], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, new SolidColorBrush(Color.Parse("#0D1217")));
        context.DrawText(name, end - new Point(name.Width / 2, name.Height / 2));
    }

    private void DrawMark(DrawingContext context, SceneMark mark, Point from, Point to)
    {
        var pen = new Pen(Accent, 2) { DashStyle = DashStyle.Dash };
        context.DrawLine(pen, from, to);
        foreach (var p in new[] { from, to }) context.DrawEllipse(Shade, AccentRim, p, 4, 4);
        if (mark.Label.Length == 0) return;
        var text = new FormattedText(mark.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 13, Ink);
        var corner = new Point(Math.Clamp((from.X + to.X - text.Width) / 2, 8, Math.Max(8, Bounds.Width - text.Width - 8)), Math.Max(4, (from.Y + to.Y) / 2 - text.Height - 12));
        context.DrawRectangle(Shade, null, new Rect(corner, new Size(text.Width, text.Height)).Inflate(new Thickness(6, 3)), 3, 3);
        context.DrawText(text, corner);
    }

    /// <summary>The axis whose line runs under the pointer, or -1.</summary>
    private int AxisAt(Point p)
    {
        static double ToSegment(Point p, Point a, Point b)
        {
            Point d = b - a, w = p - a;
            double t = Math.Clamp((w.X * d.X + w.Y * d.Y) / Math.Max(1e-9, d.X * d.X + d.Y * d.Y), 0, 1);
            return Distance(p, a + d * t);
        }
        // The first part of an arrow belongs to the handle in the middle.
        double Near(Point[] line) => Enumerable.Range(1, line.Length - 1).Min(i => ToSegment(p, line.Length == 2 ? OnScreen(line[0] + (line[1] - line[0]) * 0.25) : OnScreen(line[i - 1]), OnScreen(line[i])));
        var nearest = _gizmo.Select(g => (g.Axis, Distance: Near(g.Line))).OrderBy(g => g.Distance).FirstOrDefault((-1, double.MaxValue));
        return nearest.Item2 < 9 ? nearest.Item1 : -1;
    }

    private double? AlongGizmo(SceneGizmo gizmo, int axis, Point p) => ToRay(p) is not { } ray ? null
        : gizmo.Turns ? GizmoMath.AngleAround(ray, gizmo.Origin, gizmo.Axes[axis]) : GizmoMath.AlongAxis(ray, gizmo.Origin, gizmo.Axes[axis]);

    private (double X, double Y) ToPixel(Point p) => (p.X / Bounds.Width * RenderSize.Width, p.Y / Bounds.Height * RenderSize.Height);
    private SceneRay? ToRay(Point p) => RenderSize.Width == 0 ? null : _renderer.Ray(ToPixel(p).X, ToPixel(p).Y);

    private void Measure(ISceneSource scene)
    {
        // A handle near the pointer is meant exactly.
        if (HandleAt(_pressed) is { } near) scene.Measure(new(near.X, near.Y, near.Z));
        else if (scene.Measuring == MeasureTarget.Ground) { if (ToWorld(_pressed) is { } ground) scene.Measure(new(ground.X, ground.Y, 0)); }
        else if (RenderSize.Width > 0 && _renderer.PickVehicle(ToPixel(_pressed).X, ToPixel(_pressed).Y) is { } surface) scene.Measure(surface);
    }

    private SceneHandle? HandleAt(Point p) =>
        _handles.Select(h => (h.Handle, Distance: Distance(OnScreen(h.At), p))).Where(h => h.Distance < HandleHitPixels).OrderBy(h => h.Distance).FirstOrDefault().Handle;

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
            bool add = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            if (scene.Measuring != MeasureTarget.None) { }
            else if (scene.Gizmo is { } gizmo && AxisAt(_pressed) is >= 0 and var axis && AlongGizmo(gizmo, axis, _pressed) is { } start) _turning = (gizmo, axis, start, 0);
            else if (HandleAt(_pressed) is { } hit)
            {
                if (!add) _drag = hit;
                scene.SelectHandle(hit.Id, add);
            }
        }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var now = e.GetPosition(this);
        if (Scene is not { } scene) return;
        if (!ReferenceEquals(e.Pointer.Captured, this)) { _hoverAxis = AxisAt(now); return; }
        if (!_moved && Distance(now, _pressed) < 4) return;
        _moved = true;
        var properties = e.GetCurrentPoint(this).Properties;
        if (_turning is { } turn)
        {
            if (AlongGizmo(turn.Gizmo, turn.Axis, now) is { } at)
            {
                double step = turn.Gizmo.Turns ? Math.IEEERemainder(at - turn.Last, 360) : at - turn.Last;
                _turning = turn with { Last = at, Total = turn.Total + step };
                scene.DragGizmo(turn.Axis, turn.Total + step, done: false);
            }
        }
        else if (_drag is { CanMove: true } drag)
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
            if (_turning is { } turn) scene.DragGizmo(turn.Axis, _moved ? turn.Total : 0, done: true);
            else if (scene.Measuring != MeasureTarget.None) { if (!_moved && e.InitialPressMouseButton == MouseButton.Left) Measure(scene); }
            else if (_drag is { } drag) { if (_dragTarget is { } target) scene.MoveHandle(drag.Id, target); }
            else if (scene.CanPlace && !_moved && e.InitialPressMouseButton == MouseButton.Left && ToWorld(_pressed) is { } p) scene.Place(p);
        }
        _drag = null;
        _dragTarget = null;
        _turning = null;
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
