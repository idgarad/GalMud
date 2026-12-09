namespace GalMud.Server.World;

/// <summary>A position or offset in kilometres.</summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);
    public static Vec3 operator *(Vec3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public static Vec3 operator *(double k, Vec3 a) => a * k;
    public static Vec3 operator /(Vec3 a, double k) => new(a.X / k, a.Y / k, a.Z / k);

    public static readonly Vec3 Zero = new(0, 0, 0);
    public static readonly Vec3 UnitX = new(1, 0, 0);

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public double LengthSquared => X * X + Y * Y + Z * Z;

    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// <summary>The unit vector in this direction, or <paramref name="fallback"/> for a zero vector.</summary>
    public Vec3 Normalized(Vec3 fallback)
    {
        var len = Length;
        return len > 1e-12 ? this / len : fallback;
    }

    /// <summary>This vector shortened to at most <paramref name="max"/> long.</summary>
    public Vec3 ClampLength(double max)
    {
        var len = Length;
        return len > max && len > 0 ? this * (max / len) : this;
    }

    /// <summary>Unit vector for a bearing and pitch in degrees (the B/P of CX-017; see <see cref="Relative"/>).</summary>
    public static Vec3 FromBearingPitch(double bearingDeg, double pitchDeg)
    {
        var b = bearingDeg * Math.PI / 180;
        var p = pitchDeg * Math.PI / 180;
        return new Vec3(Math.Cos(p) * Math.Cos(b), Math.Cos(p) * Math.Sin(b), Math.Sin(p));
    }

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
