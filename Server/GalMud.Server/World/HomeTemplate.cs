namespace GalMud.Server.World;

/// <summary>
/// The starting layout of every account's home system (docs/product.md, "Home system").
/// Positions are km in the star-centred frame. Bodies are static in INC-001; orbital motion is
/// not simulated yet. Distances are placeholder values (ASSUMPTION) chosen to be plausible:
/// planet at 1 AU, moon at the Earth-Moon distance, station in a 500 km orbit over the moon.
/// </summary>
public static class HomeTemplate
{
    public const string SystemName = "Home";

    /// <summary>Distance at which a new tutorial ship spawns from the derelict (docs/product.md, tutorial opening).</summary>
    public const double SpawnRangeKm = 20.0;

    public static readonly Vec3 Star = new(0, 0, 0);
    public const double StarRadiusKm = 696_000;

    public static readonly Vec3 Planet = new(149_597_870.7, 0, 0);
    public const double PlanetRadiusKm = 6_371;

    public static readonly Vec3 Moon = Planet + new Vec3(384_400, 0, 0);
    public const double MoonRadiusKm = 1_737;

    public static readonly Vec3 Station = Moon + new Vec3(0, MoonRadiusKm + 500, 0);
    public const double StationRadiusKm = 1;

    public static readonly Vec3 GateA = Planet + new Vec3(0, 100_000, 0);
    public static readonly Vec3 GateB = Planet + new Vec3(0, -100_000, 0);
    public const double GateRadiusKm = 0.5;

    /// <summary>The broken-down tutorial ship, 10,000 km off the station.</summary>
    public static readonly Vec3 Derelict = Station + new Vec3(0, 0, 10_000);

    /// <summary>Where the player's tutorial ship starts.</summary>
    public static readonly Vec3 Spawn = Derelict + new Vec3(SpawnRangeKm, 0, 0);
}
