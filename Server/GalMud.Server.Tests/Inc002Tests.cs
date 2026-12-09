using System.Text.Json;
using GalMud.Server.Tests.Infrastructure;
using Npgsql;

namespace GalMud.Server.Tests;

/// <summary>Acceptance tests for INC-002 (passive SCAN). Test IDs match docs/work.md.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc002Tests : GameTestBase
{
    private const double PassiveRangeKm = 100.0;

    public Inc002Tests(PostgresFixture db) : base(db) { }

    private static JsonElement[] Contacts(JsonElement reply) =>
        reply.GetProperty("contacts").EnumerateArray().ToArray();

    /// <summary>Adds an unowned, emitting ship to the account's home system, offset from the account's own ship.</summary>
    private async Task<long> AddShipNearAsync(string accountName, double dx, double dy, double dz)
    {
        await using var conn = new NpgsqlConnection(Db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO ships (system_id, account_id, name, hull, x_km, y_km, z_km, state, transponder_on)
            SELECT s.system_id, NULL, 'Test Contact', 'tutorial', s.x_km + $2, s.y_km + $3, s.z_km + $4, 'undocked', true
            FROM ships s JOIN accounts a ON a.last_ship_id = s.id WHERE a.name = $1
            RETURNING id
            """, conn);
        cmd.Parameters.AddWithValue(accountName);
        cmd.Parameters.AddWithValue(dx);
        cmd.Parameters.AddWithValue(dy);
        cmd.Parameters.AddWithValue(dz);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task T17_Scan_FindsDerelictAsUnidentifiedContactAt20Km()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        var reply = await client.SendAsync("SCAN");
        AssertOk(reply);
        Assert.Equal("scan", reply.GetProperty("cmd").GetString());
        Assert.Equal("passive", reply.GetProperty("mode").GetString());
        Assert.Equal(PassiveRangeKm, reply.GetProperty("maxRangeKm").GetDouble());

        var contact = Assert.Single(Contacts(reply));
        Assert.Equal("scan:passive", contact.GetProperty("source").GetString());
        Assert.Equal(20.0, contact.GetProperty("rangeKm").GetDouble(), 0.001);
        Assert.True(contact.GetProperty("index").GetInt32() > 0);
        Assert.True(contact.TryGetProperty("bearing", out _));
        Assert.True(contact.TryGetProperty("pitch", out _));
        foreach (var hidden in new[] { "name", "kind", "hull" })
            Assert.False(contact.TryGetProperty(hidden, out _), $"passive contact must not reveal {hidden}: {contact}");
        Assert.Matches("^contact:[0-9]+$", contact.GetProperty("id").GetString()!);
        Assert.DoesNotContain("tutorial", contact.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T18_Scan_IncludesExactly100Km_ExcludesBeyond()
    {
        var (client, name) = await RegisterAndLogonAsync();
        await using var session = client;
        // Offsets along single axes so the ranges are exact in floating point.
        await AddShipNearAsync(name, 0, PassiveRangeKm, 0);
        await AddShipNearAsync(name, 0, 0, -(PassiveRangeKm + 0.001));

        var reply = await client.SendAsync("SCAN");
        AssertOk(reply);
        var ranges = Contacts(reply).Select(c => c.GetProperty("rangeKm").GetDouble()).ToArray();
        Assert.Equal(2, ranges.Length);
        Assert.Equal(20.0, ranges[0], 0.001);
        Assert.Equal(PassiveRangeKm, ranges[1], 0.000001);
    }

    [Fact]
    public async Task T19_Scan_SeesOnlyOwnSystem_AndIdsDoNotRevealShips()
    {
        // Every home system uses the same template coordinates, so the two ships overlap in space.
        var (a, nameA) = await RegisterAndLogonAsync();
        var (b, nameB) = await RegisterAndLogonAsync();
        await using var sa = a;
        await using var sb = b;
        var ids = new List<string>();
        foreach (var client in new[] { a, b })
        {
            var reply = await client.SendAsync("SCAN");
            AssertOk(reply);
            var contact = Assert.Single(Contacts(reply));
            Assert.Equal(20.0, contact.GetProperty("rangeKm").GetDouble(), 0.001);
            ids.Add(contact.GetProperty("id").GetString()!);
        }

        // Two different derelicts get the same session-scoped reference, so it cannot encode the ship.
        const string derelict =
            """
            SELECT d.id FROM ships d JOIN ships own ON own.system_id = d.system_id
            JOIN accounts a ON a.last_ship_id = own.id
            WHERE a.name = $1 AND d.state = 'derelict'
            """;
        Assert.NotEqual(await ScalarAsync(derelict, nameA), await ScalarAsync(derelict, nameB));
        Assert.Equal(ids[0], ids[1]);
    }

    [Fact]
    public async Task T20_Scan_ContactKeepsIdAndIndexAcrossScans()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        var replies = new[] { await client.SendAsync("SCAN"), await client.SendAsync("SCAN"), await client.SendAsync("scan passive") };
        var contacts = replies.Select(r => { AssertOk(r); return Assert.Single(Contacts(r)); }).ToArray();
        Assert.All(contacts, c =>
        {
            Assert.Equal(contacts[0].GetProperty("id").GetString(), c.GetProperty("id").GetString());
            Assert.Equal(contacts[0].GetProperty("index").GetInt32(), c.GetProperty("index").GetInt32());
        });
    }

    [Fact]
    public async Task T21_Scan_RefusedBeforeLogon_AndWithBadArguments()
    {
        await using (var anon = await Server.ConnectAsync())
            AssertError(await anon.SendAsync("SCAN"), "not_logged_on");

        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        AssertError(await client.SendAsync("SCAN FOO"), "invalid_arguments");
        AssertError(await client.SendAsync("SCAN PASSIVE X"), "invalid_arguments");
        AssertOk(await client.SendAsync("SCAN"));
    }
}
