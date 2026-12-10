using System.Text.Json;
using GalMud.Server.Protocol;
using GalMud.Server.Simulation;
using GalMud.Server.Tests.Infrastructure;
using GalMud.Server.World;
using Npgsql;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-010 unit tests (T71-T72): ranges are measured beyond a target's safe radius, to metre precision, and
/// distances take units. The engine is stepped directly at 20 ticks per second. Test IDs match docs/work.md.
/// </summary>
public sealed class Inc010EngineTests
{
    private static readonly HullSpec Hull = HullSpec.Tutorial;
    private const double Dt = NavEngine.Dt;

    [Fact]
    public void T71_KeepRange8m_HoldsToTheMetre()
    {
        // A beacon-sized body 20 km ahead of a ship at rest.
        var sys = new SystemState(1);
        var ship = new ShipState(10, 1, Hull, Vec3.Zero) { Facing = Vec3.UnitX };
        sys.Ships.Add(ship.Id, ship);
        var beaconAt = new Vec3(20, 0, 0);
        sys.Bodies.Add(new BodyState(5, beaconAt, 0.05));
        var beacon = new TargetRef(TargetKind.Body, 5, "beacon");

        var safe = NavEngine.SafeRadiusKm(sys, ship, beacon);
        Assert.Equal(0.05 + Hull.CollisionRadiusKm + NavEngine.CasMarginKm, safe, 9);
        var centre = NavEngine.FromSafeKm(sys, ship, beacon, 0.008);
        Assert.Equal(safe + 0.008, centre, 9);

        var order = new KeepRangeOrder(beacon, centre, Approach: false) { GivenKm = 0.008 };
        var action = new ReplaceOrder("keep_range", order);
        var plan = NavEngine.Plan(sys, ship, action);
        Assert.True(plan.Valid);
        Assert.Contains("safe_radius_added", plan.Notes);
        NavEngine.Engage(sys, ship, action);

        var reached = false;
        for (var i = 0; i < (int)(600 / Dt) && !reached; i++)
        {
            NavEngine.Step(sys, Dt);
            reached = ship.Phase == "at_range";
        }
        Assert.True(reached, $"never at range: {(ship.PositionKm - beaconAt).Length - centre:F6} km off after 600 s");

        // At range means within 1 m of the range, and it stays there.
        for (var i = 0; i < (int)(60 / Dt); i++)
        {
            NavEngine.Step(sys, Dt);
            var off = Math.Abs((ship.PositionKm - beaconAt).Length - centre);
            Assert.True(off < 0.002, $"drifted {off * 1000:F2} m off the range");
        }
        Assert.Equal("at_range", ship.Phase);
        Assert.True((ship.PositionKm - beaconAt).Length > safe, "inside the safe radius");
        Assert.Equal(0, ship.CasWarnings); // collision avoidance never acted
        Assert.Equal(0.001, NavEngine.ArriveToleranceKm);
    }

    [Theory]
    [InlineData("8m", 0.008)]
    [InlineData("8M", 0.008)]
    [InlineData("1.5km", 1.5)]
    [InlineData("1.5KM", 1.5)]
    [InlineData("5", 5)]
    [InlineData("0.25", 0.25)]
    [InlineData("2au", 2 * 149_597_870.7)]
    [InlineData("1e3m", 1)]
    [InlineData("0m", 0)] // right at the safe radius (INC-011)
    [InlineData("0", 0)]
    [InlineData("MIN", 0)] // INC-012
    [InlineData("min", 0)]
    public void T72_Distances_TakeUnits(string text, double km)
    {
        Assert.True(GameSession.TryDistanceKm(text, out var parsed), text);
        Assert.Equal(km, parsed, 9);
    }

    [Theory]
    [InlineData("")]
    [InlineData("m")]
    [InlineData("km")]
    [InlineData("-8m")]
    [InlineData("8mm")]
    [InlineData("8 m")]
    [InlineData("8pc")]
    [InlineData("MAX")]
    [InlineData("minm")]
    [InlineData("8e")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e400km")]
    [InlineData("1e303au")]
    public void T72_BadDistances_AreRefused(string text) =>
        Assert.False(GameSession.TryDistanceKm(text, out _), text);
}

/// <summary>INC-010 acceptance test (T73): ranges and units through the real server.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc010Tests : GameTestBase
{
    public Inc010Tests(PostgresFixture db) : base(db) { }

    private const string Message = "Adding safe radius of destination object to the distance to correct destination.";

    private static JsonElement Order(JsonElement reply) => reply.GetProperty("order");

    private static void AssertSafeRadiusAdded(JsonElement reply)
    {
        AssertOk(reply);
        Assert.Contains("safe_radius_added", reply.GetProperty("notes").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains(Message, reply.GetProperty("messages").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task T73_Ranges_AreFromTheSafeRadius_AndTakeUnits()
    {
        // Register, then put the ship 0.33 km from the home system's beacon (22 m outside KEEP RANGE 8m, whose safe
        // radius is 0.3 km) before the system is first loaded, so the final settling is quick to watch.
        var name = NewName();
        var client = await Server.ConnectAsync();
        await using var session = client;
        AssertOk(await client.SendAsync($"REGISTER {name} {Password}"));
        await using (var conn = new NpgsqlConnection(Db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                """
                UPDATE ships s SET x_km = b.x_km + 0.33, y_km = b.y_km, z_km = b.z_km
                FROM accounts acc, ships b
                WHERE acc.name = $1 AND s.id = acc.last_ship_id AND b.system_id = s.system_id AND b.distress_beacon
                """, conn);
            cmd.Parameters.AddWithValue(name);
            Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
        }
        AssertOk(await client.SendAsync($"LOGON {name} {Password}"));
        var list = await client.SendAsync("LIST");
        AssertOk(list);
        var beacon = Objects(list).Single(o => o.GetProperty("kind").GetString() == "beacon").GetProperty("index").GetInt32();

        // KEEP RANGE 8m: the range as given, the distance between centres beyond it, and the nav computer's note.
        var keep = await client.SendAsync($"KEEP RANGE {beacon} 8m");
        AssertSafeRadiusAdded(keep);
        Assert.Equal(0.008, Order(keep).GetProperty("rangeKm").GetDouble(), 9);
        var safe = Order(keep).GetProperty("centreKm").GetDouble() - 0.008;
        Assert.True(safe > NavEngine.CasMarginKm, $"safe radius {safe} km");

        // Every other range does the same, in any unit.
        var orbit = await client.SendAsync($"ORBIT {beacon} AT 1.5km");
        AssertSafeRadiusAdded(orbit);
        Assert.Equal(1.5, Order(orbit).GetProperty("radiusKm").GetDouble(), 9);
        Assert.Equal(safe + 1.5, Order(orbit).GetProperty("centreKm").GetDouble(), 9);

        var approach = await client.SendAsync($"APPROACH {beacon} WITHIN 500m");
        AssertSafeRadiusAdded(approach);
        Assert.Equal(0.5, Order(approach).GetProperty("rangeKm").GetDouble(), 9);
        Assert.Equal(safe + 0.5, Order(approach).GetProperty("centreKm").GetDouble(), 9);

        // Defaults are unchanged: 1 km beyond the safe radius, with no note.
        var near = await client.SendAsync($"APPROACH {beacon}");
        AssertOk(near);
        Assert.Equal(safe + 1, Order(near).GetProperty("centreKm").GetDouble(), 9);
        Assert.DoesNotContain("safe_radius_added", near.GetProperty("notes").EnumerateArray().Select(e => e.GetString()));

        var go = await client.SendAsync($"GOTO {beacon} R 2km");
        AssertSafeRadiusAdded(go);
        Assert.Equal(2, Order(go).GetProperty("rangeKm").GetDouble(), 9);
        AssertOk(await client.SendAsync("GOTO B10 P0 R10m"));

        // Bad distances are refused as invalid arguments.
        foreach (var bad in new[] { $"KEEP RANGE {beacon} 8mm", $"KEEP RANGE {beacon} -8m", $"ORBIT {beacon} AT -1km",
                     $"APPROACH {beacon} WITHIN km", $"GOTO {beacon} R 3pc", "GOTO B10 P0 Rm", $"WARPTO {beacon} AT 8 m" })
            AssertError(await client.SendAsync(bad), "invalid_arguments");

        // Held to the metre: engage KEEP RANGE 8m and wait for it to report at range (within 1 m).
        AssertSafeRadiusAdded(await client.SendAsync($"KEEP RANGE {beacon} 8m"));
        AssertOk(await client.SendAsync("ENGAGE"));
        var deadline = DateTime.UtcNow.AddSeconds(90);
        JsonElement course;
        do
        {
            await Task.Delay(500);
            course = await client.SendAsync("COURSE");
            AssertOk(course);
        } while (course.GetProperty("phase").GetString() != "at_range" && DateTime.UtcNow < deadline);
        Assert.Equal("at_range", course.GetProperty("phase").GetString());
        Assert.Equal(0.008, course.GetProperty("order").GetProperty("rangeKm").GetDouble(), 9);
    }
}
