using System.Text.Json;
using System.Text.Json.Serialization;
using GalMud.Server.World;

namespace GalMud.Server.Simulation;

public enum TargetKind { Body, Ship }

/// <summary>
/// What an order is about. <see cref="Label"/> is the reference the player used (an index or a name) and is
/// what reports show; <see cref="Id"/> is the server's own reference and never leaves the server.
/// </summary>
public sealed record TargetRef(TargetKind Kind, long Id, string Label);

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
public abstract record NavOrder
{
    public double? SpeedMs { get; init; }
    public bool Override { get; init; }

    /// <summary>The report name of the order.</summary>
    [JsonIgnore] public abstract string Type { get; }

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
            "stop" => typeof(StopOrder),
            "hold" => typeof(HoldOrder),
            "goto" => typeof(GotoOrder),
            "keep_range" => typeof(KeepRangeOrder),
            "orbit" => typeof(OrbitOrder),
            var other => throw new JsonException($"Unknown navigation order type '{other}'."),
        };
        return (NavOrder?)doc.RootElement.Deserialize(type, Json);
    }
}

/// <summary>ALL STOP: come to rest and stay there.</summary>
public sealed record StopOrder : NavOrder
{
    public override string Type => "stop";
}

/// <summary>HOLD: keep station at <see cref="Anchor"/>, the position when the order took effect.</summary>
public sealed record HoldOrder(Vec3? Anchor) : NavOrder
{
    public override string Type => "hold";
}

/// <summary>GOTO: fly to a fixed point, then hold there. The point is fixed when the order is given.</summary>
public sealed record GotoOrder(Vec3 Point, string Destination) : NavOrder
{
    public override string Type => "goto";
}

/// <summary>APPROACH / KEEP RANGE: close to <see cref="RangeKm"/> from the target and stay at that range.</summary>
public sealed record KeepRangeOrder(TargetRef Target, double RangeKm, bool Approach) : NavOrder
{
    public override string Type => Approach ? "approach" : "keep_range";
}

/// <summary>
/// ORBIT: a powered coverage orbit at <see cref="RadiusKm"/>. The orbit plane keeps shifting so that, over
/// several orbits, the ship passes over every side of the target. <see cref="Plane"/> is filled in when the
/// order takes effect.
/// </summary>
public sealed record OrbitOrder(TargetRef Target, double RadiusKm, int Seed) : NavOrder
{
    public override string Type => "orbit";
    public OrbitPlane? Plane { get; init; }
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
public sealed record ChangeSpeed(string Verb, double SpeedMs, bool Override) : PendingAction(Verb);
