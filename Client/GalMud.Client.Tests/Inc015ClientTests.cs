using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>INC-015 client tests (T89-T91): chart windows, the chart's geometry, and the Stellar Cartography view.</summary>
public sealed class Inc015ClientTests
{
    private const double Au = 149_597_870.7;

    private static LayoutHost Load(string script)
    {
        var host = new LayoutHost();
        host.Load(script, "test.lua");
        return host;
    }

    // The home system's shape: a planet at 1 AU with a moon, two gates on it and a station over the moon.
    private static readonly ChartBody Star = new("body:1", "star", "Home", null, 0, 0, 0, 696_000);
    private static readonly ChartBody Planet = new("body:2", "planet", "Home I", "body:1", Au, 0, 0, 6_371);
    private static readonly ChartBody Moon = new("body:3", "moon", "Home I-a", "body:2", Au + 384_400, 0, 0, 1_737);
    private static readonly ChartBody Station = new("body:4", "station", "Home I-a Orbital", "body:3", Au + 384_400, 2_237, 0, 1);
    private static readonly ChartBody GateA = new("body:5", "gate", "Gate A", "body:2", Au, 100_000, 0, 0.5);
    private static readonly ChartBody GateB = new("body:6", "gate", "Gate B", "body:2", Au, -100_000, 5_000, 0.5);
    private static readonly ChartBody[] Home = { Star, Planet, Moon, Station, GateA, GateB };

    private static double Length(ChartPoint p) => Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);

    [Fact]
    public void T89_SetChart_TakesTheDocumentedTable_AndNamesBadFields()
    {
        using var host = Load(
            """
            view{ id = 'cartography', feeds = { 'ch1', 'nav' } }
            window{ id = 'chart', kind = 'chart', view = 'cartography' }
            window{ id = 'text' }
            set_chart('chart', { projection = '2d', focus = 'body:2',
              bodies = { { id = 'body:1', kind = 'star', name = 'Home', x = 0, y = 0, z = 0, radius_km = 696000 },
                         { id = 'body:2', kind = 'planet', name = 'Home I', parent = 'body:1', x = 1.5e8, y = 0, z = 0 } },
              markers = { { x = 1, y = 2, z = 3, label = 'you', style = 'self' }, { x = 4, y = 5, z = 6 } } })
            """);
        var window = host.Windows.Single(w => w.Id == "chart");
        Assert.Equal(WindowKind.Chart, window.Kind);
        Assert.Equal("cartography", window.View);
        var chart = window.Chart!;
        Assert.Equal(ChartData.Plan, chart.Projection);
        Assert.Equal("body:2", chart.Focus);
        Assert.Equal(new ChartBody("body:2", "planet", "Home I", "body:1", 1.5e8, 0, 0), chart.Bodies[1]);
        Assert.Equal(696_000, chart.Bodies[0].RadiusKm);
        Assert.Null(chart.Bodies[0].ParentId);
        Assert.Equal(new ChartMarker(1, 2, 3, "you", "self"), chart.Markers[0]);
        Assert.Equal(new ChartMarker(4, 5, 6, "", "contact"), chart.Markers[1]);

        // Projection defaults to 3D.
        using (var plain = Load("window{ id = 'c', kind = 'chart' } set_chart('c', {})"))
            Assert.Equal(ChartData.Angled, plain.Windows[0].Chart!.Projection);

        foreach (var (call, expected) in new[]
                 {
                     ("set_chart('text', {})", "not a chart"),
                     ("set_chart('chart', { projection = 'iso' })", "projection"),
                     ("set_chart('chart', { focus = 3 })", "focus"),
                     ("set_chart('chart', { bodies = { { x = 0, y = 0, z = 0 } } })", "'id'"),
                     ("set_chart('chart', { bodies = { { id = 'body:1', x = 0, y = 0 } } })", "'z'"),
                     ("set_chart('chart', { markers = { { x = 'a', y = 0, z = 0 } } })", "'x'"),
                     ("set_chart('chart', nil)", "table"),
                 })
        {
            using var bad = new LayoutHost();
            var ex = Assert.Throws<LayoutException>(() => bad.Load("window{ id = 'chart', kind = 'chart' } window{ id = 'text' } " + call, "bad.lua"));
            Assert.Contains(expected, ex.Message);
        }
    }

    [Fact]
    public void T90_Scene_FollowsTheOrbitalChart()
    {
        var self = new ChartMarker(GateA.X + 20, GateA.Y, 0, "you", "self");
        var data = new ChartData(ChartData.Angled, null, Home, new[] { self });

        // The star's chart: only its children, the planet alone, at the log scale's edge region.
        var system = ChartScene.Build(data, null);
        Assert.Equal(Star, system.Centre);
        Assert.Null(system.Up);
        Assert.Equal(new[] { Planet }, system.Bodies.Select(b => b.Body));
        Assert.True(system.Bodies[0].HasChildren);
        Assert.Equal(Au, system.MinKm, 3);
        Assert.Equal(Au * 1.1, system.MaxKm, 3);
        Assert.Equal(Math.Log(2) / Math.Log(2.1), Length(system.Bodies[0].At), 9);
        Assert.Single(system.Markers); // the ship, near the planet, is on the star's chart too

        // The planet's chart: its moon and gates, log radii from the nearest orbit (the gates) to the farthest (the moon).
        var local = ChartScene.Build(data, Planet.Id);
        Assert.Equal(Planet, local.Centre);
        Assert.Equal(Star, local.Up);
        Assert.Equal(new[] { Moon, GateA, GateB }, local.Bodies.Select(b => b.Body));
        Assert.Equal(100_000, local.MinKm, 6);
        Assert.Equal(384_400, local.MaxKm, 6);
        Assert.Equal(1, Length(local.Bodies.Single(b => b.Body == Moon).At), 9);
        Assert.Equal(Math.Log(2) / Math.Log(1 + 3.844), Length(local.Bodies.Single(b => b.Body == GateA).At), 9);
        Assert.True(local.Bodies.Single(b => b.Body == Moon).HasChildren);
        Assert.False(local.Bodies.Single(b => b.Body == GateA).HasChildren);
        // Gate B is off the grid plane: its ring passes under it, through the foot of its drop line.
        var gateB = local.Bodies.Single(b => b.Body == GateB);
        Assert.True(gateB.At.Z > 0);
        Assert.Equal(Math.Sqrt(gateB.At.X * gateB.At.X + gateB.At.Y * gateB.At.Y), gateB.RingRadius, 12);
        Assert.True(gateB.RingRadius < Length(gateB.At));
        // Gate A is straight along +Y from the planet; the ship 20 km past it sits just outside it.
        Assert.Equal(0, local.Bodies.Single(b => b.Body == GateA).At.X, 12);
        var ship = local.Markers.Single();
        Assert.Equal(100_000.002, ship.RangeKm, 0);

        // A moon with a station focuses the moon; a leaf (the station, a gate) shows its parent's chart.
        Assert.Equal(new[] { Station }, ChartScene.Build(data, Moon.Id).Bodies.Select(b => b.Body));
        Assert.Equal(Moon, ChartScene.Build(data, Station.Id).Centre);
        Assert.Equal(Planet, ChartScene.Build(data, GateA.Id).Centre);
        Assert.Equal(Star, ChartScene.Build(data, "body:99").Centre);

        // Markers far beyond the chart are counted, not drawn: from the moon's chart, the star is 1 AU off.
        var far = new ChartData(ChartData.Angled, Moon.Id, Home, new[] { self, new ChartMarker(0, 0, 0, "far", "bookmark") });
        var moonScene = ChartScene.Build(far, Moon.Id);
        Assert.Equal(2, moonScene.OffChart);
        Assert.Empty(moonScene.Markers);

        // 2D is the plan view (+X right, +Y up); 3D turns and tilts.
        var p = new ChartPoint(0.3, 0.5, 0.2);
        Assert.Equal((0.3, 0.5), ChartScene.Project(p, 0, 0));
        var (x, y) = ChartScene.Project(p, Math.PI / 2, 0);
        Assert.Equal(-0.5, x, 12);
        Assert.Equal(0.3, y, 12);
        Assert.Equal(0.2, ChartScene.Project(p with { X = 0, Y = 0 }, 0, Math.PI / 2).Y, 12);

        // No bodies at all: markers set the scale around the origin.
        var bare = ChartScene.Build(new ChartData(ChartData.Plan, null, Array.Empty<ChartBody>(), new[] { self }), null);
        Assert.Null(bare.Centre);
        Assert.Single(bare.Markers);
    }

    [Fact]
    public void T90_Presentation_LayoutSetsStartingValues_PilotChangesStay()
    {
        var view = new ChartPresentation();
        Assert.Null(view.Scene);
        view.Apply(new ChartData(ChartData.Angled, null, Home, Array.Empty<ChartMarker>()));
        Assert.Equal(Star, view.Scene!.Centre);

        // Clicking a body with children focuses it; the centre steps back out; a leaf does nothing.
        Assert.True(view.Click(Planet.Id));
        Assert.Equal(Planet, view.Scene!.Centre);
        Assert.False(view.Click(GateA.Id));
        Assert.True(view.Click(Moon.Id));
        Assert.Equal(Moon, view.Scene!.Centre);
        Assert.True(view.Click(Moon.Id));
        Assert.Equal(Planet, view.Scene!.Centre);

        // The pilot's projection, rotation and focus survive the layout's next push with the same values...
        view.Rotate(1, 5);
        Assert.Equal(ChartPresentation.MaxTilt, view.Tilt);
        view.ToggleProjection();
        view.Apply(new ChartData(ChartData.Angled, null, Home, Array.Empty<ChartMarker>()));
        Assert.Equal(ChartData.Plan, view.Projection);
        Assert.Equal((0.0, 0.0), view.Pose); // the plan view is straight down, whatever the rotation
        Assert.Equal(Planet, view.Scene!.Centre);
        view.Rotate(1, 0); // no rotation in the plan view
        view.ToggleProjection();
        Assert.Equal(ChartPresentation.DefaultAzimuth + 1, view.Azimuth, 12);

        // ...until the layout sends a different value.
        view.Apply(new ChartData(ChartData.Plan, Moon.Id, Home, Array.Empty<ChartMarker>()));
        Assert.Equal(ChartData.Plan, view.Projection);
        Assert.Equal(Moon, view.Scene!.Centre);

        view.ZoomBy(100);
        Assert.Equal(ChartPresentation.MaxZoom, view.Zoom);
        view.Reset();
        Assert.Equal(1, view.Zoom);
        Assert.Equal(ChartPresentation.DefaultTilt, view.Tilt);
    }

    [Fact]
    public async Task T91_DefaultLayout_StellarCartography()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        await using var server = new FakeServer(command => command switch
        {
            "BOOKMARKS" => """
                           {"cmd":"bookmarks","ok":true,"bookmarks":[
                             {"index":9,"id":"bookmark:7","name":"home","km":[149597870.7,100020,0],"rangeKm":0.0,"bearing":0,"pitch":0}]}
                           """,
            _ => """{"cmd":"where","ok":true}""",
        });
        await using var session = ClientSession.FromLayoutFile(path);
        await session.AttachAsync(server.Connection, "fake");
        Assert.Equal(new[] { "ch1", "nav" }, session.Layout.Views.Single(v => v.Id == "cartography").Feeds);
        Assert.Contains(session.Layout.Buttons, b => b.View == "cartography" && b.Command == "BOOKMARKS");
        var chart = session.Layout.Windows.Single(w => w.Id == "chart");
        var system = session.Layout.Windows.Single(w => w.Id == "system");
        Assert.Equal(("cartography", WindowKind.Chart), (chart.View, chart.Kind));
        Assert.Equal("cartography", system.View);

        await server.PushAsync("""
            {"feed":"ch1","system":{"id":3,"name":"Home"},"objects":[
              {"index":1,"id":"body:1","kind":"star","name":"Home","km":[0,0,0],"radiusKm":696000},
              {"index":2,"id":"body:2","kind":"planet","name":"Home I","parent":"body:1","km":[149597870.7,0,0],"radiusKm":6371},
              {"index":3,"id":"body:5","kind":"gate","name":"Gate A","parent":"body:2","km":[149597870.7,100000,0],"radiusKm":0.5},
              {"index":4,"id":"body:3","kind":"moon","name":"Home I-a","parent":"body:2","km":[149982270.7,0,0],"radiusKm":1737},
              {"index":5,"id":"beacon:1","kind":"beacon","km":[149597870.7,100010,0]}]}
            """);
        await server.PushAsync("""{"feed":"nav","time":1,"km":[149597870.7,100030,0],"alert":"green","order":null,"phase":"idle","speedMs":0,"facing":[1,0,0],"cas":{"engaged":false,"warnings":0},"hullStress":0,"flipAndBurn":false}""");
        await session.ExecuteAsync("BOOKMARKS"); // a reply after the pushes: they have been handled

        var data = chart.Chart!;
        Assert.Equal(ChartData.Angled, data.Projection);
        Assert.Equal(new[] { "body:1", "body:2", "body:5", "body:3" }, data.Bodies.Select(b => b.Id));
        Assert.Equal("body:2", data.Bodies.Single(b => b.Id == "body:5").ParentId);
        Assert.Equal(new[] { "beacon", "bookmark", "self" }, data.Markers.Select(m => m.Style));
        Assert.Equal(new ChartMarker(149597870.7, 100030, 0, "you", "self"), data.Markers[2]);
        Assert.Equal("home", data.Markers[1].Label);

        // The list: the system, then each body under what it orbits, then Channel 1 ships and beacons.
        var lines = system.Entries;
        Assert.StartsWith("System: Home", lines[0].Text);
        Assert.Equal(new[] { "body:1", "body:2", "body:5", "body:3", "beacon:1" }, lines.Skip(1).Select(l => l.ObjectId));
        Assert.Contains("    Gate A", lines[3].Text);
        Assert.Contains("orbit 100000.0 km", lines[3].Text);
        Assert.Contains("30.0 km", lines[3].Text); // range from the ship
        Assert.Contains("orbit 1.000 AU", lines[2].Text);
        Assert.Contains("(unidentified)", lines[5].Text);
        Assert.Equal("WARPTO body:5", session.Layout.Pick("system", 4, "Warp to > Default"));
        Assert.DoesNotContain(session.Log.Entries, e => e.Kind == LogKind.Client && e.Text.Contains("rror"));
    }
}
