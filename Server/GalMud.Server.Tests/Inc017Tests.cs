using GalMud.Server.Simulation;
using GalMud.Server.World;

namespace GalMud.Server.Tests;

/// <summary>
/// INC-017 engine test (T94): every warp drops out 10 ship diameters short of where it was aimed, scattered at
/// random within one diameter. Test IDs match docs/work.md.
/// </summary>
public sealed class Inc017EngineTests
{
    [Fact]
    public void T94_DropOut_BackedOffAndScattered()
    {
        var hull = HullSpec.Tutorial;
        var sys = new SystemState(1);
        var ship = new ShipState(10, 1, hull, Vec3.Zero) { Facing = Vec3.UnitX };
        sys.Ships.Add(ship.Id, ship);
        sys.Bodies.Add(new BodyState(5, new Vec3(400_000, 0, 0), 6000));
        var d = NavEngine.DiameterKm(ship);
        Assert.Equal(2 * hull.CollisionRadiusKm, d);

        var body = new TargetRef(TargetKind.Body, 5, "planet");
        var point = new TargetRef(TargetKind.Point, 0, "p", new Vec3(0, 1000, 0));
        // Aimed at: AT 0 is the safe radius; a point is the point itself. The margin is toward the ship.
        var aimedBody = new Vec3(400_000 - NavEngine.SafeRadiusKm(sys, ship, body), 0, 0);
        var aimedPoint = new Vec3(0, 1000, 0);

        // Without a seed (engine use only), exactly 10 diameters short, on the line.
        Assert.True((NavEngine.WarpPoint(sys, ship, body, 0)!.Value - (aimedBody - Vec3.UnitX * 10 * d)).Length < 1e-9);
        Assert.True((NavEngine.WarpPoint(sys, ship, point, null)!.Value - (aimedPoint - new Vec3(0, 1, 0) * 10 * d)).Length < 1e-9);

        // With a seed, as the game gives: within one diameter of that, and spread through the ball.
        foreach (var (target, aimed, dir) in new[] { (body, aimedBody, Vec3.UnitX), (point, aimedPoint, new Vec3(0, 1, 0)) })
        {
            var nominal = aimed - dir * 10 * d;
            var offsets = Enumerable.Range(0, 2000).Select(seed => NavEngine.WarpPoint(sys, ship, target, target == body ? 0 : null, seed)!.Value - nominal).ToList();
            Assert.All(offsets, o => Assert.True(o.Length <= d + 1e-12, $"scattered {o.Length / d:0.000} diameters"));
            // Every drop-out stays 9 to 11 diameters short of the aimed point.
            Assert.All(offsets, o => Assert.InRange((aimed - (nominal + o)).Length, 9 * d - 1e-9, 11 * d + 1e-9));
            // Uniform in the ball: about 1/8 of points within half a diameter, and offsets in every direction.
            var inner = offsets.Count(o => o.Length <= d / 2) / (double)offsets.Count;
            Assert.InRange(inner, 0.09, 0.16);
            Assert.InRange(offsets.Average(o => o.X), -0.05 * d, 0.05 * d);
            Assert.InRange(offsets.Average(o => o.Z), -0.05 * d, 0.05 * d);
            Assert.True(offsets.Distinct().Count() > 1990, "the scatter repeats");
            // The same seed gives the same point, so a reply can report the drop-out exactly.
            Assert.Equal(NavEngine.WarpPoint(sys, ship, target, target == body ? 0 : null, 42), NavEngine.WarpPoint(sys, ship, target, target == body ? 0 : null, 42));
        }

        // The order says so.
        var w = NavEngine.WarpPoint(sys, ship, body, 0, 7)!.Value;
        Assert.Contains("dropout_margin", NavEngine.Plan(sys, ship, new ReplaceOrder("warpto", new WarpOrder(body, w, 0))).Notes);
    }
}
