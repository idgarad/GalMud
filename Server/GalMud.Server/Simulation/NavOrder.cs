using System.Text.Json;
using System.Text.Json.Serialization;
using GalMud.Server.World;

namespace GalMud.Server.Simulation;

/// <summary>What a target is. A <see cref="Point"/> is a fixed place with no size: a bookmark or coordinates (INC-014).</summary>
public enum TargetKind { Body, Ship, Point }

/// <summary>
/// What an order is about. <see cref="Label"/> is the reference the player used (an index or a name) and is
/// what reports show; <see cref="Id"/> is the server's own reference and never leaves the server. A point target
/// carries its position in <see cref="PointKm"/>; its <see cref="Id"/> is the bookmark's, or 0 for coordinates.
/// </summary>
public sealed record TargetRef(TargetKind Kind, long Id, string Label, Vec3? PointKm = null);

/// <summary>
/// A navigation order (CX-017: navigation is by order, not by hand). Speeds are as ordered, in m/s; null means
/// the hull's default for the order. <see cref="Override"/> allows speeds above the hull's top speed, at the cost
/// of hull stress. Orders are saved as JSON with the ship (ADR 004), so they survive freezing and restarts.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(StopOrder), "stop")]
[JsonDerivedType(typeof(HoldOrder), "hold")]
[JsonDerivedType(typeof(GotoOrder), "goto")]
[JsonDerivedType(typeof(KeepRangeOrder), "keep_range")]
[JsonDerivedType(typeof(OrbitOrder), "orbit")]
[JsonDerivedType(typeof(WarpOrder), "warp")]
[JsonDerivedType(typeof(AlignOrder), "align")]
public abstract record NavOrder
{
    public double? SpeedMs { get; init; }
    public bool Override { get; init; }
    /// <summary>
    /// The range as the player gave it, measured from the target's safe radius (INC-010); null if none was given.
    /// The order's own range fields hold the distance between centres the engine flies to.
    /// </summary>
    public double? GivenKm { get; init; }
    /// <summary>The speed was asked for as MAX and resolved to <see cref="SpeedMs"/> when the order was given (INC-012).</summary>
    public bool SpeedMax { get; init; }

    /// <summary>The report name of the order. Not saved: the JSON "type" is the discriminator.</summary>
    [JsonIgnore] public string Type => ReportName;

    // Protected, so the serializer never writes it. (A public override lost [JsonIgnore] and wrote a second "type"
    // key, which made a saved APPROACH unreadable.)
    protected abstract string ReportName { get; }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    /// <summary>
    /// Reads an order saved by <see cref="ToJson"/>. Dispatches on "type" itself because PostgreSQL jsonb
    /// reorders keys, and .NET 8 only reads a polymorphic discriminator when it comes first.
    /// </summary>
    public static NavOrder? FromJson(string? json)
    {
        if (json is null) return null;
        using var doc = JsonDocument.Parse(json);
        var type = doc.RootElement.GetProperty("type").GetString() switch
        {
            // "approach" and "emergency_stop" were written by mistake before INC-007 as a second "type" key, which
            // JsonDocument reads instead of the first; their own fields still say which order they are.
            "stop" or "emergency_stop" => typeof(StopOrder),
            "hold" => typeof(HoldOrder),
            "goto" => typeof(GotoOrder),
            "keep_range" or "approach" => typeof(KeepRangeOrder),
            "orbit" => typeof(OrbitOrder),
            "warp" => typeof(WarpOrder),
            "align" => typeof(AlignOrder),
            var other => throw new JsonException($"Unknown navigation order type '{other}'."),
        };
        return (NavOrder?)doc.RootElement.Deserialize(type, Json);
    }
}

/// <summary>
/// ALL STOP: come to rest and stay there, braking on the positional thrusters. EMERGENCY STOP
/// (<see cref="Emergency"/>) may also flip and burn the main drive.
/// </summary>
public sealed record StopOrder : NavOrder
{
    public bool Emergency { get; init; }
    protected override string ReportName => Emergency ? "emergency_stop" : "stop";
}

/// <summary>HOLD: keep station at <see cref="Anchor"/>, the position when the order took effect.</summary>
public sealed record HoldOrder(Vec3? Anchor) : NavOrder
{
    protected override string ReportName => "hold";
}

/// <summary>GOTO: fly to a fixed point, then hold there. The point is fixed when the order is given.</summary>
public sealed record GotoOrder(Vec3 Point, string Destination) : NavOrder
{
    protected override string ReportName => "goto";
    /// <summary>The destination is off a point target (a bookmark), which has no safe radius (INC-014).</summary>
    public bool OffPoint { get; init; }
}

/// <summary>APPROACH / KEEP RANGE: close to <see cref="RangeKm"/> from the target and stay at that range.</summary>
public sealed record KeepRangeOrder(TargetRef Target, double RangeKm, bool Approach) : NavOrder
{
    protected override string ReportName => Approach ? "approach" : "keep_range";
}

/// <summary>
/// ORBIT: a powered coverage orbit at <see cref="RadiusKm"/>. The orbit plane keeps shifting so that, over
/// several orbits, the ship passes over every side of the target. <see cref="Plane"/> is filled in when the
/// order takes effect.
/// </summary>
public sealed record OrbitOrder(TargetRef Target, double RadiusKm, int Seed) : NavOrder
{
    protected override string ReportName => "orbit";
    public OrbitPlane? Plane { get; init; }
    /// <summary>ORBIT ATSPEED (INC-011): the radius was chosen for the requested speed, not given.</summary>
    public bool RadiusFromSpeed { get; init; }
}

/// <summary>
/// WARPTO: an H-Space transit to <see cref="Point"/>, fixed when the order is given: on the line from the target
/// toward the ship, at the safe standoff or <see cref="AtKm"/> from the target's centre. The ship aligns and spins
/// up, transits, drops out at rest and then keeps station there. <see cref="Progress"/> is filled in when the
/// order takes effect.
/// </summary>
public sealed record WarpOrder(TargetRef Target, Vec3 Point, double? AtKm) : NavOrder
{
    protected override string ReportName => "warp";
    public WarpProgress? Progress { get; init; }
}

/// <summary>
/// ALIGN TO (INC-014): point the nose down the line to <see cref="Target"/> and gain speed along it, ready for a
/// WARPTO. No EX is spun up. <see cref="Direction"/>, the line, is fixed when the order takes effect.
/// </summary>
public sealed record AlignOrder(TargetRef Target) : NavOrder
{
    protected override string ReportName => "align";
    public Vec3? Direction { get; init; }
}

/// <summary>The moving state of a warp. Mutated by the engine each tick.</summary>
public sealed class WarpProgress
{
    /// <summary>Seconds until the EX reaches operating temperature.</summary>
    public double SpinupLeftS { get; set; }
    /// <summary>In H-Space: outside C-Space, untouched by collision avoidance and unseen by scans.</summary>
    public bool InTransit { get; set; }
    /// <summary>Dropped out at the arrival point.</summary>
    public bool Arrived { get; set; }
    /// <summary>Where the ship entered H-Space.</summary>
    public Vec3 FromKm { get; set; }
    /// <summary>The ship's speed along the line when it entered (km/s, not negative).</summary>
    public double EntrySpeedKmS { get; set; }
    /// <summary>Seconds since it entered.</summary>
    public double ElapsedS { get; set; }
}

/// <summary>The moving state of a coverage orbit. Mutated by the engine each tick.</summary>
public sealed class OrbitPlane
{
    /// <summary>Normal of the current orbit plane (unit).</summary>
    public Vec3 Normal { get; set; }
    /// <summary>Axis the normal is currently turning about (unit, perpendicular to the normal).</summary>
    public Vec3 Axis { get; set; }
    /// <summary>Simulated seconds since the axis last changed.</summary>
    public double SinceAxisChange { get; set; }
    /// <summary>How many times the axis has changed; feeds the next random axis.</summary>
    public int AxisChanges { get; set; }
}

/// <summary>Something waiting for confirmation at green alert, or applied at once at yellow and red.</summary>
public abstract record PendingAction(string Verb);

/// <summary>Replace the active order.</summary>
public sealed record ReplaceOrder(string Verb, NavOrder Order) : PendingAction(Verb);

/// <summary>Helm tuning: change the speed of the active order.</summary>
public sealed record ChangeSpeed(string Verb, double SpeedMs, bool Override) : PendingAction(Verb)
{
    /// <summary>SPEED MAX (INC-012): <see cref="SpeedMs"/> was resolved from the active order.</summary>
    public bool Max { get; init; }
}
