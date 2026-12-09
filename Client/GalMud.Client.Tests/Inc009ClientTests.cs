using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>INC-009 client test (T70): the default layout shows MAN replies in the Manual window.</summary>
public sealed class Inc009ClientTests
{
    [Fact]
    public void T70_DefaultLayout_ShowsManualPagesAndTheList()
    {
        using var host = new LayoutHost();
        var path = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        host.Load(File.ReadAllText(path), path);
        var manual = host.Windows.Single(w => w.Id == "manual");
        Assert.Equal("command", manual.View);
        Assert.Contains(host.Buttons, b => b.Command == "MAN" && b.View == "command");

        Assert.Empty(host.Dispatch("""
            {"cmd":"man","ok":true,"name":"ENGAGE","aliases":["ACCEPT","CONFIRM"],"summary":"Confirm the waiting order.",
             "usage":"ENGAGE | ACCEPT | CONFIRM","seeAlso":["ALERT","COURSE"],"text":"At green alert...\nSecond line."}
            """));
        Assert.Contains("ENGAGE (also ACCEPT, CONFIRM): Confirm the waiting order.", manual.Text);
        Assert.Contains("Usage: ENGAGE | ACCEPT | CONFIRM", manual.Text);
        Assert.Contains("At green alert...\nSecond line.", manual.Text);
        Assert.Contains("See also: ALERT, COURSE", manual.Text);

        Assert.Empty(host.Dispatch("""
            {"cmd":"man","ok":true,"topics":[{"name":"ALERT","summary":"Show or set the alert."},{"name":"WARPTO","summary":"Warp."}]}
            """));
        Assert.Contains("ALERT", manual.Text);
        Assert.Contains("Show or set the alert.", manual.Text);
        Assert.Contains("WARPTO", manual.Text);
        Assert.Contains("MAN <command>", manual.Text);
    }
}
