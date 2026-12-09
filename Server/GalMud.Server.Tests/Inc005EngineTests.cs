using GalMud.Server.Simulation;
using GalMud.Server.World;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-005 engine tests (T35-T41): the navigation engine stepped directly at 20 ticks per second of
/// simulated time, with no server or database. Test IDs match docs/work.md.
/// </summary>
public sealed class Inc005EngineTests
{
    private static readonly HullSpec Hull = HullSpec.Tutorial;
    private const double Dt = NavEngine.Dt;

    private static (SystemState Sys, ShipState Ship, ShipState Other) Scene(Vec3 shipAt, Vec3 otherAt)
    {
        var sys = new SystemState(1);
        var ship = new ShipState(10, 1, Hull, shipAt);
        var other = new ShipState(11, null, Hull, otherAt);
        sys.Ships.Add(ship.Id, ship);
        sys.Ships.Add(other.Id, other);
        return (sys, ship, other);
    }

    private static TargetRef OtherRef => new(TargetKind.Ship, 11, "1");

    private static void Order(SystemState sys, ShipState ship, PendingAction action)
    {
        Assert.True(NavEngine.Plan(sys, ship, action).Valid, $"plan refused {action}");
        NavEngine.Engage(sys, ship, action);
    }

    /// <summary>Steps for <paramref name="seconds"/> of simulated time, calling <paramref name="each"/> after every tick.</summary>
    private static void Run(SystemState sys, double seconds, Action? each = null)
    {
        var ticks = (int)Math.Round(seconds / Dt);
        for (var i = 0; i < ticks; i++)
        {
            NavEngine.Step(sys, Dt);
            each?.Invoke();
        }
    }

    private static double Range(ShipState a, ShipState b) => (a.PositionKm - b.PositionKm).Length;

    [Fact]
    public void T35_Orbit_SettlesAtRadiusAndSpeed()
    {
        var (sys, ship, other) = Scene(new Vec3(20, 0, 0), Vec3.Zero);
        Order(sys, ship, new ReplaceOrder("orbit", new OrbitOrder(OtherRef, 12, Seed: 7) { SpeedMs = 100 }));

        Run(sys, 600);
        var worst = 0.0;
        var speeds = new List<double>();
        Run(sys, 300, () =>
        {
            worst = Math.Max(worst, Math.Abs(Range(ship, other) - 12));
            speeds.Add(ship.SpeedKmS * 1000);
        });

        Assert.True(worst < 0.15, $"radius error up to {worst:0.000} km");
        Assert.InRange(speeds.Min(), 98, 102);
        Assert.InRange(speeds.Max(), 98, 102);
        Assert.Equal("orbiting", ship.Phase);
        Assert.Equal(0, ship.HullStress);
        // Found in INC-006: the approach to the radius must brake itself, not leave it to collision avoidance.
        Assert.Equal(0, ship.CasWarnings);
    }

    [Fact]
    public void T36_CoverageOrbit_ReachesEverySide()
    {
        var (sys, ship, other) = Scene(new Vec3(12, 0, 0), Vec3.Zero);
        Order(sys, ship, new ReplaceOrder("orbit", new OrbitOrder(OtherRef, 12, Seed: 3) { SpeedMs = 100 }));

        var period = 2 * Math.PI * 12 / 0.1;
        double minX = 1, maxX = -1, minY = 1, maxY = -1, minZ = 1, maxZ = -1;
        Run(sys, 10 * period, () =>
        {
            var u = (ship.PositionKm - other.PositionKm).Normalized(Vec3.UnitX);
            minX = Math.Min(minX, u.X); maxX = Math.Max(maxX, u.X);
            minY = Math.Min(minY, u.Y); maxY = Math.Max(maxY, u.Y);
            minZ = Math.Min(minZ, u.Z); maxZ = Math.Max(maxZ, u.Z);
        });

        foreach (var (lo, hi, axis) in new[] { (minX, maxX, "x"), (minY, maxY, "y"), (minZ, maxZ, "z") })
        {
            Assert.True(lo < -0.5, $"never well below the target on {axis} (min {lo:0.00})");
            Assert.True(hi > 0.5, $"never well above the target on {axis} (max {hi:0.00})");
        }
    }

    [Fact]
    public void T37_Goto_ArrivesAndHolds_HoldReturnsToAnchor()
    {
        var (sys, ship, _) = Scene(Vec3.Zero, new Vec3(0, 500, 0));
        var point = new Vec3(5, 0, 0);
        Order(sys, ship, new ReplaceOrder("goto", new GotoOrder(point, "grid")));
        // The arrival is paced for the positional thrusters: about 4 minutes for 5 km.
        Run(sys, 300);
        Assert.True((ship.PositionKm - point).Length < 0.01, $"ended {(ship.PositionKm - point).Length * 1000:0} m from the point");
        Assert.True(ship.SpeedKmS * 1000 < 1, $"still moving at {ship.SpeedKmS * 1000:0.0} m/s");
        Assert.Equal("arrived", ship.Phase);

        // HOLD keeps station where it took effect, even after a push.
        Order(sys, ship, new ReplaceOrder("hold", new HoldOrder(null)));
        var anchor = ship.PositionKm;
        ship.VelocityKmS = new Vec3(0, 0.05, 0);
        // INC-007: a hold is not an emergency, so it brakes on the thrusters (about 100 s and 2.5 km), then returns.
        Run(sys, 500);
        Assert.True((ship.PositionKm - anchor).Length < 0.01, $"drifted {(ship.PositionKm - anchor).Length * 1000:0} m from the anchor");
    }

    [Fact]
    public void T38_CollisionAvoidance_NeverLetsShipsTouch()
    {
        // The other ship sits exactly on the straight path to the destination.
        var (sys, ship, other) = Scene(Vec3.Zero, new Vec3(10, 0, 0));
        Order(sys, ship, new ReplaceOrder("goto", new GotoOrder(new Vec3(20, 0, 0), "grid")));

        var closest = double.MaxValue;
        Run(sys, 400, () => closest = Math.Min(closest, Range(ship, other)));

        var touching = 2 * Hull.CollisionRadiusKm;
        Assert.True(closest > touching + NavEngine.CasMarginKm / 2, $"closest approach {closest * 1000:0} m");
        Assert.True(ship.CasWarnings >= 1, "collision avoidance never reported engaging");
    }

    [Fact]
    public void T39_Speed_CappedWithoutOverride_StressWithOverride()
    {
        var (sys, ship, _) = Scene(Vec3.Zero, new Vec3(0, 500, 0));
        var far = new Vec3(1000, 0, 0);

        Order(sys, ship, new ReplaceOrder("goto", new GotoOrder(far, "grid") { SpeedMs = 400 }));
        Assert.Contains("speed_capped_at_top_speed", NavEngine.Plan(sys, ship, new ReplaceOrder("goto", new GotoOrder(far, "grid") { SpeedMs = 400 })).Notes);
        Run(sys, 120);
        Assert.InRange(ship.SpeedKmS * 1000, 299, 300.5);
        Assert.Equal(0, ship.HullStress);

        Order(sys, ship, new ChangeSpeed("speed", 400, Override: true));
        Run(sys, 60);
        Assert.InRange(ship.SpeedKmS * 1000, 399, 400.5);
        var stress = ship.HullStress;
        Assert.True(stress > 0, "no hull stress above top speed");
        Run(sys, 10);
        Assert.True(ship.HullStress > stress, "hull stress stopped growing above top speed");
    }

    [Fact]
    public void T40_AllStop_BringsShipToRest()
    {
        var (sys, ship, _) = Scene(Vec3.Zero, new Vec3(0, 500, 0));
        ship.VelocityKmS = new Vec3(0.3, 0, 0);
        Order(sys, ship, new ReplaceOrder("all stop", new StopOrder()));
        // INC-007: ALL STOP brakes on the positional thrusters only (no flip), down from 300 m/s.
        Run(sys, 0.3 / Hull.ThrusterKmS2 + 5);
        Assert.True(ship.SpeedKmS < 1e-6, $"still moving at {ship.SpeedKmS * 1000:0.000} m/s");
        Assert.Equal("stopped", ship.Phase);
    }

    [Fact]
    public void T49_Braking_ThrustersForPlannedStops_FlipAndBurnWhenCollisionDataDemands()
    {
        Assert.Equal(Hull.AccelerationMs2 / 10, Hull.ThrusterMs2);

        // A planned arrival brakes on the positional thrusters: the ship never turns its back on the
        // destination, arrives without overshooting, and stays at green alert.
        var (sys, ship, _) = Scene(Vec3.Zero, new Vec3(0, 500, 0));
        var point = new Vec3(40, 0, 0);
        double overshoot = 0, minFacingX = 1;
        Order(sys, ship, new ReplaceOrder("goto", new GotoOrder(point, "grid")));
        Run(sys, 900, () =>
        {
            overshoot = Math.Max(overshoot, ship.PositionKm.X - point.X);
            minFacingX = Math.Min(minFacingX, ship.Facing.X);
        });
        Assert.Equal("arrived", ship.Phase);
        Assert.True(overshoot < 0.01, $"overshot by {overshoot * 1000:0} m");
        Assert.True(minFacingX > 0.99, $"turned away from the destination (facing x down to {minFacingX:0.00})");
        Assert.Equal(Alert.Green, ship.Alert);
        Assert.False(ship.FlipAndBurn);

        // Far ahead of an obstacle at top speed (a thruster stop from 300 m/s is paced over about 250 km),
        // collision avoidance has room to brake on the thrusters: no flip.
        var (sys2, cruiser, wall) = Scene(Vec3.Zero, new Vec3(400, 0, 0));
        cruiser.VelocityKmS = new Vec3(0.3, 0, 0);
        Order(sys2, cruiser, new ReplaceOrder("goto", new GotoOrder(new Vec3(600, 0, 0), "grid") { SpeedMs = 300 }));
        var closest = double.MaxValue;
        minFacingX = 1;
        Run(sys2, 2500, () =>
        {
            closest = Math.Min(closest, Range(cruiser, wall));
            minFacingX = Math.Min(minFacingX, cruiser.Facing.X);
        });
        Assert.True(cruiser.CasWarnings >= 1, "collision avoidance never engaged");
        Assert.True(closest > 2 * Hull.CollisionRadiusKm + NavEngine.CasMarginKm / 2, $"closest approach {closest * 1000:0} m");
        Assert.True(minFacingX > 0.99, "flipped although the thrusters had room to stop");
        Assert.Equal(Alert.Green, cruiser.Alert);

        // 25 km short of a ship dead ahead at top speed, the thrusters alone would need 90 km: collision avoidance
        // flips and burns, stops short, and the ship goes to yellow alert as soon as the flip starts.
        var (sys3, runner, other) = Scene(Vec3.Zero, new Vec3(25, 0, 0));
        runner.VelocityKmS = new Vec3(0.3, 0, 0);
        Order(sys3, runner, new ReplaceOrder("goto", new GotoOrder(new Vec3(50, 0, 0), "grid") { SpeedMs = 300 }));
        NavEngine.Step(sys3, Dt);
        Assert.True(runner.FlipAndBurn, "did not flip and burn");
        Assert.Equal(Alert.Yellow, runner.Alert);
        closest = double.MaxValue;
        var flipped = false;
        Run(sys3, 300, () =>
        {
            closest = Math.Min(closest, Range(runner, other));
            flipped |= runner.Facing.X < -0.9;
        });
        Assert.True(flipped, "never turned to burn against the motion");
        Assert.True(closest > 2 * Hull.CollisionRadiusKm + NavEngine.CasMarginKm / 2, $"closest approach {closest * 1000:0} m");

        // Before the flip completes only the thrusters brake; red alert is not lowered to yellow.
        // (INC-007: only an emergency stop flips outside collision avoidance.)
        var (sys4, stopper, _) = Scene(Vec3.Zero, new Vec3(0, 500, 0));
        stopper.VelocityKmS = new Vec3(0.3, 0, 0);
        stopper.Alert = Alert.Red;
        Order(sys4, stopper, new ReplaceOrder("emergency stop", new StopOrder { Emergency = true }));
        Run(sys4, 10);
        Assert.True(stopper.FlipAndBurn);
        Assert.InRange(stopper.SpeedKmS * 1000, 300 - 10 * Hull.ThrusterMs2 - 0.1, 300 - 10 * Hull.ThrusterMs2 + 0.1);
        Assert.Equal(Alert.Red, stopper.Alert);
    }

    [Fact]
    public void T41_Plan_RefusesDestinationsInsideObstacles()
    {
        var (sys, ship, _) = Scene(new Vec3(20, 0, 0), Vec3.Zero);
        sys.Bodies.Add(new BodyState(5, new Vec3(0, 1000, 0), 100));

        Assert.False(NavEngine.Plan(sys, ship, new ReplaceOrder("orbit", new OrbitOrder(OtherRef, 0.01, 1))).Valid);
        Assert.False(NavEngine.Plan(sys, ship, new ReplaceOrder("goto", new GotoOrder(new Vec3(0, 1000, 50), "grid"))).Valid);
        Assert.True(NavEngine.Plan(sys, ship, new ReplaceOrder("orbit", new OrbitOrder(OtherRef, 12, 1))).Valid);
    }
}
