using System.Text.Json;
using GalMud.Server.Simulation;
using GalMud.Server.Tests.Infrastructure;
using GalMud.Server.World;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-011 engine test (T75): ranges of zero, right at the safe radius, are flown without collision avoidance
/// acting. The engine is stepped directly at 20 ticks per second. Test IDs match docs/work.md.
/// </summary>
public sealed class Inc011EngineTests
{
    private static readonly HullSpec Hull = HullSpec.Tutorial;
    private const double Dt = NavEngine.Dt;

    private static (SystemState Sys, ShipState Ship, TargetRef Target, Vec3 At) Scene(Vec3 at, double radiusKm)
    {
        var sys = new SystemState(1);
        var ship = new ShipState(10, 1, Hull, Vec3.Zero) { Facing = Vec3.UnitX };
        sys.Ships.Add(ship.Id, ship);
        sys.Bodies.Add(new BodyState(5, at, radiusKm));
        return (sys, ship, new TargetRef(TargetKind.Body, 5, "5"), at);
    }

    private static void Run(SystemState sys, ShipState ship, NavOrder order, string phase, double maxSeconds)
    {
        var action = new ReplaceOrder(order.Type, order);
        Assert.True(NavEngine.Plan(sys, ship, action).Valid);
        NavEngine.Engage(sys, ship, action);
        var reached = false;
        for (var i = 0; i < (int)(maxSeconds / Dt) && !reached; i++)
        {
            NavEngine.Step(sys, Dt);
            reached = ship.Phase == phase;
        }
        Assert.True(reached, $"{order.Type}: never {phase} (phase {ship.Phase})");
        for (var i = 0; i < (int)(30 / Dt); i++) NavEngine.Step(sys, Dt); // and it stays there
    }

    [Fact]
    public void T75_ZeroRanges_SitOnTheSafeRadius_WithoutCollisionAvoidance()
    {
        // KEEP RANGE 0 on a beacon-sized body 5 km ahead.
        var (sys, ship, target, at) = Scene(new Vec3(5, 0, 0), 0.05);
        var safe = NavEngine.SafeRadiusKm(sys, ship, target);
        Run(sys, ship, new KeepRangeOrder(target, NavEngine.FromSafeKm(sys, ship, target, 0), Approach: false) { GivenKm = 0 },
            "at_range", 600);
        Assert.Equal("at_range", ship.Phase);
        Assert.True(Math.Abs((ship.PositionKm - at).Length - safe) < NavEngine.ArriveToleranceKm);
        Assert.Equal(0, ship.CasWarnings);

        // WARPTO AT 0 on a planet 400,000 km away: drops out on the safe radius, plus the drop-out margin (INC-017).
        var (sys2, ship2, planet, at2) = Scene(new Vec3(400_000, 0, 0), 6000);
        var point = NavEngine.WarpPoint(sys2, ship2, planet, 0);
        Assert.NotNull(point);
        Run(sys2, ship2, new WarpOrder(planet, point!.Value, 0), "arrived", 120);
        Assert.Equal(NavEngine.SafeRadiusKm(sys2, ship2, planet) + NavEngine.WarpBackoffDiameters * NavEngine.DiameterKm(ship2), (ship2.PositionKm - at2).Length, 3);
        Assert.Equal(0, ship2.CasWarnings);

        // ORBIT 0: circles on the safe radius.
        var (sys3, ship3, beacon, at3) = Scene(new Vec3(3, 0, 0), 0.05);
        Run(sys3, ship3, new OrbitOrder(beacon, NavEngine.FromSafeKm(sys3, ship3, beacon, 0), 7) { GivenKm = 0 }, "orbiting", 600);
        Assert.Equal("orbiting", ship3.Phase);
        Assert.True((ship3.PositionKm - at3).Length >= NavEngine.SafeRadiusKm(sys3, ship3, beacon) - NavEngine.ArriveToleranceKm);
        Assert.Equal(0, ship3.CasWarnings);
    }
}

/// <summary>INC-011 acceptance test (T76): zero distances and ORBIT ATDISTANCE / ATSPEED through the server.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc011Tests : GameTestBase
{
    public Inc011Tests(PostgresFixture db) : base(db) { }

    private static JsonElement Order(JsonElement reply) => reply.GetProperty("order");
    private static IEnumerable<string?> Notes(JsonElement reply) => reply.GetProperty("notes").EnumerateArray().Select(e => e.GetString());

    [Fact]
    public async Task T76_ZeroDistances_AndOrbitBySpeed()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        var list = await client.SendAsync("LIST");
        AssertOk(list);
        int Index(string kind) => Objects(list).First(o => o.GetProperty("kind").GetString() == kind).GetProperty("index").GetInt32();
        var beacon = Index("beacon");
        var planet = Index("planet");

        // Zero is right at the safe radius.
        var keep = await client.SendAsync($"KEEP RANGE {beacon} 0m");
        AssertOk(keep);
        Assert.Equal(0, Order(keep).GetProperty("rangeKm").GetDouble());
        var safe = Order(keep).GetProperty("centreKm").GetDouble();
        Assert.Contains("safe_radius_added", Notes(keep));
        foreach (var zero in new[] { $"APPROACH {beacon} WITHIN 0", $"GOTO {beacon} R 0km", $"WARPTO {planet} AT 0m" })
            AssertOk(await client.SendAsync(zero));
        foreach (var bad in new[] { $"KEEP RANGE {beacon} -1m", $"APPROACH {beacon} WITHIN -0.5", $"WARPTO {planet} AT -1km" })
            AssertError(await client.SendAsync(bad), "invalid_arguments");

        // ORBIT by distance: ATDISTANCE, or AT for short.
        foreach (var form in new[] { "ATDISTANCE", "AT", "atdistance" })
        {
            var orbit = await client.SendAsync($"ORBIT {beacon} {form} 2km");
            AssertOk(orbit);
            Assert.Equal(2, Order(orbit).GetProperty("radiusKm").GetDouble(), 9);
            Assert.Equal(safe + 2, Order(orbit).GetProperty("centreKm").GetDouble(), 9);
            Assert.Contains("safe_radius_added", Notes(orbit));
        }
        AssertOk(await client.SendAsync($"ORBIT {beacon} ATDISTANCE 0m SPEED 20"));

        // ORBIT by speed: on the tutorial hull (5 m/s²), 100 m/s is the default speed at 4 km from the centre.
        var fast = await client.SendAsync($"ORBIT {beacon} ATSPEED 100");
        AssertOk(fast);
        Assert.Equal(4, Order(fast).GetProperty("centreKm").GetDouble(), 6);
        Assert.Equal(4 - safe, Order(fast).GetProperty("radiusKm").GetDouble(), 6);
        Assert.Equal(100, Order(fast).GetProperty("speedMs").GetDouble(), 6);
        Assert.Contains("orbit_radius_from_speed", Notes(fast));
        Assert.DoesNotContain("safe_radius_added", Notes(fast));
        Assert.Contains("Setting orbit radius for the requested speed.",
            fast.GetProperty("messages").EnumerateArray().Select(e => e.GetString()));

        // A slow orbit is never inside the safe radius.
        var slow = await client.SendAsync($"ORBIT {beacon} ATSPEED 1");
        AssertOk(slow);
        Assert.Equal(safe, Order(slow).GetProperty("centreKm").GetDouble(), 9);
        Assert.Equal(0, Order(slow).GetProperty("radiusKm").GetDouble(), 9);

        // Over top speed (300 m/s): sized for the top speed, 36 km, and capped with the usual note.
        var over = await client.SendAsync($"ORBIT {beacon} ATSPEED 500");
        AssertOk(over);
        Assert.Equal(36, Order(over).GetProperty("centreKm").GetDouble(), 6);
        Assert.Contains("speed_capped_at_top_speed", Notes(over));

        foreach (var bad in new[] { $"ORBIT {beacon} ATSPEED 0", $"ORBIT {beacon} ATSPEED 5km", $"ORBIT {beacon} ATSPEED 100 SPEED 50",
                     $"ORBIT {beacon} ATDISTANCE", $"ORBIT {beacon} WITHIN 5", $"ORBIT {beacon} AT 5 SPEED 0" })
            AssertError(await client.SendAsync(bad), "invalid_arguments");
    }
}
