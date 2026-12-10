using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>INC-014 client test (T87): the default layout's Bookmarks list and its menus, and Align to on objects.</summary>
public sealed class Inc014ClientTests
{
    [Fact]
    public async Task T87_DefaultLayout_Bookmarks()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        await using var server = new FakeServer(command => command switch
        {
            "LIST" => """
                      {"cmd":"list","ok":true,"channel":1,"objects":[
                        {"index":1,"id":"beacon:1","source":"ch1","kind":"beacon","name":null,"rangeKm":20.0,"bearing":0.3,"pitch":1.5}]}
                      """,
            "BOOKMARKS" => """
                           {"cmd":"bookmarks","ok":true,"bookmarks":[
                             {"index":2,"id":"bookmark:7","name":"home","km":[1,2,3],"rangeKm":0.0,"bearing":0,"pitch":0},
                             {"index":3,"id":"bookmark:9","name":"far.1","km":[1001,2,3],"rangeKm":1000.0,"bearing":0,"pitch":0}]}
                           """,
            "BOOKMARK ahead" => """{"cmd":"bookmark","ok":true,"bookmark":{"index":4,"id":"bookmark:12","name":"ahead","km":[1,502,3],"rangeKm":500.0,"bearing":90,"pitch":0}}""",
            "UNBOOKMARK bookmark:7" => """{"cmd":"unbookmark","ok":true,"id":"bookmark:7","name":"home"}""",
            _ => """{"cmd":"warpto","ok":true,"status":"pending","confirm":["ENGAGE"],"expiresInS":60,"notes":[],"messages":[]}""",
        });
        await using var session = ClientSession.FromLayoutFile(path);
        await session.AttachAsync(server.Connection, "fake");

        var window = session.Layout.Windows.Single(w => w.Id == "bookmarks");
        Assert.Equal("navigation", window.View);
        await session.ExecuteAsync("BOOKMARKS");
        Assert.Equal(new[] { "bookmark:7", "bookmark:9" }, window.Entries.Select(e => e.ObjectId));
        Assert.Contains("far.1", window.Entries[1].Text);

        // A bookmark's menu: no ORBIT, APPROACH or KEEP RANGE, which the server refuses for a point.
        Assert.Equal(new[] { "Warp to", "Go to", "Align to", "Delete" }, session.Layout.MenuFor(window.Entries[1]).Select(e => e.Label));
        var warp = session.Layout.MenuFor(window.Entries[1]).Single(e => e.Label == "Warp to").Items.Single(e => e.Label == "Default");
        await session.ChooseAsync(warp);
        Assert.Equal("WARPTO bookmark:9", server.Received[^1]);
        Assert.Equal("WARPTO bookmark:9 AT 10km", session.Layout.Pick("bookmarks", 2, "Warp to > 10 km"));
        Assert.Equal("GOTO bookmark:9 R 1km", session.Layout.Pick("bookmarks", 2, "Go to > 1 km"));
        Assert.Equal("ALIGN TO bookmark:9", session.Layout.Pick("bookmarks", 2, "Align to"));
        Assert.Equal("UNBOOKMARK bookmark:9", session.Layout.Pick("bookmarks", 2, "Delete"));

        // BOOKMARK adds to the list and UNBOOKMARK takes away, without listing again.
        await session.ExecuteAsync("BOOKMARK ahead");
        Assert.Equal(new[] { "bookmark:7", "bookmark:9", "bookmark:12" }, window.Entries.Select(e => e.ObjectId));
        await session.ExecuteAsync("UNBOOKMARK bookmark:7");
        Assert.Equal(new[] { "bookmark:9", "bookmark:12" }, window.Entries.Select(e => e.ObjectId));

        // Objects gain Align to.
        await session.ExecuteAsync("LIST");
        Assert.Equal("ALIGN TO beacon:1", session.Layout.Pick("channel1", 1, "Align to"));
        Assert.Contains("Orbit", session.Layout.MenuFor(session.Layout.Windows.Single(w => w.Id == "channel1").Entries[0]).Select(e => e.Label));
    }
}
