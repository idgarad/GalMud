using System.Text.Json;
using GalMud.Server.Channels;
using GalMud.Server.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace GalMud.Server.Tests;

/// <summary>INC-023 tests (T102-T103): channels as owned, typed, time-limited entry streams with an archive (ADR 006).</summary>
public sealed class Inc023HubTests
{
    [Fact]
    public void T102_Hub_SharesEntries_PrunesByTtl_SamplesTheArchive()
    {
        var hub = new ChannelHub();
        var t0 = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var grid = hub.Instance(StockChannels.Grid, ChannelHub.ShipOwner(7)); // TTL 10 s, archived every 5 s
        Assert.Same(grid, hub.Instance(StockChannels.Grid, "ship:7"));
        Assert.NotSame(grid, hub.Instance(StockChannels.Grid, "ship:8")); // one instance per owner

        for (var i = 0; i < 20; i++) hub.Publish(grid, "ship:7", new { n = i }, t0.AddSeconds(i));

        // Every subscriber is handed the same entries; nothing in them depends on who asks.
        var a = grid.Since(0, t0.AddSeconds(19));
        var b = grid.Since(0, t0.AddSeconds(19));
        Assert.Equal(a.Count, b.Count);
        Assert.All(a.Zip(b), p => Assert.Same(p.First, p.Second));

        // Memory holds only entries within their time to live: 10..19 at t=19.
        Assert.Equal(new long[] { 11, 12, 13, 14, 15, 16, 17, 18, 19, 20 }, a.Select(e => e.Seq));
        Assert.Equal(0, grid.Held(t0.AddSeconds(40)));
        Assert.Equal(20, grid.LastSeq); // the sequence goes on

        // The archive takes a sample, one entry every ArchiveEvery: t = 0, 5, 10, 15.
        var archived = hub.TakeForArchive(100);
        Assert.Equal(new[] { 0.0, 5, 10, 15 }, archived.Select(e => (e.Utc - t0).TotalSeconds));
        Assert.Empty(hub.TakeForArchive(100));

        var msg = JsonSerializer.SerializeToElement(archived[0].ToMessage());
        Assert.Equal(new[] { "channel", "owner", "seq", "utc", "ttlS", "type", "source", "data" }, msg.EnumerateObject().Select(p => p.Name));
        Assert.Equal("grid.local", msg.GetProperty("type").GetString());
        Assert.Equal(t0, DateTimeOffset.Parse(msg.GetProperty("utc").GetString()!));
    }
}

[Collection(DatabaseCollection.Name)]
public sealed class Inc023Tests : GameTestBase
{
    public Inc023Tests(PostgresFixture db) : base(db) { }

    [Fact]
    public async Task T103_Channels_Envelope_Discovery_ServerOnly_AndArchive()
    {
        var name = NewName();
        await using var client = await Server.ConnectAsync();
        AssertOk(await client.SendAsync($"REGISTER {name} {Password}"));
        var logon = await client.SendAsync($"LOGON {name} {Password}");
        AssertOk(logon);
        var owner = "ship:" + logon.GetProperty("ship").GetProperty("id").GetInt64();

        // CHANNELS: what this connection may subscribe to. The server-only positions channel is not offered.
        var channels = (await client.SendAsync("CHANNELS")).GetProperty("channels").EnumerateArray().ToList();
        Assert.Equal(new[] { "nav", "grid", "ch1" }, channels.Select(c => c.GetProperty("name").GetString()));
        Assert.All(channels, c => Assert.Equal(owner, c.GetProperty("owner").GetString()));
        Assert.Equal(new[] { "1", "channel1" }, channels[2].GetProperty("aliases").EnumerateArray().Select(a => a.GetString()));
        AssertError(await client.SendAsync("SUBSCRIBE 0"), "channel_restricted");

        // A subscription gets entries in the common envelope, numbered in order.
        AssertOk(await client.SendAsync("SUBSCRIBE NAV"));
        Assert.True((await client.SendAsync("CHANNELS")).GetProperty("channels")[0].GetProperty("subscribed").GetBoolean());
        var first = await client.NextFeedAsync(TimeSpan.FromSeconds(5));
        var second = await client.NextFeedAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(first);
        Assert.NotNull(second);
        foreach (var e in new[] { first!.Value, second!.Value })
        {
            Assert.Equal("nav", e.GetProperty("channel").GetString());
            Assert.Equal(owner, e.GetProperty("owner").GetString());
            Assert.Equal(owner, e.GetProperty("source").GetString());
            Assert.Equal("nav.course", e.GetProperty("type").GetString());
            Assert.Equal(10, e.GetProperty("ttlS").GetDouble());
            Assert.True(DateTimeOffset.Parse(e.GetProperty("utc").GetString()!) > DateTimeOffset.UtcNow.AddMinutes(-1));
            Assert.Equal("idle", e.GetProperty("data").GetProperty("phase").GetString());
        }
        Assert.True(second.Value.GetProperty("seq").GetInt64() > first.Value.GetProperty("seq").GetInt64());

        // The archive: the ship's nav channel, and the system's positions channel that runs with nobody subscribed.
        await Server.Services.GetRequiredService<ChannelArchive>().FlushAsync(CancellationToken.None);
        Assert.True(await ScalarAsync("SELECT count(*) FROM channel_archive WHERE channel = 'nav' AND owner = $1", owner) >= 1);
        Assert.True(await ScalarAsync(
            "SELECT count(*) FROM channel_archive WHERE channel = 'positions' AND owner LIKE 'system:%' AND data->'ships' @> $1::jsonb",
            $"[{{\"id\":{owner["ship:".Length..]}}}]") >= 1);
    }
}
