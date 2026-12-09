using GalMud.Server.World;

namespace GalMud.Server.Simulation;

/// <summary>Result of planning an order: whether it can be flown, and notes such as a capped speed.</summary>
public sealed record PlanResult(bool Valid, IReadOnlyList<string> Notes)
{
    public static readonly PlanResult Invalid = new(false, Array.Empty<string>());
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
    /// <summary>How close counts as arrived at a point or range.</summary>
    public const double ArriveToleranceKm = 0.01;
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
            case ReplaceOrder r:
                if (!Valid(sys, ship, r.Order)) return PlanResult.Invalid;
                SpeedNotes(ship, r.Order, notes);
                return new PlanResult(true, notes);

            case ChangeSpeed c:
                if (ship.Order is null or StopOrder) return PlanResult.Invalid;
                if (c.SpeedMs <= 0) return PlanResult.Invalid;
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
            _ => false,
        };
    }

    private static bool TargetUsable(SystemState sys, ShipState ship, TargetRef target, double rangeKm)
    {
        if (target.Kind == TargetKind.Ship && target.Id == ship.Id) return false;
        if (sys.PositionOf(target) is null) return false;
        return rangeKm >= sys.RadiusOf(target) + ship.Hull.CollisionRadiusKm + CasMarginKm;
    }

    private static void SpeedNotes(ShipState ship, NavOrder order, List<string> notes)
    {
        if (order.SpeedMs is not { } ms) return;
        var top = ship.Hull.TopSpeedKmS;
        var s = ms / 1000;
        if (!order.Override && s > top) notes.Add("speed_capped_at_top_speed");
        else if (order.Override && s > top * OverrideMaxFactor) notes.Add("speed_capped_at_override_limit");
        if (order is OrbitOrder o && s > OrbitSpeedLimit(ship, o.RadiusKm)) notes.Add("orbit_speed_limited_by_acceleration");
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

    /// <summary>How far off a target APPROACH and GOTO stop when no range is given: 1 km clear of collision avoidance.</summary>
    public static double DefaultStandoffKm(SystemState sys, ShipState ship, TargetRef target) =>
        sys.RadiusOf(target) + ship.Hull.CollisionRadiusKm + CasMarginKm + 1.0;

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
            case ReplaceOrder r:
                ship.Order = r.Order;
                break;
            case ChangeSpeed c when ship.Order is not null:
                ship.Order = ship.Order with { SpeedMs = c.SpeedMs, Override = c.Override };
                break;
        }
        ship.Pending = null;
        ship.Phase = InitialPhase(ship.Order);
        ship.Dirty = true;
    }

    private static string InitialPhase(NavOrder? order) => order switch
    {
        StopOrder => "stopping",
        HoldOrder => "holding",
        GotoOrder => "transit",
        KeepRangeOrder => "closing",
        OrbitOrder => "approaching",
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
            var want = Desired(sys, ship, dt);
            desired[ship.Id] = Powered(ship) ? AvoidCollisions(sys, ship, want) : want;
        }

        foreach (var ship in sys.Ships.Values)
        {
            var (dv, point) = Thrust(ship, desired[ship.Id] - ship.VelocityKmS, dt);
            ship.VelocityKmS += dv;
            ship.Facing = Turn(ship.Facing, point, ship.Hull.TurnRateRadS * dt);

            var top = ship.Hull.TopSpeedKmS;
            var speed = ship.SpeedKmS;
            if (speed > top * (1 + 1e-9)) ship.HullStress += (speed / top - 1) * dt;

            ship.PositionKm += ship.VelocityKmS * dt;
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
            if (ship.Alert == Alert.Green) ship.Alert = Alert.Yellow;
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

    private static void EndFlip(ShipState ship)
    {
        ship.FlipAndBurn = false;
        ship.Dirty = true;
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
            default:
                return Vec3.Zero;
        }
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

        foreach (var other in sys.Ships.Values)
            if (other.Id != ship.Id) Clamp(other.PositionKm, other.VelocityKmS, other.Hull.CollisionRadiusKm);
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
