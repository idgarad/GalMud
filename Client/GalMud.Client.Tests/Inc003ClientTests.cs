using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>Acceptance tests for INC-003 that need no server (T22-T28). Test IDs match docs/work.md.</summary>
public sealed class Inc003ClientTests
{
    private static readonly TimeSpan ShortBudget = TimeSpan.FromMilliseconds(200);

    private static LayoutHost Load(string script, TimeSpan? budget = null)
    {
        var host = new LayoutHost(budget);
        host.Load(script, "test.lua");
        return host;
    }

    [Fact]
    public void T22_Sandbox_RemovesDangerousGlobals()
    {
        var checks = string.Join("\n", LayoutHost.RemovedGlobals.Select(g => $"if {g} ~= nil then error('{g} is reachable') end"));
        using var host = Load("window{ id = 'w' }\n" + checks + "\nset_text('w', 'clean')");
        Assert.Equal("clean", host.Windows.Single().Text);
        // Spot-check the list itself covers the escape routes named in ADR 003.
        Assert.Superset(new HashSet<string> { "os", "io", "package", "require", "load", "loadfile", "dofile", "debug", "luanet" },
            LayoutHost.RemovedGlobals.ToHashSet());
    }

    [Fact]
    public void T23_RunawayScripts_AreStopped_AndHostKeepsWorking()
    {
        using (var runaway = new LayoutHost(ShortBudget))
        {
            var ex = Assert.Throws<LayoutException>(() => runaway.Load("while true do end", "loop.lua"));
            Assert.Contains("time budget", ex.Message);
        }

        using var host = Load(
            """
            window{ id = 'w' }
            on('spin', function(r) while true do end end)
            on('ping', function(r) set_text('w', 'pong') end)
            """, ShortBudget);
        var started = DateTime.UtcNow;
        var errors = host.Dispatch("""{"cmd":"spin","ok":true}""");
        Assert.Contains(errors, e => e.Contains("time budget"));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5), "runaway handler was not stopped promptly");
        Assert.Empty(host.Dispatch("""{"cmd":"ping","ok":true}"""));
        Assert.Equal("pong", host.Windows.Single().Text);
    }

    [Fact]
    public void T24_Layout_DeclaresWindowsAndButtonsInOrder()
    {
        using var host = Load(
            """
            window{ id = 'ship', title = 'Ship', kind = 'text' }
            window{ id = 'contacts', title = 'Contacts', kind = 'list' }
            button{ label = 'Scan', command = 'SCAN' }
            button{ label = 'Ch 1', command = 'LIST CHANNEL 1' }
            """);
        Assert.Equal(new[] { ("ship", "Ship", WindowKind.Text), ("contacts", "Contacts", WindowKind.List) },
            host.Windows.Select(w => (w.Id, w.Title, w.Kind)));
        Assert.Equal(new[] { new MacroButton("Scan", "SCAN"), new MacroButton("Ch 1", "LIST CHANNEL 1") }, host.Buttons);
    }

    [Fact]
    public void T25_Replies_AreRoutedByCmd_ToWindowContent()
    {
        using var host = Load(
            """
            window{ id = 'status', kind = 'text' }
            window{ id = 'contacts', kind = 'list' }
            on('scan', function(r)
              local lines = {}
              for _, c in ipairs(r.contacts) do lines[#lines + 1] = c.id .. ' ' .. c.rangeKm end
              set_items('contacts', lines)
            end)
            on('*', function(r) set_text('status', r.cmd .. ' ' .. tostring(r.ok) .. ' ' .. tostring(r.missing)) end)
            """);
        Assert.Empty(host.Dispatch(
            """{"cmd":"scan","ok":true,"missing":null,"contacts":[{"id":"contact:1","rangeKm":20},{"id":"contact:2","rangeKm":75.5}]}"""));
        Assert.Equal(new[] { "contact:1 20", "contact:2 75.5" }, host.Windows[1].Items);
        Assert.Equal("scan true nil", host.Windows[0].Text);

        // A reply with no handler of its own still reaches "*" and leaves other windows alone.
        Assert.Empty(host.Dispatch("""{"cmd":"where","ok":false}"""));
        Assert.Equal("where false nil", host.Windows[0].Text);
        Assert.Equal(2, host.Windows[1].Items.Count);
    }

    [Fact]
    public void T26_HandlerError_IsReported_AndLaterRepliesWork()
    {
        using var host = Load(
            """
            window{ id = 'w' }
            on('bad', function(r) error('broken handler') end)
            on('typo', function(r) set_text('no-such-window', 'x') end)
            on('good', function(r) set_text('w', 'fine') end)
            """);
        Assert.Contains(host.Dispatch("""{"cmd":"bad","ok":true}"""), e => e.Contains("broken handler"));
        Assert.Contains(host.Dispatch("""{"cmd":"typo","ok":true}"""), e => e.Contains("no-such-window"));
        Assert.Contains(host.Dispatch("not json"), e => e.Contains("not JSON"));
        Assert.Empty(host.Dispatch("""{"cmd":"good","ok":true}"""));
        Assert.Equal("fine", host.Windows.Single().Text);
    }

    [Fact]
    public async Task T27_Log_MasksPasswords_AndKeepsRepliesExact()
    {
        const string reply = """{"cmd":"x","ok":true,"note":"<exact> bytes"}""";
        await using var server = new FakeServer(_ => reply);
        await using var session = new ClientSession(Load("window{ id = 'w' }"));
        await session.AttachAsync(server.Connection, "fake");

        await session.ExecuteAsync("REGISTER Pilot hunter2-secret");
        await session.ExecuteAsync("logon Pilot 'quoted secret' SHIP 4");
        await session.ExecuteAsync("LIST CHANNEL 1");

        // The server receives the real commands; the log never shows the passwords.
        Assert.Equal(new[] { "REGISTER Pilot hunter2-secret", "logon Pilot 'quoted secret' SHIP 4", "LIST CHANNEL 1" }, server.Received);
        var sent = session.Log.Entries.Where(e => e.Kind == LogKind.Sent).Select(e => e.Text).ToArray();
        Assert.Equal(new[] { "REGISTER Pilot ********", "logon Pilot ******** SHIP 4", "LIST CHANNEL 1" }, sent);
        Assert.DoesNotContain(session.Log.Entries, e => e.Text.Contains("secret"));
        Assert.All(session.Log.Entries.Where(e => e.Kind == LogKind.Received), e => Assert.Equal(reply, e.Text));
    }

    [Fact]
    public async Task T28_MacroButton_SendsItsExactCommand()
    {
        await using var server = new FakeServer(_ => """{"cmd":"scan","ok":true,"contacts":[]}""");
        await using var session = new ClientSession(Load("button{ label = 'Scan', command = 'SCAN PASSIVE' }"));
        await session.AttachAsync(server.Connection, "fake");

        await session.PressAsync(session.Layout.Buttons.Single());

        Assert.Equal(new[] { "SCAN PASSIVE" }, server.Received);
    }
}
