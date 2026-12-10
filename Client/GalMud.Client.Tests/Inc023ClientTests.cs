using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>INC-023 client tests (T104-T105): channel entries (ADR 006) and log windows that merge channels.</summary>
public sealed class Inc023ClientTests
{
    private static LayoutHost Load(string script)
    {
        var host = new LayoutHost();
        host.Load(script, "test.lua");
        return host;
    }

    private static string At(int second) => $"2026-12-10T12:00:{second:00}.0000000Z";

    [Fact]
    public void T104_LogWindow_MergesSources_InTimeOrder_WithFilterAndMax()
    {
        // The captain's view from the lead's example: hits and misses from the missile and gun channels, drones left out.
        using var host = Load(
            """
            window{ id = 'hits', kind = 'log', view = 'tactical', sources = { 'missiles', 'guns' }, max = 3,
              filter = function(e) return e.data.result ~= 'tracking' end,
              format = function(e)
                if e.data.skip then return nil end
                return { text = e.channel .. ' ' .. e.data.result, style = e.data.result == 'hit' and 'bold' or nil }
              end }
            """);
        var log = host.Windows.Single(w => w.Id == "hits");
        Assert.Equal(WindowKind.Log, log.Kind);
        Assert.Equal(new[] { "missiles", "guns" }, log.Sources);
        Assert.Equal(new[] { "missiles", "guns" }, host.Channels); // the client subscribes to what logs draw on

        Assert.Empty(host.DispatchChannel(Entries.Wrap("guns", """{"result":"miss"}""", seq: 1, utc: At(2))));
        Assert.Empty(host.DispatchChannel(Entries.Wrap("missiles", """{"result":"hit"}""", seq: 1, utc: At(1)))); // arrives late: goes first
        Assert.Empty(host.DispatchChannel(Entries.Wrap("missiles", """{"result":"tracking"}""", seq: 2, utc: At(3)))); // filtered out
        Assert.Empty(host.DispatchChannel(Entries.Wrap("drones", """{"result":"hit"}""", seq: 1, utc: At(3)))); // not a source
        Assert.Empty(host.DispatchChannel(Entries.Wrap("guns", """{"result":"hit","skip":true}""", seq: 2, utc: At(3)))); // format: nil
        Assert.Equal(new[] { "missiles hit", "guns miss" }, log.Items);
        Assert.Equal(new string?[] { "bold", null }, log.Entries.Select(e => e.Style));

        Assert.Empty(host.DispatchChannel(Entries.Wrap("guns", """{"result":"hit"}""", seq: 3, utc: At(4))));
        Assert.Empty(host.DispatchChannel(Entries.Wrap("missiles", """{"result":"miss"}""", seq: 3, utc: At(5))));
        Assert.Equal(new[] { "guns miss", "guns hit", "missiles miss" }, log.Items); // max 3: the oldest goes

        var bad = Assert.Throws<LayoutException>(() => Load("window{ id = 'l', kind = 'log', sources = { 'nav' } }"));
        Assert.Contains("a log needs a 'format' function", bad.Message);
        bad = Assert.Throws<LayoutException>(() => Load("window{ id = 'l', kind = 'log', format = function(e) return '' end }"));
        Assert.Contains("a log needs 'sources'", bad.Message);
        bad = Assert.Throws<LayoutException>(() => Load("window{ id = 'l', kind = 'log', sources = { 'nav' }, filter = 1, format = function(e) return '' end }"));
        Assert.Contains("'filter' must be a function", bad.Message);

        using var failing = Load("window{ id = 'l', kind = 'log', sources = { 'nav' }, format = function(e) error('no format') end }");
        Assert.Contains(failing.DispatchChannel(Entries.Wrap("nav", "{}")), e => e.StartsWith("log 'l':") && e.Contains("no format"));
    }

    [Fact]
    public void T105_DefaultLayout_ShipsLog_KeepsOnlyChanges()
    {
        using var host = new LayoutHost();
        var path = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        host.Load(File.ReadAllText(path), path);
        var log = host.Windows.Single(w => w.Id == "shiplog");
        Assert.Equal(("operations", WindowKind.Log), (log.View, log.Kind));

        string Nav(string alert, string phase) =>
            $$"""{"time":1,"km":[0,0,0],"alert":"{{alert}}","order":null,"pending":null,"phase":"{{phase}}","speedMs":0,"velocityKmS":[0,0,0],"facing":[1,0,0],"cas":{"engaged":false,"warnings":0},"flipAndBurn":false,"hullStress":0,"warp":null,"exCharges":{"ready":3,"total":3,"nextReadyInS":null},"orders":[]}""";
        var seq = 0;
        foreach (var (alert, phase) in new[] { ("green", "idle"), ("green", "idle"), ("yellow", "aligning"), ("yellow", "aligning"), ("red", "in_transit") })
        {
            seq++;
            Assert.Empty(host.DispatchChannel(Entries.Wrap("nav", Nav(alert, phase), seq: seq, utc: At(seq))));
        }
        Assert.Equal(3, log.Items.Count);
        Assert.StartsWith("12:00:01  alert GREEN", log.Items[0]);
        Assert.EndsWith("in transit", log.Items[2]);
        Assert.Equal("alert", log.Entries[2].Style);
    }
}
