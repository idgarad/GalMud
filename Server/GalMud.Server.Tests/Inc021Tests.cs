using System.Text.Json;
using GalMud.Server.Simulation;
using GalMud.Server.Tests.Infrastructure;
using GalMud.Server.World;

namespace GalMud.Server.Tests;

/// <summary>INC-021 engine test (T98): the ship's order history.</summary>
public sealed class Inc021EngineTests
{
    [Fact]
    public void T98_Engage_RecordsEachOrder_KeepsTheLast10()
    {
        var sys = new SystemState(1);
        var ship = new ShipState(10, 1, HullSpec.Tutorial, Vec3.Zero);
        sys.Ships.Add(ship.Id, ship);

        NavEngine.Engage(sys, ship, new ReplaceOrder("hold", new HoldOrder(null)));
        sys.Time = 5;
        NavEngine.Engage(sys, ship, new ChangeSpeed("speed", 50, false));
        Assert.Equal(new[] { "hold", "speed" }, ship.History.Select(h => h.Verb));
        Assert.Same(ship.Order, ship.History[^1].Order);
        Assert.Equal(5, ship.History[^1].AtS);

        for (var i = 0; i < 12; i++) NavEngine.Engage(sys, ship, new ReplaceOrder("goto", new GotoOrder(new Vec3(i + 1, 0, 0), $"{i}")));
        Assert.Equal(OrderRecord.Kept, ship.History.Count);
        Assert.Equal("11", ((GotoOrder)ship.History[^1].Order).Destination);
        Assert.Equal("2", ((GotoOrder)ship.History[0].Order).Destination);
    }
}

/// <summary>INC-021 server test (T98): COURSE and the nav feed carry the orders, newest first, the active one marked.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc021Tests : GameTestBase
{
    public Inc021Tests(PostgresFixture db) : base(db) { }

    [Fact]
    public async Task T98_CourseAndNav_ListOrders_NewestFirst_ActiveMarked()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var _c = client;
        var list = await client.SendAsync("LIST");
        AssertOk(list);
        var beacon = Objects(list).First(o => o.GetProperty("kind").GetString() == "beacon").GetProperty("id").GetString();

        // At green alert an order waits for ENGAGE and is not history yet.
        AssertOk(await client.SendAsync($"ORBIT {beacon} AT 5"));
        Assert.Empty(Orders(await client.SendAsync("COURSE")));

        AssertOk(await client.SendAsync("ENGAGE"));
        AssertOk(await client.SendAsync("ALERT RED"));
        AssertOk(await client.SendAsync("SPEED 50"));
        AssertOk(await client.SendAsync("HOLD"));

        var orders = Orders(await client.SendAsync("COURSE"));
        Assert.Equal(new[] { "hold", "speed", "orbit" }, orders.Select(o => o.GetProperty("verb").GetString()));
        Assert.Equal(new[] { "hold", "orbit", "orbit" }, orders.Select(o => o.GetProperty("order").GetProperty("type").GetString()));
        Assert.Equal(new[] { true, false, false }, orders.Select(o => o.GetProperty("active").GetBoolean()));
        Assert.Equal(50, orders[1].GetProperty("order").GetProperty("speedMs").GetDouble(), 6);
        Assert.All(orders, o => Assert.True(o.GetProperty("agoS").GetDouble() >= 0));

        AssertOk(await client.SendAsync("SUBSCRIBE NAV"));
        var push = await client.NextFeedAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(push);
        Assert.Equal(3, Orders(push.Value.GetProperty("data")).Count);
    }

    private static List<JsonElement> Orders(JsonElement report) => report.GetProperty("orders").EnumerateArray().ToList();
}
