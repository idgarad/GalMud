using GalMud.Server.Simulation;
using GalMud.Server.Tests.Infrastructure;
using GalMud.Server.World;
using Microsoft.Extensions.DependencyInjection;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-022 engine tests (T101): an automated alert ends when its operation ends (project lead, 2026-12-10). The
/// only automated alert today is the yellow that a flip and burn raises.
/// </summary>
public sealed class Inc022EngineTests
{
    private const double Dt = NavEngine.Dt;
    private const double FlipSeconds = 120; // an 18 s turn (180° at 10°/s), then 60 s braking 300 m/s at 5 m/s², with room to spare

    /// <summary>A ship at 300 m/s along +x at the given alert, put into an emergency stop and stepped once.</summary>
    private static (SystemState Sys, ShipState Ship) EmergencyStop(Alert alert)
    {
        var sys = new SystemState(1);
        var ship = new ShipState(10, 1, HullSpec.Tutorial, Vec3.Zero) { VelocityKmS = new Vec3(0.3, 0, 0), Facing = Vec3.UnitX, Alert = alert };
        sys.Ships.Add(ship.Id, ship);
        NavEngine.Engage(sys, ship, new ReplaceOrder("emergency stop", new StopOrder { Emergency = true }));
        NavEngine.Step(sys, Dt);
        Assert.True(ship.FlipAndBurn, "did not flip and burn");
        return (sys, ship);
    }

    private static void Finish(SystemState sys, ShipState ship)
    {
        for (var i = 0; i < (int)(FlipSeconds / Dt) && ship.FlipAndBurn; i++) NavEngine.Step(sys, Dt);
        Assert.False(ship.FlipAndBurn, "the flip and burn never ended");
        Assert.Equal("stopped", ship.Phase);
    }

    [Fact]
    public void T101_FlipAndBurn_YellowEndsWithTheFlip()
    {
        var (sys, ship) = EmergencyStop(Alert.Green);
        Assert.Equal(Alert.Yellow, ship.Alert);
        Assert.Equal(Alert.Green, ship.AlertBeforeAuto);
        Finish(sys, ship);
        Assert.Equal(Alert.Green, ship.Alert);
        Assert.Null(ship.AlertBeforeAuto);
    }

    [Theory]
    [InlineData(Alert.Yellow)]
    [InlineData(Alert.Red)]
    public void T101_AlertAlreadyRaised_IsNotTheShipsToLower(Alert alert)
    {
        var (sys, ship) = EmergencyStop(alert);
        Assert.Equal(alert, ship.Alert);
        Assert.Null(ship.AlertBeforeAuto);
        Finish(sys, ship);
        Assert.Equal(alert, ship.Alert);
    }
}

/// <summary>INC-022 server test (T101): on the live simulation, the pilot's ALERT outlasts an automated one.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc022Tests : GameTestBase
{
    public Inc022Tests(PostgresFixture db) : base(db) { }

    [Theory]
    [InlineData(null, Alert.Green)]
    [InlineData("ALERT RED", Alert.Red)]
    [InlineData("ALERT YELLOW", Alert.Yellow)]
    [InlineData("ALERT GREEN", Alert.Green)]
    public async Task T101_FlipOnTheServer_EndsItsAlert_UnlessThePilotSetOne(string? command, Alert expected)
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var _c = client;
        var shipId = (await client.SendAsync("WHERE")).GetProperty("ship").GetProperty("id").GetInt64();
        var host = Server.Services.GetRequiredService<SimulationHost>();

        // Drifting at 1 m/s at green, an emergency stop flips and burns; the thrusters finish it in about 2 s.
        host.WithShip(shipId, (sys, ship) =>
        {
            ship.VelocityKmS = new Vec3(0.001, 0, 0);
            NavEngine.Engage(sys, ship, new ReplaceOrder("emergency stop", new StopOrder { Emergency = true }));
            return 0;
        }, 0);
        await WaitFor(host, shipId, s => s.FlipAndBurn);
        Assert.Equal(Alert.Yellow, host.WithShip(shipId, (_, s) => s.Alert, Alert.Green));

        if (command is not null) AssertOk(await client.SendAsync(command));
        await WaitFor(host, shipId, s => !s.FlipAndBurn);
        Assert.Equal(expected, host.WithShip(shipId, (_, s) => s.Alert, Alert.Green));
    }

    private static async Task WaitFor(SimulationHost host, long shipId, Func<ShipState, bool> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (host.WithShip(shipId, (_, s) => condition(s), false)) return;
            await Task.Delay(50);
        }
        Assert.Fail("timed out waiting for the ship");
    }
}

/// <summary>INC-022 tests (T102): the order history is saved with the ship and outlasts a freeze.</summary>
public sealed class Inc022HistoryJsonTests
{
    [Fact]
    public void T102_History_RoundTrips_WithRealTimes()
    {
        var saveAt = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var history = new[]
        {
            new OrderRecord("orbit", new OrbitOrder(new TargetRef(TargetKind.Body, 3, "Home I"), 56, 7) { SpeedMs = 50 }, 100),
            new OrderRecord("hold", new HoldOrder(new Vec3(1, 2, 3)), 130),
        };
        // Saved at simulated time 160: the orders took effect 60 s and 30 s before.
        var json = OrderRecord.ToJson(history, 160, saveAt);
        var first = System.Text.Json.JsonDocument.Parse(json).RootElement[0].GetProperty("atUtc").GetString();
        Assert.Equal(saveAt.AddSeconds(-60), DateTimeOffset.Parse(first!, System.Globalization.CultureInfo.InvariantCulture));

        // Loaded an hour later at simulated time 0: an hour of freeze is counted.
        var loaded = OrderRecord.FromJson(json, saveAt.AddHours(1));
        Assert.Equal(new[] { "orbit", "hold" }, loaded.Select(r => r.Verb));
        Assert.Equal(-3660, loaded[0].AtS, 6);
        Assert.Equal(-3630, loaded[1].AtS, 6);
        Assert.Equal(50, ((OrbitOrder)loaded[0].Order).SpeedMs);
        Assert.Equal(new Vec3(1, 2, 3), ((HoldOrder)loaded[1].Order).Anchor);
        Assert.Empty(OrderRecord.FromJson("[]", saveAt));
    }
}

/// <summary>INC-022 server test (T102): a pilot who reconnects after a freeze sees the orders they gave.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc022FreezeTests : GameTestBase
{
    public Inc022FreezeTests(PostgresFixture db) : base(db) { }

    [Fact]
    public async Task T102_OrderHistory_OutlastsAFreeze()
    {
        var (client, name) = await RegisterAndLogonAsync();
        var list = await client.SendAsync("LIST");
        var beacon = Objects(list).First(o => o.GetProperty("kind").GetString() == "beacon").GetProperty("id").GetString();
        var shipId = (await client.SendAsync("WHERE")).GetProperty("ship").GetProperty("id").GetInt64();
        AssertOk(await client.SendAsync("ALERT RED"));
        AssertOk(await client.SendAsync($"ORBIT {beacon} AT 5"));
        AssertOk(await client.SendAsync("HOLD"));
        await client.DisposeAsync();

        // Wait for the system to freeze (the ship leaves the simulation).
        var host = Server.Services.GetRequiredService<SimulationHost>();
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (host.WithShip(shipId, (_, _) => true, false))
        {
            Assert.True(DateTime.UtcNow < deadline, "the system never froze");
            await Task.Delay(200);
        }
        await Task.Delay(1000); // a second frozen, which "ago" must count

        await using var again = await Server.ConnectAsync();
        AssertOk(await again.SendAsync($"LOGON {name} {Password}"));
        var orders = (await again.SendAsync("COURSE")).GetProperty("orders").EnumerateArray().ToList();
        Assert.Equal(new[] { "hold", "orbit" }, orders.Select(o => o.GetProperty("verb").GetString()));
        Assert.Equal(new[] { true, false }, orders.Select(o => o.GetProperty("active").GetBoolean()));
        Assert.True(orders[0].GetProperty("agoS").GetDouble() >= 1, "the frozen time was not counted");
    }
}
