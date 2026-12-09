using System.Text.Json;
using GalMud.Server.Simulation;
using GalMud.Server.Tests.Infrastructure;
using GalMud.Server.World;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-007 engine tests (T59-T61): flip and burn only when collision avoidance acts or for an emergency stop.
/// The engine is stepped directly at 20 ticks per second of simulated time. Test IDs match docs/work.md.
/// </summary>
public sealed class Inc007EngineTests
{
    private static readonly HullSpec Hull = HullSpec.Tutorial;
    private const double Dt = NavEngine.Dt;

    /// <summary>A ship at the origin moving along +x at 300 m/s, nose forward, with a bystander far off to the side.</summary>
    private static (SystemState Sys, ShipState Ship) Moving()
    {
        var sys = new SystemState(1);
        var ship = new ShipState(10, 1, Hull, Vec3.Zero) { VelocityKmS = new Vec3(0.3, 0, 0), Facing = Vec3.UnitX };
        var other = new ShipState(11, null, Hull, new Vec3(0, 500, 0));
        sys.Ships.Add(ship.Id, ship);
        sys.Ships.Add(other.Id, other);
        return (sys, ship);
    }

    private static void Order(SystemState sys, ShipState ship, NavOrder order)
    {
        var action = new ReplaceOrder(order.Type, order);
        Assert.True(NavEngine.Plan(sys, ship, action).Valid, $"plan refused {order}");
        NavEngine.Engage(sys, ship, action);
    }

    private static void Run(SystemState sys, double seconds, Action each)
    {
        var ticks = (int)Math.Round(seconds / Dt);
        for (var i = 0; i < ticks; i++)
        {
            NavEngine.Step(sys, Dt);
            each();
        }
    }

    [Fact]
    public void T59_AllStop_BrakesOnThrusters_NoFlip()
    {
        var (sys, ship) = Moving();
        Order(sys, ship, new StopOrder());

        var flipped = false;
        var minFacingX = 1.0;
        Run(sys, 0.3 / Hull.ThrusterKmS2 + 5, () =>
        {
            flipped |= ship.FlipAndBurn;
            minFacingX = Math.Min(minFacingX, ship.Facing.X);
        });

        Assert.False(flipped, "ALL STOP flipped and burned");
        Assert.True(minFacingX > 0.99, $"turned away (facing x down to {minFacingX:0.00})");
        Assert.Equal(Alert.Green, ship.Alert);
        Assert.True(ship.SpeedKmS < 1e-6, $"still moving at {ship.SpeedKmS * 1000:0.000} m/s");
        Assert.Equal("stopped", ship.Phase);
    }

    [Fact]
    public void T60_GotoBehind_BrakesOnThrustersThenTurns_NoFlip()
    {
        var (sys, ship) = Moving();
        var point = new Vec3(-20, 0, 0);
        Order(sys, ship, new GotoOrder(point, "grid") { SpeedMs = 300 });

        var flipped = false;
        Run(sys, 3000, () => flipped |= ship.FlipAndBurn);

        Assert.False(flipped, "a planned GOTO flipped and burned");
        Assert.Equal(Alert.Green, ship.Alert);
        Assert.True((ship.PositionKm - point).Length < 0.01, $"ended {(ship.PositionKm - point).Length:0.000} km from the point");
        Assert.Equal("arrived", ship.Phase);
    }

    [Fact]
    public void T61_EmergencyStop_FlipsAndBurns_GoesToYellow()
    {
        var (sys, ship) = Moving();
        Order(sys, ship, new StopOrder { Emergency = true });

        NavEngine.Step(sys, Dt);
        Assert.True(ship.FlipAndBurn, "emergency stop did not flip and burn");
        Assert.Equal(Alert.Yellow, ship.Alert);

        var flippedNose = false;
        Run(sys, 180 / Hull.TurnRateDegS + 0.3 / Hull.AccelerationKmS2 + 5, () => flippedNose |= ship.Facing.X < -0.9);

        Assert.True(flippedNose, "never turned to burn against the motion");
        Assert.True(ship.SpeedKmS < 1e-6, $"still moving at {ship.SpeedKmS * 1000:0.000} m/s");
        Assert.False(ship.FlipAndBurn, "flip did not end at rest");
        Assert.Equal("stopped", ship.Phase);
    }
}

/// <summary>INC-007 acceptance test (T62): EMERGENCY STOP through the real server.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc007Tests : GameTestBase
{
    public Inc007Tests(PostgresFixture db) : base(db) { }

    [Fact]
    public async Task T62_EmergencyStop_EngagesAtOnce_AndIsReported()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;

        var reply = await client.SendAsync("EMERGENCY STOP");
        AssertOk(reply);
        Assert.Equal("engaged", reply.GetProperty("status").GetString());
        Assert.Equal("emergency_stop", reply.GetProperty("order").GetProperty("type").GetString());

        var course = await client.SendAsync("COURSE");
        AssertOk(course);
        Assert.Equal("emergency_stop", course.GetProperty("order").GetProperty("type").GetString());
        Assert.Equal(JsonValueKind.Null, course.GetProperty("pending").ValueKind);

        AssertError(await client.SendAsync("SPEED 100"), "no_active_order");
        AssertError(await client.SendAsync("EMERGENCY"), "invalid_arguments");

        // Every order survives being saved and read back, with one "type" key.
        var target = new TargetRef(TargetKind.Ship, 1, "1");
        NavOrder[] orders =
        {
            new StopOrder(), new StopOrder { Emergency = true }, new HoldOrder(new Vec3(1, 2, 3)),
            new GotoOrder(new Vec3(4, 5, 6), "grid") { SpeedMs = 100 },
            new KeepRangeOrder(target, 5, Approach: true), new KeepRangeOrder(target, 5, Approach: false),
            new OrbitOrder(target, 6, 42),
        };
        foreach (var order in orders)
        {
            var json = order.ToJson();
            Assert.Single(JsonDocument.Parse(json).RootElement.EnumerateObject(), p => p.Name == "type");
            var back = NavOrder.FromJson(json);
            Assert.True(back is not null && back.Type == order.Type, $"{order.Type} read back as {back?.Type}: {json}");
        }
        Assert.True(NavOrder.FromJson(new StopOrder { Emergency = true }.ToJson()) is StopOrder { Emergency: true });

        // Orders saved before INC-007 carried a second "type" key with the report name.
        var legacy = NavOrder.FromJson(
            """{"type":"keep_range","target":{"kind":1,"id":1,"label":"1"},"rangeKm":5,"approach":true,"type":"approach","speedMs":null,"override":false}""");
        Assert.True(legacy is KeepRangeOrder { Approach: true, RangeKm: 5 }, $"legacy approach read back as {legacy}");
    }
}
