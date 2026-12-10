using GalMud.Server.World;

namespace GalMud.Server.Simulation;

/// <summary>Alert status (product.md, Piloting). At green, orders wait for confirmation.</summary>
public enum Alert { Green, Yellow, Red }

/// <summary>A fixed body as the simulation sees it: an obstacle and a possible orbit target.</summary>
public sealed record BodyState(long Id, Vec3 PositionKm, double RadiusKm);

/// <summary>A ship in an active system. Units: km, km/s, simulated seconds.</summary>
public sealed class ShipState
{
    public ShipState(long id, long? accountId, HullSpec hull, Vec3 positionKm)
    {
        Id = id;
        AccountId = accountId;
        Hull = hull;
        PositionKm = positionKm;
        ExReadyAt = new double[hull.ExCharges];
    }

    public long Id { get; }
    public long? AccountId { get; }
    public HullSpec Hull { get; }

    public Vec3 PositionKm { get; set; }
    public Vec3 VelocityKmS { get; set; }
    public Vec3 Facing { get; set; } = Vec3.UnitX;
    public Alert Alert { get; set; } = Alert.Green;
    public double HullStress { get; set; }

    public NavOrder? Order { get; set; }
    /// <summary>What the active order is doing now, e.g. "approaching", "orbiting", "arrived".</summary>
    public string Phase { get; set; } = "idle";

    public PendingAction? Pending { get; set; }
    /// <summary>
    /// The orders that took effect, oldest first, at most <see cref="OrderRecord.Kept"/> (INC-021). Held in memory
    /// only: a system that freezes and thaws starts with an empty history.
    /// </summary>
    public List<OrderRecord> History { get; } = new();
    /// <summary>Simulated time at which <see cref="Pending"/> lapses.</summary>
    public double PendingExpiresAt { get; set; }

    /// <summary>Whether collision avoidance changed this ship's course on the last tick.</summary>
    public bool CasEngaged { get; set; }
    /// <summary>How many separate times collision avoidance has engaged.</summary>
    public int CasWarnings { get; set; }

    /// <summary>
    /// Braking harder than the positional thrusters can: the ship turns to burn its main drive against its motion.
    /// Starting one raises the alert to yellow.
    /// </summary>
    public bool FlipAndBurn { get; set; }

    /// <summary>
    /// Simulated time at which each cool-EX charge is ready again; at or before <see cref="SystemState.Time"/>
    /// means ready. One entry per charge of the hull.
    /// </summary>
    public double[] ExReadyAt { get; set; } = Array.Empty<double>();

    /// <summary>In H-Space, outside C-Space.</summary>
    public bool InTransit => Order is WarpOrder { Progress.InTransit: true };

    /// <summary>Changed since it was last saved.</summary>
    public bool Dirty { get; set; }

    public double SpeedKmS => VelocityKmS.Length;
}

/// <summary>An active system: its simulated clock, ships and bodies.</summary>
public sealed class SystemState
{
    public SystemState(long id) => Id = id;

    public long Id { get; }
    /// <summary>Simulated seconds since the system was loaded. Stops while the system is frozen.</summary>
    public double Time { get; set; }
    public Dictionary<long, ShipState> Ships { get; } = new();
    public List<BodyState> Bodies { get; } = new();

    /// <summary>Position of an order's target, or null if it is not in this system.</summary>
    public Vec3? PositionOf(TargetRef target) => target.Kind switch
    {
        TargetKind.Ship => Ships.TryGetValue(target.Id, out var s) ? s.PositionKm : null,
        TargetKind.Point => target.PointKm,
        _ => Bodies.FirstOrDefault(b => b.Id == target.Id)?.PositionKm,
    };

    public Vec3 VelocityOf(TargetRef target) =>
        target.Kind == TargetKind.Ship && Ships.TryGetValue(target.Id, out var s) ? s.VelocityKmS : Vec3.Zero;

    /// <summary>Collision radius of an order's target, or 0 if it is not in this system.</summary>
    public double RadiusOf(TargetRef target) => target.Kind switch
    {
        TargetKind.Ship => Ships.TryGetValue(target.Id, out var s) ? s.Hull.CollisionRadiusKm : 0,
        TargetKind.Point => 0,
        _ => Bodies.FirstOrDefault(b => b.Id == target.Id)?.RadiusKm ?? 0,
    };
}

/// <summary>
/// An order as it took effect (INC-021): the command word that gave it (<c>orbit</c>, <c>speed</c>, <c>engage</c>'s
/// verb and so on), the order as it then stood, and the simulated time.
/// </summary>
public sealed record OrderRecord(string Verb, NavOrder Order, double AtS)
{
    /// <summary>How many orders a ship's history keeps.</summary>
    public const int Kept = 10;
}
