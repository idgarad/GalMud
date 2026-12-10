using System.Collections.ObjectModel;
using System.Collections.Specialized;
using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>INC-021 client tests (T99-T100): banner windows, line styles, and lists updated in place.</summary>
public sealed class Inc021ClientTests
{
    private static LayoutHost Load(string script)
    {
        var host = new LayoutHost();
        host.Load(script, "test.lua");
        return host;
    }

    [Fact]
    public void T99_Banner_AndStyles_AreLayoutApi()
    {
        using var host = Load(
            """
            window{ id = 'b', kind = 'banner', view = 'operations' }
            window{ id = 'l', kind = 'list' }
            set_items('l', { { text = 'now', style = 'bold' }, { text = 'old', style = 'dim' },
                             { text = 'warn', style = 'alert', id = 'beacon:1', kind = 'beacon' }, 'plain' })
            set_text('b', 'one\ntwo')
            """);
        var banner = host.Windows.Single(w => w.Id == "b");
        Assert.Equal(WindowKind.Banner, banner.Kind);
        Assert.Equal("operations", banner.View);
        Assert.Equal(new[] { "one", "two" }, banner.Items);
        var list = host.Windows.Single(w => w.Id == "l").Entries;
        Assert.Equal(new string?[] { "bold", "dim", "alert", null }, list.Select(e => e.Style));
        Assert.Equal("beacon:1", list[2].ObjectId);

        var bad = Assert.Throws<LayoutException>(() => Load("window{ id = 'l', kind = 'list' } set_items('l', { { text = 'x', style = 'blink' } })"));
        Assert.Contains("'style' must be \"bold\", \"dim\", \"alert\" or nil", bad.Message);
    }

    [Fact]
    public void T99_DefaultLayout_ShowsTheTaskAtHand_OnEveryNavView()
    {
        using var host = new LayoutHost();
        var path = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        host.Load(File.ReadAllText(path), path);
        Assert.Contains(host.Views, v => v.Id == "operations" && v.Channels.Contains("nav"));

        Assert.Empty(host.DispatchChannel(Entries.Wrap("nav",
            """
            {"time":10,"km":[0,0,0],"alert":"red","phase":"orbiting","speedMs":120,"velocityKmS":[0,0,0],"facing":[1,0,0],
             "order":{"type":"orbit","target":"Home I-a Orbital","radiusKm":1,"speedMs":120},
             "pending":{"verb":"warpto","order":{"type":"warp","target":"Gate A","atKm":0},"expiresInS":25},
             "cas":{"engaged":false,"warnings":0},"flipAndBurn":false,"hullStress":0,"warp":null,
             "exCharges":{"ready":3,"total":3,"nextReadyInS":null},
             "orders":[{"verb":"orbit","order":{"type":"orbit","target":"Home I-a Orbital","radiusKm":1},"agoS":30,"active":true},
                       {"verb":"warpto","order":{"type":"warp","target":"Home I-a Orbital","atKm":0},"agoS":95,"active":false},
                       {"verb":"hold","order":{"type":"hold"},"agoS":200,"active":false},
                       {"verb":"stop","order":{"type":"stop"},"agoS":4000,"active":false}]}
            """)));

        foreach (var view in new[] { "command", "navigation", "cartography", "operations" })
        {
            var task = host.Windows.Single(w => w.Id == "task_" + view);
            Assert.Equal(WindowKind.Banner, task.Kind);
            Assert.Equal(view, task.View);
            Assert.Equal(new[]
            {
                ("NOW: Orbit Home I-a Orbital at 1.0 km  |  orbiting  |  120 m/s", "bold"),
                ("AWAITING ENGAGE: Warp to Gate A  (lapses in 25 s)", "alert"),
                ("before: Warp to Home I-a Orbital  (2 min ago)", "dim"),
                ("before: Hold position  (3 min ago)", "dim"),
            }, task.Entries.Select(e => (e.Text, e.Style!)));
        }

        var log = host.Windows.Single(w => w.Id == "orders");
        Assert.Equal("operations", log.View);
        Assert.Equal(4, log.Entries.Count);
        Assert.Equal("bold", log.Entries[0].Style);
        Assert.EndsWith("Orbit Home I-a Orbital at 1.0 km   (active)", log.Entries[0].Text);
        Assert.Contains("1.1 h ago", log.Entries[3].Text);
        Assert.Null(log.Entries[3].Style);
    }

    [Fact]
    public void T100_LiveRows_UpdateInPlace_ChangingOnlyTheTail()
    {
        var rows = new ObservableCollection<RowModel>();
        var events = new List<NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => events.Add(e.Action);

        LiveRows.Update(rows, new[] { new ListItem("a"), new ListItem("b"), new ListItem("c") });
        var kept = rows.ToList();
        var changed = new List<string>();
        foreach (var r in kept) r.PropertyChanged += (_, _) => changed.Add(r.Item.Text);
        events.Clear();

        // Same count, new content: no collection change at all, so no row is rebuilt under the pointer.
        LiveRows.Update(rows, new[] { new ListItem("a"), new ListItem("B", "beacon:1", "beacon"), new ListItem("c", Style: "bold") });
        Assert.Empty(events);
        Assert.Equal(kept, rows);
        Assert.Equal(new[] { "B", "c" }, changed);
        Assert.Equal("beacon:1", rows[1].Item.ObjectId);

        // Shorter, then longer: rows go and come only at the end.
        LiveRows.Update(rows, new[] { new ListItem("x") });
        Assert.Same(kept[0], rows[0]);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Remove }, events);
        events.Clear();
        LiveRows.Update(rows, new[] { new ListItem("x"), new ListItem("y") });
        Assert.Same(kept[0], rows[0]);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Add }, events);
    }
}
