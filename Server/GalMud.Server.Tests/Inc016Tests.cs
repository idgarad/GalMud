using System.Text.Json;
using GalMud.Server.Simulation;
using GalMud.Server.Tests.Infrastructure;
using GalMud.Server.World;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-016 engine test (T92): WARPTO AT 0m to every celestial body in the home system is a valid jump that drops
/// out at the body's safe radius. Stepped directly in simulated time, with the home template's bodies and the
/// tutorial hull. Test IDs match docs/work.md.
/// </summary>
public sealed class Inc016EngineTests
{
    private static readonly HullSpec Hull = HullSpec.Tutorial;
    private const double Dt = NavEngine.Dt;

    // The home system as AccountStore creates it (ids are local to the test).
    private static readonly (long Id, string Name, Vec3 At, double RadiusKm)[] Bodies =
    {
        (1, "Home", HomeTemplate.Star, HomeTemplate.StarRadiusKm),
        (2, "Home I", HomeTemplate.Planet, HomeTemplate.PlanetRadiusKm),
        (3, "Home I-a", HomeTemplate.Moon, HomeTemplate.MoonRadiusKm),
        (4, "Home I-a Orbital", HomeTemplate.Station, HomeTemplate.StationRadiusKm),
        (5, "Gate A", HomeTemplate.GateA, HomeTemplate.GateRadiusKm),
        (6, "Gate B", HomeTemplate.GateB, HomeTemplate.GateRadiusKm),
    };

    public static IEnumerable<object[]> BodyIds => Bodies.Select(b => new object[] { b.Id });

    private static (SystemState Sys, ShipState Ship) HomeAtSpawn()
    {
        var sys = new SystemState(1);
        var ship = new ShipState(10, 1, Hull, HomeTemplate.Spawn) { Facing = Vec3.UnitX };
        sys.Ships.Add(ship.Id, ship);
        foreach (var b in Bodies) sys.Bodies.Add(new BodyState(b.Id, b.At, b.RadiusKm));
        return (sys, ship);
    }

    /// <summary>
    /// WARPTO the body AT 0m, waiting for a cool charge first if need be, and checks the jump: accepted, through
    /// H-Space, dropped out at rest at the safe radius, and still there 10 s later with collision avoidance quiet.
    /// Returns how many times collision avoidance engaged before the drop-out. Before INC-017's drop-out margin,
    /// leaving a body's safe radius on a line leaning into it engaged it briefly (docs/work.md, INC-016).
    /// </summary>
    private static int WarpToZero(SystemState sys, ShipState ship, long bodyId)
    {
        var body = Bodies.Single(b => b.Id == bodyId);
        var target = new TargetRef(TargetKind.Body, bodyId, body.Name);
        // A different scatter on every warp, as the game gives (INC-017), but repeatable.
        var point = NavEngine.WarpPoint(sys, ship, target, 0, scatterSeed: (int)(bodyId * 7919 + sys.Time));
        Assert.True(point is not null, $"{body.Name}: no warp point");

        if (NavEngine.ReadyCharges(sys, ship) == 0)
        {
            var wait = NavEngine.NextChargeInS(sys, ship)!.Value;
            for (var i = 0; i < (int)Math.Ceiling(wait / Dt) + 1; i++) NavEngine.Step(sys, Dt);
        }

        var action = new ReplaceOrder("warpto", new WarpOrder(target, point!.Value, 0));
        var plan = NavEngine.Plan(sys, ship, action);
        Assert.True(plan.Valid, $"{body.Name}: WARPTO AT 0m refused ({plan.Code}: {plan.Message})");
        NavEngine.Engage(sys, ship, action);

        var casAtStart = ship.CasWarnings;
        var transited = false;
        // 1 AU takes about 100 s in H-Space, plus the turn and the 10 s spin-up.
        for (var i = 0; i < (int)(300 / Dt) && ship.Phase != "arrived"; i++)
        {
            NavEngine.Step(sys, Dt);
            transited |= ship.InTransit;
        }
        Assert.True(ship.Phase == "arrived", $"{body.Name}: never arrived (phase {ship.Phase})");
        Assert.True(transited, $"{body.Name}: arrived without a jump");

        // AT 0m is the safe radius (radius + the ship's collision radius + the CAS margin), then the drop-out margin
        // of 10 ship diameters, scattered by up to one (INC-017): 9 to 11 diameters clear of the safe radius.
        var safe = body.RadiusKm + Hull.CollisionRadiusKm + NavEngine.CasMarginKm;
        var d = 2 * Hull.CollisionRadiusKm;
        var fromCentre = (ship.PositionKm - body.At).Length;
        Assert.True((ship.PositionKm - point.Value).Length <= NavEngine.ArriveToleranceKm, $"{body.Name}: not at the drop-out point");
        Assert.InRange(fromCentre - safe, 9 * d - 1e-9, 11 * d + 1e-9);
        Assert.True(ship.SpeedKmS < 1e-9, $"{body.Name}: dropped out moving at {ship.SpeedKmS * 1000:0.###} m/s");
        var casOnTheWay = ship.CasWarnings - casAtStart;
        var casBefore = ship.CasWarnings;

        for (var i = 0; i < (int)(10 / Dt); i++) NavEngine.Step(sys, Dt);
        Assert.True((ship.PositionKm - point.Value).Length <= NavEngine.ArriveToleranceKm, $"{body.Name}: drifted off station");
        Assert.True(ship.CasWarnings == casBefore, $"{body.Name}: collision avoidance engaged {ship.CasWarnings - casBefore} time(s) while keeping station");
        return casOnTheWay;
    }

    [Theory]
    [MemberData(nameof(BodyIds))]
    public void T92_WarpToZero_FromSpawn_ToEachBody(long bodyId)
    {
        var (sys, ship) = HomeAtSpawn();
        // From open space nothing is near the line: collision avoidance never acts.
        Assert.Equal(0, WarpToZero(sys, ship, bodyId));
    }

    [Fact]
    public void T92_WarpToZero_TourOfEveryBody()
    {
        // One ship visits every body in turn, each warp starting where the last dropped out; charges are awaited.
        var (sys, ship) = HomeAtSpawn();
        var legs = new long[] { 4, 3, 2, 5, 6, 1, 2 };
        var cas = new int[legs.Length];
        for (var i = 0; i < legs.Length; i++)
        {
            var from = ship.PositionKm;
            cas[i] = WarpToZero(sys, ship, legs[i]);
            if (legs[i] == 6)
            {
                // Observed: Gate A -> Gate B is a straight line through Home I. Only the arrival point is checked, and
                // H-Space is outside C-Space, so the jump is valid (INC-008).
                var line = (ship.PositionKm - from).Normalized(Vec3.UnitX);
                var toPlanet = HomeTemplate.Planet - from;
                var miss = (toPlanet - line * Vec3.Dot(toPlanet, line)).Length;
                Assert.True(miss < HomeTemplate.PlanetRadiusKm, $"Gate A -> Gate B passes {miss:0} km from the planet's centre");
            }
        }
        // INC-016 saw collision avoidance engage once leaving the station, the moon and the planet, where the line
        // leans into the body just left. With the drop-out margin (INC-017) the ship aligns clear of it every time.
        Assert.Equal(new[] { 0, 0, 0, 0, 0, 0, 0 }, cas);
    }
}

/// <summary>
/// INC-016 server test (T93): on a real home system, <c>WARPTO &lt;body&gt; AT 0m</c> is accepted for every celestial
/// body LIST shows, and each arrival point is on that body's safe radius, on the line from the ship.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc016Tests : GameTestBase
{
    private static readonly string[] Celestial = { "star", "planet", "moon", "station", "gate" };

    public Inc016Tests(PostgresFixture db) : base(db) { }

    [Fact]
    public async Task T93_WarpToZero_AcceptedForEveryListedBody()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        var where = await client.SendAsync("WHERE");
        var ship = where.GetProperty("fix").GetProperty("km").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        var ch1 = await client.SendAsync("SUBSCRIBE CH1");
        AssertOk(ch1);
        JsonElement push;
        do push = (await client.NextFeedAsync(TimeSpan.FromSeconds(3)))!.Value;
        while (push.GetProperty("channel").GetString() != "ch1");
        push = push.GetProperty("data");
        AssertOk(await client.SendAsync("UNSUBSCRIBE CH1"));
        var radius = push.GetProperty("objects").EnumerateArray().Where(o => o.GetProperty("radiusKm").ValueKind == JsonValueKind.Number)
            .ToDictionary(o => o.GetProperty("id").GetString()!, o => (Km: o.GetProperty("km").EnumerateArray().Select(x => x.GetDouble()).ToArray(), R: o.GetProperty("radiusKm").GetDouble()));

        var bodies = Objects(await client.SendAsync("LIST")).Where(o => Celestial.Contains(o.GetProperty("kind").GetString())).ToList();
        Assert.Equal(6, bodies.Count);
        foreach (var body in bodies)
        {
            var id = body.GetProperty("id").GetString()!;
            var reply = await client.SendAsync($"WARPTO {id} AT 0m");
            AssertOk(reply);
            Assert.Equal("pending", reply.GetProperty("status").GetString()); // green alert: valid, awaiting ENGAGE
            Assert.Contains("safe_radius_added", reply.GetProperty("notes").EnumerateArray().Select(n => n.GetString()));
            var point = reply.GetProperty("order").GetProperty("km").EnumerateArray().Select(x => x.GetDouble()).ToArray();
            var (centre, r) = radius[id];
            var fromCentre = Math.Sqrt(point.Zip(centre, (a, b) => (a - b) * (a - b)).Sum());
            // The safe radius, then the drop-out margin of 10 diameters with up to one of scatter (INC-017).
            var d = 2 * HullSpec.Tutorial.CollisionRadiusKm;
            Assert.InRange(fromCentre - (r + HullSpec.Tutorial.CollisionRadiusKm + NavEngine.CasMarginKm), 9 * d - 1e-6, 11 * d + 1e-6);
            Assert.Contains("dropout_margin", reply.GetProperty("notes").EnumerateArray().Select(n => n.GetString()));
            // On the near side, within one diameter of the line from the ship.
            var toShip = Math.Sqrt(point.Zip(ship, (a, b) => (a - b) * (a - b)).Sum());
            var centreToShip = Math.Sqrt(centre.Zip(ship, (a, b) => (a - b) * (a - b)).Sum());
            Assert.InRange(toShip, centreToShip - fromCentre - d, centreToShip - fromCentre + d);
        }
    }
}
