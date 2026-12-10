namespace GalMud.Client.Core;

/// <summary>A body on a chart (INC-015): a Channel 1 object, star-centred km, and the id of the body it orbits.</summary>
public sealed record ChartBody(string Id, string Kind, string Name, string? ParentId, double X, double Y, double Z, double? RadiusKm = null);

/// <summary>A marker on a chart, star-centred km: the ship, a bookmark, another ship. <see cref="Style"/> picks its look.</summary>
public sealed record ChartMarker(double X, double Y, double Z, string Label, string Style);

/// <summary>What a layout puts in a chart window (<c>set_chart</c>). <see cref="Projection"/> is "2d" or "3d".</summary>
public sealed record ChartData(string Projection, string? Focus, IReadOnlyList<ChartBody> Bodies, IReadOnlyList<ChartMarker> Markers)
{
    public const string Plan = "2d";
    public const string Angled = "3d";
}

/// <summary>A point in chart units: 1 is the chart's edge, the farthest orbit shown.</summary>
public readonly record struct ChartPoint(double X, double Y, double Z);

/// <summary>A body as drawn: its scaled position, and the radius of its orbit ring through the foot of its drop line.</summary>
public sealed record SceneBody(ChartBody Body, double OrbitKm, ChartPoint At, double RingRadius, bool HasChildren);

/// <summary>A marker as drawn.</summary>
public sealed record SceneMarker(ChartMarker Marker, double RangeKm, ChartPoint At);

/// <summary>
/// The chart's geometry, after GalaxyGen11's orbital chart (<c>app/wwwroot/chart.js</c>, <c>orbits</c>): centred on a
/// focus body, showing its direct children, with distances from the centre on a log scale between the nearest
/// (<see cref="MinKm"/>) and farthest (<see cref="MaxKm"/>) child orbit. Pure: the desktop control and galmud-cli draw it.
/// </summary>
public sealed record ChartScene(ChartBody? Centre, ChartBody? Up, double MinKm, double MaxKm,
    IReadOnlyList<SceneBody> Bodies, IReadOnlyList<SceneMarker> Markers, int OffChart)
{
    /// <summary>A marker further out than this, in chart units, is counted off the chart instead of drawn.</summary>
    public const double MarkerLimit = 1.15;

    /// <summary>
    /// Lays out <paramref name="data"/> around <paramref name="focusId"/>. A focus that names no body, or none, is the
    /// root (the star). A focus with no children shows its parent's chart instead, as GalaxyGen11 does for a moon.
    /// </summary>
    public static ChartScene Build(ChartData data, string? focusId)
    {
        var byId = new Dictionary<string, ChartBody>(StringComparer.Ordinal);
        foreach (var b in data.Bodies) byId.TryAdd(b.Id, b);
        var children = data.Bodies.Where(b => b.ParentId is { } p && byId.ContainsKey(p))
            .ToLookup(b => b.ParentId!, StringComparer.Ordinal);

        var centre = focusId is { } f && byId.TryGetValue(f, out var chosen) ? chosen : Root(data.Bodies, byId);
        while (centre is { ParentId: { } up } && !children[centre.Id].Any() && byId.TryGetValue(up, out var parent))
            centre = parent;

        var (cx, cy, cz) = centre is null ? (0.0, 0.0, 0.0) : (centre.X, centre.Y, centre.Z);
        var shown = centre is null ? new List<ChartBody>() : children[centre.Id].ToList();
        var orbits = shown.Select(b => Distance(b.X - cx, b.Y - cy, b.Z - cz)).Where(d => d > 0).ToList();
        var markerRanges = data.Markers.Select(m => Distance(m.X - cx, m.Y - cy, m.Z - cz)).Where(d => d > 0).ToList();
        // With no children (a lone star, or no bodies at all), the markers set the scale.
        var basis = orbits.Count > 0 ? orbits : markerRanges;
        var min = Math.Max(1, basis.Count > 0 ? basis.Min() : 1);
        var max = Math.Max(min * 1.1, basis.Count > 0 ? basis.Max() : 1);
        var logMax = Math.Log(1 + max / min);

        ChartPoint Scale(double x, double y, double z)
        {
            var d = Distance(x, y, z);
            if (d == 0) return new ChartPoint(0, 0, 0);
            var k = Math.Log(1 + d / min) / (logMax * d);
            return new ChartPoint(x * k, y * k, z * k);
        }

        var bodies = shown.Select(b =>
        {
            var at = Scale(b.X - cx, b.Y - cy, b.Z - cz);
            return new SceneBody(b, Distance(b.X - cx, b.Y - cy, b.Z - cz), at, Math.Sqrt(at.X * at.X + at.Y * at.Y),
                children[b.Id].Any());
        }).ToList();

        var markers = new List<SceneMarker>();
        var off = 0;
        foreach (var m in data.Markers)
        {
            var at = Scale(m.X - cx, m.Y - cy, m.Z - cz);
            if (Distance(at.X, at.Y, at.Z) > MarkerLimit) off++;
            else markers.Add(new SceneMarker(m, Distance(m.X - cx, m.Y - cy, m.Z - cz), at));
        }

        var upBody = centre?.ParentId is { } pid && byId.TryGetValue(pid, out var p2) ? p2 : null;
        return new ChartScene(centre, upBody, min, max, bodies, markers, off);
    }

    /// <summary>
    /// Projects chart units onto the screen plane as GalaxyGen11 does: turned by <paramref name="azimuth"/> about +Z,
    /// then tilted by <paramref name="tilt"/>. Returns offsets with +Y up; with both angles 0 it is the plan view.
    /// </summary>
    public static (double X, double Y) Project(ChartPoint p, double azimuth, double tilt)
    {
        var (ca, sa, ct, st) = (Math.Cos(azimuth), Math.Sin(azimuth), Math.Cos(tilt), Math.Sin(tilt));
        var u = p.X * ca - p.Y * sa;
        var v = p.X * sa + p.Y * ca;
        return (u, v * ct + p.Z * st);
    }

    private static ChartBody? Root(IReadOnlyList<ChartBody> bodies, Dictionary<string, ChartBody> byId)
    {
        var roots = bodies.Where(b => b.ParentId is null || !byId.ContainsKey(b.ParentId)).ToList();
        return roots.FirstOrDefault(b => b.Kind == "star") ?? roots.FirstOrDefault();
    }

    private static double Distance(double x, double y, double z) => Math.Sqrt(x * x + y * y + z * z);
}

/// <summary>
/// The pilot's local view of a chart (INC-015): projection, focus, rotation and zoom. The layout's projection and
/// focus are starting values; the pilot's changes are presentation only and last until the layout sends a
/// different value. Shared by the desktop control and the tests.
/// </summary>
public sealed class ChartPresentation
{
    /// <summary>GalaxyGen11's starting pose for the angled view.</summary>
    public const double DefaultAzimuth = -0.38, DefaultTilt = 0.67;
    public const double MinZoom = 0.4, MaxZoom = 8, MaxTilt = 1.45;

    private string? _layoutProjection;
    private string? _layoutFocus;
    private bool _focusSet;

    public ChartData? Data { get; private set; }
    public string Projection { get; private set; } = ChartData.Angled;
    public string? Focus { get; private set; }
    public double Azimuth { get; private set; } = DefaultAzimuth;
    public double Tilt { get; private set; } = DefaultTilt;
    public double Zoom { get; private set; } = 1;

    /// <summary>The scene to draw now, or null before the layout has set the chart.</summary>
    public ChartScene? Scene => Data is { } d ? ChartScene.Build(d, Focus) : null;

    /// <summary>Takes new data from the layout. Its projection and focus apply only when they differ from its last ones.</summary>
    public void Apply(ChartData data)
    {
        Data = data;
        if (data.Projection != _layoutProjection)
        {
            _layoutProjection = data.Projection;
            Projection = data.Projection;
        }
        if (!_focusSet || data.Focus != _layoutFocus)
        {
            _focusSet = true;
            _layoutFocus = data.Focus;
            Focus = data.Focus;
        }
    }

    public void ToggleProjection() => Projection = Projection == ChartData.Angled ? ChartData.Plan : ChartData.Angled;

    /// <summary>Focuses a body; null returns to the root.</summary>
    public void FocusOn(string? bodyId) => Focus = bodyId;

    /// <summary>
    /// A click on a body: the centre steps back to its parent; a body with children becomes the focus. Returns
    /// whether the focus changed.
    /// </summary>
    public bool Click(string bodyId)
    {
        if (Scene is not { } scene) return false;
        if (scene.Centre?.Id == bodyId)
        {
            if (scene.Up is null) return false;
            Focus = scene.Up.Id;
            return true;
        }
        if (scene.Bodies.FirstOrDefault(b => b.Body.Id == bodyId) is not { HasChildren: true }) return false;
        Focus = bodyId;
        return true;
    }

    /// <summary>Rotates the angled view; the plan view does not rotate.</summary>
    public void Rotate(double dAzimuth, double dTilt)
    {
        if (Projection != ChartData.Angled) return;
        Azimuth += dAzimuth;
        Tilt = Math.Clamp(Tilt + dTilt, -MaxTilt, MaxTilt);
    }

    public void ZoomBy(double factor) => Zoom = Math.Clamp(Zoom * factor, MinZoom, MaxZoom);

    /// <summary>Returns to the starting pose and zoom (projection and focus stay).</summary>
    public void Reset()
    {
        Azimuth = DefaultAzimuth;
        Tilt = DefaultTilt;
        Zoom = 1;
    }

    /// <summary>The angles to project with: the plan view is straight down.</summary>
    public (double Azimuth, double Tilt) Pose => Projection == ChartData.Angled ? (Azimuth, Tilt) : (0, 0);
}
