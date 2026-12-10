using GalMud.Server.Simulation;
using GalMud.Server.World;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-008 engine tests (T63-T65): WARPTO, an H-Space transit to an object. The engine is stepped directly at
/// 20 ticks per second of simulated time. Test IDs match docs/work.md.
/// </summary>
public sealed class Inc008EngineTests
{
    private static readonly HullSpec Hull = HullSpec.Tutorial;
    private const double Dt = NavEngine.Dt;
    private const double AuKm = 149_597_870.7;

    /// <summary>A ship at the origin, at rest, and bodies 400,000 km away along +x, +y and -x.</summary>
    private static (SystemState Sys, ShipState Ship) Scene(Vec3? facing = null)
    {
        var sys = new SystemState(1);
        var ship = new ShipState(10, 1, Hull, Vec3.Zero) { Facing = facing ?? Vec3.UnitX };
        sys.Ships.Add(ship.Id, ship);
        sys.Bodies.Add(new BodyState(5, new Vec3(400_000, 0, 0), 6000));
        sys.Bodies.Add(new BodyState(6, new Vec3(0, 400_000, 0), 6000));
        sys.Bodies.Add(new BodyState(7, new Vec3(-400_000, 0, 0), 6000));
        return (sys, ship);
    }

    private static TargetRef Body(long id) => new(TargetKind.Body, id, id.ToString());

    private static WarpOrder Warp(SystemState sys, ShipState ship, long bodyId, double? atKm = null)
    {
        var point = NavEngine.WarpPoint(sys, ship, Body(bodyId), atKm);
        Assert.NotNull(point);
        return new WarpOrder(Body(bodyId), point!.Value, atKm);
    }

    private static PlanResult Order(SystemState sys, ShipState ship, NavOrder order)
    {
        var action = new ReplaceOrder(order.Type, order);
        var plan = NavEngine.Plan(sys, ship, action);
        if (plan.Valid) NavEngine.Engage(sys, ship, action);
        return plan;
    }

    /// <summary>Steps until <paramref name="until"/> holds or <paramref name="maxSeconds"/> pass; returns whether it held.</summary>
    private static bool RunUntil(SystemState sys, double maxSeconds, Func<bool> until, Action? each = null)
    {
        var ticks = (int)Math.Round(maxSeconds / Dt);
        for (var i = 0; i < ticks; i++)
        {
            NavEngine.Step(sys, Dt);
            each?.Invoke();
            if (until()) return true;
        }
        return false;
    }

    /// <summary>Warps to a body and returns when it has dropped out.</summary>
    private static void WarpAndArrive(SystemState sys, ShipState ship, long bodyId)
    {
        Assert.True(Order(sys, ship, Warp(sys, ship, bodyId)).Valid, "warp refused");
        Assert.True(RunUntil(sys, 120, () => ship.Phase == "arrived"), "never arrived");
    }

    [Fact]
    public void T63_Warp_AlignsSpinsUpTransitsAndDropsOutAtStandoff()
    {
        // The nose starts on the line, so only the spin-up holds the jump back.
        var (sys, ship) = Scene();
        var order = Warp(sys, ship, 5);
        // The default 1 km beyond the safe radius, plus the drop-out margin of 10 ship diameters (INC-017).
        var standoff = 6000 + Hull.CollisionRadiusKm + NavEngine.CasMarginKm + 1.0 + 20 * Hull.CollisionRadiusKm;
        Assert.True((order.Point - new Vec3(400_000 - standoff, 0, 0)).Length < 1e-6, $"arrival point {order.Point}");
        Assert.True(Order(sys, ship, order).Valid);
        Assert.Equal("aligning", ship.Phase);
        Assert.Equal(3, NavEngine.ReadyCharges(sys, ship));

        double? entered = null, dropped = null;
        double entrySpeed = 0, distance = 0, alignCos = 0;
        var line = Vec3.UnitX;
        RunUntil(sys, 120, () => dropped is not null, () =>
        {
            if (entered is null && ship.InTransit)
            {
                entered = sys.Time;
                alignCos = Vec3.Dot(ship.Facing, line);
                var progress = ((WarpOrder)ship.Order!).Progress!;
                entrySpeed = progress.EntrySpeedKmS;
                distance = (order.Point - progress.FromKm).Length;
                Assert.Equal(2, NavEngine.ReadyCharges(sys, ship));
                Assert.Equal("in_transit", ship.Phase);
            }
            else if (entered is not null && dropped is null && !ship.InTransit)
            {
                dropped = sys.Time;
            }
        });

        Assert.NotNull(entered);
        Assert.NotNull(dropped);
        Assert.True(entered >= Hull.SpinupS - 1e-9, $"entered H-Space after {entered:0.00} s, before the spin-up ended");
        Assert.True(alignCos >= Math.Cos(5 * Math.PI / 180), $"entered {Math.Acos(alignCos) * 180 / Math.PI:0.0}° off the line");
        Assert.True(entrySpeed > 0, "gained no speed along the line while aligning");
        var expected = NavEngine.TransitTimeS(distance, entrySpeed, Hull);
        Assert.True(Math.Abs(dropped!.Value - entered!.Value - expected) <= Dt + 1e-9,
            $"transit took {dropped - entered:0.000} s, expected {expected:0.000} s");

        Assert.True((ship.PositionKm - order.Point).Length < NavEngine.ArriveToleranceKm, "did not drop out at the arrival point");
        Assert.True(ship.SpeedKmS < 1e-9, $"dropped out moving at {ship.SpeedKmS * 1000:0.000} m/s");
        Assert.Equal("arrived", ship.Phase);

        // It keeps station there, and the charge recovers on its own cooldown.
        RunUntil(sys, Hull.ExCooldownS - (sys.Time - entered.Value) - 1, () => false);
        Assert.True((ship.PositionKm - order.Point).Length < NavEngine.ArriveToleranceKm, "drifted off the arrival point");
        Assert.Equal(2, NavEngine.ReadyCharges(sys, ship));
        RunUntil(sys, 1.5, () => false);
        Assert.Equal(3, NavEngine.ReadyCharges(sys, ship));

        // With the nose pointing away, the ship turns (18 s at 10°/s) and enters only once it is on the line.
        var (sys2, turner) = Scene(facing: new Vec3(-1, 0, 0));
        Assert.True(Order(sys2, turner, Warp(sys2, turner, 5)).Valid);
        double cosAtEntry = -1;
        Assert.True(RunUntil(sys2, 60, () => turner.InTransit), "never entered H-Space");
        cosAtEntry = Vec3.Dot(turner.Facing, Vec3.UnitX);
        Assert.True(cosAtEntry >= Math.Cos(5 * Math.PI / 180), $"entered {Math.Acos(cosAtEntry) * 180 / Math.PI:0.0}° off the line");
        Assert.True(sys2.Time >= 175 / Hull.TurnRateDegS, $"entered after {sys2.Time:0.0} s, before it could have turned");
    }

    [Fact]
    public void T64_TransitTime_FollowsTheKinematicsInsideHSpace()
    {
        Assert.Equal(1.25e7, NavEngine.HSpaceCompression);
        // 400,000 km is 32 m inside H-Space.
        Assert.InRange(NavEngine.TransitTimeS(400_000, 0, Hull), 5.0, 5.1);
        Assert.InRange(NavEngine.TransitTimeS(400_000, 0.3, Hull), 0.21, 0.22);
        // 1 AU is about 12 km inside H-Space: from rest the ship never reaches top speed; at speed it cruises.
        Assert.InRange(NavEngine.TransitTimeS(AuKm, 0, Hull), 97, 99);
        Assert.InRange(NavEngine.TransitTimeS(AuKm, 0.3, Hull), 69, 71);
        // Moving away from the destination counts as entering at rest.
        Assert.Equal(NavEngine.TransitTimeS(AuKm, 0, Hull), NavEngine.TransitTimeS(AuKm, -0.1, Hull));
    }

    [Fact]
    public void T65_Charges_Cancelling_AndLeavingCSpace()
    {
        // Three warps use the three charges; a fourth is refused until the first cooldown ends.
        var (sys, ship) = Scene();
        WarpAndArrive(sys, ship, 5);
        var firstEntry = sys.Time - 10; // about when the first charge went (spin-up plus a short transit before it)
        WarpAndArrive(sys, ship, 6);
        WarpAndArrive(sys, ship, 7);
        Assert.Equal(0, NavEngine.ReadyCharges(sys, ship));
        var refused = Order(sys, ship, Warp(sys, ship, 5));
        Assert.False(refused.Valid);
        Assert.Equal("no_ex_charge", refused.Code);
        Assert.NotNull(refused.ReadyInS);
        Assert.InRange(refused.ReadyInS!.Value, 0.01, Hull.ExCooldownS);
        RunUntil(sys, refused.ReadyInS.Value + Dt, () => false);
        Assert.Equal(1, NavEngine.ReadyCharges(sys, ship));
        Assert.True(Order(sys, ship, Warp(sys, ship, 5)).Valid);
        Assert.True(sys.Time - firstEntry <= Hull.ExCooldownS + 30, "charges took far longer than their cooldown");

        // Too short, and inside the target, are refused with their own reasons.
        var (sys2, near) = Scene();
        near.PositionKm = new Vec3(400_000 - 6000 - 100, 0, 0);
        var tooShort = Order(sys2, near, Warp(sys2, near, 5));
        Assert.Equal("warp_too_short", tooShort.Code);
        // AT is from the object's safe radius (INC-010): the nav computer adds it, and says so. Even 1 m is clear.
        var (sys3, ship3) = Scene();
        var close = Order(sys3, ship3, Warp(sys3, ship3, 5, atKm: 0.001));
        Assert.True(close.Valid);
        var (sys3b, ship3b) = Scene();
        var surface = Warp(sys3b, ship3b, 5, atKm: 100);
        Assert.Equal(6000 + Hull.CollisionRadiusKm + NavEngine.CasMarginKm + 100 + 20 * Hull.CollisionRadiusKm, (surface.Point - new Vec3(400_000, 0, 0)).Length, 6);
        var plan = Order(sys3b, ship3b, surface);
        Assert.True(plan.Valid);
        Assert.Contains("safe_radius_added", plan.Notes);
        Assert.DoesNotContain("safe_radius_added", NavEngine.Plan(sys3b, ship3b, new ReplaceOrder("warpto", Warp(sys3b, ship3b, 7))).Notes);

        // A new order while aligning cancels the warp, and no charge is used.
        var (sys4, ship4) = Scene();
        Assert.True(Order(sys4, ship4, Warp(sys4, ship4, 5)).Valid);
        RunUntil(sys4, 2, () => false);
        Assert.True(Order(sys4, ship4, new HoldOrder(null)).Valid);
        var everInTransit = false;
        RunUntil(sys4, 30, () => false, () => everInTransit |= ship4.InTransit);
        Assert.False(everInTransit, "entered H-Space after the warp was replaced");
        Assert.Equal(3, NavEngine.ReadyCharges(sys4, ship4));

        // A ship in transit is outside C-Space: a powered ship it passes does not dodge it.
        var (sys5, warper) = Scene();
        WarpAndArrive(sys5, warper, 6); // somewhere to start from; leaves a used charge, which does not matter
        Assert.True(Order(sys5, warper, Warp(sys5, warper, 5)).Valid);
        Assert.True(RunUntil(sys5, 60, () => warper.InTransit), "never entered H-Space");
        var parked = new ShipState(11, 2, Hull, warper.PositionKm + new Vec3(0.35, 0, 0));
        sys5.Ships.Add(parked.Id, parked);
        warper.VelocityKmS = (parked.PositionKm - warper.PositionKm).Normalized(Vec3.UnitX) * 0.3;
        NavEngine.Step(sys5, Dt);
        Assert.False(parked.CasEngaged, "collision avoidance acted on a ship in H-Space");
        Assert.False(warper.CasEngaged);
    }
}
