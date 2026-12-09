using System.Text;
using System.Text.Json;
using GalMud.Server.Tests.Infrastructure;
using Npgsql;

namespace GalMud.Server.Tests;

/// <summary>
/// Acceptance tests for INC-001 (logon, WHERE, LIST). Test IDs match docs/work.md.
/// Each test uses fresh account names so tests can share one database.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc001Tests : IAsyncLifetime
{
    private const string Password = "correct-horse-1";
    private readonly PostgresFixture _db;
    private GameServer _server = null!;

    public Inc001Tests(PostgresFixture db) => _db = db;

    public Task InitializeAsync()
    {
        _server = new GameServer(_db.ConnectionString);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _server.DisposeAsync();

    private static string NewName() => "p" + Guid.NewGuid().ToString("N")[..12];

    private static void AssertOk(JsonElement reply) =>
        Assert.True(reply.GetProperty("ok").GetBoolean(), $"expected ok, got: {reply}");

    private static void AssertError(JsonElement reply, string code)
    {
        Assert.False(reply.GetProperty("ok").GetBoolean(), $"expected error {code}, got: {reply}");
        Assert.Equal(code, reply.GetProperty("error").GetProperty("code").GetString());
    }

    /// <summary>Registers a new account and returns a session logged on to it.</summary>
    private async Task<(GameClient Client, string Name)> RegisterAndLogonAsync()
    {
        var name = NewName();
        var client = await _server.ConnectAsync();
        AssertOk(await client.SendAsync($"REGISTER {name} {Password}"));
        AssertOk(await client.SendAsync($"LOGON {name} {Password}"));
        return (client, name);
    }

    private async Task<long> ScalarAsync(string sql, params object[] args)
    {
        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var a in args) cmd.Parameters.AddWithValue(a);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static JsonElement[] Objects(JsonElement reply) =>
        reply.GetProperty("objects").EnumerateArray().ToArray();

    [Fact]
    public async Task T01_Register_CreatesHomeSystemFromTemplate()
    {
        var name = NewName();
        await using var client = await _server.ConnectAsync();
        AssertOk(await client.SendAsync($"REGISTER {name} {Password}"));

        const string acct = "(SELECT id FROM accounts WHERE name = $1)";
        const string sys = $"(SELECT s.id FROM systems s JOIN campaigns c ON c.id = s.campaign_id WHERE c.account_id = {acct})";
        Assert.Equal(1, await ScalarAsync($"SELECT count(*) FROM campaigns WHERE kind = 'home' AND account_id = {acct}", name));
        Assert.Equal(1, await ScalarAsync($"SELECT count(*) FROM systems s JOIN campaigns c ON c.id = s.campaign_id WHERE c.account_id = {acct}", name));
        foreach (var (kind, count) in new[] { ("star", 1), ("planet", 1), ("moon", 1), ("station", 1), ("gate", 2) })
            Assert.Equal(count, await ScalarAsync($"SELECT count(*) FROM bodies WHERE system_id = {sys} AND kind = $2", name, kind));
        // The two gates must point at each other.
        Assert.Equal(2, await ScalarAsync(
            $"SELECT count(*) FROM bodies g JOIN bodies o ON o.id = g.linked_gate_id AND o.linked_gate_id = g.id WHERE g.system_id = {sys}", name));
        Assert.Equal(1, await ScalarAsync($"SELECT count(*) FROM ships WHERE account_id = {acct} AND hull = 'tutorial'", name));
        Assert.Equal(1, await ScalarAsync(
            $"SELECT count(*) FROM ships WHERE system_id = {sys} AND account_id IS NULL AND distress_beacon AND NOT transponder_on", name));
    }

    [Fact]
    public async Task T02_Register_DuplicateNameAnyCase_IsRejected()
    {
        var name = NewName();
        await using var client = await _server.ConnectAsync();
        AssertOk(await client.SendAsync($"REGISTER {name} {Password}"));
        AssertError(await client.SendAsync($"REGISTER {name.ToUpperInvariant()} {Password}"), "name_taken");
        Assert.Equal(1, await ScalarAsync(
            "SELECT count(*) FROM campaigns c JOIN accounts a ON a.id = c.account_id WHERE lower(a.name) = lower($1)", name));
    }

    [Theory]
    [InlineData("REGISTER")]
    [InlineData("REGISTER onlyname")]
    [InlineData("REGISTER ab correct-horse-1")]            // name too short
    [InlineData("REGISTER bad!name correct-horse-1")]      // illegal character
    [InlineData("REGISTER goodname short")]                // password too short
    public async Task T03_Register_InvalidArguments_CreatesNothing(string command)
    {
        await using var client = await _server.ConnectAsync();
        var before = await ScalarAsync("SELECT count(*) FROM accounts");
        AssertError(await client.SendAsync(command), "invalid_arguments");
        Assert.Equal(before, await ScalarAsync("SELECT count(*) FROM accounts"));
    }

    [Fact]
    public async Task T04_Logon_WrongPasswordOrUnknownAccount_SameError()
    {
        var name = NewName();
        await using var client = await _server.ConnectAsync();
        AssertOk(await client.SendAsync($"REGISTER {name} {Password}"));
        AssertError(await client.SendAsync($"LOGON {name} wrong-password-9"), "logon_failed");
        AssertError(await client.SendAsync($"LOGON {NewName()} {Password}"), "logon_failed");
        AssertError(await client.SendAsync("WHERE"), "not_logged_on");
    }

    [Theory]
    [InlineData("WHERE")]
    [InlineData("LIST")]
    public async Task T05_CommandsBeforeLogon_AreRefused(string command)
    {
        await using var client = await _server.ConnectAsync();
        AssertError(await client.SendAsync(command), "not_logged_on");
    }

    [Fact]
    public async Task T06_Reconnect_ReturnsToLastShip()
    {
        var (first, name) = await RegisterAndLogonAsync();
        var shipA = (await first.SendAsync("WHERE")).GetProperty("ship").GetProperty("id").GetInt64();
        await first.DisposeAsync();

        await using var second = await _server.ConnectAsync();
        var logon = await second.SendAsync($"LOGON {name} {Password}");
        AssertOk(logon);
        Assert.Equal(shipA, logon.GetProperty("ship").GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task T07_Logon_WithOtherAccountsShip_IsRefused()
    {
        var (owner, _) = await RegisterAndLogonAsync();
        var foreignShip = (await owner.SendAsync("WHERE")).GetProperty("ship").GetProperty("id").GetInt64();
        await owner.DisposeAsync();

        var (thief, thiefName) = await RegisterAndLogonAsync();
        var ownShip = (await thief.SendAsync("WHERE")).GetProperty("ship").GetProperty("id").GetInt64();
        AssertError(await thief.SendAsync($"LOGON {thiefName} {Password} SHIP {foreignShip}"), "ship_not_available");
        await thief.DisposeAsync();

        Assert.Equal(ownShip, await ScalarAsync("SELECT last_ship_id FROM accounts WHERE name = $1", thiefName));
    }

    [Fact]
    public async Task T08_Where_ReturnsOwnFixAndBeaconAt20Km()
    {
        var (client, name) = await RegisterAndLogonAsync();
        await using var session = client;
        var reply = await client.SendAsync("WHERE");
        AssertOk(reply);

        var fix = reply.GetProperty("fix");
        Assert.Equal("own", fix.GetProperty("source").GetString());
        Assert.Equal("undocked", fix.GetProperty("state").GetString());
        Assert.Equal("star", fix.GetProperty("frame").GetString());
        var shipId = reply.GetProperty("ship").GetProperty("id").GetInt64();
        Assert.Equal(await ScalarAsync("SELECT system_id FROM ships WHERE id = $1", shipId), fix.GetProperty("system").GetProperty("id").GetInt64());

        // The reported position must be the stored ship position (compare to 1 m).
        var km = fix.GetProperty("km").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT x_km, y_km, z_km FROM ships WHERE id = $1", conn);
        cmd.Parameters.AddWithValue(shipId);
        await using var row = await cmd.ExecuteReaderAsync();
        Assert.True(await row.ReadAsync());
        for (var i = 0; i < 3; i++) Assert.Equal(row.GetDouble(i), km[i], 0.001);

        var beacon = Assert.Single(Objects(reply), o => o.GetProperty("kind").GetString() == "beacon");
        Assert.Equal(20.0, beacon.GetProperty("rangeKm").GetDouble(), 0.001);
        Assert.Equal("ch1", beacon.GetProperty("source").GetString());
    }

    [Fact]
    public async Task T09_List_DefaultsToChannel1_AndHidesBeaconIdentity()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        var plain = await client.SendAsync("LIST");
        var explicit1 = await client.SendAsync("LIST CHANNEL 1");
        AssertOk(plain);
        AssertOk(explicit1);
        Assert.Equal(1, plain.GetProperty("channel").GetInt32());

        var kinds = Objects(plain).Select(o => o.GetProperty("kind").GetString()).OrderBy(k => k).ToArray();
        Assert.Equal(new[] { "beacon", "gate", "gate", "moon", "planet", "star", "station" }, kinds);
        Assert.Equal(
            Objects(plain).Select(o => o.GetProperty("id").GetString()).OrderBy(x => x),
            Objects(explicit1).Select(o => o.GetProperty("id").GetString()).OrderBy(x => x));
        Assert.All(Objects(plain), o => Assert.True(o.GetProperty("index").GetInt32() > 0));

        var beacon = Objects(plain).Single(o => o.GetProperty("kind").GetString() == "beacon");
        Assert.Equal(JsonValueKind.Null, beacon.GetProperty("name").ValueKind);
        Assert.False(beacon.TryGetProperty("hull", out _), "beacon must not reveal its hull");
        Assert.DoesNotContain("tutorial", beacon.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T10_List_IndexesAreStableWithinSession()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        static Dictionary<string, int> Map(JsonElement r) =>
            Objects(r).ToDictionary(o => o.GetProperty("id").GetString()!, o => o.GetProperty("index").GetInt32());
        var first = Map(await client.SendAsync("LIST"));
        var second = Map(await client.SendAsync("LIST"));
        Assert.Equal(first, second);
        Assert.Equal(first.Count, first.Values.Distinct().Count());
    }

    [Fact]
    public async Task T11_ListChannel0_IsRestricted()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        var reply = await client.SendAsync("LIST CHANNEL 0");
        AssertError(reply, "channel_restricted");
        Assert.False(reply.TryGetProperty("objects", out _));
    }

    [Theory]
    [InlineData("LIST CHANNEL 7", "unknown_channel")]
    [InlineData("LIST CHANNEL x", "invalid_arguments")]
    [InlineData("LIST CHANNEL", "invalid_arguments")]
    public async Task T12_ListBadChannel_IsRejected(string command, string code)
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        AssertError(await client.SendAsync(command), code);
    }

    [Fact]
    public async Task T13_TwoAccounts_SeeOnlyTheirOwnHomeSystem()
    {
        var (a, _) = await RegisterAndLogonAsync();
        var (b, _) = await RegisterAndLogonAsync();
        await using var _a = a;
        await using var _b = b;
        var idsA = Objects(await a.SendAsync("LIST")).Select(o => o.GetProperty("id").GetString()).ToHashSet();
        var idsB = Objects(await b.SendAsync("LIST")).Select(o => o.GetProperty("id").GetString()).ToHashSet();
        Assert.Empty(idsA.Intersect(idsB));
    }

    [Fact]
    public async Task T14_SchemaAppliedTwice_KeepsData()
    {
        var (client, name) = await RegisterAndLogonAsync();
        await client.DisposeAsync();

        // A second server instance on the same database re-runs startup schema application.
        await using var restarted = new GameServer(_db.ConnectionString);
        await using var again = await restarted.ConnectAsync();
        AssertOk(await again.SendAsync($"LOGON {name} {Password}"));
        Assert.Equal(1, await ScalarAsync("SELECT count(*) FROM schema_version WHERE version = 1"));
    }

    [Fact]
    public async Task T15_PasswordIsStoredHashed()
    {
        var (client, name) = await RegisterAndLogonAsync();
        await client.DisposeAsync();

        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT password_hash FROM accounts WHERE name = $1", conn);
        cmd.Parameters.AddWithValue(name);
        var hash = (byte[])(await cmd.ExecuteScalarAsync())!;
        Assert.Equal(-1, hash.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Password)));
        Assert.True(hash.Length >= 32);
    }

    [Fact]
    public async Task T16_UnknownCommand_SessionStaysUsable()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        AssertError(await client.SendAsync("FROBNICATE"), "unknown_command");
        AssertOk(await client.SendAsync("WHERE"));
    }
}
