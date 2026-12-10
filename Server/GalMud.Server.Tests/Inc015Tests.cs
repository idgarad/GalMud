using System.Text.Json;
using GalMud.Client.Core;
using GalMud.Server.Tests.Infrastructure;
using GalMud.Server.World;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-015 tests against the real server (T88): the CH1 feed, and the default layout's Stellar Cartography view
/// filled from it. Client-only tests are in Client/GalMud.Client.Tests. Test IDs match docs/work.md.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc015Tests : GameTestBase
{
    public Inc015Tests(PostgresFixture db) : base(db) { }

    private static async Task<List<JsonElement>> CollectAsync(GameClient client, string feed, TimeSpan window)
    {
        var until = DateTime.UtcNow + window;
        var got = new List<JsonElement>();
        while (DateTime.UtcNow < until)
        {
            var next = await client.NextFeedAsync(until - DateTime.UtcNow);
            if (next is not { } message) break;
            if (message.GetProperty("channel").GetString() == feed) got.Add(message.GetProperty("data")); // ADR 006 envelope
        }
        return got;
    }

    // A field the server has no value for is sent as null.
    private static bool Missing(JsonElement e, string property) =>
        !e.TryGetProperty(property, out var v) || v.ValueKind == JsonValueKind.Null;

    private static double[] Km(JsonElement e) => e.GetProperty("km").EnumerateArray().Select(x => x.GetDouble()).ToArray();

    [Fact]
    public async Task T88_Ch1Feed_CarriesTheSystemOnceASecond()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        var where = await client.SendAsync("WHERE");
        AssertOk(where);
        var ownId = where.GetProperty("ship").GetProperty("id").GetInt64();

        var reply = await client.SendAsync("SUBSCRIBE CH1");
        AssertOk(reply);
        Assert.Contains("ch1", reply.GetProperty("channels").EnumerateArray().Select(f => f.GetString()));

        var pushes = await CollectAsync(client, "ch1", TimeSpan.FromSeconds(3.3));
        Assert.InRange(pushes.Count, 3, 4); // once a second, not five times

        var push = pushes[^1];
        Assert.False(push.TryGetProperty("cmd", out _));
        Assert.Equal(HomeTemplate.SystemName, push.GetProperty("system").GetProperty("name").GetString());
        var objects = push.GetProperty("objects").EnumerateArray().ToList();
        JsonElement Body(string kind, string? name = null) =>
            objects.Single(o => o.GetProperty("kind").GetString() == kind && (name is null || o.GetProperty("name").GetString() == name));

        var star = Body("star");
        var planet = Body("planet");
        var moon = Body("moon");
        var station = Body("station");
        Assert.True(Missing(star, "parent"));
        Assert.Equal(star.GetProperty("id").GetString(), planet.GetProperty("parent").GetString());
        Assert.Equal(planet.GetProperty("id").GetString(), moon.GetProperty("parent").GetString());
        Assert.Equal(moon.GetProperty("id").GetString(), station.GetProperty("parent").GetString());
        foreach (var gate in new[] { Body("gate", "Gate A"), Body("gate", "Gate B") })
            Assert.Equal(planet.GetProperty("id").GetString(), gate.GetProperty("parent").GetString());

        // Star-centred positions and radii, as the home template has them.
        Assert.Equal(new[] { 0.0, 0.0, 0.0 }, Km(star));
        Assert.Equal(HomeTemplate.Planet.X, Km(planet)[0], 6);
        Assert.Equal(HomeTemplate.MoonRadiusKm, moon.GetProperty("radiusKm").GetDouble());
        Assert.Equal(HomeTemplate.StarRadiusKm, star.GetProperty("radiusKm").GetDouble());

        // The derelict's beacon, unnamed and without body fields; the observer is not on its own Channel 1.
        var beacon = Body("beacon");
        Assert.True(Missing(beacon, "name") && Missing(beacon, "parent") && Missing(beacon, "radiusKm"));
        Assert.Equal(HomeTemplate.Derelict.Z, Km(beacon)[2], 6);
        Assert.DoesNotContain(objects, o => o.GetProperty("id").GetString() == $"ship:{ownId}" || o.GetProperty("id").GetString() == $"beacon:{ownId}");
        // The same ids as LIST; no per-connection index, since every subscriber gets the same entry (INC-023).
        var list = await client.SendAsync("LIST");
        Assert.Equal(Objects(list).Single(o => o.GetProperty("kind").GetString() == "beacon").GetProperty("id").GetString(),
            beacon.GetProperty("id").GetString());
        Assert.False(beacon.TryGetProperty("index", out _));

        AssertOk(await client.SendAsync("UNSUBSCRIBE CH1"));
        await Task.Delay(300);
        client.DrainFeeds();
        Assert.Null(await client.NextFeedAsync(TimeSpan.FromSeconds(1.5)));
    }

    [Fact]
    public async Task T88_DefaultLayout_ChartsTheHomeSystem()
    {
        var layoutPath = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        await using var session = ClientSession.FromLayoutFile(layoutPath);
        await session.AttachAsync(new GameConnection(await Server.ConnectSocketAsync()), "test server");
        LayoutWindow Window(string id) => session.Layout.Windows.Single(w => w.Id == id);
        Assert.Equal("cartography", Window("chart").View);

        var name = NewName();
        await session.ExecuteAsync($"REGISTER {name} {Password}");
        await session.ExecuteAsync($"LOGON {name} {Password}");
        await session.ExecuteAsync("BOOKMARK spawn");

        var until = DateTime.UtcNow.AddSeconds(5);
        while (Window("chart").Chart?.Markers.Any(m => m.Style == "self") != true || Window("system").Entries.Count == 0)
        {
            Assert.True(DateTime.UtcNow < until, "the chart was never filled");
            await Task.Delay(50);
        }

        var chart = Window("chart").Chart!;
        Assert.Equal(ChartData.Angled, chart.Projection);
        Assert.Equal(6, chart.Bodies.Count); // star, planet, moon, station, two gates
        Assert.Contains(chart.Markers, m => m.Style == "bookmark" && m.Label == "spawn");
        Assert.Contains(chart.Markers, m => m.Style == "beacon");
        var scene = ChartScene.Build(chart, null);
        Assert.Equal("star", scene.Centre!.Kind);
        Assert.Equal("Home I", scene.Bodies.Single().Body.Name);

        // The list is indented under what each body orbits, and its lines get the object menus.
        var lines = Window("system").Entries;
        var station = lines.Single(l => l.ObjectKind == "station");
        Assert.Contains("      Home I-a Orbital", station.Text); // star > planet > moon > station
        Assert.Contains("ALIGN TO " + station.ObjectId, session.Layout.MenuFor(station).Single(e => e.Label == "Align to").Command);
        Assert.DoesNotContain(session.Log.Entries, e => e.Kind == LogKind.Client && e.Text.StartsWith("Layout error"));
    }
}
