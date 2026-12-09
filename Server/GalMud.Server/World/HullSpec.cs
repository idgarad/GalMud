namespace GalMud.Server.World;

/// <summary>
/// Static performance of a hull (product.md, Piloting): computed from the hull's engineering when it is
/// defined and stored in the <c>hulls</c> table. The simulation reads these values; it never derives them.
/// </summary>
public sealed record HullSpec(
    string Id,
    string Name,
    double TopSpeedMs,
    double AccelerationMs2,
    double TurnRateDegS,
    double CollisionRadiusKm,
    double LidarComplexity)
{
    public double TopSpeedKmS => TopSpeedMs / 1000;
    public double AccelerationKmS2 => AccelerationMs2 / 1000;
    public double TurnRateRadS => TurnRateDegS * Math.PI / 180;

    /// <summary>The tutorial hull's placeholder values (Schema002.sql). For tests that need no database.</summary>
    public static readonly HullSpec Tutorial = new("tutorial", "Tutorial Vessel", 300, 5, 10, 0.05, 0.10);
}
