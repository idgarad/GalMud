using GalMud.Server.Simulation;
using GalMud.Server.World;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-019 engine test (T97): lining up for a jump never builds speed toward a body ahead. With one close ahead
/// the ship jumps from a standstill and the transit takes longer; collision avoidance never acts.
/// </summary>
public sealed class Inc019EngineTests
{
    private static readonly HullSpec Hull = HullSpec.Tutorial;
    private const double Dt = NavEngine.Dt;
    private static readonly Vec3 Planet = new(400_000, 0, 0);
    private const double PlanetRadiusKm = 6000;

    /// <summary>
    /// A ship parked at rest on the near (-x) side of a planet, <paramref name="clearKm"/> beyond its safe radius,
    /// nose toward it; a moon far beyond the planet (+x) and one off to the side (+y).
    /// </summary>
    private static (SystemState Sys, ShipState Ship) Parked(double clearKm)
    {
        var sys = new SystemState(1);
        var safe = PlanetRadiusKm + Hull.CollisionRadiusKm + NavEngine.CasMarginKm;
        var ship = new ShipState(10, 1, Hull, Planet - new Vec3(safe + clearKm, 0, 0)) { Facing = Vec3.UnitX };
        sys.Ships.Add(ship.Id, ship);
        sys.Bodies.Add(new BodyState(5, Planet, PlanetRadiusKm));
        sys.Bodies.Add(new BodyState(6, Planet + new Vec3(400_000, 0, 0), 1000));
        sys.Bodies.Add(new BodyState(7, ship.PositionKm + new Vec3(0, 400_000, 0), 1000));
        return (sys, ship);
    }

    private static (double EntrySpeed, double MinClear, double TransitS, double DistanceKm) Jump(SystemState sys, ShipState ship, long bodyId)
    {
        var target = new TargetRef(TargetKind.Body, bodyId, bodyId.ToString());
        var action = new ReplaceOrder("warpto", new WarpOrder(target, NavEngine.WarpPoint(sys, ship, target, 0, 1)!.Value, 0));
        Assert.True(NavEngine.Plan(sys, ship, action).Valid);
        NavEngine.Engage(sys, ship, action);

        var safe = PlanetRadiusKm + Hull.CollisionRadiusKm + NavEngine.CasMarginKm;
        double minClear = double.MaxValue, entry = -1, entered = 0, distance = 0;
        for (var i = 0; i < (int)(300 / Dt) && ship.Phase != "arrived"; i++)
        {
            NavEngine.Step(sys, Dt);
            if (!ship.InTransit) minClear = Math.Min(minClear, (ship.PositionKm - Planet).Length - safe);
            if (entry < 0 && ship.InTransit)
            {
                var progress = ((WarpOrder)ship.Order!).Progress!;
                (entry, entered, distance) = (progress.EntrySpeedKmS, sys.Time, (((WarpOrder)ship.Order!).Point - progress.FromKm).Length);
            }
        }
        Assert.Equal("arrived", ship.Phase);
        Assert.Equal(0, ship.CasWarnings);
        return (entry, minClear, sys.Time - entered, distance);
    }

    [Fact]
    public void T97_BodyAhead_JumpsFromAStandstill_WithoutCollisionAvoidance()
    {
        var margin = NavEngine.WarpBackoffDiameters * 2 * Hull.CollisionRadiusKm;

        // Parked at the drop-out margin, the moon straight through the planet: no speed toward it at all.
        var (sys, ship) = Parked(margin);
        var (entry, minClear, transit, distance) = Jump(sys, ship, 6);
        Assert.Equal(0, entry, 9);
        Assert.True(minClear >= margin - 1e-6, $"came within {minClear * 1000:0} m of the safe radius");
        // From rest the transit takes longer, as the kinematics say.
        Assert.Equal(NavEngine.TransitTimeS(distance, 0, Hull), transit, 1);
        Assert.True(transit > NavEngine.TransitTimeS(distance, Hull.TopSpeedKmS / 2, Hull) + 1);

        // Parked 5 km out: it may close in, but always stops short of the margin.
        (sys, ship) = Parked(5);
        (_, minClear, _, _) = Jump(sys, ship, 6);
        Assert.True(minClear >= margin - 1e-6, $"came within {minClear * 1000:0} m of the safe radius");

        // A clear line (off to the side): speed builds while aligning, as before.
        (sys, ship) = Parked(margin);
        (entry, _, _, _) = Jump(sys, ship, 7);
        Assert.True(entry > 0.01, $"entered H-Space at only {entry * 1000:0.0} m/s on a clear line");
    }

    [Fact]
    public void T97_AlignTo_BodyAhead_TurnsButDoesNotClose()
    {
        var margin = NavEngine.WarpBackoffDiameters * 2 * Hull.CollisionRadiusKm;
        var (sys, ship) = Parked(margin);
        var align = new ReplaceOrder("align", new AlignOrder(new TargetRef(TargetKind.Body, 6, "moon")));
        Assert.True(NavEngine.Plan(sys, ship, align).Valid);
        NavEngine.Engage(sys, ship, align);
        var start = ship.PositionKm;
        for (var i = 0; i < (int)(60 / Dt); i++) NavEngine.Step(sys, Dt);
        Assert.Equal("aligned", ship.Phase);
        Assert.True((ship.PositionKm - start).Length < 1e-6, $"moved {(ship.PositionKm - start).Length * 1000:0.000} m toward the planet");
        Assert.Equal(0, ship.CasWarnings);
    }
}
