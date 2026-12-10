using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>INC-011 client tests (T77-T78): menus on list objects, declared in Lua. Test IDs match docs/work.md.</summary>
public sealed class Inc011ClientTests
{
    private static LayoutHost Load(string script)
    {
        var host = new LayoutHost();
        host.Load(script, "test.lua");
        return host;
    }

    private const string Lists = """
        window{ id = "list", kind = "list" }
        on("list", function(r)
          set_items("list", {
            "a plain line",
            { text = "beacon", id = "beacon:1", kind = "beacon" },
            { text = "planet", id = "body:2", kind = "planet" },
            { text = "odd id", id = "beacon:1 AT 0m;", kind = "beacon" },
          })
        end)
        """;

    [Fact]
    public void T77_Menus_ResolvePerKind_WithTheIdFilledIn()
    {
        using var host = Load(Lists + """
            menu{ kind = "*", items = { { label = "Approach", command = "APPROACH {id}" } } }
            menu{ kind = { "beacon", "ship" }, items = {
              { label = "Warp to", items = {
                { label = "0 m", command = "WARPTO {id} AT 0m" },
                { label = "Far", items = { { label = "100 km", command = "WARPTO {id} AT 100km" } } } } } } }
            """);
        Assert.Empty(host.Dispatch("""{"cmd":"list","ok":true}"""));
        var entries = host.Windows.Single().Entries;
        Assert.Equal(new[] { "a plain line", "beacon", "planet", "odd id" }, host.Windows.Single().Items);

        Assert.Empty(host.MenuFor(entries[0])); // no object
        Assert.Empty(host.MenuFor(entries[3])); // not a plain id: never put into a command

        var beacon = host.MenuFor(entries[1]);
        Assert.Equal(new[] { "Approach", "Warp to" }, beacon.Select(e => e.Label));
        Assert.Equal("APPROACH beacon:1", beacon[0].Command);
        Assert.Null(beacon[1].Command);
        Assert.Equal("WARPTO beacon:1 AT 0m", beacon[1].Items[0].Command);
        Assert.Equal("WARPTO beacon:1 AT 100km", beacon[1].Items[1].Items[0].Command);

        var planet = host.MenuFor(entries[2]);
        Assert.Equal("APPROACH body:2", Assert.Single(planet).Command);

        // Picking by path, as galmud-cli --pick does; a bad pick says what there is.
        Assert.Equal("WARPTO beacon:1 AT 0m", host.Pick("list", 2, "warp to>0 M"));
        Assert.Equal("WARPTO beacon:1 AT 100km", host.Pick("list", 2, "Warp to>Far>100 km"));
        Assert.Contains("there is: Approach, Warp to", Assert.Throws<ArgumentException>(() => host.Pick("list", 2, "Orbit")).Message);
        Assert.Contains("submenu", Assert.Throws<ArgumentException>(() => host.Pick("list", 2, "Warp to")).Message);
        Assert.Contains("has no menu", Assert.Throws<ArgumentException>(() => host.Pick("list", 1, "Approach")).Message);
        Assert.Contains("4 lines", Assert.Throws<ArgumentException>(() => host.Pick("list", 9, "Approach")).Message);
    }

    [Theory]
    [InlineData("menu{ items = { { label = 'A', command = 'X' } } }", "'kind' is required")]
    [InlineData("menu{ kind = {}, items = { { label = 'A', command = 'X' } } }", "lists no kinds")]
    [InlineData("menu{ kind = '*' }", "'items' must be a list")]
    [InlineData("menu{ kind = '*', items = {} }", "'items' is empty")]
    [InlineData("menu{ kind = '*', items = { { command = 'X' } } }", "'label' is required")]
    [InlineData("menu{ kind = '*', items = { { label = 'A' } } }", "either 'command' or 'items'")]
    [InlineData("menu{ kind = '*', items = { { label = 'A', command = 'X', items = { { label = 'B', command = 'Y' } } } } }", "either 'command' or 'items'")]
    [InlineData("menu{ kind = '*', items = { { label = 'A', command = 'WARPTO {name}' } } }", "unknown placeholder {name}")]
    [InlineData("menu{ kind = '*', items = { { label = 'A', command = 'X\\nY' } } }", "one line")]
    [InlineData("menu{ kind = '*', items = { { label = 'A', items = { { label = 'B', items = { { label = 'C', items = { { label = 'D', items = { { label = 'E', command = 'X' } } } } } } } } } } }", "nest at most")]
    public void T77_BadMenus_StopTheLoad(string script, string message) =>
        Assert.Contains(message, Assert.Throws<LayoutException>(() => Load(script)).Message);

    [Fact]
    public async Task T78_DefaultLayout_WarpToZeroOnTheDerelict()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        await using var server = new FakeServer(command => command == "LIST"
            ? """
              {"cmd":"list","ok":true,"channel":1,"objects":[
                {"index":1,"id":"body:2","source":"ch1","kind":"planet","name":"Home I","rangeKm":6372.2,"bearing":180.3,"pitch":-1.5},
                {"index":2,"id":"beacon:1","source":"ch1","kind":"beacon","name":null,"rangeKm":20.0,"bearing":0.3,"pitch":1.5}]}
              """
            : """{"cmd":"warpto","ok":true,"status":"pending","confirm":["ENGAGE"],"expiresInS":60,"order":{"type":"warp","target":"beacon:1","km":[1,2,3],"atKm":0,"speedMs":300,"override":false},"notes":["safe_radius_added"],"messages":[]}""");
        await using var session = ClientSession.FromLayoutFile(path);
        await session.AttachAsync(server.Connection, "fake");
        await session.ExecuteAsync("LIST");

        // Right-click the derelict (line 2 of Channel 1): Warp to > 0 m.
        var channel1 = session.Layout.Windows.Single(w => w.Id == "channel1");
        var menu = session.Layout.MenuFor(channel1.Entries[1]);
        Assert.Equal(new[] { "Orbit", "Approach", "Keep range", "Go to", "Warp to", "Align to" }, menu.Select(e => e.Label));
        var warp = menu.Single(e => e.Label == "Warp to");
        Assert.Equal("WARPTO beacon:1", warp.Items[0].Command); // Default
        await session.ChooseAsync(warp.Items.Single(e => e.Label == "0 m"));
        Assert.Equal(new[] { "LIST", "WARPTO beacon:1 AT 0m" }, server.Received);

        // The other entries build the commands the server takes.
        Assert.Equal("ORBIT beacon:1 ATSPEED 100", session.Layout.Pick("channel1", 2, "Orbit>At speed>100 m/s"));
        Assert.Equal("ORBIT body:2 ATDISTANCE 500m", session.Layout.Pick("channel1", 1, "Orbit>At distance>500 m>Default speed"));
        Assert.Equal("KEEP RANGE beacon:1 8m", session.Layout.Pick("channel1", 2, "Keep range>8 m"));
        Assert.Equal("APPROACH beacon:1 WITHIN 1km", session.Layout.Pick("channel1", 2, "Approach>1 km"));
        Assert.Equal("GOTO beacon:1 R 10km", session.Layout.Pick("channel1", 2, "Go to>10 km"));
    }
}
