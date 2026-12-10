using System.Net.WebSockets;
using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>INC-013 client test (T83): a server that shuts down is answered and reported at once.</summary>
public sealed class Inc013ClientTests
{
    [Fact]
    public async Task T83_ServerClose_IsAnswered_AndLoggedAtOnce()
    {
        var layout = new LayoutHost();
        layout.Load("window{ id = 'w' }", "test.lua");
        await using var server = new FakeServer(_ => """{"cmd":"where","ok":true}""");
        await using var session = new ClientSession(layout);
        await session.AttachAsync(server.Connection, "fake");
        await session.ExecuteAsync("WHERE");
        Assert.True(session.IsConnected);

        var closed = new TaskCompletionSource();
        session.ConnectionClosed += () => closed.TrySetResult();
        await server.EvictAsync(WebSocketCloseStatus.EndpointUnavailable, "Server shutting down.");

        // Reported when it happens, without another command; the close is answered; the session is disconnected.
        Assert.True(await Task.WhenAny(closed.Task, Task.Delay(5000)) == closed.Task, "the session did not notice the close");
        Assert.Contains(session.Log.Entries, e => e.Kind == LogKind.Client && e.Text == "Server closed the connection: Server shutting down.");
        Assert.True(server.ClientClosed, "the client did not answer the server's close");
        Assert.False(session.IsConnected);

        // A disconnect the pilot asks for is not reported as a loss.
        await using var server2 = new FakeServer(_ => """{"cmd":"where","ok":true}""");
        var lost = false;
        session.ConnectionClosed += () => lost = true;
        await session.AttachAsync(server2.Connection, "fake 2");
        await session.DisconnectAsync();
        Assert.False(lost);
    }
}
