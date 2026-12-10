using GalMud.Client.Core;
using GalMud.Server.Tests.Infrastructure;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-003 end to end: the client core with the shipped default layout, against the real server and database (T29).
/// The other INC-003 tests need no server and live in Client/GalMud.Client.Tests.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc003Tests : GameTestBase
{
    public Inc003Tests(PostgresFixture db) : base(db) { }

    [Fact]
    public async Task T29_DefaultLayout_ShowsShipChannel1AndDerelictContact()
    {
        var layoutPath = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        await using var session = ClientSession.FromLayoutFile(layoutPath);
        await session.AttachAsync(new GameConnection(await Server.ConnectSocketAsync()), "test server");

        var name = NewName();
        foreach (var command in new[] { $"REGISTER {name} {Password}", $"LOGON {name} {Password}", "WHERE", "LIST", "SCAN" })
            await session.ExecuteAsync(command);

        var log = string.Join("\n", session.Log.Entries.Select(e => $"{e.Kind}: {e.Text}"));
        Assert.DoesNotContain(session.Log.Entries, e => e.Kind == LogKind.Client && e.Text.StartsWith("Layout error"));
        // Since INC-006 a successful LOGON is followed by the default layout's feed subscriptions.
        Assert.Equal(new[] { "register", "logon", "subscribe", "subscribe", "subscribe", "where", "list", "scan" },
            session.Log.Entries.Where(e => e.Kind == LogKind.Received)
                .Select(e => System.Text.Json.JsonDocument.Parse(e.Text).RootElement.GetProperty("cmd").GetString()));
        Assert.DoesNotContain(Password, log);

        LayoutWindow Window(string id) => session.Layout.Windows.Single(w => w.Id == id);
        Assert.StartsWith("Tutorial Vessel", Window("ship").Text);
        Assert.Contains("System:   Home", Window("ship").Text);
        Assert.Equal(7, Window("channel1").Items.Count);
        Assert.Contains(Window("channel1").Items, line => line.Contains("beacon") && line.Contains("(unidentified)") && line.Contains("20.0 km"));
        var contact = Assert.Single(Window("contacts").Items);
        Assert.Contains("contact:1", contact);
        Assert.Contains("20.0 km", contact);
        Assert.Equal("OK: scan", Window("status").Text);
    }
}
