using System.Text.Json;
using GalMud.Server.Simulation;
using GalMud.Server.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-005 acceptance tests (T42-T48): orders through the real server, with the simulation running in real time
/// at 20 ticks per second. Engine behaviour is in <see cref="Inc005EngineTests"/>. Test IDs match docs/work.md.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc005Tests : GameTestBase
{
    public Inc005Tests(PostgresFixture db) : base(db) { }

    /// <summary>The session index of the derelict's distress beacon on Channel 1.</summary>
    private static async Task<int> BeaconIndexAsync(GameClient client)
    {
        var list = await client.SendAsync("LIST");
        AssertOk(list);
        return Objects(list).Single(o => o.GetProperty("kind").GetString() == "beacon").GetProperty("index").GetInt32();
    }

    private static async Task<double[]> PositionAsync(GameClient client)
    {
        var where = await client.SendAsync("WHERE");
        AssertOk(where);
        return where.GetProperty("fix").GetProperty("km").EnumerateArray().Select(e => e.GetDouble()).ToArray();
    }

    private static double Distance(double[] a, double[] b) =>
        Math.Sqrt(a.Zip(b, (x, y) => (x - y) * (x - y)).Sum());

    private static string Status(JsonElement reply) => reply.GetProperty("status").GetString()!;

    private async Task<double[]> SavedPositionAsync(string accountName)
    {
        await using var conn = new NpgsqlConnection(Db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT s.x_km, s.y_km, s.z_km FROM ships s JOIN accounts a ON a.last_ship_id = s.id WHERE a.name = $1", conn);
        cmd.Parameters.AddWithValue(accountName);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        return new[] { r.GetDouble(0), r.GetDouble(1), r.GetDouble(2) };
    }

    [Fact]
    public async Task T42_HullTable_HasTutorialHull_AndEveryShipsHull()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;

        await using var conn = new NpgsqlConnection(Db.ConnectionString);
        await conn.OpenAsync();
        await using (var cmd = new NpgsqlCommand(
            "SELECT top_speed_m_s, acceleration_m_s2, turn_rate_deg_s, collision_radius_km, lidar_complexity, thruster_m_s2 FROM hulls WHERE id = 'tutorial'", conn))
        {
            await using var r = await cmd.ExecuteReaderAsync();
            Assert.True(await r.ReadAsync(), "no tutorial hull");
            Assert.Equal(300, r.GetDouble(0));
            Assert.Equal(5, r.GetDouble(1));
            Assert.Equal(10, r.GetDouble(2));
            Assert.Equal(0.05, r.GetDouble(3));
            Assert.Equal(0.10, r.GetDouble(4));
            Assert.Equal(0.5, r.GetDouble(5)); // positional thrusters: 1/10 of the main drive
        }
        Assert.Equal(0, await ScalarAsync("SELECT count(*) FROM ships s LEFT JOIN hulls h ON h.id = s.hull WHERE h.id IS NULL"));
    }

    [Fact]
    public async Task T43_GreenAlert_OrderWaitsForEngage()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        var beacon = await BeaconIndexAsync(client);

        var reply = await client.SendAsync($"ORBIT {beacon} AT 5");
        AssertOk(reply);
        Assert.Equal("pending", Status(reply));
        Assert.Equal(new[] { "ENGAGE", "ACCEPT", "CONFIRM" }, reply.GetProperty("confirm").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(60, reply.GetProperty("expiresInS").GetDouble());

        var before = await PositionAsync(client);
        await Task.Delay(500);
        Assert.Equal(before, await PositionAsync(client));
        var course = await client.SendAsync("COURSE");
        AssertOk(course);
        Assert.Equal("green", course.GetProperty("alert").GetString());
        Assert.Equal(JsonValueKind.Null, course.GetProperty("order").ValueKind);
        Assert.Equal("orbit", course.GetProperty("pending").GetProperty("order").GetProperty("type").GetString());

        reply = await client.SendAsync("ENGAGE");
        AssertOk(reply);
        Assert.Equal("engaged", Status(reply));
        await Task.Delay(1000);
        Assert.True(Distance(before, await PositionAsync(client)) > 0, "ship did not move after ENGAGE");

        course = await client.SendAsync("COURSE");
        AssertOk(course);
        var order = course.GetProperty("order");
        Assert.Equal("orbit", order.GetProperty("type").GetString());
        Assert.Equal(beacon.ToString(), order.GetProperty("target").GetString());
        Assert.Equal(5, order.GetProperty("radiusKm").GetDouble());
        Assert.Equal(JsonValueKind.Null, course.GetProperty("pending").ValueKind);
        Assert.Contains(course.GetProperty("phase").GetString(), new[] { "approaching", "orbiting" });
        Assert.True(course.GetProperty("speedMs").GetDouble() > 0);
        Assert.False(course.GetProperty("cas").GetProperty("engaged").GetBoolean());
        Assert.Equal(0, course.GetProperty("hullStress").GetDouble());
        Assert.Equal(3, course.GetProperty("facing").GetArrayLength());
    }

    [Fact]
    public async Task T44_AnyConnectionConfirms_EachVerbWorks()
    {
        var (first, name) = await RegisterAndLogonAsync();
        await using var a = first;
        await using var b = await Server.ConnectAsync();
        AssertOk(await b.SendAsync($"LOGON {name} {Password}"));

        Assert.Equal("pending", Status(await a.SendAsync("HOLD")));
        var accepted = await b.SendAsync("ACCEPT");
        AssertOk(accepted);
        Assert.Equal("engaged", Status(accepted));

        Assert.Equal("pending", Status(await a.SendAsync("ALL STOP")));
        var confirmed = await a.SendAsync("CONFIRM");
        AssertOk(confirmed);
        Assert.Equal("engaged", Status(confirmed));
        Assert.Equal("stop", (await b.SendAsync("COURSE")).GetProperty("order").GetProperty("type").GetString());

        AssertError(await b.SendAsync("ENGAGE"), "no_pending_order");
    }

    [Fact]
    public async Task T45_RedAlert_OrdersTakeEffectAtOnce()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        var beacon = await BeaconIndexAsync(client);

        var alert = await client.SendAsync("ALERT RED");
        AssertOk(alert);
        Assert.Equal("red", alert.GetProperty("alert").GetString());

        var reply = await client.SendAsync($"ORBIT {beacon} AT 5");
        AssertOk(reply);
        Assert.Equal("engaged", Status(reply));
        var course = await client.SendAsync("COURSE");
        Assert.Equal("red", course.GetProperty("alert").GetString());
        Assert.Equal("orbit", course.GetProperty("order").GetProperty("type").GetString());
    }

    private sealed class NoOrbits : IOrderRule
    {
        public string? Refusal(OrderContext context) =>
            context.Action is ReplaceOrder { Order: OrbitOrder } ? "Test rule: no orbits here." : null;
    }

    [Fact]
    public async Task T46_XoRule_RefusesWithReason_NothingPending()
    {
        await using var server = new GameServer(Db.ConnectionString, services: s => s.AddSingleton<IOrderRule, NoOrbits>());
        var name = NewName();
        await using var client = await server.ConnectAsync();
        AssertOk(await client.SendAsync($"REGISTER {name} {Password}"));
        AssertOk(await client.SendAsync($"LOGON {name} {Password}"));
        var beacon = await BeaconIndexAsync(client);

        var reply = await client.SendAsync($"ORBIT {beacon} AT 5");
        AssertError(reply, "order_refused");
        Assert.Contains("Test rule: no orbits here.", reply.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, (await client.SendAsync("COURSE")).GetProperty("pending").ValueKind);

        // Other orders still pass the XO.
        Assert.Equal("pending", Status(await client.SendAsync("HOLD")));
    }

    [Fact]
    public async Task T47_SystemFreezesWhenPlayerLeaves_AndResumes()
    {
        var (client, name) = await RegisterAndLogonAsync();
        var beacon = await BeaconIndexAsync(client);
        AssertOk(await client.SendAsync("ALERT RED"));
        Assert.Equal("engaged", Status(await client.SendAsync($"ORBIT {beacon} AT 5")));
        var start = await PositionAsync(client);
        await Task.Delay(1000);
        var lastSeen = await PositionAsync(client);
        Assert.True(Distance(start, lastSeen) > 0, "ship did not move");
        await client.DisposeAsync();

        // Saved on freeze, then frozen: the saved position stops changing.
        double[] saved = await SavedPositionAsync(name);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            await Task.Delay(300);
            var next = await SavedPositionAsync(name);
            if (Distance(next, saved) == 0 && Distance(next, start) > 0) break;
            Assert.True(DateTime.UtcNow < deadline, "saved position never settled after the last connection closed");
            saved = next;
        }
        // The freeze save holds where the ship was when the player left (within a few ticks of the last report),
        // not an older periodic save.
        Assert.True(Distance(saved, lastSeen) < 0.005, $"saved {Distance(saved, lastSeen) * 1000:0.0} m from the last report");
        await Task.Delay(500);
        Assert.Equal(saved, await SavedPositionAsync(name));

        await using var again = await Server.ConnectAsync();
        AssertOk(await again.SendAsync($"LOGON {name} {Password}"));
        var course = await again.SendAsync("COURSE");
        AssertOk(course);
        Assert.Equal("orbit", course.GetProperty("order").GetProperty("type").GetString());
        Assert.Equal("red", course.GetProperty("alert").GetString());

        var resumed = await PositionAsync(again);
        Assert.True(Distance(resumed, saved) < 0.005, $"resumed {Distance(resumed, saved) * 1000:0.0} m from where it was saved");
        await Task.Delay(500);
        Assert.True(Distance(resumed, await PositionAsync(again)) > 0, "ship did not move after resuming");
    }

    [Fact]
    public async Task T48_BadOrders_AreRefusedWithoutCause()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        var beacon = await BeaconIndexAsync(client);

        AssertError(await client.SendAsync("ORBIT 99 AT 5"), "unknown_target");
        AssertError(await client.SendAsync("ORBIT Nowhere AT 5"), "unknown_target");
        AssertError(await client.SendAsync($"ORBIT {beacon}"), "invalid_arguments");
        AssertError(await client.SendAsync($"ORBIT {beacon} AT -3"), "invalid_arguments");
        AssertError(await client.SendAsync("GOTO B10 P0"), "invalid_arguments");
        AssertError(await client.SendAsync("ALERT BLUE"), "invalid_arguments");
        AssertError(await client.SendAsync("SPEED 100"), "no_active_order");

        // Ranges are measured beyond the safe radius (INC-010), so only a grid point can lie inside one: the star's centre.
        var reply = await client.SendAsync("GOTO 0 0 0");
        AssertError(reply, "invalid_destination");
        Assert.Equal("Not a valid navigation destination.", reply.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, (await client.SendAsync("COURSE")).GetProperty("pending").ValueKind);
    }
}
