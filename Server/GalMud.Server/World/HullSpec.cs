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
    double ThrusterMs2,
    double TurnRateDegS,
    double CollisionRadiusKm,
    double LidarComplexity,
    double SpinupS = 10,
    int ExCharges = 3,
    double ExCooldownS = 180)
{
    public double TopSpeedKmS => TopSpeedMs / 1000;
    public double AccelerationKmS2 => AccelerationMs2 / 1000;
    /// <summary>
    /// What the positional thrusters give, in any direction, without turning the ship. The main drive
    /// (<see cref="AccelerationMs2"/>) pushes only along the ship's facing.
    /// </summary>
    public double ThrusterKmS2 => ThrusterMs2 / 1000;
    public double TurnRateRadS => TurnRateDegS * Math.PI / 180;

    // H-Space (INC-008): SpinupS is how long the EX takes to reach operating temperature before a phase jump;
    // the hull carries ExCharges of cool EX, each unusable for ExCooldownS after a jump (product.md, Piloting).

    /// <summary>The tutorial hull's placeholder values (Schema002.sql to Schema005.sql). For tests that need no database.</summary>
    public static readonly HullSpec Tutorial = new("tutorial", "Tutorial Vessel", 300, 5, 0.5, 10, 0.05, 0.10);
}
