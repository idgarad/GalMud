namespace GalMud.Server.World;

/// <summary>
/// Sensor performance. Working assumptions recorded in docs/product.md ("Sensor ranges"); they will
/// become per-hull and per-module values once sensors are designed.
/// </summary>
public static class Sensors
{
    /// <summary>Best-case passive range: the combined result of several sensors. Inclusive.</summary>
    public const double PassiveRangeKm = 100.0;
}

/// <summary>
/// A ship found by a passive scan. <see cref="ShipId"/> is the server's own reference and must never
/// be sent to a client: a passive scan establishes presence only, not identity.
/// </summary>
public sealed record PassiveContact(long ShipId, Vec3 PositionKm);
