using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using GalMud.Client.Core;

namespace GalMud.Client;

/// <summary>
/// Draws a layout plot window: a top-down view of the grid plane centred on the ship, with range rings.
/// +X is to the right and +Y up, as on the system grid. The mouse wheel zooms; zoom is presentation only.
/// </summary>
public sealed class PlotControl : Control
{
    private const double MaxZoom = 200;
    private static readonly Typeface Face = new("Cascadia Mono, Consolas, Menlo, monospace");
    private static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(12, 16, 22));
    private static readonly IPen RingPen = new Pen(new SolidColorBrush(Color.FromRgb(45, 70, 90)), 1);
    private static readonly IPen AxisPen = new Pen(new SolidColorBrush(Color.FromRgb(35, 50, 65)), 1);
    private static readonly IBrush RingText = new SolidColorBrush(Color.FromRgb(90, 130, 160));

    private PlotData? _data;
    private double _zoom = 1;

    public PlotControl()
    {
        ClipToBounds = true;
        MinHeight = 200;
        PointerWheelChanged += OnWheel;
    }

    /// <summary>What to draw; set on the UI thread.</summary>
    public PlotData? Data
    {
        get => _data;
        set
        {
            _data = value;
            InvalidateVisual();
        }
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        _zoom = Math.Clamp(_zoom * Math.Pow(1.25, e.Delta.Y), 1, MaxZoom);
        InvalidateVisual();
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Background, bounds);
        var centre = bounds.Center;
        var radius = Math.Min(bounds.Width, bounds.Height) / 2 - 12;
        if (radius < 10) return;

        context.DrawLine(AxisPen, new Point(centre.X - radius, centre.Y), new Point(centre.X + radius, centre.Y));
        context.DrawLine(AxisPen, new Point(centre.X, centre.Y - radius), new Point(centre.X, centre.Y + radius));
        Text(context, "+X", new Point(centre.X + radius - 16, centre.Y + 2), RingText);
        Text(context, "+Y", new Point(centre.X + 4, centre.Y - radius), RingText);

        if (_data is not { } data)
        {
            Text(context, "No grid data yet (log on to subscribe).", new Point(8, 8), RingText);
            return;
        }

        var visibleKm = data.RangeKm / _zoom;
        var kmToPx = radius / visibleKm;
        for (var i = 1; i <= 4; i++)
        {
            var r = radius * i / 4;
            context.DrawEllipse(null, RingPen, centre, r, r);
            Text(context, FormatKm(visibleKm * i / 4), new Point(centre.X + r * 0.71 + 2, centre.Y - r * 0.71 - 14), RingText);
        }

        foreach (var p in data.Points.OrderBy(p => p.Style == "self"))
        {
            var at = new Point(centre.X + p.X * kmToPx, centre.Y - p.Y * kmToPx);
            if (Math.Abs(p.X) > visibleKm || Math.Abs(p.Y) > visibleKm) continue;
            var brush = BrushFor(p.Style);
            if (p.Style == "self")
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(at.X, at.Y - 7), true);
                    ctx.LineTo(new Point(at.X + 6, at.Y + 5));
                    ctx.LineTo(new Point(at.X - 6, at.Y + 5));
                    ctx.EndFigure(true);
                }
                context.DrawGeometry(brush, null, g);
            }
            else
            {
                context.DrawEllipse(brush, null, at, 4, 4);
            }
            if (p.Label.Length > 0) Text(context, p.Label, new Point(at.X + 6, at.Y - 7), brush);
        }

        Text(context, $"zoom x{_zoom:0.##} (mouse wheel)", new Point(8, bounds.Height - 18), RingText);
    }

    private static IBrush BrushFor(string style) => style switch
    {
        "self" => Brushes.Cyan,
        "beacon" => Brushes.Orange,
        "ship" => Brushes.LightGreen,
        "contact" => Brushes.OrangeRed,
        _ => Brushes.LightGray,
    };

    private static string FormatKm(double km) => km >= 10 ? $"{km:0} km" : km >= 1 ? $"{km:0.#} km" : $"{km * 1000:0} m";

    private static void Text(DrawingContext context, string text, Point at, IBrush brush) =>
        context.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 11, brush), at);
}
