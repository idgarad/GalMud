namespace GalMud.Server.World;

/// <summary>A position or offset in kilometres.</summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

    public double[] ToArray() => new[] { X, Y, Z };
}

/// <summary>
/// Range, bearing and pitch from an observer to a target, in the lore's B/P/R form (CX-017).
/// Bearing is measured in the system grid's X-Y plane, degrees counter-clockwise from +X, in [0, 360).
/// Pitch is elevation above that plane, degrees in [-90, 90]. Ship orientation is not modelled yet,
/// so these are grid-relative, not ship-relative.
/// </summary>
public readonly record struct Relative(double RangeKm, double Bearing, double Pitch)
{
    /// <summary>Computes the relative position of <paramref name="target"/> as seen from <paramref name="observer"/>.</summary>
    public static Relative From(Vec3 observer, Vec3 target)
    {
        var d = target - observer;
        var range = d.Length;
        if (range == 0) return new Relative(0, 0, 0);
        var bearing = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
        if (bearing < 0) bearing += 360;
        var pitch = Math.Asin(Math.Clamp(d.Z / range, -1, 1)) * 180 / Math.PI;
        return new Relative(range, bearing, pitch);
    }
}
