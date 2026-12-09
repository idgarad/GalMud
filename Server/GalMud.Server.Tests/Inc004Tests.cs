using System.Text.Json;
using GalMud.Server.Tests.Infrastructure;
using Npgsql;

namespace GalMud.Server.Tests;

/// <summary>Acceptance tests for INC-004 (built-in test users, multi-client connections). Test IDs match docs/work.md.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc004Tests : GameTestBase
{
    /// <summary>The test-user password from appsettings.Development.json and appsettings.Test.json.</summary>
    private const string TestPassword = "galmud-test";
    private const int TestUserCount = 10;

    public Inc004Tests(PostgresFixture db) : base(db) { }

    private static IEnumerable<string> TestUserNames() => Enumerable.Range(1, TestUserCount).Select(i => $"TestUser{i}");

    private async Task<GameClient[]> ConnectAsync(GameServer server, int count) =>
        await Task.WhenAll(Enumerable.Range(0, count).Select(_ => server.ConnectAsync()));

    private static async Task DisposeAllAsync(IEnumerable<GameClient> clients)
    {
        foreach (var c in clients) await c.DisposeAsync();
    }

    /// <summary>Creates an empty database in the shared container and returns its connection string.</summary>
    private async Task<string> CreateFreshDatabaseAsync()
    {
        var name = "fresh_" + Guid.NewGuid().ToString("N")[..12];
        await using (var conn = new NpgsqlConnection(Db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE {name}", conn);
            await cmd.ExecuteNonQueryAsync();
        }
        return new NpgsqlConnectionStringBuilder(Db.ConnectionString) { Database = name }.ConnectionString;
    }

    private static async Task<long> CountAsync(string connectionString, string sql)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private const string TestUserAccounts = "SELECT count(*) FROM accounts WHERE name_key ~ '^testuser([1-9]|10)$'";

    [Fact]
    public async Task T30_TestUsers_AreCreatedOnce_WithHomeSystems_AndCanLogOn()
    {
        var conn = await CreateFreshDatabaseAsync();
        // Two startups against the same database (the test host runs in Development, where seeding is on).
        await using (var first = new GameServer(conn)) first.Start();
        await using var second = new GameServer(conn);
        second.Start();

        Assert.Equal(TestUserCount, await CountAsync(conn, TestUserAccounts));
        Assert.Equal(TestUserCount, await CountAsync(conn, "SELECT count(*) FROM campaigns WHERE kind = 'home'"));
        Assert.Equal(TestUserCount, await CountAsync(conn, "SELECT count(*) FROM ships WHERE hull = 'tutorial' AND account_id IS NOT NULL"));

        var clients = await ConnectAsync(second, TestUserCount);
        try
        {
            var ships = new HashSet<long>();
            foreach (var (client, name) in clients.Zip(TestUserNames()))
            {
                var logon = await client.SendAsync($"LOGON {name} {TestPassword}");
                AssertOk(logon);
                ships.Add(logon.GetProperty("ship").GetProperty("id").GetInt64());
            }
            Assert.Equal(TestUserCount, ships.Count);
        }
        finally
        {
            await DisposeAllAsync(clients);
        }
    }

    [Fact]
    public async Task T31_TestUsers_RefusedInProduction_AndAbsentWhenDisabled()
    {
        var enabled = new Dictionary<string, string?> { ["GalMud:TestUsers:Enabled"] = "true", ["GalMud:TestUsers:Password"] = TestPassword };
        var prodConn = await CreateFreshDatabaseAsync();
        await using (var production = new GameServer(prodConn, "Production", enabled))
        {
            var ex = Assert.ThrowsAny<Exception>(production.Start);
            Assert.Contains("GalMud:TestUsers:Enabled", ex.ToString());
        }
        Assert.Equal(0, await CountAsync(prodConn, TestUserAccounts));

        var offConn = await CreateFreshDatabaseAsync();
        await using (var off = new GameServer(offConn, "Development", new Dictionary<string, string?> { ["GalMud:TestUsers:Enabled"] = "false" }))
            off.Start();
        Assert.Equal(0, await CountAsync(offConn, TestUserAccounts));
    }

    [Fact]
    public async Task T32_FourClientsAsOneUser_EachGetsItsOwnReply()
    {
        var clients = await ConnectAsync(Server, 4);
        try
        {
            var logons = await Task.WhenAll(clients.Select(c => c.SendAsync($"LOGON TestUser1 {TestPassword}")));
            Assert.All(logons, AssertOk);
            var shipId = logons[0].GetProperty("ship").GetProperty("id").GetInt64();
            Assert.All(logons, l => Assert.Equal(shipId, l.GetProperty("ship").GetProperty("id").GetInt64()));

            var commands = new[] { "WHERE", "LIST", "SCAN", "LIST CHANNEL 0" };
            var replies = await Task.WhenAll(clients.Zip(commands).Select(p => p.First.SendAsync(p.Second)));

            AssertOk(replies[0]);
            Assert.Equal("where", replies[0].GetProperty("cmd").GetString());
            Assert.Equal(shipId, replies[0].GetProperty("ship").GetProperty("id").GetInt64());

            AssertOk(replies[1]);
            Assert.Equal("list", replies[1].GetProperty("cmd").GetString());
            Assert.Equal(7, Objects(replies[1]).Length);

            AssertOk(replies[2]);
            Assert.Equal("scan", replies[2].GetProperty("cmd").GetString());
            Assert.Equal(20.0, Assert.Single(replies[2].GetProperty("contacts").EnumerateArray()).GetProperty("rangeKm").GetDouble(), 0.001);

            Assert.Equal("list", replies[3].GetProperty("cmd").GetString());
            AssertError(replies[3], "channel_restricted");
        }
        finally
        {
            await DisposeAllAsync(clients);
        }
    }

    [Fact]
    public async Task T33_FourClientsInterleaved_RepliesNeverCross_AndSurviveADisconnect()
    {
        const int rounds = 25;
        // Each client walks the commands from a different starting point, so neighbours differ every round.
        var commands = new (string Command, string Cmd, bool Ok)[]
        {
            ("WHERE", "where", true), ("LIST", "list", true), ("SCAN", "scan", true),
            ("LIST CHANNEL 0", "list", false), ("SCAN PASSIVE", "scan", true), ("BOGUS", "bogus", false),
        };
        var clients = await ConnectAsync(Server, 4);
        try
        {
            Assert.All(await Task.WhenAll(clients.Select(c => c.SendAsync($"LOGON TestUser1 {TestPassword}"))), AssertOk);

            async Task<List<string>> Drive(GameClient client, int offset)
            {
                var problems = new List<string>();
                for (var round = 0; round < rounds; round++)
                {
                    var (command, cmd, ok) = commands[(round + offset) % commands.Length];
                    var reply = await client.SendAsync(command);
                    if (reply.GetProperty("cmd").GetString() != cmd || reply.GetProperty("ok").GetBoolean() != ok)
                        problems.Add($"client {offset} round {round}: sent '{command}', got {reply}");
                }
                return problems;
            }

            var results = await Task.WhenAll(clients.Select((c, i) => Drive(c, i)));
            Assert.Empty(results.SelectMany(r => r));

            await clients[0].DisposeAsync();
            var rest = await Task.WhenAll(clients.Skip(1).Select(c => c.SendAsync("WHERE")));
            Assert.All(rest, AssertOk);
        }
        finally
        {
            await DisposeAllAsync(clients.Skip(1));
        }
    }

    [Fact]
    public async Task T34_AllTestUsersAtOnce_EachSeesOwnDerelict()
    {
        var clients = await ConnectAsync(Server, TestUserCount);
        try
        {
            async Task<(long Ship, JsonElement Scan)> Play(GameClient client, string name)
            {
                var logon = await client.SendAsync($"LOGON {name} {TestPassword}");
                AssertOk(logon);
                return (logon.GetProperty("ship").GetProperty("id").GetInt64(), await client.SendAsync("SCAN"));
            }

            var results = await Task.WhenAll(clients.Zip(TestUserNames()).Select(p => Play(p.First, p.Second)));
            Assert.Equal(TestUserCount, results.Select(r => r.Ship).Distinct().Count());
            Assert.All(results, r =>
            {
                AssertOk(r.Scan);
                Assert.Equal(20.0, Assert.Single(r.Scan.GetProperty("contacts").EnumerateArray()).GetProperty("rangeKm").GetDouble(), 0.001);
            });
        }
        finally
        {
            await DisposeAllAsync(clients);
        }
    }
}
