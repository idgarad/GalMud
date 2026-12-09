using System.Text.Json;
using Npgsql;

namespace GalMud.Server.Tests.Infrastructure;

/// <summary>
/// Shared setup and helpers for acceptance tests. Each test class gets its own in-memory server
/// against the shared database. Tests use fresh account names so they can share one database.
/// </summary>
public abstract class GameTestBase : IAsyncLifetime
{
    protected const string Password = "correct-horse-1";
    protected readonly PostgresFixture Db;
    protected GameServer Server = null!;

    protected GameTestBase(PostgresFixture db) => Db = db;

    public Task InitializeAsync()
    {
        Server = new GameServer(Db.ConnectionString);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await Server.DisposeAsync();

    protected static string NewName() => "p" + Guid.NewGuid().ToString("N")[..12];

    protected static void AssertOk(JsonElement reply) =>
        Assert.True(reply.GetProperty("ok").GetBoolean(), $"expected ok, got: {reply}");

    protected static void AssertError(JsonElement reply, string code)
    {
        Assert.False(reply.GetProperty("ok").GetBoolean(), $"expected error {code}, got: {reply}");
        Assert.Equal(code, reply.GetProperty("error").GetProperty("code").GetString());
    }

    /// <summary>Registers a new account and returns a session logged on to it.</summary>
    protected async Task<(GameClient Client, string Name)> RegisterAndLogonAsync()
    {
        var name = NewName();
        var client = await Server.ConnectAsync();
        AssertOk(await client.SendAsync($"REGISTER {name} {Password}"));
        AssertOk(await client.SendAsync($"LOGON {name} {Password}"));
        return (client, name);
    }

    /// <summary>Runs a query against the test database and returns its first column as a long.</summary>
    protected async Task<long> ScalarAsync(string sql, params object[] args)
    {
        await using var conn = new NpgsqlConnection(Db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var a in args) cmd.Parameters.AddWithValue(a);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    protected static JsonElement[] Objects(JsonElement reply) =>
        reply.GetProperty("objects").EnumerateArray().ToArray();
}
