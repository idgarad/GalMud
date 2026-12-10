using System.Text.RegularExpressions;
using Npgsql;

namespace GalMud.Server.World;

/// <summary>A saved point in one system, private to the account that made it (INC-014).</summary>
public sealed record Bookmark(long Id, long SystemId, string Name, Vec3 PositionKm)
{
    /// <summary>The reference players use: <c>bookmark:N</c>.</summary>
    public string Ref => "bookmark:" + Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>What happened to a request to save a bookmark.</summary>
public enum AddBookmarkStatus { Added, NameTaken, LimitReached }

/// <summary>
/// Bookmarks (INC-014): per account, tied to a system, usable from any of the account's ships (project lead,
/// 2026-12-09). Every method is scoped to one account, so one account never sees another's.
/// </summary>
public sealed partial class BookmarkStore
{
    /// <summary>How many bookmarks one account may keep (JUDGMENT: bounds storage; can be raised).</summary>
    public const int MaxPerAccount = 100;

    private readonly NpgsqlDataSource _db;

    public BookmarkStore(NpgsqlDataSource db) => _db = db;

    /// <summary>
    /// A valid name: 1 to 32 letters, digits, <c>-</c>, <c>_</c> or <c>.</c>, starting with a letter, so it can never
    /// be read as an index, an id or a coordinate.
    /// </summary>
    public static bool ValidName(string name) => NamePattern().IsMatch(name);

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]{0,31}$")]
    private static partial Regex NamePattern();

    /// <summary>Saves a bookmark. The name must be <see cref="ValidName"/>.</summary>
    public async Task<(AddBookmarkStatus Status, Bookmark? Bookmark)> AddAsync(long accountId, long systemId, string name,
        Vec3 positionKm, CancellationToken ct = default)
    {
        // The limit is checked in the same statement as the insert.
        await using var cmd = _db.CreateCommand(
            """
            INSERT INTO bookmarks (account_id, system_id, name, x_km, y_km, z_km)
            SELECT $1, $2, $3, $4, $5, $6
            WHERE (SELECT count(*) FROM bookmarks WHERE account_id = $1) < $7
            RETURNING id
            """);
        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(systemId);
        cmd.Parameters.AddWithValue(name);
        cmd.Parameters.AddWithValue(positionKm.X);
        cmd.Parameters.AddWithValue(positionKm.Y);
        cmd.Parameters.AddWithValue(positionKm.Z);
        cmd.Parameters.AddWithValue((long)MaxPerAccount);
        try
        {
            return await cmd.ExecuteScalarAsync(ct) is long id
                ? (AddBookmarkStatus.Added, new Bookmark(id, systemId, name, positionKm))
                : (AddBookmarkStatus.LimitReached, null);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return (AddBookmarkStatus.NameTaken, null);
        }
    }

    /// <summary>The account's bookmarks in one system.</summary>
    public async Task<IReadOnlyList<Bookmark>> ListAsync(long accountId, long systemId, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(
            "SELECT id, system_id, name, x_km, y_km, z_km FROM bookmarks WHERE account_id = $1 AND system_id = $2 ORDER BY id");
        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(systemId);
        return await ReadAllAsync(cmd, ct);
    }

    /// <summary>One of the account's bookmarks by id, in any system; null if it has none with that id.</summary>
    public async Task<Bookmark?> GetAsync(long accountId, long id, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(
            "SELECT id, system_id, name, x_km, y_km, z_km FROM bookmarks WHERE account_id = $1 AND id = $2");
        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(id);
        return (await ReadAllAsync(cmd, ct)).SingleOrDefault();
    }

    /// <summary>One of the account's bookmarks in a system by name, case ignored; null if none.</summary>
    public async Task<Bookmark?> FindAsync(long accountId, long systemId, string name, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(
            """
            SELECT id, system_id, name, x_km, y_km, z_km FROM bookmarks
            WHERE account_id = $1 AND system_id = $2 AND lower(name) = lower($3)
            """);
        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(systemId);
        cmd.Parameters.AddWithValue(name);
        return (await ReadAllAsync(cmd, ct)).SingleOrDefault();
    }

    /// <summary>Deletes one of the account's bookmarks; false if it has none with that id.</summary>
    public async Task<bool> DeleteAsync(long accountId, long id, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("DELETE FROM bookmarks WHERE account_id = $1 AND id = $2");
        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(id);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    private static async Task<IReadOnlyList<Bookmark>> ReadAllAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        var list = new List<Bookmark>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new Bookmark(r.GetInt64(0), r.GetInt64(1), r.GetString(2), new Vec3(r.GetDouble(3), r.GetDouble(4), r.GetDouble(5))));
        return list;
    }
}
