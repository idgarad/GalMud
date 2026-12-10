using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>INC-012 client test (T81): the default layout's menus offer MAX orbit speeds.</summary>
public sealed class Inc012ClientTests
{
    [Fact]
    public async Task T81_DefaultLayout_OrbitAtMaxSpeed()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        await using var server = new FakeServer(command => command == "LIST"
            ? """
              {"cmd":"list","ok":true,"channel":1,"objects":[
                {"index":1,"id":"beacon:1","source":"ch1","kind":"beacon","name":null,"rangeKm":20.0,"bearing":0.3,"pitch":1.5}]}
              """
            : """{"cmd":"orbit","ok":true,"status":"pending","confirm":["ENGAGE"],"expiresInS":60,"notes":["speed_max"],"messages":["Using the maximum speed for this order."]}""");
        await using var session = ClientSession.FromLayoutFile(path);
        await session.AttachAsync(server.Connection, "fake");
        await session.ExecuteAsync("LIST");

        var orbit = session.Layout.MenuFor(session.Layout.Windows.Single(w => w.Id == "channel1").Entries[0]).Single(e => e.Label == "Orbit");
        var oneKm = orbit.Items.Single(e => e.Label == "At distance").Items.Single(e => e.Label == "1 km");
        Assert.Equal(new[] { "Default speed", "Max speed" }, oneKm.Items.Select(e => e.Label));
        await session.ChooseAsync(oneKm.Items[1]);
        Assert.Equal(new[] { "LIST", "ORBIT beacon:1 ATDISTANCE 1km SPEED MAX" }, server.Received);
        Assert.Contains("Nav: Using the maximum speed for this order.", session.Layout.Windows.Single(w => w.Id == "status").Text);

        Assert.Equal("ORBIT beacon:1 ATDISTANCE 1km", session.Layout.Pick("channel1", 1, "Orbit > At distance > 1 km > Default speed"));
        Assert.Equal("ORBIT beacon:1 ATSPEED MAX", session.Layout.Pick("channel1", 1, "Orbit > At speed > Max"));
    }
}
