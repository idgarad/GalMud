using System.Text.Json;
using GalMud.Server.Tests.Infrastructure;
using Npgsql;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-008 acceptance test (T66): WARPTO through the real server, with the simulation running in real time.
/// A second ship of the same account is added to the home system, so one ship can scan while the other warps.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc008Tests : GameTestBase
{
    public Inc008Tests(PostgresFixture db) : base(db) { }

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var conn = new NpgsqlConnection(Db.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private static int IndexOfKind(JsonElement list, string kind) =>
        Objects(list).First(o => o.GetProperty("kind").GetString() == kind).GetProperty("index").GetInt32();

    private static int ContactCount(JsonElement scan) => scan.GetProperty("contacts").GetArrayLength();

    [Fact]
    public async Task T66_WarpTo_ThroughTheServer()
    {
        // Register, then add a second ship 5 km from the tutorial ship before the system is first loaded.
        var name = NewName();
        // Both sessions are closed by hand below, to freeze the system; the server fixture cleans up after a failure.
        var a = await Server.ConnectAsync();
        AssertOk(await a.SendAsync($"REGISTER {name} {Password}"));
        long second;
        await using (var conn = await OpenAsync())
        {
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO ships (system_id, account_id, name, hull, x_km, y_km, z_km, state, transponder_on)
                SELECT s.system_id, s.account_id, 'Second Vessel', s.hull, s.x_km + 5, s.y_km, s.z_km, 'undocked', true
                FROM ships s JOIN accounts acc ON acc.last_ship_id = s.id WHERE acc.name = $1
                RETURNING id
                """, conn);
            cmd.Parameters.AddWithValue(name);
            second = (long)(await cmd.ExecuteScalarAsync())!;

            // Hull data.
            await using var hull = new NpgsqlCommand("SELECT spinup_s, ex_charges, ex_cooldown_s FROM hulls WHERE id = 'tutorial'", conn);
            await using var r = await hull.ExecuteReaderAsync();
            Assert.True(await r.ReadAsync());
            Assert.Equal(10, r.GetDouble(0));
            Assert.Equal(3, r.GetInt32(1));
            Assert.Equal(180, r.GetDouble(2));
        }

        AssertOk(await a.SendAsync($"LOGON {name} {Password}"));
        var b = await Server.ConnectAsync();
        AssertOk(await b.SendAsync($"LOGON {name} {Password} SHIP {second}"));

        var list = await b.SendAsync("LIST");
        AssertOk(list);
        var planet = IndexOfKind(list, "planet");
        var beacon = IndexOfKind(list, "beacon");
        var before = await a.SendAsync("SCAN");
        AssertOk(before);
        Assert.Equal(2, ContactCount(before)); // the derelict and the second ship

        AssertError(await b.SendAsync($"WARPTO {beacon}"), "warp_too_short");
        AssertError(await b.SendAsync($"WARPTO {planet} AT 0.1"), "invalid_destination"); // inside the collision margin

        // AT is from the surface: the nav computer adds the planet's radius and says so. (The order waits at green,
        // and the next order replaces it.)
        var surface = await b.SendAsync($"WARPTO {planet} AT 50");
        AssertOk(surface);
        Assert.Contains("radius_added", surface.GetProperty("notes").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("Adding radius of destination object to the distance to correct destination.",
            surface.GetProperty("messages").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(50, surface.GetProperty("order").GetProperty("atKm").GetDouble());
        AssertError(await b.SendAsync("WARPTO"), "invalid_arguments");

        var reply = await b.SendAsync($"WARPTO {planet}");
        AssertOk(reply);
        Assert.Equal("pending", reply.GetProperty("status").GetString());
        Assert.Equal("warp", reply.GetProperty("order").GetProperty("type").GetString());
        AssertOk(await b.SendAsync("ENGAGE"));

        // Watch the phases; while it is in H-Space, orders are refused and the other ship cannot see it.
        var phases = new List<string>();
        var checkedTransit = false;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        JsonElement course;
        while (true)
        {
            course = await b.SendAsync("COURSE");
            AssertOk(course);
            var phase = course.GetProperty("phase").GetString()!;
            if (phases.Count == 0 || phases[^1] != phase) phases.Add(phase);
            if (phase == "aligning")
            {
                var warp = course.GetProperty("warp");
                Assert.Equal("aligning", warp.GetProperty("phase").GetString());
                Assert.Equal(planet.ToString(), warp.GetProperty("destination").GetString());
                Assert.True(warp.GetProperty("spinupLeftS").GetDouble() <= 10);
            }
            if (phase == "in_transit" && !checkedTransit)
            {
                checkedTransit = true;
                AssertError(await b.SendAsync("ALL STOP"), "in_transit");
                AssertError(await b.SendAsync("EMERGENCY STOP"), "in_transit");
                AssertOk(await b.SendAsync("ALERT YELLOW"));
                var during = await a.SendAsync("SCAN");
                AssertOk(during);
                Assert.Equal(1, ContactCount(during)); // the derelict only
            }
            if (phase == "arrived" || DateTime.UtcNow > deadline) break;
            await Task.Delay(100);
        }
        Assert.Equal(new[] { "aligning", "in_transit", "arrived" }, phases);
        Assert.True(checkedTransit);
        Assert.Equal(JsonValueKind.Null, course.GetProperty("warp").ValueKind);
        var charges = course.GetProperty("exCharges");
        Assert.Equal(2, charges.GetProperty("ready").GetInt32());
        Assert.Equal(3, charges.GetProperty("total").GetInt32());
        Assert.InRange(charges.GetProperty("nextReadyInS").GetDouble(), 120, 180);

        // Freezing saves the time left on the used charge; loading restores it.
        await b.DisposeAsync();
        await a.DisposeAsync();
        double[] left = Array.Empty<double>();
        for (var i = 0; i < 50 && left.Count(x => x > 0) != 1; i++)
        {
            await Task.Delay(100);
            await using var conn = await OpenAsync();
            await using var cmd = new NpgsqlCommand("SELECT ex_cooldown_left_s FROM ships WHERE id = $1", conn);
            cmd.Parameters.AddWithValue(second);
            left = (double[])(await cmd.ExecuteScalarAsync())!;
        }
        Assert.Single(left, x => x > 0);
        var saved = left.Single(x => x > 0);
        Assert.InRange(saved, 100, 180);

        await using var again = await Server.ConnectAsync();
        AssertOk(await again.SendAsync($"LOGON {name} {Password} SHIP {second}"));
        var restored = (await again.SendAsync("COURSE")).GetProperty("exCharges");
        Assert.Equal(2, restored.GetProperty("ready").GetInt32());
        Assert.InRange(restored.GetProperty("nextReadyInS").GetDouble(), saved - 2, saved + 0.01);
    }
}
