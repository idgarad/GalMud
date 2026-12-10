using System.Text.Json;
using GalMud.Server.Simulation;
using GalMud.Server.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-018 command regression suite (T96): one test per MAN page, each against a fresh home system on the real
/// server. Each runs every command word on its page and produces the documented errors it is marked as covering
/// (<see cref="CoversAttribute"/>); T95 checks that every command and documented error is covered somewhere.
/// When a command or a documented error is added, add it here.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc018CommandTests : GameTestBase
{
    public Inc018CommandTests(PostgresFixture db) : base(db) { }

    /// <summary>A new pilot on a fresh home system, with the ids LIST gives its objects.</summary>
    private sealed record Pilot(GameClient Client, string Name, IReadOnlyDictionary<string, string> Ids) : IAsyncDisposable
    {
        public string Beacon => Ids["beacon"];
        public string Star => Ids["star"];
        public string Planet => Ids["planet"];
        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }

    private async Task<Pilot> PilotAsync()
    {
        var (client, name) = await RegisterAndLogonAsync();
        var list = await client.SendAsync("LIST");
        AssertOk(list);
        var ids = Objects(list).GroupBy(o => o.GetProperty("kind").GetString()!)
            .ToDictionary(g => g.Key, g => g.First().GetProperty("id").GetString()!);
        return new Pilot(client, name, ids);
    }

    private static async Task<JsonElement> Ok(GameClient client, string command)
    {
        var reply = await client.SendAsync(command);
        AssertOk(reply);
        return reply;
    }

    private static async Task Error(GameClient client, string command, string code) =>
        AssertError(await client.SendAsync(command), code);

    private static string Status(JsonElement reply) => reply.GetProperty("status").GetString()!;

    // --- Accounts and the manual ------------------------------------------------------------------

    [Fact]
    [Covers("REGISTER", "invalid_arguments", "name_taken")]
    public async Task T96_Register()
    {
        await using var c = await Server.ConnectAsync();
        var name = NewName();
        await Ok(c, $"REGISTER {name} {Password}");
        await Error(c, $"REGISTER {name} {Password}", "name_taken");
        await Error(c, $"REGISTER {NewName()}", "invalid_arguments");
    }

    [Fact]
    [Covers("LOGON", "invalid_arguments", "logon_failed", "ship_not_available")]
    public async Task T96_Logon()
    {
        await using var c = await Server.ConnectAsync();
        var name = NewName();
        await Ok(c, $"REGISTER {name} {Password}");
        await Error(c, $"LOGON {name}", "invalid_arguments");
        await Error(c, $"LOGON {name} wrong-password-1", "logon_failed");
        await Error(c, $"LOGON {name} {Password} SHIP 999999999", "ship_not_available");
        var logon = await Ok(c, $"LOGON {name} {Password}");
        await Ok(c, $"LOGON {name} {Password} SHIP {logon.GetProperty("ship").GetProperty("id").GetInt64()}");
    }

    [Fact]
    [Covers("MAN", "unknown_topic")]
    public async Task T96_Man()
    {
        await using var c = await Server.ConnectAsync(); // works before LOGON
        Assert.True((await Ok(c, "MAN")).GetProperty("topics").GetArrayLength() > 0);
        Assert.Equal("ORBIT", (await Ok(c, "MAN orbit")).GetProperty("name").GetString());
        await Error(c, "MAN nosuchcommand", "unknown_topic");
    }

    // --- Where am I ----------------------------------------------------------------------------------

    [Fact]
    [Covers("WHERE", "not_logged_on")]
    [Covers("LIST", "not_logged_on", "channel_restricted", "unknown_channel")]
    [Covers("SCAN", "not_logged_on")]
    [Covers("COURSE")]
    public async Task T96_Where_List_Scan_Course()
    {
        await using (var stranger = await Server.ConnectAsync())
        {
            await Error(stranger, "WHERE", "not_logged_on");
            await Error(stranger, "LIST", "not_logged_on");
            await Error(stranger, "SCAN", "not_logged_on");
        }
        await using var p = await PilotAsync();
        Assert.Equal("Home", (await Ok(p.Client, "WHERE")).GetProperty("fix").GetProperty("system").GetProperty("name").GetString());
        Assert.Equal(1, (await Ok(p.Client, "LIST CHANNEL 1")).GetProperty("channel").GetInt32());
        await Error(p.Client, "LIST CHANNEL 0", "channel_restricted");
        await Error(p.Client, "LIST CHANNEL 7", "unknown_channel");
        Assert.Single((await Ok(p.Client, "SCAN")).GetProperty("contacts").EnumerateArray()); // the derelict
        Assert.Equal("idle", (await Ok(p.Client, "COURSE")).GetProperty("phase").GetString());
    }

    [Fact]
    [Covers("SUBSCRIBE", "invalid_arguments", "unknown_channel", "channel_restricted", "not_logged_on")]
    [Covers("UNSUBSCRIBE")]
    [Covers("CHANNELS", "not_logged_on")]
    public async Task T96_Subscribe_Channels()
    {
        await using (var stranger = await Server.ConnectAsync())
        {
            await Error(stranger, "SUBSCRIBE NAV", "not_logged_on");
            await Error(stranger, "CHANNELS", "not_logged_on");
        }
        await using var p = await PilotAsync();
        var channels = (await Ok(p.Client, "CHANNELS")).GetProperty("channels").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList();
        Assert.Equal(new[] { "nav", "grid", "ch1" }, channels);
        await Ok(p.Client, "SUBSCRIBE NAV");
        Assert.NotNull(await p.Client.NextFeedAsync(TimeSpan.FromSeconds(2)));
        await Ok(p.Client, "UNSUBSCRIBE NAV");
        await Ok(p.Client, "SUBSCRIBE 1"); // a stock alias of CH1
        await Error(p.Client, "SUBSCRIBE", "invalid_arguments");
        await Error(p.Client, "SUBSCRIBE WEAPONS", "unknown_channel");
        await Error(p.Client, "SUBSCRIBE 0", "channel_restricted");
        await Error(p.Client, "SUBSCRIBE POSITIONS", "channel_restricted");
    }

    // --- Alert and confirmation -------------------------------------------------------------------

    [Fact]
    [Covers("ALERT", "invalid_arguments")]
    [Covers("ENGAGE", "no_pending_order")]
    [Covers("ACCEPT")]
    [Covers("CONFIRM")]
    public async Task T96_Alert_Engage()
    {
        await using var p = await PilotAsync();
        Assert.Equal("green", (await Ok(p.Client, "ALERT")).GetProperty("alert").GetString());
        await Error(p.Client, "ALERT PURPLE", "invalid_arguments");
        await Error(p.Client, "ENGAGE", "no_pending_order");
        foreach (var confirm in new[] { "ENGAGE", "ACCEPT", "CONFIRM" })
        {
            Assert.Equal("pending", Status(await Ok(p.Client, "HOLD")));
            Assert.Equal("engaged", Status(await Ok(p.Client, confirm)));
        }
        Assert.Equal("red", (await Ok(p.Client, "ALERT RED")).GetProperty("alert").GetString());
        Assert.Equal("engaged", Status(await Ok(p.Client, "HOLD"))); // no confirmation at red
    }

    // --- Orders -------------------------------------------------------------------------------------

    [Fact]
    [Covers("HOLD")]
    [Covers("ALL STOP")]
    [Covers("EMERGENCY STOP")]
    [Covers("SPEED", "invalid_arguments", "no_active_order", "no_limit")]
    public async Task T96_Hold_Stops_Speed()
    {
        await using var p = await PilotAsync();
        await Error(p.Client, "SPEED 50", "no_active_order");
        await Ok(p.Client, "ALERT RED");
        await Ok(p.Client, $"ORBIT {p.Beacon} AT 5");
        Assert.Equal("engaged", Status(await Ok(p.Client, "SPEED 50")));
        await Ok(p.Client, "SPEED MAX");
        await Error(p.Client, "SPEED MIN", "no_limit");
        await Error(p.Client, "SPEED", "invalid_arguments");
        await Ok(p.Client, "HOLD");
        await Ok(p.Client, "ALL STOP");
        await Error(p.Client, "SPEED 50", "no_active_order"); // a stop has no speed to change
        await Ok(p.Client, "ALERT GREEN");
        Assert.Equal("engaged", Status(await Ok(p.Client, "EMERGENCY STOP"))); // no confirmation, at any alert
    }

    [Fact]
    [Covers("ORBIT", "invalid_arguments", "unknown_target", "invalid_target", "no_limit")]
    [Covers("APPROACH", "unknown_target", "invalid_target", "no_limit")]
    [Covers("KEEP RANGE", "unknown_target", "invalid_target", "no_limit")]
    public async Task T96_Orbit_Approach_KeepRange()
    {
        await using var p = await PilotAsync();
        await Ok(p.Client, "BOOKMARK mark");
        foreach (var command in new[] { $"ORBIT {p.Beacon} AT 5", $"ORBIT {p.Beacon} ATDISTANCE 1km SPEED 50", $"ORBIT {p.Beacon} ATSPEED MAX",
                     $"APPROACH {p.Beacon}", $"APPROACH {p.Beacon} WITHIN 500m", $"KEEP RANGE {p.Beacon} 5km" })
            Assert.Equal("pending", Status(await Ok(p.Client, command)));

        await Error(p.Client, $"ORBIT {p.Beacon}", "invalid_arguments");
        await Error(p.Client, "ORBIT nowhere AT 5", "unknown_target");
        await Error(p.Client, "ORBIT mark AT 5", "invalid_target");
        await Error(p.Client, $"ORBIT {p.Beacon} ATSPEED MIN", "no_limit");
        await Error(p.Client, $"ORBIT {p.Beacon} AT MAX", "no_limit");

        await Error(p.Client, "APPROACH nowhere", "unknown_target");
        await Error(p.Client, "APPROACH mark", "invalid_target");
        await Error(p.Client, $"APPROACH {p.Beacon} WITHIN MAX", "no_limit");

        await Error(p.Client, "KEEP RANGE nowhere 5", "unknown_target");
        await Error(p.Client, "KEEP RANGE mark 5", "invalid_target");
        await Error(p.Client, $"KEEP RANGE {p.Beacon} MAX", "no_limit");
    }

    [Fact]
    [Covers("GOTO", "invalid_arguments", "unknown_target", "invalid_destination", "no_limit")]
    [Covers("ALIGN TO", "invalid_arguments", "unknown_target", "invalid_destination", "no_limit")]
    public async Task T96_Goto_AlignTo()
    {
        await using var p = await PilotAsync();
        await Ok(p.Client, "BOOKMARK mark B90 P0 R500km");
        // A grid point 10 km off the ship (grid coordinates are star-centred km).
        var km = (await Ok(p.Client, "WHERE")).GetProperty("fix").GetProperty("km").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        var grid = string.Join(' ', new[] { km[0] + 10, km[1], km[2] }.Select(x => x.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
        foreach (var command in new[] { $"GOTO {p.Beacon}", $"GOTO {p.Beacon} R 1km", "GOTO B90 P0 R10km", "GOTO mark", $"GOTO {grid}",
                     $"ALIGN TO {p.Planet}", "ALIGN TO mark", $"ALIGN TO {grid}", "ALIGN TO B0 P0 R1000km" })
            Assert.Equal("pending", Status(await Ok(p.Client, command)));

        await Error(p.Client, "GOTO", "invalid_arguments");
        await Error(p.Client, "GOTO nowhere", "unknown_target");
        await Error(p.Client, "GOTO 0 0 0", "invalid_destination"); // the star's centre
        await Error(p.Client, $"GOTO {p.Beacon} R MAX", "no_limit");

        await Error(p.Client, "ALIGN TO", "invalid_arguments");
        await Error(p.Client, "ALIGN TO nowhere", "unknown_target");
        await Error(p.Client, "ALIGN TO B0 P0 R0m", "invalid_destination"); // where the ship already is
        await Error(p.Client, "ALIGN TO B0 P0 RMAX", "no_limit");
    }

    [Fact]
    [Covers("WARPTO", "invalid_arguments", "unknown_target", "invalid_destination", "warp_too_short", "no_ex_charge", "no_limit")]
    public async Task T96_Warpto()
    {
        await using var p = await PilotAsync();
        await Ok(p.Client, "BOOKMARK far B0 P0 R1000km");
        foreach (var command in new[] { $"WARPTO {p.Planet}", $"WARPTO {p.Planet} AT 0m", $"WARPTO {p.Star} AT 1au", "WARPTO far",
                     "WARPTO 150000000 0 0", "WARPTO B90 P0 R2000km" })
            Assert.Equal("pending", Status(await Ok(p.Client, command)));

        await Error(p.Client, "WARPTO", "invalid_arguments");
        await Error(p.Client, "WARPTO nowhere", "unknown_target");
        await Error(p.Client, "WARPTO 0 0 0", "invalid_destination"); // inside the star
        await Error(p.Client, $"WARPTO {p.Beacon}", "warp_too_short"); // 20 km away
        await Error(p.Client, $"WARPTO {p.Planet} AT MAX", "no_limit");

        // No cool charge. Shortcut: the charges are set cooling in the simulation, instead of jumping three times.
        var shipId = (await Ok(p.Client, "WHERE")).GetProperty("ship").GetProperty("id").GetInt64();
        Server.Services.GetRequiredService<SimulationHost>().WithShip(shipId, (sys, ship) =>
        {
            for (var i = 0; i < ship.ExReadyAt.Length; i++) ship.ExReadyAt[i] = sys.Time + 100;
            return 0;
        }, -1);
        var refused = await p.Client.SendAsync($"WARPTO {p.Planet}");
        AssertError(refused, "no_ex_charge");
        Assert.InRange(refused.GetProperty("error").GetProperty("readyInS").GetDouble(), 90, 100);
    }

    [Fact]
    [Covers("BOOKMARK", "invalid_arguments", "invalid_name", "bookmark_exists", "bookmark_limit", "no_limit")]
    [Covers("BOOKMARKS")]
    [Covers("UNBOOKMARK", "unknown_bookmark")]
    public async Task T96_Bookmarks()
    {
        await using var p = await PilotAsync();
        await Ok(p.Client, "BOOKMARK here");
        await Ok(p.Client, "BOOKMARK there B90 P0 R10km");
        Assert.Equal(2, (await Ok(p.Client, "BOOKMARKS")).GetProperty("bookmarks").GetArrayLength());
        await Error(p.Client, "BOOKMARK", "invalid_arguments");
        await Error(p.Client, "BOOKMARK 9lives", "invalid_name");
        await Error(p.Client, "BOOKMARK HERE", "bookmark_exists"); // names ignore case
        await Error(p.Client, "BOOKMARK far B0 P0 RMAX", "no_limit");
        await Ok(p.Client, "UNBOOKMARK there");
        await Error(p.Client, "UNBOOKMARK there", "unknown_bookmark");

        await ScalarAsync(
            """
            INSERT INTO bookmarks (account_id, system_id, name, x_km, y_km, z_km)
            SELECT a.id, s.system_id, 'b' || g, 0, 0, 0
            FROM accounts a JOIN ships s ON s.id = a.last_ship_id, generate_series(1, 99) g
            WHERE a.name = $1
            """, p.Name);
        await Error(p.Client, "BOOKMARK onemore", "bookmark_limit");
    }

    // --- In H-Space ------------------------------------------------------------------------------------

    [Fact]
    [Covers("ORBIT", "in_transit")]
    [Covers("APPROACH", "in_transit")]
    [Covers("KEEP RANGE", "in_transit")]
    [Covers("GOTO", "in_transit")]
    [Covers("ALIGN TO", "in_transit")]
    [Covers("WARPTO", "in_transit")]
    [Covers("HOLD", "in_transit")]
    [Covers("ALL STOP", "in_transit")]
    [Covers("EMERGENCY STOP", "in_transit")]
    [Covers("SPEED", "in_transit")]
    [Covers("ENGAGE", "in_transit")]
    public async Task T96_EveryOrder_RefusedInHSpace()
    {
        await using var p = await PilotAsync();
        // Warp to the star (1 AU, about 100 s in H-Space). A HOLD given while still aligning waits for ENGAGE.
        Assert.Equal("pending", Status(await Ok(p.Client, $"WARPTO {p.Star}")));
        Assert.Equal("engaged", Status(await Ok(p.Client, "ENGAGE")));
        Assert.Equal("pending", Status(await Ok(p.Client, "HOLD")));

        var until = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var course = await Ok(p.Client, "COURSE");
            if (course.GetProperty("warp").ValueKind == JsonValueKind.Object
                && course.GetProperty("warp").GetProperty("phase").GetString() == "in_transit") break;
            Assert.True(DateTime.UtcNow < until, "never entered H-Space");
            await Task.Delay(100);
        }

        foreach (var command in new[] { "ENGAGE", $"ORBIT {p.Beacon} AT 5", $"APPROACH {p.Beacon}", $"KEEP RANGE {p.Beacon} 5",
                     $"GOTO {p.Beacon}", $"ALIGN TO {p.Planet}", $"WARPTO {p.Planet}", "HOLD", "ALL STOP", "EMERGENCY STOP", "SPEED 50" })
            await Error(p.Client, command, "in_transit");

        // Still in H-Space after all of them: each was refused in transit, not after it.
        Assert.Equal("in_transit", (await Ok(p.Client, "COURSE")).GetProperty("warp").GetProperty("phase").GetString());
        await Ok(p.Client, "ALERT RED"); // ALERT works in H-Space
    }
}
