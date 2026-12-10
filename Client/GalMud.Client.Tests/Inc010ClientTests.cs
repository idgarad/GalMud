using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>INC-010 client test (T74): the default layout shows a precision range in metres.</summary>
public sealed class Inc010ClientTests
{
    private static string Nav(string order) => Entries.Wrap("nav", $$$"""
        {"time":12.5,"km":[1,2,3],"alert":"yellow","order":{{{order}}},
         "pending":null,"phase":"at_range","speedMs":0.1,"velocityKmS":[0.0001,0,0],"facing":[1,0,0],
         "cas":{"engaged":false,"warnings":0},"flipAndBurn":false,"hullStress":0,
         "warp":null,"exCharges":{"ready":3,"total":3,"nextReadyInS":null}}
        """);

    [Fact]
    public void T74_DefaultLayout_ShowsMetreRanges()
    {
        using var host = new LayoutHost();
        var path = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        host.Load(File.ReadAllText(path), path);
        string Course() => host.Windows.Single(w => w.Id == "course").Text;

        Assert.Empty(host.DispatchChannel(Nav(
            """{"type":"keep_range","target":"1","rangeKm":0.008,"centreKm":0.308,"speedMs":300,"override":false}""")));
        Assert.Contains("Order:   keep_range 1 range 8 m,", Course());

        Assert.Empty(host.DispatchChannel(Nav(
            """{"type":"orbit","target":"1","radiusKm":1.5,"centreKm":1.8,"speedMs":30,"override":false}""")));
        Assert.Contains("Order:   orbit 1 at 1.5 km,", Course());
    }
}
