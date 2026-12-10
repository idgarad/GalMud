using System.Text.Json;
using GalMud.Server.Simulation;
using GalMud.Server.Tests.Infrastructure;
using GalMud.Server.World;

namespace GalMud.Server.Tests;

/// <summary>INC-012 engine test (T79): an orbit at its maximum speed is held. Test IDs match docs/work.md.</summary>
public sealed class Inc012EngineTests
{
    private static readonly HullSpec Hull = HullSpec.Tutorial;
    private const double Dt = NavEngine.Dt;

    [Fact]
    public void T79_OrbitAtMaxSpeed_IsHeld()
    {
        var sys = new SystemState(1);
        var ship = new ShipState(10, 1, Hull, Vec3.Zero) { Facing = Vec3.UnitX };
        sys.Ships.Add(ship.Id, ship);
        var at = new Vec3(4, 0, 0);
        sys.Bodies.Add(new BodyState(5, at, 0.05));
        var target = new TargetRef(TargetKind.Body, 5, "5");

        var order = new OrbitOrder(target, NavEngine.FromSafeKm(sys, ship, target, 1), 3) { GivenKm = 1 };
        var max = NavEngine.MaxSpeedMs(ship, order, overrideLimit: false);
        Assert.True(max < Hull.TopSpeedMs, "a 1.3 km orbit cannot be flown at top speed");
        order = order with { SpeedMs = max, SpeedMax = true };

        var action = new ReplaceOrder("orbit", order);
        var plan = NavEngine.Plan(sys, ship, action);
        Assert.True(plan.Valid);
        Assert.Contains("speed_max", plan.Notes);
        Assert.DoesNotContain("orbit_speed_limited_by_acceleration", plan.Notes);
        Assert.Equal(max / 1000, NavEngine.EffectiveSpeedKmS(ship, order), 9);
        NavEngine.Engage(sys, ship, action);

        var reached = false;
        for (var i = 0; i < (int)(600 / Dt) && !reached; i++)
        {
            NavEngine.Step(sys, Dt);
            reached = ship.Phase == "orbiting";
        }
        Assert.True(reached, $"never orbiting (phase {ship.Phase})");
        for (var i = 0; i < (int)(120 / Dt); i++)
        {
            NavEngine.Step(sys, Dt);
            Assert.Equal("orbiting", ship.Phase);
        }
        Assert.Equal(0, ship.CasWarnings);

        // A MAX speed sits exactly on its limit, and m/s rounding must not report it as over (e.g. at 0.703 km).
        for (var i = 0; i < 2000; i++)
        {
            var orbitAt = new OrbitOrder(target, 0.3 + i * 0.013, 1);
            var maxed = orbitAt with { SpeedMs = NavEngine.MaxSpeedMs(ship, orbitAt, overrideLimit: false), SpeedMax = true };
            Assert.DoesNotContain("orbit_speed_limited_by_acceleration", NavEngine.Plan(sys, ship, new ReplaceOrder("orbit", maxed)).Notes);
        }
    }
}

/// <summary>INC-012 acceptance test (T80): MIN and MAX through the server.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc012Tests : GameTestBase
{
    public Inc012Tests(PostgresFixture db) : base(db) { }

    private static JsonElement Order(JsonElement reply) => reply.GetProperty("order");
    private static IEnumerable<string?> Notes(JsonElement reply) => reply.GetProperty("notes").EnumerateArray().Select(e => e.GetString());

    private static void AssertMax(JsonElement reply)
    {
        AssertOk(reply);
        Assert.Contains("speed_max", Notes(reply));
        Assert.Contains("Using the maximum speed for this order.", reply.GetProperty("messages").EnumerateArray().Select(e => e.GetString()));
        Assert.DoesNotContain("speed_capped_at_top_speed", Notes(reply));
        Assert.DoesNotContain("speed_capped_at_override_limit", Notes(reply));
        Assert.DoesNotContain("orbit_speed_limited_by_acceleration", Notes(reply));
    }

    private static void AssertNoLimit(JsonElement reply, string message)
    {
        AssertError(reply, "no_limit");
        Assert.Equal(message, reply.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task T80_MinAndMax()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        var list = await client.SendAsync("LIST");
        AssertOk(list);
        int Index(string kind) => Objects(list).First(o => o.GetProperty("kind").GetString() == kind).GetProperty("index").GetInt32();
        var beacon = Index("beacon");
        var planet = Index("planet");

        // MIN distance is 0: right at the safe radius.
        var keep = await client.SendAsync($"KEEP RANGE {beacon} MIN");
        AssertOk(keep);
        Assert.Equal(0, Order(keep).GetProperty("rangeKm").GetDouble());
        Assert.Contains("safe_radius_added", Notes(keep));
        var safe = Order(keep).GetProperty("centreKm").GetDouble();
        foreach (var min in new[] { $"ORBIT {beacon} AT MIN", $"ORBIT {beacon} ATDISTANCE min", $"APPROACH {beacon} WITHIN MIN",
                     $"GOTO {beacon} R MIN", "GOTO B10 P0 RMIN", $"WARPTO {planet} AT MIN" })
            AssertOk(await client.SendAsync(min));

        // ORBIT AT 1km SPEED MAX: the radius is kept, at the fastest the drive holds there (tutorial hull: 5 m/s²).
        var orbit = await client.SendAsync($"ORBIT {beacon} AT 1km SPEED MAX");
        AssertMax(orbit);
        Assert.Equal(safe + 1, Order(orbit).GetProperty("centreKm").GetDouble(), 9);
        var holdable = Math.Sqrt(0.9 * 0.005 * (safe + 1)) * 1000;
        Assert.Equal(holdable, Order(orbit).GetProperty("speedMs").GetDouble(), 6);
        Assert.True(holdable < 300);

        // ATSPEED MAX: sized for the top speed, 300 m/s at 36 km.
        var wide = await client.SendAsync($"ORBIT {beacon} ATSPEED MAX");
        AssertMax(wide);
        Assert.Contains("orbit_radius_from_speed", Notes(wide));
        Assert.Equal(36, Order(wide).GetProperty("centreKm").GetDouble(), 6);
        Assert.Equal(300, Order(wide).GetProperty("speedMs").GetDouble(), 6);

        // SPEED MAX on the active order: top speed, or the override limit (3x) with OVERRIDE.
        AssertError(await client.SendAsync("SPEED MAX"), "no_active_order"); // nothing engaged yet
        AssertOk(await client.SendAsync("ALERT RED"));
        AssertOk(await client.SendAsync($"GOTO {beacon} R 5km"));
        var top = await client.SendAsync("SPEED MAX");
        AssertMax(top);
        Assert.Equal(300, Order(top).GetProperty("speedMs").GetDouble(), 6);
        var over = await client.SendAsync("SPEED max OVERRIDE");
        AssertMax(over);
        Assert.Equal(900, Order(over).GetProperty("speedMs").GetDouble(), 6);
        Assert.True(Order(over).GetProperty("override").GetBoolean());

        // On an orbit, SPEED MAX is what the drive can hold at its radius.
        AssertOk(await client.SendAsync($"ORBIT {beacon} AT 1km"));
        var orbitMax = await client.SendAsync("SPEED MAX");
        AssertMax(orbitMax);
        Assert.Equal(holdable, Order(orbitMax).GetProperty("speedMs").GetDouble(), 6);

        // A later plain speed clears MAX.
        var plain = await client.SendAsync("SPEED 20");
        AssertOk(plain);
        Assert.DoesNotContain("speed_max", Notes(plain));

        // MIN speeds and MAX distances do not exist yet.
        const string noMinSpeed = "There is no minimum speed for this order yet.";
        const string noMaxDistance = "There is no maximum distance for this order yet.";
        AssertNoLimit(await client.SendAsync("SPEED MIN"), noMinSpeed);
        AssertNoLimit(await client.SendAsync($"ORBIT {beacon} ATSPEED MIN"), noMinSpeed);
        AssertNoLimit(await client.SendAsync($"ORBIT {beacon} AT 1km SPEED min"), noMinSpeed);
        foreach (var max in new[] { $"ORBIT {beacon} AT MAX", $"ORBIT {beacon} ATDISTANCE MAX SPEED 20", $"APPROACH {beacon} WITHIN MAX",
                     $"KEEP RANGE {beacon} MAX", $"GOTO {beacon} R MAX", "GOTO B10 P0 RMAX", $"WARPTO {planet} AT max" })
            AssertNoLimit(await client.SendAsync(max), noMaxDistance);

        // Malformed uses are still invalid arguments.
        foreach (var bad in new[] { "SPEED MAXIMUM", $"ORBIT {beacon} ATSPEED MAX SPEED 20", $"KEEP RANGE {beacon} MINm" })
            AssertError(await client.SendAsync(bad), "invalid_arguments");
    }
}
