using GalMud.Server.Simulation;
using Npgsql;

namespace GalMud.Server.World;

/// <summary>A ship's state as its own systems know it: exact (the "own fix").</summary>
public sealed record ShipFix(long Id, string? Name, string Hull, long SystemId, string SystemName,
    Vec3 PositionKm, Vec3 VelocityKmS, string State);

/// <summary>
/// One entry on Channel 1 (Stellar Cartography). <see cref="Name"/> is null when the broadcast
/// carries no identity, as with a distress beacon from a ship whose transponder is broken. A body also gives
/// the id of the body it orbits (<see cref="ParentId"/>; null for the star) and its radius (INC-015).
/// </summary>
public sealed record Channel1Object(string Id, string Kind, string? Name, Vec3 PositionKm,
    string? ParentId = null, double? RadiusKm = null);

/// <summary>
/// Read access to the simulated world. Every method returns only what its channel would carry.
/// Ships in an active system are reported where the simulation has them now, not where they were last saved.
/// </summary>
public sealed class WorldStore
{
    private readonly NpgsqlDataSource _db;
    private readonly ILiveShips? _live;

    public WorldStore(NpgsqlDataSource db, ILiveShips? live = null)
    {
        _db = db;
        _live = live;
    }

    private Vec3 PositionOf(long shipId, Vec3 saved) => _live?.Live(shipId)?.PositionKm ?? saved;

    // A ship in H-Space is outside C-Space: scans do not see it (INC-008).
    private bool InHSpace(long shipId) => _live?.Live(shipId)?.InTransit == true;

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
        var id = r.GetInt64(0);
        var position = new Vec3(r.GetDouble(5), r.GetDouble(6), r.GetDouble(7));
        var velocity = new Vec3(r.GetDouble(8), r.GetDouble(9), r.GetDouble(10));
        if (_live?.Live(id) is { } live) (position, velocity) = (live.PositionKm, live.VelocityKmS);
        return new ShipFix(id, r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4),
            position, velocity, r.GetString(11));
    }

    /// <summary>
    /// What a passive scan detects: every other ship in the system whose centre is within
    /// <paramref name="rangeKm"/> (inclusive) of <paramref name="observerKm"/>. Passive scanning detects
    /// emitting ships; running dark is not modelled yet, so every ship counts as emitting.
    /// </summary>
    public async Task<IReadOnlyList<PassiveContact>> GetPassiveContactsAsync(long systemId, long observerShipId,
        Vec3 observerKm, double rangeKm, CancellationToken ct = default)
    {
        // The range check is done here, on live positions; squared distance avoids sqrt rounding at the boundary.
        await using var cmd = _db.CreateCommand("SELECT id, x_km, y_km, z_km FROM ships WHERE system_id = $1 AND id <> $2");
        cmd.Parameters.AddWithValue(systemId);
        cmd.Parameters.AddWithValue(observerShipId);
        var list = new List<PassiveContact>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var id = r.GetInt64(0);
            if (InHSpace(id)) continue;
            var at = PositionOf(id, new Vec3(r.GetDouble(1), r.GetDouble(2), r.GetDouble(3)));
            if ((at - observerKm).LengthSquared <= rangeKm * rangeKm) list.Add(new PassiveContact(id, at));
        }
        return list;
    }

    /// <summary>
    /// Every other ship in the system with its current position, for the GRID feed, which applies sensor
    /// range itself on live positions.
    /// </summary>
    public async Task<IReadOnlyList<PassiveContact>> GetShipsAsync(long systemId, long observerShipId, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("SELECT id, x_km, y_km, z_km FROM ships WHERE system_id = $1 AND id <> $2");
        cmd.Parameters.AddWithValue(systemId);
        cmd.Parameters.AddWithValue(observerShipId);
        var list = new List<PassiveContact>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var id = r.GetInt64(0);
            if (InHSpace(id)) continue;
            list.Add(new PassiveContact(id, PositionOf(id, new Vec3(r.GetDouble(1), r.GetDouble(2), r.GetDouble(3)))));
        }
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
            SELECT 'body:' || id, kind, name, x_km, y_km, z_km, NULL::bigint, 'body:' || parent_id, radius_km
              FROM bodies WHERE system_id = $1
            UNION ALL
            SELECT 'ship:' || id, 'ship', name, x_km, y_km, z_km, id, NULL, NULL FROM ships
              WHERE system_id = $1 AND id <> $2 AND transponder_on
            UNION ALL
            SELECT 'beacon:' || id, 'beacon', NULL, x_km, y_km, z_km, id, NULL, NULL FROM ships
              WHERE system_id = $1 AND id <> $2 AND distress_beacon AND NOT transponder_on
            """);
        cmd.Parameters.AddWithValue(systemId);
        cmd.Parameters.AddWithValue(observerShipId);
        var list = new List<Channel1Object>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var at = new Vec3(r.GetDouble(3), r.GetDouble(4), r.GetDouble(5));
            if (!r.IsDBNull(6)) at = PositionOf(r.GetInt64(6), at);
            list.Add(new Channel1Object(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), at,
                r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : r.GetDouble(8)));
        }
        return list;
    }
}
