using GalMud.Server.World;

namespace GalMud.Server.Simulation;

/// <summary>Result of planning an order: whether it can be flown, and notes such as a capped speed.</summary>
/// <summary>
/// The outcome of planning an order. Refused with no <see cref="Code"/> means not a valid destination, which is
/// reported without a cause; a <see cref="Code"/> is a refusal the crew can explain.
/// </summary>
public sealed record PlanResult(bool Valid, IReadOnlyList<string> Notes, string? Code = null, string? Message = null,
    double? ReadyInS = null)
{
    public static readonly PlanResult Invalid = new(false, Array.Empty<string>());

    public static PlanResult Refused(string code, string message, double? readyInS = null) =>
        new(false, Array.Empty<string>(), code, message, readyInS);
}

/// <summary>
/// The navigation engine (ADR 004). Pure functions over <see cref="SystemState"/>: no I/O, no clock, no locks.
/// Each tick a ship works out the velocity its order wants, collision avoidance (Channel 0) limits it, and the
/// hull limits how fast the ship can get there. Positional thrusters push in any direction without turning the
/// ship, at a tenth of the main drive or as the hull says. The main drive pushes only along the ship's facing, so
/// when more than the thrusters is needed the ship turns, at its turn rate, toward where the push is needed.
/// Planned stops (arrivals, collision avoidance with room to spare) are paced for the thrusters alone, so the ship
/// keeps its nose forward. Flip and burn (turning to burn the main drive against the motion) is for emergencies
/// only: when collision avoidance acts and the thrusters leave no room, or for an EMERGENCY STOP. Starting a flip
/// raises the alert to yellow. Any other hard braking, ALL STOP included, is done on the thrusters. Ships are
/// point masses.
/// </summary>
public static class NavEngine
{
    /// <summary>Tick length: the server runs at a fixed 20 ticks per second.</summary>
    public const double Dt = 1.0 / 20;
    /// <summary>Clearance collision avoidance keeps beyond the two collision radii.</summary>
    public const double CasMarginKm = 0.2;
    /// <summary>How close counts as arrived at a point or range: 1 m, for precision manoeuvres (INC-010).</summary>
    public const double ArriveToleranceKm = 0.001;
    /// <summary>How far beyond the safe radius an order stops when no range is given.</summary>
    public const double DefaultClearanceKm = 1.0;
    /// <summary>OVERRIDE allows up to this multiple of the hull's top speed.</summary>
    public const double OverrideMaxFactor = 3;
    /// <summary>How long an unconfirmed order waits at green alert, in simulated seconds.</summary>
    public const double PendingLifetimeS = 60;

    // Braking laws pace stops for the positional thrusters with room to spare. Speed follows c·sqrt(2bd), then
    // the linear law below; where they meet, the needed deceleration peaks at 2c²·b, so c = 0.6 keeps the peak at
    // 72% of the thrusters and a planned stop never needs the main drive.
    private const double BrakeFactor = 0.6;
    // Close in, speed falls off linearly (per second) instead of with the square root, so arrival does not chatter.
    private const double LinearGain = 0.5;
    // Radial correction gain of an orbit, per second.
    private const double OrbitRadialGain = 0.1;
    // The orbit plane turns at this fraction of the orbital angular rate.
    private const double PrecessionFactor = 0.25;
    private const double OrbitDefaultAccelFraction = 0.5;
    private const double OrbitMaxAccelFraction = 0.9;
    private const double OrbitingToleranceKm = 0.5;
    // The main drive fires once the ship points within about 25° of where the push is needed.
    private const double MainDriveConeCos = 0.9;
    // A push needed more than 135° from the direction of travel is braking: turning for it is a flip and burn.
    private const double FlipCos = -0.7;

    /// <summary>Clear-sky H-Space compression (GalaxyGen11 calibration.md): C-Space distance over in-frame distance.</summary>
    public const double HSpaceCompression = 1.25e7;
    /// <summary>The shortest warp allowed: closer than this, fly there.</summary>
    public const double MinWarpKm = 150;
    // A warp enters H-Space once the nose is within 5° of the line to the arrival point.
    private static readonly double WarpAlignCos = Math.Cos(5 * Math.PI / 180);

    // ---------------------------------------------------------------- planning

    /// <summary>
    /// Checks an order against the system as it is now. An invalid destination (inside an obstacle, a target not
    /// in the system, a range closer than collision avoidance allows) is refused; the caller gives no reason.
    /// </summary>
    public static PlanResult Plan(SystemState sys, ShipState ship, PendingAction action)
    {
        var notes = new List<string>();
        switch (action)
        {
            case ReplaceOrder { Order: WarpOrder w }:
            {
                if (!Valid(sys, ship, w)) return PlanResult.Invalid;
                if ((w.Point - ship.PositionKm).Length < MinWarpKm)
                    return PlanResult.Refused("warp_too_short",
                        $"Too close to warp: the arrival point is under {MinWarpKm:0} km away. Fly there instead.");
                if (ReadyCharges(sys, ship) == 0 && NextChargeInS(sys, ship) is { } wait)
                    return PlanResult.Refused("no_ex_charge", $"No cool EX charge is ready. The next is ready in {Math.Ceiling(wait):0} s.", wait);
                if (w.AtKm is not null && w.Target.Kind != TargetKind.Point) notes.Add("safe_radius_added");
                notes.Add("dropout_margin");
                SpeedNotes(ship, w, notes);
                return new PlanResult(true, notes);
            }

            case ReplaceOrder r:
                if (!Valid(sys, ship, r.Order)) return PlanResult.Invalid;
                if (r.Order is OrbitOrder { RadiusFromSpeed: true }) notes.Add("orbit_radius_from_speed");
                else if (r.Order.GivenKm is not null && r.Order is not GotoOrder { OffPoint: true }) notes.Add("safe_radius_added");
                if (r.Order.SpeedMax) notes.Add("speed_max");
                SpeedNotes(ship, r.Order, notes);
                return new PlanResult(true, notes);

            case ChangeSpeed c:
                if (ship.Order is null or StopOrder) return PlanResult.Invalid;
                if (c.SpeedMs <= 0) return PlanResult.Invalid;
                if (c.Max) notes.Add("speed_max");
                SpeedNotes(ship, ship.Order with { SpeedMs = c.SpeedMs, Override = c.Override }, notes);
                return new PlanResult(true, notes);

            default:
                return PlanResult.Invalid;
        }
    }

    private static bool Valid(SystemState sys, ShipState ship, NavOrder order)
    {
        if (order.SpeedMs is { } s && s <= 0) return false;
        return order switch
        {
            StopOrder or HoldOrder => true,
            GotoOrder g => sys.Bodies.All(b =>
                (g.Point - b.PositionKm).Length >= b.RadiusKm + ship.Hull.CollisionRadiusKm + CasMarginKm),
            KeepRangeOrder k => TargetUsable(sys, ship, k.Target, k.RangeKm),
            OrbitOrder o => TargetUsable(sys, ship, o.Target, o.RadiusKm),
            // Aligning on a line needs somewhere to point: a target other than the ship, not where the ship is.
            AlignOrder al => !(al.Target.Kind == TargetKind.Ship && al.Target.Id == ship.Id)
                && sys.PositionOf(al.Target) is { } p && (p - ship.PositionKm).Length >= ArriveToleranceKm,
            WarpOrder w => TargetUsable(sys, ship, w.Target, WarpRangeKm(sys, ship, w.Target, w.AtKm))
                && sys.Bodies.All(b => (w.Point - b.PositionKm).Length >= b.RadiusKm + ship.Hull.CollisionRadiusKm + CasMarginKm),
            _ => false,
        };
    }

    private static bool TargetUsable(SystemState sys, ShipState ship, TargetRef target, double rangeKm)
    {
        if (target.Kind == TargetKind.Ship && target.Id == ship.Id) return false;
        if (sys.PositionOf(target) is null) return false;
        return rangeKm >= SafeRadiusKm(sys, ship, target);
    }

    private static void SpeedNotes(ShipState ship, NavOrder order, List<string> notes)
    {
        if (order.SpeedMs is not { } ms) return;
        var top = ship.Hull.TopSpeedKmS;
        var s = ms / 1000;
        // Over a limit by more than rounding: a MAX speed (INC-012) sits exactly on one after the m/s round trip.
        static bool Over(double s, double limit) => s > limit * (1 + 1e-9);
        if (!order.Override && Over(s, top)) notes.Add("speed_capped_at_top_speed");
        else if (order.Override && Over(s, top * OverrideMaxFactor)) notes.Add("speed_capped_at_override_limit");
        if (order is OrbitOrder o && Over(s, OrbitSpeedLimit(ship, o.RadiusKm))) notes.Add("orbit_speed_limited_by_acceleration");
    }

    /// <summary>The speed an order flies at, in km/s, after the hull's limits.</summary>
    public static double EffectiveSpeedKmS(ShipState ship, NavOrder order)
    {
        var top = ship.Hull.TopSpeedKmS;
        var cap = order.Override ? top * OverrideMaxFactor : top;
        double s;
        if (order is OrbitOrder o)
        {
            s = order.SpeedMs is { } ms
                ? Math.Min(ms / 1000, OrbitSpeedLimit(ship, o.RadiusKm))
                : Math.Min(top, Math.Sqrt(OrbitDefaultAccelFraction * ship.Hull.AccelerationKmS2 * o.RadiusKm));
        }
        else
        {
            s = order.SpeedMs is { } ms ? ms / 1000 : top;
        }
        return Math.Min(s, cap);
    }

    /// <summary>
    /// A target's safe radius: the distance between centres collision avoidance keeps (its radius, the ship's
    /// collision radius and the margin). Every range a player gives is measured beyond it (INC-010). A point target
    /// (a bookmark or coordinates, INC-014) has none: ranges are from the point itself.
    /// </summary>
    public static double SafeRadiusKm(SystemState sys, ShipState ship, TargetRef target) =>
        target.Kind == TargetKind.Point ? 0 : sys.RadiusOf(target) + ship.Hull.CollisionRadiusKm + CasMarginKm;

    /// <summary>
    /// ORBIT ATSPEED (INC-011): an orbit at the radius where <paramref name="speedMs"/> is the hull's default orbit
    /// speed (the inverse of the default in <see cref="EffectiveSpeedKmS"/>), never inside the safe radius. A speed
    /// over the hull's top speed sizes the orbit for the top speed; the order keeps the speed asked for, so the
    /// usual speed notes apply.
    /// </summary>
    public static OrbitOrder OrbitAtSpeed(SystemState sys, ShipState ship, TargetRef target, double speedMs, int seed)
    {
        var s = Math.Min(speedMs / 1000, ship.Hull.TopSpeedKmS);
        var safe = SafeRadiusKm(sys, ship, target);
        var centre = Math.Max(safe, s * s / (OrbitDefaultAccelFraction * ship.Hull.AccelerationKmS2));
        return new OrbitOrder(target, centre, seed) { SpeedMs = speedMs, GivenKm = centre - safe, RadiusFromSpeed = true };
    }

    /// <summary>
    /// MAX speed (INC-012), in m/s, for an order: the hull's top speed, or the override limit with
    /// <paramref name="overrideLimit"/>; for an orbit, no faster than the drive can hold at its radius.
    /// </summary>
    public static double MaxSpeedMs(ShipState ship, NavOrder? order, bool overrideLimit)
    {
        var cap = ship.Hull.TopSpeedKmS * (overrideLimit ? OverrideMaxFactor : 1);
        if (order is OrbitOrder o) cap = Math.Min(cap, OrbitSpeedLimit(ship, o.RadiusKm));
        return cap * 1000;
    }

    /// <summary>A range given from the safe radius, as a distance between centres.</summary>
    public static double FromSafeKm(SystemState sys, ShipState ship, TargetRef target, double givenKm) =>
        SafeRadiusKm(sys, ship, target) + givenKm;

    /// <summary>
    /// How far off a target APPROACH, GOTO and WARPTO stop when no range is given: 1 km beyond the safe radius.
    /// On a point target (INC-014), right on the point.
    /// </summary>
    public static double DefaultStandoffKm(SystemState sys, ShipState ship, TargetRef target) =>
        target.Kind == TargetKind.Point ? 0 : FromSafeKm(sys, ship, target, DefaultClearanceKm);

    /// <summary>The drop-out margin (INC-017): every warp drops out this many ship diameters short of where it was aimed.</summary>
    public const double WarpBackoffDiameters = 10;

    /// <summary>Drop-out scatter (INC-017): the point is moved at random within this many ship diameters.</summary>
    public const double WarpScatterDiameters = 1;

    /// <summary>The ship's diameter: twice its collision radius.</summary>
    public static double DiameterKm(ShipState ship) => 2 * ship.Hull.CollisionRadiusKm;

    /// <summary>
    /// Where a warp to <paramref name="target"/> drops out: on the line from the target toward the ship, at
    /// <paramref name="atKm"/> beyond its safe radius or at the default standoff, then backed off a further
    /// <see cref="WarpBackoffDiameters"/> ship diameters toward the ship (project lead, 2026-12-10: "lore wise we
    /// should be backing off the safe space"). With a <paramref name="scatterSeed"/>, the point is then moved to a
    /// random spot within <see cref="WarpScatterDiameters"/> diameters, uniform in that ball; the game always gives
    /// one. Null if the target is not in the system.
    /// </summary>
    public static Vec3? WarpPoint(SystemState sys, ShipState ship, TargetRef target, double? atKm, int? scatterSeed = null)
    {
        if (sys.PositionOf(target) is not { } t) return null;
        var d = DiameterKm(ship);
        var point = t + (ship.PositionKm - t).Normalized(Vec3.UnitX) * (WarpRangeKm(sys, ship, target, atKm) + WarpBackoffDiameters * d);
        if (scatterSeed is { } seed)
        {
            // A uniform point in the ball: a uniform direction, and a radius from the cube root of a uniform number
            // (the z of a uniform unit vector is uniform on [-1, 1]).
            var u = (RandomUnit(seed, 1).Z + 1) / 2;
            point += RandomUnit(seed, 0) * (WarpScatterDiameters * d * Math.Cbrt(u));
        }
        return point;
    }

    /// <summary>
    /// A warp's drop-out distance from the target's centre. A range given with AT is from the object's safe radius,
    /// so the nav computer adds it (project lead, 2026-12-09); the order notes it (safe_radius_added).
    /// </summary>
    public static double WarpRangeKm(SystemState sys, ShipState ship, TargetRef target, double? atKm) =>
        atKm is { } given ? FromSafeKm(sys, ship, target, given) : DefaultStandoffKm(sys, ship, target);

    /// <summary>How many cool-EX charges are ready now.</summary>
    public static int ReadyCharges(SystemState sys, ShipState ship) => ship.ExReadyAt.Count(t => t <= sys.Time + 1e-9);

    /// <summary>Seconds until the next used charge is ready, or null if none is cooling.</summary>
    public static double? NextChargeInS(SystemState sys, ShipState ship)
    {
        var cooling = ship.ExReadyAt.Where(t => t > sys.Time + 1e-9).ToList();
        return cooling.Count == 0 ? null : cooling.Min() - sys.Time;
    }

    /// <summary>
    /// Seconds an H-Space transit takes over <paramref name="distanceKm"/> of C-Space (GalaxyGen11 model, no time
    /// scale in-system): the in-frame distance is the C-Space distance over the compression; the ship starts at
    /// its speed along the line, accelerates at the hull's acceleration up to its top speed, and slows to 0 at the
    /// end. Entering too fast to slow in that distance takes 2 × distance ÷ entry speed.
    /// </summary>
    public static double TransitTimeS(double distanceKm, double entrySpeedKmS, HullSpec hull) =>
        TransitProfile.For(distanceKm, entrySpeedKmS, hull).Total;

    // An orbit at speed s and radius r needs s²/r of acceleration; keep a margin for corrections.
    private static double OrbitSpeedLimit(ShipState ship, double radiusKm) =>
        Math.Sqrt(OrbitMaxAccelFraction * ship.Hull.AccelerationKmS2 * radiusKm);

    // ---------------------------------------------------------------- taking effect

    /// <summary>Makes a planned action the ship's active order. Call only after <see cref="Plan"/> said valid.</summary>
    public static void Engage(SystemState sys, ShipState ship, PendingAction action)
    {
        switch (action)
        {
            case ReplaceOrder { Order: HoldOrder h }:
                ship.Order = h with { Anchor = h.Anchor ?? ship.PositionKm };
                break;
            case ReplaceOrder { Order: OrbitOrder o }:
                ship.Order = o with { Plane = o.Plane ?? NewPlane(sys, ship, o) };
                break;
            case ReplaceOrder { Order: WarpOrder w }:
                ship.Order = w with { Progress = w.Progress ?? new WarpProgress { SpinupLeftS = ship.Hull.SpinupS } };
                break;
            case ReplaceOrder { Order: AlignOrder al }:
                ship.Order = al with
                {
                    Direction = al.Direction ?? ((sys.PositionOf(al.Target) ?? ship.PositionKm) - ship.PositionKm).Normalized(ship.Facing),
                };
                break;
            case ReplaceOrder r:
                ship.Order = r.Order;
                break;
            case ChangeSpeed c when ship.Order is not null:
                ship.Order = ship.Order with { SpeedMs = c.SpeedMs, Override = c.Override, SpeedMax = c.Max };
                break;
        }
        ship.Pending = null;
        ship.Phase = InitialPhase(ship.Order);
        ship.Dirty = true;
        if (ship.Order is not null)
        {
            ship.History.Add(new OrderRecord(action.Verb, ship.Order, sys.Time));
            if (ship.History.Count > OrderRecord.Kept) ship.History.RemoveAt(0);
        }
    }

    private static string InitialPhase(NavOrder? order) => order switch
    {
        StopOrder => "stopping",
        HoldOrder => "holding",
        GotoOrder => "transit",
        KeepRangeOrder => "closing",
        OrbitOrder => "approaching",
        WarpOrder { Progress.Arrived: true } => "arrived",
        WarpOrder { Progress.InTransit: true } => "in_transit",
        WarpOrder => "aligning",
        AlignOrder => "aligning",
        _ => "idle",
    };

    private static OrbitPlane NewPlane(SystemState sys, ShipState ship, OrbitOrder o)
    {
        var centre = sys.PositionOf(o.Target) ?? ship.PositionKm;
        var u = (ship.PositionKm - centre).Normalized(Vec3.UnitX);
        // Start in a plane through the ship's current position, so it does not first fly to another plane.
        var normal = Perpendicular(RandomUnit(o.Seed, 0), u);
        return new OrbitPlane { Normal = normal, Axis = Perpendicular(RandomUnit(o.Seed, 1), normal) };
    }

    // ---------------------------------------------------------------- the tick

    /// <summary>Advances the system by <paramref name="dt"/> simulated seconds.</summary>
    public static void Step(SystemState sys, double dt)
    {
        sys.Time += dt;

        // Desired velocities are all worked out from the same snapshot before anyone moves.
        var desired = new Dictionary<long, Vec3>(sys.Ships.Count);
        foreach (var ship in sys.Ships.Values)
        {
            if (ship.Pending is not null && sys.Time >= ship.PendingExpiresAt)
            {
                ship.Pending = null;
                ship.Dirty = true;
            }
            if (ship.InTransit) continue; // outside C-Space
            var want = Desired(sys, ship, dt);
            desired[ship.Id] = Powered(ship) ? AvoidCollisions(sys, ship, want) : want;
        }

        foreach (var ship in sys.Ships.Values)
        {
            if (ship.Order is WarpOrder { Progress: { InTransit: true } transit } inWarp)
            {
                AdvanceTransit(ship, inWarp, transit, dt);
                continue;
            }

            var (dv, point) = Thrust(ship, desired[ship.Id] - ship.VelocityKmS, dt);
            // A warp that is aligning points the nose down the line, whatever the push needs.
            if (ship.Order is WarpOrder { Progress: { Arrived: false } } aligning) point = aligning.Point - ship.PositionKm;
            // So does ALIGN TO (INC-014), without spinning up.
            if (ship.Order is AlignOrder { Direction: { } line }) point = line;
            ship.VelocityKmS += dv;
            ship.Facing = Turn(ship.Facing, point, ship.Hull.TurnRateRadS * dt);

            var top = ship.Hull.TopSpeedKmS;
            var speed = ship.SpeedKmS;
            if (speed > top * (1 + 1e-9)) ship.HullStress += (speed / top - 1) * dt;

            ship.PositionKm += ship.VelocityKmS * dt;
            if (ship.Order is WarpOrder { Progress: { Arrived: false } progress } warp) Align(sys, ship, warp, progress, dt);
            UpdatePhase(sys, ship);
            if (speed > 0 || dv.LengthSquared > 0) ship.Dirty = true;
        }
    }

    /// <summary>
    /// The velocity change the ship makes this tick toward <paramref name="need"/>, and where it should point.
    /// The thrusters alone are used while they are enough, and the ship keeps its heading. Otherwise the ship
    /// turns toward the need and fires its main drive once it points that way; the thrusters correct the rest,
    /// but do not add to the main drive along its axis.
    /// </summary>
    private static (Vec3 Dv, Vec3 Point) Thrust(ShipState ship, Vec3 need, double dt)
    {
        var thrusters = ship.Hull.ThrusterKmS2 * dt;
        var size = need.Length;
        if (size <= thrusters * (1 + 1e-9))
        {
            if (ship.FlipAndBurn && size < 1e-12) EndFlip(ship);
            return (need, ship.Facing);
        }

        var direction = need / size;
        var speed = ship.SpeedKmS;
        var braking = speed > 1e-9 && Vec3.Dot(direction, ship.VelocityKmS / speed) < FlipCos;
        // Flip and burn is for emergencies only: collision avoidance acting, or an emergency stop. A flip once
        // started finishes its braking. Any other hard braking is done on the thrusters, with the nose kept.
        if (braking && !ship.FlipAndBurn && !(ship.CasEngaged || ship.Order is StopOrder { Emergency: true }))
            return (need.ClampLength(thrusters), ship.Facing);
        if (braking && !ship.FlipAndBurn)
        {
            ship.FlipAndBurn = true;
            RaiseAlert(ship, Alert.Yellow);
            ship.Dirty = true;
        }
        else if (!braking && ship.FlipAndBurn)
        {
            EndFlip(ship);
        }

        var main = Vec3.Zero;
        var along = Vec3.Dot(need, ship.Facing);
        if (along >= MainDriveConeCos * size)
            main = ship.Facing * Math.Min(along, ship.Hull.AccelerationKmS2 * dt);
        var rest = need - main;
        if (main.LengthSquared > 0) rest -= ship.Facing * Math.Max(0, Vec3.Dot(rest, ship.Facing));
        return (main + rest.ClampLength(thrusters), direction);
    }

    // ---------------------------------------------------------------- H-Space (INC-008)

    // Counts down the spin-up; once it is done and the nose is on the line, uses a cool-EX charge and enters
    // H-Space. Without a ready charge the ship keeps aligning until one is.
    private static void Align(SystemState sys, ShipState ship, WarpOrder warp, WarpProgress progress, double dt)
    {
        progress.SpinupLeftS = Math.Max(0, progress.SpinupLeftS - dt);
        var line = warp.Point - ship.PositionKm;
        var dir = line.Normalized(ship.Facing);
        if (progress.SpinupLeftS > 1e-9 || Vec3.Dot(ship.Facing, dir) < WarpAlignCos) return;
        var charge = Array.FindIndex(ship.ExReadyAt, t => t <= sys.Time + 1e-9);
        if (charge < 0) return;

        ship.ExReadyAt[charge] = sys.Time + ship.Hull.ExCooldownS;
        progress.InTransit = true;
        progress.FromKm = ship.PositionKm;
        progress.EntrySpeedKmS = Math.Clamp(Vec3.Dot(ship.VelocityKmS, dir), 0, ship.Hull.TopSpeedKmS);
        progress.ElapsedS = 0;
        ship.VelocityKmS = dir * progress.EntrySpeedKmS; // the actual speed, inside the frame
        ship.CasEngaged = false;
        if (ship.FlipAndBurn) EndFlip(ship);
        ship.Phase = "in_transit";
        ship.Dirty = true;
    }

    // Moves a ship through H-Space. Its C-Space position follows the in-frame distance covered; its velocity is
    // its actual speed inside the frame. At the end it drops out at the arrival point, at rest.
    private static void AdvanceTransit(ShipState ship, WarpOrder warp, WarpProgress progress, double dt)
    {
        progress.ElapsedS += dt;
        var line = warp.Point - progress.FromKm;
        var dir = line.Normalized(ship.Facing);
        var profile = TransitProfile.For(line.Length, progress.EntrySpeedKmS, ship.Hull);
        if (progress.ElapsedS >= profile.Total - 1e-9)
        {
            ship.PositionKm = warp.Point;
            ship.VelocityKmS = Vec3.Zero;
            ship.Facing = dir;
            progress.InTransit = false;
            progress.Arrived = true;
            ship.Phase = "arrived";
        }
        else
        {
            ship.PositionKm = progress.FromKm + dir * (line.Length * profile.Covered(progress.ElapsedS) / profile.DistanceKm);
            ship.VelocityKmS = dir * profile.Speed(progress.ElapsedS);
        }
        ship.Dirty = true;
    }

    /// <summary>
    /// Motion inside H-Space along a straight line: from the entry speed up at a rate to a peak, a cruise, then down
    /// to 0. Distances are in-frame km.
    /// </summary>
    private readonly record struct TransitProfile(double DistanceKm, double V0, double Peak, double Up, double Down,
        double T1, double T2, double T3)
    {
        public double Total => T1 + T2 + T3;

        public static TransitProfile For(double cSpaceKm, double entrySpeedKmS, HullSpec hull)
        {
            var d = Math.Max(cSpaceKm, 0) / HSpaceCompression;
            var a = hull.AccelerationKmS2;
            var top = hull.TopSpeedKmS;
            var v0 = Math.Clamp(entrySpeedKmS, 0, top);
            if (d < 1e-15) return new(0, 0, 0, a, a, 0, 0, 0);
            // Too fast to slow down at the hull's rate within the distance: slow evenly to 0 over it.
            if (v0 > 0 && v0 * v0 / (2 * a) >= d) return new(d, v0, v0, a, v0 * v0 / (2 * d), 0, 0, 2 * d / v0);
            var peak = Math.Min(top, Math.Sqrt((2 * a * d + v0 * v0) / 2));
            var t1 = (peak - v0) / a;
            var d1 = (peak * peak - v0 * v0) / (2 * a);
            var d3 = peak * peak / (2 * a);
            return new(d, v0, peak, a, a, t1, Math.Max(0, d - d1 - d3) / peak, peak / a);
        }

        public double Covered(double t)
        {
            if (t <= 0) return 0;
            if (t >= Total) return DistanceKm;
            if (t < T1) return V0 * t + Up * t * t / 2;
            var d1 = V0 * T1 + Up * T1 * T1 / 2;
            if (t < T1 + T2) return d1 + Peak * (t - T1);
            var tau = t - T1 - T2;
            return Math.Min(DistanceKm, d1 + Peak * T2 + Peak * tau - Down * tau * tau / 2);
        }

        public double Speed(double t)
        {
            if (t <= 0) return V0;
            if (t >= Total) return 0;
            if (t < T1) return V0 + Up * t;
            if (t < T1 + T2) return Peak;
            return Math.Max(0, Peak - Down * (t - T1 - T2));
        }
    }

    private static void EndFlip(ShipState ship)
    {
        ship.FlipAndBurn = false;
        EndAutoAlert(ship);
        ship.Dirty = true;
    }

    /// <summary>Raises the alert for an operation the ship started itself, remembering the level it was at (INC-022).</summary>
    private static void RaiseAlert(ShipState ship, Alert level)
    {
        if (ship.Alert >= level) return;
        ship.AlertBeforeAuto ??= ship.Alert;
        ship.Alert = level;
    }

    /// <summary>
    /// The operation that raised the alert has ended: back to the level before it (INC-022). If the pilot set the
    /// alert meanwhile, <see cref="ShipState.AlertBeforeAuto"/> was cleared and the pilot's choice stands.
    /// </summary>
    private static void EndAutoAlert(ShipState ship)
    {
        if (ship.AlertBeforeAuto is not { } before) return;
        ship.Alert = before;
        ship.AlertBeforeAuto = null;
    }

    // Ships with no order and no owner (derelicts) are unpowered: they drift and do not dodge.
    private static bool Powered(ShipState ship) => ship.Order is not null || ship.AccountId is not null;

    private static Vec3 Desired(SystemState sys, ShipState ship, double dt)
    {
        var order = ship.Order;
        if (order is null) return ship.VelocityKmS; // drifting
        var a = ship.Hull.ThrusterKmS2; // planned stops are paced for the positional thrusters
        var s = EffectiveSpeedKmS(ship, order);
        switch (order)
        {
            case StopOrder:
                return Vec3.Zero;
            case HoldOrder h:
                return Toward(ship.PositionKm, h.Anchor ?? ship.PositionKm, s, a);
            case GotoOrder g:
                return Toward(ship.PositionKm, g.Point, s, a);
            case KeepRangeOrder k:
            {
                if (sys.PositionOf(k.Target) is not { } t) return Vec3.Zero;
                var u = (ship.PositionKm - t).Normalized(Vec3.UnitX);
                return sys.VelocityOf(k.Target) + Toward(ship.PositionKm, t + u * k.RangeKm, s, a);
            }
            case OrbitOrder o:
                return Orbit(sys, ship, o, s, dt);
            case WarpOrder w:
                // Aligning: gain speed down the line, as far as it is clear. Dropped out: keep station at the arrival point.
                return w.Progress is { Arrived: true }
                    ? Toward(ship.PositionKm, w.Point, s, a)
                    : ClearAlongLine(sys, ship, (w.Point - ship.PositionKm).Normalized(ship.Facing) * s, a);
            case AlignOrder al:
                // Gain speed down the line and keep going (INC-014), as far as it is clear.
                return ClearAlongLine(sys, ship, (al.Direction ?? ship.Facing) * s, a);
            default:
                return Vec3.Zero;
        }
    }

    /// <summary>
    /// Lining up for a jump (INC-019): the speed down the line is limited so the ship can always stop before any
    /// body's safe space plus the drop-out margin. With a body close ahead the ship stays put and jumps from a
    /// standstill; a jump from rest is valid, it only takes longer in H-Space (project lead, 2026-12-10). Only the
    /// part of the velocity that closes on the body is limited, so a line that merely grazes a body still builds
    /// speed; the limit is stricter than collision avoidance's, so collision avoidance has nothing to do.
    /// </summary>
    private static Vec3 ClearAlongLine(SystemState sys, ShipState ship, Vec3 want, double accel)
    {
        var margin = WarpBackoffDiameters * DiameterKm(ship);
        foreach (var body in sys.Bodies)
        {
            var d = body.PositionKm - ship.PositionKm;
            var dist = d.Length;
            if (dist < 1e-12) continue;
            var closing = Vec3.Dot(want, d / dist);
            if (closing <= 0) continue;
            var gap = dist - (body.RadiusKm + ship.Hull.CollisionRadiusKm + CasMarginKm + margin);
            var allowed = ArrivalSpeed(gap, double.MaxValue, accel);
            if (closing > allowed) want -= d / dist * (closing - allowed);
        }
        return want;
    }

    /// <summary>Velocity toward a point that can always brake in time: full speed far out, easing in close.</summary>
    private static Vec3 Toward(Vec3 from, Vec3 to, double speed, double accel)
    {
        var d = to - from;
        var dist = d.Length;
        if (dist < 1e-12) return Vec3.Zero;
        return d / dist * ArrivalSpeed(dist, speed, accel);
    }

    private static double ArrivalSpeed(double dist, double speed, double accel)
    {
        var d = Math.Max(dist, 0);
        return Math.Min(speed, Math.Min(BrakeFactor * Math.Sqrt(2 * accel * d), LinearGain * d));
    }

    private static Vec3 Orbit(SystemState sys, ShipState ship, OrbitOrder o, double s, double dt)
    {
        if (sys.PositionOf(o.Target) is not { } centre) return Vec3.Zero;
        var plane = o.Plane ?? NewPlane(sys, ship, o);
        var r = o.RadiusKm;

        // Coverage: the plane's normal turns about an axis, and the axis changes once per orbit.
        plane.Normal = Rotate(plane.Normal, plane.Axis, PrecessionFactor * s / r * dt);
        plane.SinceAxisChange += dt;
        if (plane.SinceAxisChange >= 2 * Math.PI * r / Math.Max(s, 1e-9))
        {
            plane.SinceAxisChange = 0;
            plane.AxisChanges++;
            plane.Axis = Perpendicular(RandomUnit(o.Seed, plane.AxisChanges + 1), plane.Normal);
        }

        var offset = ship.PositionKm - centre;
        var u = offset.Normalized(Perpendicular(Vec3.UnitX, plane.Normal));
        var tangent = Vec3.Cross(plane.Normal, u).Normalized(Perpendicular(plane.Axis, u));
        // Inward, the approach to the orbit radius is paced for the positional thrusters, like any planned stop,
        // so the order brakes itself and collision avoidance is left for real hazards.
        var dist = offset.Length;
        var radial = dist > r
            ? -Math.Min((dist - r) * OrbitRadialGain, ArrivalSpeed(dist - r, s, ship.Hull.ThrusterKmS2))
            : Math.Min((r - dist) * OrbitRadialGain, s);
        return sys.VelocityOf(o.Target) + (tangent * s + u * radial).ClampLength(s);
    }

    /// <summary>
    /// Channel 0: limits the closing speed toward every other ship and body so the ship can always stop short.
    /// The ship knows that collision avoidance acted, never what it acted on.
    /// </summary>
    private static Vec3 AvoidCollisions(SystemState sys, ShipState ship, Vec3 want)
    {
        var a = ship.Hull.ThrusterKmS2;
        var engaged = false;

        void Clamp(Vec3 at, Vec3 velocity, double radius)
        {
            var d = at - ship.PositionKm;
            var dist = d.Length;
            if (dist < 1e-12) return;
            var dir = d / dist;
            var gap = dist - (ship.Hull.CollisionRadiusKm + radius + CasMarginKm);
            var allowed = ArrivalSpeed(gap, double.MaxValue, a);
            var closing = Vec3.Dot(want - velocity, dir);
            if (closing > allowed + 1e-12)
            {
                want -= dir * (closing - allowed);
                engaged = true;
            }
        }

        // A ship in H-Space is outside C-Space: nothing to avoid.
        foreach (var other in sys.Ships.Values)
            if (other.Id != ship.Id && !other.InTransit) Clamp(other.PositionKm, other.VelocityKmS, other.Hull.CollisionRadiusKm);
        foreach (var body in sys.Bodies)
            Clamp(body.PositionKm, Vec3.Zero, body.RadiusKm);

        if (engaged && !ship.CasEngaged) ship.CasWarnings++;
        if (engaged != ship.CasEngaged) ship.Dirty = true;
        ship.CasEngaged = engaged;
        return want;
    }

    private static void UpdatePhase(SystemState sys, ShipState ship)
    {
        var phase = ship.Order switch
        {
            StopOrder => ship.SpeedKmS < 1e-9 ? "stopped" : "stopping",
            HoldOrder => "holding",
            GotoOrder g => (g.Point - ship.PositionKm).Length < ArriveToleranceKm ? "arrived" : "transit",
            KeepRangeOrder k => sys.PositionOf(k.Target) is { } t
                && Math.Abs((ship.PositionKm - t).Length - k.RangeKm) < ArriveToleranceKm ? "at_range" : "closing",
            OrbitOrder o => sys.PositionOf(o.Target) is { } c
                && Math.Abs((ship.PositionKm - c).Length - o.RadiusKm) < OrbitingToleranceKm ? "orbiting" : "approaching",
            WarpOrder => ship.Phase, // set by Align and AdvanceTransit
            AlignOrder { Direction: { } line } => Vec3.Dot(ship.Facing, line) >= WarpAlignCos ? "aligned" : "aligning",
            _ => ship.SpeedKmS < 1e-9 ? "idle" : "drifting",
        };
        if (phase != ship.Phase)
        {
            ship.Phase = phase;
            ship.Dirty = true;
        }
    }

    // ---------------------------------------------------------------- geometry

    /// <summary>Turns <paramref name="from"/> toward <paramref name="to"/> by at most <paramref name="maxAngle"/> radians.</summary>
    private static Vec3 Turn(Vec3 from, Vec3 to, double maxAngle)
    {
        if (to.LengthSquared < 1e-24) return from;
        var target = to.Normalized(from);
        var angle = Math.Acos(Math.Clamp(Vec3.Dot(from, target), -1, 1));
        if (angle <= maxAngle) return target;
        var axis = Vec3.Cross(from, target).Normalized(Perpendicular(Vec3.UnitX, from));
        return Rotate(from, axis, maxAngle);
    }

    /// <summary>Rotates <paramref name="v"/> about a unit axis perpendicular to it.</summary>
    private static Vec3 Rotate(Vec3 v, Vec3 axis, double angle) =>
        (v * Math.Cos(angle) + Vec3.Cross(axis, v) * Math.Sin(angle)).Normalized(v);

    /// <summary>The part of <paramref name="v"/> perpendicular to unit <paramref name="n"/>, normalised.</summary>
    private static Vec3 Perpendicular(Vec3 v, Vec3 n)
    {
        var p = v - n * Vec3.Dot(v, n);
        if (p.LengthSquared > 1e-12) return p.Normalized(Vec3.UnitX);
        var other = Math.Abs(n.X) < 0.9 ? Vec3.UnitX : new Vec3(0, 1, 0);
        return (other - n * Vec3.Dot(other, n)).Normalized(Vec3.UnitX);
    }

    /// <summary>A deterministic unit vector from a seed and an index (splitmix64), uniform on the sphere.</summary>
    internal static Vec3 RandomUnit(int seed, int k)
    {
        var state = unchecked((ulong)seed * 0x9E3779B97F4A7C15UL + (ulong)k * 0xBF58476D1CE4E5B9UL + 0x94D049BB133111EBUL);
        double Next()
        {
            state = unchecked(state + 0x9E3779B97F4A7C15UL);
            var z = state;
            z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
            z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
            z ^= z >> 31;
            return (z >> 11) * (1.0 / (1UL << 53));
        }
        var zc = 2 * Next() - 1;
        var phi = 2 * Math.PI * Next();
        var rxy = Math.Sqrt(1 - zc * zc);
        return new Vec3(rxy * Math.Cos(phi), rxy * Math.Sin(phi), zc);
    }
}
