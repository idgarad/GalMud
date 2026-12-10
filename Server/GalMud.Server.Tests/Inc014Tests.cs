using System.Globalization;
using System.Text.Json;
using GalMud.Server.Simulation;
using GalMud.Server.Tests.Infrastructure;
using GalMud.Server.World;

namespace GalMud.Server.Tests;

/// <summary>INC-014 engine test (T84): ALIGN TO lines up without spinning up; a WARPTO after it still spins up.</summary>
public sealed class Inc014EngineTests
{
    private static readonly HullSpec Hull = HullSpec.Tutorial;
    private const double Dt = NavEngine.Dt;

    private static bool RunUntil(SystemState sys, double maxSeconds, Func<bool> until)
    {
        for (var i = 0; i < (int)Math.Round(maxSeconds / Dt); i++)
        {
            NavEngine.Step(sys, Dt);
            if (until()) return true;
        }
        return false;
    }

    [Fact]
    public void T84_AlignTo_LinesUpWithoutSpinningUp_ThenWarpSpinsUp()
    {
        var sys = new SystemState(1);
        var ship = new ShipState(10, 1, Hull, Vec3.Zero) { Facing = Vec3.UnitX };
        sys.Ships.Add(ship.Id, ship);
        // A point 1,000 km behind the ship: it has to turn round.
        var point = new Vec3(-1000, 0, 0);
        var target = new TargetRef(TargetKind.Point, 0, "-1000 0 0", point);

        // Nothing to align to at the ship's own position.
        var here = new ReplaceOrder("align", new AlignOrder(new TargetRef(TargetKind.Point, 0, "here", Vec3.Zero)));
        Assert.False(NavEngine.Plan(sys, ship, here).Valid);

        var align = new ReplaceOrder("align", new AlignOrder(target));
        var plan = NavEngine.Plan(sys, ship, align);
        Assert.True(plan.Valid);
        Assert.Empty(plan.Notes);
        NavEngine.Engage(sys, ship, align);
        Assert.Equal("aligning", ship.Phase);
        var line = ((AlignOrder)ship.Order!).Direction!.Value;
        Assert.True((line - new Vec3(-1, 0, 0)).Length < 1e-12, $"line {line}");

        // The saved order keeps its line and its point.
        var saved = Assert.IsType<AlignOrder>(NavOrder.FromJson(ship.Order!.ToJson()));
        Assert.Equal(line, saved.Direction);
        Assert.Equal(TargetKind.Point, saved.Target.Kind);
        Assert.Equal(point, saved.Target.PointKm);

        Assert.True(RunUntil(sys, 120, () => ship.Phase == "aligned"), $"never aligned (phase {ship.Phase})");
        var alignedAt = sys.Time;
        Assert.True(Vec3.Dot(ship.Facing, line) >= Math.Cos(5 * Math.PI / 180));

        // It keeps building speed along the line, uses no EX and never enters H-Space.
        for (var i = 0; i < (int)(20 / Dt); i++)
        {
            NavEngine.Step(sys, Dt);
            Assert.Equal("aligned", ship.Phase);
            Assert.False(ship.InTransit);
        }
        Assert.Equal(Hull.ExCharges, NavEngine.ReadyCharges(sys, ship));
        var along = Vec3.Dot(ship.VelocityKmS, line);
        Assert.True(along > 0.05, $"speed along the line {along * 1000:0.0} m/s after {sys.Time - alignedAt:0} s aligned");
        Assert.True((ship.VelocityKmS - line * along).Length < 0.01 * along, "moving off the line");

        // A WARPTO to the same point now: no turn is needed, but the EX still spins up for the full time.
        var warpPoint = NavEngine.WarpPoint(sys, ship, target, null);
        // A point has no safe radius: the warp drops out on it, less the drop-out margin toward the ship (INC-017).
        Assert.Equal((point - ship.PositionKm).Length - NavEngine.WarpBackoffDiameters * NavEngine.DiameterKm(ship),
            (warpPoint!.Value - ship.PositionKm).Length, 6);
        var warp = new ReplaceOrder("warpto", new WarpOrder(target, warpPoint!.Value, null));
        var warpPlan = NavEngine.Plan(sys, ship, warp);
        Assert.True(warpPlan.Valid);
        Assert.DoesNotContain("safe_radius_added", warpPlan.Notes);
        NavEngine.Engage(sys, ship, warp);
        var engagedAt = sys.Time;
        Assert.Equal(Hull.SpinupS, ((WarpOrder)ship.Order!).Progress!.SpinupLeftS);
        Assert.True(RunUntil(sys, Hull.SpinupS + 5, () => ship.InTransit), "never entered H-Space");
        Assert.InRange(sys.Time - engagedAt, Hull.SpinupS - Dt / 2, Hull.SpinupS + 2 * Dt);
        Assert.True(RunUntil(sys, 120, () => ship.Phase == "arrived"), "never arrived");
        Assert.True((ship.PositionKm - warpPoint!.Value).Length < NavEngine.ArriveToleranceKm, $"dropped out at {ship.PositionKm}");

        // AT on a point is measured from the point itself: no safe radius is added, only the 1 km drop-out margin (INC-017).
        ship.Order = null;
        var shortOf = NavEngine.WarpPoint(sys, ship, new TargetRef(TargetKind.Point, 0, "p", new Vec3(-500, 0, 0)), 10);
        Assert.True((shortOf!.Value - new Vec3(-511, 0, 0)).Length < 1e-6, $"AT 10 on a point: {shortOf}");
        var atPlan = NavEngine.Plan(sys, ship, new ReplaceOrder("warpto",
            new WarpOrder(new TargetRef(TargetKind.Point, 0, "p", new Vec3(-500, 0, 0)), shortOf.Value, 10)));
        Assert.DoesNotContain("safe_radius_added", atPlan.Notes);
    }
}

/// <summary>INC-014 acceptance tests (T85, T86): bookmarks, more warp targets and ALIGN TO through the server.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class Inc014Tests : GameTestBase
{
    public Inc014Tests(PostgresFixture db) : base(db) { }

    private static JsonElement Order(JsonElement reply) => reply.GetProperty("order");
    private static IEnumerable<string?> Notes(JsonElement reply) => reply.GetProperty("notes").EnumerateArray().Select(e => e.GetString());
    private static Vec3 Km(JsonElement e) => new(e[0].GetDouble(), e[1].GetDouble(), e[2].GetDouble());
    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static async Task<Vec3> WhereAsync(GameClient client)
    {
        var where = await client.SendAsync("WHERE");
        AssertOk(where);
        return Km(where.GetProperty("fix").GetProperty("km"));
    }

    private static void AssertNear(Vec3 expected, Vec3 actual, double toleranceKm = 1e-6) =>
        Assert.True((expected - actual).Length < toleranceKm, $"expected {expected}, got {actual}");

    /// <summary>
    /// A warp aimed at <paramref name="aimed"/> drops out 10 ship diameters short of it, toward the ship, scattered
    /// by up to one diameter (INC-017).
    /// </summary>
    private static void AssertDropOut(Vec3 aimed, Vec3 shipAt, Vec3 actual)
    {
        var d = 2 * HullSpec.Tutorial.CollisionRadiusKm;
        AssertNear(aimed + (shipAt - aimed).Normalized(Vec3.UnitX) * (NavEngine.WarpBackoffDiameters * d), actual, d + 1e-6);
    }

    [Fact]
    public async Task T85_Bookmarks()
    {
        var (client, name) = await RegisterAndLogonAsync();
        await using var session = client;
        var at = await WhereAsync(client);

        // BOOKMARK here, and at a bearing and range (bearing 90 is +y on the grid).
        var here = await client.SendAsync("BOOKMARK here");
        AssertOk(here);
        var hereId = here.GetProperty("bookmark").GetProperty("id").GetString()!;
        Assert.StartsWith("bookmark:", hereId);
        Assert.Equal("here", here.GetProperty("bookmark").GetProperty("name").GetString());
        AssertNear(at, Km(here.GetProperty("bookmark").GetProperty("km")));
        var ahead = await client.SendAsync("BOOKMARK ahead B90 P0 R500km");
        AssertOk(ahead);
        AssertNear(at + new Vec3(0, 500, 0), Km(ahead.GetProperty("bookmark").GetProperty("km")));
        Assert.Equal(500, ahead.GetProperty("bookmark").GetProperty("rangeKm").GetDouble(), 6);
        Assert.Equal(90, ahead.GetProperty("bookmark").GetProperty("bearing").GetDouble(), 6);
        var far = await client.SendAsync("BOOKMARK far.1 B0 P0 R1000km");
        AssertOk(far);
        var farKm = Km(far.GetProperty("bookmark").GetProperty("km"));

        // Names: unique per system ignoring case; letters first; at most 32; bearings checked.
        AssertError(await client.SendAsync("BOOKMARK HERE"), "bookmark_exists");
        foreach (var bad in new[] { "9lives", "a:b", "-x", new string('a', 33) })
            AssertError(await client.SendAsync($"BOOKMARK {bad}"), "invalid_name");
        AssertOk(await client.SendAsync($"BOOKMARK {new string('a', 32)}"));
        AssertError(await client.SendAsync("BOOKMARK x B90 P0 RMAX"), "no_limit");
        AssertError(await client.SendAsync("BOOKMARK x B90 P100 R5"), "invalid_arguments");
        AssertError(await client.SendAsync("BOOKMARK x 1 2 3"), "invalid_arguments");
        AssertError(await client.SendAsync("BOOKMARK"), "invalid_arguments");

        // BOOKMARKS: nearest first, with indexes that work as targets.
        var list = await client.SendAsync("BOOKMARKS");
        AssertOk(list);
        var marks = list.GetProperty("bookmarks").EnumerateArray().ToArray();
        Assert.Equal(new[] { "here", new string('a', 32), "ahead", "far.1" }, marks.Select(m => m.GetProperty("name").GetString()));
        var farIndex = marks[3].GetProperty("index").GetInt32();
        var farId = marks[3].GetProperty("id").GetString()!;

        // ORBIT, APPROACH and KEEP RANGE refuse a bookmark.
        AssertError(await client.SendAsync("ORBIT here AT 1km"), "invalid_target");
        AssertError(await client.SendAsync($"APPROACH {farIndex}"), "invalid_target");
        AssertError(await client.SendAsync($"KEEP RANGE {hereId} 1"), "invalid_target");

        // WARPTO a bookmark drops out at it, less the drop-out margin (INC-017); AT measures from the point, with no safe radius.
        AssertError(await client.SendAsync("WARPTO here"), "warp_too_short");
        var warp = await client.SendAsync("WARPTO far.1");
        AssertOk(warp);
        Assert.Equal("pending", warp.GetProperty("status").GetString());
        AssertDropOut(farKm, at, Km(Order(warp).GetProperty("km")));
        Assert.Contains("dropout_margin", Notes(warp));
        Assert.DoesNotContain("safe_radius_added", Notes(warp));
        var warpAt = await client.SendAsync($"WARPTO {farIndex} AT 10km");
        AssertOk(warpAt);
        AssertDropOut(farKm - new Vec3(10, 0, 0), at, Km(Order(warpAt).GetProperty("km")));
        Assert.DoesNotContain("safe_radius_added", Notes(warpAt));

        // GOTO a bookmark stops on it, or R short of it.
        var go = await client.SendAsync("GOTO ahead");
        AssertOk(go);
        AssertNear(at + new Vec3(0, 500, 0), Km(Order(go).GetProperty("km")));
        var goShort = await client.SendAsync("GOTO ahead R 5km");
        AssertOk(goShort);
        AssertNear(at + new Vec3(0, 495, 0), Km(Order(goShort).GetProperty("km")));
        Assert.Equal(5, Order(goShort).GetProperty("rangeKm").GetDouble());
        Assert.DoesNotContain("safe_radius_added", Notes(goShort));

        // ALIGN TO a bookmark by id.
        var align = await client.SendAsync($"ALIGN TO {farId}");
        AssertOk(align);
        Assert.Equal("align", Order(align).GetProperty("type").GetString());
        AssertNear(farKm, Km(Order(align).GetProperty("km")));

        // A name is looked up on Channel 1 first: a bookmark called Home does not hide the star.
        AssertOk(await client.SendAsync("BOOKMARK Home B0 P0 R200km"));
        var star = await client.SendAsync("ALIGN TO Home");
        AssertOk(star);
        Assert.Equal(JsonValueKind.Null, Order(star).GetProperty("km").ValueKind);

        // Another account sees none of them, cannot use them, and may reuse the names.
        var (other, _) = await RegisterAndLogonAsync();
        await using (other)
        {
            var none = await other.SendAsync("BOOKMARKS");
            AssertOk(none);
            Assert.Empty(none.GetProperty("bookmarks").EnumerateArray());
            AssertError(await other.SendAsync($"WARPTO {farId}"), "unknown_target");
            AssertError(await other.SendAsync("WARPTO far.1"), "unknown_target");
            AssertError(await other.SendAsync($"UNBOOKMARK {farId}"), "unknown_bookmark");
            AssertOk(await other.SendAsync("BOOKMARK here"));
        }

        // Kept in the database: a new connection lists them, and UNBOOKMARK deletes by name, id or index.
        await using (var again = await Server.ConnectAsync())
        {
            AssertOk(await again.SendAsync($"LOGON {name} {Password}"));
            var kept = await again.SendAsync("BOOKMARKS");
            Assert.Equal(5, kept.GetProperty("bookmarks").GetArrayLength());
            var gone = await again.SendAsync("UNBOOKMARK ahead");
            AssertOk(gone);
            Assert.Equal("ahead", gone.GetProperty("name").GetString());
            AssertError(await again.SendAsync("UNBOOKMARK ahead"), "unknown_bookmark");
            AssertOk(await again.SendAsync($"UNBOOKMARK {hereId}"));
            var index = kept.GetProperty("bookmarks").EnumerateArray().First(m => m.GetProperty("name").GetString() == "far.1").GetProperty("index").GetInt32();
            AssertOk(await again.SendAsync($"UNBOOKMARK {index}"));
            AssertError(await again.SendAsync("UNBOOKMARK 999"), "unknown_bookmark");
            AssertError(await again.SendAsync("WARPTO far.1"), "unknown_target");
            Assert.Equal(2, (await again.SendAsync("BOOKMARKS")).GetProperty("bookmarks").GetArrayLength());
        }

        // At most 100 bookmarks an account.
        var (full, fullName) = await RegisterAndLogonAsync();
        await using (full)
        {
            await ScalarAsync(
                """
                INSERT INTO bookmarks (account_id, system_id, name, x_km, y_km, z_km)
                SELECT a.id, s.system_id, 'b' || g, 0, 0, 0
                FROM accounts a JOIN ships s ON s.id = a.last_ship_id, generate_series(1, 99) g
                WHERE a.name = $1
                """, fullName);
            AssertOk(await full.SendAsync("BOOKMARK last"));
            AssertError(await full.SendAsync("BOOKMARK onemore"), "bookmark_limit");
        }
    }

    [Fact]
    public async Task T86_WarpToPoints_AndAlignToForms()
    {
        var (client, _) = await RegisterAndLogonAsync();
        await using var session = client;
        var at = await WhereAsync(client);

        // Grid coordinates and bearings.
        var grid = at + new Vec3(1000, 0, 0);
        var toGrid = await client.SendAsync($"WARPTO {F(grid.X)} {F(grid.Y)} {F(grid.Z)}");
        AssertOk(toGrid);
        AssertDropOut(grid, at, Km(Order(toGrid).GetProperty("km")));
        Assert.Equal(new[] { "dropout_margin" }, Notes(toGrid));
        var toBearing = await client.SendAsync("WARPTO B90 P0 R1000km");
        AssertOk(toBearing);
        AssertDropOut(at + new Vec3(0, 1000, 0), at, Km(Order(toBearing).GetProperty("km")));
        Assert.Equal("B90 P0 R1000KM", Order(toBearing).GetProperty("target").GetString());

        // The usual warp rules.
        AssertError(await client.SendAsync("WARPTO B90 P0 R100km"), "warp_too_short");
        AssertError(await client.SendAsync("WARPTO 0 0 0"), "invalid_destination"); // inside the star
        AssertError(await client.SendAsync("WARPTO B90 P0 RMAX"), "no_limit");
        AssertError(await client.SendAsync("WARPTO B90 P95 R1000"), "invalid_arguments");

        // ALIGN TO: coordinates, a bearing, an object.
        var alignGrid = await client.SendAsync("ALIGN TO 1 2 3");
        AssertOk(alignGrid);
        Assert.Equal("align", Order(alignGrid).GetProperty("type").GetString());
        AssertNear(new Vec3(1, 2, 3), Km(Order(alignGrid).GetProperty("km")));
        AssertOk(await client.SendAsync("ALIGN TO B10 P5 R10km"));
        var list = await client.SendAsync("LIST");
        var beacon = Objects(list).First(o => o.GetProperty("kind").GetString() == "beacon").GetProperty("index").GetInt32();
        AssertOk(await client.SendAsync($"ALIGN TO {beacon}"));
        AssertError(await client.SendAsync("ALIGN 4"), "invalid_arguments");
        AssertError(await client.SendAsync("ALIGN TO"), "invalid_arguments");
        AssertError(await client.SendAsync("ALIGN TO nowhere"), "unknown_target");
        AssertError(await client.SendAsync("ALIGN TO B0 P0 R0"), "invalid_destination"); // where the ship is

        // Engaged at red alert: aligning, with the line's bearing reported, and no EX used.
        AssertOk(await client.SendAsync("ALERT RED"));
        var engaged = await client.SendAsync("ALIGN TO B90 P0 R1000km");
        AssertOk(engaged);
        Assert.Equal("engaged", engaged.GetProperty("status").GetString());
        Assert.Equal(90, Order(engaged).GetProperty("bearing").GetDouble(), 6);
        Assert.Equal(0, Order(engaged).GetProperty("pitch").GetDouble(), 6);
        var course = await client.SendAsync("COURSE");
        Assert.Contains(course.GetProperty("phase").GetString(), new[] { "aligning", "aligned" });
        Assert.Equal(JsonValueKind.Null, course.GetProperty("warp").ValueKind);
        Assert.Equal(3, course.GetProperty("exCharges").GetProperty("ready").GetInt32());
    }
}
