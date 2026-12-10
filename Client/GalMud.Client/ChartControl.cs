using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using GalMud.Client.Core;

namespace GalMud.Client;

/// <summary>
/// Draws a layout chart window (INC-015), after GalaxyGen11's orbital chart: the focus body at the centre, its
/// children on orbit rings, distances on a log scale, in plan (2D) or angled (3D). Drag rotates the 3D view, the
/// wheel zooms, clicking a body with children focuses it and clicking the centre steps back out. The 2D/3D box
/// switches projection. All of this is presentation only (<see cref="ChartPresentation"/>).
/// </summary>
public sealed class ChartControl : Control
{
    private const double HitRadius = 10;
    private static readonly Typeface Face = new("Cascadia Mono, Consolas, Menlo, monospace");
    private static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(16, 20, 28));
    private static readonly IBrush Caption = new SolidColorBrush(Color.FromRgb(130, 150, 175));
    private static readonly IBrush LabelBack = new SolidColorBrush(Color.FromArgb(0xda, 16, 22, 33));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromArgb(0x55, 59, 83, 102)), 0.65);
    private static readonly IPen DropPen = new Pen(new SolidColorBrush(Color.FromArgb(0x80, 160, 170, 190)), 0.7, new DashStyle(new double[] { 2, 3 }, 0));

    private readonly ChartPresentation _view = new();
    private readonly List<(string Id, Point At)> _hits = new();
    private Rect _toggle;
    private Point? _dragFrom;
    private bool _dragged;

    public ChartControl()
    {
        ClipToBounds = true;
        MinHeight = 260;
        Focusable = true;
        PointerWheelChanged += (_, e) =>
        {
            _view.ZoomBy(Math.Pow(1.2, e.Delta.Y));
            InvalidateVisual();
            e.Handled = true;
        };
        PointerPressed += (_, e) =>
        {
            _dragFrom = e.GetPosition(this);
            _dragged = false;
        };
        PointerMoved += (_, e) =>
        {
            if (_dragFrom is not { } from) return;
            var at = e.GetPosition(this);
            if (!_dragged && Math.Abs(at.X - from.X) + Math.Abs(at.Y - from.Y) < 4) return;
            _dragged = true;
            _view.Rotate((at.X - from.X) * 0.01, (at.Y - from.Y) * 0.01);
            _dragFrom = at;
            InvalidateVisual();
        };
        PointerReleased += (_, e) =>
        {
            var at = e.GetPosition(this);
            if (_dragFrom is not null && !_dragged) Click(at);
            _dragFrom = null;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Home) _view.Reset();
            else if (e.Key is Key.Add or Key.OemPlus) _view.ZoomBy(1.2);
            else if (e.Key is Key.Subtract or Key.OemMinus) _view.ZoomBy(1 / 1.2);
            else return;
            InvalidateVisual();
            e.Handled = true;
        };
    }

    /// <summary>What the layout set; set on the UI thread.</summary>
    public ChartData? Data
    {
        get => _view.Data;
        set
        {
            if (value is not null) _view.Apply(value);
            InvalidateVisual();
        }
    }

    private void Click(Point at)
    {
        if (_toggle.Contains(at))
        {
            _view.ToggleProjection();
            InvalidateVisual();
            return;
        }
        var hit = _hits.Select(h => (h.Id, D: Math.Pow(h.At.X - at.X, 2) + Math.Pow(h.At.Y - at.Y, 2)))
            .Where(h => h.D <= HitRadius * HitRadius).OrderBy(h => h.D).Select(h => h.Id).FirstOrDefault();
        if (hit is not null && _view.Click(hit)) InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Background, bounds);
        _hits.Clear();
        _toggle = default;
        if (bounds.Width < 40 || bounds.Height < 40) return;
        if (_view.Scene is not { } scene)
        {
            Text(context, "No chart data yet (log on to subscribe to Channel 1).", new Point(8, 8), Caption);
            return;
        }

        var centre = new Point(bounds.Width / 2, bounds.Height * 0.52);
        var span = Math.Min(bounds.Width * 0.41, bounds.Height * 0.45) * _view.Zoom;
        var (az, tilt) = _view.Pose;
        Point Screen(ChartPoint p)
        {
            var (x, y) = ChartScene.Project(p, az, tilt);
            return new Point(centre.X + x * span, centre.Y - y * span);
        }

        // Faint reference rings at the chart's edge and halfway, on the grid plane through the centre.
        Ring(context, Screen, 1, GridPen);
        Ring(context, Screen, 0.5, GridPen);

        foreach (var b in scene.Bodies.OrderBy(b => b.OrbitKm))
        {
            var colour = ColourOf(b.Body.Kind);
            Ring(context, Screen, b.RingRadius, new Pen(new SolidColorBrush(colour, 0.35), b.Body.Kind == "gate" ? 0.7 : 0.8,
                b.Body.Kind == "gate" ? new DashStyle(new double[] { 2, 5 }, 0) : null));
            var at = Screen(b.At);
            if (Math.Abs(b.At.Z) > 1e-6) context.DrawLine(DropPen, Screen(b.At with { Z = 0 }), at);
            context.DrawEllipse(new SolidColorBrush(colour), null, at, b.HasChildren ? 4.5 : 3, b.HasChildren ? 4.5 : 3);
            Label(context, b.Body.Name.Length > 0 ? b.Body.Name : b.Body.Id, new Point(at.X + 8, at.Y - 9), new SolidColorBrush(colour), bounds.Width);
            _hits.Add((b.Body.Id, at));
        }

        foreach (var m in scene.Markers)
        {
            var at = Screen(m.At);
            if (Math.Abs(m.At.Z) > 1e-6) context.DrawLine(DropPen, Screen(m.At with { Z = 0 }), at);
            DrawMarker(context, m.Marker.Style, at);
            if (m.Marker.Label.Length > 0) Label(context, m.Marker.Label, new Point(at.X + 8, at.Y + 4), BrushFor(m.Marker.Style), bounds.Width);
        }

        // The centre body, with a glow, as in GalaxyGen11.
        var centreColour = scene.Centre is { } c ? ColourOf(c.Kind) : Colors.White;
        var glow = new RadialGradientBrush
        {
            GradientStops = { new GradientStop(Color.FromArgb(0xdb, centreColour.R, centreColour.G, centreColour.B), 0), new GradientStop(Color.FromArgb(0, centreColour.R, centreColour.G, centreColour.B), 1) },
        };
        context.DrawEllipse(glow, null, centre, 24, 24);
        context.DrawEllipse(new SolidColorBrush(centreColour), null, centre, 5, 5);
        if (scene.Centre is { } cb)
        {
            Label(context, cb.Name.Length > 0 ? cb.Name : cb.Id, new Point(centre.X + 9, centre.Y + 16), new SolidColorBrush(centreColour), bounds.Width);
            _hits.Add((cb.Id, centre));
        }

        // Caption, projection toggle and hints.
        var title = scene.Centre is { } t ? (scene.Up is null ? $"{NameOf(t)} system" : $"{NameOf(t)} ({t.Kind})") : "Chart";
        Text(context, $"{title}   log radius {FormatKm(scene.MinKm)} to {FormatKm(scene.MaxKm)}", new Point(8, 6), Caption);
        var toggleText = _view.Projection == ChartData.Angled ? "[3D] 2D" : "3D [2D]";
        var toggle = Formatted(toggleText, Caption);
        _toggle = new Rect(bounds.Width - toggle.Width - 14, 4, toggle.Width + 8, toggle.Height + 4);
        context.DrawRectangle(null, new Pen(Caption, 0.8), _toggle);
        context.DrawText(toggle, new Point(_toggle.X + 4, _toggle.Y + 2));
        var hint = (_view.Projection == ChartData.Angled ? "drag to rotate · " : "") + "wheel to zoom · click a body to focus"
                   + (scene.Up is null ? "" : $" · click the centre for {NameOf(scene.Up)}");
        if (scene.OffChart > 0) hint = $"{scene.OffChart} marker(s) beyond the chart · " + hint;
        Text(context, hint, new Point(8, bounds.Height - 18), Caption);
    }

    private static string NameOf(ChartBody b) => b.Name.Length > 0 ? b.Name : b.Id;

    private static void Ring(DrawingContext context, Func<ChartPoint, Point> screen, double radius, IPen pen)
    {
        if (radius <= 0) return;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            for (var i = 0; i <= 96; i++)
            {
                var a = i * Math.PI / 48;
                var p = screen(new ChartPoint(radius * Math.Cos(a), radius * Math.Sin(a), 0));
                if (i == 0) ctx.BeginFigure(p, false);
                else ctx.LineTo(p);
            }
            ctx.EndFigure(false);
        }
        context.DrawGeometry(null, pen, g);
    }

    private static void DrawMarker(DrawingContext context, string style, Point at)
    {
        var brush = BrushFor(style);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            if (style == "self")
            {
                ctx.BeginFigure(new Point(at.X, at.Y - 7), true);
                ctx.LineTo(new Point(at.X + 6, at.Y + 5));
                ctx.LineTo(new Point(at.X - 6, at.Y + 5));
            }
            else if (style == "bookmark")
            {
                ctx.BeginFigure(new Point(at.X, at.Y - 5), true);
                ctx.LineTo(new Point(at.X + 5, at.Y));
                ctx.LineTo(new Point(at.X, at.Y + 5));
                ctx.LineTo(new Point(at.X - 5, at.Y));
            }
            else
            {
                ctx.BeginFigure(new Point(at.X - 3, at.Y - 3), true);
                ctx.LineTo(new Point(at.X + 3, at.Y - 3));
                ctx.LineTo(new Point(at.X + 3, at.Y + 3));
                ctx.LineTo(new Point(at.X - 3, at.Y + 3));
            }
            ctx.EndFigure(true);
        }
        context.DrawGeometry(brush, null, g);
    }

    // GalaxyGen11's orbit colours, plus the star and stations.
    private static Color ColourOf(string kind) => kind switch
    {
        "star" => Color.FromRgb(0xff, 0xd2, 0x8a),
        "planet" => Color.FromRgb(0x9d, 0xc3, 0xde),
        "moon" => Color.FromRgb(0xc5, 0xc6, 0xde),
        "gate" => Color.FromRgb(0x83, 0xcb, 0xb8),
        "station" => Color.FromRgb(0xda, 0xc0, 0xa2),
        _ => Color.FromRgb(0xb9, 0xbb, 0xc6),
    };

    private static IBrush BrushFor(string style) => style switch
    {
        "self" => Brushes.Cyan,
        "bookmark" => Brushes.Gold,
        "beacon" => Brushes.Orange,
        "ship" => Brushes.LightGreen,
        _ => Brushes.OrangeRed,
    };

    private static string FormatKm(double km) =>
        km >= 1e6 ? $"{km / 149_597_870.7:0.###} AU" : km >= 1 ? $"{km:#,0} km" : $"{km * 1000:0} m";

    private static FormattedText Formatted(string text, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 11, brush);

    private static void Text(DrawingContext context, string text, Point at, IBrush brush) =>
        context.DrawText(Formatted(text, brush), at);

    /// <summary>A label on a dark plate, kept inside the chart, as GalaxyGen11 does.</summary>
    private static void Label(DrawingContext context, string text, Point at, IBrush brush, double width)
    {
        var f = Formatted(text, brush);
        var x = Math.Clamp(at.X, 4, Math.Max(4, width - f.Width - 8));
        context.FillRectangle(LabelBack, new Rect(x - 3, at.Y - 1, f.Width + 6, f.Height + 2));
        context.DrawText(f, new Point(x, at.Y));
    }
}
