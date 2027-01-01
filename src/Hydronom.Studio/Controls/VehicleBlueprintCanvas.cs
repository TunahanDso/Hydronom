using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Hydronom.Studio.Client.VehicleEngineering;
using Hydronom.Studio.Client.ViewModels;

namespace Hydronom.Studio.Controls;

/// <summary>
/// Interactive scaled 2D Top (X-Y FLU) and Side (X-Z FLU) engineering blueprint canvas.
/// Displays hull envelope, FLU axes, dimensions, live CG crosshair, thrust arrows, and component boxes.
/// Direct pointer dragging updates the exact same numeric project model as the property editor.
/// </summary>
public sealed class VehicleBlueprintCanvas : Control
{
    public static readonly StyledProperty<VehicleEngineeringWorkspaceViewModel?> WorkspaceProperty =
        AvaloniaProperty.Register<VehicleBlueprintCanvas, VehicleEngineeringWorkspaceViewModel?>(nameof(Workspace));

    private VehicleEngineeringWorkspaceViewModel? _attached;
    private string? _draggingId;
    private bool _draggingSide;
    private Rect _topRect, _sideRect;
    private double _topScale = 100, _sideScale = 100;

    public VehicleEngineeringWorkspaceViewModel? Workspace
    {
        get => GetValue(WorkspaceProperty);
        set => SetValue(WorkspaceProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WorkspaceProperty)
        {
            if (_attached is not null) _attached.ProjectChanged -= OnWorkspaceChanged;
            _attached = change.NewValue as VehicleEngineeringWorkspaceViewModel;
            if (_attached is not null) _attached.ProjectChanged += OnWorkspaceChanged;
            InvalidateVisual();
        }
    }

    private void OnWorkspaceChanged() => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(new SolidColorBrush(Color.Parse("#0D1117")), bounds);
        if (Workspace is not { } ws || bounds.Width < 120 || bounds.Height < 120) return;

        double halfH = (bounds.Height - 10) / 2.0;
        _topRect = new Rect(4, 4, bounds.Width - 8, halfH);
        _sideRect = new Rect(4, halfH + 6, bounds.Width - 8, halfH);

        DrawPane(context, ws, _topRect, isSide: false, out _topScale);
        DrawPane(context, ws, _sideRect, isSide: true, out _sideScale);
    }

    private static void DrawPane(DrawingContext ctx, VehicleEngineeringWorkspaceViewModel ws, Rect rect, bool isSide, out double scalePxPerM)
    {
        var proj = ws.Project;
        var rep = ws.Report;

        ctx.FillRectangle(new SolidColorBrush(Color.Parse("#131922")), rect, 4);
        ctx.DrawRectangle(new Pen(new SolidColorBrush(Color.Parse("#30363D")), 1), rect, 4);

        double spanX = Math.Max(0.8, proj.LengthM * 1.45);
        double spanV = Math.Max(0.6, (isSide ? proj.HeightM : proj.WidthM) * 1.75);
        double sc = Math.Min((rect.Width - 48) / spanX, (rect.Height - 40) / spanV);
        scalePxPerM = sc;

        double cx = rect.X + rect.Width * 0.5;
        double cy = rect.Y + rect.Height * 0.54;
        Point ToPx(double xM, double vM) => new(cx + xM * sc, cy - vM * sc);

        // Grid lines at 0.25 m
        var gridPen = new Pen(new SolidColorBrush(Color.Parse("#1F2937")), 1);
        for (double g = -2.0; g <= 2.0; g += 0.25)
        {
            var p1 = ToPx(g, -spanV * 0.5);
            var p2 = ToPx(g, spanV * 0.5);
            if (p1.X >= rect.X + 8 && p1.X <= rect.Right - 8) ctx.DrawLine(gridPen, new(p1.X, rect.Y + 20), new(p1.X, rect.Bottom - 6));
            var h1 = ToPx(-spanX * 0.5, g);
            if (h1.Y >= rect.Y + 20 && h1.Y <= rect.Bottom - 6) ctx.DrawLine(gridPen, new(rect.X + 6, h1.Y), new(rect.Right - 6, h1.Y));
        }

        // Hull bounding box
        double halfL = proj.LengthM * 0.5;
        double halfV = (isSide ? proj.HeightM : proj.WidthM) * 0.5;
        var hullTopLeft = ToPx(-halfL, halfV);
        var hullBotRight = ToPx(halfL, -halfV);
        var hullRect = new Rect(hullTopLeft, hullBotRight);
        ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(40, 88, 166, 255)), hullRect, 4);
        ctx.DrawRectangle(new Pen(new SolidColorBrush(Color.Parse("#58A6FF")), 1.5), hullRect, 4);

        // FLU Axes arrows from body origin
        var origin = ToPx(0, 0);
        ctx.DrawLine(new Pen(Brushes.IndianRed, 1.5), origin, ToPx(Math.Min(0.45, halfL), 0));
        ctx.DrawLine(new Pen(isSide ? Brushes.DodgerBlue : Brushes.LimeGreen, 1.5), origin, ToPx(0, Math.Min(0.35, halfV)));

        // Components + Thrust Arrows
        foreach (var comp in proj.Components)
        {
            double vCoord = isSide ? comp.PositionM.Z : comp.PositionM.Y;
            double vSize = isSide ? Math.Max(0.05, comp.SizeM.Z) : Math.Max(0.05, comp.SizeM.Y);
            double xSize = Math.Max(0.05, comp.SizeM.X);
            var tl = ToPx(comp.PositionM.X - xSize * 0.5, vCoord + vSize * 0.5);
            var br = ToPx(comp.PositionM.X + xSize * 0.5, vCoord - vSize * 0.5);
            var cRect = new Rect(tl, br);
            if (cRect.Width < 10 || cRect.Height < 10)
            {
                var pt = ToPx(comp.PositionM.X, vCoord);
                cRect = new Rect(pt.X - 6, pt.Y - 6, 12, 12);
            }

            bool selected = ws.SelectedComponent?.Id == comp.Id;
            var fill = comp.Category switch
            {
                ComponentCategory.Hull => Color.FromArgb(45, 130, 170, 220),
                ComponentCategory.Thruster => Color.FromArgb(200, 254, 93, 2),
                ComponentCategory.Battery => Color.FromArgb(200, 245, 180, 35),
                ComponentCategory.Imu or ComponentCategory.Gnss or ComponentCategory.Lidar or ComponentCategory.Camera or ComponentCategory.Sonar => Color.FromArgb(200, 64, 196, 160),
                _ => Color.FromArgb(180, 160, 170, 190)
            };
            ctx.FillRectangle(new SolidColorBrush(fill), cRect, 2);
            ctx.DrawRectangle(new Pen(selected ? Brushes.White : new SolidColorBrush(Color.Parse("#8B949E")), selected ? 2.2 : 1.0), cRect, 2);

            if (comp.IsEnabled && comp.Category == ComponentCategory.Thruster && comp.Thruster is { } t)
            {
                double len = EngineeringMath.Length(t.DirectionFlu);
                if (len > 1e-6)
                {
                    double arrowScale = Math.Min(0.45, Math.Max(0.12, t.MaxForwardThrustN / 90.0));
                    double dx = t.DirectionFlu.X / len * arrowScale;
                    double dv = (isSide ? t.DirectionFlu.Z : t.DirectionFlu.Y) / len * arrowScale;
                    var p0 = ToPx(comp.PositionM.X, vCoord);
                    var p1 = ToPx(comp.PositionM.X + dx, vCoord + dv);
                    ctx.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#FE5D02")), 2.2), p0, p1);
                    ctx.DrawEllipse(new SolidColorBrush(Color.Parse("#FE5D02")), null, p1, 3, 3);
                }
            }
        }

        // Live Center of Gravity (CG) crosshair
        if (rep.MassAndInertia.IsValid)
        {
            var cg = rep.MassAndInertia.CenterOfMassM;
            var cgPx = ToPx(cg.X, isSide ? cg.Z : cg.Y);
            var cgPen = new Pen(new SolidColorBrush(Color.Parse("#FACC15")), 2.0);
            ctx.DrawEllipse(null, cgPen, cgPx, 6.5, 6.5);
            ctx.DrawLine(cgPen, new(cgPx.X - 10, cgPx.Y), new(cgPx.X + 10, cgPx.Y));
            ctx.DrawLine(cgPen, new(cgPx.X, cgPx.Y - 10), new(cgPx.X, cgPx.Y + 10));
        }

        // Header label with dimensions and CG readout
        string hdr = isSide
            ? $"SIDE (FLU +X Fwd, +Z Up)  L={proj.LengthM:0.##}m × H={proj.HeightM:0.##}m"
            : $"TOP (FLU +X Fwd, +Y Port)  L={proj.LengthM:0.##}m × W={proj.WidthM:0.##}m  |  CG=({rep.MassAndInertia.CenterOfMassM.X:0.##}, {rep.MassAndInertia.CenterOfMassM.Y:0.##}, {rep.MassAndInertia.CenterOfMassM.Z:0.##}) m";
        var ft = new FormattedText(hdr, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, new SolidColorBrush(Color.Parse("#C9D1D9")));
        ctx.DrawText(ft, new Point(rect.X + 8, rect.Y + 4));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Workspace is not { } ws) return;
        var pos = e.GetPosition(this);
        bool inTop = _topRect.Contains(pos), inSide = _sideRect.Contains(pos);
        if (!inTop && !inSide) return;

        var rect = inSide ? _sideRect : _topRect;
        double scale = inSide ? _sideScale : _topScale;
        double cx = rect.X + rect.Width * 0.5, cy = rect.Y + rect.Height * 0.54;

        // Hit-test nearest component (prefer non-Hull so small parts on top of hull are easily picked)
        EngineeringComponent? hit = null;
        double bestDist = 18.0;
        foreach (var comp in ws.Project.Components.OrderBy(c => c.Category == ComponentCategory.Hull ? 1 : 0))
        {
            double px = cx + comp.PositionM.X * scale;
            double py = cy - (inSide ? comp.PositionM.Z : comp.PositionM.Y) * scale;
            double d = Math.Sqrt((pos.X - px) * (pos.X - px) + (pos.Y - py) * (pos.Y - py));
            if (d < bestDist)
            {
                bestDist = d;
                hit = comp;
            }
        }
        if (hit is not null)
        {
            ws.SelectComponentById(hit.Id);
            if (!hit.IsLocked)
            {
                _draggingId = hit.Id;
                _draggingSide = inSide;
                e.Pointer.Capture(this);
            }
            InvalidateVisual();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_draggingId is null || Workspace is not { } ws) return;
        var comp = ws.Project.Components.FirstOrDefault(c => c.Id == _draggingId);
        if (comp is null || comp.IsLocked) return;

        var pos = e.GetPosition(this);
        var rect = _draggingSide ? _sideRect : _topRect;
        double scale = Math.Max(10.0, _draggingSide ? _sideScale : _topScale);
        double cx = rect.X + rect.Width * 0.5, cy = rect.Y + rect.Height * 0.54;
        double xM = (pos.X - cx) / scale;
        double vM = (cy - pos.Y) / scale;

        if (_draggingSide) ws.MoveComponentFromCanvas(comp.Id, xM, comp.PositionM.Y, vM);
        else ws.MoveComponentFromCanvas(comp.Id, xM, vM, comp.PositionM.Z);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_draggingId is not null)
        {
            _draggingId = null;
            e.Pointer.Capture(null);
        }
    }
}
