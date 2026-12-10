using Npgsql;

namespace GalMud.Server.Data;

/// <summary>
/// Applies the database schema on startup. Safe to run repeatedly and from several server
/// processes at once: a transaction-scoped advisory lock serializes runs, and each version is
/// applied only if it is absent from <c>schema_version</c>.
/// </summary>
public static class SchemaMigrator
{
    // Arbitrary constant identifying GalMud's migration lock.
    private const long MigrationLockKey = 0x47616C4D7564;

    private static readonly (int Version, string Resource)[] Migrations =
    {
        (1, "GalMud.Server.Data.Schema001.sql"),
        (2, "GalMud.Server.Data.Schema002.sql"),
        (3, "GalMud.Server.Data.Schema003.sql"),
        (4, "GalMud.Server.Data.Schema004.sql"),
        (5, "GalMud.Server.Data.Schema005.sql"),
        (6, "GalMud.Server.Data.Schema006.sql"),
        (7, "GalMud.Server.Data.Schema007.sql"),
        (8, "GalMud.Server.Data.Schema008.sql"),
    };

    /// <summary>Brings the database up to the latest schema version.</summary>
    /// <param name="dataSource">Database to migrate.</param>
    /// <exception cref="NpgsqlException">The database is unreachable or a migration fails; no partial version is committed.</exception>
    public static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await Exec(conn, tx, "SELECT pg_advisory_xact_lock($1)", ct, MigrationLockKey);
        await Exec(conn, tx,
            "CREATE TABLE IF NOT EXISTS schema_version (version int PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())", ct);

        foreach (var (version, resource) in Migrations)
        {
            await using var check = new NpgsqlCommand("SELECT count(*) FROM schema_version WHERE version = $1", conn, tx);
            check.Parameters.AddWithValue(version);
            if ((long)(await check.ExecuteScalarAsync(ct))! > 0) continue;

            await Exec(conn, tx, ReadResource(resource), ct);
            await Exec(conn, tx, "INSERT INTO schema_version (version) VALUES ($1)", ct, version);
        }

        await tx.CommitAsync(ct);
    }

    private static async Task Exec(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params object[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var a in args) cmd.Parameters.AddWithValue(a);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static string ReadResource(string name)
    {
        using var stream = typeof(SchemaMigrator).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded schema resource '{name}' not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
