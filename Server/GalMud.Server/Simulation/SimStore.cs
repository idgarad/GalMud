using GalMud.Server.World;
using Npgsql;

namespace GalMud.Server.Simulation;

/// <summary>What is saved of a ship (ADR 004). Taken under the simulation lock; written outside it.</summary>
public sealed record ShipSnapshot(long Id, Vec3 PositionKm, Vec3 VelocityKmS, Vec3 Facing, Alert Alert,
    double HullStress, string? OrderJson, double[] ExCooldownLeftS, string HistoryJson = "[]");

/// <summary>Loads systems into the simulation and saves ship state back to PostgreSQL.</summary>
public sealed class SimStore
{
    private readonly NpgsqlDataSource _db;

    public SimStore(NpgsqlDataSource db) => _db = db;

    /// <summary>Loads a system's bodies and ships, with each ship's hull data.</summary>
    public async Task<SystemState> LoadAsync(long systemId, CancellationToken ct = default)
    {
        var sys = new SystemState(systemId);
        await using var conn = await _db.OpenConnectionAsync(ct);

        await using (var cmd = new NpgsqlCommand("SELECT id, x_km, y_km, z_km, radius_km FROM bodies WHERE system_id = $1", conn))
        {
            cmd.Parameters.AddWithValue(systemId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                sys.Bodies.Add(new BodyState(r.GetInt64(0), new Vec3(r.GetDouble(1), r.GetDouble(2), r.GetDouble(3)), r.GetDouble(4)));
        }

        await using (var cmd = new NpgsqlCommand(
            """
            SELECT s.id, s.account_id, s.x_km, s.y_km, s.z_km, s.vx_km_s, s.vy_km_s, s.vz_km_s,
                   s.facing_x, s.facing_y, s.facing_z, s.alert, s.hull_stress, s.nav_order::text,
                   h.id, h.name, h.top_speed_m_s, h.acceleration_m_s2, h.thruster_m_s2, h.turn_rate_deg_s, h.collision_radius_km, h.lidar_complexity,
                   h.spinup_s, h.ex_charges, h.ex_cooldown_s, s.ex_cooldown_left_s, s.order_history::text
            FROM ships s JOIN hulls h ON h.id = s.hull
            WHERE s.system_id = $1
            """, conn))
        {
            cmd.Parameters.AddWithValue(systemId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var hull = new HullSpec(r.GetString(14), r.GetString(15), r.GetDouble(16), r.GetDouble(17),
                    r.GetDouble(18), r.GetDouble(19), r.GetDouble(20), r.GetDouble(21),
                    r.GetDouble(22), r.GetInt32(23), r.GetDouble(24));
                var ship = new ShipState(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), hull,
                    new Vec3(r.GetDouble(2), r.GetDouble(3), r.GetDouble(4)))
                {
                    VelocityKmS = new Vec3(r.GetDouble(5), r.GetDouble(6), r.GetDouble(7)),
                    Facing = new Vec3(r.GetDouble(8), r.GetDouble(9), r.GetDouble(10)),
                    Alert = ParseAlert(r.GetString(11)),
                    HullStress = r.GetDouble(12),
                    Order = NavOrder.FromJson(r.IsDBNull(13) ? null : r.GetString(13)),
                };
                // Simulated time starts at 0 on load, so the time left on each charge is when it is ready.
                var left = r.GetFieldValue<double[]>(25);
                for (var i = 0; i < ship.ExReadyAt.Length && i < left.Length; i++) ship.ExReadyAt[i] = Math.Max(0, left[i]);
                // The order history (INC-022). The newest entry is the active order if it matches the saved order,
                // and then shares its object, which is how the nav report marks the active one.
                ship.History.AddRange(OrderRecord.FromJson(r.GetString(26), DateTimeOffset.UtcNow));
                if (ship.Order is { } active && ship.History.Count > 0 && ship.History[^1].Order.ToJson() == active.ToJson())
                    ship.History[^1] = ship.History[^1] with { Order = active };
                sys.Ships.Add(ship.Id, ship);
            }
        }
        return sys;
    }

    /// <summary>Writes ship snapshots in one transaction.</summary>
    public async Task SaveAsync(IReadOnlyCollection<ShipSnapshot> ships, CancellationToken ct = default)
    {
        if (ships.Count == 0) return;
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var batch = new NpgsqlBatch(conn, tx);
        foreach (var s in ships)
        {
            var c = new NpgsqlBatchCommand(
                """
                UPDATE ships SET x_km = $2, y_km = $3, z_km = $4, vx_km_s = $5, vy_km_s = $6, vz_km_s = $7,
                    facing_x = $8, facing_y = $9, facing_z = $10, alert = $11, hull_stress = $12, nav_order = $13::jsonb,
                    ex_cooldown_left_s = $14, order_history = $15::jsonb
                WHERE id = $1
                """);
            foreach (var v in new object[]
                     {
                         s.Id, s.PositionKm.X, s.PositionKm.Y, s.PositionKm.Z, s.VelocityKmS.X, s.VelocityKmS.Y, s.VelocityKmS.Z,
                         s.Facing.X, s.Facing.Y, s.Facing.Z, AlertName(s.Alert), s.HullStress, (object?)s.OrderJson ?? DBNull.Value,
                         s.ExCooldownLeftS, s.HistoryJson,
                     })
                c.Parameters.Add(new NpgsqlParameter { Value = v });
            batch.BatchCommands.Add(c);
        }
        await batch.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    public static string AlertName(Alert alert) => alert switch
    {
        Alert.Yellow => "yellow",
        Alert.Red => "red",
        _ => "green",
    };

    public static Alert ParseAlert(string name) => name switch
    {
        "yellow" => Alert.Yellow,
        "red" => Alert.Red,
        _ => Alert.Green,
    };
}
