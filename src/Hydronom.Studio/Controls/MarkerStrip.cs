using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.ViewModels;

namespace Hydronom.Studio.Controls;

/// <summary>Marks above the time line. Each kind has a shape of its own, so that the colour is not the only sign.</summary>
public sealed class MarkerStrip : Control
{
    private const double Edge = 10; // Half of the slider thumb, so that a mark stands over its time.
    private StudioAppViewModel? _studio;
    private RunMarker? _hovered;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (ReferenceEquals(_studio, DataContext)) return;
        if (_studio != null) { _studio.MarkersChanged -= InvalidateVisual; _studio.Ticked -= InvalidateVisual; }
        _studio = DataContext as StudioAppViewModel;
        if (_studio != null) { _studio.MarkersChanged += InvalidateVisual; _studio.Ticked += InvalidateVisual; }
    }

    private double X(double seconds) => Edge + seconds / Math.Max(0.05, _studio!.TimelineEnd) * (Bounds.Width - 2 * Edge);

    private IBrush Brush(MarkerKind kind) => (IBrush)this.FindResource(kind switch
    {
        MarkerKind.Bookmark => "HsAccentBright", MarkerKind.Rejected => "HsCritical", MarkerKind.Saturated => "HsWarning", MarkerKind.Waypoint => "HsGood", _ => "HsTextMuted"
    })!;

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // Takes the pointer everywhere.
        if (_studio is null || Bounds.Width <= 2 * Edge) return;
        double middle = Bounds.Height / 2, taken = double.MinValue;
        foreach (var m in _studio.Markers)
        {
            double x = Math.Round(X(m.Seconds));
            if (m.Kind is not (MarkerKind.Bookmark or MarkerKind.Rejected) && x - taken < 2) continue; // Hundreds of saturation marks in one pixel.
            taken = x;
            var brush = Brush(m.Kind);
            double r = ReferenceEquals(m, _hovered) ? 5 : 4;
            if (m.Kind == MarkerKind.Bookmark)
            {
                var flag = new StreamGeometry();
                using (var g = flag.Open()) { g.BeginFigure(new(x, 0), true); g.LineTo(new(x + r + 3, r)); g.LineTo(new(x, 2 * r)); g.EndFigure(true); }
                context.DrawGeometry(brush, null, flag);
                context.DrawLine(new Pen(brush, 1.5), new(x, 0), new(x, Bounds.Height));
            }
            else if (m.Kind == MarkerKind.Rejected)
            {
                context.DrawLine(new Pen(brush, 2), new(x - r, middle - r), new(x + r, middle + r));
                context.DrawLine(new Pen(brush, 2), new(x - r, middle + r), new(x + r, middle - r));
            }
            else if (m.Kind == MarkerKind.Waypoint) context.DrawEllipse(brush, null, new(x, middle), r, r);
            else context.FillRectangle(brush, m.Kind == MarkerKind.Saturated ? new Rect(x - 1, middle, 2, middle) : new Rect(x - 1, 1, 2, Bounds.Height - 2));
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        double x = e.GetPosition(this).X;
        var near = _studio?.Markers.MinBy(m => Math.Abs(X(m.Seconds) - x));
        if (near != null && Math.Abs(X(near.Seconds) - x) > 6) near = null;
        if (ReferenceEquals(near, _hovered)) return;
        _hovered = near;
        Cursor = near is null ? Cursor.Default : new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, near is null ? null : $"{Localizer.Instance["marker." + near.Kind]} · {near.Seconds.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} s · {near.Text}");
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_hovered is { } m && _studio != null) _studio.TimelineSeconds = m.Seconds;
    }
}
