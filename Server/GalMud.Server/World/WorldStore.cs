using Npgsql;

namespace GalMud.Server.World;

/// <summary>A ship's state as its own systems know it: exact (the "own fix").</summary>
public sealed record ShipFix(long Id, string? Name, string Hull, long SystemId, string SystemName,
    Vec3 PositionKm, Vec3 VelocityKmS, string State);

/// <summary>
/// One entry on Channel 1 (Stellar Cartography). <see cref="Name"/> is null when the broadcast
/// carries no identity, as with a distress beacon from a ship whose transponder is broken.
/// </summary>
public sealed record Channel1Object(string Id, string Kind, string? Name, Vec3 PositionKm);

/// <summary>Read access to the simulated world. Every method returns only what its channel would carry.</summary>
public sealed class WorldStore
{
    private readonly NpgsqlDataSource _db;

    public WorldStore(NpgsqlDataSource db) => _db = db;

    /// <summary>Returns the ship's own fix, or null if the ship does not exist.</summary>
    public async Task<ShipFix?> GetFixAsync(long shipId, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(
            """
            SELECT s.id, s.name, s.hull, s.system_id, y.name, s.x_km, s.y_km, s.z_km,
                   s.vx_km_s, s.vy_km_s, s.vz_km_s, s.state
            FROM ships s JOIN systems y ON y.id = s.system_id
            WHERE s.id = $1
            """);
        cmd.Parameters.AddWithValue(shipId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new ShipFix(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4),
            new Vec3(r.GetDouble(5), r.GetDouble(6), r.GetDouble(7)),
            new Vec3(r.GetDouble(8), r.GetDouble(9), r.GetDouble(10)), r.GetString(11));
    }

    /// <summary>
    /// What a passive scan detects: every other ship in the system whose centre is within
    /// <paramref name="rangeKm"/> (inclusive) of <paramref name="observerKm"/>. Passive scanning detects
    /// emitting ships; running dark is not modelled yet, so every ship counts as emitting.
    /// </summary>
    public async Task<IReadOnlyList<PassiveContact>> GetPassiveContactsAsync(long systemId, long observerShipId,
        Vec3 observerKm, double rangeKm, CancellationToken ct = default)
    {
        // Squared distance avoids sqrt rounding at the boundary.
        await using var cmd = _db.CreateCommand(
            """
            SELECT id, x_km, y_km, z_km FROM ships
            WHERE system_id = $1 AND id <> $2
              AND (x_km - $3) * (x_km - $3) + (y_km - $4) * (y_km - $4) + (z_km - $5) * (z_km - $5) <= $6 * $6
            """);
        cmd.Parameters.AddWithValue(systemId);
        cmd.Parameters.AddWithValue(observerShipId);
        cmd.Parameters.AddWithValue(observerKm.X);
        cmd.Parameters.AddWithValue(observerKm.Y);
        cmd.Parameters.AddWithValue(observerKm.Z);
        cmd.Parameters.AddWithValue(rangeKm);
        var list = new List<PassiveContact>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new PassiveContact(r.GetInt64(0), new Vec3(r.GetDouble(1), r.GetDouble(2), r.GetDouble(3))));
        return list;
    }

    /// <summary>
    /// What Channel 1 carries in a system: every fixed body; every other ship with its transponder on
    /// (identified by name); and every ship broadcasting a distress beacon with its transponder off
    /// (kind <c>beacon</c>, no name, no hull). The observing ship is excluded.
    /// </summary>
    public async Task<IReadOnlyList<Channel1Object>> GetChannel1Async(long systemId, long observerShipId, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(
            """
            SELECT 'body:' || id, kind, name, x_km, y_km, z_km FROM bodies WHERE system_id = $1
            UNION ALL
            SELECT 'ship:' || id, 'ship', name, x_km, y_km, z_km FROM ships
              WHERE system_id = $1 AND id <> $2 AND transponder_on
            UNION ALL
            SELECT 'beacon:' || id, 'beacon', NULL, x_km, y_km, z_km FROM ships
              WHERE system_id = $1 AND id <> $2 AND distress_beacon AND NOT transponder_on
            """);
        cmd.Parameters.AddWithValue(systemId);
        cmd.Parameters.AddWithValue(observerShipId);
        var list = new List<Channel1Object>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new Channel1Object(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                new Vec3(r.GetDouble(3), r.GetDouble(4), r.GetDouble(5))));
        return list;
    }
}
