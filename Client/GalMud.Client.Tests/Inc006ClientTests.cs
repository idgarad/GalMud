using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>INC-006 client tests that need no server (T54-T57): views, channels and the plot window.</summary>
public sealed class Inc006ClientTests
{
    private static LayoutHost Load(string script)
    {
        var host = new LayoutHost();
        host.Load(script, "test.lua");
        return host;
    }

    private static async Task Eventually(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, $"timed out waiting for {what}");
            await Task.Delay(20);
        }
    }

    [Fact]
    public void T54_Views_HoldWindowsAndButtons_AndDeclareChannels()
    {
        using var host = Load(
            """
            view{ id = 'navigation', channels = { 'nav', 'grid' } }
            window{ id = 'summary', title = 'Summary' }
            window{ id = 'plot', kind = 'plot', view = 'navigation' }
            button{ label = 'Where', command = 'WHERE' }
            button{ label = 'Stop', command = 'ALL STOP', view = 'navigation' }
            """);

        Assert.Equal(new[] { "command", "navigation", "cartography", "tactical", "engineering", "operations" }, host.Views.Select(v => v.Id));
        Assert.Equal(new[] { "Command", "Navigation", "Stellar Cartography", "Tactical", "Engineering", "Operations" }, host.Views.Select(v => v.Title));
        Assert.Equal("command", host.Windows.Single(w => w.Id == "summary").View);
        Assert.Equal("navigation", host.Windows.Single(w => w.Id == "plot").View);
        Assert.Equal("command", host.Buttons.Single(b => b.Label == "Where").View);
        Assert.Equal("navigation", host.Buttons.Single(b => b.Label == "Stop").View);
        Assert.Equal(new[] { "nav", "grid" }, host.Views.Single(v => v.Id == "navigation").Channels);
        Assert.Equal(new[] { "nav", "grid" }, host.Channels);

        foreach (var bad in new[] { "window{ id = 'w', view = 'bridge' }", "button{ label = 'b', command = 'X', view = 'bridge' }", "view{ id = 'bridge' }" })
        {
            using var broken = new LayoutHost();
            var ex = Assert.Throws<LayoutException>(() => broken.Load(bad, "bad.lua"));
            Assert.Contains("bridge", ex.Message);
            Assert.Contains("navigation", ex.Message); // the error lists the views that exist
        }
    }

    [Fact]
    public async Task T55_Pushes_ReachChannelHandlers_AndRepliesStayMatched()
    {
        await using var server = new FakeServer(command => command switch
        {
            "WHERE" => new[] { Entries.Wrap("nav", """{"n":1}"""), """{"cmd":"where","ok":true}""" },
            _ => new[] { $$"""{"cmd":"{{command.ToLowerInvariant()}}","ok":true}""" },
        });
        var layout = Load(
            """
            view{ id = 'navigation', channels = { 'nav' } }
            window{ id = 'pos', view = 'navigation' }
            window{ id = 'last' }
            on_channel('nav', function(e) set_text('pos', 'n=' .. e.data.n .. ' seq=' .. e.seq .. ' ' .. e.owner) end)
            on_channel('broken', function(e) error('channel handler failed') end)
            on('*', function(r) set_text('last', r.cmd) end)
            """);
        await using var session = new ClientSession(layout);
        await session.AttachAsync(server.Connection, "fake");

        await session.ExecuteAsync("WHERE");
        Assert.Equal("n=1 seq=1 ship:1", layout.Windows.Single(w => w.Id == "pos").Text);
        Assert.Equal("where", layout.Windows.Single(w => w.Id == "last").Text);

        await server.PushAsync(Entries.Wrap("nav", """{"n":2}""", seq: 2));
        await Eventually(() => layout.Windows.Single(w => w.Id == "pos").Text == "n=2 seq=2 ship:1", "the unasked push");
        await session.ExecuteAsync("COURSE");
        Assert.Equal("course", layout.Windows.Single(w => w.Id == "last").Text);

        for (var i = 0; i < 3; i++) await server.PushAsync(Entries.Wrap("broken", "{}"));
        await Eventually(() => session.Log.FeedCount >= 5, "all pushes");

        Assert.Equal(new[] { """{"cmd":"where","ok":true}""", """{"cmd":"course","ok":true}""" },
            session.Log.Entries.Where(e => e.Kind == LogKind.Received).Select(e => e.Text));
        Assert.DoesNotContain(session.Log.Entries, e => e.Kind == LogKind.Received && e.Text.Contains("\"channel\""));
        // A failing channel handler is reported once, not on every push.
        Assert.Single(session.Log.Entries, e => e.Kind == LogKind.Client && e.Text.Contains("channel handler failed"));
    }

    [Fact]
    public async Task T56_SuccessfulLogon_SubscribesDeclaredChannelsOnce()
    {
        await using var server = new FakeServer(command => command switch
        {
            "LOGON pilot good-password" => """{"cmd":"logon","ok":true,"ship":{"id":1,"name":"S","hull":"tutorial"}}""",
            "LOGON pilot bad-password" => """{"cmd":"logon","ok":false,"error":{"code":"logon_failed","message":"no"}}""",
            _ => $$"""{"cmd":"{{command.Split(' ')[0].ToLowerInvariant()}}","ok":true}""",
        });
        var layout = Load(
            """
            view{ id = 'navigation', channels = { 'nav', 'grid' } }
            view{ id = 'command', channels = { 'nav' } }
            """);
        await using var session = new ClientSession(layout);
        await session.AttachAsync(server.Connection, "fake");

        await session.ExecuteAsync("LOGON pilot bad-password");
        Assert.Equal(new[] { "LOGON pilot bad-password" }, server.Received);

        await session.ExecuteAsync("LOGON pilot good-password");
        Assert.Equal(new[] { "LOGON pilot bad-password", "LOGON pilot good-password", "SUBSCRIBE NAV", "SUBSCRIBE GRID" }, server.Received);
        Assert.DoesNotContain(session.Log.Entries, e => e.Text.Contains("good-password"));
    }

    [Fact]
    public void T57_SetPlot_FillsThePlotModel()
    {
        using var host = Load(
            """
            window{ id = 'p', kind = 'plot' }
            window{ id = 't' }
            on('x', function(r) set_plot('p', { range_km = 50, points = {
              { x = 1, y = 2.5, label = '1', style = 'beacon' },
              { x = -3, y = 0 } } }) end)
            on('no_y', function(r) set_plot('p', { range_km = 50, points = { { x = 1 } } }) end)
            on('not_plot', function(r) set_plot('t', { range_km = 50, points = {} }) end)
            """);

        Assert.Empty(host.Dispatch("""{"cmd":"x","ok":true}"""));
        var plot = host.Windows.Single(w => w.Id == "p").Plot!;
        Assert.Equal(50, plot.RangeKm);
        Assert.Equal(2, plot.Points.Count);
        Assert.Equal(new PlotPoint(1, 2.5, "1", "beacon"), plot.Points[0]);
        Assert.Equal(new PlotPoint(-3, 0, "", "contact"), plot.Points[1]);

        Assert.Contains(host.Dispatch("""{"cmd":"no_y","ok":true}"""), e => e.Contains("'y'"));
        Assert.Contains(host.Dispatch("""{"cmd":"not_plot","ok":true}"""), e => e.Contains("not a plot"));
    }
}
