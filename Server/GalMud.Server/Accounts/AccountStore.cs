using System.Text.RegularExpressions;
using GalMud.Server.World;
using Npgsql;

namespace GalMud.Server.Accounts;

/// <summary>Outcome of <see cref="AccountStore.RegisterAsync"/>.</summary>
public enum RegisterResult { Created, NameTaken }

/// <summary>Outcome of <see cref="AccountStore.LogonAsync"/>. <see cref="ShipId"/> is set only on success.</summary>
public sealed record LogonResult(LogonStatus Status, long AccountId = 0, long ShipId = 0);

public enum LogonStatus { Ok, Failed, ShipNotAvailable }

/// <summary>Account registration and logon against PostgreSQL.</summary>
public sealed partial class AccountStore
{
    private readonly NpgsqlDataSource _db;

    public AccountStore(NpgsqlDataSource db) => _db = db;

    /// <summary>Account names: 3–24 characters, letters, digits, underscore or hyphen.</summary>
    public static bool IsValidName(string name) => NamePattern().IsMatch(name);

    /// <summary>Passwords: 8–128 characters.</summary>
    public static bool IsValidPassword(string password) => password.Length is >= 8 and <= 128;

    [GeneratedRegex("^[A-Za-z0-9_-]{3,24}$")]
    private static partial Regex NamePattern();

    /// <summary>
    /// Creates an account together with its home campaign, home system (from <see cref="HomeTemplate"/>),
    /// derelict and tutorial ship, all in one transaction: either everything exists or nothing does.
    /// Callers must validate name and password first.
    /// </summary>
    /// <returns><see cref="RegisterResult.NameTaken"/> if the name exists in any letter case.</returns>
    public async Task<RegisterResult> RegisterAsync(string name, string password, CancellationToken ct = default)
    {
        var hash = PasswordHashing.Create(password); // slow by design; done before opening the transaction

        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var accountId = await ScalarOrNull(conn, tx,
            """
            INSERT INTO accounts (name, name_key, password_hash, password_salt, password_iterations)
            VALUES ($1, lower($1), $2, $3, $4)
            ON CONFLICT (name_key) DO NOTHING
            RETURNING id
            """, ct, name, hash.Hash, hash.Salt, hash.Iterations);
        if (accountId is null) return RegisterResult.NameTaken; // transaction rolls back on dispose

        var campaignId = await Scalar(conn, tx,
            "INSERT INTO campaigns (kind, account_id, name) VALUES ('home', $1, 'Home') RETURNING id", ct, accountId);
        var systemId = await Scalar(conn, tx,
            "INSERT INTO systems (campaign_id, name) VALUES ($1, $2) RETURNING id", ct, campaignId, HomeTemplate.SystemName);

        var star = await InsertBody(conn, tx, systemId, null, "star", "Home", HomeTemplate.Star, HomeTemplate.StarRadiusKm, ct);
        var planet = await InsertBody(conn, tx, systemId, star, "planet", "Home I", HomeTemplate.Planet, HomeTemplate.PlanetRadiusKm, ct);
        var moon = await InsertBody(conn, tx, systemId, planet, "moon", "Home I-a", HomeTemplate.Moon, HomeTemplate.MoonRadiusKm, ct);
        await InsertBody(conn, tx, systemId, moon, "station", "Home I-a Orbital", HomeTemplate.Station, HomeTemplate.StationRadiusKm, ct);
        var gateA = await InsertBody(conn, tx, systemId, planet, "gate", "Gate A", HomeTemplate.GateA, HomeTemplate.GateRadiusKm, ct);
        var gateB = await InsertBody(conn, tx, systemId, planet, "gate", "Gate B", HomeTemplate.GateB, HomeTemplate.GateRadiusKm, ct);
        // Link the gates both ways once both rows exist.
        await Scalar(conn, tx,
            "UPDATE bodies SET linked_gate_id = CASE id WHEN $1 THEN $2 ELSE $1 END WHERE id IN ($1, $2) RETURNING 0", ct, gateA, gateB);

        // The derelict: unowned, transponder broken, distress beacon on Channel 1.
        await InsertShip(conn, tx, systemId, null, null, HomeTemplate.Derelict, "derelict", transponderOn: false, beacon: true, ct);
        var shipId = await InsertShip(conn, tx, systemId, accountId, "Tutorial Vessel", HomeTemplate.Spawn, "undocked", transponderOn: true, beacon: false, ct);

        await Scalar(conn, tx, "UPDATE accounts SET last_ship_id = $1 WHERE id = $2 RETURNING 0", ct, shipId, accountId);
        await tx.CommitAsync(ct);
        return RegisterResult.Created;
    }

    /// <summary>Whether an account with this name exists (names are compared without regard to case).</summary>
    public async Task<bool> ExistsAsync(string name, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("SELECT EXISTS (SELECT 1 FROM accounts WHERE name_key = lower($1))");
        cmd.Parameters.AddWithValue(name);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// Verifies credentials and picks the ship to connect to: <paramref name="requestedShipId"/> if given
    /// and owned by the account (it then becomes the last ship), otherwise the account's last ship.
    /// Unknown names and wrong passwords give the same <see cref="LogonStatus.Failed"/> after the same work.
    /// </summary>
    public async Task<LogonResult> LogonAsync(string name, string password, long? requestedShipId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        long accountId, lastShipId;
        PasswordHash stored;
        await using (var cmd = new NpgsqlCommand(
            "SELECT id, password_hash, password_salt, password_iterations, last_ship_id FROM accounts WHERE name_key = lower($1)", conn))
        {
            cmd.Parameters.AddWithValue(name);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                PasswordHashing.BurnEquivalentWork(password);
                return new LogonResult(LogonStatus.Failed);
            }
            accountId = r.GetInt64(0);
            stored = new PasswordHash(r.GetFieldValue<byte[]>(1), r.GetFieldValue<byte[]>(2), r.GetInt32(3));
            lastShipId = r.GetInt64(4);
        }

        if (!PasswordHashing.Verify(password, stored)) return new LogonResult(LogonStatus.Failed);
        if (requestedShipId is not { } wanted) return new LogonResult(LogonStatus.Ok, accountId, lastShipId);

        // Claim the requested ship only if this account owns it; update last ship atomically with the check.
        await using var claim = new NpgsqlCommand(
            """
            UPDATE accounts SET last_ship_id = $2
            WHERE id = $1 AND EXISTS (SELECT 1 FROM ships WHERE id = $2 AND account_id = $1)
            """, conn);
        claim.Parameters.AddWithValue(accountId);
        claim.Parameters.AddWithValue(wanted);
        return await claim.ExecuteNonQueryAsync(ct) == 1
            ? new LogonResult(LogonStatus.Ok, accountId, wanted)
            : new LogonResult(LogonStatus.ShipNotAvailable);
    }

    private static Task<long> InsertBody(NpgsqlConnection c, NpgsqlTransaction tx, long systemId, long? parentId,
        string kind, string name, Vec3 p, double radiusKm, CancellationToken ct) =>
        Scalar(c, tx,
            """
            INSERT INTO bodies (system_id, parent_id, kind, name, x_km, y_km, z_km, radius_km)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8) RETURNING id
            """, ct, systemId, (object?)parentId ?? DBNull.Value, kind, name, p.X, p.Y, p.Z, radiusKm);

    private static Task<long> InsertShip(NpgsqlConnection c, NpgsqlTransaction tx, long systemId, long? accountId,
        string? name, Vec3 p, string state, bool transponderOn, bool beacon, CancellationToken ct) =>
        Scalar(c, tx,
            """
            INSERT INTO ships (system_id, account_id, name, hull, x_km, y_km, z_km, state, transponder_on, distress_beacon)
            VALUES ($1, $2, $3, 'tutorial', $4, $5, $6, $7, $8, $9) RETURNING id
            """, ct, systemId, (object?)accountId ?? DBNull.Value, (object?)name ?? DBNull.Value,
            p.X, p.Y, p.Z, state, transponderOn, beacon);

    private static async Task<long> Scalar(NpgsqlConnection c, NpgsqlTransaction tx, string sql, CancellationToken ct, params object[] args) =>
        await ScalarOrNull(c, tx, sql, ct, args) ?? throw new InvalidOperationException("Statement returned no row.");

    private static async Task<long?> ScalarOrNull(NpgsqlConnection c, NpgsqlTransaction tx, string sql, CancellationToken ct, params object[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, c, tx);
        foreach (var a in args) cmd.Parameters.AddWithValue(a);
        var v = await cmd.ExecuteScalarAsync(ct);
        return v is null or DBNull ? null : Convert.ToInt64(v);
    }
}
