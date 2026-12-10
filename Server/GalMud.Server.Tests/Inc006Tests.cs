using System.Text.Json;
using GalMud.Client.Core;
using GalMud.Server.Tests.Infrastructure;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-006 tests against the real server (T50-T53: pushed feeds, ADR 005; T58: the default layout end to end).
/// Client-only tests are in Client/GalMud.Client.Tests. Test IDs match docs/work.md.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc006Tests : GameTestBase
{
    private static readonly TimeSpan FeedWait = TimeSpan.FromSeconds(2);

    public Inc006Tests(PostgresFixture db) : base(db) { }

    private static async Task<int> BeaconIndexAsync(GameClient client)
    {
        var list = await client.SendAsync("LIST");
        AssertOk(list);
        return Objects(list).Single(o => o.GetProperty("kind").GetString() == "beacon").GetProperty("index").GetInt32();
    }

    /// <summary>Logs on a new account and sets its ship orbiting the derelict at red alert, so it moves at once.</summary>
    private async Task<(GameClient Client, string Name, int Beacon)> MovingShipAsync()
    {
        var (client, name) = await RegisterAndLogonAsync();
        var beacon = await BeaconIndexAsync(client);
        AssertOk(await client.SendAsync("ALERT RED"));
        AssertOk(await client.SendAsync($"ORBIT {beacon} AT 5"));
        return (client, name, beacon);
    }

    private static async Task<List<JsonElement>> CollectAsync(GameClient client, string feed, TimeSpan window)
    {
        var until = DateTime.UtcNow + window;
        var got = new List<JsonElement>();
        while (DateTime.UtcNow < until)
        {
            var next = await client.NextFeedAsync(until - DateTime.UtcNow);
            if (next is not { } message) break;
            // Channel entries (ADR 006, INC-023): the envelope, then the data the tests read.
            Assert.False(message.TryGetProperty("cmd", out _), $"a push must not carry cmd: {message}");
            if (message.GetProperty("channel").GetString() == feed) got.Add(message.GetProperty("data"));
        }
        return got;
    }

    private static double[] Km(JsonElement e, string property) =>
        e.GetProperty(property).EnumerateArray().Select(x => x.GetDouble()).ToArray();

    [Fact]
    public async Task T50_NavChannel_PushesLivePositionWithoutCmd()
    {
        var (client, _, _) = await MovingShipAsync();
        await using var session = client;

        var reply = await client.SendAsync("SUBSCRIBE NAV");
        AssertOk(reply);
        Assert.Equal("subscribe", reply.GetProperty("cmd").GetString());
        Assert.Contains("nav", reply.GetProperty("channels").EnumerateArray().Select(f => f.GetString()));

        var pushes = await CollectAsync(client, "nav", FeedWait);
        Assert.True(pushes.Count >= 5, $"only {pushes.Count} nav pushes in {FeedWait.TotalSeconds} s");
        foreach (var p in pushes)
        {
            Assert.Equal("red", p.GetProperty("alert").GetString());
            Assert.Equal("orbit", p.GetProperty("order").GetProperty("type").GetString());
            Assert.Equal(3, p.GetProperty("velocityKmS").GetArrayLength());
            Assert.True(p.TryGetProperty("phase", out _) && p.TryGetProperty("cas", out _) && p.TryGetProperty("flipAndBurn", out _));
        }
        Assert.NotEqual(Km(pushes.First(), "km"), Km(pushes.Last(), "km"));
    }

    [Fact]
    public async Task T51_GridChannel_ShowsLocalObjects_WithoutSessionIndexes()
    {
        var (client, _, beacon) = await MovingShipAsync();
        await using var session = client;
        AssertOk(await client.SendAsync("SUBSCRIBE GRID"));

        var pushes = await CollectAsync(client, "grid", FeedWait);
        Assert.True(pushes.Count >= 5, $"only {pushes.Count} grid pushes");
        Assert.Equal(100, pushes[0].GetProperty("rangeKm").GetDouble());

        JsonElement Beacon(JsonElement push) => push.GetProperty("objects").EnumerateArray()
            .Single(o => o.GetProperty("source").GetString() == "ch1" && o.GetProperty("kind").GetString() == "beacon");
        var first = Beacon(pushes.First());
        // Every subscriber gets the same entry (INC-023): the object's id, never this connection's LIST index.
        Assert.False(first.TryGetProperty("index", out _));
        Assert.StartsWith("beacon:", first.GetProperty("id").GetString());
        foreach (var field in new[] { "rangeKm", "bearing", "pitch", "closingMs" })
            Assert.True(first.TryGetProperty(field, out _), $"beacon has no {field}: {first}");
        var rel = Km(first, "relKm");
        Assert.Equal(first.GetProperty("rangeKm").GetDouble(), Math.Sqrt(rel.Sum(x => x * x)), 6);
        Assert.NotEqual(first.GetProperty("rangeKm").GetDouble(), Beacon(pushes.Last()).GetProperty("rangeKm").GetDouble());

        // The derelict is also a passive contact, with no identity.
        var contact = pushes.Last().GetProperty("objects").EnumerateArray()
            .Single(o => o.GetProperty("source").GetString() == "scan:passive");
        Assert.Matches("^contact:[0-9]+$", contact.GetProperty("id").GetString()!);
        Assert.False(contact.TryGetProperty("name", out _));
        Assert.False(contact.TryGetProperty("kind", out _));
    }

    [Fact]
    public async Task T52_RepliesStayInOrder_UnsubscribeStops_Errors()
    {
        await using var stranger = await Server.ConnectAsync();
        AssertError(await stranger.SendAsync("SUBSCRIBE NAV"), "not_logged_on");

        var (client, _, _) = await MovingShipAsync();
        await using var session = client;
        AssertError(await client.SendAsync("SUBSCRIBE WEAPONS"), "unknown_channel");
        AssertError(await client.SendAsync("SUBSCRIBE"), "invalid_arguments");
        AssertOk(await client.SendAsync("SUBSCRIBE NAV"));
        AssertOk(await client.SendAsync("SUBSCRIBE GRID"));

        var commands = new[] { "WHERE", "LIST", "SCAN", "COURSE" };
        for (var i = 0; i < 20; i++)
        {
            var command = commands[i % commands.Length];
            var reply = await client.SendAsync(command);
            AssertOk(reply);
            Assert.Equal(command.ToLowerInvariant(), reply.GetProperty("cmd").GetString());
            await Task.Delay(30);
        }
        Assert.True(client.DrainFeeds() > 0, "no pushes arrived while commands were running");

        var off = await client.SendAsync("UNSUBSCRIBE NAV");
        AssertOk(off);
        Assert.Equal(new[] { "grid" }, off.GetProperty("channels").EnumerateArray().Select(f => f.GetString()));
        AssertOk(await client.SendAsync("UNSUBSCRIBE GRID"));
        await Task.Delay(400); // let pushes already in flight arrive
        client.DrainFeeds();
        Assert.Null(await client.NextFeedAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task T53_SubscriptionsArePerConnection()
    {
        var (first, name, _) = await MovingShipAsync();
        await using var subscribed = first;
        await using var other = await Server.ConnectAsync();
        AssertOk(await other.SendAsync($"LOGON {name} {Password}"));

        AssertOk(await subscribed.SendAsync("SUBSCRIBE NAV"));
        Assert.NotEmpty(await CollectAsync(subscribed, "nav", TimeSpan.FromSeconds(1)));
        Assert.Null(await other.NextFeedAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task T58_DefaultLayout_ShowsViewsLiveFromChannels()
    {
        var layoutPath = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        await using var session = ClientSession.FromLayoutFile(layoutPath);
        await session.AttachAsync(new GameConnection(await Server.ConnectSocketAsync()), "test server");
        LayoutWindow Window(string id) => session.Layout.Windows.Single(w => w.Id == id);

        Assert.Equal("navigation", Window("plot").View);
        Assert.Equal("command", Window("overview").View);
        Assert.Equal(new[] { "nav", "grid", "ch1" }, session.Layout.Channels);

        var name = NewName();
        await session.ExecuteAsync($"REGISTER {name} {Password}");
        await session.ExecuteAsync($"LOGON {name} {Password}");
        await session.ExecuteAsync("ALERT RED");
        await session.ExecuteAsync("LIST");
        var beacon = Window("channel1").Items.Single(l => l.Contains("beacon")).Trim().Split(' ')[0];
        await session.ExecuteAsync($"ORBIT {beacon} AT 5");

        async Task<string> BeaconLineAsync()
        {
            var until = DateTime.UtcNow.AddSeconds(5);
            while (true)
            {
                var line = Window("grid").Items.FirstOrDefault(l => l.Contains("beacon"));
                if (line is not null) return line;
                Assert.True(DateTime.UtcNow < until, "the grid window never listed the beacon");
                await Task.Delay(50);
            }
        }

        var before = await BeaconLineAsync();
        await Task.Delay(1500);
        var after = await BeaconLineAsync();
        Assert.NotEqual(before, after); // range and closing speed update live, with no command sent

        Assert.Contains("Alert:   RED", Window("overview").Text);
        Assert.Contains("Order:   orbit " + beacon + " at 5.0 km", Window("overview").Text);
        Assert.Equal(Window("overview").Text.Split('\n')[1], Window("course").Text.Split('\n')[1]);

        var plot = Window("plot").Plot!;
        Assert.Equal(100, plot.RangeKm);
        Assert.Contains(plot.Points, p => p.Style == "self" && p.X == 0 && p.Y == 0);
        Assert.Contains(plot.Points, p => p.Style == "beacon" && p.Label == Window("channel1").Entries.Single(e => e.ObjectKind == "beacon").ObjectId); // channels carry ids, not LIST indexes
        Assert.True(session.Log.FeedCount >= 10, $"only {session.Log.FeedCount} feed messages");
        Assert.DoesNotContain(session.Log.Entries, e => e.Kind == LogKind.Client && e.Text.StartsWith("Layout error"));
    }
}
