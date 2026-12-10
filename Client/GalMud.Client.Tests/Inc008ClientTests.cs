using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>INC-008 client test (T67): the default layout shows a warp and the EX charges from the nav channel.</summary>
public sealed class Inc008ClientTests
{
    private static string Nav(string warp, string charges) => Entries.Wrap("nav", $$"""
        {"time":12.5,"km":[1,2,3],"alert":"green",
         "order":{"type":"warp","target":"4","km":[383000,0,0],"atKm":null,"speedMs":300,"override":false},
         "pending":null,"phase":"aligning","speedMs":12.0,"velocityKmS":[0.012,0,0],"facing":[1,0,0],
         "cas":{"engaged":false,"warnings":0},"flipAndBurn":false,"hullStress":0,
         "warp":{{warp}},"exCharges":{{charges}}}
        """);

    [Fact]
    public void T67_DefaultLayout_ShowsWarpAndCharges()
    {
        using var host = new LayoutHost();
        var path = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        host.Load(File.ReadAllText(path), path);
        string Course() => host.Windows.Single(w => w.Id == "course").Text;

        Assert.Empty(host.DispatchChannel(Nav(
            """{"destination":"4","phase":"aligning","spinupLeftS":6.5,"aligned":false,"transitLeftS":null}""",
            """{"ready":3,"total":3,"nextReadyInS":null}""")));
        Assert.Contains("Order:   warp 4", Course());
        Assert.Contains("Warp:    aligning to 4, spin-up 6.5 s, turning", Course());
        Assert.Contains("EX charges: 3/3", Course());
        Assert.DoesNotContain("next in", Course());

        Assert.Empty(host.DispatchChannel(Nav(
            """{"destination":"4","phase":"in_transit","spinupLeftS":0,"aligned":true,"transitLeftS":3.25}""",
            """{"ready":2,"total":3,"nextReadyInS":176.4}""")));
        Assert.Contains("Warp:    IN H-SPACE to 4, drop-out in 3.2 s", Course());
        Assert.Contains("EX charges: 2/3, next in 176 s", Course());

        // The nav computer's messages on an order reply show in the status window.
        Assert.Empty(host.Dispatch("""
            {"cmd":"warpto","ok":true,"status":"pending","confirm":["ENGAGE","ACCEPT","CONFIRM"],"expiresInS":60,
             "order":{"type":"warp","target":"4","km":[1,2,3],"atKm":50,"speedMs":300,"override":false},
             "notes":["safe_radius_added"],"messages":["Adding safe radius of destination object to the distance to correct destination."]}
            """));
        Assert.Contains("Nav: Adding safe radius of destination object to the distance to correct destination.",
            host.Windows.Single(w => w.Id == "status").Text);

        // After the drop-out there is no warp line.
        Assert.Empty(host.DispatchChannel(Nav("null", """{"ready":2,"total":3,"nextReadyInS":170}""")));
        Assert.DoesNotContain("Warp:", Course());
    }
}
