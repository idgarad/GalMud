using System.Text.Json;
using GalMud.Server.Protocol;
using GalMud.Server.Tests.Infrastructure;

namespace GalMud.Server.Tests;

/// <summary>INC-009 test (T68): the manual's pages and the server's command words stay in step.</summary>
public sealed class Inc009ManualTests
{
    [Fact]
    public void T68_EveryCommandHasAPage_AndEveryPageIsACommand()
    {
        Assert.NotEmpty(Manual.Pages);
        foreach (var page in Manual.Pages)
        {
            Assert.False(string.IsNullOrWhiteSpace(page.Summary), $"{page.Name}: no summary");
            Assert.False(string.IsNullOrWhiteSpace(page.Usage), $"{page.Name}: no usage");
            Assert.True(page.Text.Length > 100, $"{page.Name}: the body is too short to explain anything");
            Assert.All(page.SeeAlso, s => Assert.NotNull(Manual.Find(s).Page));
        }

        var pageWords = Manual.Pages.SelectMany(Manual.Names).Select(n => n.Split(' ')[0]).ToHashSet();
        Assert.Empty(GameSession.Verbs.Where(v => !pageWords.Contains(v))); // commands with no page
        Assert.Empty(pageWords.Where(w => !GameSession.Verbs.Contains(w))); // pages for no command

        // A malformed page is refused.
        Assert.Throws<InvalidDataException>(() => Manual.Parse("bad", "NAME: X\nUSAGE: X\n---\nbody"));
        Assert.Throws<InvalidDataException>(() => Manual.Parse("bad", "NAME: X\nSUMMARY: s\nUSAGE: X\nbody"));
        Assert.Throws<InvalidDataException>(() => Manual.Parse("bad", "NAME: X\nSUMMARY: s\nUSAGE: X\nCOLOUR: red\n---\nbody"));
    }
}

/// <summary>INC-009 acceptance test (T69): MAN through the real server, before LOGON.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc009Tests : GameTestBase
{
    public Inc009Tests(PostgresFixture db) : base(db) { }

    private static string Name(JsonElement reply) => reply.GetProperty("name").GetString()!;

    [Fact]
    public async Task T69_Man_ListsAndFindsPages_BeforeLogon()
    {
        await using var client = await Server.ConnectAsync();

        var list = await client.SendAsync("MAN");
        AssertOk(list);
        var topics = list.GetProperty("topics").EnumerateArray().ToList();
        var names = topics.Select(t => t.GetProperty("name").GetString()!).ToList();
        Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal), names);
        Assert.Contains("WARPTO", names);
        Assert.Contains("ALL STOP", names);
        Assert.All(topics, t => Assert.False(string.IsNullOrWhiteSpace(t.GetProperty("summary").GetString())));

        var warp = await client.SendAsync("MAN warpto");
        AssertOk(warp);
        Assert.Equal("WARPTO", Name(warp));
        Assert.StartsWith("WARPTO <target>", warp.GetProperty("usage").GetString());
        Assert.Contains("H-Space", warp.GetProperty("text").GetString());
        Assert.Contains("COURSE", warp.GetProperty("seeAlso").EnumerateArray().Select(e => e.GetString()));

        Assert.Equal("ALL STOP", Name(await client.SendAsync("MAN ALL STOP")));
        Assert.Equal("ALL STOP", Name(await client.SendAsync("MAN  all   stop")));
        Assert.Equal("KEEP RANGE", Name(await client.SendAsync("MAN KEEP")));
        Assert.Equal("ENGAGE", Name(await client.SendAsync("MAN confirm")));

        AssertError(await client.SendAsync("MAN NOPE"), "unknown_topic");
        var ambiguous = await client.SendAsync("MAN E");
        AssertError(ambiguous, "unknown_topic");
        var message = ambiguous.GetProperty("error").GetProperty("message").GetString()!;
        Assert.Contains("ENGAGE", message);
        Assert.Contains("EMERGENCY STOP", message);

        // Unknown commands point at the manual.
        var unknown = await client.SendAsync("FLY");
        AssertError(unknown, "unknown_command");
        Assert.Contains("MAN", unknown.GetProperty("error").GetProperty("message").GetString());
    }
}
