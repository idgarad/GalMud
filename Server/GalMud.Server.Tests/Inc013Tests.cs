using System.Diagnostics;
using System.Net.WebSockets;
using GalMud.Server.Tests.Infrastructure;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-013 acceptance test (T82): the server shuts down promptly with players connected, evicting each
/// session with a "going away" close. Uses its own server, so stopping it affects no other test.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc013Tests : GameTestBase
{
    public Inc013Tests(PostgresFixture db) : base(db) { }

    [Fact]
    public async Task T82_Shutdown_EvictsSessions_Promptly()
    {
        var name = NewName();
        var server = new GameServer(Db.ConnectionString);
        GameClient pilot;
        WebSocket silent;
        try
        {
            // A pilot flying an order, and a second connection that never reads anything.
            pilot = await server.ConnectAsync();
            AssertOk(await pilot.SendAsync($"REGISTER {name} {Password}"));
            AssertOk(await pilot.SendAsync($"LOGON {name} {Password}"));
            AssertOk(await pilot.SendAsync("ALERT RED"));
            AssertOk(await pilot.SendAsync("GOTO B90 P0 R20km"));
            AssertOk(await pilot.SendAsync("SUBSCRIBE NAV"));
            silent = await server.ConnectSocketAsync();
            await Task.Delay(500);
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }

        // Stopping the host must not wait for the players to leave.
        var clock = Stopwatch.StartNew();
        await server.DisposeAsync();
        clock.Stop();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"shutdown took {clock.Elapsed.TotalSeconds:F1} s with players connected");

        // The pilot was told why.
        Assert.True(await Task.WhenAny(pilot.Closed, Task.Delay(5000)) == pilot.Closed, "the pilot's connection was not closed");
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, pilot.CloseStatus);
        Assert.Equal("Server shutting down.", pilot.CloseDescription);
        await pilot.DisposeAsync();
        silent.Dispose();

        // The ship was released: it can be flown again on a new server.
        await using var again = await Server.ConnectAsync();
        AssertOk(await again.SendAsync($"LOGON {name} {Password}"));
        AssertOk(await again.SendAsync("COURSE"));
    }
}
